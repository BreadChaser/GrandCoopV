using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Mission Explosion Sync. Rockstar mission scripts blow things up on the Host only (house explosions, sticky-bomb
    // trailers, burning wrecks) and RAGECOOP does not replicate world explosions or fires. While a mission is active
    // the Host detects newly exploded vehicles, fires and explosions near its objective and sends compact events;
    // Partners replay them locally with zero damage (full fireball, smoke, audio and camera shake, nobody gets hurt).
    internal sealed class MissionExplosionSyncController
    {
        private struct ActiveFire
        {
            public int Handle;
            public Vector3 Pos;
            public DateTime StartedAt;
        }

        private const int ExplosionTypeCar = 7;
        private const int ExplosionTypePlane = 8;
        private const int ExplosionTypeStickyBomb = 2;
        private const float VehicleDeadEngineHealth = -3000f;
        private const int MaxTrackedVehicles = 256;

        private readonly Func<bool> _isRunning;
        private readonly Func<bool> _isHost;
        private readonly Action<string> _telemetry;

        // Host state
        private readonly ExplosionDedupe _sendDedupe = new ExplosionDedupe();
        private readonly HashSet<int> _aliveSeen = new HashSet<int>();
        private readonly HashSet<int> _deadReported = new HashSet<int>();
        private DateTime _lastScan = DateTime.MinValue;
        private bool _hasObjective;
        private Vector3 _objective = Vector3.Zero;

        // Partner state
        private readonly ExplosionDedupe _receiveDedupe = new ExplosionDedupe();
        private readonly List<ActiveFire> _fires = new List<ActiveFire>();

        public MissionExplosionSyncController(Func<bool> isRunning, Func<bool> isHost, Action<string> telemetry)
        {
            _isRunning = isRunning;
            _isHost = isHost;
            _telemetry = telemetry;
        }

        public int ActiveFireCount => _fires.Count;

        // Fed by the Host state scan so the explosion scan knows where the current mission objective is.
        public void SetHostObjective(bool hasObjective, Vector3 pos)
        {
            _hasObjective = hasObjective;
            _objective = pos;
        }

        public void Tick(DateTime now)
        {
            if (!_isRunning() || !API.IsOnServer) return;
            if (_isHost())
            {
                if (_fires.Count > 0) ClearFires();
                TickHostScan(now);
            }
            else
            {
                ResetHostState();
                ExpireFires(now);
            }
        }

        // Removes Partner fires and forgets all detection state (disconnect, stop, role change).
        public void Clear()
        {
            ClearFires();
            ResetHostState();
            _receiveDedupe.Clear();
        }

        private void ResetHostState()
        {
            if (_aliveSeen.Count == 0 && _deadReported.Count == 0 && _lastScan == DateTime.MinValue) return;
            _aliveSeen.Clear();
            _deadReported.Clear();
            _sendDedupe.Clear();
            _lastScan = DateTime.MinValue;
        }

        // ============================================================
        // HOST: detect and send
        // ============================================================
        private void TickHostScan(DateTime now)
        {
            if ((now - _lastScan).TotalMilliseconds < MissionExplosionSyncCore.ScanIntervalMs) return;
            _lastScan = now;

            // Cutscene swaps move the ped and stream world props; scanning then would fire spurious events.
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING)) return;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            Vector3 hostPos = me.Position;
            long nowMs = (long)(now - DateTime.MinValue).TotalMilliseconds;
            bool missionActive = Game.IsMissionActive;

            ScanExplodedVehicles(hostPos, missionActive, nowMs);
            ScanFires(hostPos, missionActive, nowMs, out Vector3 primaryFirePos, out bool hasPrimaryFire);
            if (missionActive) ScanObjectiveExplosion(primaryFirePos, hasPrimaryFire, nowMs);
        }

        private void ScanExplodedVehicles(Vector3 hostPos, bool missionActive, long nowMs)
        {
            Vehicle[] vehs = World.GetNearbyVehicles(hostPos, MissionExplosionSyncCore.GetVehicleScanRadius(missionActive));
            if (_aliveSeen.Count > MaxTrackedVehicles) _aliveSeen.Clear();
            if (_deadReported.Count > MaxTrackedVehicles) _deadReported.Clear();
            for (int i = 0; i < vehs.Length; i++)
            {
                Vehicle v = vehs[i];
                if (v == null || !v.Exists()) continue;
                int handle = v.Handle;
                bool dead = v.IsDead || v.EngineHealth < VehicleDeadEngineHealth;
                if (!dead)
                {
                    _aliveSeen.Add(handle);
                    _deadReported.Remove(handle);
                    continue;
                }
                // Only a live -> dead transition counts; wrecks that were already burnt out are ignored.
                if (!_aliveSeen.Contains(handle) || !_deadReported.Add(handle)) continue;
                int type = (v.IsPlane || v.IsHelicopter) ? ExplosionTypePlane : ExplosionTypeCar;
                TrySend(v.Position, type, false, nowMs);
            }
        }

        // Probes several points around the Host so distinct flames of a multi-spot fire (gas trail, Molotov
        // cluster) are each sent; sends are bounded by the dedupe window and the server rate limit.
        private void ScanFires(Vector3 hostPos, bool missionActive, long nowMs, out Vector3 primaryFirePos, out bool hasPrimaryFire)
        {
            primaryFirePos = Vector3.Zero;
            hasPrimaryFire = false;
            Vec3F[] probes = MissionExplosionSyncCore.GetFireProbePoints(ToVec(hostPos));
            for (int i = 0; i < probes.Length; i++)
            {
                var outPos = new OutputArgument();
                if (!Function.Call<bool>(Hash.GET_CLOSEST_FIRE_POS, outPos, probes[i].X, probes[i].Y, probes[i].Z)) continue;
                Vector3 firePos = outPos.GetResult<Vector3>();
                if (!MissionExplosionSyncCore.IsFireRelevant(ToVec(firePos), ToVec(hostPos), missionActive, _hasObjective, ToVec(_objective))) continue;
                if (!hasPrimaryFire)
                {
                    primaryFirePos = firePos;
                    hasPrimaryFire = true;
                }
                TrySend(firePos, 0, true, nowMs);
            }
        }

        // A scripted blast near the objective (e.g. a house blow-up) with no vehicle involved: replay it at the fire if
        // one burns there, otherwise at the objective itself.
        private void ScanObjectiveExplosion(Vector3 firePos, bool hasFire, long nowMs)
        {
            if (!_hasObjective) return;
            if (!Function.Call<bool>(Hash.IS_EXPLOSION_IN_SPHERE, -1,
                    _objective.X, _objective.Y, _objective.Z, MissionExplosionSyncCore.ObjectiveRadius))
                return;
            bool fireAtObjective = hasFire && firePos.DistanceTo(_objective) <= MissionExplosionSyncCore.ObjectiveRadius;
            TrySend(fireAtObjective ? firePos : _objective, ExplosionTypeStickyBomb, false, nowMs);
        }

        private void TrySend(Vector3 pos, int type, bool isFire, long nowMs)
        {
            if (!_sendDedupe.TryAccept(ToVec(pos), isFire, nowMs)) return;
            API.SendCustomEvent(CoopEvents.ExplosionSync, new ExplosionSyncMessage(pos.X, pos.Y, pos.Z, type, isFire).Encode());
            _telemetry("EXPL_SEND t=" + type + " fire=" + (isFire ? 1 : 0));
        }

        // ============================================================
        // PARTNER: replay
        // ============================================================
        public void OnExplosionReceived(CustomEventReceivedArgs e)
        {
            if (!_isRunning() || !ExplosionSyncMessage.TryDecode(e?.Args, out ExplosionSyncMessage msg)) return;
            API.QueueAction(() =>
            {
                if (_isHost() || !_isRunning()) return;
                long nowMs = (long)(DateTime.UtcNow - DateTime.MinValue).TotalMilliseconds;
                if (!_receiveDedupe.TryAccept(new Vec3F(msg.X, msg.Y, msg.Z), msg.IsFire, nowMs)) return;
                if (msg.IsFire) StartFire(msg);
                else ReplayExplosion(msg);
            });
        }

        private void ReplayExplosion(ExplosionSyncMessage msg)
        {
            // damageScale 0 + noDamage: full fireball, smoke, boom and camera shake without hurting the Partner or synced vehicles.
            Function.Call(Hash.ADD_EXPLOSION, msg.X, msg.Y, msg.Z, msg.ExplosionType, 0.0f, true, false, 0.8f, true);
            _telemetry("EXPL_RECV t=" + msg.ExplosionType);
        }

        private void StartFire(ExplosionSyncMessage msg)
        {
            var pos = new Vector3(msg.X, msg.Y, msg.Z);
            var active = new List<Vec3F>(_fires.Count);
            for (int i = 0; i < _fires.Count; i++) active.Add(ToVec(_fires[i].Pos));
            if (!MissionExplosionSyncCore.CanStartFire(active, ToVec(pos))) return;
            int handle = Function.Call<int>(Hash.START_SCRIPT_FIRE, pos.X, pos.Y, pos.Z, 10, false);
            if (handle == 0) return;
            _fires.Add(new ActiveFire { Handle = handle, Pos = pos, StartedAt = DateTime.UtcNow });
            _telemetry("FIRE_RECV");
        }

        private void ExpireFires(DateTime now)
        {
            for (int i = _fires.Count - 1; i >= 0; i--)
            {
                if ((now - _fires[i].StartedAt).TotalMilliseconds < MissionExplosionSyncCore.FireTtlMs) continue;
                Function.Call(Hash.REMOVE_SCRIPT_FIRE, _fires[i].Handle);
                _fires.RemoveAt(i);
            }
        }

        private void ClearFires()
        {
            for (int i = 0; i < _fires.Count; i++) Function.Call(Hash.REMOVE_SCRIPT_FIRE, _fires[i].Handle);
            _fires.Clear();
        }

        private static Vec3F ToVec(Vector3 v) => new Vec3F(v.X, v.Y, v.Z);
    }
}
