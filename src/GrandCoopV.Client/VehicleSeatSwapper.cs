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
            for (int s = 0; s < cap; s++)
            {
                if (Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, v.Handle, s, false))
                    return s;
            }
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
