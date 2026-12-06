using System;

namespace GrandCoopV.Core
{
    public static class PlayTogetherEnemyScalerPolicy
    {
        public const double ExtraEnemiesPerPartner = 0.75;
        public const float MinimumPlayerClearance = 12f;
        public const int MaxSafePedPoolUsed = PartnerMissionDirectorPolicy.MaxSafePedPoolUsed;
        public const int MaxSafeVehiclePoolUsed = PartnerMissionDirectorPolicy.MaxSafeVehPoolUsed;

        public static bool IsRealHostile(bool missionEntity, bool storyAlly, bool player, bool clone,
            int relationship, bool inCombat) => missionEntity && !storyAlly && !player && !clone &&
            (relationship >= 5 && relationship < 255 || relationship == 4 && inCombat);

        public static int ComputeDesiredCloneCount(int realHostileCount, int connectedPlayerCount)
        {
            if (realHostileCount < 1 || connectedPlayerCount < 2) return 0;
            long partners = connectedPlayerCount - 1L;
            double scaled = Math.Ceiling(realHostileCount * ExtraEnemiesPerPartner * partners);
            return scaled >= int.MaxValue ? int.MaxValue : (int)scaled;
        }

        public static int PedBudget(int desired, int alreadySpawned, int usedPool) =>
            Math.Max(0, Math.Min(Math.Max(0, desired) - Math.Max(0, alreadySpawned),
                MaxSafePedPoolUsed - Math.Max(0, usedPool)));

        public static int VehicleBudget(int mountedGroups, int alreadySpawned, int usedPool) =>
            Math.Max(0, Math.Min(Math.Max(0, mountedGroups) - Math.Max(0, alreadySpawned),
                MaxSafeVehiclePoolUsed - Math.Max(0, usedPool)));
    }
}
