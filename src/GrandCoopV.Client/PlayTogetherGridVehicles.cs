using System;
using System.Collections.Generic;
using System.Linq;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client;
using RageCoop.Client.Scripting;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal sealed class RaceVehicleSync
    {
        private readonly Action<SyncedVehicle> _fullSync;
        public RaceVehicleSync(Action<SyncedVehicle> fullSync) { _fullSync = fullSync; }

        public SyncedVehicle Local(Vehicle v) => RageCoopBridge.LookupSyncedVehicle(v);
        public SyncedVehicle Find(int id) => id != 0 ? RageCoopBridge.LookupSyncedVehicle(id) : null;
        public void Publish(SyncedVehicle synced) => _fullSync(synced);

        public Vehicle Resolve(int id, int model)
        {
            var vehicle = Find(id)?.MainVehicle;
            return Exists(vehicle) && vehicle.Model.Hash == model ? vehicle : null;
        }
    }

    internal sealed class PlayTogetherGridVehicles
    {
        internal sealed class Ride
        {
            public int Peer;
            public int Slot;
            public Vehicle Owned;
            public int Model;
            public int SyncId;
            public RaceMedium Medium;
            public Vec3F Position;
            public int Heading;
            public long Until;
            public long NextPublish;
            public bool Ready;
            public bool ReadyHint;
            public bool Published;
            public bool Disqualified;
            public int BoundHandle;

            public int[] Assignment => new[] { Peer, Slot, SyncId, Model, (int)Medium,
                RaceGeometry.Dm(Position.X), RaceGeometry.Dm(Position.Y), RaceGeometry.Dm(Position.Z), Heading, 2500 };
        }

        private readonly RaceVehicleSync _sync;
        private readonly RaceGridSurfaceProbe _surface = new RaceGridSurfaceProbe();
        private readonly List<Ride> _owned = new List<Ride>();
        private readonly List<Ride> _retiring = new List<Ride>();
        private readonly Func<int, Ped> _peer;
        private readonly Func<PlayTogetherOp, int[][], bool> _send;
        private Model? _requested;
        private Ride _assigned;
        private bool _planned;
        private long _nextPlan;
#if GRANDCOOP_DEVTOOLS
        public Action<string, Ride> Capture { get; set; }
#endif
        private static readonly int[] PerformanceSlots = { 11, 12, 13, 15 };

        public PlayTogetherGridVehicles(RaceVehicleSync sync, Func<int, Ped> peer, Func<PlayTogetherOp, int[][], bool> send)
        {
            _sync = sync;
            _peer = peer;
            _send = send;
        }

        public IEnumerable<Ride> Owned => _owned;
        public Ride Assigned => _assigned;

        public void ExpireAssignment(long now)
        {
            if (_assigned == null || now < _assigned.Until) return;
            Retire(_assigned, false);
            _assigned = null;
        }

        public void TickStage(Ped host, Ped rival, PlayTogetherProfile profile, long now)
        {
            if (!_planned && now >= _nextPlan)
            {
                _nextPlan = now + 100;
                PlanAndSpawn(host, rival, profile, now);
            }
            foreach (Ride ride in _owned)
            {
                if (ride.ReadyHint && !ride.Ready && IsDriver(ride, _peer(ride.Peer), true))
                {
                    ride.Ready = true;
#if GRANDCOOP_DEVTOOLS
                    Capture?.Invoke("ready", ride);
#endif
                }
                if (now >= ride.Until || now < ride.NextPublish) continue;
                if (ride.Owned != null && ride.SyncId == 0)
                {
                    SyncedVehicle synced = _sync.Local(ride.Owned);
                    if (synced == null || !synced.IsLocal || synced.ID == 0) continue;
                    ride.SyncId = synced.ID;
                    _sync.Publish(synced);
#if GRANDCOOP_DEVTOOLS
                    Capture?.Invoke("register", ride);
#endif
                }
                if (_send(PlayTogetherOp.Grid, new[] { ride.Assignment }))
                {
                    ride.Published = true;
                    ride.NextPublish = now + 1000;
                }
            }
        }

        private void PlanAndSpawn(Ped host, Ped rival, PlayTogetherProfile profile, long now)
        {
            PlayTogetherStage stage = profile.Stage;
            Vehicle modelSource = DriverRide(host);
            Vehicle rivalRide = DriverRide(rival);
            bool needRide = PlayTogetherProfileCatalog.NeedsVehicle(profile.Medium);
            if (stage == null || !Exists(rival) || (needRide && (!Exists(modelSource) || !Exists(rivalRide)))) return;

            int model = needRide ? modelSource.Model.Hash : 0;
            int vehicleClass = needRide ? (int)modelSource.ClassType : -1;
            var dimensions = needRide ? Footprint(modelSource) : Footprint(host);
            if (needRide && !RequestModel(model)) return;
            // Watercraft require a measured float offset on this exact profile/model.
            if (profile.Medium == RaceMedium.Water && !stage.WaterlineOffset.HasValue) return;

            var requests = new List<RaceGridRequest>();
            foreach (int id in API.Players.Keys.OrderBy(id => id).ToArray())
            {
                if (id == API.LocalPlayerID) continue;
                Ped peer = _peer(id);
                if (Exists(peer) && !peer.IsDead && peer.Position.DistanceTo(host.Position) <= 50f)
                    requests.Add(new RaceGridRequest(id, model, vehicleClass, profile.Medium,
                        dimensions.HalfWidth, dimensions.HalfLength));
            }
            if (requests.Count == 0) return;

            var authored = new[] { dimensions, needRide ? Footprint(rivalRide) : Footprint(rival) };
            var obstacles = NearbyObstacles(stage.Anchor);
            var slots = RaceGridPlanner.Plan(stage.Anchor, stage.Heading, stage.Bounds, authored, obstacles,
                requests, _surface.Sample, footprint => _surface.HasClearance(footprint, now),
                RaceGridPlanner.MaxSlots - _retiring.Count);
            if (slots.Count == 0) return;
            _planned = true;
            foreach (RaceGridSlot slot in slots)
            {
                if (NearbyObstacles(slot.Footprint.Center).Any(other => slot.Footprint.Overlaps(other, 0.3f, 0.3f)) ||
                    !RaceGridPlanner.TrySurface(slot.Footprint, profile.Medium, _surface.Sample, 1.5f, out var position)) continue;
                Spawn(slot, position, modelSource, stage.WaterlineOffset ?? 0, now);
            }
            ReleaseModel();
        }

        private void Spawn(RaceGridSlot slot, GridFootprint footprint, Vehicle source, float waterline, long now)
        {
            var ride = new Ride
            {
                Peer = slot.Request.Peer, Slot = slot.Slot, Model = slot.Request.Model, Medium = slot.Request.Medium,
                Position = footprint.Center, Heading = RaceGeometry.Heading10(footprint.Heading), Until = now + 9000
            };
            if (ride.Model != 0)
            {
                if (!_requested.HasValue || !Function.Call<bool>(Hash.HAS_MODEL_LOADED, ride.Model)) return;
                Vector3 p = Native(footprint.Center);
                p.Z += ride.Medium == RaceMedium.Water ? waterline : 0.3f;
                Vehicle result = World.CreateVehicle(_requested.Value, p, footprint.Heading);
                if (!Exists(result)) return;
                ride.Owned = result;
                ride.BoundHandle = result.Handle;
                _owned.Add(ride);
                if (ride.Medium != RaceMedium.Water &&
                    (!Function.Call<bool>(Hash.SET_VEHICLE_ON_GROUND_PROPERLY, result.Handle, 5f) ||
                     Math.Abs(result.Position.Z - footprint.Center.Z) > 1.5f))
                {
                    _owned.Remove(ride);
                    Retire(ride, false);
                    return;
                }
                result.Velocity = Vector3.Zero;
                MatchPerformance(source, result);
                ride.Position = Position(result);
#if GRANDCOOP_DEVTOOLS
                Capture?.Invoke("spawn", ride);
#endif
                return;
            }
            _owned.Add(ride);
        }

        public void SealGrid()
        {
            for (int i = _owned.Count - 1; i >= 0; i--)
            {
                Ride ride = _owned[i];
                if (ride.Ready && IsDriver(ride, _peer(ride.Peer), false)) continue;
                if (!ride.Published) _owned.RemoveAt(i);
                else ride.Disqualified = true;
                Retire(ride, false);
            }
            ReleaseModel();
            _surface.Clear();
        }

        public void ReceiveGrid(PlayTogetherMessage packet, long now)
        {
            var g = packet.Grid;
            if (g.Peer != API.LocalPlayerID || (_assigned != null &&
                (_assigned.SyncId != g.SyncId || _assigned.Model != g.Model || _assigned.Slot != g.Slot))) return;
            _assigned = _assigned ?? new Ride
            {
                Peer = g.Peer, Slot = g.Slot, SyncId = g.SyncId, Model = g.Model, Medium = g.Medium,
                Position = new Vec3F(g.X / 10f, g.Y / 10f, g.Z / 10f), Heading = g.Heading
            };
            _assigned.Until = now + g.Ttl;
        }

        public Vehicle CurrentRide(Ride ride)
        {
            if (ride == null || ride.Model == 0) return null;
            if (ride.SyncId == 0) return Exists(ride.Owned) && ride.Owned.Model.Hash == ride.Model ? ride.Owned : null;
            Vehicle current = _sync.Resolve(ride.SyncId, ride.Model);
            if (Exists(current) && PlayTogetherProfileCatalog.AllowsVehicleClass(ride.Medium, (int)current.ClassType) &&
                (ride.BoundHandle == 0
                    ? MissionParticipationObjectivePolicy.Within(Position(current), ride.Position, 10)
                    : ride.BoundHandle == current.Handle))
            {
                ride.BoundHandle = current.Handle;
                return current;
            }
            return null;
        }

        public bool IsDriver(Ride ride, Ped ped, bool requireFresh)
        {
            if (ride == null || !Exists(ped) || ped.IsDead) return false;
            if (ride.Model == 0)
            {
                if (ped.IsInVehicle()) return false;
                return ride.Medium == RaceMedium.Swim
                    ? Function.Call<bool>(Hash.IS_PED_SWIMMING, ped.Handle)
                    : !Function.Call<bool>(Hash.IS_PED_SWIMMING, ped.Handle);
            }
            Vehicle assigned = CurrentRide(ride);
            Vehicle actual = DriverRide(ped);
            if (!Exists(assigned) || !Exists(actual) || actual.Handle != assigned.Handle) return false;
            var sync = _sync.Find(ride.SyncId);
            return !requireFresh || (sync?.LastSyncedStopWatch != null &&
                sync.LastSyncedStopWatch.ElapsedMilliseconds <= RaceCourseProgress.MaxSampleGapMs);
        }

        public bool TrySeat(Ped me, long now)
        {
            Ride item = _assigned;
            Vehicle vehicle = CurrentRide(item);
            if (item == null || now >= item.Until || !Exists(vehicle) || !Exists(me) || me.IsDead || me.IsInVehicle() ||
                vehicle.Speed > 2f || me.Position.DistanceTo(vehicle.Position) > 8f ||
                !vehicle.IsSeatFree(VehicleSeat.Driver) || !Function.Call<bool>(Hash.IS_PLAYER_CONTROL_ON, Game.Player.Handle)) return false;
            Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, vehicle.Handle, -1);
            return true;
        }

        public bool Protects(Vehicle vehicle, int id)
        {
            if (!Exists(vehicle)) return false;
            return Match(_assigned, vehicle, id) || _owned.Any(ride => Match(ride, vehicle, id)) ||
                _retiring.Any(ride => Match(ride, vehicle, id, retiring: true));
        }

        public bool ProtectsHandle(int handle)
        {
            if (handle == 0) return false;
            if (CurrentRide(_assigned)?.Handle == handle) return true;
            return _owned.Any(ride => !ride.Disqualified && CurrentRide(ride)?.Handle == handle) ||
                _retiring.Any(ride => CurrentRide(ride)?.Handle == handle);
        }

        private bool Match(Ride ride, Vehicle v, int id, bool retiring = false)
        {
            if (ride == null || (!retiring && ride.Disqualified) || ride.Model == 0 || v.Model.Hash != ride.Model) return false;
            if (id != 0 && ride.SyncId != id) return false;
            return CurrentRide(ride)?.Handle == v.Handle;
        }

        public void Shield(IEnumerable<Vehicle> authored, bool localHost)
        {
            foreach (Ride ride in localHost ? (IEnumerable<Ride>)_owned : new[] { _assigned })
            {
                if (ride == null || ride.Disqualified) continue;
                Vehicle vehicle = CurrentRide(ride);
                if (!Exists(vehicle)) continue;
                foreach (Vehicle replica in authored)
                    if (Exists(replica) && replica.Handle != vehicle.Handle)
                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, vehicle.Handle, replica.Handle, true);
            }
        }

        public void TickRetiring()
        {
            for (int i = _retiring.Count - 1; i >= 0; i--)
            {
                Ride ride = _retiring[i];
                Vehicle v = CurrentRide(ride);
                if (Exists(v) && Occupied(v)) continue;
                DeleteOwned(ride, v);
                _retiring.RemoveAt(i);
            }
        }

        public void Clear(bool relinquish)
        {
            foreach (Ride ride in _owned) Retire(ride, relinquish);
            if (_assigned != null) Retire(_assigned, relinquish);
            if (relinquish)
            {
                foreach (Ride ride in _retiring) DeleteOwned(ride, CurrentRide(ride));
                _retiring.Clear();
            }
            _owned.Clear();
            _assigned = null;
            _planned = false;
            _nextPlan = 0;
            ReleaseModel();
            _surface.Clear();
        }

        private void Retire(Ride ride, bool relinquish)
        {
            Vehicle v = CurrentRide(ride);
            if (!Exists(v)) return;
            if (!Occupied(v)) { DeleteOwned(ride, v); return; }
            if (!relinquish && _retiring.Count < RaceGridPlanner.MaxSlots && !_retiring.Contains(ride))
            {
                _retiring.Add(ride);
#if GRANDCOOP_DEVTOOLS
                Capture?.Invoke("retire", ride);
#endif
            }
            else if (ride.Owned != null && ride.Owned.Handle == v.Handle && _sync.Local(v)?.IsLocal == true)
                v.MarkAsNoLongerNeeded();
        }

        private void DeleteOwned(Ride ride, Vehicle vehicle)
        {
            if (ride.Owned == null || !Exists(vehicle) || ride.Owned.Handle != vehicle.Handle || Occupied(vehicle)) return;
            SyncedVehicle synced = _sync.Local(vehicle);
            if (synced != null && (!synced.IsLocal || (ride.SyncId != 0 && synced.ID != ride.SyncId))) return;
            if (synced == null && ride.SyncId != 0) return;
            vehicle.Delete();
#if GRANDCOOP_DEVTOOLS
            Capture?.Invoke("delete", ride);
#endif
        }

        private static bool Occupied(Vehicle v) =>
            !v.IsSeatFree(VehicleSeat.Driver) || Function.Call<int>(Hash.GET_VEHICLE_NUMBER_OF_PASSENGERS, v.Handle) > 0;

        private bool RequestModel(int hash)
        {
            if (!Function.Call<bool>(Hash.IS_MODEL_IN_CDIMAGE, hash) || !Function.Call<bool>(Hash.IS_MODEL_A_VEHICLE, hash)) return false;
            if (!_requested.HasValue || _requested.Value.Hash != hash)
            {
                ReleaseModel();
                _requested = new Model(hash);
                Function.Call(Hash.REQUEST_MODEL, hash);
            }
            return Function.Call<bool>(Hash.HAS_MODEL_LOADED, hash);
        }

        private void ReleaseModel()
        {
            if (_requested.HasValue) Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, _requested.Value.Hash);
            _requested = null;
        }

        private static GridFootprint[] NearbyObstacles(Vec3F anchor)
        {
            Vector3 p = Native(anchor);
            var vehicles = World.GetNearbyVehicles(p, 18f).Where(Exists).Select(v => Footprint(v));
            var peds = World.GetNearbyPeds(p, 18f).Where(ped => Exists(ped) && !ped.IsInVehicle()).Select(ped => Footprint(ped));
            return vehicles.Concat(peds).ToArray();
        }

        private static GridFootprint Footprint(Entity entity)
        {
            if (entity is Ped) return new GridFootprint(Position(entity), entity.Heading, 0.75f, 0.75f);
            var min = new OutputArgument();
            var max = new OutputArgument();
            Function.Call(Hash.GET_MODEL_DIMENSIONS, entity.Model.Hash, min, max);
            Vector3 low = min.GetResult<Vector3>();
            Vector3 high = max.GetResult<Vector3>();
            return new GridFootprint(Position(entity), entity.Heading,
                Math.Max(Math.Abs(low.X), Math.Abs(high.X)), Math.Max(Math.Abs(low.Y), Math.Abs(high.Y)));
        }

        private static void MatchPerformance(Vehicle host, Vehicle race)
        {
            if (!Exists(host) || host.Model.Hash != race.Model.Hash) return;
            Function.Call(Hash.SET_VEHICLE_MOD_KIT, race.Handle, 0);
            foreach (int slot in PerformanceSlots)
            {
                int value = Function.Call<int>(Hash.GET_VEHICLE_MOD, host.Handle, slot);
                int count = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, race.Handle, slot);
                if (value >= -1 && value < count) Function.Call(Hash.SET_VEHICLE_MOD, race.Handle, slot, value, false);
            }
            Function.Call(Hash.TOGGLE_VEHICLE_MOD, race.Handle, 18,
                Function.Call<bool>(Hash.IS_TOGGLE_MOD_ON, host.Handle, 18));
        }
    }
}
