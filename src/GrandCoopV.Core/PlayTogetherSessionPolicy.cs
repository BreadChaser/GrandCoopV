using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public static class PlayTogetherSessionPolicy
    {
        public const int LegacyFallbackMs = 4000;
        public const int ClientLeaseMs = 3000;
        public const int ServerLeaseMs = 5000;
        public const int FinishGraceMs = 12000;

        public static MissionParticipationMode ParsePreference(string value)
        {
            switch (value?.Trim())
            {
                case "off": return MissionParticipationMode.Off;
                case "play-together": return MissionParticipationMode.PlayTogether;
                default: return MissionParticipationMode.Classic;
            }
        }

        public static string PreferenceToken(MissionParticipationMode mode) =>
            mode == MissionParticipationMode.Off ? "off" :
            mode == MissionParticipationMode.PlayTogether ? "play-together" : "classic";

        public static string ModeLabel(MissionParticipationMode mode) =>
            mode == MissionParticipationMode.Off ? "Off" :
            mode == MissionParticipationMode.PlayTogether ? "Play Together" : "Classic";

        public static MissionParticipationMode Cycle(MissionParticipationMode mode) =>
            (MissionParticipationMode)(((int)mode + 1) % 3);

        public static MissionParticipationMode LegacyMode(bool isHost, MissionParticipationMode preferred) =>
            isHost && preferred == MissionParticipationMode.Off ? MissionParticipationMode.Off : MissionParticipationMode.Classic;

        public static bool ShouldRunClassic(bool negotiated, bool legacy, bool isHost,
            MissionParticipationMode effective, MissionParticipationMode preferred) =>
            effective == MissionParticipationMode.Classic && (negotiated || legacy) &&
            (!isHost || preferred == MissionParticipationMode.Classic ||
                (legacy && LegacyMode(true, preferred) == MissionParticipationMode.Classic));

        public static bool RoleIdentityChanged(bool oldRole, int oldHost, bool newRole, int newHost) =>
            oldRole != newRole || oldHost != newHost;

        public static bool IsNewSession(PlayTogetherScope current, PlayTogetherScope next) =>
            next.Epoch > current.Epoch || (next.Epoch == current.Epoch && next.Revision > current.Revision);

        public static bool Active(RacePhase phase) =>
            phase == RacePhase.Staging || phase == RacePhase.Running || phase == RacePhase.Finishing;

        public static bool CanStart(RacePhase phase, ParticipationKind kind) =>
            kind == ParticipationKind.Objective ? phase == RacePhase.Running : phase == RacePhase.Staging;

        public static bool CanTransition(RacePhase from, RacePhase to) =>
            from == to || (Active(from) && to == RacePhase.Aborted) ||
            (from == RacePhase.Staging && to == RacePhase.Running) ||
            (from == RacePhase.Running && to == RacePhase.Finishing) ||
            (from == RacePhase.Finishing && to == RacePhase.Closed);

        public static bool SameActivity(PlayTogetherMessage previous, PlayTogetherMessage incoming)
        {
            var a = previous.Attempt;
            var b = incoming.Attempt;
            return a.Profile == b.Profile && a.Leg == b.Leg && a.Kind == b.Kind &&
                a.Route == b.Route && a.GateCount == b.GateCount && a.Elapsed <= b.Elapsed;
        }

        public static bool PartnerOperation(PlayTogetherOp op) =>
            op == PlayTogetherOp.Progress || op == PlayTogetherOp.Contact || op == PlayTogetherOp.PartnerDowned;
    }
}
