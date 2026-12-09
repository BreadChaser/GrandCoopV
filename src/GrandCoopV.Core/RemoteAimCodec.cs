using System;
using System.Globalization;

namespace GrandCoopV.Core
{
    /// <summary>
    /// Encodes real camera-ray aim coordinates over the existing lightweight relay channel and
    /// governs smooth, non-twitching remote aim task updates (replacing RAGECOOP's weapon.RightVector
    /// aim estimate and 60fps TASK_GO_TO_COORD_WHILE_AIMING_AT_COORD reset loop).
    /// </summary>
    public static class RemoteAimCodec
    {
        public const string PacketDict = "AIM";
        public const double LocalPollIntervalMs = 80.0;
        public const double LocalHeartbeatMs = 320.0;
        public const double RemoteFreshSeconds = 1.8;
        public const double ReissueMinIntervalMs = 180.0;
        public const double ReissueRefreshMs = 1800.0;
        public const float AimMoveLookaheadMeters = 12.0f;
        public const float AimShiftReissueMeters = 1.6f;

        public static bool IsPacket(string dict) => string.Equals(dict, PacketDict, StringComparison.Ordinal);

        public static string EncodeRelayPayload(bool isAiming, Vec3F aimPos)
        {
            if (!isAiming) return PacketDict + "|0";
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}|1,{1:F1},{2:F1},{3:F1}",
                PacketDict, aimPos.X, aimPos.Y, aimPos.Z);
        }

        public static bool TryDecode(string dict, string clip, out bool isAiming, out Vec3F aimPos)
        {
            isAiming = false;
            aimPos = default(Vec3F);
            if (!IsPacket(dict) || string.IsNullOrEmpty(clip)) return false;

            if (clip == "0")
            {
                isAiming = false;
                return true;
            }
            if (!clip.StartsWith("1,", StringComparison.Ordinal)) return false;

            string[] parts = clip.Split(',');
            if (parts.Length != 4) return false;
            if (!float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
                !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
                !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
            {
                return false;
            }
            if (float.IsNaN(x) || float.IsInfinity(x) ||
                float.IsNaN(y) || float.IsInfinity(y) ||
                float.IsNaN(z) || float.IsInfinity(z))
            {
                return false;
            }

            isAiming = true;
            aimPos = new Vec3F(x, y, z);
            return true;
        }

        public static Vec3F ComputeCameraAimTarget(Vec3F camPos, Vec3F camDir, float rangeMeters = 65.0f)
        {
            float len = (float)Math.Sqrt((double)camDir.X * camDir.X + (double)camDir.Y * camDir.Y + (double)camDir.Z * camDir.Z);
            if (len < 1e-4f || float.IsNaN(len) || float.IsInfinity(len))
                return camPos;
            float inv = rangeMeters / len;
            return new Vec3F(camPos.X + camDir.X * inv, camPos.Y + camDir.Y * inv, camPos.Z + camDir.Z * inv);
        }

        public static Vec3F ComputeAimMoveTarget(Vec3F syncPos, Vec3F syncVel, float lookaheadMeters = AimMoveLookaheadMeters)
        {
            float horiz = (float)Math.Sqrt((double)syncVel.X * syncVel.X + (double)syncVel.Y * syncVel.Y);
            if (horiz < 0.25f) return syncPos;
            float scale = lookaheadMeters / horiz;
            return new Vec3F(syncPos.X + syncVel.X * scale, syncPos.Y + syncVel.Y * scale, syncPos.Z);
        }

        public static bool ShouldReissueAimTask(
            bool hadActiveAim,
            bool wasMoving,
            bool isMoving,
            Vec3F lastAimPos,
            Vec3F newAimPos,
            Vec3F lastMoveDir,
            Vec3F newMoveDir,
            double elapsedMs)
        {
            if (!hadActiveAim || wasMoving != isMoving) return true;
            if (elapsedMs < ReissueMinIntervalMs) return false;
            if (elapsedMs >= ReissueRefreshMs) return true;

            float dx = newAimPos.X - lastAimPos.X;
            float dy = newAimPos.Y - lastAimPos.Y;
            float dz = newAimPos.Z - lastAimPos.Z;
            if ((dx * dx + dy * dy + dz * dz) >= AimShiftReissueMeters * AimShiftReissueMeters)
                return true;

            if (isMoving)
            {
                float dot = lastMoveDir.X * newMoveDir.X + lastMoveDir.Y * newMoveDir.Y;
                if (dot < 0.85f) return true;
            }
            return false;
        }
    }
}
