namespace GrandCoopV.Core
{
    public sealed class HostRemoteVehicleCheck
    {
        public bool IsWingman { get; set; }
        public bool IsCutsceneSpawnedClone { get; set; }
        public bool InPostCutsceneWindow { get; set; }
        public bool SameModelAsMissionVehicle { get; set; }
        public bool IsAircraft { get; set; }
        public bool HasRemotePlayerSeated { get; set; }
        public bool PeerNearOrMoving { get; set; }
        public bool HasAnyOccupant { get; set; }
        public float DistanceToMissionVehicle { get; set; }
        public float DuplicateRadius { get; set; }
    }

    public sealed class PartnerLocalVehicleCheck
    {
        public bool CleanWorldEnabled { get; set; }
        public bool PartnerPlayingCutscene { get; set; }
        public bool PartnerInsideVehicle { get; set; }
        public bool IsWingmanVehicle { get; set; }
        public bool IsHostOriginated { get; set; }
        public bool IsProtectedVehicle { get; set; }
        public bool IsPartnerLastVehicle { get; set; }
    }

    public static class DuplicateVehiclePolicy
    {
        public static bool ShouldHostPurgeRemoteVehicle(HostRemoteVehicleCheck c)
        {
            if (c == null || c.IsWingman) return false;

            if (c.InPostCutsceneWindow && c.IsCutsceneSpawnedClone)
                return true;

            if (c.InPostCutsceneWindow && c.SameModelAsMissionVehicle && c.IsAircraft &&
                c.DistanceToMissionVehicle < c.DuplicateRadius && !c.HasRemotePlayerSeated)
                return true;

            if (c.PeerNearOrMoving || c.HasAnyOccupant)
                return false;

            bool exactOverlap = c.DistanceToMissionVehicle < 1.5f;
            return (c.SameModelAsMissionVehicle && c.DistanceToMissionVehicle < c.DuplicateRadius) || exactOverlap;
        }

        // Collision is only suppressed (for one frame) on an empty, same-model, overlapping duplicate about to be purged.
        // Driven, occupied or Wingman vehicles always keep full collision with their friends' vehicles.
        public static bool ShouldDisableCollisionThisFrame(
            bool isWingman, bool hasRemotePlayer, bool hasAnyOccupant, bool sameModel, float distance, float duplicateRadius)
        {
            if (isWingman || hasRemotePlayer || hasAnyOccupant) return false;
            return sameModel && distance < duplicateRadius;
        }

        // RemoteVehicleCollisionShield must NEVER disable collision on a vehicle driven by the local player
        // (otherwise Partner phases straight through Host's traffic and friends' cars). Only ghost for a
        // single frame when two non-driven vehicles of the exact same model are stacked inside each other.
        public static bool ShouldShieldOverlappingRemotePairThisFrame(
            bool sameModel, float distanceMeters, bool eitherVehicleDrivenByLocalPlayer)
        {
            if (eitherVehicleDrivenByLocalPlayer || !sameModel) return false;
            return distanceMeters >= 0f && distanceMeters < 1.8f;
        }

        public static bool ShouldPartnerDropStrayLocalVehicle(PartnerLocalVehicleCheck c)
        {
            if (c == null) return false;
            if (!c.CleanWorldEnabled || c.PartnerPlayingCutscene) return false;
            if (c.PartnerInsideVehicle || c.IsWingmanVehicle) return false;
            if (c.IsHostOriginated || c.IsProtectedVehicle || c.IsPartnerLastVehicle) return false;
            return true;
        }

        // On Partner, when a mission checkpoint reloads or Host recycles a parked vehicle, the newly
        // spawned remote SyncedVehicle arrives at the exact same spot while the old stale SyncedVehicle
        // is still inside our 6s keepAlive window. Evict the stale duplicate immediately instead of
        // letting both vehicles stack inside each other.
        public static bool ShouldPartnerEvictStaleOverlappingRemoteVehicle(
            bool isPartner,
            bool sameModel,
            float distanceMeters,
            long thisElapsedMs,
            long otherElapsedMs,
            bool localPlayerInside,
            bool remotePlayerInside,
            bool isProtectedWingmanOrRace)
        {
            if (!isPartner || !sameModel || localPlayerInside || remotePlayerInside || isProtectedWingmanOrRace)
                return false;
            return distanceMeters >= 0f && distanceMeters <= 3.5f &&
                   thisElapsedMs >= 1500L && otherElapsedMs >= 0L && otherElapsedMs < 1200L;
        }
    }
}
