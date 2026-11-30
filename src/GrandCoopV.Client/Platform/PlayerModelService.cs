using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    // Single platform owner for SET_PLAYER_MODEL and cached weapon/component inventory snapshotting.
    internal static class PlayerModelService
    {
        private static readonly WeaponHash[] AllWeapons = BuildWeaponCatalog();
        private static readonly WeaponComponentHash[] AllComponents = BuildComponentCatalog();
        private static readonly Dictionary<uint, uint[]> ValidComponentsByWeapon = new Dictionary<uint, uint[]>();

        private static WeaponHash[] BuildWeaponCatalog()
        {
            Array raw = Enum.GetValues(typeof(WeaponHash));
            var list = new List<WeaponHash>(raw.Length);
            var seen = new HashSet<uint>();
            foreach (object item in raw)
            {
                WeaponHash wh = (WeaponHash)item;
                uint h = unchecked((uint)(int)wh);
                if (wh == WeaponHash.Unarmed || h == 0 || h == 0xA2719263) continue;
                if (seen.Add(h)) list.Add(wh);
            }
            return list.ToArray();
        }

        private static WeaponComponentHash[] BuildComponentCatalog()
        {
            Array raw = Enum.GetValues(typeof(WeaponComponentHash));
            var list = new List<WeaponComponentHash>(raw.Length);
            var seen = new HashSet<uint>();
            foreach (object item in raw)
            {
                WeaponComponentHash comp = (WeaponComponentHash)item;
                uint h = unchecked((uint)(int)comp);
                if (comp == WeaponComponentHash.Invalid || h == 0) continue;
                if (seen.Add(h)) list.Add(comp);
            }
            return list.ToArray();
        }

        // Caches only components that a given weapon actually accepts (via DOES_WEAPON_TAKE_WEAPON_COMPONENT)
        // so subsequent snapshots issue ~10 native calls per weapon instead of hundreds.
        private static uint[] GetCandidateComponentsForWeapon(uint weaponHash)
        {
            if (ValidComponentsByWeapon.TryGetValue(weaponHash, out uint[] cached))
            {
                return cached;
            }

            var valid = new List<uint>(16);
            for (int i = 0; i < AllComponents.Length; i++)
            {
                uint cHash = unchecked((uint)(int)AllComponents[i]);
                if (Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, weaponHash, cHash))
                {
                    valid.Add(cHash);
                }
            }
            uint[] result = valid.ToArray();
            ValidComponentsByWeapon[weaponHash] = result;
            return result;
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
            for (int i = 0; i < AllWeapons.Length; i++)
            {
                uint wHash = unchecked((uint)(int)AllWeapons[i]);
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
                        Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, handle, sw.WeaponHash, sw.Components[c]);
                    }
                }
            }

            if (selectedWeaponHash != 0 &&
                Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, handle, selectedWeaponHash, false))
            {
                Function.Call(Hash.SET_CURRENT_PED_WEAPON, handle, selectedWeaponHash, true);
            }
        }

        // Single SET_PLAYER_MODEL call site in the entire client.
        // Preserves health, armor, vehicle seat, and optionally weapons across GTA V's ped replacement.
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

            Function.Call(Hash.SET_PLAYER_MODEL, Game.Player.Handle, targetModelHash);
            Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, targetModelHash);

            Ped newPed = Game.Player.Character;
            if (newPed == null || !newPed.Exists()) return false;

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
    }
}
