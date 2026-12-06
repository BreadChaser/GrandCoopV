using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class PlayTogetherSessionPolicyTests
    {
        [Theory]
        [InlineData(null, MissionParticipationMode.PlayTogether)]
        [InlineData("", MissionParticipationMode.PlayTogether)]
        [InlineData(" Play Together ", MissionParticipationMode.PlayTogether)]
        [InlineData("off\u0000", MissionParticipationMode.PlayTogether)]
        [InlineData("off", MissionParticipationMode.Off)]
        [InlineData("classic", MissionParticipationMode.Classic)]
        [InlineData("play-together\r\n", MissionParticipationMode.PlayTogether)]
        public void PreferencesDefaultAndRoundTrip(string token, MissionParticipationMode mode)
        {
            Assert.Equal(mode, PlayTogetherSessionPolicy.ParsePreference(token));
            Assert.Equal(mode, PlayTogetherSessionPolicy.ParsePreference(PlayTogetherSessionPolicy.PreferenceToken(mode)));
        }

        [Fact]
        public void SettingsCycleAllThreeOptions()
        {
            Assert.Equal(MissionParticipationMode.PlayTogether, PlayTogetherSessionPolicy.Cycle(MissionParticipationMode.Classic));
            Assert.Equal(MissionParticipationMode.Off, PlayTogetherSessionPolicy.Cycle(MissionParticipationMode.PlayTogether));
            Assert.Equal(MissionParticipationMode.Classic, PlayTogetherSessionPolicy.Cycle(MissionParticipationMode.Off));
        }

        [Fact]
        public void OffAndPlayTogetherGateTheWholeClassicDirector()
        {
            var classic = MissionParticipationMode.Classic;
            var off = MissionParticipationMode.Off;
            var together = MissionParticipationMode.PlayTogether;
            Assert.False(PlayTogetherSessionPolicy.ShouldRunClassic(false, false, true, classic, classic));
            Assert.True(PlayTogetherSessionPolicy.ShouldRunClassic(true, false, true, classic, classic));
            Assert.False(PlayTogetherSessionPolicy.ShouldRunClassic(true, false, true, classic, off));
            Assert.False(PlayTogetherSessionPolicy.ShouldRunClassic(true, false, false, off, classic));
            Assert.False(PlayTogetherSessionPolicy.ShouldRunClassic(true, false, false, together, classic));
            Assert.True(PlayTogetherSessionPolicy.ShouldRunClassic(false, true, true, classic, together));
            Assert.Equal(off, PlayTogetherSessionPolicy.LegacyMode(true, off));
            Assert.Equal(classic, PlayTogetherSessionPolicy.LegacyMode(false, off));
        }

        [Fact]
        public void PartnerToPartnerHostChangeStillResetsTheFeature()
        {
            Assert.True(PlayTogetherSessionPolicy.RoleIdentityChanged(false, -21, false, 22));
            Assert.True(PlayTogetherSessionPolicy.RoleIdentityChanged(true, 21, false, 22));
            Assert.False(PlayTogetherSessionPolicy.RoleIdentityChanged(false, 22, false, 22));
        }

        [Fact]
        public void EpochTakeoverResetsRevisionsAndRejectsOldFrames()
        {
            var oldHost = new PlayTogetherScope(10, 6, 8);
            var newHost = new PlayTogetherScope(11, 1, 0);
            Assert.True(PlayTogetherSessionPolicy.IsNewSession(oldHost, newHost));
            Assert.False(PlayTogetherSessionPolicy.IsNewSession(newHost, oldHost));
            Assert.False(oldHost.MatchesSession(newHost));
            Assert.True(PlayTogetherSessionPolicy.IsNewSession(newHost, new PlayTogetherScope(11, 2, 0)));
            Assert.False(newHost.Equals(new PlayTogetherScope(11, 1, 1)));
        }

        [Theory]
        [InlineData(RacePhase.Staging, RacePhase.Running, true)]
        [InlineData(RacePhase.Running, RacePhase.Staging, false)]
        [InlineData(RacePhase.Running, RacePhase.Closed, false)]
        [InlineData(RacePhase.Running, RacePhase.Finishing, true)]
        [InlineData(RacePhase.Finishing, RacePhase.Closed, true)]
        [InlineData(RacePhase.Staging, RacePhase.Aborted, true)]
        [InlineData(RacePhase.Aborted, RacePhase.Running, false)]
        [InlineData(RacePhase.Closed, RacePhase.Staging, false)]
        [InlineData(RacePhase.Running, RacePhase.Running, true)]
        public void RaceTransitionsAreForwardOnly(RacePhase from, RacePhase to, bool accepts)
        {
            Assert.Equal(accepts, PlayTogetherSessionPolicy.CanTransition(from, to));
        }

        [Fact]
        public void ObjectivesCanOpenWithoutStagingAndUncapturedProductionRouteIsDisabled()
        {
            Assert.True(PlayTogetherSessionPolicy.CanStart(RacePhase.Running, ParticipationKind.Objective));
            Assert.False(PlayTogetherSessionPolicy.CanStart(RacePhase.Running, ParticipationKind.RankedRace));
            Assert.False(PlayTogetherSessionPolicy.CanStart(RacePhase.Staging, ParticipationKind.Objective));
            Assert.Null(PlayTogetherRaceRoutes.FindVerified(PlayTogetherProfileCatalog.Find(1, 1).RouteId, 3258));
            Assert.Null(PlayTogetherProfileCatalog.Find(3, 1).Cover);
        }
    }
}
