using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using GrandCoopV.Core;
using GrandCoopV.Protocol;

namespace GrandCoopV.WireTest
{
    internal static partial class PlayTogetherScenarios
    {
        private const int WireHostPed = 300201;
        private const int WirePartnerPed = 300211;
        private const int HostRide = 310201;
        private const int RivalRide = 310202;
        private const int AssignedRide = 310203;
        private const int RivalPed = 300202;
        private const int TargetPed = 300203;
        private const int Freemode = 0x705E61F2;
        private const int Franklin = unchecked((int)0x9B22DBAF);

        internal static int RaceSim(string host, int port, string role, string fixturePath, string password)
        {
            try
            {
                Require(role == "host" || role == "partner", "race-sim role must be host or partner");
                Fixture fixture = fixturePath == "synthetic" ? Fixture.Synthetic() :
                    JsonSerializer.Deserialize<Fixture>(File.ReadAllText(fixturePath), new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });
                Require(fixture != null && fixture.Validate(), "fixture fields, route or timing are invalid");
                bool hostMode = role == "host";
                using var wire = new RageCoopWirePeer(hostMode ? "WireHost" : "WireRacePartner",
                    hostMode ? WireHostPed : WirePartnerPed, password);
                var traffic = new Traffic();
                wire.OnRawDataPacket = traffic.Receive;
                Require(wire.Connect(host, port), "race-sim could not connect");
                Hello(wire);
                var session = WaitFor(wire, PlayTogetherOp.Session);
                if (hostMode)
                {
                    if (wire.IsHost != true)
                    {
                        wire.SendCustomEvent(CoopEvents.HostSwap, "CLAIM");
                        session = WaitFor(wire, PlayTogetherOp.Session, m => m.Sender == wire.PedId);
                    }
                    return new WireHostRace(wire, traffic, fixture).Run(session);
                }
                Require(wire.IsHost == false && session[0][0] == 1, "start the capable GTA Host session before the wire Partner");
                return RunWirePartner(wire, traffic, fixture, session);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is JsonException)
            {
                Console.Error.WriteLine("[race-sim] " + ex.Message);
                return 1;
            }
        }

        private static int RunWirePartner(RageCoopWirePeer wire, Traffic traffic, Fixture fixture, PlayTogetherMessage session)
        {
            var clock = Stopwatch.StartNew();
            PlayTogetherMessage attempt = null;
            PlayTogetherMessage assignment = null;
            RaceCourseProgress score = null;
            RaceRouteBuffer route = null;
            long entered = 0;
            int releasedAt = 0;
            int frames = 0, sequence = 0, recovery = 0, contacted = 0;
            bool progressStarted = false;
            for (long nextRecover = 0; clock.ElapsedMilliseconds < fixture.DurationMs;)
            {
                long now = clock.ElapsedMilliseconds;
                foreach (var packet in Messages(wire.DrainCustomEvents()))
                {
                    if (packet.Op == PlayTogetherOp.Session)
                    {
                        if (!packet.Scope.Equals(session.Scope))
                        { attempt = assignment = null; score = null; route = null; contacted = 0; }
                        session = packet;
                        continue;
                    }
                    if (!packet.Scope.MatchesSession(session.Scope) || packet.Sender != session.Sender) continue;
                    if (packet.Op == PlayTogetherOp.Attempt)
                    {
                        if (attempt == null || !packet.Scope.Equals(attempt.Scope))
                        {
                            assignment = null;
                            progressStarted = false;
                            score = null;
                            sequence = recovery = contacted = 0;
                            entered = now - packet.Attempt.Elapsed;
                            releasedAt = 0;
                            route = new RaceRouteBuffer(packet.Attempt.Route, packet.Attempt.GateCount);
                        }
                        if (packet.Attempt.Phase == RacePhase.Running && releasedAt == 0)
                            releasedAt = Math.Max(1, packet.Attempt.Elapsed);
                        attempt = packet;
                        if (!PlayTogetherSessionPolicy.Active(packet.Attempt.Phase)) assignment = null;
                    }
                    if (attempt == null || !packet.Scope.Equals(attempt.Scope)) continue;
                    if (packet.Op == PlayTogetherOp.Grid && packet.Grid.Peer == wire.PedId)
                    {
                        assignment = packet;
                        score ??= new RaceCourseProgress(packet.Grid.SyncId);
                        Console.WriteLine("[race-sim] Grid " + packet.Grid.Slot + ", sync ID " + packet.Grid.SyncId);
                    }
                    if (packet.Op == PlayTogetherOp.Gates) route?.Append(packet);
                    if (packet.Op == PlayTogetherOp.Result)
                    {
                        Console.WriteLine("[race-sim] Result " + packet.Encode()[7]);
                        return 0;
                    }
                    if (packet.Op == PlayTogetherOp.Objectives && fixture.Cover != null)
                    {
                        for (int i = 1; i < packet.RowCount; i++)
                            if ((packet[i][8] & 1) != 0 && contacted == 0) contacted = packet[i][0];
                    }
                }

                bool full = frames++ % 7 == 0;
                Vec3F waiting = fixture.Cover != null && contacted != 0 ? Fixture.Point(fixture.Cover) : Fixture.Point(fixture.Grid);
                if (assignment != null && attempt != null && score != null &&
                    (assignment.Grid.SyncId == 0 || traffic.HasVehicle(assignment.Grid.SyncId, assignment.Grid.Model)))
                {
                    var g = assignment.Grid;
                    var p = new Vec3F(g.X / 10f, g.Y / 10f, g.Z / 10f);
                    int elapsed = (int)Math.Max(0, now - entered);
                    if (attempt.Attempt.Phase == RacePhase.Running || attempt.Attempt.Phase == RacePhase.Finishing)
                    {
                        var run = PositionAlong(fixture, p, elapsed - releasedAt, 1.0f);
                        p = run.Position;
                        Drive(wire, g.SyncId, Freemode, g.Model, p, run.Heading, run.Velocity, full);
                        if (score.Observe(new RaceSample(p, elapsed, g.Medium, g.SyncId), route.Gate, route.Full) > 0)
                            Send(wire, PlayTogetherOp.Progress, attempt.Scope, ++sequence, Progress(g.Slot, score.NextOrdinal - 1, elapsed, g.SyncId, p));
                    }
                    else if (attempt.Attempt.Phase == RacePhase.Staging)
                    {
                        Drive(wire, g.SyncId, Freemode, g.Model, p, g.Heading / 10f, default, full);
                        score.Observe(new RaceSample(p, elapsed, g.Medium, g.SyncId), _ => null, false);
                        if (!progressStarted && sequence == 0 && full)
                        {
                            Send(wire, PlayTogetherOp.Progress, attempt.Scope, ++sequence, Progress(g.Slot, 0, elapsed, g.SyncId, p));
                            progressStarted = true;
                        }
                    }
                }
                else
                {
                    Drive(wire, 0, Freemode, 0, waiting, fixture.Heading, default, full);
                    if (contacted > 0 && full)
                    {
                        Send(wire, PlayTogetherOp.Contact, attempt.Scope, 1,
                            new[] { contacted, RaceGeometry.Dm(waiting.X), RaceGeometry.Dm(waiting.Y), RaceGeometry.Dm(waiting.Z) });
                        contacted = -contacted;
                    }
                }
                if (route != null && attempt != null && PlayTogetherSessionPolicy.Active(attempt.Attempt.Phase) &&
                    route.Frontier < route.GateCount && now >= nextRecover)
                {
                    nextRecover = now + 1050;
                    Send(wire, PlayTogetherOp.Recover, attempt.Scope, ++recovery,
                        new[] { route.Frontier + 1, Math.Min(8, route.GateCount - route.Frontier) });
                }
                Thread.Sleep(100);
            }
            Console.Error.WriteLine("[race-sim] Partner ran to the fixture deadline without a result.");
            return 3;
        }

        private sealed class WireHostRace
        {
            private readonly RageCoopWirePeer _wire;
            private readonly Traffic _traffic;
            private readonly Fixture _fixture;
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private readonly Dictionary<PlayTogetherOp, int> _sequences = new Dictionary<PlayTogetherOp, int>();
            private readonly RaceCourseProgress _hostProgress = new RaceCourseProgress();
            private readonly RaceCourseProgress _rivalProgress = new RaceCourseProgress();
            private readonly RaceCourseProgress _partnerProgress = new RaceCourseProgress(AssignedRide);
            private PlayTogetherScope _scope;
            private int _partner;
            private int _frames;
            private int _runningAt;
            private bool _ready;
            private bool _givenRide;
            private bool _partnerOwnsRide;
            private bool _contacted;
            private bool _settled;
            private RacePhase _phase = RacePhase.Staging;

            public WireHostRace(RageCoopWirePeer wire, Traffic traffic, Fixture fixture)
            { _wire = wire; _traffic = traffic; _fixture = fixture; }

            public int Run(PlayTogetherMessage session)
            {
                Send(_wire, PlayTogetherOp.SetMode, session.Scope, 1, new[] { 2 });
                session = WaitFor(_wire, PlayTogetherOp.Session, m => m[0][1] == 2);
                _scope = new PlayTogetherScope(session.Scope.Epoch, session.Scope.Revision, 1);
                Console.WriteLine("[race-sim] Wire Host ready. Connect GTA as Partner and approach " + string.Join(",", _fixture.Grid));
                while (_partner == 0 && _clock.ElapsedMilliseconds < _fixture.DurationMs)
                {
                    SendActorStreams(0);
                    _partner = _traffic.NearbyPartner(Fixture.Point(_fixture.Grid));
                    Thread.Sleep(100);
                }
                Require(_partner != 0, "no streamed Partner within the test grid area");
                _clock.Restart();
                SendAttempt(0);
                SendGates();
                for (int nextHeartbeat = 1000, nextStandings = 0, nextGrid = 0, nextResult = 0;
                    _clock.ElapsedMilliseconds < _fixture.DurationMs;)
                {
                    int now = (int)_clock.ElapsedMilliseconds;
                    ProcessIncoming();
                    if (_settled)
                    {
                        _phase = RacePhase.Closed;
                        SendAttempt(now);
                        Thread.Sleep(1200);
                        return 0;
                    }
                    if (_phase == RacePhase.Staging)
                    {
                        if (now >= nextGrid) { nextGrid = now + 1000; Assign(); }
                        if (now >= _fixture.StagingMs && _ready)
                        {
                            _phase = RacePhase.Running;
                            _runningAt = now;
                            SendAttempt(now);
                        }
                        if (now > _fixture.StagingMs + 15000)
                            throw new InvalidOperationException("staging timed out waiting for exact driver ownership");
                    }
                    if (now >= nextHeartbeat)
                    {
                        nextHeartbeat = now + 1000;
                        SendAttempt(now);
                        SendObjective();
                    }
                    SendActorStreams(now);
                    if (_phase != RacePhase.Staging)
                    {
                        SamplePartner(now);
                        var rows = Score(now);
                        bool finishing = _hostProgress.FinishMs > 0;
                        bool terminal = RaceStandings.ShouldSettle(now, _hostProgress.FinishMs,
                            rows.All(e => e.Status == RaceEntrantStatus.Finished || e.Status == RaceEntrantStatus.Dnf), true);
                        if (terminal)
                            rows = rows.Select(x => x.FinishMs > 0 ? x : new RaceStanding(x.Slot, x.Peer, x.Next, 0,
                                0, x.Distance, RaceEntrantStatus.Dnf)).ToList();
                        var ordered = RaceStandings.Rank(rows, true);
                        if (now >= nextStandings)
                        {
                            nextStandings = now + 220;
                            Publish(PlayTogetherOp.Standings, new[] { new[] { now, _hostProgress.NextOrdinal } }
                                .Concat(ordered.Select(s => s.Encode())).ToArray());
                        }
                        if (finishing && _phase == RacePhase.Running)
                        {
                            _phase = RacePhase.Finishing;
                            SendAttempt(now);
                        }
                        if (terminal && now >= nextResult)
                        {
                            nextResult = now + 750;
                            Publish(PlayTogetherOp.Result, _fixture.Ranked
                                ? new[] { new[] { 0 } }.Concat(ordered.OrderBy(s => s.Slot)
                                    .Select(s => new[] { s.Slot, s.Peer, s.Rank, s.FinishMs, 0 })).ToArray()
                                : new[] { new[] { 1 } });
                        }
                    }
                    Thread.Sleep(100);
                }
                throw new InvalidOperationException("Host fixture timed out");
            }

            private void ProcessIncoming()
            {
                foreach (var msg in Messages(_wire.DrainCustomEvents()))
                {
                    if (msg.Op == PlayTogetherOp.Session && msg.Sender != _wire.PedId)
                        throw new InvalidOperationException("wire Host was replaced");
                    if (!msg.Scope.Equals(_scope)) continue;
                    if (msg.Op == PlayTogetherOp.Progress && msg.Sender == _partner && msg[0][1] == 0 &&
                        msg[0][3] == AssignedRide) _givenRide = true;
                    if (msg.Op == PlayTogetherOp.Contact && msg.Sender == _partner && _fixture.Cover != null && !_contacted &&
                        _traffic.ContactNearCover(_partner, Fixture.Point(_fixture.Cover), RaceGeometry.ReadPoint(msg[0], 1)))
                    {
                        _contacted = true;
                        Console.WriteLine("[race-sim] Valid contact from " + msg.Sender);
                    }
                    if (msg.Op == PlayTogetherOp.Result && !_settled)
                    {
                        _settled = true;
                        Console.WriteLine("[race-sim] Result " + msg.Encode()[7]);
                    }
                }
                _partnerOwnsRide |= _traffic.IsDriving(_partner, AssignedRide, out _);
                _ready |= _givenRide && _partnerOwnsRide;
            }

            private void SamplePartner(int now)
            {
                if (!_traffic.IsDriving(_partner, AssignedRide, out var p))
                { _partnerProgress.Suspend(); return; }
                _partnerProgress.Observe(new RaceSample(p, now, RaceMedium.Road, AssignedRide),
                    _fixture.GateAt, true);
            }

            private List<RaceStanding> Score(int elapsed) => new List<RaceStanding>
            {
                Row(0, _wire.PedId, _hostProgress, elapsed), Row(16, 0, _rivalProgress, elapsed),
                Row(1, _partner, _partnerProgress, elapsed)
            };

            private static RaceStanding Row(int slot, int peer, RaceCourseProgress progress, int elapsed) =>
                new RaceStanding(slot, peer, progress.NextOrdinal, progress.LastCrossMs, progress.FinishMs,
                    progress.Distance, progress.FinishMs > 0 ? RaceEntrantStatus.Finished :
                    elapsed - progress.LastSampleMs > 500 ? RaceEntrantStatus.Stale : RaceEntrantStatus.Racing);

            private void SendActorStreams(int now)
            {
                int elapsed = _phase == RacePhase.Staging ? 0 : now - _runningAt;
                bool full = _frames++ % 8 == 0;
                var host = PositionAlong(_fixture, Fixture.Point(_fixture.Host), elapsed, 0.83f);
                var rival = PositionAlong(_fixture, Fixture.Point(_fixture.Rival), elapsed, 1.08f);
                Drive(_wire, HostRide, Franklin, _fixture.VehicleModel, host.Position, host.Heading, host.Velocity, full);
                Drive(_wire, RivalRide, _fixture.RivalPedModel, _fixture.RivalVehicleModel, rival.Position,
                    rival.Heading, rival.Velocity, full, RivalPed);
                _hostProgress.Observe(new RaceSample(host.Position, now, RaceMedium.Road, HostRide), _fixture.GateAt, true);
                _rivalProgress.Observe(new RaceSample(rival.Position, now, RaceMedium.Road, RivalRide), _fixture.GateAt, true);
                if (_fixture.Target != null)
                    Drive(_wire, 0, _fixture.TargetModel, 0, Fixture.Point(_fixture.Target), _fixture.Heading, default, full, TargetPed);
                if (full)
                    _wire.SendCustomEvent(CoopEvents.HostState, new HostStateMessage(0, 600, 0, 0, false, 0, 0, 0,
                        false, 0, false, "", "", true, host.Position.X, host.Position.Y, host.Position.Z, 5, 100, "").Encode());
            }

            private void Assign()
            {
                Vec3F p = Fixture.Point(_fixture.Grid);
                if (!_partnerOwnsRide)
                    _wire.SendVehicleSync(AssignedRide, V(p), default, Quat.FromYawDeg(_fixture.Heading), 1, true, _fixture.VehicleModel);
                Publish(PlayTogetherOp.Grid, new[] { _partner, 1, AssignedRide, _fixture.VehicleModel, 1,
                    RaceGeometry.Dm(p.X), RaceGeometry.Dm(p.Y), RaceGeometry.Dm(p.Z), RaceGeometry.Heading10(_fixture.Heading), 3000 });
            }

            private void SendObjective()
            {
                if (_fixture.Target == null) return;
                Vec3F p = Fixture.Point(_fixture.Target);
                Vec3F c = Fixture.Point(_fixture.Cover);
                Publish(PlayTogetherOp.Objectives, new[] { 1 },
                    new[] { 1, 1, TargetPed, _fixture.TargetModel, RaceGeometry.Dm(p.X), RaceGeometry.Dm(p.Y), RaceGeometry.Dm(p.Z), 50, 1 },
                    new[] { 2, 0, 0, 0, RaceGeometry.Dm(c.X), RaceGeometry.Dm(c.Y), RaceGeometry.Dm(c.Z), 50, 8 });
            }

            private void SendAttempt(int now) => Publish(PlayTogetherOp.Attempt, new[] { (int)_phase,
                _fixture.Profile, _fixture.Leg, _fixture.Ranked ? 2 : 1, _fixture.Route, now,
                _fixture.Gates.Length, _phase == RacePhase.Closed || _phase == RacePhase.Finishing ? 1 : 0 });

            private void SendGates()
            {
                var starts = Enumerable.Range(0, (_fixture.Gates.Length + 7) / 8).Select(i => 1 + i * 8);
                if (_fixture.ReverseChunks) starts = starts.Reverse();
                foreach (int start in starts)
                    Publish(PlayTogetherOp.Gates, new[] { new[] { _fixture.Route, start, 1 } }
                        .Concat(_fixture.Gates.Skip(start - 1).Take(8)).ToArray());
            }

            private void Publish(PlayTogetherOp op, params int[][] rows)
            {
                int seq = _sequences.TryGetValue(op, out int previous) ? previous + 1 : 1;
                _sequences[op] = seq;
                Send(_wire, op, _scope, seq, rows);
            }
        }

        private static int[] Progress(int slot, int ordinal, int elapsed, int id, Vec3F p) =>
            new[] { slot, ordinal, elapsed, id, RaceGeometry.Dm(p.X), RaceGeometry.Dm(p.Y), RaceGeometry.Dm(p.Z) };

        private static Vec3 V(Vec3F p) => new Vec3(p.X, p.Y, p.Z);
        private static void Drive(RageCoopWirePeer peer, int vehicle, int pedModel, int model, Vec3F p, float heading,
            Vec3F velocity, bool full, int ped = 0)
        {
            if (vehicle != 0) peer.SendVehicleSync(vehicle, V(p), V(velocity), Quat.FromYawDeg(heading), 1, full, model);
            peer.SendPedSync(V(p), heading, full, pedModel, 0xA2719263u, speed: vehicle != 0 ? (byte)4 : (byte)0,
                vehId: vehicle, velocity: V(velocity), entityId: ped);
        }

        private static (Vec3F Position, Vec3F Velocity, float Heading) PositionAlong(Fixture f, Vec3F from, int elapsed, float speed)
        {
            if (elapsed <= 0) return (from, default, f.Heading);
            float distance = elapsed / 1000f * f.MetersPerSecond * speed;
            Vec3F previous = from;
            foreach (RaceGate boundary in f.Decoded)
            {
                Vec3F to = boundary.Position + boundary.Forward * (boundary.Finish ? 7 : 0.25f);
                Vec3F segment = to - previous;
                float length = segment.Length();
                if (length > 0.01f && distance <= length)
                {
                    Vec3F direction = segment * (1 / length);
                    float heading = (float)(Math.Atan2(-direction.X, direction.Y) * 180 / Math.PI);
                    return (previous + direction * distance, direction * (f.MetersPerSecond * speed), heading);
                }
                distance -= length;
                previous = to;
            }
            return (previous, default, f.Heading);
        }

        private sealed class Fixture
        {
            public int Profile { get; set; } = 1;
            public int Leg { get; set; } = 1;
            public int Route { get; set; } = 32000;
            public int VehicleModel { get; set; } = unchecked((int)0x2BEC3CBE); // Buffalo 2
            public int RivalVehicleModel { get; set; } = unchecked((int)0x2BEC3CBE);
            public int RivalPedModel { get; set; } = unchecked((int)0x65B93076); // Lamar
            public int TargetModel { get; set; } = unchecked((int)0xF1E823A2);
            public bool Ranked { get; set; }
            public bool ReverseChunks { get; set; } = true;
            public float Heading { get; set; }
            public float MetersPerSecond { get; set; } = 14;
            public int StagingMs { get; set; } = 6000;
            public int DurationMs { get; set; } = 90000;
            public float[] Host { get; set; }
            public float[] Rival { get; set; }
            public float[] Grid { get; set; }
            public float[] Target { get; set; }
            public float[] Cover { get; set; }
            public int[][] Gates { get; set; }
            internal IReadOnlyList<RaceGate> Decoded { get; private set; }

            public static Fixture Synthetic() => new Fixture
            {
                Host = new[] { -1267f, -3035f, 14f }, Rival = new[] { -1263f, -3035f, 14f },
                Grid = new[] { -1259f, -3035f, 14f },
                Gates = Enumerable.Range(1, 10).Select(n => new[] { n, -12630, -30350 + 85 * n, 140,
                    0, 0, 75, 25, 1, n == 10 ? 1 : 0 }).ToArray()
            };

            public bool Validate()
            {
                if (Profile < 1 || Profile > 32767 || Leg < 1 || Leg > 32767 || Route < 1 || Route > 32767 ||
                    VehicleModel == 0 || RivalVehicleModel == 0 || RivalPedModel == 0 ||
                    !(Heading >= 0 && Heading < 360) || !(MetersPerSecond > 0 && MetersPerSecond <= 60) ||
                    StagingMs < 1000 || StagingMs > 20000 || DurationMs < 5000 || DurationMs > 300000 ||
                    !ValidPoint(Host) || !ValidPoint(Rival) || !ValidPoint(Grid) ||
                    (Target == null ? Cover != null : !ValidPoint(Target) || !ValidPoint(Cover) || TargetModel == 0) ||
                    Gates == null || Gates.Length < 2 || Gates.Length > PlayTogetherMessage.MaxGates ||
                    Gates.Any(row => row == null || row.Length != 10 || row[8] != 1)) return false;
                var scope = new PlayTogetherScope(1, 1, 1);
                for (int first = 1; first <= Gates.Length; first += 8)
                {
                    var rows = new[] { new[] { Route, first, 1 } }.Concat(Gates.Skip(first - 1).Take(8)).ToArray();
                    if (!PlayTogetherMessage.TryDecode(PlayTogetherMessage.Encode(PlayTogetherOp.Gates, 0, scope, first, rows), out _))
                        return false;
                }
                Decoded = Array.AsReadOnly(Gates.Select(RaceGate.Decode).ToArray());
                return Decoded.Select((g, i) => g.Finish == (i + 1 == Gates.Length)).All(valid => valid);
            }

            internal RaceGate? GateAt(int i) => i > 0 && i <= Decoded.Count ? Decoded[i - 1] : null;
            internal static Vec3F Point(float[] p) => new Vec3F(p[0], p[1], p[2]);
            private static bool ValidPoint(float[] p) => p?.Length == 3 && RaceGeometry.WorldPoint(Point(p));
        }

        private sealed class Traffic
        {
            private readonly ConcurrentDictionary<int, (int Owner, int Model, Vec3F Pos, long At)> _vehicles = new();
            private readonly ConcurrentDictionary<int, (int Vehicle, int Seat, Vec3F Pos, long At)> _players = new();
            private readonly Stopwatch _clock = Stopwatch.StartNew();

            public void Receive(byte type, byte[] bytes)
            {
                if (type == 24 && bytes.Length >= 22)
                {
                    int id = BitConverter.ToInt32(bytes, 0);
                    int owner = BitConverter.ToInt32(bytes, 4);
                    ushort flags = BitConverter.ToUInt16(bytes, 8);
                    int model = (flags & 0x2000) != 0 && bytes.Length >= 78 ? BitConverter.ToInt32(bytes, 74) :
                        _vehicles.TryGetValue(id, out var previous) ? previous.Model : 0;
                    _vehicles[id] = (owner, model, ReadPoint(bytes, 10), _clock.ElapsedMilliseconds);
                }
                if (type != 23 || bytes.Length < 27 || (BitConverter.ToUInt16(bytes, 8) & 0x10) != 0) return;
                int player = BitConverter.ToInt32(bytes, 0);
                if (player != BitConverter.ToInt32(bytes, 4)) return;
                bool driving = bytes[14] >= 4 && bytes.Length >= 32;
                _players[player] = (driving ? BitConverter.ToInt32(bytes, 15) : 0, driving ? bytes[19] - 3 : -2,
                    ReadPoint(bytes, driving ? 20 : 15), _clock.ElapsedMilliseconds);
            }

            private static Vec3F ReadPoint(byte[] b, int at) =>
                new Vec3F(BitConverter.ToSingle(b, at), BitConverter.ToSingle(b, at + 4), BitConverter.ToSingle(b, at + 8));
            public bool HasVehicle(int id, int model) => _vehicles.TryGetValue(id, out var vehicle) && vehicle.Model == model;
            public int NearbyPartner(Vec3F grid) => _players.OrderBy(p => p.Key)
                .Where(p => _clock.ElapsedMilliseconds - p.Value.At < 1000 &&
                    MissionParticipationObjectivePolicy.Within(p.Value.Pos, grid, 80)).Select(p => p.Key).FirstOrDefault();

            public bool IsDriving(int peer, int vehicle, out Vec3F point)
            {
                point = default;
                long now = _clock.ElapsedMilliseconds;
                if (!_players.TryGetValue(peer, out var player) || player.Vehicle != vehicle || player.Seat != -1 ||
                    now - player.At > 500 || !_vehicles.TryGetValue(vehicle, out var ride) ||
                    ride.Owner != peer || now - ride.At > 500) return false;
                point = ride.Pos;
                return true;
            }

            public bool ContactNearCover(int peer, Vec3F cover, Vec3F reported) =>
                _players.TryGetValue(peer, out var player) && _clock.ElapsedMilliseconds - player.At < 500 &&
                MissionParticipationObjectivePolicy.Within(cover, player.Pos, 5) &&
                MissionParticipationObjectivePolicy.Within(reported, player.Pos, 8);
        }
    }
}
