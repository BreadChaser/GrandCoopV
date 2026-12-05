using System;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;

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
    }
}
