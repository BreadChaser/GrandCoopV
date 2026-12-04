namespace GrandCoopV.Core
{
    /// <summary>
    /// Pure policy deciding when an intact vehicle cabin door (front/rear left/right)
    /// is stuck latched open (e.g., from upstream RAGECOOP's non-loose SetVehicleDoorOpen
    /// or mid-enter seat warp) and should be smoothly shut.
    /// </summary>
    public static class VehicleDoorPolicy
    {
        public const float OpenAngleThreshold = 0.12f;
        public const float MovingSpeedMpsThreshold = 3.5f;
        public const double MovingOpenShutSeconds = 1.0;
        public const double RemoteSeatedIdleShutSeconds = 2.0;
        public const double PerDoorShutCooldownSeconds = 1.5;

        public static bool ShouldShutStuckCabinDoor(
            bool isGroundCar,
            bool isRemote,
            bool isDoorDamaged,
            float doorAngleRatio,
            float vehicleSpeedMps,
            bool hasDriverSeated,
            bool anyPedEnteringOrExiting,
            double openMovingSeconds,
            double openIdleSeatedSeconds,
            double secondsSinceLastShut)
        {
            if (!isGroundCar || isDoorDamaged || anyPedEnteringOrExiting)
                return false;
            if (doorAngleRatio <= OpenAngleThreshold)
                return false;
            if (secondsSinceLastShut < PerDoorShutCooldownSeconds)
                return false;

            if (vehicleSpeedMps >= MovingSpeedMpsThreshold && openMovingSeconds >= MovingOpenShutSeconds)
                return true;

            if (isRemote && hasDriverSeated && openIdleSeatedSeconds >= RemoteSeatedIdleShutSeconds)
                return true;

            return false;
        }
    }
}
