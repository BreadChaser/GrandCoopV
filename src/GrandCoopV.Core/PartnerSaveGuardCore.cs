using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace GrandCoopV.Core
{
    public sealed class SavedWeaponEntry
    {
        public uint WeaponHash { get; set; }
        public int Ammo { get; set; }
        public int TintIndex { get; set; }
        public List<uint> Components { get; set; } = new List<uint>();

        public SavedWeaponEntry Clone()
        {
            return new SavedWeaponEntry
            {
                WeaponHash = WeaponHash,
                Ammo = Ammo,
                TintIndex = TintIndex,
                Components = Components != null ? new List<uint>(Components) : new List<uint>()
            };
        }
    }

    public readonly struct PartnerSaveIdentity
    {
        public int ModelHash { get; }
        public int PlayTimeSeconds { get; }
        public bool IsFreemodeModel { get; }

        public PartnerSaveIdentity(int modelHash, int playTimeSeconds, bool isFreemodeModel)
        {
            ModelHash = modelHash;
            PlayTimeSeconds = playTimeSeconds;
            IsFreemodeModel = isFreemodeModel;
        }
    }

    public sealed class PartnerSaveSnapshot
    {
        public int OriginalModelHash { get; set; }
        public int OriginalMoney { get; set; }
        public int SavePlayTimeSeconds { get; set; }
        public int LastHeartbeatPlayTimeSeconds { get; set; }
        public DateTime CapturedUtc { get; set; }
        public DateTime LastHeartbeatUtc { get; set; }
        public List<SavedWeaponEntry> OriginalWeapons { get; set; } = new List<SavedWeaponEntry>();
    }

    public sealed class WeaponRestoreEntry
    {
        public uint WeaponHash { get; set; }
        public int TargetAmmo { get; set; }
        public int TargetTintIndex { get; set; }
        public bool NeedsGive { get; set; }
        public List<uint> ComponentsToAdd { get; set; } = new List<uint>();
        public List<uint> ComponentsToRemove { get; set; } = new List<uint>();
    }

    public sealed class WeaponRestorePlan
    {
        public List<uint> WeaponsToRemove { get; set; } = new List<uint>();
        public List<WeaponRestoreEntry> WeaponsToRestore { get; set; } = new List<WeaponRestoreEntry>();
    }

    public enum BaselineRecoveryOutcome
    {
        None = 0,
        RestoredNow = 1,
        RestoreFailedWillRetry = 2,
        DiscardedStaleOrMismatch = 3,
        DiscardedCorrupt = 4
    }

    public static class PartnerBaselinePersistence
    {
        public const int FormatVersion = 2;

        public static string Serialize(PartnerSaveSnapshot snap)
        {
            if (snap == null) return string.Empty;
            var body = new StringBuilder(512);
            body.Append("v=").Append(FormatVersion).Append('\n');
            body.Append("model=").Append(snap.OriginalModelHash.ToString(CultureInfo.InvariantCulture)).Append('\n');
            body.Append("money=").Append(snap.OriginalMoney.ToString(CultureInfo.InvariantCulture)).Append('\n');
            body.Append("saveId=").Append(snap.SavePlayTimeSeconds.ToString(CultureInfo.InvariantCulture)).Append('\n');
            DateTime utc = snap.CapturedUtc == default ? DateTime.UtcNow : snap.CapturedUtc.ToUniversalTime();
            body.Append("utc=").Append(utc.ToString("O", CultureInfo.InvariantCulture)).Append('\n');
            int hbSaveId = snap.LastHeartbeatPlayTimeSeconds > 0 ? snap.LastHeartbeatPlayTimeSeconds : snap.SavePlayTimeSeconds;
            DateTime hbUtc = snap.LastHeartbeatUtc == default ? utc : snap.LastHeartbeatUtc.ToUniversalTime();
            body.Append("hbSaveId=").Append(hbSaveId.ToString(CultureInfo.InvariantCulture)).Append('\n');
            body.Append("hbUtc=").Append(hbUtc.ToString("O", CultureInfo.InvariantCulture)).Append('\n');
            if (snap.OriginalWeapons != null)
            {
                for (int i = 0; i < snap.OriginalWeapons.Count; i++)
                {
                    SavedWeaponEntry w = snap.OriginalWeapons[i];
                    if (w == null || w.WeaponHash == 0) continue;
                    body.Append("w=")
                        .Append(w.WeaponHash.ToString(CultureInfo.InvariantCulture)).Append(':')
                        .Append(Math.Max(0, w.Ammo).ToString(CultureInfo.InvariantCulture)).Append(':')
                        .Append(Math.Max(0, w.TintIndex).ToString(CultureInfo.InvariantCulture)).Append(':');
                    if (w.Components != null)
                    {
                        for (int c = 0; c < w.Components.Count; c++)
                        {
                            if (c > 0) body.Append(',');
                            body.Append(w.Components[c].ToString(CultureInfo.InvariantCulture));
                        }
                    }
                    body.Append('\n');
                }
            }
            string payload = body.ToString();
            string sha = HashHelper.ComputeSha256Hex(Encoding.UTF8.GetBytes(payload), byteCount: 32, upperCase: true);
            return payload + "sha256=" + sha + "\n";
        }

        // Strict parser: requires valid v=2 header, model=, money=, saveId=, utc=, and matching SHA-256 digest.
        public static PartnerSaveSnapshot Deserialize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;

            string[] lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 6) return null;

            bool hasVersion = false;
            bool hasModel = false;
            bool hasMoney = false;
            bool hasSaveId = false;
            bool hasUtc = false;
            string expectedSha = null;
            var bodyBuilder = new StringBuilder(raw.Length);
            var snap = new PartnerSaveSnapshot();

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.StartsWith("sha256=", StringComparison.Ordinal))
                {
                    expectedSha = line.Substring(7).Trim();
                    continue;
                }

                bodyBuilder.Append(line).Append('\n');

                if (line.StartsWith("v=", StringComparison.Ordinal))
                {
                    if (!int.TryParse(line.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ver) ||
                        ver != FormatVersion)
                        return null;
                    hasVersion = true;
                }
                else if (line.StartsWith("model=", StringComparison.Ordinal))
                {
                    if (!int.TryParse(line.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) || m == 0)
                        return null;
                    snap.OriginalModelHash = m;
                    hasModel = true;
                }
                else if (line.StartsWith("money=", StringComparison.Ordinal))
                {
                    if (!int.TryParse(line.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mon) || mon < 0)
                        return null;
                    snap.OriginalMoney = mon;
                    hasMoney = true;
                }
                else if (line.StartsWith("saveId=", StringComparison.Ordinal))
                {
                    if (!int.TryParse(line.Substring(7), NumberStyles.Integer, CultureInfo.InvariantCulture, out int sid) || sid < 0)
                        return null;
                    snap.SavePlayTimeSeconds = sid;
                    hasSaveId = true;
                }
                else if (line.StartsWith("utc=", StringComparison.Ordinal))
                {
                    if (!DateTime.TryParse(line.Substring(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime dt))
                        return null;
                    snap.CapturedUtc = dt.ToUniversalTime();
                    hasUtc = true;
                }
                else if (line.StartsWith("hbSaveId=", StringComparison.Ordinal))
                {
                    if (!int.TryParse(line.Substring(9), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hbsid) || hbsid < 0)
                        return null;
                    snap.LastHeartbeatPlayTimeSeconds = hbsid;
                }
                else if (line.StartsWith("hbUtc=", StringComparison.Ordinal))
                {
                    if (!DateTime.TryParse(line.Substring(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime hbdt))
                        return null;
                    snap.LastHeartbeatUtc = hbdt.ToUniversalTime();
                }
                else if (line.StartsWith("w=", StringComparison.Ordinal))
                {
                    if (!TryParseWeaponLine(line.Substring(2), out SavedWeaponEntry entry))
                        return null;
                    snap.OriginalWeapons.Add(entry);
                }
                else
                {
                    return null;
                }
            }

            if (!hasVersion || !hasModel || !hasMoney || !hasSaveId || !hasUtc || string.IsNullOrEmpty(expectedSha))
                return null;

            string computedSha = HashHelper.ComputeSha256Hex(Encoding.UTF8.GetBytes(bodyBuilder.ToString()), byteCount: 32, upperCase: true);
            if (!string.Equals(computedSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                return null;

            if (snap.LastHeartbeatPlayTimeSeconds <= 0) snap.LastHeartbeatPlayTimeSeconds = snap.SavePlayTimeSeconds;
            if (snap.LastHeartbeatUtc == default) snap.LastHeartbeatUtc = snap.CapturedUtc;
            return snap;
        }

        private static bool TryParseWeaponLine(string value, out SavedWeaponEntry entry)
        {
            entry = null;
            string[] parts = value.Split(':');
            if (parts.Length < 3) return false;
            if (!uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint wh) || wh == 0) return false;
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ammo) || ammo < 0) return false;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tint) || tint < 0) return false;

            var comps = new List<uint>();
            if (parts.Length >= 4 && !string.IsNullOrEmpty(parts[3]))
            {
                string[] cParts = parts[3].Split(',');
                for (int c = 0; c < cParts.Length; c++)
                {
                    if (!uint.TryParse(cParts[c], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint ch) || ch == 0)
                        return false;
                    comps.Add(ch);
                }
            }

            entry = new SavedWeaponEntry { WeaponHash = wh, Ammo = ammo, TintIndex = tint, Components = comps };
            return true;
        }

        public static void SaveToFile(string path, PartnerSaveSnapshot snap)
        {
            if (string.IsNullOrWhiteSpace(path) || snap == null) return;
            ProfileStorage.WriteTextAtomically(path, Serialize(snap));
        }

        public static PartnerSaveSnapshot LoadFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            return Deserialize(File.ReadAllText(path, Encoding.UTF8));
        }

        public static void DeleteFile(string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) File.Delete(path);
        }
    }

    public static class PartnerInventoryDiff
    {
        public static WeaponRestorePlan ComputeRestorePlan(
            PartnerSaveSnapshot baseline,
            IReadOnlyList<SavedWeaponEntry> currentWeapons)
        {
            var plan = new WeaponRestorePlan();
            if (baseline == null) return plan;

            var baselineMap = new Dictionary<uint, SavedWeaponEntry>();
            if (baseline.OriginalWeapons != null)
            {
                for (int i = 0; i < baseline.OriginalWeapons.Count; i++)
                {
                    SavedWeaponEntry entry = baseline.OriginalWeapons[i];
                    if (entry != null && entry.WeaponHash != 0) baselineMap[entry.WeaponHash] = entry;
                }
            }

            var currentMap = new Dictionary<uint, SavedWeaponEntry>();
            if (currentWeapons != null)
            {
                for (int i = 0; i < currentWeapons.Count; i++)
                {
                    SavedWeaponEntry cur = currentWeapons[i];
                    if (cur == null || cur.WeaponHash == 0) continue;
                    currentMap[cur.WeaponHash] = cur;
                    if (!baselineMap.ContainsKey(cur.WeaponHash)) plan.WeaponsToRemove.Add(cur.WeaponHash);
                }
            }

            foreach (var kv in baselineMap)
            {
                uint hash = kv.Key;
                SavedWeaponEntry orig = kv.Value;
                currentMap.TryGetValue(hash, out SavedWeaponEntry cur);

                var restore = new WeaponRestoreEntry
                {
                    WeaponHash = hash,
                    TargetAmmo = Math.Max(0, orig.Ammo),
                    TargetTintIndex = Math.Max(0, orig.TintIndex),
                    NeedsGive = cur == null
                };

                var origComps = new HashSet<uint>(orig.Components ?? new List<uint>());
                var curComps = new HashSet<uint>(cur?.Components ?? new List<uint>());

                foreach (uint c in origComps)
                    if (!curComps.Contains(c)) restore.ComponentsToAdd.Add(c);

                if (cur != null)
                    foreach (uint c in curComps)
                        if (!origComps.Contains(c)) restore.ComponentsToRemove.Add(c);

                bool needsChange = restore.NeedsGive ||
                                   cur.Ammo != restore.TargetAmmo ||
                                   cur.TintIndex != restore.TargetTintIndex ||
                                   restore.ComponentsToAdd.Count > 0 ||
                                   restore.ComponentsToRemove.Count > 0;
                if (needsChange) plan.WeaponsToRestore.Add(restore);
            }

            return plan;
        }
    }

    public interface IPartnerSaveBackend
    {
        PartnerSaveIdentity GetCurrentIdentity();
        int ReadStoryPlayTimeForModel(int storyModelHash);
        PartnerSaveSnapshot CaptureCurrentState();
        bool RestoreOriginalModelIfNeeded(int targetModelHash);
        bool ApplyRestorePlan(PartnerSaveSnapshot baseline, WeaponRestorePlan plan);
        void GrantCoopWeapon(uint weaponHash, int ammo);
    }

    // Single owner of Partner session inventory, crash-recovery baseline validation, and non-destructive restore.
    public sealed class PartnerSaveGuard
    {
        public static readonly TimeSpan MaxCrashBaselineAge = TimeSpan.FromHours(4);
        public const int MaxPlayTimeDriftSeconds = 600;
        public const int MaxRestoreRetries = 3;

        private readonly string _baselineFilePath;
        private readonly Action<string> _onWarning;
        private PartnerSaveSnapshot _pendingRetrySnapshot;
        private int _retryAttemptsRemaining;
        private bool _hasUnrecoveredBaselineFile;

        public PartnerSaveGuard(string baselineFilePath = null, Action<string> onWarning = null)
        {
            _baselineFilePath = baselineFilePath;
            _onWarning = onWarning;
        }

        public PartnerSaveSnapshot ActiveSnapshot { get; private set; }
        public bool IsPartnerActive => ActiveSnapshot != null;
        public bool HasPendingRestoreRetry => !IsPartnerActive && _pendingRetrySnapshot != null && _retryAttemptsRemaining > 0;
        public int CoopWalletCash { get; private set; } = -1;

        // Evaluates any leftover crash-recovery baseline immediately on startup / role assignment.
        // Never carries a recovered file forward as the next session's baseline.
        public BaselineRecoveryOutcome RecoverOrDiscardStaleBaseline(IPartnerSaveBackend backend, DateTime nowUtc, out string userNotice)
        {
            userNotice = null;
            if (backend == null || string.IsNullOrWhiteSpace(_baselineFilePath) || !File.Exists(_baselineFilePath))
                return BaselineRecoveryOutcome.None;

            PartnerSaveSnapshot persisted = TryLoadPersistedBaseline();
            if (persisted == null)
            {
                TryDeletePersistedBaseline();
                userNotice = "Discarded incomplete crash-recovery file.";
                return BaselineRecoveryOutcome.DiscardedCorrupt;
            }

            DateTime refUtc = persisted.LastHeartbeatUtc == default ? persisted.CapturedUtc : persisted.LastHeartbeatUtc;
            TimeSpan age = nowUtc.ToUniversalTime() - refUtc;
            if (age < TimeSpan.FromMinutes(-5) || age > MaxCrashBaselineAge)
            {
                TryDeletePersistedBaselineIfMatches(persisted.CapturedUtc);
                userNotice = "Ignored old crash-recovery snapshot (save progress kept).";
                return BaselineRecoveryOutcome.DiscardedStaleOrMismatch;
            }

            PartnerSaveIdentity current = backend.GetCurrentIdentity();
            if (!current.IsFreemodeModel)
            {
                bool modelMatches = current.ModelHash == persisted.OriginalModelHash;
                bool playTimeMatches = IsPlayTimeInSessionRange(current.PlayTimeSeconds, persisted);
                if (!modelMatches || !playTimeMatches)
                {
                    TryDeletePersistedBaselineIfMatches(persisted.CapturedUtc);
                    userNotice = "Ignored crash snapshot from a different story save (current save kept).";
                    return BaselineRecoveryOutcome.DiscardedStaleOrMismatch;
                }
            }

            if (ExecuteRestore(backend, persisted))
            {
                TryDeletePersistedBaselineIfMatches(persisted.CapturedUtc);
                _hasUnrecoveredBaselineFile = false;
                userNotice = "Restored story weapons and character from previous crash.";
                return BaselineRecoveryOutcome.RestoredNow;
            }

            _pendingRetrySnapshot = persisted;
            _retryAttemptsRemaining = MaxRestoreRetries;
            _hasUnrecoveredBaselineFile = true;
            userNotice = "Could not finish restoring previous session yet — retrying automatically.";
            return BaselineRecoveryOutcome.RestoreFailedWillRetry;
        }

        public void EnterPartnerSession(IPartnerSaveBackend backend, DateTime? nowUtc = null, bool allowHotReloadCarry = false)
        {
            if (ActiveSnapshot != null || backend == null) return;

            // Never let pending retries from an earlier failed restore fire mid-session
            _pendingRetrySnapshot = null;
            _retryAttemptsRemaining = 0;

            DateTime now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
            if (allowHotReloadCarry && !_hasUnrecoveredBaselineFile)
            {
                PartnerSaveSnapshot hotReloadCarry = TryLoadRecentHotReloadBaseline(backend, now);
                if (hotReloadCarry != null)
                {
                    ActiveSnapshot = hotReloadCarry;
                    return;
                }
            }

            PartnerSaveSnapshot fresh = backend.CaptureCurrentState();
            fresh.CapturedUtc = now;
            fresh.LastHeartbeatUtc = now;
            fresh.LastHeartbeatPlayTimeSeconds = fresh.SavePlayTimeSeconds;
            ActiveSnapshot = fresh;

            // Preserve any unrecovered backup file on disk instead of overwriting it
            if (!_hasUnrecoveredBaselineFile)
            {
                TrySavePersistedBaseline(fresh);
            }
        }

        public bool RecordSessionHeartbeat(IPartnerSaveBackend backend, DateTime nowUtc)
        {
            if (!IsPartnerActive || _hasUnrecoveredBaselineFile || backend == null) return false;

            PartnerSaveIdentity current = backend.GetCurrentIdentity();
            int playTime = current.PlayTimeSeconds;
            if (playTime <= 0 && ActiveSnapshot.OriginalModelHash != 0)
            {
                playTime = backend.ReadStoryPlayTimeForModel(ActiveSnapshot.OriginalModelHash);
            }
            if (playTime > 0)
            {
                int prev = Math.Max(ActiveSnapshot.SavePlayTimeSeconds, ActiveSnapshot.LastHeartbeatPlayTimeSeconds);
                if (ActiveSnapshot.SavePlayTimeSeconds <= 0)
                    ActiveSnapshot.SavePlayTimeSeconds = playTime;
                ActiveSnapshot.LastHeartbeatPlayTimeSeconds = Math.Max(prev, playTime);
            }
            ActiveSnapshot.LastHeartbeatUtc = nowUtc.ToUniversalTime();
            TrySavePersistedBaseline(ActiveSnapshot);
            return true;
        }

        public void UpdateAuthoritativeWalletBalance(int balance)
        {
            if (balance >= 0) CoopWalletCash = balance;
        }

        public void GrantSessionWeapon(IPartnerSaveBackend backend, uint weaponHash, int ammo)
        {
            if (!IsPartnerActive || backend == null || weaponHash == 0) return;
            backend.GrantCoopWeapon(weaponHash, Math.Max(0, ammo));
        }

        public bool ExitPartnerSession(IPartnerSaveBackend backend, bool skipRestore, out string failureNotice)
        {
            failureNotice = null;
            if (ActiveSnapshot == null) return true;
            PartnerSaveSnapshot snap = ActiveSnapshot;
            ActiveSnapshot = null;
            CoopWalletCash = -1;

            if (skipRestore || backend == null) return true;

            if (ExecuteRestore(backend, snap))
            {
                TryDeletePersistedBaselineIfMatches(snap.CapturedUtc);
                _pendingRetrySnapshot = null;
                _retryAttemptsRemaining = 0;
                return true;
            }

            // Keep baseline on disk and queue automatic retries instead of silently losing it
            _pendingRetrySnapshot = snap;
            _retryAttemptsRemaining = MaxRestoreRetries;
            _hasUnrecoveredBaselineFile = true;
            failureNotice = "Story character/weapon restore did not complete — keeping backup and retrying.";
            return false;
        }

        public bool TryRetryPendingRestore(IPartnerSaveBackend backend, out string notice)
        {
            notice = null;
            if (IsPartnerActive || _pendingRetrySnapshot == null || _retryAttemptsRemaining <= 0 || backend == null)
                return false;

            _retryAttemptsRemaining--;
            PartnerSaveSnapshot target = _pendingRetrySnapshot;
            if (ExecuteRestore(backend, target))
            {
                TryDeletePersistedBaselineIfMatches(target.CapturedUtc);
                _pendingRetrySnapshot = null;
                _retryAttemptsRemaining = 0;
                _hasUnrecoveredBaselineFile = false;
                notice = "Completed delayed restore of story character and weapons.";
                return true;
            }

            if (_retryAttemptsRemaining == 0)
            {
                notice = "Restore retry failed — backup kept at partner-baseline.dat; reconnect or press Shift+F11.";
                _pendingRetrySnapshot = null;
            }
            return false;
        }

        private static bool IsPlayTimeInSessionRange(int currentPlayTimeSeconds, PartnerSaveSnapshot persisted)
        {
            if (currentPlayTimeSeconds <= 0 || persisted == null || persisted.SavePlayTimeSeconds <= 0)
                return false;
            int minSaveId = Math.Min(persisted.SavePlayTimeSeconds,
                persisted.LastHeartbeatPlayTimeSeconds > 0 ? persisted.LastHeartbeatPlayTimeSeconds : persisted.SavePlayTimeSeconds);
            int maxSaveId = Math.Max(persisted.SavePlayTimeSeconds,
                persisted.LastHeartbeatPlayTimeSeconds > 0 ? persisted.LastHeartbeatPlayTimeSeconds : persisted.SavePlayTimeSeconds);
            return currentPlayTimeSeconds >= (minSaveId - MaxPlayTimeDriftSeconds) &&
                   currentPlayTimeSeconds <= (maxSaveId + MaxPlayTimeDriftSeconds);
        }

        private bool ExecuteRestore(IPartnerSaveBackend backend, PartnerSaveSnapshot snap)
        {
            PartnerSaveIdentity before = backend.GetCurrentIdentity();
            bool modelNeededSwap = snap.OriginalModelHash != 0 && before.ModelHash != snap.OriginalModelHash;
            if (modelNeededSwap && !backend.RestoreOriginalModelIfNeeded(snap.OriginalModelHash))
            {
                _onWarning?.Invoke("PartnerSaveGuard: model restore failed; keeping persisted baseline.");
                return false;
            }

            PartnerSaveSnapshot postSwap = backend.CaptureCurrentState();
            WeaponRestorePlan plan = PartnerInventoryDiff.ComputeRestorePlan(snap, postSwap?.OriginalWeapons);
            bool applied = backend.ApplyRestorePlan(snap, plan);
            if (!applied)
            {
                _onWarning?.Invoke("PartnerSaveGuard: inventory restore failed; keeping persisted baseline.");
            }
            return applied;
        }

        private PartnerSaveSnapshot TryLoadRecentHotReloadBaseline(IPartnerSaveBackend backend, DateTime nowUtc)
        {
            if (string.IsNullOrWhiteSpace(_baselineFilePath) || !File.Exists(_baselineFilePath)) return null;
            PartnerSaveSnapshot persisted = TryLoadPersistedBaseline();
            if (persisted == null) return null;
            DateTime refUtc = persisted.LastHeartbeatUtc == default ? persisted.CapturedUtc : persisted.LastHeartbeatUtc;
            if (nowUtc - refUtc > TimeSpan.FromMinutes(10)) return null;
            PartnerSaveIdentity id = backend.GetCurrentIdentity();
            bool sameSave = id.IsFreemodeModel || IsPlayTimeInSessionRange(id.PlayTimeSeconds, persisted);
            return (id.IsFreemodeModel || id.ModelHash == persisted.OriginalModelHash) && sameSave ? persisted : null;
        }

        private void TryDeletePersistedBaselineIfMatches(DateTime expectedCapturedUtc)
        {
            if (string.IsNullOrWhiteSpace(_baselineFilePath) || !File.Exists(_baselineFilePath)) return;
            PartnerSaveSnapshot onDisk = TryLoadPersistedBaseline();
            if (onDisk == null || onDisk.CapturedUtc == expectedCapturedUtc.ToUniversalTime())
            {
                TryDeletePersistedBaseline();
            }
        }

        private PartnerSaveSnapshot TryLoadPersistedBaseline()
        {
            if (string.IsNullOrWhiteSpace(_baselineFilePath)) return null;
            try
            {
                return PartnerBaselinePersistence.LoadFromFile(_baselineFilePath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _onWarning?.Invoke("Failed loading Partner baseline: " + ex.Message);
                return null;
            }
        }

        private void TrySavePersistedBaseline(PartnerSaveSnapshot snap)
        {
            if (string.IsNullOrWhiteSpace(_baselineFilePath) || snap == null) return;
            try
            {
                PartnerBaselinePersistence.SaveToFile(_baselineFilePath, snap);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _onWarning?.Invoke("Failed saving Partner baseline: " + ex.Message);
            }
        }

        private void TryDeletePersistedBaseline()
        {
            if (string.IsNullOrWhiteSpace(_baselineFilePath)) return;
            try
            {
                PartnerBaselinePersistence.DeleteFile(_baselineFilePath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _onWarning?.Invoke("Failed deleting Partner baseline: " + ex.Message);
            }
        }
    }
}
