using System;
using System.Collections.Generic;
using GTA;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    internal sealed class PlayTogetherController
    {
        private readonly PlayTogetherClientRelay _relay = new PlayTogetherClientRelay();
        private readonly MissionParticipationSettings _settings = new MissionParticipationSettings();
        private readonly Action _resetClassic;
        private readonly Action _clearLegacyRole;
        private readonly PlayTogetherRaceRuntime _race;
        private readonly PlayTogetherObjectives _objectives;
        private readonly PlayTogetherMissionObserver _observer;
        private readonly PlayTogetherMissionRuntime _mission;
        private readonly Dictionary<(int, PlayTogetherOp), int> _missionReceived = new Dictionary<(int, PlayTogetherOp), int>();
        private readonly Dictionary<PlayTogetherOp, int> _missionSent = new Dictionary<PlayTogetherOp, int>();
        internal WingmanVehicleRuntime Wingman { get; } = new WingmanVehicleRuntime();
        internal RaceVehicleSync VehicleSync { get; }
        private readonly Dictionary<(int, PlayTogetherOp), int> _received = new Dictionary<(int, PlayTogetherOp), int>();
        private readonly Dictionary<PlayTogetherOp, int> _sent = new Dictionary<PlayTogetherOp, int>();
        private readonly Dictionary<PlayTogetherOp, PlayTogetherMessage> _early = new Dictionary<PlayTogetherOp, PlayTogetherMessage>();
        private PlayTogetherScope _session;
        private PlayTogetherMessage _pendingSession;
        private PlayTogetherMessage _attempt;
        private int _attemptNumber;
        private int _hostId;
        private int _epochHighWater;
        private int _opening;
#if GRANDCOOP_DEVTOOLS
        private readonly PlayTogetherCaptureDevTools _capture = new PlayTogetherCaptureDevTools();
#endif
        private bool _host;
        private bool _supported;
        private bool _legacy;
        private long _roleAt;
        private long _lastModeSend;
        private long _lastRecover;
        private long _lease;
        private bool _closedLocally;
        private bool _hadConnection;
        private bool _stopped;
        private MissionParticipationMode _mode = MissionParticipationMode.Classic;

        public PlayTogetherController(Action resetClassic, Action clearLegacyRole, Func<int, Ped> resolvePeer,
            RaceVehicleSync sync, Func<int, bool> remotePed)
        {
            VehicleSync = sync;
            _mission = new PlayTogetherMissionRuntime(resolvePeer, remotePed, SendMission);
            _resetClassic = resetClassic;
            _clearLegacyRole = clearLegacyRole;
            _observer = new PlayTogetherMissionObserver(resolvePeer);
            _race = new PlayTogetherRaceRuntime(sync, resolvePeer, Send);
            _objectives = new PlayTogetherObjectives(resolvePeer, Send);
#if GRANDCOOP_DEVTOOLS
            _race.CaptureResources(_capture.Resource);
#endif
        }

        public bool ClassicEnabled => PlayTogetherSessionPolicy.ShouldRunClassic(_session.Epoch != 0,
            _legacy, _host, _mode, _settings.Preferred);
        // Partners trigger wingman rides manually via F8 (or on respawn/regroup) instead of unasked auto-spawns.
        public bool AutoWingmanEnabled => false;
        public (Vehicle Host, Vehicle Rival) AuthoredRaceRides => _race.AuthoredRides;
        public bool SuppressRegroup => !_host && _race.Independent;
        public bool OwnsRaceHud => _race.OwnsRaceHud;
        public string ModeLabel
        {
            get
            {
                if ((_legacy || (_session.Epoch != 0 && !_supported)) &&
                    (!_host || _settings.Preferred == MissionParticipationMode.PlayTogether))
                    return PlayTogetherSessionPolicy.ModeLabel(_mode) + " (Play Together unavailable)";
                return PlayTogetherSessionPolicy.ModeLabel(_mode);
            }
        }

        public void OnReceived(CustomEventReceivedArgs e) => _relay.OnReceived(e);

        public void RoleChanged(bool isHost, int host, long now)
        {
            if (!PlayTogetherSessionPolicy.RoleIdentityChanged(_host, _hostId, isHost, host)) return;
            _resetClassic();
            ResetMission();
            ClearAttempt(false);
            _session = default;
            _attemptNumber = _opening = 0;
            _host = isHost;
            _hostId = host;
            _roleAt = now;
            _supported = _legacy = false;
            _mode = MissionParticipationMode.Classic;
            _lastAttemptSend = _lastModeSend = _lastRecover = long.MinValue / 2;
            if (_pendingSession != null && _pendingSession.Sender == host)
                ApplySession(_pendingSession, now);
        }

        public void CycleMode()
        {
            if (!_host) return;
            _settings.Cycle();
            _lastModeSend = long.MinValue / 2;
        }

        public void Tick(bool connected, long now, bool blocked, bool hud)
        {
            if (_stopped) return;
            if (!connected)
            {
                if (_hadConnection) Disconnect();
                return;
            }

            _hadConnection = true;
            _relay.Drain(msg => Accept(msg, now));
            _race.TickRetiring();
            if (_hostId == 0) return;
            if (_session.Epoch == 0 && !_legacy && now - _roleAt >= PlayTogetherSessionPolicy.LegacyFallbackMs)
                _legacy = true;
            if (_host) ApplyPreference(now);
#if GRANDCOOP_DEVTOOLS
            if (_host && _mode != MissionParticipationMode.PlayTogether)
                CaptureObservation(now, blocked);
#endif
            if (_mode != MissionParticipationMode.PlayTogether) return;
            if (_attempt != null && !_closedLocally && now >= _lease)
            {
                if (_host) EndAttempt(AttemptCause.Stale, now);
                ClearAttempt(false, retainAttempt: true, retainResult: false);
            }
            if (_host)
            {
                _mission.TickHost(Game.Player.Character, now, blocked, _race.ActiveRace);
                TickHost(now, blocked);
            }
            else
            {
                _race.TickPartner(now, blocked);
                _race.RecoverRoute(now, Recover);
                _objectives.TickPartner(now, blocked);
            }
            if (hud && !blocked && !_mission.Draw(now, _hostId)) Draw(now);
        }

        private void ApplyPreference(long now)
        {
            if (_legacy)
            {
                ChangeMode(PlayTogetherSessionPolicy.LegacyMode(_host, _settings.Preferred));
                return;
            }
            if (!_supported || _settings.Preferred == _mode || now - _lastModeSend < 400) return;
            _lastModeSend = now;
            Send(PlayTogetherOp.SetMode, new[] { new[] { (int)_settings.Preferred } });
        }

        private void ApplySession(PlayTogetherMessage msg, long now)
        {
            if (msg.Scope.Epoch < _epochHighWater ||
                (_session.Epoch == 0 && msg.Scope.Epoch == _epochHighWater) ||
                !PlayTogetherSessionPolicy.IsNewSession(_session, msg.Scope)) return;
            ResetMission();
            ClearAttempt(false);
            _attemptNumber = _opening = 0;
            _session = msg.Scope;
            _epochHighWater = msg.Scope.Epoch;
            _supported = msg[0][0] == 1;
            _legacy = false;
            _lastAttemptSend = _lastModeSend = long.MinValue / 2;
            var next = (MissionParticipationMode)msg[0][1];
            ChangeMode(next);
            _pendingSession = null;
            if (_host) ApplyPreference(now);
            if (_mode == MissionParticipationMode.PlayTogether) Recover(now, 0, 0);
        }

        private void ChangeMode(MissionParticipationMode mode)
        {
            if (_mode == mode) return;
            if (_host && _mode == MissionParticipationMode.Classic) _clearLegacyRole();
            _resetClassic();
            _mode = mode;
        }

        private void Accept(PlayTogetherMessage msg, long now)
        {
            if (msg.Op == PlayTogetherOp.Session)
            {
                if (_hostId != 0 && msg.Sender == _hostId) ApplySession(msg, now);
                else if (_pendingSession == null || PlayTogetherSessionPolicy.IsNewSession(_pendingSession.Scope, msg.Scope))
                    _pendingSession = msg;
                return;
            }
            if (_mode != MissionParticipationMode.PlayTogether || !msg.Scope.MatchesSession(_session)) return;
#if GRANDCOOP_DEVTOOLS
            _capture.Frame(msg, now);
#endif
            if (msg.Sender == 0 || msg.Op == PlayTogetherOp.SetMode || msg.Op == PlayTogetherOp.Recover) return;
            bool fromPartner = PlayTogetherSessionPolicy.PartnerOperation(msg.Op);
            if (fromPartner ? !_host || msg.Sender == _hostId : msg.Sender != _hostId) return;

            if (msg.Op == PlayTogetherOp.Recap || msg.Op == PlayTogetherOp.PartnerDowned)
            {
                var key = (msg.Sender, msg.Op);
                if (_missionReceived.TryGetValue(key, out int previous) && msg.Sequence <= previous) return;
                _missionReceived[key] = msg.Sequence;
                _mission.Receive(msg, now);
                return;
            }

            if (msg.Op == PlayTogetherOp.Attempt)
            {
                AcceptAttempt(msg, now);
                return;
            }
            if (msg.Scope.Attempt != _attemptNumber || _attempt == null)
            {
                if (msg.Scope.Attempt == _attemptNumber + 1 && _early.Count < 8 && msg.Op != PlayTogetherOp.Gates)
                    _early[msg.Op] = msg;
                Recover(now, 0, 0);
                return;
            }
            if (msg.Op == PlayTogetherOp.Result && (!_closedLocally ||
                _attempt.Attempt.Phase == RacePhase.Closed && _attempt.Attempt.Cause == AttemptCause.Finish) && IsNew(msg))
            {
                _race.Receive(msg, now, _host);
                if (_host) _mission.RaceFinished(Game.Player.Character, msg, now);
                return;
            }
            if (_closedLocally || !IsNew(msg)) return;
            if (msg.Op == PlayTogetherOp.Objectives || msg.Op == PlayTogetherOp.Contact)
                _objectives.Receive(msg, now, _host, _observer.CurrentProfile);
            else _race.Receive(msg, now, _host);
        }

        private void AcceptAttempt(PlayTogetherMessage msg, long now)
        {
            if (msg.Scope.Attempt < _attemptNumber) return;
            if (msg.Scope.Attempt > _attemptNumber || _attempt == null)
            {
                var waiting = new List<PlayTogetherMessage>(_early.Values);
                ClearAttempt(false, resetObserver: !_host);
                _attemptNumber = msg.Scope.Attempt;
                _attempt = msg;
                _race.Begin(msg, now, _host);
                _objectives.Begin(msg);
                if (_host && _opening != _attemptNumber && PlayTogetherSessionPolicy.Active(msg.Attempt.Phase))
                {
                    IsNew(msg);
                    EndAttempt(AttemptCause.Stale, now);
                    return;
                }
                _opening = 0;
                foreach (var buffered in waiting)
                    if (buffered.Scope.Equals(msg.Scope)) Accept(buffered, now);
            }
            else if ((_closedLocally && PlayTogetherSessionPolicy.Active(msg.Attempt.Phase)) || !PlayTogetherSessionPolicy.SameActivity(_attempt, msg) ||
                !PlayTogetherSessionPolicy.CanTransition(_attempt.Attempt.Phase, msg.Attempt.Phase)) return;
            if (!IsNew(msg)) return;
            _attempt = msg;
            _lease = now + PlayTogetherSessionPolicy.ClientLeaseMs;
            if (!_closedLocally) _race.UpdateAttempt(msg, _host);
            if (!PlayTogetherSessionPolicy.Active(msg.Attempt.Phase)) ClearAttempt(false, retainAttempt: true);
        }

        private bool IsNew(PlayTogetherMessage msg)
        {
            if (msg.Op == PlayTogetherOp.Gates) return true;
            var key = (msg.Sender, msg.Op);
            if (_received.TryGetValue(key, out int previous) && msg.Sequence <= previous) return false;
            _received[key] = msg.Sequence;
            if (msg.Sender == _hostId && (!_sent.TryGetValue(msg.Op, out int sent) || msg.Sequence > sent))
                _sent[msg.Op] = msg.Sequence;
            return true;
        }

        private bool Send(PlayTogetherOp op, int[][] rows) => SendScoped(op, rows,
            op == PlayTogetherOp.SetMode ? 0 : _attemptNumber);

        public void ReportDowned()
        {
            if (!_host && _mode == MissionParticipationMode.PlayTogether) _mission.ReportDowned();
        }

        private bool SendMission(PlayTogetherOp op, int[][] rows, int attempt)
        {
            int sequence = _missionSent.TryGetValue(op, out int previous) ? previous + 1 : 1;
            if (!PlayTogetherClientRelay.Send(op, new PlayTogetherScope(_session.Epoch, _session.Revision, attempt), sequence, rows)) return false;
            _missionSent[op] = sequence;
            return true;
        }

        private bool SendScoped(PlayTogetherOp op, int[][] rows, int attempt)
        {
            int sequence = _sent.TryGetValue(op, out int previous) ? previous + 1 : 1;
            if (!PlayTogetherClientRelay.Send(op, new PlayTogetherScope(_session.Epoch, _session.Revision, attempt), sequence, rows)) return false;
            _sent[op] = sequence;
            return true;
        }

        private void Recover(long now, int first, int count)
        {
            if (now - _lastRecover < 1000) return;
            _lastRecover = now;
            SendScoped(PlayTogetherOp.Recover, new[] { new[] { first, count } }, first == 0 ? 0 : _attemptNumber);
        }

        private long _lastAttemptSend = long.MinValue / 2;
        private int _localPedHandle;
        private GTA.Math.Vector3? _suspendedAt;

        private void TickHost(long now, bool blocked)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead || (_localPedHandle != 0 && _localPedHandle != me.Handle))
            {
                EndAttempt(AttemptCause.Retry, now);
                _observer.Reset();
                _localPedHandle = me?.Handle ?? 0;
                return;
            }
            _localPedHandle = me.Handle;
            if (blocked && !_suspendedAt.HasValue) _suspendedAt = me.Position;
            if (!blocked && _suspendedAt.HasValue)
            {
                bool moved = me.Position.DistanceTo(_suspendedAt.Value) > 50f;
                _suspendedAt = null;
                if (moved && !_race.HasConfirmedFinish) EndAttempt(AttemptCause.Retry, now);
            }
            _observer.Tick(me, now, blocked);
#if GRANDCOOP_DEVTOOLS
            _capture.Tick(me, _observer, _attempt, now, blocked);
#endif
            if (_closedLocally || _attempt == null)
            {
                if (blocked || now - _lastAttemptSend < 1000 || !_observer.CanOpen) return;
                _lastAttemptSend = now;
                if (_attemptNumber >= PlayTogetherMessage.MaxCounter) return;
                _opening = _attemptNumber + 1;
                SendScoped(PlayTogetherOp.Attempt, new[] { _observer.InitialAttempt() }, _opening);
                return;
            }

            var active = _attempt.Attempt;
            if (!_observer.StillMatches(active.Profile, active.Leg) && !_race.HasConfirmedFinish)
            {
                EndAttempt(AttemptCause.Retry, now);
                return;
            }
            RacePhase wanted = active.Kind == ParticipationKind.Objective ? RacePhase.Running :
                _race.TickHost(me, _observer, now, blocked);
            if (wanted == RacePhase.Aborted)
            {
                EndAttempt(AttemptCause.Failure, now);
                return;
            }
            if ((wanted != active.Phase && now - _lastAttemptSend >= 100) || now - _lastAttemptSend >= 1000)
                SendPhase(wanted, now, wanted == RacePhase.Closed ? AttemptCause.Finish : AttemptCause.None);
            if (!blocked && _observer.CurrentProfile != null) _objectives.TickHost(_observer, now);
        }

        private void EndAttempt(AttemptCause cause, long now)
        {
            if (_attempt == null || _closedLocally) return;
            SendPhase(RacePhase.Aborted, now, cause);
            ClearAttempt(false, retainAttempt: true, retainResult: false);
        }

        private void SendPhase(RacePhase phase, long now, AttemptCause cause)
        {
            var a = _attempt.Attempt;
            _lastAttemptSend = now;
            Send(PlayTogetherOp.Attempt, new[] { new[] { (int)phase, a.Profile, a.Leg, (int)a.Kind, a.Route,
                Math.Max(a.Elapsed, _race.Elapsed(now)), a.GateCount, (int)cause } });
        }

        private void Draw(long now)
        {
            if (_closedLocally || _attempt == null)
            {
                _race.DrawResult(now, _host);
                return;
            }
            _race.Draw(now, _host);
            _objectives.Draw(now, _host);
        }

        public bool TryRaceRide(bool blocked) => !_host && _race.TryRaceRide(blocked);
        public bool ProtectVehicle(Vehicle vehicle, int id = 0) =>
            _race.ProtectVehicle(vehicle, id) || Wingman.Protects(vehicle?.Handle ?? 0, id) ||
            _mission.ProtectVehicle(vehicle?.Handle ?? 0);
        public bool ProtectHandle(int handle) => Wingman.Protects(handle, 0) || _race.ProtectHandle(handle) || _mission.ProtectVehicle(handle);
        public void ApplyVehicleShield() => _race.ApplyVehicleShield(_host, _hostId);

        private void ClearAttempt(bool relinquish, bool retainAttempt = false, bool resetObserver = true, bool retainResult = true)
        {
            _closedLocally = retainAttempt;
            _race.Clear(relinquish, retainAttempt && retainResult);
            _objectives.Clear();
            if (resetObserver) { _observer.Reset(); _suspendedAt = null; }
            _early.Clear();
            if (retainAttempt) return;
            _attempt = null;
            _received.Clear();
            if (resetObserver) _sent.Clear();
            else
            {
                _sent.TryGetValue(PlayTogetherOp.Recover, out int recover);
                _sent.TryGetValue(PlayTogetherOp.SetMode, out int mode);
                _sent.Clear();
                _sent[PlayTogetherOp.Recover] = recover;
                _sent[PlayTogetherOp.SetMode] = mode;
            }
        }

#if GRANDCOOP_DEVTOOLS
        private void CaptureObservation(long now, bool blocked)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            if (_capture.IsEnabled(now)) _observer.Tick(me, now, blocked);
            _capture.Tick(me, _observer, _attempt, now, blocked);
        }
#endif

        public void Stop(long now)
        {
            if (_stopped) return;
            if (_host && API.IsOnServer) EndAttempt(AttemptCause.ModeOrRole, now);
            _stopped = true;
#if GRANDCOOP_DEVTOOLS
            _capture.Flush();
#endif
            Disconnect();
        }

        private void ResetMission()
        {
            Wingman.Reset();
            _mission.Reset();
            _missionReceived.Clear();
            _missionSent.Clear();
        }

        private void Disconnect()
        {
            _relay.Reset(_stopped);
            ResetMission();
            ClearAttempt(true);
            _resetClassic();
            _session = default;
            _pendingSession = null;
            _attemptNumber = _hostId = _localPedHandle = _epochHighWater = _opening = 0;
            _lastAttemptSend = _lastModeSend = _lastRecover = long.MinValue / 2;
            _host = _legacy = _supported = _hadConnection = false;
            _mode = MissionParticipationMode.Classic;
        }
    }
}
