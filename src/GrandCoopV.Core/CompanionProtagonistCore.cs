using System;
using System.Globalization;

namespace GrandCoopV.Core
{
    [Flags]
    public enum CompanionPedFlags
    {
        None = 0,
        Dead = 1 << 0,
        Ragdoll = 1 << 1,
        Walking = 1 << 2,
        Running = 1 << 3,
        Sprinting = 1 << 4,
        Aiming = 1 << 5,
        Shooting = 1 << 6,
        InCover = 1 << 7,
    }

    public readonly struct CompanionPedState
    {
        public int Slot { get; }
        public bool Present { get; }
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public float Heading { get; }
        public int VehSyncId { get; }
        public int SeatIndex { get; }
        public uint WeaponHash { get; }
        public CompanionPedFlags Flags { get; }

        public CompanionPedState(
            int slot,
            bool present,
            float x,
            float y,
            float z,
            float heading,
            int vehSyncId,
            int seatIndex,
            uint weaponHash,
            CompanionPedFlags flags)
        {
            Slot = slot;
            Present = present;
            X = x;
            Y = y;
            Z = z;
            Heading = heading;
            VehSyncId = vehSyncId;
            SeatIndex = seatIndex;
            WeaponHash = weaponHash;
            Flags = flags;
        }

        public static CompanionPedState Absent(int slot)
            => new CompanionPedState(slot, false, 0f, 0f, 0f, 0f, 0, -2, 0u, CompanionPedFlags.None);
    }

    // Pure codec and policy for mirroring Host AI story protagonists (Michael, Franklin, Trevor) to Partners.
    // RAGECOOP's EntityPool explicitly skips PedHash.Michael/Franklin/Trevor NPCs so AddPlayer() cannot
    // delete them during character switches; GrandCoopV mirrors them out-of-band as local Partner peds.
    public static class CompanionProtagonistCore
    {
        public const string PacketDict = "__cp__";
        public const int SlotCount = 3;
        public const int SlotMichael = 0;
        public const int SlotFranklin = 1;
        public const int SlotTrevor = 2;

        public const int HashMichael = 0x0D7114C9;                // player_zero
        public const int HashFranklin = unchecked((int)0x9B22DBAFu); // player_one
        public const int HashTrevor = unchecked((int)0x9B810FA2u);   // player_two

        public const double HostScanIntervalMs = 120.0;
        public const double HeartbeatIntervalMs = 1200.0;
        public const double StaleMirrorMs = 4500.0;
        public const float ScanRadius = 800f;
        private const float MoveEpsilonSq = 0.25f * 0.25f;
        private const float HeadingEpsilon = 6.0f;

        public static bool IsPacket(string dict)
            => string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase);

        public static int ModelHashToSlot(int modelHash)
        {
            if (modelHash == HashMichael) return SlotMichael;
            if (modelHash == HashFranklin) return SlotFranklin;
            if (modelHash == HashTrevor) return SlotTrevor;
            return -1;
        }

        public static int SlotToModelHash(int slot)
        {
            switch (slot)
            {
                case SlotMichael: return HashMichael;
                case SlotFranklin: return HashFranklin;
                case SlotTrevor: return HashTrevor;
                default: return 0;
            }
        }

        public static string EncodePayload(in CompanionPedState s)
        {
            if (!s.Present)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}|{1}:off", PacketDict, s.Slot);
            }
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}:{2:F1},{3:F1},{4:F1}:{5:F0}:{6}:{7}:{8:X}:{9:X}",
                PacketDict,
                s.Slot,
                s.X, s.Y, s.Z,
                NormalizeHeading(s.Heading),
                s.VehSyncId,
                s.SeatIndex,
                s.WeaponHash,
                (int)s.Flags);
        }

        public static bool TryDecodeClip(string clip, out CompanionPedState state)
        {
            state = default;
            if (string.IsNullOrEmpty(clip)) return false;

            string[] parts = clip.Split(':');
            if (parts.Length < 2) return false;
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot) ||
                slot < 0 || slot >= SlotCount)
            {
                return false;
            }

            if (parts.Length == 2 && string.Equals(parts[1], "off", StringComparison.OrdinalIgnoreCase))
            {
                state = CompanionPedState.Absent(slot);
                return true;
            }

            if (parts.Length < 7) return false;

            string[] xyz = parts[1].Split(',');
            if (xyz.Length != 3) return false;
            if (!TryParseFiniteFloat(xyz[0], out float x) ||
                !TryParseFiniteFloat(xyz[1], out float y) ||
                !TryParseFiniteFloat(xyz[2], out float z))
            {
                return false;
            }
            if (!TryParseFiniteFloat(parts[2], out float hdg)) return false;
            if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int vehSyncId)) return false;
            if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seatIdx) ||
                seatIdx < -2 || seatIdx > 16)
            {
                return false;
            }
            if (!uint.TryParse(parts[5], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint wepHash)) return false;
            if (!int.TryParse(parts[6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int flagsInt)) return false;

            state = new CompanionPedState(
                slot,
                true,
                x, y, z,
                NormalizeHeading(hdg),
                vehSyncId,
                seatIdx,
                wepHash,
                (CompanionPedFlags)flagsInt);
            return true;
        }

        public static bool ShouldSendUpdate(in CompanionPedState prev, bool hasPrev, in CompanionPedState cur, double msSinceLastSend)
        {
            if (!cur.Present)
            {
                return hasPrev && prev.Present;
            }
            if (!hasPrev || !prev.Present) return true;
            if (prev.VehSyncId != cur.VehSyncId || prev.SeatIndex != cur.SeatIndex) return true;
            if (prev.WeaponHash != cur.WeaponHash || prev.Flags != cur.Flags) return true;

            float dx = cur.X - prev.X;
            float dy = cur.Y - prev.Y;
            float dz = cur.Z - prev.Z;
            if ((dx * dx + dy * dy + dz * dz) >= MoveEpsilonSq) return true;

            if (HeadingDelta(prev.Heading, cur.Heading) >= HeadingEpsilon) return true;

            return msSinceLastSend >= HeartbeatIntervalMs;
        }

        public static bool ShouldSuppressSlotForHostModel(int slot, int hostModelHash)
        {
            int hostSlot = ModelHashToSlot(hostModelHash);
            return hostSlot >= 0 && hostSlot == slot;
        }

        private static bool TryParseFiniteFloat(string s, out float value)
        {
            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                !float.IsNaN(value) && !float.IsInfinity(value))
            {
                return true;
            }
            value = 0f;
            return false;
        }

        private static float NormalizeHeading(float h)
        {
            if (float.IsNaN(h) || float.IsInfinity(h)) return 0f;
            h %= 360f;
            if (h < 0f) h += 360f;
            return h;
        }

        private static float HeadingDelta(float a, float b)
        {
            float d = Math.Abs(NormalizeHeading(a) - NormalizeHeading(b));
            return d > 180f ? 360f - d : d;
        }
    }
}
