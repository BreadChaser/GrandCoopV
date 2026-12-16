using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    // Single platform owner for player model swaps (CHANGE_PLAYER_PED) and cached weapon/component inventory snapshotting.
    internal static class PlayerModelService
    {
        private static readonly string[] ExtraLegacyWeaponNames = new string[]
        {
            "WEAPON_CERAMICPISTOL", "WEAPON_PISTOLXM3", "WEAPON_GADGETPISTOL", "WEAPON_NAVYREVOLVER",
            "WEAPON_MILITARYRIFLE", "WEAPON_HEAVYRIFLE", "WEAPON_TACTICALRIFLE", "WEAPON_BATTLERIFLE",
            "WEAPON_TECPISTOL", "WEAPON_COMBATSHOTGUN", "WEAPON_PRECISIONRIFLE", "WEAPON_EMPLAUNCHER",
            "WEAPON_STUNGUN_MP", "WEAPON_CANDYCANE", "WEAPON_SNOWLAUNCHER"
        };

        private static readonly Dictionary<uint, string> WeaponNamesByHash = new Dictionary<uint, string>();
        private static readonly Dictionary<uint, string> ComponentNamesByHash = new Dictionary<uint, string>();
        private static readonly uint[] AllWeaponHashes = BuildWeaponCatalog(WeaponNamesByHash);
        private static readonly uint[] AllComponentHashes = BuildComponentCatalog(ComponentNamesByHash);
        private static readonly Dictionary<uint, uint[]> ValidComponentsByWeapon = new Dictionary<uint, uint[]>();

        private static uint[] BuildWeaponCatalog(Dictionary<uint, string> names)
        {
            Array raw = Enum.GetValues(typeof(WeaponHash));
            var list = new List<uint>(raw.Length + ExtraLegacyWeaponNames.Length);
            var seen = new HashSet<uint>();
            foreach (object item in raw)
            {
                WeaponHash wh = (WeaponHash)item;
                uint h = unchecked((uint)(int)wh);
                if (wh == WeaponHash.Unarmed || h == 0 || h == 0xA2719263) continue;
                if (seen.Add(h))
                {
                    list.Add(h);
                    names[h] = WeaponAttachmentCatalog.FormatFallbackName(wh.ToString());
                }
            }
            for (int i = 0; i < ExtraLegacyWeaponNames.Length; i++)
            {
                string wn = ExtraLegacyWeaponNames[i];
                uint h = WeaponAttachmentCatalog.ComputeJoaat(wn);
                if (h != 0 && seen.Add(h))
                {
                    list.Add(h);
                    names[h] = WeaponAttachmentCatalog.FormatFallbackName(wn.StartsWith("WEAPON_", StringComparison.Ordinal) ? wn.Substring(7) : wn);
                }
            }
            return list.ToArray();
        }

        private static uint[] BuildComponentCatalog(Dictionary<uint, string> names)
        {
            Array raw = Enum.GetValues(typeof(WeaponComponentHash));
            IReadOnlyDictionary<uint, string> extras = WeaponAttachmentCatalog.GetExtraComponentMap();
            var list = new List<uint>(raw.Length + extras.Count);
            var seen = new HashSet<uint>();
            foreach (object item in raw)
            {
                WeaponComponentHash comp = (WeaponComponentHash)item;
                uint h = unchecked((uint)(int)comp);
                if (comp == WeaponComponentHash.Invalid || h == 0) continue;
                if (seen.Add(h))
                {
                    list.Add(h);
                    names[h] = comp.ToString();
                }
            }
            foreach (KeyValuePair<uint, string> kv in extras)
            {
                if (kv.Key != 0 && seen.Add(kv.Key))
                {
                    list.Add(kv.Key);
                    names[kv.Key] = kv.Value;
                }
            }
            return list.ToArray();
        }

        public static string GetFriendlyWeaponName(uint weaponHash)
        {
            if (WeaponNamesByHash.TryGetValue(weaponHash, out string name) && !string.IsNullOrEmpty(name))
            {
                return name;
            }
            return "Weapon 0x" + weaponHash.ToString("X8");
        }

        // Caches only components that a given weapon actually accepts (via DOES_WEAPON_TAKE_WEAPON_COMPONENT)
        // so subsequent snapshots issue ~10 native calls per weapon instead of hundreds.
        public static uint[] GetCandidateComponentsForWeapon(uint weaponHash)
        {
            if (weaponHash == 0) return Array.Empty<uint>();
            if (ValidComponentsByWeapon.TryGetValue(weaponHash, out uint[] cached))
            {
                return cached;
            }

            var valid = new List<uint>(16);
            for (int i = 0; i < AllComponentHashes.Length; i++)
            {
                uint cHash = AllComponentHashes[i];
                if (Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, weaponHash, cHash))
                {
                    valid.Add(cHash);
                }
            }
            uint[] result = valid.ToArray();
            ValidComponentsByWeapon[weaponHash] = result;
            return result;
        }

        public static List<WeaponAttachmentInfo> GetValidAttachmentsForWeapon(uint weaponHash)
        {
            uint[] candidates = GetCandidateComponentsForWeapon(weaponHash);
            var list = new List<WeaponAttachmentInfo>(candidates.Length);
            for (int i = 0; i < candidates.Length; i++)
            {
                uint ch = candidates[i];
                ComponentNamesByHash.TryGetValue(ch, out string rawName);
                list.Add(WeaponAttachmentCatalog.ClassifyComponent(rawName, ch));
            }
            list.Sort((a, b) =>
            {
                int slotCmp = a.Slot.CompareTo(b.Slot);
                if (slotCmp != 0) return slotCmp;
                int defCmp = a.IsStockDefault.CompareTo(b.IsStockDefault);
                if (defCmp != 0) return defCmp;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        public static List<uint> GetEquippedComponents(Ped ped, uint weaponHash)
        {
            var comps = new List<uint>();
            if (ped == null || !ped.Exists() || weaponHash == 0 || weaponHash == 0xA2719263u) return comps;
            int handle = ped.Handle;
            if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, handle, weaponHash, false)) return comps;

            uint[] candidates = GetCandidateComponentsForWeapon(weaponHash);
            for (int c = 0; c < candidates.Length; c++)
            {
                uint cHash = candidates[c];
                if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, handle, weaponHash, cHash))
                {
                    comps.Add(cHash);
                }
            }
            return comps;
        }

        public static List<SavedWeaponEntry> SnapshotPedWeapons(Ped ped)
        {
#if GRANDCOOP_DEVTOOLS
            bool measureFirst = ValidComponentsByWeapon.Count == 0;
            System.Diagnostics.Stopwatch sw = measureFirst ? System.Diagnostics.Stopwatch.StartNew() : null;
#endif
            var result = new List<SavedWeaponEntry>();
            if (ped == null || !ped.Exists()) return result;

            int handle = ped.Handle;
            for (int i = 0; i < AllWeaponHashes.Length; i++)
            {
                uint wHash = AllWeaponHashes[i];
                if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, handle, wHash, false))
                    continue;

                int ammo = Math.Max(0, Function.Call<int>(Hash.GET_AMMO_IN_PED_WEAPON, handle, wHash));
                int tint = Math.Max(0, Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, handle, wHash));
                var comps = new List<uint>();
                uint[] candidates = GetCandidateComponentsForWeapon(wHash);
                for (int c = 0; c < candidates.Length; c++)
                {
                    uint cHash = candidates[c];
                    if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, handle, wHash, cHash))
                    {
                        comps.Add(cHash);
                    }
                }

                result.Add(new SavedWeaponEntry
                {
                    WeaponHash = wHash,
                    Ammo = ammo,
                    TintIndex = tint,
                    Components = comps
                });
            }
#if GRANDCOOP_DEVTOOLS
            if (sw != null)
            {
                sw.Stop();
                CoopLog.Info("First SnapshotPedWeapons captured " + result.Count + " weapons in " + sw.ElapsedMilliseconds + " ms");
            }
#endif
            return result;
        }

        public static void GiveWeaponsToPed(Ped ped, IReadOnlyList<SavedWeaponEntry> weapons, uint selectedWeaponHash)
        {
            if (ped == null || !ped.Exists() || weapons == null) return;
            int handle = ped.Handle;

            for (int i = 0; i < weapons.Count; i++)
            {
                SavedWeaponEntry sw = weapons[i];
                if (sw == null || sw.WeaponHash == 0) continue;
                int ammo = Math.Max(0, sw.Ammo);
                Function.Call(Hash.GIVE_WEAPON_TO_PED, handle, sw.WeaponHash, ammo, false, false);
                Function.Call(Hash.SET_PED_AMMO, handle, sw.WeaponHash, ammo);
                if (sw.TintIndex > 0)
                {
                    Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, handle, sw.WeaponHash, sw.TintIndex);
                }
                if (sw.Components != null)
                {
                    for (int c = 0; c < sw.Components.Count; c++)
                    {
                        uint compHash = sw.Components[c];
                        if (compHash != 0 && Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, sw.WeaponHash, compHash))
                        {
                            Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, handle, sw.WeaponHash, compHash);
                        }
                    }
                }
            }

            if (selectedWeaponHash != 0 &&
                Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, handle, selectedWeaponHash, false))
            {
                Function.Call(Hash.SET_CURRENT_PED_WEAPON, handle, selectedWeaponHash, true);
            }
        }

        // The only place the client changes the player's model.
        // Preserves health, armor, vehicle seat, and optionally weapons across GTA V's ped replacement.
        // Never SET_PLAYER_MODEL: ScriptHookVDotNet 3.7 runs natives on the script thread while the game's
        // main thread waits, and SET_PLAYER_MODEL then waits for the render thread. Right after the world
        // removes peds or vehicles (population budget, trains, cops) that wait never ends, the game freezes
        // and GTA's watchdog kills it (0xc0000005 at GTA5.exe+0xa4f448). A new ped plus CHANGE_PLAYER_PED
        // does not wait on the render thread.
        public static bool SwapPlayerModel(
            int targetModelHash,
            bool preserveWeapons,
            bool requestSyncIfNeeded = false,
            Action<Ped> onNewPedReady = null)
        {
            if (targetModelHash == 0) return false;
            Ped oldPed = Game.Player.Character;
            if (oldPed == null || !oldPed.Exists()) return false;
            if (oldPed.Model.Hash == targetModelHash) return false;

            if (requestSyncIfNeeded)
            {
                Model m = new Model(targetModelHash);
                if (!m.IsValid || !m.IsInCdImage) return false;
                if (!m.IsLoaded) m.Request(1500);
                if (!m.IsLoaded) return false;
            }
            else if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, targetModelHash))
            {
                return false;
            }

            int savedHealth = oldPed.Health;
            int savedArmor = oldPed.Armor;
            Vehicle savedVeh = null;
            int savedSeat = -2;
            if (oldPed.IsInVehicle())
            {
                Vehicle v = oldPed.CurrentVehicle;
                if (v != null && v.Exists())
                {
                    savedVeh = v;
                    int cap = Math.Max(v.PassengerCapacity, 4);
                    for (int s = -1; s < cap; s++)
                    {
                        if (Function.Call<int>(Hash.GET_PED_IN_VEHICLE_SEAT, v.Handle, s) == oldPed.Handle)
                        {
                            savedSeat = s;
                            break;
                        }
                    }
                    if (savedSeat < -1) savedSeat = -1;
                }
            }

            List<SavedWeaponEntry> savedWeapons = preserveWeapons ? SnapshotPedWeapons(oldPed) : null;
            uint selectedWeapon = preserveWeapons ? Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, oldPed.Handle) : 0u;

            Ped newPed = ReplacePlayerPed(oldPed, targetModelHash);
            Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, targetModelHash);
            if (newPed == null) return false;

            Function.Call(Hash.SET_PED_DEFAULT_COMPONENT_VARIATION, newPed.Handle);
            onNewPedReady?.Invoke(newPed);

            int maxH = Function.Call<int>(Hash.GET_PED_MAX_HEALTH, newPed.Handle);
            if (maxH < 100) maxH = 200;
            int targetHealth = Math.Max(100, Math.Min(maxH, savedHealth));
            Function.Call(Hash.SET_ENTITY_HEALTH, newPed.Handle, targetHealth, 0);
            Function.Call(Hash.SET_PED_ARMOUR, newPed.Handle, Math.Max(0, Math.Min(100, savedArmor)));

            if (preserveWeapons && savedWeapons != null)
            {
                GiveWeaponsToPed(newPed, savedWeapons, selectedWeapon);
            }

            if (savedVeh != null && savedVeh.Exists() && savedSeat >= -1)
            {
                Function.Call(Hash.SET_PED_INTO_VEHICLE, newPed.Handle, savedVeh.Handle, savedSeat);
            }

            return true;
        }

        // Creates the new ped where the old one stands, makes it the player and deletes the old ped.
        // Returns null (old ped untouched) when the new ped cannot be created or taken over.
        private static Ped ReplacePlayerPed(Ped oldPed, int targetModelHash)
        {
            Ped newPed = GameApi.CreatePed(new Model(targetModelHash), oldPed.Position, oldPed.Heading);
            if (newPed == null || !newPed.Exists()) return null;

            Function.Call(Hash.CHANGE_PLAYER_PED, Game.Player.Handle, newPed.Handle, false, false);
            Ped current = Game.Player.Character;
            if (current == null || current.Handle != newPed.Handle)
            {
                CoopLog.Warning("PlayerModelService.ReplacePlayerPed: CHANGE_PLAYER_PED did not take the new ped");
                newPed.Delete();
                return null;
            }

            // The new player ped was created by this script; release it so script cleanup never touches it.
            newPed.MarkAsNoLongerNeeded();
            if (oldPed.Exists()) oldPed.Delete();
            return newPed;
        }
    }
}
