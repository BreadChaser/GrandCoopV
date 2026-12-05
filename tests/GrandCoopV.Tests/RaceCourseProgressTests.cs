using System.Collections.Generic;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class RaceCourseProgressTests
    {
        private static RaceGate G(int id, float y, bool finish = false) =>
            new RaceGate(id, new Vec3F(0, y, 0), 0, 0, 4, 2, RaceMedium.Road, finish ? RaceGateFlags.Finish : 0);

        private static RaceSample S(float y, int ms, float x = 0, float z = 0, int ride = 9, RaceMedium medium = RaceMedium.Road) =>
            new RaceSample(new Vec3F(x, y, z), ms, medium, ride);

        [Fact]
        public void FastSweptSegmentCrossesOnlyThreeGatesInSequence()
        {
            var route = new[] { G(1, 2), G(2, 4), G(3, 6), G(4, 30, true) };
            RaceGate? Gate(int n) => n <= 0 || n > route.Length ? null : route[n - 1];
            var score = new RaceCourseProgress(9);
            Assert.Equal(0, score.Observe(S(0, 100), Gate, true));
            Assert.Equal(3, score.Observe(S(10, 230), Gate, true));
            Assert.Equal(4, score.NextOrdinal);
            Assert.Equal(1, score.Observe(S(32, 480), Gate, true));
            Assert.InRange(score.FinishMs, 455, 460);
        }

        [Fact]
        public void IndependentClocksAllowPartnerToLeadBeyondHostsLiveGate()
        {
            var gates = new[] { G(1, 3), G(2, 8, true) };
            RaceGate? Gate(int n) => n > 0 && n <= gates.Length ? gates[n - 1] : null;
            var host = new RaceCourseProgress();
            var ai = new RaceCourseProgress();
            var partner = new RaceCourseProgress(9);
            foreach (var progress in new[] { host, ai, partner }) progress.Observe(S(0, 100), Gate, true);
            host.Observe(S(2, 200), Gate, true);
            ai.Observe(S(4, 200), Gate, true);
            partner.Observe(S(9, 200), Gate, true);
            Assert.Equal(1, host.NextOrdinal);
            Assert.Equal(2, ai.NextOrdinal);
            Assert.Equal(3, partner.NextOrdinal);
        }

        [Theory]
        [InlineData(0, 0, 30, 9, RaceMedium.Road)]
        [InlineData(10, 0, 10, 9, RaceMedium.Road)]
        [InlineData(0, 6, 10, 9, RaceMedium.Road)]
        [InlineData(0, 0, 10, 17, RaceMedium.Road)]
        [InlineData(0, 0, 10, 9, RaceMedium.Cycle)]
        public void RejectsTeleportsWrongLaneLayerVehicleOrMedium(float x, float z, float y, int car, RaceMedium medium)
        {
            RaceGate? Gate(int n) => n == 1 ? G(1, 5, true) : null;
            var score = new RaceCourseProgress(9);
            score.Observe(S(0, 100), Gate, true);
            score.Observe(S(y, 200, x, z, car, medium), Gate, true);
            Assert.Equal(1, score.NextOrdinal);
            Assert.Equal(0, score.FinishMs);
        }

        [Fact]
        public void StreamGapAndSuspensionRequireCleanForwardReentry()
        {
            RaceGate? Gate(int n) => n == 1 ? G(1, 5, true) : null;
            var score = new RaceCourseProgress(9);
            score.Observe(S(2, 100), Gate, true);
            score.Observe(S(7, 700), Gate, true);
            score.Suspend();
            score.Observe(S(8, 800), Gate, true);
            score.Observe(S(3, 900), Gate, true);
            Assert.Equal(0, score.FinishMs);
            score.Observe(S(7, 1000), Gate, true);
            Assert.Equal(950, score.FinishMs);
        }

        [Fact]
        public void FrontierAndUnverifiedFinishCannotPay()
        {
            var gates = new Dictionary<int, RaceGate> { [1] = G(1, 5) };
            RaceGate? Gate(int n) => gates.TryGetValue(n, out var g) ? g : null;
            var score = new RaceCourseProgress();
            score.Observe(S(0, 100), Gate, false);
            score.Observe(S(7, 200), Gate, false);
            Assert.Equal(2, score.NextOrdinal);
            Assert.Equal(0, score.Observe(S(9, 300), Gate, false));
            gates[2] = G(2, 10, true);
            Assert.Equal(1, score.Observe(S(13, 400), Gate, false));
            Assert.Equal(0, score.FinishMs);
        }

        [Fact]
        public void CourseDoesNotSkipEarlierGateEvenWhenLaterPlaneIsCrossed()
        {
            RaceGate? Gate(int n) => n == 1 ? G(1, 15) : n == 2 ? G(2, 5, true) : null;
            var score = new RaceCourseProgress();
            score.Observe(S(0, 100), Gate, true);
            Assert.Equal(1, score.Observe(S(17, 400), Gate, true));
            Assert.Equal(2, score.NextOrdinal);
        }
    }
}
