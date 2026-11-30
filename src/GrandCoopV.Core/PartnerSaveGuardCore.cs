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

    public sealed class PartnerSaveSnapshot
    {
        public int OriginalModelHash { get; set; }
        public int OriginalMoney { get; set; }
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

    public static class PartnerBaselinePersistence
    {
        public static string Serialize(PartnerSaveSnapshot snap)
        {
            if (snap == null) return string.Empty;
            var sb = new StringBuilder(512);
            sb.Append("v=1\n");
            sb.Append("model=").Append(snap.OriginalModelHash.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("money=").Append(snap.OriginalMoney.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (snap.OriginalWeapons != null)
            {
                for (int i = 0; i < snap.OriginalWeapons.Count; i++)
                {
                    SavedWeaponEntry w = snap.OriginalWeapons[i];
                    if (w == null || w.WeaponHash == 0) continue;
                    sb.Append("w=")
                      .Append(w.WeaponHash.ToString(CultureInfo.InvariantCulture)).Append(':')
                      .Append(Math.Max(0, w.Ammo).ToString(CultureInfo.InvariantCulture)).Append(':')
                      .Append(Math.Max(0, w.TintIndex).ToString(CultureInfo.InvariantCulture)).Append(':');
                    if (w.Components != null)
                    {
                        for (int c = 0; c < w.Components.Count; c++)
                        {
                            if (c > 0) sb.Append(',');
                            sb.Append(w.Components[c].ToString(CultureInfo.InvariantCulture));
                        }
                    }
                    sb.Append('\n');
                }
            }
            return sb.ToString();
        }

        public static PartnerSaveSnapshot Deserialize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var snap = new PartnerSaveSnapshot();
            string[] lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.StartsWith("model=", StringComparison.Ordinal))
                {
                    if (int.TryParse(line.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int m))
                        snap.OriginalModelHash = m;
                }
                else if (line.StartsWith("money=", StringComparison.Ordinal))
                {
                    if (int.TryParse(line.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mon))
                        snap.OriginalMoney = mon;
                }
                else if (line.StartsWith("w=", StringComparison.Ordinal))
                {
                    string[] parts = line.Substring(2).Split(':');
                    if (parts.Length < 3) continue;
                    if (!uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint wh) || wh == 0) continue;
                    int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ammo);
                    int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tint);
                    var comps = new List<uint>();
                    if (parts.Length >= 4 && !string.IsNullOrEmpty(parts[3]))
                    {
                        string[] cParts = parts[3].Split(',');
                        for (int c = 0; c < cParts.Length; c++)
                        {
                            if (uint.TryParse(cParts[c], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint ch) && ch != 0)
                                comps.Add(ch);
                        }
                    }
                    snap.OriginalWeapons.Add(new SavedWeaponEntry
                    {
                        WeaponHash = wh,
                        Ammo = Math.Max(0, ammo),
                        TintIndex = Math.Max(0, tint),
                        Components = comps
                    });
                }
            }
            return snap;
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
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    public static class PartnerInventoryDiff
    {
        // Pure diff between the Partner's pre-session baseline and the ped's post-swap inventory.
        // Never instructs a wholesale RemoveAll(); only removes weapons and attachments added during co-op.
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
                    if (entry != null && entry.WeaponHash != 0)
                    {
                        baselineMap[entry.WeaponHash] = entry;
                    }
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
                    if (!baselineMap.ContainsKey(cur.WeaponHash))
                    {
                        plan.WeaponsToRemove.Add(cur.WeaponHash);
                    }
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
                {
                    if (!curComps.Contains(c))
                    {
                        restore.ComponentsToAdd.Add(c);
                    }
                }

                if (cur != null)
                {
                    foreach (uint c in curComps)
                    {
                        if (!origComps.Contains(c))
                        {
                            restore.ComponentsToRemove.Add(c);
                        }
                    }
                }

                bool needsChange = restore.NeedsGive ||
                                   cur.Ammo != restore.TargetAmmo ||
                                   cur.TintIndex != restore.TargetTintIndex ||
                                   restore.ComponentsToAdd.Count > 0 ||
                                   restore.ComponentsToRemove.Count > 0;
                if (needsChange)
                {
                    plan.WeaponsToRestore.Add(restore);
                }
            }

            return plan;
        }
    }

    public interface IPartnerSaveBackend
    {
        PartnerSaveSnapshot CaptureCurrentState();
        bool RestoreOriginalModelIfNeeded(int targetModelHash);
        void ApplyRestorePlan(PartnerSaveSnapshot baseline, WeaponRestorePlan plan);
        void GrantCoopWeapon(uint weaponHash, int ammo);
    }

    // Single owner of Partner session inventory, crash-recovery baseline persistence, and non-destructive restore.
    public sealed class PartnerSaveGuard
    {
        private readonly string _baselineFilePath;
        private readonly Action<string> _onWarning;

        public PartnerSaveGuard(string baselineFilePath = null, Action<string> onWarning = null)
        {
            _baselineFilePath = baselineFilePath;
            _onWarning = onWarning;
        }

        public PartnerSaveSnapshot ActiveSnapshot { get; private set; }
        public bool IsPartnerActive => ActiveSnapshot != null;
        public int CoopWalletCash { get; private set; } = -1;

        public void EnterPartnerSession(IPartnerSaveBackend backend)
        {
            if (ActiveSnapshot != null || backend == null) return;

            // Recover persisted pre-session baseline if a previous session crashed or hot-reloaded mid-session
            PartnerSaveSnapshot recovered = TryLoadPersistedBaseline();
            if (recovered != null)
            {
                ActiveSnapshot = recovered;
                return;
            }

            ActiveSnapshot = backend.CaptureCurrentState();
            TrySavePersistedBaseline(ActiveSnapshot);
        }

        public void UpdateAuthoritativeWalletBalance(int balance)
        {
            if (balance >= 0)
            {
                CoopWalletCash = balance;
            }
        }

        public void GrantSessionWeapon(IPartnerSaveBackend backend, uint weaponHash, int ammo)
        {
            if (!IsPartnerActive || backend == null || weaponHash == 0) return;
            backend.GrantCoopWeapon(weaponHash, Math.Max(0, ammo));
        }

        public void ExitPartnerSession(IPartnerSaveBackend backend, bool skipRestore = false)
        {
            if (ActiveSnapshot == null) return;
            PartnerSaveSnapshot snap = ActiveSnapshot;
            ActiveSnapshot = null;
            CoopWalletCash = -1;

            if (skipRestore || backend == null)
            {
                // Keep persisted baseline on disk across dev hot-reload so the next instance recovers the true baseline!
                return;
            }

            // CRITICAL ORDER: Swap model FIRST (SET_PLAYER_MODEL clears ped weapons in GTA V),
            // THEN capture the post-swap ped's actual inventory, THEN apply the diff!
            backend.RestoreOriginalModelIfNeeded(snap.OriginalModelHash);
            PartnerSaveSnapshot postSwapState = backend.CaptureCurrentState();
            WeaponRestorePlan plan = PartnerInventoryDiff.ComputeRestorePlan(snap, postSwapState?.OriginalWeapons);
            backend.ApplyRestorePlan(snap, plan);
            TryDeletePersistedBaseline();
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
