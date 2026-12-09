using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Tracks explicit motorcycle/bicycle seat state across peers and ejects any remote player ped
    /// left glued to a vehicle after being knocked off or ragdolling on their own screen.
    /// </summary>
    internal sealed class RemoteBikeSeatController
    {
        private sealed class RemoteBikeSeatState
        {
            public bool OnBike;
            public bool PendingBikeDismount;
            public int VehSyncId;
            public int Seat;
            public DateTime UpdatedAt;
        }

        private DateTime _lastLocalBikeCheck = DateTime.MinValue;
        private DateTime _lastLocalBikeSend = DateTime.MinValue;
        private string _lastLocalBikeSig = "";
        private readonly Dictionary<int, RemoteBikeSeatState> _remoteBikeSeats = new Dictionary<int, RemoteBikeSeatState>();

        public void Clear()
        {
            _remoteBikeSeats.Clear();
            _lastLocalBikeSig = "";
        }

        public void HandleReceived(int senderId, int vehSyncId, int seatIdx, bool onBike)
        {
            if (senderId == API.LocalPlayerID) return;
            RemoteBikeSeatState st;
            if (!_remoteBikeSeats.TryGetValue(senderId, out st))
            {
                st = new RemoteBikeSeatState();
                _remoteBikeSeats[senderId] = st;
            }
            bool wasOnBike = st.OnBike;
            st.OnBike = onBike;
            st.PendingBikeDismount = !onBike && (wasOnBike || st.PendingBikeDismount);
            st.VehSyncId = vehSyncId;
            st.Seat = seatIdx;
            st.UpdatedAt = DateTime.UtcNow;
        }

        public void BroadcastLocal(DateTime now, Func<Vehicle, int> getVehSyncId, Action<int, int, bool> sendEvent)
        {
            double minMs = _lastLocalBikeSig.StartsWith("1|", StringComparison.Ordinal) ? 60.0 : 120.0;
            if ((now - _lastLocalBikeCheck).TotalMilliseconds < minMs) return;
            _lastLocalBikeCheck = now;
            try
            {
                Ped me = Game.Player.Character;
                bool onBike = false;
                int vehSyncId = 0;
                int seatIdx = -1;
                if (me != null && me.Exists() && !me.IsDead && !me.IsRagdoll && me.IsInVehicle())
                {
                    Vehicle v = me.CurrentVehicle;
                    if (IsBikeOrBicycle(v))
                    {
                        vehSyncId = getVehSyncId(v);
                        if (vehSyncId != 0)
                        {
                            onBike = true;
                            seatIdx = (int)me.SeatIndex;
                        }
                    }
                }

                string sig = (onBike ? "1" : "0") + "|" + vehSyncId + "|" + seatIdx;
                bool changed = sig != _lastLocalBikeSig;
                bool heartbeat = onBike && (now - _lastLocalBikeSend).TotalSeconds >= 1.5;
                if (changed || heartbeat)
                {
                    _lastLocalBikeSig = sig;
                    _lastLocalBikeSend = now;
                    sendEvent(vehSyncId, seatIdx, onBike);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemoteBikeSeatController.BroadcastLocal", ex); }
        }

        public void EnforceOrEject(SyncedPed sp, Ped p, int ownerId, Dictionary<int, SyncedVehicle> dv, DateTime now)
        {
            bool locked = EnforceSeatLock(sp, p, ownerId, dv, now);
            TryEjectDesynced(sp, p, ownerId, locked, now);
        }

        private bool EnforceSeatLock(SyncedPed sp, Ped p, int ownerId, Dictionary<int, SyncedVehicle> dv, DateTime now)
        {
            RemoteBikeSeatState bst;
            if (ownerId == 0 || dv == null || !_remoteBikeSeats.TryGetValue(ownerId, out bst) ||
                !bst.OnBike || bst.VehSyncId == 0 || (now - bst.UpdatedAt).TotalSeconds >= 4.5)
            {
                return false;
            }

            if (ReadBoolProp(RageCoopBridge.SpIsRagdollProp, sp)) return false;

            SyncedVehicle sv;
            if (!dv.TryGetValue(bst.VehSyncId, out sv) || sv == null || sv.MainVehicle == null || !sv.MainVehicle.Exists())
                return false;

            Vehicle bike = sv.MainVehicle;
            Vector3 syncPos = ReadBestSyncPos(sp, ownerId);
            if (syncPos.LengthSquared() > 1f && bike.Position.DistanceTo(syncPos) > 25f)
            {
                return false;
            }

            SetPropSafe(RageCoopBridge.SpSpeedProp, sp, (byte)4, "RemoteBikeSeatController.SetSpeed");
            SetPropSafe(RageCoopBridge.SpCurrentVehProp, sp, sv, "RemoteBikeSeatController.SetVeh");
            SetPropSafe(RageCoopBridge.SpSeatProp, sp, (VehicleSeat)bst.Seat, "RemoteBikeSeatController.SetSeat");
            if (!p.IsDead && (!p.IsInVehicle() || p.CurrentVehicle == null || p.CurrentVehicle.Handle != bike.Handle))
            {
                Function.Call(Hash.SET_PED_INTO_VEHICLE, p.Handle, bike.Handle, bst.Seat);
            }
            return true;
        }

        private void TryEjectDesynced(SyncedPed sp, Ped p, int ownerId, bool bikeSeatLocked, DateTime now)
        {
            if (bikeSeatLocked || p.IsDead || !p.IsInVehicle()) return;

            Vehicle curVeh = p.CurrentVehicle;
            bool isBike = IsBikeOrBicycle(curVeh);
            if (!isBike) return;

            RemoteBikeSeatState bst = null;
            bool explicitBikeDismounted = false;
            if (ownerId != 0 && _remoteBikeSeats.TryGetValue(ownerId, out bst) && bst != null)
            {
                if (bst.PendingBikeDismount)
                {
                    explicitBikeDismounted = true;
                }
                else if (!bst.OnBike && (now - bst.UpdatedAt).TotalSeconds < 4.0)
                {
                    explicitBikeDismounted = true;
                }
            }

            bool syncRagdoll = ReadBoolProp(RageCoopBridge.SpIsRagdollProp, sp);
            byte syncSpeed = ReadByteProp(RageCoopBridge.SpSpeedProp, sp);
            SyncedVehicle syncVeh = ReadObjProp(RageCoopBridge.SpCurrentVehProp, sp) as SyncedVehicle;

            Vector3 syncPos = ReadBestSyncPos(sp, ownerId);
            float distToSyncPos = (curVeh != null && curVeh.Exists() && syncPos.LengthSquared() > 1f)
                ? curVeh.Position.DistanceTo(syncPos)
                : 0f;
            float vehSpeed = (curVeh != null && curVeh.Exists()) ? curVeh.Speed : 0f;

            if (!PedLocomotionPolicy.ShouldForceEjectRemotePlayerFromVehicle(
                localInVehicle: true,
                isBikeOrBicycle: true,
                bikeSeatLockActive: false,
                explicitBikeDismounted: explicitBikeDismounted,
                syncRagdoll: syncRagdoll,
                syncSpeed: syncSpeed,
                syncHasCurrentVehicle: syncVeh != null,
                distFromVehicleToSyncPos: distToSyncPos,
                vehicleSpeedMps: vehSpeed))
            {
                return;
            }

            if (bst != null) bst.PendingBikeDismount = false;
            Function.Call(Hash.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE, p.Handle, 0);
            if (curVeh != null && curVeh.Exists())
            {
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, curVeh.Handle, p.Handle, true);
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, p.Handle, curVeh.Handle, true);
            }
            SetPropSafe(RageCoopBridge.SpCurrentVehProp, sp, null, "RemoteBikeSeatController.ClearVeh");
            SetPropSafe(RageCoopBridge.SpSeatProp, sp, VehicleSeat.None, "RemoteBikeSeatController.ClearSeat");
            if (syncSpeed >= 4) SetPropSafe(RageCoopBridge.SpSpeedProp, sp, (byte)0, "RemoteBikeSeatController.ClearSpeed");

            p.Task.ClearAllImmediately();
            if (syncPos.LengthSquared() > 1f)
            {
                p.PositionNoOffset = syncPos;
            }
            Function.Call(Hash.RESET_ENTITY_ALPHA, p.Handle);
            Function.Call(Hash.SET_ENTITY_VISIBLE, p.Handle, true, false);
            RemotePedAnimStabilizer.ReleaseBypass(sp);
        }

        private static bool IsBikeOrBicycle(Vehicle v)
        {
            return v != null && v.Exists() &&
                   (v.Model.IsBicycle || v.Model.IsBike ||
                    v.ClassType == VehicleClass.Cycles || v.ClassType == VehicleClass.Motorcycles);
        }

        private static Vector3 ReadBestSyncPos(SyncedPed sp, int ownerId)
        {
            try
            {
                if (ownerId != 0 && API.Players != null &&
                    API.Players.TryGetValue(ownerId, out RageCoop.Client.Player pl) && pl != null &&
                    pl.Position.LengthSquared() > 1f)
                {
                    return pl.Position;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemoteBikeSeatController.ReadPlayerPos", ex); }

            if (RageCoopBridge.SvPosProp != null)
            {
                try
                {
                    Vector3 spPos = (Vector3)RageCoopBridge.SvPosProp.GetValue(sp, null);
                    if (spPos.LengthSquared() > 1f) return spPos;
                }
                catch (Exception ex) { CoopLog.WarnThrottled("RemoteBikeSeatController.ReadSpPos", ex); }
            }
            return Vector3.Zero;
        }

        private static bool ReadBoolProp(System.Reflection.PropertyInfo prop, SyncedPed sp)
        {
            if (prop == null) return false;
            try { return (bool)prop.GetValue(sp, null); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemoteBikeSeatController.ReadBool", ex); return false; }
        }

        private static byte ReadByteProp(System.Reflection.PropertyInfo prop, SyncedPed sp)
        {
            if (prop == null) return 0;
            try { return Convert.ToByte(prop.GetValue(sp, null)); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemoteBikeSeatController.ReadByte", ex); return 0; }
        }

        private static object ReadObjProp(System.Reflection.PropertyInfo prop, SyncedPed sp)
        {
            if (prop == null) return null;
            try { return prop.GetValue(sp, null); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemoteBikeSeatController.ReadObj", ex); return null; }
        }

        private static void SetPropSafe(System.Reflection.PropertyInfo prop, SyncedPed sp, object val, string tag)
        {
            if (prop == null) return;
            try { prop.SetValue(sp, val, null); }
            catch (Exception ex) { CoopLog.WarnThrottled(tag, ex); }
        }
    }
}
