using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GrandCoopV.Core
{
    // Host environment snapshot piggybacked on HostStateMessage.EncodedDoors as an
    // "ENV:<dayOfWeek>,<windSpeed*10>,<windDirRad*100>" token, plus up to MaxTowLinks
    // "TOW:<carrierSyncId>,<cargoSyncId>,<isCargobob>" rope links. Both are ';'-delimited
    // entries that DoorSync.ApplySyncedHostDoors ignores (< 9 comma fields), so older
    // clients stay 100% compatible.
    public readonly struct EnvSyncSample
    {
        public int DayOfWeek { get; }
        public float WindSpeed { get; }
        public float WindDirection { get; }

        public EnvSyncSample(int dayOfWeek, float windSpeed, float windDirection)
        {
            DayOfWeek = dayOfWeek;
            WindSpeed = windSpeed;
            WindDirection = windDirection;
        }
    }

    public readonly struct TowLinkEntry
    {
        public int CarrierSyncId { get; }
        public int CargoSyncId { get; }
        public bool IsCargobob { get; }

        public TowLinkEntry(int carrierSyncId, int cargoSyncId, bool isCargobob)
        {
            CarrierSyncId = carrierSyncId;
            CargoSyncId = cargoSyncId;
            IsCargobob = isCargobob;
        }
    }

    public static class EnvAndTowSyncCodec
    {
        public const int MaxTowLinks = 4;

        private const float WindSpeedMax = 50f;
        private const float WindDeltaThreshold = 1.5f;
        private const float TwoPi = (float)(Math.PI * 2.0);

        public static string EncodeEnvToken(EnvSyncSample sample)
        {
            int dow = Math.Max(0, Math.Min(6, sample.DayOfWeek));
            float wind = Math.Max(0f, Math.Min(WindSpeedMax, sample.WindSpeed));
            float dir = Math.Max(0f, Math.Min(TwoPi, sample.WindDirection));
            int wind10 = (int)Math.Round(wind * 10f);
            int dir100 = (int)Math.Round(dir * 100f);
            return string.Format(
                CultureInfo.InvariantCulture,
                "ENV:{0},{1},{2}",
                dow,
                wind10,
                dir100);
        }

        public static string EncodeTowTokens(IReadOnlyList<TowLinkEntry> links)
        {
            if (links == null || links.Count == 0) return "";
            StringBuilder sb = new StringBuilder(links.Count * 20);
            int count = 0;
            for (int i = 0; i < links.Count && count < MaxTowLinks; i++)
            {
                TowLinkEntry link = links[i];
                if (link.CarrierSyncId == 0 || link.CargoSyncId == 0 || link.CarrierSyncId == link.CargoSyncId) continue;
                if (count > 0) sb.Append(';');
                sb.Append(string.Format(
                    CultureInfo.InvariantCulture,
                    "TOW:{0},{1},{2}",
                    link.CarrierSyncId,
                    link.CargoSyncId,
                    link.IsCargobob ? 1 : 0));
                count++;
            }
            return sb.ToString();
        }

        public static string AppendTokens(string encodedDoors, string extraTokens)
        {
            bool hasDoors = !string.IsNullOrEmpty(encodedDoors);
            bool hasExtra = !string.IsNullOrEmpty(extraTokens);
            if (hasDoors && hasExtra) return encodedDoors + ";" + extraTokens;
            if (hasDoors) return encodedDoors;
            return hasExtra ? extraTokens : "";
        }

        public static bool TryParseEnvToken(string encodedDoors, out EnvSyncSample sample)
        {
            sample = default(EnvSyncSample);
            if (string.IsNullOrEmpty(encodedDoors)) return false;
            string[] entries = encodedDoors.Split(';');
            for (int i = 0; i < entries.Length; i++)
            {
                string entry = entries[i];
                if (string.IsNullOrEmpty(entry) || !entry.StartsWith("ENV:", StringComparison.Ordinal)) continue;
                string[] f = entry.Substring(4).Split(',');
                if (f.Length != 3) continue;
                int dow, wind10, dir100;
                if (!int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out dow)) continue;
                if (!int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out wind10)) continue;
                if (!int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out dir100)) continue;
                sample = new EnvSyncSample(dow, wind10 / 10f, dir100 / 100f);
                return true;
            }
            return false;
        }

        public static List<TowLinkEntry> ParseTowTokens(string encodedDoors)
        {
            var links = new List<TowLinkEntry>();
            if (string.IsNullOrEmpty(encodedDoors)) return links;
            string[] entries = encodedDoors.Split(';');
            for (int i = 0; i < entries.Length && links.Count < MaxTowLinks; i++)
            {
                string entry = entries[i];
                if (string.IsNullOrEmpty(entry) || !entry.StartsWith("TOW:", StringComparison.Ordinal)) continue;
                string[] f = entry.Substring(4).Split(',');
                if (f.Length != 3) continue;
                int carrierSid, cargoSid, flag;
                if (!int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out carrierSid)) continue;
                if (!int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out cargoSid)) continue;
                if (!int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out flag)) continue;
                if (carrierSid == 0 || cargoSid == 0 || carrierSid == cargoSid) continue;
                links.Add(new TowLinkEntry(carrierSid, cargoSid, flag != 0));
            }
            return links;
        }

        public static bool ShouldApplyWind(float currentWind, float hostWind)
        {
            return Math.Abs(currentWind - hostWind) >= WindDeltaThreshold;
        }

        // Shifts the day-of-month so SET_CLOCK_DATE lands on targetWeekday while
        // staying inside 1..28 (no invalid month dates).
        public static int ComputeAdjustedDayForWeekday(int curDay, int curWeekday, int targetWeekday)
        {
            int day0 = ((curDay - 1) % 28 + 28) % 28;
            int delta = ((targetWeekday - curWeekday) % 7 + 7) % 7;
            return (day0 + delta) % 28 + 1;
        }

        public static float ComputeRopeLength(float distanceMeters, bool isCargobob)
        {
            float min = isCargobob ? 2.0f : 1.5f;
            float max = isCargobob ? 30.0f : 12.0f;
            return Math.Max(min, Math.Min(max, distanceMeters));
        }

        public static string EncodeRadioToken(int vehSyncId, string stationName)
        {
            if (vehSyncId == 0 || string.IsNullOrWhiteSpace(stationName)) return "";
            string trimmed = stationName.Trim();
            if (trimmed.Length > 48 || !IsSafeStationName(trimmed)) return "";
            return string.Format(CultureInfo.InvariantCulture, "RAD:{0},{1}", vehSyncId, trimmed);
        }

        public static bool TryParseRadioToken(string encodedDoors, out int vehSyncId, out string stationName)
        {
            vehSyncId = 0;
            stationName = "";
            if (string.IsNullOrEmpty(encodedDoors)) return false;
            string[] entries = encodedDoors.Split(';');
            for (int i = 0; i < entries.Length; i++)
            {
                string entry = entries[i];
                if (string.IsNullOrEmpty(entry) || !entry.StartsWith("RAD:", StringComparison.Ordinal)) continue;
                string[] f = entry.Substring(4).Split(',');
                if (f.Length != 2) continue;
                int sid;
                if (!int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out sid) || sid == 0) continue;
                string st = f[1].Trim();
                if (st.Length == 0 || st.Length > 48 || !IsSafeStationName(st)) continue;
                vehSyncId = sid;
                stationName = st;
                return true;
            }
            return false;
        }

        private static bool IsSafeStationName(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
                if (!ok) return false;
            }
            return true;
        }
    }
}