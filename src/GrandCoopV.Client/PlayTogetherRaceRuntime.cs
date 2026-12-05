using System;
using System.Collections.Generic;
using System.Linq;
using GTA;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client;
using RageCoop.Client.Scripting;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal sealed class PlayTogetherRaceRuntime
    {
        private readonly PlayTogetherGridVehicles _grid;
        private readonly RaceVehicleSync _sync;
        private readonly Func<int, Ped> _peer;
        private readonly Func<PlayTogetherOp, int[][], bool> _send;
        private readonly Dictionary<int, RaceCourseProgress> _scores = new Dictionary<int, RaceCourseProgress>();
        private readonly Dictionary<int, RaceSample> _stageSamples = new Dictionary<int, RaceSample>();
        private readonly HashSet<int> _placed = new HashSet<int>();
        private PlayTogetherMessage _attempt;
        private PlayTogetherMessage _official;
        private PlayTogetherMessage _result;
        private RaceRouteBuffer _route;
        private RaceCourseProgress _prediction;
        private Ped _rival;
        private Vehicle _authoredHostRide;
        private Vehicle _authoredRivalRide;
        private long _started;
        private long _nextSample;
        private long _nextStandings;
        private long _nextResult;
        private long _resultUntil;
        private long _lastRankAt;
        private int _displayRank;
        private int _displayOrdinal;
        private float _displayDistance;
        private bool _seededRoute;
        private bool _hostFinishVerified;
        private bool _seatedReady;
        private bool _lockedOut;
        private bool _sealedGrid;
        private bool _partnerSeenStandings;
        private bool _finishSignal;
        private long _nextGridLook;
        private long _standingsAt;

        public PlayTogetherRaceRuntime(RaceVehicleSync sync, Func<int, Ped> peer, Func<PlayTogetherOp, int[][], bool> send)
        {
            _grid = new PlayTogetherGridVehicles(sync, peer, send);
            _sync = sync;
            _peer = peer;
            _send = send;
        }

        private bool IsRace => _attempt != null && _attempt.Attempt.Kind != ParticipationKind.Objective;
        public bool ActiveRace => IsRace && PlayTogetherSessionPolicy.Active(_attempt.Attempt.Phase);
        public (Vehicle Host, Vehicle Rival) AuthoredRides => (_authoredHostRide, _authoredRivalRide);
        public bool Independent => IsRace && _grid.Assigned != null && !_lockedOut;
        public bool OwnsRaceHud => Independent || (_result != null && PlayTogetherHud.Now < _resultUntil);
        public bool HasConfirmedFinish => _hostFinishVerified;
        public int Elapsed(long now) => _started == 0 ? 0 : (int)Math.Min(PlayTogetherMessage.MaxElapsed, Math.Max(0, now - _started));

        public void Begin(PlayTogetherMessage attempt, long now, bool host)
        {
            _attempt = attempt;
            if (!IsRace) return;
            var a = attempt.Attempt;
            _route = new RaceRouteBuffer(a.Route, a.GateCount);
            _started = now - a.Elapsed;
            if (host) _scores[0] = new RaceCourseProgress();
        }

        public void UpdateAttempt(PlayTogetherMessage msg, bool host)
        {
            var previous = _attempt?.Attempt.Phase;
            _attempt = msg;
            if (!IsRace) return;
            if (msg.Attempt.Phase == RacePhase.Running && previous == RacePhase.Staging)
            {
                if (host)
                {
                    if (!_sealedGrid) _grid.SealGrid();
                    _sealedGrid = true;
                }
                else _lockedOut = !_seatedReady;
            }
        }

        public void Receive(PlayTogetherMessage msg, long now, bool host)
        {
            switch (msg.Op)
            {
                case PlayTogetherOp.Grid:
                    if (!host && _attempt?.Attempt.Phase == RacePhase.Staging) _grid.ReceiveGrid(msg, now);
                    break;
                case PlayTogetherOp.Gates:
                    _route?.Append(msg);
                    break;
                case PlayTogetherOp.Standings:
                    if (!host) { _official = msg; _standingsAt = now; _partnerSeenStandings = true; }
                    break;
                case PlayTogetherOp.Progress:
                    if (host && msg[0][1] == 0)
                    {
                        var ride = _grid.Owned.FirstOrDefault(r => r.Peer == msg.Sender && r.Slot == msg[0][0]);
                        if (ride != null) ride.ReadyHint = true;
                    }
                    break;
                case PlayTogetherOp.Result:
                    _result = msg;
                    _resultUntil = now + 6500;
                    break;
            }
        }

        public RacePhase TickHost(Ped me, PlayTogetherMissionObserver observer, long now, bool blocked)
        {
            var attempt = _attempt.Attempt;
            if (attempt.Phase == RacePhase.Staging)
                return Stage(me, observer, now, blocked);
            if (_sealedGrid && blocked)
                foreach (RaceCourseProgress score in _scores.Values) score.Suspend();
            if (!_sealedGrid || _route == null || !_route.Full) return RacePhase.Aborted;
            bool canContinue = !blocked && observer.StillMatches(attempt.Profile, attempt.Leg);
            if (canContinue && now >= _nextSample)
            {
                _nextSample = now + 100;
                if (!SampleHost(me, observer, now)) return RacePhase.Aborted;
            }
            return Publish(now, canContinue);
        }

        private RacePhase Stage(Ped me, PlayTogetherMissionObserver observer, long now, bool blocked)
        {
            var profile = observer.CurrentProfile;
            var route = observer.Route;
            if (profile?.Stage == null || route == null || Elapsed(now) > 12000) return RacePhase.Aborted;
            if (blocked) return RacePhase.Staging;
            if (!_seededRoute)
            {
                PublishRoute(route);
                _seededRoute = true;
            }
            if (_rival == null && Exists(observer.Rival))
                _rival = observer.Rival;
            if (!Exists(_rival)) return RacePhase.Aborted;
            Vehicle mine = DriverRide(me);
            Vehicle other = DriverRide(_rival);
            if (PlayTogetherProfileCatalog.NeedsVehicle(profile.Medium) &&
                (!Exists(mine) || !Exists(other) || mine.Model.Hash != profile.Stage.HostModel ||
                 other.Model.Hash != profile.Stage.RivalVehicleModel)) return RacePhase.Aborted;
            if (_authoredHostRide == null) _authoredHostRide = mine;
            if (_authoredRivalRide == null) _authoredRivalRide = other;
            if (now >= _nextSample)
            {
                _nextSample = now + 100;
                StageSample(0, me, mine, profile.Medium, route.Gates[0], now, observer);
                StageSample(16, _rival, other, profile.Medium, route.Gates[0], now, observer);
            }
            if (_placed.Contains(0) && _placed.Contains(16))
            {
                if (!_route.Full || !_grid.Owned.Any(r => r.Published && r.Ready &&
                    _grid.IsDriver(r, _peer(r.Peer), true))) return RacePhase.Aborted;
                _grid.SealGrid();
                _sealedGrid = true;
                return RacePhase.Running;
            }
            if (_placed.Count == 0) _grid.TickStage(me, _rival, profile, now);
            return RacePhase.Staging;
        }

        private void StageSample(int slot, Ped ped, Vehicle ride, RaceMedium medium, RaceGate start,
            long now, PlayTogetherMissionObserver observer)
        {
            if (_placed.Contains(slot)) return;
            RaceSample current = Sample(ped, ride, medium, 0, Elapsed(now));
            if (current.Valid && _stageSamples.TryGetValue(slot, out var baseline) &&
                RaceCourseProgress.IsContinuous(baseline, current) &&
                RaceCourseProgress.TryCross(start, baseline.Position, current.Position, out _) && observer.MatchesGate(start))
            {
                _placed.Add(slot);
                var score = Score(slot, 0);
                score.Observe(baseline, _route.Gate, _route.Full);
                score.Observe(current, _route.Gate, _route.Full);
            }
            _stageSamples[slot] = current;
        }

        private void PublishRoute(PlayTogetherRoute route)
        {
            int first = 1;
            while (first <= route.Gates.Count)
            {
                var rows = new List<int[]> { new[] { route.Id, first, (int)RouteCoverage.FullVerifiedCourse } };
                rows.AddRange(route.Gates.Skip(first - 1).Take(8).Select(gate => gate.Encode()));
                _send(PlayTogetherOp.Gates, rows.ToArray());
                first += rows.Count - 1;
            }
        }

        private bool SampleHost(Ped me, PlayTogetherMissionObserver observer, long now)
        {
            int elapsed = Elapsed(now);
            RaceGate final = _route.Gate(_route.GateCount).Value;
            var host = Score(0, 0);
            _finishSignal |= host.NextOrdinal == final.Ordinal && observer.ConfirmsFinish(final);
            Vehicle hostRide = DriverRide(me);
            if (_authoredHostRide != null && hostRide?.Handle != _authoredHostRide.Handle && !_hostFinishVerified) return false;
            Observe(host, me, hostRide, elapsed, 0, AuthoredMedium(me, hostRide));
            if (host.FinishMs > 0 && !_finishSignal) return false;
            _hostFinishVerified |= host.FinishMs > 0 && _finishSignal;

            Vehicle rivalRide = DriverRide(_rival);
            if (_authoredRivalRide == null || rivalRide?.Handle == _authoredRivalRide.Handle)
            {
                var rival = Score(16, 0);
                Observe(rival, _rival, rivalRide, elapsed, 0, AuthoredMedium(_rival, rivalRide));
            }
            foreach (var ride in _grid.Owned)
            {
                var score = Score(ride.Slot, ride.SyncId);
                Ped ped = _peer(ride.Peer);
                bool fresh = !ride.Disqualified && _grid.IsDriver(ride, ped, true);
                if (fresh) Observe(score, ped, _grid.CurrentRide(ride), elapsed, ride.SyncId, ride.Medium);
                else score.Suspend();
            }
            return true;
        }

        private static RaceMedium AuthoredMedium(Ped ped, Vehicle ride)
        {
            if (Exists(ride)) return ride.IsBoat ? RaceMedium.Water :
                (int)ride.ClassType == 13 ? RaceMedium.Cycle : RaceMedium.Road;
            if (Exists(ped) && Function.Call<bool>(Hash.IS_PED_SWIMMING, ped.Handle)) return RaceMedium.Swim;
            return RaceMedium.Foot;
        }

        private void Observe(RaceCourseProgress score, Ped ped, Vehicle ride, int elapsed, int id, RaceMedium medium) =>
            score.Observe(Sample(ped, ride, medium, id, elapsed), _route.Gate, _route.Full);

        private static RaceSample Sample(Ped ped, Vehicle ride, RaceMedium medium, int id, int elapsed)
        {
            if (!Exists(ped) || ped.IsDead || (PlayTogetherProfileCatalog.NeedsVehicle(medium) && !Exists(ride)))
                return new RaceSample(default, elapsed, medium, id, false);
            return new RaceSample(Position(ride ?? (Entity)ped), elapsed, medium, id);
        }

        private RaceCourseProgress Score(int slot, int id)
        {
            if (!_scores.TryGetValue(slot, out var score)) _scores[slot] = score = new RaceCourseProgress(id);
            return score;
        }

        private RacePhase Publish(long now, bool canContinue)
        {
            int elapsed = Elapsed(now);
            RacePhase phase = _attempt.Attempt.Phase;
            if (_result != null) return RacePhase.Closed;

            var entries = new List<RaceStanding>
            {
                Standing(0, API.LocalPlayerID, elapsed, false),
                Standing(16, 0, elapsed, false)
            };
            entries.AddRange(_grid.Owned.Where(r => r.Published && r.Ready && API.Players.ContainsKey(r.Peer))
                .Select(r => Standing(r.Slot, r.Peer, elapsed, r.Disqualified)));
            bool terminal = _hostFinishVerified && RaceStandings.ShouldSettle(elapsed, Score(0, 0).FinishMs,
                entries.All(e => e.Status == RaceEntrantStatus.Finished || e.Status == RaceEntrantStatus.Dnf), canContinue);
            if (terminal)
                entries = entries.Select(e => e.Status == RaceEntrantStatus.Finished ? e :
                    new RaceStanding(e.Slot, e.Peer, e.Next, e.LastCrossMs, 0, e.Distance, RaceEntrantStatus.Dnf)).ToList();

            var ranked = RaceStandings.Rank(entries, _route.Full && _attempt.Attempt.Kind == ParticipationKind.RankedRace);
            if (now >= _nextStandings)
            {
                _nextStandings = now + 200;
                var rows = new List<int[]> { new[] { elapsed, entries[0].Next } };
                rows.AddRange(ranked.Select(e => e.Encode()));
                _send(PlayTogetherOp.Standings, rows.ToArray());
            }
            if (phase == RacePhase.Running) return _hostFinishVerified ? RacePhase.Finishing : phase;
            if (terminal && now >= _nextResult)
            {
                _nextResult = now + 500;
                bool official = RaceStandings.IsAwardable(_route.Full, _hostFinishVerified, ranked.Count) &&
                    _attempt.Attempt.Kind == ParticipationKind.RankedRace;
                var rows = new List<int[]> { new[] { official ? 0 : 1 } };
                if (official)
                    rows.AddRange(ranked.OrderBy(e => e.Slot).Select(e => new[] { e.Slot, e.Peer, e.Rank, e.FinishMs, 0 }));
                _send(PlayTogetherOp.Result, rows.ToArray());
            }
            return phase;
        }

        private RaceStanding Standing(int slot, int peer, int elapsed, bool disqualified)
        {
            var score = Score(slot, 0);
            RaceEntrantStatus status = score.FinishMs > 0 ? RaceEntrantStatus.Finished :
                disqualified || (_hostFinishVerified && elapsed - score.LastSampleMs > 5000) ? RaceEntrantStatus.Dnf :
                score.LastSampleMs < 0 ? RaceEntrantStatus.Staged :
                elapsed - score.LastSampleMs > RaceCourseProgress.MaxSampleGapMs ? RaceEntrantStatus.Stale : RaceEntrantStatus.Racing;
            return new RaceStanding(slot, peer, score.NextOrdinal, score.LastCrossMs, score.FinishMs, score.Distance, status);
        }

        public void TickPartner(long now, bool blocked)
        {
            if (_attempt?.Attempt.Phase == RacePhase.Staging)
            {
                _grid.ExpireAssignment(now);
                if (_grid.Assigned == null) _seatedReady = false;
            }
            if (!Independent) return;
            var ride = _grid.Assigned;
            var phase = _attempt.Attempt.Phase;
            Ped me = Game.Player.Character;
            if (now >= _nextGridLook && _rival == null && phase == RacePhase.Staging)
            {
                _nextGridLook = now + 250;
                var profile = PlayTogetherProfileCatalog.Find(_attempt.Attempt.Profile, _attempt.Attempt.Leg);
                _rival = FindRival(me, profile?.Stage, _peer, allowStreamed: true);
                _authoredRivalRide = DriverRide(_rival);
            }
            if (blocked || !_grid.IsDriver(ride, me, false))
            {
                _prediction?.Suspend();
                return;
            }
            int elapsed = Elapsed(now);
            Vehicle assigned = _grid.CurrentRide(ride);
            if (phase == RacePhase.Staging)
            {
                if (now >= ride.Until || Vec3F.DistanceSquared(Position(assigned ?? (Entity)me), ride.Position) > 25) return;
                if (!_seatedReady) _seatedReady = Hint(ride, 0, elapsed, Position(assigned ?? (Entity)me));
                _stageSamples[ride.Slot] = Sample(me, assigned, ride.Medium, ride.SyncId, elapsed);
                return;
            }
            if (now < _nextSample) return;
            _nextSample = now + 100;
            if (_prediction == null)
            {
                _prediction = new RaceCourseProgress(ride.SyncId);
                if (_stageSamples.TryGetValue(ride.Slot, out var seed)) _prediction.Observe(seed, _route.Gate, _route.Full);
            }
            if (_prediction.Observe(Sample(me, assigned, ride.Medium, ride.SyncId, elapsed), _route.Gate, _route.Full) > 0)
                Hint(ride, _prediction.NextOrdinal - 1, elapsed, Position(assigned ?? (Entity)me));
        }

        private bool Hint(PlayTogetherGridVehicles.Ride ride, int ordinal, int elapsed, Vec3F p) =>
            _send(PlayTogetherOp.Progress, new[]
            {
                new[] { ride.Slot, ordinal, elapsed, ride.SyncId, RaceGeometry.Dm(p.X), RaceGeometry.Dm(p.Y), RaceGeometry.Dm(p.Z) }
            });

        public bool TryRaceRide(bool blocked)
        {
            if (!IsRace || (!Independent && _attempt.Attempt.Phase != RacePhase.Staging)) return false;
            if (!blocked && _attempt.Attempt.Phase == RacePhase.Staging)
                _grid.TrySeat(Game.Player.Character, PlayTogetherHud.Now);
            return true;
        }

        public void RecoverRoute(long now, Action<long, int, int> recover)
        {
            if (!IsRace) return;
            if (_route != null && _route.Frontier < _route.GateCount &&
                (_route.Coverage == RouteCoverage.FullVerifiedCourse || _route.Frontier == 0 ||
                 (_official != null && _official[0][1] > _route.Frontier)))
            {
                int first = _route.Frontier + 1;
                recover(now, first, Math.Min(8, _route.GateCount - first + 1));
            }
        }

        public void Draw(long now, bool host)
        {
            if (!IsRace) return;
            var ride = _grid.Assigned;
            if (_attempt.Attempt.Phase == RacePhase.Staging)
            {
                if (!host && ride != null && now < ride.Until && !_seatedReady)
                    PlayTogetherHud.Grid(ride.Position, ride.Slot, ride.Model != 0);
                return;
            }
            if (!host && ride != null && !_lockedOut) DrawPartner(ride, now);
            else if (host && _grid.Owned.Any(r => r.Ready && !r.Disqualified) && _scores.TryGetValue(0, out var local))
                PlayTogetherHud.Text("Co-op gates  " + (local.NextOrdinal - 1) + " / " + _route.GateCount, 0.16f);
        }

        private void DrawPartner(PlayTogetherGridVehicles.Ride ride, long now)
        {
            var local = _official == null ? null : Enumerable.Range(1, _official.RowCount - 1).Select(i => _official[i])
                .FirstOrDefault(row => row[0] == ride.Slot && row[2] == API.LocalPlayerID);
            int officialNext = local?[3] ?? 1;
            int next = Math.Max(officialNext, _prediction?.NextOrdinal ?? 1);
            int rank = now - _standingsAt <= RaceStandings.StaleRankMs ? local?[4] ?? 0 : 0;
            int status = local?[5] ?? (int)RaceEntrantStatus.Staged;
            bool finished = status == (int)RaceEntrantStatus.Finished || (_prediction?.FinishMs ?? 0) > 0;
            bool dnf = status == (int)RaceEntrantStatus.Dnf;
            if (rank != 0 && (status == (int)RaceEntrantStatus.Racing || status == (int)RaceEntrantStatus.Finished))
            {
                float traveled = _prediction?.Distance ?? 0;
                if (_displayRank == 0 || _displayOrdinal != next || finished ||
                    Math.Abs(traveled - _displayDistance) >= RaceStandings.DisplayHysteresisMeters)
                {
                    _displayRank = rank;
                    _displayOrdinal = next;
                    _displayDistance = traveled;
                }
                _lastRankAt = now;
            }
            if (dnf || now - _lastRankAt > RaceStandings.StaleRankMs || !_route.Full) _displayRank = 0;
            if (!finished && !dnf && _route.Gate(next) is RaceGate gate) PlayTogetherHud.Gate(gate);
            string placement = _displayRank > 0 ? PlayTogetherHud.Ordinal(_displayRank) + " / " +
                ((_official?.RowCount ?? 1) - 1) + "   " : "";
            string result = dnf ? "DNF" : finished ? "Finished" : (next - 1) + " / " + _route.GateCount;
            string prefix = _route.Full && _attempt.Attempt.Kind == ParticipationKind.RankedRace ? "" : "Practice   ";
            if (_partnerSeenStandings || _prediction != null) PlayTogetherHud.Text(prefix + placement + result, 0.16f);
        }

        public void DrawResult(long now, bool host)
        {
            if (_result == null || now >= _resultUntil || host) return;
            for (int i = 1; i < _result.RowCount; i++)
            {
                var row = _result[i];
                if (row[1] != API.LocalPlayerID) continue;
                string place = row[2] == 0 ? "DNF" : PlayTogetherHud.Ordinal(row[2]) + "   " +
                    TimeSpan.FromMilliseconds(row[3]).ToString(@"m\:ss\.fff");
                PlayTogetherHud.Text(row[4] > 0 ? place + "   +$" + row[4] : place, 0.16f);
                return;
            }
        }

        public void ApplyVehicleShield(bool host, int hostId)
        {
            if (!IsRace) return;
            Vehicle hostRide = host ? _authoredHostRide : DriverRide(_peer(hostId));
            _grid.Shield(new[] { hostRide, _authoredRivalRide }, host);
        }

#if GRANDCOOP_DEVTOOLS
        public void CaptureResources(Action<string, PlayTogetherGridVehicles.Ride> record) => _grid.Capture = record;
#endif
        public bool ProtectVehicle(Vehicle vehicle, int id) => _grid.Protects(vehicle, id);
        public bool ProtectHandle(int handle) => _grid.ProtectsHandle(handle);
        public void TickRetiring() => _grid.TickRetiring();

        public void Clear(bool relinquish, bool retainResult)
        {
            _grid.Clear(relinquish);
            _attempt = _official = null;
            if (!retainResult) _result = null;
            _route = null;
            _prediction = null;
            _rival = null;
            _authoredHostRide = _authoredRivalRide = null;
            _started = _nextSample = _nextStandings = _nextResult = _nextGridLook = _lastRankAt = _standingsAt = 0;
            _displayRank = _displayOrdinal = 0;
            _displayDistance = 0;
            _seededRoute = _hostFinishVerified = _finishSignal = _seatedReady = _lockedOut = _sealedGrid = _partnerSeenStandings = false;
            _scores.Clear();
            _stageSamples.Clear();
            _placed.Clear();
        }
    }
}
