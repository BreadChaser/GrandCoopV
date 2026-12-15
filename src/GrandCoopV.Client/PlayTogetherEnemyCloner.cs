using System;
using System.Collections.Generic;
using System.Linq;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal sealed class PlayTogetherEnemyCloner
    {
        private sealed class Clone
        {
            public Ped Ped;
            public Vehicle Vehicle;
            public int Seat;
            public int Target;
            public int TeamSlot;
        }

        private sealed class SpawnPlan
        {
            public Vehicle Vehicle;
            public (Ped Ped, int Seat)[] Crew;
            public int[] Models;
            public long Expires;
        }

        private readonly List<Clone> _clones = new List<Clone>();
        private readonly List<Vehicle> _vehicles = new List<Vehicle>();
        private readonly HashSet<int> _clonedPeds = new HashSet<int>();
        private readonly HashSet<int> _clonedVehicles = new HashSet<int>();
        private readonly Func<int, bool> _remotePed;
        private SpawnPlan _pending;
        private long _nextSpawn;
        private long _nextTargetCheck;
        private long _quietSince;
        private int _sourceIndex;

        public PlayTogetherEnemyCloner(Func<int, bool> remotePed) { _remotePed = remotePed; }

        public bool ProtectVehicle(int handle) => _vehicles.Any(v => Exists(v) && v.Handle == handle);

        public Ped[] RealHostiles(Ped host, Ped[] pool, HashSet<int> team)
        {
            return pool.Where(ped => Exists(ped) && !ped.IsDead && !team.Contains(ped.Handle) && !ped.IsPlayer &&
                ped.Position.DistanceTo(host.Position) <= 185f && IsRealHostile(ped, host)).ToArray();
        }

        private bool IsRealHostile(Ped ped, Ped host)
        {
            if (_clones.Any(clone => clone.Ped.Handle == ped.Handle) || _remotePed(ped.Handle)) return false;
            bool isAlly = RemotePedAnimStabilizer.ProtectedStoryAllyModels.Contains(ped.Model.Hash) ||
                ped.RelationshipGroup.Hash == host.RelationshipGroup.Hash ||
                Function.Call<bool>(Hash.IS_PED_GROUP_MEMBER, ped.Handle, Function.Call<int>(Hash.GET_PED_GROUP_INDEX, host.Handle));
            bool mission = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, ped.Handle);
            if (!mission || isAlly) return false;
            int relationship = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, ped.Handle, host.Handle);
            return PlayTogetherEnemyScalerPolicy.IsRealHostile(mission, isAlly, false, false, relationship, ped.IsInCombat);
        }

        public void Tick(long now, Ped[] real, Ped[] team, int connected, int usedPedPool,
            Action<Entity, PlayTogetherKillKind> watch)
        {
            if (connected < 2)
            {
                Clear();
                return;
            }
            bool activeCombat = real.Any(ped => team.Any(player =>
                Function.Call<bool>(Hash.IS_PED_IN_COMBAT, ped.Handle, player.Handle)));
            if (real.Length == 0)
            {
                if (_quietSince == 0) _quietSince = now;
                if (now - _quietSince >= 2000) Clear();
            }
            else _quietSince = 0;

            if (now >= _nextTargetCheck)
            {
                _nextTargetCheck = now + 1600;
                Retask(team);
            }

            int aliveClones = _clones.Count(clone => Exists(clone.Ped) && !clone.Ped.IsDead);
            int desired = PlayTogetherEnemyScalerPolicy.ComputeDesiredCloneCount(real.Length, connected);
            int budget = PlayTogetherEnemyScalerPolicy.PedBudget(desired, aliveClones, usedPedPool);
            if (!activeCombat || budget == 0)
            {
                ReleasePlan();
                return;
            }

            if (_pending == null && now >= _nextSpawn)
            {
                _nextSpawn = now + 850;
                Plan(real, budget, now);
            }
            if (_pending == null) return;
            if (now >= _pending.Expires || _pending.Crew.Length > budget ||
                _pending.Crew.Any(entry => !real.Any(ped => ped.Handle == entry.Ped.Handle)))
            {
                ReleasePlan();
                return;
            }
            if (_pending.Models.Any(model => !Function.Call<bool>(Hash.HAS_MODEL_LOADED, model))) return;

            try
            {
                if (TrySpawn(_pending, team, watch)) ReleasePlan();
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PlayTogetherEnemyCloner.Spawn", ex);
                ReleasePlan();
            }
        }

        private void Plan(Ped[] real, int budget, long now)
        {
            var candidates = real.Where(ped => !_clonedPeds.Contains(ped.Handle)).ToArray();
            if (candidates.Length == 0) candidates = real;
            if (candidates.Length == 0) return;
            Vehicle chosen = null;
            (Ped Ped, int Seat)[] crew = null;
            var drivers = candidates.Select(DriverRide).Where(Exists)
                .Where(ride => !_clonedVehicles.Contains(ride.Handle) && !ProtectVehicle(ride.Handle)).ToArray();
            if (drivers.Length != 0 && PlayTogetherEnemyScalerPolicy.VehicleBudget(
                drivers.Length + _clonedVehicles.Count, _clonedVehicles.Count, World.GetAllVehicles().Length) > 0)
            {
                chosen = drivers[_sourceIndex++ % drivers.Length];
                crew = Crew(chosen, candidates, budget);
            }

            var foot = candidates.Where(ped => !ped.IsInVehicle() && !ped.IsSwimming).ToArray();
            if (foot.Length > 0 && (crew == null || _sourceIndex % 3 == 0))
            {
                chosen = null;
                crew = new[] { (foot[_sourceIndex++ % foot.Length], -2) };
            }
            if (crew == null || crew.Length == 0) return;

            var models = crew.Select(entry => entry.Ped.Model.Hash).Concat(Exists(chosen) ? new[] { chosen.Model.Hash } : Array.Empty<int>())
                .Distinct().ToArray();
            _pending = new SpawnPlan { Vehicle = chosen, Crew = crew, Models = models, Expires = now + 2200 };
            foreach (int model in models) Function.Call(Hash.REQUEST_MODEL, model);
        }

        private static (Ped Ped, int Seat)[] Crew(Vehicle ride, Ped[] candidates, int limit)
        {
            var crew = new List<(Ped Ped, int Seat)>();
            int seats = Function.Call<int>(Hash.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS, ride.Handle);
            for (int seat = -1; seat < seats && crew.Count < limit; seat++)
            {
                int handle = Function.Call<int>(Hash.GET_PED_IN_VEHICLE_SEAT, ride.Handle, seat, false);
                Ped source = candidates.FirstOrDefault(ped => ped.Handle == handle);
                if (source != null) crew.Add((source, seat));
            }
            return crew.ToArray();
        }

        private bool TrySpawn(SpawnPlan plan, Ped[] team, Action<Entity, PlayTogetherKillKind> watch)
        {
            if (plan.Crew.Length == 0) return true;
            if (plan.Vehicle == null)
            {
                Ped source = plan.Crew[0].Ped;
                if (!TryFootPosition(source, team, out var p)) return false;
                return SpawnPed(source, p, null, -2, team, watch);
            }

            Vehicle original = plan.Vehicle;
            if (!Exists(original) || plan.Crew.Any(entry => !entry.Ped.IsInVehicle() ||
                entry.Ped.CurrentVehicle?.Handle != original.Handle)) return true;
            if (PlayTogetherEnemyScalerPolicy.VehicleBudget(_clonedVehicles.Count + 1,
                _clonedVehicles.Count, World.GetAllVehicles().Length) == 0) return true;
            if (!PlayTogetherVehiclePlacement.TryPlace(original, original, original.Model.Hash, 3, out var placement,
                p => ClearOfPlayers(p, team))) return false;

            var position = Native(placement.Position);
            Vehicle ride = GameApi.CreateVehicle(original.Model, position, placement.Heading);
            if (!Exists(ride)) return false;
            _vehicles.Add(ride);
            try
            {
                ride.IsPersistent = true;
                if (placement.Airborne) ride.Rotation = original.Rotation;
                PlayTogetherVehiclePlacement.CopyPerformance(original, ride);
                if (!SpawnPed(plan.Crew[0].Ped, position, ride, -1, team, watch)) return false;
                _clonedVehicles.Add(original.Handle);
                watch(ride, PlayTogetherKillKind.Vehicle);
                for (int i = 1; i < plan.Crew.Length; i++)
                    SpawnPed(plan.Crew[i].Ped, position, ride, plan.Crew[i].Seat, team, watch);
                PlayTogetherVehiclePlacement.Start(ride, placement.Airborne);
                PlayTogetherVehiclePlacement.ApplyMotion(ride, placement.Velocity, placement.ForwardSpeed);
                return true;
            }
            finally
            {
                if (!_clones.Any(clone => clone.Vehicle?.Handle == ride.Handle))
                {
                    _vehicles.Remove(ride);
                    PartnerDirectorSpawnHelpers.DeleteEntitySafe(ride);
                }
            }
        }

        private static bool TryFootPosition(Ped source, Ped[] team, out Vector3 position)
        {
            for (int i = 0; i < 6; i++)
            {
                float side = (i % 2 == 0 ? 1f : -1f) * (3.5f + i * 1.5f);
                Vector3 p = source.Position - source.ForwardVector * (3.5f + i * 2f) + source.RightVector * side;
                if (!PlayTogetherVehiclePlacement.TrySurface(ref p, source.Position.Z, WingmanMedium.Road, false))
                    p.Z = source.Position.Z;
                var safe = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_SAFE_COORD_FOR_PED, p.X, p.Y, p.Z, false, safe, 0))
                {
                    Vector3 candidate = safe.GetResult<Vector3>();
                    if (candidate.DistanceTo(p) <= 4f && ClearOfPlayers(candidate, team) &&
                        World.GetNearbyVehicles(candidate, 2.2f).Length == 0 && World.GetNearbyPeds(candidate, 1.5f).Length == 0)
                    {
                        position = candidate;
                        return true;
                    }
                }
                if (ClearOfPlayers(p, team) &&
                    World.GetNearbyVehicles(p, 2.2f).Length == 0 && World.GetNearbyPeds(p, 1.5f).Length == 0)
                {
                    position = p;
                    return true;
                }
            }
            position = Vector3.Zero;
            return false;
        }

        private static bool ClearOfPlayers(Vector3 p, Ped[] team) => team.All(player =>
            p.DistanceTo(player.Position) >= PlayTogetherEnemyScalerPolicy.MinimumPlayerClearance);

        private bool SpawnPed(Ped source, Vector3 p, Vehicle ride, int seat, Ped[] team,
            Action<Entity, PlayTogetherKillKind> watch)
        {
            Ped clone = GameApi.CreatePed(source.Model, p, source.Heading);
            if (!Exists(clone)) return false;
            try
            {
                clone.IsPersistent = true;
                clone.RelationshipGroup = source.RelationshipGroup;
                CopyAppearanceAndWeapon(source, clone);
                Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, clone.Handle, true);
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, clone.Handle, 2, true);
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, clone.Handle, 3, ride == null);
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, clone.Handle, 46, true);
                if (Exists(ride))
                {
                    Function.Call(Hash.SET_PED_INTO_VEHICLE, clone.Handle, ride.Handle, seat);
                    if (ride.GetPedOnSeat((VehicleSeat)seat)?.Handle != clone.Handle) return false;
                    var mountedWeapon = new OutputArgument();
                    if (Function.Call<bool>(Hash.GET_CURRENT_PED_VEHICLE_WEAPON, source.Handle, mountedWeapon))
                        Function.Call(Hash.SET_CURRENT_PED_VEHICLE_WEAPON, clone.Handle, mountedWeapon.GetResult<uint>());
                }
                var entry = new Clone { Ped = clone, Vehicle = ride, Seat = seat, TeamSlot = _clones.Count };
                AssignTarget(entry, team);
                _clones.Add(entry);
                _clonedPeds.Add(source.Handle);
                watch(clone, PlayTogetherKillKind.ClonedEnemy);
                return true;
            }
            finally
            {
                if (!_clones.Any(entry => entry.Ped.Handle == clone.Handle)) PartnerDirectorSpawnHelpers.DeleteEntitySafe(clone);
            }
        }

        private static void CopyAppearanceAndWeapon(Ped source, Ped clone)
        {
            for (int slot = 0; slot < 12; slot++)
            {
                int draw = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, source.Handle, slot);
                int texture = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, source.Handle, slot);
                int palette = Function.Call<int>(Hash.GET_PED_PALETTE_VARIATION, source.Handle, slot);
                Function.Call(Hash.SET_PED_COMPONENT_VARIATION, clone.Handle, slot, draw, texture, palette);
            }
            for (int slot = 0; slot < 8; slot++)
            {
                int draw = Function.Call<int>(Hash.GET_PED_PROP_INDEX, source.Handle, slot);
                if (draw < 0) Function.Call(Hash.CLEAR_PED_PROP, clone.Handle, slot);
                else Function.Call(Hash.SET_PED_PROP_INDEX, clone.Handle, slot, draw,
                    Function.Call<int>(Hash.GET_PED_PROP_TEXTURE_INDEX, source.Handle, slot), true);
            }
            uint weapon = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, source.Handle);
            if (weapon != 0 && weapon != (uint)WeaponHash.Unarmed)
                Function.Call(Hash.GIVE_WEAPON_TO_PED, clone.Handle, weapon,
                    Math.Max(1, Function.Call<int>(Hash.GET_AMMO_IN_PED_WEAPON, source.Handle, weapon)), false, true);
        }

        private void Retask(Ped[] team)
        {
            foreach (Clone clone in _clones)
            {
                if (!Exists(clone.Ped) || clone.Ped.IsDead) continue;
                if (team.Any(player => player.Handle == clone.Target && player.Position.DistanceTo(clone.Ped.Position) < 180f)) continue;
                AssignTarget(clone, team);
            }
        }

        private static void AssignTarget(Clone clone, Ped[] team)
        {
            Ped p = clone.Ped;
            if (team.Length == 0) return;
            var possible = team.OrderBy(player => p.Position.DistanceTo(player.Position)).ToArray();
            int close = possible.Count(player => player.Position.DistanceTo(p.Position) <= 95f);
            Ped target = possible[clone.TeamSlot % Math.Max(1, close)];
            const int attack = 6;
            clone.Target = target.Handle;
            Vehicle ride = clone.Vehicle;
            if (!Exists(ride) || !p.IsInVehicle() || clone.Seat >= 0)
                Function.Call(Hash.TASK_COMBAT_PED, p.Handle, target.Handle, 0, 16);
            else if (ride.IsHelicopter)
                Function.Call(Hash.TASK_HELI_MISSION, p.Handle, ride.Handle, 0, target.Handle, 0f, 0f, 0f,
                    attack, 45f, 42f, -1f, Math.Max(60f, ride.Position.Z), 22f, -1f, 128 | 4096);
            else if (ride.IsPlane)
                Function.Call(Hash.TASK_PLANE_MISSION, p.Handle, ride.Handle, 0, target.Handle, 0f, 0f, 0f,
                    attack, 70f, 50f, -1f, Math.Max(80f, ride.Position.Z), 35f, true);
            else if (PlayTogetherVehiclePlacement.Medium(ride) == WingmanMedium.Water)
                Function.Call(Hash.TASK_BOAT_MISSION, p.Handle, ride.Handle, 0, target.Handle, 0f, 0f, 0f, attack, 35f, 786468, -1f, 1044);
            else PartnerDirectorSpawnHelpers.AssignPursuitChaseTask(p, target);
            Function.Call(Hash.SET_PED_KEEP_TASK, p.Handle, true);
        }

        private void ReleasePlan()
        {
            if (_pending == null) return;
            foreach (int model in _pending.Models) Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, model);
            _pending = null;
        }

        public void Clear()
        {
            ReleasePlan();
            if (_clones.Count == 0 && _vehicles.Count == 0) return;
            foreach (Clone clone in _clones) PartnerDirectorSpawnHelpers.DeleteEntitySafe(clone.Ped);
            foreach (Vehicle ride in _vehicles)
            {
                if (!Exists(ride)) continue;
                if (ride.Occupants.Length == 0) PartnerDirectorSpawnHelpers.DeleteEntitySafe(ride);
                else ride.MarkAsNoLongerNeeded();
            }
            _clones.Clear();
            _vehicles.Clear();
            _clonedPeds.Clear();
            _clonedVehicles.Clear();
            _sourceIndex = 0;
        }
    }
}
