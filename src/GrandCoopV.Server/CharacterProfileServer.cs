using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Server;
using RageCoop.Server.Scripting;

namespace StoryCoopSync
{
    public class CharacterProfileServer : ServerScript
    {
        private readonly object _lock = new object();
        private readonly Dictionary<int, string> _activeProfilesByPlayerId = new Dictionary<int, string>();
        private readonly Dictionary<Client, int> _clientToPlayerId = new Dictionary<Client, int>();
        private readonly SaveRateLimiter _saveRateLimiter = new SaveRateLimiter(maxEventsInWindow: 6, windowSeconds: 5);

        private ServerPaths _paths;

        private sealed class StoredProfileFile
        {
            public int SchemaVersion { get; set; } = ProfileStorage.CurrentSchemaVersion;
            public string Username { get; set; } = string.Empty;
            public string UpdatedUtc { get; set; } = string.Empty;
            public string Profile { get; set; } = string.Empty;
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
                MigrateLegacyProfilesIfPresent();
            }
            catch (Exception ex)
            {
                Logger?.Error($"[CharProfileServer] Failed to initialize profiles directory '{_paths.ProfilesDir}': {ex.Message}");
            }

            API.Events.OnPlayerDisconnected += OnPlayerDisconnected;
            API.RegisterCustomEventHandler(CoopEvents.CharSave, OnCharSave);
            API.RegisterCustomEventHandler(CoopEvents.CharReq, OnCharReq);

            Logger?.Info($"[CharProfileServer] Active v{CoopVersion.DisplayVersion} (profiles dir: {_paths.ProfilesDir})");
        }

        public override void OnStop()
        {
            API.Events.OnPlayerDisconnected -= OnPlayerDisconnected;
            lock (_lock)
            {
                _activeProfilesByPlayerId.Clear();
                _clientToPlayerId.Clear();
            }
        }

        private void MigrateLegacyProfilesIfPresent()
        {
            if (string.Equals(_paths.LegacyProfilesDir, _paths.ProfilesDir, StringComparison.OrdinalIgnoreCase))
                return;
            if (!Directory.Exists(_paths.LegacyProfilesDir))
                return;

            string[] legacyFiles = Directory.GetFiles(_paths.LegacyProfilesDir, "*.json");
            int migrated = 0;
            for (int i = 0; i < legacyFiles.Length; i++)
            {
                string src = legacyFiles[i];
                string dst = Path.Combine(_paths.ProfilesDir, Path.GetFileName(src));
                if (File.Exists(dst)) continue;
                try
                {
                    File.Copy(src, dst, overwrite: false);
                    migrated++;
                }
                catch (Exception ex)
                {
                    Logger?.Warning($"[CharProfileServer] Skipped migrating legacy profile '{src}': {ex.Message}");
                }
            }
            if (migrated > 0)
            {
                Logger?.Info($"[CharProfileServer] Migrated {migrated} legacy profile(s) into '{_paths.ProfilesDir}'");
            }
        }

        private int? GetAuthoritativePlayerId(Client client)
        {
            if (client == null) return null;
            try
            {
                foreach (var kv in API.GetAllClients())
                {
                    if (ReferenceEquals(kv.Value, client))
                        return kv.Key;
                }
            }
            catch (Exception ex)
            {
                Logger?.Warning($"[CharProfileServer] Failed resolving client ID: {ex.Message}");
            }
            return null;
        }

        private void OnPlayerDisconnected(object sender, Client client)
        {
            if (client == null) return;

            int removedId = 0;
            bool hadEntry = false;
            lock (_lock)
            {
                if (_clientToPlayerId.TryGetValue(client, out int playerId))
                {
                    removedId = playerId;
                    hadEntry = true;
                    _clientToPlayerId.Remove(client);
                    _activeProfilesByPlayerId.Remove(playerId);
                    _saveRateLimiter.Remove(playerId);
                }
            }

            if (hadEntry)
            {
                Logger?.Info($"[CharProfileServer] Cleaned up active profile for disconnected player '{client.Username}' (id={removedId})");
            }
        }

        private void OnCharSave(CustomEventReceivedArgs e)
        {
            if (e?.Client == null || e.Args == null || e.Args.Length < 1)
                return;

            string rawPayload = e.Args[0] as string;
            if (string.IsNullOrWhiteSpace(rawPayload))
            {
                Logger?.Warning($"[CharProfileServer] Rejected empty profile save from '{e.Client.Username}'");
                e.Client.SendCustomEvent(CoopEvents.CoopCmd, "PROFILE_SAVE_ERR", "Profile payload was empty.");
                return;
            }

            if (rawPayload.Length > ProfileStorage.MaxProfileLength)
            {
                Logger?.Warning($"[CharProfileServer] Rejected oversized profile save ({rawPayload.Length} > {ProfileStorage.MaxProfileLength} chars) from '{e.Client.Username}'");
                e.Client.SendCustomEvent(CoopEvents.CoopCmd, "PROFILE_SAVE_ERR", $"Profile exceeds {ProfileStorage.MaxProfileLength} character limit.");
                return;
            }

            int? authId = GetAuthoritativePlayerId(e.Client);
            if (!authId.HasValue)
            {
                Logger?.Warning($"[CharProfileServer] Rejected profile save from unregistered client '{e.Client.Username}'");
                return;
            }
            int playerId = authId.Value;

            bool allowed;
            lock (_lock)
            {
                allowed = _saveRateLimiter.Allow(playerId, DateTime.UtcNow);
            }
            if (!allowed)
            {
                Logger?.Warning($"[CharProfileServer] Rate-limited profile save from '{e.Client.Username}' (id={playerId})");
                e.Client.SendCustomEvent(CoopEvents.CoopCmd, "PROFILE_SAVE_ERR", "Saving too quickly; please wait a moment.");
                return;
            }

            string username = e.Client.Username ?? string.Empty;
            string appearanceOnly = ProfileStorage.ExtractAppearanceOnly(rawPayload);
            if (!SaveProfileToDisk(username, appearanceOnly))
            {
                e.Client.SendCustomEvent(CoopEvents.CoopCmd, "PROFILE_SAVE_ERR", "Server failed to write profile to disk.");
                return;
            }

            bool enabled = ProfileStorage.IsProfileEnabled(appearanceOnly);

            lock (_lock)
            {
                if (_clientToPlayerId.TryGetValue(e.Client, out int prevId) && prevId != playerId)
                {
                    _activeProfilesByPlayerId.Remove(prevId);
                }
                _clientToPlayerId[e.Client] = playerId;

                if (enabled)
                {
                    _activeProfilesByPlayerId[playerId] = appearanceOnly;
                }
                else
                {
                    _activeProfilesByPlayerId.Remove(playerId);
                }
            }

            List<Client> others = GetOtherReadyClients(e.Client);
            if (others.Count > 0)
            {
                API.SendCustomEvent(others, CoopEvents.CharSync, playerId, appearanceOnly);
            }

            Logger?.Info($"[CharProfileServer] Saved profile for '{username}' (id={playerId}, enabled={enabled}, chars={appearanceOnly.Length}) -> synced to {others.Count} peer(s)");
        }

        private void OnCharReq(CustomEventReceivedArgs e)
        {
            if (e?.Client == null)
                return;

            int? authId = GetAuthoritativePlayerId(e.Client);
            string username = e.Client.Username ?? string.Empty;
            string savedProfile = LoadProfileFromDisk(username) ?? string.Empty;

            e.Client.SendCustomEvent(CoopEvents.CharLoad, savedProfile);

            bool ownEnabled = !string.IsNullOrEmpty(savedProfile) && ProfileStorage.IsProfileEnabled(savedProfile);
            string ownAppearance = ProfileStorage.ExtractAppearanceOnly(savedProfile);
            var peersSnapshot = new List<KeyValuePair<int, string>>();

            lock (_lock)
            {
                if (authId.HasValue)
                {
                    int playerId = authId.Value;
                    if (_clientToPlayerId.TryGetValue(e.Client, out int prevId) && prevId != playerId)
                    {
                        _activeProfilesByPlayerId.Remove(prevId);
                    }
                    _clientToPlayerId[e.Client] = playerId;

                    if (ownEnabled)
                    {
                        _activeProfilesByPlayerId[playerId] = ownAppearance;
                    }
                    else
                    {
                        _activeProfilesByPlayerId.Remove(playerId);
                    }
                }

                foreach (var kv in _activeProfilesByPlayerId)
                {
                    if ((!authId.HasValue || kv.Key != authId.Value) && !string.IsNullOrEmpty(kv.Value))
                    {
                        peersSnapshot.Add(kv);
                    }
                }
            }

            foreach (var kv in peersSnapshot)
            {
                e.Client.SendCustomEvent(CoopEvents.CharSync, kv.Key, kv.Value);
            }

            if (authId.HasValue && ownEnabled)
            {
                List<Client> others = GetOtherReadyClients(e.Client);
                if (others.Count > 0)
                {
                    API.SendCustomEvent(others, CoopEvents.CharSync, authId.Value, ownAppearance);
                }
            }

            Logger?.Info($"[CharProfileServer] Profile request from '{username}' (id={(authId.HasValue ? authId.Value.ToString() : "unknown")}) -> loaded={!string.IsNullOrEmpty(savedProfile)}, sent {peersSnapshot.Count} peer profile(s)");
        }

        private List<Client> GetOtherReadyClients(Client exclude)
        {
            var others = new List<Client>();
            try
            {
                foreach (var kv in API.GetAllClients())
                {
                    Client c = kv.Value;
                    if (c != null && c.IsReady && !ReferenceEquals(c, exclude))
                    {
                        others.Add(c);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger?.Warning($"[CharProfileServer] Failed listing ready clients: {ex.Message}");
            }
            return others;
        }

        private string GetProfileFilePath(string username)
        {
            return Path.Combine(_paths.ProfilesDir, ProfileStorage.BuildProfileFileName(username));
        }

        private bool SaveProfileToDisk(string username, string profileData)
        {
            try
            {
                string path = GetProfileFilePath(username);
                var payload = new StoredProfileFile
                {
                    SchemaVersion = ProfileStorage.CurrentSchemaVersion,
                    Username = username ?? string.Empty,
                    UpdatedUtc = DateTime.UtcNow.ToString("O"),
                    Profile = profileData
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

        private string LoadProfileFromDisk(string username)
        {
            try
            {
                string path = GetProfileFilePath(username);
                if (!File.Exists(path))
                {
                    // Seamless fallback to legacy slug-only filename if present
                    string legacyPath = Path.Combine(_paths.ProfilesDir, ProfileStorage.BuildLegacyProfileFileName(username));
                    if (!File.Exists(legacyPath))
                        return string.Empty;
                    path = legacyPath;
                }

                string raw = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw))
                    return string.Empty;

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
    }
}
