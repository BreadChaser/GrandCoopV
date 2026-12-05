using System;

namespace GrandCoopV.Core
{
    public static class PlayTogetherEnemyScalerPolicy
    {
        public const int MaxClonedPeds = 8;
        public const int MaxClonedVehicles = 2;
        public const float MinimumPlayerClearance = 12f;
        public const int MaxSafePedPoolUsed = PartnerMissionDirectorPolicy.MaxSafePedPoolUsed;
        public const int MaxSafeVehiclePoolUsed = PartnerMissionDirectorPolicy.MaxSafeVehPoolUsed;

        public static bool IsRealHostile(bool missionEntity, bool storyAlly, bool player, bool clone,
            int relationship, bool inCombat) => missionEntity && !storyAlly && !player && !clone &&
            (relationship >= 5 && relationship < 255 || relationship == 4 && inCombat);

        public static int ComputeDesiredCloneCount(int realHostileCount, int connectedPlayerCount)
        {
            if (realHostileCount < 2 || connectedPlayerCount < 2) return 0;
            return (Math.Min(realHostileCount, MaxClonedPeds * 2) + 1) / 2;
        }

        public static int PedBudget(int desired, int alreadySpawned, int usedPool) =>
            Math.Max(0, Math.Min(Math.Min(desired, MaxClonedPeds) - Math.Max(0, alreadySpawned),
                MaxSafePedPoolUsed - Math.Max(0, usedPool)));

        public static int VehicleBudget(int mountedGroups, int alreadySpawned, int usedPool) =>
            Math.Max(0, Math.Min(Math.Min(mountedGroups, MaxClonedVehicles) - Math.Max(0, alreadySpawned),
                MaxSafeVehiclePoolUsed - Math.Max(0, usedPool)));
    }
}
