using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using RageCoop.Server;
using RageCoop.Server.Scripting;

namespace StoryCoopSync
{
    public class CharacterProfileServer : ServerScript
    {
        private const int EVT_CHAR_SAVE = 0x53430010;
        private const int EVT_CHAR_REQ = 0x53430011;
        private const int EVT_CHAR_LOAD = 0x53430012;
        private const int EVT_CHAR_SYNC = 0x53430013;

        private const int MAX_PROFILE_LENGTH = 4096;

        private readonly object _lock = new object();
        private readonly Dictionary<int, string> _activeProfilesByPlayerId = new Dictionary<int, string>();
        private readonly Dictionary<Client, int> _clientToPlayerId = new Dictionary<Client, int>();

        private string _profilesDir = string.Empty;

        private sealed class StoredProfileFile
        {
            public string Username { get; set; } = string.Empty;
            public string UpdatedUtc { get; set; } = string.Empty;
            public string Profile { get; set; } = string.Empty;
        }

        public override void OnStart()
        {
            _profilesDir = Path.Combine("Resources", "Server", "StoryCoopSync", "profiles");
            try
            {
                Directory.CreateDirectory(_profilesDir);
            }
            catch (Exception ex)
            {
                Logger?.Error($"[CharProfileServer] Failed to create profiles directory '{_profilesDir}': {ex.Message}");
            }

            API.Events.OnPlayerDisconnected += OnPlayerDisconnected;
            API.RegisterCustomEventHandler(EVT_CHAR_SAVE, OnCharSave);
            API.RegisterCustomEventHandler(EVT_CHAR_REQ, OnCharReq);

            Logger?.Info($"[CharProfileServer] Active (profiles dir: {_profilesDir})");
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

        private void OnPlayerDisconnected(object sender, Client client)
        {
            if (client == null) return;

            int removedId = -1;
            lock (_lock)
            {
                if (_clientToPlayerId.TryGetValue(client, out int playerId))
                {
                    removedId = playerId;
                    _clientToPlayerId.Remove(client);
                    _activeProfilesByPlayerId.Remove(playerId);
                }
            }

            if (removedId >= 0)
            {
                Logger?.Info($"[CharProfileServer] Cleaned up active profile for disconnected player '{client.Username}' (id={removedId})");
            }
        }

        private void OnCharSave(CustomEventReceivedArgs e)
        {
            if (e?.Client == null || e.Args == null || e.Args.Length < 2)
                return;

            string profileData = e.Args[0] as string ?? string.Empty;
            int localPlayerId;
            try
            {
                localPlayerId = Convert.ToInt32(e.Args[1]);
            }
            catch
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(profileData) || profileData.Length > MAX_PROFILE_LENGTH)
                return;

            string username = e.Client.Username ?? string.Empty;
            SaveProfileToDisk(username, profileData);

            bool enabled = IsProfileEnabled(profileData);
            lock (_lock)
            {
                if (_clientToPlayerId.TryGetValue(e.Client, out int prevId) && prevId != localPlayerId)
                {
                    _activeProfilesByPlayerId.Remove(prevId);
                }
                _clientToPlayerId[e.Client] = localPlayerId;

                if (enabled)
                {
                    _activeProfilesByPlayerId[localPlayerId] = profileData;
                }
                else
                {
                    _activeProfilesByPlayerId.Remove(localPlayerId);
                }
            }

            List<Client> others = GetOtherReadyClients(e.Client);
            if (others.Count > 0)
            {
                API.SendCustomEvent(others, EVT_CHAR_SYNC, localPlayerId, profileData);
            }

            Logger?.Info($"[CharProfileServer] Saved profile for '{username}' (id={localPlayerId}, enabled={enabled}) -> synced to {others.Count} peer(s)");
        }

        private void OnCharReq(CustomEventReceivedArgs e)
        {
            if (e?.Client == null)
                return;

            int localPlayerId = -1;
            if (e.Args != null && e.Args.Length >= 1)
            {
                try
                {
                    localPlayerId = Convert.ToInt32(e.Args[0]);
                }
                catch
                {
                    localPlayerId = -1;
                }
            }

            string username = e.Client.Username ?? string.Empty;
            string savedProfile = LoadProfileFromDisk(username) ?? string.Empty;

            // Always reply with EVT_CHAR_LOAD (empty string if no saved profile yet) so client stops retrying
            e.Client.SendCustomEvent(EVT_CHAR_LOAD, savedProfile);

            bool ownEnabled = !string.IsNullOrEmpty(savedProfile) && IsProfileEnabled(savedProfile);
            var peersSnapshot = new List<KeyValuePair<int, string>>();

            lock (_lock)
            {
                if (localPlayerId >= 0)
                {
                    if (_clientToPlayerId.TryGetValue(e.Client, out int prevId) && prevId != localPlayerId)
                    {
                        _activeProfilesByPlayerId.Remove(prevId);
                    }
                    _clientToPlayerId[e.Client] = localPlayerId;

                    if (ownEnabled)
                    {
                        _activeProfilesByPlayerId[localPlayerId] = savedProfile;
                    }
                    else
                    {
                        _activeProfilesByPlayerId.Remove(localPlayerId);
                    }
                }

                foreach (var kv in _activeProfilesByPlayerId)
                {
                    if (kv.Key != localPlayerId && !string.IsNullOrEmpty(kv.Value))
                    {
                        peersSnapshot.Add(kv);
                    }
                }
            }

            // Send all currently connected peers' active profiles to the requester
            foreach (var kv in peersSnapshot)
            {
                e.Client.SendCustomEvent(EVT_CHAR_SYNC, kv.Key, kv.Value);
            }

            // If requester has an active saved profile, also broadcast it to other connected players
            if (localPlayerId >= 0 && ownEnabled)
            {
                List<Client> others = GetOtherReadyClients(e.Client);
                if (others.Count > 0)
                {
                    API.SendCustomEvent(others, EVT_CHAR_SYNC, localPlayerId, savedProfile);
                }
            }

            Logger?.Info($"[CharProfileServer] Profile request from '{username}' (id={localPlayerId}) -> loaded={!string.IsNullOrEmpty(savedProfile)}, sent {peersSnapshot.Count} peer profile(s)");
        }

        private List<Client> GetOtherReadyClients(Client exclude)
        {
            var others = new List<Client>();
            try
            {
                foreach (var kv in API.GetAllClients())
                {
                    Client c = kv.Value;
                    if (c != null && c.IsReady && c != exclude)
                    {
                        others.Add(c);
                    }
                }
            }
            catch { }
            return others;
        }

        private string GetProfileFilePath(string username)
        {
            string safeName = SanitizeUsername(username);
            return Path.Combine(_profilesDir, safeName + ".json");
        }

        private static string SanitizeUsername(string username)
        {
            if (string.IsNullOrWhiteSpace(username))
                return "player";

            var sb = new StringBuilder(username.Length);
            for (int i = 0; i < username.Length && sb.Length < 48; i++)
            {
                char ch = username[i];
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')
                {
                    sb.Append(char.ToLowerInvariant(ch));
                }
                else
                {
                    sb.Append('_');
                }
            }

            string result = sb.ToString().Trim('_', '-');
            return string.IsNullOrEmpty(result) ? "player" : result;
        }

        private void SaveProfileToDisk(string username, string profileData)
        {
            try
            {
                Directory.CreateDirectory(_profilesDir);
                string path = GetProfileFilePath(username);
                var payload = new StoredProfileFile
                {
                    Username = username ?? string.Empty,
                    UpdatedUtc = DateTime.UtcNow.ToString("O"),
                    Profile = profileData
                };
                string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(path, json, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Logger?.Error($"[CharProfileServer] Failed saving profile for '{username}': {ex.Message}");
            }
        }

        private string LoadProfileFromDisk(string username)
        {
            try
            {
                string path = GetProfileFilePath(username);
                if (!File.Exists(path))
                    return string.Empty;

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

                // Fallback if file contains raw compact profile string directly
                return trimmed;
            }
            catch (Exception ex)
            {
                Logger?.Error($"[CharProfileServer] Failed loading profile for '{username}': {ex.Message}");
                return string.Empty;
            }
        }

        private static bool IsProfileEnabled(string profileData)
        {
            if (string.IsNullOrWhiteSpace(profileData))
                return false;

            string[] parts = profileData.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.StartsWith("en=", StringComparison.OrdinalIgnoreCase))
                {
                    string val = part.Substring(3).Trim();
                    return val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
            }
            return false;
        }
    }
}
