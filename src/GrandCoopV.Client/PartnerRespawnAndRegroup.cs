using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    public partial class StoryCoopSyncClient
    {

        private void BeginSmoothRegroup(Vector3 targetPos, bool hostInVeh, int hostVehSyncId, int freeSeatIdx, string reason)
        {
            if (_isHost || !_running || _buddyDowned || _playTogether.SuppressRegroup) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            if (hostInVeh && freeSeatIdx < 0 && TryRequestWingmanRegroup(null, knownFull: true)) return;

            _smoothRegroupTargetPos = targetPos.LengthSquared() > 1f ? targetPos : _lastSeenHostPos;
            _smoothRegroupHostInVeh = hostInVeh;
            _smoothRegroupHostVehSyncId = hostVehSyncId;
            _smoothRegroupFreeSeatIdx = freeSeatIdx;

            // Hold brief spawn/cutscene protection until fade-in finishes
            me.IsInvincible = true;
            _smoothRegroupProtectApplied = true;
            _buddySpawnProtectUntil = DateTime.UtcNow.AddSeconds(4.0);

            Function.Call(Hash.DO_SCREEN_FADE_OUT, 250);
            _smoothRegroupPhase = SmoothRegroupPhase.FadingOut;
            _smoothRegroupStartedAt = DateTime.UtcNow;
            _smoothRegroupPhaseAt = DateTime.UtcNow;
            SendTelemetry("SMOOTH_REGROUP_BEGIN reason=" + reason + " inVeh=" + (hostInVeh ? 1 : 0) + " vehId=" + hostVehSyncId);
        }

        private void AbortSmoothRegroupAndEnsureFadedIn()
        {
            bool hadActive = _smoothRegroupPhase != SmoothRegroupPhase.Idle;
            _smoothRegroupPhase = SmoothRegroupPhase.Idle;

            Ped me = Game.Player.Character;
            if (_smoothRegroupFrozePed)
            {
                _smoothRegroupFrozePed = false;
                if (me != null && me.Exists()) me.IsPositionFrozen = false;
            }

            if (_smoothRegroupProtectApplied)
            {
                _smoothRegroupProtectApplied = false;
                if (me != null && me.Exists() && !_protectedForHostCutscene && !_buddyDowned && _buddySpawnProtectUntil == DateTime.MinValue && !_fxAndParticipant.IsSkyfallProtected)
                {
                    me.IsInvincible = false;
                }
            }

            try
            {
                if (hadActive || Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) || Function.Call<bool>(Hash.IS_SCREEN_FADING_OUT))
                {
                    Function.Call(Hash.DO_SCREEN_FADE_IN, 350);
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.AbortSmoothRegroupAndEnsureFadedIn", coopEx); }
        }

        private void PerformSmoothRegroupWarp()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            // Prefer authoritative targetPos; only use live hostPed.Position if Host isn't at a stale airborne cutscene coord!
            Vector3 destPos = _smoothRegroupTargetPos;
            Ped hostPed = GetHostRemotePed();
            bool hostInAirVeh = IsPedInAircraftOrParachute(hostPed);
            if (hostPed != null && hostPed.Exists() && hostPed.Position.LengthSquared() > 1f)
            {
                bool hostPedAirborne = !hostInAirVeh && (Function.Call<bool>(Hash.IS_ENTITY_IN_AIR, hostPed.Handle) ||
                                       Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, hostPed.Handle) > 4.0f);
                if (!hostPedAirborne && (destPos.LengthSquared() <= 1f || hostPed.Position.DistanceTo(destPos) < 35f))
                {
                    destPos = hostPed.Position;
                }
            }
            else if (_lastSeenHostPos.LengthSquared() > 1f && destPos.LengthSquared() <= 1f)
            {
                destPos = _lastSeenHostPos;
            }

            // 1. If Host came out inside a vehicle with a free seat, try immediate F8-style auto-seat!
            if (_smoothRegroupHostInVeh)
            {
                Vehicle hostVeh = null;
                if (_smoothRegroupHostVehSyncId != 0 && _vehsByIdField != null)
                {
                    try
                    {
                        Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                        if (dv != null && dv.ContainsKey(_smoothRegroupHostVehSyncId))
                        {
                            SyncedVehicle sv = dv[_smoothRegroupHostVehSyncId];
                            if (sv != null && sv.MainVehicle != null && sv.MainVehicle.Exists())
                            {
                                hostVeh = sv.MainVehicle;
                            }
                        }
                    }
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.PerformSmoothRegroupWarp", coopEx); }
                }
                if (hostVeh == null && hostPed != null && hostPed.Exists() && hostPed.IsInVehicle() &&
                    hostPed.CurrentVehicle != null && hostPed.CurrentVehicle.Exists())
                {
                    hostVeh = hostPed.CurrentVehicle;
                }

                if (hostVeh != null && hostVeh.Exists())
                {
                    if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists() && me.CurrentVehicle.Handle == hostVeh.Handle)
                    {
                        return;
                    }
                    VehicleSeat freeSeat;
                    if (TryFindFreePassengerSeat(hostVeh, out freeSeat) && TrySeatLocalPedInVehicle(me, hostVeh, freeSeat))
                    {
                        SendTelemetry("SMOOTH_REGROUP_SEATED veh=" + hostVeh.Handle + " seat=" + (int)freeSeat);
                        return;
                    }
                }
            }

            // 2. Clean warp right beside Host (interior-safe so Partner never snaps onto a roof above Host!)
            if (destPos.LengthSquared() > 1f)
            {
                bool hostInInterior = Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, destPos.X, destPos.Y, destPos.Z) != 0 ||
                                      (hostPed != null && hostPed.Exists() && Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, hostPed.Handle) != 0);
                float offsetDist = hostInInterior ? 1.15f : 1.55f;
                Vector3 warpPos = destPos;
                if (hostPed != null && hostPed.Exists())
                {
                    warpPos = destPos - hostPed.ForwardVector * offsetDist + new Vector3(0f, 0f, hostInInterior ? 0.05f : 0.20f);
                }
                else
                {
                    warpPos = destPos + new Vector3(offsetDist * 0.7f, offsetDist * 0.7f, hostInInterior ? 0.05f : 0.20f);
                }

                Function.Call(Hash.REQUEST_COLLISION_AT_COORD, warpPos.X, warpPos.Y, warpPos.Z);

                if (!hostInAirVeh && !hostInInterior)
                {
                    float gz;
                    if (TryFindSafeGroundZ(warpPos, true, out gz) && gz <= destPos.Z + 1.2f)
                    {
                        warpPos.Z = gz + 0.15f;
                    }
                }

                me.Task.ClearAllImmediately();
                me.Velocity = Vector3.Zero;
                me.PositionNoOffset = warpPos;
                me.Velocity = Vector3.Zero;
                if (!me.IsInVehicle())
                {
                    me.IsPositionFrozen = true;
                    _smoothRegroupFrozePed = true;
                }
                Function.Call(Hash.SET_PLAYER_CONTROL, Game.Player.Handle, true, 0);
                me.IsVisible = true;
            }

            // 3. If Host confirmed a free seat in their vehicle (vehicle may still be streaming in after long warp),
            //    arm the F8-style passenger-seat catcher for 2.5s!
            if (_smoothRegroupHostInVeh && _smoothRegroupFreeSeatIdx >= 0)
            {
                HandleBuddySeatInHostVeh(_smoothRegroupHostVehSyncId, _smoothRegroupFreeSeatIdx);
                _buddyWaitWingmanUntil = DateTime.UtcNow.AddSeconds(2.5);
            }
        }

        private void TickSmoothRegroup()
        {
            if (_isHost || !_running) return;
            if (_smoothRegroupPhase == SmoothRegroupPhase.Idle) return;

            DateTime now = DateTime.UtcNow;

            // HARD SAFETY TIMEOUT: screen can NEVER stay stuck faded out and ped can NEVER stay frozen!
            if ((now - _smoothRegroupStartedAt).TotalMilliseconds >= 2600.0)
            {
                if (_smoothRegroupFrozePed)
                {
                    _smoothRegroupFrozePed = false;
                    Ped meSafe = Game.Player.Character;
                    if (meSafe != null && meSafe.Exists()) meSafe.IsPositionFrozen = false;
                }
                Function.Call(Hash.DO_SCREEN_FADE_IN, 350);
                _smoothRegroupPhase = SmoothRegroupPhase.Idle;
                _smoothRegroupProtectApplied = false;
                _buddySpawnProtectUntil = now.AddMilliseconds(1200);
                _postCutsceneGroundWatchUntil = now.AddSeconds(4.5);
                SendTelemetry("SMOOTH_REGROUP_SAFETY_FADEIN");
                return;
            }

            if (_smoothRegroupPhase == SmoothRegroupPhase.FadingOut)
            {
                bool fadedOut = Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT);
                if (fadedOut || (now - _smoothRegroupPhaseAt).TotalMilliseconds >= 320.0)
                {
                    PerformSmoothRegroupWarp();
                    _smoothRegroupPhase = SmoothRegroupPhase.WaitingAfterWarp;
                    _smoothRegroupPhaseAt = now;
                }
            }
            else if (_smoothRegroupPhase == SmoothRegroupPhase.WaitingAfterWarp)
            {
                double waitMs = (now - _smoothRegroupPhaseAt).TotalMilliseconds;
                Ped me = Game.Player.Character;
                bool colLoaded = (me == null || !me.Exists()) ||
                                 Function.Call<bool>(Hash.HAS_COLLISION_LOADED_AROUND_ENTITY, me.Handle);

                if (waitMs >= 160.0 && (colLoaded || waitMs >= 650.0))
                {
                    // Now that collision is loaded, re-snap to exact ground Z before unfreezing (skip roof-snap when indoors!).
                    if (me != null && me.Exists() && !me.IsInVehicle())
                    {
                        Ped hostPed = GetHostRemotePed();
                        bool inInterior = Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, me.Handle) != 0 ||
                                          Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, me.Position.X, me.Position.Y, me.Position.Z) != 0;
                        if (!IsPedInAircraftOrParachute(hostPed) && !inInterior)
                        {
                            float finalGz;
                            if (TryFindSafeGroundZ(me.Position, true, out finalGz) && finalGz <= _smoothRegroupTargetPos.Z + 1.5f)
                            {
                                if (me.Position.Z > finalGz + 1.2f || me.Position.Z < finalGz - 0.5f)
                                {
                                    me.PositionNoOffset = new Vector3(me.Position.X, me.Position.Y, finalGz + 0.15f);
                                }
                            }
                        }
                        me.Velocity = Vector3.Zero;
                    }
                    if (_smoothRegroupFrozePed)
                    {
                        _smoothRegroupFrozePed = false;
                        if (me != null && me.Exists()) me.IsPositionFrozen = false;
                    }
                    _postCutsceneGroundWatchUntil = now.AddSeconds(4.5);
                    Function.Call(Hash.DO_SCREEN_FADE_IN, 350);
                    _smoothRegroupPhase = SmoothRegroupPhase.FadingIn;
                    _smoothRegroupPhaseAt = now;
                }
            }
            else if (_smoothRegroupPhase == SmoothRegroupPhase.FadingIn)
            {
                bool fadedIn = Function.Call<bool>(Hash.IS_SCREEN_FADED_IN);
                if (fadedIn || (now - _smoothRegroupPhaseAt).TotalMilliseconds >= 600.0)
                {
                    if (!fadedIn) Function.Call(Hash.DO_SCREEN_FADE_IN, 250);
                    _smoothRegroupPhase = SmoothRegroupPhase.Idle;
                    _smoothRegroupProtectApplied = false;
                    _buddySpawnProtectUntil = now.AddSeconds(1.5);
                }
            }
        }

        private void TickPendingCutscene()
        {
            if (_isHost) return;

            // While cutscene is playing on Buddy, hide RAGECOOP synced clones & enforce exact Host actor clothes!
            if (_buddyPlayingCutscene)
            {
                if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE))
                {
                    HideSyncedEntitiesDuringCutscene();
                    _outfitSync.ApplyLiveCutsceneActorOutfits();
                }
                else
                {
                    _buddyPlayingCutscene = false;
                    RestoreHiddenCutsceneEntities();
                    _buddyRegroupAt = DateTime.UtcNow.AddMilliseconds(900);
                    _postCutsceneGroundWatchUntil = DateTime.UtcNow.AddSeconds(4.5);
                }
            }

            if (string.IsNullOrEmpty(_pendingCutscene)) return;

            if (_pendingCutsceneDeferredMask != 0)
            {
                int deferredMask = _pendingCutsceneDeferredMask;
                _pendingCutsceneDeferredMask = 0;
                _pendingCutsceneRequestedAt = DateTime.UtcNow;
                Function.Call(Hash.REQUEST_CUTSCENE_WITH_PLAYBACK_LIST, _pendingCutscene, deferredMask, 8);
                return;
            }

            if (_pendingCutscenePlainRetry)
            {
                _pendingCutscenePlainRetry = false;
                _pendingCutsceneRequestedAt = DateTime.UtcNow;
                Function.Call(Hash.REQUEST_CUTSCENE, _pendingCutscene, 8);
                return;
            }

            if (Function.Call<bool>(Hash.CAN_REQUEST_ASSETS_FOR_CUTSCENE_ENTITY))
            {
                _outfitSync.ApplyHostOutfitToCutsceneProtagonist();
            }

            if (Function.Call<bool>(Hash.HAS_THIS_CUTSCENE_LOADED, _pendingCutscene))
            {
                string played = _pendingCutscene;
                _pendingCutscene = "";
                _pendingCutsceneUsedMask = false;
                _pendingCutscenePlainRetry = false;
                _pendingCutsceneDeferredMask = 0;
                _activeCutsceneName = played;
                _lastCutsceneStartAt = DateTime.UtcNow;
                _buddyPlayingCutscene = true;
                HideSyncedEntitiesDuringCutscene();

                // Register dressed Michael/Franklin/Trevor stand-in peds (usage=0, Rockstar-native!)
                // with Host's exact clothes & props, plus cutscene vehicles!
                _outfitSync.RegisterProtagonistsWithHostOutfitsForCutscene();
                _outfitSync.ApplyHostOutfitToCutsceneProtagonist();
                _outfitSync.RegisterCutsceneVehiclesAndKeepVisible();

                Function.Call(Hash.START_CUTSCENE, 0);
                SendDiag("CS_STARTED", played + " sec=" + Function.Call<int>(Hash.GET_CUTSCENE_SECTION_PLAYING), 0.5);
                return;
            }

            double pendingSecs = (DateTime.UtcNow - _pendingCutsceneRequestedAt).TotalSeconds;
            if (CutsceneSectionPolicy.ShouldFallbackToPlainCutsceneRequest(_pendingCutsceneUsedMask, pendingSecs))
            {
                _pendingCutsceneUsedMask = false;
                _pendingCutscenePlainRetry = true;
                _pendingCutsceneDeferredMask = 0;
                Function.Call(Hash.REMOVE_CUTSCENE);
                SendDiag("CS_MASK_FALLBACK", _pendingCutscene, 0.5);
                return;
            }

            if (pendingSecs > 10.0)
            {
                SendTelemetry("CS_TIMEOUT name=" + _pendingCutscene);
                _pendingCutscene = "";
                _pendingCutsceneUsedMask = false;
                _pendingCutscenePlainRetry = false;
                _pendingCutsceneDeferredMask = 0;
                Function.Call(Hash.REMOVE_CUTSCENE);
            }
        }

        private void TickBuddyAutoRespawnAndRegroup()
        {
            if (_isHost || !_running) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            DateTime now = DateTime.UtcNow;

            // Keep hospital respawn controller killed & paused so hospital cutscene can NEVER trap Buddy!
            Function.Call(Hash.PAUSE_DEATH_ARREST_RESTART, true);

            // End brief post-respawn / post-regroup invincibility cleanly
            if (_buddySpawnProtectUntil != DateTime.MinValue && now >= _buddySpawnProtectUntil)
            {
                _buddySpawnProtectUntil = DateTime.MinValue;
                if (!_protectedForHostCutscene && !_buddyDowned && !_smoothRegroupProtectApplied && !_fxAndParticipant.IsSkyfallProtected)
                {
                    me.IsInvincible = false;
                }
            }

            if (HandleBuddyDownedAndRevive(me, now) || _playTogether.Wingman.Transit.Active) return;

            if (!_playTogether.SuppressRegroup) TrySnapAirbornePartnerAfterCutscene(me, now);
            TryFallbackPostCutsceneRegroup(me, now);
        }

        private bool HandleBuddyDownedAndRevive(Ped me, DateTime now)
        {
            if (me.IsDead || me.Health <= 0)
            {
                List<SavedWeaponEntry> preReviveWeapons = PlayerModelService.SnapshotPedWeapons(me);
                uint preReviveSelected = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, me.Handle);
                Function.Call(Hash.TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME, "respawn_controller");
                Function.Call(Hash.IGNORE_NEXT_RESTART, true);
                Vector3 pos = me.Position;
                Function.Call(Hash.NETWORK_RESURRECT_LOCAL_PLAYER, pos.X, pos.Y, pos.Z, me.Heading, true, false);
                Function.Call(Hash.ANIMPOSTFX_STOP_ALL);
                Function.Call(Hash.SET_TIME_SCALE, 1.0f);
                Function.Call(Hash.RENDER_SCRIPT_CAMS, false, false, 0, true, false);
                Function.Call(Hash.SET_PLAYER_CONTROL, Game.Player.Handle, true, 0);
                GTA.UI.Screen.FadeIn(150);

                me = Game.Player.Character;
                if (me != null && me.Exists())
                {
                    if (preReviveWeapons != null && preReviveWeapons.Count > 0)
                    {
                        PlayerModelService.GiveWeaponsToPed(me, preReviveWeapons, preReviveSelected);
                    }
                    me.Health = 125;
                    me.IsInvincible = true;
                    Function.Call(Hash.SET_PED_TO_RAGDOLL, me.Handle, 2000, 2000, 0, false, false, false);
                }
                if (!_buddyDowned)
                {
                    _playTogether.ReportDowned();
                    _buddyDowned = true;
                    _buddyDownedAt = now;
                    SendTelemetry("BUDDY_DOWNED (instant-revive) -> regrouping at host in 2s");
                }
            }
            else if (!_buddyDowned && me.Health <= 118)
            {
                _playTogether.ReportDowned();
                _buddyDowned = true;
                _buddyDownedAt = now;
                me.Health = 125;
                me.IsInvincible = true;
                if (!me.IsInVehicle())
                {
                    Function.Call(Hash.SET_PED_TO_RAGDOLL, me.Handle, 2000, 2000, 0, false, false, false);
                }
                SendTelemetry("BUDDY_DOWNED -> reviving at host in 2s");
            }

            if (!_buddyDowned) return false;

            if ((now - _buddyDownedAt).TotalSeconds < 2.0)
            {
                GTA.UI.Screen.ShowSubtitle("~r~Downed!~w~ Reviving beside Host...", 500);
                return true;
            }

            _buddyDowned = false;
            Function.Call(Hash.ANIMPOSTFX_STOP_ALL);
            Function.Call(Hash.SET_TIME_SCALE, 1.0f);
            Function.Call(Hash.RENDER_SCRIPT_CAMS, false, false, 0, true, false);
            Function.Call(Hash.SET_PLAYER_CONTROL, Game.Player.Handle, true, 0);
            GTA.UI.Screen.FadeIn(200);

            me = Game.Player.Character;
            if (me != null && me.Exists())
            {
                me.Task.ClearAllImmediately();
                me.Health = me.MaxHealth;
                me.Armor = 50;
                me.ClearBloodDamage();
                me.IsInvincible = true;
                _buddySpawnProtectUntil = now.AddSeconds(3.0);
            }

            TeleportToBuddy(true);
            Notification.PostTicker("~g~Co-op Revive:~w~ Revived with a 3s shield", false);
            SendTelemetry("BUDDY_RESPAWNED regroup initiated");
            return true;
        }

        private void TrySnapAirbornePartnerAfterCutscene(Ped me, DateTime now)
        {
            if (_postCutsceneGroundWatchUntil == DateTime.MinValue || now >= _postCutsceneGroundWatchUntil ||
                _smoothRegroupPhase != SmoothRegroupPhase.Idle || _buddyPlayingCutscene ||
                CoopSessionBus.IsInsidePersonalProperty ||
                me.IsInVehicle() || IsPedInAircraftOrParachute(me) ||
                (now - _lastAirSnapAt).TotalMilliseconds < 350.0)
            {
                return;
            }

            float hAbove = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle);
            bool airborne = hAbove > 3.8f || (Function.Call<bool>(Hash.IS_ENTITY_IN_AIR, me.Handle) && hAbove > 2.2f);
            if (!airborne) return;

            Ped hp = GetHostRemotePed();
            if (IsPedInAircraftOrParachute(hp)) return;

            _lastAirSnapAt = now;
            Vector3 anchor = me.Position;
            if (hp != null && hp.Exists() && !Function.Call<bool>(Hash.IS_ENTITY_IN_AIR, hp.Handle) &&
                Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, hp.Handle) < 3.0f &&
                hp.Position.LengthSquared() > 1f)
            {
                anchor = hp.Position - hp.ForwardVector * 2.2f;
            }
            else if (_lastSeenHostPos.LengthSquared() > 1f)
            {
                anchor = _lastSeenHostPos + new Vector3(1.5f, 1.5f, 0f);
            }

            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, anchor.X, anchor.Y, anchor.Z);
            float gz;
            if (TryFindSafeGroundZ(anchor, true, out gz))
            {
                anchor.Z = gz + 0.20f;
            }
            me.Task.ClearAllImmediately();
            me.Velocity = Vector3.Zero;
            me.PositionNoOffset = anchor;
            me.Velocity = Vector3.Zero;
            me.IsInvincible = true;
            _buddySpawnProtectUntil = now.AddSeconds(2.0);
            _airSnapsCount++;
            SendDiag("AIR_SNAP", string.Format(CultureInfo.InvariantCulture,
                "hAbove={0:F1} -> z={1:F1} tot={2}", hAbove, anchor.Z, _airSnapsCount), 0.5);
        }

        private void TryFallbackPostCutsceneRegroup(Ped me, DateTime now)
        {
            if (_buddyRegroupAt == DateTime.MinValue || now < _buddyRegroupAt) return;
            _buddyRegroupAt = DateTime.MinValue;
            if (me.IsInVehicle() || _smoothRegroupPhase != SmoothRegroupPhase.Idle || _playTogether.SuppressRegroup) return;

            try
            {
                Vector3 hostPos = _lastSeenHostPos;
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null)
                {
                    if (_currentHostPlayerId != 0 && _currentHostPlayerId != API.LocalPlayerID &&
                        players.ContainsKey(_currentHostPlayerId) && players[_currentHostPlayerId] != null &&
                        players[_currentHostPlayerId].Position.Length() > 1f)
                    {
                        hostPos = players[_currentHostPlayerId].Position;
                    }
                    else if (hostPos.Length() <= 1f)
                    {
                        foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                        {
                            if (kv.Key == API.LocalPlayerID) continue;
                            RageCoop.Client.Player pl = kv.Value;
                            if (pl != null && pl.Position.Length() > 1f) { hostPos = pl.Position; break; }
                        }
                    }
                }
                float myHeightAbove = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle);
                bool badHeight = myHeightAbove > 3.5f || (hostPos.Length() > 1f && Math.Abs(me.Position.Z - hostPos.Z) > 2.5f);
                if (hostPos.Length() > 1f && (me.Position.DistanceTo(hostPos) > 10f || badHeight))
                {
                    Ped host = GetHostRemotePed();
                    Vehicle source = host != null && host.Exists() && host.IsInVehicle() ? host.CurrentVehicle : null;
                    if (TryRequestWingmanRegroup(source, source == null && HostRecentlyNeededWingman)) return;
                    BeginSmoothRegroup(hostPos, false, 0, -1, "cutscene_fallback");
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TryFallbackPostCutsceneRegroup", coopEx); }
        }

    }
}
