using System;
using System.Collections.Generic;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public interface IProfilePersistence
    {
        bool SaveProfile(string username, string appearanceOnly);
        string LoadProfile(string username);
    }

    // Pure, testable character-profile coordinator enforcing authoritative sender IDs,
    // size limits, sliding-window rate limits, explicit client error replies, and peer appearance sync.
    public sealed class CharacterProfileRouter
    {
        private readonly object _lock = new object();
        private readonly Dictionary<int, string> _activeProfilesByPlayerId = new Dictionary<int, string>();
        private readonly SaveRateLimiter _rateLimiter;
        private readonly IServerSessionTransport _transport;
        private readonly IProfilePersistence _persistence;
        private readonly SessionMembership _membership;

        public CharacterProfileRouter(
            IServerSessionTransport transport,
            IProfilePersistence persistence,
            int maxSavesPerWindow = 6,
            int windowSeconds = 5,
            SessionMembership membership = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
            _rateLimiter = new SaveRateLimiter(maxSavesPerWindow, windowSeconds);
            _membership = membership;
        }

        private bool IsPeerAccepted(int playerId) => _membership == null || _membership.IsAccepted(playerId);

        public void HandlePlayerDisconnected(int playerId, string username)
        {
            bool removed;
            lock (_lock)
            {
                removed = _activeProfilesByPlayerId.Remove(playerId);
                _rateLimiter.Remove(playerId);
            }
            if (removed)
            {
                _transport.LogInfo($"[CharProfileServer] Cleaned up active profile for disconnected player '{username}' (id={playerId})");
            }
        }

        public bool HandleCharSave(int playerId, string username, object[] args, DateTime nowUtc)
        {
            if (!IsPeerAccepted(playerId))
            {
                _transport.LogWarning($"[CharProfileServer] Ignored profile save from unaccepted peer '{username}' (id={playerId})");
                return false;
            }

            string rawPayload = (args != null && args.Length > 0) ? args[0] as string : null;
            if (string.IsNullOrWhiteSpace(rawPayload))
            {
                _transport.LogWarning($"[CharProfileServer] Rejected empty profile save from '{username}'");
                _transport.SendToClient(playerId, CoopEvents.CoopCmd, "PROFILE_SAVE_ERR", "Profile payload was empty.");
                return false;
            }

            if (rawPayload.Length > ProfileStorage.MaxProfileLength)
            {
                _transport.LogWarning($"[CharProfileServer] Rejected oversized profile save ({rawPayload.Length} > {ProfileStorage.MaxProfileLength} chars) from '{username}'");
                _transport.SendToClient(playerId, CoopEvents.CoopCmd, "PROFILE_SAVE_ERR", $"Profile exceeds {ProfileStorage.MaxProfileLength} character limit.");
                return false;
            }

            bool allowed;
            lock (_lock) { allowed = _rateLimiter.Allow(playerId, nowUtc); }
            if (!allowed)
            {
                _transport.LogWarning($"[CharProfileServer] Rate-limited profile save from '{username}' (id={playerId})");
                _transport.SendToClient(playerId, CoopEvents.CoopCmd, "PROFILE_SAVE_ERR", "Saving too quickly; please wait a moment.");
                return false;
            }

            string appearanceOnly = ProfileStorage.ExtractAppearanceOnly(rawPayload);
            if (!ProfileStorage.TryExtractVoiceToken(appearanceOnly, out _))
            {
                string existing = _persistence.LoadProfile(username ?? string.Empty);
                appearanceOnly = ProfileStorage.PreserveVoiceIfOmitted(existing, appearanceOnly);
            }
            if (!_persistence.SaveProfile(username ?? string.Empty, appearanceOnly))
            {
                _transport.SendToClient(playerId, CoopEvents.CoopCmd, "PROFILE_SAVE_ERR", "Server failed to write profile to disk.");
                return false;
            }

            bool enabled = ProfileStorage.IsProfileEnabled(appearanceOnly);
            lock (_lock)
            {
                if (enabled) _activeProfilesByPlayerId[playerId] = appearanceOnly;
                else _activeProfilesByPlayerId.Remove(playerId);
            }

            List<int> others = GetOtherPeerIds(playerId);
            if (others.Count > 0)
            {
                _transport.SendToClients(others, CoopEvents.CharSync, new CharSyncMessage(playerId, appearanceOnly).Encode());
            }

            _transport.LogInfo($"[CharProfileServer] Saved profile for '{username}' (id={playerId}, enabled={enabled}, chars={appearanceOnly.Length}) -> synced to {others.Count} peer(s)");
            return true;
        }

        public void HandleCharReq(int playerId, string username)
        {
            if (!IsPeerAccepted(playerId))
            {
                _transport.LogWarning($"[CharProfileServer] Ignored profile request from unaccepted peer '{username}' (id={playerId})");
                return;
            }

            string savedProfile = _persistence.LoadProfile(username ?? string.Empty) ?? string.Empty;
            _transport.SendToClient(playerId, CoopEvents.CharLoad, savedProfile);

            bool ownEnabled = !string.IsNullOrEmpty(savedProfile) && ProfileStorage.IsProfileEnabled(savedProfile);
            string ownAppearance = ProfileStorage.ExtractAppearanceOnly(savedProfile);
            var peersSnapshot = new List<KeyValuePair<int, string>>();

            lock (_lock)
            {
                if (ownEnabled) _activeProfilesByPlayerId[playerId] = ownAppearance;
                else _activeProfilesByPlayerId.Remove(playerId);

                foreach (var kv in _activeProfilesByPlayerId)
                {
                    if (kv.Key != playerId && !string.IsNullOrEmpty(kv.Value))
                    {
                        peersSnapshot.Add(kv);
                    }
                }
            }

            for (int i = 0; i < peersSnapshot.Count; i++)
            {
                var kv = peersSnapshot[i];
                _transport.SendToClient(playerId, CoopEvents.CharSync, new CharSyncMessage(kv.Key, kv.Value).Encode());
            }

            if (ownEnabled)
            {
                List<int> others = GetOtherPeerIds(playerId);
                if (others.Count > 0)
                {
                    _transport.SendToClients(others, CoopEvents.CharSync, new CharSyncMessage(playerId, ownAppearance).Encode());
                }
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _activeProfilesByPlayerId.Clear();
                _rateLimiter.Clear();
            }
        }

        private List<int> GetOtherPeerIds(int excludeId)
        {
            List<ConnectedPeerInfo> peers = _transport.SnapshotReadyPeers(excludeClientId: excludeId);
            var ids = new List<int>(peers.Count);
            for (int i = 0; i < peers.Count; i++)
            {
                int id = unchecked((int)peers[i].Id);
                if (IsPeerAccepted(id)) ids.Add(id);
            }
            return ids;
        }
    }
}
