using System;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    internal sealed class GtaPartnerSaveBackend : IPartnerSaveBackend
    {
        private static readonly int HashFreemodeMale = unchecked((int)PedHash.FreemodeMale01);
        private static readonly int HashFreemodeFemale = unchecked((int)PedHash.FreemodeFemale01);
        private static readonly int HashMichael = unchecked((int)PedHash.Michael);
        private static readonly int HashFranklin = unchecked((int)PedHash.Franklin);
        private static readonly int HashTrevor = unchecked((int)PedHash.Trevor);

        public PartnerSaveIdentity GetCurrentIdentity()
        {
            try
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return default;
                int model = me.Model.Hash;
                bool isFreemode = model == HashFreemodeMale || model == HashFreemodeFemale;
                int playTime = ReadStoryPlayTimeSeconds(model);
                return new PartnerSaveIdentity(model, playTime, isFreemode);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerSaveBackend.Identity", ex);
                return default;
            }
        }

        public int ReadStoryPlayTimeForModel(int storyModelHash)
        {
            return ReadStoryPlayTimeSeconds(storyModelHash);
        }

        private static int ReadStoryPlayTimeSeconds(int modelHash)
        {
            string statName = "SP0_TOTAL_PLAYING_TIME";
            if (modelHash == HashFranklin) statName = "SP1_TOTAL_PLAYING_TIME";
            else if (modelHash == HashTrevor) statName = "SP2_TOTAL_PLAYING_TIME";
            else if (modelHash != HashMichael) return 0;

            try
            {
                int statHash = Function.Call<int>(Hash.GET_HASH_KEY, statName);
                OutputArgument outVal = new OutputArgument();
                if (Function.Call<bool>(Hash.STAT_GET_INT, statHash, outVal, -1))
                {
                    int ms = outVal.GetResult<int>();
                    return ms > 0 ? ms / 1000 : 0;
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerSaveBackend.ReadPlayTime", ex);
            }
            return 0;
        }

        public PartnerSaveSnapshot CaptureCurrentState()
        {
            var snap = new PartnerSaveSnapshot { CapturedUtc = DateTime.UtcNow };
            try
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return snap;

                snap.OriginalModelHash = me.Model.Hash;
                snap.OriginalMoney = Game.Player.Money;
                snap.SavePlayTimeSeconds = ReadStoryPlayTimeSeconds(snap.OriginalModelHash);
                snap.OriginalWeapons = PlayerModelService.SnapshotPedWeapons(me);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerSaveBackend.Capture", ex);
            }
            return snap;
        }

        public bool RestoreOriginalModelIfNeeded(int targetModelHash)
        {
            if (targetModelHash == 0) return true;
            try
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists() && me.Model.Hash == targetModelHash) return true;

                return PlayerModelService.SwapPlayerModel(
                    targetModelHash,
                    preserveWeapons: false,
                    requestSyncIfNeeded: true);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerSaveBackend.SwapModel", ex);
                return false;
            }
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
                CoopLog.WarnThrottled("PartnerSaveBackend.GrantWeapon", ex);
            }
        }

        public bool ApplyRestorePlan(PartnerSaveSnapshot baseline, WeaponRestorePlan plan)
        {
            if (baseline == null || plan == null) return false;
            try
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return false;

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

                if (baseline.OriginalMoney >= 0 && Game.Player.Money != baseline.OriginalMoney)
                {
                    Game.Player.Money = baseline.OriginalMoney;
                }
                return true;
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerSaveBackend.Restore", ex);
                return false;
            }
        }
    }
}
