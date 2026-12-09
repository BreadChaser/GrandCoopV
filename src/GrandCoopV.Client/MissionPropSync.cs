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

        private sealed class WorldPropHome
        {
            public Vector3 HomePos;
            public float HomeUpZ;
            public bool Moved;
        }

        private struct HiddenReplacedMapGate
        {
            public int ModelHash;
            public Vector3 Pos;
            public int PropHandle;
        }

        private const int MaxPendingHits = 8;
        private const int PendingHitTtlMs = 1500;
        private const int MaxDynamicWorldProps = 12;
        private const float DynamicWorldScanRadius = 38f;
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
        private readonly Dictionary<int, WorldPropHome> _worldPropHomes = new Dictionary<int, WorldPropHome>();
        private int _lastMissionPropCount = 0;

        // Partner state
        private readonly Dictionary<int, Mirror> _mirrors = new Dictionary<int, Mirror>();
        private readonly Dictionary<int, HiddenReplacedMapGate> _hiddenReplacedMapGates = new Dictionary<int, HiddenReplacedMapGate>();
        private readonly Dictionary<int, Prop> _missionWorldBindings = new Dictionary<int, Prop>();
        private readonly Dictionary<int, Prop> _worldBindings = new Dictionary<int, Prop>();
        private List<MissionPropEntry> _lastSnapshot = new List<MissionPropEntry>();
        private DateTime _lastSnapshotAt = DateTime.MinValue;
        private DateTime _lastApply = DateTime.MinValue;
        private DateTime _lastHitSent = DateTime.MinValue;
        private DateTime _lastLocalShotAt = DateTime.MinValue;

        public MissionPropSyncController(Func<bool> isRunning, Func<bool> isHost, Func<int, Ped> getRemotePed, Action<string> telemetry)
        {
            _isRunning = isRunning;
            _isHost = isHost;
            _getRemotePed = getRemotePed;
            _telemetry = telemetry;
        }

        public int MirrorCount => _mirrors.Count + _missionWorldBindings.Count;
        public int HostPropCount => _lastMissionPropCount;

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
            RestoreAllHiddenReplacedMapGates();
            _missionWorldBindings.Clear();
            _worldBindings.Clear();
            _lastSnapshot = new List<MissionPropEntry>();
            ResetHostState();
        }

        private void ResetHostState()
        {
            _lastSent = new List<MissionPropEntry>();
            _pendingHits.Clear();
            _worldPropHomes.Clear();
            _lastMissionPropCount = 0;
            _lastScan = DateTime.MinValue;
            _lastSend = DateTime.MinValue;
        }

        // ============================================================
        // HOST: scan + snapshot
        // ============================================================
        private void TickHostScan(DateTime now)
        {
            bool hasMovingProp = false;
            for (int i = 0; i < _lastSent.Count; i++)
            {
                if (!_lastSent[i].IsStationary) { hasMovingProp = true; break; }
            }
            int scanMs = hasMovingProp ? MissionPropSyncCore.MovingScanIntervalMs : MissionPropSyncCore.ScanIntervalMs;
            if ((now - _lastScan).TotalMilliseconds < scanMs) return;
            _lastScan = now;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            bool inCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            List<MissionPropEntry> cur;
            if (inCutscene)
            {
                cur = MissionPropSyncCore.FilterForCutscene(_lastSent);
                _lastMissionPropCount = cur.Count;
            }
            else
            {
                cur = ScanMissionProps(me, Game.IsMissionActive);
                _lastMissionPropCount = cur.Count;
                AppendMovedDynamicWorldProps(me, cur);
            }
            long sinceSend = (long)(now - _lastSend).TotalMilliseconds;
            if (!MissionPropSyncCore.ShouldSend(_lastSent, cur, sinceSend)) return;

            API.SendCustomEvent(CoopEvents.MissionPropSync, MissionPropSnapshotCodec.Encode(cur));
            _lastSent = cur;
            _lastSend = now;
        }

        // Tracks non-mission movable world props (chairs, cones, trash cans, boxes, signs, patio furniture)
        // that have moved or tipped from their resting spot on Host, and appends up to 12 to the sync batch.
        private void AppendMovedDynamicWorldProps(Ped me, List<MissionPropEntry> target)
        {
            int slotsLeft = Math.Min(MaxDynamicWorldProps, MissionPropSnapshotCodec.MaxProps - target.Count);
            if (slotsLeft <= 0) return;

            Vector3 origin = me.Position;
            Prop[] props = World.GetNearbyProps(origin, DynamicWorldScanRadius);
            if (props == null || props.Length == 0) return;

            HashSet<int> heldWeapons = RemotePedAnimStabilizer.CollectHeldWeaponHandles(origin);
            var movedItems = new List<KeyValuePair<float, MissionPropEntry>>();
            for (int i = 0; i < props.Length; i++)
            {
                Prop prop = props[i];
                if (prop == null || !prop.Exists() || !prop.IsVisible || prop.IsPositionFrozen) continue;
                int handle = prop.Handle;
                if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, handle)) continue;
                if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, handle)) continue;
                if (Function.Call<bool>(Hash.IS_OBJECT_A_PICKUP, handle)) continue;
                if (RemotePedAnimStabilizer.IsWeaponOrAttachmentModel(prop.Model.Hash)) continue;
                if (WeaponAttachmentCatalog.IsThrowableOrProjectileModel(prop.Model.Hash)) continue;

                Vector3 pos = prop.Position;
                if (IsHeldWeaponOrNearbyComponent(handle, pos, heldWeapons)) continue;
                float upZ = prop.UpVector.Z;
                if (!_worldPropHomes.TryGetValue(handle, out WorldPropHome home))
                {
                    if (_worldPropHomes.Count > 240) PruneWorldPropHomes(origin);
                    home = new WorldPropHome { HomePos = pos, HomeUpZ = upZ, Moved = false };
                    _worldPropHomes[handle] = home;
                }

                bool movingNow = prop.Velocity.LengthSquared() > 0.25f;
                if (!home.Moved && (movingNow || pos.DistanceTo(home.HomePos) > 0.35f || Math.Abs(upZ - home.HomeUpZ) > 0.25f))
                {
                    home.Moved = true;
                }
                if (!home.Moved) continue;

                Vector3 rot = prop.Rotation;
                int flags = MissionPropFlags.Visible | MissionPropFlags.WorldDynamic | (movingNow ? 0 : MissionPropFlags.Stationary);
                movedItems.Add(new KeyValuePair<float, MissionPropEntry>(
                    pos.DistanceTo(origin),
                    new MissionPropEntry(handle, prop.Model.Hash, pos.X, pos.Y, pos.Z, rot.X, rot.Y, rot.Z, 0, flags)));
            }

            if (movedItems.Count == 0) return;
            List<MissionPropEntry> nearest = MissionPropSyncCore.TakeNearest(movedItems, slotsLeft);
            for (int i = 0; i < nearest.Count; i++) target.Add(nearest[i]);
        }

        private void PruneWorldPropHomes(Vector3 origin)
        {
            var stale = new List<int>();
            foreach (KeyValuePair<int, WorldPropHome> kv in _worldPropHomes)
            {
                if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, kv.Key) || kv.Value.HomePos.DistanceTo(origin) > 85f)
                    stale.Add(kv.Key);
            }
            for (int i = 0; i < stale.Count; i++) _worldPropHomes.Remove(stale[i]);
        }

        private static List<MissionPropEntry> ScanMissionProps(Ped me, bool missionActive)
        {
            var items = new List<KeyValuePair<float, MissionPropEntry>>();
            Vector3 origin = me.Position;
            Prop[] props = World.GetNearbyProps(origin, MissionPropSyncCore.GetScanRadius(missionActive));
            for (int i = 0; i < props.Length; i++)
            {
                Prop prop = props[i];
                if (prop == null || !prop.Exists()) continue;
                int handle = prop.Handle;
                if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, handle)) continue;
                if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, handle))
                {
                    // Allow mission cargo/containers/crane parts attached to a vehicle or another prop
                    // (e.g. Handler crane, Cargobob, gantry crane spreader), while skipping ped-held items.
                    int attachedTo = Function.Call<int>(Hash.GET_ENTITY_ATTACHED_TO, handle);
                    bool attVehOrObj = attachedTo != 0 &&
                                       (Function.Call<bool>(Hash.IS_ENTITY_A_VEHICLE, attachedTo) ||
                                        Function.Call<bool>(Hash.IS_ENTITY_AN_OBJECT, attachedTo));
                    if (!attVehOrObj) continue;
                }
                if (!prop.IsVisible) continue;
                if (RemotePedAnimStabilizer.IsWeaponOrAttachmentModel(prop.Model.Hash)) continue;
                if (WeaponAttachmentCatalog.IsThrowableOrProjectileModel(prop.Model.Hash)) continue;

                Vector3 pos = prop.Position;
                Vector3 rot = prop.Rotation;
                bool attachedToVeh = Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, handle);
                bool stationary = !attachedToVeh && prop.Velocity.LengthSquared() < 0.01f;
                int flags = MissionPropFlags.Visible | (stationary ? MissionPropFlags.Stationary : 0);
                items.Add(new KeyValuePair<float, MissionPropEntry>(
                    pos.DistanceTo(origin),
                    new MissionPropEntry(handle, prop.Model.Hash, pos.X, pos.Y, pos.Z, rot.X, rot.Y, rot.Z, prop.Health, flags)));
            }
            return MissionPropSyncCore.TakeNearest(items, MissionPropSyncCore.GetMaxMissionProps(missionActive));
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
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && !me.IsDead &&
                (me.IsShooting || Function.Call<bool>(Hash.IS_PED_SHOOTING, me.Handle)))
            {
                _lastLocalShotAt = now;
            }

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
            int syncedCount = _mirrors.Count + _missionWorldBindings.Count + _worldBindings.Count;
            if (_lastSnapshot.Count > syncedCount && (now - _lastApply).TotalMilliseconds >= 400) ApplySnapshot(_lastSnapshot);

            if (_mirrors.Count > 0) DetectMirrorHits(now);
        }

        private void ApplySnapshot(List<MissionPropEntry> entries)
        {
            _lastApply = DateTime.UtcNow;
            var seenMirrors = new HashSet<int>();
            var seenMissionWorld = new HashSet<int>();
            var seenWorld = new HashSet<int>();
            for (int i = 0; i < entries.Count; i++)
            {
                MissionPropEntry e = entries[i];
                if (e.IsWorldDynamic)
                {
                    seenWorld.Add(e.Id);
                    ApplyWorldDynamicProp(e);
                    continue;
                }

                Mirror m;
                if (_mirrors.TryGetValue(e.Id, out m) && m.Entity != null && m.Entity.Exists())
                {
                    seenMirrors.Add(e.Id);
                    UpdateMirror(m, e);
                    HideReplacedMapGateNearMirror(e);
                }
                else if (TrySyncExistingWorldMissionProp(e))
                {
                    seenMissionWorld.Add(e.Id);
                }
                else if (TryCreateMirror(e, out m))
                {
                    seenMirrors.Add(e.Id);
                    _mirrors[e.Id] = m;
                    HideReplacedMapGateNearMirror(e);
                }
            }

            List<int> goneMirrors = null;
            foreach (int id in _mirrors.Keys)
            {
                if (seenMirrors.Contains(id)) continue;
                if (goneMirrors == null) goneMirrors = new List<int>();
                goneMirrors.Add(id);
            }
            if (goneMirrors != null)
            {
                for (int i = 0; i < goneMirrors.Count; i++)
                {
                    int gid = goneMirrors[i];
                    DeleteEntity(_mirrors[gid].Entity);
                    _mirrors.Remove(gid);
                    RestoreHiddenReplacedMapGate(gid);
                }
            }

            PruneDictionaryKeys(_missionWorldBindings, seenMissionWorld);
            PruneDictionaryKeys(_worldBindings, seenWorld);
        }

        private static void PruneDictionaryKeys(Dictionary<int, Prop> map, HashSet<int> seen)
        {
            List<int> gone = null;
            foreach (int id in map.Keys)
            {
                if (seen.Contains(id)) continue;
                if (gone == null) gone = new List<int>();
                gone.Add(id);
            }
            if (gone != null)
            {
                for (int i = 0; i < gone.Count; i++) map.Remove(gone[i]);
            }
        }

        private bool TrySyncExistingWorldMissionProp(MissionPropEntry e)
        {
            var targetPos = new Vector3(e.X, e.Y, e.Z);
            Prop bound;
            if (!_missionWorldBindings.TryGetValue(e.Id, out bound) || bound == null || !bound.Exists())
            {
                bound = FindExistingWorldPropAt(e.ModelHash, targetPos, MissionPropSyncCore.ExistingWorldPropBindRadius);
                if (bound == null) return false;
                _missionWorldBindings[e.Id] = bound;
            }

            Vector3 curPos = bound.Position;
            Vector3 curRot = bound.Rotation;
            if (MissionPropSyncCore.ShouldUpdateBoundWorldProp(curPos.X, curPos.Y, curPos.Z, curRot.X, curRot.Y, curRot.Z, e))
            {
                bound.IsPositionFrozen = false;
                bound.PositionNoOffset = targetPos;
                bound.Rotation = new Vector3(e.Rx, e.Ry, e.Rz);
                bound.Velocity = Vector3.Zero;
                bound.IsPositionFrozen = true;
            }
            return true;
        }

        private void ApplyWorldDynamicProp(MissionPropEntry e)
        {
            if (RemotePedAnimStabilizer.IsWeaponOrAttachmentModel(e.ModelHash)) return;
            if (WeaponAttachmentCatalog.IsThrowableOrProjectileModel(e.ModelHash)) return;
            var targetPos = new Vector3(e.X, e.Y, e.Z);
            var targetRot = new Vector3(e.Rx, e.Ry, e.Rz);
            Ped me = Game.Player.Character;
            Vector3 center = (me != null && me.Exists()) ? me.Position : targetPos;
            HashSet<int> heldWeapons = RemotePedAnimStabilizer.CollectHeldWeaponHandles(center);

            Prop bound;
            if (!_worldBindings.TryGetValue(e.Id, out bound) || bound == null || !bound.Exists())
            {
                bound = FindUnboundWorldProp(e.ModelHash, targetPos, heldWeapons);
                if (bound == null) return;
                _worldBindings[e.Id] = bound;
            }
            if (IsHeldWeaponOrNearbyComponent(bound.Handle, bound.Position, heldWeapons))
            {
                _worldBindings.Remove(e.Id);
                return;
            }

            if (bound.Position.DistanceTo(targetPos) > 0.12f ||
                Math.Abs(bound.Rotation.X - targetRot.X) > 3f ||
                Math.Abs(bound.Rotation.Y - targetRot.Y) > 3f ||
                Math.Abs(bound.Rotation.Z - targetRot.Z) > 3f)
            {
                bound.IsPositionFrozen = false;
                bound.PositionNoOffset = targetPos;
                bound.Rotation = targetRot;
                bound.Velocity = Vector3.Zero;
            }
        }

        private Prop FindUnboundWorldProp(int modelHash, Vector3 nearPos, HashSet<int> heldWeapons)
        {
            Prop[] nearby = World.GetNearbyProps(nearPos, 5.5f);
            if (nearby == null || nearby.Length == 0) return null;

            Prop best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < nearby.Length; i++)
            {
                Prop p = nearby[i];
                if (p == null || !p.Exists() || p.Model.Hash != modelHash) continue;
                int h = p.Handle;
                if (IsManagedHandle(h) || IsAlreadyWorldBound(h)) continue;
                if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, h)) continue;
                if (IsHeldWeaponOrNearbyComponent(h, p.Position, heldWeapons)) continue;
                float d = p.Position.DistanceTo(nearPos);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = p;
                }
            }
            return best;
        }

        private static bool IsHeldWeaponOrNearbyComponent(int handle, Vector3 pos, HashSet<int> heldHandles)
        {
            if (heldHandles == null || heldHandles.Count == 0) return false;
            if (heldHandles.Contains(handle)) return true;
            int owner = Function.Call<int>(Hash.GET_ENTITY_ATTACHED_TO, handle);
            if (owner != 0 && heldHandles.Contains(owner)) return true;
            foreach (int wh in heldHandles)
            {
                if (wh == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, wh)) continue;
                Vector3 wp = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, wh, false);
                if (pos.DistanceToSquared(wp) <= 0.85f * 0.85f) return true;
            }
            return false;
        }

        // When a Host mission script replaces a static map shutter/gate via CREATE_MODEL_HIDE and spawns its own
        // animated mission-entity gate in the same doorway column (e.g. Union Depository's prop_sec_gate_01d
        // replaced by finale_heist2a's lifting shutter), hide Partner's static map gate so only the synced mirror blocks/opens.
        private void HideReplacedMapGateNearMirror(MissionPropEntry e)
        {
            if (_hiddenReplacedMapGates.ContainsKey(e.Id)) return;
            var targetPos = new Vector3(e.X, e.Y, e.Z);
            Prop[] nearby = World.GetNearbyProps(targetPos, 7.5f);
            if (nearby == null || nearby.Length == 0) return;

            for (int i = 0; i < nearby.Length; i++)
            {
                Prop p = nearby[i];
                if (p == null || !p.Exists()) continue;
                int handle = p.Handle;
                if (IsManagedHandle(handle) || IsAlreadyWorldBound(handle)) continue;
                int model = p.Model.Hash;
                if (model == e.ModelHash || !DoorSyncController.IsGateOrGarageDoorModel(model)) continue;
                if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, handle)) continue;

                Vector3 lp = p.Position;
                if (!MissionPropSyncCore.IsWithinReplacedGateColumn(e.X, e.Y, e.Z, lp.X, lp.Y, lp.Z)) continue;

                Function.Call(Hash.CREATE_MODEL_HIDE, lp.X, lp.Y, lp.Z, 2.5f, model, true);
                Function.Call(Hash.SET_ENTITY_COLLISION, handle, false, false);
                Function.Call(Hash.SET_ENTITY_VISIBLE, handle, false, false);
                _hiddenReplacedMapGates[e.Id] = new HiddenReplacedMapGate
                {
                    ModelHash = model,
                    Pos = lp,
                    PropHandle = handle
                };
                _telemetry("MAP_GATE_HIDE m=0x" + model.ToString("X") + " forProp=" + e.Id);
                return;
            }
        }

        private void RestoreHiddenReplacedMapGate(int mirrorId)
        {
            if (!_hiddenReplacedMapGates.TryGetValue(mirrorId, out HiddenReplacedMapGate g)) return;
            _hiddenReplacedMapGates.Remove(mirrorId);
            RestoreReplacedMapGateNative(g);
        }

        private void RestoreAllHiddenReplacedMapGates()
        {
            if (_hiddenReplacedMapGates.Count == 0) return;
            foreach (KeyValuePair<int, HiddenReplacedMapGate> kv in _hiddenReplacedMapGates)
            {
                RestoreReplacedMapGateNative(kv.Value);
            }
            _hiddenReplacedMapGates.Clear();
        }

        private static void RestoreReplacedMapGateNative(HiddenReplacedMapGate g)
        {
            Function.Call(Hash.REMOVE_MODEL_HIDE, g.Pos.X, g.Pos.Y, g.Pos.Z, 2.5f, g.ModelHash, false);
            if (g.PropHandle != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, g.PropHandle))
            {
                Function.Call(Hash.SET_ENTITY_VISIBLE, g.PropHandle, true, false);
                Function.Call(Hash.SET_ENTITY_COLLISION, g.PropHandle, true, true);
            }
        }

        private Prop FindExistingWorldPropAt(int modelHash, Vector3 pos, float radius)
        {
            float searchRadius = Math.Max(radius, MissionPropSyncCore.ReplacedMapGateMaxVertDist + 0.5f);
            Prop[] nearby = World.GetNearbyProps(pos, searchRadius);
            if (nearby == null || nearby.Length == 0) return null;
            Prop best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < nearby.Length; i++)
            {
                Prop p = nearby[i];
                if (p == null || !p.Exists() || p.Model.Hash != modelHash) continue;
                int h = p.Handle;
                if (IsManagedHandle(h) || IsAlreadyWorldBound(h)) continue;
                Vector3 lp = p.Position;
                if (!MissionPropSyncCore.IsWithinExistingWorldBindRange(lp.X, lp.Y, lp.Z, pos.X, pos.Y, pos.Z)) continue;
                float d = lp.DistanceTo(pos);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = p;
                }
            }
            return best;
        }

        private bool IsAlreadyWorldBound(int handle)
        {
            foreach (KeyValuePair<int, Prop> kv in _missionWorldBindings)
            {
                if (kv.Value != null && kv.Value.Exists() && kv.Value.Handle == handle) return true;
            }
            foreach (KeyValuePair<int, Prop> kv in _worldBindings)
            {
                if (kv.Value != null && kv.Value.Exists() && kv.Value.Handle == handle) return true;
            }
            return false;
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

            // World.CreateProp uses CREATE_OBJECT (which applies a Z bounding-box offset); snap to exact
            // Host coordinates with PositionNoOffset and raise LOD distance so large offshore/heist props
            // (e.g. Merryweather testing barges prop_lev_des_barge_01, LOD 2500) never cull on Partner.
            prop.PositionNoOffset = pos;
            prop.Rotation = rot;
            Function.Call(Hash.SET_ENTITY_LOD_DIST, prop.Handle, MissionPropSyncCore.MirrorLodDistance);
            Function.Call(Hash.RESET_ENTITY_ALPHA, prop.Handle);
            Function.Call(Hash.SET_ENTITY_VISIBLE, prop.Handle, true, false);
            prop.IsVisible = true;
            // Host owns mirrored mission prop physics; keeping mirrors frozen prevents gravity/vehicle bumps,
            // and disabling collision while moving/carried stops crane containers from freaking out on Partner.
            prop.IsPositionFrozen = true;
            Function.Call(Hash.SET_ENTITY_COLLISION, prop.Handle, e.IsStationary, true);
            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, prop.Handle, true, true);
            Function.Call(Hash.SET_ENTITY_CAN_BE_DAMAGED, prop.Handle, true);
            prop.IsInvincible = false;
            if (e.Health > 0) prop.Health = e.Health;
            if (!e.IsStationary) DisableOverlapCollisionWithNearbyVehicles(prop, pos);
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
                var pos = new Vector3(e.X, e.Y, e.Z);
                prop.IsPositionFrozen = false;
                prop.PositionNoOffset = pos;
                prop.Rotation = new Vector3(e.Rx, e.Ry, e.Rz);
                prop.IsPositionFrozen = true;
                Function.Call(Hash.SET_ENTITY_COLLISION, prop.Handle, e.IsStationary, true);
                if (!e.IsStationary) DisableOverlapCollisionWithNearbyVehicles(prop, pos);
            }
            if (!prop.IsVisible || Function.Call<int>(Hash.GET_ENTITY_ALPHA, prop.Handle) < 250)
            {
                Function.Call(Hash.RESET_ENTITY_ALPHA, prop.Handle);
                Function.Call(Hash.SET_ENTITY_VISIBLE, prop.Handle, true, false);
                prop.IsVisible = true;
            }
            if (MissionPropSyncCore.ShouldApplyHealth(e.Health, prop.Health)) prop.Health = e.Health;
            m.LastHealth = prop.Health;
            m.Last = e;
        }

        private static void DisableOverlapCollisionWithNearbyVehicles(Prop prop, Vector3 pos)
        {
            Vehicle[] nearby = World.GetNearbyVehicles(pos, 12f);
            if (nearby == null || nearby.Length == 0) return;
            for (int i = 0; i < nearby.Length; i++)
            {
                Vehicle v = nearby[i];
                if (v == null || !v.Exists()) continue;
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, prop.Handle, v.Handle, true);
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, v.Handle, prop.Handle, true);
            }
        }

        // Shot (only when Partner actually fired nearby) -> tell the Host, then restore the mirror.
        // Never fires phantom bullets when a mirrored prop streams out at range or gets bumped by a vehicle.
        private void DetectMirrorHits(DateTime now)
        {
            if ((now - _lastHitSent).TotalMilliseconds < MissionPropSyncCore.HitIntervalMs) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            long msSinceShot = _lastLocalShotAt == DateTime.MinValue
                ? long.MaxValue
                : (long)(now - _lastLocalShotAt).TotalMilliseconds;

            foreach (KeyValuePair<int, Mirror> kv in _mirrors)
            {
                Mirror m = kv.Value;
                Prop prop = m.Entity;
                bool gone = prop == null || !prop.Exists();
                float dist = me.Position.DistanceTo(new Vector3(m.Last.X, m.Last.Y, m.Last.Z));

                if (gone)
                {
                    _mirrors.Remove(kv.Key); // re-created on the next snapshot if the Host prop still exists
                    if (MissionPropSyncCore.ShouldReportMirrorHit(true, false, false, false, msSinceShot, dist))
                    {
                        SendHit(kv.Key, m, me, true);
                        _lastHitSent = now;
                    }
                    break;
                }

                bool healthDropped = prop.Health < m.LastHealth;
                bool damagedByMe = Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, prop.Handle, me.Handle, true);
                bool damagedByWeapon = Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_WEAPON, prop.Handle, 0, 2);
                if (!healthDropped && !damagedByMe && !damagedByWeapon)
                {
                    m.LastHealth = prop.Health;
                    continue;
                }

                bool shouldReport = MissionPropSyncCore.ShouldReportMirrorHit(
                    false, damagedByMe, damagedByWeapon, healthDropped, msSinceShot, dist);

                Function.Call(Hash.CLEAR_ENTITY_LAST_DAMAGE_ENTITY, prop.Handle);
                if (m.Last.Health > 0) prop.Health = m.Last.Health;
                m.LastHealth = prop.Health;

                if (shouldReport)
                {
                    SendHit(kv.Key, m, me, false);
                    _lastHitSent = now;
                    break;
                }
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
