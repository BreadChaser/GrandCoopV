using System;
using System.Collections.Generic;
using Vector3 = GrandCoopV.Core.Vec3F;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public readonly struct RaceSample
    {
        public Vector3 Position { get; }
        public int ElapsedMs { get; }
        public RaceMedium Medium { get; }
        public int RideId { get; }
        public bool Valid { get; }

        public RaceSample(Vector3 position, int elapsedMs, RaceMedium medium, int rideId, bool valid = true)
        {
            Position = position;
            ElapsedMs = elapsedMs;
            Medium = medium;
            RideId = rideId;
            Valid = valid;
        }
    }

    public sealed class RaceCourseProgress
    {
        public const int MaxSampleGapMs = 500;
        private const int MaxGatesPerSample = 3;
        private readonly int _assignedRide;
        private RaceSample? _last;
        private bool _reseedRequired;

        public RaceCourseProgress(int assignedRide = 0)
        {
            _assignedRide = assignedRide;
        }

        public int NextOrdinal { get; private set; } = 1;
        public int LastCrossMs { get; private set; }
        public int FinishMs { get; private set; }
        public int LastSampleMs { get; private set; } = -1;
        public float Distance { get; private set; }

        public void Suspend()
        {
            _last = null;
            _reseedRequired = true;
        }

        public int Observe(RaceSample sample, Func<int, RaceGate?> gateAt, bool verified,
            IReadOnlyList<Vector3> calibratedSegment = null)
        {
            if (FinishMs != 0 || sample.ElapsedMs <= LastSampleMs) return 0;
            if (!sample.Valid || !RaceGeometry.WorldPoint(sample.Position) ||
                (_assignedRide != 0 && sample.RideId != _assignedRide))
            {
                Suspend();
                return 0;
            }
            RaceSample? prior = _last;
            _last = sample;
            LastSampleMs = sample.ElapsedMs;
            if (!prior.HasValue || !IsContinuous(prior.Value, sample))
            {
                _reseedRequired = true;
                return 0;
            }

            RaceGate? next = gateAt(NextOrdinal);
            if (!next.HasValue)
            {
                Distance = 0;
                return 0;
            }
            if (next.Value.Medium != sample.Medium)
            {
                _reseedRequired = true;
                Distance = 0;
                return 0;
            }
            if (_reseedRequired)
            {
                if (Vector3.Dot(prior.Value.Position - next.Value.Position, next.Value.Forward) >= 0) return 0;
                _reseedRequired = false;
            }

            int crossed = 0;
            float previousT = -1;
            while (crossed < MaxGatesPerSample && next.HasValue && next.Value.Medium == sample.Medium &&
                TryCross(next.Value, prior.Value.Position, sample.Position, out float t) && t > previousT)
            {
                RaceGate gate = next.Value;
                int elapsed = sample.ElapsedMs - prior.Value.ElapsedMs;
                LastCrossMs = Math.Max(1, prior.Value.ElapsedMs + (int)Math.Round(elapsed * t));
                previousT = t;
                NextOrdinal++;
                crossed++;
                if (gate.Finish)
                {
                    if (verified) FinishMs = LastCrossMs;
                    break;
                }
                next = gateAt(NextOrdinal);
            }
            Distance = AlongCourse(sample.Position, gateAt(NextOrdinal - 1), gateAt(NextOrdinal), calibratedSegment);
            return crossed;
        }

        public static bool TryCross(RaceGate gate, Vector3 from, Vector3 to, out float fraction)
        {
            fraction = 0;
            Vector3 normal = gate.Forward;
            float before = Vector3.Dot(from - gate.Position, normal);
            float after = Vector3.Dot(to - gate.Position, normal);
            if (!(before < 0 && after >= 0)) return false;
            fraction = before / (before - after);
            Vector3 atPlane = Vector3.Lerp(from, to, fraction) - gate.Position;
            Vector3 up = Vector3.Cross(gate.Right, normal);
            return Math.Abs(Vector3.Dot(atPlane, gate.Right)) <= gate.HalfWidth &&
                Math.Abs(Vector3.Dot(atPlane, up)) <= gate.HalfHeight;
        }

        public static bool IsContinuous(RaceSample prior, RaceSample next)
        {
            int elapsed = next.ElapsedMs - prior.ElapsedMs;
            if (elapsed <= 0 || elapsed > MaxSampleGapMs || prior.Medium != next.Medium || prior.RideId != next.RideId) return false;
            float limit = PlayTogetherProfileCatalog.SpeedLimit(next.Medium) * elapsed / 1000f + 3;
            return Vector3.DistanceSquared(prior.Position, next.Position) <= limit * limit;
        }

        private static float AlongCourse(Vector3 position, RaceGate? previous, RaceGate? next, IReadOnlyList<Vector3> path)
        {
            if (!next.HasValue) return 0;
            if (path != null && path.Count > 1) return AlongPolyline(position, path);
            RaceGate gate = next.Value;
            Vector3 start = previous?.Position ?? gate.Position - gate.Forward * 100;
            Vector3 segment = gate.Position - start;
            float length = segment.Length();
            return length > 0 ? Clamp(Vector3.Dot(position - start, segment) / (length * length)) * length : 0;
        }

        private static float AlongPolyline(Vector3 position, IReadOnlyList<Vector3> path)
        {
            float covered = 0;
            float best = 0;
            float closest = float.MaxValue;
            for (int i = 1; i < path.Count; i++)
            {
                Vector3 segment = path[i] - path[i - 1];
                float length = segment.Length();
                if (length == 0) continue;
                float t = Clamp(Vector3.Dot(position - path[i - 1], segment) / (length * length));
                float distance = Vector3.DistanceSquared(position, path[i - 1] + segment * t);
                if (distance < closest)
                {
                    closest = distance;
                    best = covered + t * length;
                }
                covered += length;
            }
            return best;
        }

        private static float Clamp(float value) => Math.Max(0, Math.Min(1, value));
    }
}
