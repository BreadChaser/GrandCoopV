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
    // Mission Prop Sync. RAGECOOP only syncs peds and vehicles, so Partners never see (or can shoot) mission-script
    // props such as Cletus's satellite dishes. The Host periodically snapshots its mission props (bounded, nearest 32),
    // Partners mirror them locally, and a Partner's shot at a mirror is replayed on the Host as a real bullet so the
    // Rockstar mission script registers the impact and destroys the real prop.
    internal sealed class MissionPropSyncController
    {
        private sealed class Mirror
        {
            public Prop Entity;
            public MissionPropEntry Last;
            public int LastHealth;
        }

        private struct PendingHit
        {
            public MissionPropHitMessage Msg;
            public DateTime At;
        }

        private const int MaxPendingHits = 8;
        private const int PendingHitTtlMs = 1500;
        private const int WeaponUnarmed = unchecked((int)0xA2719263u);

        private readonly Func<bool> _isRunning;
        private readonly Func<bool> _isHost;
        private readonly Func<int, Ped> _getRemotePed;
        private readonly Action<string> _telemetry;

        // Host state
        private DateTime _lastScan = DateTime.MinValue;
        private DateTime _lastSend = DateTime.MinValue;
        private List<MissionPropEntry> _lastSent = new List<MissionPropEntry>();
        private readonly List<PendingHit> _pendingHits = new List<PendingHit>();

        // Partner state
        private readonly Dictionary<int, Mirror> _mirrors = new Dictionary<int, Mirror>();
        private List<MissionPropEntry> _lastSnapshot = new List<MissionPropEntry>();
        private DateTime _lastSnapshotAt = DateTime.MinValue;
        private DateTime _lastApply = DateTime.MinValue;
        private DateTime _lastHitSent = DateTime.MinValue;

        public MissionPropSyncController(Func<bool> isRunning, Func<bool> isHost, Func<int, Ped> getRemotePed, Action<string> telemetry)
        {
            _isRunning = isRunning;
            _isHost = isHost;
            _getRemotePed = getRemotePed;
            _telemetry = telemetry;
        }

        public int MirrorCount => _mirrors.Count;
        public int HostPropCount => _lastSent.Count;

        public bool IsManagedHandle(int handle)
        {
            if (handle == 0 || _mirrors.Count == 0) return false;
            foreach (KeyValuePair<int, Mirror> kv in _mirrors)
            {
                Entity e = kv.Value.Entity;
                if (e != null && e.Exists() && e.Handle == handle) return true;
            }
            return false;
        }

        public void Tick(DateTime now)
        {
            if (!_isRunning() || !API.IsOnServer) return;
            if (_isHost())
            {
                if (_mirrors.Count > 0 || _lastSnapshot.Count > 0) Clear();
                TickHostScan(now);
                ProcessPendingHits(now);
            }
            else
            {
                if (_lastSent.Count > 0 || _pendingHits.Count > 0) ResetHostState();
                TickPartner(now);
            }
        }

        // Deletes every mirror and forgets all state (disconnect, stop, role change).
        public void Clear()
        {
            foreach (KeyValuePair<int, Mirror> kv in _mirrors) DeleteEntity(kv.Value.Entity);
            _mirrors.Clear();
            _lastSnapshot = new List<MissionPropEntry>();
            ResetHostState();
        }

        private void ResetHostState()
        {
            _lastSent = new List<MissionPropEntry>();
            _pendingHits.Clear();
            _lastScan = DateTime.MinValue;
            _lastSend = DateTime.MinValue;
        }

        // ============================================================
        // HOST: scan + snapshot
        // ============================================================
        private void TickHostScan(DateTime now)
        {
            if ((now - _lastScan).TotalMilliseconds < MissionPropSyncCore.ScanIntervalMs) return;
            _lastScan = now;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            bool inCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            List<MissionPropEntry> cur = (Game.IsMissionActive && !inCutscene) ? ScanMissionProps(me) : new List<MissionPropEntry>();
            long sinceSend = (long)(now - _lastSend).TotalMilliseconds;
            if (!MissionPropSyncCore.ShouldSend(_lastSent, cur, sinceSend)) return;

            API.SendCustomEvent(CoopEvents.MissionPropSync, MissionPropSnapshotCodec.Encode(cur));
            _lastSent = cur;
            _lastSend = now;
        }

        private static List<MissionPropEntry> ScanMissionProps(Ped me)
        {
            var items = new List<KeyValuePair<float, MissionPropEntry>>();
            Vector3 origin = me.Position;
            Prop[] props = World.GetNearbyProps(origin, MissionPropSyncCore.ScanRadius);
            for (int i = 0; i < props.Length; i++)
            {
                Prop prop = props[i];
                if (prop == null || !prop.Exists()) continue;
                int handle = prop.Handle;
                if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, handle)) continue;
                if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, handle)) continue;
                if (!prop.IsVisible) continue;
                if (RemotePedAnimStabilizer.IsWeaponOrAttachmentModel(prop.Model.Hash)) continue;

                Vector3 pos = prop.Position;
                Vector3 rot = prop.Rotation;
                bool stationary = prop.Velocity.LengthSquared() < 0.01f;
                int flags = MissionPropFlags.Visible | (stationary ? MissionPropFlags.Stationary : 0);
                items.Add(new KeyValuePair<float, MissionPropEntry>(
                    pos.DistanceTo(origin),
                    new MissionPropEntry(handle, prop.Model.Hash, pos.X, pos.Y, pos.Z, rot.X, rot.Y, rot.Z, prop.Health, flags)));
            }
            return MissionPropSyncCore.TakeNearest(items);
        }

        // ============================================================
        // PARTNER: mirrors
        // ============================================================
        public void OnSyncReceived(CustomEventReceivedArgs e)
        {
            if (!_isRunning() || !MissionPropSnapshotCodec.TryDecode(e?.Args, out List<MissionPropEntry> entries)) return;
            API.QueueAction(() =>
            {
                if (_isHost() || !_isRunning()) return;
                _lastSnapshot = entries;
                _lastSnapshotAt = DateTime.UtcNow;
                if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
                {
                    if (_mirrors.Count > 0) Clear();
                    return;
                }
                ApplySnapshot(entries);
            });
        }

        private void TickPartner(DateTime now)
        {
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
            {
                if (_mirrors.Count > 0) Clear();
                return;
            }
            if (_mirrors.Count > 0 && (now - _lastSnapshotAt).TotalMilliseconds > MissionPropSyncCore.StaleMirrorMs)
            {
                Clear();
                return;
            }

            // Retry mirrors that could not be created yet (model still streaming in).
            if (_lastSnapshot.Count > _mirrors.Count && (now - _lastApply).TotalMilliseconds >= 400) ApplySnapshot(_lastSnapshot);

            if (_mirrors.Count > 0) DetectMirrorHits(now);
        }

        private void ApplySnapshot(List<MissionPropEntry> entries)
        {
            _lastApply = DateTime.UtcNow;
            var seen = new HashSet<int>();
            for (int i = 0; i < entries.Count; i++)
            {
                MissionPropEntry e = entries[i];
                seen.Add(e.Id);
                Mirror m;
                if (_mirrors.TryGetValue(e.Id, out m) && m.Entity != null && m.Entity.Exists())
                {
                    UpdateMirror(m, e);
                }
                else if (TryCreateMirror(e, out m))
                {
                    _mirrors[e.Id] = m;
                }
            }

            List<int> gone = null;
            foreach (int id in _mirrors.Keys)
            {
                if (seen.Contains(id)) continue;
                if (gone == null) gone = new List<int>();
                gone.Add(id);
            }
            if (gone == null) return;
            for (int i = 0; i < gone.Count; i++)
            {
                DeleteEntity(_mirrors[gone[i]].Entity);
                _mirrors.Remove(gone[i]);
            }
        }

        private bool TryCreateMirror(MissionPropEntry e, out Mirror mirror)
        {
            mirror = null;
            var model = new Model(e.ModelHash);
            if (!model.IsValid) return false;
            if (!model.IsLoaded)
            {
                model.Request();
                return false;
            }

            var pos = new Vector3(e.X, e.Y, e.Z);
            var rot = new Vector3(e.Rx, e.Ry, e.Rz);
            Prop prop = World.CreateProp(model, pos, rot, !e.IsStationary, false);
            model.MarkAsNoLongerNeeded();
            if (prop == null) return false;

            prop.Rotation = rot;
            prop.IsPositionFrozen = e.IsStationary;
            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, prop.Handle, true, true);
            Function.Call(Hash.SET_ENTITY_CAN_BE_DAMAGED, prop.Handle, true);
            prop.IsInvincible = false;
            if (e.Health > 0) prop.Health = e.Health;
            mirror = new Mirror { Entity = prop, Last = e, LastHealth = prop.Health };
            return true;
        }

        private static void UpdateMirror(Mirror m, MissionPropEntry e)
        {
            Prop prop = m.Entity;
            bool moved = Math.Abs(m.Last.X - e.X) > 0.15f || Math.Abs(m.Last.Y - e.Y) > 0.15f || Math.Abs(m.Last.Z - e.Z) > 0.15f ||
                         Math.Abs(m.Last.Rx - e.Rx) > 2f || Math.Abs(m.Last.Ry - e.Ry) > 2f || Math.Abs(m.Last.Rz - e.Rz) > 2f;
            if (moved || m.Last.IsStationary != e.IsStationary)
            {
                prop.IsPositionFrozen = false;
                prop.PositionNoOffset = new Vector3(e.X, e.Y, e.Z);
                prop.Rotation = new Vector3(e.Rx, e.Ry, e.Rz);
                prop.IsPositionFrozen = e.IsStationary;
            }
            if (MissionPropSyncCore.ShouldApplyHealth(e.Health, prop.Health)) prop.Health = e.Health;
            m.LastHealth = prop.Health;
            m.Last = e;
        }

        // Shot (health dropped / damaged by me / destroyed locally) -> tell the Host, then restore the mirror.
        private void DetectMirrorHits(DateTime now)
        {
            if ((now - _lastHitSent).TotalMilliseconds < MissionPropSyncCore.HitIntervalMs) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            foreach (KeyValuePair<int, Mirror> kv in _mirrors)
            {
                Mirror m = kv.Value;
                Prop prop = m.Entity;
                bool gone = prop == null || !prop.Exists();
                bool damaged = !gone && (prop.Health < m.LastHealth ||
                                         Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, prop.Handle, me.Handle, true));
                if (!gone && !damaged)
                {
                    m.LastHealth = prop.Health;
                    continue;
                }

                SendHit(kv.Key, m, me, gone);
                _lastHitSent = now;
                if (gone)
                {
                    _mirrors.Remove(kv.Key); // re-created on the next snapshot if the Host prop still exists
                }
                else
                {
                    Function.Call(Hash.CLEAR_ENTITY_LAST_DAMAGE_ENTITY, prop.Handle);
                    if (m.Last.Health > 0) prop.Health = m.Last.Health;
                    m.LastHealth = prop.Health;
                }
                break; // collection changed or rate limit reached; continue next frame
            }
        }

        private void SendHit(int hostPropId, Mirror m, Ped me, bool propGone)
        {
            Vector3 hit = new Vector3(m.Last.X, m.Last.Y, m.Last.Z);
            if (!propGone)
            {
                var impact = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_PED_LAST_WEAPON_IMPACT_COORD, me.Handle, impact))
                {
                    Vector3 v = impact.GetResult<Vector3>();
                    if (v.DistanceTo(hit) < 6f) hit = v;
                }
            }
            int weapon = Function.Call<int>(Hash.GET_SELECTED_PED_WEAPON, me.Handle);
            API.SendCustomEvent(CoopEvents.MissionPropHit,
                new MissionPropHitMessage(0, hostPropId, weapon, hit.X, hit.Y, hit.Z).EncodeFromClient());
        }

        // ============================================================
        // HOST: replay a Partner's hit as a real short-range bullet
        // ============================================================
        public void OnHitReceived(CustomEventReceivedArgs e)
        {
            if (!_isRunning() || !MissionPropHitMessage.TryDecode(e?.Args, out MissionPropHitMessage msg)) return;
            API.QueueAction(() =>
            {
                if (!_isRunning() || !_isHost()) return;
                if (_pendingHits.Count >= MaxPendingHits) _pendingHits.RemoveAt(0);
                _pendingHits.Add(new PendingHit { Msg = msg, At = DateTime.UtcNow });
            });
        }

        private void ProcessPendingHits(DateTime now)
        {
            for (int i = _pendingHits.Count - 1; i >= 0; i--)
            {
                PendingHit ph = _pendingHits[i];
                bool expired = (now - ph.At).TotalMilliseconds > PendingHitTtlMs;
                if (expired || TryFireHit(ph.Msg)) _pendingHits.RemoveAt(i);
            }
        }

        // Returns true when the hit is finished (fired or invalid); false while the weapon asset is still loading.
        private bool TryFireHit(MissionPropHitMessage msg)
        {
            int handle = msg.PropId;
            if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, handle) ||
                !Function.Call<bool>(Hash.IS_ENTITY_AN_OBJECT, handle) ||
                !Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, handle))
                return true;

            Ped host = Game.Player.Character;
            if (host == null || !host.Exists()) return true;

            bool validWeapon = msg.WeaponHash != WeaponUnarmed && msg.WeaponHash != 0 &&
                               Function.Call<bool>(Hash.IS_WEAPON_VALID, msg.WeaponHash);
            int weapon = MissionPropSyncCore.ResolveHitWeapon(msg.WeaponHash, validWeapon);
            Function.Call(Hash.REQUEST_WEAPON_ASSET, weapon, 31, 0);
            if (!Function.Call<bool>(Hash.HAS_WEAPON_ASSET_LOADED, weapon)) return false;

            Vector3 center = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, handle, true);
            Ped shooter = _getRemotePed(msg.SenderId);
            bool hasShooter = shooter != null && shooter.Exists();
            // The Host ped owns the bullet so mission scripts checking HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY(prop, PLAYER_PED_ID())
            // credit Partner shots; the shot still comes from the Partner's direction.
            Ped owner = host;
            Vector3 shooterPos = hasShooter ? shooter.Position : Vector3.Zero;

            MissionPropShot shot = MissionPropSyncCore.PlanHitShot(
                new Vec3F(center.X, center.Y, center.Z),
                new Vec3F(shooterPos.X, shooterPos.Y, shooterPos.Z),
                hasShooter,
                new Vec3F(msg.X, msg.Y, msg.Z));
            Function.Call(Hash.SHOOT_SINGLE_BULLET_BETWEEN_COORDS,
                shot.Start.X, shot.Start.Y, shot.Start.Z,
                shot.End.X, shot.End.Y, shot.End.Z,
                100, true, weapon, owner.Handle, true, false, 1000f);
            _telemetry("PROP_HIT id=" + handle + " from=" + msg.SenderId);
            return true;
        }

        private static void DeleteEntity(Entity entity)
        {
            if (entity != null && entity.Exists()) entity.Delete();
        }
    }
}
