using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GrandCoopV.Core;
using RageCoop.Client.Scripting;

namespace StoryCoopSync
{
    internal sealed class GtaPartnerSaveBackend : IPartnerSaveBackend
    {
        private static readonly WeaponHash[] TrackedStoryWeapons = new WeaponHash[]
        {
            WeaponHash.Knife, WeaponHash.Nightstick, WeaponHash.Hammer, WeaponHash.Bat, WeaponHash.Crowbar,
            WeaponHash.GolfClub, WeaponHash.Pistol, WeaponHash.CombatPistol, WeaponHash.APPistol, WeaponHash.Pistol50,
            WeaponHash.StunGun, WeaponHash.MicroSMG, WeaponHash.SMG, WeaponHash.AssaultSMG, WeaponHash.PumpShotgun,
            WeaponHash.SawnOffShotgun, WeaponHash.AssaultShotgun, WeaponHash.BullpupShotgun, WeaponHash.AssaultRifle,
            WeaponHash.CarbineRifle, WeaponHash.AdvancedRifle, WeaponHash.MG, WeaponHash.CombatMG, WeaponHash.SniperRifle,
            WeaponHash.HeavySniper, WeaponHash.GrenadeLauncher, WeaponHash.RPG, WeaponHash.Minigun, WeaponHash.Grenade,
            WeaponHash.StickyBomb, WeaponHash.SmokeGrenade, WeaponHash.Molotov, WeaponHash.PetrolCan, WeaponHash.Parachute
        };

        public PartnerSaveSnapshot CaptureCurrentState()
        {
            var snap = new PartnerSaveSnapshot();
            try
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists())
                {
                    snap.OriginalModelHash = me.Model.Hash;
                    snap.OriginalMoney = Game.Player.Money;
                    for (int i = 0; i < TrackedStoryWeapons.Length; i++)
                    {
                        WeaponHash wh = TrackedStoryWeapons[i];
                        if (me.Weapons.HasWeapon(wh))
                        {
                            snap.OriginalWeapons.Add(new SavedWeaponEntry
                            {
                                WeaponHash = unchecked((uint)(int)wh),
                                Ammo = me.Weapons[wh].Ammo
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                API.Logger?.Warning("[GrandCoopV] PartnerSaveBackend capture failed: " + ex.Message);
            }
            return snap;
        }

        public void RestoreState(PartnerSaveSnapshot snapshot)
        {
            if (snapshot == null) return;
            try
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists() && snapshot.OriginalModelHash != 0 && me.Model.Hash != snapshot.OriginalModelHash)
                {
                    Model m = new Model(snapshot.OriginalModelHash);
                    if (m.IsValid && m.IsInCdImage)
                    {
                        m.Request(1500);
                        if (m.IsLoaded)
                        {
                            Function.Call(Hash.SET_PLAYER_MODEL, Game.Player.Handle, snapshot.OriginalModelHash);
                            m.MarkAsNoLongerNeeded();
                        }
                    }
                }

                me = Game.Player.Character;
                if (me != null && me.Exists())
                {
                    me.Weapons.RemoveAll();
                    for (int i = 0; i < snapshot.OriginalWeapons.Count; i++)
                    {
                        SavedWeaponEntry w = snapshot.OriginalWeapons[i];
                        me.Weapons.Give((WeaponHash)unchecked((int)w.WeaponHash), Math.Max(0, w.Ammo), false, false);
                    }
                    if (snapshot.OriginalMoney >= 0)
                    {
                        Game.Player.Money = snapshot.OriginalMoney;
                    }
                }
            }
            catch (Exception ex)
            {
                API.Logger?.Warning("[GrandCoopV] PartnerSaveBackend restore failed: " + ex.Message);
            }
        }
    }
}
