using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Host-side pre-mission trigger guard. While not in an active mission, prevents
    /// synced Partner replicas and vehicles from colliding with, scaring, or disrupting
    /// waiting Story mission trigger NPCs/vehicles ("The mission has been disrupted").
    /// </summary>
    internal sealed class MissionTriggerGuard
    {
        private readonly List<Ped> _triggerPeds = new List<Ped>();
        private readonly List<Vehicle> _triggerVehs = new List<Vehicle>();
        private readonly HashSet<int> _disarmedRemoteHandles = new HashSet<int>();
        private DateTime _lastScanAt = DateTime.MinValue;
        private DateTime _lastShockClearAt = DateTime.MinValue;
        private DateTime _lastPassengerWarnAt = DateTime.MinValue;

        public bool IsRemotePedDisarmed(int pedHandle) => _disarmedRemoteHandles.Contains(pedHandle);

        public void Reset()
        {
            _triggerPeds.Clear();
            _triggerVehs.Clear();
            _disarmedRemoteHandles.Clear();
            _lastScanAt = DateTime.MinValue;
            _lastShockClearAt = DateTime.MinValue;
            _lastPassengerWarnAt = DateTime.MinValue;
        }

        public void TickHost(Ped me, DateTime now, bool inCutscene, Func<int, Ped> getRemotePlayerPed)
        {
            _disarmedRemoteHandles.Clear();
            if (me == null || !me.Exists()) return;

            Dictionary<int, RageCoop.Client.Player> players = API.Players;
            int remoteCount = CountRemotePlayers(players);
            if (!MissionTriggerGuardPolicy.ShouldRunPreMissionGuard(
                isHost: true,
                missionActive: Game.IsMissionActive,
                inCutscene: inCutscene || Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING),
                remotePlayerCount: remoteCount))
            {
                if (_triggerPeds.Count > 0 || _triggerVehs.Count > 0)
                {
                    _triggerPeds.Clear();
                    _triggerVehs.Clear();
                }
                return;
            }

            try
            {
                List<Ped> remotePeds = CollectRemotePeds(players, getRemotePlayerPed, out HashSet<int> remotePedHandles, out HashSet<int> remoteVehHandles);
                if (remotePeds.Count == 0) return;

                if ((now - _lastScanAt).TotalMilliseconds >= MissionTriggerGuardPolicy.ScanIntervalMs)
                {
                    _lastScanAt = now;
                    RefreshTriggerEntities(me, remotePedHandles, remoteVehHandles);
                }

                if (_triggerPeds.Count == 0 && _triggerVehs.Count == 0) return;

                ApplyPerFrameProtection(me, remotePeds, remotePedHandles, now);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("MissionTriggerGuard.TickHost", ex);
            }
        }

        private static int CountRemotePlayers(Dictionary<int, RageCoop.Client.Player> players)
        {
            if (players == null) return 0;
            int count = 0;
            int localId = API.LocalPlayerID;
            foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
            {
                if (kv.Key != localId) count++;
            }
            return count;
        }

        private static List<Ped> CollectRemotePeds(
            Dictionary<int, RageCoop.Client.Player> players,
            Func<int, Ped> getRemotePlayerPed,
            out HashSet<int> pedHandles,
            out HashSet<int> vehHandles)
        {
            var result = new List<Ped>();
            pedHandles = new HashSet<int>();
            vehHandles = new HashSet<int>();
            if (players == null || getRemotePlayerPed == null) return result;

            int localId = API.LocalPlayerID;
            foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
            {
                if (kv.Key == localId) continue;
                Ped rp = getRemotePlayerPed(kv.Key);
                if (rp == null || !rp.Exists() || rp.IsDead) continue;
                result.Add(rp);
                pedHandles.Add(rp.Handle);
                if (rp.IsInVehicle() && rp.CurrentVehicle != null && rp.CurrentVehicle.Exists())
                {
                    vehHandles.Add(rp.CurrentVehicle.Handle);
                }
            }
            return result;
        }

        private void RefreshTriggerEntities(Ped me, HashSet<int> remotePedHandles, HashSet<int> remoteVehHandles)
        {
            _triggerPeds.Clear();
            _triggerVehs.Clear();

            Ped[] nearPeds = World.GetNearbyPeds(me.Position, MissionTriggerGuardPolicy.GuardRadiusMeters);
            if (nearPeds != null)
            {
                for (int i = 0; i < nearPeds.Length; i++)
                {
                    Ped p = nearPeds[i];
                    if (p == null || !p.Exists()) continue;
                    bool isMission = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle);
                    float dist = me.Position.DistanceTo(p.Position);
                    if (MissionTriggerGuardPolicy.IsPreMissionTriggerCandidate(
                        isMission,
                        isLocalPlayer: p.Handle == me.Handle,
                        isRemotePlayer: remotePedHandles.Contains(p.Handle),
                        isDead: p.IsDead,
                        distToHostMeters: dist))
                    {
                        _triggerPeds.Add(p);
                    }
                }
            }

            Vehicle[] nearVehs = World.GetNearbyVehicles(me.Position, MissionTriggerGuardPolicy.GuardRadiusMeters);
            if (nearVehs != null)
            {
                int myVehHandle = me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists()
                    ? me.CurrentVehicle.Handle
                    : 0;
                for (int i = 0; i < nearVehs.Length; i++)
                {
                    Vehicle v = nearVehs[i];
                    if (v == null || !v.Exists()) continue;
                    if (v.Handle == myVehHandle || remoteVehHandles.Contains(v.Handle)) continue;
                    if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle))
                    {
                        _triggerVehs.Add(v);
                    }
                }
            }
        }

        private void ApplyPerFrameProtection(Ped me, List<Ped> remotePeds, HashSet<int> remotePedHandles, DateTime now)
        {
            bool anyRemoteNearTriggerPed = false;

            for (int r = 0; r < remotePeds.Count; r++)
            {
                Ped rp = remotePeds[r];
                if (rp == null || !rp.Exists()) continue;
                Vehicle rv = rp.IsInVehicle() && rp.CurrentVehicle != null && rp.CurrentVehicle.Exists()
                    ? rp.CurrentVehicle
                    : null;

                for (int i = 0; i < _triggerPeds.Count; i++)
                {
                    Ped tp = _triggerPeds[i];
                    if (tp == null || !tp.Exists() || tp.IsDead) continue;
                    bool isShopOrBouncer = MissionTriggerGuardPolicy.IsAmbientShopOrBouncerPedModel(tp.Model.Hash);
                    if (isShopOrBouncer) continue;
                    float dist = rp.Position.DistanceTo(tp.Position);
                    if (!MissionTriggerGuardPolicy.ShouldProtectTriggerEntityFromRemote(dist)) continue;

                    Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, rp.Handle, tp.Handle, true);
                    if (rv != null) Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, rv.Handle, tp.Handle, true);

                    int rpInt = Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, rp.Handle);
                    int tpInt = Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, tp.Handle);
                    if (MissionTriggerGuardPolicy.ShouldDisarmRemoteForTriggerPed(dist, rpInt, tpInt, isShopOrBouncer))
                    {
                        anyRemoteNearTriggerPed = true;
                        _disarmedRemoteHandles.Add(rp.Handle);
                        if (rp.Weapons.Current != null && rp.Weapons.Current.Hash != WeaponHash.Unarmed)
                        {
                            Function.Call(Hash.SET_CURRENT_PED_WEAPON, rp.Handle, MissionTriggerGuardPolicy.UnarmedWeaponHash, true);
                        }
                        AlignRageCoopUnarmed(rp);
                    }
                }

                if (rv == null) continue;
                for (int i = 0; i < _triggerVehs.Count; i++)
                {
                    Vehicle tv = _triggerVehs[i];
                    if (tv == null || !tv.Exists()) continue;
                    if (rv.Handle == tv.Handle) continue;
                    if (MissionTriggerGuardPolicy.ShouldProtectTriggerEntityFromRemote(rv.Position.DistanceTo(tv.Position)))
                    {
                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, rv.Handle, tv.Handle, true);
                    }
                }
            }

            if (anyRemoteNearTriggerPed && (now - _lastShockClearAt).TotalMilliseconds >= MissionTriggerGuardPolicy.ShockClearIntervalMs)
            {
                _lastShockClearAt = now;
                Function.Call(Hash.REMOVE_ALL_SHOCKING_EVENTS, false);
            }

            WarnIfHostPassengerAtTrigger(me, remotePedHandles, now);
        }

        // Keep RAGECOOP's SyncedPed weapon state aligned to Unarmed while disarmed near a trigger ped;
        // otherwise RAGECOOP's CheckCurrentWeapon() sees Unarmed != CurrentWeaponHash and spawns
        // floating weapon + attachment props on every single tick.
        private static void AlignRageCoopUnarmed(Ped rp)
        {
            if (rp == null || !rp.Exists() || RageCoopBridge.GetPedByHandle == null) return;
            try
            {
                object sp = RageCoopBridge.GetPedByHandle.Invoke(null, new object[] { rp.Handle });
                if (sp == null) return;
                if (RageCoopBridge.SpCurWeaponHashProp != null && RageCoopBridge.SpCurWeaponHashProp.CanWrite)
                {
                    RageCoopBridge.SpCurWeaponHashProp.SetValue(sp, MissionTriggerGuardPolicy.UnarmedWeaponHash, null);
                }
                if (RageCoopBridge.SpWeaponObjField != null)
                {
                    RageCoopBridge.SpWeaponObjField.SetValue(sp, rp);
                }
                if (RageCoopBridge.SpWeaponCompProp != null && RageCoopBridge.SpLastWeaponCompField != null)
                {
                    object curComps = RageCoopBridge.SpWeaponCompProp.GetValue(sp, null);
                    if (curComps != null)
                    {
                        RageCoopBridge.SpLastWeaponCompField.SetValue(sp, curComps);
                    }
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("MissionTriggerGuard.AlignRageCoopUnarmed", ex);
            }
        }

        private void WarnIfHostPassengerAtTrigger(Ped me, HashSet<int> remotePedHandles, DateTime now)
        {
            if (_triggerPeds.Count == 0 || !me.IsInVehicle()) return;
            Vehicle v = me.CurrentVehicle;
            if (v == null || !v.Exists()) return;

            Ped driver = v.Driver;
            bool hostIsDriver = driver != null && driver.Exists() && driver.Handle == me.Handle;
            bool driverIsRemote = driver != null && driver.Exists() && remotePedHandles.Contains(driver.Handle);
            if (!driverIsRemote || hostIsDriver) return;

            float nearest = float.MaxValue;
            for (int i = 0; i < _triggerPeds.Count; i++)
            {
                Ped tp = _triggerPeds[i];
                if (tp == null || !tp.Exists() || tp.IsDead) continue;
                float d = me.Position.DistanceTo(tp.Position);
                if (d < nearest) nearest = d;
            }

            if (MissionTriggerGuardPolicy.ShouldWarnHostPassengerAtTrigger(true, hostIsDriver, driverIsRemote, nearest) &&
                (now - _lastPassengerWarnAt).TotalMilliseconds >= MissionTriggerGuardPolicy.PassengerWarningCooldownMs)
            {
                _lastPassengerWarnAt = now;
                Notification.PostTicker("~y~Mission Start nearby:~w~ Step out or drive in yourself so the trigger isn't disrupted.", false, false);
            }
        }
    }
}
