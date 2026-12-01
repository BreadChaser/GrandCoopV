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

    // Pure, testable server session router owning host election, wallet ledger,
    // authoritative sender stamping, and typed event routing.
    public sealed class ServerSessionRouter
    {
        private readonly object _lock = new object();
        private readonly HostElectionEngine _hostElection = new HostElectionEngine();
        private readonly CoopWalletEngine _walletEngine = new CoopWalletEngine();
        private readonly SessionMembership _membership;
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

            _membership.Accept(peer.Id);
            AssignRoleAndSync(peer, "Client HELLO", hello.ProtocolVersion, hello.ClientHash);
            return true;
        }

        public void HandlePlayerDisconnected(int clientId, string username)
        {
            long? newHostId;
            bool changed;
            List<ConnectedPeerInfo> remaining;

            _membership.Remove(clientId);
            lock (_lock)
            {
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

            object[] encoded = msg.Encode();
            bool walletChanged = false;
            int walletBalance = -1;
            lock (_lock)
            {
                _lastHostState = encoded;
                if (msg.Money >= 0)
                {
                    walletChanged = _walletEngine.SyncHostBalance(msg.Money);
                    walletBalance = _walletEngine.CurrentBalance;
                }
            }

            List<int> partners = GetPartnerIds();
            if (partners.Count > 0)
            {
                _transport.SendToClients(partners, CoopEvents.HostState, encoded);
                if (walletChanged && walletBalance >= 0)
                {
                    _transport.SendToClients(partners, CoopEvents.CoopCmd, "WALLET_SYNC", walletBalance);
                }
            }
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

            bool initialized;
            bool ok = false;
            int balance;
            lock (_lock)
            {
                initialized = _walletEngine.IsInitialized;
                balance = Math.Max(0, _walletEngine.CurrentBalance);
                if (initialized)
                {
                    ok = _walletEngine.TrySpend(price, out balance);
                }
            }

            if (!initialized)
            {
                _transport.SendToClient(senderId, CoopEvents.CoopCmd, "WALLET_SPEND_DENIED", requestId, 0, "Waiting for Host cash state...");
                return;
            }

            if (!ok)
            {
                _transport.SendToClient(senderId, CoopEvents.CoopCmd, "WALLET_SPEND_DENIED", requestId, balance, "Insufficient shared co-op wallet funds.");
                _transport.SendToClient(senderId, CoopEvents.CoopCmd, "WALLET_SYNC", balance);
                return;
            }

            _transport.SendToClient(senderId, CoopEvents.CoopCmd, "WALLET_SPEND_OK", requestId, balance);
            List<int> partners = GetPartnerIds();
            if (partners.Count > 0)
            {
                _transport.SendToClients(partners, CoopEvents.CoopCmd, "WALLET_SYNC", balance);
            }
        }

        private void AssignRoleAndSync(ConnectedPeerInfo peer, string sourceTag, int clientProtoVer, string clientHash)
        {
            bool isHost;
            int hostIdInt;
            bool hostChanged;
            long? curHost;
            bool hadPrevHost;
            List<ConnectedPeerInfo> peers;

            lock (_lock)
            {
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

            string verDesc = clientProtoVer > 0 ? $" proto={clientProtoVer}" : string.Empty;
            string hashDesc = !string.IsNullOrEmpty(clientHash) ? $" hash={clientHash}" : string.Empty;
            _transport.LogInfo($"[GrandCoopV] {sourceTag} '{peer.Username}'{verDesc}{hashDesc} -> role={(isHost ? "HOST" : "PARTNER")} (hostId={hostIdInt})");

            if (hostChanged)
            {
                BroadcastRoles(peers, curHost, announceSwap: hadPrevHost);
            }
            else
            {
                _transport.SendToClient(unchecked((int)peer.Id), CoopEvents.Role, new RoleAssignMessage(isHost, hostIdInt).Encode());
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

            if (announceSwap && hostId.HasValue && notified.Count > 0)
            {
                _transport.LogInfo($"[GrandCoopV] Host changed -> '{hostName}' (id={hostIdInt})");
                _transport.SendToClients(notified, CoopEvents.CoopCmd, "HOST_CHANGED", hostName);
            }
        }

        private void SendCachedHostStateToPartner(int clientId)
        {
            object[] hostState;
            object[] worldState;
            object[] hostOutfit;
            int walletBalance;
            lock (_lock)
            {
                hostState = _lastHostState;
                worldState = _lastWorldState;
                hostOutfit = _lastHostOutfit;
                walletBalance = _walletEngine.CurrentBalance;
            }
            if (hostState != null) _transport.SendToClient(clientId, CoopEvents.HostState, hostState);
            if (worldState != null) _transport.SendToClient(clientId, CoopEvents.WorldState, worldState);
            if (hostOutfit != null) _transport.SendToClient(clientId, CoopEvents.OutfitSync, hostOutfit);
            if (walletBalance >= 0) _transport.SendToClient(clientId, CoopEvents.CoopCmd, "WALLET_SYNC", walletBalance);
        }

        private void ResetCachedHostStateLocked()
        {
            _lastHostState = null;
            _lastWorldState = null;
            _lastHostOutfit = null;
            _walletEngine.Reset();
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
            long? hostId = CurrentHostId;
            List<ConnectedPeerInfo> peers;
            lock (_lock) { peers = SnapshotAcceptedPeersLocked(); }
            var ids = new List<int>(peers.Count);
            for (int i = 0; i < peers.Count; i++)
            {
                if (!hostId.HasValue || peers[i].Id != hostId.Value)
                {
                    ids.Add(unchecked((int)peers[i].Id));
                }
            }
            return ids;
        }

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
