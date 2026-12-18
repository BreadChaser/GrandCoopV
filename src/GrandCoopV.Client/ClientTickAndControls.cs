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
        // ============================================================
        // MAIN TICK LOOP
        // ============================================================
        private void OnTick()
        {
            if (!_running || _hotReload.IsSuperseded())
            {
                OnStop();
                return;
            }

            if (!API.IsOnServer)
            {
                _playTogether.Tick(false, PlayTogetherHud.Now, true, false);
                if (_roleKnown)
                {
                    _partnerDialogue.Scope.SetRole(null, 0);
                    _partnerDialogue.Clear();
                    _roleSession.Reset();
                }
                return;
            }

            _playTogether.Tick(true, PlayTogetherHud.Now, PlayTogetherHud.Blocked(_menuOpen || API.IsChatFocused || _buddyPlayingCutscene), _coopHudEnabled);
            _playTogether.ApplyVehicleShield();

            DrawMenuIfOpen();
#if GRANDCOOP_DEVTOOLS
            _bugReport.Tick(SubmitUserBugReport);
#endif
            TickSyncStabilizer();
            _radioHud.TickVehicleRadioSync(_menuOpen);
            CheckLocalMeleeSwing();
            _meleeSync.TickRemote(GetRemotePlayerPed);
            _missionProps.Tick(DateTime.UtcNow);
            _explosions.Tick(DateTime.UtcNow);

            DateTime now = DateTime.UtcNow;

            _partnerSession.Tick(now);
            _roleSession.MaybeRetryHandshake(now, () => API.SendCustomEvent(EVT_HELLO, SCRIPT_VER, HotReloadController.GetLoadedClientHash(), ClientHelloMessage.PlayTogetherCapability));

            // Every frame on Host: detect cutscene start/stop BEFORE hiding or restoring entities
            // so pre-cutscene remote vehicle snapshots and Frame-0 post-cutscene shields never race.
            if (_roleKnown && _isHost)
            {
                TickHostCutsceneState();
            }

            if (_roleKnown && _isHost)
            {
                TickHostWingmanSpawn();
                CheckHostProtagonistSwitch();
                _worldState.TickHostWorldStateScan(now);
                _fxAndParticipant.TickHost(Game.Player.Character, now, payload => API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, payload, 0));
                _companions.TickHost(Game.Player.Character, now, GetRemotePlayerPed, _radioHud.GetVehicleSyncIdForRadio,
                    _outfitSync.BroadcastCompanionOutfitIfChanged, payload => API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, payload, 0));
                _npcAnims.TickHost(Game.Player.Character, now, payload => API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, payload, 0));
                if (_playTogether.ClassicEnabled) _missionDirector.TickHost(Game.Player.Character, now, _buddyGroup, GetRemotePlayerPed,
                    payload => API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, payload, 0));
                _spScriptRestorer.Tick(now);
                _missionTriggerGuard.TickHost(Game.Player.Character, now, _buddyPlayingCutscene, GetRemotePlayerPed);
                _partnerKillAttribution.TickHost(Game.Player.Character, now, _buddyPlayingCutscene, GetRemotePlayerPed);
                _partnerBanter.TickHost(Game.Player.Character, now, _menuOpen || _buddyPlayingCutscene, GetRemotePlayerPed,
                    payload => API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, payload, 0));
                // EVERY FRAME on Host: stop double vehicles & physics clipping BEFORE GTA V resolves a single crash impulse!
                GuardHostAgainstDuplicateRemoteVehicles();
            }

            if (_roleKnown && !_isHost) TickPartnerFrame(now);

            // Every 200ms on Host: fast detection of dialogue lines, cutscenes & ally mission vehicle durability shield
            if (_roleKnown && _isHost && (now - _lastTick200).TotalMilliseconds >= 200)
            {
                _lastTick200 = now;
                CheckHostDialogueAndCutscene();
                ProtectHostAllyMissionVehicles();
            }

            // Every 500ms: relationships, combat targeting, Buddy EntityPool-safe clean world, mission vehicle guard
            if ((now - _lastTick500).TotalMilliseconds >= 500)
            {
                _lastTick500 = now;
                RunPeriodicSync();
                if (VehiclePhysicsPolicy.ShouldSuppressStuntJumpSlowMo(_roleKnown, _running))
                {
                    Function.Call(Hash.SET_STUNT_JUMPS_CAN_TRIGGER, false);
                    Function.Call(Hash.SET_ALLOW_STUNT_JUMP_CAMERA, false);
                    if (Function.Call<bool>(Hash.IS_STUNT_JUMP_IN_PROGRESS))
                    {
                        Function.Call(Hash.CANCEL_STUNT_JUMP);
                        Function.Call(Hash.SET_TIME_SCALE, 1.0f);
                    }
                }
                if (_roleKnown && !_isHost)
                {
                    _radioHud.CheckPartnerFullVehiclePrompt(_buddyPlayingCutscene, _menuOpen);
                }
            }

            // Every 3s on Buddy: keep local SP story mission triggers suppressed
            if (_roleKnown && !_isHost && (now - _lastTriggerKill).TotalSeconds >= 3.0)
            {
                _lastTriggerKill = now;
                SuppressLocalMissionTriggers();
            }

            // Every 500ms on Host: broadcast state + mission blips
            if (_roleKnown && _isHost && (now - _lastHostSend).TotalMilliseconds >= 500)
            {
                _lastHostSend = now;
                BroadcastHostState();
            }

            // Every 2s on Host: ensure nearby vehicles & peds send full sync packets so Buddy sees them right away
            if (_roleKnown && _isHost && (now - _lastFullSyncBoost).TotalSeconds >= 2.0)
            {
                _lastFullSyncBoost = now;
                BoostHostEntityFullSync();
            }

            // Every 750ms on both Host & Buddy: sync driven vehicle damage (doors, windows, tires, body/engine health)
            if (_roleKnown)
            {
                _worldState.MaybeCheckAndSendVehicleDamage(now);
            }

            // Every 1.2s on both Host & Buddy: sync outfits, hats, glasses, helmets & cutscene clothes
            if (_roleKnown)
            {
                _outfitSync.MaybeTickOutfitCheck(now);
                _weaponCompSync.Tick(now, _isHost, _currentHostPlayerId, GetRemotePlayerPed);
            }

            // Every 5s on both Host & Buddy: stream live diagnostics to server console
            if (_roleKnown && (now - _lastTelemSend).TotalSeconds >= 5.0)
            {
                _lastTelemSend = now;
                SendPeriodicTelemetry();
            }
#if GRANDCOOP_DEVTOOLS
            if (_roleKnown)
            {
                Ped tm = Game.Player.Character;
                Vector3 tmPos = (tm != null && tm.Exists()) ? tm.Position : Vector3.Zero;
                _worldTelemetry.Tick(now, new WorldTelemetryCollector.Context(
                    _isHost, _buddyPlayingCutscene, _isHost ? _hostCutsceneSentName : _activeCutsceneName, _isHost ? _lastHostDialogueTag : _partnerDialogue.LastTag,
                    _missionProps.HostPropCount, _missionProps.MirrorCount, _lastHostHasObj, _lastHostObjPos,
                    GetRemotePlayerPed, IsRemoteSyncedVehicle, _radioHud.GetVehicleSyncIdForRadio, _missionProps.IsManagedHandle,
                    _suppressingLocalWorld, _pendingCutscene, _pendingCutsceneUsedMask, _companions.FormatTelemetrySummary(_isHost, tmPos), _lastSeenHostPos));
            }
#endif
        }



        private void TickPartnerFrame(DateTime now)
        {
            // Use Host traffic nearby and allow local traffic when the Partner is far away.
            Ped bMe = Game.Player.Character;
            bool hasHostPos = _lastSeenHostPos.LengthSquared() > 1f;
            float hostDist = (bMe != null && bMe.Exists() && hasHostPos) ? bMe.Position.DistanceTo(_lastSeenHostPos) : 0f;
            bool suppressNow = CleanWorldPolicy.ShouldSuppressLocalWorld(_cleanWorldEnabled, hasHostPos, hostDist, _lastHostInMission, _suppressingLocalWorld);
            if (!_cleanWorldInitialized || suppressNow != _suppressingLocalWorld)
            {
                _cleanWorldInitialized = true;
                _suppressingLocalWorld = suppressNow;
                RageCoopBridge.ApplyPartnerTrafficSuppression(suppressNow);
            }
            if (_suppressingLocalWorld)
            {
                Function.Call(Hash.SET_VEHICLE_POPULATION_BUDGET, 0);
                Function.Call(Hash.SET_PED_POPULATION_BUDGET, 0);
                Function.Call(Hash.SET_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME, 0f);
                Function.Call(Hash.SET_RANDOM_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME, 0f);
                Function.Call(Hash.SET_PARKED_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME, 0f);
                Function.Call(Hash.SET_PED_DENSITY_MULTIPLIER_THIS_FRAME, 0f);
                Function.Call(Hash.SET_SCENARIO_PED_DENSITY_MULTIPLIER_THIS_FRAME, 0f, 0f);
            }

            TickSmoothRegroup();
            if (_mediaSyncEnabled) _partnerDialogue.Tick(SendTelemetry);
            TickPendingCutscene();
            TickBuddyAutoRespawnAndRegroup();
            _doorSync.TickBuddyDoorSync();
            TickBuddyWingmanSeat();
            bool blockedByUiOrCut = _menuOpen || API.IsChatFocused || _buddyPlayingCutscene ||
                                    _smoothRegroupPhase != SmoothRegroupPhase.Idle ||
                                    Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            bool extInvincible = _protectedForHostCutscene || _buddyDowned || _smoothRegroupProtectApplied ||
                                 _buddySpawnProtectUntil != DateTime.MinValue;
            _fxAndParticipant.TickPartner(
                bMe, now, _currentHostPlayerId, GetHostRemotePed(), _lastSeenHostPos,
                _meleeSync, blockedByUiOrCut, extInvincible, _playTogether.SuppressRegroup, _lastHostInMission);
            CoopWorldInteractions.TickBriefActionScenario(bMe, now);
            bool companionCutscene = _buddyPlayingCutscene ||
                                     Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) ||
                                     Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            _companions.TickPartner(
                bMe, GetHostRemotePed(), now, companionCutscene, _buddyGroup,
                GetRemotePlayerPed, _outfitSync.TryApplyCachedHostOutfitToPed);
            _npcAnims.TickPartner(now);
            _partnerBanter.TickPartner(
                bMe, now, blockedByUiOrCut, GetRemotePlayerPed, _currentHostPlayerId,
                payload => API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, payload, 0));
            if (_pedsByIdField != null)
            {
                var pedsDict = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>;
                RemotePedAnimStabilizer.EnsureDeadSyncedNpcsCollapse(pedsDict);
            }
            if (_playTogether.ClassicEnabled) _missionDirector.TickPartner(_lastHostInMission, now, companionCutscene, _menuOpen);
            _radioHud.DrawBuddyMissionHud(new BuddyHudSnapshot(
                _coopHudEnabled && !_playTogether.OwnsRaceHud,
                _lastHostInMission,
                _menuOpen,
                _buddyPlayingCutscene,
                _lastHostHasObj,
                _lastHostObjPos,
                _lastHostObjHint,
                _lastHostHpPct,
                _lastHostArmorVal,
                _missionDirector.ActiveSpec,
                _missionDirector.PartnerProgressSummary));
        }

        private Ped GetHostRemotePed()
        {
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players == null) return null;

                if (_currentHostPlayerId != 0 && _currentHostPlayerId != API.LocalPlayerID && players.ContainsKey(_currentHostPlayerId))
                {
                    Ped hp = GetRemotePlayerPed(_currentHostPlayerId);
                    if (hp != null && hp.Exists()) return hp;
                }

                foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                {
                    if (kv.Key == API.LocalPlayerID) continue;
                    Ped hp = GetRemotePlayerPed(kv.Key);
                    if (hp != null && hp.Exists()) return hp;
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetHostRemotePed", coopEx); }
            return null;
        }

        // Bulletproof live remote-player Ped resolver:
        // RageCoop's pl.Character.MainPed can go NULL or point to a recycled random NPC handle after respawns/cutscenes/model swaps!
        // Uses Player.PedID (forks) or Player.ID (upstream, equals the ped ID), otherwise scans live SyncedPed entries (IsPlayer / OwnerID) verified against pl.Position.
        private Ped GetRemotePlayerPed(int playerId)
        {
            try
            {
                if (playerId == 0 || playerId == API.LocalPlayerID) return null;
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                RageCoop.Client.Player pl = (players != null && players.ContainsKey(playerId)) ? players[playerId] : null;
                Vector3 netPos = (pl != null) ? pl.Position : Vector3.Zero;
                bool hasNetPos = netPos.LengthSquared() > 1f;

                if (_pedsByIdField != null)
                {
                    Dictionary<int, SyncedPed> dp = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>;
                    if (dp != null && dp.Count > 0)
                    {
                        // 1. Direct lookup via Player.PedID / Player.ID (exact live SyncedPed!)
                        if (pl != null && _plPedIdProp != null)
                        {
                            try
                            {
                                int pedId = Convert.ToInt32(_plPedIdProp.GetValue(pl, null));
                                SyncedPed directSp;
                                if (pedId != 0 && dp.TryGetValue(pedId, out directSp) && directSp != null && !directSp.IsLocal &&
                                    directSp.MainPed != null && directSp.MainPed.Exists())
                                {
                                    if (!hasNetPos || directSp.MainPed.Position.DistanceTo(netPos) < 40f)
                                        return directSp.MainPed;
                                }
                            }
                            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetRemotePlayerPed.PedIdLookup", coopEx); }
                        }

                        // 2. Scan live SyncedPeds in EntityPool for IsPlayer / matching OwnerID / closest to netPos
                        Ped bestByOwner = null;
                        float bestOwnerDist = float.MaxValue;
                        Ped bestByPos = null;
                        float bestPosDist = 14f;

                        foreach (SyncedPed sp in RageCoopBridge.SnapshotPeds(dp))
                        {
                            if (sp == null || sp.IsLocal || sp.MainPed == null || !sp.MainPed.Exists()) continue;

                            bool isPlayerPed = false;
                            if (_spIsPlayerProp != null)
                            {
                                try { isPlayerPed = (bool)_spIsPlayerProp.GetValue(sp, null); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetRemotePlayerPed.IsPlayerProp", coopEx); }
                            }

                            int ownerId = 0;
                            if (_spOwnerIdProp != null)
                            {
                                try { ownerId = Convert.ToInt32(_spOwnerIdProp.GetValue(sp, null)); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetRemotePlayerPed.OwnerIdProp", coopEx); }
                            }
                            if (ownerId == 0 && _spPlayerProp != null)
                            {
                                try
                                {
                                    RageCoop.Client.Player spPl = _spPlayerProp.GetValue(sp, null) as RageCoop.Client.Player;
                                    if (spPl != null) ownerId = spPl.ID;
                                }
                                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetRemotePlayerPed.OwnerPlayerProp", coopEx); }
                            }

                            float d = hasNetPos ? sp.MainPed.Position.DistanceTo(netPos) : 0f;

                            // STRICT: ONLY match actual player SyncedPeds (IsPlayer == true)!
                            // On Buddy, EVERY ambient Host NPC has OwnerID == HostID, so matching !isPlayerPed returned random civilians!
                            if (isPlayerPed && ownerId == playerId)
                            {
                                if (d < bestOwnerDist)
                                {
                                    bestOwnerDist = d;
                                    bestByOwner = sp.MainPed;
                                }
                            }
                            else if (isPlayerPed && hasNetPos && d < bestPosDist)
                            {
                                bestPosDist = d;
                                bestByPos = sp.MainPed;
                            }
                        }

                        if (bestByOwner != null && (!hasNetPos || bestOwnerDist < 45f)) return bestByOwner;
                        if (bestByPos != null) return bestByPos;
                    }
                }

                // 3. Fallback to pl.Character.MainPed ONLY if pl.Character is genuinely a player ped near pl.Position!
                if (pl != null && pl.Character != null && pl.Character.MainPed != null && pl.Character.MainPed.Exists())
                {
                    bool charIsPlayer = true;
                    if (_spIsPlayerProp != null)
                    {
                        try { charIsPlayer = (bool)_spIsPlayerProp.GetValue(pl.Character, null); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetRemotePlayerPed.CharIsPlayerProp", coopEx); }
                    }
                    if (charIsPlayer && (!hasNetPos || pl.Character.MainPed.Position.DistanceTo(netPos) < 35f))
                    {
                        return pl.Character.MainPed;
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetRemotePlayerPed.Fallback", coopEx); }
            return null;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (!_running || _hotReload.IsSuperseded())
            {
                OnStop();
                return;
            }
            if (API.IsChatFocused) return;
#if GRANDCOOP_DEVTOOLS
            if (_bugReport.IsOpen) return;
            if (e.KeyCode == Keys.F10 && !e.Shift && !e.Control && !e.Alt)
            {
                if (_menuPool != null) _menuPool.HideAll();
                _bugReport.OpenPrompt(BuildSyncStateSnapshotDump, waitForMenuClear: false);
                return;
            }
#endif
            if (HandleMenuKeyDown(e.KeyCode)) return;

            if (e.KeyCode == Keys.F8)
            {
                RequestCoopRideOrJoinHost();
            }
            else if (e.KeyCode == Keys.F10 && e.Shift)
            {
                KillSelfForRetry();
            }
            else if (e.KeyCode == Keys.F11 && e.Shift)
            {
                UnfreezePlayer();
            }
            else if (e.KeyCode == Keys.F11)
            {
                TeleportToBuddy(true);
            }
            else if (e.KeyCode == Keys.Y && !e.Shift && !e.Control && !e.Alt && _roleKnown && API.IsOnServer)
            {
                _partnerBanter.TriggerManualFromKey(
                    _isHost, Game.Player.Character, DateTime.UtcNow,
                    _menuOpen || _buddyPlayingCutscene || _protectedForHostCutscene,
                    GetRemotePlayerPed, _currentHostPlayerId,
                    payload => API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, payload, 0));
            }
        }

        private void UnfreezePlayer()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            Function.Call(Hash.SET_PLAYER_CONTROL, Game.Player.Handle, true, 0);
            me.IsPositionFrozen = false;
            me.Task.ClearAllImmediately();

            if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists())
            {
                me.CurrentVehicle.IsPositionFrozen = false;
                Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, me.CurrentVehicle.Handle, false);
                me.CurrentVehicle.LockStatus = VehicleLockStatus.Unlocked;
            }

            if (me.IsDead || me.Health <= 0)
            {
                Function.Call(Hash.TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME, "respawn_controller");
                Vector3 p = me.Position;
                Function.Call(Hash.NETWORK_RESURRECT_LOCAL_PLAYER, p.X, p.Y, p.Z, me.Heading, true, false);
                me = Game.Player.Character;
                if (me != null && me.Exists()) me.Health = me.MaxHealth;
            }

            Function.Call(Hash.ANIMPOSTFX_STOP_ALL);
            Function.Call(Hash.SET_TIME_SCALE, 1.0f);
            Function.Call(Hash.RENDER_SCRIPT_CAMS, false, false, 0, true, false);
            AbortSmoothRegroupAndEnsureFadedIn();
            GTA.UI.Screen.FadeIn(300);
            RestoreHiddenCutsceneEntities();
            if (me != null && me.Exists()) me.IsVisible = true;

            GameApi.Ticker("~g~Story Co-op:~w~ Unfroze controls, vehicle, death-FX & camera!", false);
        }

        private void TeleportToBuddy(bool autoSeatPassenger, int preferredPlayerId = 0)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            Vector3 dest = Vector3.Zero;
            Vehicle buddyVeh = null;
            string targetName = "buddy";
            bool found = false;
            bool targetingHost = false;

            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null)
                {
                    int targetId = preferredPlayerId != 0 ? preferredPlayerId : (!_isHost ? _currentHostPlayerId : 0);
                    RageCoop.Client.Player chosen = null;

                    if (targetId != 0 && targetId != API.LocalPlayerID && players.ContainsKey(targetId))
                    {
                        chosen = players[targetId];
                    }

                    if (chosen == null)
                    {
                        foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                        {
                            if (kv.Key == API.LocalPlayerID) continue;
                            if (kv.Value != null) { chosen = kv.Value; break; }
                        }
                    }

                    if (chosen != null)
                    {
                        targetingHost = chosen.ID == _currentHostPlayerId;
                        if (!string.IsNullOrEmpty(chosen.Username)) targetName = chosen.Username;
                        Ped b = GetRemotePlayerPed(chosen.ID);
                        if (b != null && b.Exists())
                        {
                            Vector3 livePos = chosen.Position.Length() > 1f ? chosen.Position : b.Position;
                            // Only consider target's vehicle if it is genuinely at their LIVE position (prevents random stale car!)
                            if (b.IsInVehicle() && b.CurrentVehicle != null && b.CurrentVehicle.Exists() &&
                                b.CurrentVehicle.Position.DistanceTo(livePos) < 6f)
                            {
                                buddyVeh = b.CurrentVehicle;
                            }
                            dest = livePos + b.ForwardVector * -2.2f + new Vector3(0, 0, 0.5f);
                            found = true;
                        }
                        else if (chosen.Position.Length() > 1f)
                        {
                            dest = chosen.Position + new Vector3(0, 2.0f, 1.0f);
                            found = true;
                        }
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TeleportToBuddy", coopEx); }

            if (!found)
            {
                GameApi.Ticker("~y~Story Co-op:~w~ No connected teammate found.", false);
                return;
            }

            if (autoSeatPassenger && buddyVeh != null && buddyVeh.Exists())
            {
                VehicleSeat freeSeat;
                if (TryFindFreePassengerSeat(buddyVeh, out freeSeat))
                {
                    buddyVeh.LockStatus = VehicleLockStatus.Unlocked;
                    me.SetIntoVehicle(buddyVeh, freeSeat);
                    GameApi.Ticker("~g~Story Co-op:~w~ Warped into " + targetName + "'s vehicle!", false);
                    return;
                }
            }

            if (targetingHost && TryRequestWingmanRegroup(buddyVeh, buddyVeh == null && HostRecentlyNeededWingman)) return;

            Ped hostRemotePed = GetHostRemotePed();
            Vector3 anchorPos = dest;
            int targetInt = 0;
            if (hostRemotePed != null && hostRemotePed.Exists())
            {
                Vector3 hostLive = hostRemotePed.Position;
                if (hostLive.DistanceTo(dest) < 8f)
                {
                    anchorPos = hostLive;
                    targetInt = Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, hostRemotePed.Handle);
                }
            }
            if (targetInt <= 0) targetInt = Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, anchorPos.X, anchorPos.Y, anchorPos.Z);

            if (targetInt > 0)
            {
                _worldState.EnsurePartnerInteriorLoaded(anchorPos, me, hostRemotePed);
                _worldState.BeginTeleportLoadScene(anchorPos, 20f);
                // Keep Partner inside the exact same interior room as Host (never 2.2m behind an elevator/vault wall in the void!)
                if (Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, dest.X, dest.Y, dest.Z) != targetInt)
                {
                    Vector3 fwd = (hostRemotePed != null && hostRemotePed.Exists()) ? hostRemotePed.ForwardVector : Vector3.RelativeFront;
                    Vector3 right = (hostRemotePed != null && hostRemotePed.Exists()) ? hostRemotePed.RightVector : Vector3.RelativeRight;
                    Vector3[] probes = new Vector3[]
                    {
                        anchorPos + fwd * 1.1f + new Vector3(0f, 0f, 0.15f),
                        anchorPos + right * 1.0f + new Vector3(0f, 0f, 0.15f),
                        anchorPos - right * 1.0f + new Vector3(0f, 0f, 0.15f),
                        anchorPos - fwd * 1.0f + new Vector3(0f, 0f, 0.15f),
                        anchorPos + new Vector3(0f, 0f, 0.15f)
                    };
                    dest = anchorPos + new Vector3(0f, 0f, 0.15f);
                    for (int pIdx = 0; pIdx < probes.Length; pIdx++)
                    {
                        Vector3 cand = probes[pIdx];
                        if (Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, cand.X, cand.Y, cand.Z) == targetInt)
                        {
                            dest = cand;
                            break;
                        }
                    }
                }
            }
            else
            {
                _worldState.EnsurePartnerInteriorLoaded(dest, me, hostRemotePed);
            }

            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, dest.X, dest.Y, dest.Z);
            if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists())
            {
                if (targetInt > 0)
                {
                    // Never drop a vehicle inside an interior — step out and teleport on foot.
                    Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, me.Handle);
                    me.PositionNoOffset = dest;
                    me.Velocity = Vector3.Zero;
                }
                else
                {
                    // Offset safely away from the target player and zero velocity so we never run them over.
                    Vehicle veh = me.CurrentVehicle;
                    Vector3 offsetDir = (hostRemotePed != null && hostRemotePed.Exists())
                        ? -hostRemotePed.ForwardVector
                        : Vector3.RelativeBack;
                    Vector3 vehDest = anchorPos + offsetDir * 6.0f;
                    if (GameApi.TryGetGroundZ(new Vector3(vehDest.X, vehDest.Y, anchorPos.Z + 10f), out float gz))
                    {
                        vehDest.Z = gz + 0.5f;
                    }
                    else
                    {
                        vehDest.Z = anchorPos.Z + 0.8f;
                    }
                    Function.Call(Hash.REQUEST_COLLISION_AT_COORD, vehDest.X, vehDest.Y, vehDest.Z);
                    veh.Velocity = Vector3.Zero;
                    veh.Speed = 0f;
                    veh.Position = vehDest;
                    Function.Call(Hash.SET_VEHICLE_ON_GROUND_PROPERLY, veh.Handle, 5.0f);
                }
            }
            else if (targetInt > 0)
            {
                me.PositionNoOffset = dest;
                me.Velocity = Vector3.Zero;
            }
            else
            {
                me.Position = dest;
            }
            GameApi.Ticker("~g~Story Co-op:~w~ Teleported to " + targetName + "!", false);
        }
    }
}
