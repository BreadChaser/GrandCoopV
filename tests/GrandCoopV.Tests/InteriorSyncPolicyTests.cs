using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class InteriorSyncPolicyTests
    {
        [Fact]
        public void ShouldPinInterior_PinsDisabledCappedOrUnreadyInteriorsOnly()
        {
            // Normal open & ready interior (e.g. tunnel or loaded shop): no pin needed.
            Assert.False(InteriorSyncPolicy.ShouldPinInterior(isDisabled: false, isCapped: false, isReady: true));

            // Open shop whose MLO failed to stream (e.g. Pillbox Ammu-Nation grey void): must pin.
            Assert.True(InteriorSyncPolicy.ShouldPinInterior(isDisabled: false, isCapped: false, isReady: false));
            Assert.False(InteriorSyncPolicy.ShouldRefreshInterior(isDisabled: false, isCapped: false));

            // Story mission interior disabled or capped: must pin AND refresh once.
            Assert.True(InteriorSyncPolicy.ShouldPinInterior(isDisabled: true, isCapped: false, isReady: true));
            Assert.True(InteriorSyncPolicy.ShouldRefreshInterior(isDisabled: true, isCapped: false));
            Assert.True(InteriorSyncPolicy.ShouldPinInterior(isDisabled: false, isCapped: true, isReady: true));
            Assert.True(InteriorSyncPolicy.ShouldRefreshInterior(isDisabled: false, isCapped: true));
        }

        [Fact]
        public void ShouldUnpinInterior_OnlyUnpinsWhenBothPlayersLeftAndMovedFarAway()
        {
            Assert.False(InteriorSyncPolicy.ShouldUnpinInterior(0, 0, 0, 500f, 500f));
            Assert.False(InteriorSyncPolicy.ShouldUnpinInterior(48130, 48130, 0, 500f, 500f));
            Assert.False(InteriorSyncPolicy.ShouldUnpinInterior(48130, 0, 48130, 500f, 500f));
            Assert.False(InteriorSyncPolicy.ShouldUnpinInterior(48130, 0, 0, 80f, 400f));
            Assert.False(InteriorSyncPolicy.ShouldUnpinInterior(48130, 0, 0, 400f, 80f));
            Assert.True(InteriorSyncPolicy.ShouldUnpinInterior(48130, 0, 0, 150f, 150f));
        }

        [Fact]
        public void ShouldRescuePartnerFromInteriorVoid_CatchesElevatorWallVoidDropEarly()
        {
            // Partner dropped outside an interior wall (partnerInt=0) 1.8m below Host in Union Depository vault
            Assert.True(InteriorSyncPolicy.ShouldRescuePartnerFromInteriorVoid(
                hostInteriorId: 119042, partnerInteriorId: 0, inVehicle: false, isDead: false,
                partnerZ: 14.3f, hostZ: 16.1f, horizontalDist: 2.5f, velZ: -3.1f, isFalling: false));

            // Partner still inside the same interior room 2m lower (e.g. stairs): do NOT falsely rescue
            Assert.False(InteriorSyncPolicy.ShouldRescuePartnerFromInteriorVoid(
                hostInteriorId: 119042, partnerInteriorId: 119042, inVehicle: false, isDead: false,
                partnerZ: 14.1f, hostZ: 16.1f, horizontalDist: 3.0f, velZ: -2.0f, isFalling: true));

            // Deep floor fall (>6m) still rescues even if interior id matched
            Assert.True(InteriorSyncPolicy.ShouldRescuePartnerFromInteriorVoid(
                hostInteriorId: 119042, partnerInteriorId: 119042, inVehicle: false, isDead: false,
                partnerZ: 9.5f, hostZ: 16.1f, horizontalDist: 3.0f, velZ: -8.0f, isFalling: true));

            // Never rescue when outside interior, dead, or in a vehicle
            Assert.False(InteriorSyncPolicy.ShouldRescuePartnerFromInteriorVoid(
                hostInteriorId: 0, partnerInteriorId: 0, inVehicle: false, isDead: false,
                partnerZ: 10.0f, hostZ: 16.1f, horizontalDist: 2.0f, velZ: -5.0f, isFalling: true));
            Assert.False(InteriorSyncPolicy.ShouldRescuePartnerFromInteriorVoid(
                hostInteriorId: 119042, partnerInteriorId: 0, inVehicle: true, isDead: false,
                partnerZ: 10.0f, hostZ: 16.1f, horizontalDist: 2.0f, velZ: -5.0f, isFalling: true));
        }

        [Fact]
        public void ShouldStopTeleportLoadScene_ReleasesOnceLoadedOrTimedOut()
        {
            Assert.False(InteriorSyncPolicy.ShouldStopTeleportLoadScene(false, true, 10.0));
            Assert.False(InteriorSyncPolicy.ShouldStopTeleportLoadScene(true, false, 1.5));
            Assert.True(InteriorSyncPolicy.ShouldStopTeleportLoadScene(true, true, 0.2));
            Assert.True(InteriorSyncPolicy.ShouldStopTeleportLoadScene(true, false, 3.0));
        }
    }
}
