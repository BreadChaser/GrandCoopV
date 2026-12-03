using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GrandCoopV.Protocol
{
    public static class MissionPropFlags
    {
        public const int Stationary = 1;
        public const int Visible = 2;
        public const int WorldDynamic = 4;
    }

    // One Host mission prop (Rockstar mission script object such as a satellite dish or heist target).
    public readonly struct MissionPropEntry
    {
        public int Id { get; }
        public int ModelHash { get; }
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public float Rx { get; }
        public float Ry { get; }
        public float Rz { get; }
        public int Health { get; }
        public int Flags { get; }

        public MissionPropEntry(int id, int modelHash, float x, float y, float z, float rx, float ry, float rz, int health, int flags)
        {
            Id = id;
            ModelHash = modelHash;
            X = x;
            Y = y;
            Z = z;
            Rx = rx;
            Ry = ry;
            Rz = rz;
            Health = health;
            Flags = flags;
        }

        public bool IsStationary => (Flags & MissionPropFlags.Stationary) != 0;
        public bool IsVisible => (Flags & MissionPropFlags.Visible) != 0;
        public bool IsWorldDynamic => (Flags & MissionPropFlags.WorldDynamic) != 0;
    }

    // Compact, bounded wire codec: one string "id,model,x,y,z,rx,ry,rz,hp,flags;..." (an empty string clears the mirror).
    public static class MissionPropSnapshotCodec
    {
        public const int MaxProps = 32;
        public const int MaxPayloadChars = 6000;

        public static object[] Encode(IReadOnlyList<MissionPropEntry> entries)
        {
            var sb = new StringBuilder(entries == null ? 0 : entries.Count * 64);
            int count = entries == null ? 0 : Math.Min(entries.Count, MaxProps);
            for (int i = 0; i < count; i++)
            {
                MissionPropEntry e = entries[i];
                if (i > 0) sb.Append(';');
                sb.Append(e.Id.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(e.ModelHash.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(e.X.ToString("0.##", CultureInfo.InvariantCulture)).Append(',')
                  .Append(e.Y.ToString("0.##", CultureInfo.InvariantCulture)).Append(',')
                  .Append(e.Z.ToString("0.##", CultureInfo.InvariantCulture)).Append(',')
                  .Append(e.Rx.ToString("0.#", CultureInfo.InvariantCulture)).Append(',')
                  .Append(e.Ry.ToString("0.#", CultureInfo.InvariantCulture)).Append(',')
                  .Append(e.Rz.ToString("0.#", CultureInfo.InvariantCulture)).Append(',')
                  .Append(e.Health.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(e.Flags.ToString(CultureInfo.InvariantCulture));
            }
            return new object[] { sb.ToString() };
        }

        // Malformed rows are skipped; the result never exceeds MaxProps and never contains NaN/Infinity.
        public static bool TryDecode(object[] args, out List<MissionPropEntry> entries)
        {
            entries = new List<MissionPropEntry>();
            if (!SafeArgs.TryGetString(args, 0, out string payload, MaxPayloadChars)) return false;
            if (payload.Length == 0) return true;

            string[] rows = payload.Split(';');
            for (int i = 0; i < rows.Length && entries.Count < MaxProps; i++)
            {
                if (TryParseRow(rows[i], out MissionPropEntry e)) entries.Add(e);
            }
            return true;
        }

        private static bool TryParseRow(string row, out MissionPropEntry entry)
        {
            entry = default;
            string[] p = row.Split(',');
            if (p.Length != 10) return false;
            const NumberStyles ints = NumberStyles.Integer;
            const NumberStyles flts = NumberStyles.Float;
            CultureInfo inv = CultureInfo.InvariantCulture;
            if (!int.TryParse(p[0], ints, inv, out int id) || id == 0) return false;
            if (!int.TryParse(p[1], ints, inv, out int model)) return false;
            var f = new float[6];
            for (int i = 0; i < 6; i++)
            {
                if (!float.TryParse(p[2 + i], flts, inv, out f[i]) || float.IsNaN(f[i]) || float.IsInfinity(f[i]) || Math.Abs(f[i]) > 1e6f)
                    return false;
            }
            if (!int.TryParse(p[8], ints, inv, out int hp)) return false;
            if (!int.TryParse(p[9], ints, inv, out int flags)) return false;
            entry = new MissionPropEntry(id, model, f[0], f[1], f[2], f[3], f[4], f[5], hp, flags);
            return true;
        }
    }

    // Partner -> Host: the Partner shot a mirrored mission prop. Server stamps the authoritative SenderId.
    public readonly struct MissionPropHitMessage
    {
        public int SenderId { get; }
        public int PropId { get; }
        public int WeaponHash { get; }
        public float X { get; }
        public float Y { get; }
        public float Z { get; }

        public MissionPropHitMessage(int senderId, int propId, int weaponHash, float x, float y, float z)
        {
            SenderId = senderId;
            PropId = propId;
            WeaponHash = weaponHash;
            X = x;
            Y = y;
            Z = z;
        }

        public object[] EncodeFromClient() => new object[] { PropId, WeaponHash, X, Y, Z };

        public object[] Encode() => new object[] { SenderId, PropId, WeaponHash, X, Y, Z };

        public static bool TryDecodeFromClient(object[] args, int senderId, out MissionPropHitMessage message)
        {
            return TryDecodeAt(args, 0, senderId, out message);
        }

        public static bool TryDecode(object[] args, out MissionPropHitMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetInt(args, 0, out int sender)) return false;
            return TryDecodeAt(args, 1, sender, out message);
        }

        private static bool TryDecodeAt(object[] args, int offset, int senderId, out MissionPropHitMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetInt(args, offset, out int propId) || propId == 0) return false;
            if (!SafeArgs.TryGetInt(args, offset + 1, out int weapon)) return false;
            if (!SafeArgs.TryGetFloat(args, offset + 2, out float x, -1e6f, 1e6f)) return false;
            if (!SafeArgs.TryGetFloat(args, offset + 3, out float y, -1e6f, 1e6f)) return false;
            if (!SafeArgs.TryGetFloat(args, offset + 4, out float z, -1e6f, 1e6f)) return false;
            message = new MissionPropHitMessage(senderId, propId, weapon, x, y, z);
            return true;
        }
    }
}
