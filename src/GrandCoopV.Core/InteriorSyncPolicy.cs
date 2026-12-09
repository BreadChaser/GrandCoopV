namespace GrandCoopV.Core
{
    // Pure policy for Partner interior MLO pinning and unpinning:
    // ensures unready, capped, or disabled interiors (e.g. Ammu-Nation shops or Story mission MLOs)
    // stream in cleanly without showing a grey void, while unpinning distant interiors so GTA V's
    // interior streaming pool never fills up over long sessions.
    public static class InteriorSyncPolicy
    {
        public const float UnpinDistanceMeters = 120f;

        public static bool ShouldPinInterior(bool isDisabled, bool isCapped, bool isReady)
        {
            return isDisabled || isCapped || !isReady;
        }

        // Only refresh interiors that were actually disabled or capped (e.g. Recycling Plant, Foundry).
        // Never refresh normal open interiors such as tunnels or already-open shops.
        public static bool ShouldRefreshInterior(bool isDisabled, bool isCapped)
        {
            return isDisabled || isCapped;
        }

        public static bool ShouldUnpinInterior(
            int pinnedInteriorId,
            int activeHostInteriorId,
            int activeLocalInteriorId,
            float distToHostMeters,
            float distToLocalMeters)
        {
            if (pinnedInteriorId <= 0) return false;
            if (pinnedInteriorId == activeHostInteriorId || pinnedInteriorId == activeLocalInteriorId) return false;
            return distToHostMeters > UnpinDistanceMeters && distToLocalMeters > UnpinDistanceMeters;
        }

        // Rescues Partner back inside Host's interior if they slip outside an elevator/vault wall
        // into the grey void (partnerInteriorId == 0) before GTA's out-of-bounds recovery pops them
        // onto the surface roof.
        public static bool ShouldRescuePartnerFromInteriorVoid(
            int hostInteriorId,
            int partnerInteriorId,
            bool inVehicle,
            bool isDead,
            float partnerZ,
            float hostZ,
            float horizontalDist,
            float velZ,
            bool isFalling)
        {
            if (hostInteriorId <= 0 || inVehicle || isDead || horizontalDist >= 60f) return false;
            if (partnerInteriorId == 0 && partnerZ < hostZ - 1.5f && (isFalling || velZ < -1.5f))
                return true;
            return isFalling && partnerZ < hostZ - 6.0f;
        }

        // Stops a teleport-triggered NEW_LOAD_SCENE_START_SPHERE once loaded or after 3.0s so GTA V's
        // streaming camera never stays pinned on an old interior sphere (causing low-LOD world textures).
        public static bool ShouldStopTeleportLoadScene(bool loadSceneActive, bool loadSceneLoaded, double elapsedSeconds)
        {
            if (!loadSceneActive) return false;
            return loadSceneLoaded || elapsedSeconds >= 3.0;
        }
    }
}
