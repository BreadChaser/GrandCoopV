using System;
using System.Collections.Generic;
using System.Linq;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public enum PlayTogetherKillKind { RealEnemy, ClonedEnemy, Vehicle }

    public sealed class PlayTogetherMissionStats
    {
        private const int MaximumRoster = 8;
        private readonly Dictionary<int, Contribution> _players = new Dictionary<int, Contribution>();
        private readonly HashSet<(bool Vehicle, int Target)> _kills = new HashSet<(bool Vehicle, int Target)>();
        private int _host;
        private int _enemiesCleared;
        private int _vehiclesCleared;

        private sealed class Contribution
        {
            public int Real;
            public int Cloned;
            public int Vehicles;
            public int Deaths;
            public int Place;
            public int Bonus;
        }

        public void Begin(int host)
        {
            _players.Clear();
            _kills.Clear();
            _enemiesCleared = _vehiclesCleared = 0;
            _host = host;
            Join(host);
        }

        public void Join(int peer)
        {
            if (peer != 0 && !_players.ContainsKey(peer) && _players.Count < MaximumRoster)
                _players.Add(peer, new Contribution());
        }

        public bool RecordKill(int target, int killer, PlayTogetherKillKind kind)
        {
            bool vehicle = kind == PlayTogetherKillKind.Vehicle;
            if (target == 0 || !_kills.Add((vehicle, target))) return false;
            if ((vehicle ? _vehiclesCleared : _enemiesCleared) >= PlayTogetherRecapCodec.MaxStat) return true;
            if (vehicle) Increment(ref _vehiclesCleared);
            else Increment(ref _enemiesCleared);
            if (!_players.TryGetValue(killer, out var player)) return true;
            if (vehicle) Increment(ref player.Vehicles);
            else if (kind == PlayTogetherKillKind.ClonedEnemy) Increment(ref player.Cloned);
            else Increment(ref player.Real);
            return true;
        }

        public void RecordDeath(int player)
        {
            if (_players.TryGetValue(player, out var stats)) Increment(ref stats.Deaths);
        }

        public void ApplyOfficialResult(PlayTogetherMessage result)
        {
            if (result?.Op != PlayTogetherOp.Result || result[0][0] != 0) return;
            for (int i = 1; i < result.RowCount; i++)
            {
                var row = result[i];
                if (!_players.TryGetValue(row[1], out var stats)) continue;
                stats.Place = row[2];
                stats.Bonus = row[4];
            }
        }

        public int[][] RecapRows()
        {
            int[][] players = _players.OrderBy(entry => entry.Key == _host ? 0 : 1).ThenBy(entry => entry.Key)
                .Select(entry => new[] { entry.Key, entry.Value.Real, entry.Value.Cloned, entry.Value.Vehicles,
                    entry.Value.Deaths, entry.Value.Place, entry.Value.Bonus }).ToArray();
            int mvp = PlayTogetherRecapCodec.Mvp(players);
            return new[] { new[] { _enemiesCleared, _vehiclesCleared, mvp } }.Concat(players).ToArray();
        }

        private static void Increment(ref int count) => count = Math.Min(PlayTogetherRecapCodec.MaxStat, count + 1);
    }
}
