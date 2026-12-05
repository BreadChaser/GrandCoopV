using System;
using System.Collections.Generic;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using LemonUI;
using LemonUI.Menus;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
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
        private NativeItem _tpBuddyItem = null;
        private NativeItem _summonItem = null;
        private NativeItem _healItem = null;
        private NativeItem _clearWantedItem = null;
        private NativeItem _skipCsItem = null;
        private NativeCheckboxItem _chkCleanWorld = null;
        private NativeCheckboxItem _chkMediaSync = null;
        private NativeCheckboxItem _chkOutfitSync = null;
        private NativeCheckboxItem _chkBuddyHud = null;
        private NativeCheckboxItem _chkAutoFollowSwitch = null;
#if GRANDCOOP_DEVTOOLS
        private NativeCheckboxItem _chkAllowSnapshots = null;
#endif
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
            _mainMenu = CreateCoopMenu("CO-OP MENU", "Grand Coop V — Story Mode Co-op");
            _squadMenu = CreateCoopMenu("TELEPORT & SQUAD", "Move around with your squad");
            _recoveryMenu = CreateCoopMenu("MISSION RECOVERY", "Fix stuck missions, vehicles, cutscenes & enemies");
            _settingsMenu = CreateCoopMenu("SYNC & HUD SETTINGS", "Configure world sync, outfits & overlay");

            PopulateMainAndSquadMenus();
            PopulateRecoveryMenu();
            PopulateSettingsMenu();

            _menuPool.Add(_mainMenu);
            _menuPool.Add(_squadMenu);
            _menuPool.Add(_recoveryMenu);
            _menuPool.Add(_settingsMenu);

            RefreshMenuState();
        }

        private static NativeMenu CreateCoopMenu(string subtitle, string description)
        {
            return new NativeMenu("GRAND COOP V", subtitle, description)
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };
        }

        private void PopulateMainAndSquadMenus()
        {
            NativeItem itemRide = new NativeItem(
                "Co-op Ride / Wingman",
                "Hops into Host's free seat (including rear/truck bed) or summons a matching upgraded Wingman vehicle in convoy.",
                "F8"
            );
            itemRide.Activated += (s, e) => RunMenuAction(RequestCoopRideOrJoinHost);
            _mainMenu.Add(itemRide);

            _tpBuddyItem = new NativeItem(
                "Teleport To Teammate",
                "Warps you directly to your teammate (or into a free seat in their vehicle).",
                "F11"
            );
            _tpBuddyItem.Activated += (s, e) => RunMenuAction(() => TeleportToBuddy(true));
            _mainMenu.Add(_tpBuddyItem);

            _charStudioItem = new NativeItem(
                "Character Studio",
                "Customize your own GTA Online Freemode character & swag (Co-op Partners only; saved per username on the server).",
                "F6"
            );
            _charStudioItem.Activated += (s, e) => RunMenuAction(OpenOnlineCharacterStudio);
            _mainMenu.Add(_charStudioItem);

            NativeItem itemGarage = new NativeItem(
                "Personal Garage & Apartment",
                "Call Mechanic to deliver saved modded cars, save current vehicle, or buy/enter GTA Online apartments."
            );
            itemGarage.Activated += (s, e) => RunMenuAction(() =>
            {
                if (_menuPool != null) _menuPool.HideAll();
                CoopSessionBus.OpenPersonalGarage?.Invoke();
            });
            _mainMenu.Add(itemGarage);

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
                "Shift+F11"
            );
            itemUnfreeze.Activated += (s, e) => RunMenuAction(UnfreezePlayer);
            _mainMenu.Add(itemUnfreeze);

            _mainMenu.AddSubMenu(_squadMenu, ">>>");
            _mainMenu.AddSubMenu(_recoveryMenu, ">>>");
            _mainMenu.AddSubMenu(_settingsMenu, ">>>");

            _summonItem = new NativeItem(
                "Summon All Players To Me",
                "Host only: pulls all connected teammates straight to your location (or into your vehicle's free seats)."
            );
            _summonItem.Activated += (s, e) => RunMenuAction(SummonBuddyToMe);
            _squadMenu.Add(_summonItem);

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
        }

        private void PopulateRecoveryMenu()
        {
            _healItem = new NativeItem(
                "Heal + Full Armor (All Players)",
                "Restores full health and 100 armor for everyone on the server (Host) or yourself (Partner)."
            );
            _healItem.Activated += (s, e) => RunMenuAction(HealBothPlayers);
            _recoveryMenu.Add(_healItem);

            _clearWantedItem = new NativeItem(
                "Clear Wanted Level (All Players)",
                "Removes police stars for all players (Host) or yourself (Partner)."
            );
            _clearWantedItem.Activated += (s, e) => RunMenuAction(ClearWantedBoth);
            _recoveryMenu.Add(_clearWantedItem);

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

            _skipCsItem = new NativeItem(
                "Skip Stuck Cutscene (All Players)",
                "Cancels any frozen cutscene for all players (Host) or on your PC (Partner)."
            );
            _skipCsItem.Activated += (s, e) => RunMenuAction(SkipCutsceneBoth);
            _recoveryMenu.Add(_skipCsItem);

            NativeItem itemResync = new NativeItem(
                "Force Re-Sync Nearby Cars & NPCs",
                "Broadcasts an immediate full-sync burst for nearby vehicles and peds."
            );
            itemResync.Activated += (s, e) => RunMenuAction(ForceResyncNow);
            _recoveryMenu.Add(itemResync);

#if GRANDCOOP_DEVTOOLS
            NativeItem itemBugReport = new NativeItem(
                "Send Bug Report + Screenshot",
                "Opens a message box: type what went wrong and hit Enter to send your message + game screenshot.",
                "F10"
            );
            itemBugReport.Activated += (s, e) => RunMenuAction(() =>
            {
                if (_menuPool != null) _menuPool.HideAll();
                _bugReport.OpenPrompt(BuildSyncStateSnapshotDump, waitForMenuClear: true);
            });
            _recoveryMenu.Add(itemBugReport);

            NativeItem itemSnap = new NativeItem(
                "Capture Sync Comparison Snapshot",
                "Dev-only: captures your GTA V frame + entity sync dump (and opted-in peers' frames) to compare visual desync."
            );
            itemSnap.Activated += (s, e) => RunMenuAction(RequestSyncedDebugSnapshotPair);
            _recoveryMenu.Add(itemSnap);
#endif

            NativeItem itemResetWeps = new NativeItem(
                "Reset My Co-op Weapons (Starter Kit)",
                "Partner only: resets your separate co-op weapon inventory to Pistol & Knife without touching your SP save."
            );
            itemResetWeps.Activated += (s, e) => RunMenuAction(() => _partnerSession.ResetCoopLoadoutToStarter());
            _recoveryMenu.Add(itemResetWeps);

            NativeItem itemRetry = new NativeItem(
                "Kill Self (Retry / Skip Mission)",
                "Triggers GTA V's Mission Failed screen — after 3 fails press Space to skip a buggy stage.",
                "Shift+F10"
            );
            itemRetry.Activated += (s, e) => RunMenuAction(KillSelfForRetry);
            _recoveryMenu.Add(itemRetry);
        }

        private void PopulateSettingsMenu()
        {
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
                _outfitSync.SyncHostOutfitToBuddy
            );
            _chkOutfitSync.CheckboxChanged += (s, e) =>
            {
                if (_syncingCheckboxes) return;
                _outfitSync.SyncHostOutfitToBuddy = _chkOutfitSync.Checked;
                Notification.PostTicker("~y~Grand Coop V:~w~ Auto-Match Host Outfit = " + (_outfitSync.SyncHostOutfitToBuddy ? "~g~ON" : "~r~OFF"), false);
            };
            _settingsMenu.Add(_chkOutfitSync);

            NativeItem itemCopyOutfit = new NativeItem(
                "Copy Host Character & Outfit Now",
                "Switches you to Host's exact character model, clothes, hat & glasses."
            );
            itemCopyOutfit.Activated += (s, e) => RunMenuAction(_outfitSync.CopyHostCharacterAndOutfitNow);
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

            NativeItem itemDirector = new NativeItem(
                "Co-op Mission Director: " + PartnerMissionDirectorPolicy.FormatIntensityLabel(_missionDirector.Intensity),
                "Host: spawns faction-matched extra enemies, aerial escorts (e.g. Minor Turbulence), and Partner mission roles."
            );
            itemDirector.Activated += (s, e) => RunMenuAction(() =>
            {
                DirectorIntensity next = _missionDirector.CycleIntensity();
                string label = PartnerMissionDirectorPolicy.FormatIntensityLabel(next);
                itemDirector.Title = "Co-op Mission Director: " + label;
                Notification.PostTicker("~b~Co-op Director:~w~ Intensity = ~g~" + label, false);
            });
            _settingsMenu.Add(itemDirector);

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

#if GRANDCOOP_DEVTOOLS
            _chkAllowSnapshots = new NativeCheckboxItem(
                "Allow Debug Sync Snapshots (Opt-In)",
                "Dev-only opt-in: lets Host capture your GTA V game window + sync state for side-by-side bug comparison.",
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
#endif
        }

        private void RefreshMenuState()
        {
            if (_mainMenu == null) return;
            try
            {
                int playerCount = 1;
                try { if (API.Players != null) playerCount = Math.Max(1, API.Players.Count); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.RefreshMenuState", coopEx); }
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

                if (_tpBuddyItem != null)
                {
                    string peerName = RemotePedAnimStabilizer.ResolveDefaultTeleportPeerName(API.Players, API.LocalPlayerID, _isHost, _currentHostPlayerId);
                    _tpBuddyItem.Title = _isHost
                        ? (!string.IsNullOrEmpty(peerName) ? ("Teleport To " + peerName) : "Teleport To Teammate")
                        : (!string.IsNullOrEmpty(peerName) ? ("Teleport To Host (" + peerName + ")") : "Teleport To Mission Host");
                    _tpBuddyItem.Description = _isHost
                        ? "Warps you directly to your teammate (or into any free seat in their vehicle)."
                        : "Warps you directly to the Mission Host (or into any free seat in their vehicle).";
                }

                if (_summonItem != null)
                {
                    _summonItem.Enabled = _isHost;
                    _summonItem.AltTitle = _isHost ? "" : "Host Only";
                }
                if (_healItem != null)
                {
                    _healItem.Title = _isHost ? "Heal + Full Armor (All Players)" : "Heal + Full Armor (Self)";
                }
                if (_clearWantedItem != null)
                {
                    _clearWantedItem.Title = _isHost ? "Clear Wanted Level (All Players)" : "Clear Wanted Level (Self)";
                }
                if (_skipCsItem != null)
                {
                    _skipCsItem.Title = _isHost ? "Skip Stuck Cutscene (All Players)" : "Skip Stuck Cutscene (Self)";
                }

                _syncingCheckboxes = true;
                if (_chkCleanWorld != null)
                {
                    _chkCleanWorld.Checked = _cleanWorldEnabled;
                    _chkCleanWorld.Enabled = _isHost;
                }
                if (_chkMediaSync != null)
                {
                    _chkMediaSync.Checked = _mediaSyncEnabled;
                    _chkMediaSync.Enabled = _isHost;
                }
                if (_chkOutfitSync != null) _chkOutfitSync.Checked = _outfitSync.SyncHostOutfitToBuddy;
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
                Action open = CoopSessionBus.OpenStudio;
                if (open != null)
                {
                    open();
                }
                else
                {
                    Notification.PostTicker("~y~Grand Coop V:~w~ Press ~g~F6~w~ to open the Online Character & Swag Studio!", false);
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("CoopMenu.OpenStudio", ex);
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
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.DrawMenuIfOpen", coopEx); }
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
                        CoopSessionBus.CloseStudio?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        CoopLog.WarnThrottled("CoopMenu.CloseStudio", ex);
                    }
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
            if (!_running || !SafeArgs.TryGetString(e?.Args, 0, out string cmd, 160)) return;
            if (cmd.StartsWith("DIAG:", StringComparison.Ordinal)) return;
            object[] args = e.Args;

            API.QueueAction(() =>
            {
                if (!_running) return;
                DispatchCoopCmd(cmd, args);
            });
        }

        private void DispatchCoopCmd(string cmd, object[] args)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            if (TryDispatchSessionAndWalletCmd(cmd, args, me)) return;
            TryDispatchSyncAndRideCmd(cmd, args, me);
        }

        private bool TryDispatchSessionAndWalletCmd(string cmd, object[] args, Ped me)
        {
            switch (cmd)
            {
                case "SUMMON":
                    SafeArgs.TryGetInt(args, 1, out int senderId);
                    TeleportToBuddy(true, senderId);
                    Notification.PostTicker("~g~Grand Coop V:~w~ Summoned to squad!", false);
                    return true;
                case "HEAL":
                    me.Health = me.MaxHealth;
                    me.Armor = 100;
                    Notification.PostTicker("~g~Grand Coop V:~w~ Health & Armor restored!", false);
                    return true;
                case "CLEAR_WANTED":
                    Game.Player.WantedLevel = 0;
                    Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player.Handle, false);
                    _lastAppliedHostWanted = 0;
                    _wantedClearSuppressUntil = DateTime.UtcNow.AddSeconds(WantedClearSuppressSeconds);
                    Notification.PostTicker("~g~Grand Coop V:~w~ Wanted level cleared!", false);
                    return true;
                case "SKIP_CUTSCENE":
                    _pendingCutscene = "";
                    _buddyPlayingCutscene = false;
                    Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
                    Function.Call(Hash.REMOVE_CUTSCENE);
                    UnfreezePlayer();
                    return true;
                case "CLEAN_WORLD":
                    if (SafeArgs.TryGetBool(args, 1, out bool cleanVal)) SetCleanWorld(cleanVal, false);
                    return true;
                case "MEDIA_SYNC":
                    if (SafeArgs.TryGetBool(args, 1, out bool mediaVal)) SetMediaSync(mediaVal, false);
                    return true;
                case "WALLET_SYNC":
                    if (!_isHost && SafeArgs.TryGetInt(args, 1, out int walletBal, 0, int.MaxValue))
                        _partnerSession.OnWalletSync(walletBal);
                    return true;
                case "WALLET_SPEND_OK":
                    if (!_isHost && SafeArgs.TryGetInt(args, 1, out int okReqId, 1, 1000000) &&
                        SafeArgs.TryGetInt(args, 2, out int okBal, 0, int.MaxValue))
                    {
                        _partnerSession.OnWalletSpendApproved(okReqId, okBal);
                    }
                    return true;
                case "WALLET_SPEND_DENIED":
                    if (!_isHost && SafeArgs.TryGetInt(args, 1, out int denyReqId, 0, 1000000) &&
                        SafeArgs.TryGetInt(args, 2, out int denyBal, 0, int.MaxValue))
                    {
                        SafeArgs.TryGetString(args, 3, out string denyReason, 256);
                        _partnerSession.OnWalletSpendDenied(denyReqId, denyBal, denyReason);
                    }
                    return true;
                case "CMD_REJECTED":
                    if (SafeArgs.TryGetString(args, 2, out string rejectReason, 256) && !string.IsNullOrEmpty(rejectReason))
                        Notification.PostTicker("~y~Grand Coop V:~w~ " + rejectReason, false);
                    return true;
                case "PROFILE_SAVE_ERR":
                    if (SafeArgs.TryGetString(args, 1, out string saveErr, 256) && !string.IsNullOrEmpty(saveErr))
                        Notification.PostTicker("~r~Character Studio:~w~ Save failed (" + saveErr + ")", false);
                    return true;
                case "PROTOCOL_MISMATCH":
                    if (SafeArgs.TryGetInt(args, 1, out int serverProto) && SafeArgs.TryGetInt(args, 2, out int clientProto))
                        Notification.PostTicker("~r~Grand Coop V:~w~ Version mismatch (client proto " + clientProto + ", server proto " + serverProto + "). Reconnect to update.", false);
                    return true;
                case "HOST_CHANGED":
                    if (SafeArgs.TryGetString(args, 1, out string newHostName, 64))
                    {
                        RefreshMenuState();
                        Notification.PostTicker("~g~Grand Coop V:~w~ " + (string.IsNullOrEmpty(newHostName) ? "Host" : newHostName) + " is now the Mission Host!", false);
                    }
                    return true;
                case "HOST_SWAP_MSG":
                    if (SafeArgs.TryGetString(args, 1, out string swapMsg, 256) && !string.IsNullOrEmpty(swapMsg))
                        Notification.PostTicker("~y~Grand Coop V:~w~ " + swapMsg, false);
                    return true;
                default:
                    return false;
            }
        }

        private void TryDispatchSyncAndRideCmd(string cmd, object[] args, Ped me)
        {
            switch (cmd)
            {
                case "SPAWN_WINGMAN_RIDE":
                    if (_isHost)
                    {
                        bool forceW = SafeArgs.TryGetInt(args, 1, out int fw, 0, 1) && fw != 0;
                        SafeArgs.TryGetInt(args, 2, out int requesterId);
                        StartHostWingmanSpawn(forceW, requesterId);
                    }
                    return;
                case "SEAT_IN_HOST_VEH":
                    HandleSeatInHostVehCmd(args);
                    return;
                case "WINGMAN_READY":
                    HandleWingmanReadyCmd(args);
                    return;
                case "TAKE_DRIVER_SEAT":
                    HandleTakeDriverSeat(args);
                    return;
                case "HOST_CONTROL_REGROUP":
                    HandleHostControlRegroupCmd(me, args);
                    return;
                case "HOST_SWITCH_REGROUP":
                    HandleHostSwitchRegroupCmd(me, args);
                    return;
                case "CS_OUTFIT":
                    if (SafeArgs.TryGetString(args, 1, out string slotName, 64) &&
                        SafeArgs.TryGetInt(args, 2, out int modelHash) &&
                        SafeArgs.TryGetString(args, 3, out string compStr, 1024) &&
                        SafeArgs.TryGetString(args, 4, out string propStr, 512))
                    {
                        _outfitSync.HandleCutsceneOutfitReceived(slotName, modelHash, compStr, propStr);
                    }
                    return;
                case "RADIO_SYNC":
                    if (SafeArgs.TryGetInt(args, 1, out int radioSenderId) && SafeArgs.TryGetInt(args, 2, out int radioVehId) &&
                        SafeArgs.TryGetInt(args, 3, out int radioModel) && SafeArgs.TryGetFloat(args, 4, out float rx) &&
                        SafeArgs.TryGetFloat(args, 5, out float ry) && SafeArgs.TryGetFloat(args, 6, out float rz) &&
                        SafeArgs.TryGetString(args, 7, out string stationName, 96))
                    {
                        _radioHud.HandleRadioSyncReceived(radioSenderId, radioVehId, radioModel, new Vector3(rx, ry, rz), stationName);
                    }
                    return;
                case "RADIO_REQ":
                    if (SafeArgs.TryGetInt(args, 1, out int reqId) && SafeArgs.TryGetInt(args, 2, out int reqVehId) &&
                        SafeArgs.TryGetInt(args, 3, out int reqModel) && SafeArgs.TryGetFloat(args, 4, out float qx) &&
                        SafeArgs.TryGetFloat(args, 5, out float qy) && SafeArgs.TryGetFloat(args, 6, out float qz))
                    {
                        _radioHud.HandleRadioReqReceived(reqId, reqVehId, reqModel, new Vector3(qx, qy, qz));
                    }
                    return;
                case "WEP_COMP_SYNC":
                    if (SafeArgs.TryGetInt(args, 1, out int wepSenderId) &&
                        SafeArgs.TryGetInt(args, 2, out int wepHashInt) &&
                        SafeArgs.TryGetInt(args, 3, out int wepTint, 0, 31))
                    {
                        SafeArgs.TryGetString(args, 4, out string wepCompCsv, 256);
                        _weaponCompSync.HandleWeaponCompSync(
                            wepSenderId, unchecked((uint)wepHashInt), wepTint, wepCompCsv, _isHost, _currentHostPlayerId);
                    }
                    return;
                case "COVER_SYNC":
                    if (SafeArgs.TryGetInt(args, 1, out int covSenderId) && SafeArgs.TryGetBool(args, 2, out bool inCov) &&
                        SafeArgs.TryGetBool(args, 3, out bool hiCov) && SafeArgs.TryGetBool(args, 4, out bool faceL) &&
                        SafeArgs.TryGetBool(args, 5, out bool aimCov) && SafeArgs.TryGetFloat(args, 6, out float hdg, -360f, 720f))
                    {
                        HandleCoverSyncReceived(covSenderId, inCov, hiCov, faceL, aimCov, hdg);
                    }
                    return;
                case "BIKE_SEAT_SYNC":
                    if (SafeArgs.TryGetInt(args, 1, out int bikeSenderId) && SafeArgs.TryGetInt(args, 2, out int bikeVehId) &&
                        SafeArgs.TryGetInt(args, 3, out int bikeSeatIdx, -2, 16) && SafeArgs.TryGetBool(args, 4, out bool onBike))
                    {
                        HandleBikeSeatSyncReceived(bikeSenderId, bikeVehId, bikeSeatIdx, onBike);
                    }
                    return;
                case "KILL_DUP_VEH":
                    if (SafeArgs.TryGetInt(args, 1, out int dupSyncId))
                        HandleKillDupVehCommand(dupSyncId);
                    return;
#if GRANDCOOP_DEVTOOLS
                case "CAPTURE_SYNC_SNAP":
                    if (SafeArgs.TryGetString(args, 1, out string snapTag, 64))
                        HandleRemoteDebugSnapshotRequest(snapTag);
                    return;
#endif
            }
        }

        private void HandleSeatInHostVehCmd(object[] args)
        {
            if (_isHost) return;
            if (!SafeArgs.TryGetInt(args, 1, out int syncId)) return;
            if (!SafeArgs.TryGetInt(args, 2, out int seatIdx, -2, 16)) return;
            if (!SafeArgs.TryGetFloat(args, 3, out float wx)) return;
            if (!SafeArgs.TryGetFloat(args, 4, out float wy)) return;
            if (!SafeArgs.TryGetFloat(args, 5, out float wz)) return;
            SafeArgs.TryGetInt(args, 6, out int targetPlayerId);
            if (syncId != 0) _hostOriginatedVehIds.Add(syncId);
            if (targetPlayerId != 0 && targetPlayerId != API.LocalPlayerID) return;
            HandleBuddySeatInHostVeh(syncId, seatIdx, new Vector3(wx, wy, wz));
        }

        private void HandleWingmanReadyCmd(object[] args)
        {
            if (_isHost) return;
            if (!SafeArgs.TryGetInt(args, 1, out int syncId)) return;
            if (!SafeArgs.TryGetFloat(args, 2, out float wx)) return;
            if (!SafeArgs.TryGetFloat(args, 3, out float wy)) return;
            if (!SafeArgs.TryGetFloat(args, 4, out float wz)) return;
            SafeArgs.TryGetInt(args, 5, out int targetPlayerId);
            if (syncId != 0) _hostOriginatedVehIds.Add(syncId);
            if (targetPlayerId != 0 && targetPlayerId != API.LocalPlayerID) return;
            HandleBuddyWingmanReady(syncId, new Vector3(wx, wy, wz));
        }

        private void HandleHostControlRegroupCmd(Ped me, object[] args)
        {
            if (_isHost || _buddyDowned) return;
            if (!SafeArgs.TryGetFloat(args, 1, out float sx)) return;
            if (!SafeArgs.TryGetFloat(args, 2, out float sy)) return;
            if (!SafeArgs.TryGetFloat(args, 3, out float sz)) return;
            SafeArgs.TryGetBool(args, 4, out bool inVeh);
            SafeArgs.TryGetInt(args, 5, out int vehSyncId);
            int freeSeatIdx = SafeArgs.TryGetInt(args, 6, out int seat, -2, 16) ? seat : -1;
            Vector3 destPos = new Vector3(sx, sy, sz);
            if (destPos.LengthSquared() <= 1f) return;

            bool wasInCutscene = _buddyPlayingCutscene || Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE);
            if (wasInCutscene)
            {
                _pendingCutscene = "";
                _buddyPlayingCutscene = false;
                Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
                Function.Call(Hash.REMOVE_CUTSCENE);
                RestoreHiddenCutsceneEntities();
            }

            float dist = me.Position.DistanceTo(destPos);
            float dz = Math.Abs(me.Position.Z - destPos.Z);
            bool partnerInVeh = me.IsInVehicle();
            if (CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostGotControl, dist, dz, partnerInVeh, inVeh, wasInCutscene, _protectedForHostCutscene))
            {
                _protectedForHostCutscene = false;
                SendDiag("BUDDY_CTRL_WARP", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "d={0:F1}m dz={1:F1}m inVeh={2}", dist, dz, inVeh ? 1 : 0), 0.5);
                BeginSmoothRegroup(destPos, inVeh, vehSyncId, freeSeatIdx, "host_got_control");
            }
        }

        private void HandleHostSwitchRegroupCmd(Ped me, object[] args)
        {
            if (_isHost || !_autoFollowHostSwitches || _buddyPlayingCutscene || _buddyDowned) return;
            if (!SafeArgs.TryGetFloat(args, 1, out float sx)) return;
            if (!SafeArgs.TryGetFloat(args, 2, out float sy)) return;
            if (!SafeArgs.TryGetFloat(args, 3, out float sz)) return;
            SafeArgs.TryGetBool(args, 4, out bool inVeh);
            SafeArgs.TryGetInt(args, 5, out int vehSyncId);
            int freeSeatIdx = SafeArgs.TryGetInt(args, 6, out int seat, -2, 16) ? seat : -1;
            Vector3 destPos = new Vector3(sx, sy, sz);
            if (destPos.LengthSquared() <= 1f) return;

            float dist = me.Position.DistanceTo(destPos);
            float dz = Math.Abs(me.Position.Z - destPos.Z);
            if (CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostCharacterSwitch, dist, dz, me.IsInVehicle(), inVeh, false, false))
            {
                BeginSmoothRegroup(destPos, inVeh, vehSyncId, freeSeatIdx, "host_switch");
                Notification.PostTicker("~g~Grand Coop V:~w~ Host switched across map — regrouping!", false);
            }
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
            if (!_isHost)
            {
                Notification.PostTicker("~y~Grand Coop V:~w~ Only the Mission Host can summon the squad.", false);
                return;
            }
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
            if (_isHost)
            {
                API.SendCustomEvent(EVT_COOP_CMD, "HEAL");
                Notification.PostTicker("~g~Grand Coop V:~w~ Healed & armored all players!", false);
            }
            else
            {
                Notification.PostTicker("~g~Grand Coop V:~w~ Restored your health & armor!", false);
            }
        }

        private void ClearWantedBoth()
        {
            Game.Player.WantedLevel = 0;
            Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player.Handle, false);
            _lastAppliedHostWanted = 0;
            _wantedClearSuppressUntil = DateTime.UtcNow.AddSeconds(WantedClearSuppressSeconds);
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
                API.SendCustomEvent(EVT_COOP_CMD, "SKIP_CUTSCENE");
                Notification.PostTicker("~g~Grand Coop V:~w~ Skipped cutscene & unfroze all players!", false);
            }
            else
            {
                Notification.PostTicker("~g~Grand Coop V:~w~ Skipped local cutscene & unfroze!", false);
            }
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
            if (broadcast && _isHost) API.SendCustomEvent(EVT_COOP_CMD, "CLEAN_WORLD", _cleanWorldEnabled);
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
            if (broadcast && _isHost) API.SendCustomEvent(EVT_COOP_CMD, "MEDIA_SYNC", _mediaSyncEnabled);
            Notification.PostTicker("~y~Grand Coop V:~w~ Dialogue & Cutscene Sync = " + (_mediaSyncEnabled ? "~g~ON" : "~r~OFF"), false);
        }
    }
}
