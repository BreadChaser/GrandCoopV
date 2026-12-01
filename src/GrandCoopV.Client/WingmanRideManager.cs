using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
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
        private struct PendingWingmanReq
        {
            public int RequesterPlayerId;
            public int ModelHash;
            public DateTime RequestedAt;
        }

        private struct WaitingWingmanSync
        {
            public int RequesterPlayerId;
            public Vehicle Veh;
            public DateTime CreatedAt;
        }

        private struct WingmanNoColPair
        {
            public Vehicle WingmanVeh;
            public Vehicle OtherVeh;
            public DateTime Until;
        }

        private readonly Dictionary<int, Vehicle> _activeWingmanVehsByPlayer = new Dictionary<int, Vehicle>();
        private readonly Dictionary<int, int> _activeWingmanSyncIdByPlayer = new Dictionary<int, int>();
        private readonly HashSet<int> _activeWingmanSyncIds = new HashSet<int>();
        private readonly Queue<PendingWingmanReq> _pendingWingmanQueue = new Queue<PendingWingmanReq>();
        private readonly List<WaitingWingmanSync> _waitingWingmanSyncs = new List<WaitingWingmanSync>();
        private readonly List<WingmanNoColPair> _wingmanNoColPairs = new List<WingmanNoColPair>();

        // Buddy-side waiting for Wingman OR Host vehicle to sync & seat
        private int _buddyWaitWingmanSyncId = 0;
        private int _buddyWaitSeatIndex = -1; // -1 = Driver (Wingman), >= 0 = Passenger seat in Host's car
        private Vector3 _buddyWaitWingmanPos = Vector3.Zero;
        private DateTime _buddyWaitWingmanUntil = DateTime.MinValue;
        private bool _buddyWarpedForSeat = false;
        private int _buddyMyWingmanSyncId = 0;

        // Buddy-side minimal Co-op Partner HUD state & smart prompts
        private bool _coopHudEnabled = true;
        private bool _autoFollowHostSwitches = true;
        private bool _lastHostInMission = false;
        private int _lastHostHpPct = 100;
        private int _lastHostArmorVal = 0;
        private Vector3 _lastHostObjPos = Vector3.Zero;
        private bool _lastHostHasObj = false;
        private string _lastHostObjHint = "";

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

        private static bool TryFindFreePassengerSeat(Vehicle v, out VehicleSeat freeSeat)
        {
            freeSeat = VehicleSeat.None;
            if (v == null || !v.Exists()) return false;
            int maxPass = v.PassengerCapacity;
            try
            {
                int modelSeats = Function.Call<int>(Hash.GET_VEHICLE_MODEL_NUMBER_OF_SEATS, v.Model.Hash) - 1;
                if (modelSeats > maxPass) maxPass = modelSeats;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TryFindFreePassengerSeat", coopEx); }
            if (maxPass <= 0) return false;

            for (int i = 0; i < AllPassengerSeats.Length; i++)
            {
                int seatIdx = (int)AllPassengerSeats[i];
                if (seatIdx >= maxPass) continue;
                VehicleSeat seat = AllPassengerSeats[i];
                if (v.IsSeatFree(seat))
                {
                    Ped occ = v.GetPedOnSeat(seat);
                    if (occ == null || !occ.Exists() || occ.IsDead)
                    {
                        freeSeat = seat;
                        return true;
                    }
                }
            }
            return false;
        }

        private bool TrySeatLocalPedInVehicle(Ped me, Vehicle targetVeh, VehicleSeat targetSeat)
        {
            if (me == null || !me.Exists() || targetVeh == null || !targetVeh.Exists()) return false;

            try
            {
                targetVeh.LockStatus = VehicleLockStatus.Unlocked;
                Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, targetVeh.Handle, 1);
                Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED_FOR_ALL_PLAYERS, targetVeh.Handle, false);
                Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, targetVeh.Handle, false);

                if (me.IsInVehicle() && me.CurrentVehicle != targetVeh)
                {
                    me.Task.ClearAllImmediately();
                    me.PositionNoOffset = targetVeh.Position + new Vector3(0f, 0f, 1.8f);
                }
                else if (me.Position.DistanceTo(targetVeh.Position) > 35f)
                {
                    me.PositionNoOffset = targetVeh.Position + new Vector3(0f, 0f, 1.5f);
                }

                if (targetSeat == VehicleSeat.Driver)
                {
                    targetVeh.IsEngineRunning = true;
                }

                me.SetIntoVehicle(targetVeh, targetSeat);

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
            if (_isHost)
            {
                // On Host, F8 spawns a Wingman ride for a Buddy right beside Host!
                StartHostWingmanSpawn(true, 0);
                Notification.PostTicker("~g~Co-op Ride:~w~ Spawning matching Wingman ride for your buddy!", false);
                return;
            }

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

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

        private static int ChooseWingmanModelHash(Vehicle hostVeh)
        {
            if (hostVeh == null || !hostVeh.Exists())
            {
                return unchecked((int)VehicleHash.Buffalo2);
            }

            int h = hostVeh.Model.Hash;
            // Boats / Jet Skis
            if (hostVeh.IsBoat)
            {
                if (h == unchecked((int)VehicleHash.Seashark) ||
                    h == unchecked((int)VehicleHash.Seashark2) ||
                    h == unchecked((int)VehicleHash.Seashark3))
                    return h;
                return unchecked((int)VehicleHash.Dinghy);
            }
            // Helicopters / Planes
            if (hostVeh.IsHelicopter)
            {
                return unchecked((int)VehicleHash.Buzzard2);
            }
            if (hostVeh.IsPlane)
            {
                return unchecked((int)VehicleHash.Stunt);
            }
            // Bikes / ATVs / Bicycles
            if (hostVeh.IsMotorcycle || hostVeh.IsBicycle || hostVeh.IsQuadBike)
            {
                return h;
            }

            // Road vehicles: match Host's vehicle if it's a normal car/SUV/truck/van; fall back to fast Sultan for semis/trailers/heavy trucks
            VehicleClass vc = hostVeh.ClassType;
            if (vc == VehicleClass.Commercial || vc == VehicleClass.Industrial ||
                vc == VehicleClass.Utility || vc == VehicleClass.Trains ||
                vc == VehicleClass.Military || vc == VehicleClass.Service)
            {
                return unchecked((int)VehicleHash.Sultan);
            }
            return h;
        }

        private void StartHostWingmanSpawn(bool forceWingman = false, int requesterPlayerId = 0)
        {
            if (!_isHost || !_running) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            Vehicle hostVeh = me.IsInVehicle() ? me.CurrentVehicle : null;

            // FIRST: If Host is in a vehicle with a FREE passenger/rear/bed seat (and caller didn't force separate Wingman),
            // send Host's vehicle SyncID + exact free seat index + requesterPlayerId so ONLY that Buddy hops straight into Host's car!
            if (!forceWingman && hostVeh != null && hostVeh.Exists())
            {
                VehicleSeat freeSeat;
                if (TryFindFreePassengerSeat(hostVeh, out freeSeat))
                {
                    hostVeh.LockStatus = VehicleLockStatus.Unlocked;
                    Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, hostVeh.Handle, 1);
                    Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED_FOR_ALL_PLAYERS, hostVeh.Handle, false);
                    int hostVehSyncId = 0;
                    if (_getVehicleByHandle != null)
                    {
                        try
                        {
                            SyncedVehicle sv = _getVehicleByHandle.Invoke(null, new object[] { hostVeh.Handle }) as SyncedVehicle;
                            if (sv != null && sv.ID != 0)
                            {
                                ForceSendVehicleFullSyncNow(sv);
                                hostVehSyncId = sv.ID;
                            }
                        }
                        catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.StartHostWingmanSpawn", coopEx); }
                    }
                    Vector3 vp = hostVeh.Position;
                    API.SendCustomEvent(EVT_COOP_CMD, "SEAT_IN_HOST_VEH", hostVehSyncId, (int)freeSeat, vp.X, vp.Y, vp.Z, requesterPlayerId);
                    SendTelemetry("HOST_SEAT_BUDDY req=" + requesterPlayerId + " vehId=" + hostVehSyncId + " seat=" + (int)freeSeat);
                    return;
                }
            }

            int targetHash = ChooseWingmanModelHash(hostVeh);
            // Avoid queuing duplicate pending spawns for the exact same player
            foreach (PendingWingmanReq existing in _pendingWingmanQueue)
            {
                if (existing.RequesterPlayerId == requesterPlayerId)
                {
                    Function.Call(Hash.REQUEST_MODEL, targetHash);
                    return;
                }
            }
            _pendingWingmanQueue.Enqueue(new PendingWingmanReq
            {
                RequesterPlayerId = requesterPlayerId,
                ModelHash = targetHash,
                RequestedAt = DateTime.UtcNow
            });
            Function.Call(Hash.REQUEST_MODEL, targetHash);
        }

        private void TickHostWingmanSpawn()
        {
            if (!_isHost || !_running) return;
            DateTime now = DateTime.UtcNow;

            for (int i = _wingmanNoColPairs.Count - 1; i >= 0; i--)
            {
                WingmanNoColPair pair = _wingmanNoColPairs[i];
                if (now >= pair.Until || pair.WingmanVeh == null || !pair.WingmanVeh.Exists() ||
                    pair.OtherVeh == null || !pair.OtherVeh.Exists())
                {
                    _wingmanNoColPairs.RemoveAt(i);
                    continue;
                }
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, pair.WingmanVeh.Handle, pair.OtherVeh.Handle, false);
            }

            TrySpawnNextQueuedWingman(now);
            FlushWaitingWingmanSyncs(now);
        }

        private bool IsSpawnedWingmanVehicle(int handle)
        {
            foreach (Vehicle v in _activeWingmanVehsByPlayer.Values)
            {
                if (v != null && v.Handle == handle) return true;
            }
            return false;
        }

        private void CleanupPreviousWingmanVehicle(int requesterId)
        {
            Vehicle prevVeh;
            if (!_activeWingmanVehsByPlayer.TryGetValue(requesterId, out prevVeh)) return;

            bool deletedPrev = false;
            if (prevVeh != null && prevVeh.Exists())
            {
                try
                {
                    if (prevVeh.Occupants == null || prevVeh.Occupants.Length == 0)
                    {
                        Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, prevVeh.Handle, true, true);
                        prevVeh.Delete();
                        deletedPrev = true;
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.CleanupPreviousWingmanVehicle", coopEx); }
            }
            else
            {
                deletedPrev = true;
            }
            _activeWingmanVehsByPlayer.Remove(requesterId);
            int oldSyncId;
            if (deletedPrev && _activeWingmanSyncIdByPlayer.TryGetValue(requesterId, out oldSyncId))
            {
                _activeWingmanSyncIds.Remove(oldSyncId);
                _activeWingmanSyncIdByPlayer.Remove(requesterId);
            }
        }

        private void TrySpawnNextQueuedWingman(DateTime now)
        {
            if (_pendingWingmanQueue.Count == 0) return;

            PendingWingmanReq req = _pendingWingmanQueue.Peek();
            if ((now - req.RequestedAt).TotalSeconds > 4.0)
            {
                _pendingWingmanQueue.Dequeue();
                return;
            }
            if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, req.ModelHash)) return;

            _pendingWingmanQueue.Dequeue();
            int modelHash = req.ModelHash;
            int requesterId = req.RequesterPlayerId;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            CleanupPreviousWingmanVehicle(requesterId);

            Vehicle hostVeh = me.IsInVehicle() ? me.CurrentVehicle : null;
            Vector3 basePos = hostVeh != null && hostVeh.Exists() ? hostVeh.Position : me.Position;
            Vector3 fwd = hostVeh != null && hostVeh.Exists() ? hostVeh.ForwardVector : me.ForwardVector;
            Vector3 right = hostVeh != null && hostVeh.Exists() ? hostVeh.RightVector : me.RightVector;
            float heading = hostVeh != null && hostVeh.Exists() ? hostVeh.Heading : me.Heading;

            bool isAir = hostVeh != null && (hostVeh.IsHelicopter || hostVeh.IsPlane);
            bool isBoat = hostVeh != null && hostVeh.IsBoat;
            int slot = _activeWingmanVehsByPlayer.Count;
            float sideSign = (slot % 2 == 0) ? 1f : -1f;
            float extraRear = (slot / 2) * 5.5f;

            Vector3 spawnPos;
            if (isAir)
            {
                spawnPos = basePos + right * (14f * sideSign) - fwd * extraRear + new Vector3(0, 0, 3f);
            }
            else if (isBoat)
            {
                spawnPos = basePos - fwd * (7f + extraRear) + right * (6f * sideSign);
            }
            else
            {
                spawnPos = basePos - fwd * (8.5f + extraRear) + right * (3.5f * sideSign) + new Vector3(0, 0, 0.5f);
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    Vehicle[] blockers = World.GetNearbyVehicles(spawnPos, 3.5f);
                    if (blockers == null || blockers.Length == 0) break;
                    spawnPos = spawnPos - fwd * 4.5f + right * (2.0f * sideSign);
                }
                float gz = World.GetGroundHeight(new Vector2(spawnPos.X, spawnPos.Y));
                if (gz > -100f && Math.Abs(gz - basePos.Z) < 12f)
                {
                    spawnPos.Z = gz + 0.4f;
                }
            }

            Vehicle v = World.CreateVehicle(new Model(modelHash), spawnPos, heading);
            Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, modelHash);
            if (v == null || !v.Exists()) return;

            ConfigureSpawnedWingmanVehicle(v, hostVeh, isAir, isBoat, now);
            _activeWingmanVehsByPlayer[requesterId] = v;
            _waitingWingmanSyncs.Add(new WaitingWingmanSync { RequesterPlayerId = requesterId, Veh = v, CreatedAt = now });
        }

        private void ConfigureSpawnedWingmanVehicle(Vehicle v, Vehicle hostVeh, bool isAir, bool isBoat, DateTime now)
        {
            v.LockStatus = VehicleLockStatus.Unlocked;
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, v.Handle, 1);
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED_FOR_ALL_PLAYERS, v.Handle, false);
            v.IsEngineRunning = true;
            v.IsPersistent = true;
            if (!isAir && !isBoat)
            {
                try { v.PlaceOnGround(); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ConfigureSpawnedWingmanVehicle.PlaceOnGround", coopEx); }
            }

            try
            {
                Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, v.Handle, 18, true);
                int engMax = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, 11);
                if (engMax > 0) Function.Call(Hash.SET_VEHICLE_MOD, v.Handle, 11, engMax - 1, false);
                int brkMax = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, 12);
                if (brkMax > 0) Function.Call(Hash.SET_VEHICLE_MOD, v.Handle, 12, brkMax - 1, false);
                int trnMax = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, 13);
                if (trnMax > 0) Function.Call(Hash.SET_VEHICLE_MOD, v.Handle, 13, trnMax - 1, false);
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ConfigureSpawnedWingmanVehicle.UpgradeMods", coopEx); }

            if (hostVeh != null && hostVeh.Exists())
            {
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, v.Handle, hostVeh.Handle, false);
                _wingmanNoColPairs.Add(new WingmanNoColPair { WingmanVeh = v, OtherVeh = hostVeh, Until = now.AddSeconds(3.5) });
                v.Velocity = Vector3.Zero;
            }
        }

        private void FlushWaitingWingmanSyncs(DateTime now)
        {
            for (int i = _waitingWingmanSyncs.Count - 1; i >= 0; i--)
            {
                WaitingWingmanSync entry = _waitingWingmanSyncs[i];
                if (entry.Veh == null || !entry.Veh.Exists() || (now - entry.CreatedAt).TotalSeconds > 3.5)
                {
                    _waitingWingmanSyncs.RemoveAt(i);
                    continue;
                }

                if (_getVehicleByHandle == null) continue;
                try
                {
                    SyncedVehicle sv = _getVehicleByHandle.Invoke(null, new object[] { entry.Veh.Handle }) as SyncedVehicle;
                    if (sv != null && sv.ID != 0)
                    {
                        ForceSendVehicleFullSyncNow(sv);
                        _activeWingmanSyncIds.Add(sv.ID);
                        _activeWingmanSyncIdByPlayer[entry.RequesterPlayerId] = sv.ID;
                        Vector3 vp = entry.Veh.Position;
                        API.SendCustomEvent(EVT_COOP_CMD, "WINGMAN_READY", sv.ID, vp.X, vp.Y, vp.Z, entry.RequesterPlayerId);
                        SendTelemetry("WINGMAN_SPAWNED req=" + entry.RequesterPlayerId + " id=" + sv.ID + " model=" + entry.Veh.Model.Hash);
                        _waitingWingmanSyncs.RemoveAt(i);
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.FlushWaitingWingmanSyncs", coopEx); }
            }
        }

        private void HandleBuddyWingmanReady(int syncId, Vector3 pos)
        {
            if (_isHost || !_running) return;
            _buddyWaitWingmanSyncId = syncId;
            _buddyWaitSeatIndex = -1; // Driver seat of Wingman ride
            _buddyMyWingmanSyncId = syncId;
            _buddyWaitWingmanPos = pos;
            _buddyWarpedForSeat = false;
            _buddyWaitWingmanUntil = DateTime.UtcNow.AddSeconds(4.5);
            _hostOriginatedVehIds.Add(syncId);
        }

        private void HandleBuddySeatInHostVeh(int syncId, int seatIdx, Vector3 pos)
        {
            if (_isHost || !_running) return;
            _buddyWaitWingmanSyncId = syncId != 0 ? syncId : -1;
            _buddyWaitSeatIndex = seatIdx >= 0 ? seatIdx : 0;
            _buddyWaitWingmanPos = pos;
            _buddyWarpedForSeat = false;
            _buddyWaitWingmanUntil = DateTime.UtcNow.AddSeconds(4.5);
            if (syncId != 0) _hostOriginatedVehIds.Add(syncId);
        }

        private void TickBuddyWingmanSeat()
        {
            if (_isHost || !_running || _buddyWaitWingmanSyncId == 0) return;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead)
            {
                _buddyWaitWingmanSyncId = 0;
                return;
            }

            // Track live Host position when trying to hop into Host's moving vehicle
            Vector3 targetPos = _buddyWaitWingmanPos;
            if (_buddyWaitSeatIndex >= 0 && _lastSeenHostPos.LengthSquared() > 1f)
            {
                targetPos = _lastSeenHostPos;
            }

            // If we're far away from the target vehicle (>45m), warp close once so RAGECOOP streams it in right away!
            if (!_buddyWarpedForSeat && targetPos.Length() > 1f &&
                me.Position.DistanceTo(targetPos) > 45f)
            {
                _buddyWarpedForSeat = true;
                if (me.IsInVehicle()) me.Task.ClearAllImmediately();
                me.PositionNoOffset = targetPos + new Vector3(0, 0, 1.8f);
            }

            Vehicle found = null;
            if (_buddyWaitWingmanSyncId != -1 && _vehsByIdField != null)
            {
                try
                {
                    Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                    if (dv != null && dv.ContainsKey(_buddyWaitWingmanSyncId))
                    {
                        SyncedVehicle sv = dv[_buddyWaitWingmanSyncId];
                        if (sv != null && sv.MainVehicle != null && sv.MainVehicle.Exists())
                        {
                            found = sv.MainVehicle;
                        }
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TickBuddyWingmanSeat.LookupVehById", coopEx); }
            }

            // Fallback lookup by Host's remote ped vehicle when seating into Host's car
            if (found == null && _buddyWaitSeatIndex >= 0)
            {
                try
                {
                    Ped hp = GetHostRemotePed();
                    if (hp != null && hp.Exists() && hp.IsInVehicle() && hp.CurrentVehicle != null && hp.CurrentVehicle.Exists())
                    {
                        found = hp.CurrentVehicle;
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TickBuddyWingmanSeat.SeatIntoWingman", coopEx); }
            }

            if (found != null && found.Exists())
            {
                if (_buddyWaitSeatIndex >= 0)
                {
                    VehicleSeat targetSeat = (VehicleSeat)_buddyWaitSeatIndex;
                    bool seatAvailable = found.IsSeatFree(targetSeat);
                    if (!seatAvailable)
                    {
                        VehicleSeat alt;
                        if (TryFindFreePassengerSeat(found, out alt))
                        {
                            targetSeat = alt;
                            seatAvailable = true;
                        }
                    }
                    if (seatAvailable && TrySeatLocalPedInVehicle(me, found, targetSeat))
                    {
                        _buddyWaitWingmanSyncId = 0;
                        Notification.PostTicker("~g~Co-op Ride:~w~ Hopped into Host's vehicle!", false);
                        SendTelemetry("BUDDY_SEATED_HOST veh=" + found.Handle + " seat=" + (int)targetSeat);
                        return;
                    }
                }
                else
                {
                    if (TrySeatLocalPedInVehicle(me, found, VehicleSeat.Driver))
                    {
                        _buddyWaitWingmanSyncId = 0;
                        Notification.PostTicker("~g~Co-op Ride:~w~ Wingman ride ready — roll out!", false);
                        SendTelemetry("BUDDY_SEATED_WINGMAN veh=" + found.Handle + " id=" + _buddyMyWingmanSyncId);
                        return;
                    }
                }
            }

            // Fallback after 4.5s if SyncID wasn't matched: warp near target point and grab seat
            if (DateTime.UtcNow >= _buddyWaitWingmanUntil)
            {
                Vector3 p = targetPos;
                int seatWanted = _buddyWaitSeatIndex;
                _buddyWaitWingmanSyncId = 0;
                if (p.Length() > 1f)
                {
                    if (me.IsInVehicle()) me.Task.ClearAllImmediately();
                    me.PositionNoOffset = p + new Vector3(0, 0, 1.2f);
                    Vehicle[] near = World.GetNearbyVehicles(p, 18f);
                    for (int i = 0; i < near.Length; i++)
                    {
                        if (near[i] == null || !near[i].Exists()) continue;
                        if (seatWanted >= 0)
                        {
                            VehicleSeat alt;
                            if (TryFindFreePassengerSeat(near[i], out alt) && TrySeatLocalPedInVehicle(me, near[i], alt))
                            {
                                Notification.PostTicker("~g~Co-op Ride:~w~ Hopped into Host's vehicle!", false);
                                break;
                            }
                        }
                        else if (near[i].IsSeatFree(VehicleSeat.Driver) && TrySeatLocalPedInVehicle(me, near[i], VehicleSeat.Driver))
                        {
                            Notification.PostTicker("~g~Co-op Ride:~w~ Warped into Wingman vehicle!", false);
                            break;
                        }
                    }
                }
            }
        }

        // Swap Driver/Passenger seats (ONLY when a free seat exists so we NEVER kick out a mission NPC!)
        private void SwapDriverPassengerSeats()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle())
            {
                Notification.PostTicker("~y~Co-op:~w~ Get in a vehicle first to swap seats!", false);
                return;
            }

            Vehicle v = me.CurrentVehicle;
            if (v == null || !v.Exists()) return;

            if (v.Driver == me)
            {
                VehicleSeat freeSeat;
                if (!TryFindFreePassengerSeat(v, out freeSeat))
                {
                    Notification.PostTicker("~y~Co-op:~w~ No free passenger seat (NPC is riding shotgun). Use ~g~F8~w~ for a Wingman car!", false);
                    return;
                }
                me.SetIntoVehicle(v, freeSeat);
                API.SendCustomEvent(EVT_COOP_CMD, "TAKE_DRIVER_SEAT", API.LocalPlayerID);
                Notification.PostTicker("~g~Co-op:~w~ Moved to passenger seat — your buddy can drive!", false);
            }
            else if (v.IsSeatFree(VehicleSeat.Driver))
            {
                me.SetIntoVehicle(v, VehicleSeat.Driver);
                Notification.PostTicker("~g~Co-op:~w~ Moved into driver's seat!", false);
            }
            else
            {
                Notification.PostTicker("~y~Co-op:~w~ Driver's seat is occupied — ask driver to swap first!", false);
            }
        }

        private void HandleTakeDriverSeat()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists() &&
                me.CurrentVehicle.IsSeatFree(VehicleSeat.Driver))
            {
                me.SetIntoVehicle(me.CurrentVehicle, VehicleSeat.Driver);
                Notification.PostTicker("~g~Co-op:~w~ You're driving the mission vehicle now!", false);
            }
        }

    }
}
