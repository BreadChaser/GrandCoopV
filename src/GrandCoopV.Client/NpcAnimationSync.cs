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
    // Host -> Partner sync for NPC scenarios, scripted mission/world animations, and fallback
    // behavior states (cower, stealth), plus unseated remote NPC vehicle-driver recovery.
    internal sealed class NpcAnimationSync
    {
        private sealed class HostTrackedNpc
        {
            public NpcAnimState State;
            public DateTime LastSentAt;
        }

        private sealed class PartnerTrackedNpc
        {
            public NpcAnimState State;
            public DateTime ReceivedAt;
            public DateTime LastAppliedAt;
            public int AppliedHandle;
            public bool AppliedOnce;
        }

        private const int MissionDictSweepBatch = 380;
        private const int AmbientDictSweepBatch = 360;

        private readonly Dictionary<int, HostTrackedNpc> _hostTracked = new Dictionary<int, HostTrackedNpc>();
        private readonly Dictionary<int, PartnerTrackedNpc> _partnerActive = new Dictionary<int, PartnerTrackedNpc>();
        private readonly Dictionary<int, DateTime> _partnerLastWalkTaskAt = new Dictionary<int, DateTime>();
        private readonly HashSet<int> _partnerPendingClear = new HashSet<int>();
        private readonly List<int> _loadedGroupIndices = new List<int>(8);
        private readonly List<int> _loadedStoryDicts = new List<int>(24);
        private readonly HashSet<int> _loadedStoryDictSet = new HashSet<int>();
        private int _missionSweepCursor = 0;
        private int _ambientSweepCursor = 0;
        private DateTime _lastHostScan = DateTime.MinValue;

        public bool IsActiveForPed(int pedSyncId)
            => pedSyncId != 0 && _partnerActive.ContainsKey(pedSyncId);

        public void Clear()
        {
            _hostTracked.Clear();
            _partnerActive.Clear();
            _partnerLastWalkTaskAt.Clear();
            _partnerPendingClear.Clear();
            _loadedGroupIndices.Clear();
            _loadedStoryDicts.Clear();
            _loadedStoryDictSet.Clear();
            _missionSweepCursor = 0;
            _ambientSweepCursor = 0;
            _lastHostScan = DateTime.MinValue;
        }

        public void TickHost(Ped me, DateTime now, Action<string> sendRelay)
        {
            if (me == null || !me.Exists() || sendRelay == null) return;
            if ((now - _lastHostScan).TotalMilliseconds < NpcAnimCatalog.HostScanIntervalMs) return;
            _lastHostScan = now;

            Dictionary<int, SyncedPed> dp = ReadPedsDict();
            if (dp == null || dp.Count == 0) return;

            RefreshLoadedAnimGroups();
            RefreshLoadedStoryDicts();
            Vector3 myPos = me.Position;
            float maxDistSq = NpcAnimCatalog.HostScanRadius * NpcAnimCatalog.HostScanRadius;

            var candidates = new List<KeyValuePair<float, SyncedPed>>(24);
            foreach (SyncedPed sp in RageCoopBridge.SnapshotPeds(dp))
            {
                if (sp == null || !sp.IsLocal || sp.ID == 0 || IsSyncedPlayer(sp)) continue;
                Ped p = sp.MainPed;
                if (p == null || !p.Exists() || p.Handle == me.Handle) continue;
                float dSq = myPos.DistanceToSquared(p.Position);
                if (dSq > maxDistSq) continue;
                bool isMission = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle);
                float score = dSq - (isMission ? 4000f : 0f);
                candidates.Add(new KeyValuePair<float, SyncedPed>(score, sp));
            }
            candidates.Sort((a, b) => a.Key.CompareTo(b.Key));

            var seenIds = new HashSet<int>();
            int sentThisTick = 0;

            // Scan Host's own player ped for Story Mode in-engine scripted scenes / outros (cam cutscenes with csP=0)
            int localPlayerId = API.LocalPlayerID;
            if (localPlayerId != 0)
            {
                seenIds.Add(localPlayerId);
                bool hasPrevSelf = _hostTracked.TryGetValue(localPlayerId, out HostTrackedNpc prevSelf);
                NpcAnimState selfDetected = DetectHostPlayerAnimState(localPlayerId, me, hasPrevSelf ? prevSelf : null);
                sentThisTick = EmitHostTrackedUpdate(localPlayerId, selfDetected, hasPrevSelf, prevSelf, now, sendRelay, sentThisTick);
            }

            int limit = Math.Min(candidates.Count, NpcAnimCatalog.MaxHostScannedNpcs);
            for (int i = 0; i < limit; i++)
            {
                SyncedPed sp = candidates[i].Value;
                Ped p = sp.MainPed;
                if (p == null || !p.Exists()) continue;
                seenIds.Add(sp.ID);

                bool hasPrev = _hostTracked.TryGetValue(sp.ID, out HostTrackedNpc prev);
                NpcAnimState detected = DetectHostNpcState(sp.ID, p, hasPrev ? prev : null);
                sentThisTick = EmitHostTrackedUpdate(sp.ID, detected, hasPrev, prev, now, sendRelay, sentThisTick);
            }

            if (_hostTracked.Count > 0)
            {
                var gone = new List<int>();
                foreach (int id in _hostTracked.Keys)
                {
                    if (!seenIds.Contains(id)) gone.Add(id);
                }
                for (int i = 0; i < gone.Count; i++)
                {
                    int id = gone[i];
                    _hostTracked.Remove(id);
                    if (dp.ContainsKey(id) && sentThisTick < NpcAnimCatalog.MaxPacketsPerScan)
                    {
                        sendRelay(NpcAnimCatalog.EncodeRelayPayload(NpcAnimState.Clear(id)));
                        sentThisTick++;
                    }
                }
            }
        }

        public void HandleRelayPacket(string dict, string clip)
        {
            if (!NpcAnimCatalog.TryDecode(dict, clip, out NpcAnimState state)) return;
            if (state.Kind == NpcAnimKind.None)
            {
                _partnerActive.Remove(state.PedSyncId);
                _partnerPendingClear.Add(state.PedSyncId);
                return;
            }

            _partnerPendingClear.Remove(state.PedSyncId);
            DateTime now = DateTime.UtcNow;
            if (_partnerActive.TryGetValue(state.PedSyncId, out PartnerTrackedNpc existing))
            {
                bool changed = !existing.State.Equals(state);
                existing.State = state;
                existing.ReceivedAt = now;
                if (changed) existing.AppliedOnce = false;
                return;
            }

            if (_partnerActive.Count >= NpcAnimCatalog.MaxPartnerTrackedNpcs)
            {
                EvictOldestPartnerEntry();
            }

            _partnerActive[state.PedSyncId] = new PartnerTrackedNpc
            {
                State = state,
                ReceivedAt = now,
                LastAppliedAt = DateTime.MinValue,
                AppliedHandle = 0,
                AppliedOnce = false
            };
        }

        public void TickPartner(DateTime now)
        {
            Dictionary<int, SyncedPed> dp = ReadPedsDict();
            if (dp == null || dp.Count == 0) return;

            foreach (SyncedPed sp in RageCoopBridge.SnapshotPeds(dp))
            {
                if (sp == null || sp.IsLocal || sp.ID == 0) continue;
                Ped p = sp.MainPed;
                if (p == null || !p.Exists()) continue;

                if (IsSyncedPlayer(sp))
                {
                    if (_partnerPendingClear.Remove(sp.ID))
                    {
                        ReleaseTrackedNpc(sp, p);
                        continue;
                    }
                    if (_partnerActive.TryGetValue(sp.ID, out PartnerTrackedNpc playerEntry))
                    {
                        if (NpcAnimCatalog.IsPlayerAllowedNpcAnimKind(playerEntry.State.Kind))
                        {
                            ApplyPartnerTrackedNpc(sp, p, playerEntry, now);
                        }
                        else
                        {
                            _partnerActive.Remove(sp.ID);
                        }
                    }
                    continue;
                }

                bool hasActiveSeatOverride = _partnerActive.TryGetValue(sp.ID, out PartnerTrackedNpc activeCheck) &&
                    activeCheck.State.Kind == NpcAnimKind.VehicleSeat;

                if (_partnerPendingClear.Remove(sp.ID))
                {
                    ReleaseTrackedNpc(sp, p);
                    continue;
                }

                if (p.IsInVehicle())
                {
                    TryReleaseStuckSeatedRemoteNpc(sp, p, hasActiveSeatOverride);
                }
                else
                {
                    TryRecoverUnseatedRemoteDriver(sp, p);
                }

                if (_partnerActive.TryGetValue(sp.ID, out PartnerTrackedNpc entry))
                {
                    ApplyPartnerTrackedNpc(sp, p, entry, now);
                }
                else
                {
                    StabilizeSlidingRemoteNpc(sp, p, now);
                }
            }

            if (_partnerPendingClear.Count > 64) _partnerPendingClear.Clear();
            if (_partnerLastWalkTaskAt.Count > 96) _partnerLastWalkTaskAt.Clear();
        }

        private void ApplyPartnerTrackedNpc(SyncedPed sp, Ped p, PartnerTrackedNpc entry, DateTime now)
        {
            bool expired = (now - entry.ReceivedAt).TotalMilliseconds >= NpcAnimCatalog.PartnerStaleExpiryMs;
            int syncHp = ReadSyncHealth(sp, p);

            if (entry.State.Kind == NpcAnimKind.VehicleSeat)
            {
                if (expired || p.IsDead || syncHp <= 0)
                {
                    _partnerActive.Remove(sp.ID);
                    return;
                }
                ApplyVehicleSeatOnPartner(sp, p, entry.State.IndexA, entry.State.IndexB);
                return;
            }

            float maxVelSq = entry.State.Kind == NpcAnimKind.StoryAnim ? 9.0f : 2.25f;
            bool syncMovingFast = ReadSyncVelSq(sp) > maxVelSq;
            bool shouldRelease = expired || p.IsDead || syncHp <= 0 || p.IsInVehicle() || p.IsRagdoll || syncMovingFast;
            if (shouldRelease)
            {
                _partnerActive.Remove(sp.ID);
                ReleaseTrackedNpc(sp, p);
                return;
            }

            if (entry.State.Kind == NpcAnimKind.Behavior && entry.State.IndexA == (int)NpcBehaviorCode.Stealth)
            {
                if (!Function.Call<bool>(Hash.GET_PED_STEALTH_MOVEMENT, p.Handle))
                {
                    Function.Call(Hash.SET_PED_STEALTH_MOVEMENT, p.Handle, true, 0);
                }
                return;
            }

            RemotePedAnimStabilizer.HoldBypass(sp);
            bool tightAnchor = entry.State.Kind == NpcAnimKind.StoryAnim || entry.State.Kind == NpcAnimKind.ScriptedAnim;
            SyncAnchoredPose(sp, p, tightAnchor);

            bool handleChanged = entry.AppliedHandle != p.Handle;
            if (handleChanged)
            {
                entry.AppliedHandle = p.Handle;
                entry.AppliedOnce = false;
            }

            if (entry.State.Kind == NpcAnimKind.Scenario)
            {
                ApplyScenarioOnPartner(p, entry, now);
            }
            else if (entry.State.Kind == NpcAnimKind.StoryAnim)
            {
                if (StoryAnimIndex.TryGet(entry.State.IndexA, entry.State.IndexB, out string sDict, out string sClip))
                {
                    int flags = StoryAnimIndex.SelectPlayFlags(sClip);
                    ApplyScriptedAnimOnPartner(p, entry, sDict, sClip, flags, entry.State.PhasePct, now);
                }
            }
            else if (entry.State.Kind == NpcAnimKind.ScriptedAnim)
            {
                ScriptedAnimGroup g = NpcAnimCatalog.AllAnimGroups[entry.State.IndexA];
                string clip = g.Clips[entry.State.IndexB];
                ApplyScriptedAnimOnPartner(p, entry, g.Dict, clip, g.PlayFlags, 0, now);
            }
            else if (entry.State.Kind == NpcAnimKind.Behavior && entry.State.IndexA == (int)NpcBehaviorCode.Cower)
            {
                string dict = p.Gender == Gender.Female
                    ? "amb@code_human_cower@female@base"
                    : "amb@code_human_cower@male@base";
                ApplyScriptedAnimOnPartner(p, entry, dict, "base", 1, 0, now);
            }
        }

        private static void ApplyScenarioOnPartner(Ped p, PartnerTrackedNpc entry, DateTime now)
        {
            string scen = NpcAnimCatalog.AllScenarios[entry.State.IndexA];
            if (entry.AppliedOnce && (now - entry.LastAppliedAt).TotalMilliseconds < NpcAnimCatalog.PartnerReapplyScenarioMs)
                return;
            if (Function.Call<bool>(Hash.IS_PED_USING_SCENARIO, p.Handle, scen))
            {
                entry.AppliedOnce = true;
                entry.LastAppliedAt = now;
                return;
            }

            Function.Call(Hash.TASK_START_SCENARIO_IN_PLACE, p.Handle, scen, 0, false);
            entry.AppliedOnce = true;
            entry.LastAppliedAt = now;
        }

        private static void ApplyScriptedAnimOnPartner(
            Ped p, PartnerTrackedNpc entry, string dict, string clip, int playFlags, int phasePct, DateTime now)
        {
            if (entry.AppliedOnce && (now - entry.LastAppliedAt).TotalMilliseconds < NpcAnimCatalog.PartnerReapplyAnimMs)
                return;
            if (!Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, dict))
            {
                Function.Call(Hash.REQUEST_ANIM_DICT, dict);
                return;
            }
            if (Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, p.Handle, dict, clip, 3))
            {
                if (phasePct > 2 && phasePct < 98)
                {
                    float targetPhase = phasePct / 100f;
                    float curPhase = Function.Call<float>(Hash.GET_ENTITY_ANIM_CURRENT_TIME, p.Handle, dict, clip);
                    if (Math.Abs(curPhase - targetPhase) > 0.22f)
                    {
                        Function.Call(Hash.SET_ENTITY_ANIM_CURRENT_TIME, p.Handle, dict, clip, targetPhase);
                    }
                }
                entry.AppliedOnce = true;
                entry.LastAppliedAt = now;
                return;
            }

            float startPhase = (phasePct > 2 && phasePct < 98) ? (phasePct / 100f) : 0f;
            Function.Call(Hash.TASK_PLAY_ANIM, p.Handle, dict, clip, 4.0f, -4.0f, -1, playFlags, startPhase, false, false, false);
            if (startPhase > 0.02f)
            {
                Function.Call(Hash.SET_ENTITY_ANIM_CURRENT_TIME, p.Handle, dict, clip, startPhase);
            }
            entry.AppliedOnce = true;
            entry.LastAppliedAt = now;
        }

        private static void ReleaseTrackedNpc(SyncedPed sp, Ped p)
        {
            try
            {
                if (p != null && p.Exists() && !p.IsDead)
                {
                    if (p.IsInVehicle())
                    {
                        ForceEjectNpcToSyncPos(sp, p);
                    }
                    else
                    {
                        p.Task.ClearAll();
                        if (Function.Call<bool>(Hash.GET_PED_STEALTH_MOVEMENT, p.Handle))
                        {
                            Function.Call(Hash.SET_PED_STEALTH_MOVEMENT, p.Handle, false, 0);
                        }
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.ReleaseTrackedNpc", ex); }
            RemotePedAnimStabilizer.ReleaseBypass(sp);
        }

        private static void TryReleaseStuckSeatedRemoteNpc(SyncedPed sp, Ped p, bool hasActiveSeatOverride)
        {
            if (p.IsDead || !p.IsInVehicle() || hasActiveSeatOverride) return;
            try
            {
                SyncedVehicle syncSv = RageCoopBridge.SpCurrentVehProp != null
                    ? RageCoopBridge.SpCurrentVehProp.GetValue(sp, null) as SyncedVehicle
                    : null;
                Vector3 syncPos = RageCoopBridge.SvPosProp != null
                    ? (Vector3)RageCoopBridge.SvPosProp.GetValue(sp, null)
                    : Vector3.Zero;
                Vehicle curVeh = p.CurrentVehicle;
                float distToVeh = (curVeh != null && curVeh.Exists() && syncPos.LengthSquared() > 1f)
                    ? curVeh.Position.DistanceTo(syncPos)
                    : 0f;
                float vehSpeed = (curVeh != null && curVeh.Exists()) ? curVeh.Speed : 0f;

                if (NpcAnimCatalog.ShouldForceDismountStuckRemoteNpc(
                    localInVehicle: true,
                    hasActiveVehicleSeatOverride: false,
                    syncHasCurrentVehicle: syncSv != null,
                    distFromVehicleToSyncPos: distToVeh,
                    vehicleSpeedMps: vehSpeed))
                {
                    ForceEjectNpcToSyncPos(sp, p);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.TryReleaseStuckSeatedRemoteNpc", ex); }
        }

        private static void ForceEjectNpcToSyncPos(SyncedPed sp, Ped p)
        {
            if (RageCoopBridge.SpCurrentVehProp != null) RageCoopBridge.SpCurrentVehProp.SetValue(sp, null, null);
            if (RageCoopBridge.SpSeatProp != null) RageCoopBridge.SpSeatProp.SetValue(sp, VehicleSeat.None, null);
            p.Task.ClearAllImmediately();
            if (RageCoopBridge.SvPosProp != null)
            {
                Vector3 syncPos = (Vector3)RageCoopBridge.SvPosProp.GetValue(sp, null);
                if (syncPos.LengthSquared() > 1f)
                {
                    p.PositionNoOffset = syncPos;
                }
            }
            Function.Call(Hash.RESET_ENTITY_ALPHA, p.Handle);
            Function.Call(Hash.SET_ENTITY_VISIBLE, p.Handle, true, false);
        }

        private static void TryRecoverUnseatedRemoteDriver(SyncedPed sp, Ped p)
        {
            if (p.IsDead || p.IsInVehicle() || RageCoopBridge.SpCurrentVehProp == null) return;
            try
            {
                SyncedVehicle targetSv = RageCoopBridge.SpCurrentVehProp.GetValue(sp, null) as SyncedVehicle;
                Vehicle targetVeh = targetSv?.MainVehicle;
                if (targetVeh == null || !targetVeh.Exists()) return;
                Vector3 syncPos = RageCoopBridge.SvPosProp != null
                    ? (Vector3)RageCoopBridge.SvPosProp.GetValue(sp, null)
                    : targetVeh.Position;
                float distToVeh = syncPos.LengthSquared() > 1f ? targetVeh.Position.DistanceTo(syncPos) : 0f;
                if (!NpcAnimCatalog.ShouldRecoverUnseatedRemoteNpc(false, true, distToVeh, targetVeh.Speed))
                {
                    RageCoopBridge.SpCurrentVehProp.SetValue(sp, null, null);
                    if (RageCoopBridge.SpSeatProp != null) RageCoopBridge.SpSeatProp.SetValue(sp, VehicleSeat.None, null);
                    return;
                }
                int seat = -1;
                if (RageCoopBridge.SpSeatProp != null)
                {
                    object seatObj = RageCoopBridge.SpSeatProp.GetValue(sp, null);
                    if (seatObj != null) seat = Convert.ToInt32(seatObj);
                }
                if (seat < -1 || seat > 14) seat = -1;
                if (Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, targetVeh.Handle, seat, false))
                {
                    Function.Call(Hash.SET_PED_INTO_VEHICLE, p.Handle, targetVeh.Handle, seat);
                    Function.Call(Hash.RESET_ENTITY_ALPHA, p.Handle);
                    Function.Call(Hash.SET_ENTITY_VISIBLE, p.Handle, true, false);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.TryRecoverUnseatedRemoteDriver", ex); }
        }

        private static void ApplyVehicleSeatOnPartner(SyncedPed sp, Ped p, int vehSyncId, int seat)
        {
            if (vehSyncId == 0 || RageCoopBridge.VehsByIdField == null) return;
            try
            {
                Dictionary<int, SyncedVehicle> dv = RageCoopBridge.VehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv == null || !dv.TryGetValue(vehSyncId, out SyncedVehicle targetSv) || targetSv == null) return;
                Vehicle targetVeh = targetSv.MainVehicle;
                if (targetVeh == null || !targetVeh.Exists()) return;

                if (p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Handle == targetVeh.Handle)
                    return;

                if (RageCoopBridge.SpCurrentVehProp != null) RageCoopBridge.SpCurrentVehProp.SetValue(sp, targetSv, null);
                if (RageCoopBridge.SpSeatProp != null) RageCoopBridge.SpSeatProp.SetValue(sp, (VehicleSeat)seat, null);
                if (Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, targetVeh.Handle, seat, false))
                {
                    Function.Call(Hash.SET_PED_INTO_VEHICLE, p.Handle, targetVeh.Handle, seat);
                    Function.Call(Hash.RESET_ENTITY_ALPHA, p.Handle);
                    Function.Call(Hash.SET_ENTITY_VISIBLE, p.Handle, true, false);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.ApplyVehicleSeatOnPartner", ex); }
        }

        private void StabilizeSlidingRemoteNpc(SyncedPed sp, Ped p, DateTime now)
        {
            if (p.IsDead || p.IsRagdoll || p.IsInVehicle() || p.IsWalking || p.IsRunning || p.IsSprinting) return;
            Vector3 vel = p.Velocity;
            float horizSpd = (float)Math.Sqrt(vel.X * vel.X + vel.Y * vel.Y);
            if (horizSpd < 0.55f || horizSpd > 8.0f) return;
            if (Function.Call<bool>(Hash.IS_PED_USING_ANY_SCENARIO, p.Handle)) return;

            float blend = Math.Min(2.2f, Math.Max(1.0f, horizSpd / 1.4f));
            Function.Call(Hash.SET_PED_DESIRED_MOVE_BLEND_RATIO, p.Handle, blend);

            if (_partnerLastWalkTaskAt.TryGetValue(sp.ID, out DateTime lastAt) && (now - lastAt).TotalMilliseconds < 450.0)
                return;
            if (RageCoopBridge.SvPosProp == null) return;

            try
            {
                Vector3 syncPos = (Vector3)RageCoopBridge.SvPosProp.GetValue(sp, null);
                if (syncPos.LengthSquared() <= 1f) return;
                Vector3 target = syncPos + new Vector3(vel.X * 0.5f, vel.Y * 0.5f, 0f);
                Function.Call(Hash.TASK_GO_STRAIGHT_TO_COORD, p.Handle, target.X, target.Y, target.Z, blend, 700, p.Heading, 0.0f);
                _partnerLastWalkTaskAt[sp.ID] = now;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.StabilizeSlidingRemoteNpc", ex); }
        }

        private int EmitHostTrackedUpdate(
            int pedSyncId,
            NpcAnimState detected,
            bool hasPrev,
            HostTrackedNpc prev,
            DateTime now,
            Action<string> sendRelay,
            int sentThisTick)
        {
            if (detected.Kind == NpcAnimKind.None)
            {
                if (hasPrev && sentThisTick < NpcAnimCatalog.MaxPacketsPerScan)
                {
                    _hostTracked.Remove(pedSyncId);
                    sendRelay(NpcAnimCatalog.EncodeRelayPayload(NpcAnimState.Clear(pedSyncId)));
                    sentThisTick++;
                }
                return sentThisTick;
            }

            bool changed = !hasPrev || !prev.State.Equals(detected);
            double hbMs = detected.Kind == NpcAnimKind.StoryAnim
                ? NpcAnimCatalog.HostStoryPhaseHeartbeatMs
                : NpcAnimCatalog.HostHeartbeatIntervalMs;
            bool heartbeat = hasPrev && (now - prev.LastSentAt).TotalMilliseconds >= hbMs;
            if ((changed || heartbeat) && sentThisTick < NpcAnimCatalog.MaxPacketsPerScan)
            {
                _hostTracked[pedSyncId] = new HostTrackedNpc { State = detected, LastSentAt = now };
                sendRelay(NpcAnimCatalog.EncodeRelayPayload(detected));
                sentThisTick++;
            }
            return sentThisTick;
        }

        private NpcAnimState DetectHostPlayerAnimState(int pedSyncId, Ped me, HostTrackedNpc prev)
        {
            bool inMocap = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) || Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE);
            if (!NpcAnimCatalog.ShouldSyncHostPlayerStoryAnim(me.IsInVehicle(), me.IsDead, me.IsRagdoll, inMocap))
                return NpcAnimState.Clear(pedSyncId);

            int h = me.Handle;
            if (prev != null && prev.State.Kind == NpcAnimKind.StoryAnim &&
                StoryAnimIndex.TryGet(prev.State.IndexA, prev.State.IndexB, out string prevDict, out string prevClip) &&
                Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, h, prevDict, prevClip, 3))
            {
                float phase = Function.Call<float>(Hash.GET_ENTITY_ANIM_CURRENT_TIME, h, prevDict, prevClip);
                return NpcAnimState.Story(pedSyncId, prev.State.IndexA, prev.State.IndexB, StoryAnimIndex.QuantizePhase(phase));
            }

            if (TryDetectLoadedStoryAnim(pedSyncId, h, out NpcAnimState story))
                return story;

            if (_loadedGroupIndices.Count > 0)
            {
                for (int i = 0; i < _loadedGroupIndices.Count; i++)
                {
                    int gIdx = _loadedGroupIndices[i];
                    ScriptedAnimGroup g = NpcAnimCatalog.AllAnimGroups[gIdx];
                    for (int c = 0; c < g.Clips.Length; c++)
                    {
                        if (Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, h, g.Dict, g.Clips[c], 3))
                            return NpcAnimState.Scripted(pedSyncId, gIdx, c);
                    }
                }
            }

            if (Function.Call<bool>(Hash.IS_PED_USING_ANY_SCENARIO, h))
            {
                string[] scens = NpcAnimCatalog.AllScenarios;
                for (int i = 0; i < scens.Length; i++)
                {
                    if (Function.Call<bool>(Hash.IS_PED_USING_SCENARIO, h, scens[i]))
                        return NpcAnimState.Scenario(pedSyncId, i);
                }
            }

            return NpcAnimState.Clear(pedSyncId);
        }

        private NpcAnimState DetectHostNpcState(int pedSyncId, Ped p, HostTrackedNpc prev)
        {
            if (p.IsDead || p.IsRagdoll) return NpcAnimState.Clear(pedSyncId);

            int h = p.Handle;
            bool isMission = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, h);
            if (p.IsInVehicle())
            {
                if (isMission)
                {
                    SyncedVehicle sv = RageCoopBridge.LookupSyncedVehicle(p.CurrentVehicle);
                    int seat = (int)p.SeatIndex;
                    if (sv != null && sv.ID != 0 && seat >= -1 && seat <= 14)
                        return NpcAnimState.Seat(pedSyncId, sv.ID, seat);
                }
                return NpcAnimState.Clear(pedSyncId);
            }

            // O(1) fast path: keep tracking an active StoryAnim without rescanning loaded dicts.
            if (prev != null && prev.State.Kind == NpcAnimKind.StoryAnim &&
                StoryAnimIndex.TryGet(prev.State.IndexA, prev.State.IndexB, out string prevDict, out string prevClip) &&
                Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, h, prevDict, prevClip, 3))
            {
                float phase = Function.Call<float>(Hash.GET_ENTITY_ANIM_CURRENT_TIME, h, prevDict, prevClip);
                return NpcAnimState.Story(pedSyncId, prev.State.IndexA, prev.State.IndexB, StoryAnimIndex.QuantizePhase(phase));
            }

            // For mission peds, check universal Story Mode scripted/synchronized scenes BEFORE generic scenarios.
            if (isMission && TryDetectLoadedStoryAnim(pedSyncId, h, out NpcAnimState missionStory))
                return missionStory;

            if (Function.Call<bool>(Hash.IS_PED_USING_ANY_SCENARIO, h))
            {
                string[] scens = NpcAnimCatalog.AllScenarios;
                for (int i = 0; i < scens.Length; i++)
                {
                    if (Function.Call<bool>(Hash.IS_PED_USING_SCENARIO, h, scens[i]))
                        return NpcAnimState.Scenario(pedSyncId, i);
                }
            }

            if (!isMission && TryDetectLoadedStoryAnim(pedSyncId, h, out NpcAnimState ambientStory))
                return ambientStory;

            if (_loadedGroupIndices.Count > 0)
            {
                for (int i = 0; i < _loadedGroupIndices.Count; i++)
                {
                    int gIdx = _loadedGroupIndices[i];
                    ScriptedAnimGroup g = NpcAnimCatalog.AllAnimGroups[gIdx];
                    for (int c = 0; c < g.Clips.Length; c++)
                    {
                        if (Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, h, g.Dict, g.Clips[c], 3))
                            return NpcAnimState.Scripted(pedSyncId, gIdx, c);
                    }
                }
            }

            if (Function.Call<bool>(Hash.IS_PED_FLEEING, h) && p.Velocity.LengthSquared() < 0.25f)
            {
                return NpcAnimState.Behavior(pedSyncId, NpcBehaviorCode.Cower);
            }
            if (Function.Call<bool>(Hash.GET_PED_STEALTH_MOVEMENT, h))
            {
                return NpcAnimState.Behavior(pedSyncId, NpcBehaviorCode.Stealth);
            }

            return NpcAnimState.Clear(pedSyncId);
        }

        private bool TryDetectLoadedStoryAnim(int pedSyncId, int pedHandle, out NpcAnimState state)
        {
            state = default;
            if (_loadedStoryDicts.Count == 0) return false;
            StoryAnimDictEntry[] all = StoryAnimIndex.Dicts;
            for (int i = 0; i < _loadedStoryDicts.Count; i++)
            {
                int dictIdx = _loadedStoryDicts[i];
                if (dictIdx < 0 || dictIdx >= all.Length) continue;
                StoryAnimDictEntry entry = all[dictIdx];
                string[] clips = entry.Clips;
                for (int c = 0; c < clips.Length; c++)
                {
                    if (Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, pedHandle, entry.Dict, clips[c], 3))
                    {
                        float phase = Function.Call<float>(Hash.GET_ENTITY_ANIM_CURRENT_TIME, pedHandle, entry.Dict, clips[c]);
                        state = NpcAnimState.Story(pedSyncId, dictIdx, c, StoryAnimIndex.QuantizePhase(phase));
                        return true;
                    }
                }
            }
            return false;
        }

        private void RefreshLoadedStoryDicts()
        {
            StoryAnimDictEntry[] all = StoryAnimIndex.Dicts;
            int total = all.Length;
            if (total == 0) return;
            int missionCount = StoryAnimIndex.MissionPriorityCount;

            // 1. Re-verify currently loaded dicts and prune any that GTA V streamed out.
            for (int i = _loadedStoryDicts.Count - 1; i >= 0; i--)
            {
                int idx = _loadedStoryDicts[i];
                if (idx < 0 || idx >= total || !Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, all[idx].Dict))
                {
                    _loadedStoryDicts.RemoveAt(i);
                    _loadedStoryDictSet.Remove(idx);
                }
            }

            // 2. Sweep miss*/rcm* mission dicts rapidly (~0.5s full cycle).
            if (missionCount > 0)
            {
                int batch = Math.Min(MissionDictSweepBatch, missionCount);
                for (int i = 0; i < batch; i++)
                {
                    int idx = _missionSweepCursor;
                    _missionSweepCursor = (_missionSweepCursor + 1) % missionCount;
                    if (!_loadedStoryDictSet.Contains(idx) && Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, all[idx].Dict))
                    {
                        _loadedStoryDictSet.Add(idx);
                        _loadedStoryDicts.Insert(0, idx);
                    }
                }
            }

            // 3. Sweep remaining Story Mode world/timetable/ambient dicts (~2.3s full cycle).
            int ambientCount = total - missionCount;
            if (ambientCount > 0)
            {
                int batch = Math.Min(AmbientDictSweepBatch, ambientCount);
                for (int i = 0; i < batch; i++)
                {
                    int idx = missionCount + _ambientSweepCursor;
                    _ambientSweepCursor = (_ambientSweepCursor + 1) % ambientCount;
                    if (!_loadedStoryDictSet.Contains(idx) && Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, all[idx].Dict))
                    {
                        _loadedStoryDictSet.Add(idx);
                        _loadedStoryDicts.Add(idx);
                    }
                }
            }
        }

        private void RefreshLoadedAnimGroups()
        {
            _loadedGroupIndices.Clear();
            ScriptedAnimGroup[] groups = NpcAnimCatalog.AllAnimGroups;
            for (int i = 0; i < groups.Length; i++)
            {
                if (Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, groups[i].Dict))
                {
                    _loadedGroupIndices.Add(i);
                }
            }
        }

        private static void SyncAnchoredPose(SyncedPed sp, Ped p, bool tight)
        {
            if (RageCoopBridge.SvPosProp != null)
            {
                try
                {
                    Vector3 syncPos = (Vector3)RageCoopBridge.SvPosProp.GetValue(sp, null);
                    if (syncPos.LengthSquared() > 1f)
                    {
                        float dist = p.Position.DistanceTo(syncPos);
                        if (tight)
                        {
                            if (dist >= 3.0f) p.PositionNoOffset = syncPos;
                            else if (dist > 0.15f) p.PositionNoOffset = Vector3.Lerp(p.Position, syncPos, 0.35f);
                        }
                        else if (dist > 1.8f)
                        {
                            p.PositionNoOffset = syncPos;
                        }
                    }
                }
                catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.SyncAnchoredPos", ex); }
            }
            if (RageCoopBridge.SpHeadingProp != null)
            {
                try
                {
                    float hdg = Convert.ToSingle(RageCoopBridge.SpHeadingProp.GetValue(sp, null));
                    p.Heading = PedLocomotionPolicy.LerpHeading(p.Heading, hdg);
                }
                catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.SyncAnchoredHdg", ex); }
            }
        }

        private static Dictionary<int, SyncedPed> ReadPedsDict()
        {
            if (RageCoopBridge.PedsByIdField == null) return null;
            try { return RageCoopBridge.PedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>; }
            catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.ReadPedsDict", ex); return null; }
        }

        private static bool IsSyncedPlayer(SyncedPed sp)
        {
            if (RageCoopBridge.SpIsPlayerProp == null) return false;
            try { return (bool)RageCoopBridge.SpIsPlayerProp.GetValue(sp, null); }
            catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.IsSyncedPlayer", ex); return false; }
        }

        private static int ReadSyncHealth(SyncedPed sp, Ped p)
        {
            if (RageCoopBridge.SpHealthProp == null) return p.Health;
            try { return Convert.ToInt32(RageCoopBridge.SpHealthProp.GetValue(sp, null)); }
            catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.ReadSyncHealth", ex); return p.Health; }
        }

        private static float ReadSyncVelSq(SyncedPed sp)
        {
            if (RageCoopBridge.SvVelProp == null) return 0f;
            try { return ((Vector3)RageCoopBridge.SvVelProp.GetValue(sp, null)).LengthSquared(); }
            catch (Exception ex) { CoopLog.WarnThrottled("NpcAnimationSync.ReadSyncVelSq", ex); return 0f; }
        }

        private void EvictOldestPartnerEntry()
        {
            int oldestId = 0;
            DateTime oldestAt = DateTime.MaxValue;
            foreach (KeyValuePair<int, PartnerTrackedNpc> kv in _partnerActive)
            {
                if (kv.Value.ReceivedAt < oldestAt)
                {
                    oldestAt = kv.Value.ReceivedAt;
                    oldestId = kv.Key;
                }
            }
            if (oldestId != 0) _partnerActive.Remove(oldestId);
        }
    }
}
