using System;
using System.Globalization;
using System.Text;

namespace GrandCoopV.Core
{
    public readonly struct VehicleCosmeticState : IEquatable<VehicleCosmeticState>
    {
        public int VehSyncId { get; }
        public int PearlColor { get; }
        public int RimColor { get; }
        public int WindowTint { get; }
        public int WheelType { get; }
        public int Livery { get; }
        public int PlateIndex { get; }
        public string PlateText { get; }

        public VehicleCosmeticState(
            int vehSyncId,
            int pearlColor,
            int rimColor,
            int windowTint,
            int wheelType,
            int livery,
            int plateIndex,
            string plateText)
        {
            VehSyncId = vehSyncId;
            PearlColor = pearlColor;
            RimColor = rimColor;
            WindowTint = windowTint;
            WheelType = wheelType;
            Livery = livery;
            PlateIndex = plateIndex;
            PlateText = VehicleCosmeticCodec.SanitizePlateText(plateText);
        }

        public bool Equals(VehicleCosmeticState other)
        {
            return VehSyncId == other.VehSyncId &&
                   PearlColor == other.PearlColor &&
                   RimColor == other.RimColor &&
                   WindowTint == other.WindowTint &&
                   WheelType == other.WheelType &&
                   Livery == other.Livery &&
                   PlateIndex == other.PlateIndex &&
                   string.Equals(PlateText, other.PlateText, StringComparison.Ordinal);
        }

        public override bool Equals(object obj) => obj is VehicleCosmeticState other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = VehSyncId;
                h = (h * 397) ^ PearlColor;
                h = (h * 397) ^ RimColor;
                h = (h * 397) ^ WindowTint;
                h = (h * 397) ^ WheelType;
                h = (h * 397) ^ Livery;
                h = (h * 397) ^ PlateIndex;
                h = (h * 397) ^ (PlateText != null ? PlateText.GetHashCode() : 0);
                return h;
            }
        }
    }

    // Pure wire codec for extra vehicle cosmetics (pearlescent, rim color, window tint, wheel type,
    // livery, plate style/text) that upstream RAGECOOP SyncedVehicle packets omit.
    public static class VehicleCosmeticCodec
    {
        public const string PacketDict = "__vc__";
        public const double PollIntervalMs = 350.0;
        public const double HeartbeatIntervalMs = 4000.0;
        public const double RemoteApplyIntervalMs = 350.0;
        public const int MaxCachedVehicles = 64;

        public static bool IsPacket(string dict)
            => string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase);

        public static string SanitizePlateText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var sb = new StringBuilder(8);
            string trimmed = raw.Trim();
            for (int i = 0; i < trimmed.Length && sb.Length < 8; i++)
            {
                char ch = char.ToUpperInvariant(trimmed[i]);
                bool ok = (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == ' ' || ch == '-';
                if (ok) sb.Append(ch);
            }
            return sb.ToString().Trim();
        }

        public static string EncodeRelayPayload(in VehicleCosmeticState state)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1},{2},{3},{4},{5},{6},{7},{8}",
                PacketDict,
                state.VehSyncId,
                Clamp(state.PearlColor, -1, 255),
                Clamp(state.RimColor, -1, 255),
                Clamp(state.WindowTint, -1, 10),
                Clamp(state.WheelType, -1, 20),
                Clamp(state.Livery, -1, 128),
                Clamp(state.PlateIndex, -1, 12),
                SanitizePlateText(state.PlateText));
        }

        public static bool TryDecode(string dict, string clip, out VehicleCosmeticState state)
        {
            state = default;
            if (!IsPacket(dict) || string.IsNullOrEmpty(clip)) return false;

            string[] parts = clip.Split(',');
            if (parts.Length < 7 || parts.Length > 8) return false;

            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int vSid) || vSid == 0)
                return false;
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pearl))
                return false;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rim))
                return false;
            if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tint))
                return false;
            if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int wheelType))
                return false;
            if (!int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int livery))
                return false;
            if (!int.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int plateIdx))
                return false;

            string plate = parts.Length == 8 ? SanitizePlateText(parts[7]) : string.Empty;
            state = new VehicleCosmeticState(
                vSid,
                Clamp(pearl, -1, 255),
                Clamp(rim, -1, 255),
                Clamp(tint, -1, 10),
                Clamp(wheelType, -1, 20),
                Clamp(livery, -1, 128),
                Clamp(plateIdx, -1, 12),
                plate);
            return true;
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
