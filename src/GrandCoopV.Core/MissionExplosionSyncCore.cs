using System;
using System.Collections.Generic;

namespace GrandCoopV.Core
{
    // Pure policy for Mission Explosion Sync: spatial + time dedupe and bounded fire bookkeeping.
    public static class MissionExplosionSyncCore
    {
        public const int ScanIntervalMs = 200;
        public const int ExplosionWindowMs = 700;
        public const int FireWindowMs = 4000;
        public const float DedupeRadius = 8f;
        public const float HostScanRadius = 120f;
        public const float ObjectiveRadius = 95f;
        public const int MaxActiveFires = 6;
        public const int FireTtlMs = 20000;
        public const int ServerMinIntervalMs = 100;
        public const int MaxRemembered = 24;

        public static float Distance(Vec3F a, Vec3F b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        // A fire only counts when it burns near the Host and, when the mission has an objective, near that objective.
        public static bool IsFireRelevant(Vec3F fire, Vec3F host, bool hasObjective, Vec3F objective)
        {
            if (Distance(fire, host) > HostScanRadius) return false;
            return !hasObjective || Distance(fire, objective) <= HostScanRadius;
        }

        // Partner side: start a fire only while under the cap and when no active fire already burns nearby.
        public static bool CanStartFire(IReadOnlyList<Vec3F> activeFires, Vec3F pos)
        {
            if (activeFires.Count >= MaxActiveFires) return false;
            for (int i = 0; i < activeFires.Count; i++)
            {
                if (Distance(activeFires[i], pos) < DedupeRadius) return false;
            }
            return true;
        }
    }

    // Remembers recent explosions / fires; accepts a new one only when no similar event happened nearby very recently.
    public sealed class ExplosionDedupe
    {
        private struct Entry
        {
            public Vec3F Pos;
            public bool IsFire;
            public long AtMs;
        }

        private readonly List<Entry> _recent = new List<Entry>();

        public bool TryAccept(Vec3F pos, bool isFire, long nowMs)
        {
            int window = isFire ? MissionExplosionSyncCore.FireWindowMs : MissionExplosionSyncCore.ExplosionWindowMs;
            for (int i = _recent.Count - 1; i >= 0; i--)
            {
                Entry e = _recent[i];
                long age = nowMs - e.AtMs;
                if (age > MissionExplosionSyncCore.FireWindowMs || age < 0) { _recent.RemoveAt(i); continue; }
                if (e.IsFire == isFire && age < window && MissionExplosionSyncCore.Distance(e.Pos, pos) < MissionExplosionSyncCore.DedupeRadius)
                    return false;
            }
            if (_recent.Count >= MissionExplosionSyncCore.MaxRemembered) _recent.RemoveAt(0);
            _recent.Add(new Entry { Pos = pos, IsFire = isFire, AtMs = nowMs });
            return true;
        }

        public void Clear() => _recent.Clear();
    }
}
