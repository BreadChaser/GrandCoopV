using System;

namespace GrandCoopV.Core
{
    public enum DirectorIntensity
    {
        Off = 0,
        Normal = 1,
        Heavy = 2
    }

    /// <summary>
    /// Pure scheduling, enemy-scaling, safety-cap, and cleanup policy for PartnerMissionDirector.
    /// Keeps all co-op reinforcements fun, faction-accurate, pool-safe, and guaranteed never to
    /// block or soft-lock Rockstar's Story Mode mission scripts.
    /// </summary>
    public static class PartnerMissionDirectorPolicy
    {
        public const int MaxSafePedPoolUsed = 165;
        public const int MaxSafeVehPoolUsed = 185;
        public const int HardMaxDirectorPeds = 6;
        public const int HardMaxDirectorAircraft = 2;
        public const int HardMaxPursuitVehicles = 2;
        public const int HardMaxPatrolBoats = 1;
        public const int HardMaxWildlifeTargets = 2;
        public const float MaxPartnerDistanceForScaling = 240f;
        public const float CleanupDistanceFromAllPlayers = 220f;
        public const float MaxGroundSpawnVerticalDelta = 12f;
        public const float StashPickupRadiusFoot = 3.8f;
        public const float StashPickupRadiusAirHorizontal = 14.0f;
        public const float StashPickupRadiusAirVertical = 24.0f;
        public const double GroundWaveCooldownSeconds = 18.0;
        public const double WildlifeCooldownSeconds = 14.0;
        public const double PursuitCarCooldownNormalSeconds = 24.0;
        public const double PursuitCarCooldownHeavySeconds = 16.0;
        public const double BoatWaveCooldownSeconds = 26.0;
        public const double AirWaveCooldownSeconds = 26.0;
        public const double StashSpawnCooldownSeconds = 4.5;
        public const double DeadBodyCleanupSeconds = 10.0;
        public const double RoleHeartbeatSeconds = 5.0;
        public const double PartnerSpecClearGraceSeconds = 4.0;
        public const int StashBonusCash = 500;
        public const int StashCompletionBonusCash = 1000;

        /// <summary>
        /// Prevents a race where Host sends MROLE|script before HostState flips hostMissionActive=true:
        /// Partner keeps the newly received role spec for at least PartnerSpecClearGraceSeconds.
        /// </summary>
        public static bool ShouldClearPartnerSpecWhenHostIdle(bool hostMissionActive, double secondsSinceSpecReceived)
        {
            if (hostMissionActive) return false;
            return secondsSinceSpecReceived >= PartnerSpecClearGraceSeconds;
        }

        /// <summary>
        /// True only for genuine hostile mission enemies — never Story allies (Franklin/Trevor/Michael/
        /// heist crew whose Relationship is Companion=0/Respect=1/Like=2 even if IsInCombat flips true
        /// inside the heist van during a quiet drive to the bank).
        /// </summary>
        public static bool IsTrueMissionHostile(bool isStoryAlly, int relationshipToHost, bool isInCombat)
        {
            if (isStoryAlly) return false;
            if (relationshipToHost <= 2) return false;
            return relationshipToHost == 5 || (relationshipToHost == 4 && isInCombat);
        }

        public static int ComputeObjectiveTargetCount(DirectorScalingMode mode, int stashTargetCount)
        {
            switch (mode)
            {
                case DirectorScalingMode.BonusStash: return stashTargetCount > 0 ? stashTargetCount : 3;
                case DirectorScalingMode.WildlifeHunt: return 2;
                case DirectorScalingMode.AerialEscort: return 2;
                case DirectorScalingMode.Light: return 3;
                case DirectorScalingMode.Standard:
                case DirectorScalingMode.HybridEscort: return 5;
                case DirectorScalingMode.Heavy: return 8;
                default: return 0;
            }
        }

        public static int ComputeDesiredExtraGroundEnemies(
            DirectorScalingMode mode,
            DirectorIntensity intensity,
            int connectedPlayerCount,
            int existingMissionHostiles,
            bool requiresCombatToScale)
        {
            if (intensity == DirectorIntensity.Off || mode == DirectorScalingMode.None ||
                mode == DirectorScalingMode.AerialEscort || mode == DirectorScalingMode.WildlifeHunt ||
                mode == DirectorScalingMode.BonusStash)
                return 0;

            int extraPlayers = connectedPlayerCount - 1;
            if (extraPlayers <= 0) return 0;
            if (requiresCombatToScale && existingMissionHostiles <= 0) return 0;

            int basePerPlayer;
            switch (mode)
            {
                case DirectorScalingMode.Light:
                    basePerPlayer = 2;
                    break;
                case DirectorScalingMode.Standard:
                case DirectorScalingMode.HybridEscort:
                    basePerPlayer = 3;
                    break;
                case DirectorScalingMode.Heavy:
                    basePerPlayer = 4;
                    break;
                default:
                    return 0;
            }

            int desired = basePerPlayer * extraPlayers;
            if (intensity == DirectorIntensity.Heavy)
            {
                desired += (mode == DirectorScalingMode.Light ? 1 : 2);
            }

            // Never double-overwhelm tiny 1-enemy skirmishes in Normal mode
            if (requiresCombatToScale && intensity == DirectorIntensity.Normal && existingMissionHostiles <= 2 && desired > 2)
            {
                desired = 2;
            }

            return Math.Min(desired, HardMaxDirectorPeds);
        }

        public static int ComputeDesiredEscortAircraft(
            DirectorScalingMode mode,
            DirectorIntensity intensity,
            int connectedPlayerCount,
            bool hostAirborneAbove45m)
        {
            if (intensity == DirectorIntensity.Off ||
                (mode != DirectorScalingMode.AerialEscort && mode != DirectorScalingMode.HybridEscort))
                return 0;
            if (connectedPlayerCount < 2 || !hostAirborneAbove45m)
                return 0;

            int desired = intensity == DirectorIntensity.Heavy ? 2 : 1;
            if (connectedPlayerCount >= 3) desired = 2;
            return Math.Min(desired, HardMaxDirectorAircraft);
        }

        /// <summary>
        /// Calm, balanced faction pursuit vehicle cap when Host or Partner is driving/chasing
        /// during an active combat or chase mission (1 car in Normal, 2 in Heavy).
        /// </summary>
        public static int ComputeDesiredPursuitVehicles(
            DirectorScalingMode mode,
            DirectorIntensity intensity,
            int connectedPlayerCount,
            bool anyPlayerInGroundVehicle,
            int existingMissionHostiles,
            bool requiresCombatToScale)
        {
            if (intensity == DirectorIntensity.Off || mode == DirectorScalingMode.None ||
                mode == DirectorScalingMode.AerialEscort || mode == DirectorScalingMode.WildlifeHunt ||
                mode == DirectorScalingMode.BonusStash || mode == DirectorScalingMode.HybridEscort)
                return 0;
            if (connectedPlayerCount < 2 || !anyPlayerInGroundVehicle)
                return 0;
            if (requiresCombatToScale && existingMissionHostiles < 2)
                return 0;

            int desired = intensity == DirectorIntensity.Heavy ? 2 : 1;
            return Math.Min(desired, HardMaxPursuitVehicles);
        }

        public static int ComputeDesiredPatrolBoats(
            DirectorScalingMode mode,
            DirectorIntensity intensity,
            int connectedPlayerCount,
            bool anyPlayerInBoat,
            int existingMissionHostiles,
            bool requiresCombatToScale)
        {
            if (intensity == DirectorIntensity.Off || connectedPlayerCount < 2 || !anyPlayerInBoat)
                return 0;
            if (mode != DirectorScalingMode.HybridEscort &&
                mode != DirectorScalingMode.Standard &&
                mode != DirectorScalingMode.Heavy)
                return 0;
            if (requiresCombatToScale && existingMissionHostiles <= 0)
                return 0;
            return HardMaxPatrolBoats;
        }

        public static bool ShouldCollectStash(
            float partnerDist3D,
            bool partnerAirborne,
            float horizontalDist,
            float verticalDelta)
        {
            if (float.IsNaN(partnerDist3D) || float.IsNaN(horizontalDist) || float.IsNaN(verticalDelta))
                return false;
            if (partnerDist3D <= StashPickupRadiusFoot)
                return true;
            if (partnerAirborne &&
                horizontalDist <= StashPickupRadiusAirHorizontal &&
                Math.Abs(verticalDelta) <= StashPickupRadiusAirVertical)
                return true;
            return false;
        }

        public static int ComputeStashBonusCash(int completedCount, int targetCount)
        {
            if (completedCount <= 0) return 0;
            int total = StashBonusCash;
            if (targetCount > 0 && completedCount >= targetCount)
            {
                total += StashCompletionBonusCash;
            }
            return total;
        }

        public static int GetWildlifeModelForScript(string scriptName, out string animalTag, out string displayName)
        {
            if (!string.IsNullOrEmpty(scriptName) &&
                string.Equals(scriptName.Trim(), "hunting1", StringComparison.OrdinalIgnoreCase))
            {
                animalTag = "coyote";
                displayName = "Co-op Coyote";
                return PartnerMissionCatalog.PedCoyote;
            }
            animalTag = "elk";
            displayName = "Co-op Trophy Elk";
            return PartnerMissionCatalog.PedDeer;
        }

        public static bool CanSpawnPursuitVehicle(
            bool missionActive,
            bool inCutsceneOrSwitch,
            float partnerDistToHost,
            int currentPedPoolUsed,
            int currentVehPoolUsed,
            double secondsSinceLastPursuit,
            DirectorIntensity intensity)
        {
            if (!missionActive || inCutsceneOrSwitch || intensity == DirectorIntensity.Off) return false;
            if (float.IsNaN(partnerDistToHost) || partnerDistToHost > MaxPartnerDistanceForScaling) return false;
            if (currentPedPoolUsed >= MaxSafePedPoolUsed || currentVehPoolUsed >= MaxSafeVehPoolUsed) return false;

            double cooldown = intensity == DirectorIntensity.Heavy
                ? PursuitCarCooldownHeavySeconds
                : PursuitCarCooldownNormalSeconds;
            return secondsSinceLastPursuit >= cooldown;
        }

        public static bool IsSpawnElevationSafe(float spawnZ, float anchorZ)
        {
            if (float.IsNaN(spawnZ) || float.IsNaN(anchorZ)) return false;
            return Math.Abs(spawnZ - anchorZ) <= MaxGroundSpawnVerticalDelta;
        }

        public static bool CanSpawnWave(
            bool missionActive,
            bool inCutsceneOrSwitch,
            float partnerDistToHost,
            int currentPedPoolUsed,
            int currentVehPoolUsed,
            double secondsSinceLastWave,
            bool isAerialWave)
        {
            if (!missionActive || inCutsceneOrSwitch) return false;
            if (float.IsNaN(partnerDistToHost) || partnerDistToHost > MaxPartnerDistanceForScaling) return false;
            if (currentPedPoolUsed >= MaxSafePedPoolUsed) return false;
            if (isAerialWave && currentVehPoolUsed >= MaxSafeVehPoolUsed) return false;

            double cooldown = isAerialWave ? AirWaveCooldownSeconds : GroundWaveCooldownSeconds;
            return secondsSinceLastWave >= cooldown;
        }

        public static bool ShouldCleanupDirectorEntity(
            bool missionActive,
            bool inCutscene,
            float minDistToAnyPlayer,
            bool isDead,
            double secondsDead)
        {
            if (!missionActive || inCutscene) return true;
            if (isDead && secondsDead >= DeadBodyCleanupSeconds) return true;
            if (!float.IsNaN(minDistToAnyPlayer) && minDistToAnyPlayer > CleanupDistanceFromAllPlayers) return true;
            return false;
        }

        public static bool ShouldTriggerPrologueHostageAssist(
            bool allowsHostagePartnerKill,
            bool hostControlLocked,
            float guardDistToHost,
            float partnerDistToGuard,
            bool partnerShootingTowardGuard,
            bool guardTookRecentDamage)
        {
            if (!allowsHostagePartnerKill || !hostControlLocked) return false;
            if (guardDistToHost > 2.6f || partnerDistToGuard > 22f) return false;
            return partnerShootingTowardGuard || guardTookRecentDamage;
        }

        public static int ComputeDesiredWildlifeTargets(
            DirectorScalingMode mode,
            DirectorIntensity intensity,
            int connectedPlayerCount)
        {
            if (intensity == DirectorIntensity.Off || mode != DirectorScalingMode.WildlifeHunt || connectedPlayerCount < 2)
                return 0;
            return Math.Min(intensity == DirectorIntensity.Heavy ? 2 : 1, HardMaxWildlifeTargets);
        }

        public static int ComputeKillBonusCash(EnemyFaction faction, bool isAircraftKill)
        {
            if (isAircraftKill) return 500;
            if (faction == EnemyFaction.Wildlife) return 350;
            switch (faction)
            {
                case EnemyFaction.Military:
                case EnemyFaction.Merryweather:
                case EnemyFaction.FibIaa:
                    return 250;
                case EnemyFaction.PoliceSwat:
                case EnemyFaction.Triads:
                case EnemyFaction.Cartel:
                    return 200;
                default:
                    return 150;
            }
        }

        public static DirectorIntensity CycleIntensity(DirectorIntensity current)
        {
            switch (current)
            {
                case DirectorIntensity.Normal: return DirectorIntensity.Heavy;
                case DirectorIntensity.Heavy: return DirectorIntensity.Off;
                default: return DirectorIntensity.Normal;
            }
        }

        public static string FormatIntensityLabel(DirectorIntensity intensity)
        {
            switch (intensity)
            {
                case DirectorIntensity.Off: return "Off";
                case DirectorIntensity.Heavy: return "Heavy";
                default: return "Normal";
            }
        }
    }
}
