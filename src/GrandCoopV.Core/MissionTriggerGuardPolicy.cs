namespace GrandCoopV.Core
{
    /// <summary>
    /// Pure policy rules preventing synced Partner replicas/vehicles from triggering
    /// GTA V's "The mission has been disrupted" cancellation around unstarted Story
    /// mission trigger zones on Host.
    /// </summary>
    public static class MissionTriggerGuardPolicy
    {
        public const float GuardRadiusMeters = 65f;
        public const float DisarmRadiusMeters = 40f;
        public const int ScanIntervalMs = 250;
        public const int ShockClearIntervalMs = 250;
        public const int PassengerWarningCooldownMs = 10000;
        public const uint UnarmedWeaponHash = 0xA2719263u;

        /// <summary>
        /// When the pre-mission trigger guard disarms a remote ped near a waiting trigger NPC,
        /// resolve the effective weapon hash to Unarmed so neither PedSyncEnhancer nor RAGECOOP's
        /// CheckCurrentWeapon() re-creates floating weapon/component props on every tick.
        /// </summary>
        public static uint ResolveEffectiveRemoteWeaponHash(uint syncedWeaponHash, bool disarmedByTriggerGuard)
        {
            return disarmedByTriggerGuard ? UnarmedWeaponHash : syncedWeaponHash;
        }

        public static bool ShouldRunPreMissionGuard(
            bool isHost,
            bool missionActive,
            bool inCutscene,
            int remotePlayerCount)
        {
            return isHost && !missionActive && !inCutscene && remotePlayerCount > 0;
        }

        public static bool IsPreMissionTriggerCandidate(
            bool isMissionEntity,
            bool isLocalPlayer,
            bool isRemotePlayer,
            bool isDead,
            float distToHostMeters)
        {
            return isMissionEntity &&
                   !isLocalPlayer &&
                   !isRemotePlayer &&
                   !isDead &&
                   distToHostMeters >= 0f &&
                   distToHostMeters <= GuardRadiusMeters;
        }

        public static bool ShouldProtectTriggerEntityFromRemote(float distRemoteToTriggerMeters)
        {
            return distRemoteToTriggerMeters >= 0f && distRemoteToTriggerMeters <= GuardRadiusMeters;
        }

        public static bool ShouldDisarmRemoteNearTrigger(float distRemoteToTriggerMeters)
        {
            return distRemoteToTriggerMeters >= 0f && distRemoteToTriggerMeters <= DisarmRadiusMeters;
        }

        public static bool ShouldWarnHostPassengerAtTrigger(
            bool hostInVehicle,
            bool hostIsDriver,
            bool driverIsRemotePlayer,
            float nearestTriggerDistMeters)
        {
            return hostInVehicle &&
                   !hostIsDriver &&
                   driverIsRemotePlayer &&
                   nearestTriggerDistMeters >= 0f &&
                   nearestTriggerDistMeters <= DisarmRadiusMeters;
        }
    }
}
