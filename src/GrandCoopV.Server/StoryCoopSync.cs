using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using RageCoop.Server;
using RageCoop.Server.Scripting;

namespace StoryCoopSync
{
    public class StoryCoopConfig
    {
        public string HostUsername { get; set; } = "";
        public bool PreferLocalhostHost { get; set; } = true;
        public bool AutoAssignFirstHost { get; set; } = true;
        public bool AllowLiveHostSwap { get; set; } = true;
        public bool AutoHotReloadClient { get; set; } = true;
        public bool DebugTelemetry { get; set; } = false;
    }

    public class StoryCoopSyncServer : ServerScript
    {
        private const int EVT_ROLE = 0x53430001;
        private const int EVT_HOST_STATE = 0x53430002;
        private const int EVT_BUDDY_WANTED = 0x53430003;
        private const int EVT_DIALOGUE_START = 0x53430004;
        private const int EVT_DIALOGUE_STOP = 0x53430005;
        private const int EVT_CUTSCENE_START = 0x53430006;
        private const int EVT_CUTSCENE_STOP = 0x53430007;
        private const int EVT_DEBUG_LOG = 0x53430008;
        private const int EVT_HELLO = 0x53430009;
        private const int EVT_COOP_CMD = 0x5343000A;
        private const int EVT_WORLD_STATE = 0x5343000B;
        private const int EVT_MELEE_SWING = 0x5343000C;
        private const int EVT_VEH_DAMAGE = 0x5343000D;
        private const int EVT_OUTFIT_SYNC = 0x5343000E;
        private const int EVT_HOST_SWAP = 0x5343000F;
        private const int EVT_FLASHLIGHT_SYNC = 0x53430014;
        private const int EVT_CLIENT_HOTRELOAD = 0x53430016;
        private const int EVT_SNAPSHOT_CHUNK = 0x53430017;

        private sealed class PendingSnapshotUpload
        {
            public string Tag = "";
            public string Role = "";
            public string SafeUser = "";
            public int TotalChunks = 0;
            public string[] Chunks = Array.Empty<string>();
            public int ReceivedChunks = 0;
            public string StateText = "";
            public DateTime CreatedAt = DateTime.UtcNow;
        }
        private readonly Dictionary<string, PendingSnapshotUpload> _pendingSnapshots = new Dictionary<string, PendingSnapshotUpload>();
        private readonly object _snapshotLock = new object();

        private const int HOTRELOAD_CHUNK_SIZE = 24 * 1024;
        private const int HOTRELOAD_POLL_MS = 2000;

        private readonly object _hostLock = new object();
        private StoryCoopConfig _config = new StoryCoopConfig();
        private long? _currentHostId = null;
        private Client _currentHostClient = null;
        private bool _hostExplicitlySwapped = false;

        private object[] _lastHostState = null;
        private object[] _lastWorldState = null;
        private object[] _lastHostOutfit = null;

        // Live client DLL hot-reload state
        private readonly object _hotReloadLock = new object();
        private string _clientResourceDir = "";
        private byte[] _clientDllBytes = null;
        private string _clientDllHash = "";
        private string _clientDllName = "";
        private string _initialBootHash = "";
        private bool _hasHotReloadedSinceBoot = false;
        private Timer _hotReloadTimer = null;
        private int _hotReloadPolling = 0;

        public override void OnStart()
        {
            LoadOrCreateConfig();

            API.Events.OnPlayerReady += OnPlayerReady;
            API.Events.OnPlayerDisconnected += OnPlayerDisconnected;
            API.RegisterCustomEventHandler(EVT_HOST_STATE, OnHostState);
            API.RegisterCustomEventHandler(EVT_BUDDY_WANTED, OnBuddyWanted);
            API.RegisterCustomEventHandler(EVT_DIALOGUE_START, OnDialogueStart);
            API.RegisterCustomEventHandler(EVT_DIALOGUE_STOP, OnDialogueStop);
            API.RegisterCustomEventHandler(EVT_CUTSCENE_START, OnCutsceneStart);
            API.RegisterCustomEventHandler(EVT_CUTSCENE_STOP, OnCutsceneStop);
            API.RegisterCustomEventHandler(EVT_DEBUG_LOG, OnDebugLog);
            API.RegisterCustomEventHandler(EVT_HELLO, OnClientHello);
            API.RegisterCustomEventHandler(EVT_COOP_CMD, OnCoopCmd);
            API.RegisterCustomEventHandler(EVT_WORLD_STATE, OnWorldState);
            API.RegisterCustomEventHandler(EVT_MELEE_SWING, OnMeleeSwing);
            API.RegisterCustomEventHandler(EVT_VEH_DAMAGE, OnVehDamage);
            API.RegisterCustomEventHandler(EVT_OUTFIT_SYNC, OnOutfitSync);
            API.RegisterCustomEventHandler(EVT_HOST_SWAP, OnHostSwap);
            API.RegisterCustomEventHandler(EVT_FLASHLIGHT_SYNC, OnFlashlightSync);
            API.RegisterCustomEventHandler(EVT_SNAPSHOT_CHUNK, OnSnapshotChunk);

            InitClientHotReloadWatcher();

            Logger?.Info(
                $"[StoryCoopSync] v5.0 Server active (Live Hot-Reload + Live Host Swap + Multi-Player + Sync Stabilizer + Smooth Transitions) | " +
                $"HostUsername='{_config.HostUsername}' PreferLocalhost={_config.PreferLocalhostHost} " +
                $"AutoAssign={_config.AutoAssignFirstHost} AllowSwap={_config.AllowLiveHostSwap} " +
                $"AutoHotReload={_config.AutoHotReloadClient} DebugTelemetry={_config.DebugTelemetry}"
            );
        }

        public override void OnStop()
        {
            API.Events.OnPlayerReady -= OnPlayerReady;
            API.Events.OnPlayerDisconnected -= OnPlayerDisconnected;

            try { _hotReloadTimer?.Dispose(); } catch { }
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

            string configPath = ResolveConfigPath();
            try
            {
                if (File.Exists(configPath))
                {
                    string raw = File.ReadAllText(configPath);
                    var loaded = JsonSerializer.Deserialize<StoryCoopConfig>(raw, jsonOpts);
                    if (loaded != null)
                    {
                        _config = loaded;
                        _config.HostUsername ??= "";
                        Logger?.Info($"[StoryCoopSync] Loaded config from '{configPath}'");
                        return;
                    }
                }

                _config = new StoryCoopConfig();
                string dir = Path.GetDirectoryName(configPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(configPath, JsonSerializer.Serialize(_config, jsonOpts));
                Logger?.Info($"[StoryCoopSync] Created default config at '{configPath}'");
            }
            catch (Exception ex)
            {
                _config = new StoryCoopConfig();
                Logger?.Warning($"[StoryCoopSync] Failed to load/save config at '{configPath}': {ex.Message} (using defaults)");
            }
        }

        private string ResolveConfigPath()
        {
            const string fileName = "StoryCoopConfig.json";
            string resName = !string.IsNullOrEmpty(CurrentResource?.Name) ? CurrentResource.Name : "StoryCoopSync";
            string asmDir = "";
            try
            {
                string loc = typeof(StoryCoopSyncServer).Assembly.Location;
                if (!string.IsNullOrEmpty(loc)) asmDir = Path.GetDirectoryName(loc) ?? "";
            }
            catch { }

            string resourceDir = !string.IsNullOrEmpty(asmDir) && Directory.Exists(asmDir)
                ? asmDir
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "Server", resName);
            string dataDir = CurrentResource?.DataFolder ?? "";

            string resourcePath = Path.Combine(resourceDir, fileName);
            if (File.Exists(resourcePath)) return resourcePath;

            if (!string.IsNullOrEmpty(dataDir))
            {
                string dataPath = Path.Combine(dataDir, fileName);
                if (File.Exists(dataPath)) return dataPath;
            }

            if (Directory.Exists(resourceDir)) return resourcePath;
            if (!string.IsNullOrEmpty(dataDir)) return Path.Combine(dataDir, fileName);
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fileName);
        }

        private string ResolveClientResourceDir()
        {
            string resName = !string.IsNullOrEmpty(CurrentResource?.Name) ? CurrentResource.Name : "StoryCoopSync";
            string primary = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "Client", resName);
            if (Directory.Exists(primary)) return primary;

            try
            {
                string loc = typeof(StoryCoopSyncServer).Assembly.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    string asmDir = Path.GetDirectoryName(loc) ?? "";
                    if (!string.IsNullOrEmpty(asmDir))
                    {
                        string fromAsm = Path.GetFullPath(Path.Combine(asmDir, "..", "..", "Client", resName));
                        if (Directory.Exists(fromAsm)) return fromAsm;
                    }
                }
            }
            catch { }

            string fromCwd = Path.Combine(Directory.GetCurrentDirectory(), "Resources", "Client", resName);
            if (Directory.Exists(fromCwd)) return fromCwd;

            return primary;
        }

        private static string FindNewestClientDll(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
            string bestPath = null;
            DateTime bestTime = DateTime.MinValue;
            try
            {
                foreach (string file in Directory.GetFiles(dir, "*.dll"))
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        if (!fi.Exists || fi.Length < 4096) continue;
                        DateTime wt = fi.LastWriteTimeUtc;
                        if (bestPath == null || wt > bestTime)
                        {
                            bestPath = file;
                            bestTime = wt;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return bestPath;
        }

        private static string ComputeShortSha256(byte[] data)
        {
            byte[] digest = SHA256.HashData(data);
            return Convert.ToHexString(digest).Substring(0, 16);
        }

        private void InitClientHotReloadWatcher()
        {
            _clientResourceDir = ResolveClientResourceDir();
            string dllPath = FindNewestClientDll(_clientResourceDir);
            if (!string.IsNullOrEmpty(dllPath))
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(dllPath);
                    if (bytes.Length >= 4096)
                    {
                        string hash = ComputeShortSha256(bytes);
                        string name = Path.GetFileName(dllPath);
                        lock (_hotReloadLock)
                        {
                            _clientDllBytes = bytes;
                            _clientDllHash = hash;
                            _clientDllName = name;
                            _initialBootHash = hash;
                            _hasHotReloadedSinceBoot = false;
                        }
                        Logger?.Info($"[StoryCoopSync] Watching client DLL '{name}' ({bytes.Length} bytes, hash={hash}) in '{_clientResourceDir}'");
                    }
                }
                catch (Exception ex)
                {
                    Logger?.Warning($"[StoryCoopSync] Failed reading initial client DLL '{dllPath}': {ex.Message}");
                }
            }
            else
            {
                Logger?.Info($"[StoryCoopSync] Watching client folder '{_clientResourceDir}' (no client DLL found yet)");
            }

            if (_config.AutoHotReloadClient)
            {
                _hotReloadTimer = new Timer(OnHotReloadTimerTick, null, HOTRELOAD_POLL_MS, HOTRELOAD_POLL_MS);
            }
        }

        private void OnHotReloadTimerTick(object state)
        {
            if (!_config.AutoHotReloadClient) return;
            if (Interlocked.CompareExchange(ref _hotReloadPolling, 1, 0) != 0) return;

            try
            {
                string dllPath = FindNewestClientDll(_clientResourceDir);
                if (string.IsNullOrEmpty(dllPath)) return;

                byte[] bytes;
                try
                {
                    var fi = new FileInfo(dllPath);
                    if (!fi.Exists || fi.Length < 4096) return;
                    bytes = File.ReadAllBytes(dllPath);
                }
                catch
                {
                    return;
                }

                if (bytes.Length < 4096) return;
                string newHash = ComputeShortSha256(bytes);

                string prevHash;
                lock (_hotReloadLock) { prevHash = _clientDllHash; }
                if (string.Equals(newHash, prevHash, StringComparison.OrdinalIgnoreCase))
                    return;

                // Wait briefly and re-verify file stability to avoid reading a half-written copy
                long firstLen = bytes.Length;
                Thread.Sleep(250);
                try
                {
                    var fi2 = new FileInfo(dllPath);
                    if (!fi2.Exists || fi2.Length < 4096) return;
                    if (fi2.Length != firstLen)
                    {
                        bytes = File.ReadAllBytes(dllPath);
                        if (bytes.Length < 4096) return;
                        newHash = ComputeShortSha256(bytes);
                    }
                    else
                    {
                        byte[] verifyBytes = File.ReadAllBytes(dllPath);
                        if (verifyBytes.Length != firstLen)
                        {
                            bytes = verifyBytes;
                            newHash = ComputeShortSha256(bytes);
                        }
                    }
                }
                catch
                {
                    return;
                }

                string dllName = Path.GetFileName(dllPath);
                lock (_hotReloadLock)
                {
                    if (string.Equals(newHash, _clientDllHash, StringComparison.OrdinalIgnoreCase))
                        return;

                    _clientDllBytes = bytes;
                    _clientDllHash = newHash;
                    _clientDllName = dllName;
                    _hasHotReloadedSinceBoot = true;
                }

                var readyClients = new List<Client>();
                foreach (var kv in API.GetAllClients())
                {
                    Client c = kv.Value;
                    if (c != null && c.IsReady)
                    {
                        readyClients.Add(c);
                    }
                }

                Logger?.Info(
                    $"[StoryCoopSync] Hot-reloaded client DLL '{dllName}' ({bytes.Length} bytes, hash={newHash}) -> pushing to {readyClients.Count} connected player(s)"
                );

                foreach (Client c in readyClients)
                {
                    PushClientDllToClient(c, bytes, newHash, dllName);
                }
            }
            catch (Exception ex)
            {
                Logger?.Warning($"[StoryCoopSync] Hot-reload poll error: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _hotReloadPolling, 0);
            }
        }

        private void PushClientDllToClient(Client client, byte[] dllBytes, string hash, string dllName)
        {
            if (client == null || dllBytes == null || dllBytes.Length == 0) return;

            int totalBytes = dllBytes.Length;
            int totalChunks = (totalBytes + HOTRELOAD_CHUNK_SIZE - 1) / HOTRELOAD_CHUNK_SIZE;
            for (int chunkIdx = 0; chunkIdx < totalChunks; chunkIdx++)
            {
                try
                {
                    int offset = chunkIdx * HOTRELOAD_CHUNK_SIZE;
                    int len = Math.Min(HOTRELOAD_CHUNK_SIZE, totalBytes - offset);
                    string b64Chunk = Convert.ToBase64String(dllBytes, offset, len);
                    client.SendCustomEvent(EVT_CLIENT_HOTRELOAD, hash, totalBytes, chunkIdx, totalChunks, b64Chunk, dllName);
                    if (totalChunks > 1 && chunkIdx + 1 < totalChunks)
                    {
                        Thread.Sleep(10);
                    }
                }
                catch (Exception ex)
                {
                    Logger?.Warning($"[StoryCoopSync] Failed pushing hot-reload chunk {chunkIdx + 1}/{totalChunks} to '{client.Username}': {ex.Message}");
                    return;
                }
            }
        }

        private static bool IsLocalhost(Client c)
        {
            if (c == null) return false;
            string ip = c.EndPoint?.Address?.ToString() ?? "";
            return ip == "127.0.0.1" || ip == "::1" || ip == "::ffff:127.0.0.1";
        }

        private bool MatchesConfiguredHostUsername(Client c)
        {
            if (c == null || string.IsNullOrWhiteSpace(_config.HostUsername) || string.IsNullOrEmpty(c.Username))
                return false;
            return c.Username.Equals(_config.HostUsername.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private long? GetClientId(Client c)
        {
            if (c == null) return null;
            foreach (var kv in API.GetAllClients())
            {
                if (ReferenceEquals(kv.Value, c))
                    return kv.Key;
            }
            return null;
        }

        private List<KeyValuePair<int, Client>> GetSortedReadyClients(Client exclude = null)
        {
            var list = new List<KeyValuePair<int, Client>>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c != null && c.IsReady && !ReferenceEquals(c, exclude))
                {
                    list.Add(kv);
                }
            }
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            return list;
        }

        private void EnsureValidCurrentHostLocked()
        {
            if (_currentHostClient == null && !_currentHostId.HasValue)
                return;

            foreach (var kv in API.GetAllClients())
            {
                if (kv.Value != null &&
                    (ReferenceEquals(kv.Value, _currentHostClient) || (_currentHostId.HasValue && kv.Key == _currentHostId.Value)))
                {
                    _currentHostClient = kv.Value;
                    _currentHostId = kv.Key;
                    return;
                }
            }

            _currentHostClient = null;
            _currentHostId = null;
        }

        private bool IsHostClient(Client c)
        {
            if (c == null) return false;
            lock (_hostLock)
            {
                if (_currentHostClient != null && ReferenceEquals(c, _currentHostClient))
                    return true;
                if (_currentHostId.HasValue)
                {
                    long? cid = GetClientId(c);
                    if (cid.HasValue && cid.Value == _currentHostId.Value)
                        return true;
                }
                return false;
            }
        }

        private int GetCurrentHostIdOrZero()
        {
            lock (_hostLock)
            {
                EnsureValidCurrentHostLocked();
                return _currentHostId.HasValue ? (int)_currentHostId.Value : 0;
            }
        }

        private Client PickBestEligibleHostLocked(Client exclude = null)
        {
            var ready = GetSortedReadyClients(exclude);
            if (ready.Count == 0) return null;

            if (!string.IsNullOrWhiteSpace(_config.HostUsername))
            {
                foreach (var kv in ready)
                {
                    if (MatchesConfiguredHostUsername(kv.Value))
                        return kv.Value;
                }
            }

            if (_config.PreferLocalhostHost)
            {
                foreach (var kv in ready)
                {
                    if (IsLocalhost(kv.Value))
                        return kv.Value;
                }
            }

            return ready[0].Value;
        }

        private void SetNewHostLocked(Client newHost, bool broadcastSwapNotification)
        {
            _currentHostClient = newHost;
            _currentHostId = GetClientId(newHost);
            _lastHostState = null;
            _lastWorldState = null;
            _lastHostOutfit = null;

            int hostIdInt = _currentHostId.HasValue ? (int)_currentHostId.Value : 0;
            var allReady = new List<Client>();

            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c == null || !c.IsReady) continue;
                allReady.Add(c);
                bool isH = ReferenceEquals(c, newHost);
                c.SendCustomEvent(EVT_ROLE, isH, hostIdInt);
            }

            if (newHost != null && !allReady.Contains(newHost))
            {
                newHost.SendCustomEvent(EVT_ROLE, true, hostIdInt);
                allReady.Add(newHost);
            }

            if (broadcastSwapNotification && newHost != null)
            {
                string hostName = !string.IsNullOrEmpty(newHost.Username) ? newHost.Username : "Host";
                Logger?.Info($"[StoryCoopSync] Host changed -> '{hostName}' (id={hostIdInt})");
                if (allReady.Count > 0)
                {
                    API.SendCustomEvent(allReady, EVT_COOP_CMD, "HOST_CHANGED", hostName);
                }
            }
        }

        // Returns true if a host assignment/swap broadcast was performed for all clients.
        private bool AssignHostIfNeededLocked(Client client)
        {
            if (client == null) return false;
            EnsureValidCurrentHostLocked();

            if (_currentHostClient == null)
            {
                bool shouldBecomeHost =
                    MatchesConfiguredHostUsername(client) ||
                    (_config.PreferLocalhostHost && IsLocalhost(client)) ||
                    _config.AutoAssignFirstHost;

                if (shouldBecomeHost)
                {
                    SetNewHostLocked(client, broadcastSwapNotification: false);
                    return true;
                }
                return false;
            }

            // If configured HostUsername joins while a temporary auto-assigned host is active (and nobody manually swapped),
            // promote the configured HostUsername automatically.
            if (!_hostExplicitlySwapped &&
                !ReferenceEquals(client, _currentHostClient) &&
                MatchesConfiguredHostUsername(client) &&
                !MatchesConfiguredHostUsername(_currentHostClient))
            {
                SetNewHostLocked(client, broadcastSwapNotification: true);
                return true;
            }

            return false;
        }

        private List<Client> GetBuddies()
        {
            var buddies = new List<Client>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c != null && c.IsReady && !IsHostClient(c))
                {
                    buddies.Add(c);
                }
            }
            return buddies;
        }

        private List<Client> GetHosts()
        {
            var hosts = new List<Client>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c != null && c.IsReady && IsHostClient(c))
                {
                    hosts.Add(c);
                }
            }
            return hosts;
        }

        private void OnPlayerReady(object sender, Client client)
        {
            if (client == null) return;

            bool isHost;
            int hostId;
            bool broadcasted;

            lock (_hostLock)
            {
                broadcasted = AssignHostIfNeededLocked(client);
                isHost = ReferenceEquals(client, _currentHostClient);
                hostId = _currentHostId.HasValue ? (int)_currentHostId.Value : 0;
            }

            Logger?.Info($"[StoryCoopSync] Player '{client.Username}' ready -> role={(isHost ? "HOST" : "BUDDY")} (hostId={hostId})");

            if (!broadcasted)
            {
                client.SendCustomEvent(EVT_ROLE, isHost, hostId);
            }

            if (!isHost)
            {
                SendCachedHostStateToBuddy(client);
            }
        }

        private void OnPlayerDisconnected(object sender, Client client)
        {
            if (client == null) return;

            lock (_hostLock)
            {
                bool wasHost = ReferenceEquals(client, _currentHostClient);
                if (!wasHost && _currentHostId.HasValue)
                {
                    long? cid = GetClientId(client);
                    if (cid.HasValue && cid.Value == _currentHostId.Value)
                        wasHost = true;
                }

                if (!wasHost) return;

                Logger?.Info($"[StoryCoopSync] Host '{client.Username}' disconnected.");
                _currentHostId = null;
                _currentHostClient = null;
                _hostExplicitlySwapped = false;
                _lastHostState = null;
                _lastWorldState = null;
                _lastHostOutfit = null;

                if (_config.AutoAssignFirstHost)
                {
                    Client nextHost = PickBestEligibleHostLocked(exclude: client);
                    if (nextHost != null)
                    {
                        SetNewHostLocked(nextHost, broadcastSwapNotification: true);
                    }
                    else
                    {
                        Logger?.Info("[StoryCoopSync] No remaining ready players; waiting for next Host.");
                    }
                }
            }
        }

        private void OnHostSwap(CustomEventReceivedArgs e)
        {
            if (e.Client == null) return;

            if (!_config.AllowLiveHostSwap)
            {
                Logger?.Info($"[StoryCoopSync] Host swap request from '{e.Client.Username}' rejected (AllowLiveHostSwap=false)");
                e.Client.SendCustomEvent(EVT_COOP_CMD, "HOST_SWAP_MSG", "Live Host Swap is disabled in server config.");
                return;
            }

            string action = "CLAIM";
            if (e.Args != null && e.Args.Length >= 1 && e.Args[0] is string raw && !string.IsNullOrWhiteSpace(raw))
            {
                action = raw.Trim().ToUpperInvariant();
            }

            lock (_hostLock)
            {
                EnsureValidCurrentHostLocked();

                if (action == "CLAIM")
                {
                    if (ReferenceEquals(e.Client, _currentHostClient))
                    {
                        int hostId = _currentHostId.HasValue ? (int)_currentHostId.Value : 0;
                        e.Client.SendCustomEvent(EVT_ROLE, true, hostId);
                        e.Client.SendCustomEvent(EVT_COOP_CMD, "HOST_SWAP_MSG", "You are already the Mission Host.");
                        return;
                    }

                    _hostExplicitlySwapped = true;
                    SetNewHostLocked(e.Client, broadcastSwapNotification: true);
                }
                else if (action == "PASS")
                {
                    if (!ReferenceEquals(e.Client, _currentHostClient))
                    {
                        e.Client.SendCustomEvent(EVT_COOP_CMD, "HOST_SWAP_MSG", "Only the current Host can pass the Host role.");
                        return;
                    }

                    var ready = GetSortedReadyClients();
                    if (ready.Count <= 1)
                    {
                        e.Client.SendCustomEvent(EVT_COOP_CMD, "HOST_SWAP_MSG", "No other ready players connected to receive Host.");
                        return;
                    }

                    int curIdx = -1;
                    for (int i = 0; i < ready.Count; i++)
                    {
                        if (ReferenceEquals(ready[i].Value, e.Client))
                        {
                            curIdx = i;
                            break;
                        }
                    }

                    Client nextHost = null;
                    for (int step = 1; step <= ready.Count; step++)
                    {
                        Client candidate = ready[(curIdx + step) % ready.Count].Value;
                        if (!ReferenceEquals(candidate, e.Client))
                        {
                            nextHost = candidate;
                            break;
                        }
                    }

                    if (nextHost == null)
                    {
                        e.Client.SendCustomEvent(EVT_COOP_CMD, "HOST_SWAP_MSG", "No other ready players connected to receive Host.");
                        return;
                    }

                    _hostExplicitlySwapped = true;
                    SetNewHostLocked(nextHost, broadcastSwapNotification: true);
                }
            }
        }

        private void SendCachedHostStateToBuddy(Client client)
        {
            if (client == null) return;
            if (_lastHostState != null)
            {
                client.SendCustomEvent(EVT_HOST_STATE, _lastHostState);
            }
            if (_lastWorldState != null)
            {
                client.SendCustomEvent(EVT_WORLD_STATE, _lastWorldState);
            }
            if (_lastHostOutfit != null)
            {
                client.SendCustomEvent(EVT_OUTFIT_SYNC, _lastHostOutfit);
            }
        }

        private void OnHostState(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e.Client) || e.Args == null || e.Args.Length < 9)
                return;

            _lastHostState = e.Args;

            var buddies = GetBuddies();
            if (buddies.Count > 0)
            {
                API.SendCustomEvent(buddies, EVT_HOST_STATE, e.Args);
            }
        }

        private void OnBuddyWanted(CustomEventReceivedArgs e)
        {
            if (IsHostClient(e.Client) || e.Args == null || e.Args.Length < 1)
                return;

            var hosts = GetHosts();
            if (hosts.Count > 0)
            {
                API.SendCustomEvent(hosts, EVT_BUDDY_WANTED, e.Args);
            }
        }

        private void OnDialogueStart(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e.Client) || e.Args == null || e.Args.Length < 3)
                return;

            Logger?.Info($"[StoryCoopSync] Dialogue sync -> block='{e.Args[0]}' root='{e.Args[1]}' speakers='{e.Args[2]}'");
            var buddies = GetBuddies();
            if (buddies.Count > 0)
            {
                API.SendCustomEvent(buddies, EVT_DIALOGUE_START, e.Args);
            }
        }

        private void OnDialogueStop(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e.Client))
                return;

            var buddies = GetBuddies();
            if (buddies.Count > 0)
            {
                API.SendCustomEvent(buddies, EVT_DIALOGUE_STOP);
            }
        }

        private void OnCutsceneStart(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e.Client) || e.Args == null || e.Args.Length < 1)
                return;

            Logger?.Info($"[StoryCoopSync] Cutscene sync -> '{e.Args[0]}'");
            var buddies = GetBuddies();
            if (buddies.Count > 0)
            {
                API.SendCustomEvent(buddies, EVT_CUTSCENE_START, e.Args);
            }
        }

        private void OnCutsceneStop(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e.Client))
                return;

            Logger?.Info("[StoryCoopSync] Cutscene stop -> buddies");
            var buddies = GetBuddies();
            if (buddies.Count > 0)
            {
                if (e.Args != null && e.Args.Length > 0)
                {
                    API.SendCustomEvent(buddies, EVT_CUTSCENE_STOP, e.Args);
                }
                else
                {
                    API.SendCustomEvent(buddies, EVT_CUTSCENE_STOP);
                }
            }
        }

        private void OnDebugLog(CustomEventReceivedArgs e)
        {
            if (!_config.DebugTelemetry)
                return;
            if (e.Client == null || e.Args == null || e.Args.Length < 1)
                return;
            string role = IsHostClient(e.Client) ? "HOST" : "BUDDY";
            string msg = e.Args[0] as string ?? "";
            Logger?.Info($"[TELEM:{role}:{e.Client.Username}] {msg}");
        }

        private void OnClientHello(CustomEventReceivedArgs e)
        {
            if (e.Client == null) return;

            int clientScriptVer = 0;
            string clientLoadedHash = "";
            if (e.Args != null && e.Args.Length >= 1)
            {
                try { clientScriptVer = Convert.ToInt32(e.Args[0]); } catch { }
            }
            if (e.Args != null && e.Args.Length >= 2 && e.Args[1] is string h)
            {
                clientLoadedHash = h.Trim().ToUpperInvariant();
            }

            bool isHost;
            int hostId;
            bool broadcasted;

            lock (_hostLock)
            {
                broadcasted = AssignHostIfNeededLocked(e.Client);
                isHost = ReferenceEquals(e.Client, _currentHostClient);
                hostId = _currentHostId.HasValue ? (int)_currentHostId.Value : 0;
            }

            string verDesc = clientScriptVer > 0 ? $" ver={clientScriptVer}" : "";
            string hashDesc = !string.IsNullOrEmpty(clientLoadedHash) ? $" hash={clientLoadedHash}" : "";
            Logger?.Info($"[StoryCoopSync] Client HELLO from '{e.Client.Username}'{verDesc}{hashDesc} -> role={(isHost ? "HOST" : "BUDDY")} (hostId={hostId})");
            if (!broadcasted)
            {
                e.Client.SendCustomEvent(EVT_ROLE, isHost, hostId);
            }
            if (!isHost)
            {
                SendCachedHostStateToBuddy(e.Client);
            }

            if (_config.AutoHotReloadClient)
            {
                byte[] pushBytes = null;
                string pushHash = "";
                string pushName = "";
                bool shouldPush = false;

                lock (_hotReloadLock)
                {
                    bool clientHasCurrentBoot = string.IsNullOrEmpty(clientLoadedHash) &&
                        string.Equals(_clientDllHash, _initialBootHash, StringComparison.OrdinalIgnoreCase);

                    if (_hasHotReloadedSinceBoot &&
                        _clientDllBytes != null &&
                        !string.IsNullOrEmpty(_clientDllHash) &&
                        !clientHasCurrentBoot &&
                        !string.Equals(clientLoadedHash, _clientDllHash, StringComparison.OrdinalIgnoreCase))
                    {
                        shouldPush = true;
                        pushBytes = _clientDllBytes;
                        pushHash = _clientDllHash;
                        pushName = _clientDllName;
                    }
                }

                if (shouldPush)
                {
                    Client targetClient = e.Client;
                    Logger?.Info($"[StoryCoopSync] Pushing hot-reloaded client DLL ({pushHash}) to newly joined '{targetClient.Username}' (had '{clientLoadedHash}')");
                    ThreadPool.QueueUserWorkItem(_ => PushClientDllToClient(targetClient, pushBytes, pushHash, pushName));
                }
            }
        }

        private void OnWorldState(CustomEventReceivedArgs e)
        {
            if (!IsHostClient(e.Client) || e.Args == null || e.Args.Length < 2)
                return;

            _lastWorldState = e.Args;
            if (_config.DebugTelemetry)
            {
                Logger?.Info($"[StoryCoopSync] Building/IPL world-state sync -> iplMask={e.Args[0]} propMask={e.Args[1]}");
            }
            var buddies = GetBuddies();
            if (buddies.Count > 0)
            {
                API.SendCustomEvent(buddies, EVT_WORLD_STATE, e.Args);
            }
        }

        private void OnMeleeSwing(CustomEventReceivedArgs e)
        {
            if (e.Client == null || e.Args == null || e.Args.Length < 2)
                return;

            var others = new List<Client>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c != null && c.IsReady && !ReferenceEquals(c, e.Client))
                {
                    others.Add(c);
                }
            }
            if (others.Count > 0)
            {
                API.SendCustomEvent(others, EVT_MELEE_SWING, e.Args);
            }
        }

        private void OnVehDamage(CustomEventReceivedArgs e)
        {
            if (e.Client == null || e.Args == null || e.Args.Length < 6)
                return;

            var others = new List<Client>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c != null && c.IsReady && !ReferenceEquals(c, e.Client))
                {
                    others.Add(c);
                }
            }
            if (others.Count > 0)
            {
                API.SendCustomEvent(others, EVT_VEH_DAMAGE, e.Args);
            }
        }

        private void OnOutfitSync(CustomEventReceivedArgs e)
        {
            if (e.Client == null || e.Args == null || e.Args.Length < 4)
                return;

            if (IsHostClient(e.Client))
            {
                _lastHostOutfit = e.Args;
            }

            var others = new List<Client>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c != null && c.IsReady && !ReferenceEquals(c, e.Client))
                {
                    others.Add(c);
                }
            }
            if (others.Count > 0)
            {
                API.SendCustomEvent(others, EVT_OUTFIT_SYNC, e.Args);
            }
        }

        private void OnFlashlightSync(CustomEventReceivedArgs e)
        {
            if (e.Client == null || e.Args == null || e.Args.Length < 2)
                return;

            var others = new List<Client>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c != null && c.IsReady && !ReferenceEquals(c, e.Client))
                {
                    others.Add(c);
                }
            }
            if (others.Count > 0)
            {
                API.SendCustomEvent(others, EVT_FLASHLIGHT_SYNC, e.Args);
            }
        }

        private void OnCoopCmd(CustomEventReceivedArgs e)
        {
            if (e.Client == null || e.Args == null || e.Args.Length < 1) return;
            string cmd = e.Args[0] as string ?? "";
            Logger?.Info($"[StoryCoopSync] Co-op menu command '{cmd}' from '{e.Client.Username}'");

            if (cmd == "SPAWN_WINGMAN_RIDE")
            {
                int forceW = 0;
                if (e.Args.Length >= 2)
                {
                    try { forceW = Convert.ToInt32(e.Args[1]); } catch { }
                }

                int requesterId = 0;
                if (e.Args.Length >= 3)
                {
                    try { requesterId = Convert.ToInt32(e.Args[2]); } catch { }
                }
                if (requesterId == 0)
                {
                    long? cid = GetClientId(e.Client);
                    if (cid.HasValue) requesterId = (int)cid.Value;
                }

                var hosts = GetHosts();
                hosts.RemoveAll(h => ReferenceEquals(h, e.Client));
                if (hosts.Count > 0)
                {
                    API.SendCustomEvent(hosts, EVT_COOP_CMD, cmd, forceW, requesterId);
                }
                return;
            }

            var targets = new List<Client>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c != null && c.IsReady && !ReferenceEquals(c, e.Client))
                {
                    targets.Add(c);
                }
            }
            if (targets.Count > 0)
            {
                API.SendCustomEvent(targets, EVT_COOP_CMD, e.Args);
            }
        }

        private static string SanitizeFileToken(string raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            var sb = new System.Text.StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length && sb.Length < 40; i++)
            {
                char ch = raw[i];
                if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                    (ch >= '0' && ch <= '9') || ch == '_' || ch == '-')
                {
                    sb.Append(ch);
                }
            }
            return sb.Length > 0 ? sb.ToString() : fallback;
        }

        private void OnSnapshotChunk(CustomEventReceivedArgs e)
        {
            if (e.Client == null || e.Args == null || e.Args.Length < 6) return;

            string tag = SanitizeFileToken(e.Args[0] as string ?? "", DateTime.UtcNow.ToString("yyyyMMdd_HHmmss"));
            string role = IsHostClient(e.Client) ? "HOST" : "BUDDY";
            string safeUser = SanitizeFileToken(e.Client.Username ?? "player", "player");
            int seqIdx = Convert.ToInt32(e.Args[1]);
            int totalChunks = Convert.ToInt32(e.Args[2]);
            string chunkB64 = e.Args[3] as string ?? "";
            string stateText = e.Args[4] as string ?? "";
            bool hasImage = Convert.ToBoolean(e.Args[5]);

            if (totalChunks < 0 || totalChunks > 40) return;
            if (hasImage && (seqIdx < 0 || seqIdx >= totalChunks)) return;

            string snapDir = Path.Combine(AppContext.BaseDirectory, "snapshots");
            try { Directory.CreateDirectory(snapDir); } catch { return; }

            if (!hasImage || totalChunks == 0)
            {
                try
                {
                    string txtPath = Path.Combine(snapDir, $"{tag}_{role}_{safeUser}.txt");
                    File.WriteAllText(txtPath, stateText ?? "");
                    Logger?.Info($"[StoryCoopSync] Saved sync snapshot state '{Path.GetFileName(txtPath)}' (no image)");
                }
                catch { }
                return;
            }

            string uploadKey = $"{tag}|{safeUser}|{role}";
            byte[] completedBytes = null;
            string completedState = "";

            lock (_snapshotLock)
            {
                // Prune stale incomplete uploads older than 30s
                if (_pendingSnapshots.Count > 16)
                {
                    var stale = new List<string>();
                    foreach (var kv in _pendingSnapshots)
                    {
                        if ((DateTime.UtcNow - kv.Value.CreatedAt).TotalSeconds > 30) stale.Add(kv.Key);
                    }
                    foreach (var k in stale) _pendingSnapshots.Remove(k);
                }

                if (!_pendingSnapshots.TryGetValue(uploadKey, out var up) || up.TotalChunks != totalChunks)
                {
                    up = new PendingSnapshotUpload
                    {
                        Tag = tag,
                        Role = role,
                        SafeUser = safeUser,
                        TotalChunks = totalChunks,
                        Chunks = new string[totalChunks],
                        ReceivedChunks = 0,
                        StateText = "",
                        CreatedAt = DateTime.UtcNow
                    };
                    _pendingSnapshots[uploadKey] = up;
                }

                if (seqIdx == 0 && !string.IsNullOrEmpty(stateText))
                {
                    up.StateText = stateText;
                }

                if (up.Chunks[seqIdx] == null)
                {
                    up.Chunks[seqIdx] = chunkB64;
                    up.ReceivedChunks++;
                }

                if (up.ReceivedChunks >= up.TotalChunks)
                {
                    _pendingSnapshots.Remove(uploadKey);
                    try
                    {
                        string joined = string.Concat(up.Chunks);
                        if (joined.Length <= 720 * 1024) // ~540 KB decoded max
                        {
                            completedBytes = Convert.FromBase64String(joined);
                            completedState = up.StateText;
                        }
                    }
                    catch { }
                }
            }

            if (completedBytes != null && completedBytes.Length > 0)
            {
                try
                {
                    string baseName = $"{tag}_{role}_{safeUser}";
                    string imgPath = Path.Combine(snapDir, baseName + ".jpg");
                    string txtPath = Path.Combine(snapDir, baseName + ".txt");
                    File.WriteAllBytes(imgPath, completedBytes);
                    if (!string.IsNullOrEmpty(completedState))
                    {
                        File.WriteAllText(txtPath, completedState);
                    }
                    Logger?.Info($"[StoryCoopSync] Saved sync snapshot '{baseName}.jpg' ({completedBytes.Length / 1024} KB)");
                }
                catch (Exception ex)
                {
                    Logger?.Warning($"[StoryCoopSync] Failed writing snapshot: {ex.Message}");
                }
            }
        }
    }
}
