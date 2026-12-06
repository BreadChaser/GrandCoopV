using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class PartnerMissionScubaTests
    {
        [Fact]
        public void PartnerMissionScuba_EquipsDuringUnderwaterOrSwimmingMissionsOnly()
        {
            Assert.False(CoopParticipantPolicy.ShouldEnablePartnerMissionScuba(
                hostInMission: false, partnerSwimming: true, partnerSwimmingUnderwater: true, hostSwimmingUnderwater: true));
            Assert.False(CoopParticipantPolicy.ShouldEnablePartnerMissionScuba(
                hostInMission: true, partnerSwimming: false, partnerSwimmingUnderwater: false, hostSwimmingUnderwater: false));
            Assert.True(CoopParticipantPolicy.ShouldEnablePartnerMissionScuba(
                hostInMission: true, partnerSwimming: true, partnerSwimmingUnderwater: false, hostSwimmingUnderwater: false));
            Assert.True(CoopParticipantPolicy.ShouldEnablePartnerMissionScuba(
                hostInMission: true, partnerSwimming: false, partnerSwimmingUnderwater: true, hostSwimmingUnderwater: false));
            Assert.True(CoopParticipantPolicy.ShouldEnablePartnerMissionScuba(
                hostInMission: true, partnerSwimming: false, partnerSwimmingUnderwater: false, hostSwimmingUnderwater: true));
        }
    }
}
