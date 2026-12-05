using System;
using System.Collections.Generic;
using System.Linq;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public interface IServerSessionTransport
    {
        List<ConnectedPeerInfo> SnapshotReadyPeers(int? excludeClientId = null);
        void SendToClient(int clientId, int eventId, params object[] args);
        void SendToClients(IReadOnlyList<int> clientIds, int eventId, params object[] args);
        void LogInfo(string message);
        void LogWarning(string message);
    }

    public sealed class ServerSessionSettings
    {
        public string HostUsername { get; set; } = string.Empty;
        public bool PreferLocalhostHost { get; set; } = true;
        public bool AutoAssignFirstHost { get; set; } = true;
        public bool AllowLiveHostSwap { get; set; } = true;
        public bool EnableDebugSnapshots { get; set; } = false;
        public bool DebugTelemetry { get; set; } = false;
    }

    internal sealed class ServerSessionDelivery
    {
        public int[] Recipients { get; }
        public int Event { get; }
        public object[] Args { get; }

        public ServerSessionDelivery(int[] recipients, int eventId, params object[] args)
        {
            Recipients = recipients;
            Event = eventId;
            Args = args;
        }
    }

    // Pure, testable server session router owning host election, wallet ledger,
    // authoritative sender stamping, and typed event routing.
    public sealed class ServerSessionRouter
    {
        private readonly object _lock = new object();
        private readonly HostElectionEngine _hostElection = new HostElectionEngine();
        private readonly PlayTogetherSessionRelay _playTogether = new PlayTogetherSessionRelay();
        private readonly CoopWalletEngine _walletEngine = new CoopWalletEngine();
        private readonly SessionMembership _membership;
        private readonly Queue<ServerSessionDelivery> _outgoing = new Queue<ServerSessionDelivery>();
        private bool _dispatching;
        private readonly IServerSessionTransport _transport;
        private readonly ServerSessionSettings _settings;

        private readonly PerSenderRateGate _propHitGate = new PerSenderRateGate();
        private readonly PerSenderRateGate _explosionGate = new PerSenderRateGate();
        private readonly Func<long> _clockMs;

        private object[] _lastHostState;
        private object[] _lastWorldState;
        private object[] _lastHostOutfit;

        public ServerSessionRouter(
            IServerSessionTransport transport,
            ServerSessionSettings settings,
            SessionMembership membership = null,
            Func<long> clockMs = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _settings = settings ?? new ServerSessionSettings();
            _membership = membership ?? new SessionMembership();
            _clockMs = clockMs ?? (() => System.Diagnostics.Stopwatch.GetTimestamp() * 1000L / System.Diagnostics.Stopwatch.Frequency);
        }

        public SessionMembership Membership => _membership;

        public long? CurrentHostId
        {
            get { lock (_lock) return _hostElection.CurrentHostId; }
        }

        public int CurrentWalletBalance
        {
            get { lock (_lock) return _walletEngine.CurrentBalance; }
        }

        public bool IsHost(int clientId)
        {
            lock (_lock)
            {
                return _hostElection.CurrentHostId.HasValue && _hostElection.CurrentHostId.Value == clientId;
            }
        }

        private HostElectionOptions BuildElectionOptions() => new HostElectionOptions
        {
            ConfiguredHostUsername = _settings.HostUsername,
            PreferLocalhostHost = _settings.PreferLocalhostHost,
            AutoAssignFirstHost = _settings.AutoAssignFirstHost
        };

        // OnPlayerReady logs connection but defers role election until HandleClientHello verifies protocol version.
        public void HandlePlayerReady(ConnectedPeerInfo peer, string sourceTag = "Player ready")
        {
            _transport.LogInfo($"[GrandCoopV] {sourceTag} '{peer.Username}' (id={peer.Id}) awaiting protocol HELLO");
        }

        public bool HandleClientHello(ConnectedPeerInfo peer, object[] args, out ClientHelloMessage hello)
        {
            ClientHelloMessage.TryDecode(args, out hello);
            if (hello.ProtocolVersion != CoopVersion.ProtocolVersion)
            {
                _transport.LogWarning(
                    $"[GrandCoopV] Rejected mismatched client '{peer.Username}': client proto={hello.ProtocolVersion}, server proto={CoopVersion.ProtocolVersion} (v{CoopVersion.DisplayVersion})");
                _transport.SendToClient(unchecked((int)peer.Id), CoopEvents.CoopCmd, "PROTOCOL_MISMATCH", CoopVersion.ProtocolVersion, hello.ProtocolVersion);
                return false;
            }

            AssignRoleAndSync(peer, hello);
            return true;
        }

        public void HandlePlayerDisconnected(int clientId, string username)
        {
            long? newHostId;
            bool changed;
            List<ConnectedPeerInfo> remaining;

            lock (_lock)
            {
                _membership.Remove(clientId);
                _playTogether.RemovePeer(clientId);
                remaining = SnapshotAcceptedPeersLocked(excludeClientId: clientId);
                changed = _hostElection.OnPeerDisconnected(clientId, remaining, BuildElectionOptions(), out newHostId);
                if (changed) ResetCachedHostStateLocked();
            }

            if (changed)
            {
                _transport.LogInfo($"[GrandCoopV] Host '{username}' disconnected.");
                BroadcastRoles(remaining, newHostId, announceSwap: newHostId.HasValue);
            }
        }

        public void HandleHostSwap(int requesterId, object[] args)
        {
            if (!IsPeerAccepted(requesterId)) return;
            if (!_settings.AllowLiveHostSwap)
            {
                _transport.SendToClient(requesterId, CoopEvents.CoopCmd, "HOST_SWAP_MSG", "Live Host Swap is disabled in server config.");
                return;
            }

            string action = "CLAIM";
            if (SafeArgs.TryGetString(args, 0, out string raw, 32) && !string.IsNullOrWhiteSpace(raw))
                action = raw.Trim().ToUpperInvariant();

            List<ConnectedPeerInfo> peers;
            long? newHostId = null;
            bool broadcast = false;
            string replyMsg = null;
            bool resendOwnHostRole = false;

            lock (_lock)
            {
                if (!IsPeerAccepted(requesterId)) return;
                peers = SnapshotAcceptedPeersLocked();
                if (action == "CLAIM")
                {
                    if (_hostElection.CurrentHostId.HasValue && _hostElection.CurrentHostId.Value == requesterId)
                    {
                        resendOwnHostRole = true;
                        replyMsg = "You are already the Mission Host.";
                    }
                    else if (_hostElection.ClaimHost(requesterId, peers))
                    {
                        ResetCachedHostStateLocked();
                        newHostId = _hostElection.CurrentHostId;
                        broadcast = true;
                    }
                }
                else if (action == "PASS")
                {
                    if (!_hostElection.CurrentHostId.HasValue || _hostElection.CurrentHostId.Value != requesterId)
                    {
                        replyMsg = "Only the current Host can pass the Host role.";
                    }
                    else if (_hostElection.PassHostToNext(requesterId, peers, out _))
                    {
                        ResetCachedHostStateLocked();
                        newHostId = _hostElection.CurrentHostId;
                        broadcast = true;
                    }
                    else
                    {
                        replyMsg = "No other ready players connected to receive Host.";
                    }
                }
            }

            if (resendOwnHostRole)
            {
                _transport.SendToClient(requesterId, CoopEvents.Role, new RoleAssignMessage(true, requesterId).Encode());
            }
            if (!string.IsNullOrEmpty(replyMsg))
            {
                _transport.SendToClient(requesterId, CoopEvents.CoopCmd, "HOST_SWAP_MSG", replyMsg);
            }
            if (broadcast)
            {
                BroadcastRoles(peers, newHostId, announceSwap: true);
            }
        }

        private bool IsPeerAccepted(int senderId)
        {
            return _membership.IsAccepted(senderId);
        }

        public void HandleHostState(int senderId, string senderName, object[] args)
        {
            if (!IsPeerAccepted(senderId) || !IsHost(senderId)) return;
            if (!HostStateMessage.TryDecode(args, out HostStateMessage msg))
            {
                _transport.LogWarning($"[GrandCoopV] Dropped malformed HostState from '{senderName}'");
                return;
            }

            lock (_lock)
            {
                if (_hostElection.CurrentHostId != senderId || !IsPeerAccepted(senderId)) return;
                _lastHostState = msg.Encode();
                int[] partners = GetPartnerIdsLocked();
                QueueLocked(partners, CoopEvents.HostState, _lastHostState);
                if (_walletEngine.SyncHostBalance(msg.Money))
                    QueueLocked(partners, CoopEvents.CoopCmd, "WALLET_SYNC", _walletEngine.CurrentBalance);
            }
            DrainOutgoing();
        }

        public void HandleBuddyWanted(int senderId, object[] args)
        {
            if (!IsPeerAccepted(senderId) || IsHost(senderId)) return;
            if (!BuddyWantedMessage.TryDecode(args, out BuddyWantedMessage msg)) return;
            long? hostId = CurrentHostId;
            if (hostId.HasValue)
            {
                _transport.SendToClient(unchecked((int)hostId.Value), CoopEvents.BuddyWanted, msg.Encode());
            }
        }

        public void HandleDialogueStart(int senderId, object[] args)
        {
            if (!IsPeerAccepted(senderId) || !IsHost(senderId) || !DialogueStartMessage.TryDecode(args, out DialogueStartMessage msg)) return;
            List<int> partners = GetPartnerIds();
            if (partners.Count > 0) _transport.SendToClients(partners, CoopEvents.DialogueStart, msg.Encode());
        }

        public void HandleDialogueStop(int senderId)
        {
            if (!IsPeerAccepted(senderId) || !IsHost(senderId)) return;
            List<int> partners = GetPartnerIds();
            if (partners.Count > 0) _transport.SendToClients(partners, CoopEvents.DialogueStop);
        }

        public void HandleCutsceneStart(int senderId, object[] args)
        {
            if (!IsPeerAccepted(senderId) || !IsHost(senderId) || !CutsceneStartMessage.TryDecode(args, out CutsceneStartMessage msg)) return;
            _transport.LogInfo($"[GrandCoopV] Cutscene sync -> '{msg.CutsceneName}'");
            List<int> partners = GetPartnerIds();
            if (partners.Count > 0) _transport.SendToClients(partners, CoopEvents.CutsceneStart, msg.Encode());
        }

        public void HandleCutsceneStop(int senderId, object[] args)
        {
            if (!IsPeerAccepted(senderId) || !IsHost(senderId)) return;
            List<int> partners = GetPartnerIds();
            if (partners.Count == 0) return;

            CutsceneStopMessage msg = CutsceneStopMessage.Decode(args);
            if (msg.HasCoords)
                _transport.SendToClients(partners, CoopEvents.CutsceneStop, msg.X, msg.Y, msg.Z, msg.HostInVehicle, msg.HostVehSyncId, msg.FreeSeatIdx);
            else
                _transport.SendToClients(partners, CoopEvents.CutsceneStop);
        }

        public void HandleWorldState(int senderId, object[] args)
        {
            if (!IsPeerAccepted(senderId) || !IsHost(senderId) || !WorldStateMessage.TryDecode(args, out WorldStateMessage msg)) return;
            object[] encoded = msg.Encode();
            lock (_lock) { _lastWorldState = encoded; }

            List<int> partners = GetPartnerIds();
            if (partners.Count > 0) _transport.SendToClients(partners, CoopEvents.WorldState, encoded);
        }

        public void HandleMeleeSwing(int senderId, object[] args)
        {
            if (!IsPeerAccepted(senderId)) return;
            if (!SafeArgs.TryGetString(args, 1, out string anim, 96)) return;
            SafeArgs.TryGetInt(args, 2, out int heavy, 0, 1);
            var stamped = new MeleeSwingMessage(senderId, anim, heavy != 0);
            BroadcastToOthers(senderId, CoopEvents.MeleeSwing, stamped.Encode());
        }

        // Host -> Partners: re-encoded (sanitised, bounded) mission prop snapshot.
        public void HandleMissionPropSync(int senderId, object[] args)
        {
            if (!IsPeerAccepted(senderId) || !IsHost(senderId)) return;
            if (!MissionPropSnapshotCodec.TryDecode(args, out List<MissionPropEntry> entries)) return;
            List<int> partners = GetPartnerIds();
            if (partners.Count > 0) _transport.SendToClients(partners, CoopEvents.MissionPropSync, MissionPropSnapshotCodec.Encode(entries));
        }

        // Partner -> Host only: membership-checked and rate-limited, stamped with the authoritative sender.
        public void HandleMissionPropHit(int senderId, object[] args)
        {
            if (!IsPeerAccepted(senderId) || IsHost(senderId)) return;
            if (!MissionPropHitMessage.TryDecodeFromClient(args, senderId, out MissionPropHitMessage msg)) return;
            if (!_propHitGate.TryAcquire(senderId, _clockMs(), MissionPropSyncCore.HitIntervalMs / 2)) return;
            long? hostId = CurrentHostId;
            if (hostId.HasValue) _transport.SendToClient(unchecked((int)hostId.Value), CoopEvents.MissionPropHit, msg.Encode());
        }

        // Host -> Partners only: membership-checked, validated, rate-limited relay of a mission explosion or fire.
        public void HandleExplosionSync(int senderId, object[] args)
        {
            if (!IsPeerAccepted(senderId) || !IsHost(senderId)) return;
            if (!ExplosionSyncMessage.TryDecode(args, out ExplosionSyncMessage msg)) return;
            if (!_explosionGate.TryAcquire(senderId, _clockMs(), MissionExplosionSyncCore.ServerMinIntervalMs)) return;
            List<int> partners = GetPartnerIds();
            if (partners.Count > 0) _transport.SendToClients(partners, CoopEvents.ExplosionSync, msg.Encode());
        }

        public void HandleVehDamage(int senderId, string senderName, object[] args)
        {
            if (!IsPeerAccepted(senderId)) return;
            if (!VehDamageMessage.TryDecode(args, out VehDamageMessage msg))
            {
                _transport.LogWarning($"[GrandCoopV] Dropped malformed VehDamage event from '{senderName}'");
                return;
            }
            BroadcastToOthers(senderId, CoopEvents.VehDamage, msg.Encode());
        }

        public void HandleOutfitSync(int senderId, string senderName, object[] args)
        {
            if (!IsPeerAccepted(senderId)) return;
            if (!OutfitSyncMessage.TryDecode(args, out OutfitSyncMessage msg))
            {
                _transport.LogWarning($"[GrandCoopV] Dropped malformed OutfitSync event from '{senderName}'");
                return;
            }

            bool isHost = IsHost(senderId);
            object[] stamped = msg.WithAuthoritativeSender(senderId, isHost).Encode();
            if (isHost)
            {
                lock (_lock) { _lastHostOutfit = stamped; }
            }
            BroadcastToOthers(senderId, CoopEvents.OutfitSync, stamped);
        }

        public void HandleFlashlightSync(int senderId, object[] args)
        {
            if (!IsPeerAccepted(senderId)) return;
            if (!FlashlightSyncMessage.TryDecode(args, out FlashlightSyncMessage msg)) return;
            object[] stamped = msg.WithAuthoritativeSender(senderId).Encode();
            BroadcastToOthers(senderId, CoopEvents.FlashlightSync, stamped);
        }

        public void HandleCoopCmd(int senderId, string senderName, object[] args)
        {
            if (!IsPeerAccepted(senderId)) return;
            if (!SafeArgs.TryGetString(args, 0, out string cmd, 160)) return;

            bool senderIsHost = IsHost(senderId);
            CommandRoute route = CommandPermissions.Authorize(cmd, senderIsHost, _settings.EnableDebugSnapshots);
            if (route == CommandRoute.Reject)
            {
                _transport.LogWarning($"[GrandCoopV] Rejected unauthorized command '{cmd}' from '{senderName}' (isHost={senderIsHost})");
                if (cmd == "WALLET_SPEND" && SafeArgs.TryGetInt(args, 1, out int reqId, 1, 1000000))
                {
                    _transport.SendToClient(senderId, CoopEvents.CoopCmd, "WALLET_SPEND_DENIED", reqId, Math.Max(0, CurrentWalletBalance), "Host uses Story Mode cash directly.");
                    return;
                }
                _transport.SendToClient(senderId, CoopEvents.CoopCmd, "CMD_REJECTED", cmd, senderIsHost ? "Command not permitted for Host." : "Host-only command.");
                return;
            }

            if (route == CommandRoute.ServerLogOnly)
            {
                if (_settings.DebugTelemetry) _transport.LogInfo($"[GrandCoopV] {cmd} from '{senderName}'");
                return;
            }

            if (route == CommandRoute.ServerHandled)
            {
                HandleServerCommand(senderId, cmd, args);
                return;
            }

            if (route == CommandRoute.PartnerToHost)
            {
                SafeArgs.TryGetInt(args, 1, out int forceW, 0, 1);
                long? hostId = CurrentHostId;
                if (hostId.HasValue && hostId.Value != senderId)
                {
                    _transport.SendToClient(unchecked((int)hostId.Value), CoopEvents.CoopCmd, cmd, forceW, senderId);
                }
                return;
            }

            if (cmd == WingmanReadyMessage.Command && !WingmanReadyMessage.TryDecode(args, out _)) return;
            object[] payload = args;
            if (CommandPermissions.OverwritesSenderIdAtArg1(cmd))
            {
                if (args.Length >= 2)
                {
                    payload = (object[])args.Clone();
                    payload[1] = senderId;
                }
                else
                {
                    payload = new object[] { cmd, senderId };
                }
            }

            if (route == CommandRoute.HostToPartners)
            {
                List<int> partners = GetPartnerIds();
                if (partners.Count > 0) _transport.SendToClients(partners, CoopEvents.CoopCmd, payload);
                return;
            }

            BroadcastToOthers(senderId, CoopEvents.CoopCmd, payload);
        }

        private void HandleServerCommand(int senderId, string cmd, object[] args)
        {
            if (cmd != WalletSpendMessage.CommandName) return;

            int requestId = 0;
            int price;
            if (WalletSpendMessage.TryDecode(args, out WalletSpendMessage spendMsg))
            {
                requestId = spendMsg.RequestId;
                price = spendMsg.Price;
            }
            else if (args.Length >= 3)
            {
                SafeArgs.TryGetInt(args, 1, out requestId, 0, 1000000);
                _transport.SendToClient(senderId, CoopEvents.CoopCmd, "WALLET_SPEND_DENIED", requestId, Math.Max(0, CurrentWalletBalance), "Invalid purchase request.");
                return;
            }
            else if (!SafeArgs.TryGetInt(args, 1, out price, 1, 50000000))
            {
                _transport.SendToClient(senderId, CoopEvents.CoopCmd, "CMD_REJECTED", cmd, "Invalid purchase amount.");
                return;
            }

            lock (_lock)
            {
                int[] requester = { senderId };
                if (!IsPeerAccepted(senderId)) return;
                if (_hostElection.CurrentHostId == senderId)
                {
                    QueueLocked(requester, CoopEvents.CoopCmd, "WALLET_SPEND_DENIED", requestId,
                        Math.Max(0, _walletEngine.CurrentBalance), "Host uses Story Mode cash directly.");
                }
                else if (!_walletEngine.IsInitialized)
                {
                    QueueLocked(requester, CoopEvents.CoopCmd, "WALLET_SPEND_DENIED", requestId,
                        0, "Waiting for Host cash state...");
                }
                else if (!_walletEngine.TrySpend(price, out int balance))
                {
                    QueueLocked(requester, CoopEvents.CoopCmd, "WALLET_SPEND_DENIED", requestId,
                        balance, "Insufficient shared co-op wallet funds.");
                    QueueLocked(requester, CoopEvents.CoopCmd, "WALLET_SYNC", balance);
                }
                else
                {
                    QueueLocked(requester, CoopEvents.CoopCmd, "WALLET_SPEND_OK", requestId, balance);
                    QueueLocked(GetPartnerIdsLocked(), CoopEvents.CoopCmd, "WALLET_SYNC", balance);
                }
            }
            DrainOutgoing();
        }

        private void AssignRoleAndSync(ConnectedPeerInfo peer, ClientHelloMessage hello)
        {
            bool isHost;
            int hostIdInt;
            bool hostChanged;
            long? curHost;
            bool hadPrevHost;
            bool capabilityChanged;
            List<ConnectedPeerInfo> peers;

            lock (_lock)
            {
                _membership.Accept(peer.Id);
                capabilityChanged = _playTogether.SetCapability(unchecked((int)peer.Id), hello.SupportsPlayTogether);
                long? prevHost = _hostElection.CurrentHostId;
                hadPrevHost = prevHost.HasValue;
                peers = SnapshotAcceptedPeersLocked();
                if (!peers.Any(p => p.Id == peer.Id))
                {
                    peers.Add(peer);
                    peers.Sort((a, b) => a.Id.CompareTo(b.Id));
                }

                _hostElection.TryElectHost(peers, BuildElectionOptions(), out _);
                curHost = _hostElection.CurrentHostId;
                hostChanged = curHost != prevHost;
                isHost = curHost.HasValue && curHost.Value == peer.Id;
                hostIdInt = curHost.HasValue ? unchecked((int)curHost.Value) : 0;
                if (hostChanged) ResetCachedHostStateLocked();
            }

            string verDesc = $" proto={hello.ProtocolVersion}";
            string hashDesc = !string.IsNullOrEmpty(hello.ClientHash) ? $" hash={hello.ClientHash}" : string.Empty;
            _transport.LogInfo($"[GrandCoopV] Client HELLO '{peer.Username}'{verDesc}{hashDesc} -> role={(isHost ? "HOST" : "PARTNER")} (hostId={hostIdInt})");

            if (hostChanged)
            {
                BroadcastRoles(peers, curHost, announceSwap: hadPrevHost);
            }
            else
            {
                _transport.SendToClient(unchecked((int)peer.Id), CoopEvents.Role, new RoleAssignMessage(isHost, hostIdInt).Encode());
                SendPlayTogetherSnapshots(capabilityChanged ? peers : new List<ConnectedPeerInfo> { peer }, curHost);
            }

            if (!isHost) SendCachedHostStateToPartner(unchecked((int)peer.Id));
        }

        private void BroadcastRoles(List<ConnectedPeerInfo> peers, long? hostId, bool announceSwap)
        {
            int hostIdInt = hostId.HasValue ? unchecked((int)hostId.Value) : 0;
            string hostName = "Host";
            var notified = new List<int>(peers.Count);

            for (int i = 0; i < peers.Count; i++)
            {
                ConnectedPeerInfo p = peers[i];
                bool isHost = hostId.HasValue && p.Id == hostId.Value;
                if (isHost && !string.IsNullOrEmpty(p.Username)) hostName = p.Username;
                _transport.SendToClient(unchecked((int)p.Id), CoopEvents.Role, new RoleAssignMessage(isHost, hostIdInt).Encode());
                notified.Add(unchecked((int)p.Id));
            }

            SendPlayTogetherSnapshots(peers, hostId);

            if (announceSwap && hostId.HasValue && notified.Count > 0)
            {
                _transport.LogInfo($"[GrandCoopV] Host changed -> '{hostName}' (id={hostIdInt})");
                _transport.SendToClients(notified, CoopEvents.CoopCmd, "HOST_CHANGED", hostName);
            }
        }

        public void HandlePlayTogether(int sender, object[] args)
        {
            if (!PlayTogetherMessage.TryDecode(args, out var message)) return;
            var outgoing = new List<ServerSessionDelivery>();
            lock (_lock)
            {
                if (!IsPeerAccepted(sender)) return;
                int[] ready = SnapshotAcceptedPeersLocked().Select(peer => unchecked((int)peer.Id)).ToArray();
                _playTogether.Handle(sender, message, ready, _clockMs(), _walletEngine, outgoing);
                foreach (var delivery in outgoing) _outgoing.Enqueue(delivery);
            }
            DrainOutgoing();
        }

        public void MaintainPlayTogether()
        {
            lock (_lock) _playTogether.Expire(_clockMs());
        }

        private void SendPlayTogetherSnapshots(List<ConnectedPeerInfo> peers, long? hostId)
        {
            var outgoing = new List<ServerSessionDelivery>();
            lock (_lock)
            {
                if (_hostElection.CurrentHostId != hostId) return;
                foreach (ConnectedPeerInfo peer in peers)
                    if (_membership.IsAccepted(peer.Id)) _playTogether.Snapshot(unchecked((int)peer.Id), _clockMs(), outgoing);
                foreach (var delivery in outgoing) _outgoing.Enqueue(delivery);
            }
            DrainOutgoing();
        }

        private void QueueLocked(int[] recipients, int eventId, params object[] args)
        {
            if (recipients.Length > 0) _outgoing.Enqueue(new ServerSessionDelivery(recipients, eventId, args));
        }

        // Preserve ledger order across racing spends, Host cash changes and podium settlement.
        // The transport runs outside the state lock, including when a callback queues more work.
        private void DrainOutgoing()
        {
            lock (_lock)
            {
                if (_dispatching) return;
                _dispatching = true;
            }
            while (true)
            {
                ServerSessionDelivery delivery;
                lock (_lock)
                {
                    if (_outgoing.Count == 0)
                    {
                        _dispatching = false;
                        return;
                    }
                    delivery = _outgoing.Dequeue();
                }
                try
                {
                    if (delivery.Recipients.Length == 1)
                        _transport.SendToClient(delivery.Recipients[0], delivery.Event, delivery.Args);
                    else if (delivery.Recipients.Length > 1)
                        _transport.SendToClients(delivery.Recipients, delivery.Event, delivery.Args);
                }
                catch (Exception ex)
                {
                    _transport.LogWarning($"[GrandCoopV] Session send failed for event {delivery.Event}: {ex.Message}");
                }
            }
        }

        private void SendCachedHostStateToPartner(int clientId)
        {
            lock (_lock)
            {
                if (!IsPeerAccepted(clientId) || _hostElection.CurrentHostId == clientId) return;
                int[] target = { clientId };
                if (_lastHostState != null) QueueLocked(target, CoopEvents.HostState, _lastHostState);
                if (_lastWorldState != null) QueueLocked(target, CoopEvents.WorldState, _lastWorldState);
                if (_lastHostOutfit != null) QueueLocked(target, CoopEvents.OutfitSync, _lastHostOutfit);
                if (_walletEngine.IsInitialized)
                    QueueLocked(target, CoopEvents.CoopCmd, "WALLET_SYNC", _walletEngine.CurrentBalance);
            }
            DrainOutgoing();
        }

        private void ResetCachedHostStateLocked()
        {
            _lastHostState = null;
            _lastWorldState = null;
            _lastHostOutfit = null;
            _walletEngine.Reset();
            _playTogether.ChangeHost(unchecked((int)(_hostElection.CurrentHostId ?? 0)));
        }

        private List<ConnectedPeerInfo> SnapshotAcceptedPeersLocked(int? excludeClientId = null)
        {
            List<ConnectedPeerInfo> ready = _transport.SnapshotReadyPeers(excludeClientId);
            var accepted = new List<ConnectedPeerInfo>(ready.Count);
            for (int i = 0; i < ready.Count; i++)
            {
                if (_membership.IsAccepted(ready[i].Id)) accepted.Add(ready[i]);
            }
            return accepted;
        }

        private List<int> GetPartnerIds()
        {
            lock (_lock) { return new List<int>(GetPartnerIdsLocked()); }
        }

        private int[] GetPartnerIdsLocked() => SnapshotAcceptedPeersLocked()
            .Where(peer => peer.Id != _hostElection.CurrentHostId).Select(peer => unchecked((int)peer.Id)).ToArray();

        private void BroadcastToOthers(int senderId, int eventId, params object[] args)
        {
            List<ConnectedPeerInfo> peers;
            lock (_lock) { peers = SnapshotAcceptedPeersLocked(excludeClientId: senderId); }
            if (peers.Count == 0) return;
            var ids = new List<int>(peers.Count);
            for (int i = 0; i < peers.Count; i++) ids.Add(unchecked((int)peers[i].Id));
            _transport.SendToClients(ids, eventId, args);
        }
    }
}
