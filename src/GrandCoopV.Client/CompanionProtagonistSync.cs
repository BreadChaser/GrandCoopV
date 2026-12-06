using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Mirrors Host AI story protagonists (Michael, Franklin, Trevor) to Partners out-of-band.
    // RAGECOOP's EntityPool skips PedHash.Michael/Franklin/Trevor NPCs so AddPlayer() cannot
    // delete them during character switches; this controller never touches EntityPool.PedsByHandle.
    internal sealed class CompanionProtagonistSync
    {
        private sealed class MirrorSlot
        {
            public Ped Entity;
            public CompanionPedState State;
            public DateTime LastReceivedAt;
            public DateTime LastOutfitApplyAt;
            public uint LastWeaponHash;
            public DateTime LastMoveTaskAt;
            public Vector3 LastMoveTaskTarget;
            public float LastMoveTaskSpeed;
        }

        private readonly CompanionPedState[] _hostLastSent = new CompanionPedState[CompanionProtagonistCore.SlotCount];
        private readonly bool[] _hostHasSent = new bool[CompanionProtagonistCore.SlotCount];
        private readonly DateTime[] _hostLastSentAt = new DateTime[CompanionProtagonistCore.SlotCount];
        private DateTime _lastHostScanAt = DateTime.MinValue;

        private readonly MirrorSlot[] _mirrors = new MirrorSlot[CompanionProtagonistCore.SlotCount];
        private bool _hiddenForCutscene = false;

        public int ActiveMirrorCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < _mirrors.Length; i++)
                {
                    if (_mirrors[i] != null && _mirrors[i].Entity != null && _mirrors[i].Entity.Exists()) count++;
                }
                return count;
            }
        }

        public bool IsManagedHandle(int handle)
        {
            if (handle == 0) return false;
            for (int i = 0; i < _mirrors.Length; i++)
            {
                Ped p = _mirrors[i]?.Entity;
                if (p != null && p.Exists() && p.Handle == handle) return true;
            }
            return false;
        }

        public string FormatTelemetrySummary(bool isHost, Vector3 origin)
        {
            var sb = new System.Text.StringBuilder(64);
            string[] names = { "M", "F", "T" };
            for (int i = 0; i < CompanionProtagonistCore.SlotCount; i++)
            {
                if (isHost)
                {
                    if (!_hostHasSent[i] || !_hostLastSent[i].Present) continue;
                    CompanionPedState st = _hostLastSent[i];
                    if (sb.Length > 0) sb.Append(',');
                    float d = origin.DistanceTo(new Vector3(st.X, st.Y, st.Z));
                    sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                        "{0}:v{1}@{2}:{3:F0}m", names[i], st.VehSyncId, st.SeatIndex, d);
                }
                else
                {
                    MirrorSlot m = _mirrors[i];
                    if (m == null || !m.State.Present) continue;
                    if (sb.Length > 0) sb.Append(',');
                    Ped ent = m.Entity;
                    bool ok = ent != null && ent.Exists();
                    int vis = ok && ent.IsVisible && Function.Call<int>(Hash.GET_ENTITY_ALPHA, ent.Handle) >= 200 ? 1 : 0;
                    int iv = ok && ent.IsInVehicle() ? 1 : 0;
                    float d = ok ? origin.DistanceTo(ent.Position) : -1f;
                    sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                        "{0}:e{1}v{2}i{3}:vs{4}@{5}:{6:F0}m", names[i], ok ? 1 : 0, vis, iv, m.State.VehSyncId, m.State.SeatIndex, d);
                }
            }
            return sb.ToString();
        }

        public void Clear()
        {
            for (int i = 0; i < _mirrors.Length; i++)
            {
                DeleteMirror(i);
            }
            for (int i = 0; i < CompanionProtagonistCore.SlotCount; i++)
            {
                _hostHasSent[i] = false;
                _hostLastSent[i] = default;
                _hostLastSentAt[i] = DateTime.MinValue;
            }
            _lastHostScanAt = DateTime.MinValue;
            _hiddenForCutscene = false;
        }

        // ============================================================
        // HOST: scan nearby AI Michael/Franklin/Trevor & broadcast state
        // ============================================================
        public void TickHost(
            Ped me,
            DateTime now,
            Func<int, Ped> getRemotePlayerPed,
            Func<Vehicle, int> getVehicleSyncId,
            Action<Ped> broadcastOutfit,
            Action<string> sendRelayPayload)
        {
            if (me == null || !me.Exists() || sendRelayPayload == null) return;
            if ((now - _lastHostScanAt).TotalMilliseconds < CompanionProtagonistCore.HostScanIntervalMs) return;
            _lastHostScanAt = now;

            bool inCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            var found = new Ped[CompanionProtagonistCore.SlotCount];
            var foundDist = new float[CompanionProtagonistCore.SlotCount];
            for (int i = 0; i < foundDist.Length; i++) foundDist[i] = float.MaxValue;

            if (!inCutscene)
            {
                Vector3 origin = me.Position;
                int mySlot = CompanionProtagonistCore.ModelHashToSlot(me.Model.Hash);
                // Scan all loaded peds (bounded by ScanRadius=800m) so convoy companions driving >220m behind Host
                // (e.g. car_steal_3) stay mirrored in their vehicles instead of being deleted right beside Partner.
                Ped[] peds = World.GetAllPeds();
                if (peds != null)
                {
                    for (int i = 0; i < peds.Length; i++)
                    {
                        Ped p = peds[i];
                        if (p == null || !p.Exists() || p.Handle == me.Handle) continue;
                        if (IsAnyRemotePlayerHandle(p.Handle, getRemotePlayerPed)) continue;
                        int slot = CompanionProtagonistCore.ModelHashToSlot(p.Model.Hash);
                        if (slot < 0 || slot == mySlot) continue;
                        if (!p.IsVisible) continue;
                        float d = origin.DistanceTo(p.Position);
                        if (d > CompanionProtagonistCore.ScanRadius) continue;
                        if (d < foundDist[slot])
                        {
                            foundDist[slot] = d;
                            found[slot] = p;
                        }
                    }
                }
            }

            for (int slot = 0; slot < CompanionProtagonistCore.SlotCount; slot++)
            {
                Ped p = found[slot];
                CompanionPedState cur;
                if (p == null)
                {
                    cur = CompanionPedState.Absent(slot);
                }
                else
                {
                    cur = CaptureHostCompanionState(slot, p, getVehicleSyncId);
                    broadcastOutfit?.Invoke(p);
                }

                double sinceMs = _hostLastSentAt[slot] == DateTime.MinValue
                    ? double.MaxValue
                    : (now - _hostLastSentAt[slot]).TotalMilliseconds;

                if (CompanionProtagonistCore.ShouldSendUpdate(_hostLastSent[slot], _hostHasSent[slot], cur, sinceMs))
                {
                    _hostLastSent[slot] = cur;
                    _hostHasSent[slot] = true;
                    _hostLastSentAt[slot] = now;
                    sendRelayPayload(CompanionProtagonistCore.EncodePayload(cur));
                }
            }
        }

        private static CompanionPedState CaptureHostCompanionState(int slot, Ped p, Func<Vehicle, int> getVehicleSyncId)
        {
            Vector3 pos = p.Position;
            int vehSyncId = 0;
            int seatIdx = -2;
            if (p.IsInVehicle())
            {
                Vehicle v = p.CurrentVehicle;
                if (v != null && v.Exists())
                {
                    vehSyncId = getVehicleSyncId != null ? getVehicleSyncId(v) : 0;
                    seatIdx = (int)p.SeatIndex;
                }
            }

            uint wepHash = unchecked((uint)(int)p.Weapons.Current.Hash);
            CompanionPedFlags flags = CompanionPedFlags.None;
            if (p.IsDead) flags |= CompanionPedFlags.Dead;
            if (p.IsRagdoll) flags |= CompanionPedFlags.Ragdoll;
            if (vehSyncId == 0)
            {
                float spd = p.Velocity.Length();
                if (spd > 5.0f) flags |= CompanionPedFlags.Sprinting;
                else if (spd > 2.4f) flags |= CompanionPedFlags.Running;
                else if (spd > 0.35f) flags |= CompanionPedFlags.Walking;
            }
            if (Function.Call<bool>(Hash.IS_PED_AIMING_FROM_COVER, p.Handle) || p.IsAiming) flags |= CompanionPedFlags.Aiming;
            if (p.IsShooting || Function.Call<bool>(Hash.IS_PED_SHOOTING, p.Handle)) flags |= CompanionPedFlags.Shooting;
            if (Function.Call<bool>(Hash.IS_PED_IN_COVER, p.Handle, false)) flags |= CompanionPedFlags.InCover;

            return new CompanionPedState(slot, true, pos.X, pos.Y, pos.Z, p.Heading, vehSyncId, seatIdx, wepHash, flags);
        }

        // ============================================================
        // PARTNER: receive + mirror AI Michael/Franklin/Trevor locally
        // ============================================================
        public void HandleRelayPacket(string dict, string clip, bool fromHost)
        {
            if (!fromHost || !CompanionProtagonistCore.IsPacket(dict)) return;
            if (!CompanionProtagonistCore.TryDecodeClip(clip, out CompanionPedState state)) return;

            if (!state.Present)
            {
                DeleteMirror(state.Slot);
                return;
            }

            MirrorSlot m = _mirrors[state.Slot];
            if (m == null)
            {
                m = new MirrorSlot();
                _mirrors[state.Slot] = m;
            }
            m.State = state;
            m.LastReceivedAt = DateTime.UtcNow;
        }

        public void TickPartner(
            Ped me,
            Ped hostPed,
            DateTime now,
            bool inCutscene,
            RelationshipGroup buddyGroup,
            Func<int, Ped> getRemotePlayerPed,
            Func<Ped, bool> tryApplyCachedOutfit)
        {
            int hostModelHash = (hostPed != null && hostPed.Exists()) ? hostPed.Model.Hash : 0;

            for (int slot = 0; slot < CompanionProtagonistCore.SlotCount; slot++)
            {
                MirrorSlot m = _mirrors[slot];
                if (m == null) continue;

                if (!m.State.Present ||
                    CompanionProtagonistCore.ShouldSuppressSlotForHostModel(slot, hostModelHash) ||
                    (now - m.LastReceivedAt).TotalMilliseconds > CompanionProtagonistCore.StaleMirrorMs)
                {
                    DeleteMirror(slot);
                    continue;
                }

                if (inCutscene)
                {
                    if (m.Entity != null && m.Entity.Exists())
                    {
                        m.Entity.IsVisible = false;
                        Function.Call(Hash.SET_ENTITY_ALPHA, m.Entity.Handle, 0, false);
                    }
                    _hiddenForCutscene = true;
                    continue;
                }

                if (m.Entity == null || !m.Entity.Exists())
                {
                    if (!TrySpawnMirror(m, buddyGroup, tryApplyCachedOutfit, now)) continue;
                }

                Ped p = m.Entity;
                if (_hiddenForCutscene || !p.IsVisible || Function.Call<int>(Hash.GET_ENTITY_ALPHA, p.Handle) < 250)
                {
                    Function.Call(Hash.RESET_ENTITY_ALPHA, p.Handle);
                    Function.Call(Hash.SET_ENTITY_VISIBLE, p.Handle, true, false);
                    p.IsVisible = true;
                }

                if ((now - m.LastOutfitApplyAt).TotalSeconds >= 2.5)
                {
                    m.LastOutfitApplyAt = now;
                    tryApplyCachedOutfit?.Invoke(p);
                }

                UpdateMirrorState(m, me, now, ResolveSyncedVehicleById, h => IsAnyRemotePlayerHandle(h, getRemotePlayerPed));
            }

            if (!inCutscene) _hiddenForCutscene = false;
        }

        private static Vehicle ResolveSyncedVehicleById(int syncId)
        {
            if (syncId == 0 || RageCoopBridge.VehsByIdField == null) return null;
            try
            {
                Dictionary<int, SyncedVehicle> dv = RageCoopBridge.VehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv != null && dv.TryGetValue(syncId, out SyncedVehicle sv) && sv != null && sv.MainVehicle != null && sv.MainVehicle.Exists())
                    return sv.MainVehicle;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("CompanionProtagonistSync.ResolveSyncedVehicleById", ex); }
            return null;
        }

        private static bool IsAnyRemotePlayerHandle(int pedHandle, Func<int, Ped> getRemotePlayerPed)
        {
            if (pedHandle == 0 || getRemotePlayerPed == null) return false;
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players == null) return false;
                foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                {
                    if (kv.Key == API.LocalPlayerID) continue;
                    Ped rp = getRemotePlayerPed(kv.Key);
                    if (rp != null && rp.Exists() && rp.Handle == pedHandle) return true;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("CompanionProtagonistSync.IsAnyRemotePlayerHandle", ex); }
            return false;
        }

        private bool TrySpawnMirror(MirrorSlot m, RelationshipGroup buddyGroup, Func<Ped, bool> tryApplyCachedOutfit, DateTime now)
        {
            int modelHash = CompanionProtagonistCore.SlotToModelHash(m.State.Slot);
            if (modelHash == 0) return false;

            var model = new Model(modelHash);
            if (!model.IsValid) return false;
            if (!model.IsLoaded)
            {
                model.Request();
                return false;
            }

            var pos = new Vector3(m.State.X, m.State.Y, m.State.Z);
            Ped ped = World.CreatePed(model, pos, m.State.Heading);
            model.MarkAsNoLongerNeeded();
            if (ped == null || !ped.Exists()) return false;

            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, ped.Handle, true, true);
            ped.RelationshipGroup = buddyGroup;
            Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, ped.Handle, false, false);
            Function.Call(Hash.SET_PED_CAN_BE_TARGETTED, ped.Handle, false);
            Function.Call(Hash.SET_PED_CAN_BE_TARGETTED_BY_PLAYER, ped.Handle, Game.Player.Handle, false);
            ped.BlockPermanentEvents = true;
            ped.AlwaysKeepTask = true;
            ped.IsInvincible = true;
            Function.Call(Hash.SET_PED_CAN_RAGDOLL, ped.Handle, false);
            Function.Call(Hash.SET_ENTITY_LOD_DIST, ped.Handle, 500);

            tryApplyCachedOutfit?.Invoke(ped);
            m.Entity = ped;
            m.LastOutfitApplyAt = now;
            m.LastWeaponHash = 0u;
            return true;
        }

        private static void UpdateMirrorState(
            MirrorSlot m,
            Ped me,
            DateTime now,
            Func<int, Vehicle> resolveSyncedVehicleById,
            Func<int, bool> isRemotePlayerHandle)
        {
            Ped p = m.Entity;
            CompanionPedState s = m.State;

            if (s.WeaponHash != 0u && s.WeaponHash != m.LastWeaponHash)
            {
                m.LastWeaponHash = s.WeaponHash;
                int w = unchecked((int)s.WeaponHash);
                if (s.WeaponHash == 0xA2719263u)
                {
                    Function.Call(Hash.SET_CURRENT_PED_WEAPON, p.Handle, w, true);
                }
                else
                {
                    Function.Call(Hash.GIVE_WEAPON_TO_PED, p.Handle, w, 999, false, true);
                    Function.Call(Hash.SET_CURRENT_PED_WEAPON, p.Handle, w, true);
                }
            }

            var targetPos = new Vector3(s.X, s.Y, s.Z);

            if (s.SeatIndex >= -1)
            {
                Vehicle v = (s.VehSyncId != 0 && resolveSyncedVehicleById != null)
                    ? resolveSyncedVehicleById(s.VehSyncId)
                    : null;
                if (v == null || !v.Exists())
                {
                    v = FindNearbyVehicleForCompanion(targetPos, (VehicleSeat)s.SeatIndex, me, isRemotePlayerHandle);
                }
                if (v != null && v.Exists())
                {
                    SeatMirrorInVehicle(p, v, (VehicleSeat)s.SeatIndex, me, isRemotePlayerHandle);
                    return;
                }
                // Keep the companion seated if their current vehicle is still right at the Host target during a brief sync gap.
                if (p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Exists() &&
                    p.CurrentVehicle.Position.DistanceTo(targetPos) <= 10.0f)
                {
                    return;
                }
            }

            if (p.IsInVehicle())
            {
                p.Task.ClearAllImmediately();
            }

            float dist = p.Position.DistanceTo(targetPos);
            float dz = Math.Abs(p.Position.Z - targetPos.Z);
            if (dist > 7.5f || dz > 3.0f)
            {
                p.PositionNoOffset = targetPos;
                p.Heading = s.Heading;
                m.LastMoveTaskAt = DateTime.MinValue;
            }
            else if (dist > 0.35f)
            {
                // Let GTA V's locomotion task actually walk/run the ped instead of resetting
                // PositionNoOffset and re-issuing TASK_GO_STRAIGHT_TO_COORD every tick (which
                // freezes the ped at frame 0 of its walk cycle and makes them glide).
                float moveSpeed = (s.Flags & CompanionPedFlags.Sprinting) != 0 || dist > 4.0f ? 3.0f
                    : (s.Flags & CompanionPedFlags.Running) != 0 || dist > 2.0f ? 2.0f
                    : (s.Flags & CompanionPedFlags.Walking) != 0 ? 1.0f : 1.5f;
                bool needsRetask = (now - m.LastMoveTaskAt).TotalMilliseconds >= 350.0 ||
                                   m.LastMoveTaskTarget.DistanceTo(targetPos) > 0.65f ||
                                   Math.Abs(m.LastMoveTaskSpeed - moveSpeed) > 0.4f;
                if (needsRetask)
                {
                    m.LastMoveTaskAt = now;
                    m.LastMoveTaskTarget = targetPos;
                    m.LastMoveTaskSpeed = moveSpeed;
                    Function.Call(Hash.TASK_GO_STRAIGHT_TO_COORD, p.Handle, targetPos.X, targetPos.Y, targetPos.Z, moveSpeed, 1500, s.Heading, 0.25f);
                }
            }
            else
            {
                float headingDiff = Math.Abs((((p.Heading - s.Heading) % 360f) + 540f) % 360f - 180f);
                if (headingDiff > 8f)
                {
                    p.Heading = s.Heading;
                }
            }
        }

        private static void SeatMirrorInVehicle(
            Ped p,
            Vehicle v,
            VehicleSeat desiredSeat,
            Ped me,
            Func<int, bool> isRemotePlayerHandle)
        {
            if (p.IsInVehicle(v) && (p.SeatIndex == desiredSeat || IsSeatOccupiedByPlayer(v, desiredSeat, me, isRemotePlayerHandle)))
            {
                return;
            }

            VehicleSeat seatToUse = desiredSeat;
            if (IsSeatOccupiedByPlayer(v, seatToUse, me, isRemotePlayerHandle))
            {
                seatToUse = FindFreeSeatAvoidPlayers(v, me, isRemotePlayerHandle);
                if (seatToUse == VehicleSeat.None) return;
            }

            if (p.IsInVehicle(v) && p.SeatIndex == seatToUse) return;
            Function.Call(Hash.SET_PED_INTO_VEHICLE, p.Handle, v.Handle, (int)seatToUse);
            Function.Call(Hash.RESET_ENTITY_ALPHA, p.Handle);
            Function.Call(Hash.SET_ENTITY_VISIBLE, p.Handle, true, false);
            p.IsVisible = true;
        }

        private static Vehicle FindNearbyVehicleForCompanion(
            Vector3 targetPos,
            VehicleSeat desiredSeat,
            Ped me,
            Func<int, bool> isRemotePlayerHandle)
        {
            Vehicle[] nearby = World.GetNearbyVehicles(targetPos, 5.5f);
            if (nearby == null || nearby.Length == 0) return null;
            Vehicle best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < nearby.Length; i++)
            {
                Vehicle v = nearby[i];
                if (v == null || !v.Exists()) continue;
                if (IsSeatOccupiedByPlayer(v, desiredSeat, me, isRemotePlayerHandle) &&
                    FindFreeSeatAvoidPlayers(v, me, isRemotePlayerHandle) == VehicleSeat.None)
                    continue;
                float d = v.Position.DistanceTo(targetPos);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = v;
                }
            }
            return best;
        }

        private static bool IsSeatOccupiedByPlayer(Vehicle v, VehicleSeat seat, Ped me, Func<int, bool> isRemotePlayerHandle)
        {
            if (seat == VehicleSeat.None) return true;
            Ped occ = v.GetPedOnSeat(seat);
            if (occ == null || !occ.Exists()) return false;
            if (me != null && me.Exists() && occ.Handle == me.Handle) return true;
            return isRemotePlayerHandle != null && isRemotePlayerHandle(occ.Handle);
        }

        private static VehicleSeat FindFreeSeatAvoidPlayers(Vehicle v, Ped me, Func<int, bool> isRemotePlayerHandle)
        {
            VehicleSeat[] seats = new VehicleSeat[]
            {
                VehicleSeat.Passenger, VehicleSeat.LeftRear, VehicleSeat.RightRear,
                VehicleSeat.ExtraSeat1, VehicleSeat.ExtraSeat2, VehicleSeat.ExtraSeat3, VehicleSeat.ExtraSeat4
            };
            for (int i = 0; i < seats.Length; i++)
            {
                if (v.IsSeatFree(seats[i])) return seats[i];
            }
            for (int i = 0; i < seats.Length; i++)
            {
                if (!IsSeatOccupiedByPlayer(v, seats[i], me, isRemotePlayerHandle)) return seats[i];
            }
            return VehicleSeat.None;
        }

        private void DeleteMirror(int slot)
        {
            if (slot < 0 || slot >= _mirrors.Length) return;
            MirrorSlot m = _mirrors[slot];
            if (m != null && m.Entity != null && m.Entity.Exists())
            {
                try { m.Entity.Delete(); }
                catch (Exception ex) { CoopLog.WarnThrottled("CompanionProtagonistSync.DeleteMirror", ex); }
            }
            _mirrors[slot] = null;
        }
    }
}
