using System.Linq;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class RaceStandingsTests
    {
        private static RaceStanding Driver(int slot, int next, float distance, int time = 0) =>
            new RaceStanding(slot, slot + 1, next, 0, time, distance,
                time > 0 ? RaceEntrantStatus.Finished : RaceEntrantStatus.Racing);

        [Fact]
        public void CompletedGatesBeatDistanceAndPositionsCanSwap()
        {
            var a = Driver(0, 3, 8);
            var b = Driver(1, 3, 10);
            var c = Driver(16, 2, 45);
            Assert.Equal(new[] { 1, 0, 16 }, RaceStandings.Rank(new[] { a, b, c }, true).Select(r => r.Slot));
            Assert.Equal(new[] { 0, 1, 16 }, RaceStandings.Rank(new[] { Driver(0, 4, 0), b, c }, true).Select(r => r.Slot));
            Assert.All(RaceStandings.Rank(new[] { a, b, c }, false), row => Assert.Equal(0, row.Rank));
        }

        [Fact]
        public void TiesGroupAgainstFirstAndNeverChainAcrossTolerance()
        {
            var finishers = new[] { Driver(16, 3, 0, 1080), Driver(1, 3, 0, 1040), Driver(0, 3, 0, 1000) };
            Assert.Equal(new[] { 1, 1, 3 }, RaceStandings.Rank(finishers, true).Select(r => r.Rank));
            var running = new[] { Driver(16, 2, 9.3f), Driver(1, 2, 9.6f), Driver(0, 2, 10) };
            Assert.Equal(new[] { 1, 1, 3 }, RaceStandings.Rank(running, true).Select(r => r.Rank));
        }

        [Fact]
        public void UnknownFinishStaleAndDnfNeverOutrankRacingEntrants()
        {
            var stale = new RaceStanding(1, 1, 5, 0, 0, 0, RaceEntrantStatus.Stale);
            var dnf = new RaceStanding(2, 2, 5, 0, 0, 0, RaceEntrantStatus.Dnf);
            var standings = RaceStandings.Rank(new[] { stale, Driver(0, 1, 14), dnf }, true);
            Assert.Equal(new[] { 1, 0, 0 }, standings.Select(r => r.Rank));
            Assert.False(RaceStandings.ShouldSettle(15000, 0, true, false));
            Assert.False(RaceStandings.ShouldSettle(12999, 1000, false, true));
            Assert.True(RaceStandings.ShouldSettle(13000, 1000, false, true));
            Assert.True(RaceStandings.ShouldSettle(2000, 1000, false, false));
        }

        [Fact]
        public void FieldAndVerifiedFinishAreRequiredForPodium()
        {
            Assert.False(RaceStandings.IsAwardable(false, true, 3));
            Assert.False(RaceStandings.IsAwardable(true, false, 3));
            Assert.False(RaceStandings.IsAwardable(true, true, 2));
            Assert.True(RaceStandings.IsAwardable(true, true, 3));
            Assert.Equal(new[] { 0, 300, 200, 100, 0 }, Enumerable.Range(0, 5).Select(RaceStandings.PodiumAward));
        }
    }
}
