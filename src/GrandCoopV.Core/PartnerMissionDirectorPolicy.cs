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
        public const float MaxPartnerDistanceForScaling = 240f;
        public const float CleanupDistanceFromAllPlayers = 175f;
        public const double GroundWaveCooldownSeconds = 18.0;
        public const double AirWaveCooldownSeconds = 26.0;
        public const double DeadBodyCleanupSeconds = 10.0;

        public static int ComputeDesiredExtraGroundEnemies(
            DirectorScalingMode mode,
            DirectorIntensity intensity,
            int connectedPlayerCount,
            int existingMissionHostiles,
            bool requiresCombatToScale)
        {
            if (intensity == DirectorIntensity.Off || mode == DirectorScalingMode.None || mode == DirectorScalingMode.AerialEscort)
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
            if (intensity == DirectorIntensity.Off || mode != DirectorScalingMode.AerialEscort)
                return 0;
            if (connectedPlayerCount < 2 || !hostAirborneAbove45m)
                return 0;

            int desired = intensity == DirectorIntensity.Heavy ? 2 : 1;
            if (connectedPlayerCount >= 3) desired = 2;
            return Math.Min(desired, HardMaxDirectorAircraft);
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

        public static int ComputeKillBonusCash(EnemyFaction faction, bool isAircraftKill)
        {
            if (isAircraftKill) return 500;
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
