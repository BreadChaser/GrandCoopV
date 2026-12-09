namespace GrandCoopV.Core
{
    public sealed class PartnerKillAttributionCheck
    {
        public bool IsHost { get; set; }
        public bool MissionActive { get; set; }
        public bool InCutscene { get; set; }
        public bool IsMissionEntity { get; set; }
        public bool IsLocalPlayer { get; set; }
        public bool IsRemotePlayer { get; set; }
        public bool IsProtectedStoryAlly { get; set; }
        public bool AlreadyAttributed { get; set; }
        public bool AlreadyDamagedByHost { get; set; }
        public bool IsDead { get; set; }
        public bool IsFriendlyToHost { get; set; }
        public bool DamagedByPartner { get; set; }
        public bool KilledByPartnerOrSyncedDeath { get; set; }
        public bool HealthBelowMax { get; set; }
    }

    /// <summary>
    /// Pure policy deciding when Host should register a silent 1-damage credit hit on a Story
    /// mission enemy that a Partner just shot or killed. Prevents soft-locks in mission scripts
    /// (such as Meltdown / michael4) that gate progression on HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY(enemy, PLAYER_PED_ID()).
    /// </summary>
    public static class PartnerKillAttributionPolicy
    {
        public const int ScanIntervalMs = 150;
        public const float ScanRadiusMeters = 80f;
        public const uint RageCoopSyncedKillHash = 0xCDC174B0u;
        public const uint CreditWeaponHash = 0x1B06D571u; // WEAPON_PISTOL

        public static bool ShouldCreditPartnerDamageToHost(PartnerKillAttributionCheck c)
        {
            if (c == null || !c.IsHost || !c.MissionActive || c.InCutscene) return false;
            if (!c.IsMissionEntity || c.IsLocalPlayer || c.IsRemotePlayer || c.IsProtectedStoryAlly) return false;
            if (c.AlreadyAttributed || c.AlreadyDamagedByHost) return false;
            if (c.IsFriendlyToHost) return false;

            if (c.IsDead)
            {
                return c.KilledByPartnerOrSyncedDeath || c.DamagedByPartner;
            }

            return c.DamagedByPartner && c.HealthBelowMax;
        }
    }
}
