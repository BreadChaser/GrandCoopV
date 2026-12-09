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
        public const double WeaponVisualRepairCooldownSeconds = 2.5;
        public const uint UnarmedWeaponHash = 0xA2719263u;

        // Ambient shop clerks & club bouncers marked as mission entities by Story Mode shop scripts.
        // They are NOT waiting Story mission triggers and must not disarm remote players nearby.
        public static bool IsAmbientShopOrBouncerPedModel(int modelHash)
        {
            uint h = unchecked((uint)modelHash);
            return h == 0x9E08633Du || // s_m_y_ammucity_01 (Pillbox/city Ammu-Nation clerk)
                   h == 0x0DE9A30Au || // s_m_m_ammucountry (country Ammu-Nation clerk)
                   h == 0x9FD4292Du || // s_m_m_bouncer_01 (Vanilla Unicorn bouncer)
                   h == 0x18CE57D0u || // mp_m_shopkeep_01
                   h == 0x11A9B06Eu || // s_f_y_shop_low
                   h == 0x3F039CBAu || // s_f_y_shop_mid
                   h == 0xE5A11106u || // s_m_y_barman_01
                   h == 0x418DFF92u || // s_m_m_hairdress_01
                   h == 0x94AE2B8Cu;   // u_m_y_tattoo_01
        }

        public static bool ShouldDisarmRemoteForTriggerPed(
            float distRemoteToTriggerMeters,
            int remoteInteriorId,
            int triggerInteriorId,
            bool isAmbientShopOrBouncerModel)
        {
            if (isAmbientShopOrBouncerModel) return false;
            if (triggerInteriorId != 0 && triggerInteriorId != remoteInteriorId) return false;
            return ShouldDisarmRemoteNearTrigger(distRemoteToTriggerMeters);
        }

        // True when a remote ped has an armed weapon hash selected on foot (e.g. GTA Online DLC weapon
        // equipped by RAGECOOP before REQUEST_WEAPON_ASSET finished streaming), leaving its 3D weapon
        // object missing/invisible, and the weapon asset is now loaded and ready for a clean re-equip.
        public static bool ShouldRepairMissingRemoteWeaponVisual(
            uint targetWeaponHash,
            uint currentWeaponHash,
            bool inVehicle,
            bool hasVisibleWeaponObject,
            bool weaponAssetLoaded,
            double secondsSinceLastRepair)
        {
            if (inVehicle || hasVisibleWeaponObject || !weaponAssetLoaded) return false;
            if (targetWeaponHash == 0u || targetWeaponHash == UnarmedWeaponHash) return false;
            if (currentWeaponHash != targetWeaponHash) return false;
            return secondsSinceLastRepair >= WeaponVisualRepairCooldownSeconds;
        }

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
