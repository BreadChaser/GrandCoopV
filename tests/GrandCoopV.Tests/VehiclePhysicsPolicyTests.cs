using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class VehiclePhysicsPolicyTests
    {
        [Fact]
        public void RemoteVehicleDamage_RejectedForLocalOwnedOrLocallyDrivenVehicle()
        {
            Assert.False(VehiclePhysicsPolicy.ShouldAcceptRemoteVehicleDamage(isLocalSyncedVehicle: true, localPlayerIsDriver: false));
            Assert.False(VehiclePhysicsPolicy.ShouldAcceptRemoteVehicleDamage(isLocalSyncedVehicle: false, localPlayerIsDriver: true));
            Assert.False(VehiclePhysicsPolicy.ShouldAcceptRemoteVehicleDamage(isLocalSyncedVehicle: true, localPlayerIsDriver: true));
            Assert.True(VehiclePhysicsPolicy.ShouldAcceptRemoteVehicleDamage(isLocalSyncedVehicle: false, localPlayerIsDriver: false));
        }

        [Fact]
        public void GroundVehicle_UpwardCollisionLaunchSpike_IsClampedAndSanitized()
        {
            var input = new RemoteVehiclePhysicsInput(
                isAircraft: false,
                localPlayerInside: false,
                positionDistance: 1.0f,
                currentMinusSyncZ: 0.9f,
                currentVelocity: new Vec3F(6f, 0f, 18f),
                syncVelocity: new Vec3F(6f, 0f, 18f));

            var decision = VehiclePhysicsPolicy.Evaluate(input);

            Assert.True(decision.ClampVelocity);
            Assert.True(decision.SanitizeSyncVelocity);
            Assert.True(decision.ClampedVelocity.Z <= VehiclePhysicsPolicy.GroundClampedUpwardVel);
            Assert.True(decision.SanitizedSyncVelocity.Z <= VehiclePhysicsPolicy.GroundClampedUpwardVel);
        }

        [Fact]
        public void GroundVehicle_LaunchedHighAboveSyncZ_SnapsBackToSyncPosition()
        {
            var input = new RemoteVehiclePhysicsInput(
                isAircraft: false,
                localPlayerInside: false,
                positionDistance: 4.2f,
                currentMinusSyncZ: 4.1f,
                currentVelocity: new Vec3F(4f, 0f, 9f),
                syncVelocity: new Vec3F(4f, 0f, 0f));

            var decision = VehiclePhysicsPolicy.Evaluate(input);

            Assert.True(decision.ClampVelocity);
            Assert.True(decision.SnapPositionToSync);
            Assert.Equal(0f, decision.ClampedVelocity.Z);
        }

        [Fact]
        public void Aircraft_ClimbingFast_IsNotClampedByGroundLaunchRule()
        {
            var input = new RemoteVehiclePhysicsInput(
                isAircraft: true,
                localPlayerInside: false,
                positionDistance: 2.0f,
                currentMinusSyncZ: 1.8f,
                currentVelocity: new Vec3F(40f, 0f, 22f),
                syncVelocity: new Vec3F(40f, 0f, 22f));

            var decision = VehiclePhysicsPolicy.Evaluate(input);

            Assert.False(decision.ClampVelocity);
            Assert.False(decision.SnapPositionToSync);
            Assert.False(decision.SanitizeSyncVelocity);
        }

        [Fact]
        public void ParkedRemoteVehicle_DriftingFromLocalBump_ZeroesVelocityAndSnaps()
        {
            var input = new RemoteVehiclePhysicsInput(
                isAircraft: false,
                localPlayerInside: false,
                positionDistance: 3.1f,
                currentMinusSyncZ: 0.1f,
                currentVelocity: new Vec3F(8f, 0f, 0f),
                syncVelocity: Vec3F.Zero);

            var decision = VehiclePhysicsPolicy.Evaluate(input);

            Assert.True(decision.ClampVelocity);
            Assert.True(decision.SnapPositionToSync);
            Assert.Equal(0f, decision.ClampedVelocity.Length());
        }

        [Fact]
        public void NormalDriving_NoSpuriousClamp()
        {
            var input = new RemoteVehiclePhysicsInput(
                isAircraft: false,
                localPlayerInside: false,
                positionDistance: 0.4f,
                currentMinusSyncZ: 0.05f,
                currentVelocity: new Vec3F(18f, 2f, 0.2f),
                syncVelocity: new Vec3F(17.5f, 2f, 0.1f));

            var decision = VehiclePhysicsPolicy.Evaluate(input);

            Assert.False(decision.ClampVelocity);
            Assert.False(decision.SnapPositionToSync);
            Assert.False(decision.SanitizeSyncVelocity);
        }

        [Fact]
        public void PassengerOccupiedGroundVehicle_LaunchedIntoAir_IsClampedAndSnapped()
        {
            var input = new RemoteVehiclePhysicsInput(
                isAircraft: false,
                localPlayerInside: true,
                positionDistance: 3.0f,
                currentMinusSyncZ: 2.8f,
                currentVelocity: new Vec3F(15f, 0f, 12f),
                syncVelocity: new Vec3F(15f, 0f, 0.2f));

            var decision = VehiclePhysicsPolicy.Evaluate(input);

            Assert.True(decision.ClampVelocity);
            Assert.True(decision.SnapPositionToSync);
            Assert.Equal(0f, decision.ClampedVelocity.Z);
        }

        [Fact]
        public void QuadraticCalibrationSurge_ReplacedWithBoundedLinearCatchUp()
        {
            // RAGECOOP DisplayVehicle adds dist*(predicted - cur): at dist=5m, +25 m/s surge!
            var input = new RemoteVehiclePhysicsInput(
                isAircraft: false,
                localPlayerInside: true,
                positionDistance: 5.0f,
                currentMinusSyncZ: 0.2f,
                currentVelocity: new Vec3F(41f, 0f, 3.5f),
                syncVelocity: new Vec3F(16f, 0f, 0.2f),
                syncMinusCurrentPos: new Vec3F(5f, 0f, -0.2f));

            var decision = VehiclePhysicsPolicy.Evaluate(input);

            Assert.True(decision.ClampVelocity);
            Assert.False(decision.SnapPositionToSync);
            Assert.True(decision.ClampedVelocity.X > 16f && decision.ClampedVelocity.X <= 22f);
            Assert.True(decision.ClampedVelocity.Z <= 0.5f);
        }

        [Fact]
        public void LargeDesyncGap_SnapsCleanlyToSyncPosition()
        {
            var input = new RemoteVehiclePhysicsInput(
                isAircraft: false,
                localPlayerInside: false,
                positionDistance: 16.0f,
                currentMinusSyncZ: 0.3f,
                currentVelocity: new Vec3F(20f, 0f, 0f),
                syncVelocity: new Vec3F(22f, 0f, 0.1f));

            var decision = VehiclePhysicsPolicy.Evaluate(input);

            Assert.True(decision.ClampVelocity);
            Assert.True(decision.SnapPositionToSync);
        }

        [Fact]
        public void StuntJumpSlowMo_SuppressedWhileConnectedInCoopOnly()
        {
            Assert.True(VehiclePhysicsPolicy.ShouldSuppressStuntJumpSlowMo(roleKnown: true, sessionRunning: true));
            Assert.False(VehiclePhysicsPolicy.ShouldSuppressStuntJumpSlowMo(roleKnown: false, sessionRunning: true));
            Assert.False(VehiclePhysicsPolicy.ShouldSuppressStuntJumpSlowMo(roleKnown: true, sessionRunning: false));
        }
    }
}
