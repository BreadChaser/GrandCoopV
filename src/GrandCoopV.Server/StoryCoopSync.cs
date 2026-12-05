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

namespace GrandCoopV.Server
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

    // Thin RAGECOOP-V server adapter delegating all session rules, wallet ledger,
    // role election, and command authorization to GrandCoopV.Core.ServerSessionRouter.
    public class StoryCoopSyncServer : ServerScript, IServerSessionTransport
    {
        private const int HotReloadChunkSize = 24 * 1024;
        private const int HotReloadPollMs = 2000;
        private const int MaxStoredSnapshotFiles = 40;

        internal static readonly SessionMembership SharedMembership = new SessionMembership();

        private readonly object _hotReloadLock = new object();
        private readonly object _snapshotLock = new object();
        private readonly ChunkReassembler _snapshotReassembler =
            new ChunkReassembler(maxTotalBytes: 540 * 1024, maxChunks: 40, maxConcurrentBuffers: 8, expirySeconds: 30);
        private readonly Dictionary<string, string> _snapshotStateText =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private WorldTelemetrySnapshot _latestHostTelemetry;
        private WorldTelemetrySnapshot _latestPartnerTelemetry;
        private readonly Dictionary<string, DateTime> _lastWorldDiffAlertAt =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private ServerPaths _paths;
        private StoryCoopConfig _config = new StoryCoopConfig();
        private ServerSessionRouter _router;

        private byte[] _clientDllBytes;
        private string _clientDllHash = string.Empty;
        private string _clientDllName = string.Empty;
        private readonly object _clientIdLock = new object();
        private readonly Dictionary<Client, int> _clientToPlayerId = new Dictionary<Client, int>();
        private string _initialBootHash = string.Empty;
        private bool _hasHotReloadedSinceBoot;
        private Timer _hotReloadTimer;
        private Timer _playTogetherMaintenance;
        private int _hotReloadPolling;

        public override void OnStart()
        {
            _paths = new ServerPaths(
                AppDomain.CurrentDomain.BaseDirectory,
                CurrentResource?.Name,
                CurrentResource?.DataFolder);

            LoadOrCreateConfig();

            SharedMembership.Clear();
            _router = new ServerSessionRouter(this, new ServerSessionSettings
            {
                HostUsername = _config.HostUsername,
                PreferLocalhostHost = _config.PreferLocalhostHost,
                AutoAssignFirstHost = _config.AutoAssignFirstHost,
                AllowLiveHostSwap = _config.AllowLiveHostSwap,
                EnableDebugSnapshots = _config.EnableDebugSnapshots,
                DebugTelemetry = _config.DebugTelemetry
            }, SharedMembership);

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
            API.RegisterCustomEventHandler(CoopEvents.MissionPropSync, OnMissionPropSync);
            API.RegisterCustomEventHandler(CoopEvents.MissionPropHit, OnMissionPropHit);
            API.RegisterCustomEventHandler(CoopEvents.ExplosionSync, OnExplosionSync);
            API.RegisterCustomEventHandler(CoopEvents.PlayTogether, OnPlayTogether);
            _playTogetherMaintenance = new Timer(_ => _router.MaintainPlayTogether(), null, 1000, 1000);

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
            _playTogetherMaintenance?.Dispose();
            _playTogetherMaintenance = null;
            lock (_clientIdLock) { _clientToPlayerId.Clear(); }
        }

        // ============================================================
        // IServerSessionTransport implementation
        // ============================================================
        public List<ConnectedPeerInfo> SnapshotReadyPeers(int? excludeClientId = null)
        {
            var list = new List<ConnectedPeerInfo>();
            foreach (var kv in API.GetAllClients())
            {
                Client c = kv.Value;
                if (c == null || !c.IsReady) continue;
                if (excludeClientId.HasValue && kv.Key == excludeClientId.Value) continue;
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

        public void SendToClient(int clientId, int eventId, params object[] args)
        {
            Client target = FindClientById(clientId);
            if (target == null) return;
            if (args != null && args.Length > 0) target.SendCustomEvent(eventId, args);
            else target.SendCustomEvent(eventId);
        }

        public void SendToClients(IReadOnlyList<int> clientIds, int eventId, params object[] args)
        {
            if (clientIds == null || clientIds.Count == 0) return;
            var targets = new List<Client>(clientIds.Count);
            var lookup = new HashSet<int>(clientIds);
            foreach (var kv in API.GetAllClients())
            {
                if (kv.Value != null && lookup.Contains(kv.Key))
                {
                    targets.Add(kv.Value);
                }
            }
            if (targets.Count == 0) return;
            if (args != null && args.Length > 0) API.SendCustomEvent(targets, eventId, args);
            else API.SendCustomEvent(targets, eventId);
        }

        public void LogInfo(string message) => Logger?.Info(message);
        public void LogWarning(string message) => Logger?.Warning(message);

        // ============================================================
        // RAGECOOP Event Adapters
        // ============================================================
        private void OnPlayerReady(object sender, Client client)
        {
            if (TryBuildPeer(client, out ConnectedPeerInfo peer))
                _router.HandlePlayerReady(peer, "Player ready");
        }

        private void OnPlayerDisconnected(object sender, Client client)
        {
            int? id = GetAuthoritativeClientId(client);
            if (client != null)
            {
                lock (_clientIdLock)
                {
                    if (!id.HasValue && _clientToPlayerId.TryGetValue(client, out int cachedId))
                        id = cachedId;
                    _clientToPlayerId.Remove(client);
                }
            }
            if (id.HasValue) _router.HandlePlayerDisconnected(id.Value, client?.Username ?? string.Empty);
        }

        private void OnClientHello(CustomEventReceivedArgs e)
        {
            if (!TryBuildPeer(e?.Client, out ConnectedPeerInfo peer)) return;
            if (!_router.HandleClientHello(peer, e.Args, out ClientHelloMessage hello)) return;
            MaybePushHotReloadOnHello(e.Client, hello.ClientHash);
        }

        private void OnHostSwap(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleHostSwap(id.Value, e.Args);
        }

        private void OnHostState(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleHostState(id.Value, e.Client.Username ?? string.Empty, e.Args);
        }

        private void OnBuddyWanted(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleBuddyWanted(id.Value, e.Args);
        }

        private void OnDialogueStart(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleDialogueStart(id.Value, e.Args);
        }

        private void OnDialogueStop(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleDialogueStop(id.Value);
        }

        private void OnCutsceneStart(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleCutsceneStart(id.Value, e.Args);
        }

        private void OnCutsceneStop(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleCutsceneStop(id.Value, e.Args);
        }

        private void OnWorldState(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleWorldState(id.Value, e.Args);
        }

        private void OnMeleeSwing(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleMeleeSwing(id.Value, e.Args);
        }

        private void OnMissionPropSync(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleMissionPropSync(id.Value, e.Args);
        }

        private void OnMissionPropHit(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleMissionPropHit(id.Value, e.Args);
        }

        private void OnExplosionSync(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleExplosionSync(id.Value, e.Args);
        }

        private void OnPlayTogether(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandlePlayTogether(id.Value, e.Args);
        }

        private void OnVehDamage(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleVehDamage(id.Value, e.Client.Username ?? string.Empty, e.Args);
        }

        private void OnOutfitSync(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleOutfitSync(id.Value, e.Client.Username ?? string.Empty, e.Args);
        }

        private void OnFlashlightSync(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleFlashlightSync(id.Value, e.Args);
        }

        private void OnCoopCmd(CustomEventReceivedArgs e)
        {
            int? id = GetAuthoritativeClientId(e?.Client);
            if (id.HasValue) _router.HandleCoopCmd(id.Value, e.Client.Username ?? string.Empty, e.Args);
        }

        private void OnDebugLog(CustomEventReceivedArgs e)
        {
            if (!_config.DebugTelemetry || e?.Client == null) return;
            if (!SafeArgs.TryGetString(e.Args, 0, out string msg, 1024)) return;
            int? id = GetAuthoritativeClientId(e.Client);
            string role = (id.HasValue && _router.IsHost(id.Value)) ? "HOST" : "PARTNER";
            Logger?.Info($"[TELEM:{role}:{e.Client.Username}] {msg}");
        }

        // ============================================================
        // Config, Optional Dev Hot-Reload & Bounded Debug Snapshots
        // ============================================================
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

            string canonicalPath = Path.Combine(_paths.ClientResourceDir, $"GrandCoopV_Client_{CoopVersion.ClientDllSuffix}.dll");
            if (File.Exists(canonicalPath)) return canonicalPath;

            string[] dlls = Directory.GetFiles(_paths.ClientResourceDir, "*.dll");
            return dlls.Length == 1 ? dlls[0] : null;
        }

        private void InitClientHotReloadWatcher()
        {
            if (!_config.AutoHotReloadClient) return;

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
                if (string.Equals(newHash, prevHash, StringComparison.OrdinalIgnoreCase)) return;

                await Task.Delay(250).ConfigureAwait(false);
                byte[] stableBytes = await File.ReadAllBytesAsync(dllPath).ConfigureAwait(false);
                if (stableBytes.Length < 4096) return;
                string stableHash = ChunkReassembler.ComputeFullSha256Upper(stableBytes);
                if (!string.Equals(stableHash, newHash, StringComparison.OrdinalIgnoreCase)) return;

                string dllName = Path.GetFileName(dllPath);
                lock (_hotReloadLock)
                {
                    if (string.Equals(stableHash, _clientDllHash, StringComparison.OrdinalIgnoreCase)) return;
                    _clientDllBytes = stableBytes;
                    _clientDllHash = stableHash;
                    _clientDllName = dllName;
                    _hasHotReloadedSinceBoot = true;
                }

                List<Client> readyClients = GetAllReadyClients();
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

        private void MaybePushHotReloadOnHello(Client client, string clientHash)
        {
            if (!_config.AutoHotReloadClient || client == null) return;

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
                Logger?.Info($"[GrandCoopV] Pushing hot-reloaded client ({pushHash}) to '{client.Username}'");
                _ = Task.Run(() => PushClientDllToClientAsync(client, pushBytes, pushHash, pushName));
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

        private void OnSnapshotChunk(CustomEventReceivedArgs e)
        {
            if (!_config.EnableDebugSnapshots || e?.Client == null || e.Args == null || e.Args.Length < 6) return;
            if (!SafeArgs.TryGetString(e.Args, 0, out string rawTag, 64)) return;
            if (!SafeArgs.TryGetInt(e.Args, 1, out int seqIdx, 0, 39)) return;
            if (!SafeArgs.TryGetInt(e.Args, 2, out int totalChunks, 0, 40)) return;
            if (!SafeArgs.TryGetString(e.Args, 3, out string chunkB64, 32 * 1024)) return;
            if (!SafeArgs.TryGetString(e.Args, 4, out string stateText, 16 * 1024)) return;
            if (!SafeArgs.TryGetBool(e.Args, 5, out bool hasImage)) return;

            int? id = GetAuthoritativeClientId(e.Client);
            string tag = ProfileStorage.SanitizeSlug(rawTag);
            string role = (id.HasValue && _router.IsHost(id.Value)) ? "HOST" : "PARTNER";
            string safeUser = ProfileStorage.SanitizeSlug(e.Client.Username ?? "player");
            string snapDir = Path.Combine(_paths.DataDir, "debug-snapshots");

            try
            {
                Directory.CreateDirectory(snapDir);
                if (!hasImage && totalChunks == 0 && string.Equals(rawTag, "world_telem", StringComparison.OrdinalIgnoreCase))
                {
                    ProfileStorage.WriteTextAtomically(Path.Combine(snapDir, $"world_telem_{role}_{safeUser}.txt"), stateText);
                    HandleWorldTelemetry(snapDir, role, stateText);
                    return;
                }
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
                    if (seqIdx == 0 && !string.IsNullOrEmpty(stateText)) _snapshotStateText[key] = stateText;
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
                        ProfileStorage.WriteTextAtomically(Path.Combine(snapDir, baseName + ".txt"), completedState);
                    EnforceSnapshotRetention(snapDir);
                    Logger?.Info($"[GrandCoopV] Saved debug snapshot '{baseName}.jpg' ({completed.Length / 1024} KB)");
                }
            }
            catch (Exception ex)
            {
                Logger?.Warning($"[GrandCoopV] Snapshot write failed: {ex.Message}");
            }
        }

        private void HandleWorldTelemetry(string snapDir, string role, string stateText)
        {
            if (!WorldTelemetrySnapshot.TryDeserialize(stateText, out WorldTelemetrySnapshot snap)) return;
            snap.Role = role;

            WorldDiffReport report = null;
            lock (_snapshotLock)
            {
                if (string.Equals(role, "HOST", StringComparison.OrdinalIgnoreCase))
                    _latestHostTelemetry = snap;
                else
                    _latestPartnerTelemetry = snap;

                if (_latestHostTelemetry != null && _latestPartnerTelemetry != null)
                {
                    report = WorldDiffAnalyzer.Compare(_latestHostTelemetry, _latestPartnerTelemetry, maxSkewMs: 9000);
                }
            }

            if (report == null) return;

            string summary = report.FormatSummary();
            ProfileStorage.WriteTextAtomically(Path.Combine(snapDir, "world-diff-latest.txt"), summary);
            if (report.Alerts.Count == 0) return;

            DateTime now = DateTime.UtcNow;
            var fresh = new List<WorldDiffAlert>();
            lock (_snapshotLock)
            {
                for (int i = 0; i < report.Alerts.Count; i++)
                {
                    WorldDiffAlert a = report.Alerts[i];
                    if (!_lastWorldDiffAlertAt.TryGetValue(a.Code, out DateTime prev) || (now - prev).TotalSeconds >= 12.0)
                    {
                        _lastWorldDiffAlertAt[a.Code] = now;
                        fresh.Add(a);
                    }
                }
            }
            if (fresh.Count == 0) return;

            string stamp = now.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < fresh.Count; i++)
            {
                WorldDiffAlert a = fresh[i];
                string line = $"[{stamp}] [{a.Severity}] {a.Code}: {a.Detail}";
                sb.AppendLine(line);
                Logger?.Info($"[GrandCoopV][DIFF] {a.Severity} {a.Code}: {a.Detail}");
            }
            string alertPath = Path.Combine(snapDir, "world-diff-alerts.log");
            if (File.Exists(alertPath) && new FileInfo(alertPath).Length > 512 * 1024)
            {
                File.WriteAllText(alertPath, sb.ToString());
            }
            else
            {
                File.AppendAllText(alertPath, sb.ToString());
            }
        }

        private void EnforceSnapshotRetention(string snapDir)
        {
            var files = new DirectoryInfo(snapDir).GetFiles()
                .Where(f => !f.Name.StartsWith("world-diff-", StringComparison.OrdinalIgnoreCase) &&
                            !f.Name.StartsWith("world_telem_", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToArray();
            for (int i = MaxStoredSnapshotFiles; i < files.Length; i++)
            {
                try { files[i].Delete(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Logger?.Warning($"[GrandCoopV] Could not prune old snapshot '{files[i].Name}': {ex.Message}");
                }
            }
        }

        private static bool IsLocalhost(Client c)
        {
            if (c == null) return false;
            string ip = c.EndPoint?.Address?.ToString() ?? string.Empty;
            return ip == "127.0.0.1" || ip == "::1" || ip == "::ffff:127.0.0.1";
        }

        private int? GetAuthoritativeClientId(Client target)
        {
            if (target == null) return null;
            foreach (var kv in API.GetAllClients())
            {
                if (ReferenceEquals(kv.Value, target))
                {
                    lock (_clientIdLock) { _clientToPlayerId[target] = kv.Key; }
                    return kv.Key;
                }
            }
            lock (_clientIdLock)
            {
                if (_clientToPlayerId.TryGetValue(target, out int cached)) return cached;
            }
            return null;
        }

        private bool TryBuildPeer(Client client, out ConnectedPeerInfo peer)
        {
            peer = null;
            int? id = GetAuthoritativeClientId(client);
            if (!id.HasValue) return false;
            peer = new ConnectedPeerInfo
            {
                Id = id.Value,
                Username = client.Username ?? string.Empty,
                IsLocalhost = IsLocalhost(client)
            };
            return true;
        }

        private Client FindClientById(long clientId)
        {
            foreach (var kv in API.GetAllClients())
            {
                if (kv.Key == clientId) return kv.Value;
            }
            return null;
        }

        private List<Client> GetAllReadyClients()
        {
            var list = new List<Client>();
            foreach (var kv in API.GetAllClients())
            {
                if (kv.Value != null && kv.Value.IsReady) list.Add(kv.Value);
            }
            return list;
        }
    }
}
