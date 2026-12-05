using System;
using System.Collections.Generic;
using System.Linq;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    public partial class StoryCoopSyncClient
    {
        // ============================================================
        // 1. HIDE PLAYER NAMETAGS IN CUTSCENES (HOST & BUDDY)
        // ============================================================
        private bool _nametagsHiddenForCutscene = false;
        private bool _savedShowNameTag = true;

        private void SetPlayerNameTagsVisible(bool visible)
        {
            if (!visible && _nametagsHiddenForCutscene) return;
            if (visible && !_nametagsHiddenForCutscene) return;

            RageCoopBridge.SetPlayerNameTagsVisible(visible, ref _savedShowNameTag);
            _nametagsHiddenForCutscene = !visible;
        }

        // ============================================================
        // 2. SMART F8 CO-OP RIDE / HOST-SPAWNED WINGMAN VEHICLE (MULTI-PLAYER)
        // ============================================================
        // Buddy-side waiting for Wingman OR Host vehicle to sync & seat
        private int _buddyWaitWingmanSyncId = 0;
        private int _buddyWaitSeatIndex = -1; // -1 = Driver (Wingman), >= 0 = Passenger seat in Host's car
        private DateTime _buddyWaitWingmanUntil = DateTime.MinValue;
        private int _buddyMyWingmanSyncId = 0;
        private WingmanReadyMessage _buddyWingman;
        private DateTime _buddyRegroupRideRequested;
        private DateTime _lastHostFullRideAt;
        private bool HostRecentlyNeededWingman => (DateTime.UtcNow - _lastHostFullRideAt).TotalSeconds <= 2.5;

        // Buddy-side minimal Co-op Partner HUD state & smart prompts
        private bool _coopHudEnabled = true;
        private bool _autoFollowHostSwitches = true;
        private bool _lastHostInMission = false;
        private int _lastHostHpPct = 100;
        private int _lastHostArmorVal = 0;
        private Vector3 _lastHostObjPos = Vector3.Zero;
        private bool _lastHostHasObj = false;
        private string _lastHostObjHint = "";

        private static bool TryFindFreePassengerSeat(Vehicle v, out VehicleSeat freeSeat)
            => VehicleSeatSwapper.TryFindSafePassengerSeat(v, out freeSeat);

        private bool TrySeatLocalPedInVehicle(Ped me, Vehicle targetVeh, VehicleSeat targetSeat)
        {
            if (me == null || !me.Exists() || targetVeh == null || !targetVeh.Exists()) return false;

            try
            {
                targetVeh.LockStatus = VehicleLockStatus.Unlocked;
                Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, targetVeh.Handle, 1);
                Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED_FOR_ALL_PLAYERS, targetVeh.Handle, false);
                Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, targetVeh.Handle, false);

                if (!targetVeh.IsSeatFree(targetSeat) && targetVeh.GetPedOnSeat(targetSeat)?.Handle != me.Handle) return false;
                Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, targetVeh.Handle, (int)targetSeat);

                if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists() && me.CurrentVehicle.Handle == targetVeh.Handle)
                {
                    _hostOriginatedVehHandles.Add(targetVeh.Handle);
                    _buddyProtectedVehHandles.Add(targetVeh.Handle);
                    if (!_isHost)
                    {
                        targetVeh.IsPersistent = true;
                    }
                    return true;
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TrySeatLocalPedInVehicle", coopEx); }
            return false;
        }

        // Called on BUDDY when pressing F8 (or F7 -> Get Co-op Ride / Join Host)
        private void RequestCoopRideOrJoinHost()
        {
            if (!_running) return;
            if (_playTogether.TryRaceRide(PlayTogetherHud.Blocked(API.IsChatFocused || _buddyPlayingCutscene))) return;
            if (_isHost)
            {
                // On Host, F8 spawns a Wingman ride for a Buddy right beside Host!
                StartHostWingmanSpawn(true, 0);
                Notification.PostTicker("~g~Co-op Ride:~w~ Spawning matching Wingman ride for your buddy!", false);
                return;
            }

            Ped me = Game.Player.Character;
            if (WingmanVehicleRuntime.Blocked(me, _buddyPlayingCutscene || _protectedForHostCutscene)) return;

            // 1. Fast local check: if Host's vehicle is already streamed nearby at Host's live position
            //    and has a FREE seat (and Buddy isn't already sitting inside Host's car!), hop straight in!
            Vehicle hostVeh = null;
            bool alreadyInHostVeh = false;

            try
            {
                Ped hp = GetHostRemotePed();
                if (hp != null && hp.Exists() && hp.IsInVehicle() && hp.CurrentVehicle != null && hp.CurrentVehicle.Exists())
                {
                    Vector3 liveHostPos = _lastSeenHostPos.LengthSquared() > 1f ? _lastSeenHostPos : hp.Position;
                    if (hp.CurrentVehicle.Position.DistanceTo(liveHostPos) < 18f)
                    {
                        hostVeh = hp.CurrentVehicle;
                        if (me.IsInVehicle() && me.CurrentVehicle == hostVeh)
                        {
                            alreadyInHostVeh = true;
                        }
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.RequestCoopRideOrJoinHost", coopEx); }

            if (!alreadyInHostVeh && hostVeh != null && hostVeh.Exists())
            {
                VehicleSeat freeSeat;
                if (TryFindFreePassengerSeat(hostVeh, out freeSeat))
                {
                    if (TrySeatLocalPedInVehicle(me, hostVeh, freeSeat))
                    {
                        Notification.PostTicker("~g~Co-op Ride:~w~ Hopped into Host's vehicle!", false);
                        SendTelemetry("BUDDY_FAST_SEAT veh=" + hostVeh.Handle + " seat=" + (int)freeSeat);
                        return;
                    }
                }
            }

            // 2. Ask Host authoritatively (passing our LocalPlayerID so multi-player sessions only seat us!)
            //    - If Host has a free seat (and Buddy isn't already inside Host's car) -> Host tells Buddy to warp right into that free seat!
            //    - If Host's car is FULL (2-seater with NPC, bike, Seashark) OR Buddy is already in Host's car wanting own ride -> Host spawns a matching Wingman vehicle!
            API.SendCustomEvent(EVT_COOP_CMD, "SPAWN_WINGMAN_RIDE", alreadyInHostVeh ? 1 : 0, API.LocalPlayerID);
            Notification.PostTicker("~y~Co-op Ride:~w~ Joining Host / summoning ride...", false);
        }

        private void StartHostWingmanSpawn(bool forceWingman = false, int requesterPlayerId = 0)
        {
            if (!_isHost || !_running) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            if (requesterPlayerId == 0)
                requesterPlayerId = API.Players.Keys.FirstOrDefault(id => id != API.LocalPlayerID);
            if (requesterPlayerId == 0) return;

            Vehicle hostVeh = me.IsInVehicle() ? me.CurrentVehicle : null;
            if (!forceWingman && hostVeh != null && hostVeh.Exists() && TryFindFreePassengerSeat(hostVeh, out var seat))
            {
                if (WingmanVehicleRuntime.Blocked(me, false)) return;
                hostVeh.LockStatus = VehicleLockStatus.Unlocked;
                var synced = _playTogether.VehicleSync.Local(hostVeh);
                if (synced != null) _playTogether.VehicleSync.Publish(synced);
                Vector3 p = hostVeh.Position;
                API.SendCustomEvent(EVT_COOP_CMD, "SEAT_IN_HOST_VEH", synced?.ID ?? 0, (int)seat, p.X, p.Y, p.Z, requesterPlayerId);
                return;
            }

            _playTogether.Wingman.RequestRide(requesterPlayerId, hostVeh, _missionDirector.PreferredWingmanVehicleHash, PlayTogetherHud.Now);
        }

        private void TickHostWingmanSpawn()
        {
            Ped host = Game.Player.Character;
            bool blocked = WingmanVehicleRuntime.Blocked(host, false);
            _playTogether.Wingman.TickHost(host, PlayTogetherHud.Now, blocked, _playTogether.AutoWingmanEnabled && Game.IsMissionActive,
                API.Players.Keys.Where(id => id != API.LocalPlayerID).ToArray(), GetRemotePlayerPed,
                _playTogether.VehicleSync, _playTogether.AuthoredRaceRides, PublishWingmanReady);
            if (!blocked)
                VehicleSeatSwapper.TickAttachedCompanionSeatGuard(
                    true, DateTime.UtcNow, GetRemotePlayerPed, _radioHud.GetVehicleSyncIdForRadio,
                    (sid, seatIdx, vp, reqId) => API.SendCustomEvent(EVT_COOP_CMD, "SEAT_IN_HOST_VEH", sid, seatIdx, vp.X, vp.Y, vp.Z, reqId));
        }

        private void PublishWingmanReady(int peer, int id, Vehicle ride, bool automatic)
        {
            Vector3 p = ride.Position;
            Vector3 raw = ride.Velocity;
            Vec3F v = WingmanVelocityMatchPolicy.ClampVelocity(new Vec3F(raw.X, raw.Y, raw.Z),
                PlayTogetherVehiclePlacement.Medium(ride));
            var ready = new WingmanReadyMessage(id, p.X, p.Y, p.Z, peer, ride.Model.Hash, v.X, v.Y, v.Z,
                Vector3.Dot(new Vector3(v.X, v.Y, v.Z), ride.ForwardVector),
                PlayTogetherVehiclePlacement.IsAirborne(ride), automatic);
            API.SendCustomEvent(EVT_COOP_CMD, ready.Encode());
        }

        private bool IsSpawnedWingmanVehicle(int handle) => _playTogether.ProtectHandle(handle);

        private bool TryRequestWingmanRegroup(Vehicle source, bool knownFull = false)
        {
            if (_isHost || !_running) return false;
            if (source != null && source.Exists() && Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, source.Handle) != 0) return false;
            if (!knownFull && (source == null || !source.Exists() || TryFindFreePassengerSeat(source, out _))) return false;
            if (_buddyPlayingCutscene || _protectedForHostCutscene || CoopSessionBus.IsInsidePersonalProperty) return false;
            if ((DateTime.UtcNow - _buddyRegroupRideRequested).TotalSeconds >= 3)
            {
                _buddyRegroupRideRequested = DateTime.UtcNow;
                API.SendCustomEvent(EVT_COOP_CMD, "SPAWN_WINGMAN_RIDE", 0, API.LocalPlayerID);
            }
            return true;
        }

        private void HandleBuddyWingmanReady(WingmanReadyMessage ready)
        {
            if (_isHost || !_running || ready.Automatic && !_playTogether.AutoWingmanEnabled) return;
            if (_buddyMyWingmanSyncId == ready.SyncId && _buddyWaitWingmanSyncId == 0) return;
            _buddyWaitWingmanSyncId = ready.SyncId;
            _buddyWaitSeatIndex = -1;
            _buddyMyWingmanSyncId = ready.SyncId;
            _buddyWaitWingmanUntil = DateTime.UtcNow.AddSeconds(4.5);
            _buddyWingman = ready;
        }

        private void HandleBuddySeatInHostVeh(int syncId, int seatIdx)
        {
            if (_isHost || !_running) return;
            _playTogether.Wingman.Transit.Finish(false);
            _buddyWaitWingmanSyncId = syncId != 0 ? syncId : -1;
            _buddyWaitSeatIndex = seatIdx >= 0 ? seatIdx : 0;
            _buddyWaitWingmanUntil = DateTime.UtcNow.AddSeconds(4.5);
            if (syncId != 0) _hostOriginatedVehIds.Add(syncId);
        }

        private void TickBuddyWingmanSeat()
        {
            if (_isHost || !_running) return;
            Ped host = GetHostRemotePed();
            Vehicle hostVehicle = host != null && host.Exists() && host.IsInVehicle() ? host.CurrentVehicle : null;
            _playTogether.Wingman.TickPartner(hostVehicle, _playTogether.AuthoredRaceRides, PlayTogetherHud.Now);
            if (_buddyWaitWingmanSyncId == 0) return;
            var transit = _playTogether.Wingman.Transit;
            long now = PlayTogetherHud.Now;
            Ped me = Game.Player.Character;
            bool gameTransition = PlayTogetherHud.TransitionBlocked(wingmanFade: true);
            bool blocked = WingmanVehicleRuntime.Blocked(me, _buddyDowned || _buddyPlayingCutscene ||
                _protectedForHostCutscene || _smoothRegroupPhase != SmoothRegroupPhase.Idle, transit.Active);
            if (DateTime.UtcNow >= _buddyWaitWingmanUntil || transit.Expired(now) || transit.Active && blocked ||
                _buddyWaitSeatIndex < 0 && _buddyWingman.Automatic && !_playTogether.AutoWingmanEnabled)
            {
                transit.Finish(false, fadeIn: !gameTransition);
                _buddyWaitWingmanSyncId = 0;
                return;
            }
            if (blocked || !transit.ReadyToSeat) return;

            var synced = _playTogether.VehicleSync.Find(_buddyWaitWingmanSyncId);
            Vehicle ride = synced?.MainVehicle;
            if (_buddyWaitSeatIndex < 0)
            {
                if (ride == null || !ride.Exists() || _buddyWingman.Model != 0 && ride.Model.Hash != _buddyWingman.Model)
                {
                    if (transit.Active) transit.Stage(_buddyWingman);
                    else transit.Begin(me, _buddyWingman, now);
                    return;
                }
                transit.SetFrozen(false);
                if (!TrySeatLocalPedInVehicle(me, ride, VehicleSeat.Driver))
                {
                    transit.SetFrozen(true);
                    return;
                }
                transit.Finish(true);
                PlayTogetherVehiclePlacement.Start(ride, _buddyWingman.Airborne);
                if (_buddyWingman.Model != 0)
                    PlayTogetherVehiclePlacement.ApplyMotion(ride,
                        new Vec3F(_buddyWingman.VelocityX, _buddyWingman.VelocityY, _buddyWingman.VelocityZ), _buddyWingman.ForwardSpeed);
                _playTogether.Wingman.PartnerSeated(ride, _buddyMyWingmanSyncId, now, _lastHostInMission);
                _playTogether.Wingman.TickPartner(hostVehicle, _playTogether.AuthoredRaceRides, now);
                _buddyWaitWingmanSyncId = 0;
                Notification.PostTicker("~g~Co-op Ride:~w~ Wingman ride ready!", false);
                return;
            }

            if (ride == null || !ride.Exists()) ride = hostVehicle;
            if (ride == null || !ride.Exists()) return;
            var seat = (VehicleSeat)_buddyWaitSeatIndex;
            if (!ride.IsSeatFree(seat) || VehicleSeatSwapper.IsFrontPassengerReservedForAttachedPed(ride))
            {
                if (!TryFindFreePassengerSeat(ride, out seat))
                {
                    _buddyWaitWingmanSyncId = 0;
                    TryRequestWingmanRegroup(ride);
                    return;
                }
            }
            if (TrySeatLocalPedInVehicle(me, ride, seat)) _buddyWaitWingmanSyncId = 0;
        }

        // Two-way Driver/Passenger seat swap (works in 2-seaters & multi-seaters, initiated by either player,
        // while never displacing mission NPC drivers or passengers).
        private void SwapDriverPassengerSeats()
        {
            VehicleSeatSwapper.InitiateLocalSwap(
                GetRemotePlayerPed,
                _radioHud.GetVehicleSyncIdForRadio,
                (vehSyncId, targetSeatForPeer) => API.SendCustomEvent(EVT_COOP_CMD, "TAKE_DRIVER_SEAT", API.LocalPlayerID, vehSyncId, targetSeatForPeer));
        }

        private void HandleTakeDriverSeat(object[] args)
        {
            VehicleSeatSwapper.HandleIncomingSwapCommand(args, GetRemotePlayerPed, _radioHud.GetVehicleSyncIdForRadio);
        }

    }
}
