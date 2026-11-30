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

namespace StoryCoopSync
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
            try
            {
                if (!visible && _nametagsHiddenForCutscene) return;
                if (visible && !_nametagsHiddenForCutscene) return;

                Assembly asm = typeof(SyncedPed).Assembly;
                Type mainType = asm.GetType("RageCoop.Client.Main");
                if (mainType != null)
                {
                    FieldInfo sf = mainType.GetField("Settings", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                                ?? mainType.GetField("Settings", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (sf != null)
                    {
                        object settings = sf.GetValue(null);
                        if (settings != null)
                        {
                            PropertyInfo prop = settings.GetType().GetProperty("ShowPlayerNameTag", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            if (prop != null && prop.CanWrite)
                            {
                                if (!visible)
                                {
                                    object cur = prop.GetValue(settings, null);
                                    _savedShowNameTag = (cur is bool) ? (bool)cur : true;
                                    prop.SetValue(settings, false, null);
                                }
                                else
                                {
                                    prop.SetValue(settings, _savedShowNameTag, null);
                                }
                            }
                        }
                    }
                }

                // Also toggle DisplayNameTag on API.Config (static class) and per-player SyncedPed if present
                try
                {
                    Type cfgType = typeof(API.Config);
                    PropertyInfo cfgProp = cfgType.GetProperty("ShowPlayerNameTag", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                                        ?? cfgType.GetProperty("DisplayNameTag", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (cfgProp != null && cfgProp.CanWrite)
                    {
                        cfgProp.SetValue(null, visible ? _savedShowNameTag : false, null);
                    }
                }
                catch { }

                try
                {
                    Dictionary<int, RageCoop.Client.Player> players = API.Players;
                    if (players != null)
                    {
                        foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                        {
                            RageCoop.Client.Player pl = kv.Value;
                            if (pl == null) continue;
                            PropertyInfo pProp = pl.GetType().GetProperty("DisplayNameTag", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            if (pProp != null && pProp.CanWrite) pProp.SetValue(pl, visible, null);

                            if (pl.Character != null)
                            {
                                PropertyInfo cProp = pl.Character.GetType().GetProperty("DisplayNameTag", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                if (cProp != null && cProp.CanWrite) cProp.SetValue(pl.Character, visible, null);
                                FieldInfo cField = pl.Character.GetType().GetField("_showNametag", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                if (cField != null) cField.SetValue(pl.Character, visible);
                            }
                        }
                    }
                }
                catch { }

                _nametagsHiddenForCutscene = !visible;
            }
            catch { }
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
        private int _lastFullVehPromptHandle = 0;
        private DateTime _lastFullVehPromptAt = DateTime.MinValue;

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
            catch { }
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
            catch { }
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
            catch { }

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
                        catch { }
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

            // Keep temporary no-collision active between Host's vehicle and fresh Wingman rides for 3s so they never bump Host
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

            // Stage 1: Wait for next requested vehicle model to stream in (non-blocking)
            if (_pendingWingmanQueue.Count > 0)
            {
                PendingWingmanReq req = _pendingWingmanQueue.Peek();
                if ((now - req.RequestedAt).TotalSeconds > 4.0)
                {
                    _pendingWingmanQueue.Dequeue();
                }
                else if (Function.Call<bool>(Hash.HAS_MODEL_LOADED, req.ModelHash))
                {
                    _pendingWingmanQueue.Dequeue();
                    int modelHash = req.ModelHash;
                    int requesterId = req.RequesterPlayerId;

                    Ped me = Game.Player.Character;
                    if (me != null && me.Exists())
                    {
                        // Clean up ONLY this requesting player's previous Wingman vehicle if unoccupied (never despawn other players' rides!)
                        Vehicle prevVeh;
                        if (_activeWingmanVehsByPlayer.TryGetValue(requesterId, out prevVeh))
                        {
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
                                catch { }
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

                        Vehicle hostVeh = me.IsInVehicle() ? me.CurrentVehicle : null;
                        Vector3 basePos = hostVeh != null && hostVeh.Exists() ? hostVeh.Position : me.Position;
                        Vector3 fwd = hostVeh != null && hostVeh.Exists() ? hostVeh.ForwardVector : me.ForwardVector;
                        Vector3 right = hostVeh != null && hostVeh.Exists() ? hostVeh.RightVector : me.RightVector;
                        float heading = hostVeh != null && hostVeh.Exists() ? hostVeh.Heading : me.Heading;

                        bool isAir = hostVeh != null && (hostVeh.IsHelicopter || hostVeh.IsPlane);
                        bool isBoat = hostVeh != null && hostVeh.IsBoat;

                        // Slight lateral/rear stagger by active count so simultaneous 3-4 player Wingman spawns never overlap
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
                            // Ensure >3.5m clearance from ANY existing vehicle so RageCoop's 2m CreateVehicle overlap check never drops it!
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

                        if (v != null && v.Exists())
                        {
                            v.LockStatus = VehicleLockStatus.Unlocked;
                            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, v.Handle, 1);
                            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED_FOR_ALL_PLAYERS, v.Handle, false);
                            v.IsEngineRunning = true;
                            v.IsPersistent = true;
                            if (!isAir && !isBoat)
                            {
                                try { v.PlaceOnGround(); } catch { }
                            }

                            // Give the Wingman car turbo & performance mods so Buddy can always keep up in chases!
                            try
                            {
                                Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                                Function.Call(Hash.TOGGLE_VEHICLE_MOD, v.Handle, 18, true); // Turbo
                                int engMax = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, 11);
                                if (engMax > 0) Function.Call(Hash.SET_VEHICLE_MOD, v.Handle, 11, engMax - 1, false);
                                int brkMax = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, 12);
                                if (brkMax > 0) Function.Call(Hash.SET_VEHICLE_MOD, v.Handle, 12, brkMax - 1, false);
                                int trnMax = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, 13);
                                if (trnMax > 0) Function.Call(Hash.SET_VEHICLE_MOD, v.Handle, 13, trnMax - 1, false);
                            }
                            catch { }

                            if (hostVeh != null && hostVeh.Exists())
                            {
                                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, v.Handle, hostVeh.Handle, false);
                                _wingmanNoColPairs.Add(new WingmanNoColPair
                                {
                                    WingmanVeh = v,
                                    OtherVeh = hostVeh,
                                    Until = now.AddSeconds(3.5)
                                });
                                // Keep driverless Wingman stationary/gentle until Buddy warps in — never launch unmanned car at 50 MPH!
                                v.Velocity = Vector3.Zero;
                            }

                            _activeWingmanVehsByPlayer[requesterId] = v;
                            _waitingWingmanSyncs.Add(new WaitingWingmanSync
                            {
                                RequesterPlayerId = requesterId,
                                Veh = v,
                                CreatedAt = now
                            });
                        }
                    }
                }
            }

            // Stage 2: Once RAGECOOP registers each Wingman vehicle in EntityPool, push immediate full sync & notify Buddy!
            for (int i = _waitingWingmanSyncs.Count - 1; i >= 0; i--)
            {
                WaitingWingmanSync entry = _waitingWingmanSyncs[i];
                if (entry.Veh == null || !entry.Veh.Exists() || (now - entry.CreatedAt).TotalSeconds > 3.5)
                {
                    _waitingWingmanSyncs.RemoveAt(i);
                    continue;
                }

                if (_getVehicleByHandle != null)
                {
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
                    catch { }
                }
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
                catch { }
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
                catch { }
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

        // ============================================================
        // 3. FULL-VEHICLE F8 WINGMAN HELP TOAST (ONCE PER VEHICLE ENTRY)
        // ============================================================
        private void CheckPartnerFullVehiclePrompt()
        {
            if (_isHost || !_running || _buddyPlayingCutscene || _menuOpen) return;
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE)) return;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            Ped hp = GetHostRemotePed();
            if (hp == null || !hp.Exists() || !hp.IsInVehicle())
            {
                _lastFullVehPromptHandle = 0;
                return;
            }

            Vehicle hostVeh = hp.CurrentVehicle;
            if (hostVeh == null || !hostVeh.Exists())
            {
                _lastFullVehPromptHandle = 0;
                return;
            }

            // Only prompt when Partner is on foot and Host is actively driving within 35m
            if (me.IsInVehicle()) return;
            if (hostVeh.Driver != hp) return;
            if (me.Position.DistanceTo(hostVeh.Position) > 35f) return;

            if (hostVeh.Handle == _lastFullVehPromptHandle) return;

            VehicleSeat freeSeat;
            if (TryFindFreePassengerSeat(hostVeh, out freeSeat)) return;

            DateTime now = DateTime.UtcNow;
            if ((now - _lastFullVehPromptAt).TotalSeconds < 8.0) return;

            _lastFullVehPromptHandle = hostVeh.Handle;
            _lastFullVehPromptAt = now;

            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, "Host's vehicle is full — press F8 for a synced Wingman ride");
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, true, 5500);
        }

        // ============================================================
        // 4. MINIMAL CO-OP PARTNER HUD ON BUDDY DURING MISSIONS
        // ============================================================
        private void DrawBuddyMissionHud()
        {
            if (_isHost || !_running || !_coopHudEnabled || !_lastHostInMission) return;
            if (_menuOpen || _buddyPlayingCutscene || Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE)) return;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            string objStr = "";
            if (_lastHostHasObj && _lastHostObjPos.Length() > 1f)
            {
                int dist = (int)me.Position.DistanceTo(_lastHostObjPos);
                if (!string.IsNullOrEmpty(_lastHostObjHint))
                {
                    objStr = "  |  ~y~" + _lastHostObjHint + "~w~ (" + dist + "m)";
                }
                else
                {
                    objStr = "  |  ~y~Obj:~w~ " + dist + "m";
                }
            }
            else if (!string.IsNullOrEmpty(_lastHostObjHint))
            {
                objStr = "  |  ~y~" + _lastHostObjHint + "~w~";
            }

            string hostHpCol = _lastHostHpPct > 50 ? "~g~" : (_lastHostHpPct > 25 ? "~y~" : "~r~");
            string armStr = _lastHostArmorVal > 0 ? (" ~b~+" + _lastHostArmorVal + "~w~") : "";
            string text = "~g~CO-OP~w~  Host: " + hostHpCol + _lastHostHpPct + "%~w~" + armStr + objStr + "  |  ~y~F8~w~ Ride";

            // Subtle compact pill at top-center so it never overlaps minimap or subtitles
            float x = 0.50f;
            float y = 0.012f;
            float w = !string.IsNullOrEmpty(_lastHostObjHint) ? 0.44f : 0.34f;
            float h = 0.026f;

            Function.Call(Hash.DRAW_RECT, x, y + h * 0.5f, w, h, 10, 14, 22, 165);
            Function.Call(Hash.SET_TEXT_FONT, 0);
            Function.Call(Hash.SET_TEXT_SCALE, 0.28f, 0.28f);
            Function.Call(Hash.SET_TEXT_COLOUR, 240, 244, 250, 240);
            Function.Call(Hash.SET_TEXT_CENTRE, true);
            Function.Call(Hash.SET_TEXT_OUTLINE);
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, text);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y + 0.003f);
        }

        // ============================================================
        // 5. SYNCED CAR RADIO + PASSENGER RADIO CONTROL (HOST & PARTNER)
        // ============================================================
        private static readonly string[] CycleRadioStations = new string[]
        {
            "OFF",
            "RADIO_01_CLASS_ROCK",
            "RADIO_02_POP",
            "RADIO_03_HIPHOP_NEW",
            "RADIO_04_PUNK",
            "RADIO_05_TALK_01",
            "RADIO_06_COUNTRY",
            "RADIO_07_DANCE_01",
            "RADIO_08_MEXICAN",
            "RADIO_09_HIPHOP_OLD",
            "RADIO_11_TALK_02",
            "RADIO_12_REGGAE",
            "RADIO_13_JAZZ",
            "RADIO_14_DANCE_02",
            "RADIO_15_MOTOWN",
            "RADIO_16_SILVERLAKE",
            "RADIO_17_FUNK",
            "RADIO_18_90S_ROCK",
            "RADIO_20_THELAB",
            "RADIO_21_DLC_XM17",
            "RADIO_22_DLC_BATTLE_MIX1_RADIO",
            "RADIO_23_DLC_XM19_RADIO"
        };

        private static readonly Dictionary<string, string> RadioDisplayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "OFF", "Radio Off" },
            { "RADIO_01_CLASS_ROCK", "Los Santos Rock Radio" },
            { "RADIO_02_POP", "Non-Stop-Pop FM" },
            { "RADIO_03_HIPHOP_NEW", "Radio Los Santos" },
            { "RADIO_04_PUNK", "Channel X" },
            { "RADIO_05_TALK_01", "West Coast Talk Radio" },
            { "RADIO_06_COUNTRY", "Rebel Radio" },
            { "RADIO_07_DANCE_01", "Soulwax FM" },
            { "RADIO_08_MEXICAN", "East Los FM" },
            { "RADIO_09_HIPHOP_OLD", "West Coast Classics" },
            { "RADIO_11_TALK_02", "Blaine County Radio" },
            { "RADIO_12_REGGAE", "Blue Ark" },
            { "RADIO_13_JAZZ", "Worldwide FM" },
            { "RADIO_14_DANCE_02", "FlyLo FM" },
            { "RADIO_15_MOTOWN", "The Lowdown 91.1" },
            { "RADIO_16_SILVERLAKE", "Radio Mirror Park" },
            { "RADIO_17_FUNK", "Space 103.2" },
            { "RADIO_18_90S_ROCK", "Vinewood Boulevard Radio" },
            { "RADIO_19_USER", "Self Radio" },
            { "RADIO_20_THELAB", "The Lab" },
            { "RADIO_21_DLC_XM17", "Blonded Los Santos 97.8" },
            { "RADIO_22_DLC_BATTLE_MIX1_RADIO", "Los Santos Underground Radio" },
            { "RADIO_23_DLC_XM19_RADIO", "iFruit Radio" },
            { "RADIO_27_DLC_PRHEI4", "Still Slipping Los Santos" },
            { "RADIO_34_DLC_HEI4_KULT", "Kult FM" },
            { "RADIO_35_DLC_HEI4_MLR", "The Music Locker" },
            { "RADIO_36_AUDIOPLAYER", "Media Player" },
            { "RADIO_37_MOTOMAMI", "MOTOMAMI Los Santos" }
        };

        private int _lastRadioVehHandle = 0;
        private DateTime _radioVehEnteredAt = DateTime.MinValue;
        private string _lastObservedRadioStation = "";
        private DateTime _suppressRadioSendUntil = DateTime.MinValue;
        private int _lockedRadioVehHandle = 0;
        private string _lockedRadioStation = "";
        private DateTime _lockedRadioUntil = DateTime.MinValue;
        private DateTime _lastLockedRadioApply = DateTime.MinValue;
        private DateTime _lastDriverEntryBroadcastAt = DateTime.MinValue;
        private bool _pendingDriverEntryBroadcast = false;

        // Passenger radio stepping fallback (GTA V ignores native radio controls when a remote/NPC ped drives)
        private int _pendingPassRadioStepDir = 0;
        private DateTime _pendingPassRadioCheckAt = DateTime.MinValue;
        private string _pendingPassRadioBefore = "";
        private DateTime _passWheelDownAt = DateTime.MinValue;
        private string _passWheelBefore = "";
        private bool _passWheelWasHeld = false;

        private static string NormalizeRadioStationName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Equals("OFF", StringComparison.OrdinalIgnoreCase))
                return "OFF";
            return raw.Trim();
        }

        private static string GetFriendlyRadioName(string station)
        {
            string norm = NormalizeRadioStationName(station);
            string friendly;
            if (RadioDisplayNames.TryGetValue(norm, out friendly)) return friendly;
            return norm;
        }

        private static string GetLocalRadioStationName()
        {
            try
            {
                string raw = Function.Call<string>(Hash.GET_PLAYER_RADIO_STATION_NAME);
                return NormalizeRadioStationName(raw);
            }
            catch
            {
                return "OFF";
            }
        }

        private int GetVehicleSyncIdForRadio(Vehicle v)
        {
            if (v == null || !v.Exists() || _getVehicleByHandle == null) return 0;
            try
            {
                SyncedVehicle sv = _getVehicleByHandle.Invoke(null, new object[] { v.Handle }) as SyncedVehicle;
                if (sv != null) return sv.ID;
            }
            catch { }
            return 0;
        }

        private bool VehicleHasAnotherRemotePlayer(Vehicle v)
        {
            if (v == null || !v.Exists()) return false;
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players == null) return false;
                foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                {
                    if (kv.Key == API.LocalPlayerID) continue;
                    Ped rp = GetRemotePlayerPed(kv.Key);
                    if (rp == null || !rp.Exists()) continue;
                    if (rp.IsInVehicle() && rp.CurrentVehicle != null && rp.CurrentVehicle.Exists() &&
                        rp.CurrentVehicle.Handle == v.Handle)
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static void ApplyRadioStationToVehicle(Vehicle v, string stationName)
        {
            if (v == null || !v.Exists()) return;
            string norm = NormalizeRadioStationName(stationName);
            try
            {
                Function.Call(Hash.SET_USER_RADIO_CONTROL_ENABLED, true);
                Function.Call(Hash.SET_VEHICLE_RADIO_ENABLED, v.Handle, true);
                Function.Call(Hash.SET_VEH_RADIO_STATION, v.Handle, norm);
                Function.Call(Hash.SET_RADIO_TO_STATION_NAME, norm);
            }
            catch { }
        }

        private void BroadcastVehicleRadioStation(Vehicle v, string stationName)
        {
            if (v == null || !v.Exists() || !_running || !API.IsOnServer) return;
            string norm = NormalizeRadioStationName(stationName);
            int syncId = GetVehicleSyncIdForRadio(v);
            Vector3 p = v.Position;
            API.SendCustomEvent(EVT_COOP_CMD, "RADIO_SYNC", API.LocalPlayerID, syncId, v.Model.Hash, p.X, p.Y, p.Z, norm);
        }

        private static string StepRadioStation(string current, int delta)
        {
            string norm = NormalizeRadioStationName(current);
            int idx = 0;
            for (int i = 0; i < CycleRadioStations.Length; i++)
            {
                if (CycleRadioStations[i].Equals(norm, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            int next = (idx + delta) % CycleRadioStations.Length;
            if (next < 0) next += CycleRadioStations.Length;
            return CycleRadioStations[next];
        }

        private bool IsMatchingRadioVehicle(Vehicle myVeh, int senderId, int vehSyncId, int vehModelHash, Vector3 vehPos)
        {
            if (myVeh == null || !myVeh.Exists()) return false;
            if (vehSyncId != 0)
            {
                int mySyncId = GetVehicleSyncIdForRadio(myVeh);
                if (mySyncId != 0 && mySyncId == vehSyncId) return true;
            }
            if (senderId != 0)
            {
                Ped sp = GetRemotePlayerPed(senderId);
                if (sp != null && sp.Exists() && sp.IsInVehicle() && sp.CurrentVehicle != null &&
                    sp.CurrentVehicle.Exists() && sp.CurrentVehicle.Handle == myVeh.Handle)
                {
                    return true;
                }
            }
            if (vehModelHash != 0 && myVeh.Model.Hash == vehModelHash && vehPos.LengthSquared() > 1f &&
                myVeh.Position.DistanceTo(vehPos) < 16f)
            {
                return true;
            }
            return false;
        }

        private int _lastRadioTickerHandle = 0;

        private void ShowRadioTicker(string stationName)
        {
            try
            {
                if (_lastRadioTickerHandle != 0)
                {
                    Function.Call(Hash.THEFEED_REMOVE_ITEM, _lastRadioTickerHandle);
                    _lastRadioTickerHandle = 0;
                }
                FeedPost post = Notification.PostTicker("~y~Radio:~w~ " + GetFriendlyRadioName(stationName), false);
                if (post != null) _lastRadioTickerHandle = post.Handle;
            }
            catch { }
        }

        private void HandleRadioSyncReceived(int senderId, int vehSyncId, int vehModelHash, Vector3 vehPos, string stationName)
        {
            if (!_running || senderId == API.LocalPlayerID) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle()) return;
            Vehicle myVeh = me.CurrentVehicle;
            if (!IsMatchingRadioVehicle(myVeh, senderId, vehSyncId, vehModelHash, vehPos)) return;

            string norm = NormalizeRadioStationName(stationName);
            string prev = GetLocalRadioStationName();
            DateTime now = DateTime.UtcNow;

            _suppressRadioSendUntil = now.AddMilliseconds(1800);
            _lastObservedRadioStation = norm;
            _lockedRadioVehHandle = myVeh.Handle;
            _lockedRadioStation = norm;
            _lockedRadioUntil = now.AddMilliseconds(2200);
            _lastLockedRadioApply = now;
            _pendingDriverEntryBroadcast = false;

            ApplyRadioStationToVehicle(myVeh, norm);

            if (!norm.Equals(prev, StringComparison.OrdinalIgnoreCase))
            {
                ShowRadioTicker(norm);
            }
        }

        private void HandleRadioReqReceived(int requesterId, int vehSyncId, int vehModelHash, Vector3 vehPos)
        {
            if (!_running || requesterId == API.LocalPlayerID) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle()) return;
            Vehicle myVeh = me.CurrentVehicle;
            if (!IsMatchingRadioVehicle(myVeh, requesterId, vehSyncId, vehModelHash, vehPos)) return;

            // Prefer the driver to answer, or any already-seated occupant if driver isn't a local player
            if (myVeh.Driver == me || (DateTime.UtcNow - _radioVehEnteredAt).TotalSeconds >= 1.5)
            {
                BroadcastVehicleRadioStation(myVeh, GetLocalRadioStationName());
            }
        }

        private void TickVehicleRadioSync()
        {
            if (!_running || !_roleKnown) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists())
            {
                _lastRadioVehHandle = 0;
                _lastObservedRadioStation = "";
                _lockedRadioVehHandle = 0;
                _pendingPassRadioStepDir = 0;
                _passWheelWasHeld = false;
                _pendingDriverEntryBroadcast = false;
                return;
            }

            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
                return;

            Vehicle v = me.CurrentVehicle;
            DateTime now = DateTime.UtcNow;
            string curStation = GetLocalRadioStationName();

            // Always allow user radio control inside the vehicle
            Function.Call(Hash.SET_USER_RADIO_CONTROL_ENABLED, true);

            // Detect newly entered vehicle
            if (v.Handle != _lastRadioVehHandle)
            {
                _lastRadioVehHandle = v.Handle;
                _radioVehEnteredAt = now;
                _lastObservedRadioStation = curStation;
                _lockedRadioVehHandle = 0;
                _pendingPassRadioStepDir = 0;
                _passWheelWasHeld = false;
                Function.Call(Hash.SET_VEHICLE_RADIO_ENABLED, v.Handle, true);

                if (v.Driver != me)
                {
                    // Passenger entering a car: ask existing occupants/driver for the live station first!
                    _suppressRadioSendUntil = now.AddMilliseconds(2000);
                    int syncId = GetVehicleSyncIdForRadio(v);
                    Vector3 vp = v.Position;
                    API.SendCustomEvent(EVT_COOP_CMD, "RADIO_REQ", API.LocalPlayerID, syncId, v.Model.Hash, vp.X, vp.Y, vp.Z);
                }
                else if (VehicleHasAnotherRemotePlayer(v))
                {
                    _pendingDriverEntryBroadcast = true;
                    _lastDriverEntryBroadcastAt = now.AddMilliseconds(450);
                }
                return;
            }

            if (_pendingDriverEntryBroadcast && now >= _lastDriverEntryBroadcastAt)
            {
                _pendingDriverEntryBroadcast = false;
                BroadcastVehicleRadioStation(v, curStation);
            }

            // Allow PASSENGERS to change the car's radio even when another player (remote ped) is driving!
            if (v.Driver != me && !_menuOpen && !API.IsChatFocused)
            {
                Function.Call(Hash.ENABLE_CONTROL_ACTION, 0, (int)GTA.Control.VehicleNextRadio, true);
                Function.Call(Hash.ENABLE_CONTROL_ACTION, 0, (int)GTA.Control.VehiclePrevRadio, true);
                Function.Call(Hash.ENABLE_CONTROL_ACTION, 0, (int)GTA.Control.VehicleRadioWheel, true);

                bool nextJust = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, (int)GTA.Control.VehicleNextRadio) ||
                                Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, (int)GTA.Control.VehicleNextRadio);
                bool prevJust = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, (int)GTA.Control.VehiclePrevRadio) ||
                                Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, (int)GTA.Control.VehiclePrevRadio);
                bool wheelNow = Function.Call<bool>(Hash.IS_CONTROL_PRESSED, 0, (int)GTA.Control.VehicleRadioWheel) ||
                                Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 0, (int)GTA.Control.VehicleRadioWheel);

                if (nextJust)
                {
                    _pendingPassRadioStepDir = 1;
                    _pendingPassRadioCheckAt = now.AddMilliseconds(70);
                    _pendingPassRadioBefore = curStation;
                }
                else if (prevJust)
                {
                    _pendingPassRadioStepDir = -1;
                    _pendingPassRadioCheckAt = now.AddMilliseconds(70);
                    _pendingPassRadioBefore = curStation;
                }

                // Short tap on Radio Wheel key (Q) while passenger also cycles station if native wheel didn't change it
                if (wheelNow && !_passWheelWasHeld)
                {
                    _passWheelWasHeld = true;
                    _passWheelDownAt = now;
                    _passWheelBefore = curStation;
                }
                else if (!wheelNow && _passWheelWasHeld)
                {
                    _passWheelWasHeld = false;
                    if ((now - _passWheelDownAt).TotalMilliseconds < 360.0 && curStation == _passWheelBefore && _pendingPassRadioStepDir == 0)
                    {
                        _pendingPassRadioStepDir = 1;
                        _pendingPassRadioCheckAt = now;
                        _pendingPassRadioBefore = curStation;
                    }
                }

                if (_pendingPassRadioStepDir != 0 && now >= _pendingPassRadioCheckAt)
                {
                    int dir = _pendingPassRadioStepDir;
                    _pendingPassRadioStepDir = 0;

                    // Only manually step if GTA V's native passenger radio ignored the input
                    if (curStation.Equals(_pendingPassRadioBefore, StringComparison.OrdinalIgnoreCase))
                    {
                        string nextStation = StepRadioStation(curStation, dir);
                        ApplyRadioStationToVehicle(v, nextStation);
                        _lastObservedRadioStation = nextStation;
                        _lockedRadioVehHandle = v.Handle;
                        _lockedRadioStation = nextStation;
                        _lockedRadioUntil = now.AddMilliseconds(2000);
                        _lastLockedRadioApply = now;
                        _suppressRadioSendUntil = now.AddMilliseconds(600);
                        BroadcastVehicleRadioStation(v, nextStation);
                        ShowRadioTicker(nextStation);
                        return;
                    }
                }
            }

            // Hold recently synced remote station briefly so GTA V audio stream finishes switching cleanly
            if (_lockedRadioVehHandle == v.Handle && now < _lockedRadioUntil)
            {
                if (!curStation.Equals(_lockedRadioStation, StringComparison.OrdinalIgnoreCase) &&
                    (now - _lastLockedRadioApply).TotalMilliseconds >= 250.0)
                {
                    _lastLockedRadioApply = now;
                    ApplyRadioStationToVehicle(v, _lockedRadioStation);
                }
                return;
            }

            // Detect any native radio station change (driver or passenger) and broadcast to everyone in the car!
            if (!curStation.Equals(_lastObservedRadioStation, StringComparison.OrdinalIgnoreCase))
            {
                _lastObservedRadioStation = curStation;
                if (now >= _suppressRadioSendUntil && (now - _radioVehEnteredAt).TotalMilliseconds >= 500.0)
                {
                    BroadcastVehicleRadioStation(v, curStation);
                }
            }
        }
    }
}
