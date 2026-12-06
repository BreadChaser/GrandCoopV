using System;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Syncs Host -> Partner Story Mode screen effects (ANIMPOSTFX + drunk cam shake),
    // airborne mission participation (drug skyfall & parachute jumps), and optional
    // one-button Partner join-in for nearby Host activities (yoga, drinking, smoking, emotes).
    internal sealed class ScreenEffectAndParticipantSync
    {
        private DateTime _lastHostScan = DateTime.MinValue;
        private DateTime _lastFxSend = DateTime.MinValue;
        private DateTime _lastActSend = DateTime.MinValue;
        private ulong _lastSentFxMask = 0UL;
        private ParticipantActivityMode _lastSentActMode = ParticipantActivityMode.None;

        // Partner screen-effect state
        private ulong _appliedFxMask = 0UL;
        private bool _appliedDrunkShake = false;
        private bool _partnerScubaActive = false;
        private DateTime _lastFxReceivedAt = DateTime.MinValue;
        private DateTime _lastFxVerifyAt = DateTime.MinValue;

        // Partner airborne participant state
        private ParticipantActivityState _hostAct = default;
        private DateTime _lastActReceivedAt = DateTime.MinValue;
        private DateTime _lastSkyfallSnapAt = DateTime.MinValue;
        private DateTime _lastSkydiveTaskAt = DateTime.MinValue;
        private bool _skyfallProtected = false;
        private DateTime _skyfallProtectUntil = DateTime.MinValue;

        // Partner optional join-in activity state
        private bool _joinedActivity = false;
        private bool _joinedIsScenario = false;
        private string _joinedDict = "";
        private string _joinedClip = "";
        private DateTime _joinedAppliedAt = DateTime.MinValue;

        public bool IsSkyfallProtected => _skyfallProtected;
        public bool HasHostDrugSkyfallFx => ScreenEffectCatalog.HasDrugSkyfallEffect(_lastSentFxMask);

        public void Clear(Ped localPed, bool allowClearInvincible)
        {
            _lastHostScan = DateTime.MinValue;
            _lastFxSend = DateTime.MinValue;
            _lastActSend = DateTime.MinValue;
            _lastSentFxMask = 0UL;
            _lastSentActMode = ParticipantActivityMode.None;
            _hostAct = default;
            _lastActReceivedAt = DateTime.MinValue;
            _lastSkyfallSnapAt = DateTime.MinValue;
            _lastSkydiveTaskAt = DateTime.MinValue;

            StopAllSyncedEffects();
            ExitJoinedActivity(localPed);
            if (_partnerScubaActive)
            {
                _partnerScubaActive = false;
                if (localPed != null && localPed.Exists())
                {
                    Function.Call(Hash.SET_ENABLE_SCUBA, localPed.Handle, false);
                    Function.Call(Hash.SET_PED_MAX_TIME_UNDERWATER, localPed.Handle, 15.0f);
                    Function.Call(Hash.SET_PED_DIES_IN_WATER, localPed.Handle, true);
                }
            }

            if (_skyfallProtected)
            {
                _skyfallProtected = false;
                _skyfallProtectUntil = DateTime.MinValue;
                if (allowClearInvincible && localPed != null && localPed.Exists())
                {
                    localPed.IsInvincible = false;
                }
            }
        }

        // ============================================================
        // HOST: SCAN SCREEN EFFECTS & AIRBORNE MISSION ACTIVITY
        // ============================================================
        public void TickHost(Ped me, DateTime now, Action<string> sendRelayPayload)
        {
            if (me == null || !me.Exists() || sendRelayPayload == null) return;
            if ((now - _lastHostScan).TotalMilliseconds < 250.0) return;
            _lastHostScan = now;

            // 1. Scan active Story Mode ANIMPOSTFX screen effects
            ulong mask = 0UL;
            ScreenEffectEntry[] effects = ScreenEffectCatalog.Effects;
            for (int i = 0; i < effects.Length && i < 64; i++)
            {
                if (Function.Call<bool>(Hash.ANIMPOSTFX_IS_RUNNING, effects[i].Name))
                {
                    mask |= (1UL << i);
                }
            }

            bool fxChanged = mask != _lastSentFxMask;
            bool fxHeartbeat = mask != 0UL && (now - _lastFxSend).TotalMilliseconds >= 3500.0;
            if (fxChanged || fxHeartbeat)
            {
                _lastSentFxMask = mask;
                _lastFxSend = now;
                sendRelayPayload(ScreenEffectCatalog.EncodeMaskPayload(mask));
            }

            // 2. Classify Host airborne mission activity (drug skyfall / parachute jump)
            bool inVeh = me.IsInVehicle();
            float hAbove = inVeh ? 0f : Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle);
            int chuteState = inVeh ? -1 : Function.Call<int>(Hash.GET_PED_PARACHUTE_STATE, me.Handle);
            bool paraFreeFall = !inVeh && Function.Call<bool>(Hash.IS_PED_IN_PARACHUTE_FREE_FALL, me.Handle);
            bool isFalling = !inVeh && me.IsFalling;
            bool hasDrugSkyfallFx = ScreenEffectCatalog.HasDrugSkyfallEffect(mask);

            ParticipantActivityMode mode = CoopParticipantPolicy.ClassifyHostAirborneActivity(
                inVeh, hAbove, chuteState, paraFreeFall, isFalling, hasDrugSkyfallFx);

            bool actChanged = mode != _lastSentActMode;
            bool actHeartbeat = mode != ParticipantActivityMode.None && (now - _lastActSend).TotalMilliseconds >= 400.0;
            if (actChanged || actHeartbeat)
            {
                _lastSentActMode = mode;
                _lastActSend = now;
                Vector3 pos = me.Position;
                Vector3 vel = me.Velocity;
                var state = new ParticipantActivityState(mode, pos.X, pos.Y, pos.Z, vel.Z);
                sendRelayPayload(CoopParticipantPolicy.EncodePayload(state));
            }
        }

        // ============================================================
        // PARTNER: RECEIVE PACKETS FROM HOST
        // ============================================================
        public void HandleRelayPacket(string dict, string clip, bool fromHost)
        {
            if (!fromHost) return;

            if (ScreenEffectCatalog.TryParseMask(dict, clip, out ulong nextMask))
            {
                ApplyPartnerFxMask(nextMask);
                _lastFxReceivedAt = DateTime.UtcNow;
                return;
            }

            if (CoopParticipantPolicy.TryParse(dict, clip, out ParticipantActivityState act))
            {
                _hostAct = act;
                _lastActReceivedAt = DateTime.UtcNow;
            }
        }

        // ============================================================
        // PARTNER: TICK SCREEN EFFECTS, SKYFALL PARTICIPANT, & JOIN-IN
        // ============================================================
        public void TickPartner(
            Ped me,
            DateTime now,
            int hostPlayerId,
            Ped hostPed,
            Vector3 lastSeenHostPos,
            MeleeSwingSync animSync,
            bool blockedByUiOrCutscene,
            bool externalInvincibleActive,
            bool independentRace = false,
            bool hostInMission = false)
        {
            if (me == null || !me.Exists()) return;

            // Safety auto-clear if Host stopped sending FX heartbeats (disconnect / role switch)
            if (_appliedFxMask != 0UL && (now - _lastFxReceivedAt).TotalSeconds >= 6.5)
            {
                StopAllSyncedEffects();
            }
            else if (_appliedFxMask != 0UL && !blockedByUiOrCutscene && (now - _lastFxVerifyAt).TotalMilliseconds >= 1200.0)
            {
                _lastFxVerifyAt = now;
                EnsureLoopedEffectsRunning(_appliedFxMask);
            }

            TickPartnerAirborneParticipation(me, now, hostPed, blockedByUiOrCutscene || independentRace, externalInvincibleActive);
            TickPartnerMissionScuba(me, hostPed, hostInMission && !blockedByUiOrCutscene);
            TickPartnerJoinableActivity(me, now, hostPlayerId, hostPed, lastSeenHostPos, animSync, blockedByUiOrCutscene);
        }

        private void TickPartnerMissionScuba(Ped me, Ped hostPed, bool allowScuba)
        {
            bool hostUnderwater = hostPed != null && hostPed.Exists() &&
                Function.Call<bool>(Hash.IS_PED_SWIMMING_UNDER_WATER, hostPed.Handle);
            bool partnerSwim = Function.Call<bool>(Hash.IS_PED_SWIMMING, me.Handle);
            bool partnerUnderwater = Function.Call<bool>(Hash.IS_PED_SWIMMING_UNDER_WATER, me.Handle);
            bool wantScuba = CoopParticipantPolicy.ShouldEnablePartnerMissionScuba(
                allowScuba, partnerSwim, partnerUnderwater, hostUnderwater);

            if (wantScuba)
            {
                Function.Call(Hash.SET_ENABLE_SCUBA, me.Handle, true);
                Function.Call(Hash.SET_PED_MAX_TIME_UNDERWATER, me.Handle, 600.0f);
                Function.Call(Hash.SET_PED_DIES_IN_WATER, me.Handle, false);
                if (!_partnerScubaActive)
                {
                    _partnerScubaActive = true;
                    Notification.PostTicker("~b~Co-op Gear:~w~ Scuba gear equipped for underwater mission!", false, false);
                }
            }
            else if (_partnerScubaActive)
            {
                _partnerScubaActive = false;
                Function.Call(Hash.SET_ENABLE_SCUBA, me.Handle, false);
                Function.Call(Hash.SET_PED_MAX_TIME_UNDERWATER, me.Handle, 15.0f);
                Function.Call(Hash.SET_PED_DIES_IN_WATER, me.Handle, true);
            }
        }

        private void ApplyPartnerFxMask(ulong nextMask)
        {
            ScreenEffectCatalog.ComputeTransitions(_appliedFxMask, nextMask, out ulong toStart, out ulong toStop);
            ScreenEffectEntry[] effects = ScreenEffectCatalog.Effects;

            for (int i = 0; i < effects.Length && i < 64; i++)
            {
                ulong bit = 1UL << i;
                if ((toStop & bit) != 0UL)
                {
                    Function.Call(Hash.ANIMPOSTFX_STOP, effects[i].Name);
                }
                else if ((toStart & bit) != 0UL)
                {
                    Function.Call(Hash.ANIMPOSTFX_PLAY, effects[i].Name, 0, effects[i].Looped);
                }
            }

            _appliedFxMask = nextMask & ScreenEffectCatalog.ValidMask;
            EnsureLoopedEffectsRunning(_appliedFxMask);

            bool wantDrunk = ScreenEffectCatalog.ShouldApplyDrunkShake(_appliedFxMask);
            if (wantDrunk && !_appliedDrunkShake)
            {
                Function.Call(Hash.SHAKE_GAMEPLAY_CAM, "DRUNK_SHAKE", 0.55f);
                _appliedDrunkShake = true;
            }
            else if (!wantDrunk && _appliedDrunkShake)
            {
                Function.Call(Hash.STOP_GAMEPLAY_CAM_SHAKING, false);
                _appliedDrunkShake = false;
            }
        }

        private static void EnsureLoopedEffectsRunning(ulong desiredMask)
        {
            ulong wantedLooped = desiredMask & ScreenEffectCatalog.ValidMask & ScreenEffectCatalog.LoopedMask;
            if (wantedLooped == 0UL) return;

            ScreenEffectEntry[] effects = ScreenEffectCatalog.Effects;
            ulong runningMask = 0UL;
            for (int i = 0; i < effects.Length && i < 64; i++)
            {
                ulong bit = 1UL << i;
                if ((wantedLooped & bit) == 0UL) continue;
                if (Function.Call<bool>(Hash.ANIMPOSTFX_IS_RUNNING, effects[i].Name))
                {
                    runningMask |= bit;
                }
            }

            ulong missing = ScreenEffectCatalog.ComputeMissingLooped(desiredMask, runningMask);
            if (missing == 0UL) return;

            for (int i = 0; i < effects.Length && i < 64; i++)
            {
                if ((missing & (1UL << i)) != 0UL)
                {
                    Function.Call(Hash.ANIMPOSTFX_PLAY, effects[i].Name, 0, true);
                }
            }
        }

        private void StopAllSyncedEffects()
        {
            if (_appliedFxMask != 0UL)
            {
                ScreenEffectEntry[] effects = ScreenEffectCatalog.Effects;
                for (int i = 0; i < effects.Length && i < 64; i++)
                {
                    if ((_appliedFxMask & (1UL << i)) != 0UL)
                    {
                        Function.Call(Hash.ANIMPOSTFX_STOP, effects[i].Name);
                    }
                }
                _appliedFxMask = 0UL;
            }
            if (_appliedDrunkShake)
            {
                Function.Call(Hash.STOP_GAMEPLAY_CAM_SHAKING, false);
                _appliedDrunkShake = false;
            }
        }

        private void TickPartnerAirborneParticipation(
            Ped me,
            DateTime now,
            Ped hostPed,
            bool blockedByUiOrCutscene,
            bool externalInvincibleActive)
        {
            bool active = _hostAct.Mode != ParticipantActivityMode.None &&
                          (now - _lastActReceivedAt).TotalSeconds < 3.5;

            if (!active || me.IsDead || blockedByUiOrCutscene)
            {
                ReleaseSkyfallProtectionIfReady(me, now, externalInvincibleActive);
                return;
            }

            Vector3 hostPos = (hostPed != null && hostPed.Exists() && hostPed.Position.LengthSquared() > 1f)
                ? hostPed.Position
                : new Vector3(_hostAct.HostX, _hostAct.HostY, _hostAct.HostZ);
            if (hostPos.LengthSquared() <= 1f) return;

            float hostH = (hostPed != null && hostPed.Exists())
                ? Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, hostPed.Handle)
                : Math.Max(0f, hostPos.Z - 30f);
            float myH = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle);
            float dist = me.Position.DistanceTo(hostPos);

            if (_hostAct.Mode == ParticipantActivityMode.DrugSkyfall)
            {
                // Hold fall-damage safety for the whole drug skyfall + 2.5s landing buffer
                me.IsInvincible = true;
                _skyfallProtected = true;
                _skyfallProtectUntil = now.AddSeconds(2.5);

                if (CoopParticipantPolicy.ShouldSnapPartnerIntoSkyfall(_hostAct.Mode, dist, hostH, myH, me.IsInVehicle()) &&
                    (now - _lastSkyfallSnapAt).TotalSeconds >= 2.5)
                {
                    _lastSkyfallSnapAt = now;
                    Vector3 sidePos = hostPos + new Vector3(3.5f, -3.5f, 1.5f);
                    Function.Call(Hash.REQUEST_COLLISION_AT_COORD, sidePos.X, sidePos.Y, sidePos.Z);
                    me.Task.ClearAllImmediately();
                    me.PositionNoOffset = sidePos;
                    Function.Call(Hash.TASK_SKY_DIVE, me.Handle, true);
                    _lastSkydiveTaskAt = now;
                    return;
                }

                if (!me.IsInVehicle() && myH > 5.0f)
                {
                    bool inFreeFall = Function.Call<bool>(Hash.IS_PED_IN_PARACHUTE_FREE_FALL, me.Handle);
                    if (!inFreeFall && (now - _lastSkydiveTaskAt).TotalMilliseconds >= 1200.0)
                    {
                        Function.Call(Hash.TASK_SKY_DIVE, me.Handle, true);
                        _lastSkydiveTaskAt = now;
                    }

                    Vector3 v = me.Velocity;
                    float targetVz = CoopParticipantPolicy.ComputeDrugSkyfallVerticalVelocity(
                        v.Z, _hostAct.HostVelZ, me.Position.Z, hostPos.Z);
                    me.Velocity = new Vector3(v.X, v.Y, targetVz);
                }
                return;
            }

            // Real parachute freefall / canopy jump: make sure Partner has a parachute and joins in the air!
            if (_hostAct.Mode == ParticipantActivityMode.ParachuteFreefall ||
                _hostAct.Mode == ParticipantActivityMode.ParachuteCanopy)
            {
                uint chuteHash = unchecked((uint)WeaponHash.Parachute);
                if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, me.Handle, chuteHash, false))
                {
                    Function.Call(Hash.GIVE_WEAPON_TO_PED, me.Handle, chuteHash, 1, false, false);
                }

                if (CoopParticipantPolicy.ShouldSnapPartnerIntoSkyfall(_hostAct.Mode, dist, hostH, myH, me.IsInVehicle()) &&
                    (now - _lastSkyfallSnapAt).TotalSeconds >= 4.0)
                {
                    _lastSkyfallSnapAt = now;
                    Vector3 sidePos = hostPos + new Vector3(4.5f, -4.5f, 2.5f);
                    Function.Call(Hash.REQUEST_COLLISION_AT_COORD, sidePos.X, sidePos.Y, sidePos.Z);
                    me.Task.ClearAllImmediately();
                    me.PositionNoOffset = sidePos;
                    Function.Call(Hash.TASK_SKY_DIVE, me.Handle, true);
                    _lastSkydiveTaskAt = now;
                }
            }

            ReleaseSkyfallProtectionIfReady(me, now, externalInvincibleActive);
        }

        private void ReleaseSkyfallProtectionIfReady(Ped me, DateTime now, bool externalInvincibleActive)
        {
            if (!_skyfallProtected) return;
            float myH = (!me.IsInVehicle()) ? Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle) : 0f;
            if (myH > 2.5f && me.IsFalling)
            {
                _skyfallProtectUntil = now.AddSeconds(1.5);
                return;
            }
            if (now >= _skyfallProtectUntil)
            {
                _skyfallProtected = false;
                _skyfallProtectUntil = DateTime.MinValue;
                if (!externalInvincibleActive)
                {
                    me.IsInvincible = false;
                }
            }
        }

        private void TickPartnerJoinableActivity(
            Ped me,
            DateTime now,
            int hostPlayerId,
            Ped hostPed,
            Vector3 lastSeenHostPos,
            MeleeSwingSync animSync,
            bool blockedByUiOrCutscene)
        {
            bool canJoin = !blockedByUiOrCutscene && !me.IsDead && !me.IsInVehicle() &&
                           !me.IsRagdoll && !me.IsFalling && !me.IsInCombat &&
                           !Game.IsControlPressed(Control.Aim) && !Game.IsControlPressed(Control.Attack);

            bool isScenario = false;
            string dict = null;
            string clip = null;
            int playFlags = 0;
            bool hostHasJoinable = canJoin && hostPlayerId != 0 && animSync != null &&
                                   animSync.TryGetRemoteJoinableActivity(
                                       hostPlayerId,
                                       out isScenario,
                                       out dict,
                                       out clip,
                                       out playFlags);

            if (hostHasJoinable)
            {
                Vector3 hostPos = (hostPed != null && hostPed.Exists() && hostPed.Position.LengthSquared() > 1f)
                    ? hostPed.Position
                    : lastSeenHostPos;
                if (hostPos.LengthSquared() <= 1f || me.Position.DistanceTo(hostPos) > 10.5f)
                {
                    hostHasJoinable = false;
                }
            }

            if (_joinedActivity)
            {
                float moveUd = Function.Call<float>(Hash.GET_CONTROL_NORMAL, 0, (int)Control.MoveUpDown);
                float moveLr = Function.Call<float>(Hash.GET_CONTROL_NORMAL, 0, (int)Control.MoveLeftRight);
                bool playerBrokeOut = !canJoin || !hostHasJoinable ||
                                      Game.IsControlJustPressed(Control.Context) ||
                                      Game.IsControlJustPressed(Control.Jump) ||
                                      Math.Abs(moveUd) > 0.35f ||
                                      Math.Abs(moveLr) > 0.35f;
                if (playerBrokeOut)
                {
                    ExitJoinedActivity(me);
                    return;
                }

                // Follow Host pose transitions smoothly (e.g. Yoga a1_pose -> a2_pose -> a3_pose!)
                bool changed = isScenario != _joinedIsScenario ||
                               !string.Equals(dict, _joinedDict, StringComparison.OrdinalIgnoreCase) ||
                               !string.Equals(clip, _joinedClip, StringComparison.OrdinalIgnoreCase);

                if (changed || (now - _joinedAppliedAt).TotalMilliseconds >= 500.0)
                {
                    if (isScenario)
                    {
                        if (changed || !Function.Call<bool>(Hash.IS_PED_USING_SCENARIO, me.Handle, clip))
                        {
                            me.Task.ClearAll();
                            Function.Call(Hash.TASK_START_SCENARIO_IN_PLACE, me.Handle, clip, 0, true);
                            _joinedIsScenario = true;
                            _joinedDict = dict;
                            _joinedClip = clip;
                            _joinedAppliedAt = now;
                        }
                    }
                    else
                    {
                        Function.Call(Hash.REQUEST_ANIM_DICT, dict);
                        if (Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, dict) &&
                            (changed || !Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, me.Handle, dict, clip, 3)))
                        {
                            if ((playFlags & 16) == 0) me.Task.ClearAll();
                            Function.Call(Hash.TASK_PLAY_ANIM, me.Handle, dict, clip, 4.0f, -4.0f, -1, playFlags, 0f, false, false, false);
                            _joinedIsScenario = false;
                            _joinedDict = dict;
                            _joinedClip = clip;
                            _joinedAppliedAt = now;
                        }
                    }
                }
                return;
            }

            if (!hostHasJoinable) return;

            ShowOneFrameHelpText("Press ~INPUT_CONTEXT~ to join in");
            if (Game.IsControlJustPressed(Control.Context))
            {
                _joinedActivity = true;
                _joinedIsScenario = !isScenario; // force immediate start on next line
                _joinedDict = "";
                _joinedClip = "";
                _joinedAppliedAt = DateTime.MinValue;
            }
        }

        private void ExitJoinedActivity(Ped me)
        {
            if (!_joinedActivity) return;
            _joinedActivity = false;
            _joinedIsScenario = false;
            _joinedDict = "";
            _joinedClip = "";
            if (me != null && me.Exists() && !me.IsDead && !me.IsInVehicle())
            {
                me.Task.ClearAll();
            }
        }

        private static void ShowOneFrameHelpText(string text)
        {
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, text);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, false, -1);
        }

        public static bool IsPedAirborneOrInAircraft(Ped p, bool hasDrugSkyfallFx)
        {
            if (p == null || !p.Exists()) return false;
            try
            {
                if (p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Exists())
                {
                    Vehicle v = p.CurrentVehicle;
                    return v.IsPlane || v.IsHelicopter;
                }
                int chute = Function.Call<int>(Hash.GET_PED_PARACHUTE_STATE, p.Handle);
                bool paraFreeFall = Function.Call<bool>(Hash.IS_PED_IN_PARACHUTE_FREE_FALL, p.Handle);
                float hAbove = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, p.Handle);
                return CoopParticipantPolicy.IsHostAirborneOnFoot(false, hAbove, chute, paraFreeFall, hasDrugSkyfallFx);
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("ScreenEffectAndParticipantSync.IsPedAirborneOrInAircraft", coopEx); }
            return false;
        }

        public static bool TryFindSafeGroundZ(Vector3 refPos, bool allowDeepDrop, out float groundZ)
        {
            groundZ = refPos.Z;
            float[] offsets = allowDeepDrop
                ? new float[] { 2.5f, 12.0f, 50.0f, 200.0f, 600.0f }
                : new float[] { 2.5f, 10.0f, 30.0f };

            for (int i = 0; i < offsets.Length; i++)
            {
                float probeZ = Math.Min(refPos.Z + offsets[i], 1200f);
                OutputArgument outZ = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, refPos.X, refPos.Y, probeZ, outZ, false))
                {
                    float gz = outZ.GetResult<float>();
                    if (Math.Abs(gz) < 0.001f && Math.Abs(refPos.Z) > 6.0f) continue;
                    if (gz > -180f && gz < 1200f)
                    {
                        if (!allowDeepDrop && Math.Abs(gz - refPos.Z) > 15f) continue;
                        groundZ = gz;
                        return true;
                    }
                }
            }

            if (allowDeepDrop)
            {
                OutputArgument outHigh = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, refPos.X, refPos.Y, 900.0f, outHigh, false))
                {
                    float gz = outHigh.GetResult<float>();
                    if (Math.Abs(gz) >= 0.001f && gz > -180f && gz < 1200f)
                    {
                        groundZ = gz;
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
