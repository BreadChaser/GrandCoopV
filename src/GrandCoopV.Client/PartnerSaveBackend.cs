using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using RageCoop.Client.Scripting;

namespace StoryCoopSync
{
    internal sealed class GtaPartnerSaveBackend : IPartnerSaveBackend
    {
        private static readonly WeaponHash[] AllWeapons = BuildWeaponCatalog();
        private static readonly WeaponComponentHash[] AllComponents = BuildComponentCatalog();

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
                if (seen.Add(h))
                {
                    list.Add(wh);
                }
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
                if (seen.Add(h))
                {
                    list.Add(comp);
                }
            }
            return list.ToArray();
        }

        public PartnerSaveSnapshot CaptureCurrentState()
        {
            var snap = new PartnerSaveSnapshot();
            try
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return snap;

                snap.OriginalModelHash = me.Model.Hash;
                snap.OriginalMoney = Game.Player.Money;

                for (int i = 0; i < AllWeapons.Length; i++)
                {
                    WeaponHash wh = AllWeapons[i];
                    if (!me.Weapons.HasWeapon(wh)) continue;

                    uint wHash = unchecked((uint)(int)wh);
                    int ammo = 0;
                    int tint = 0;
                    try
                    {
                        Weapon w = me.Weapons[wh];
                        if (w != null) ammo = Math.Max(0, w.Ammo);
                        tint = Math.Max(0, Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, me.Handle, wHash));
                    }
                    catch (Exception ex)
                    {
                        API.Logger?.Warning("[GrandCoopV] Weapon metadata capture failed for " + wh + ": " + ex.Message);
                    }

                    var comps = new List<uint>();
                    for (int c = 0; c < AllComponents.Length; c++)
                    {
                        uint cHash = unchecked((uint)(int)AllComponents[c]);
                        if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, me.Handle, wHash, cHash))
                        {
                            comps.Add(cHash);
                        }
                    }

                    snap.OriginalWeapons.Add(new SavedWeaponEntry
                    {
                        WeaponHash = wHash,
                        Ammo = ammo,
                        TintIndex = tint,
                        Components = comps
                    });
                }
            }
            catch (Exception ex)
            {
                API.Logger?.Warning("[GrandCoopV] PartnerSaveBackend capture failed: " + ex.Message);
            }
            return snap;
        }

        public void GrantCoopWeapon(uint weaponHash, int ammo)
        {
            try
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;

                WeaponHash wh = (WeaponHash)unchecked((int)weaponHash);
                if (wh == WeaponHash.Unarmed || wh == WeaponHash.Parachute || weaponHash == 0 || weaponHash == 0xA2719263)
                    return;

                if (!me.Weapons.HasWeapon(wh))
                {
                    me.Weapons.Give(wh, Math.Max(250, ammo), false, true);
                    Notification.PostTicker("~g~Co-op Weapon Unlocked:~w~ " + wh.ToString(), false);
                }
                else
                {
                    Weapon w = me.Weapons[wh];
                    if (w != null && w.Ammo < 80 && ammo > 80)
                    {
                        w.Ammo = Math.Max(w.Ammo, ammo);
                    }
                }
            }
            catch (Exception ex)
            {
                API.Logger?.Warning("[GrandCoopV] GrantCoopWeapon failed: " + ex.Message);
            }
        }

        public void ApplyRestorePlan(PartnerSaveSnapshot baseline, WeaponRestorePlan plan)
        {
            if (baseline == null || plan == null) return;
            try
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists() && baseline.OriginalModelHash != 0 && me.Model.Hash != baseline.OriginalModelHash)
                {
                    Model m = new Model(baseline.OriginalModelHash);
                    if (m.IsValid && m.IsInCdImage)
                    {
                        m.Request(1500);
                        if (m.IsLoaded)
                        {
                            Function.Call(Hash.SET_PLAYER_MODEL, Game.Player.Handle, baseline.OriginalModelHash);
                            m.MarkAsNoLongerNeeded();
                        }
                    }
                }

                me = Game.Player.Character;
                if (me == null || !me.Exists()) return;

                // Remove only weapons granted during the co-op session; never invoke RemoveAll()
                for (int i = 0; i < plan.WeaponsToRemove.Count; i++)
                {
                    Function.Call(Hash.REMOVE_WEAPON_FROM_PED, me.Handle, plan.WeaponsToRemove[i]);
                }

                for (int i = 0; i < plan.WeaponsToRestore.Count; i++)
                {
                    WeaponRestoreEntry entry = plan.WeaponsToRestore[i];
                    WeaponHash wh = (WeaponHash)unchecked((int)entry.WeaponHash);
                    if (entry.NeedsGive || !me.Weapons.HasWeapon(wh))
                    {
                        me.Weapons.Give(wh, Math.Max(0, entry.TargetAmmo), false, false);
                    }
                    else
                    {
                        Weapon w = me.Weapons[wh];
                        if (w != null) w.Ammo = Math.Max(0, entry.TargetAmmo);
                    }

                    Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, me.Handle, entry.WeaponHash, entry.TargetTintIndex);

                    for (int r = 0; r < entry.ComponentsToRemove.Count; r++)
                    {
                        Function.Call(Hash.REMOVE_WEAPON_COMPONENT_FROM_PED, me.Handle, entry.WeaponHash, entry.ComponentsToRemove[r]);
                    }

                    for (int a = 0; a < entry.ComponentsToAdd.Count; a++)
                    {
                        Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, me.Handle, entry.WeaponHash, entry.ComponentsToAdd[a]);
                    }
                }

                // Only touch story cash if it actually drifted from the Partner's pre-session balance
                if (baseline.OriginalMoney >= 0 && Game.Player.Money != baseline.OriginalMoney)
                {
                    Game.Player.Money = baseline.OriginalMoney;
                }
            }
            catch (Exception ex)
            {
                API.Logger?.Warning("[GrandCoopV] PartnerSaveBackend restore failed: " + ex.Message);
            }
        }
    }
}
