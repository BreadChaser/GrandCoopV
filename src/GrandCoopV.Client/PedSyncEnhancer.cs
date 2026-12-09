using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    public partial class StoryCoopSyncClient
    {
        private readonly Dictionary<int, DateTime> _lastRemoteWeaponVisualRepairAt = new Dictionary<int, DateTime>();

        // ============================================================
        // GUN & GUN-FLASHLIGHT ANTI-FLICKER (FIXES RageCoop CheckCurrentWeapon LOOP!)
        // ============================================================
        private void StabilizeRemotePedWeapons()
        {
            Ped localPed = Game.Player.Character;
            if (localPed != null && localPed.Exists())
            {
                RemotePedAnimStabilizer.LearnWeaponHash(unchecked((uint)(int)localPed.Weapons.Current.Hash));
                _stabPedWeaponFixes += RemotePedAnimStabilizer.SweepOrphanedWorldWeaponProps(localPed.Position, _missionProps.IsManagedHandle);
            }

            if (_pedsByIdField == null || _spWeaponObjField == null || _spCurWeaponHashProp == null) return;

            Dictionary<int, SyncedPed> dp = null;
            try { dp = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>; }
            catch (Exception ex) { CoopLog.WarnThrottled("PedSync.StabilizeWeapons.ReadPedsDict", ex); return; }
            if (dp == null || dp.Count == 0) return;

            List<SyncedPed> snapshot;
            try { snapshot = new List<SyncedPed>(dp.Values); }
            catch (Exception ex) { CoopLog.WarnThrottled("PedSync.StabilizeWeapons.SnapshotPeds", ex); return; }

            if (!_isHost)
                RemotePedAnimStabilizer.ShieldPartnerAttachedPeds(snapshot, API.Players, GetHostRemotePed, GetRemotePlayerPed, localPed);
            else
                RemotePedAnimStabilizer.PruneHostRemoteStoryAllyClones(snapshot, API.Players, GetRemotePlayerPed);

            for (int i = 0; i < snapshot.Count; i++)
            {
                SyncedPed sp = snapshot[i];
                if (sp == null || sp.IsLocal) continue;
                Ped p = sp.MainPed;

                try
                {
                    // Floating-weapon fix: remove standalone weapon props even when MainPed has despawned (MainPed=NULL).
                    if (RemotePedAnimStabilizer.DeleteOrphanedWeaponProp(sp, p)) _stabPedWeaponFixes++;
                    if (p == null || !p.Exists() || p.IsDead) continue;

                    uint syncedWep = (uint)_spCurWeaponHashProp.GetValue(sp, null);
                    bool disarmedByGuard = _isHost && _missionTriggerGuard.IsRemotePedDisarmed(p.Handle);
                    uint targetWep = MissionTriggerGuardPolicy.ResolveEffectiveRemoteWeaponHash(syncedWep, disarmedByGuard);
                    if (disarmedByGuard && syncedWep != targetWep && _spCurWeaponHashProp.CanWrite)
                    {
                        _spCurWeaponHashProp.SetValue(sp, targetWep, null);
                    }
                    RemotePedAnimStabilizer.LearnWeaponHash(syncedWep);
                    RemotePedAnimStabilizer.LearnWeaponHash(targetWep);
                    uint curWep = (uint)(int)p.Weapons.Current.Hash;
                    RemotePedAnimStabilizer.LearnWeaponHash(curWep);

                    // Pre-empt RAGECOOP's CheckCurrentWeapon() (which calls RemoveAll + CREATE_WEAPON_OBJECT in mid-air
                    // and leaks floating guns whenever a remote ped switches weapons or rides in a car).
                    // Wait for HAS_WEAPON_ASSET_LOADED before equipping Online DLC weapons so they never spawn invisible.
                    if (targetWep != 0 && curWep != targetWep)
                    {
                        if (targetWep == 0xA2719263u)
                        {
                            Function.Call(Hash.SET_CURRENT_PED_WEAPON, p.Handle, targetWep, true);
                            curWep = (uint)(int)p.Weapons.Current.Hash;
                            _stabPedWeaponFixes++;
                        }
                        else if (!Function.Call<bool>(Hash.HAS_WEAPON_ASSET_LOADED, targetWep))
                        {
                            Function.Call(Hash.REQUEST_WEAPON_ASSET, targetWep, 31, 0);
                            _spWeaponObjField.SetValue(sp, p);
                            continue;
                        }
                        else
                        {
                            if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, p.Handle, targetWep, false))
                            {
                                Function.Call(Hash.GIVE_WEAPON_TO_PED, p.Handle, targetWep, 999, false, true);
                            }
                            Function.Call(Hash.SET_CURRENT_PED_WEAPON, p.Handle, targetWep, true);
                            curWep = (uint)(int)p.Weapons.Current.Hash;
                            RemotePedAnimStabilizer.LearnWeaponHash(curWep);
                            _stabPedWeaponFixes++;
                        }
                    }

                    // If seated in a vehicle with a weapon GTA V holsters inside the cabin (e.g. non-driveby weapon or
                    // non-aiming passenger), keep CurrentWeaponHash aligned with the ped's actual seated weapon so
                    // RAGECOOP does not keep calling CREATE_WEAPON_OBJECT behind the moving vehicle.
                    if (p.IsInVehicle() && curWep != targetWep && !p.IsAiming && !p.IsShooting && _spCurWeaponHashProp.CanWrite)
                    {
                        _spCurWeaponHashProp.SetValue(sp, curWep, null);
                        targetWep = curWep;
                        _stabPedWeaponFixes++;
                    }

                    // Fix Bug #1: RageCoop's WeaponComponents.Compare triggers MainPed.Weapons.RemoveAll() +
                    // CREATE_WEAPON_OBJECT on EVERY full-sync packet (both when null AND when components differ).
                    // RemoteWeaponAttachmentSync already applies components cleanly via GIVE_WEAPON_COMPONENT_TO_PED,
                    // so keep _lastWeaponComponents synced with CurrentWeaponComponents to stop floating-gun leaks.
                    if (_spWeaponCompProp != null && _spLastWeaponCompField != null)
                    {
                        object curComps = _spWeaponCompProp.GetValue(sp, null);
                        object lastComps = _spLastWeaponCompField.GetValue(sp);
                        if (curComps == null)
                        {
                            curComps = _emptyWeaponComponents;
                            _spWeaponCompProp.SetValue(sp, curComps, null);
                        }
                        if (!ReferenceEquals(lastComps, curComps) && (curWep == targetWep || p.IsInVehicle()))
                        {
                            _spLastWeaponCompField.SetValue(sp, curComps);
                            _stabPedWeaponFixes++;
                        }
                    }

                    // Fix Bug #2: After GIVE_WEAPON_OBJECT_TO_PED(_weaponObj, MainPed), the standalone
                    // _weaponObj handle is consumed/invisible, so _weaponObj.IsVisible == false triggers
                    // MainPed.Weapons.RemoveAll() + recreate on EVERY full sync — making guns & gun flashlights flicker!
                    if (curWep == targetWep || p.IsInVehicle())
                    {
                        Entity trackedObj = _spWeaponObjField.GetValue(sp) as Entity;
                        bool trackedOk = (trackedObj != null && trackedObj.Exists() && trackedObj.IsVisible);
                        if (!trackedOk)
                        {
                            if (targetWep == 0xA2719263u || p.IsInVehicle()) // Unarmed or seated in vehicle
                            {
                                _spWeaponObjField.SetValue(sp, p);
                                _stabPedWeaponFixes++;
                            }
                            else
                            {
                                Prop liveWepObj = TryRepairRemoteWeaponVisual(p, targetWep, curWep);
                                if (liveWepObj != null && liveWepObj.Exists() && liveWepObj.IsVisible)
                                {
                                    _spWeaponObjField.SetValue(sp, liveWepObj);
                                    _stabPedWeaponFixes++;
                                }
                                else
                                {
                                    // Prevent CheckCurrentWeapon from calling Weapons.RemoveAll() + re-equip spasm
                                    // when in vehicle or when weapon prop visibility flickers!
                                    _spWeaponObjField.SetValue(sp, p);
                                    _stabPedWeaponFixes++;
                                }
                            }
                        }
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.StabilizeRemotePedWeapons", coopEx); }
            }
        }

        // Recovers an Online DLC weapon whose hash was applied by RAGECOOP before its weapon asset loaded,
        // leaving the ped holding an invisible/missing weapon object until re-equipped after streaming.
        private Prop TryRepairRemoteWeaponVisual(Ped p, uint targetWep, uint curWep)
        {
            Prop liveWepObj = p.Weapons.CurrentWeaponObject;
            bool visible = liveWepObj != null && liveWepObj.Exists() && liveWepObj.IsVisible;
            if (visible) return liveWepObj;

            bool loaded = Function.Call<bool>(Hash.HAS_WEAPON_ASSET_LOADED, targetWep);
            if (!loaded)
            {
                Function.Call(Hash.REQUEST_WEAPON_ASSET, targetWep, 31, 0);
                return liveWepObj;
            }

            DateTime now = DateTime.UtcNow;
            DateTime lastAt;
            double elapsed = _lastRemoteWeaponVisualRepairAt.TryGetValue(p.Handle, out lastAt)
                ? (now - lastAt).TotalSeconds
                : 999.0;
            if (!MissionTriggerGuardPolicy.ShouldRepairMissingRemoteWeaponVisual(
                    targetWep, curWep, p.IsInVehicle(), visible, loaded, elapsed))
            {
                return liveWepObj;
            }

            if (_lastRemoteWeaponVisualRepairAt.Count > 64) _lastRemoteWeaponVisualRepairAt.Clear();
            _lastRemoteWeaponVisualRepairAt[p.Handle] = now;
            Function.Call(Hash.SET_CURRENT_PED_WEAPON, p.Handle, MissionTriggerGuardPolicy.UnarmedWeaponHash, true);
            Function.Call(Hash.GIVE_WEAPON_TO_PED, p.Handle, targetWep, 999, false, true);
            Function.Call(Hash.SET_CURRENT_PED_WEAPON, p.Handle, targetWep, true);
            _stabPedWeaponFixes++;
            return p.Weapons.CurrentWeaponObject;
        }

        // ============================================================
        // BIKE/BICYCLE SEAT SYNC + REMOTE PED ANIMATION STABILIZER
        // Fixes: (1) RageCoop GetPedSpeed() returning 0 on bicycles/bikes -> LeaveVehicle(WarpOut),
        // (2) bike knock-off from velocity calibration, (3) SmoothTransition 5*dist on-foot velocity/ragdoll freakouts!
        // ============================================================
        private void HandleBikeSeatSyncReceived(int senderId, int vehSyncId, int seatIdx, bool onBike)
        {
            if (!_running || senderId == API.LocalPlayerID) return;
            RemoteBikeSeatState st;
            if (!_remoteBikeSeats.TryGetValue(senderId, out st))
            {
                st = new RemoteBikeSeatState();
                _remoteBikeSeats[senderId] = st;
            }
            st.OnBike = onBike;
            st.VehSyncId = vehSyncId;
            st.Seat = seatIdx;
            st.UpdatedAt = DateTime.UtcNow;
        }

        private void TickBikeSeatAndPedAnimStabilizer()
        {
            DateTime now = DateTime.UtcNow;
            BroadcastLocalBikeSeatState(now);

            if (_pedsByIdField == null) return;
            Dictionary<int, SyncedPed> dp = null;
            try { dp = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>; }
            catch (Exception ex) { CoopLog.WarnThrottled("PedSync.BikeSeat.ReadPedsDict", ex); return; }
            if (dp == null || dp.Count == 0) return;

            Dictionary<int, SyncedVehicle> dv = null;
            if (_vehsByIdField != null)
            {
                try { dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>; }
                catch (Exception coopEx) { CoopLog.WarnThrottled("PedSync.BikeSeat.ReadVehsDict", coopEx); }
            }

            List<SyncedPed> peds;
            try { peds = new List<SyncedPed>(dp.Values); }
            catch (Exception ex) { CoopLog.WarnThrottled("PedSync.BikeSeat.SnapshotPeds", ex); return; }

            for (int i = 0; i < peds.Count; i++)
            {
                StabilizeSingleRemotePlayerPed(peds[i], dv, now);
            }
        }

        private void BroadcastLocalBikeSeatState(DateTime now)
        {
            if ((now - _lastLocalBikeCheck).TotalMilliseconds < 120.0) return;
            _lastLocalBikeCheck = now;
            try
            {
                Ped me = Game.Player.Character;
                bool onBike = false;
                int vehSyncId = 0;
                int seatIdx = -1;
                if (me != null && me.Exists() && !me.IsDead && me.IsInVehicle())
                {
                    Vehicle v = me.CurrentVehicle;
                    if (v != null && v.Exists() && (v.Model.IsBicycle || v.Model.IsBike || v.ClassType == VehicleClass.Cycles || v.ClassType == VehicleClass.Motorcycles))
                    {
                        vehSyncId = _radioHud.GetVehicleSyncIdForRadio(v);
                        if (vehSyncId != 0)
                        {
                            onBike = true;
                            seatIdx = (int)me.SeatIndex;
                        }
                    }
                }

                string sig = (onBike ? "1" : "0") + "|" + vehSyncId + "|" + seatIdx;
                bool changed = sig != _lastLocalBikeSig;
                bool heartbeat = onBike && (now - _lastLocalBikeSend).TotalSeconds >= 1.5;
                if (changed || heartbeat)
                {
                    _lastLocalBikeSig = sig;
                    _lastLocalBikeSend = now;
                    API.SendCustomEvent(EVT_COOP_CMD, "BIKE_SEAT_SYNC", API.LocalPlayerID, vehSyncId, seatIdx, onBike);
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.BroadcastLocalBikeSeatState", coopEx); }
        }

        private void StabilizeSingleRemotePlayerPed(SyncedPed sp, Dictionary<int, SyncedVehicle> dv, DateTime now)
        {
            if (sp == null || sp.IsLocal || sp.MainPed == null || !sp.MainPed.Exists()) return;

            bool isPlayerPed = false;
            if (_spIsPlayerProp != null)
            {
                try { isPlayerPed = (bool)_spIsPlayerProp.GetValue(sp, null); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.StabilizeSingleRemotePlayerPed.IsPlayerProp", coopEx); }
            }
            if (!isPlayerPed) return;

            Ped p = sp.MainPed;
            int ownerId = ResolveRemotePedOwnerId(sp);

            try
            {
                Function.Call(Hash.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE, p.Handle, 1);
                Function.Call(Hash.SET_PED_CAN_EVASIVE_DIVE, p.Handle, false);

                RemotePedAnimStabilizer.EnsureRemotePlayerVisible(p, Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) || _buddyPlayingCutscene);
                RemotePedAnimStabilizer.EnsureRemotePlayerGroupAndPvp(p, _buddyGroup);
                EnforceRemoteBikeSeatLock(sp, p, ownerId, dv, now);
                RemotePedAnimStabilizer.ApplyInVehicleAndTransitions(sp, p, ownerId);
                StabilizeRemotePedOnFootAnim(sp, p, ownerId);
                if (ownerId != 0 && _remotePlayerWeapons.TryGetValue(ownerId, out RemoteWeaponLoadout rl) && rl != null)
                {
                    RemotePedAnimStabilizer.RenderRemoteFlashlightBeam(sp, p, rl.FlashlightOn);
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.StabilizeSingleRemotePlayerPed.OnFootAnim", coopEx); }
        }

        private int ResolveRemotePedOwnerId(SyncedPed sp)
        {
            int ownerId = 0;
            if (_spOwnerIdProp != null)
            {
                try { ownerId = Convert.ToInt32(_spOwnerIdProp.GetValue(sp, null)); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ResolveRemotePedOwnerId.OwnerIdProp", coopEx); }
            }
            if (ownerId == 0 && _spPlayerProp != null)
            {
                try
                {
                    RageCoop.Client.Player spPl = _spPlayerProp.GetValue(sp, null) as RageCoop.Client.Player;
                    if (spPl != null) ownerId = spPl.ID;
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ResolveRemotePedOwnerId.OwnerPlayerProp", coopEx); }
            }
            return ownerId;
        }

        private void EnforceRemoteBikeSeatLock(SyncedPed sp, Ped p, int ownerId, Dictionary<int, SyncedVehicle> dv, DateTime now)
        {
            RemoteBikeSeatState bst;
            if (ownerId == 0 || dv == null || !_remoteBikeSeats.TryGetValue(ownerId, out bst) ||
                !bst.OnBike || bst.VehSyncId == 0 || (now - bst.UpdatedAt).TotalSeconds >= 4.5)
            {
                return;
            }

            SyncedVehicle sv;
            if (!dv.TryGetValue(bst.VehSyncId, out sv) || sv == null || sv.MainVehicle == null || !sv.MainVehicle.Exists())
                return;

            Vehicle bike = sv.MainVehicle;
            if (_spSpeedProp != null)
            {
                try { _spSpeedProp.SetValue(sp, (byte)4, null); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.EnforceRemoteBikeSeatLock.SpeedProp", coopEx); }
            }
            if (_spCurrentVehProp != null)
            {
                try { _spCurrentVehProp.SetValue(sp, sv, null); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.EnforceRemoteBikeSeatLock.CurrentVehProp", coopEx); }
            }
            if (_spSeatProp != null)
            {
                try { _spSeatProp.SetValue(sp, (VehicleSeat)bst.Seat, null); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.EnforceRemoteBikeSeatLock.SeatProp", coopEx); }
            }
            if (!p.IsDead && (!p.IsInVehicle() || p.CurrentVehicle == null || p.CurrentVehicle.Handle != bike.Handle))
            {
                Function.Call(Hash.SET_PED_INTO_VEHICLE, p.Handle, bike.Handle, bst.Seat);
            }
        }

        private void StabilizeRemotePedOnFootAnim(SyncedPed sp, Ped p, int ownerId)
        {
            bool syncRagdoll = false;
            if (_spIsRagdollProp != null)
            {
                try { syncRagdoll = (bool)_spIsRagdollProp.GetValue(sp, null); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.StabilizeRemotePedOnFootAnim.RagdollProp", coopEx); }
            }

            if (RemotePedAnimStabilizer.HandleRagdollSync(sp, p, syncRagdoll))
            {
                return;
            }

            bool isParaOrLadder = false;
            if (_spIsParaFreeFallProp != null)
            {
                try { if ((bool)_spIsParaFreeFallProp.GetValue(sp, null)) isParaOrLadder = true; } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.StabilizeRemotePedOnFootAnim.ParaFreeFallProp", coopEx); }
            }
            if (!isParaOrLadder && _spIsParaOpenProp != null)
            {
                try { if ((bool)_spIsParaOpenProp.GetValue(sp, null)) isParaOrLadder = true; } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.StabilizeRemotePedOnFootAnim.ParaOpenProp", coopEx); }
            }
            if (!isParaOrLadder && _spIsOnLadderProp != null)
            {
                try { if ((bool)_spIsOnLadderProp.GetValue(sp, null)) isParaOrLadder = true; } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.StabilizeRemotePedOnFootAnim.LadderProp", coopEx); }
            }

            if (isParaOrLadder)
            {
                RemotePedAnimStabilizer.ReleaseBypass(sp);
                return;
            }

            // When Host's player ped is playing a synced Story Mode scripted scene/outro animation,
            // let NpcAnimationSync drive it cleanly without ApplyOnFoot overwriting the clip.
            if (ownerId != 0 && _npcAnims.IsActiveForPed(ownerId))
            {
                return;
            }

            bool explicitCover = false;
            bool explicitCoverAim = false;
            float explicitCoverHdg = p.Heading;
            RemoteCoverState cov;
            if (ownerId != 0 && _remoteCoverStates.TryGetValue(ownerId, out cov) && cov != null &&
                cov.InCover && (DateTime.UtcNow - cov.UpdatedAt).TotalSeconds <= 8.0)
            {
                explicitCover = true;
                explicitCoverAim = cov.AimingFromCover;
                explicitCoverHdg = cov.Heading;
            }
            bool activeMelee = ownerId != 0 && _meleeSync.IsActive(ownerId);
            RemotePedAnimStabilizer.ApplyOnFoot(sp, p, explicitCover, explicitCoverAim, explicitCoverHdg, activeMelee);
        }

        // ============================================================
        // PLAYER WEAPON ATTACHMENTS, TINT & FLASHLIGHT SYNC (EVT_FLASHLIGHT_SYNC)
        // ============================================================
        private static uint[] GetWeaponComponentsCache()
        {
            if (_stabWeaponComponentsCache != null) return _stabWeaponComponentsCache;
            try
            {
                Array raw = Enum.GetValues(typeof(WeaponComponentHash));
                List<uint> list = new List<uint>(raw.Length);
                for (int i = 0; i < raw.Length; i++)
                {
                    uint ch = unchecked((uint)(WeaponComponentHash)raw.GetValue(i));
                    if (ch == 0 || ch == unchecked((uint)WeaponComponentHash.Invalid)) continue;
                    list.Add(ch);
                }
                _stabWeaponComponentsCache = list.ToArray();
            }
            catch
            {
                _stabWeaponComponentsCache = new uint[0];
            }
            return _stabWeaponComponentsCache;
        }

        private void TickLocalAndRemoteFlashlight()
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastFlashlightCheck).TotalMilliseconds < 60.0) return;
            _lastFlashlightCheck = now;

            Ped me = Game.Player.Character;
            if (me != null && me.Exists())
            {
                bool on = false;
                uint curWep = 0xA2719263u;
                int tint = 0;
                string compsCsv = "";
                try
                {
                    int h = me.Handle;
                    curWep = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, h);
                    on = Function.Call<bool>(Hash.IS_FLASH_LIGHT_ON, h);
                    if (curWep != 0 && curWep != 0xA2719263u)
                    {
                        tint = Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, h, curWep);
                        uint[] allComps = GetWeaponComponentsCache();
                        System.Text.StringBuilder sb = null;
                        for (int i = 0; i < allComps.Length; i++)
                        {
                            uint ch = allComps[i];
                            if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, h, curWep, ch))
                            {
                                if (sb == null) sb = new System.Text.StringBuilder(64);
                                else sb.Append(',');
                                sb.Append(ch.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            }
                        }
                        if (sb != null) compsCsv = sb.ToString();
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TickLocalAndRemoteFlashlight", coopEx); }

                string sig = (on ? "1" : "0") + "|" + curWep + "|" + tint + "|" + compsCsv;
                bool periodicRefresh = (now - _lastWeaponBroadcastAt).TotalSeconds >= 6.0;
                if (sig != _lastLocalWeaponSig || periodicRefresh)
                {
                    _lastLocalWeaponSig = sig;
                    _lastWeaponBroadcastAt = now;
                    API.SendCustomEvent(EVT_FLASHLIGHT_SYNC, API.LocalPlayerID, on, unchecked((int)curWep), tint, compsCsv);
                }
            }

            if (_remotePlayerWeapons.Count > 0)
            {
                foreach (KeyValuePair<int, RemoteWeaponLoadout> kv in _remotePlayerWeapons)
                {
                    ApplyRemoteWeaponLoadout(kv.Key, kv.Value);
                }
            }
        }

        private void ApplyRemoteWeaponLoadout(int playerId, RemoteWeaponLoadout loadout)
        {
            if (loadout == null) return;
            Ped rp = GetRemotePlayerPed(playerId);
            if (rp == null || !rp.Exists() || rp.IsDead) return;

            try
            {
                int h = rp.Handle;
                uint curWep = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, h);
                if (loadout.WeaponHash != 0 && loadout.WeaponHash != 0xA2719263u && curWep == loadout.WeaponHash)
                {
                    bool needApplyComps = (loadout.LastAppliedPedHandle != h || loadout.LastAppliedWeaponHash != curWep);
                    if (loadout.Components != null)
                    {
                        for (int i = 0; i < loadout.Components.Length; i++)
                        {
                            uint ch = loadout.Components[i];
                            if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, h, curWep, ch))
                            {
                                Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, h, curWep, ch);
                                needApplyComps = true;
                            }
                        }
                    }

                    if (needApplyComps || loadout.Tint > 0)
                    {
                        int curTint = Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, h, curWep);
                        if (curTint != loadout.Tint)
                        {
                            Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, h, curWep, loadout.Tint);
                        }
                    }

                    loadout.LastAppliedPedHandle = h;
                    loadout.LastAppliedWeaponHash = curWep;
                }

                bool curFlash = Function.Call<bool>(Hash.IS_FLASH_LIGHT_ON, h);
                if (curFlash != loadout.FlashlightOn)
                {
                    Function.Call(Hash.SET_FLASH_LIGHT_ACTIVE_HISTORY, h, loadout.FlashlightOn);
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ApplyRemoteWeaponLoadout", coopEx); }
        }

        private void OnFlashlightSyncReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !GrandCoopV.Protocol.FlashlightSyncMessage.TryDecode(e?.Args, out GrandCoopV.Protocol.FlashlightSyncMessage msg)) return;
            int senderId = msg.SenderId;
            bool on = msg.IsOn;
            uint wepHash = msg.WeaponHash;
            int tint = msg.TintIndex;
            string compsCsv = msg.ComponentsCsv;

            uint[] comps = null;
            if (!string.IsNullOrEmpty(compsCsv))
            {
                string[] parts = compsCsv.Split(',');
                List<uint> parsed = new List<uint>(parts.Length);
                for (int i = 0; i < parts.Length; i++)
                {
                    uint ch;
                    if (uint.TryParse(parts[i], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out ch) && ch != 0)
                    {
                        parsed.Add(ch);
                    }
                }
                if (parsed.Count > 0) comps = parsed.ToArray();
            }

            string sig = (on ? "1" : "0") + "|" + wepHash + "|" + tint + "|" + compsCsv;

            API.QueueAction(() =>
            {
                if (!_running) return;
                RemoteWeaponLoadout existing;
                if (_remotePlayerWeapons.TryGetValue(senderId, out existing) && existing.Signature == sig)
                {
                    ApplyRemoteWeaponLoadout(senderId, existing);
                    return;
                }

                RemoteWeaponLoadout loadout = new RemoteWeaponLoadout
                {
                    FlashlightOn = on,
                    WeaponHash = wepHash,
                    Tint = tint,
                    Components = comps,
                    LastAppliedPedHandle = 0,
                    LastAppliedWeaponHash = 0,
                    Signature = sig
                };
                _remotePlayerWeapons[senderId] = loadout;
                ApplyRemoteWeaponLoadout(senderId, loadout);
            });
        }

        // ============================================================
        // PLAYER COVER STANCE SYNC (HOST <-> PARTNER)
        // ============================================================
        private void HandleCoverSyncReceived(int senderId, bool inCover, bool highCover, bool facingLeft, bool aimingFromCover, float heading)
        {
            if (!_running || senderId == API.LocalPlayerID) return;
            RemoteCoverState st;
            if (!_remoteCoverStates.TryGetValue(senderId, out st))
            {
                st = new RemoteCoverState();
                _remoteCoverStates[senderId] = st;
            }
            st.InCover = inCover;
            st.HighCover = highCover;
            st.FacingLeft = facingLeft;
            st.AimingFromCover = aimingFromCover;
            st.Heading = heading;
            st.UpdatedAt = DateTime.UtcNow;
        }

        private static string GetCoverAnimDictForPed(Ped p, bool highCover)
        {
            string grip = "2h";
            try
            {
                WeaponGroup wg = p.Weapons.Current.Group;
                if (wg == WeaponGroup.Unarmed || wg == WeaponGroup.Melee)
                    grip = "unarmed";
                else if (wg == WeaponGroup.Pistol || wg == WeaponGroup.Stungun || wg == WeaponGroup.Thrown)
                    grip = "1h";
                else
                    grip = "2h";
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetCoverAnimDictForPed", coopEx); }
            return "cover@idles@" + grip + "@" + (highCover ? "high" : "low") + "@_a";
        }

        private void TickLocalAndRemoteCover()
        {
            DateTime now = DateTime.UtcNow;

            // 1. Broadcast local player's exact cover stance on change (120ms poll + 2.5s heartbeat while in cover)
            if ((now - _lastLocalCoverCheck).TotalMilliseconds >= 120.0)
            {
                _lastLocalCoverCheck = now;
                Ped me = Game.Player.Character;
                if (me != null && me.Exists())
                {
                    bool inCover = !me.IsDead && !me.IsInVehicle() &&
                                   Function.Call<bool>(Hash.IS_PED_IN_COVER, me.Handle, false);
                    bool highCover = inCover && Function.Call<bool>(Hash.IS_PED_IN_HIGH_COVER, me.Handle);
                    bool facingLeft = inCover && Function.Call<bool>(Hash.IS_PED_IN_COVER_FACING_LEFT, me.Handle);
                    bool aiming = inCover && Function.Call<bool>(Hash.IS_PED_AIMING_FROM_COVER, me.Handle);
                    float hdg = me.Heading;

                    string sig = (inCover ? "1" : "0") + (highCover ? "1" : "0") + (facingLeft ? "1" : "0") + (aiming ? "1" : "0");
                    bool changed = sig != _lastLocalCoverSig;
                    bool headingShifted = inCover && Math.Abs(hdg - _lastLocalCoverHeading) > 20f;
                    bool heartbeat = inCover && (now - _lastLocalCoverSend).TotalSeconds >= 2.5;

                    if (changed || headingShifted || heartbeat)
                    {
                        bool enteredOrLeft = (string.IsNullOrEmpty(_lastLocalCoverSig) && inCover) ||
                                             (!string.IsNullOrEmpty(_lastLocalCoverSig) && (_lastLocalCoverSig[0] == '1') != inCover);
                        _lastLocalCoverSig = sig;
                        _lastLocalCoverHeading = hdg;
                        _lastLocalCoverSend = now;
                        API.SendCustomEvent(EVT_COOP_CMD, "COVER_SYNC", API.LocalPlayerID, inCover, highCover, facingLeft, aiming, hdg);
                        if (enteredOrLeft)
                        {
                            SendDiag("COVER_TX", "in=" + (inCover ? 1 : 0) + " hi=" + (highCover ? 1 : 0) + " L=" + (facingLeft ? 1 : 0), 0.5);
                        }
                    }
                }
            }

            // 2. Every frame: maintain accurate cover stance animation on remote players (survives RageCoop WalkTo ClearAll!)
            if (_remoteCoverStates.Count == 0) return;

            foreach (KeyValuePair<int, RemoteCoverState> kv in _remoteCoverStates)
            {
                RemoteCoverState st = kv.Value;
                Ped rp = GetRemotePlayerPed(kv.Key);
                if (rp == null || !rp.Exists())
                {
                    st.PlayingAnim = false;
                    continue;
                }

                bool stale = (now - st.UpdatedAt).TotalSeconds > 8.0;
                if (!st.InCover || stale || rp.IsDead || rp.IsInVehicle())
                {
                    if (st.PlayingAnim)
                    {
                        try
                        {
                            if (!string.IsNullOrEmpty(st.LastDict) && !string.IsNullOrEmpty(st.LastClip))
                            {
                                Function.Call(Hash.STOP_ANIM_TASK, rp.Handle, st.LastDict, st.LastClip, -4.0f);
                            }
                        }
                        catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TickLocalAndRemoteCover.ApplyEnter", coopEx); }
                        st.PlayingAnim = false;
                    }
                    continue;
                }

                // When peeking/aiming/shooting from cover, yield to RageCoop's aim/shoot animation so gunfire looks natural!
                if (st.AimingFromCover || rp.IsShooting)
                {
                    if (st.PlayingAnim)
                    {
                        try
                        {
                            if (!string.IsNullOrEmpty(st.LastDict) && !string.IsNullOrEmpty(st.LastClip))
                            {
                                Function.Call(Hash.STOP_ANIM_TASK, rp.Handle, st.LastDict, st.LastClip, -6.0f);
                            }
                        }
                        catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TickLocalAndRemoteCover.MaintainClip", coopEx); }
                        st.PlayingAnim = false;
                    }
                    continue;
                }

                string dict = GetCoverAnimDictForPed(rp, st.HighCover);
                string clip = st.FacingLeft ? "idle_l_corner" : "idle_r_corner";
                Function.Call(Hash.REQUEST_ANIM_DICT, dict);
                if (!Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, dict)) continue;

                // Stop previous dict/clip if player swapped weapons or turned left/right in cover
                if (st.PlayingAnim && (st.LastDict != dict || st.LastClip != clip))
                {
                    try
                    {
                        Function.Call(Hash.STOP_ANIM_TASK, rp.Handle, st.LastDict, st.LastClip, -6.0f);
                    }
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TickLocalAndRemoteCover.StopClip", coopEx); }
                }

                rp.Heading = st.Heading;
                if (!Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, rp.Handle, dict, clip, 3))
                {
                    Function.Call(Hash.TASK_PLAY_ANIM, rp.Handle, dict, clip, 8.0f, -8.0f, -1, 1, 0.0f, false, false, false);
                }
                st.PlayingAnim = true;
                st.LastDict = dict;
                st.LastClip = clip;
            }
        }

#if GRANDCOOP_DEVTOOLS
        // ============================================================
        // DEV-ONLY OPT-IN SYNCHRONIZED VISUAL COMPARISON SNAPSHOTS
        // Compiled ONLY when GRANDCOOP_DEVTOOLS is defined; defaults OFF.
        // Uploads strictly to the server's bounded debug-snapshots folder (never writes into GTA V install).
        // ============================================================
        private bool _allowDebugSnapshots = LoadPersistedAllowSnapshots();
        private bool _shownSnapOptInHint = false;
        private DateTime _lastSnapshotAt = DateTime.MinValue;

        private static string GetAllowSnapshotsPath()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root)) return null;
            return System.IO.Path.Combine(root, "GrandCoopV", "debug-snapshots.optin");
        }

        private static bool LoadPersistedAllowSnapshots()
        {
            if (CoopSessionBus.AllowDebugSnapshots) return true;
            try
            {
                string path = GetAllowSnapshotsPath();
                if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                {
                    string raw = (System.IO.File.ReadAllText(path) ?? string.Empty).Trim();
                    bool allow = raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase);
                    CoopSessionBus.AllowDebugSnapshots = allow;
                    return allow;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PedSync.LoadAllowSnapshots", ex); }
            return false;
        }

        private static void SavePersistedAllowSnapshots(bool allow)
        {
            CoopSessionBus.AllowDebugSnapshots = allow;
            try
            {
                string path = GetAllowSnapshotsPath();
                if (string.IsNullOrEmpty(path)) return;
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                    System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(path, allow ? "1" : "0");
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PedSync.SaveAllowSnapshots", ex); }
        }

        private void RequestSyncedDebugSnapshotPair()
        {
            if (!_running || !API.IsOnServer) return;
            DateTime now = DateTime.UtcNow;
            if ((now - _lastSnapshotAt).TotalSeconds < 2.0) return;

            string tag = now.ToString("yyyyMMdd_HHmmss_fff", System.Globalization.CultureInfo.InvariantCulture);
            API.SendCustomEvent(EVT_COOP_CMD, "CAPTURE_SYNC_SNAP", tag);
            CaptureAndUploadGtaWindowSnapshot(tag);
        }

        private void HandleRemoteDebugSnapshotRequest(string tag)
        {
            if (!_running || !API.IsOnServer || string.IsNullOrEmpty(tag)) return;
            if (!_allowDebugSnapshots)
            {
                if (!_shownSnapOptInHint)
                {
                    _shownSnapOptInHint = true;
                    Notification.PostTicker("~y~Sync Snapshot:~w~ Squad requested F9 comparison. Enable ~b~Allow Debug Sync Snapshots~w~ in F7 -> Settings to opt in.", false);
                }
                return;
            }
            CaptureAndUploadGtaWindowSnapshot(tag);
        }

        private string BuildSyncStateSnapshotDump(string tag)
        {
            StringBuilder sb = new StringBuilder(1024);
            try
            {
                Ped me = Game.Player.Character;
                sb.AppendLine("tag=" + tag + " role=" + (_isHost ? "HOST" : "BUDDY") + " utc=" + DateTime.UtcNow.ToString("O"));
                sb.AppendLine("mission=" + (Game.IsMissionActive ? 1 : 0) +
                              " csAct=" + (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) ? 1 : 0) +
                              " csPlay=" + (Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) ? 1 : 0) +
                              " buddyCs=" + (_buddyPlayingCutscene ? 1 : 0) +
                              " ctrl=" + (Function.Call<bool>(Hash.IS_PLAYER_CONTROL_ON, Game.Player.Handle) ? 1 : 0) +
                              " fadedOut=" + (Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) ? 1 : 0));

                if (me != null && me.Exists())
                {
                    Vector3 p = me.Position;
                    sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                        "me: pos=({0:F1},{1:F1},{2:F1}) hdg={3:F0} m=0x{4:X} hp={5} cash={6}/{7} inVeh={8} cov={9} hAbove={10:F1}\n",
                        p.X, p.Y, p.Z, me.Heading, me.Model.Hash, me.Health,
                        Game.Player.Money, _partnerSession.CoopWalletCash,
                        me.IsInVehicle() ? 1 : 0,
                        Function.Call<bool>(Hash.IS_PED_IN_COVER, me.Handle, false) ? 1 : 0,
                        Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle));

                    // Remote players
                    Dictionary<int, RageCoop.Client.Player> players = API.Players;
                    if (players != null)
                    {
                        foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                        {
                            if (kv.Key == API.LocalPlayerID) continue;
                            RageCoop.Client.Player pl = kv.Value;
                            if (pl == null) continue;
                            Ped rp = GetRemotePlayerPed(kv.Key);
                            if (rp != null && rp.Exists())
                            {
                                Vector3 rpos = rp.Position;
                                sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                                    "peer[{0}:{1}]: d={2:F1}m pedPos=({3:F1},{4:F1},{5:F1}) netPos=({6:F1},{7:F1},{8:F1}) m=0x{9:X} inVeh={10} vis={11} dead={12} rag={13} hp={14}\n",
                                    kv.Key, pl.Username ?? "?", p.DistanceTo(rpos), rpos.X, rpos.Y, rpos.Z,
                                    pl.Position.X, pl.Position.Y, pl.Position.Z, rp.Model.Hash,
                                    rp.IsInVehicle() ? 1 : 0, rp.IsVisible ? 1 : 0,
                                    rp.IsDead ? 1 : 0, rp.IsRagdoll ? 1 : 0, rp.Health);
                            }
                            else
                            {
                                sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                                    "peer[{0}:{1}]: MainPed=NULL netPos=({2:F1},{3:F1},{4:F1}) dNet={5:F1}m\n",
                                    kv.Key, pl.Username ?? "?", pl.Position.X, pl.Position.Y, pl.Position.Z, p.DistanceTo(pl.Position));
                            }
                        }
                    }

                    // Nearby vehicles (up to 16 closest within 60m)
                    Vehicle[] vehs = World.GetNearbyVehicles(me.Position, 60f);
                    sb.AppendLine("nearbyVehs60m=" + (vehs != null ? vehs.Length : 0));
                    if (vehs != null)
                    {
                        for (int i = 0; i < vehs.Length && i < 16; i++)
                        {
                            Vehicle v = vehs[i];
                            if (v == null || !v.Exists()) continue;
                            bool rem = IsRemoteSyncedVehicle(v.Handle);
                            int sid = _radioHud.GetVehicleSyncIdForRadio(v);
                            bool miss = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle);
                            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                                "  veh[{0}]: m=0x{1:X} rem={2} sid={3} miss={4} d={5:F1}m hp={6} eng={7:F0} vis={8}\n",
                                i, v.Model.Hash, rem ? 1 : 0, sid, miss ? 1 : 0,
                                p.DistanceTo(v.Position), v.Health, v.EngineHealth, v.IsVisible ? 1 : 0);
                        }
                    }

                    // Nearby props within 15m sorted closest-first (diagnostic for floating weapons / mission objects)
                    Prop[] nearProps = World.GetNearbyProps(me.Position, 15f);
                    if (nearProps != null && nearProps.Length > 0)
                    {
                        Array.Sort(nearProps, (a, b) =>
                        {
                            float da = (a != null && a.Exists()) ? p.DistanceTo(a.Position) : 999f;
                            float db = (b != null && b.Exists()) ? p.DistanceTo(b.Position) : 999f;
                            return da.CompareTo(db);
                        });
                        sb.AppendLine("nearbyProps15m=" + nearProps.Length);
                        for (int i = 0; i < nearProps.Length && i < 8; i++)
                        {
                            Prop pr = nearProps[i];
                            if (pr == null || !pr.Exists()) continue;
                            int h = pr.Handle;
                            bool att = Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, h);
                            int attTo = att ? Function.Call<int>(Hash.GET_ENTITY_ATTACHED_TO, h) : 0;
                            bool pku = Function.Call<bool>(Hash.IS_OBJECT_A_PICKUP, h);
                            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                                "  prop[{0}]: m=0x{1:X} d={2:F1}m vis={3} att={4} to={5} frz={6} pku={7} wepM={8}\n",
                                i, pr.Model.Hash, p.DistanceTo(pr.Position), pr.IsVisible ? 1 : 0,
                                att ? 1 : 0, attTo, pr.IsPositionFrozen ? 1 : 0, pku ? 1 : 0,
                                RemotePedAnimStabilizer.IsWeaponOrAttachmentModel(pr.Model.Hash) ? 1 : 0);
                        }
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.BuildSyncStateSnapshotDump", coopEx); }
            return sb.ToString();
        }

        private void SubmitUserBugReport(string tag, string message, System.Drawing.Bitmap preCaptured, string preCapturedState)
        {
            if (!_running || !API.IsOnServer || string.IsNullOrWhiteSpace(message))
            {
                if (preCaptured != null)
                {
                    try { preCaptured.Dispose(); } catch (Exception dEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.DisposeUnusedBugSnap", dEx); }
                }
                return;
            }
            SendDiag("BUG_REPORT", "msg=" + message, 0.1);
            string stateText = "user_message=" + message + "\n" + (string.IsNullOrEmpty(preCapturedState) ? BuildSyncStateSnapshotDump(tag) : preCapturedState);
            _lastSnapshotAt = DateTime.UtcNow;
            BugReportController.UploadPreCapturedWindow(preCaptured, tag, stateText, EVT_SNAPSHOT_CHUNK, () => _running);
            Notification.PostTicker("~g~Bug Report Sent:~w~ " + message + " (+ F10 screenshot)", false);
        }

        private void CaptureAndUploadGtaWindowSnapshot(string tag, string userMessage = null)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastSnapshotAt).TotalSeconds < 1.5) return;
            _lastSnapshotAt = now;

            string stateText = (string.IsNullOrWhiteSpace(userMessage) ? "" : ("user_message=" + userMessage + "\n")) + BuildSyncStateSnapshotDump(tag);
            if (string.IsNullOrWhiteSpace(userMessage))
            {
                Notification.PostTicker("~b~Sync Snapshot:~w~ Capturing GTA V frame & sync state...", false);
            }
            BugReportController.CaptureAndUploadWindow(tag, stateText, EVT_SNAPSHOT_CHUNK, () => _running);
        }
#endif
    }
}
