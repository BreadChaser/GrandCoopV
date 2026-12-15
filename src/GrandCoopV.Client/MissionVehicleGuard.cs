using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    public partial class StoryCoopSyncClient
    {
        // ============================================================
        // HOST: PER-FRAME ANTI-DOUBLE-VEHICLE & ZERO-COLLISION SHIELD
        // ============================================================
        private static float GetVehicleNoColRadius(Vehicle v)
        {
            if (v == null || !v.Exists()) return 3.8f;
            if (v.IsPlane || v.IsHelicopter) return 18.0f;
            if (v.IsBoat) return 10.0f;
            VehicleClass vc = v.ClassType;
            if (vc == VehicleClass.Commercial || vc == VehicleClass.Industrial || vc == VehicleClass.Military || vc == VehicleClass.Utility)
                return 7.5f;
            return 3.8f;
        }

        private static float GetVehicleDuplicateRadius(Vehicle v)
        {
            if (v == null || !v.Exists()) return 6.5f;
            if (v.IsPlane || v.IsHelicopter) return 20.0f;
            if (v.IsBoat) return 14.0f;
            VehicleClass vc = v.ClassType;
            if (vc == VehicleClass.Commercial || vc == VehicleClass.Industrial || vc == VehicleClass.Military || vc == VehicleClass.Utility)
                return 10.0f;
            return 6.5f;
        }

        private void GuardHostAgainstDuplicateRemoteVehicles()
        {
            if (!_isHost || !_running || _vehsByIdField == null) return;
            if (Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) ||
                Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS) ||
                Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) ||
                Function.Call<bool>(Hash.IS_SCREEN_FADING_OUT))
                return;

            try
            {
                Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv == null || dv.Count == 0 || !HasAnyRemoteSyncedVehicle(dv)) return;

                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                List<Vehicle> hostMissionVehs = CollectHostMissionVehicles(me);
                if (hostMissionVehs.Count == 0) return;

                HashSet<int> remotePlayerHandles = new HashSet<int>();
                List<Vector3> remotePlayerPositions = new List<Vector3>();
                CollectRemotePlayerTracking(remotePlayerHandles, remotePlayerPositions);

                bool postCutsceneWindow = _hostCutsceneEndedAt != DateTime.MinValue &&
                                          (DateTime.UtcNow - _hostCutsceneEndedAt).TotalSeconds < 6.0;

                foreach (SyncedVehicle sv in RageCoopBridge.SnapshotVehicles(dv))
                {
                    if (sv == null || sv.IsLocal) continue;
                    Vehicle rv = sv.MainVehicle;
                    if (rv == null || !rv.Exists()) continue;
                    EvaluateRemoteVehicleAgainstHostMission(
                        sv, rv, hostMissionVehs, remotePlayerHandles, remotePlayerPositions, postCutsceneWindow);
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GuardHostAgainstDuplicateRemoteVehicles", coopEx); }
        }

        private static bool HasAnyRemoteSyncedVehicle(Dictionary<int, SyncedVehicle> dv)
        {
            foreach (SyncedVehicle checkSv in dv.Values)
            {
                if (checkSv != null && !checkSv.IsLocal && checkSv.MainVehicle != null && checkSv.MainVehicle.Exists())
                    return true;
            }
            return false;
        }

        private List<Vehicle> CollectHostMissionVehicles(Ped me)
        {
            Vehicle myVeh = me.IsInVehicle() ? me.CurrentVehicle : null;
            int myVehHandle = (myVeh != null && myVeh.Exists()) ? myVeh.Handle : 0;
            int myLastVehHandle = (me.LastVehicle != null && me.LastVehicle.Exists()) ? me.LastVehicle.Handle : 0;
            List<Vehicle> hostMissionVehs = new List<Vehicle>();
            Vehicle[] allNearby = World.GetNearbyVehicles(me.Position, 160f);
            if (allNearby == null) return hostMissionVehs;

            for (int k = 0; k < allNearby.Length; k++)
            {
                Vehicle lv = allNearby[k];
                if (lv == null || !lv.Exists()) continue;
                if (IsRemoteSyncedVehicle(lv.Handle) || _playTogether.ProtectVehicle(lv)) continue;
                bool localIsMission = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, lv.Handle) ||
                                      (myVehHandle != 0 && lv.Handle == myVehHandle) ||
                                      (myLastVehHandle != 0 && lv.Handle == myLastVehHandle) ||
                                      _boostedAllyVehHandles.Contains(lv.Handle);
                if (localIsMission) hostMissionVehs.Add(lv);
            }
            return hostMissionVehs;
        }

        private void CollectRemotePlayerTracking(HashSet<int> remotePlayerHandles, List<Vector3> remotePlayerPositions)
        {
            Dictionary<int, RageCoop.Client.Player> players = API.Players;
            if (players == null) return;

            foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
            {
                if (kv.Key == API.LocalPlayerID) continue;
                RageCoop.Client.Player pl = kv.Value;
                Ped rp = GetRemotePlayerPed(kv.Key);
                if (rp != null && rp.Exists())
                {
                    remotePlayerHandles.Add(rp.Handle);
                    remotePlayerPositions.Add(rp.Position);
                }
                else if (pl != null && pl.Position.LengthSquared() > 1f)
                {
                    remotePlayerPositions.Add(pl.Position);
                }
            }
        }

        private void PurgeHostDuplicateRemoteVehicle(int killedId, Vehicle rv, double resendCooldownSec)
        {
            Function.Call(Hash.SET_ENTITY_COLLISION, rv.Handle, false, false);
            Function.Call(Hash.SET_ENTITY_ALPHA, rv.Handle, 0, false);
            rv.IsPositionFrozen = true;
            rv.PositionNoOffset = new Vector3(0f, 0f, -500f);
            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, rv.Handle, true, true);
            rv.Delete();
            _delVehsCount++;
            _dupVehKillsCount++;

            DateTime nowKill = DateTime.UtcNow;
            DateTime lastSent;
            if (!_lastKillDupSentAt.TryGetValue(killedId, out lastSent) || (nowKill - lastSent).TotalSeconds >= resendCooldownSec)
            {
                _lastKillDupSentAt[killedId] = nowKill;
                if (_lastKillDupSentAt.Count > 64) _lastKillDupSentAt.Clear();
                API.SendCustomEvent(EVT_COOP_CMD, "KILL_DUP_VEH", killedId);
            }
        }

        private void EvaluateRemoteVehicleAgainstHostMission(
            SyncedVehicle sv, Vehicle rv, List<Vehicle> hostMissionVehs,
            HashSet<int> remotePlayerHandles, List<Vector3> remotePlayerPositions, bool postCutsceneWindow)
        {
            if (_playTogether.ProtectVehicle(rv, sv.ID)) return;
            bool isWingman = _playTogether.Wingman.Protects(0, sv.ID);
            if (postCutsceneWindow && !isWingman && _hostCutsceneSpawnedRemoteVehIds.Contains(sv.ID))
            {
                int killedModel = rv.Model.Hash;
                PurgeHostDuplicateRemoteVehicle(sv.ID, rv, 1.5);
                SendDiag("CS_DUP_PURGE", string.Format(CultureInfo.InvariantCulture,
                    "rvId={0} model=0x{1:X} restream=1 total={2}", sv.ID, killedModel, _dupVehKillsCount), 1.0);
                return;
            }

            bool hasRemotePlayer = DoesVehicleContainRemotePlayer(rv, remotePlayerHandles);
            bool peerDrivingOrAtVeh = hasRemotePlayer || rv.Speed > 1.5f;
            if (!peerDrivingOrAtVeh)
            {
                for (int rp = 0; rp < remotePlayerPositions.Count; rp++)
                {
                    if (rv.Position.DistanceTo(remotePlayerPositions[rp]) < 6.0f)
                    {
                        peerDrivingOrAtVeh = true;
                        break;
                    }
                }
            }

            bool hasAnyOccupant = false;
            try
            {
                Ped[] allOcc = rv.Occupants;
                if (allOcc != null && allOcc.Length > 0) hasAnyOccupant = true;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.EvaluateRemoteVehicleAgainstHostMission", coopEx); }

            float rvNoCol = GetVehicleNoColRadius(rv);
            float rvDup = (rv.IsPlane || rv.IsHelicopter) ? 14.0f : 2.0f;

            for (int i = 0; i < hostMissionVehs.Count; i++)
            {
                Vehicle lv = hostMissionVehs[i];
                if (lv == null || !lv.Exists() || lv.Handle == rv.Handle) continue;

                float noColRad = Math.Max(rvNoCol, GetVehicleNoColRadius(lv));
                float dist = rv.Position.DistanceTo(lv.Position);
                if (dist >= noColRad) continue;

                float dupRad = Math.Max(rvDup, (lv.IsPlane || lv.IsHelicopter) ? 14.0f : 2.0f);
                bool sameModel = (rv.Model.Hash == lv.Model.Hash);

                // Friends' vehicles always collide; only an empty overlapping clone is ghosted (this frame only) right before its purge.
                if (DuplicateVehiclePolicy.ShouldDisableCollisionThisFrame(isWingman, hasRemotePlayer, hasAnyOccupant, sameModel, dist, dupRad))
                {
                    Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, rv.Handle, lv.Handle, true);
                    Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, lv.Handle, rv.Handle, true);
                    _dupNoColPairsCount++;
                    SendDiag("DUP_NOCOL", string.Format(CultureInfo.InvariantCulture,
                        "rvId={0} rvM=0x{1:X} lvM=0x{2:X} d={3:F1}m same={4} remPl={5} wing={6}",
                        sv.ID, rv.Model.Hash, lv.Model.Hash, dist, sameModel ? 1 : 0, peerDrivingOrAtVeh ? 1 : 0, isWingman ? 1 : 0), 5.0);
                }

                bool shouldPurge = DuplicateVehiclePolicy.ShouldHostPurgeRemoteVehicle(new HostRemoteVehicleCheck
                {
                    IsWingman = isWingman,
                    IsCutsceneSpawnedClone = false,
                    InPostCutsceneWindow = postCutsceneWindow,
                    SameModelAsMissionVehicle = sameModel,
                    IsAircraft = rv.IsPlane || rv.IsHelicopter,
                    HasRemotePlayerSeated = hasRemotePlayer,
                    PeerNearOrMoving = peerDrivingOrAtVeh,
                    HasAnyOccupant = hasAnyOccupant,
                    DistanceToMissionVehicle = dist,
                    DuplicateRadius = dupRad
                });
                if (shouldPurge)
                {
                    int killedModel = rv.Model.Hash;
                    float killedSpeed = rv.Speed;
                    PurgeHostDuplicateRemoteVehicle(sv.ID, rv, 2.0);
                    SendDiag("DUP_VEH_KILL", string.Format(CultureInfo.InvariantCulture,
                        "rvId={0} model=0x{1:X} d={2:F1}m same={3} spd={4:F1} lvHP={5} total={6}",
                        sv.ID, killedModel, dist, sameModel ? 1 : 0, killedSpeed, lv.Health, _dupVehKillsCount), 1.0);
                    break;
                }
            }
        }

        private static bool DoesVehicleContainRemotePlayer(Vehicle rv, HashSet<int> remotePlayerHandles)
        {
            Ped drv = rv.Driver;
            if (drv != null && drv.Exists() && remotePlayerHandles.Contains(drv.Handle)) return true;
            Ped[] occ = rv.Occupants;
            if (occ == null) return false;
            for (int o = 0; o < occ.Length; o++)
            {
                if (occ[o] != null && occ[o].Exists() && remotePlayerHandles.Contains(occ[o].Handle))
                    return true;
            }
            return false;
        }

        // ============================================================
        // HOST: ALLY MISSION VEHICLE DURABILITY & ANTI-EXPLOSION SHIELD
        // ============================================================
        private void ProtectHostAllyMissionVehicles()
        {
            if (!_isHost || !_running) return;
            if (Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) ||
                Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS) ||
                Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) ||
                Function.Call<bool>(Hash.IS_SCREEN_FADING_OUT))
                return;
            if (!Game.IsMissionActive)
            {
                if (_boostedAllyVehHandles.Count > 0)
                {
                    foreach (int vh in _boostedAllyVehHandles)
                    {
                        if (Function.Call<bool>(Hash.DOES_ENTITY_EXIST, vh))
                        {
                            Function.Call(Hash.SET_ENTITY_PROOFS, vh, false, false, false, false, false, false, false, false);
                            Function.Call(Hash.SET_VEHICLE_STRONG, vh, false);
                            Function.Call(Hash.SET_VEHICLE_EXPLODES_ON_HIGH_EXPLOSION_DAMAGE, vh, true);
                        }
                    }
                    _boostedAllyVehHandles.Clear();
                }
                if (_reportedDeadAllyVehHandles.Count > 0) _reportedDeadAllyVehHandles.Clear();
                return;
            }

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            try
            {
                HashSet<int> remotePlayerHandles = GuardAllyFriendlyFireFast(me);
                Vehicle myVeh = me.IsInVehicle() ? me.CurrentVehicle : null;
                int myVehHandle = (myVeh != null && myVeh.Exists()) ? myVeh.Handle : 0;

                Vehicle[] nearby = World.GetNearbyVehicles(me.Position, 220f);
                if (nearby == null) return;

                for (int i = 0; i < nearby.Length; i++)
                {
                    ShieldHostAllyVehicle(nearby[i], me, myVehHandle, remotePlayerHandles);
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ProtectHostAllyMissionVehicles", coopEx); }
        }

        private HashSet<int> GuardAllyFriendlyFireFast(Ped me)
        {
            int buddyGroupHash = _buddyGroup.Hash;
            int myGroup = me.RelationshipGroup.Hash;
            int mySquadGroup = Function.Call<int>(Hash.GET_PLAYER_GROUP, Game.Player.Handle);
            Function.Call(Hash.CLEAR_RELATIONSHIP_BETWEEN_GROUPS, 5, myGroup, buddyGroupHash);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 0, myGroup, buddyGroupHash);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 3, buddyGroupHash, myGroup);

            HashSet<int> remotePlayerHandles = new HashSet<int>();
            Dictionary<int, RageCoop.Client.Player> players = API.Players;
            if (players != null)
            {
                foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                {
                    if (kv.Key == API.LocalPlayerID) continue;
                    Ped rp = GetRemotePlayerPed(kv.Key);
                    if (rp != null && rp.Exists())
                    {
                        remotePlayerHandles.Add(rp.Handle);
                        RemotePedAnimStabilizer.EnsureRemotePlayerGroupAndPvp(rp, _buddyGroup);
                    }
                }
            }

            if (remotePlayerHandles.Count == 0) return remotePlayerHandles;

            NativeAudioState audio = NativeAudioState.Read();
            Ped[] nearPeds = World.GetNearbyPeds(me, 85f);
            for (int i = 0; i < nearPeds.Length; i++)
            {
                Ped p = nearPeds[i];
                if (p == null || !p.Exists() || p.IsDead || p == me || remotePlayerHandles.Contains(p.Handle)) continue;
                int pGrp = p.RelationshipGroup.Hash;
                bool inSquad = Function.Call<bool>(Hash.IS_PED_IN_GROUP, p.Handle) &&
                               Function.Call<int>(Hash.GET_PED_GROUP_INDEX, p.Handle) == mySquadGroup;
                int relMe = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                RemotePedAnimStabilizer.BoostHostMissionCriticalAlly(p, me, Game.IsMissionActive, inSquad, pGrp, myGroup, relMe);
                bool isAlly = (pGrp == myGroup) || inSquad || ProtectedStoryAllyModels.Contains(p.Model.Hash) || (relMe >= 0 && relMe <= 2);
                if (!isAlly) continue;

                Function.Call(Hash.CLEAR_RELATIONSHIP_BETWEEN_GROUPS, 5, pGrp, buddyGroupHash);
                Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 0, pGrp, buddyGroupHash);
                Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, p.Handle, false, false);
                Function.Call(Hash.SET_PED_CONFIG_FLAG, p.Handle, 128, false);
                int combatTarget = GameApi.CombatTargetHandle(p);
                bool targetingBuddy = combatTarget != 0 && remotePlayerHandles.Contains(combatTarget);
                if (!targetingBuddy)
                {
                    foreach (int rh in remotePlayerHandles)
                    {
                        if (Function.Call<bool>(Hash.IS_PED_IN_COMBAT, p.Handle, rh))
                        {
                            targetingBuddy = true;
                            break;
                        }
                    }
                }
                if (targetingBuddy && audio.CanClearAllyTasks(p.Handle))
                {
                    p.Task.ClearAll();
                    Function.Call(Hash.CLEAR_PED_SECONDARY_TASK, p.Handle);
                    Function.Call(Hash.REGISTER_HATED_TARGETS_AROUND_PED, p.Handle, 60f);
                    SendDiag("ALLY_FF_STOP", string.Format(CultureInfo.InvariantCulture,
                        "fast m=0x{0:X} grp=0x{1:X} relMe={2} squad={3}",
                        p.Model.Hash, pGrp, relMe, inSquad ? 1 : 0), 1.5);
                }
            }

            return remotePlayerHandles;
        }

        private void ShieldHostAllyVehicle(Vehicle v, Ped me, int myVehHandle, HashSet<int> remotePlayerHandles)
        {
            if (v == null || !v.Exists()) return;
            if (IsRemoteSyncedVehicle(v.Handle)) return;
            if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle)) return;

            if (v.IsDead)
            {
                if (_boostedAllyVehHandles.Contains(v.Handle) && _reportedDeadAllyVehHandles.Add(v.Handle))
                {
                    SendDiag("ALLY_VEH_DEAD", string.Format(CultureInfo.InvariantCulture,
                        "h={0} model=0x{1:X} eng={2:F0} body={3:F0} pos=({4:F0},{5:F0},{6:F0})",
                        v.Handle, v.Model.Hash, v.EngineHealth, v.BodyHealth, v.Position.X, v.Position.Y, v.Position.Z), 0.2);
                }
                return;
            }

            bool isHostVeh = (myVehHandle != 0 && v.Handle == myVehHandle);
            bool hasAllyNpc = false;
            bool hasHostileNpc = false;
            Ped[] occ = v.Occupants;
            if (occ != null)
            {
                for (int o = 0; o < occ.Length; o++)
                {
                    Ped p = occ[o];
                    if (p == null || !p.Exists() || p.IsDead || p == me || remotePlayerHandles.Contains(p.Handle)) continue;
                    int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                    int grpRel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_GROUPS, p.RelationshipGroup.Hash, me.RelationshipGroup.Hash);
                    if (rel >= 4 || grpRel >= 4) { hasHostileNpc = true; break; }
                    if ((rel >= 0 && rel <= 2) || (grpRel >= 0 && grpRel <= 2)) hasAllyNpc = true;
                }
            }

            bool isDestroyTarget = HasRedTargetBlip(v);
            if (hasHostileNpc || isDestroyTarget)
            {
                if (_boostedAllyVehHandles.Remove(v.Handle) ||
                    (isDestroyTarget && !hasAllyNpc && (v.Health > 1000 || v.EngineHealth > 1000f || v.MaxHealth > 1000)))
                {
                    ClearVehicleShield(v);
                }
                return;
            }
            bool postCsMissionAir = _hostCutsceneEndedAt != DateTime.MinValue &&
                                    (DateTime.UtcNow - _hostCutsceneEndedAt).TotalSeconds < 6.0 &&
                                    (v.IsPlane || v.IsHelicopter);
            if (!hasAllyNpc && !isHostVeh && !postCsMissionAir)
            {
                if (_boostedAllyVehHandles.Remove(v.Handle))
                {
                    ClearVehicleShield(v);
                }
                return;
            }

            bool firstBoost = _boostedAllyVehHandles.Add(v.Handle);
            Function.Call(Hash.SET_VEHICLE_STRONG, v.Handle, true);
            Function.Call(Hash.SET_VEHICLE_EXPLODES_ON_HIGH_EXPLOSION_DAMAGE, v.Handle, false);

            if (hasAllyNpc || postCsMissionAir)
            {
                Function.Call(Hash.SET_ENTITY_PROOFS, v.Handle, false, true, true, true, true, false, false, false);
                if (firstBoost)
                {
                    if (v.MaxHealth < 4000) v.MaxHealth = 4000;
                    if (v.Health < 4000) v.Health = 4000;
                    if (v.BodyHealth < 2500f) v.BodyHealth = 2500f;
                    if (v.EngineHealth < 2500f) v.EngineHealth = 2500f;
                    if (v.PetrolTankHealth < 1500f) v.PetrolTankHealth = 1500f;
                    SendDiag("ALLY_SHIELD", string.Format(CultureInfo.InvariantCulture,
                        "h={0} model=0x{1:X} air={2} hp={3} eng={4:F0}",
                        v.Handle, v.Model.Hash, (v.IsPlane || v.IsHelicopter) ? 1 : 0, v.Health, v.EngineHealth), 1.0);
                }
                else
                {
                    if (v.PetrolTankHealth > 0f && v.PetrolTankHealth < 1000f)
                    {
                        SendDiag("ALLY_SAVE", string.Format(CultureInfo.InvariantCulture,
                            "h={0} model=0x{1:X} petrol={2:F0}->1200 eng={3:F0}",
                            v.Handle, v.Model.Hash, v.PetrolTankHealth, v.EngineHealth), 3.0);
                        v.PetrolTankHealth = 1200f;
                    }
                    if (v.EngineHealth > 0f && v.EngineHealth < 650f)
                    {
                        SendDiag("ALLY_SAVE", string.Format(CultureInfo.InvariantCulture,
                            "h={0} model=0x{1:X} eng={2:F0}->1000 hp={3}",
                            v.Handle, v.Model.Hash, v.EngineHealth, v.Health), 3.0);
                        v.EngineHealth = 1000f;
                    }
                }

                if (occ != null)
                {
                    for (int o = 0; o < occ.Length; o++)
                    {
                        Ped p = occ[o];
                        if (p == null || !p.Exists() || p.IsDead || p == me || remotePlayerHandles.Contains(p.Handle)) continue;
                        Function.Call(Hash.SET_ENTITY_PROOFS, p.Handle, false, true, false, true, false, false, false, false);
                        if (p.MaxHealth < 500) p.MaxHealth = 500;
                        if (p.Health < 350) p.Health = 500;
                    }
                }
            }
            else if (isHostVeh && firstBoost)
            {
                if (v.MaxHealth < 2500) v.MaxHealth = 2500;
                if (v.Health < 2500) v.Health = 2500;
                if (v.BodyHealth < 1800f) v.BodyHealth = 1800f;
                if (v.EngineHealth < 1800f) v.EngineHealth = 1800f;
                if (v.PetrolTankHealth < 1200f) v.PetrolTankHealth = 1200f;
            }
        }

        private static bool HasRedTargetBlip(Vehicle v)
        {
            if (v == null || !v.Exists()) return false;
            int blip = Function.Call<int>(Hash.GET_BLIP_FROM_ENTITY, v.Handle);
            if (blip == 0 || !Function.Call<bool>(Hash.DOES_BLIP_EXIST, blip)) return false;
            int color = Function.Call<int>(Hash.GET_BLIP_COLOUR, blip);
            return color == 1 || color == 59 || color == 75;
        }

        private void ClearVehicleShield(Vehicle v)
        {
            if (v == null || !v.Exists()) return;
            Function.Call(Hash.SET_ENTITY_PROOFS, v.Handle, false, false, false, false, false, false, false, false);
            Function.Call(Hash.SET_VEHICLE_STRONG, v.Handle, false);
            Function.Call(Hash.SET_VEHICLE_EXPLODES_ON_HIGH_EXPLOSION_DAMAGE, v.Handle, true);
            if (v.Health > 1000) v.Health = 1000;
            if (v.BodyHealth > 1000f) v.BodyHealth = 1000f;
            if (v.EngineHealth > 1000f) v.EngineHealth = 1000f;
            if (v.PetrolTankHealth > 1000f) v.PetrolTankHealth = 1000f;
            SendDiag("ALLY_UNSHIELD", string.Format(CultureInfo.InvariantCulture,
                "h={0} model=0x{1:X} hp={2} eng={3:F0}",
                v.Handle, v.Model.Hash, v.Health, v.EngineHealth), 1.0);
        }

    }
}
