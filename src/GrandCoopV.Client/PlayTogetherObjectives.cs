using System;
using System.Linq;
using GTA;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal sealed class PlayTogetherObjectives
    {
        private readonly Func<int, Ped> _peer;
        private readonly Func<PlayTogetherOp, int[][], bool> _send;
        private readonly ObjectiveContactTracker _confirmed = new ObjectiveContactTracker();
        private PlayTogetherMessage _frame;
        private long _receivedAt;
        private long _nextHostUpdate;
        private long _aimSince = -1;
        private long _ackUntil;
        private int _targetHandle;
        private int _targetSerial;
        private int _contacted;
        private int _lookedAt;
        private bool _hadTargets;
        private ObjectiveSite _site;

        public PlayTogetherObjectives(Func<int, Ped> peer, Func<PlayTogetherOp, int[][], bool> send)
        {
            _peer = peer;
            _send = send;
        }

        public void Begin(PlayTogetherMessage attempt)
        {
            _site = PlayTogetherProfileCatalog.Find(attempt.Attempt.Profile, attempt.Attempt.Leg)?.Cover;
        }

        public void TickHost(PlayTogetherMissionObserver observer, long now)
        {
            if (now < _nextHostUpdate) return;
            _nextHostUpdate = now + 1000;
            var target = observer.ReadAuthoredTarget();
            if (Exists(target))
            {
                int sync = RageCoopBridge.LookupSyncedPedId(target);
                if (_targetHandle != target.Handle)
                {
                    _targetSerial = _targetSerial % 65533 + 1;
                    _targetHandle = target.Handle;
                }
                Vec3F p = Position(target);
                Vec3F cover = observer.CurrentProfile.Cover.Cover;
                _send(PlayTogetherOp.Objectives, new[]
                {
                    new[] { 1 },
                    Row(_targetSerial + 2, ObjectiveKind.Hostile, sync, target.Model.Hash, p, 5,
                        sync != 0 ? ObjectiveFlags.ContactAllowed : ObjectiveFlags.AreaOnly),
                    Row(2, ObjectiveKind.Location, 0, 0, cover, observer.CurrentProfile.Cover.CoverRadius, ObjectiveFlags.AreaOnly)
                });
                _hadTargets = true;
                return;
            }
            _targetHandle = 0;
            if (observer.Objective.Handle != 0)
            {
                _send(PlayTogetherOp.Objectives, new[]
                {
                    new[] { 1 },
                    Row(1, ObjectiveKind.Location, 0, 0, observer.Objective.Position, 6, ObjectiveFlags.AreaOnly)
                });
                _hadTargets = true;
            }
            else if (_hadTargets)
            {
                _send(PlayTogetherOp.Objectives, new[] { new[] { 0 } });
                _hadTargets = false;
            }
        }

        private static int[] Row(int id, ObjectiveKind kind, int sync, int model, Vec3F p, float radius, ObjectiveFlags flags) =>
            new[] { id, (int)kind, sync, model, RaceGeometry.Dm(p.X), RaceGeometry.Dm(p.Y), RaceGeometry.Dm(p.Z),
                RaceGeometry.Dm(radius), (int)flags };

        public void Receive(PlayTogetherMessage msg, long now, bool host, PlayTogetherProfile profile)
        {
            if (msg.Op == PlayTogetherOp.Objectives)
            {
                _frame = msg;
                _receivedAt = now;
                return;
            }
            if (!host || _targetHandle == 0 || msg[0][0] != _targetSerial + 2 || profile?.Cover == null ||
                !MissionParticipationObjectivePolicy.Fresh(_receivedAt, now)) return;
            var me = Game.Player.Character;
            var target = Entity.FromHandle(_targetHandle) as Ped;
            var partner = _peer(msg.Sender);
            if (!Exists(partner)) return;
            if (_confirmed.TryConfirm(msg.Sender, msg[0][0], profile.Cover, RaceGeometry.ReadPoint(msg[0], 1),
                Position(partner), IsAuthoredTarget(target, me, profile.Cover), HasLos(partner, target)))
                _ackUntil = now + 3500;
        }

        public void TickPartner(long now, bool blocked)
        {
            if (blocked || _frame == null || !MissionParticipationObjectivePolicy.Fresh(_receivedAt, now))
            {
                _aimSince = -1;
                return;
            }
            var target = Enumerable.Range(1, _frame.RowCount - 1).Select(i => _frame[i])
                .FirstOrDefault(row => ((ObjectiveFlags)row[8] & ObjectiveFlags.ContactAllowed) != 0);
            if (target == null) { _aimSince = -1; return; }
            Ped me = Game.Player.Character;
            Ped ped = RageCoopBridge.LookupSyncedPed(target[2]);
            if (!Exists(me) || !Exists(ped) || ped.IsDead || ped.IsPlayer || _contacted == target[0] ||
                !MissionParticipationObjectivePolicy.CanConfirm((ObjectiveFlags)target[8], target[2], target[3], ped.Model.Hash,
                    RaceGeometry.ReadPoint(target, 4), Position(ped), _receivedAt, now) ||
                !InCover(Position(me)) || !HasLos(me, ped) ||
                !Function.Call<bool>(Hash.IS_PLAYER_FREE_AIMING_AT_ENTITY, Game.Player.Handle, ped.Handle))
            {
                _aimSince = -1;
                return;
            }
            if (_aimSince < 0 || _lookedAt != target[0]) { _lookedAt = target[0]; _aimSince = now; }
            if (now - _aimSince < MissionParticipationObjectivePolicy.AimMs) return;
            Vec3F p = Position(me);
            if (_send(PlayTogetherOp.Contact, new[]
            {
                new[] { target[0], RaceGeometry.Dm(p.X), RaceGeometry.Dm(p.Y), RaceGeometry.Dm(p.Z) }
            }))
            {
                _contacted = target[0];
                _ackUntil = now + 3500;
            }
        }

        private bool InCover(Vec3F p)
        {
            if (_site != null) return MissionParticipationObjectivePolicy.InCover(_site, p);
            for (int i = 1; i < _frame.RowCount; i++)
            {
                var cover = _frame[i];
                if (cover[0] == 2 && cover[1] == (int)ObjectiveKind.Location)
                    return MissionParticipationObjectivePolicy.Within(p, RaceGeometry.ReadPoint(cover, 4), cover[7] / 10f);
            }
            return false;
        }

        public void Draw(long now, bool host)
        {
            if (now < _ackUntil)
            {
                PlayTogetherHud.Text(host ? "Partner confirmed target" : "Contact sent to Host", 0.2f);
                return;
            }
            if (host || _frame == null || !MissionParticipationObjectivePolicy.Fresh(_receivedAt, now) || _frame.RowCount <= 1) return;
            bool cover = false;
            Ped me = Game.Player.Character;
            if (!Exists(me)) return;
            for (int i = 1; i < _frame.RowCount; i++)
            {
                var row = _frame[i];
                Vec3F p = RaceGeometry.ReadPoint(row, 4);
                if (row[0] == 2) cover = true;
                if (Vec3F.DistanceSquared(Position(me), p) <= 160 * 160)
                    PlayTogetherHud.Marker(Native(p), 1, 1.4f, 0, objective: true);
            }
            if (cover) PlayTogetherHud.Text("Cover and confirm target", 0.2f);
        }

        public void Clear()
        {
            _confirmed.Clear();
            _frame = null;
            _site = null;
            _nextHostUpdate = _receivedAt = _ackUntil = 0;
            _aimSince = -1;
            _targetSerial = _targetHandle = _contacted = _lookedAt = 0;
            _hadTargets = false;
        }
    }
}
