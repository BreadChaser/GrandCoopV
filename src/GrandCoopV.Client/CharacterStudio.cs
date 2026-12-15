using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using GTA;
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
    public partial class StoryCoopCharacterStudio : ClientScript
    {
        private DateTime _lastReqSentAt = DateTime.MinValue;
        private DateTime _lastRemoteSyncTick = DateTime.MinValue;
        private readonly Stopwatch _remoteAppearanceClock = Stopwatch.StartNew();
        private const int RemoteFaceCheckIntervalMs = 2500;
        private DateTime _lastLocalMaintainTick = DateTime.MinValue;
        private DateTime _lastLiveSyncSentAt = DateTime.MinValue;

        // Local profile & non-blocking model swap state
        private CharProfile _profile = CharProfile.CreateDefault(0);
        private bool _dirty = false;
        private bool _pendingLocalApply = false;
        private bool _pendingSyncAfterApply = false;
        private int _streamingModelHash = 0;
        private DateTime _streamingStartedAt = DateTime.MinValue;
        private bool _wasDead = false;

        private struct AppliedRemoteState
        {
            public int PedHandle;
            public int ProfileHash;
            public int ModelHash;
            public long LastFaceCheckMs;
        }

        // Remote player profiles and the appearance applied to each streamed ped.
        private readonly Dictionary<int, CharProfile> _remoteProfiles = new Dictionary<int, CharProfile>();
        private readonly Dictionary<int, int> _remoteProfileHashes = new Dictionary<int, int>();
        private readonly Dictionary<int, AppliedRemoteState> _appliedRemoteStates = new Dictionary<int, AppliedRemoteState>();

        // Local appearance change-tracking cache (preserves battle decals/blood)
        private int _lastLocalAppliedPedHandle = 0;
        private int _lastLocalAppliedProfileHash = 0;
        private int _lastLocalAppliedModelHash = 0;
        private bool _wasInVehicleLocal = false;

        // Native LemonUI pool & menus
        private ObjectPool _studioPool = null;
        private NativeMenu _studioMain = null;
        private NativeMenu _outfitSlotsMenu = null;
        private NativeMenu _presetsMenu = null;
        private readonly Dictionary<int, SavedOutfitSlot> _savedOutfitSlots = new Dictionary<int, SavedOutfitSlot>();
        private readonly Dictionary<int, NativeListItem<string>> _uiOutfitSlotItems = new Dictionary<int, NativeListItem<string>>();
        private NativeCheckboxItem _uiAutoProtagOutfitsChk = null;
        private bool _autoSwitchProtagOutfits = false;
        private int _lastAutoProtagSlot = 0;
        private DateTime _lastAutoProtagTick = DateTime.MinValue;
        private NativeMenu _faceMenu = null;
        private NativeMenu _clothingMenu = null;
        private NativeMenu _gearMenu = null;
        private NativeMenu _propsMenu = null;
        private bool _syncingStudioUi = false;

        private NativeCheckboxItem _uiEnabledChk = null;
        private NativeListItem<string> _uiGenderList = null;
        private NativeListItem<string> _uiVoiceList = null;
        private NativeListItem<string> _uiStoryPedList = null;
        private int _voicePreviewCycle = 0;
        private NativeListItem<string> _uiFatherList = null;
        private NativeListItem<string> _uiMotherList = null;
        private NativeSliderItem _uiShapeMix = null;
        private NativeSliderItem _uiSkinMix = null;
        private NativeSliderItem _uiHairDraw = null;
        private NativeSliderItem _uiHairCol = null;
        private NativeSliderItem _uiHairHi = null;
        private NativeListItem<string> _uiEyeCol = null;
        private NativeSliderItem _uiBeard = null;
        private NativeSliderItem _uiBeardCol = null;
        private NativeSliderItem _uiEyebrows = null;
        private NativeSliderItem _uiEyebrowCol = null;
        private NativeSliderItem _uiMakeup = null;
        private NativeSliderItem _uiLipstick = null;
        private NativeSliderItem _uiLipstickCol = null;
        private readonly Dictionary<int, NativeSliderItem> _uiCompDraw = new Dictionary<int, NativeSliderItem>();
        private readonly Dictionary<int, NativeSliderItem> _uiCompTex = new Dictionary<int, NativeSliderItem>();
        private readonly Dictionary<int, NativeSliderItem> _uiPropDraw = new Dictionary<int, NativeSliderItem>();
        private readonly Dictionary<int, NativeSliderItem> _uiPropTex = new Dictionary<int, NativeSliderItem>();
        private readonly Random _rng = new Random();
        private PersonalGarageController _personalGarage;
        private OnlineBackportController _onlineBackport;

        public override void OnStart()
        {
            _running = true;
            _personalGarage = new PersonalGarageController(
                () => _running,
                () => _isHostRole,
                () => _roleKnown,
                RequestShopPurchase,
                OpenStudio);
            _onlineBackport = new OnlineBackportController(
                () => _running,
                () => _isHostRole,
                RequestShopPurchase);
            CoopSessionBus.StopStudio = OnStop;
            CoopSessionBus.OpenStudio = OpenStudio;
            CoopSessionBus.CloseStudio = CloseStudioSilently;
            CoopSessionBus.OpenPersonalGarage = () => _personalGarage?.OpenMainMenu();
            CoopSessionBus.OpenOnlineShop = () => _onlineBackport?.OpenMainMenu();
            CoopSessionBus.HasFreemodeProfile = HasFreemodeProfile;
            LoadSavedOutfitSlotsFromDisk();
            UpdateSharedFreemodeFlags();

            CoopSessionBus.RoleChanged += OnRoleSessionChanged;
            API.RegisterCustomEventHandler(EVT_CHAR_LOAD, OnCharLoadReceived);
            API.RegisterCustomEventHandler(EVT_CHAR_SYNC, OnCharSyncReceived);
            API.RegisterCustomEventHandler(CoopEvents.GarageLoad, _personalGarage.OnGarageLoadReceived);

            API.QueueAction(() =>
            {
                if (!_running) return;
                API.Events.OnTick += OnTick;
                API.Events.OnKeyDown += OnKeyDown;

                // Only request profile once protocol HELLO has succeeded and RoleSession has assigned a role
                if (API.IsOnServer && _roleKnown)
                {
                    SendProfileRequest();
                }
            });
        }

        public override void OnStop()
        {
            _running = false;
            CoopSessionBus.RoleChanged -= OnRoleSessionChanged;
            _streamingModelHash = 0;

            try
            {
                API.Events.OnTick -= OnTick;
                API.Events.OnKeyDown -= OnKeyDown;
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("CharacterStudio.OnStop", ex);
            }

#if GRANDCOOP_DEVTOOLS
            RageCoopBridge.UnregisterScriptHandlers(typeof(StoryCoopCharacterStudio));
#endif

            if (CoopSessionBus.OpenStudio == OpenStudio)
            {
                CoopSessionBus.ClearStudioHooks();
            }
            IsLocalFreemodeActive = false;
            lock (_sharedFreemodeLock) { _sharedFreemodePlayerIds.Clear(); }

            // RAGECOOP invokes OnStop from the network thread on disconnect; marshal all GTA native/menu cleanup onto the script thread.
            API.QueueAction(() =>
            {
                try
                {
                    API.Events.OnTick -= OnTick;
                    API.Events.OnKeyDown -= OnKeyDown;
                    if (_studioPool != null) _studioPool.HideAll();
                    if (_shopPool != null) _shopPool.HideAll();
                    _personalGarage?.ResetAndCleanup();
                    _onlineBackport?.ResetAndCleanup();
                }
                catch (Exception ex) { CoopLog.WarnThrottled("CharacterStudio.OnStop.Queued", ex); }
            });
        }

        private bool IsSupersededByNewerVersion()
        {
            ClientResource res = CurrentResource;
            return res != null && res.Scripts != null && !res.Scripts.Contains(this);
        }

        public void OpenStudio()
        {
            if (!_running || IsSupersededByNewerVersion()) return;
            API.QueueAction(() =>
            {
                if (!_running) return;
                if (_isHostRole)
                {
                    Notification.PostTicker("~y~Character Studio:~w~ Mission Host must play as Michael, Franklin, or Trevor so story missions work. Custom Online characters are for Co-op Partners.", false);
                    return;
                }
                EnsureStudioMenusInitialized();
                if (_shopPool != null) _shopPool.HideAll();
                RememberCurrentStoryPed();
                SyncStudioUiFromProfile();
                if (_studioMain != null) _studioMain.Visible = true;
            });
        }

        private void CloseStudioSilently()
        {
            if (_studioPool != null) _studioPool.HideAll();
            if (_shopPool != null) _shopPool.HideAll();
            _personalGarage?.HideAllMenus();
            _onlineBackport?.HideAllMenus();
        }

        // ============================================================
        // NETWORK HANDLERS
        // ============================================================
        private void SendProfileRequest()
        {
            _profileRequested = true;
            _reqAttempts++;
            _lastReqSentAt = DateTime.UtcNow;
            API.SendCustomEvent(EVT_CHAR_REQ, API.LocalPlayerID);
        }

        private void SaveAndSyncProfile(bool showNotification)
        {
            if (!_profileLoadedFromServer) return;
            _dirty = false;
            SyncActualWornComponentsIntoProfile();
            UpdateSharedFreemodeFlags();
            string data = _profile.Serialize();
            _lastLiveSyncSentAt = DateTime.UtcNow;

            if (API.IsOnServer)
            {
                API.SendCustomEvent(EVT_CHAR_SAVE, data, API.LocalPlayerID);
            }

            if (showNotification)
            {
                if (_profile.Enabled)
                {
                    Notification.PostTicker("~g~Character Studio:~w~ Saved & synced custom Online look!", false);
                }
                else
                {
                    Notification.PostTicker("~y~Character Studio:~w~ Saved preference (Story Protagonist).", false);
                }
            }
        }

        private int GetStoryTargetModelHash()
        {
            if (_profile != null)
            {
                if (_profile.StoryPed == 1) return HashFranklin;
                if (_profile.StoryPed == 2) return HashTrevor;
            }
            return HashMichael;
        }

        private void OnRoleSessionChanged(bool hadRole, bool wasHost, bool isHost, int hostId)
        {
            if (!_running) return;
            _lastAutoProtagSlot = 0;
            if (hostId != 0) _appliedRemoteStates.Remove(hostId);
            UpdateSharedFreemodeFlags();

            if (API.IsOnServer && !_profileLoadedFromServer && !_profileRequested)
            {
                SendProfileRequest();
            }

            if (isHost)
            {
                if (_studioPool != null) _studioPool.HideAll();
                Ped me = Game.Player.Character;
                if (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
                {
                    _pendingLocalApply = true;
                    _pendingSyncAfterApply = false;
                    Notification.PostTicker("~y~Grand Coop V:~w~ Mission Host uses Story Protagonist (Michael/Franklin/Trevor) so story missions trigger. Your Online character stays saved for Partner mode.", false);
                }
            }
            else
            {
                // Partner role: apply saved custom GTA Online character automatically!
                if (_profileLoadedFromServer && _profile != null && _profile.Enabled)
                {
                    Ped me = Game.Player.Character;
                    bool needApply = (!hadRole || wasHost) || (me != null && me.Exists() && !IsFreemodeModel(me.Model.Hash));
                    if (needApply)
                    {
                        RememberCurrentStoryPed();
                        _pendingLocalApply = true;
                        _pendingSyncAfterApply = true;
                        if (hadRole && wasHost)
                        {
                            Notification.PostTicker("~g~Character Studio:~w~ Restored your saved GTA Online character! (~y~F6~w~ to edit)", false);
                        }
                    }
                }
            }
        }

        private void OnCharLoadReceived(CustomEventReceivedArgs e)
        {
            if (!_running || e == null || e.Args == null || e.Args.Length < 1) return;
            string raw = e.Args[0] as string ?? "";

            API.QueueAction(() =>
            {
                if (!_running) return;
                _profileLoadedFromServer = true;

                if (string.IsNullOrWhiteSpace(raw))
                {
                    _profile = CharProfile.CreateDefault(0);
                    _dirty = false;
                    ApplyPersistedVoicePreference();
                    UpdateSharedFreemodeFlags();
                    if (_studioPool != null) SyncStudioUiFromProfile();

                    if (_profile.Enabled && _roleKnown && !_isHostRole)
                    {
                        RememberCurrentStoryPed();
                        _pendingLocalApply = true;
                        _pendingSyncAfterApply = true;
                        Notification.PostTicker("~g~Character Studio:~w~ Custom Online character active! Press ~y~F6~w~ to customize.", false);
                    }
                    return;
                }

                _profile = CharProfile.Deserialize(raw);
                _dirty = false;
                ApplyPersistedVoicePreference();
                UpdateSharedFreemodeFlags();
                if (_studioPool != null) SyncStudioUiFromProfile();

                if (_profile.Enabled && _roleKnown && !_isHostRole)
                {
                    RememberCurrentStoryPed();
                    _pendingLocalApply = true;
                    _pendingSyncAfterApply = true;
                    Notification.PostTicker("~g~Character Studio:~w~ Loaded your saved GTA Online character! (~y~F6~w~ to edit)", false);
                }
            });
        }

        private static int ComputeProfileHash(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return 0;
            // Strip ";wp=..." weapon loadout suffix so ammo/weapon updates don't re-apply remote ped appearance
            int wpIdx = raw.IndexOf(";wp=", StringComparison.Ordinal);
            int len = (wpIdx >= 0) ? wpIdx : raw.Length;
            unchecked
            {
                const uint fnvPrime = 16777619u;
                uint h = 2166136261u;
                for (int i = 0; i < len; i++)
                {
                    h ^= (uint)raw[i];
                    h *= fnvPrime;
                }
                return (int)h;
            }
        }

        private void UpdateSharedFreemodeFlags()
        {
            bool localActive = !_isHostRole && _profile != null && _profile.Enabled;
            IsLocalFreemodeActive = localActive;
            CoopSessionBus.IsLocalFreemodeActive = localActive;

            lock (_sharedFreemodeLock)
            {
                _sharedFreemodePlayerIds.Clear();
                _sharedVoiceByPlayerId.Clear();
                if (API.LocalPlayerID != 0 && _profile != null)
                {
                    if (localActive) _sharedFreemodePlayerIds.Add(API.LocalPlayerID);
                    _sharedVoiceByPlayerId[API.LocalPlayerID] = _profile.Voice;
                }
                foreach (KeyValuePair<int, CharProfile> kv in _remoteProfiles)
                {
                    if (kv.Key == _currentHostPlayerId) continue;
                    if (kv.Value != null)
                    {
                        if (kv.Value.Enabled) _sharedFreemodePlayerIds.Add(kv.Key);
                        _sharedVoiceByPlayerId[kv.Key] = kv.Value.Voice;
                    }
                }
            }
        }

        private void OnCharSyncReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !CharSyncMessage.TryDecode(e?.Args, out CharSyncMessage msg)) return;
            int senderId = msg.SenderId;
            string raw = msg.ProfileData;

            API.QueueAction(() =>
            {
                if (!_running) return;
                if (senderId == API.LocalPlayerID) return;

                if (string.IsNullOrWhiteSpace(raw))
                {
                    _remoteProfiles.Remove(senderId);
                    _remoteProfileHashes.Remove(senderId);
                    _appliedRemoteStates.Remove(senderId);
                    UpdateSharedFreemodeFlags();
                    return;
                }

                CharProfile remote = CharProfile.Deserialize(raw);
                if (!remote.Enabled)
                {
                    _remoteProfiles.Remove(senderId);
                    _remoteProfileHashes.Remove(senderId);
                    _appliedRemoteStates.Remove(senderId);
                    UpdateSharedFreemodeFlags();
                    return;
                }

                int revHash = ComputeProfileHash(raw);
                _remoteProfiles[senderId] = remote;
                _remoteProfileHashes[senderId] = revHash;
                UpdateSharedFreemodeFlags();

                ApplyRemoteProfileIfNeeded(senderId, remote, revHash);
            });
        }

        // ============================================================
        // MAIN TICK & NON-BLOCKING MODEL APPLY
        // ============================================================
        private void OnTick()
        {
            if (!_running) return;

            if (IsSupersededByNewerVersion())
            {
                OnStop();
                return;
            }

            if (!API.IsOnServer)
            {
                _profileRequested = false;
                _profileLoadedFromServer = false;
                _reqAttempts = 0;
                return;
            }

            DateTime now = DateTime.UtcNow;

            // Handshake retry until server replies with EVT_CHAR_LOAD (only after protocol HELLO / role assignment)
            if (_roleKnown && !_profileLoadedFromServer && _reqAttempts < 10)
            {
                if (!_profileRequested || (now - _lastReqSentAt).TotalSeconds >= 2.0)
                {
                    SendProfileRequest();
                }
            }

            // Detect death -> respawn transition to safely re-apply custom Freemode character (Partners only)
            Ped me = Game.Player.Character;
            if (me != null && me.Exists())
            {
                bool deadNow = me.IsDead || !Game.Player.IsAlive;
                if (_wasDead && !deadNow && !_isHostRole && _profile.Enabled)
                {
                    _pendingLocalApply = true;
                }
                _wasDead = deadNow;

                // Exiting a vehicle can leave a hat/helmet stripped (especially after an in-car auto-swap):
                // nudge local prop maintenance immediately on exit.
                bool inVehNow = me.IsInVehicle();
                if (_wasInVehicleLocal && !inVehNow && !_isHostRole && _profile.Enabled)
                {
                    _lastLocalMaintainTick = DateTime.MinValue;
                }
                _wasInVehicleLocal = inVehNow;
            }

            // Handle deferred / non-blocking model request & swap
            TickPendingLocalApply(now);

            // Fast remote player enforcement (every 150ms) so RAGECOOP's 8-bit byte Clothes full-sync
            // never leaves DLC drawables >= 256 visibly wrapped; no-op when drawables already match.
            if ((now - _lastRemoteSyncTick).TotalMilliseconds >= 150.0)
            {
                _lastRemoteSyncTick = now;
                EnforceRemoteProfiles();
            }

            // Periodic local overlay/hair maintenance (every 2.5s when already on Freemode ped as Partner)
            if (!_isHostRole && _profileLoadedFromServer && _profile.Enabled && !_pendingLocalApply && (now - _lastLocalMaintainTick).TotalMilliseconds >= 2500.0)
            {
                _lastLocalMaintainTick = now;
                MaintainLocalFreemodeAppearance();
            }

            // Optional auto-switch of Saved Outfit Slots 1-3 (Michael/Franklin/Trevor) following Host's protagonist
            if (_roleKnown && !_isHostRole && _profileLoadedFromServer && _autoSwitchProtagOutfits && _profile.Enabled && !_pendingLocalApply &&
                (now - _lastAutoProtagTick).TotalMilliseconds >= 400.0)
            {
                _lastAutoProtagTick = now;
                TickAutoProtagonistOutfitSwitch();
            }

            // Debounced live save & sync flush while editing in Studio
            if (_dirty && !_pendingLocalApply && (now - _lastLiveSyncSentAt).TotalMilliseconds >= 1500.0)
            {
                SaveAndSyncProfile(false);
            }

            // Native E-to-Interact Co-op Shops for Partners (Ammu-Nation, LSC, 24/7, Clothing/Barber/Tattoo)
            // Keeps Partner's GTA Online character 100% intact — NEVER morphs into Michael!
            if (!_isHostRole && _roleKnown &&
                (_personalGarage == null || !_personalGarage.AreAnyMenusVisible) &&
                (_onlineBackport == null || !_onlineBackport.AreAnyMenusVisible))
            {
                TickCoopShops();
            }

            bool studioOrShopOpen = (_studioPool != null && _studioPool.AreAnyVisible) || (_shopPool != null && _shopPool.AreAnyVisible);
            _personalGarage?.Tick(now, studioOrShopOpen || (_onlineBackport != null && _onlineBackport.AreAnyMenusVisible));
            _onlineBackport?.Tick(now, studioOrShopOpen || (_personalGarage != null && _personalGarage.AreAnyMenusVisible));

            // Process LemonUI F6 Studio & Co-op Shop menus
            if (_studioPool != null)
            {
                try { _studioPool.Process(); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopCharacterStudio.ProcessStudioPool", coopEx); }
            }
            if (_shopPool != null)
            {
                try { _shopPool.Process(); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopCharacterStudio.ProcessShopPool", coopEx); }
            }
        }

        private bool IsSafeToSwapModel()
        {
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
                return false;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead || !Game.Player.IsAlive)
                return false;

            return true;
        }

        // ============================================================

        private void TickPendingLocalApply(DateTime now)
        {
            if (!_pendingLocalApply) return;
            if (!IsSafeToSwapModel()) return;

            Ped me = Game.Player.Character;
            int targetHash = _isHostRole ? GetStoryTargetModelHash() : _profile.TargetModelHash;

            // If we're already on the target model, just apply appearance immediately (no swap needed!)
            if (me.Model.Hash == targetHash)
            {
                if (_streamingModelHash != 0)
                {
                    Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, _streamingModelHash);
                    _streamingModelHash = 0;
                }

                if (_profile.Enabled && IsFreemodeModel(me.Model.Hash))
                {
                    ApplyFreemodeAppearanceToPed(me, _profile, true);
                    _lastLocalAppliedPedHandle = me.Handle;
                    _lastLocalAppliedProfileHash = ComputeProfileHash(_profile.Serialize());
                    _lastLocalAppliedModelHash = me.Model.Hash;
                }
                UpdateSharedFreemodeFlags();

                _pendingLocalApply = false;
                if (_pendingSyncAfterApply)
                {
                    _pendingSyncAfterApply = false;
                    SaveAndSyncProfile(false);
                }
                return;
            }

            // Non-blocking model streaming
            if (_streamingModelHash != targetHash)
            {
                if (_streamingModelHash != 0)
                {
                    Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, _streamingModelHash);
                }
                _streamingModelHash = targetHash;
                _streamingStartedAt = now;
                Function.Call(Hash.REQUEST_MODEL, targetHash);
                return;
            }

            if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, targetHash))
            {
                if ((now - _streamingStartedAt).TotalSeconds > 8.0)
                {
                    Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, targetHash);
                    _streamingModelHash = 0;
                    _pendingLocalApply = false;
                    Notification.PostTicker("~r~Character Studio:~w~ Model failed to stream in time.", false);
                }
                return;
            }

            // Model is loaded! Swap cleanly while preserving weapons, health, armor & vehicle seat.
            SwapPlayerModelSafely(targetHash);
            _streamingModelHash = 0;
            _pendingLocalApply = false;

            if (_pendingSyncAfterApply)
            {
                _pendingSyncAfterApply = false;
                SaveAndSyncProfile(false);
            }
        }

        private void SwapPlayerModelSafely(int targetHash)
        {
            PlayerModelService.SwapPlayerModel(
                targetHash,
                preserveWeapons: true,
                requestSyncIfNeeded: false,
                onNewPedReady: newPed =>
                {
                    if (_profile.Enabled && IsFreemodeModel(newPed.Model.Hash))
                    {
                        ApplyFreemodeAppearanceToPed(newPed, _profile, true);
                        _lastLocalAppliedPedHandle = newPed.Handle;
                        _lastLocalAppliedProfileHash = ComputeProfileHash(_profile.Serialize());
                        _lastLocalAppliedModelHash = newPed.Model.Hash;
                    }
                    UpdateSharedFreemodeFlags();
                });
        }

        private void RememberCurrentStoryPed()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            int h = me.Model.Hash;
            if (h == HashMichael) _profile.StoryPed = 0;
            else if (h == HashFranklin) _profile.StoryPed = 1;
            else if (h == HashTrevor) _profile.StoryPed = 2;
        }

        // ============================================================
        // FREEMODE APPEARANCE APPLICATION (LOCAL & REMOTE)
        // ============================================================
        private static bool IsFreemodeModel(int modelHash)
        {
            return modelHash == HashFreemodeMale || modelHash == HashFreemodeFemale;
        }

        private bool SyncActualWornComponentsIntoProfile()
        {
            if (!_profileLoadedFromServer || _isHostRole || _profile == null || !_profile.Enabled) return false;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead || me.Model.Hash != _profile.TargetModelHash) return false;

            bool changed = false;
            int h = me.Handle;
            for (int i = 0; i < ClothingComponentIds.Length; i++)
            {
                int c = ClothingComponentIds[i];
                int actualD = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, h, c);
                int actualT = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, h, c);
                if (actualD < 0) continue;
                int clampedT = Math.Max(0, actualT);
                if (actualD == _profile.CompDraw[c] && clampedT == _profile.CompTex[c]) continue;

                // If GTA V silently rejected an empty/invalid DLC drawable slot or auto-redirected a hood/hat top,
                // keep _profile aligned with the ped's actual worn drawable so remote peers don't stay wrapped via 8-bit ped sync.
                bool configuredValid = Function.Call<bool>(
                    Hash.IS_PED_COMPONENT_VARIATION_VALID, h, c, _profile.CompDraw[c], Math.Max(0, _profile.CompTex[c]));
                if (SavedOutfitSlotStore.ShouldAdoptActualWornComponent(_profile.CompDraw[c], _profile.CompTex[c], actualD, clampedT, configuredValid))
                {
                    _profile.CompDraw[c] = actualD;
                    _profile.CompTex[c] = clampedT;
                    changed = true;
                }
            }
            return changed;
        }

        private void MaintainLocalFreemodeAppearance()
        {
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
                return;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;
            if (!IsFreemodeModel(me.Model.Hash)) return;

            if (SyncActualWornComponentsIntoProfile())
            {
                _lastLocalAppliedPedHandle = me.Handle;
                _lastLocalAppliedProfileHash = ComputeProfileHash(_profile.Serialize());
                _lastLocalAppliedModelHash = me.Model.Hash;
                SaveAndSyncProfile(false);
                return;
            }

            int curProfileHash = ComputeProfileHash(_profile.Serialize());
            if (_lastLocalAppliedPedHandle == me.Handle &&
                _lastLocalAppliedProfileHash == curProfileHash &&
                _lastLocalAppliedModelHash == me.Model.Hash &&
                me.Model.Hash == _profile.TargetModelHash)
            {
                bool inVeh = me.IsInVehicle();
                if (HasLocalPropMismatch(me.Handle, _profile, inVeh))
                {
                    ApplyClothingAndPropsOnly(me.Handle, _profile, inVeh);
                }
                return;
            }

            ApplyFreemodeAppearanceToPed(me, _profile, _lastLocalAppliedPedHandle != me.Handle || _lastLocalAppliedModelHash != me.Model.Hash);
            _lastLocalAppliedPedHandle = me.Handle;
            _lastLocalAppliedProfileHash = curProfileHash;
            _lastLocalAppliedModelHash = me.Model.Hash;
        }

        private static bool HasLocalPropMismatch(int h, CharProfile p, bool isInVehicle)
        {
            for (int i = 0; i < PropSlotIds.Length; i++)
            {
                int slot = PropSlotIds[i];
                int d = p.PropDraw[slot];
                int t = 0;
                if (d >= 0)
                {
                    int maxDraw = Function.Call<int>(Hash.GET_NUMBER_OF_PED_PROP_DRAWABLE_VARIATIONS, h, slot);
                    if (maxDraw <= 0)
                    {
                        d = -1;
                    }
                    else
                    {
                        d = Clamp(d, 0, maxDraw - 1);
                        int maxTex = Function.Call<int>(Hash.GET_NUMBER_OF_PED_PROP_TEXTURE_VARIATIONS, h, slot, d);
                        t = maxTex > 0 ? Clamp(p.PropTex[slot], 0, maxTex - 1) : 0;
                    }
                }
                int curD = Function.Call<int>(Hash.GET_PED_PROP_INDEX, h, slot);
                int curT = curD >= 0 ? Function.Call<int>(Hash.GET_PED_PROP_TEXTURE_INDEX, h, slot) : -1;
                bool wearingHelmet = slot == 0 && Function.Call<bool>(Hash.IS_PED_WEARING_HELMET, h);
                if (SavedOutfitSlotStore.ShouldReapplyLocalProp(slot, d, t, curD, curT, isInVehicle, wearingHelmet))
                {
                    return true;
                }
            }
            return false;
        }

        private void TickAutoProtagonistOutfitSwitch()
        {
            if (_currentHostPlayerId == 0) return;
            if (_studioPool != null && _studioPool.AreAnyVisible) return;
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING)) return;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead || !IsFreemodeModel(me.Model.Hash)) return;

            Ped hostPed = GetRemotePlayerPed(_currentHostPlayerId);
            if (hostPed == null || !hostPed.Exists()) return;

            int targetSlot = SavedOutfitSlotStore.GetAutoSlotForHostProtagonist(hostPed.Model.Hash);
            if (targetSlot == 0 || targetSlot == _lastAutoProtagSlot) return;

            _lastAutoProtagSlot = targetSlot;
            if (!_savedOutfitSlots.TryGetValue(targetSlot, out SavedOutfitSlot saved) || saved == null) return;

            saved.ApplyTo(_profile.CompDraw, _profile.CompTex, _profile.PropDraw, _profile.PropTex);
            MarkModifiedAndApply(true);
            SyncStudioUiFromProfile();
            string label = SavedOutfitSlotStore.GetProtagonistLabelForSlot(targetSlot) ?? ("Slot " + targetSlot);
            Notification.PostTicker("~g~Outfit Auto-Switch:~w~ Equipped Slot " + targetSlot + " (" + label + ").", false);
        }

        private void ApplyRemoteProfileIfNeeded(int playerId, CharProfile prof, int profileHash)
        {
            if (prof == null || !prof.Enabled) return;
            if (_currentHostPlayerId != 0 && playerId == _currentHostPlayerId)
            {
                _appliedRemoteStates.Remove(playerId);
                return;
            }

            Ped rp = GetRemotePlayerPed(playerId);
            if (rp == null || !rp.Exists()) return;

            int pedModel = rp.Model.Hash;
            if (!IsFreemodeModel(pedModel) || pedModel != prof.TargetModelHash)
            {
                // Wait for the streamed model to match the profile before writing model-specific variations.
                _appliedRemoteStates.Remove(playerId);
                return;
            }

            long nowMs = _remoteAppearanceClock.ElapsedMilliseconds;
            if (_appliedRemoteStates.TryGetValue(playerId, out AppliedRemoteState previous) &&
                previous.PedHandle == rp.Handle && previous.ProfileHash == profileHash && previous.ModelHash == pedModel)
            {
                // RAGECOOP can overwrite local clothing variations on the same streamed handle.
                ApplyClothingAndPropsOnly(rp.Handle, prof);
                if (nowMs - previous.LastFaceCheckMs >= RemoteFaceCheckIntervalMs)
                {
                    ApplyFreemodeFace(rp.Handle, prof, !HeadBlendMatches(rp.Handle, prof));
                    previous.LastFaceCheckMs = nowMs;
                    _appliedRemoteStates[playerId] = previous;
                }
                return;
            }

            ApplyFreemodeAppearanceToPed(rp, prof, true);
            _appliedRemoteStates[playerId] = new AppliedRemoteState
            {
                PedHandle = rp.Handle,
                ProfileHash = profileHash,
                ModelHash = pedModel,
                LastFaceCheckMs = nowMs
            };
        }

        private void EnforceRemoteProfiles()
        {
            if (_remoteProfiles.Count == 0) return;

            // Prune stale applied-state entries for players no longer connected
            if (_appliedRemoteStates.Count > 0)
            {
                try
                {
                    Dictionary<int, RageCoop.Client.Player> players = API.Players;
                    if (players != null)
                    {
                        List<int> drop = null;
                        foreach (int pid in _appliedRemoteStates.Keys)
                        {
                            if (!players.ContainsKey(pid))
                            {
                                if (drop == null) drop = new List<int>();
                                drop.Add(pid);
                            }
                        }
                        if (drop != null)
                        {
                            for (int i = 0; i < drop.Count; i++) _appliedRemoteStates.Remove(drop[i]);
                        }
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopCharacterStudio.EnforceRemoteProfiles", coopEx); }
            }

            foreach (KeyValuePair<int, CharProfile> kv in _remoteProfiles)
            {
                if (kv.Key == API.LocalPlayerID) continue;
                CharProfile prof = kv.Value;
                if (prof == null || !prof.Enabled) continue;

                int revHash;
                if (!_remoteProfileHashes.TryGetValue(kv.Key, out revHash))
                {
                    revHash = ComputeProfileHash(prof.Serialize());
                    _remoteProfileHashes[kv.Key] = revHash;
                }

                ApplyRemoteProfileIfNeeded(kv.Key, prof, revHash);
            }
        }

        private static void ApplyFreemodeAppearanceToPed(Ped ped, CharProfile p, bool applyHeadBlend)
        {
            if (ped == null || !ped.Exists() || p == null || !IsFreemodeModel(ped.Model.Hash) ||
                ped.Model.Hash != p.TargetModelHash) return;
            ApplyFreemodeFace(ped.Handle, p, applyHeadBlend);
            ApplyClothingAndPropsOnly(ped.Handle, p);
        }

        // GET_PED_HEAD_BLEND_DATA writes ten fields in eight-byte native slots (0x50 bytes).
        // The tenth (IsParent) must be in the buffer: a 72-byte buffer lets the game write past it.
        [StructLayout(LayoutKind.Explicit, Size = HeadBlendDataSize)]
        private struct HeadBlendData
        {
            [FieldOffset(0)] public int ShapeFirst;
            [FieldOffset(8)] public int ShapeSecond;
            [FieldOffset(16)] public int ShapeThird;
            [FieldOffset(24)] public int SkinFirst;
            [FieldOffset(32)] public int SkinSecond;
            [FieldOffset(40)] public int SkinThird;
            [FieldOffset(48)] public float ShapeMix;
            [FieldOffset(56)] public float SkinMix;
            [FieldOffset(64)] public float ThirdMix;
            [FieldOffset(72)] public int IsParent;
        }

        private const int HeadBlendDataSize = 80;

        private static bool HeadBlendMatches(int handle, CharProfile profile)
        {
            IntPtr data = Marshal.AllocHGlobal(Marshal.SizeOf<HeadBlendData>());
            try
            {
                if (!Function.Call<bool>(Hash.GET_PED_HEAD_BLEND_DATA, handle, data)) return false;
                var blend = Marshal.PtrToStructure<HeadBlendData>(data);
                int father = Clamp(profile.Father, 0, 45);
                int mother = Clamp(profile.Mother, 0, 45);
                return blend.ShapeFirst == father && blend.ShapeSecond == mother && blend.ShapeThird == 0 &&
                       blend.SkinFirst == father && blend.SkinSecond == mother && blend.SkinThird == 0 &&
                       Math.Abs(blend.ShapeMix - Clamp(profile.ShapeMix, 0, 100) / 100f) < 0.005f &&
                       Math.Abs(blend.SkinMix - Clamp(profile.SkinMix, 0, 100) / 100f) < 0.005f &&
                       Math.Abs(blend.ThirdMix) < 0.005f;
            }
            finally
            {
                Marshal.FreeHGlobal(data);
            }
        }

        private static void ApplyFreemodeFace(int handle, CharProfile profile, bool applyHeadBlend)
        {
            if (applyHeadBlend)
            {
                float shapeMix = Clamp(profile.ShapeMix, 0, 100) / 100f;
                float skinMix = Clamp(profile.SkinMix, 0, 100) / 100f;
                int father = Clamp(profile.Father, 0, 45);
                int mother = Clamp(profile.Mother, 0, 45);
                Function.Call(Hash.SET_PED_HEAD_BLEND_DATA, handle, father, mother, 0, father, mother, 0, shapeMix, skinMix, 0f, false);
            }

            int maxHair = Math.Max(1, Function.Call<int>(Hash.GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS, handle, 2));
            int hair = Clamp(profile.HairDrawable, 0, maxHair - 1);
            if (Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, handle, 2) != hair)
                Function.Call(Hash.SET_PED_COMPONENT_VARIATION, handle, 2, hair, 0, 0);

            // Story Mode natives expose the palette, but no per-ped getter for the applied hair tints.
            Function.Call(Hash.SET_PED_HAIR_TINT, handle, Clamp(profile.HairColor, 0, 63), Clamp(profile.HairHighlight, 0, 63));
            int eyeColor = Clamp(profile.EyeColor, 0, 31);
            if (applyHeadBlend || Function.Call<int>(Hash.GET_HEAD_BLEND_EYE_COLOR, handle) != eyeColor)
                Function.Call(Hash.SET_HEAD_BLEND_EYE_COLOR, handle, eyeColor);

            ApplyHeadOverlay(handle, 1, profile.Beard < 0 ? 255 : Clamp(profile.Beard, 0, 28), 1f, 1, profile.BeardColor);
            ApplyHeadOverlay(handle, 2, Clamp(profile.Eyebrows, 0, 33), 1f, 1, profile.EyebrowColor);
            ApplyHeadOverlay(handle, 4, profile.Makeup < 0 ? 255 : Clamp(profile.Makeup, 0, 74), 0.85f);
            ApplyHeadOverlay(handle, 8, profile.Lipstick < 0 ? 255 : Clamp(profile.Lipstick, 0, 9), 0.85f, 2, profile.LipstickColor);
        }

        private static void ApplyHeadOverlay(int handle, int slot, int overlay, float opacity, int colorType = 0, int tint = 0)
        {
            // The overlay getter reports the index only. Reassert active overlays to repair opacity and tint.
            if (overlay != 255 || Function.Call<int>(Hash.GET_PED_HEAD_OVERLAY, handle, slot) != 255)
                Function.Call(Hash.SET_PED_HEAD_OVERLAY, handle, slot, overlay, overlay == 255 ? 0f : opacity);
            if (overlay != 255 && colorType != 0)
            {
                int color = Clamp(tint, 0, 63);
                Function.Call(Hash.SET_PED_HEAD_OVERLAY_TINT, handle, slot, colorType, color, color);
            }
        }

        private static void ApplyClothingAndPropsOnly(int h, CharProfile p, bool skipHeadProp = false)
        {
            for (int i = 0; i < ClothingComponentIds.Length; i++)
            {
                int c = ClothingComponentIds[i];
                int maxDraw = Function.Call<int>(Hash.GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS, h, c);
                if (maxDraw <= 0) continue;

                int d = Clamp(p.CompDraw[c], 0, maxDraw - 1);
                int maxTex = Function.Call<int>(Hash.GET_NUMBER_OF_PED_TEXTURE_VARIATIONS, h, c, d);
                int t = maxTex > 0 ? Clamp(p.CompTex[c], 0, maxTex - 1) : 0;

                int curD = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, h, c);
                int curT = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, h, c);
                if (curD != d || curT != t)
                {
                    Function.Call(Hash.SET_PED_COMPONENT_VARIATION, h, c, d, t, 0);
                }
            }

            for (int i = 0; i < PropSlotIds.Length; i++)
            {
                int slot = PropSlotIds[i];
                if (skipHeadProp && slot == 0) continue;
                int d = p.PropDraw[slot];
                int curD = Function.Call<int>(Hash.GET_PED_PROP_INDEX, h, slot);
                int curT = curD >= 0 ? Function.Call<int>(Hash.GET_PED_PROP_TEXTURE_INDEX, h, slot) : -1;
                bool wearingHelmet = slot == 0 && Function.Call<bool>(Hash.IS_PED_WEARING_HELMET, h);

                if (d < 0)
                {
                    if (SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(slot, -1, 0, curD, curT, wearingHelmet))
                    {
                        Function.Call(Hash.REMOVE_PED_HELMET, h, true);
                        Function.Call(Hash.CLEAR_PED_PROP, h, slot);
                    }
                    else if (curD >= 0)
                    {
                        Function.Call(Hash.CLEAR_PED_PROP, h, slot);
                    }
                    continue;
                }

                int maxDraw = Function.Call<int>(Hash.GET_NUMBER_OF_PED_PROP_DRAWABLE_VARIATIONS, h, slot);
                if (maxDraw <= 0)
                {
                    if (SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(slot, -1, 0, curD, curT, wearingHelmet))
                    {
                        Function.Call(Hash.REMOVE_PED_HELMET, h, true);
                        Function.Call(Hash.CLEAR_PED_PROP, h, slot);
                    }
                    else if (curD >= 0)
                    {
                        Function.Call(Hash.CLEAR_PED_PROP, h, slot);
                    }
                    continue;
                }

                d = Clamp(d, 0, maxDraw - 1);
                int maxTex = Function.Call<int>(Hash.GET_NUMBER_OF_PED_PROP_TEXTURE_VARIATIONS, h, slot, d);
                int t = maxTex > 0 ? Clamp(p.PropTex[slot], 0, maxTex - 1) : 0;

                if (curD != d || curT != t)
                {
                    if (SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(slot, d, t, curD, curT, wearingHelmet))
                    {
                        Function.Call(Hash.REMOVE_PED_HELMET, h, true);
                        Function.Call(Hash.CLEAR_PED_PROP, h, slot);
                    }
                    Function.Call(Hash.SET_PED_PROP_INDEX, h, slot, d, t, true);
                }
            }
        }

        private Ped GetRemotePlayerPed(int playerId)
        {
            try
            {
                Ped resolved = CoopSessionBus.ResolveRemotePlayerPed?.Invoke(playerId);
                if (resolved != null && resolved.Exists())
                {
                    return resolved;
                }
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null && players.ContainsKey(playerId))
                {
                    RageCoop.Client.Player pl = players[playerId];
                    if (pl != null && pl.Character != null && pl.Character.MainPed != null && pl.Character.MainPed.Exists())
                    {
                        if (pl.Position.LengthSquared() <= 1f || pl.Character.MainPed.Position.DistanceTo(pl.Position) < 35f)
                        {
                            return pl.Character.MainPed;
                        }
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopCharacterStudio.GetRemotePlayerPed", coopEx); }
            return null;
        }

    }
}
