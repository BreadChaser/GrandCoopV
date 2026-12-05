using System;
using System.Collections.Generic;
using System.Linq;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    // Owned by ServerSessionRouter. Call every method under the router lock.
    internal sealed class PlayTogetherSessionRelay
    {
        private readonly HashSet<int> _capable = new HashSet<int>();
        private readonly Dictionary<(int, PlayTogetherOp, bool), Bucket> _rates = new Dictionary<(int, PlayTogetherOp, bool), Bucket>();
        private readonly Dictionary<(int, PlayTogetherOp), int> _sequences = new Dictionary<(int, PlayTogetherOp), int>();
        private readonly Dictionary<int, int> _downedSequences = new Dictionary<int, int>();
        private int _recapSequence;
        private int _raceRecapAttempt;
        private readonly HashSet<int> _eligible = new HashSet<int>();
        private readonly Dictionary<int, PlayTogetherMessage> _grid = new Dictionary<int, PlayTogetherMessage>();
        private readonly Dictionary<int, long> _gridUntil = new Dictionary<int, long>();
        private readonly SortedDictionary<int, PlayTogetherMessage> _gates = new SortedDictionary<int, PlayTogetherMessage>();
        private readonly Dictionary<int, IReadOnlyList<int>> _gateRows = new Dictionary<int, IReadOnlyList<int>>();
        private readonly HashSet<(int, int)> _contacts = new HashSet<(int, int)>();
        private readonly Dictionary<int, (int Ordinal, int Elapsed)> _progress = new Dictionary<int, (int, int)>();
        private readonly HashSet<int> _gateSequences = new HashSet<int>();
        private PlayTogetherMessage _attemptState;
        private PlayTogetherMessage _standings;
        private PlayTogetherMessage _objectives;
        private object[] _resultReceipt;
        private string _resultRequest;
        private int _attempt;
        private int _host;
        private int _epoch;
        private int _revision;
        private long _lastHeartbeat;
        private long _objectivesAt;
        private long? _hostFinishedAt;
        private int _coverage = -1;
        private MissionParticipationMode _mode = MissionParticipationMode.Classic;

        private PlayTogetherScope Scope => new PlayTogetherScope(_epoch, _revision, _attempt);
        private bool Active => _attemptState != null && PlayTogetherSessionPolicy.Active(_attemptState.Attempt.Phase);
        private bool Sealed => _coverage == 1 && _attemptState != null && _gateRows.Count == _attemptState.Attempt.GateCount;

        public bool SetCapability(int peer, bool capable)
        {
            bool changed = _capable.Contains(peer) != capable;
            if (capable) _capable.Add(peer);
            else RemovePeer(peer);
            if (!changed || peer != _host || _epoch == 0) return false;
            if (_revision < PlayTogetherMessage.MaxCounter) ResetMode(MissionParticipationMode.Classic, _revision + 1);
            return true;
        }

        public void RemovePeer(int peer)
        {
            _capable.Remove(peer);
            _downedSequences.Remove(peer);
            _eligible.Remove(peer);
            _grid.Remove(peer);
            _gridUntil.Remove(peer);
            _progress.Remove(peer);
            _contacts.RemoveWhere(contact => contact.Item1 == peer);
            foreach (var key in _rates.Keys.Where(key => key.Item1 == peer).ToArray()) _rates.Remove(key);
            foreach (var key in _sequences.Keys.Where(key => key.Item1 == peer).ToArray()) _sequences.Remove(key);
        }

        public void ChangeHost(int host)
        {
            _host = host;
            if (_epoch < int.MaxValue) _epoch++;
            ResetMode(MissionParticipationMode.Classic, 1);
            _rates.Clear();
        }

        private void ResetMode(MissionParticipationMode mode, int revision)
        {
            _mode = mode;
            _revision = revision;
            _attempt = _recapSequence = _raceRecapAttempt = 0;
            _downedSequences.Clear();
            ClearAttempt();
        }

        private void ClearAttempt()
        {
            _attemptState = _standings = _objectives = null;
            _resultReceipt = null;
            _resultRequest = null;
            _coverage = -1;
            _hostFinishedAt = null;
            _eligible.Clear();
            _grid.Clear();
            _gridUntil.Clear();
            _gates.Clear();
            _gateRows.Clear();
            _gateSequences.Clear();
            _contacts.Clear();
            _progress.Clear();
            _sequences.Clear();
        }

        public void Expire(long now)
        {
            if (!Active || now - _lastHeartbeat < PlayTogetherSessionPolicy.ServerLeaseMs) return;
            var old = _attemptState.Attempt;
            object[] receipt = _resultReceipt;
            string request = _resultRequest;
            bool settled = receipt != null;
            int sequence = Math.Min(PlayTogetherMessage.MaxCounter, _attemptState.Sequence + 1);
            var stale = PlayTogetherMessage.Encode(PlayTogetherOp.Attempt, _host, Scope, sequence,
                new[] { (int)(settled ? RacePhase.Closed : RacePhase.Aborted), old.Profile, old.Leg, (int)old.Kind,
                    old.Route, old.Elapsed, old.GateCount, (int)(settled ? AttemptCause.Finish : AttemptCause.Stale) });
            ClearAttempt();
            _resultReceipt = receipt;
            _resultRequest = request;
            PlayTogetherMessage.TryDecode(stale, out _attemptState);
        }

        public void Snapshot(int peer, long now, List<ServerSessionDelivery> outgoing)
        {
            Expire(now);
            if (_host == 0 || _epoch > PlayTogetherMessage.MaxCounter || !_capable.Contains(peer)) return;
            AddSession(new[] { peer }, outgoing);
            Replay(peer, 0, 0, now, outgoing);
        }

        private void AddSession(int[] recipients, List<ServerSessionDelivery> outgoing)
        {
            if (_host == 0 || recipients.Length == 0) return;
            outgoing.Add(new ServerSessionDelivery(recipients, CoopEvents.PlayTogether,
                PlayTogetherMessage.Encode(PlayTogetherOp.Session, _host, new PlayTogetherScope(_epoch, _revision, 0), 0,
                    new[] { _capable.Contains(_host) ? 1 : 0, (int)_mode })));
        }

        public void Handle(int sender, PlayTogetherMessage msg, int[] ready, long now,
            CoopWalletEngine wallet, List<ServerSessionDelivery> outgoing)
        {
            Expire(now);
            if (_host == 0 || !ready.Contains(sender) || !_capable.Contains(sender) || msg.Sender != 0 ||
                !msg.Scope.MatchesSession(Scope) || msg.Op == PlayTogetherOp.Session) return;

            bool isHost = sender == _host;
            int[] peers = ready.Where(_capable.Contains).ToArray();
            if (msg.Op == PlayTogetherOp.Recover)
            {
                if ((msg.Scope.Attempt == 0 || msg.Scope.Attempt == _attempt) && Acquire(sender, msg.Op, now) &&
                    AcceptSequence(sender, msg))
                {
                    AddSession(new[] { sender }, outgoing);
                    Replay(sender, msg[0][0], msg[0][1], now, outgoing);
                }
                return;
            }

            if (isHost == PlayTogetherSessionPolicy.PartnerOperation(msg.Op)) return;
            if (!isHost && !_eligible.Contains(sender) && msg.Op != PlayTogetherOp.Contact &&
                msg.Op != PlayTogetherOp.PartnerDowned) return;
            if (msg.Op == PlayTogetherOp.SetMode)
            {
                if (!Acquire(sender, msg.Op, now) || !AcceptSequence(sender, msg)) return;
                var next = (MissionParticipationMode)msg[0][0];
                if (_mode != next && _revision < PlayTogetherMessage.MaxCounter)
                {
                    ResetMode(next, _revision + 1);
                    AddSession(peers, outgoing);
                }
                else AddSession(new[] { sender }, outgoing);
                return;
            }

            bool terminal = msg.Op == PlayTogetherOp.Attempt && !PlayTogetherSessionPolicy.Active(msg.Attempt.Phase);
            if (_mode != MissionParticipationMode.PlayTogether || !Acquire(sender, msg.Op, now, terminal)) return;
            if (msg.Op == PlayTogetherOp.Recap || msg.Op == PlayTogetherOp.PartnerDowned)
            {
                RelayMissionContribution(sender, msg, peers, outgoing);
                return;
            }
            if (msg.Op == PlayTogetherOp.Attempt)
            {
                if (ApplyAttempt(sender, msg, peers, now)) Send(outgoing, peers, msg, sender);
                return;
            }

            if (msg.Scope.Attempt != _attempt || _attemptState == null) return;
            if (msg.Op == PlayTogetherOp.Result)
            {
                Settle(sender, msg, peers, ready, now, wallet, outgoing);
                return;
            }

            if (!Active || (msg.Op != PlayTogetherOp.Gates && !IsNewSequence(sender, msg))) return;
            int[] recipients = GetRecipients(sender, msg, peers, now);
            if (recipients.Length == 0) return;
            if (msg.Op != PlayTogetherOp.Gates) AcceptSequence(sender, msg);
            Send(outgoing, recipients, msg, sender);
        }

        private void RelayMissionContribution(int sender, PlayTogetherMessage msg, int[] peers,
            List<ServerSessionDelivery> outgoing)
        {
            if (msg.Op == PlayTogetherOp.PartnerDowned)
            {
                if (_downedSequences.TryGetValue(sender, out int previous) && msg.Sequence <= previous) return;
                _downedSequences[sender] = msg.Sequence;
                Send(outgoing, new[] { _host }, msg, sender);
                return;
            }

            if (msg.Sequence <= _recapSequence || msg[1][0] != _host || !ValidRecapPlacement(msg)) return;
            _recapSequence = msg.Sequence;
            if (msg.Scope.Attempt != 0) _raceRecapAttempt = msg.Scope.Attempt;
            Send(outgoing, peers, msg, sender);
        }

        private bool ValidRecapPlacement(PlayTogetherMessage msg)
        {
            var official = new Dictionary<int, IReadOnlyList<int>>();
            int attempt = msg.Scope.Attempt;
            if (attempt != 0)
            {
                if (attempt != _attempt || attempt == _raceRecapAttempt ||
                    !PlayTogetherMessage.TryDecode(_resultReceipt, out var result) || result[0][0] != 0) return false;
                for (int i = 1; i < result.RowCount; i++)
                    if (result[i][1] != 0) official.Add(result[i][1], result[i]);
            }

            for (int i = 1; i < msg.RowCount; i++)
            {
                var row = msg[i];
                official.TryGetValue(row[0], out var receipt);
                if (row[5] != (receipt?[2] ?? 0) || row[6] != (receipt?[4] ?? 0)) return false;
            }
            return true;
        }

        private bool ApplyAttempt(int sender, PlayTogetherMessage msg, int[] peers, long now)
        {
            var next = msg.Attempt;
            if (msg.Scope.Attempt == _attempt + 1)
            {
                if (Active || !PlayTogetherSessionPolicy.CanStart(next.Phase, next.Kind)) return false;
                ClearAttempt();
                _attempt = msg.Scope.Attempt;
                _eligible.UnionWith(peers.Where(id => id != _host));
            }
            else
            {
                if (msg.Scope.Attempt != _attempt || !Active || !PlayTogetherSessionPolicy.SameActivity(_attemptState, msg)
                    || !PlayTogetherSessionPolicy.CanTransition(_attemptState.Attempt.Phase, next.Phase)) return false;
                if (next.Phase == RacePhase.Closed && next.Kind != ParticipationKind.Objective && _resultReceipt == null) return false;
                if (next.Phase == RacePhase.Finishing && next.Kind == ParticipationKind.RankedRace && !Sealed) return false;
            }

            if (!AcceptSequence(sender, msg)) return false;
            _attemptState = msg;
            _lastHeartbeat = now;
            if (!Active)
            {
                _eligible.Clear();
                _grid.Clear();
                _gridUntil.Clear();
                _objectives = null;
            }
            return true;
        }

        private int[] GetRecipients(int sender, PlayTogetherMessage msg, int[] peers, long now)
        {
            switch (msg.Op)
            {
                case PlayTogetherOp.Grid:
                    return peers.Contains(msg.Grid.Peer) && AcceptGrid(msg, now) ? new[] { msg.Grid.Peer } : Array.Empty<int>();
                case PlayTogetherOp.Gates:
                    if (AcceptGates(msg)) return peers;
                    break;
                case PlayTogetherOp.Standings:
                    if (AcceptStandings(msg, now)) return peers;
                    break;
                case PlayTogetherOp.Objectives:
                    _objectives = msg;
                    _objectivesAt = now;
                    _contacts.RemoveWhere(contact => !HasContactTarget(contact.Item2));
                    return peers;
                case PlayTogetherOp.Progress:
                    if (AcceptProgress(sender, msg, now)) return new[] { _host };
                    break;
                case PlayTogetherOp.Contact:
                    if (HasFreshObjectives(now) && _contacts.Count < 128 && HasContactTarget(msg[0][0]) && _contacts.Add((sender, msg[0][0]))) return new[] { _host };
                    break;
            }
            return Array.Empty<int>();
        }

        private bool AcceptGrid(PlayTogetherMessage msg, long now)
        {
            var grid = msg.Grid;
            if (_attemptState.Attempt.Phase != RacePhase.Staging || !_eligible.Contains(grid.Peer)) return false;
            if (_grid.TryGetValue(grid.Peer, out var prior))
            {
                if (!prior[0].Take(9).SequenceEqual(msg[0].Take(9))) return false;
            }
            else if (_grid.Values.Any(item => item.Grid.Slot == grid.Slot ||
                (grid.SyncId != 0 && item.Grid.SyncId == grid.SyncId))) return false;
            _grid[grid.Peer] = msg;
            _gridUntil[grid.Peer] = now + grid.Ttl;
            return true;
        }

        private bool AcceptGates(PlayTogetherMessage msg)
        {
            var attempt = _attemptState.Attempt;
            var header = msg[0];
            if (_gateSequences.Contains(msg.Sequence) || attempt.Route == 0 || header[0] != attempt.Route || (_coverage != -1 && _coverage != header[2])) return false;
            for (int i = 1; i < msg.RowCount; i++)
            {
                var row = msg[i];
                bool finish = (row[9] & (int)RaceGateFlags.Finish) != 0;
                if (row[0] > attempt.GateCount || (header[2] == 1 && finish != (row[0] == attempt.GateCount))) return false;
                if (_gateRows.TryGetValue(row[0], out var prior) && !prior.SequenceEqual(row)) return false;
            }

            if (_gates.TryGetValue(header[1], out var chunk) && chunk.RowCount > msg.RowCount) return false;
            if (!Enumerable.Range(1, msg.RowCount - 1).Any(i => !_gateRows.ContainsKey(msg[i][0]))) return false;
            _gateSequences.Add(msg.Sequence);
            _coverage = header[2];
            for (int i = 1; i < msg.RowCount; i++) _gateRows[msg[i][0]] = msg[i];
            _gates[header[1]] = msg;
            return true;
        }

        private bool AcceptStandings(PlayTogetherMessage msg, long now)
        {
            var attempt = _attemptState.Attempt;
            if (attempt.Kind == ParticipationKind.Objective || attempt.Phase == RacePhase.Staging ||
                (_standings != null && msg[0][0] < _standings[0][0])) return false;
            var previous = _standings == null ? null : Enumerable.Range(1, _standings.RowCount - 1)
                .ToDictionary(i => _standings[i][0], i => _standings[i]);
            var seen = new HashSet<int>();
            for (int i = 1; i < msg.RowCount; i++)
            {
                var row = msg[i];
                seen.Add(row[0]);
                if (row[4] >= msg.RowCount || row[3] > attempt.GateCount + 1 ||
                    (row[5] == (int)RaceEntrantStatus.Finished && row[3] != attempt.GateCount + 1)) return false;
                if (row[1] == (int)RaceEntrantKind.Host && row[2] != _host) return false;
                if (row[1] == (int)RaceEntrantKind.Partner && (!_grid.TryGetValue(row[2], out var grid) || grid.Grid.Slot != row[0])) return false;
                if (previous == null) continue;
                if (!previous.TryGetValue(row[0], out var old) || old[2] != row[2] || row[3] < old[3]) return false;
                if (old[5] == (int)RaceEntrantStatus.Dnf && row[5] != old[5]) return false;
                if (old[5] == (int)RaceEntrantStatus.Finished && (row[5] != old[5] || row[6] != old[6])) return false;
            }
            if (previous != null && previous.Values.Any(row => !seen.Contains(row[0]) &&
                (row[1] != (int)RaceEntrantKind.Partner || _grid.ContainsKey(row[2])))) return false;
            for (int i = 1; i < msg.RowCount; i++)
                if (msg[i][0] == 0 && msg[i][5] == (int)RaceEntrantStatus.Finished && !_hostFinishedAt.HasValue)
                    _hostFinishedAt = now;
            _standings = msg;
            return true;
        }

        private bool AcceptProgress(int sender, PlayTogetherMessage msg, long now)
        {
            var row = msg[0];
            var attempt = _attemptState.Attempt;
            if (!_grid.TryGetValue(sender, out var grid) || row[0] != grid.Grid.Slot || row[3] != grid.Grid.SyncId ||
                row[1] > attempt.GateCount || (attempt.Phase == RacePhase.Staging && (row[1] != 0 || now >= _gridUntil[sender])) ||
                (attempt.Phase != RacePhase.Staging && row[1] == 0)) return false;
            if (_progress.TryGetValue(sender, out var previous) &&
                (row[1] <= previous.Ordinal || row[2] < previous.Elapsed)) return false;
            _progress[sender] = (row[1], row[2]);
            return true;
        }

        private bool HasFreshObjectives(long now) => _objectives != null &&
            MissionParticipationObjectivePolicy.Fresh(_objectivesAt, now);

        private bool HasContactTarget(int id) => _objectives != null && Enumerable.Range(1, _objectives.RowCount - 1)
            .Any(i => _objectives[i][0] == id && (_objectives[i][8] & (int)ObjectiveFlags.ContactAllowed) != 0);

        private void Settle(int sender, PlayTogetherMessage msg, int[] peers, int[] ready, long now,
            CoopWalletEngine wallet, List<ServerSessionDelivery> outgoing)
        {
            string request = (string)msg.Encode()[7];
            if (_resultReceipt != null)
            {
                if (request == _resultRequest) outgoing.Add(new ServerSessionDelivery(new[] { sender }, CoopEvents.PlayTogether, _resultReceipt));
                return;
            }

            if (_attemptState.Attempt.Phase != RacePhase.Finishing || !IsNewSequence(sender, msg)) return;
            bool official = msg[0][0] == 0;
            if (official && (!Sealed || _attemptState.Attempt.Kind != ParticipationKind.RankedRace ||
                !_hostFinishedAt.HasValue || now - _hostFinishedAt.Value > PlayTogetherSessionPolicy.FinishGraceMs + 1000 ||
                !ValidateResult(msg))) return;
            if (!official && msg.RowCount != 1 && !ValidateResult(msg)) return;

            var rows = new List<int[]> { msg[0].ToArray() };
            int remaining = 600;
            int credited = 0;
            for (int i = 1; i < msg.RowCount; i++)
            {
                int[] row = msg[i].ToArray();
                int award = official && row[0] >= 1 && row[0] <= 3 && _grid.ContainsKey(row[1]) && _progress.ContainsKey(row[1]) && peers.Contains(row[1])
                    ? Math.Min(remaining, RaceStandings.PodiumAward(row[2])) : 0;
                row[4] = wallet.Credit(award);
                credited += row[4];
                remaining -= row[4];
                rows.Add(row);
            }

            _resultRequest = request;
            _resultReceipt = PlayTogetherMessage.Encode(PlayTogetherOp.Result, sender, Scope, msg.Sequence, rows.ToArray());
            AcceptSequence(sender, msg);
            outgoing.Add(new ServerSessionDelivery(peers, CoopEvents.PlayTogether, _resultReceipt));
            if (credited > 0)
                outgoing.Add(new ServerSessionDelivery(ready.Where(id => id != _host).ToArray(),
                    CoopEvents.CoopCmd, "WALLET_SYNC", wallet.CurrentBalance));
        }

        private bool ValidateResult(PlayTogetherMessage result)
        {
            if (_standings == null || !_hostFinishedAt.HasValue || result.RowCount != _standings.RowCount || result.RowCount < 4) return false;
            var rows = Enumerable.Range(1, _standings.RowCount - 1).Select(i => _standings[i]).ToDictionary(row => row[0]);
            var host = rows[0];
            if (host[5] != (int)RaceEntrantStatus.Finished) return false;
            int previousSlot = -1;
            for (int i = 1; i < result.RowCount; i++)
            {
                var row = result[i];
                if (row[0] <= previousSlot || row[4] != 0 || !rows.TryGetValue(row[0], out var state) || state[2] != row[1]) return false;
                previousSlot = row[0];
                if (state[5] == (int)RaceEntrantStatus.Dnf)
                {
                    if (row[2] != 0 || row[3] != 0) return false;
                    continue;
                }
                int rank = RaceStandings.FinishRank(rows.Values.Select(entry => entry[6]), row[3]);
                if (state[5] != (int)RaceEntrantStatus.Finished || row[3] != state[6] ||
                    row[3] > host[6] + PlayTogetherSessionPolicy.FinishGraceMs || row[2] != rank || state[4] != rank) return false;
            }
            return true;
        }

        private void Replay(int peer, int first, int count, long now, List<ServerSessionDelivery> outgoing)
        {
            int[] target = { peer };
            if (first != 0)
            {
                foreach (var chunk in _gates.Values)
                    if (chunk[0][1] < first + count && chunk[0][1] + chunk.RowCount - 1 > first)
                        Send(outgoing, target, chunk, _host);
                return;
            }
            if (_attemptState == null) return;
            Send(outgoing, target, _attemptState, _host);
            if (Active)
            {
                if (_attemptState.Attempt.Phase == RacePhase.Staging && _grid.TryGetValue(peer, out var grid) &&
                    _gridUntil[peer] - now >= 200)
                {
                    int[] row = grid[0].ToArray();
                    row[9] = (int)(_gridUntil[peer] - now);
                    outgoing.Add(new ServerSessionDelivery(target, CoopEvents.PlayTogether,
                        PlayTogetherMessage.Encode(PlayTogetherOp.Grid, _host, grid.Scope, grid.Sequence, row)));
                }
                if (_standings != null) Send(outgoing, target, _standings, _host);
                if (HasFreshObjectives(now)) Send(outgoing, target, _objectives, _host);
            }
            if (_resultReceipt != null) outgoing.Add(new ServerSessionDelivery(target, CoopEvents.PlayTogether, _resultReceipt));
        }

        private static void Send(List<ServerSessionDelivery> outgoing, int[] recipients, PlayTogetherMessage msg, int sender) =>
            outgoing.Add(new ServerSessionDelivery(recipients, CoopEvents.PlayTogether, msg.Encode(sender)));

        private bool IsNewSequence(int sender, PlayTogetherMessage msg) =>
            !_sequences.TryGetValue((sender, msg.Op), out int high) || msg.Sequence > high;

        private bool AcceptSequence(int sender, PlayTogetherMessage msg)
        {
            if (!IsNewSequence(sender, msg)) return false;
            _sequences[(sender, msg.Op)] = msg.Sequence;
            return true;
        }

        private bool Acquire(int sender, PlayTogetherOp op, long now, bool terminal = false)
        {
            var key = (sender, op, terminal);
            if (!_rates.TryGetValue(key, out Bucket rate))
                _rates[key] = rate = new Bucket(op, now);
            return rate.Acquire(now);
        }

        private sealed class Bucket
        {
            private readonly int _perSecond;
            private readonly int _burst;
            private long _last;
            private double _tokens;

            public Bucket(PlayTogetherOp op, long now)
            {
                switch (op)
                {
                    case PlayTogetherOp.Attempt: _perSecond = 5; _burst = 5; break;
                    case PlayTogetherOp.Grid: _perSecond = 4; _burst = 4; break;
                    case PlayTogetherOp.Gates: _perSecond = 16; _burst = 16; break;
                    case PlayTogetherOp.Standings: _perSecond = 5; _burst = 2; break;
                    case PlayTogetherOp.Objectives: _perSecond = 5; _burst = 3; break;
                    case PlayTogetherOp.Progress: _perSecond = 10; _burst = 4; break;
                    case PlayTogetherOp.Contact: _perSecond = 2; _burst = 2; break;
                    case PlayTogetherOp.Recover: _perSecond = 1; _burst = 1; break;
                    default: _perSecond = 3; _burst = 2; break;
                }
                _last = now;
                _tokens = _burst;
            }

            public bool Acquire(long now)
            {
                _tokens = Math.Min(_burst, _tokens + Math.Max(0, now - _last) * _perSecond / 1000.0);
                _last = now;
                if (_tokens < 1) return false;
                _tokens--;
                return true;
            }
        }
    }
}
