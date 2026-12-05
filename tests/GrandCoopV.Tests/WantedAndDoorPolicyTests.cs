using System.Linq;
using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class WantedAndDoorPolicyTests
    {
        [Theory]
        [InlineData("restrictedareas")]
        [InlineData("re_lossantosintl")]
        [InlineData("re_armybase")]
        [InlineData("re_prison")]
        [InlineData("mission_triggerer_a")]
        [InlineData("family_scene_m")]
        [InlineData("family_scene_f0")]
        [InlineData("family_scene_f1")]
        [InlineData("family_scene_t0")]
        [InlineData("family_scene_t1")]
        public void PartnerSuppressedSpScripts_IncludesRestrictedAreaMissionAndFamilyTriggers(string scriptName)
        {
            Assert.Contains(scriptName, WantedSyncPolicy.PartnerSuppressedSpScripts);
        }

        [Fact]
        public void HostRestorableSpScripts_DoesNotStartAllMissionTriggerersSimultaneously()
        {
            string[] names = WantedSyncPolicy.HostRestorableSpScripts.Select(s => s.Name).ToArray();
            Assert.DoesNotContain("mission_triggerer_a", names);
            Assert.DoesNotContain("mission_triggerer_b", names);
            Assert.DoesNotContain("mission_triggerer_c", names);
            Assert.DoesNotContain("mission_triggerer_d", names);
            Assert.DoesNotContain("vehicle_gen_controller", names);
            Assert.DoesNotContain("vehicle_gen_controller", WantedSyncPolicy.PartnerSuppressedSpScripts);
            Assert.Contains("randomchar_controller", names);
            Assert.Contains("respawn_controller", names);
            foreach (RestorableSpScript s in WantedSyncPolicy.HostRestorableSpScripts)
            {
                Assert.NotEqual(0, s.Hash);
                Assert.True(s.StackSize >= WantedSyncPolicy.FallbackSpScriptStackSize);
            }

            Assert.False(WantedSyncPolicy.ShouldResetMissionTriggerers(0));
            Assert.False(WantedSyncPolicy.ShouldResetMissionTriggerers(1));
            Assert.True(WantedSyncPolicy.ShouldResetMissionTriggerers(2));
            Assert.True(WantedSyncPolicy.ShouldResetMissionTriggerers(4));
        }

        [Fact]
        public void MissionTriggererGracefulCleanup_ProtectsMissionTriggerersWithGraceWindow()
        {
            Assert.Equal(2, WantedSyncPolicy.SpToMpForceCleanupFlag);
            Assert.True(WantedSyncPolicy.RequiresGracefulForceCleanup("mission_triggerer_a"));
            Assert.True(WantedSyncPolicy.RequiresGracefulForceCleanup("mission_triggerer_c"));
            Assert.False(WantedSyncPolicy.RequiresGracefulForceCleanup("family_scene_t0"));
            Assert.False(WantedSyncPolicy.RequiresGracefulForceCleanup("restrictedareas"));

            Assert.False(WantedSyncPolicy.ShouldSuppressMissionTriggerersNow(0.0));
            Assert.False(WantedSyncPolicy.ShouldSuppressMissionTriggerersNow(4.0));
            Assert.True(WantedSyncPolicy.ShouldSuppressMissionTriggerersNow(8.0));
            Assert.True(WantedSyncPolicy.ShouldSuppressMissionTriggerersNow(30.0));
        }

        [Fact]
        public void PartnerWantedReport_BlocksDuringCutsceneAndAllowsNormalCrimeEscalation()
        {
            Assert.False(WantedSyncPolicy.ShouldPartnerReportWantedToHost(
                partnerWanted: 3, hostWanted: 0, lastAppliedHostWanted: 0, clampedMaxWanted: 5,
                inCutsceneOrRegroup: true, clearSuppressActive: false, secondsSinceLastSend: 10.0,
                out int reportCs));
            Assert.Equal(0, reportCs);

            Assert.True(WantedSyncPolicy.ShouldPartnerReportWantedToHost(
                partnerWanted: 2, hostWanted: 0, lastAppliedHostWanted: 0, clampedMaxWanted: 5,
                inCutsceneOrRegroup: false, clearSuppressActive: false, secondsSinceLastSend: 5.0,
                out int reportNorm));
            Assert.Equal(2, reportNorm);

            Assert.False(WantedSyncPolicy.ShouldPartnerReportWantedToHost(
                partnerWanted: 2, hostWanted: 0, lastAppliedHostWanted: 0, clampedMaxWanted: 5,
                inCutsceneOrRegroup: false, clearSuppressActive: false, secondsSinceLastSend: 0.5,
                out _));
        }

        [Fact]
        public void HostAcceptBuddyWanted_BlocksDuringCutsceneAndRespectsMaxWanted()
        {
            Assert.False(WantedSyncPolicy.ShouldHostAcceptBuddyWanted(
                buddyWanted: 3, hostCurrentWanted: 0, hostMaxWanted: 5,
                hostInCutscene: true, clearSuppressActive: false, out int csTarget));
            Assert.Equal(0, csTarget);

            Assert.False(WantedSyncPolicy.ShouldHostAcceptBuddyWanted(
                buddyWanted: 3, hostCurrentWanted: 0, hostMaxWanted: 0,
                hostInCutscene: false, clearSuppressActive: false, out _));

            Assert.True(WantedSyncPolicy.ShouldHostAcceptBuddyWanted(
                buddyWanted: 4, hostCurrentWanted: 1, hostMaxWanted: 3,
                hostInCutscene: false, clearSuppressActive: false, out int clampedTarget));
            Assert.Equal(3, clampedTarget);
        }

        [Fact]
        public void VehicleDoorPolicy_ShutsStuckOpenMovingCarDoorAndRemoteSeatedDoor()
        {
            // Moving ground car with intact open cabin door for >= 1s -> shut
            Assert.True(VehicleDoorPolicy.ShouldShutStuckCabinDoor(
                isGroundCar: true, isRemote: false, isDoorDamaged: false,
                doorAngleRatio: 0.85f, vehicleSpeedMps: 12.0f, hasDriverSeated: true,
                anyPedEnteringOrExiting: false, openMovingSeconds: 1.2, openIdleSeatedSeconds: 0.0,
                secondsSinceLastShut: 5.0));

            // Remote stationary car with seated driver and door left open >= 2s -> shut
            Assert.True(VehicleDoorPolicy.ShouldShutStuckCabinDoor(
                isGroundCar: true, isRemote: true, isDoorDamaged: false,
                doorAngleRatio: 0.70f, vehicleSpeedMps: 0.0f, hasDriverSeated: true,
                anyPedEnteringOrExiting: false, openMovingSeconds: 0.0, openIdleSeatedSeconds: 2.1,
                secondsSinceLastShut: 5.0));
        }

        [Fact]
        public void VehicleDoorPolicy_RespectsDamagedAircraftEnteringAndLocalParkedDoors()
        {
            // Broken/damaged door -> never touch
            Assert.False(VehicleDoorPolicy.ShouldShutStuckCabinDoor(
                isGroundCar: true, isRemote: false, isDoorDamaged: true,
                doorAngleRatio: 1.0f, vehicleSpeedMps: 25.0f, hasDriverSeated: true,
                anyPedEnteringOrExiting: false, openMovingSeconds: 5.0, openIdleSeatedSeconds: 5.0,
                secondsSinceLastShut: 5.0));

            // Helicopter / non-ground vehicle -> never touch
            Assert.False(VehicleDoorPolicy.ShouldShutStuckCabinDoor(
                isGroundCar: false, isRemote: true, isDoorDamaged: false,
                doorAngleRatio: 1.0f, vehicleSpeedMps: 25.0f, hasDriverSeated: true,
                anyPedEnteringOrExiting: false, openMovingSeconds: 5.0, openIdleSeatedSeconds: 5.0,
                secondsSinceLastShut: 5.0));

            // Ped actively entering/exiting -> never shut
            Assert.False(VehicleDoorPolicy.ShouldShutStuckCabinDoor(
                isGroundCar: true, isRemote: true, isDoorDamaged: false,
                doorAngleRatio: 0.9f, vehicleSpeedMps: 10.0f, hasDriverSeated: true,
                anyPedEnteringOrExiting: true, openMovingSeconds: 5.0, openIdleSeatedSeconds: 5.0,
                secondsSinceLastShut: 5.0));

            // Local parked car -> leave door alone until moving
            Assert.False(VehicleDoorPolicy.ShouldShutStuckCabinDoor(
                isGroundCar: true, isRemote: false, isDoorDamaged: false,
                doorAngleRatio: 0.9f, vehicleSpeedMps: 0.0f, hasDriverSeated: true,
                anyPedEnteringOrExiting: false, openMovingSeconds: 0.0, openIdleSeatedSeconds: 5.0,
                secondsSinceLastShut: 5.0));

            // Cooldown active -> wait
            Assert.False(VehicleDoorPolicy.ShouldShutStuckCabinDoor(
                isGroundCar: true, isRemote: false, isDoorDamaged: false,
                doorAngleRatio: 0.9f, vehicleSpeedMps: 20.0f, hasDriverSeated: true,
                anyPedEnteringOrExiting: false, openMovingSeconds: 2.0, openIdleSeatedSeconds: 2.0,
                secondsSinceLastShut: 0.5));
        }
    }
}
