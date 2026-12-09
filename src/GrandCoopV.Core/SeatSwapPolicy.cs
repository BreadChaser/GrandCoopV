namespace GrandCoopV.Core
{
    public enum SeatSwapAction
    {
        None = 0,
        MoveLocalToFreeSeat = 1,
        AtomicSwapWithBuddy = 2,
        BlockedByNpcDriver = 3,
        BlockedNoPassengerSeat = 4
    }

    public readonly struct SeatSwapPlan
    {
        public SeatSwapAction Action { get; }
        public int LocalTargetSeat { get; }
        public int RemoteTargetSeat { get; }

        public SeatSwapPlan(SeatSwapAction action, int localTargetSeat, int remoteTargetSeat)
        {
            Action = action;
            LocalTargetSeat = localTargetSeat;
            RemoteTargetSeat = remoteTargetSeat;
        }
    }

    /// <summary>
    /// Pure two-way vehicle seat-swap planner supporting both 2-seater (full cabin) and
    /// multi-seat vehicles, initiated by either Driver or Passenger, while never displacing NPCs.
    /// </summary>
    public static class SeatSwapPolicy
    {
        public const int DriverSeat = -1;
        public const int FrontPassengerSeat = 0;
        public const int NoSeat = -2;
        public const int ChopModelHash = 0x14EC17EA; // a_c_chop (attached to front passenger seat in Story missions like Predator)
        public const float ChopReserveRadiusMeters = 18.0f;

        public static bool IsAttachedVehicleCompanionModel(int modelHash)
            => modelHash == ChopModelHash;

        /// <summary>
        /// Decides whether a nearby ped requires reserving the front passenger seat (e.g. Chop in
        /// Predator or a non-seated mission NPC attached to the vehicle). Seated drivers/passengers
        /// (which GTA V also reports as IS_ENTITY_ATTACHED_TO_ENTITY on open-top/pickup vehicles
        /// like Trevor's Bodhi) and remote players MUST NEVER trigger front-seat reservation.
        /// </summary>
        public static bool ShouldReserveFrontSeatForPed(
            bool isSelfOrRemotePlayer,
            bool isSeatedInVehicle,
            bool isAttachedToVehicle,
            bool isChopModel,
            float distanceToVehicle,
            bool isMissionActive)
        {
            if (isSelfOrRemotePlayer || isSeatedInVehicle) return false;
            if (isAttachedToVehicle) return true;
            if (isChopModel && isMissionActive && !float.IsNaN(distanceToVehicle) && distanceToVehicle <= ChopReserveRadiusMeters)
                return true;
            return false;
        }

        public static int PickSafePassengerSeat(int maxPassengerSeats, bool[] seatFree, bool reserveFrontPassenger)
        {
            if (maxPassengerSeats <= 0 || seatFree == null) return NoSeat;
            int limit = maxPassengerSeats < seatFree.Length ? maxPassengerSeats : seatFree.Length;
            if (reserveFrontPassenger)
            {
                // Keep at least one passenger seat free for Chop / attached story companions
                // (e.g. Predator's 4-seat Frogger where Trevor/Michael/Franklin leave only seat 1 for Chop)
                // and avoid seat 0 (front passenger) whenever multiple seats are free.
                int freeCount = 0;
                for (int s = 0; s < limit; s++)
                {
                    if (seatFree[s]) freeCount++;
                }
                if (freeCount <= 1) return NoSeat;
                for (int s = 1; s < limit; s++)
                {
                    if (seatFree[s]) return s;
                }
                return NoSeat;
            }
            for (int s = 0; s < limit; s++)
            {
                if (seatFree[s]) return s;
            }
            return NoSeat;
        }

        public static SeatSwapPlan PlanLocalInitiatedSwap(
            int mySeat,
            bool driverSeatFree,
            bool driverIsRemotePlayer,
            int remoteBuddyPassengerSeat,
            int firstFreePassengerSeat)
        {
            if (mySeat == DriverSeat)
            {
                if (remoteBuddyPassengerSeat >= 0)
                    return new SeatSwapPlan(SeatSwapAction.AtomicSwapWithBuddy, remoteBuddyPassengerSeat, DriverSeat);

                if (firstFreePassengerSeat >= 0)
                    return new SeatSwapPlan(SeatSwapAction.MoveLocalToFreeSeat, firstFreePassengerSeat, DriverSeat);

                return new SeatSwapPlan(SeatSwapAction.BlockedNoPassengerSeat, NoSeat, NoSeat);
            }

            if (mySeat >= 0)
            {
                if (driverSeatFree)
                    return new SeatSwapPlan(SeatSwapAction.MoveLocalToFreeSeat, DriverSeat, NoSeat);

                if (driverIsRemotePlayer)
                    return new SeatSwapPlan(SeatSwapAction.AtomicSwapWithBuddy, DriverSeat, mySeat);

                return new SeatSwapPlan(SeatSwapAction.BlockedByNpcDriver, NoSeat, NoSeat);
            }

            return new SeatSwapPlan(SeatSwapAction.None, NoSeat, NoSeat);
        }

        public const double PendingSwapGuardDurationMs = 1200.0;

        public static bool CanAcceptIncomingSwap(
            int mySeat,
            int targetSeat,
            int passengerCapacity,
            bool targetSeatIsFree,
            bool targetSeatOccupiedBySender)
        {
            if (mySeat < DriverSeat) return false;
            if (targetSeat < DriverSeat || targetSeat >= passengerCapacity) return false;
            if (targetSeat == mySeat) return false;
            return targetSeatIsFree || targetSeatOccupiedBySender;
        }

        /// <summary>
        /// Keeps the atomic seat-swap guard active during the network round-trip (~1.2s) so stale
        /// pre-swap RAGECOOP packets from the buddy cannot snap the buddy back into our new seat
        /// and eject us onto the street.
        /// </summary>
        public static bool ShouldMaintainPendingSwapGuard(
            double elapsedMs,
            bool userPressedExitVehicle,
            bool localPedDead,
            bool vehicleExists)
        {
            if (userPressedExitVehicle || localPedDead || !vehicleExists) return false;
            return elapsedMs >= 0.0 && elapsedMs < PendingSwapGuardDurationMs;
        }
    }
}
