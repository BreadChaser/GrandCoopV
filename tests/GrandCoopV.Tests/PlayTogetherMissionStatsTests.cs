using System.Linq;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class PlayTogetherMissionStatsTests
    {
        [Fact]
        public void CreditsRealCloneAndVehicleKillsOnceAndCountsUnattributedKills()
        {
            var stats = new PlayTogetherMissionStats();
            stats.Begin(101);
            stats.Join(-202);
            stats.Join(303);
            Assert.True(stats.RecordKill(7, 101, PlayTogetherKillKind.RealEnemy));
            Assert.False(stats.RecordKill(7, -202, PlayTogetherKillKind.RealEnemy));
            Assert.True(stats.RecordKill(8, -202, PlayTogetherKillKind.ClonedEnemy));
            Assert.True(stats.RecordKill(7, -202, PlayTogetherKillKind.Vehicle));
            Assert.True(stats.RecordKill(9, 0, PlayTogetherKillKind.RealEnemy));
            stats.RecordDeath(-202);
            stats.RecordDeath(-202);
            stats.RecordDeath(999);

            var recap = stats.RecapRows();
            Assert.Equal(new[] { 3, 1, -202 }, recap[0]);
            Assert.Equal(new[] { 101, 1, 0, 0, 0, 0, 0 }, recap[1]);
            Assert.Equal(new[] { -202, 0, 1, 1, 2, 0, 0 }, recap[2]);
            Assert.Equal(new[] { 303, 0, 0, 0, 0, 0, 0 }, recap[3]);
        }

        [Fact]
        public void TiedPlayersShareMvpAndNewAttemptResetsContribution()
        {
            var stats = new PlayTogetherMissionStats();
            stats.Begin(1);
            stats.Join(2);
            stats.RecordKill(1, 1, PlayTogetherKillKind.RealEnemy);
            stats.RecordKill(2, 2, PlayTogetherKillKind.ClonedEnemy);
            stats.RecordDeath(1);
            Assert.Equal(0, stats.RecapRows()[0][2]);
            stats.Begin(1);
            stats.Join(2);
            Assert.Equal(new[] { 0, 0, 0 }, stats.RecapRows()[0]);
            Assert.Equal(new[] { 1, 0, 0, 0, 0, 0, 0 }, stats.RecapRows()[1]);
            Assert.True(stats.RecordKill(1, 2, PlayTogetherKillKind.RealEnemy));
        }

        [Fact]
        public void OfficialResultAddsPlacementAndWalletReceiptToRoundTrip()
        {
            var stats = new PlayTogetherMissionStats();
            stats.Begin(1);
            stats.Join(2);
            var scope = new PlayTogetherScope(2, 4, 3);
            object[] result = PlayTogetherMessage.Encode(PlayTogetherOp.Result, 1, scope, 2,
                new[] { 0 }, new[] { 0, 1, 2, 4300, 0 }, new[] { 1, 2, 1, 4100, 300 });
            Assert.True(PlayTogetherMessage.TryDecode(result, out var official));
            stats.ApplyOfficialResult(official);
            var args = PlayTogetherMessage.Encode(PlayTogetherOp.Recap, 1, scope, 1, stats.RecapRows());
            Assert.True(PlayTogetherMessage.TryDecode(args, out var recap));
            Assert.Equal(scope, recap.Scope);
            Assert.Equal(args, recap.Encode());
            Assert.Equal(new[] { 2, 0, 0, 0, 0, 1, 300 }, recap[2]);
            Assert.Equal(12, (int)recap.Op);
        }

        [Theory]
        [InlineData("1,0,1;1,0,0,0,0,0,0")]
        [InlineData("0,0,1;1,1,0,0,0,0,0")]
        [InlineData("2,0,1;1,1,0,0,0,0,0;1,1,0,0,0,0,0")]
        [InlineData("1,0,1;1,1,0,0,0,4,100")]
        [InlineData("1,0,1;1,1,0,0,-1,1,0")]
        [InlineData("10001,0,1;1,1,0,0,0,1,0")]
        public void RejectsMalformedRecapRows(string rows)
        {
            Assert.False(PlayTogetherMessage.TryDecode(new object[] { 1, 12, 1, 1, 1, 0, 1, rows }, out _));
        }

        [Fact]
        public void BoundsRosterAndCountersWithoutProducingInvalidWireTotals()
        {
            var stats = new PlayTogetherMissionStats();
            stats.Begin(1);
            for (int id = 2; id <= 20; id++) stats.Join(id);
            Assert.Equal(9, stats.RecapRows().Length);
            for (int i = 1; i <= PlayTogetherRecapCodec.MaxStat + 5; i++)
                stats.RecordKill(i, i % 2 + 1, PlayTogetherKillKind.ClonedEnemy);
            var rows = stats.RecapRows();
            Assert.Equal(PlayTogetherRecapCodec.MaxStat, rows[0][0]);
            Assert.Equal(rows[0][0], rows.Skip(1).Sum(row => row[2]));
            Assert.True(PlayTogetherMessage.TryDecode(PlayTogetherMessage.Encode(PlayTogetherOp.Recap, 1,
                new PlayTogetherScope(1, 1, 0), 1, rows), out _));
        }
    }
}
