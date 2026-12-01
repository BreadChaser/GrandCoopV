using System;

namespace GrandCoopV.Core
{
    public readonly struct Vec3F
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;

        public Vec3F(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public float Length() => (float)Math.Sqrt((double)X * X + (double)Y * Y + (double)Z * Z);

        public static Vec3F Zero => new Vec3F(0f, 0f, 0f);
    }

    public readonly struct RemoteVehiclePhysicsInput
    {
        public readonly bool IsAircraft;
        public readonly bool LocalPlayerInside;
        public readonly float PositionDistance;
        public readonly float CurrentMinusSyncZ;
        public readonly Vec3F CurrentVelocity;
        public readonly Vec3F SyncVelocity;

        public RemoteVehiclePhysicsInput(
            bool isAircraft,
            bool localPlayerInside,
            float positionDistance,
            float currentMinusSyncZ,
            Vec3F currentVelocity,
            Vec3F syncVelocity)
        {
            IsAircraft = isAircraft;
            LocalPlayerInside = localPlayerInside;
            PositionDistance = positionDistance;
            CurrentMinusSyncZ = currentMinusSyncZ;
            CurrentVelocity = currentVelocity;
            SyncVelocity = syncVelocity;
        }
    }

    public readonly struct RemoteVehiclePhysicsDecision
    {
        public readonly bool ClampVelocity;
        public readonly Vec3F ClampedVelocity;
        public readonly bool SnapPositionToSync;
        public readonly bool SanitizeSyncVelocity;
        public readonly Vec3F SanitizedSyncVelocity;

        public RemoteVehiclePhysicsDecision(
            bool clampVelocity,
            Vec3F clampedVelocity,
            bool snapPositionToSync,
            bool sanitizeSyncVelocity,
            Vec3F sanitizedSyncVelocity)
        {
            ClampVelocity = clampVelocity;
            ClampedVelocity = clampedVelocity;
            SnapPositionToSync = snapPositionToSync;
            SanitizeSyncVelocity = sanitizeSyncVelocity;
            SanitizedSyncVelocity = sanitizedSyncVelocity;
        }
    }

    // Pure physics stabilization policy for remotely synced vehicles.
    // Prevents two-physics-engine collision spikes from launching ground vehicles into the air
    // or sliding parked remote vehicles across the road.
    public static class VehiclePhysicsPolicy
    {
        public const float GroundMaxSpeed = 75f;
        public const float AircraftMaxSpeed = 140f;
        public const float GroundMaxUpwardLaunchVel = 6.5f;
        public const float GroundClampedUpwardVel = 2.5f;

        public static RemoteVehiclePhysicsDecision Evaluate(RemoteVehiclePhysicsInput input)
        {
            float curSpeed = input.CurrentVelocity.Length();
            float targetSpeed = input.SyncVelocity.Length();
            float maxSpeed = input.IsAircraft ? AircraftMaxSpeed : GroundMaxSpeed;

            // 1. Parked / stopped remote vehicle drifting from local physics impulse
            if (targetSpeed < 0.25f && curSpeed > 3.5f && !input.LocalPlayerInside)
            {
                bool snap = input.PositionDistance > 2.5f && input.PositionDistance < 45f;
                return new RemoteVehiclePhysicsDecision(true, Vec3F.Zero, snap, false, input.SyncVelocity);
            }

            // 2. Ground-vehicle vertical launch spike (e.g. physics-engine overlap launching a car upward)
            if (!input.IsAircraft && !input.LocalPlayerInside)
            {
                bool impossibleSyncUpward = input.SyncVelocity.Z > 8.0f && input.CurrentMinusSyncZ >= -0.5f;
                bool excessiveCurUpward = input.CurrentVelocity.Z > GroundMaxUpwardLaunchVel &&
                                          (input.CurrentMinusSyncZ > 0.6f ||
                                           input.CurrentVelocity.Z > input.SyncVelocity.Z + 5.0f ||
                                           impossibleSyncUpward);
                bool launchedHighAboveSync = input.CurrentMinusSyncZ > 1.6f && input.PositionDistance < 35f;

                if (impossibleSyncUpward || excessiveCurUpward || launchedHighAboveSync)
                {
                    float safeZ = Math.Min(input.SyncVelocity.Z, GroundClampedUpwardVel);
                    if (launchedHighAboveSync && safeZ > 0f) safeZ = 0f;

                    Vec3F safeSync = ClampSpeed(new Vec3F(input.SyncVelocity.X, input.SyncVelocity.Y, safeZ), maxSpeed);
                    return new RemoteVehiclePhysicsDecision(
                        clampVelocity: true,
                        clampedVelocity: safeSync,
                        snapPositionToSync: launchedHighAboveSync,
                        sanitizeSyncVelocity: impossibleSyncUpward,
                        sanitizedSyncVelocity: safeSync);
                }
            }

            // 3. Large general speed divergence between local physics body and remote synced velocity
            if (curSpeed > targetSpeed + 14.0f && curSpeed > 18.0f)
            {
                Vec3F safeVel = input.SyncVelocity;
                if (!input.IsAircraft && !input.LocalPlayerInside && safeVel.Z > GroundClampedUpwardVel && input.CurrentMinusSyncZ > 0.4f)
                {
                    safeVel = new Vec3F(safeVel.X, safeVel.Y, GroundClampedUpwardVel);
                }
                safeVel = ClampSpeed(safeVel, maxSpeed);
                return new RemoteVehiclePhysicsDecision(true, safeVel, false, false, input.SyncVelocity);
            }

            return new RemoteVehiclePhysicsDecision(false, input.CurrentVelocity, false, false, input.SyncVelocity);
        }

        public static bool ShouldAcceptRemoteVehicleDamage(bool isLocalSyncedVehicle, bool localPlayerIsDriver)
        {
            return !isLocalSyncedVehicle && !localPlayerIsDriver;
        }

        public static Vec3F ClampSpeed(Vec3F vel, float maxSpeed)
        {
            float len = vel.Length();
            if (len > maxSpeed && len > 0.001f)
            {
                float s = maxSpeed / len;
                return new Vec3F(vel.X * s, vel.Y * s, vel.Z * s);
            }
            return vel;
        }
    }
}
