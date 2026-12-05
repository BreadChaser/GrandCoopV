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

namespace GrandCoopV.Client
{
    internal sealed class PlayTogetherMissionObserver
    {
        private readonly Func<int, Ped> _peer;
        private readonly List<ObservedBlip> _blips = new List<ObservedBlip>();
        private PlayTogetherProfile _candidate;
        private long _nextScript;
        private long _nextBlips;
        private long _blockedSince = -1;
        private int _stable;
        private int _objectiveHandle;
        private int _objectiveSamples;
        private bool _stageReady;
        private int _targetCandidate;
        private int _targetSamples;
        private Ped _target;
        private static readonly int[] ObjectiveSprites = { 1, 225, 226, 422, 423, 427 };

        public PlayTogetherProfile CurrentProfile { get; private set; }
        public PlayTogetherRoute Route { get; private set; }
        public ObservedBlip Objective { get; private set; }
        public Ped Rival { get; private set; }
        public bool CanOpen => CurrentProfile != null && (_stageReady || Objective.Handle != 0 || _targetSamples >= 2);
        public bool HoldingControl => _blockedSince >= 0;
        public int GameBuild => Game.FileVersion.Build;

        public PlayTogetherMissionObserver(Func<int, Ped> peer)
        {
            _peer = peer;
        }

        public int[] InitialAttempt() => _stageReady
            ? new[] { (int)RacePhase.Staging, CurrentProfile.Id, CurrentProfile.Leg, (int)ParticipationKind.RankedRace,
                Route.Id, 0, Route.Gates.Count, 0 }
            : new[] { (int)RacePhase.Running, CurrentProfile.Id, CurrentProfile.Leg, (int)ParticipationKind.Objective, 0, 0, 0, 0 };

        public bool StillMatches(int profile, int leg) => CurrentProfile != null &&
            CurrentProfile.Id == profile && CurrentProfile.Leg == leg;

        public void Tick(Ped me, long now, bool blocked)
        {
            if (blocked)
            {
                if (_blockedSince < 0) _blockedSince = now;
                if (now - _blockedSince >= 8000) Reset();
                return;
            }
            _blockedSince = -1;
            if (now >= _nextScript)
            {
                _nextScript = now + 250;
                ObserveProfile(me);
            }
            if (now >= _nextBlips)
            {
                _nextBlips = now + 100;
                ObserveBlips(me);
            }
        }

        private void ObserveProfile(Ped me)
        {
            PlayTogetherProfile chosen = null;
            foreach (PlayTogetherProfile candidate in PlayTogetherProfileCatalog.Candidates)
            {
                if (Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, candidate.ScriptHash) <= 0) continue;
                bool inVenue = candidate.Stage != null &&
                    MissionParticipationObjectivePolicy.Within(Position(me), candidate.Stage.Anchor, candidate.Stage.Radius);
                if (!Game.IsMissionActive && !inVenue) continue;
                if (chosen != null && chosen.ScriptHash != candidate.ScriptHash)
                {
                    chosen = null;
                    break;
                }
                if (chosen == null || inVenue) chosen = candidate;
            }

            if (_candidate != chosen)
            {
                _candidate = chosen;
                _stable = 0;
                CurrentProfile = null;
                Route = null;
                Rival = null;
                Objective = default;
                _objectiveHandle = _targetCandidate = _targetSamples = 0;
                _target = null;
                _stageReady = false;
            }
            if (_stable < 2) _stable++;
            if (_stable < 2 || chosen == null) return;
            CurrentProfile = chosen;
            Route = PlayTogetherRaceRoutes.FindVerified(chosen.RouteId, GameBuild);
            if (Route == null || chosen.Stage == null) return;
            _stageReady = false;
            if (!MissionParticipationObjectivePolicy.Within(Position(me), chosen.Stage.Anchor, chosen.Stage.Radius)) return;
            Vehicle car = DriverRide(me);
            if (car == null || car.Model.Hash != chosen.Stage.HostModel || car.Speed > 2f ||
                HeadingDelta(car.Heading, chosen.Stage.Heading) > 20f) return;
            Rival = FindRival(me, chosen.Stage, _peer, allowStreamed: false);
            Vehicle rivalRide = DriverRide(Rival);
            _stageReady = rivalRide != null && rivalRide.Speed <= 2f && MatchesGate(Route.Gates[0]);
        }

        private static float HeadingDelta(float a, float b)
        {
            float delta = Math.Abs(a - b) % 360f;
            return Math.Min(delta, 360f - delta);
        }

        public static Ped FindRival(Ped me, PlayTogetherStage stage, Func<int, Ped> peer, bool allowStreamed)
        {
            if (stage == null || !Exists(me) || stage.RivalPedModel == 0) return null;
            var remote = new HashSet<int>();
            foreach (int id in API.Players.Keys.ToArray())
            {
                var other = peer(id);
                if (Exists(other)) remote.Add(other.Handle);
            }
            Ped match = null;
            foreach (Ped ped in World.GetNearbyPeds(Native(stage.RivalStart), 5f))
            {
                if (!Exists(ped) || ped.Handle == me.Handle || remote.Contains(ped.Handle) || ped.IsPlayer ||
                    ped.IsDead || ped.Model.Hash != stage.RivalPedModel ||
                    (!allowStreamed && !Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, ped.Handle))) continue;
                Vehicle ride = DriverRide(ped);
                if (ride == null || ride.Model.Hash != stage.RivalVehicleModel) continue;
                if (match != null) return null;
                match = ped;
            }
            return match;
        }

        private void ObserveBlips(Ped me)
        {
            _blips.Clear();
            if (CurrentProfile == null) return;
            int budget = 32;
            var stage = CurrentProfile.Stage;
            var sprites = ObjectiveSprites.Concat(new[] { stage?.GateSprite ?? 0, stage?.FinishSprite ?? 0 })
                .Where(sprite => sprite != 0).Distinct();
            foreach (int sprite in sprites)
            {
                int handle = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, sprite);
                while (budget > 0 && Function.Call<bool>(Hash.DOES_BLIP_EXIST, handle))
                {
                    budget--;
                    if (TryReadBlip(handle, sprite, me, out var blip)) _blips.Add(blip);
                    handle = Function.Call<int>(Hash.GET_NEXT_BLIP_INFO_ID, sprite);
                }
            }

            var areas = _blips.Where(blip => blip.Type == 4 && blip.Sprite == 1 &&
                (blip.Color == 5 || blip.Color == 66)).Take(2).ToArray();
            var area = areas.Length == 1 ? areas[0] : default;
            if (area.Handle == _objectiveHandle) _objectiveSamples = Math.Min(2, _objectiveSamples + 1);
            else { _objectiveHandle = area.Handle; _objectiveSamples = 1; }
            Objective = _objectiveSamples >= 2 ? area : default;

            _target = FindAuthoredTarget();
            int targetHandle = _target?.Handle ?? 0;
            if (targetHandle != 0 && targetHandle == _targetCandidate) _targetSamples = Math.Min(2, _targetSamples + 1);
            else { _targetCandidate = targetHandle; _targetSamples = targetHandle == 0 ? 0 : 1; }
        }

        private static bool TryReadBlip(int handle, int sprite, Ped me, out ObservedBlip blip)
        {
            blip = default;
            if (Function.Call<int>(Hash.GET_BLIP_ALPHA, handle) == 0 ||
                Function.Call<int>(Hash.GET_BLIP_INFO_ID_DISPLAY, handle) == 0) return false;
            Vector3 p = Function.Call<Vector3>(Hash.GET_BLIP_COORDS, handle);
            if (p.LengthSquared() <= 1 || !RaceGeometry.WorldPoint(ToCore(p)) || p.DistanceTo(me.Position) > 650f) return false;
            int type = Function.Call<int>(Hash.GET_BLIP_INFO_ID_TYPE, handle);
            if (type == 4 && Game.IsWaypointActive && p.DistanceTo2D(World.WaypointPosition) < 2) return false;
            int entity = type >= 1 && type <= 3 ? Function.Call<int>(Hash.GET_BLIP_INFO_ID_ENTITY_INDEX, handle) : 0;
            if (entity == me.Handle) return false;
            blip = new ObservedBlip(handle, sprite, Function.Call<int>(Hash.GET_BLIP_COLOUR, handle), type, entity, ToCore(p));
            return true;
        }

        public bool MatchesGate(RaceGate gate) => CurrentProfile?.Stage != null && _blips.Any(blip =>
            blip.Sprite == CurrentProfile.Stage.GateSprite && blip.Color == CurrentProfile.Stage.GateColor &&
            blip.Type == 4 && MissionParticipationObjectivePolicy.Within(blip.Position, gate.Position, 5));

        public bool ConfirmsFinish(RaceGate gate) => CurrentProfile?.Stage != null && _blips.Any(blip =>
            blip.Sprite == CurrentProfile.Stage.FinishSprite && blip.Color == CurrentProfile.Stage.FinishColor &&
            blip.Type == 4 && MissionParticipationObjectivePolicy.Within(blip.Position, gate.Position, 8));

        public Ped ReadAuthoredTarget() => _targetSamples >= 2 ? _target : null;

        private Ped FindAuthoredTarget()
        {
            ObjectiveSite site = CurrentProfile?.Cover;
            if (site == null) return null;
            Ped result = null;
            foreach (var blip in _blips)
            {
                if (blip.Type != 2 || blip.Entity == 0 || blip.Color != 1) continue;
                var candidate = Entity.FromHandle(blip.Entity) as Ped;
                if (!Exists(candidate) || candidate.IsDead) continue;
                Ped me = Game.Player.Character;
                bool local = IsAuthoredTarget(candidate, me, site);
                if (!local) continue;
                if (result != null) return null;
                result = candidate;
            }
            return result;
        }

        public static bool IsAuthoredTarget(Ped target, Ped me, ObjectiveSite site) =>
            Exists(me) && Exists(target) && !target.IsDead &&
            MissionParticipationObjectivePolicy.IsBoundHostile(site, Position(target), target.Model.Hash,
                Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, target.Handle),
                Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, target.Handle, me.Handle) == 5,
                target.IsPlayer || target.Handle == me.Handle, HasLos(me, target));

        public void Reset()
        {
            _candidate = CurrentProfile = null;
            _stable = _objectiveSamples = _objectiveHandle = 0;
            _nextScript = _nextBlips = 0;
            _blockedSince = -1;
            _blips.Clear();
            Objective = default;
            Route = null;
            Rival = _target = null;
            _targetCandidate = _targetSamples = 0;
            _stageReady = false;
        }

        public static Vehicle DriverRide(Ped ped)
        {
            if (!Exists(ped) || !ped.IsInVehicle()) return null;
            var ride = ped.CurrentVehicle;
            return Exists(ride) && Function.Call<int>(Hash.GET_PED_IN_VEHICLE_SEAT, ride.Handle, -1, false) == ped.Handle ? ride : null;
        }

        public static bool HasLos(Entity from, Entity to) =>
            Exists(from) && Exists(to) && Function.Call<bool>(Hash.HAS_ENTITY_CLEAR_LOS_TO_ENTITY, from.Handle, to.Handle, 17);
        public static bool Exists(Entity entity) => entity != null && entity.Exists();
        public static Vec3F Position(Entity entity) => ToCore(entity.Position);
        public static Vec3F ToCore(Vector3 p) => new Vec3F(p.X, p.Y, p.Z);
        public static Vector3 Native(Vec3F p) => new Vector3(p.X, p.Y, p.Z);

        internal readonly struct ObservedBlip
        {
            public int Handle { get; }
            public int Sprite { get; }
            public int Color { get; }
            public int Type { get; }
            public int Entity { get; }
            public Vec3F Position { get; }

            public ObservedBlip(int handle, int sprite, int color, int type, int entity, Vec3F position)
            {
                Handle = handle;
                Sprite = sprite;
                Color = color;
                Type = type;
                Entity = entity;
                Position = position;
            }
        }

#if GRANDCOOP_DEVTOOLS
        internal IReadOnlyList<ObservedBlip> CaptureBlips => _blips;
#endif
    }
}
