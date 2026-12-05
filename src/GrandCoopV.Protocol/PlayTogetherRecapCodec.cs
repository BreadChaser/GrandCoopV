using System.Collections.Generic;

namespace GrandCoopV.Protocol
{
    public static class PlayTogetherRecapCodec
    {
        public const int MaxStat = 10000;

        // A tie in kills and vehicle kills shares MVP rather than picking a player ID.
        public static int Mvp(IEnumerable<IReadOnlyList<int>> players)
        {
            int best = 0;
            int winner = 0;
            foreach (var row in players)
            {
                int score = (row[1] + row[2]) * (MaxStat + 1) + row[3];
                if (score > best) { best = score; winner = row[0]; }
                else if (score == best) winner = 0;
            }
            return winner;
        }

        internal static bool Valid(int[][] rows)
        {
            if (rows.Length < 2 || rows[0].Length != 3 || !Stat(rows[0][0]) || !Stat(rows[0][1])) return false;
            var peers = new HashSet<int>();
            int enemies = 0;
            int vehicles = 0;
            for (int i = 1; i < rows.Length; i++)
            {
                var row = rows[i];
                if (row.Length != 7 || row[0] == 0 || !peers.Add(row[0]) ||
                    !Stat(row[1]) || !Stat(row[2]) || !Stat(row[3]) || !Stat(row[4]) ||
                    row[5] < 0 || row[5] > 8 || row[6] < 0 || row[6] > 300 ||
                    (row[6] != 0 && (row[5] < 1 || row[5] > 3))) return false;
                enemies += row[1] + row[2];
                vehicles += row[3];
            }
            return enemies <= rows[0][0] && vehicles <= rows[0][1] &&
                rows[0][2] == Mvp(new System.ArraySegment<int[]>(rows, 1, rows.Length - 1));
        }

        private static bool Stat(int value) => value >= 0 && value <= MaxStat;
    }
}
