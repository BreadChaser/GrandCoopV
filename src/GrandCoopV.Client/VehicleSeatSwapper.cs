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
        private static readonly VehicleSeat[] AllPassengerSeats = new VehicleSeat[]
        {
            VehicleSeat.Passenger,
            VehicleSeat.LeftRear,
            VehicleSeat.RightRear,
            VehicleSeat.ExtraSeat1,
            VehicleSeat.ExtraSeat2,
            VehicleSeat.ExtraSeat3,
            VehicleSeat.ExtraSeat4
        };

        private static DateTime _lastChopGuardAt = DateTime.MinValue;
        private static DateTime _lastHostSeatRedirectAt = DateTime.MinValue;

        public static bool IsFrontPassengerReservedForAttachedPed(Vehicle v)
        {
            if (v == null || !v.Exists()) return false;
            try
            {
                bool isMissionVeh = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle);
                Ped[] near = World.GetNearbyPeds(v.Position, isMissionVeh ? 65f : 6f);
                if (near == null) return false;
                for (int i = 0; i < near.Length; i++)
                {
                    Ped p = near[i];
                    if (p == null || !p.Exists() || p.IsDead) continue;
                    if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED_TO_ENTITY, p.Handle, v.Handle))
                        return true;
                    if (isMissionVeh && SeatSwapPolicy.IsAttachedVehicleCompanionModel(p.Model.Hash))
                        return true;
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

            bool[] seatFree = new bool[AllPassengerSeats.Length];
            for (int i = 0; i < AllPassengerSeats.Length && i < maxPass; i++)
            {
                VehicleSeat seat = AllPassengerSeats[i];
                if (v.IsSeatFree(seat))
                {
                    Ped occ = v.GetPedOnSeat(seat);
                    seatFree[i] = (occ == null || !occ.Exists() || occ.IsDead);
                }
            }

            bool reserveFront = IsFrontPassengerReservedForAttachedPed(v);
            int picked = SeatSwapPolicy.PickSafePassengerSeat(maxPass, seatFree, reserveFront);
            if (picked >= 0 && picked < AllPassengerSeats.Length)
            {
                freeSeat = AllPassengerSeats[picked];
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
                if ((int)me.SeatIndex == SeatSwapPolicy.FrontPassengerSeat && IsFrontPassengerReservedForAttachedPed(v))
                {
                    if (TryFindSafePassengerSeat(v, out VehicleSeat rearSeat) && (int)rearSeat != SeatSwapPolicy.FrontPassengerSeat)
                    {
                        Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, v.Handle, (int)rearSeat);
                        Notification.PostTicker("~y~Co-op:~w~ Shifted to rear seat so Chop keeps shotgun!", false);
                    }
                }
                return;
            }

            // Host side: protect any ped attached to Host's vehicle (like Chop in Predator) from Partner collision/replacement.
            List<Ped> attachedPeds = null;
            try
            {
                bool isMissionVeh = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle);
                Ped[] near = World.GetNearbyPeds(v.Position, isMissionVeh ? 18f : 6f);
                if (near != null)
                {
                    for (int i = 0; i < near.Length; i++)
                    {
                        Ped p = near[i];
                        if (p == null || !p.Exists() || p.IsDead || p.Handle == me.Handle) continue;
                        if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED_TO_ENTITY, p.Handle, v.Handle) ||
                            SeatSwapPolicy.IsAttachedVehicleCompanionModel(p.Model.Hash))
                        {
                            if (attachedPeds == null) attachedPeds = new List<Ped>(2);
                            attachedPeds.Add(p);
                            if (Game.IsMissionActive)
                            {
                                Function.Call(Hash.SET_ENTITY_PROOFS, p.Handle, false, true, true, true, false, false, false, false);
                                if (p.MaxHealth < 500) p.MaxHealth = 500;
                                if (p.Health > 0 && p.Health < 350) p.Health = 500;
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
                Notification.PostTicker("~y~Co-op:~w~ Get in a vehicle first to swap seats!", false);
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
                        Notification.PostTicker("~g~Co-op:~w~ Moved into driver's seat!", false);
                    }
                    else
                    {
                        sendTakeDriverSeat?.Invoke(vehSyncId, SeatSwapPolicy.DriverSeat);
                        Notification.PostTicker("~g~Co-op:~w~ Moved to passenger seat — your buddy can drive!", false);
                    }
                    break;

                case SeatSwapAction.AtomicSwapWithBuddy:
                {
                    Ped buddyPed = (mySeat == SeatSwapPolicy.DriverSeat) ? passBuddyPed : driverBuddyPed;
                    if (buddyPed == null || !buddyPed.Exists())
                    {
                        Notification.PostTicker("~y~Co-op:~w~ Buddy seat sync unavailable — try again!", false);
                        return;
                    }

                    PerformAtomicLocalExchange(me, buddyPed, v, mySeat, plan.LocalTargetSeat);
                    sendTakeDriverSeat?.Invoke(vehSyncId, plan.RemoteTargetSeat);
                    Notification.PostTicker(
                        plan.LocalTargetSeat == SeatSwapPolicy.DriverSeat
                            ? "~g~Co-op:~w~ Swapped seats — you're driving now!"
                            : "~g~Co-op:~w~ Swapped seats — your buddy is driving now!",
                        false);
                    break;
                }

                case SeatSwapAction.BlockedByNpcDriver:
                    Notification.PostTicker("~y~Co-op:~w~ Mission NPC is driving — cannot swap with NPC!", false);
                    break;

                case SeatSwapAction.BlockedNoPassengerSeat:
                    Notification.PostTicker("~y~Co-op:~w~ No free passenger seat (NPC is riding shotgun). Use ~g~F8~w~ for a Wingman car!", false);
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
                Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, v.Handle, targetSeat);
            }

            Notification.PostTicker(
                targetSeat == SeatSwapPolicy.DriverSeat
                    ? "~g~Co-op:~w~ Swapped seats — you're driving now!"
                    : "~g~Co-op:~w~ Swapped seats — your buddy is driving now!",
                false);
        }

        private static void PerformAtomicLocalExchange(Ped me, Ped buddyRemotePed, Vehicle v, int myOldSeat, int myNewSeat)
        {
            // Vacate the remote player clone's seat locally on the exact same frame before placing me into it,
            // then immediately seat the remote clone into my old seat so neither ped leaves the vehicle.
            Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, buddyRemotePed.Handle);
            Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, v.Handle, myNewSeat);
            if (myOldSeat >= SeatSwapPolicy.DriverSeat &&
                Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, v.Handle, myOldSeat, false))
            {
                Function.Call(Hash.SET_PED_INTO_VEHICLE, buddyRemotePed.Handle, v.Handle, myOldSeat);
            }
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
