using System;
using System.Collections.Generic;
using System.Linq;
using Vector3 = GrandCoopV.Core.Vec3F;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public readonly struct GridBounds
    {
        public float Left { get; }
        public float Right { get; }
        public float Behind { get; }
        public float Ahead { get; }

        public GridBounds(float left, float right, float behind, float ahead)
        {
            Left = left;
            Right = right;
            Behind = behind;
            Ahead = ahead;
        }
    }

    public readonly struct GridFootprint
    {
        public Vector3 Center { get; }
        public float Heading { get; }
        public float HalfWidth { get; }
        public float HalfLength { get; }

        public GridFootprint(Vector3 center, float heading, float halfWidth, float halfLength)
        {
            Center = center;
            Heading = heading;
            HalfWidth = halfWidth;
            HalfLength = halfLength;
        }

        public IEnumerable<Vector3> SamplePoints()
        {
            yield return Center;
            Vector3 right = RaceGeometry.Right(Heading) * HalfWidth;
            Vector3 forward = RaceGeometry.Forward(Heading) * HalfLength;
            yield return Center + right + forward;
            yield return Center + right - forward;
            yield return Center - right + forward;
            yield return Center - right - forward;
        }

        public bool Overlaps(GridFootprint other, float lateralGap = 0, float longitudinalGap = 0)
        {
            if (Math.Abs(Center.Z - other.Center.Z) > 2.5f) return false;
            Vector3 right = RaceGeometry.Right(Heading);
            Vector3 forward = RaceGeometry.Forward(Heading);
            Vector3 otherRight = RaceGeometry.Right(other.Heading);
            Vector3 otherForward = RaceGeometry.Forward(other.Heading);
            return !Separated(right, other, lateralGap) && !Separated(forward, other, longitudinalGap) &&
                !Separated(otherRight, other, lateralGap) && !Separated(otherForward, other, longitudinalGap);
        }

        private bool Separated(Vector3 axis, GridFootprint other, float gap) =>
            Math.Abs(Vector3.Dot(other.Center - Center, axis)) >= Extent(axis) + other.Extent(axis) + gap - 0.0001f;

        public float Extent(Vector3 axis) =>
            Math.Abs(Vector3.Dot(axis, RaceGeometry.Right(Heading))) * HalfWidth +
            Math.Abs(Vector3.Dot(axis, RaceGeometry.Forward(Heading))) * HalfLength;
    }

    public readonly struct RaceGridRequest
    {
        public int Peer { get; }
        public int Model { get; }
        public int VehicleClass { get; }
        public RaceMedium Medium { get; }
        public float HalfWidth { get; }
        public float HalfLength { get; }

        public RaceGridRequest(int peer, int model, int vehicleClass, RaceMedium medium, float halfWidth, float halfLength)
        {
            Peer = peer;
            Model = model;
            VehicleClass = vehicleClass;
            Medium = medium;
            HalfWidth = halfWidth;
            HalfLength = halfLength;
        }
    }

    public readonly struct RaceGridSlot
    {
        public int Slot { get; }
        public RaceGridRequest Request { get; }
        public GridFootprint Footprint { get; }

        public RaceGridSlot(int slot, RaceGridRequest request, GridFootprint footprint)
        {
            Slot = slot;
            Request = request;
            Footprint = footprint;
        }
    }

    public readonly struct GridSurfaceSample
    {
        public RaceSurface Surface { get; }
        public float Height { get; }
        public float NormalZ { get; }
        public float Depth { get; }

        public GridSurfaceSample(RaceSurface surface, float height, float normalZ, float depth = 0)
        {
            Surface = surface;
            Height = height;
            NormalZ = normalZ;
            Depth = depth;
        }
    }

    public static class RaceGridPlanner
    {
        public const int MaxSlots = 3;
        private const float MaxRadius = 12;
        private const float LateralGap = 1.25f;
        private const float LongitudinalGap = 2;

        public static IReadOnlyList<RaceGridSlot> Plan(Vector3 anchor, float heading, GridBounds lane,
            IReadOnlyList<GridFootprint> authored, IReadOnlyList<GridFootprint> obstacles,
            IEnumerable<RaceGridRequest> requests, Func<Vector3, RaceMedium, GridSurfaceSample?> surface,
            Func<GridFootprint, bool> clear, int capacity = MaxSlots, float minimumWaterDepth = 1.5f)
        {
            var slots = new List<RaceGridSlot>();
            if (!RaceGeometry.WorldPoint(anchor) || authored.Count == 0 || !ValidLane(lane)) return slots;
            var used = new HashSet<int>();
            foreach (RaceGridRequest request in requests.OrderBy(r => r.Peer))
            {
                if (slots.Count >= Math.Min(MaxSlots, capacity)) break;
                if (!Valid(request) || !used.Add(request.Peer)) continue;
                foreach (GridFootprint candidate in Candidates(anchor, heading, lane, authored, request))
                {
                    if (authored.Any(f => candidate.Overlaps(f, LateralGap, LongitudinalGap)) ||
                        slots.Any(f => candidate.Overlaps(f.Footprint, LateralGap, LongitudinalGap)) ||
                        obstacles.Any(f => candidate.Overlaps(f, 0.3f, 0.3f)) ||
                        BlocksHostPath(candidate, authored[0]) || !clear(candidate) ||
                        !TrySurface(candidate, request.Medium, surface, minimumWaterDepth, out var placed)) continue;
                    slots.Add(new RaceGridSlot(slots.Count + 1, request, placed));
                    break;
                }
            }
            return slots;
        }

        private static IEnumerable<GridFootprint> Candidates(Vector3 anchor, float heading, GridBounds lane,
            IReadOnlyList<GridFootprint> authored, RaceGridRequest request)
        {
            Vector3 right = RaceGeometry.Right(heading);
            Vector3 forward = RaceGeometry.Forward(heading);
            float leftEdge = authored.Min(f => Vector3.Dot(f.Center - anchor, right) - f.Extent(right));
            float rightEdge = authored.Max(f => Vector3.Dot(f.Center - anchor, right) + f.Extent(right));
            float backEdge = authored.Min(f => Vector3.Dot(f.Center - anchor, forward) - f.Extent(forward));
            float side = request.HalfWidth + LateralGap;
            float behind = backEdge - request.HalfLength - LongitudinalGap;
            float step = 2 * request.HalfWidth + LateralGap;
            var lateral = new[] { rightEdge + side, leftEdge - side, rightEdge + side + step, leftEdge - side - step };
            foreach (float row in new[] { 0f, behind })
            {
                foreach (float x in lateral.Concat(row < 0 ? new[] { 0f, step, -step } : Array.Empty<float>()))
                {
                    if (x - request.HalfWidth < -lane.Left || x + request.HalfWidth > lane.Right ||
                        row - request.HalfLength < -lane.Behind || row + request.HalfLength > lane.Ahead ||
                        x * x + row * row > MaxRadius * MaxRadius) continue;
                    yield return new GridFootprint(anchor + right * x + forward * row, heading, request.HalfWidth, request.HalfLength);
                }
            }
        }

        private static bool BlocksHostPath(GridFootprint candidate, GridFootprint host)
        {
            const float clearance = 6;
            var path = new GridFootprint(host.Center + RaceGeometry.Forward(host.Heading) * clearance,
                host.Heading, host.HalfWidth, host.HalfLength + clearance);
            return candidate.Overlaps(path, 0.3f, 0);
        }

        public static bool TrySurface(GridFootprint footprint, RaceMedium medium,
            Func<Vector3, RaceMedium, GridSurfaceSample?> sample, float minimumWaterDepth, out GridFootprint placed)
        {
            placed = default;
            float? height = null;
            float min = float.MaxValue;
            float max = float.MinValue;
            RaceSurface wanted = PlayTogetherProfileCatalog.Surface(medium);
            foreach (Vector3 point in footprint.SamplePoints())
            {
                GridSurfaceSample? probe = sample(point, medium);
                if (!probe.HasValue) return false;
                GridSurfaceSample value = probe.Value;
                if (value.Surface != wanted || !(Math.Abs(value.Height - point.Z) <= 1.5f) ||
                    (wanted == RaceSurface.Dry ? !(value.NormalZ >= 0.92f) : !(value.Depth >= minimumWaterDepth))) return false;
                height = height ?? value.Height;
                min = Math.Min(min, value.Height);
                max = Math.Max(max, value.Height);
            }
            if (max - min > 0.6f || !height.HasValue) return false;
            placed = new GridFootprint(new Vector3(footprint.Center.X, footprint.Center.Y, height.Value),
                footprint.Heading, footprint.HalfWidth, footprint.HalfLength);
            return true;
        }

        private static bool ValidLane(GridBounds lane) =>
            lane.Left >= 0 && lane.Left <= MaxRadius && lane.Right >= 0 && lane.Right <= MaxRadius &&
            lane.Behind >= 0 && lane.Behind <= MaxRadius && lane.Ahead >= 0 && lane.Ahead <= MaxRadius;

        private static bool Valid(RaceGridRequest request)
        {
            if (request.Peer == 0 || !(request.HalfWidth >= 0.5f && request.HalfWidth <= 4) ||
                !(request.HalfLength >= 0.5f && request.HalfLength <= 8)) return false;
            return PlayTogetherProfileCatalog.NeedsVehicle(request.Medium)
                ? request.Model != 0 && PlayTogetherProfileCatalog.AllowsVehicleClass(request.Medium, request.VehicleClass)
                : request.Model == 0 && (request.Medium == RaceMedium.Foot || request.Medium == RaceMedium.Swim);
        }
    }
}
