using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Executes atomic two-way driver/passenger seat swaps in any vehicle (including full 2-seaters
    /// like Cargo Plane, Z-Type, Duster, and motorcycles) initiated by either player, without ever
    /// kicking out mission NPCs or dropping players mid-air.
    /// </summary>
    internal static class VehicleSeatSwapper
    {
        private const int MaxPassengerSeatsToScan = 15;

        private static DateTime _lastChopGuardAt = DateTime.MinValue;
        private static DateTime _lastHostSeatRedirectAt = DateTime.MinValue;

        // Short round-trip guard after an atomic seat swap so stale pre-swap buddy packets cannot
        // shove the buddy back into our new seat and eject us out of the car.
        private static bool _pendingSwapActive;
        private static DateTime _pendingSwapStartedAt = DateTime.MinValue;
        private static int _pendingSwapVehHandle;
        private static int _pendingSwapMySeat = SeatSwapPolicy.NoSeat;
        private static int _pendingSwapBuddyPedHandle;
        private static int _pendingSwapBuddySeat = SeatSwapPolicy.NoSeat;

        public static void ClearPendingSwapGuard()
        {
            _pendingSwapActive = false;
            _pendingSwapVehHandle = 0;
            _pendingSwapBuddyPedHandle = 0;
            _pendingSwapMySeat = SeatSwapPolicy.NoSeat;
            _pendingSwapBuddySeat = SeatSwapPolicy.NoSeat;
        }

        public static void TickPendingSeatSwapGuard(DateTime now)
        {
            if (!_pendingSwapActive) return;
            try
            {
                Ped me = Game.Player.Character;
                bool meDead = me == null || !me.Exists() || me.IsDead;
                bool vehExists = _pendingSwapVehHandle != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, _pendingSwapVehHandle);
                bool exitPressed = Game.IsControlPressed(Control.VehicleExit);
                double elapsedMs = (now - _pendingSwapStartedAt).TotalMilliseconds;

                if (!SeatSwapPolicy.ShouldMaintainPendingSwapGuard(elapsedMs, exitPressed, meDead, vehExists))
                {
                    ClearPendingSwapGuard();
                    return;
                }

                PinBuddySyncedSeat(_pendingSwapBuddyPedHandle, _pendingSwapMySeat, _pendingSwapBuddySeat);

                bool meInTargetSeat = me.IsInVehicle() && me.CurrentVehicle != null &&
                                      me.CurrentVehicle.Handle == _pendingSwapVehHandle &&
                                      (int)me.SeatIndex == _pendingSwapMySeat;
                if (!meInTargetSeat)
                {
                    if (!Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, _pendingSwapVehHandle, _pendingSwapMySeat, false))
                    {
                        Ped occ = Function.Call<Ped>(Hash.GET_PED_IN_VEHICLE_SEAT, _pendingSwapVehHandle, _pendingSwapMySeat, false);
                        if (occ != null && occ.Exists() && occ.Handle == _pendingSwapBuddyPedHandle)
                        {
                            Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, occ.Handle);
                        }
                    }
                    if (me.IsInVehicle())
                    {
                        Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, me.Handle);
                    }
                    Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, _pendingSwapVehHandle, _pendingSwapMySeat);
                    if (_pendingSwapBuddyPedHandle != 0 &&
                        Function.Call<bool>(Hash.DOES_ENTITY_EXIST, _pendingSwapBuddyPedHandle) &&
                        _pendingSwapBuddySeat >= SeatSwapPolicy.DriverSeat &&
                        Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, _pendingSwapVehHandle, _pendingSwapBuddySeat, false))
                    {
                        Function.Call(Hash.SET_PED_INTO_VEHICLE, _pendingSwapBuddyPedHandle, _pendingSwapVehHandle, _pendingSwapBuddySeat);
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("VehicleSeatSwapper.TickPendingSeatSwapGuard", ex); }
        }

        private static void PinBuddySyncedSeat(int buddyPedHandle, int blockedSeat, int targetSeat)
        {
            if (buddyPedHandle == 0 || RageCoopBridge.PedsByIdField == null || RageCoopBridge.SpSeatProp == null) return;
            try
            {
                var peds = RageCoopBridge.PedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>;
                if (peds == null) return;
                foreach (SyncedPed sp in peds.Values)
                {
                    if (sp == null || sp.IsLocal || sp.MainPed == null || !sp.MainPed.Exists()) continue;
                    if (sp.MainPed.Handle != buddyPedHandle) continue;
                    object curSeatObj = RageCoopBridge.SpSeatProp.GetValue(sp, null);
                    int curSeat = curSeatObj != null ? Convert.ToInt32(curSeatObj) : SeatSwapPolicy.NoSeat;
                    if (curSeat == blockedSeat || curSeat != targetSeat)
                    {
                        RageCoopBridge.SpSeatProp.SetValue(sp, (VehicleSeat)targetSeat, null);
                    }
                    break;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("VehicleSeatSwapper.PinBuddySyncedSeat", ex); }
        }

        public static bool IsFrontPassengerReservedForAttachedPed(Vehicle v)
        {
            return IsFrontPassengerReservedForAttachedPed(v, out _);
        }

        public static bool IsFrontPassengerReservedForAttachedPed(Vehicle v, out bool chopPresent)
        {
            chopPresent = false;
            if (v == null || !v.Exists()) return false;
            try
            {
                Ped me = Game.Player.Character;
                int myHandle = (me != null && me.Exists()) ? me.Handle : 0;
                bool missionActive = Game.IsMissionActive;
                bool isMissionVeh = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle);
                Ped[] near = World.GetNearbyPeds(v.Position, isMissionVeh ? SeatSwapPolicy.ChopReserveRadiusMeters : 6f);
                if (near == null) return false;
                for (int i = 0; i < near.Length; i++)
                {
                    Ped p = near[i];
                    if (p == null || !p.Exists() || p.IsDead) continue;
                    bool isPlayer = (myHandle != 0 && p.Handle == myHandle) || p.IsPlayer;
                    bool seated = p.IsInVehicle();
                    bool attached = !seated && Function.Call<bool>(Hash.IS_ENTITY_ATTACHED_TO_ENTITY, p.Handle, v.Handle);
                    bool isChop = SeatSwapPolicy.IsAttachedVehicleCompanionModel(p.Model.Hash);
                    float dist = p.Position.DistanceTo(v.Position);
                    if (SeatSwapPolicy.ShouldReserveFrontSeatForPed(isPlayer, seated, attached, isChop, dist, missionActive || isMissionVeh))
                    {
                        if (isChop) chopPresent = true;
                        return true;
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("VehicleSeatSwapper.IsFrontPassengerReservedForAttachedPed", ex); }
            return false;
        }

        public static bool TryFindSafePassengerSeat(Vehicle v, out VehicleSeat freeSeat)
        {
            freeSeat = VehicleSeat.None;
            if (v == null || !v.Exists()) return false;

            int maxPass = v.PassengerCapacity;
            try
            {
                int modelSeats = Function.Call<int>(Hash.GET_VEHICLE_MODEL_NUMBER_OF_SEATS, v.Model.Hash) - 1;
                if (modelSeats > maxPass) maxPass = modelSeats;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("VehicleSeatSwapper.TryFindSafePassengerSeat", ex); }
            if (maxPass <= 0) return false;

            int scanCount = Math.Min(maxPass, MaxPassengerSeatsToScan);
            bool[] seatFree = new bool[scanCount];
            for (int i = 0; i < scanCount; i++)
            {
                bool isFree = Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, v.Handle, i, false);
                if (isFree)
                {
                    Ped occ = Function.Call<Ped>(Hash.GET_PED_IN_VEHICLE_SEAT, v.Handle, i, false);
                    seatFree[i] = (occ == null || !occ.Exists() || occ.IsDead);
                }
            }

            bool reserveFront = IsFrontPassengerReservedForAttachedPed(v);
            int picked = SeatSwapPolicy.PickSafePassengerSeat(scanCount, seatFree, reserveFront);
            if (picked >= 0 && picked < scanCount)
            {
                freeSeat = (VehicleSeat)picked;
                return true;
            }
            return false;
        }

        public static void TickAttachedCompanionSeatGuard(
            bool isHost,
            DateTime now,
            Func<int, Ped> getRemotePlayerPed,
            Func<Vehicle, int> getVehicleSyncId,
            Action<int, int, GTA.Math.Vector3, int> sendSeatInHostVeh)
        {
            if ((now - _lastChopGuardAt).TotalMilliseconds < 350.0) return;
            _lastChopGuardAt = now;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle()) return;
            Vehicle v = me.CurrentVehicle;
            if (v == null || !v.Exists()) return;

            if (!isHost)
            {
                if ((int)me.SeatIndex == SeatSwapPolicy.FrontPassengerSeat && IsFrontPassengerReservedForAttachedPed(v, out bool chopPresent))
                {
                    if (TryFindSafePassengerSeat(v, out VehicleSeat rearSeat) && (int)rearSeat != SeatSwapPolicy.FrontPassengerSeat)
                    {
                        Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, v.Handle, (int)rearSeat);
                        GameApi.Ticker(chopPresent
                            ? "~y~Co-op:~w~ Shifted to rear seat so Chop keeps shotgun!"
                            : "~y~Co-op:~w~ Shifted to rear seat for mission passenger!", false);
                    }
                }
                return;
            }

            // Host side: protect any non-seated ped attached to Host's vehicle (like Chop in Predator) from Partner collision/replacement.
            HashSet<int> remotePlayerHandles = new HashSet<int>();
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null && getRemotePlayerPed != null)
                {
                    foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                    {
                        if (kv.Key == API.LocalPlayerID) continue;
                        Ped rp = getRemotePlayerPed(kv.Key);
                        if (rp != null && rp.Exists()) remotePlayerHandles.Add(rp.Handle);
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("VehicleSeatSwapper.CollectRemotePlayers", ex); }

            List<Ped> attachedPeds = null;
            try
            {
                bool isMissionVeh = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle);
                Ped[] near = World.GetNearbyPeds(v.Position, isMissionVeh ? SeatSwapPolicy.ChopReserveRadiusMeters : 6f);
                if (near != null)
                {
                    for (int i = 0; i < near.Length; i++)
                    {
                        Ped p = near[i];
                        if (p == null || !p.Exists() || p.IsDead || p.Handle == me.Handle) continue;
                        bool isRemotePlayer = remotePlayerHandles.Contains(p.Handle) || p.IsPlayer;
                        bool seated = p.IsInVehicle();
                        float dist = p.Position.DistanceTo(v.Position);
                        bool nearAndAttached = !seated && (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED_TO_ENTITY, p.Handle, v.Handle) ||
                            (dist <= 6.5f && Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, p.Handle)));
                        bool isChop = SeatSwapPolicy.IsAttachedVehicleCompanionModel(p.Model.Hash);
                        if (SeatSwapPolicy.ShouldReserveFrontSeatForPed(isRemotePlayer, seated, nearAndAttached, isChop, dist, Game.IsMissionActive))
                        {
                            if (attachedPeds == null) attachedPeds = new List<Ped>(2);
                            attachedPeds.Add(p);
                            if (Game.IsMissionActive)
                            {
                                Function.Call(Hash.SET_ENTITY_PROOFS, p.Handle, false, true, true, true, false, false, false, false);
                                if (p.MaxHealth < 1000) p.MaxHealth = 1000;
                                if (p.Health > 0 && p.Health < 700) p.Health = 1000;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("VehicleSeatSwapper.ScanAttachedHostPeds", ex); }

            if (attachedPeds == null || attachedPeds.Count == 0 || getRemotePlayerPed == null) return;

            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players == null) return;
                foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                {
                    if (kv.Key == API.LocalPlayerID) continue;
                    Ped rp = getRemotePlayerPed(kv.Key);
                    if (rp == null || !rp.Exists()) continue;

                    for (int a = 0; a < attachedPeds.Count; a++)
                    {
                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, attachedPeds[a].Handle, rp.Handle, false);
                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, rp.Handle, attachedPeds[a].Handle, false);
                    }

                    if (rp.IsInVehicle() && rp.CurrentVehicle != null && rp.CurrentVehicle.Handle == v.Handle &&
                        (int)rp.SeatIndex == SeatSwapPolicy.FrontPassengerSeat)
                    {
                        if (TryFindSafePassengerSeat(v, out VehicleSeat rearSeat) && (int)rearSeat != SeatSwapPolicy.FrontPassengerSeat)
                        {
                            Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, rp.Handle);
                            Function.Call(Hash.SET_PED_INTO_VEHICLE, rp.Handle, v.Handle, (int)rearSeat);
                            if (sendSeatInHostVeh != null && getVehicleSyncId != null && (now - _lastHostSeatRedirectAt).TotalSeconds >= 1.5)
                            {
                                int sid = getVehicleSyncId(v);
                                if (sid != 0)
                                {
                                    _lastHostSeatRedirectAt = now;
                                    sendSeatInHostVeh(sid, (int)rearSeat, v.Position, kv.Key);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("VehicleSeatSwapper.GuardAttachedCompanion", ex); }
        }

        public static void InitiateLocalSwap(
            Func<int, Ped> getRemotePlayerPed,
            Func<Vehicle, int> getVehicleSyncId,
            Action<int, int> sendTakeDriverSeat)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle())
            {
                GameApi.Ticker("~y~Co-op:~w~ Get in a vehicle first to swap seats!", false);
                return;
            }

            Vehicle v = me.CurrentVehicle;
            if (v == null || !v.Exists()) return;

            int mySeat = (int)me.SeatIndex;
            int cap = Math.Max(0, v.PassengerCapacity);
            bool driverFree = v.IsSeatFree(VehicleSeat.Driver);

            Ped driverBuddyPed = null;
            int driverBuddyId = 0;
            Ped passBuddyPed = null;
            int passBuddySeat = SeatSwapPolicy.NoSeat;

            FindRemoteBuddiesInVehicle(v, getRemotePlayerPed, out driverBuddyPed, out driverBuddyId, out passBuddyPed, out passBuddySeat);

            int firstFreePass = FindFirstFreePassengerSeat(v, cap);
            SeatSwapPlan plan = SeatSwapPolicy.PlanLocalInitiatedSwap(
                mySeat,
                driverFree,
                driverBuddyPed != null,
                passBuddySeat,
                firstFreePass);

            int vehSyncId = getVehicleSyncId != null ? getVehicleSyncId(v) : 0;

            switch (plan.Action)
            {
                case SeatSwapAction.MoveLocalToFreeSeat:
                    Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, v.Handle, plan.LocalTargetSeat);
                    if (plan.LocalTargetSeat == SeatSwapPolicy.DriverSeat)
                    {
                        GameApi.Ticker("~g~Co-op:~w~ Moved into driver's seat!", false);
                    }
                    else
                    {
                        sendTakeDriverSeat?.Invoke(vehSyncId, SeatSwapPolicy.DriverSeat);
                        GameApi.Ticker("~g~Co-op:~w~ Moved to passenger seat — your buddy can drive!", false);
                    }
                    break;

                case SeatSwapAction.AtomicSwapWithBuddy:
                {
                    Ped buddyPed = (mySeat == SeatSwapPolicy.DriverSeat) ? passBuddyPed : driverBuddyPed;
                    if (buddyPed == null || !buddyPed.Exists())
                    {
                        GameApi.Ticker("~y~Co-op:~w~ Buddy seat sync unavailable — try again!", false);
                        return;
                    }

                    PerformAtomicLocalExchange(me, buddyPed, v, mySeat, plan.LocalTargetSeat);
                    sendTakeDriverSeat?.Invoke(vehSyncId, plan.RemoteTargetSeat);
                    GameApi.Ticker(
                        plan.LocalTargetSeat == SeatSwapPolicy.DriverSeat
                            ? "~g~Co-op:~w~ Swapped seats — you're driving now!"
                            : "~g~Co-op:~w~ Swapped seats — your buddy is driving now!",
                        false);
                    break;
                }

                case SeatSwapAction.BlockedByNpcDriver:
                    GameApi.Ticker("~y~Co-op:~w~ Mission NPC is driving — cannot swap with NPC!", false);
                    break;

                case SeatSwapAction.BlockedNoPassengerSeat:
                    GameApi.Ticker("~y~Co-op:~w~ No free passenger seat (NPC is riding shotgun). Use ~g~F8~w~ for a Wingman car!", false);
                    break;
            }
        }

        public static void HandleIncomingSwapCommand(object[] args, Func<int, Ped> getRemotePlayerPed, Func<Vehicle, int> getVehicleSyncId)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle()) return;

            Vehicle v = me.CurrentVehicle;
            if (v == null || !v.Exists()) return;

            int senderId = 0;
            SafeArgs.TryGetInt(args, 1, out senderId);
            int expectedVehSyncId = 0;
            SafeArgs.TryGetInt(args, 2, out expectedVehSyncId);
            int targetSeat = SeatSwapPolicy.DriverSeat;
            if (args != null && args.Length >= 4 && SafeArgs.TryGetInt(args, 3, out int parsedSeat, -1, 14))
            {
                targetSeat = parsedSeat;
            }

            if (expectedVehSyncId != 0 && getVehicleSyncId != null)
            {
                int localVehSyncId = getVehicleSyncId(v);
                if (localVehSyncId != 0 && localVehSyncId != expectedVehSyncId) return;
            }

            int mySeat = (int)me.SeatIndex;
            int cap = Math.Max(0, v.PassengerCapacity);
            Ped senderPed = (senderId != 0 && getRemotePlayerPed != null) ? getRemotePlayerPed(senderId) : null;
            if (senderPed != null && !senderPed.Exists()) senderPed = null;

            bool targetFree = Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, v.Handle, targetSeat, false);
            Ped occupant = targetFree ? null : Function.Call<Ped>(Hash.GET_PED_IN_VEHICLE_SEAT, v.Handle, targetSeat, false);
            bool occupiedBySender = occupant != null && occupant.Exists() && senderPed != null && occupant.Handle == senderPed.Handle;

            if (!SeatSwapPolicy.CanAcceptIncomingSwap(mySeat, targetSeat, cap, targetFree, occupiedBySender))
                return;

            if (occupiedBySender)
            {
                PerformAtomicLocalExchange(me, senderPed, v, mySeat, targetSeat);
            }
            else
            {
                if (senderPed != null)
                {
                    PinBuddySyncedSeat(senderPed.Handle, targetSeat, mySeat);
                }
                Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, me.Handle);
                Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, v.Handle, targetSeat);
                _pendingSwapActive = true;
                _pendingSwapStartedAt = DateTime.UtcNow;
                _pendingSwapVehHandle = v.Handle;
                _pendingSwapMySeat = targetSeat;
                _pendingSwapBuddyPedHandle = senderPed != null ? senderPed.Handle : 0;
                _pendingSwapBuddySeat = mySeat;
            }

            GameApi.Ticker(
                targetSeat == SeatSwapPolicy.DriverSeat
                    ? "~g~Co-op:~w~ Swapped seats — you're driving now!"
                    : "~g~Co-op:~w~ Swapped seats — your buddy is driving now!",
                false);
        }

        private static void PerformAtomicLocalExchange(Ped me, Ped buddyRemotePed, Vehicle v, int myOldSeat, int myNewSeat)
        {
            // Vacate the remote player clone's seat locally on the exact same frame before placing me into it,
            // then immediately seat the remote clone into my old seat AND pin its RAGECOOP SyncedPed.Seat so
            // in-flight pre-swap packets cannot snap the buddy back into my new seat and eject me onto the road.
            PinBuddySyncedSeat(buddyRemotePed.Handle, myNewSeat, myOldSeat);
            Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, buddyRemotePed.Handle);
            Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, me.Handle);
            Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, v.Handle, myNewSeat);
            if (myOldSeat >= SeatSwapPolicy.DriverSeat &&
                Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, v.Handle, myOldSeat, false))
            {
                Function.Call(Hash.SET_PED_INTO_VEHICLE, buddyRemotePed.Handle, v.Handle, myOldSeat);
            }
            _pendingSwapActive = true;
            _pendingSwapStartedAt = DateTime.UtcNow;
            _pendingSwapVehHandle = v.Handle;
            _pendingSwapMySeat = myNewSeat;
            _pendingSwapBuddyPedHandle = buddyRemotePed.Handle;
            _pendingSwapBuddySeat = myOldSeat;
        }

        private static int FindFirstFreePassengerSeat(Vehicle v, int cap)
        {
            if (TryFindSafePassengerSeat(v, out VehicleSeat safeSeat))
                return (int)safeSeat;
            return SeatSwapPolicy.NoSeat;
        }

        private static void FindRemoteBuddiesInVehicle(
            Vehicle v,
            Func<int, Ped> getRemotePlayerPed,
            out Ped driverBuddyPed,
            out int driverBuddyId,
            out Ped passBuddyPed,
            out int passBuddySeat)
        {
            driverBuddyPed = null;
            driverBuddyId = 0;
            passBuddyPed = null;
            passBuddySeat = SeatSwapPolicy.NoSeat;
            if (getRemotePlayerPed == null) return;

            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players == null) return;
                foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                {
                    if (kv.Key == API.LocalPlayerID) continue;
                    Ped rp = getRemotePlayerPed(kv.Key);
                    if (rp == null || !rp.Exists() || !rp.IsInVehicle()) continue;
                    Vehicle rv = rp.CurrentVehicle;
                    if (rv == null || !rv.Exists() || rv.Handle != v.Handle) continue;

                    int rSeat = (int)rp.SeatIndex;
                    if (rSeat == SeatSwapPolicy.DriverSeat && driverBuddyPed == null)
                    {
                        driverBuddyPed = rp;
                        driverBuddyId = kv.Key;
                    }
                    else if (rSeat >= 0 && passBuddyPed == null)
                    {
                        passBuddyPed = rp;
                        passBuddySeat = rSeat;
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("VehicleSeatSwapper.FindRemoteBuddies", ex); }
        }
    }
}
