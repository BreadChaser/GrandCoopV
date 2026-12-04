using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Smoothly closes vehicle cabin doors (0..3) left latched wide open by RAGECOOP's
    /// non-loose door sync or mid-enter ped seat warps. Never touches broken doors,
    /// hood/trunk (4..5), aircraft/boats/bikes, or doors actively being entered/exited.
    /// </summary>
    internal sealed class VehicleDoorStabilizer
    {
        private const int CabinDoorCount = 4;
        private const float MaxStabilizeDistanceSq = 90f * 90f;
        private const float PedEnterCheckRadius = 4.5f;
        private const int TaskExitVehicle = 2;
        private const int TaskEnterVehicle = 160;
        private const int TaskOpenVehicleDoor = 161;

        private sealed class DoorTrack
        {
            public readonly DateTime[] MovingOpenSince = new DateTime[CabinDoorCount];
            public readonly DateTime[] IdleSeatedOpenSince = new DateTime[CabinDoorCount];
            public readonly DateTime[] LastShutAt = new DateTime[CabinDoorCount];
            public DateTime LastSeenAt;
        }

        private readonly Dictionary<int, DoorTrack> _tracks = new Dictionary<int, DoorTrack>();
        private DateTime _lastCheckAt = DateTime.MinValue;
        private DateTime _lastPruneAt = DateTime.MinValue;

        public void Clear()
        {
            _tracks.Clear();
            _lastCheckAt = DateTime.MinValue;
            _lastPruneAt = DateTime.MinValue;
        }

        public bool ShouldTick(DateTime now)
        {
            if ((now - _lastCheckAt).TotalMilliseconds < 200.0) return false;
            _lastCheckAt = now;
            return true;
        }

        public void TickVehicle(Vehicle v, bool isRemote, Ped me, Vector3 myPos, DateTime now)
        {
            if (v == null || !v.Exists()) return;
            if (!IsGroundCar(v)) return;
            if (v.Position.DistanceToSquared(myPos) > MaxStabilizeDistanceSq) return;

            int handle = v.Handle;
            float speed = v.Velocity.Length();
            Ped drv = v.Driver;
            bool hasDriverSeated = drv != null && drv.Exists() && drv.IsSittingInVehicle(v);

            // Fast path: skip if stationary and local (only moving cars or remote seated cars need door stabilization).
            if (!isRemote && speed < VehicleDoorPolicy.MovingSpeedMpsThreshold)
            {
                if (_tracks.TryGetValue(handle, out DoorTrack idleTr))
                {
                    ResetMovingTimers(idleTr);
                    idleTr.LastSeenAt = now;
                }
                return;
            }

            bool anyDoorOpen = false;
            float[] angles = new float[CabinDoorCount];
            bool[] damaged = new bool[CabinDoorCount];
            for (int d = 0; d < CabinDoorCount; d++)
            {
                damaged[d] = Function.Call<bool>(Hash.IS_VEHICLE_DOOR_DAMAGED, handle, d);
                if (damaged[d]) continue;
                float a = Function.Call<float>(Hash.GET_VEHICLE_DOOR_ANGLE_RATIO, handle, d);
                angles[d] = a;
                if (a > VehicleDoorPolicy.OpenAngleThreshold) anyDoorOpen = true;
            }

            if (!anyDoorOpen)
            {
                if (_tracks.TryGetValue(handle, out DoorTrack cleanTr))
                {
                    ResetAllTimers(cleanTr);
                    cleanTr.LastSeenAt = now;
                }
                return;
            }

            if (!_tracks.TryGetValue(handle, out DoorTrack tr))
            {
                tr = new DoorTrack();
                _tracks[handle] = tr;
            }
            tr.LastSeenAt = now;

            bool pedBusy = IsAnyPedEnteringOrExiting(v, me);

            for (int d = 0; d < CabinDoorCount; d++)
            {
                if (damaged[d] || angles[d] <= VehicleDoorPolicy.OpenAngleThreshold || pedBusy)
                {
                    tr.MovingOpenSince[d] = DateTime.MinValue;
                    tr.IdleSeatedOpenSince[d] = DateTime.MinValue;
                    continue;
                }

                if (speed >= VehicleDoorPolicy.MovingSpeedMpsThreshold)
                {
                    if (tr.MovingOpenSince[d] == DateTime.MinValue) tr.MovingOpenSince[d] = now;
                }
                else
                {
                    tr.MovingOpenSince[d] = DateTime.MinValue;
                }

                if (isRemote && hasDriverSeated)
                {
                    if (tr.IdleSeatedOpenSince[d] == DateTime.MinValue) tr.IdleSeatedOpenSince[d] = now;
                }
                else
                {
                    tr.IdleSeatedOpenSince[d] = DateTime.MinValue;
                }

                double movingSec = tr.MovingOpenSince[d] == DateTime.MinValue ? 0.0 : (now - tr.MovingOpenSince[d]).TotalSeconds;
                double idleSec = tr.IdleSeatedOpenSince[d] == DateTime.MinValue ? 0.0 : (now - tr.IdleSeatedOpenSince[d]).TotalSeconds;
                double sinceShut = tr.LastShutAt[d] == DateTime.MinValue ? 999.0 : (now - tr.LastShutAt[d]).TotalSeconds;

                if (VehicleDoorPolicy.ShouldShutStuckCabinDoor(
                    isGroundCar: true,
                    isRemote: isRemote,
                    isDoorDamaged: false,
                    doorAngleRatio: angles[d],
                    vehicleSpeedMps: speed,
                    hasDriverSeated: hasDriverSeated,
                    anyPedEnteringOrExiting: false,
                    openMovingSeconds: movingSec,
                    openIdleSeatedSeconds: idleSec,
                    secondsSinceLastShut: sinceShut))
                {
                    Function.Call(Hash.SET_VEHICLE_DOOR_SHUT, handle, d, false);
                    tr.LastShutAt[d] = now;
                    tr.MovingOpenSince[d] = DateTime.MinValue;
                    tr.IdleSeatedOpenSince[d] = DateTime.MinValue;
                }
            }
        }

        public void PruneStale(DateTime now)
        {
            if (_tracks.Count == 0 || (now - _lastPruneAt).TotalSeconds < 10.0) return;
            _lastPruneAt = now;
            List<int> stale = null;
            foreach (KeyValuePair<int, DoorTrack> kv in _tracks)
            {
                if ((now - kv.Value.LastSeenAt).TotalSeconds > 15.0)
                {
                    if (stale == null) stale = new List<int>();
                    stale.Add(kv.Key);
                }
            }
            if (stale != null)
            {
                for (int i = 0; i < stale.Count; i++) _tracks.Remove(stale[i]);
            }
        }

        private static bool IsGroundCar(Vehicle v)
        {
            return !v.IsHelicopter && !v.IsPlane && !v.IsBoat && !v.IsMotorcycle && !v.IsBicycle;
        }

        private static bool IsAnyPedEnteringOrExiting(Vehicle v, Ped me)
        {
            int vehHandle = v.Handle;
            if (IsPedUsingVehicleDoor(me, vehHandle)) return true;

            Ped[] near = World.GetNearbyPeds(v.Position, PedEnterCheckRadius);
            if (near == null) return false;
            for (int i = 0; i < near.Length; i++)
            {
                if (IsPedUsingVehicleDoor(near[i], vehHandle)) return true;
            }
            return false;
        }

        private static bool IsPedUsingVehicleDoor(Ped p, int vehHandle)
        {
            if (p == null || !p.Exists() || p.IsDead) return false;
            int ph = p.Handle;
            if (p.IsGettingIntoVehicle || Function.Call<bool>(Hash.IS_PED_GETTING_INTO_A_VEHICLE, ph))
            {
                Vehicle trying = p.VehicleTryingToEnter;
                if (trying == null || !trying.Exists() || trying.Handle == vehHandle) return true;
            }
            if (Function.Call<bool>(Hash.GET_IS_TASK_ACTIVE, ph, TaskEnterVehicle) ||
                Function.Call<bool>(Hash.GET_IS_TASK_ACTIVE, ph, TaskOpenVehicleDoor) ||
                Function.Call<bool>(Hash.GET_IS_TASK_ACTIVE, ph, TaskExitVehicle))
            {
                Vehicle cur = p.CurrentVehicle;
                Vehicle trying = p.VehicleTryingToEnter;
                if ((cur != null && cur.Exists() && cur.Handle == vehHandle) ||
                    (trying != null && trying.Exists() && trying.Handle == vehHandle))
                    return true;
            }
            return false;
        }

        private static void ResetMovingTimers(DoorTrack tr)
        {
            for (int d = 0; d < CabinDoorCount; d++) tr.MovingOpenSince[d] = DateTime.MinValue;
        }

        private static void ResetAllTimers(DoorTrack tr)
        {
            for (int d = 0; d < CabinDoorCount; d++)
            {
                tr.MovingOpenSince[d] = DateTime.MinValue;
                tr.IdleSeatedOpenSince[d] = DateTime.MinValue;
            }
        }
    }
}
