using System;

namespace GrandCoopV.Core
{
    public enum WingmanMedium { Road, Bicycle, Water, Plane, Helicopter }

    public readonly struct WingmanPlacement
    {
        public Vec3F Position { get; }
        public float Heading { get; }
        public Vec3F Velocity { get; }
        public float ForwardSpeed { get; }
        public bool Airborne { get; }

        public WingmanPlacement(Vec3F position, float heading, Vec3F velocity, float forwardSpeed, bool airborne)
        {
            Position = position;
            Heading = heading;
            Velocity = velocity;
            ForwardSpeed = forwardSpeed;
            Airborne = airborne;
        }
    }

    public static class WingmanVelocityMatchPolicy
    {
        public const int NoCollisionMs = 3000;
        public const float NearbyPartnerRange = 160f;
        public const float FarRegroupRange = 340f;

        public static bool NeedsMatch(bool inHostVehicle, bool canKeepRide, float distance) =>
            !inHostVehicle && distance >= 0 &&
            (distance <= NearbyPartnerRange && !canKeepRide || distance >= FarRegroupRange);

        public static WingmanPlacement Place(Vec3F origin, float heading, Vec3F forward, Vec3F velocity,
            WingmanMedium medium, bool airborne, float combinedHalfWidth, int slot, int alternate)
        {
            float radians = heading * ((float)Math.PI / 180f);
            var levelForward = new Vec3F(-(float)Math.Sin(radians), (float)Math.Cos(radians), 0);
            var right = new Vec3F(levelForward.Y, -levelForward.X, 0);
            bool flying = airborne && (medium == WingmanMedium.Plane || medium == WingmanMedium.Helicopter);
            float side = Math.Max(flying ? 18f : medium == WingmanMedium.Water ? 8f : 4.5f,
                combinedHalfWidth + (flying ? 6f : 2.5f));
            float rear = flying ? 10f : medium == WingmanMedium.Water ? 8f : 6f;
            side += (alternate / 2) * 3f;
            rear += (slot / 2) * 8f + (alternate / 2) * 5f;
            float sideSign = (slot + alternate) % 2 == 0 ? 1f : -1f;
            var position = origin + right * (side * sideSign) - levelForward * rear +
                new Vec3F(0, 0, flying ? 3f : 0.5f);
            Vec3F motion = ClampVelocity(velocity, medium);
            float forwardLength = forward.Length();
            Vec3F axis = forwardLength > 0.5f && forwardLength < 2f ? forward * (1f / forwardLength) : levelForward;
            return new WingmanPlacement(position, heading, motion, Vec3F.Dot(motion, axis), flying);
        }

        public static Vec3F ClampVelocity(Vec3F velocity, WingmanMedium medium)
        {
            float speed = velocity.Length();
            if (float.IsNaN(speed) || float.IsInfinity(speed)) return Vec3F.Zero;
            float limit = SpeedLimit(medium);
            return speed > limit ? velocity * (limit / speed) : velocity;
        }

        public static float SpeedLimit(WingmanMedium medium)
        {
            switch (medium)
            {
                case WingmanMedium.Plane: return 135f;
                case WingmanMedium.Helicopter: return 95f;
                case WingmanMedium.Water: return 65f;
                case WingmanMedium.Bicycle: return 35f;
                default: return 100f;
            }
        }
    }
}
