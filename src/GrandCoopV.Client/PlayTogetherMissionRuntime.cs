using System;
using System.Collections.Generic;
using System.Linq;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal sealed class PlayTogetherMissionRuntime
    {
        private static readonly string[] FailEffects = { "DeathFailOut", "DeathFailNeutralIn", "DeathFailMPIn",
            "DeathFailMichaelIn", "DeathFailFranklinIn", "DeathFailTrevorIn" };
        private static readonly string[] PassEffects = { "SuccessNeutral", "SuccessMichael", "SuccessFranklin",
            "SuccessTrevor", "HeistCelebPass", "HeistCelebPassBW" };

        private readonly PlayTogetherMissionStats _stats = new PlayTogetherMissionStats();
        private readonly PlayTogetherCombatStats _combat;
        private readonly PlayTogetherEnemyCloner _cloner;
        private readonly Func<int, Ped> _resolvePeer;
        private readonly Func<PlayTogetherOp, int[][], int, bool> _send;

        private bool _tracking;
        private bool _completed;
        private bool _passWasShowing;
        private long _nextSample;
        private long _inactiveAt;
        private long _resumeAt;
        private Vector3? _suspendedAt;
        private int _lastRaceRecap;
        private PlayTogetherMessage _card;
        private long _cardReceived;
        private long _cardUntil;

        public PlayTogetherMissionRuntime(Func<int, Ped> resolvePeer, Func<int, bool> remotePed,
            Func<PlayTogetherOp, int[][], int, bool> send)
        {
            _resolvePeer = resolvePeer;
            _send = send;
            _combat = new PlayTogetherCombatStats(_stats);
            _cloner = new PlayTogetherEnemyCloner(remotePed);
        }

        public static bool Failed() => FailEffects.Any(effect => Function.Call<bool>(Hash.ANIMPOSTFX_IS_RUNNING, effect));
        public bool ProtectVehicle(int handle) => _cloner.ProtectVehicle(handle);

        public void TickHost(Ped me, long now, bool blocked, bool waitingForRace)
        {
            bool active = Game.IsMissionActive;
            bool transition = PlayTogetherHud.TransitionBlocked();
            bool failed = !Exists(me) || me.IsDead || Failed();
            if (failed)
            {
                if (_tracking)
                {
                    Collect(me, now);
                    _stats.RecordDeath(API.LocalPlayerID);
                    ResetTracking();
                }
                _completed = false;
                _resumeAt = now + 1500;
                return;
            }

            if (transition && !_suspendedAt.HasValue) _suspendedAt = me.Position;
            if (!transition && _suspendedAt.HasValue)
            {
                bool checkpointJump = _suspendedAt.Value.DistanceTo(me.Position) > 65f;
                _suspendedAt = null;
                if (active && checkpointJump && !waitingForRace && !PassEffects.Any(IsEffectRunning))
                {
                    ResetTracking();
                    _completed = false;
                }
            }

            bool pass = AcceptPassSignal();
            if (!_tracking && !_completed && active && (!blocked || transition) && now >= _resumeAt) StartTracking();
            if (_tracking && now >= _nextSample)
            {
                _nextSample = now + 175;
                Observe(me, now, active && !transition, active && !blocked && !waitingForRace);
            }
            if (transition || !active) _cloner.Clear();
            if (active) _inactiveAt = 0;
            else if (_inactiveAt == 0) _inactiveAt = now;

            if (_tracking && !waitingForRace && (pass || !active && !blocked && now - _inactiveAt >= 1500))
                Complete(me, now, null);
            if (!active && !transition && now - _inactiveAt >= 1500) _completed = false;
        }

        public void RaceFinished(Ped me, PlayTogetherMessage result, long now)
        {
            if (result[0][0] != 0 || result.Scope.Attempt <= _lastRaceRecap) return;
            _lastRaceRecap = result.Scope.Attempt;
            if (!_tracking) StartTracking();
            Complete(me, now, result);
        }

        private void StartTracking()
        {
            _stats.Begin(API.LocalPlayerID);
            foreach (int peer in API.Players.Keys.ToArray()) _stats.Join(peer);
            _tracking = true;
            _nextSample = 0;
        }

        private bool AcceptPassSignal()
        {
            bool shown = PassEffects.Any(IsEffectRunning);
            bool newPass = shown && !_passWasShowing;
            _passWasShowing = shown;
            return newPass;
        }

        private static bool IsEffectRunning(string effect) => Function.Call<bool>(Hash.ANIMPOSTFX_IS_RUNNING, effect);

        private void Observe(Ped me, long now, bool scan, bool allowClones)
        {
            var team = Collect(me, now);
            if (!scan) return;
            Ped[] pool = World.GetAllPeds();
            var handles = new HashSet<int>(team.Values.Where(Exists).Select(ped => ped.Handle));
            Ped[] real = _cloner.RealHostiles(me, pool, handles);
            foreach (Ped ped in real)
            {
                _combat.Observe(ped, PlayTogetherKillKind.RealEnemy);
                if (ped.IsInVehicle()) _combat.Observe(ped.CurrentVehicle, PlayTogetherKillKind.Vehicle);
            }
            if (allowClones)
                _cloner.Tick(now, real, team.Values.Where(ped => Exists(ped) && !ped.IsDead).ToArray(),
                    team.Count, pool.Length, _combat.Observe);
        }

        private Dictionary<int, Ped> Collect(Ped me, long now)
        {
            var team = new Dictionary<int, Ped> { [API.LocalPlayerID] = me };
            foreach (int peer in API.Players.Keys.ToArray())
            {
                if (peer == API.LocalPlayerID) continue;
                _stats.Join(peer);
                team[peer] = _resolvePeer(peer);
            }
            _combat.Collect(team, now);
            return team;
        }

        private void Complete(Ped me, long now, PlayTogetherMessage result)
        {
            var team = Collect(me, now);
            if (result != null) _stats.ApplyOfficialResult(result);
            if (team.Count > 1)
                _send(PlayTogetherOp.Recap, _stats.RecapRows(), result?.Scope.Attempt ?? 0);
            ResetTracking();
            _completed = true;
        }

        public void ReportDowned() => _send(PlayTogetherOp.PartnerDowned, new[] { new[] { 0 } }, 0);

        public void Receive(PlayTogetherMessage message, long now)
        {
            if (message.Op == PlayTogetherOp.PartnerDowned)
            {
                if (_tracking)
                {
                    _stats.Join(message.Sender);
                    _stats.RecordDeath(message.Sender);
                }
                return;
            }
            _card = message;
            _cardReceived = now;
            _cardUntil = 0;
        }

        public bool Draw(long now, int host)
        {
            if (_card == null || now - _cardReceived >= 25000) return false;
            if (_cardUntil == 0) _cardUntil = now + 8000;
            if (now >= _cardUntil) return false;
            PlayTogetherRecapHud.Draw(_card, host);
            return true;
        }

        private void ResetTracking()
        {
            _cloner.Clear();
            _combat.Clear();
            _tracking = false;
        }

        public void Reset()
        {
            ResetTracking();
            _completed = _passWasShowing = false;
            _lastRaceRecap = 0;
            _inactiveAt = _resumeAt = _nextSample = 0;
            _suspendedAt = null;
            _card = null;
        }
    }
}
