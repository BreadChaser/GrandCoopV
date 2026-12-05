using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class MissionParticipationObjectivePolicyTests
    {
        private static readonly Vec3F Target = new Vec3F(20, 20, 10);
        private static readonly Vec3F Cover = new Vec3F(15, 14, 10);
        private static readonly ObjectiveSite Site = new ObjectiveSite(Target, 5, Cover, 3, -17);

        [Fact]
        public void BindsOnlyAuthoredHostileWithProfileModelAndSight()
        {
            Assert.True(MissionParticipationObjectivePolicy.IsBoundHostile(Site, Target, -17, true, true, false, true));
            Assert.False(MissionParticipationObjectivePolicy.IsBoundHostile(Site, Target, -16, true, true, false, true));
            Assert.False(MissionParticipationObjectivePolicy.IsBoundHostile(Site, Target, -17, false, true, false, true));
            Assert.False(MissionParticipationObjectivePolicy.IsBoundHostile(Site, Target, -17, true, false, false, true));
            Assert.False(MissionParticipationObjectivePolicy.IsBoundHostile(Site, Target, -17, true, true, true, true));
            Assert.False(MissionParticipationObjectivePolicy.IsBoundHostile(Site, Target, -17, true, true, false, false));
            Assert.False(MissionParticipationObjectivePolicy.IsBoundHostile(null, Target, -17, true, true, false, true));
        }

        [Fact]
        public void CoordinateFallbackAndStaleOrWrongModelAreDisplayOnly()
        {
            const ObjectiveFlags contact = ObjectiveFlags.ContactAllowed;
            Assert.True(MissionParticipationObjectivePolicy.CanConfirm(contact, -20, -17, -17, Target, Target, 10, 3009));
            Assert.False(MissionParticipationObjectivePolicy.CanConfirm(contact, -20, -17, -17, Target, Target, 10, 3010));
            Assert.False(MissionParticipationObjectivePolicy.CanConfirm(contact, 0, -17, -17, Target, Target, 10, 11));
            Assert.False(MissionParticipationObjectivePolicy.CanConfirm(contact, -20, -17, -16, Target, Target, 10, 11));
            Assert.False(MissionParticipationObjectivePolicy.CanConfirm(contact | ObjectiveFlags.Protect, -20, -17, -17, Target, Target, 10, 11));
            Assert.False(MissionParticipationObjectivePolicy.CanConfirm(contact | ObjectiveFlags.AreaOnly, -20, -17, -17, Target, Target, 10, 11));
        }

        [Fact]
        public void ContactsAreScopedToCoverWitnessAndDedupedPerPartner()
        {
            var contact = new ObjectiveContactTracker();
            Assert.False(contact.TryConfirm(2, 7, Site, Cover, Target, true, true));
            Assert.False(contact.TryConfirm(2, 7, Site, Target + new Vec3F(50, 0, 0), Cover, true, true));
            Assert.False(contact.TryConfirm(2, 7, Site, Cover, Cover, false, true));
            Assert.False(contact.TryConfirm(2, 7, Site, Cover, Cover, true, false));
            Assert.True(contact.TryConfirm(2, 7, Site, Cover, Cover, true, true));
            Assert.False(contact.TryConfirm(2, 7, Site, Cover, Cover, true, true));
            Assert.True(contact.TryConfirm(3, 7, Site, Cover, Cover, true, true));
            contact.Clear();
            Assert.True(contact.TryConfirm(2, 7, Site, Cover, Cover, true, true));
        }
    }
}
