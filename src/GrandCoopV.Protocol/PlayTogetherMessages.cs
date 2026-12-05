using System;
using System.Collections.Generic;

namespace GrandCoopV.Protocol
{
    public enum MissionParticipationMode { Off, Classic, PlayTogether }
    public enum PlayTogetherOp { Session = 1, SetMode, Attempt, Grid, Gates, Standings, Progress, Objectives, Contact, Result, Recover, Recap, PartnerDowned }
    public enum RacePhase { Closed, Staging, Running, Finishing, Aborted }
    public enum ParticipationKind { Objective, Pace, RankedRace }
    public enum AttemptCause { None, Finish, Failure, Retry, Stale, ModeOrRole }
    public enum RaceMedium { Foot, Road, Cycle, Water, Swim }
    public enum RouteCoverage { CapturedFrontier, FullVerifiedCourse }
    public enum RaceEntrantKind { Host, Partner, AI }
    public enum RaceEntrantStatus { Staged, Racing, Finished, Stale, Dnf }
    public enum ObjectiveKind { Location, Hostile, Vip, Vehicle, Guard, Prop }
    [Flags] public enum ObjectiveFlags { ContactAllowed = 1, Protect = 2, Moving = 4, AreaOnly = 8 }
    [Flags] public enum RaceGateFlags { Finish = 1, LapEnd = 2, MediumTransition = 4 }

    public readonly struct PlayTogetherScope : IEquatable<PlayTogetherScope>
    {
        public int Epoch { get; }
        public int Revision { get; }
        public int Attempt { get; }

        public PlayTogetherScope(int epoch, int revision, int attempt)
        {
            Epoch = epoch;
            Revision = revision;
            Attempt = attempt;
        }

        public bool MatchesSession(PlayTogetherScope other) => Epoch == other.Epoch && Revision == other.Revision;
        public bool Equals(PlayTogetherScope other) => MatchesSession(other) && Attempt == other.Attempt;
        public override bool Equals(object obj) => obj is PlayTogetherScope other && Equals(other);
        public override int GetHashCode() => unchecked((Epoch * 397 ^ Revision) * 397 ^ Attempt);
    }

    public sealed class PlayTogetherMessage
    {
        public const int Version = 1;
        public const int MaxCounter = int.MaxValue - 1;
        public const int MaxElapsed = 7200000;
        public const int MaxGates = 128;

        public PlayTogetherOp Op { get; }
        public int Sender { get; }
        public PlayTogetherScope Scope { get; }
        public int Sequence { get; }
        public int RowCount => _rows.Length;

        private readonly IReadOnlyList<int>[] _rows;

        internal PlayTogetherMessage(PlayTogetherOp op, int sender, PlayTogetherScope scope, int sequence, int[][] rows)
        {
            Op = op;
            Sender = sender;
            Scope = scope;
            Sequence = sequence;
            _rows = Array.ConvertAll(rows, row => (IReadOnlyList<int>)Array.AsReadOnly(row));
        }

        public IReadOnlyList<int> this[int row] => _rows[row];

        public (RacePhase Phase, int Profile, int Leg, ParticipationKind Kind, int Route, int Elapsed, int GateCount, AttemptCause Cause) Attempt
            => ((RacePhase)this[0][0], this[0][1], this[0][2], (ParticipationKind)this[0][3],
                this[0][4], this[0][5], this[0][6], (AttemptCause)this[0][7]);

        public (int Peer, int Slot, int SyncId, int Model, RaceMedium Medium, int X, int Y, int Z, int Heading, int Ttl) Grid
            => (this[0][0], this[0][1], this[0][2], this[0][3], (RaceMedium)this[0][4],
                this[0][5], this[0][6], this[0][7], this[0][8], this[0][9]);

        public object[] Encode(int? stamp = null) => new object[]
        {
            Version, (int)Op, stamp ?? Sender, Scope.Epoch, Scope.Revision, Scope.Attempt, Sequence,
            PlayTogetherRaceCodec.EncodeRows(_rows)
        };

        public static object[] Encode(PlayTogetherOp op, int sender, PlayTogetherScope scope, int sequence,
            params int[][] rows) => new PlayTogetherMessage(op, sender, scope, sequence, rows).Encode();

        public static bool TryDecode(object[] args, out PlayTogetherMessage message)
        {
            message = null;
            if (args == null || args.Length != 8 || !(args[0] is int version) || version != Version ||
                !(args[1] is int op) || op < 1 || op > (int)PlayTogetherOp.PartnerDowned || !(args[2] is int sender) ||
                !(args[3] is int epoch) || epoch < 1 || epoch > MaxCounter ||
                !(args[4] is int revision) || revision < 1 || revision > MaxCounter ||
                !(args[5] is int attempt) || attempt < 0 || attempt > MaxCounter ||
                !(args[6] is int sequence) || sequence < 0 || sequence > MaxCounter ||
                !(args[7] is string data)) return false;

            var operation = (PlayTogetherOp)op;
            if (operation == PlayTogetherOp.Session ? sequence != 0 : sequence == 0) return false;
            if (operation == PlayTogetherOp.Session || operation == PlayTogetherOp.SetMode || operation == PlayTogetherOp.PartnerDowned)
            {
                if (attempt != 0) return false;
            }
            else if (operation != PlayTogetherOp.Recover && operation != PlayTogetherOp.Recap && attempt == 0) return false;

            if (!PlayTogetherRaceCodec.TryDecodeRows(operation, data, out int[][] rows)) return false;
            if (operation == PlayTogetherOp.Recover && attempt == 0 && rows[0][0] != 0) return false;
            message = new PlayTogetherMessage(operation, sender, new PlayTogetherScope(epoch, revision, attempt), sequence, rows);
            return true;
        }
    }
}
