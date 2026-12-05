using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Shared terrain, road-node, pursuit-chase, and safe entity-cleanup helpers for PartnerMissionDirector.
    /// </summary>
    internal static class PartnerDirectorSpawnHelpers
    {
        public static void AssignPursuitChaseTask(Ped driver, Ped target)
        {
            if (driver == null || !driver.Exists() || target == null || !target.Exists()) return;
            try
            {
                Function.Call(Hash.TASK_VEHICLE_CHASE, driver.Handle, target.Handle);
                Function.Call(Hash.SET_TASK_VEHICLE_CHASE_BEHAVIOR_FLAG, driver.Handle, 1, true);
                Function.Call(Hash.SET_TASK_VEHICLE_CHASE_IDEAL_PURSUIT_DISTANCE, driver.Handle, 12f);
                Function.Call(Hash.SET_DRIVE_TASK_MAX_CRUISE_SPEED, driver.Handle, 42f);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerDirectorSpawnHelpers.AssignPursuitChaseTask", ex); }
        }

        public static bool TryFindRoadNodeNear(Vector3 probe, Vector3 partnerPos, Vector3 hostPos, out Vector3 nodePos, out float heading)
        {
            nodePos = Vector3.Zero;
            heading = 0f;
            try
            {
                OutputArgument outPos = new OutputArgument();
                OutputArgument outHdg = new OutputArgument();
                if (!Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING,
                    probe.X, probe.Y, probe.Z, outPos, outHdg, 1, 3.0f, 0))
                    return false;
                Vector3 pos = outPos.GetResult<Vector3>();
                float hdg = outHdg.GetResult<float>();
                if (pos.LengthSquared() < 1f) return false;
                if (!PartnerMissionDirectorPolicy.IsSpawnElevationSafe(pos.Z, partnerPos.Z)) return false;
                if (pos.DistanceTo(partnerPos) < 32f || pos.DistanceTo(hostPos) < 28f) return false;
                nodePos = pos;
                heading = hdg;
                return true;
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerDirectorSpawnHelpers.TryFindRoadNodeNear", ex);
                return false;
            }
        }

        public static Vector3 ResolveSafeGroundPos(Vector3 candidate, float fallbackZ)
        {
            try
            {
                OutputArgument safeOut = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_SAFE_COORD_FOR_PED, candidate.X, candidate.Y, candidate.Z, true, safeOut, 16))
                {
                    Vector3 s = safeOut.GetResult<Vector3>();
                    if (s.LengthSquared() > 1f) return s;
                }
                float gz = World.GetGroundHeight(new Vector2(candidate.X, candidate.Y));
                if (gz > -50f && Math.Abs(gz - fallbackZ) < 40f)
                {
                    return new Vector3(candidate.X, candidate.Y, gz + 0.3f);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerDirectorSpawnHelpers.ResolveSafeGroundPos", ex); }
            return candidate;
        }

        public static void RemoveBlipSafe(Blip b)
        {
            try { if (b != null && b.Exists()) b.Delete(); }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerDirectorSpawnHelpers.RemoveBlipSafe", ex); }
        }

        public static void DeleteEntitySafe(Entity e)
        {
            try
            {
                if (e == null || !e.Exists()) return;
                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, e.Handle, false, true);
                e.Delete();
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerDirectorSpawnHelpers.DeleteEntitySafe", ex); }
        }

        public static bool IsInGroundVehicle(Ped p)
        {
            if (p == null || !p.Exists() || !p.IsInVehicle()) return false;
            Vehicle v = p.CurrentVehicle;
            if (v == null || !v.Exists()) return false;
            return !v.IsPlane && !v.IsHelicopter && !v.IsBoat && !v.IsSubmarine;
        }

        public static bool IsInWatercraft(Ped p)
        {
            if (p == null || !p.Exists() || !p.IsInVehicle()) return false;
            Vehicle v = p.CurrentVehicle;
            if (v == null || !v.Exists()) return false;
            return v.IsBoat || v.IsSubmarine;
        }

        public static PartnerMissionSpec DetectActiveStoryMission()
        {
            PartnerMissionSpec[] specs = PartnerMissionCatalog.AllSpecs;
            for (int i = 0; i < specs.Length; i++)
            {
                try
                {
                    if (Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, specs[i].ScriptHash) > 0)
                    {
                        return specs[i];
                    }
                }
                catch (Exception ex) { CoopLog.WarnThrottled("PartnerDirectorSpawnHelpers.DetectActiveStoryMission", ex); }
            }
            return PartnerMissionCatalog.GenericMissionSpec;
        }

        public static bool IsAnyPartnerHandle(int handle, List<Ped> partners)
        {
            for (int i = 0; i < partners.Count; i++)
            {
                if (partners[i].Handle == handle) return true;
            }
            return false;
        }

        public static List<Ped> CollectConnectedPartners(Func<int, Ped> getRemotePlayerPed, out int totalPlayers)
        {
            var list = new List<Ped>(4);
            totalPlayers = 1;
            if (getRemotePlayerPed == null) return list;
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players == null) return list;
                totalPlayers = Math.Max(1, players.Count);
                foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                {
                    if (kv.Key == API.LocalPlayerID) continue;
                    Ped rp = getRemotePlayerPed(kv.Key);
                    if (rp != null && rp.Exists() && !rp.IsDead) list.Add(rp);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerDirectorSpawnHelpers.CollectConnectedPartners", ex); }
            return list;
        }

        public static Ped FindNearestPartner(Vector3 origin, List<Ped> partners, out float bestDist)
        {
            Ped best = null;
            bestDist = float.MaxValue;
            for (int i = 0; i < partners.Count; i++)
            {
                float d = partners[i].Position.DistanceTo(origin);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = partners[i];
                }
            }
            return best;
        }

        public static float MinDistToPlayers(Vector3 pos, Ped me, List<Ped> partners)
        {
            float best = pos.DistanceTo(me.Position);
            for (int i = 0; i < partners.Count; i++)
            {
                float d = pos.DistanceTo(partners[i].Position);
                if (d < best) best = d;
            }
            return best;
        }

        public static void TickPrologueHostageRescue(
            Ped me,
            Dictionary<int, int> guardLastHp,
            Func<int, Ped> getRemotePlayerPed)
        {
            bool hostLocked = !Game.Player.CanControlCharacter;
            if (!hostLocked)
            {
                guardLastHp.Clear();
                return;
            }

            List<Ped> partners = CollectConnectedPartners(getRemotePlayerPed, out _);
            if (partners.Count == 0) return;

            try
            {
                Ped[] nearHost = World.GetNearbyPeds(me.Position, 2.8f);
                if (nearHost == null) return;

                for (int i = 0; i < nearHost.Length; i++)
                {
                    Ped g = nearHost[i];
                    if (g == null || !g.Exists() || g.IsDead || g.Handle == me.Handle) continue;
                    if (RemotePedAnimStabilizer.ProtectedStoryAllyModels.Contains(g.Model.Hash)) continue;
                    if (IsAnyPartnerHandle(g.Handle, partners)) continue;

                    Function.Call(Hash.SET_ENTITY_INVINCIBLE, g.Handle, false);
                    Function.Call(Hash.SET_ENTITY_ONLY_DAMAGED_BY_PLAYER, g.Handle, false);

                    int hp = g.Health;
                    bool tookDmg = guardLastHp.TryGetValue(g.Handle, out int prevHp) && hp < prevHp;
                    guardLastHp[g.Handle] = hp;

                    float guardDistToHost = g.Position.DistanceTo(me.Position);
                    for (int pIdx = 0; pIdx < partners.Count; pIdx++)
                    {
                        Ped rp = partners[pIdx];
                        float pDist = rp.Position.DistanceTo(g.Position);
                        bool aimingAndShooting = false;
                        if (Function.Call<bool>(Hash.IS_PED_SHOOTING, rp.Handle) && pDist <= 22f)
                        {
                            Vector3 toGuard = g.Position - rp.Position;
                            if (toGuard.LengthSquared() > 0.01f)
                            {
                                toGuard.Normalize();
                                aimingAndShooting = Vector3.Dot(rp.ForwardVector, toGuard) > 0.78f;
                            }
                        }

                        if (PartnerMissionDirectorPolicy.ShouldTriggerPrologueHostageAssist(
                            true, hostLocked, guardDistToHost, pDist, aimingAndShooting, tookDmg))
                        {
                            Function.Call(Hash.APPLY_DAMAGE_TO_PED, g.Handle, 500, true);
                            if (!g.IsDead) g.Health = 0;
                            Notification.PostTicker("~g~Co-op Rescue:~w~ Your partner took out the hostage-taker!", false);
                            guardLastHp.Remove(g.Handle);
                            return;
                        }
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerDirectorSpawnHelpers.TickPrologueHostageRescue", ex); }
        }
    }
}
