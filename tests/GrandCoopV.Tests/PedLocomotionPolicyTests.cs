using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class PedLocomotionPolicyTests
    {
        [Fact]
        public void RunAndSprint_ReturnExactMoveBlendRatios_NotWalkOne()
        {
            Assert.Equal(1.0f, PedLocomotionPolicy.ComputeMoveBlendRatio(1, 1.6f, isAiming: false));
            Assert.Equal(2.0f, PedLocomotionPolicy.ComputeMoveBlendRatio(2, 3.8f, isAiming: false));
            Assert.Equal(3.0f, PedLocomotionPolicy.ComputeMoveBlendRatio(3, 6.4f, isAiming: false));
            Assert.Equal(1.0f, PedLocomotionPolicy.ComputeMoveBlendRatio(2, 1.6f, isAiming: true));
        }

        [Fact]
        public void WalkWithLagJitter_ClampsQuadraticIceSkateVelocity()
        {
            // RAGECOOP quadratic shove: 1.6 + 5 * 1.1^2 = 7.65 m/s while speed=1 (Walk)
            var input = new RemotePedLocomotionInput(
                syncSpeed: 1,
                isAiming: false,
                isReloading: false,
                isInCover: false,
                currentPos: new Vec3F(0f, 0f, 32f),
                syncPos: new Vec3F(1.1f, 0f, 32f),
                currentVel: new Vec3F(7.65f, 0f, 0f),
                syncVel: new Vec3F(1.6f, 0f, 0f));

            var decision = PedLocomotionPolicy.Evaluate(input);

            Assert.True(decision.OverrideVelocity);
            Assert.Equal(1.0f, decision.DesiredMoveBlendRatio);
            Assert.True(decision.TargetVelocity.X <= 2.85f);
        }

        [Fact]
        public void RunGait_ReinforcesRunTaskAndBlendRatio()
        {
            var input = new RemotePedLocomotionInput(
                syncSpeed: 2,
                isAiming: false,
                isReloading: false,
                isInCover: false,
                currentPos: new Vec3F(0f, 0f, 32f),
                syncPos: new Vec3F(0.3f, 0f, 32f),
                currentVel: new Vec3F(3.8f, 0f, 0f),
                syncVel: new Vec3F(3.8f, 0f, 0f));

            var decision = PedLocomotionPolicy.Evaluate(input);

            Assert.Equal(2.0f, decision.DesiredMoveBlendRatio);
            Assert.True(decision.ShouldReinforceRunOrSprintTask);
        }

        [Fact]
        public void CoverIdle_SnapsBackDriftedPedAndZeroesVelocity()
        {
            var input = new RemotePedLocomotionInput(
                syncSpeed: 0,
                isAiming: false,
                isReloading: false,
                isInCover: true,
                currentPos: new Vec3F(4.2f, 1.5f, 32f),
                syncPos: new Vec3F(0f, 0f, 32f),
                currentVel: new Vec3F(2.5f, 0f, 0f),
                syncVel: Vec3F.Zero);

            var decision = PedLocomotionPolicy.Evaluate(input);

            Assert.True(decision.SnapPositionToSync);
            Assert.True(decision.OverrideVelocity);
            Assert.Equal(0f, decision.TargetVelocity.Length());
            Assert.False(decision.ShouldReinforceRunOrSprintTask);
        }

        [Fact]
        public void AimStrafe_CapsExcessiveSprintAimVelocity()
        {
            var input = new RemotePedLocomotionInput(
                syncSpeed: 1,
                isAiming: true,
                isReloading: false,
                isInCover: false,
                currentPos: new Vec3F(0f, 0f, 32f),
                syncPos: new Vec3F(1.2f, 0f, 32f),
                currentVel: new Vec3F(6.5f, 0f, 0f),
                syncVel: new Vec3F(1.6f, 0f, 0f));

            var decision = PedLocomotionPolicy.Evaluate(input);

            Assert.True(decision.OverrideVelocity);
            Assert.Equal(1.0f, decision.DesiredMoveBlendRatio);
            Assert.True(decision.TargetVelocity.X <= 3.05f);
            Assert.False(decision.ShouldReinforceRunOrSprintTask);
        }
    }
}
