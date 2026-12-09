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

        [Fact]
        public void RemoteAttachedPedShield_ProtectsUnattachedBedRidersAndAlliesOnPartnerOnly()
        {
            // Truck-bed suspect / Chop riding unattached near Host's vehicle on Partner -> shielded
            Assert.True(PedLocomotionPolicy.ShouldShieldRemoteAttachedPedOnPartner(
                isHost: false, isPlayerPed: false, pedInVehicle: false, isProtectedAlly: false, distToHostVehicle: 2.3f));
            // Protected story ally (Chop, Michael, Franklin, Trevor, etc.) on Partner -> shielded even further out
            Assert.True(PedLocomotionPolicy.ShouldShieldRemoteAttachedPedOnPartner(
                isHost: false, isPlayerPed: false, pedInVehicle: false, isProtectedAlly: true, distToHostVehicle: 30f));

            // Faraway normal enemy on Partner -> NOT shielded so Partner can run them over
            Assert.False(PedLocomotionPolicy.ShouldShieldRemoteAttachedPedOnPartner(
                isHost: false, isPlayerPed: false, pedInVehicle: false, isProtectedAlly: false, distToHostVehicle: 18f));
            // Never shields on Host, never shields remote players, never shields already-seated peds
            Assert.False(PedLocomotionPolicy.ShouldShieldRemoteAttachedPedOnPartner(
                isHost: true, isPlayerPed: false, pedInVehicle: false, isProtectedAlly: true, distToHostVehicle: 1.5f));
            Assert.False(PedLocomotionPolicy.ShouldShieldRemoteAttachedPedOnPartner(
                isHost: false, isPlayerPed: true, pedInVehicle: false, isProtectedAlly: true, distToHostVehicle: 1.5f));
            Assert.False(PedLocomotionPolicy.ShouldShieldRemoteAttachedPedOnPartner(
                isHost: false, isPlayerPed: false, pedInVehicle: true, isProtectedAlly: true, distToHostVehicle: 0.5f));
        }

        [Fact]
        public void OrphanWeaponSweep_PausesDuringCutscenesAndProtectsScriptedProps()
        {
            Assert.False(PedLocomotionPolicy.ShouldSweepOrphanedWorldWeaponProps(isCutsceneActive: true, isCutscenePlaying: false, secondsSinceCutsceneEnded: 10.0));
            Assert.False(PedLocomotionPolicy.ShouldSweepOrphanedWorldWeaponProps(isCutsceneActive: false, isCutscenePlaying: true, secondsSinceCutsceneEnded: 10.0));
            Assert.False(PedLocomotionPolicy.ShouldSweepOrphanedWorldWeaponProps(isCutsceneActive: false, isCutscenePlaying: false, secondsSinceCutsceneEnded: 1.0));
            Assert.True(PedLocomotionPolicy.ShouldSweepOrphanedWorldWeaponProps(isCutsceneActive: false, isCutscenePlaying: false, secondsSinceCutsceneEnded: 2.5));

            Assert.True(PedLocomotionPolicy.IsProtectedWeaponPropScript("family_scene_t0"));
            Assert.True(PedLocomotionPolicy.IsProtectedWeaponPropScript("mission_triggerer_c"));
            Assert.True(PedLocomotionPolicy.IsProtectedWeaponPropScript("gunclub_shop"));
            Assert.False(PedLocomotionPolicy.IsProtectedWeaponPropScript(""));
        }

        [Fact]
        public void RemotePlayerVehicleEjection_EjectsKnockedOffBikePassengerAndNeverTouchesCars()
        {
            // Enclosed cars NEVER trigger forced ejection even with latency lag or stale fields
            Assert.False(PedLocomotionPolicy.ShouldForceEjectRemotePlayerFromVehicle(
                localInVehicle: true,
                isBikeOrBicycle: false,
                bikeSeatLockActive: false,
                explicitBikeDismounted: true,
                syncRagdoll: true,
                syncSpeed: 0,
                syncHasCurrentVehicle: false,
                distFromVehicleToSyncPos: 60.0f,
                vehicleSpeedMps: 35f));

            // Active bike rider with live bike-seat lock stays seated
            Assert.False(PedLocomotionPolicy.ShouldForceEjectRemotePlayerFromVehicle(
                localInVehicle: true,
                isBikeOrBicycle: true,
                bikeSeatLockActive: true,
                explicitBikeDismounted: false,
                syncRagdoll: false,
                syncSpeed: 4,
                syncHasCurrentVehicle: true,
                distFromVehicleToSyncPos: 3.0f,
                vehicleSpeedMps: 25f));

            // Explicit BIKE_SEAT_SYNC(onBike=false) immediately ejects passenger off bike
            Assert.True(PedLocomotionPolicy.ShouldForceEjectRemotePlayerFromVehicle(
                localInVehicle: true,
                isBikeOrBicycle: true,
                bikeSeatLockActive: false,
                explicitBikeDismounted: true,
                syncRagdoll: false,
                syncSpeed: 4,
                syncHasCurrentVehicle: true,
                distFromVehicleToSyncPos: 1.5f,
                vehicleSpeedMps: 20f));

            // Peer ragdolling off a bike immediately ejects even before bike dismount packet arrives
            Assert.True(PedLocomotionPolicy.ShouldForceEjectRemotePlayerFromVehicle(
                localInVehicle: true,
                isBikeOrBicycle: true,
                bikeSeatLockActive: false,
                explicitBikeDismounted: false,
                syncRagdoll: true,
                syncSpeed: 0,
                syncHasCurrentVehicle: false,
                distFromVehicleToSyncPos: 2.0f,
                vehicleSpeedMps: 18f));

            // Stale CurrentVehicle reflection with peer 232m behind moving bike -> hard separation ejects
            Assert.True(PedLocomotionPolicy.ShouldForceEjectRemotePlayerFromVehicle(
                localInVehicle: true,
                isBikeOrBicycle: true,
                bikeSeatLockActive: false,
                explicitBikeDismounted: false,
                syncRagdoll: false,
                syncSpeed: 4,
                syncHasCurrentVehicle: true,
                distFromVehicleToSyncPos: 232.9f,
                vehicleSpeedMps: 30f));

            // Fast bike passenger with modest latency lag stays seated
            Assert.False(PedLocomotionPolicy.ShouldForceEjectRemotePlayerFromVehicle(
                localInVehicle: true,
                isBikeOrBicycle: true,
                bikeSeatLockActive: false,
                explicitBikeDismounted: false,
                syncRagdoll: false,
                syncSpeed: 4,
                syncHasCurrentVehicle: true,
                distFromVehicleToSyncPos: 20.0f,
                vehicleSpeedMps: 35f));
        }
    }
}
