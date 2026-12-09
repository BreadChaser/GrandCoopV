using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class SeatSwapPolicyTests
    {
        [Fact]
        public void DriverInFullTwoSeaterWithBuddy_SwapsAtomicallyIntoBuddySeat()
        {
            SeatSwapPlan plan = SeatSwapPolicy.PlanLocalInitiatedSwap(
                mySeat: SeatSwapPolicy.DriverSeat,
                driverSeatFree: false,
                driverIsRemotePlayer: false,
                remoteBuddyPassengerSeat: 0,
                firstFreePassengerSeat: SeatSwapPolicy.NoSeat);

            Assert.Equal(SeatSwapAction.AtomicSwapWithBuddy, plan.Action);
            Assert.Equal(0, plan.LocalTargetSeat);
            Assert.Equal(SeatSwapPolicy.DriverSeat, plan.RemoteTargetSeat);
        }

        [Fact]
        public void PassengerWithBuddyDrivingTwoSeater_SwapsAtomicallyIntoDriverSeat()
        {
            SeatSwapPlan plan = SeatSwapPolicy.PlanLocalInitiatedSwap(
                mySeat: 0,
                driverSeatFree: false,
                driverIsRemotePlayer: true,
                remoteBuddyPassengerSeat: SeatSwapPolicy.NoSeat,
                firstFreePassengerSeat: SeatSwapPolicy.NoSeat);

            Assert.Equal(SeatSwapAction.AtomicSwapWithBuddy, plan.Action);
            Assert.Equal(SeatSwapPolicy.DriverSeat, plan.LocalTargetSeat);
            Assert.Equal(0, plan.RemoteTargetSeat);
        }

        [Fact]
        public void PassengerWithNpcDriver_IsBlockedAndNeverDisplacesNpc()
        {
            SeatSwapPlan plan = SeatSwapPolicy.PlanLocalInitiatedSwap(
                mySeat: 0,
                driverSeatFree: false,
                driverIsRemotePlayer: false,
                remoteBuddyPassengerSeat: SeatSwapPolicy.NoSeat,
                firstFreePassengerSeat: 1);

            Assert.Equal(SeatSwapAction.BlockedByNpcDriver, plan.Action);
        }

        [Fact]
        public void SoloMovesIntoFreeSeat_WorkInBothDirections()
        {
            SeatSwapPlan toPass = SeatSwapPolicy.PlanLocalInitiatedSwap(
                mySeat: SeatSwapPolicy.DriverSeat,
                driverSeatFree: false,
                driverIsRemotePlayer: false,
                remoteBuddyPassengerSeat: SeatSwapPolicy.NoSeat,
                firstFreePassengerSeat: 0);
            Assert.Equal(SeatSwapAction.MoveLocalToFreeSeat, toPass.Action);
            Assert.Equal(0, toPass.LocalTargetSeat);

            SeatSwapPlan toDrv = SeatSwapPolicy.PlanLocalInitiatedSwap(
                mySeat: 0,
                driverSeatFree: true,
                driverIsRemotePlayer: false,
                remoteBuddyPassengerSeat: SeatSwapPolicy.NoSeat,
                firstFreePassengerSeat: SeatSwapPolicy.NoSeat);
            Assert.Equal(SeatSwapAction.MoveLocalToFreeSeat, toDrv.Action);
            Assert.Equal(SeatSwapPolicy.DriverSeat, toDrv.LocalTargetSeat);
        }

        [Fact]
        public void IncomingSwapAcceptance_AllowsOccupiedBySenderAndRejectsNpcOrOutOfRange()
        {
            Assert.True(SeatSwapPolicy.CanAcceptIncomingSwap(
                mySeat: 0, targetSeat: -1, passengerCapacity: 1,
                targetSeatIsFree: false, targetSeatOccupiedBySender: true));

            Assert.True(SeatSwapPolicy.CanAcceptIncomingSwap(
                mySeat: -1, targetSeat: 0, passengerCapacity: 1,
                targetSeatIsFree: false, targetSeatOccupiedBySender: true));

            // Occupied by NPC (not free and not sender) -> reject
            Assert.False(SeatSwapPolicy.CanAcceptIncomingSwap(
                mySeat: 0, targetSeat: -1, passengerCapacity: 1,
                targetSeatIsFree: false, targetSeatOccupiedBySender: false));

            // Out of capacity -> reject
            Assert.False(SeatSwapPolicy.CanAcceptIncomingSwap(
                mySeat: -1, targetSeat: 2, passengerCapacity: 1,
                targetSeatIsFree: true, targetSeatOccupiedBySender: false));
        }

        [Fact]
        public void PickSafePassengerSeat_SkipsFrontPassengerWhenChopOrAttachedCompanionIsPresent()
        {
            Assert.True(SeatSwapPolicy.IsAttachedVehicleCompanionModel(SeatSwapPolicy.ChopModelHash));
            Assert.False(SeatSwapPolicy.IsAttachedVehicleCompanionModel(0x705E61F2));

            // 4-seater Baller (3 passenger seats: 0, 1, 2): normally picks 0, skips to 1 when Chop is riding shotgun
            bool[] ballerSeats = new[] { true, true, true };
            Assert.Equal(0, SeatSwapPolicy.PickSafePassengerSeat(3, ballerSeats, reserveFrontPassenger: false));
            Assert.Equal(1, SeatSwapPolicy.PickSafePassengerSeat(3, ballerSeats, reserveFrontPassenger: true));

            // 2-seater (only 1 passenger seat: 0): returns NoSeat when front passenger is reserved for Chop
            bool[] twoSeaterSeats = new[] { true };
            Assert.Equal(0, SeatSwapPolicy.PickSafePassengerSeat(1, twoSeaterSeats, reserveFrontPassenger: false));
            Assert.Equal(SeatSwapPolicy.NoSeat, SeatSwapPolicy.PickSafePassengerSeat(1, twoSeaterSeats, reserveFrontPassenger: true));

            // 4-seater Frogger helicopter with Michael (seat 0) + Franklin (seat 2) leaving ONLY seat 1 for Chop:
            // must return NoSeat when Chop is present so Partner spawns a Wingman heli instead of taking Chop's seat.
            bool[] froggerSeats = new[] { false, true, false };
            Assert.Equal(1, SeatSwapPolicy.PickSafePassengerSeat(3, froggerSeats, reserveFrontPassenger: false));
            Assert.Equal(SeatSwapPolicy.NoSeat, SeatSwapPolicy.PickSafePassengerSeat(3, froggerSeats, reserveFrontPassenger: true));

            // Seated driver/passenger returning IS_ENTITY_ATTACHED_TO_ENTITY (e.g. Trevor's Bodhi) MUST NOT trigger Chop guard!
            Assert.False(SeatSwapPolicy.ShouldReserveFrontSeatForPed(
                isSelfOrRemotePlayer: false, isSeatedInVehicle: true, isAttachedToVehicle: true,
                isChopModel: false, distanceToVehicle: 0.5f, isMissionActive: true));
            Assert.False(SeatSwapPolicy.ShouldReserveFrontSeatForPed(
                isSelfOrRemotePlayer: true, isSeatedInVehicle: false, isAttachedToVehicle: true,
                isChopModel: false, distanceToVehicle: 0.5f, isMissionActive: true));
            Assert.True(SeatSwapPolicy.ShouldReserveFrontSeatForPed(
                isSelfOrRemotePlayer: false, isSeatedInVehicle: false, isAttachedToVehicle: true,
                isChopModel: false, distanceToVehicle: 1.0f, isMissionActive: true));
            Assert.True(SeatSwapPolicy.ShouldReserveFrontSeatForPed(
                isSelfOrRemotePlayer: false, isSeatedInVehicle: false, isAttachedToVehicle: false,
                isChopModel: true, distanceToVehicle: 10.0f, isMissionActive: true));
            Assert.False(SeatSwapPolicy.ShouldReserveFrontSeatForPed(
                isSelfOrRemotePlayer: false, isSeatedInVehicle: false, isAttachedToVehicle: false,
                isChopModel: true, distanceToVehicle: 40.0f, isMissionActive: true));
            Assert.False(SeatSwapPolicy.ShouldReserveFrontSeatForPed(
                isSelfOrRemotePlayer: false, isSeatedInVehicle: false, isAttachedToVehicle: false,
                isChopModel: true, distanceToVehicle: 10.0f, isMissionActive: false));
        }

        [Fact]
        public void PendingSwapGuard_HoldsThroughRoundTripAndDropsOnExitOrExpiry()
        {
            Assert.True(SeatSwapPolicy.ShouldMaintainPendingSwapGuard(
                elapsedMs: 150.0, userPressedExitVehicle: false, localPedDead: false, vehicleExists: true));
            Assert.False(SeatSwapPolicy.ShouldMaintainPendingSwapGuard(
                elapsedMs: 1500.0, userPressedExitVehicle: false, localPedDead: false, vehicleExists: true));
            Assert.False(SeatSwapPolicy.ShouldMaintainPendingSwapGuard(
                elapsedMs: 100.0, userPressedExitVehicle: true, localPedDead: false, vehicleExists: true));
            Assert.False(SeatSwapPolicy.ShouldMaintainPendingSwapGuard(
                elapsedMs: 100.0, userPressedExitVehicle: false, localPedDead: true, vehicleExists: true));
            Assert.False(SeatSwapPolicy.ShouldMaintainPendingSwapGuard(
                elapsedMs: 100.0, userPressedExitVehicle: false, localPedDead: false, vehicleExists: false));
        }
    }
}
