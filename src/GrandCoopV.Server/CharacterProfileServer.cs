using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Server;
using RageCoop.Server.Scripting;

namespace GrandCoopV.Server
{
    public class CharacterProfileServer : ServerScript, IServerSessionTransport, IProfilePersistence, IGaragePersistence
    {
        private readonly object _idMapLock = new object();
        private readonly Dictionary<Client, int> _clientToPlayerId = new Dictionary<Client, int>();

        private ServerPaths _paths;
        private CharacterProfileRouter _router;
        private PersonalGarageRouter _garageRouter;

        private sealed class StoredProfileFile
        {
            public int SchemaVersion { get; set; } = ProfileStorage.CurrentSchemaVersion;
            public string Username { get; set; } = string.Empty;
            public string UpdatedUtc { get; set; } = string.Empty;
            public string Profile { get; set; } = string.Empty;
        }

        private sealed class StoredGarageFile
        {
            public int SchemaVersion { get; set; } = PlayerGarageState.FormatVersion;
            public string Username { get; set; } = string.Empty;
            public string UpdatedUtc { get; set; } = string.Empty;
            public string Garage { get; set; } = string.Empty;
        }

        public override void OnStart()
        {
            _paths = new ServerPaths(
                AppDomain.CurrentDomain.BaseDirectory,
                CurrentResource?.Name,
                CurrentResource?.DataFolder);

            try
            {
                Directory.CreateDirectory(_paths.ProfilesDir);
                Directory.CreateDirectory(_paths.GaragesDir);
                int migrated = ServerDataMigration.MigrateLegacyProfiles(
                    _paths,
                    warn => Logger?.Warning("[CharProfileServer] " + warn));
                if (migrated > 0)
                {
                    Logger?.Info($"[CharProfileServer] Migrated {migrated} legacy profile(s) into '{_paths.ProfilesDir}'");
                }
            }
            catch (Exception ex)
            {
                Logger?.Error($"[CharProfileServer] Failed to initialize profiles directory '{_paths.ProfilesDir}': {ex.Message}");
            }

            _router = new CharacterProfileRouter(
                this,
                this,
                maxSavesPerWindow: 6,
                windowSeconds: 5,
                membership: StoryCoopSyncServer.SharedMembership);
            _garageRouter = new PersonalGarageRouter(
                this,
                this,
                maxSavesPerWindow: 6,
                windowSeconds: 5,
                membership: StoryCoopSyncServer.SharedMembership);

            API.Events.OnPlayerDisconnected += OnPlayerDisconnected;
            API.RegisterCustomEventHandler(CoopEvents.CharSave, OnCharSave);
            API.RegisterCustomEventHandler(CoopEvents.CharReq, OnCharReq);
            API.RegisterCustomEventHandler(CoopEvents.GarageSave, OnGarageSave);
            API.RegisterCustomEventHandler(CoopEvents.GarageReq, OnGarageReq);

            Logger?.Info($"[CharProfileServer] Active v{CoopVersion.DisplayVersion} (profiles dir: {_paths.ProfilesDir}, garages dir: {_paths.GaragesDir})");
        }

        public override void OnStop()
        {
            API.Events.OnPlayerDisconnected -= OnPlayerDisconnected;
            _router?.Clear();
            _garageRouter?.Clear();
            lock (_idMapLock) { _clientToPlayerId.Clear(); }
        }

        // ============================================================
        // IServerSessionTransport implementation
        // ============================================================
        public List<ConnectedPeerInfo> SnapshotReadyPeers(int? excludeClientId = null)
        {
            var peers = new List<ConnectedPeerInfo>();
            try
            {
                foreach (var kv in API.GetAllClients())
                {
                    Client c = kv.Value;
                    if (c == null || !c.IsReady) continue;
                    if (excludeClientId.HasValue && kv.Key == excludeClientId.Value) continue;
                    peers.Add(new ConnectedPeerInfo { Id = kv.Key, Username = c.Username ?? string.Empty });
                }
            }
            catch (Exception ex)
            {
                Logger?.Warning($"[CharProfileServer] Failed listing ready clients: {ex.Message}");
            }
            return peers;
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
                if (kv.Value != null && lookup.Contains(kv.Key)) targets.Add(kv.Value);
            }
            if (targets.Count == 0) return;
            if (args != null && args.Length > 0) API.SendCustomEvent(targets, eventId, args);
            else API.SendCustomEvent(targets, eventId);
        }

        public void LogInfo(string message) => Logger?.Info(message);
        public void LogWarning(string message) => Logger?.Warning(message);

        // ============================================================
        // Event handlers
        // ============================================================
        private void OnPlayerDisconnected(object sender, Client client)
        {
            if (client == null) return;
            int playerId = 0;
            bool found = false;
            lock (_idMapLock)
            {
                if (_clientToPlayerId.TryGetValue(client, out playerId))
                {
                    _clientToPlayerId.Remove(client);
                    found = true;
                }
            }
            if (found)
            {
                _router?.HandlePlayerDisconnected(playerId, client.Username ?? string.Empty);
                _garageRouter?.HandlePlayerDisconnected(playerId);
            }
        }

        private void OnCharSave(CustomEventReceivedArgs e)
        {
            if (e?.Client == null) return;
            int? authId = GetAuthoritativePlayerId(e.Client);
            if (!authId.HasValue)
            {
                Logger?.Warning($"[CharProfileServer] Rejected profile save from unregistered client '{e.Client.Username}'");
                return;
            }
            lock (_idMapLock) { _clientToPlayerId[e.Client] = authId.Value; }
            _router?.HandleCharSave(authId.Value, e.Client.Username ?? string.Empty, e.Args, DateTime.UtcNow);
        }

        private void OnCharReq(CustomEventReceivedArgs e)
        {
            if (e?.Client == null) return;
            int? authId = GetAuthoritativePlayerId(e.Client);
            if (!authId.HasValue) return;
            lock (_idMapLock) { _clientToPlayerId[e.Client] = authId.Value; }
            _router?.HandleCharReq(authId.Value, e.Client.Username ?? string.Empty);
        }

        private void OnGarageSave(CustomEventReceivedArgs e)
        {
            if (e?.Client == null) return;
            int? authId = GetAuthoritativePlayerId(e.Client);
            if (!authId.HasValue) return;
            lock (_idMapLock) { _clientToPlayerId[e.Client] = authId.Value; }
            _garageRouter?.HandleGarageSave(authId.Value, e.Client.Username ?? string.Empty, e.Args, DateTime.UtcNow);
        }

        private void OnGarageReq(CustomEventReceivedArgs e)
        {
            if (e?.Client == null) return;
            int? authId = GetAuthoritativePlayerId(e.Client);
            if (!authId.HasValue) return;
            lock (_idMapLock) { _clientToPlayerId[e.Client] = authId.Value; }
            _garageRouter?.HandleGarageReq(authId.Value, e.Client.Username ?? string.Empty);
        }

        // ============================================================
        // IProfilePersistence implementation
        // ============================================================
        public bool SaveProfile(string username, string appearanceOnly)
        {
            try
            {
                string path = Path.Combine(_paths.ProfilesDir, ProfileStorage.BuildProfileFileName(username));
                var payload = new StoredProfileFile
                {
                    SchemaVersion = ProfileStorage.CurrentSchemaVersion,
                    Username = username ?? string.Empty,
                    UpdatedUtc = DateTime.UtcNow.ToString("O"),
                    Profile = appearanceOnly
                };
                string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                ProfileStorage.WriteTextAtomically(path, json);
                return true;
            }
            catch (Exception ex)
            {
                Logger?.Error($"[CharProfileServer] Failed saving profile for '{username}': {ex.Message}");
                return false;
            }
        }

        public string LoadProfile(string username)
        {
            try
            {
                string path = Path.Combine(_paths.ProfilesDir, ProfileStorage.BuildProfileFileName(username));
                if (!File.Exists(path))
                {
                    string legacyPath = Path.Combine(_paths.ProfilesDir, ProfileStorage.BuildLegacyProfileFileName(username));
                    if (!File.Exists(legacyPath)) return string.Empty;
                    path = legacyPath;
                }

                string raw = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

                string trimmed = raw.Trim();
                if (trimmed.StartsWith("{", StringComparison.Ordinal))
                {
                    var parsed = JsonSerializer.Deserialize<StoredProfileFile>(trimmed, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });
                    return parsed?.Profile ?? string.Empty;
                }
                return trimmed;
            }
            catch (Exception ex)
            {
                Logger?.Error($"[CharProfileServer] Failed loading profile for '{username}': {ex.Message}");
                return string.Empty;
            }
        }

        public bool SaveGarage(string username, string garageData)
        {
            try
            {
                string path = Path.Combine(_paths.GaragesDir, ProfileStorage.BuildProfileFileName(username));
                var payload = new StoredGarageFile
                {
                    SchemaVersion = PlayerGarageState.FormatVersion,
                    Username = username ?? string.Empty,
                    UpdatedUtc = DateTime.UtcNow.ToString("O"),
                    Garage = garageData ?? string.Empty
                };
                string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                ProfileStorage.WriteTextAtomically(path, json);
                return true;
            }
            catch (Exception ex)
            {
                Logger?.Error($"[GarageServer] Failed saving garage for '{username}': {ex.Message}");
                return false;
            }
        }

        public string LoadGarage(string username)
        {
            try
            {
                string path = Path.Combine(_paths.GaragesDir, ProfileStorage.BuildProfileFileName(username));
                if (!File.Exists(path)) return string.Empty;
                string raw = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
                string trimmed = raw.Trim();
                if (trimmed.StartsWith("{", StringComparison.Ordinal))
                {
                    var parsed = JsonSerializer.Deserialize<StoredGarageFile>(trimmed, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });
                    return parsed?.Garage ?? string.Empty;
                }
                return trimmed;
            }
            catch (Exception ex)
            {
                Logger?.Error($"[GarageServer] Failed loading garage for '{username}': {ex.Message}");
                return string.Empty;
            }
        }

        private int? GetAuthoritativePlayerId(Client client)
        {
            if (client == null) return null;
            try
            {
                foreach (var kv in API.GetAllClients())
                {
                    if (ReferenceEquals(kv.Value, client)) return kv.Key;
                }
            }
            catch (Exception ex)
            {
                Logger?.Warning($"[CharProfileServer] Failed resolving client ID: {ex.Message}");
            }
            return null;
        }

        private Client FindClientById(int clientId)
        {
            foreach (var kv in API.GetAllClients())
            {
                if (kv.Key == clientId) return kv.Value;
            }
            return null;
        }
    }
}
