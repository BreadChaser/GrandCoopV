using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Server;
using RageCoop.Server.Scripting;

namespace StoryCoopSync
{
    public class StoryCoopConfig
    {
        public int SchemaVersion { get; set; } = 2;
        public string HostUsername { get; set; } = string.Empty;
        public bool PreferLocalhostHost { get; set; } = true;
        public bool AutoAssignFirstHost { get; set; } = true;
        public bool AllowLiveHostSwap { get; set; } = true;
        public bool AutoHotReloadClient { get; set; } = false;
        public string ClientDllName { get; set; } = string.Empty;
        public bool EnableDebugSnapshots { get; set; } = false;
        public bool DebugTelemetry { get; set; } = false;
    }

    public class StoryCoopSyncServer : ServerScript
    {
        private const int HotReloadChunkSize = 24 * 1024;
        private const int HotReloadPollMs = 2000;
        private const int MaxStoredSnapshotFiles = 40;

        private readonly object _hostLock = new object();
        private readonly HostElectionEngine _hostElection = new HostElectionEngine();
        private readonly CoopWalletEngine _walletEngine = new CoopWalletEngine();
        private readonly object _hotReloadLock = new object();
        private readonly object _snapshotLock = new object();
        private readonly ChunkReassembler _snapshotReassembler =
            new ChunkReassembler(maxTotalBytes: 540 * 1024, maxChunks: 40, maxConcurrentBuffers: 8, expirySeconds: 30);
        private readonly Dictionary<string, string> _snapshotStateText =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private ServerPaths _paths;
        private StoryCoopConfig _config = new StoryCoopConfig();
        private object[] _lastHostState;
        private object[] _lastWorldState;
        private object[] _lastHostOutfit;

        private byte[] _clientDllBytes;
        private string _clientDllHash = string.Empty;
        private string _clientDllName = string.Empty;
        private string _initialBootHash = string.Empty;
        private bool _hasHotReloadedSinceBoot;
        private Timer _hotReloadTimer;
        private int _hotReloadPolling;

        public override void OnStart()
        {
            _paths = new ServerPaths(
                AppDomain.CurrentDomain.BaseDirectory,
                CurrentResource?.Name,
                CurrentResource?.DataFolder);

            LoadOrCreateConfig();

            API.Events.OnPlayerReady += OnPlayerReady;
            API.Events.OnPlayerDisconnected += OnPlayerDisconnected;
            API.RegisterCustomEventHandler(CoopEvents.HostState, OnHostState);
            API.RegisterCustomEventHandler(CoopEvents.BuddyWanted, OnBuddyWanted);
            API.RegisterCustomEventHandler(CoopEvents.DialogueStart, OnDialogueStart);
            API.RegisterCustomEventHandler(CoopEvents.DialogueStop, OnDialogueStop);
            API.RegisterCustomEventHandler(CoopEvents.CutsceneStart, OnCutsceneStart);
            API.RegisterCustomEventHandler(CoopEvents.CutsceneStop, OnCutsceneStop);
            API.RegisterCustomEventHandler(CoopEvents.DebugLog, OnDebugLog);
            API.RegisterCustomEventHandler(CoopEvents.Hello, OnClientHello);
            API.RegisterCustomEventHandler(CoopEvents.CoopCmd, OnCoopCmd);
            API.RegisterCustomEventHandler(CoopEvents.WorldState, OnWorldState);
            API.RegisterCustomEventHandler(CoopEvents.MeleeSwing, OnMeleeSwing);
            API.RegisterCustomEventHandler(CoopEvents.VehDamage, OnVehDamage);
            API.RegisterCustomEventHandler(CoopEvents.OutfitSync, OnOutfitSync);
            API.RegisterCustomEventHandler(CoopEvents.HostSwap, OnHostSwap);
            API.RegisterCustomEventHandler(CoopEvents.FlashlightSync, OnFlashlightSync);
            API.RegisterCustomEventHandler(CoopEvents.SnapshotChunk, OnSnapshotChunk);

            InitClientHotReloadWatcher();

            Logger?.Info(
                $"[GrandCoopV] Server v{CoopVersion.DisplayVersion} (proto {CoopVersion.ProtocolVersion}) active | " +
                $"DataDir='{_paths.DataDir}' HostUsername='{_config.HostUsername}' PreferLocalhost={_config.PreferLocalhostHost} " +
                $"AllowSwap={_config.AllowLiveHostSwap} HotReload={_config.AutoHotReloadClient} DebugSnapshots={_config.EnableDebugSnapshots}");
        }

        public override void OnStop()
        {
            API.Events.OnPlayerReady -= OnPlayerReady;
            API.Events.OnPlayerDisconnected -= OnPlayerDisconnected;

            try
            {
                _hotReloadTimer?.Dispose();
            }
            catch (Exception ex)
            {
                Logger?.Warning($"[GrandCoopV] Error disposing hot-reload timer: {ex.Message}");
            }
            _hotReloadTimer = null;
        }

        private void LoadOrCreateConfig()
        {
            var jsonOpts = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            };

            try
            {
                if (ServerDataMigration.MigrateConfigIfNeeded(_paths, out string migratedFrom))
                {
                    Logger?.Info($"[GrandCoopV] Migrated legacy config from '{migratedFrom}' -> '{_paths.ConfigPath}'");
                }

                if (File.Exists(_paths.ConfigPath))
                {
                    string raw = File.ReadAllText(_paths.ConfigPath);
                    var loaded = JsonSerializer.Deserialize<StoryCoopConfig>(raw, jsonOpts);
                    if (loaded != null)
                    {
                        _config = loaded;
                        _config.HostUsername ??= string.Empty;
                        _config.ClientDllName ??= string.Empty;
                        Logger?.Info($"[GrandCoopV] Loaded config from '{_paths.ConfigPath}'");
                        return;
                    }
                }

                _config = new StoryCoopConfig();
                ProfileStorage.WriteTextAtomically(_paths.ConfigPath, JsonSerializer.Serialize(_config, jsonOpts));
                Logger?.Info($"[GrandCoopV] Created default config at '{_paths.ConfigPath}'");
            }
            catch (Exception ex)
            {
                _config = new StoryCoopConfig();
                Logger?.Warning($"[GrandCoopV] Failed loading config '{_paths.ConfigPath}': {ex.Message} (using defaults)");
            }
        }

        private string ResolveExpectedClientDllPath()
        {
            if (string.IsNullOrEmpty(_paths.ClientResourceDir) || !Directory.Exists(_paths.ClientResourceDir))
                return null;

            if (!string.IsNullOrWhiteSpace(_config.ClientDllName))
            {
                string explicitPath = Path.Combine(_paths.ClientResourceDir, Path.GetFileName(_config.ClientDllName.Trim()));
                return File.Exists(explicitPath) ? explicitPath : null;
            }

            string canonicalName = $"GrandCoopV_Client_{CoopVersion.ClientDllSuffix}.dll";
            string canonicalPath = Path.Combine(_paths.ClientResourceDir, canonicalName);
            if (File.Exists(canonicalPath))
                return canonicalPath;

            // Single-DLL directory fallback only when exactly one DLL is present
            string[] dlls = Directory.GetFiles(_paths.ClientResourceDir, "*.dll");
            return dlls.Length == 1 ? dlls[0] : null;
        }

        private void InitClientHotReloadWatcher()
        {
            if (!_config.AutoHotReloadClient)
                return;

            string dllPath = ResolveExpectedClientDllPath();
            if (!string.IsNullOrEmpty(dllPath))
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(dllPath);
                    if (bytes.Length >= 4096)
                    {
                        string hash = ChunkReassembler.ComputeFullSha256Upper(bytes);
                        string name = Path.GetFileName(dllPath);
                        lock (_hotReloadLock)
                        {
                            _clientDllBytes = bytes;
                            _clientDllHash = hash;
                            _clientDllName = name;
                            _initialBootHash = hash;
                            _hasHotReloadedSinceBoot = false;
                        }
                        Logger?.Info($"[GrandCoopV] Hot-reload watching '{name}' ({bytes.Length} bytes, hash={hash})");
                    }
                }
                catch (Exception ex)
                {
                    Logger?.Warning($"[GrandCoopV] Failed reading client DLL '{dllPath}': {ex.Message}");
                }
            }
            else
            {
                Logger?.Warning($"[GrandCoopV] AutoHotReloadClient enabled, but no unambiguous client DLL found in '{_paths.ClientResourceDir}'");
            }

            _hotReloadTimer = new Timer(_ => _ = PollHotReloadAsync(), null, HotReloadPollMs, HotReloadPollMs);
        }

        private async Task PollHotReloadAsync()
        {
            if (!_config.AutoHotReloadClient) return;
            if (Interlocked.CompareExchange(ref _hotReloadPolling, 1, 0) != 0) return;

            try
            {
                string dllPath = ResolveExpectedClientDllPath();
                if (string.IsNullOrEmpty(dllPath)) return;

                byte[] bytes = await File.ReadAllBytesAsync(dllPath).ConfigureAwait(false);
                if (bytes.Length < 4096) return;
                string newHash = ChunkReassembler.ComputeFullSha256Upper(bytes);

                string prevHash;
                lock (_hotReloadLock) { prevHash = _clientDllHash; }
                if (string.Equals(newHash, prevHash, StringComparison.OrdinalIgnoreCase))
                    return;

                await Task.Delay(250).ConfigureAwait(false);
                byte[] stableBytes = await File.ReadAllBytesAsync(dllPath).ConfigureAwait(false);
                if (stableBytes.Length < 4096) return;
                string stableHash = ChunkReassembler.ComputeFullSha256Upper(stableBytes);
                if (!string.Equals(stableHash, newHash, StringComparison.OrdinalIgnoreCase))
                    return;

                string dllName = Path.GetFileName(dllPath);
                lock (_hotReloadLock)
                {
                    if (string.Equals(stableHash, _clientDllHash, StringComparison.OrdinalIgnoreCase))
                        return;
                    _clientDllBytes = stableBytes;
                    _clientDllHash = stableHash;
                    _clientDllName = dllName;
                    _hasHotReloadedSinceBoot = true;
                }

                List<Client> readyClients = GetReadyClients(exclude: null);
                Logger?.Info($"[GrandCoopV] Hot-reloaded client DLL '{dllName}' ({stableBytes.Length} bytes, hash={stableHash}) -> pushing to {readyClients.Count} player(s)");

                foreach (Client c in readyClients)
                {
                    await PushClientDllToClientAsync(c, stableBytes, stableHash, dllName).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Logger?.Warning($"[GrandCoopV] Hot-reload poll error: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _hotReloadPolling, 0);
            }
        }

        private async Task PushClientDllToClientAsync(Client client, byte[] dllBytes, string hash, string dllName)
        {
            if (client == null || dllBytes == null || dllBytes.Length == 0) return;

            int totalBytes = dllBytes.Length;
            int totalChunks = (totalBytes + HotReloadChunkSize - 1) / HotReloadChunkSize;
            for (int chunkIdx = 0; chunkIdx < totalChunks; chunkIdx++)
            {
                try
                {
                    int offset = chunkIdx * HotReloadChunkSize;
                    int len = Math.Min(HotReloadChunkSize, totalBytes - offset);
                    string b64Chunk = Convert.ToBase64String(dllBytes, offset, len);
                    client.SendCustomEvent(CoopEvents.ClientHotReload, hash, totalBytes, chunkIdx, totalChunks, b64Chunk, dllName);
                    if (totalChunks > 1 && chunkIdx + 1 < totalChunks)
                    {
                        await Task.Delay(10).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    Logger?.Warning($"[GrandCoopV] Failed pushing hot-reload chunk {chunkIdx + 1}/{totalChunks} to '{client.Username}': {ex.Message}");
                    return;
                }
            }
        }

        private static bool IsLocalhost(Client c)
        {
            if (c == null) return false;
            string ip = c.EndPoint?.Address?.ToString() ?? string.Empty;
            return ip == "127.0.0.1" || ip == "::1" || ip == "::ffff:127.0.0.1";
        }

        private HostElectionOptions BuildElectionOptions()
        {
            return new HostElectionOptions
            {
                ConfiguredHostUsername = _config.HostUsername,
                PreferLocalhostHost = _config.PreferLocalhostHost,
                AutoAssignFirstHost = _config.AutoAssignFirstHost
            };
        }

        private int? GetAuthoritativeClientId(Client target)
        {
            if (target == null) return null;
            foreach (var kv in API.GetAllClients())
            {
                if (ReferenceEquals(kv.Value, target))
                    return kv.Key;
            }
            return null;
        }

        private Client FindClientById(long clientId)
        {
            foreach (var kv in API.GetAllClients())
            {
                if (kv.Key == clientId)
                    return kv.Value;
            }
            return null;
        }

        private List<ConnectedPeerInfo> SnapshotReadyPeers(Client exclude = null)
        {
            var list = new List<ConnectedPeerInfo>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c == null || !c.IsReady || ReferenceEquals(c, exclude)) continue;
                list.Add(new ConnectedPeerInfo
                {
                    Id = kv.Key,
                    Username = c.Username ?? string.Empty,
                    IsLocalhost = IsLocalhost(c)
                });
            }
            list.Sort((a, b) => a.Id.CompareTo(b.Id));
            return list;
        }

        private List<Client> GetReadyClients(Client exclude)
        {
            var list = new List<Client>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c != null && c.IsReady && !ReferenceEquals(c, exclude))
                {
                    list.Add(c);
                }
            }
            return list;
        }

        private bool IsHostClient(Client c)
        {
            int? id = GetAuthoritativeClientId(c);
            if (!id.HasValue) return false;
            lock (_hostLock)
            {
                return _hostElection.CurrentHostId.HasValue && _hostElection.CurrentHostId.Value == id.Value;
            }
        }

        private List<Client> GetPartners()
        {
            long? hostId;
            lock (_hostLock) { hostId = _hostElection.CurrentHostId; }

            var partners = new List<Client>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c != null && c.IsReady && (!hostId.HasValue || kv.Key != hostId.Value))
                {
                    partners.Add(c);
                }
            }
            return partners;
        }

        private void BroadcastToOtherReadyClients(Client sender, int eventHash, params object[] args)
        {
            List<Client> others = GetReadyClients(exclude: sender);
            if (others.Count > 0)
            {
                API.SendCustomEvent(others, eventHash, args);
            }
        }

        private void BroadcastRolesLocked(long? hostId, bool announceSwap, Client fallbackClient = null)
        {
            _lastHostState = null;
            _lastWorldState = null;
            _lastHostOutfit = null;
            _walletEngine.Reset();

            int hostIdInt = hostId.HasValue ? unchecked((int)hostId.Value) : 0;
            var notified = new List<Client>();
            string hostName = "Host";

            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c == null || !c.IsReady) continue;
                bool isHost = hostId.HasValue && kv.Key == hostId.Value;
                if (isHost && !string.IsNullOrEmpty(c.Username)) hostName = c.Username;
                c.SendCustomEvent(CoopEvents.Role, isHost, hostIdInt);
                notified.Add(c);
            }

            if (fallbackClient != null && !notified.Contains(fallbackClient))
            {
                int? fId = GetAuthoritativeClientId(fallbackClient);
                bool isHost = hostId.HasValue && fId.HasValue && fId.Value == hostId.Value;
                if (isHost && !string.IsNullOrEmpty(fallbackClient.Username)) hostName = fallbackClient.Username;
                fallbackClient.SendCustomEvent(CoopEvents.Role, isHost, hostIdInt);
                notified.Add(fallbackClient);
            }

            if (announceSwap && hostId.HasValue && notified.Count > 0)
            {
                Logger?.Info($"[GrandCoopV] Host changed -> '{hostName}' (id={hostIdInt})");
                API.SendCustomEvent(notified, CoopEvents.CoopCmd, "HOST_CHANGED", hostName);
            }
        }

        private void SendCachedHostStateToPartner(Client client)
        {
            if (client == null) return;
            object[] hostState;
            object[] worldState;
            object[] hostOutfit;
            int walletBalance;

            lock (_hostLock)
            {
                hostState = _lastHostState;
                worldState = _lastWorldState;
                hostOutfit = _lastHostOutfit;
                walletBalance = _walletEngine.CurrentBalance;
            }

            if (hostState != null) client.SendCustomEvent(CoopEvents.HostState, hostState);
            if (worldState != null) client.SendCustomEvent(CoopEvents.WorldState, worldState);
            if (hostOutfit != null) client.SendCustomEvent(CoopEvents.OutfitSync, hostOutfit);
            if (walletBalance >= 0) client.SendCustomEvent(CoopEvents.CoopCmd, "WALLET_SYNC", walletBalance);
        }

        private void AssignRoleAndSync(Client client, string sourceTag, int clientProtoVer = 0, string clientHash = "")
        {
            int? clientId = GetAuthoritativeClientId(client);
            if (!clientId.HasValue) return;

            bool isHost;
            int hostIdInt;
            bool hostChanged;

            lock (_hostLock)
            {
                long? prevHost = _hostElection.CurrentHostId;
                List<ConnectedPeerInfo> peers = SnapshotReadyPeers();
                if (!peers.Any(p => p.Id == clientId.Value))
                {
                    peers.Add(new ConnectedPeerInfo
                    {
                        Id = clientId.Value,
                        Username = client.Username ?? string.Empty,
                        IsLocalhost = IsLocalhost(client)
                    });
                    peers.Sort((a, b) => a.Id.CompareTo(b.Id));
                }

                _hostElection.TryElectHost(peers, BuildElectionOptions(), out long elected);
                long? curHost = _hostElection.CurrentHostId;
                hostChanged = curHost != prevHost;
                isHost = curHost.HasValue && curHost.Value == clientId.Value;
                hostIdInt = curHost.HasValue ? unchecked((int)curHost.Value) : 0;

                if (hostChanged)
                {
                    BroadcastRolesLocked(curHost, announceSwap: prevHost.HasValue, fallbackClient: client);
                }
            }

            string verDesc = clientProtoVer > 0 ? $" proto={clientProtoVer}" : string.Empty;
            string hashDesc = !string.IsNullOrEmpty(clientHash) ? $" hash={clientHash}" : string.Empty;
            Logger?.Info($"[GrandCoopV] {sourceTag} '{client.Username}'{verDesc}{hashDesc} -> role={(isHost ? "HOST" : "PARTNER")} (hostId={hostIdInt})");

            if (!hostChanged)
            {
                client.SendCustomEvent(CoopEvents.Role, isHost, hostIdInt);
            }
            if (!isHost)
            {
                SendCachedHostStateToPartner(client);
            }
        }

        private void OnPlayerReady(object sender, Client client)
        {
            if (client == null) return;
            AssignRoleAndSync(client, "Player ready");
        }

        private void OnPlayerDisconnected(object sender, Client client)
        {
            if (client == null) return;
            int? clientId = GetAuthoritativeClientId(client);
            if (!clientId.HasValue) return;

            lock (_hostLock)
            {
                List<ConnectedPeerInfo> remaining = SnapshotReadyPeers(exclude: client);
                if (_hostElection.OnPeerDisconnected(clientId.Value, remaining, BuildElectionOptions(), out long? newHostId))
                {
                    Logger?.Info($"[GrandCoopV] Host '{client.Username}' disconnected.");
                    BroadcastRolesLocked(newHostId, announceSwap: newHostId.HasValue);
                }
            }
        }

        private void OnHostSwap(CustomEventReceivedArgs e)
        {
            if (e?.Client == null) return;
            if (!_config.AllowLiveHostSwap)
            {
                e.Client.SendCustomEvent(CoopEvents.CoopCmd, "HOST_SWAP_MSG", "Live Host Swap is disabled in server config.");
                return;
            }

            int? requesterId = GetAuthoritativeClientId(e.Client);
            if (!requesterId.HasValue) return;

            string action = "CLAIM";
            if (SafeArgs.TryGetString(e.Args, 0, out string raw, 32) && !string.IsNullOrWhiteSpace(raw))
            {
                action = raw.Trim().ToUpperInvariant();
            }

            lock (_hostLock)
            {
                List<ConnectedPeerInfo> peers = SnapshotReadyPeers();
                if (action == "CLAIM")
                {
                    if (_hostElection.CurrentHostId.HasValue && _hostElection.CurrentHostId.Value == requesterId.Value)
                    {
                        e.Client.SendCustomEvent(CoopEvents.Role, true, requesterId.Value);
                        e.Client.SendCustomEvent(CoopEvents.CoopCmd, "HOST_SWAP_MSG", "You are already the Mission Host.");
                        return;
                    }
                    if (_hostElection.ClaimHost(requesterId.Value, peers))
                    {
                        BroadcastRolesLocked(_hostElection.CurrentHostId, announceSwap: true);
                    }
                }
                else if (action == "PASS")
                {
                    if (!_hostElection.CurrentHostId.HasValue || _hostElection.CurrentHostId.Value != requesterId.Value)
                    {
                        e.Client.SendCustomEvent(CoopEvents.CoopCmd, "HOST_SWAP_MSG", "Only the current Host can pass the Host role.");
                        return;
                    }
                    if (_hostElection.PassHostToNext(requesterId.Value, peers, out long _))
                    {
                        BroadcastRolesLocked(_hostElection.CurrentHostId, announceSwap: true);
                    }
                    else
                    {
                        e.Client.SendCustomEvent(CoopEvents.CoopCmd, "HOST_SWAP_MSG", "No other ready players connected to receive Host.");
                    }
                }
            }
        }

        private void OnHostState(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e?.Client)) return;
            if (!HostStateMessage.TryDecode(e.Args, out HostStateMessage msg))
            {
                Logger?.Warning($"[GrandCoopV] Dropped malformed HostState from '{e.Client.Username}'");
                return;
            }

            object[] encoded = msg.Encode();
            bool walletChanged = false;
            int walletBalance = -1;
            lock (_hostLock)
            {
                _lastHostState = encoded;
                if (msg.Money >= 0)
                {
                    walletChanged = _walletEngine.SyncHostBalance(msg.Money);
                    walletBalance = _walletEngine.CurrentBalance;
                }
            }

            var partners = GetPartners();
            if (partners.Count > 0)
            {
                API.SendCustomEvent(partners, CoopEvents.HostState, encoded);
                if (walletChanged && walletBalance >= 0)
                {
                    API.SendCustomEvent(partners, CoopEvents.CoopCmd, "WALLET_SYNC", walletBalance);
                }
            }
        }

        private void OnBuddyWanted(CustomEventReceivedArgs e)
        {
            if (e?.Client == null || IsHostClient(e.Client)) return;
            if (!BuddyWantedMessage.TryDecode(e.Args, out BuddyWantedMessage msg)) return;

            long? hostId;
            lock (_hostLock) { hostId = _hostElection.CurrentHostId; }
            Client host = hostId.HasValue ? FindClientById(hostId.Value) : null;
            host?.SendCustomEvent(CoopEvents.BuddyWanted, msg.Encode());
        }

        private void OnDialogueStart(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e?.Client)) return;
            if (!DialogueStartMessage.TryDecode(e.Args, out DialogueStartMessage msg)) return;
            var partners = GetPartners();
            if (partners.Count > 0) API.SendCustomEvent(partners, CoopEvents.DialogueStart, msg.Encode());
        }

        private void OnDialogueStop(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e?.Client)) return;
            var partners = GetPartners();
            if (partners.Count > 0) API.SendCustomEvent(partners, CoopEvents.DialogueStop);
        }

        private void OnCutsceneStart(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e?.Client) || !CutsceneStartMessage.TryDecode(e.Args, out CutsceneStartMessage msg)) return;
            Logger?.Info($"[GrandCoopV] Cutscene sync -> '{msg.CutsceneName}'");
            var partners = GetPartners();
            if (partners.Count > 0) API.SendCustomEvent(partners, CoopEvents.CutsceneStart, msg.Encode());
        }

        private void OnCutsceneStop(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e?.Client)) return;
            var partners = GetPartners();
            if (partners.Count == 0) return;

            CutsceneStopMessage msg = CutsceneStopMessage.Decode(e.Args);
            if (msg.HasCoords)
                API.SendCustomEvent(partners, CoopEvents.CutsceneStop, msg.X, msg.Y, msg.Z, msg.HostInVehicle, msg.HostVehSyncId, msg.FreeSeatIdx);
            else
                API.SendCustomEvent(partners, CoopEvents.CutsceneStop);
        }

        private void OnDebugLog(CustomEventReceivedArgs e)
        {
            if (!_config.DebugTelemetry || e?.Client == null) return;
            if (!SafeArgs.TryGetString(e.Args, 0, out string msg, 1024)) return;
            string role = IsHostClient(e.Client) ? "HOST" : "PARTNER";
            Logger?.Info($"[TELEM:{role}:{e.Client.Username}] {msg}");
        }

        private void OnClientHello(CustomEventReceivedArgs e)
        {
            if (e?.Client == null) return;

            ClientHelloMessage.TryDecode(e.Args, out ClientHelloMessage hello);
            int clientProtoVer = hello.ProtocolVersion;
            string clientHash = hello.ClientHash;

            if (clientProtoVer > 0 && clientProtoVer != CoopVersion.ProtocolVersion)
            {
                Logger?.Warning(
                    $"[GrandCoopV] Rejected mismatched client '{e.Client.Username}': client proto={clientProtoVer}, server proto={CoopVersion.ProtocolVersion} (v{CoopVersion.DisplayVersion})");
                e.Client.SendCustomEvent(CoopEvents.CoopCmd, "PROTOCOL_MISMATCH", CoopVersion.ProtocolVersion, clientProtoVer);
                return;
            }

            AssignRoleAndSync(e.Client, "Client HELLO", clientProtoVer, clientHash);

            if (!_config.AutoHotReloadClient) return;

            byte[] pushBytes = null;
            string pushHash = string.Empty;
            string pushName = string.Empty;
            lock (_hotReloadLock)
            {
                bool hasBoot = string.IsNullOrEmpty(clientHash) &&
                               string.Equals(_clientDllHash, _initialBootHash, StringComparison.OrdinalIgnoreCase);
                if (_hasHotReloadedSinceBoot &&
                    _clientDllBytes != null &&
                    !string.IsNullOrEmpty(_clientDllHash) &&
                    !hasBoot &&
                    !string.Equals(clientHash, _clientDllHash, StringComparison.OrdinalIgnoreCase))
                {
                    pushBytes = _clientDllBytes;
                    pushHash = _clientDllHash;
                    pushName = _clientDllName;
                }
            }

            if (pushBytes != null)
            {
                Client target = e.Client;
                Logger?.Info($"[GrandCoopV] Pushing hot-reloaded client ({pushHash}) to '{target.Username}'");
                _ = Task.Run(() => PushClientDllToClientAsync(target, pushBytes, pushHash, pushName));
            }
        }

        private void OnWorldState(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e?.Client)) return;
            if (!WorldStateMessage.TryDecode(e.Args, out WorldStateMessage msg)) return;
            object[] encoded = msg.Encode();
            lock (_hostLock) { _lastWorldState = encoded; }

            var partners = GetPartners();
            if (partners.Count > 0) API.SendCustomEvent(partners, CoopEvents.WorldState, encoded);
        }

        private void OnMeleeSwing(CustomEventReceivedArgs e)
        {
            if (e?.Client == null || e.Args == null || e.Args.Length < 2) return;
            int? senderId = GetAuthoritativeClientId(e.Client);
            if (!senderId.HasValue) return;
            if (!SafeArgs.TryGetString(e.Args, 1, out string anim, 96)) return;
            SafeArgs.TryGetInt(e.Args, 2, out int heavy, 0, 1);

            BroadcastToOtherReadyClients(e.Client, CoopEvents.MeleeSwing, senderId.Value, anim, heavy);
        }

        private void OnVehDamage(CustomEventReceivedArgs e)
        {
            if (e?.Client == null) return;
            if (!VehDamageMessage.TryDecode(e.Args, out VehDamageMessage msg))
            {
                Logger?.Warning($"[GrandCoopV] Dropped malformed VehDamage event from '{e.Client.Username}'");
                return;
            }
            BroadcastToOtherReadyClients(e.Client, CoopEvents.VehDamage, msg.Encode());
        }

        private void OnOutfitSync(CustomEventReceivedArgs e)
        {
            if (e?.Client == null) return;
            int? senderId = GetAuthoritativeClientId(e.Client);
            if (!senderId.HasValue) return;
            if (!OutfitSyncMessage.TryDecode(e.Args, out OutfitSyncMessage msg))
            {
                Logger?.Warning($"[GrandCoopV] Dropped malformed OutfitSync event from '{e.Client.Username}'");
                return;
            }

            bool isHost = IsHostClient(e.Client);
            object[] stamped = msg.WithAuthoritativeSender(senderId.Value, isHost).Encode();
            if (isHost)
            {
                lock (_hostLock) { _lastHostOutfit = stamped; }
            }
            BroadcastToOtherReadyClients(e.Client, CoopEvents.OutfitSync, stamped);
        }

        private void OnFlashlightSync(CustomEventReceivedArgs e)
        {
            if (e?.Client == null) return;
            int? senderId = GetAuthoritativeClientId(e.Client);
            if (!senderId.HasValue) return;
            if (!FlashlightSyncMessage.TryDecode(e.Args, out FlashlightSyncMessage msg)) return;

            object[] stamped = msg.WithAuthoritativeSender(senderId.Value).Encode();
            BroadcastToOtherReadyClients(e.Client, CoopEvents.FlashlightSync, stamped);
        }

        private void OnCoopCmd(CustomEventReceivedArgs e)
        {
            if (e?.Client == null || !SafeArgs.TryGetString(e.Args, 0, out string cmd, 160)) return;

            bool senderIsHost = IsHostClient(e.Client);
            CommandRoute route = CommandPermissions.Authorize(cmd, senderIsHost, _config.EnableDebugSnapshots);
            if (route == CommandRoute.Reject)
            {
                Logger?.Warning($"[GrandCoopV] Rejected unauthorized command '{cmd}' from '{e.Client.Username}' (isHost={senderIsHost})");
                e.Client.SendCustomEvent(CoopEvents.CoopCmd, "CMD_REJECTED", cmd, senderIsHost ? "Command not permitted for Host." : "Host-only command.");
                return;
            }

            if (route == CommandRoute.ServerLogOnly)
            {
                if (_config.DebugTelemetry)
                {
                    Logger?.Info($"[GrandCoopV] {cmd} from '{e.Client.Username}'");
                }
                return;
            }

            int? senderId = GetAuthoritativeClientId(e.Client);
            if (!senderId.HasValue) return;

            if (route == CommandRoute.ServerHandled)
            {
                if (cmd == "WALLET_SPEND")
                {
                    int requestId = 0;
                    int price;
                    if (e.Args.Length >= 3)
                    {
                        if (!SafeArgs.TryGetInt(e.Args, 1, out requestId, 1, 1000000) ||
                            !SafeArgs.TryGetInt(e.Args, 2, out price, 1, 50000000))
                        {
                            e.Client.SendCustomEvent(CoopEvents.CoopCmd, "WALLET_SPEND_DENIED", requestId, Math.Max(0, _walletEngine.CurrentBalance), "Invalid purchase request.");
                            return;
                        }
                    }
                    else if (!SafeArgs.TryGetInt(e.Args, 1, out price, 1, 50000000))
                    {
                        e.Client.SendCustomEvent(CoopEvents.CoopCmd, "CMD_REJECTED", cmd, "Invalid purchase amount.");
                        return;
                    }

                    bool ok;
                    int balance;
                    lock (_hostLock)
                    {
                        ok = _walletEngine.TrySpend(price, out balance);
                    }
                    if (!ok)
                    {
                        e.Client.SendCustomEvent(CoopEvents.CoopCmd, "WALLET_SPEND_DENIED", requestId, balance, "Insufficient shared co-op wallet funds.");
                        e.Client.SendCustomEvent(CoopEvents.CoopCmd, "WALLET_SYNC", balance);
                        return;
                    }
                    e.Client.SendCustomEvent(CoopEvents.CoopCmd, "WALLET_SPEND_OK", requestId, balance);
                    var partners = GetPartners();
                    if (partners.Count > 0)
                    {
                        API.SendCustomEvent(partners, CoopEvents.CoopCmd, "WALLET_SYNC", balance);
                    }
                }
                return;
            }

            if (route == CommandRoute.PartnerToHost)
            {
                SafeArgs.TryGetInt(e.Args, 1, out int forceW, 0, 1);
                long? hostId;
                lock (_hostLock) { hostId = _hostElection.CurrentHostId; }
                Client host = hostId.HasValue ? FindClientById(hostId.Value) : null;
                if (host != null && !ReferenceEquals(host, e.Client))
                {
                    host.SendCustomEvent(CoopEvents.CoopCmd, cmd, forceW, senderId.Value);
                }
                return;
            }

            object[] payload = e.Args;
            if (CommandPermissions.OverwritesSenderIdAtArg1(cmd))
            {
                if (e.Args.Length >= 2)
                {
                    payload = (object[])e.Args.Clone();
                    payload[1] = senderId.Value;
                }
                else
                {
                    payload = new object[] { cmd, senderId.Value };
                }
            }

            if (route == CommandRoute.HostToPartners)
            {
                var partners = GetPartners();
                if (partners.Count > 0) API.SendCustomEvent(partners, CoopEvents.CoopCmd, payload);
                return;
            }

            BroadcastToOtherReadyClients(e.Client, CoopEvents.CoopCmd, payload);
        }

        private void OnSnapshotChunk(CustomEventReceivedArgs e)
        {
            if (!_config.EnableDebugSnapshots || e?.Client == null || e.Args == null || e.Args.Length < 6)
                return;

            if (!SafeArgs.TryGetString(e.Args, 0, out string rawTag, 64)) return;
            if (!SafeArgs.TryGetInt(e.Args, 1, out int seqIdx, 0, 39)) return;
            if (!SafeArgs.TryGetInt(e.Args, 2, out int totalChunks, 0, 40)) return;
            if (!SafeArgs.TryGetString(e.Args, 3, out string chunkB64, 32 * 1024)) return;
            if (!SafeArgs.TryGetString(e.Args, 4, out string stateText, 16 * 1024)) return;
            if (!SafeArgs.TryGetBool(e.Args, 5, out bool hasImage)) return;

            string tag = ProfileStorage.SanitizeSlug(rawTag);
            string role = IsHostClient(e.Client) ? "HOST" : "PARTNER";
            string safeUser = ProfileStorage.SanitizeSlug(e.Client.Username ?? "player");
            string snapDir = Path.Combine(_paths.DataDir, "debug-snapshots");

            try
            {
                Directory.CreateDirectory(snapDir);
                if (!hasImage || totalChunks == 0)
                {
                    ProfileStorage.WriteTextAtomically(Path.Combine(snapDir, $"{tag}_{role}_{safeUser}.txt"), stateText);
                    EnforceSnapshotRetention(snapDir);
                    return;
                }

                byte[] chunkBytes = Convert.FromBase64String(chunkB64);
                string key = $"{tag}|{safeUser}|{role}";
                byte[] completed = null;
                string completedState = string.Empty;

                lock (_snapshotLock)
                {
                    if (seqIdx == 0 && !string.IsNullOrEmpty(stateText))
                    {
                        _snapshotStateText[key] = stateText;
                    }
                    if (_snapshotReassembler.AddChunk(key, 0, seqIdx, totalChunks, chunkBytes, string.Empty, DateTime.UtcNow, out completed))
                    {
                        _snapshotStateText.TryGetValue(key, out completedState);
                        _snapshotStateText.Remove(key);
                    }
                }

                if (completed != null && completed.Length > 0)
                {
                    string baseName = $"{tag}_{role}_{safeUser}";
                    File.WriteAllBytes(Path.Combine(snapDir, baseName + ".jpg"), completed);
                    if (!string.IsNullOrEmpty(completedState))
                    {
                        ProfileStorage.WriteTextAtomically(Path.Combine(snapDir, baseName + ".txt"), completedState);
                    }
                    EnforceSnapshotRetention(snapDir);
                    Logger?.Info($"[GrandCoopV] Saved debug snapshot '{baseName}.jpg' ({completed.Length / 1024} KB)");
                }
            }
            catch (Exception ex)
            {
                Logger?.Warning($"[GrandCoopV] Snapshot write failed: {ex.Message}");
            }
        }

        private void EnforceSnapshotRetention(string snapDir)
        {
            var files = new DirectoryInfo(snapDir).GetFiles()
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToArray();
            for (int i = MaxStoredSnapshotFiles; i < files.Length; i++)
            {
                try
                {
                    files[i].Delete();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Logger?.Warning($"[GrandCoopV] Could not prune old snapshot '{files[i].Name}': {ex.Message}");
                }
            }
        }
    }
}
