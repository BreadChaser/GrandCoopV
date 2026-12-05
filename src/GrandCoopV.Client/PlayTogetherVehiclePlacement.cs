using System;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal static class PlayTogetherVehiclePlacement
    {
        private static readonly int[] PerformanceSlots = { 11, 12, 13, 15, 16 };

        public static WingmanMedium Medium(Vehicle ride)
        {
            if (!Exists(ride)) return WingmanMedium.Road;
            if (ride.IsPlane) return WingmanMedium.Plane;
            if (ride.IsHelicopter) return WingmanMedium.Helicopter;
            if (ride.IsBoat || ride.ClassType == VehicleClass.Boats) return WingmanMedium.Water;
            return ride.IsBicycle ? WingmanMedium.Bicycle : WingmanMedium.Road;
        }

        public static bool IsAirborne(Vehicle ride) => Exists(ride) && (ride.IsPlane || ride.IsHelicopter) &&
            (Function.Call<bool>(Hash.IS_ENTITY_IN_AIR, ride.Handle) ||
             Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, ride.Handle) > 5f);

        public static float HalfWidth(int model)
        {
            var min = new OutputArgument();
            var max = new OutputArgument();
            Function.Call(Hash.GET_MODEL_DIMENSIONS, model, min, max);
            return Math.Max(1, (max.GetResult<Vector3>().X - min.GetResult<Vector3>().X) * 0.5f);
        }

        public static bool TryPlace(Entity anchor, Vehicle source, int model, int slot, out WingmanPlacement placement, Predicate<Vector3> allowed = null)
        {
            var medium = Medium(source);
            bool airborne = IsAirborne(source);
            float width = HalfWidth(model);
            float combined = width + (Exists(source) ? HalfWidth(source.Model.Hash) : 1f);
            for (int i = 0; i < 6; i++)
            {
                var candidate = WingmanVelocityMatchPolicy.Place(Position(anchor), anchor.Heading, ToCore(anchor.ForwardVector),
                    Exists(source) ? ToCore(source.Velocity) : Vec3F.Zero, medium, airborne, combined, slot, i);
                Vector3 p = Native(candidate.Position);
                if (!TrySurface(ref p, anchor.Position.Z, medium, airborne) || allowed != null && !allowed(p) ||
                    World.GetNearbyVehicles(p, Math.Max(width + 1, 3.5f)).Length > 0 ||
                    World.GetNearbyPeds(p, 2.4f).Length > 0) continue;
                placement = new WingmanPlacement(ToCore(p), candidate.Heading, candidate.Velocity, candidate.ForwardSpeed, airborne);
                return true;
            }
            placement = default;
            return false;
        }

        public static bool TrySurface(ref Vector3 p, float sourceZ, WingmanMedium medium, bool airborne)
        {
            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, p.X, p.Y, p.Z);
            if (Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, p.X, p.Y, p.Z) != 0) return false;

            var water = new OutputArgument();
            bool wet = Function.Call<bool>(Hash.GET_WATER_HEIGHT_NO_WAVES, p.X, p.Y, p.Z + 4f, water);
            var ground = new OutputArgument();
            var normal = new OutputArgument();
            bool grounded = Function.Call<bool>(Hash.GET_GROUND_Z_AND_NORMAL_FOR_3D_COORD,
                p.X, p.Y, p.Z + 5f, ground, normal);
            float floor = grounded ? ground.GetResult<float>() : float.NegativeInfinity;
            float waterZ = wet ? water.GetResult<float>() : float.NegativeInfinity;
            if (airborne) return (grounded || wet) && Math.Max(floor, waterZ) < p.Z - 4f;
            if (medium == WingmanMedium.Water)
            {
                if (!wet || Math.Abs(waterZ - sourceZ) > 5f || waterZ < floor + 0.45f) return false;
                p.Z = waterZ + 0.25f;
                return true;
            }
            if (!grounded || floor < waterZ + 0.15f || Math.Abs(floor - sourceZ) > 4f ||
                normal.GetResult<Vector3>().Z < 0.75f) return false;
            p.Z = floor + 0.45f;
            return true;
        }

        public static void CopyPerformance(Vehicle source, Vehicle target)
        {
            if (!Exists(source)) return;
            Function.Call(Hash.SET_VEHICLE_MOD_KIT, target.Handle, 0);
            foreach (int slot in PerformanceSlots)
            {
                int mod = Function.Call<int>(Hash.GET_VEHICLE_MOD, source.Handle, slot);
                int count = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, target.Handle, slot);
                if (mod >= 0 && count > 0)
                    Function.Call(Hash.SET_VEHICLE_MOD, target.Handle, slot, Math.Min(mod, count - 1), false);
            }
            Function.Call(Hash.TOGGLE_VEHICLE_MOD, target.Handle, 18,
                Function.Call<bool>(Hash.IS_TOGGLE_MOD_ON, source.Handle, 18));
        }

        public static void Start(Vehicle ride, bool airborne)
        {
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, ride.Handle, true, true, false);
            if (ride.IsHelicopter) Function.Call(Hash.SET_HELI_BLADES_FULL_SPEED, ride.Handle);
            if (airborne && (ride.IsPlane || ride.IsHelicopter)) Function.Call(Hash.CONTROL_LANDING_GEAR, ride.Handle, 3);
        }

        public static void ApplyMotion(Vehicle ride, Vec3F velocity, float forwardSpeed)
        {
            var medium = Medium(ride);
            float limit = WingmanVelocityMatchPolicy.SpeedLimit(medium);
            velocity = WingmanVelocityMatchPolicy.ClampVelocity(velocity, medium);
            Function.Call(Hash.SET_VEHICLE_FORWARD_SPEED, ride.Handle, Math.Max(-limit, Math.Min(limit, forwardSpeed)));
            Function.Call(Hash.SET_ENTITY_VELOCITY, ride.Handle, velocity.X, velocity.Y, velocity.Z);
        }

        public static void Shield(Vehicle ride, Vehicle other)
        {
            if (Exists(ride) && Exists(other) && ride.Handle != other.Handle)
            {
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, ride.Handle, other.Handle, true);
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, other.Handle, ride.Handle, true);
            }
        }
    }
}
