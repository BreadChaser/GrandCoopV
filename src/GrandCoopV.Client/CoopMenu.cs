using System;
using System.Collections.Generic;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using LemonUI;
using LemonUI.Menus;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace StoryCoopSync
{
    public partial class StoryCoopSyncClient
    {
        private bool _cleanWorldEnabled = true;
        private bool _mediaSyncEnabled = true;

        // Native LemonUI pool & menus (uses RAGECOOP-V's built-in LemonUI.SHVDN3 v2.2)
        private ObjectPool _menuPool = null;
        private NativeMenu _mainMenu = null;
        private NativeMenu _squadMenu = null;
        private NativeMenu _recoveryMenu = null;
        private NativeMenu _settingsMenu = null;

        private NativeItem _hostSwapItem = null;
        private NativeItem _charStudioItem = null;
        private NativeCheckboxItem _chkCleanWorld = null;
        private NativeCheckboxItem _chkMediaSync = null;
        private NativeCheckboxItem _chkOutfitSync = null;
        private NativeCheckboxItem _chkBuddyHud = null;
        private NativeCheckboxItem _chkAutoFollowSwitch = null;
        private NativeCheckboxItem _chkAllowSnapshots = null;
        private bool _syncingCheckboxes = false;

        private bool _menuOpen
        {
            get { return _menuPool != null && _menuPool.AreAnyVisible; }
            set
            {
                if (!value && _menuPool != null) _menuPool.HideAll();
                else if (value) { EnsureMenusInitialized(); if (_mainMenu != null) _mainMenu.Visible = true; }
            }
        }

        private void EnsureMenusInitialized()
        {
            if (_menuPool != null) return;

            _menuPool = new ObjectPool();

            _mainMenu = new NativeMenu("GRAND COOP V", "CO-OP MENU", "Grand Coop V — Story Mode Co-op")
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };

            _squadMenu = new NativeMenu("GRAND COOP V", "TELEPORT & SQUAD", "Move around with your squad")
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };

            _recoveryMenu = new NativeMenu("GRAND COOP V", "MISSION RECOVERY", "Fix stuck missions, vehicles, cutscenes & enemies")
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };

            _settingsMenu = new NativeMenu("GRAND COOP V", "SYNC & HUD SETTINGS", "Configure world sync, outfits & overlay")
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };

            // ---- MAIN MENU ----
            NativeItem itemRide = new NativeItem(
                "Co-op Ride / Wingman",
                "Hops into Host's free seat (including rear/truck bed) or summons a matching upgraded Wingman vehicle in convoy.",
                "F8"
            );
            itemRide.Activated += (s, e) => RunMenuAction(RequestCoopRideOrJoinHost);
            _mainMenu.Add(itemRide);

            _charStudioItem = new NativeItem(
                "Character Studio",
                "Customize your own GTA Online Freemode character & swag (Co-op Partners only; saved per username on the server).",
                "F6"
            );
            _charStudioItem.Activated += (s, e) => RunMenuAction(OpenOnlineCharacterStudio);
            _mainMenu.Add(_charStudioItem);

            _hostSwapItem = new NativeItem(
                "Claim Host Role (Use My Save)",
                "Switch Mission Host live so everyone plays on your story save without reconnecting."
            );
            _hostSwapItem.Activated += (s, e) => RunMenuAction(() =>
            {
                if (_isHost) PassHostToNextPlayer();
                else ClaimHostRole();
            });
            _mainMenu.Add(_hostSwapItem);

            NativeItem itemSwapSeats = new NativeItem(
                "Swap Driver / Passenger Seats",
                "Moves driver into a free passenger seat so a teammate can drive the mission car (never kicks NPCs)."
            );
            itemSwapSeats.Activated += (s, e) => RunMenuAction(SwapDriverPassengerSeats);
            _mainMenu.Add(itemSwapSeats);

            NativeItem itemUnfreeze = new NativeItem(
                "Unfreeze Player / Car / Camera",
                "Fixes frozen controls, locked mission vehicles, stuck cameras, or black screens.",
                "F12"
            );
            itemUnfreeze.Activated += (s, e) => RunMenuAction(UnfreezePlayer);
            _mainMenu.Add(itemUnfreeze);

            _mainMenu.AddSubMenu(_squadMenu, ">>>");
            _mainMenu.AddSubMenu(_recoveryMenu, ">>>");
            _mainMenu.AddSubMenu(_settingsMenu, ">>>");

            // ---- SUBMENU: TELEPORT & SQUAD ----
            NativeItem itemTpHost = new NativeItem(
                "Teleport To Mission Host",
                "Warps you directly to the Mission Host (or into any free seat in their vehicle).",
                "F11"
            );
            itemTpHost.Activated += (s, e) => RunMenuAction(() => TeleportToBuddy(true));
            _squadMenu.Add(itemTpHost);

            NativeItem itemSummon = new NativeItem(
                "Summon All Players To Me",
                "Pulls all connected teammates straight to your location (or into your vehicle's free seats)."
            );
            itemSummon.Activated += (s, e) => RunMenuAction(SummonBuddyToMe);
            _squadMenu.Add(itemSummon);

            NativeItem itemWarpObj = new NativeItem(
                "Warp To Mission Objective",
                "Teleports you (and your vehicle) to the active yellow mission marker or purple waypoint."
            );
            itemWarpObj.Activated += (s, e) => RunMenuAction(WarpToMissionObjective);
            _squadMenu.Add(itemWarpObj);

            NativeItem itemPullVeh = new NativeItem(
                "Pull Nearest Mission Vehicle",
                "Brings the nearest mission vehicle right in front of you, unlocked and repaired."
            );
            itemPullVeh.Activated += (s, e) => RunMenuAction(PullNearestMissionVehicle);
            _squadMenu.Add(itemPullVeh);

            // ---- SUBMENU: MISSION RECOVERY ----
            NativeItem itemHeal = new NativeItem(
                "Heal + Full Armor (All Players)",
                "Restores full health and 100 armor for everyone on the server."
            );
            itemHeal.Activated += (s, e) => RunMenuAction(HealBothPlayers);
            _recoveryMenu.Add(itemHeal);

            NativeItem itemClearWanted = new NativeItem(
                "Clear Wanted Level (All Players)",
                "Removes police stars for all players immediately."
            );
            itemClearWanted.Activated += (s, e) => RunMenuAction(ClearWantedBoth);
            _recoveryMenu.Add(itemClearWanted);

            NativeItem itemRepair = new NativeItem(
                "Repair & Flip Current Vehicle",
                "Repairs engine/body damage, flips upright, and unlocks vehicle doors."
            );
            itemRepair.Activated += (s, e) => RunMenuAction(RepairCurrentVehicle);
            _recoveryMenu.Add(itemRepair);

            NativeItem itemClearEnemies = new NativeItem(
                "Clear Stuck Mission Enemies",
                "Eliminates hostile mission enemies within 140m if one glitched inside a wall."
            );
            itemClearEnemies.Activated += (s, e) => RunMenuAction(ClearStuckMissionEnemies);
            _recoveryMenu.Add(itemClearEnemies);

            NativeItem itemSkipCs = new NativeItem(
                "Skip Stuck Cutscene (All Players)",
                "Cancels any frozen cutscene on every PC and restores player control."
            );
            itemSkipCs.Activated += (s, e) => RunMenuAction(SkipCutsceneBoth);
            _recoveryMenu.Add(itemSkipCs);

            NativeItem itemResync = new NativeItem(
                "Force Re-Sync Nearby Cars & NPCs",
                "Broadcasts an immediate full-sync burst for nearby vehicles and peds."
            );
            itemResync.Activated += (s, e) => RunMenuAction(ForceResyncNow);
            _recoveryMenu.Add(itemResync);

            NativeItem itemSnap = new NativeItem(
                "Capture Sync Comparison Snapshot",
                "Captures your GTA V frame + entity sync dump (and opted-in peers' frames) to compare visual desync.",
                "F9"
            );
            itemSnap.Activated += (s, e) => RunMenuAction(RequestSyncedDebugSnapshotPair);
            _recoveryMenu.Add(itemSnap);

            NativeItem itemRetry = new NativeItem(
                "Kill Self (Retry / Skip Mission)",
                "Triggers GTA V's Mission Failed screen — after 3 fails press Space to skip a buggy stage.",
                "F10"
            );
            itemRetry.Activated += (s, e) => RunMenuAction(KillSelfForRetry);
            _recoveryMenu.Add(itemRetry);

            // ---- SUBMENU: SYNC & HUD SETTINGS ----
            _chkCleanWorld = new NativeCheckboxItem(
                "Buddy Clean World",
                "Suppresses duplicate local SP traffic & NPCs on teammates so only Host's world spawns.",
                _cleanWorldEnabled
            );
            _chkCleanWorld.CheckboxChanged += (s, e) =>
            {
                if (_syncingCheckboxes) return;
                SetCleanWorld(_chkCleanWorld.Checked, true);
            };
            _settingsMenu.Add(_chkCleanWorld);

            _chkMediaSync = new NativeCheckboxItem(
                "Dialogue & Cutscene Sync",
                "Replays native Rockstar mission dialogue audio, subtitles & cutscenes on all teammates.",
                _mediaSyncEnabled
            );
            _chkMediaSync.CheckboxChanged += (s, e) =>
            {
                if (_syncingCheckboxes) return;
                SetMediaSync(_chkMediaSync.Checked, true);
            };
            _settingsMenu.Add(_chkMediaSync);

            _chkOutfitSync = new NativeCheckboxItem(
                "Auto-Match Host Outfit",
                "Mirrors Host's mission outfits whenever you play the same Story protagonist (never overrides Online characters).",
                _syncHostOutfitToBuddy
            );
            _chkOutfitSync.CheckboxChanged += (s, e) =>
            {
                if (_syncingCheckboxes) return;
                _syncHostOutfitToBuddy = _chkOutfitSync.Checked;
                Notification.PostTicker("~y~Grand Coop V:~w~ Auto-Match Host Outfit = " + (_syncHostOutfitToBuddy ? "~g~ON" : "~r~OFF"), false);
            };
            _settingsMenu.Add(_chkOutfitSync);

            NativeItem itemCopyOutfit = new NativeItem(
                "Copy Host Character & Outfit Now",
                "Switches you to Host's exact character model, clothes, hat & glasses."
            );
            itemCopyOutfit.Activated += (s, e) => RunMenuAction(CopyHostCharacterAndOutfitNow);
            _settingsMenu.Add(itemCopyOutfit);

            _chkBuddyHud = new NativeCheckboxItem(
                "Buddy Mission HUD",
                "Shows compact Host HP, Objective distance & F8 Ride bar at the top of the screen during missions.",
                _coopHudEnabled
            );
            _chkBuddyHud.CheckboxChanged += (s, e) =>
            {
                if (_syncingCheckboxes) return;
                _coopHudEnabled = _chkBuddyHud.Checked;
            };
            _settingsMenu.Add(_chkBuddyHud);

            _chkAutoFollowSwitch = new NativeCheckboxItem(
                "Auto-Follow Host Switches",
                "Smoothly fades and regroups you beside the Host when they switch story protagonists or warp during a mission.",
                _autoFollowHostSwitches
            );
            _chkAutoFollowSwitch.CheckboxChanged += (s, e) =>
            {
                if (_syncingCheckboxes) return;
                _autoFollowHostSwitches = _chkAutoFollowSwitch.Checked;
                Notification.PostTicker("~y~Grand Coop V:~w~ Auto-Follow Host Switches = " + (_autoFollowHostSwitches ? "~g~ON" : "~r~OFF"), false);
            };
            _settingsMenu.Add(_chkAutoFollowSwitch);

            _chkAllowSnapshots = new NativeCheckboxItem(
                "Allow Debug Sync Snapshots (Opt-In)",
                "Opt-in: lets squad F9 capture your GTA V game window + sync state for side-by-side bug comparison (always shows a toast).",
                _allowDebugSnapshots
            );
            _chkAllowSnapshots.CheckboxChanged += (s, e) =>
            {
                if (_syncingCheckboxes) return;
                _allowDebugSnapshots = _chkAllowSnapshots.Checked;
                SavePersistedAllowSnapshots(_allowDebugSnapshots);
                Notification.PostTicker("~y~Grand Coop V:~w~ Debug Sync Snapshots = " + (_allowDebugSnapshots ? "~g~ON" : "~r~OFF"), false);
            };
            _settingsMenu.Add(_chkAllowSnapshots);

            _menuPool.Add(_mainMenu);
            _menuPool.Add(_squadMenu);
            _menuPool.Add(_recoveryMenu);
            _menuPool.Add(_settingsMenu);

            RefreshMenuState();
        }

        private void RefreshMenuState()
        {
            if (_mainMenu == null) return;
            try
            {
                int playerCount = 1;
                try { if (API.Players != null) playerCount = Math.Max(1, API.Players.Count); } catch { }
                string roleTag = _isHost ? "MISSION HOST" : "CO-OP PARTNER";
                string statusSuffix = "";
                if (_isHost)
                {
                    if (Game.IsMissionActive) statusSuffix = " · MISSION";
                }
                else if (_lastHostInMission)
                {
                    statusSuffix = !string.IsNullOrEmpty(_lastHostObjHint)
                        ? (" · " + _lastHostObjHint)
                        : " · MISSION";
                }
                _mainMenu.Name = roleTag + " · " + playerCount + "P" + statusSuffix;

                if (_charStudioItem != null)
                {
                    if (_isHost)
                    {
                        _charStudioItem.AltTitle = "Partners Only";
                        _charStudioItem.Description = "Mission Host must play as Michael, Franklin, or Trevor so story missions trigger. Custom Online characters are for Co-op Partners.";
                    }
                    else
                    {
                        _charStudioItem.AltTitle = "F6";
                        _charStudioItem.Description = "Customize your own GTA Online Freemode character & swag (saved per username on the server).";
                    }
                }

                if (_hostSwapItem != null)
                {
                    if (_isHost)
                    {
                        _hostSwapItem.Title = "Pass Host To Next Player";
                        _hostSwapItem.Description = "Transfers Mission Host live to the next connected player without reconnecting.";
                    }
                    else
                    {
                        _hostSwapItem.Title = "Claim Host Role (Use My Save)";
                        _hostSwapItem.Description = "Switches YOU to Mission Host live so everyone plays on your story save!";
                    }
                }

                _syncingCheckboxes = true;
                if (_chkCleanWorld != null) _chkCleanWorld.Checked = _cleanWorldEnabled;
                if (_chkMediaSync != null) _chkMediaSync.Checked = _mediaSyncEnabled;
                if (_chkOutfitSync != null) _chkOutfitSync.Checked = _syncHostOutfitToBuddy;
                if (_chkBuddyHud != null) _chkBuddyHud.Checked = _coopHudEnabled;
                if (_chkAutoFollowSwitch != null) _chkAutoFollowSwitch.Checked = _autoFollowHostSwitches;
                _syncingCheckboxes = false;
            }
            catch
            {
                _syncingCheckboxes = false;
            }
        }

        private static void RunMenuAction(Action action)
        {
            try { action(); }
            catch (Exception ex) { Notification.PostTicker("~r~Grand Coop V Error:~w~ " + ex.Message, false); }
        }

        private void OpenOnlineCharacterStudio()
        {
            if (_menuPool != null) _menuPool.HideAll();
            try
            {
                Action open = StoryCoopCharacterStudio.OpenStudioAction;
                if (open == null)
                {
                    open = AppDomain.CurrentDomain.GetData("StoryCoopCharStudio_OpenAction") as Action;
                }
                if (open != null)
                {
                    open();
                }
                else
                {
                    Notification.PostTicker("~y~Grand Coop V:~w~ Press ~g~F6~w~ to open the Online Character & Swag Studio!", false);
                }
            }
            catch
            {
                Notification.PostTicker("~y~Grand Coop V:~w~ Press ~g~F6~w~ to open the Online Character & Swag Studio!", false);
            }
        }

        private void DrawMenuIfOpen()
        {
            if (_menuPool == null) return;
            try
            {
                _menuPool.Process();
            }
            catch { }
        }

        private bool HandleMenuKeyDown(Keys key)
        {
            if (key == Keys.F7)
            {
                EnsureMenusInitialized();
                if (_menuPool.AreAnyVisible)
                {
                    _menuPool.HideAll();
                }
                else
                {
                    // Close F6 Studio if it's currently open so menus never overlap
                    try
                    {
                        Action closeStudio = AppDomain.CurrentDomain.GetData("StoryCoopCharStudio_CloseAction") as Action;
                        if (closeStudio != null) closeStudio();
                    }
                    catch { }
                    RefreshMenuState();
                    _mainMenu.Visible = true;
                }
                return true;
            }
            return false;
        }

        // ============================================================
        // MENU ACTIONS & CROSS-PLAYER COMMAND HANDLER
        // ============================================================
        private void OnCoopCmdReceived(CustomEventReceivedArgs e)
        {
            if (!_running || e.Args == null || e.Args.Length < 1) return;
            string cmd = e.Args[0] as string ?? "";
            if (cmd.StartsWith("DIAG:", StringComparison.Ordinal)) return;

            API.QueueAction(() =>
            {
                if (!_running) return;
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;

                if (cmd == "SUMMON")
                {
                    int senderId = e.Args.Length >= 2 ? Convert.ToInt32(e.Args[1]) : 0;
                    TeleportToBuddy(true, senderId);
                    Notification.PostTicker("~g~Grand Coop V:~w~ Summoned to squad!", false);
                }
                else if (cmd == "HEAL")
                {
                    me.Health = me.MaxHealth;
                    me.Armor = 100;
                    Notification.PostTicker("~g~Grand Coop V:~w~ Health & Armor restored!", false);
                }
                else if (cmd == "CLEAR_WANTED")
                {
                    Game.Player.WantedLevel = 0;
                    Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player.Handle, false);
                    Notification.PostTicker("~g~Grand Coop V:~w~ Wanted level cleared!", false);
                }
                else if (cmd == "SKIP_CUTSCENE")
                {
                    _pendingCutscene = "";
                    _buddyPlayingCutscene = false;
                    Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
                    Function.Call(Hash.REMOVE_CUTSCENE);
                    UnfreezePlayer();
                }
                else if (cmd == "CLEAN_WORLD" && e.Args.Length >= 2)
                {
                    SetCleanWorld(Convert.ToBoolean(e.Args[1]), false);
                }
                else if (cmd == "MEDIA_SYNC" && e.Args.Length >= 2)
                {
                    SetMediaSync(Convert.ToBoolean(e.Args[1]), false);
                }
                else if (cmd == "SPAWN_WINGMAN_RIDE")
                {
                    if (_isHost)
                    {
                        bool forceW = e.Args.Length >= 2 && Convert.ToInt32(e.Args[1]) != 0;
                        int requesterId = e.Args.Length >= 3 ? Convert.ToInt32(e.Args[2]) : 0;
                        StartHostWingmanSpawn(forceW, requesterId);
                    }
                }
                else if (cmd == "SEAT_IN_HOST_VEH" && e.Args.Length >= 6)
                {
                    if (!_isHost)
                    {
                        int syncId = Convert.ToInt32(e.Args[1]);
                        int seatIdx = Convert.ToInt32(e.Args[2]);
                        float wx = Convert.ToSingle(e.Args[3]);
                        float wy = Convert.ToSingle(e.Args[4]);
                        float wz = Convert.ToSingle(e.Args[5]);
                        int targetPlayerId = e.Args.Length >= 7 ? Convert.ToInt32(e.Args[6]) : 0;
                        if (syncId != 0) _hostOriginatedVehIds.Add(syncId);
                        if (targetPlayerId != 0 && targetPlayerId != API.LocalPlayerID) return;
                        HandleBuddySeatInHostVeh(syncId, seatIdx, new Vector3(wx, wy, wz));
                    }
                }
                else if (cmd == "WINGMAN_READY" && e.Args.Length >= 5)
                {
                    if (!_isHost)
                    {
                        int syncId = Convert.ToInt32(e.Args[1]);
                        float wx = Convert.ToSingle(e.Args[2]);
                        float wy = Convert.ToSingle(e.Args[3]);
                        float wz = Convert.ToSingle(e.Args[4]);
                        int targetPlayerId = e.Args.Length >= 6 ? Convert.ToInt32(e.Args[5]) : 0;
                        if (syncId != 0) _hostOriginatedVehIds.Add(syncId);
                        if (targetPlayerId != 0 && targetPlayerId != API.LocalPlayerID) return;
                        HandleBuddyWingmanReady(syncId, new Vector3(wx, wy, wz));
                    }
                }
                else if (cmd == "TAKE_DRIVER_SEAT")
                {
                    HandleTakeDriverSeat();
                }
                else if (cmd == "HOST_CONTROL_REGROUP" && e.Args.Length >= 4)
                {
                    if (!_isHost && !_buddyDowned)
                    {
                        float sx = Convert.ToSingle(e.Args[1]);
                        float sy = Convert.ToSingle(e.Args[2]);
                        float sz = Convert.ToSingle(e.Args[3]);
                        bool inVeh = e.Args.Length >= 5 && Convert.ToBoolean(e.Args[4]);
                        int vehSyncId = e.Args.Length >= 6 ? Convert.ToInt32(e.Args[5]) : 0;
                        int freeSeatIdx = e.Args.Length >= 7 ? Convert.ToInt32(e.Args[6]) : -1;
                        Vector3 destPos = new Vector3(sx, sy, sz);

                        if (destPos.LengthSquared() > 1f)
                        {
                            // Stop any lingering cutscene on Buddy now that Host has full gameplay control
                            if (_buddyPlayingCutscene || Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE))
                            {
                                _pendingCutscene = "";
                                _buddyPlayingCutscene = false;
                                Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
                                Function.Call(Hash.REMOVE_CUTSCENE);
                                RestoreHiddenCutsceneEntities();
                            }

                            float dist = me.Position.DistanceTo(destPos);
                            float dz = Math.Abs(me.Position.Z - destPos.Z);
                            bool needSeat = inVeh && freeSeatIdx >= 0 && !me.IsInVehicle();
                            if (dist > 8.0f || dz > 3.5f || needSeat)
                            {
                                SendDiag("BUDDY_CTRL_WARP", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                                    "d={0:F1}m dz={1:F1}m inVeh={2}", dist, dz, inVeh ? 1 : 0), 0.5);
                                BeginSmoothRegroup(destPos, inVeh, vehSyncId, freeSeatIdx, "host_got_control");
                            }
                        }
                    }
                }
                else if (cmd == "HOST_SWITCH_REGROUP" && e.Args.Length >= 4)
                {
                    if (!_isHost && _autoFollowHostSwitches && !_buddyPlayingCutscene && !_buddyDowned)
                    {
                        float sx = Convert.ToSingle(e.Args[1]);
                        float sy = Convert.ToSingle(e.Args[2]);
                        float sz = Convert.ToSingle(e.Args[3]);
                        bool inVeh = e.Args.Length >= 5 && Convert.ToBoolean(e.Args[4]);
                        int vehSyncId = e.Args.Length >= 6 ? Convert.ToInt32(e.Args[5]) : 0;
                        int freeSeatIdx = e.Args.Length >= 7 ? Convert.ToInt32(e.Args[6]) : -1;
                        Vector3 destPos = new Vector3(sx, sy, sz);

                        if (destPos.LengthSquared() > 1f)
                        {
                            float dist = me.Position.DistanceTo(destPos);
                            if (dist > 25f || (inVeh && !me.IsInVehicle() && freeSeatIdx >= 0))
                            {
                                BeginSmoothRegroup(destPos, inVeh, vehSyncId, freeSeatIdx, "host_switch");
                                Notification.PostTicker("~g~Grand Coop V:~w~ Host switched character — regrouping!", false);
                            }
                        }
                    }
                }
                else if (cmd == "HOST_CHANGED" && e.Args.Length >= 2)
                {
                    string newHostName = e.Args[1] as string ?? "Host";
                    RefreshMenuState();
                    Notification.PostTicker("~g~Grand Coop V:~w~ " + newHostName + " is now the Mission Host!", false);
                }
                else if (cmd == "HOST_SWAP_MSG" && e.Args.Length >= 2)
                {
                    string msg = e.Args[1] as string ?? "";
                    if (!string.IsNullOrEmpty(msg))
                    {
                        Notification.PostTicker("~y~Grand Coop V:~w~ " + msg, false);
                    }
                }
                else if (cmd == "CS_OUTFIT" && e.Args.Length >= 5)
                {
                    string slotName = e.Args[1] as string ?? "";
                    int modelHash = Convert.ToInt32(e.Args[2]);
                    string compStr = e.Args[3] as string ?? "";
                    string propStr = e.Args[4] as string ?? "";
                    HandleCutsceneOutfitReceived(slotName, modelHash, compStr, propStr);
                }
                else if (cmd == "RADIO_SYNC" && e.Args.Length >= 8)
                {
                    int senderId = Convert.ToInt32(e.Args[1]);
                    int vehSyncId = Convert.ToInt32(e.Args[2]);
                    int vehModelHash = Convert.ToInt32(e.Args[3]);
                    float rx = Convert.ToSingle(e.Args[4]);
                    float ry = Convert.ToSingle(e.Args[5]);
                    float rz = Convert.ToSingle(e.Args[6]);
                    string stationName = e.Args[7] as string ?? "OFF";
                    HandleRadioSyncReceived(senderId, vehSyncId, vehModelHash, new Vector3(rx, ry, rz), stationName);
                }
                else if (cmd == "RADIO_REQ" && e.Args.Length >= 7)
                {
                    int reqId = Convert.ToInt32(e.Args[1]);
                    int vehSyncId = Convert.ToInt32(e.Args[2]);
                    int vehModelHash = Convert.ToInt32(e.Args[3]);
                    float rx = Convert.ToSingle(e.Args[4]);
                    float ry = Convert.ToSingle(e.Args[5]);
                    float rz = Convert.ToSingle(e.Args[6]);
                    HandleRadioReqReceived(reqId, vehSyncId, vehModelHash, new Vector3(rx, ry, rz));
                }
                else if (cmd == "COVER_SYNC" && e.Args.Length >= 7)
                {
                    int senderId = Convert.ToInt32(e.Args[1]);
                    bool inCov = Convert.ToBoolean(e.Args[2]);
                    bool hiCov = Convert.ToBoolean(e.Args[3]);
                    bool faceL = Convert.ToBoolean(e.Args[4]);
                    bool aimCov = Convert.ToBoolean(e.Args[5]);
                    float hdg = Convert.ToSingle(e.Args[6]);
                    HandleCoverSyncReceived(senderId, inCov, hiCov, faceL, aimCov, hdg);
                }
                else if (cmd == "BIKE_SEAT_SYNC" && e.Args.Length >= 5)
                {
                    int senderId = Convert.ToInt32(e.Args[1]);
                    int vehSyncId = Convert.ToInt32(e.Args[2]);
                    int seatIdx = Convert.ToInt32(e.Args[3]);
                    bool onBike = Convert.ToBoolean(e.Args[4]);
                    HandleBikeSeatSyncReceived(senderId, vehSyncId, seatIdx, onBike);
                }
                else if (cmd == "KILL_DUP_VEH" && e.Args.Length >= 2)
                {
                    int syncId = Convert.ToInt32(e.Args[1]);
                    HandleKillDupVehCommand(syncId);
                }
                else if (cmd == "CAPTURE_SYNC_SNAP" && e.Args.Length >= 2)
                {
                    string tag = e.Args[1] as string ?? "";
                    HandleRemoteDebugSnapshotRequest(tag);
                }
                else if (cmd == "SNAP_CHUNK" && e.Args.Length >= 9)
                {
                    string tag = e.Args[1] as string ?? "";
                    int senderId = Convert.ToInt32(e.Args[2]);
                    string role = e.Args[3] as string ?? "BUDDY";
                    int seqIdx = Convert.ToInt32(e.Args[4]);
                    int totalChunks = Convert.ToInt32(e.Args[5]);
                    string part = e.Args[6] as string ?? "";
                    string stateText = e.Args[7] as string ?? "";
                    bool hasImg = Convert.ToBoolean(e.Args[8]);
                    HandleSnapChunkOnHost(tag, senderId, role, seqIdx, totalChunks, part, stateText, hasImg);
                }
            });
        }

        private void ClaimHostRole()
        {
            API.SendCustomEvent(EVT_HOST_SWAP, "CLAIM");
            Notification.PostTicker("~y~Grand Coop V:~w~ Claiming Mission Host role...", false);
        }

        private void PassHostToNextPlayer()
        {
            API.SendCustomEvent(EVT_HOST_SWAP, "PASS");
            Notification.PostTicker("~y~Grand Coop V:~w~ Passing Mission Host role to next player...", false);
        }

        private void SummonBuddyToMe()
        {
            API.SendCustomEvent(EVT_COOP_CMD, "SUMMON", API.LocalPlayerID);
            Notification.PostTicker("~g~Grand Coop V:~w~ Summoning connected players to your location...", false);
        }

        private void HealBothPlayers()
        {
            Ped me = Game.Player.Character;
            if (me != null && me.Exists())
            {
                me.Health = me.MaxHealth;
                me.Armor = 100;
            }
            API.SendCustomEvent(EVT_COOP_CMD, "HEAL");
            Notification.PostTicker("~g~Grand Coop V:~w~ Healed & armored all players!", false);
        }

        private void ClearWantedBoth()
        {
            Game.Player.WantedLevel = 0;
            Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player.Handle, false);
            API.SendCustomEvent(EVT_COOP_CMD, "CLEAR_WANTED");
            Notification.PostTicker("~g~Grand Coop V:~w~ Cleared police stars for all players!", false);
        }

        private void SkipCutsceneBoth()
        {
            _pendingCutscene = "";
            _buddyPlayingCutscene = false;
            _hostCutsceneActive = false;
            _hostCutsceneSentName = "";
            Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
            Function.Call(Hash.REMOVE_CUTSCENE);
            UnfreezePlayer();
            if (_isHost)
            {
                SendHostCutsceneStop();
            }
            API.SendCustomEvent(EVT_COOP_CMD, "SKIP_CUTSCENE");
            Notification.PostTicker("~g~Grand Coop V:~w~ Skipped cutscene & unfroze all players!", false);
        }

        private void KillSelfForRetry()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            me.IsInvincible = false;
            me.Health = 0;
            me.Kill();
            Notification.PostTicker("~r~Grand Coop V:~w~ Triggered retry! (After 3 fails, press Space to skip buggy stage)", false);
        }

        private void RepairCurrentVehicle()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            Vehicle v = me.IsInVehicle() ? me.CurrentVehicle : me.LastVehicle;
            if (v == null || !v.Exists())
            {
                Notification.PostTicker("~y~Grand Coop V:~w~ Get in a vehicle first.", false);
                return;
            }
            v.Repair();
            v.PlaceOnGround();
            v.LockStatus = VehicleLockStatus.Unlocked;
            Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, v.Handle, false);
            Notification.PostTicker("~g~Grand Coop V:~w~ Repaired & unlocked vehicle!", false);
        }

        private void WarpToMissionObjective()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            Vector3 target = Vector3.Zero;
            bool found = false;

            int[] sprites = new int[] { 1, 225, 226, 422, 423, 427 };
            for (int s = 0; s < sprites.Length && !found; s++)
            {
                int bh = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, sprites[s]);
                while (Function.Call<bool>(Hash.DOES_BLIP_EXIST, bh))
                {
                    int col = Function.Call<int>(Hash.GET_BLIP_COLOUR, bh);
                    if (col == 5 || col == 66 || col == 2)
                    {
                        Vector3 c = Function.Call<Vector3>(Hash.GET_BLIP_COORDS, bh);
                        if (c.Length() > 1f) { target = c; found = true; break; }
                    }
                    bh = Function.Call<int>(Hash.GET_NEXT_BLIP_INFO_ID, sprites[s]);
                }
            }

            if (!found && _syncedBlips.Count > 0 && _syncedBlips[0] != null && _syncedBlips[0].Exists())
            {
                target = _syncedBlips[0].Position;
                found = true;
            }
            if (!found && Game.IsWaypointActive)
            {
                target = World.WaypointPosition;
                found = true;
            }

            if (!found)
            {
                Notification.PostTicker("~y~Grand Coop V:~w~ No active mission objective or waypoint found.", false);
                return;
            }

            if (Math.Abs(target.Z) < 1f)
            {
                float gz = World.GetGroundHeight(new Vector2(target.X, target.Y));
                if (gz > 0f) target.Z = gz + 1.0f;
                else target.Z = 40f;
            }
            else
            {
                target.Z += 1.0f;
            }

            if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists())
            {
                me.CurrentVehicle.Position = target;
            }
            else
            {
                me.Position = target;
            }
            Notification.PostTicker("~g~Grand Coop V:~w~ Warped to mission objective!", false);
        }

        private void PullNearestMissionVehicle()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            Vehicle best = null;
            float bestDist = float.MaxValue;
            Vehicle[] vehs = World.GetAllVehicles();
            for (int i = 0; i < vehs.Length; i++)
            {
                Vehicle v = vehs[i];
                if (v == null || !v.Exists() || v == me.CurrentVehicle) continue;
                if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle)) continue;
                float d = me.Position.DistanceTo(v.Position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = v;
                }
            }

            if (best == null)
            {
                Notification.PostTicker("~y~Grand Coop V:~w~ No mission vehicle found nearby.", false);
                return;
            }

            Vector3 spawnPos = me.Position + me.ForwardVector * 5.0f + new Vector3(0, 0, 0.8f);
            best.Position = spawnPos;
            best.Heading = me.Heading;
            best.IsPositionFrozen = false;
            best.LockStatus = VehicleLockStatus.Unlocked;
            best.Repair();
            Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, best.Handle, false);
            Notification.PostTicker("~g~Grand Coop V:~w~ Pulled mission vehicle in front of you & unlocked it!", false);
        }

        private void ClearStuckMissionEnemies()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            int myGroup = me.RelationshipGroup.Hash;
            int buddyGroupHash = _buddyGroup.Hash;
            int killed = 0;

            Ped[] peds = World.GetNearbyPeds(me, 140f);
            for (int i = 0; i < peds.Length; i++)
            {
                Ped p = peds[i];
                if (p == null || !p.Exists() || p.IsDead || p == me) continue;
                int pg = p.RelationshipGroup.Hash;
                if (pg == buddyGroupHash) continue;

                int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                int relG = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_GROUPS, pg, myGroup);
                bool isCop = (p.PedType == PedType.Cop || p.PedType == PedType.Swat || p.PedType == PedType.Army);

                if (!isCop && (rel == 5 || relG == 5 || p.IsInCombatAgainst(me)))
                {
                    p.IsInvincible = false;
                    p.Health = 0;
                    p.Kill();
                    killed++;
                }
            }

            Notification.PostTicker("~g~Grand Coop V:~w~ Cleared " + killed + " stuck hostile enemies!", false);
        }

        private void ForceResyncNow()
        {
            BoostHostEntityFullSync();
            SendPeriodicTelemetry();
            Notification.PostTicker("~g~Grand Coop V:~w~ Forced full re-sync of nearby cars & NPCs!", false);
        }

        private void SetCleanWorld(bool enabled, bool broadcast)
        {
            _cleanWorldEnabled = enabled;
            if (!_cleanWorldEnabled && !_isHost)
            {
                Function.Call(Hash.SET_PED_POPULATION_BUDGET, 3);
                Function.Call(Hash.SET_VEHICLE_POPULATION_BUDGET, 3);
                Function.Call(Hash.SET_NUMBER_OF_PARKED_VEHICLES, -1);
            }
            RefreshMenuState();
            if (broadcast) API.SendCustomEvent(EVT_COOP_CMD, "CLEAN_WORLD", _cleanWorldEnabled);
            Notification.PostTicker("~y~Grand Coop V:~w~ Buddy Clean World = " + (_cleanWorldEnabled ? "~g~ON" : "~r~OFF"), false);
        }

        private void SetMediaSync(bool enabled, bool broadcast)
        {
            _mediaSyncEnabled = enabled;
            if (!_mediaSyncEnabled)
            {
                _pendingDlg = false;
                _pendingCutscene = "";
            }
            RefreshMenuState();
            if (broadcast) API.SendCustomEvent(EVT_COOP_CMD, "MEDIA_SYNC", _mediaSyncEnabled);
            Notification.PostTicker("~y~Grand Coop V:~w~ Dialogue & Cutscene Sync = " + (_mediaSyncEnabled ? "~g~ON" : "~r~OFF"), false);
        }
    }
}
