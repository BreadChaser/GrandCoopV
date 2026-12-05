using System;
using System.Collections.Generic;
using Vector3 = GrandCoopV.Core.Vec3F;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public sealed class ObjectiveSite
    {
        public Vector3 TargetCenter { get; }
        public float TargetRadius { get; }
        public Vector3 Cover { get; }
        public float CoverRadius { get; }
        public int TargetModel { get; }

        public ObjectiveSite(Vector3 targetCenter, float targetRadius, Vector3 cover, float coverRadius, int targetModel)
        {
            TargetCenter = targetCenter;
            TargetRadius = targetRadius;
            Cover = cover;
            CoverRadius = coverRadius;
            TargetModel = targetModel;
        }
    }

    public static class MissionParticipationObjectivePolicy
    {
        public const int AimMs = 600;
        public const int LeaseMs = 3000;
        public const float RemotePoseTolerance = 8f;

        public static bool IsBoundHostile(ObjectiveSite site, Vector3 target, int model, bool authored,
            bool hostile, bool isPlayerOrProtected, bool lineOfSight) =>
            site != null && site.TargetModel != 0 && model == site.TargetModel && authored && hostile &&
            !isPlayerOrProtected && lineOfSight && Within(target, site.TargetCenter, site.TargetRadius);

        public static bool InCover(ObjectiveSite site, Vector3 position) =>
            site != null && Within(position, site.Cover, site.CoverRadius);

        public static bool Fresh(long receivedAt, long now) => receivedAt <= now && now - receivedAt < LeaseMs;

        public static bool CanConfirm(ObjectiveFlags flags, int syncId, int expectedModel, int actualModel,
            Vector3 advertised, Vector3 location, long receivedAt, long now) =>
            (flags & ObjectiveFlags.ContactAllowed) != 0 && (flags & (ObjectiveFlags.Protect | ObjectiveFlags.AreaOnly)) == 0 &&
            syncId != 0 && expectedModel != 0 && expectedModel == actualModel && Fresh(receivedAt, now) &&
            Within(advertised, location, (flags & ObjectiveFlags.Moving) != 0 ? 25 : 5);

        public static bool Within(Vector3 a, Vector3 b, float radius) =>
            radius > 0 && RaceGeometry.WorldPoint(a) && RaceGeometry.WorldPoint(b) &&
            Vector3.DistanceSquared(a, b) <= radius * radius;
    }

    public sealed class ObjectiveContactTracker
    {
        private readonly HashSet<(int, int)> _confirmed = new HashSet<(int, int)>();

        public bool TryConfirm(int sender, int target, ObjectiveSite site, Vector3 reported,
            Vector3 observed, bool targetStillBound, bool eyeLine)
        {
            return sender != 0 && target > 0 && targetStillBound && eyeLine &&
                MissionParticipationObjectivePolicy.InCover(site, observed) &&
                MissionParticipationObjectivePolicy.Within(reported, observed, MissionParticipationObjectivePolicy.RemotePoseTolerance) &&
                _confirmed.Count < 128 && _confirmed.Add((sender, target));
        }

        public void Clear() => _confirmed.Clear();
    }
}
