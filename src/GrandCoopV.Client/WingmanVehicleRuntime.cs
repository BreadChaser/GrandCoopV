using System;
using System.Collections.Generic;
using System.Linq;
using GTA;
using GTA.Native;
using GrandCoopV.Core;
using RageCoop.Client.Scripting;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal sealed class WingmanVehicleRuntime
    {
        private sealed class Request
        {
            public int Peer;
            public int Source;
            public int Model;
            public bool Automatic;
            public long Expires;
        }

        private sealed class Ride
        {
            public Vehicle Vehicle;
            public Vehicle Source;
            public int Id;
            public int Peer;
            public bool Automatic;
            public long Created;
            public long ShieldUntil;
            public long LastPublish;
            public bool Seated;
            public WingmanPlacement Placement;
            public Vehicle[] MissionNeighbors;
        }

        private readonly Dictionary<int, Request> _pending = new Dictionary<int, Request>();
        private readonly List<Ride> _rides = new List<Ride>();
        private readonly Dictionary<int, long> _lastAuto = new Dictionary<int, long>();
        private long _nextAuto;
        private long _partnerShieldUntil;
        private Vehicle _partnerRide;
        private Vehicle[] _partnerMissionNeighbors;
        private int _partnerId;
        public WingmanPartnerTransit Transit { get; } = new WingmanPartnerTransit();

        public bool ProtectsHandle(int handle) => Protects(handle, 0);
        public bool Protects(int handle, int id) => Exists(_partnerRide) &&
            (handle != 0 && _partnerRide.Handle == handle || id != 0 && _partnerId == id) || _rides.Any(ride => Exists(ride.Vehicle) &&
            (handle != 0 && ride.Vehicle.Handle == handle || id != 0 && ride.Id == id));

        public static bool Blocked(Ped me, bool ui, bool wingmanFade = false) =>
            !Exists(me) || me.IsDead || PlayTogetherHud.Blocked(ui, wingmanFade) ||
            Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, me.Handle) != 0 || PlayTogetherMissionRuntime.Failed();

        public void RequestRide(int peer, Vehicle source, int preferred, long now, bool automatic = false)
        {
            if (peer == 0 || _pending.ContainsKey(peer)) return;
            int model = SelectModel(source, preferred);
            if (!new Model(model).IsVehicle) return;
            _pending.Add(peer, new Request { Peer = peer, Model = model, Source = source?.Handle ?? 0,
                Automatic = automatic, Expires = now + 4000 });
            Function.Call(Hash.REQUEST_MODEL, model);
        }

        private static int SelectModel(Vehicle source, int preferred)
        {
            if (!Exists(source)) return preferred != 0 ? preferred : unchecked((int)VehicleHash.Buffalo2);
            return source.ClassType == VehicleClass.Trains ? unchecked((int)VehicleHash.Sultan) : source.Model.Hash;
        }

        public void TickHost(Ped host, long now, bool blocked, bool autoMatch, int[] peers,
            Func<int, Ped> resolve, RaceVehicleSync sync, (Vehicle Host, Vehicle Rival) racers,
            Action<int, int, Vehicle, bool> ready)
        {
            Vehicle source = Exists(host) && host.IsInVehicle() ? host.CurrentVehicle : null;
            TickRides(now, blocked, autoMatch, peers, resolve, sync, racers, ready);
            if (!blocked && autoMatch && now >= _nextAuto && Exists(source) && source.Driver?.Handle == host.Handle &&
                !VehicleSeatSwapper.TryFindSafePassengerSeat(source, out _))
            {
                _nextAuto = now + 350;
                StageMatches(source, peers, resolve, now);
            }
            foreach (var req in _pending.Values.ToArray())
            {
                if (now >= req.Expires || !peers.Contains(req.Peer) || req.Source != (source?.Handle ?? 0))
                {
                    ReleaseRequest(req);
                    continue;
                }

                if (req.Automatic && (!autoMatch || VehicleSeatSwapper.TryFindSafePassengerSeat(source, out _)))
                {
                    ReleaseRequest(req);
                    continue;
                }
                if (blocked || !Function.Call<bool>(Hash.HAS_MODEL_LOADED, req.Model) ||
                    !PlayTogetherVehiclePlacement.TryPlace((Entity)source ?? host, source, req.Model, _rides.Count, out var placement))
                    continue;

                Spawn(req, source, placement, now, racers);
                ReleaseRequest(req);
                break;
            }
        }

        private void StageMatches(Vehicle source, int[] peers, Func<int, Ped> resolve, long now)
        {
            foreach (int peer in peers)
            {
                if (_lastAuto.TryGetValue(peer, out long retryAt) && now < retryAt) continue;
                Ped partner = resolve(peer);
                if (Exists(partner) && (partner.IsDead || Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, partner.Handle) != 0))
                    continue;
                if (!API.Players.TryGetValue(peer, out var player) || player == null || player.Position.LengthSquared() <= 1) continue;
                Vehicle ride = Exists(partner) && partner.IsInVehicle() ? partner.CurrentVehicle : null;
                float distance = player.Position.DistanceTo(source.Position);
                if (!Exists(partner) && distance < WingmanVelocityMatchPolicy.FarRegroupRange) continue;
                bool alreadyMatched = Exists(ride) && Function.Call<bool>(Hash.IS_VEHICLE_DRIVEABLE, ride.Handle, false) &&
                    (ride.Model.Hash == source.Model.Hash || PlayTogetherVehiclePlacement.Medium(ride) ==
                        PlayTogetherVehiclePlacement.Medium(source) && ride.Speed >= Math.Max(8f, source.Speed * 0.75f));
                if (!WingmanVelocityMatchPolicy.NeedsMatch(ride?.Handle == source.Handle, alreadyMatched, distance)) continue;
                if (_rides.Any(r => r.Peer == peer && Exists(r.Vehicle) && now - r.Created < 6000)) continue;
                _lastAuto[peer] = now + 3000;
                RequestRide(peer, source, 0, now, automatic: true);
            }
        }

        private void Spawn(Request req, Vehicle source, WingmanPlacement placement, long now, (Vehicle Host, Vehicle Rival) racers)
        {
            if (_rides.Count >= 8 || World.GetAllVehicles().Length >= PlayTogetherEnemyScalerPolicy.MaxSafeVehiclePoolUsed) return;
            Vehicle ride = GameApi.CreateVehicle(new Model(req.Model), Native(placement.Position), placement.Heading);
            if (!Exists(ride)) return;
            var owned = new Ride { Vehicle = ride, Source = source, Automatic = req.Automatic, Peer = req.Peer,
                Created = now, Placement = placement, MissionNeighbors = MissionNeighbors(ride, Game.IsMissionActive), ShieldUntil = now + WingmanVelocityMatchPolicy.NoCollisionMs };
            _rides.Add(owned);
            ride.IsPersistent = true;
            ride.LockStatus = VehicleLockStatus.Unlocked;
            if (placement.Airborne && Exists(source)) ride.Rotation = source.Rotation;
            else if (PlayTogetherVehiclePlacement.Medium(ride) != WingmanMedium.Water) ride.PlaceOnGround();
            PlayTogetherVehiclePlacement.CopyPerformance(source, ride);
            PlayTogetherVehiclePlacement.Start(ride, placement.Airborne);
            PlayTogetherVehiclePlacement.ApplyMotion(ride, placement.Velocity, placement.ForwardSpeed);
            ApplyShield(ride, source, racers, owned.MissionNeighbors);
        }

        private void TickRides(long now, bool blocked, bool autoMatch, int[] peers, Func<int, Ped> resolve, RaceVehicleSync sync,
            (Vehicle Host, Vehicle Rival) racers, Action<int, int, Vehicle, bool> ready)
        {
            for (int i = _rides.Count - 1; i >= 0; i--)
            {
                Ride ride = _rides[i];
                var v = ride.Vehicle;
                Ped driver = Exists(v) ? v.Driver : null;
                Ped partner = peers.Contains(ride.Peer) ? resolve(ride.Peer) : null;
                if (!Exists(v) || !peers.Contains(ride.Peer) || !ride.Seated && (now - ride.Created >= 6500 ||
                    ride.Automatic && !autoMatch && ride.Id == 0) ||
                    ride.Seated && !Exists(driver) && now - ride.LastPublish > 5000 && v.Occupants.Length == 0)
                {
                    Retire(v);
                    _rides.RemoveAt(i);
                    continue;
                }

                if (!ride.Seated && Exists(partner) && driver?.Handle == partner.Handle)
                {
                    ride.Seated = true;
                    ride.ShieldUntil = now + WingmanVelocityMatchPolicy.NoCollisionMs;
                }
                if (ride.Seated && Exists(driver)) ride.LastPublish = now;
                if (now < ride.ShieldUntil) ApplyShield(v, ride.Source, racers, ride.MissionNeighbors);
                if (blocked || ride.Seated) continue;

                var sv = sync.Local(v);
                if (!Exists(driver) && now - ride.Created < 1500 && (sv == null || sv.IsLocal) &&
                    ride.Placement.Velocity.Length() > 1f)
                    PlayTogetherVehiclePlacement.ApplyMotion(v, ride.Placement.Velocity, ride.Placement.ForwardSpeed);
                if (now - ride.LastPublish < 500) continue;
                if (sv == null || sv.ID == 0) continue;
                ride.Id = sv.ID;
                ride.LastPublish = now;
                sync.Publish(sv);
                ready(ride.Peer, sv.ID, v, ride.Automatic);
            }
            foreach (int peer in _lastAuto.Keys.Where(peer => !peers.Contains(peer)).ToArray()) _lastAuto.Remove(peer);
        }

        public void PartnerSeated(Vehicle ride, int id, long now, bool missionActive)
        {
            _partnerRide = ride;
            _partnerId = id;
            _partnerMissionNeighbors = MissionNeighbors(ride, missionActive);
            _partnerShieldUntil = now + WingmanVelocityMatchPolicy.NoCollisionMs;
        }

        public void TickPartner(Vehicle host, (Vehicle Host, Vehicle Rival) racers, long now)
        {
            if (now < _partnerShieldUntil) ApplyShield(_partnerRide, host, racers, _partnerMissionNeighbors);
        }

        private static Vehicle[] MissionNeighbors(Vehicle ride, bool missionActive) => !missionActive
            ? Array.Empty<Vehicle>() : World.GetNearbyVehicles(ride.Position, 48f)
                .Where(v => Exists(v) && v.Handle != ride.Handle &&
                    Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle)).Take(12).ToArray();

        private static void ApplyShield(Vehicle ride, Vehicle source, (Vehicle Host, Vehicle Rival) racers, Vehicle[] missionNeighbors)
        {
            PlayTogetherVehiclePlacement.Shield(ride, source);
            PlayTogetherVehiclePlacement.Shield(ride, racers.Host);
            PlayTogetherVehiclePlacement.Shield(ride, racers.Rival);
            foreach (Vehicle neighbor in missionNeighbors) PlayTogetherVehiclePlacement.Shield(ride, neighbor);
        }

        private static void Retire(Vehicle v)
        {
            if (!Exists(v)) return;
            if (v.Occupants.Length == 0) v.Delete();
            else v.MarkAsNoLongerNeeded();
        }

        private void ReleaseRequest(Request req)
        {
            _pending.Remove(req.Peer);
            if (!_pending.Values.Any(other => other.Model == req.Model))
                Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, req.Model);
        }

        private void ClearRequests()
        {
            foreach (int model in _pending.Values.Select(req => req.Model).Distinct())
                Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, model);
            _pending.Clear();
        }

        public void Reset()
        {
            Transit.Finish(false);
            ClearRequests();
            foreach (Ride ride in _rides) Retire(ride.Vehicle);
            _rides.Clear();
            _lastAuto.Clear();
            _nextAuto = _partnerShieldUntil = 0;
            _partnerRide = null;
            _partnerId = 0;
            _partnerMissionNeighbors = null;
        }
    }
}
