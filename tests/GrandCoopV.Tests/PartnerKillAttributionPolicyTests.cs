using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class PartnerKillAttributionPolicyTests
    {
        private static PartnerKillAttributionCheck BaseCheck() => new PartnerKillAttributionCheck
        {
            IsHost = true,
            MissionActive = true,
            InCutscene = false,
            IsMissionEntity = true,
            IsLocalPlayer = false,
            IsRemotePlayer = false,
            IsProtectedStoryAlly = false,
            AlreadyAttributed = false,
            AlreadyDamagedByHost = false,
            IsDead = false,
            IsFriendlyToHost = false,
            DamagedByPartner = true,
            KilledByPartnerOrSyncedDeath = false,
            HealthBelowMax = true
        };

        [Fact]
        public void CreditsLiveMissionEnemyDamagedByPartner()
        {
            Assert.True(PartnerKillAttributionPolicy.ShouldCreditPartnerDamageToHost(BaseCheck()));
        }

        [Fact]
        public void CreditsDeadMissionEnemyKilledByPartnerOrRageCoopSync()
        {
            var c = BaseCheck();
            c.IsDead = true;
            c.DamagedByPartner = false;
            c.KilledByPartnerOrSyncedDeath = true;
            c.HealthBelowMax = false;
            Assert.True(PartnerKillAttributionPolicy.ShouldCreditPartnerDamageToHost(c));
        }

        [Fact]
        public void NeverCreditsAlliesFriendlyPedsPlayersCutscenesOrAlreadyCredited()
        {
            var ally = BaseCheck();
            ally.IsProtectedStoryAlly = true;
            Assert.False(PartnerKillAttributionPolicy.ShouldCreditPartnerDamageToHost(ally));

            var friendly = BaseCheck();
            friendly.IsFriendlyToHost = true;
            Assert.False(PartnerKillAttributionPolicy.ShouldCreditPartnerDamageToHost(friendly));

            var already = BaseCheck();
            already.AlreadyDamagedByHost = true;
            Assert.False(PartnerKillAttributionPolicy.ShouldCreditPartnerDamageToHost(already));

            var cs = BaseCheck();
            cs.InCutscene = true;
            Assert.False(PartnerKillAttributionPolicy.ShouldCreditPartnerDamageToHost(cs));

            var notMission = BaseCheck();
            notMission.MissionActive = false;
            Assert.False(PartnerKillAttributionPolicy.ShouldCreditPartnerDamageToHost(notMission));

            var fullHp = BaseCheck();
            fullHp.HealthBelowMax = false;
            Assert.False(PartnerKillAttributionPolicy.ShouldCreditPartnerDamageToHost(fullHp));
        }
    }
}
