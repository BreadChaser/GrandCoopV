using System;
using System.Collections.Generic;
using System.Linq;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public readonly struct RaceStanding
    {
        public int Slot { get; }
        public int Peer { get; }
        public int Next { get; }
        public int LastCrossMs { get; }
        public int FinishMs { get; }
        public float Distance { get; }
        public RaceEntrantStatus Status { get; }
        public int Rank { get; }
        public RaceEntrantKind Kind => Slot == 0 ? RaceEntrantKind.Host : Slot < 16 ? RaceEntrantKind.Partner : RaceEntrantKind.AI;

        public RaceStanding(int slot, int peer, int next, int lastCrossMs, int finishMs,
            float distance, RaceEntrantStatus status, int rank = 0)
        {
            Slot = slot;
            Peer = peer;
            Next = next;
            LastCrossMs = lastCrossMs;
            FinishMs = finishMs;
            Distance = distance;
            Status = status;
            Rank = rank;
        }

        public RaceStanding WithRank(int rank) => new RaceStanding(Slot, Peer, Next, LastCrossMs, FinishMs, Distance, Status, rank);
        public int[] Encode() => new[] { Slot, (int)Kind, Peer, Next, Rank, (int)Status, FinishMs };
    }

    public static class RaceStandings
    {
        public const int StaleRankMs = 1500;
        public const int FinishTieMs = 50;
        public const float DistanceTieMeters = 0.5f;
        public const float DisplayHysteresisMeters = 2f;

        public static IReadOnlyList<RaceStanding> Rank(IEnumerable<RaceStanding> entrants, bool ranked)
        {
            RaceStanding[] input = entrants.ToArray();
            if (!ranked) return input.OrderBy(e => e.Slot).Select(e => e.WithRank(0)).ToArray();
            var result = new List<RaceStanding>(input.Length);
            RaceStanding[] finished = input.Where(e => e.Status == RaceEntrantStatus.Finished)
                .OrderBy(e => e.FinishMs).ThenBy(e => e.Slot).ToArray();
            foreach (var e in finished)
                result.Add(e.WithRank(FinishRank(finished.Select(f => f.FinishMs), e.FinishMs)));

            var running = input.Where(e => e.Status == RaceEntrantStatus.Racing)
                .OrderByDescending(e => e.Next).ThenByDescending(e => e.Distance).ToArray();
            for (int i = 0; i < running.Length;)
            {
                RaceStanding lead = running[i];
                int end = i + 1;
                while (end < running.Length && running[end].Next == lead.Next &&
                    lead.Distance - running[end].Distance <= DistanceTieMeters) end++;
                int rank = result.Count + 1;
                result.AddRange(running.Skip(i).Take(end - i).OrderBy(e => e.LastCrossMs).ThenBy(e => e.Slot)
                    .Select(e => e.WithRank(rank)));
                i = end;
            }
            result.AddRange(input.Where(e => e.Status != RaceEntrantStatus.Finished && e.Status != RaceEntrantStatus.Racing)
                .OrderBy(e => e.Slot).Select(e => e.WithRank(0)));
            return result;
        }

        public static int FinishRank(IEnumerable<int> finishTimes, int finish)
        {
            if (finish <= 0) return 0;
            int[] ordered = finishTimes.Where(ms => ms > 0).OrderBy(ms => ms).ToArray();
            for (int i = 0; i < ordered.Length;)
            {
                int end = i + 1;
                while (end < ordered.Length && ordered[end] - ordered[i] <= FinishTieMs) end++;
                if (finish >= ordered[i] && finish <= ordered[end - 1]) return i + 1;
                i = end;
            }
            return 0;
        }

        public static bool ShouldSettle(int now, int hostFinish, bool resolved, bool canContinue) =>
            hostFinish > 0 && (resolved || !canContinue || now - hostFinish >= PlayTogetherSessionPolicy.FinishGraceMs);

        public static int PodiumAward(int rank) => rank >= 1 && rank <= 3 ? 400 - rank * 100 : 0;

        public static bool IsAwardable(bool sealedCourse, bool verifiedHostFinish, int fieldSize) =>
            sealedCourse && verifiedHostFinish && fieldSize >= 3;
    }
}
