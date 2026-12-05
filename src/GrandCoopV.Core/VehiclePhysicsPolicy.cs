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

        public static Vec3F operator +(Vec3F a, Vec3F b) => new Vec3F(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3F operator -(Vec3F a, Vec3F b) => new Vec3F(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3F operator *(Vec3F v, float scale) => new Vec3F(v.X * scale, v.Y * scale, v.Z * scale);
        public static float Dot(Vec3F a, Vec3F b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public static float DistanceSquared(Vec3F a, Vec3F b) => Dot(a - b, a - b);
        public static Vec3F Lerp(Vec3F a, Vec3F b, float t) => a + (b - a) * t;
        public static Vec3F Cross(Vec3F a, Vec3F b) =>
            new Vec3F(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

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
        public readonly Vec3F SyncMinusCurrentPos;

        public RemoteVehiclePhysicsInput(
            bool isAircraft,
            bool localPlayerInside,
            float positionDistance,
            float currentMinusSyncZ,
            Vec3F currentVelocity,
            Vec3F syncVelocity,
            Vec3F syncMinusCurrentPos = default(Vec3F))
        {
            IsAircraft = isAircraft;
            LocalPlayerInside = localPlayerInside;
            PositionDistance = positionDistance;
            CurrentMinusSyncZ = currentMinusSyncZ;
            CurrentVelocity = currentVelocity;
            SyncVelocity = syncVelocity;
            SyncMinusCurrentPos = syncMinusCurrentPos;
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

            // 1. Parked / stopped remote vehicle drifting or launched by RAGECOOP's 10*dist^2 calibration shove
            float parkedSpeedThreshold = input.LocalPlayerInside ? 4.5f : 1.5f;
            if (targetSpeed < 0.25f && curSpeed > parkedSpeedThreshold)
            {
                bool snap = !input.LocalPlayerInside && input.PositionDistance > 1.5f && input.PositionDistance < 45f;
                return new RemoteVehiclePhysicsDecision(true, Vec3F.Zero, snap, false, input.SyncVelocity);
            }

            // 2. Ground-vehicle vertical launch spike (including passenger-occupied remote cars!)
            if (!input.IsAircraft)
            {
                float hoverThreshold = input.LocalPlayerInside ? 1.6f : 1.15f;
                float maxUpwardVel = input.LocalPlayerInside ? GroundMaxUpwardLaunchVel : 4.5f;
                bool impossibleSyncUpward = input.SyncVelocity.Z > 8.0f && input.CurrentMinusSyncZ >= -0.5f;
                bool excessiveCurUpward = input.CurrentVelocity.Z > maxUpwardVel &&
                                          (input.CurrentMinusSyncZ > 0.4f ||
                                           input.CurrentVelocity.Z > input.SyncVelocity.Z + 3.5f ||
                                           impossibleSyncUpward);
                bool launchedHighAboveSync = input.CurrentMinusSyncZ > hoverThreshold && input.PositionDistance < 45f;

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

            // 3. Large desync gap: snap cleanly to synced pose instead of letting quadratic velocity rocket the car
            if (input.PositionDistance > 11.0f && input.PositionDistance < 120.0f)
            {
                Vec3F safeSync = input.SyncVelocity;
                if (!input.IsAircraft && safeSync.Z > GroundClampedUpwardVel)
                {
                    safeSync = new Vec3F(safeSync.X, safeSync.Y, GroundClampedUpwardVel);
                }
                safeSync = ClampSpeed(safeSync, maxSpeed);
                return new RemoteVehiclePhysicsDecision(true, safeSync, true, false, input.SyncVelocity);
            }

            // 4. Replace RAGECOOP's quadratic dist^2 velocity shove with bounded linear catch-up (no upward launch!)
            float dvx = input.CurrentVelocity.X - input.SyncVelocity.X;
            float dvy = input.CurrentVelocity.Y - input.SyncVelocity.Y;
            float dvz = input.CurrentVelocity.Z - input.SyncVelocity.Z;
            float velDivergence = (float)Math.Sqrt((double)dvx * dvx + (double)dvy * dvy + (double)dvz * dvz);
            bool quadraticSurge = !input.IsAircraft && (velDivergence > 6.5f || (curSpeed > targetSpeed + 6.5f && curSpeed > 10.0f));
            bool aircraftSurge = input.IsAircraft && curSpeed > targetSpeed + 14.0f && curSpeed > 18.0f;

            if (quadraticSurge || aircraftSurge)
            {
                Vec3F safeVel = input.SyncVelocity;
                if (!input.IsAircraft && input.PositionDistance > 0.4f && input.PositionDistance < 11.5f && input.SyncMinusCurrentPos.Length() > 0.25f)
                {
                    float cx = input.SyncMinusCurrentPos.X * 2.0f;
                    float cy = input.SyncMinusCurrentPos.Y * 2.0f;
                    float cz = Math.Max(-4.0f, Math.Min(1.0f, input.SyncMinusCurrentPos.Z * 1.5f));
                    Vec3F catchup = ClampSpeed(new Vec3F(cx, cy, cz), 5.5f);
                    safeVel = new Vec3F(safeVel.X + catchup.X, safeVel.Y + catchup.Y, safeVel.Z + catchup.Z);
                }
                if (!input.IsAircraft && safeVel.Z > GroundClampedUpwardVel && input.CurrentMinusSyncZ > 0.3f)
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

        /// <summary>
        /// Single-player Stunt Jump triggers drop local game time to 0.35x slow-motion on one client
        /// while the peer stays at 1.0x real time, causing severe vehicle rubberbanding over ramps.
        /// Suppress SP stunt-jump triggers while connected in co-op and restore them on disconnect.
        /// </summary>
        public static bool ShouldSuppressStuntJumpSlowMo(bool roleKnown, bool sessionRunning)
        {
            return roleKnown && sessionRunning;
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
