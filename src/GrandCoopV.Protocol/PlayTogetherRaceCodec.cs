using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GrandCoopV.Protocol
{
    internal static class PlayTogetherRaceCodec
    {
        private const int Gates = PlayTogetherMessage.MaxGates;
        private const int Elapsed = PlayTogetherMessage.MaxElapsed;

        internal static string EncodeRows(IEnumerable<IReadOnlyList<int>> rows) =>
            string.Join(";", rows.Select(row => string.Join(",", row.Select(value => value.ToString(CultureInfo.InvariantCulture)))));

        internal static bool TryDecodeRows(PlayTogetherOp op, string data, out int[][] rows)
        {
            rows = null;
            if (data.Length == 0 || data.Length > 850) return false;
            string[] lines = data.Split(';');
            if (lines.Length > 9) return false;
            var parsed = new int[lines.Length][];
            for (int i = 0; i < lines.Length; i++)
            {
                string[] fields = lines[i].Split(',');
                if (fields.Length > 10) return false;
                parsed[i] = new int[fields.Length];
                for (int j = 0; j < fields.Length; j++)
                    if (!TryNumber(fields[j], out parsed[i][j])) return false;
            }

            if (!Valid(op, parsed)) return false;
            rows = parsed;
            return true;
        }

        private static bool TryNumber(string token, out int value)
        {
            value = 0;
            if (token.Length == 0 || token.Length > 11) return false;
            int offset = token[0] == '-' ? 1 : 0;
            for (int i = offset; i < token.Length; i++)
                if (token[i] < '0' || token[i] > '9') return false;
            return int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        private static bool Valid(PlayTogetherOp op, int[][] rows)
        {
            int[] a = rows[0];
            switch (op)
            {
                case PlayTogetherOp.Session:
                    return Single(rows, 2) && In(a[0], 0, 1) && In(a[1], 0, 2) && (a[0] == 1 || a[1] == 1);
                case PlayTogetherOp.SetMode: return Single(rows, 1) && In(a[0], 0, 2);
                case PlayTogetherOp.Attempt: return Single(rows, 8) && ValidAttempt(a);
                case PlayTogetherOp.Grid: return Single(rows, 10) && ValidGrid(a);
                case PlayTogetherOp.Gates: return ValidGates(rows);
                case PlayTogetherOp.Standings: return ValidStandings(rows);
                case PlayTogetherOp.Progress:
                    return Single(rows, 7) && In(a[0], 1, 3) && In(a[1], 0, Gates) && In(a[2], 0, Elapsed) && Point(a, 4);
                case PlayTogetherOp.Objectives: return ValidObjectives(rows);
                case PlayTogetherOp.Contact:
                    return Single(rows, 4) && In(a[0], 1, 65535) && Point(a, 1);
                case PlayTogetherOp.Result: return ValidResult(rows);
                case PlayTogetherOp.Recap: return PlayTogetherRecapCodec.Valid(rows);
                case PlayTogetherOp.PartnerDowned: return Single(rows, 1) && a[0] == 0;
                case PlayTogetherOp.Recover:
                    return Single(rows, 2) && ((a[0] == 0 && a[1] == 0) ||
                        (In(a[0], 1, Gates) && In(a[1], 1, 8) && a[0] + a[1] - 1 <= Gates));
                default: return false;
            }
        }

        private static bool ValidAttempt(int[] a) =>
            In(a[0], 0, 4) && In(a[1], 1, 32767) && In(a[2], 1, 32767) && In(a[3], 0, 2) &&
            In(a[4], 0, 32767) && In(a[5], 0, Elapsed) && In(a[6], 0, Gates) && In(a[7], 0, 5) &&
            (a[3] == 0 ? a[4] == 0 && a[6] == 0 && a[0] != 1 : a[4] > 0 && a[6] > 0) &&
            (a[0] == 0 || a[0] == 4 ? a[7] != 0 : a[7] == 0 || (a[0] == 3 && a[7] == 1));

        private static bool ValidGrid(int[] row)
        {
            if (row[0] == 0 || !In(row[1], 1, 3) || !In(row[4], 0, 4) ||
                !Point(row, 5) || !In(row[8], 0, 3599) || !In(row[9], 200, 4000)) return false;
            bool needsRide = row[4] != (int)RaceMedium.Foot && row[4] != (int)RaceMedium.Swim;
            return needsRide ? row[2] != 0 && row[3] != 0 : row[2] == 0 && row[3] == 0;
        }

        private static bool ValidGates(int[][] rows)
        {
            int[] header = rows[0];
            if (rows.Length < 2 || header.Length != 3 || !In(header[0], 1, 32767) ||
                !In(header[1], 1, Gates) || !In(header[2], 0, 1) || header[1] + rows.Length - 2 > Gates) return false;
            for (int i = 1; i < rows.Length; i++)
            {
                int[] a = rows[i];
                if (a.Length != 10 || a[0] != header[1] + i - 1 || !Point(a, 1) || !In(a[4], 0, 3599) ||
                    !In(a[5], -900, 900) || !In(a[6], 10, 500) || !In(a[7], 5, 500) ||
                    !In(a[8], 0, 4) || !In(a[9], 0, 7)) return false;
            }
            return true;
        }

        private static bool ValidStandings(int[][] rows)
        {
            int[] h = rows[0];
            if (h.Length != 2 || rows.Length < 2 || !In(h[0], 0, Elapsed) || !In(h[1], 0, Gates + 1)) return false;
            var slots = new HashSet<int>();
            var peers = new HashSet<int>();
            for (int i = 1; i < rows.Length; i++)
            {
                int[] a = rows[i];
                if (a.Length != 7 || !In(a[1], 0, 2) || !Slot(a[0], a[1]) || !slots.Add(a[0]) ||
                    (a[1] == 2 ? a[2] != 0 : a[2] == 0 || !peers.Add(a[2])) || !In(a[3], 0, Gates + 1) ||
                    !In(a[4], 0, 8) || !In(a[5], 0, 4) || !In(a[6], 0, h[0]) ||
                    (a[5] == 2 ? a[6] == 0 || a[4] == 0 : a[6] != 0) || (a[5] == 4 && a[4] != 0)) return false;
                if (a[0] == 0 && a[3] != h[1]) return false;
            }
            return slots.Contains(0);
        }

        private static bool ValidObjectives(int[][] rows)
        {
            int[] h = rows[0];
            if (h.Length != 1) return false;
            if (h[0] == 0) return rows.Length == 1;
            if (h[0] != 1 || !In(rows.Length, 2, 5)) return false;
            var ids = new HashSet<int>();
            for (int i = 1; i < rows.Length; i++)
            {
                int[] a = rows[i];
                if (a.Length != 9 || !In(a[0], 1, 65535) || !ids.Add(a[0]) || !In(a[1], 0, 5) ||
                    !Point(a, 4) || !In(a[7], 1, 500) || !In(a[8], 0, 15) || (a[2] != 0 && a[3] == 0)) return false;
                if ((a[8] & 1) != 0 && (a[1] != 1 || a[2] == 0 || (a[8] & 10) != 0)) return false;
            }
            return true;
        }

        private static bool ValidResult(int[][] rows)
        {
            if (rows[0].Length != 1 || !In(rows[0][0], 0, 1) || (rows[0][0] == 0 && rows.Length == 1)) return false;
            var slots = new HashSet<int>();
            var peers = new HashSet<int>();
            for (int i = 1; i < rows.Length; i++)
            {
                int[] a = rows[i];
                if (a.Length != 5 || !Slot(a[0], a[0] == 0 ? 0 : a[0] < 16 ? 1 : 2) || !slots.Add(a[0]) ||
                    (a[0] >= 16 ? a[1] != 0 : a[1] == 0 || !peers.Add(a[1])) ||
                    !In(a[2], 0, 8) || !In(a[3], 0, Elapsed) || (a[2] == 0) != (a[3] == 0) ||
                    !In(a[4], 0, 300) || (a[4] != 0 && (rows[0][0] != 0 || !In(a[0], 1, 3) || !In(a[2], 1, 3)))) return false;
            }
            return true;
        }

        private static bool Slot(int slot, int kind) => kind == 0 ? slot == 0 :
            kind == 1 ? In(slot, 1, 3) : In(slot, 16, 19);
        private static bool Point(int[] row, int i) => In(row[i], -120000, 120000) &&
            In(row[i + 1], -120000, 120000) && In(row[i + 2], -30000, 30000);
        private static bool Single(int[][] rows, int length) => rows.Length == 1 && rows[0].Length == length;
        private static bool In(int value, int min, int max) => value >= min && value <= max;
    }
}
