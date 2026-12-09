using System;
using System.Collections.Generic;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public readonly struct MissionPropShot
    {
        public readonly Vec3F Start;
        public readonly Vec3F End;

        public MissionPropShot(Vec3F start, Vec3F end)
        {
            Start = start;
            End = end;
        }
    }

    // Pure policy for Mission Prop Sync: which props to send, when to resend, and how the Host replays a Partner's hit.
    public static class MissionPropSyncCore
    {
        public const float ScanRadius = 450f;
        public const float FreeRoamScanRadius = 85f;
        public const int FreeRoamMaxProps = 16;
        public const int MirrorLodDistance = 2500;
        public const int ScanIntervalMs = 500;
        public const int MovingScanIntervalMs = 150;
        public const int HeartbeatMs = 2500;
        public const int HitIntervalMs = 150;
        public const int StaleMirrorMs = 8000;
        public const int RecentShotWindowMs = 650;
        public const int GoneShotWindowMs = 450;
        public const float MaxHitDistance = 140f;
        public const int DefaultHitWeapon = 0x1B06D571; // WEAPON_PISTOL
        public const int FerrisCarModelHash = unchecked((int)0x8A451C5Cu);   // prop_ferris_car_01
        public const int FerrisWheelModelHash = unchecked((int)0xC42C019Au); // prop_ld_ferris_wheel
        public const float ExistingWorldPropBindRadius = 3.2f;
        public const float ReplacedMapGateMaxHorizDist = 3.5f;
        public const float ReplacedMapGateMaxVertDist = 6.5f;
        private const float ExistingWorldSlideHorizRadius = 2.5f;
        private const float ExistingWorldSlideVertRadius = 6.5f;
        private const float MoveEpsilon = 0.15f;
        private const float BoundWorldMoveEpsilon = 0.08f;
        private const float RotEpsilon = 2.0f;

        // Free roam only mirrors nearby script props (planning-board pins, setup props); missions scan the full radius.
        public static float GetScanRadius(bool missionActive) => missionActive ? ScanRadius : FreeRoamScanRadius;

        public static int GetMaxMissionProps(bool missionActive) => missionActive ? MissionPropSnapshotCodec.MaxProps : FreeRoamMaxProps;

        // Ambient Del Perro Pier ride props that story cutscenes (e.g. fin_c2_mcs_1) render characters inside;
        // Partner's world suppression disables fairgroundhub, so keep these mirrored through the cutscene.
        public static bool ShouldPreserveDuringCutscene(int modelHash)
        {
            return modelHash == FerrisCarModelHash || modelHash == FerrisWheelModelHash;
        }

        public static List<MissionPropEntry> FilterForCutscene(IReadOnlyList<MissionPropEntry> previous)
        {
            var kept = new List<MissionPropEntry>();
            if (previous == null) return kept;
            for (int i = 0; i < previous.Count; i++)
            {
                if (ShouldPreserveDuringCutscene(previous[i].ModelHash))
                    kept.Add(previous[i]);
            }
            return kept;
        }

        // Keeps the nearest `max` props (key = distance to the Host) in ascending distance order.
        public static List<MissionPropEntry> TakeNearest(List<KeyValuePair<float, MissionPropEntry>> items, int max = MissionPropSnapshotCodec.MaxProps)
        {
            items.Sort((a, b) => a.Key.CompareTo(b.Key));
            int n = Math.Min(items.Count, Math.Max(0, max));
            var result = new List<MissionPropEntry>(n);
            for (int i = 0; i < n; i++) result.Add(items[i].Value);
            return result;
        }

        // True when the prop set, positions, rotations, health or flags differ meaningfully.
        public static bool HasMeaningfulChange(IReadOnlyList<MissionPropEntry> prev, IReadOnlyList<MissionPropEntry> cur)
        {
            if (prev.Count != cur.Count) return true;
            var byId = new Dictionary<int, MissionPropEntry>(prev.Count);
            for (int i = 0; i < prev.Count; i++) byId[prev[i].Id] = prev[i];
            for (int i = 0; i < cur.Count; i++)
            {
                MissionPropEntry c = cur[i];
                if (!byId.TryGetValue(c.Id, out MissionPropEntry p)) return true;
                if (p.ModelHash != c.ModelHash || p.Health != c.Health || p.Flags != c.Flags) return true;
                if (Math.Abs(p.X - c.X) > MoveEpsilon || Math.Abs(p.Y - c.Y) > MoveEpsilon || Math.Abs(p.Z - c.Z) > MoveEpsilon) return true;
                if (AngleDiff(p.Rx, c.Rx) > RotEpsilon || AngleDiff(p.Ry, c.Ry) > RotEpsilon || AngleDiff(p.Rz, c.Rz) > RotEpsilon) return true;
            }
            return false;
        }

        // Host send decision: an empty set is sent once to clear Partner mirrors, a non-empty set on change or heartbeat.
        public static bool ShouldSend(IReadOnlyList<MissionPropEntry> prevSent, IReadOnlyList<MissionPropEntry> cur, long msSinceLastSend)
        {
            if (cur.Count == 0) return prevSent.Count > 0;
            return HasMeaningfulChange(prevSent, cur) || msSinceLastSend >= HeartbeatMs;
        }

        // Prop health 0 means "not damageable" for many world objects; never copy that onto a mirror (it would break it).
        public static bool ShouldApplyHealth(int hostHealth, int mirrorHealth) => hostHealth > 0 && hostHealth != mirrorHealth;

        // True when a Partner map/interior prop bound to a Host mission entity (e.g. sliding bank shutter or vault door)
        // has drifted from Host's scripted position or rotation and should be moved in lockstep.
        public static bool ShouldUpdateBoundWorldProp(
            float curX, float curY, float curZ,
            float curRx, float curRy, float curRz,
            MissionPropEntry target)
        {
            float dx = curX - target.X;
            float dy = curY - target.Y;
            float dz = curZ - target.Z;
            if ((dx * dx + dy * dy + dz * dz) > BoundWorldMoveEpsilon * BoundWorldMoveEpsilon) return true;
            return AngleDiff(curRx, target.Rx) > RotEpsilon ||
                   AngleDiff(curRy, target.Ry) > RotEpsilon ||
                   AngleDiff(curRz, target.Rz) > RotEpsilon;
        }

        // True when a static world gate/shutter sits in the same doorway column as a Host mission-entity
        // replacement shutter (e.g. Union Depository's prop_sec_gate_01d replaced by finale_heist2a's lifting gate).
        public static bool IsWithinReplacedGateColumn(
            float propX, float propY, float propZ,
            float gateX, float gateY, float gateZ)
        {
            float dx = propX - gateX;
            float dy = propY - gateY;
            float dz = Math.Abs(propZ - gateZ);
            return (dx * dx + dy * dy) <= ReplacedMapGateMaxHorizDist * ReplacedMapGateMaxHorizDist &&
                   dz <= ReplacedMapGateMaxVertDist;
        }

        // Matches an existing same-model map prop within normal 3D radius OR along the vertical slide column
        // of a shutter/gate that already lifted several meters before Partner arrived.
        public static bool IsWithinExistingWorldBindRange(
            float propX, float propY, float propZ,
            float targetX, float targetY, float targetZ)
        {
            float dx = propX - targetX;
            float dy = propY - targetY;
            float dz = propZ - targetZ;
            float horizSq = dx * dx + dy * dy;
            if (horizSq + dz * dz <= ExistingWorldPropBindRadius * ExistingWorldPropBindRadius)
                return true;
            return horizSq <= ExistingWorldSlideHorizRadius * ExistingWorldSlideHorizRadius &&
                   Math.Abs(dz) <= ExistingWorldSlideVertRadius;
        }

        public static int ResolveHitWeapon(int requested, bool isValidWeapon) => isValidWeapon ? requested : DefaultHitWeapon;

        // Only relay a Partner prop hit back to Host when Partner genuinely shot the prop nearby.
        // Prevents stream-out despawns (propGone) or vehicle/crane bumps from firing phantom bullets on Host
        // and failing stealth/dock missions like Scouting the Port.
        public static bool ShouldReportMirrorHit(
            bool propGone,
            bool damagedByLocalPed,
            bool damagedByWeapon,
            bool healthDropped,
            long msSinceLocalShot,
            float distanceToProp)
        {
            if (distanceToProp > MaxHitDistance) return false;
            if (msSinceLocalShot < 0 || msSinceLocalShot > RecentShotWindowMs) return false;
            if (propGone) return msSinceLocalShot <= GoneShotWindowMs;
            if (damagedByWeapon) return true;
            return damagedByLocalPed && healthDropped;
        }

        // Short-range bullet for the Host: starts 1.5m in front of the prop (on the shooter's side) and ends just past its centre.
        public static MissionPropShot PlanHitShot(Vec3F propCenter, Vec3F shooterPos, bool hasShooter, Vec3F hitPos)
        {
            Vec3F origin = hasShooter && Dist(shooterPos, propCenter) > 1.0f ? shooterPos : hitPos;
            float dx = propCenter.X - origin.X;
            float dy = propCenter.Y - origin.Y;
            float dz = propCenter.Z - origin.Z;
            float len = (float)Math.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz);
            if (len < 0.05f) { dx = 0f; dy = 1f; dz = 0f; len = 1f; }
            dx /= len;
            dy /= len;
            dz /= len;
            var start = new Vec3F(propCenter.X - dx * 1.5f, propCenter.Y - dy * 1.5f, propCenter.Z - dz * 1.5f);
            var end = new Vec3F(propCenter.X + dx * 0.4f, propCenter.Y + dy * 0.4f, propCenter.Z + dz * 0.4f);
            return new MissionPropShot(start, end);
        }

        private static float Dist(Vec3F a, Vec3F b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static float AngleDiff(float a, float b)
        {
            float d = Math.Abs(a - b) % 360f;
            return d > 180f ? 360f - d : d;
        }
    }
}
