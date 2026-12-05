using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public class PlayTogetherEnemyScalerTests
    {
        [Theory]
        [InlineData(0, 2, 0)]
        [InlineData(0, 8, 0)]
        [InlineData(-1, 4, 0)]
        [InlineData(1, 2, 0)]
        [InlineData(2, 2, 1)]
        [InlineData(3, 2, 2)]
        [InlineData(4, 4, 2)]
        [InlineData(5, 3, 3)]
        [InlineData(15, 8, 8)]
        [InlineData(int.MaxValue, 2, 8)]
        [InlineData(14, 1, 0)]
        public void ScalesOnlyActualHostilesInCoop(int real, int players, int expected) =>
            Assert.Equal(expected, PlayTogetherEnemyScalerPolicy.ComputeDesiredCloneCount(real, players));

        [Theory]
        [InlineData(true, false, false, false, 5, false, true)]
        [InlineData(true, false, false, false, 4, true, true)]
        [InlineData(true, false, false, false, 4, false, false)]
        [InlineData(true, false, false, false, 3, true, false)]
        [InlineData(true, false, false, false, 255, true, false)]
        [InlineData(false, false, false, false, 5, true, false)]
        [InlineData(true, true, false, false, 5, true, false)]
        [InlineData(true, false, true, false, 5, true, false)]
        [InlineData(true, false, false, true, 5, true, false)]
        public void ExcludesNeutralAmbientAlliedPlayerAndClonedPeds(bool mission, bool ally, bool player,
            bool clone, int relation, bool combat, bool expected) =>
            Assert.Equal(expected, PlayTogetherEnemyScalerPolicy.IsRealHostile(mission, ally, player, clone, relation, combat));

        [Fact]
        public void ReservesPoolRoomAndChargesCrewAgainstThePedBudget()
        {
            int pedCeiling = PlayTogetherEnemyScalerPolicy.MaxSafePedPoolUsed;
            int vehicleCeiling = PlayTogetherEnemyScalerPolicy.MaxSafeVehiclePoolUsed;
            Assert.Equal(0, PlayTogetherEnemyScalerPolicy.PedBudget(8, 0, pedCeiling));
            Assert.Equal(1, PlayTogetherEnemyScalerPolicy.PedBudget(8, 5, pedCeiling - 1));
            Assert.Equal(2, PlayTogetherEnemyScalerPolicy.PedBudget(8, 6, 0));
            Assert.Equal(0, PlayTogetherEnemyScalerPolicy.PedBudget(8, 8, 0));
            Assert.Equal(0, PlayTogetherEnemyScalerPolicy.VehicleBudget(0, 0, 0));
            Assert.Equal(0, PlayTogetherEnemyScalerPolicy.VehicleBudget(5, 2, 0));
            Assert.Equal(2, PlayTogetherEnemyScalerPolicy.VehicleBudget(5, 0, 0));
            Assert.Equal(1, PlayTogetherEnemyScalerPolicy.VehicleBudget(5, 0, vehicleCeiling - 1));
            Assert.Equal(0, PlayTogetherEnemyScalerPolicy.VehicleBudget(5, 0, vehicleCeiling));
        }
    }
}
