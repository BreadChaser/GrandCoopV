using System;

namespace GrandCoopV.Core
{
    public enum DoorRatioAction
    {
        None = 0,
        MirrorOpenRatio = 1,
        ReleaseToNaturalPhysics = 2
    }

    // Pure policy for synchronizing GTA V building/garage doors without latching hinged doors stuck open.
    public static class DoorSyncPolicy
    {
        public static bool IsAutomaticOrScriptForcedDoor(float automaticDistance, int hostDoorState, float hostOpenRatio = 0f)
        {
            if (automaticDistance > 0.1f) return true;
            if (hostDoorState == 4 || hostDoorState == 5 || hostDoorState == 6) return true;
            return hostDoorState == 1 && Math.Abs(hostOpenRatio) > 0.15f;
        }

        public static DoorRatioAction EvaluateHostDoorRatio(
            float automaticDistance,
            int hostDoorState,
            float hostOpenRatio,
            float localOpenRatio,
            bool wasRatioForced)
        {
            // Never call DOOR_SYSTEM_SET_OPEN_RATIO on ordinary hinged doors (AutoDist <= 0.1 && state == 0):
            // forcing open ratio on hinged doors latches them open and prevents GTA V's hinge spring from closing them.
            bool isAutoOrForced = IsAutomaticOrScriptForcedDoor(automaticDistance, hostDoorState, hostOpenRatio);
            if (!isAutoOrForced)
            {
                return wasRatioForced ? DoorRatioAction.ReleaseToNaturalPhysics : DoorRatioAction.None;
            }

            if (Math.Abs(hostOpenRatio) > 0.12f)
            {
                if (Math.Abs(localOpenRatio - hostOpenRatio) > 0.12f)
                    return DoorRatioAction.MirrorOpenRatio;
                return DoorRatioAction.None;
            }

            return wasRatioForced ? DoorRatioAction.ReleaseToNaturalPhysics : DoorRatioAction.None;
        }

        // Returns true if a remote melee swing at distance `dist` is close enough to land on the local player.
        public static bool ShouldApplyRemoteMeleeHitToLocalPlayer(
            bool localPlayerAlive,
            bool localPlayerInVehicle,
            bool inCutsceneOrRegroup,
            float distanceToAttacker,
            float forwardDot)
        {
            if (!localPlayerAlive || localPlayerInVehicle || inCutsceneOrRegroup)
                return false;
            return distanceToAttacker <= 1.85f && forwardDot >= 0.25f;
        }
    }
}
