using System;
using System.Collections.Generic;
using System.Linq;
using Vector3 = GrandCoopV.Core.Vec3F;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public readonly struct RaceGate
    {
        public int Ordinal { get; }
        public Vector3 Position { get; }
        public int Heading10 { get; }
        public int Pitch10 { get; }
        public float HalfWidth { get; }
        public float HalfHeight { get; }
        public RaceMedium Medium { get; }
        public RaceGateFlags Flags { get; }
        public Vector3 Forward => RaceGeometry.Forward(Heading10 / 10f, Pitch10 / 10f);
        public Vector3 Right => RaceGeometry.Right(Heading10 / 10f);
        public bool Finish => (Flags & RaceGateFlags.Finish) != 0;

        public RaceGate(int ordinal, Vector3 position, int heading10, int pitch10, float halfWidth,
            float halfHeight, RaceMedium medium, RaceGateFlags flags = 0)
        {
            Ordinal = ordinal;
            Position = position;
            Heading10 = heading10;
            Pitch10 = pitch10;
            HalfWidth = halfWidth;
            HalfHeight = halfHeight;
            Medium = medium;
            Flags = flags;
        }

        public static RaceGate Decode(IReadOnlyList<int> row) => new RaceGate(row[0], RaceGeometry.ReadPoint(row, 1),
            row[4], row[5], row[6] / 10f, row[7] / 10f, (RaceMedium)row[8], (RaceGateFlags)row[9]);

        public int[] Encode() => new[] { Ordinal, RaceGeometry.Dm(Position.X), RaceGeometry.Dm(Position.Y),
            RaceGeometry.Dm(Position.Z), Heading10, Pitch10, RaceGeometry.Dm(HalfWidth), RaceGeometry.Dm(HalfHeight),
            (int)Medium, (int)Flags };
    }

    public static class RaceGeometry
    {
        private const float Degrees = (float)(Math.PI / 180);

        public static Vector3 Forward(float heading, float pitch = 0)
        {
            float horizontal = (float)Math.Cos(pitch * Degrees);
            return new Vector3(-(float)Math.Sin(heading * Degrees) * horizontal,
                (float)Math.Cos(heading * Degrees) * horizontal, (float)Math.Sin(pitch * Degrees));
        }

        public static Vector3 Right(float heading) =>
            new Vector3((float)Math.Cos(heading * Degrees), (float)Math.Sin(heading * Degrees), 0);

        public static int Dm(float value) => (int)Math.Round(value * 10f);
        public static int Heading10(float value) => ((Dm(value) % 3600) + 3600) % 3600;
        public static Vector3 ReadPoint(IReadOnlyList<int> row, int start) =>
            new Vector3(row[start] / 10f, row[start + 1] / 10f, row[start + 2] / 10f);
        public static bool WorldPoint(Vector3 p) =>
            Math.Abs(p.X) <= 12000 && Math.Abs(p.Y) <= 12000 && Math.Abs(p.Z) <= 3000;
    }

    public sealed class PlayTogetherRoute
    {
        public int Id { get; }
        public int GameBuild { get; }
        public int ConfirmedRuns { get; }
        public int Laps { get; }
        public IReadOnlyList<RaceGate> Gates { get; }
        public bool Verified { get; }

        public PlayTogetherRoute(int id, int gameBuild, int confirmedRuns, int laps, IEnumerable<RaceGate> gates)
        {
            Id = id;
            GameBuild = gameBuild;
            ConfirmedRuns = confirmedRuns;
            Laps = laps;
            Gates = Array.AsReadOnly(gates.ToArray());
            Verified = id > 0 && id <= 32767 && gameBuild > 0 && confirmedRuns >= 2 && laps > 0 &&
                Gates.Count >= 2 && Gates.Count <= PlayTogetherMessage.MaxGates && Gates[Gates.Count - 1].Finish &&
                Gates.Select((gate, i) => gate.Ordinal == i + 1 &&
                    gate.Finish == (i + 1 == Gates.Count) && RaceGeometry.WorldPoint(gate.Position) &&
                    gate.Heading10 >= 0 && gate.Heading10 <= 3599 && Math.Abs((long)gate.Pitch10) <= 900 &&
                    gate.HalfWidth >= 1 && gate.HalfWidth <= 50 && gate.HalfHeight >= 0.5f && gate.HalfHeight <= 50 &&
                    (int)gate.Medium >= 0 && (int)gate.Medium <= 4 && ((int)gate.Flags & ~7) == 0 &&
                    (i == 0 || gate.Medium == Gates[i - 1].Medium ||
                        (Gates[i - 1].Flags & RaceGateFlags.MediumTransition) != 0)).All(valid => valid);
        }
    }

    public static class PlayTogetherRaceRoutes
    {
        // Only add production geometry here after two complete Story captures agree, including a retry.
        // The one-account wire tool loads independently supplied playback fixtures.
        private static readonly IReadOnlyDictionary<int, PlayTogetherRoute> Captures =
            new Dictionary<int, PlayTogetherRoute>();

        public static PlayTogetherRoute FindVerified(int id, int gameBuild) =>
            Captures.TryGetValue(id, out var route) && route.Verified && route.GameBuild == gameBuild ? route : null;
    }

    public sealed class RaceRouteBuffer
    {
        private readonly RaceGate?[] _gates;
        private int _coverage = -1;
        public int Route { get; }
        public int GateCount => _gates.Length;
        public RouteCoverage Coverage => (RouteCoverage)Math.Max(0, _coverage);
        public int Frontier { get; private set; }
        public bool Full => Coverage == RouteCoverage.FullVerifiedCourse && Frontier == GateCount;

        public RaceRouteBuffer(int route, int count)
        {
            Route = route;
            _gates = new RaceGate?[count > 0 && count <= PlayTogetherMessage.MaxGates ? count : 0];
        }

        public bool Append(PlayTogetherMessage packet)
        {
            if (packet.Op != PlayTogetherOp.Gates || packet[0][0] != Route ||
                (_coverage != -1 && packet[0][2] != _coverage)) return false;
            for (int i = 1; i < packet.RowCount; i++)
            {
                RaceGate gate = RaceGate.Decode(packet[i]);
                if (gate.Ordinal > GateCount || (packet[0][2] == 1 && gate.Finish != (gate.Ordinal == GateCount))) return false;
                var prior = _gates[gate.Ordinal - 1];
                if (prior.HasValue && !prior.Value.Encode().SequenceEqual(packet[i])) return false;
            }
            _coverage = packet[0][2];
            for (int i = 1; i < packet.RowCount; i++)
                _gates[packet[i][0] - 1] = RaceGate.Decode(packet[i]);
            while (Frontier < GateCount && _gates[Frontier].HasValue) Frontier++;
            return true;
        }

        public RaceGate? Gate(int ordinal) =>
            ordinal > 0 && ordinal <= Frontier ? _gates[ordinal - 1] : null;
    }
}
