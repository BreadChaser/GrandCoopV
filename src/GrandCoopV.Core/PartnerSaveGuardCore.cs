using System;
using System.Collections.Generic;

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

    public static class PartnerInventoryDiff
    {
        // Pure diff between the Partner's pre-session baseline and their current inventory.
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
        void ApplyRestorePlan(PartnerSaveSnapshot baseline, WeaponRestorePlan plan);
        void GrantCoopWeapon(uint weaponHash, int ammo);
    }

    // Single owner of Partner session inventory, wallet balance view, and non-destructive restore.
    public sealed class PartnerSaveGuard
    {
        public PartnerSaveSnapshot ActiveSnapshot { get; private set; }
        public bool IsPartnerActive => ActiveSnapshot != null;
        public int CoopWalletCash { get; private set; } = -1;

        public void EnterPartnerSession(IPartnerSaveBackend backend)
        {
            if (ActiveSnapshot != null || backend == null) return;
            ActiveSnapshot = backend.CaptureCurrentState();
        }

        public void UpdateAuthoritativeWalletBalance(int balance)
        {
            if (balance >= 0)
            {
                CoopWalletCash = balance;
            }
        }

        public bool TrySpendCoopCash(int price)
        {
            if (price <= 0) return true;
            if (CoopWalletCash >= price)
            {
                CoopWalletCash -= price;
                return true;
            }
            return false;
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

            if (skipRestore || backend == null) return;

            PartnerSaveSnapshot current = backend.CaptureCurrentState();
            WeaponRestorePlan plan = PartnerInventoryDiff.ComputeRestorePlan(snap, current?.OriginalWeapons);
            backend.ApplyRestorePlan(snap, plan);
        }
    }
}
