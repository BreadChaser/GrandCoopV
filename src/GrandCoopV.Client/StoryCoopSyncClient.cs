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
    public partial class StoryCoopSyncClient : ClientScript
    {
        private const int SCRIPT_VER = CoopVersion.ProtocolVersion;
        private const int EVT_ROLE = CoopEvents.Role;
        private const int EVT_HOST_STATE = CoopEvents.HostState;
        private const int EVT_BUDDY_WANTED = CoopEvents.BuddyWanted;
        private const int EVT_DIALOGUE_START = CoopEvents.DialogueStart;
        private const int EVT_DIALOGUE_STOP = CoopEvents.DialogueStop;
        private const int EVT_CUTSCENE_START = CoopEvents.CutsceneStart;
        private const int EVT_CUTSCENE_STOP = CoopEvents.CutsceneStop;
        private const int EVT_DEBUG_LOG = CoopEvents.DebugLog;
        private const int EVT_HELLO = CoopEvents.Hello;
        private const int EVT_COOP_CMD = CoopEvents.CoopCmd;
        private const int EVT_WORLD_STATE = CoopEvents.WorldState;
        private const int EVT_MELEE_SWING = CoopEvents.MeleeSwing;
        private const int EVT_VEH_DAMAGE = CoopEvents.VehDamage;
        private const int EVT_OUTFIT_SYNC = CoopEvents.OutfitSync;
        private const int EVT_HOST_SWAP = CoopEvents.HostSwap;
        private const int EVT_CLIENT_HOTRELOAD = CoopEvents.ClientHotReload;

        private static readonly int[] MissionBlipSprites = new int[] { 1, 225, 226, 422, 423, 427 };

        private readonly RoleSessionController _roleSession = new RoleSessionController();
        private readonly PartnerSessionController _partnerSession = new PartnerSessionController();
        private readonly RemoteWeaponAttachmentSync _weaponCompSync = new RemoteWeaponAttachmentSync();
        private readonly VehicleCosmeticSync _vehCosmetics = new VehicleCosmeticSync();
        private readonly VehicleDoorStabilizer _vehDoorStabilizer = new VehicleDoorStabilizer();
        private readonly NpcAnimationSync _npcAnims = new NpcAnimationSync();
        private DoorSyncController _doorSync;
        private TowRopeSyncController _towRopeSync;
        private WorldStateSyncController _worldState;
        private MissionPropSyncController _missionProps;
        private MissionExplosionSyncController _explosions;
        private OutfitSyncController _outfitSync;
        private PartnerRadioHudController _radioHud;
        private HotReloadController _hotReload;

#if GRANDCOOP_DEVTOOLS
        public static void SetLoadedHashOverride(string hash) => HotReloadController.SetLoadedHashOverride(hash);
#endif
        private bool _running = false;
        private bool _roleKnown => _roleSession.RoleKnown;
        private bool _isHost => _roleSession.IsHost;
        private int _currentHostPlayerId => _roleSession.CurrentHostPlayerId;
        private int _syncPedGroupHash = 0;
        private RelationshipGroup _buddyGroup;

        // EntityPool reflection for 100% accurate synced-vs-local check & telemetry
        private MethodInfo _getPedByHandle = null;
        private MethodInfo _getVehicleByHandle = null;
        private FieldInfo _pedsByIdField = null;
        private FieldInfo _vehsByIdField = null;

        // Timers & telemetry counters
        private DateTime _lastTick200 = DateTime.MinValue;
        private DateTime _lastTick500 = DateTime.MinValue;
        private DateTime _lastHostSend = DateTime.MinValue;
        private DateTime _lastTriggerKill = DateTime.MinValue;
        private DateTime _lastMissionVehWarn = DateTime.MinValue;
        private DateTime _lastBuddyWantedSent = DateTime.MinValue;
        private DateTime _lastTelemSend = DateTime.MinValue;
        private DateTime _lastFullSyncBoost = DateTime.MinValue;
        private int _lastVehHandle = 0;
        private readonly MeleeSwingSync _meleeSync = new MeleeSwingSync();
        private readonly ScreenEffectAndParticipantSync _fxAndParticipant = new ScreenEffectAndParticipantSync();
        private readonly CompanionProtagonistSync _companions = new CompanionProtagonistSync();
        private PlayTogetherController _playTogether;
        private readonly PartnerMissionDirector _missionDirector = new PartnerMissionDirector();
        private readonly SpScriptRestorer _spScriptRestorer = new SpScriptRestorer();
        private readonly MissionTriggerGuard _missionTriggerGuard = new MissionTriggerGuard();
        private readonly PartnerKillAttribution _partnerKillAttribution = new PartnerKillAttribution();
        private DateTime _partnerRoleEnteredAt = DateTime.MinValue;
        private int _delPedsCount = 0;
        private int _delVehsCount = 0;

        // Host dialogue & cutscene capture state
        private int _dialogueBase = -1;
        private bool _dialogueDiscoveryDone = false;
        private readonly DialogueCaptureGate _dialogueGate = new DialogueCaptureGate();
        private readonly System.Diagnostics.Stopwatch _dialogueClock = System.Diagnostics.Stopwatch.StartNew();
        private bool _hostCutsceneActive = false;
        private string _hostCutsceneSentName = "";
        private int _lastHostCutsceneSec = -1;
        private DateTime _hostCutsceneStartTime = DateTime.MinValue;
        private bool _hostWaitControlAfterCutscene = false;
        private DateTime _hostCutsceneEndedAt = DateTime.MinValue;
        private DateTime _hostControlRegainedAt = DateTime.MinValue;

        // Host protagonist-switch & mission-warp detection state
        private int _lastHostTrackModelHash = 0;
        private Vector3 _lastHostTrackPos = Vector3.Zero;
        private bool _pendingHostSwitchRegroup = false;
        private DateTime _lastHostSwitchRegroupSentAt = DateTime.MinValue;

        // Partner smooth fade & auto-regroup state machine (post-cutscene & host protagonist switch)
        private enum SmoothRegroupPhase { Idle, FadingOut, WaitingAfterWarp, FadingIn }
        private SmoothRegroupPhase _smoothRegroupPhase = SmoothRegroupPhase.Idle;
        private DateTime _smoothRegroupStartedAt = DateTime.MinValue;
        private DateTime _smoothRegroupPhaseAt = DateTime.MinValue;
        private Vector3 _smoothRegroupTargetPos = Vector3.Zero;
        private bool _smoothRegroupHostInVeh = false;
        private int _smoothRegroupHostVehSyncId = 0;
        private int _smoothRegroupFreeSeatIdx = -1;
        private bool _smoothRegroupProtectApplied = false;
        private bool _smoothRegroupFrozePed = false;
        private DateTime _postCutsceneGroundWatchUntil = DateTime.MinValue;
        private DateTime _lastAirSnapAt = DateTime.MinValue;

        // Protected model sets live in RemotePedAnimStabilizer to keep StoryCoopSyncClient modular.
        private static HashSet<int> ProtectedStoryAllyModels => RemotePedAnimStabilizer.ProtectedStoryAllyModels;
        private static HashSet<int> ProtectedShopClerkModels => RemotePedAnimStabilizer.ProtectedShopClerkModels;

        // Buddy synced state
        private int _lastAppliedHostMoney = -1;
        private int _lastAppliedHostWanted = -1;
        private const double WantedClearSuppressSeconds = 3.5;
        private DateTime _wantedClearSuppressUntil = DateTime.MinValue; // ignore stale star echoes after a wanted clear
        private int _lastAppliedHostArmor = -1;
        private bool _protectedForHostCutscene = false;
        private readonly List<Blip> _syncedBlips = new List<Blip>();
        private string _lastBlipSignature = "";

        private readonly PartnerDialogueReplay _partnerDialogue = new PartnerDialogueReplay();
        private readonly PartnerBanterSync _partnerBanter = new PartnerBanterSync();
        private string _lastHostDialogueTag = "";
        private DateTime _hostDispatchLimitBoostUntilUtc = DateTime.MinValue;
        private int _lastAppliedHostVehLimit = -1;

        // Buddy pending native cutscene replay & auto-regroup / auto-respawn
        private string _pendingCutscene = "";
        private string _activeCutsceneName = "";
        private bool _pendingCutsceneUsedMask = false;
        private bool _pendingCutscenePlainRetry = false;
        private int _pendingCutsceneDeferredMask = 0;
        private DateTime _pendingCutsceneRequestedAt = DateTime.MinValue;
        private DateTime _lastCutsceneStartAt = DateTime.MinValue;
        private bool _buddyPlayingCutscene = false;
        private readonly List<Entity> _hiddenForCutscene = new List<Entity>();
        private readonly List<Vehicle> _collisionDisabledCutsceneVehs = new List<Vehicle>();
        private readonly HashSet<int> _hostPreCutsceneRemoteVehIds = new HashSet<int>();
        private readonly HashSet<int> _hostCutsceneSpawnedRemoteVehIds = new HashSet<int>();
        private readonly HashSet<int> _hostOriginatedVehIds = new HashSet<int>();
        private readonly HashSet<int> _hostOriginatedVehHandles = new HashSet<int>();
#if GRANDCOOP_DEVTOOLS
        private readonly BugReportController _bugReport = new BugReportController();
        private readonly WorldTelemetryCollector _worldTelemetry = new WorldTelemetryCollector();
#endif
        private readonly HashSet<int> _boostedAllyVehHandles = new HashSet<int>();
        private readonly HashSet<int> _reportedDeadAllyVehHandles = new HashSet<int>();
        private readonly Dictionary<string, DateTime> _diagCooldowns = new Dictionary<string, DateTime>();
        private readonly Dictionary<int, DateTime> _lastKillDupSentAt = new Dictionary<int, DateTime>();
        private int _dupVehKillsCount = 0;
        private int _dupNoColPairsCount = 0;
        private int _buddyHijackDropsCount = 0;
        private int _airSnapsCount = 0;
        private DateTime _buddyRegroupAt = DateTime.MinValue;
        private bool _buddyDowned = false;
        private DateTime _buddyDownedAt = DateTime.MinValue;
        private bool _hostWasDeadOrFadedInMission = false;
        private bool _hostControlRegroupIsMissionRespawn = false;
        private DateTime _hostLastMissionActiveAt = DateTime.MinValue;
        private DateTime _buddySpawnProtectUntil = DateTime.MinValue;
        private Vector3 _lastSeenHostPos = Vector3.Zero;
        private bool _suppressingLocalWorld = false;
        private bool _cleanWorldInitialized = false;

        public override void OnStart()
        {
            _running = true;
            _doorSync = new DoorSyncController(() => _running, () => _isHost, () => _lastSeenHostPos);
            _towRopeSync = new TowRopeSyncController();
            _worldState = new WorldStateSyncController(() => _running, () => _isHost, SendTelemetry);
            _missionProps = new MissionPropSyncController(() => _running, () => _isHost, GetRemotePlayerPed, SendTelemetry);
            _explosions = new MissionExplosionSyncController(() => _running, () => _isHost, SendTelemetry);
            _outfitSync = new OutfitSyncController(
                () => _running,
                () => _isHost,
                () => _buddyPlayingCutscene,
                GetRemotePlayerPed,
                IsStoryProtagonistModel,
                SendDiag);
            _radioHud = new PartnerRadioHudController(
                () => _running,
                () => _lastHostInMission,
                _roleSession,
                GetHostRemotePed,
                GetRemotePlayerPed,
                TryFindFreePassengerSeat);
            _hotReload = new HotReloadController(this, () => _running, OnStop);
            _hotReload.SkipPartnerRestoreOnStop = false;

            RageCoopBridge.InitializeAndVerify();
            InitEntityPoolReflection();
            InitSyncStabilizerReflection();

            _playTogether = new PlayTogetherController(_missionDirector.ResetAndCleanup,
                () => API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, PartnerMissionCatalog.EncodeRolePacket(""), 0),
                GetRemotePlayerPed, new RaceVehicleSync(ForceSendVehicleFullSyncNow), IsRemoteSyncedPed);
            API.RegisterCustomEventHandler(CoopEvents.PlayTogether, _playTogether.OnReceived);
            API.RegisterCustomEventHandler(EVT_ROLE, OnRoleReceived);
            CoopSessionBus.RoleSession = _roleSession;
            CoopSessionBus.ResolveRemotePlayerPed = ResolveRemotePlayerPedForBus;
            CoopSessionBus.RequestPartnerShopPurchase = RequestPartnerShopPurchaseInternal;
            CoopSessionBus.SavePartnerCoopLoadout = () => _partnerSession.SaveCoopLoadout();
            CoopSessionBus.GetCoopWalletCash = () => _partnerSession.CoopWalletCash;
            CoopSessionBus.RegisterPersonalVehicleHandle = h => { if (h != 0) _buddyProtectedVehHandles.Add(h); };
            API.RegisterCustomEventHandler(EVT_HOST_STATE, OnHostStateReceived);
            API.RegisterCustomEventHandler(EVT_BUDDY_WANTED, OnBuddyWantedReceived);
            API.RegisterCustomEventHandler(EVT_DIALOGUE_START, OnDialogueStartReceived);
            API.RegisterCustomEventHandler(EVT_DIALOGUE_STOP, OnDialogueStopReceived);
            API.RegisterCustomEventHandler(EVT_CUTSCENE_START, OnCutsceneStartReceived);
            API.RegisterCustomEventHandler(EVT_CUTSCENE_STOP, OnCutsceneStopReceived);
            API.RegisterCustomEventHandler(EVT_COOP_CMD, OnCoopCmdReceived);
            API.RegisterCustomEventHandler(EVT_WORLD_STATE, _worldState.OnWorldStateReceived);
            API.RegisterCustomEventHandler(EVT_MELEE_SWING, OnMeleeSwingReceived);
            API.RegisterCustomEventHandler(EVT_VEH_DAMAGE, _worldState.OnVehDamageReceived);
            API.RegisterCustomEventHandler(EVT_OUTFIT_SYNC, _outfitSync.OnOutfitSyncReceived);
            API.RegisterCustomEventHandler(EVT_FLASHLIGHT_SYNC, OnFlashlightSyncReceived);
            API.RegisterCustomEventHandler(CoopEvents.MissionPropSync, _missionProps.OnSyncReceived);
            API.RegisterCustomEventHandler(CoopEvents.MissionPropHit, _missionProps.OnHitReceived);
            API.RegisterCustomEventHandler(CoopEvents.ExplosionSync, _explosions.OnExplosionReceived);
#if GRANDCOOP_DEVTOOLS
            API.RegisterCustomEventHandler(EVT_CLIENT_HOTRELOAD, _hotReload.OnClientHotReloadChunk);
#endif

            API.QueueAction(() =>
            {
                if (!_running || _hotReload.IsSuperseded()) return;

                _syncPedGroupHash = Function.Call<int>(Hash.GET_HASH_KEY, "SYNCPED");
                _buddyGroup = World.AddRelationshipGroup("COOP_BUDDY");
                Function.Call(Hash.REQUEST_ANIM_DICT, "melee@unarmed@streamed_core");
                Function.Call(Hash.REQUEST_ANIM_DICT, "melee@unarmed@streamed_variations");
                Function.Call(Hash.REQUEST_ANIM_DICT, "melee@small_wpn@streamed_core");
                Function.Call(Hash.REQUEST_ANIM_DICT, "melee@large_wpn@streamed_core");

                API.Events.OnTick += OnTick;
                API.Events.OnKeyDown += OnKeyDown;

                // Client-initiated handshake so EVT_ROLE can NEVER be missed on fast connect!
                _roleSession.MarkHandshakeSent(DateTime.UtcNow);
                API.SendCustomEvent(EVT_HELLO, SCRIPT_VER, HotReloadController.GetLoadedClientHash(), ClientHelloMessage.PlayTogetherCapability);
            });
        }

        // Requests server approval before delivering any Partner shop item.
        // Items are granted exclusively inside onApproved after WALLET_SPEND_OK returns.
        private void RequestPartnerShopPurchaseInternal(int price, Action onApproved, Action<string> onDenied)
        {
            _partnerSession.RequestShopPurchase(_running, price, onApproved, onDenied);
        }

        private Ped ResolveRemotePlayerPedForBus(int playerId)
        {
            if (_running && !_hotReload.IsSuperseded())
            {
                return GetRemotePlayerPed(playerId);
            }
            return null;
        }

        public override void OnStop()
        {
            if (CoopSessionBus.ResolveRemotePlayerPed == ResolveRemotePlayerPedForBus)
                CoopSessionBus.ResolveRemotePlayerPed = null;
            if (CoopSessionBus.RequestPartnerShopPurchase == RequestPartnerShopPurchaseInternal)
                CoopSessionBus.RequestPartnerShopPurchase = null;
            _running = false;
            _partnerDialogue.Scope.SetRole(null, 0);
            try
            {
                API.Events.OnTick -= OnTick;
                API.Events.OnKeyDown -= OnKeyDown;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.OnStop", coopEx); }
#if GRANDCOOP_DEVTOOLS
            _bugReport.Cleanup();
            RageCoopBridge.UnregisterScriptHandlers(typeof(StoryCoopSyncClient));
#endif
            bool skipRestore = _hotReload != null && _hotReload.SkipPartnerRestoreOnStop;

            API.QueueAction(() =>
            {
                try
                {
                    API.Events.OnTick -= OnTick;
                    API.Events.OnKeyDown -= OnKeyDown;

                    // Restore normal GTA V traffic/ped budgets, police dispatch, Prologue minimap & respawn controller on disconnect
                    if (_menuPool != null) _menuPool.HideAll();
                    Function.Call(Hash.SET_MINIMAP_IN_PROLOGUE, false);
                    Function.Call(Hash.USE_SNOW_FOOT_VFX_WHEN_UNSHELTERED, false);
                    Function.Call(Hash.SET_STUNT_JUMPS_CAN_TRIGGER, true);
                    Function.Call(Hash.SET_ALLOW_STUNT_JUMP_CAMERA, true);
                    if (!_isHost)
                    {
                        _partnerSession.ExitPartnerSession(skipRestore);
                        Function.Call(Hash.SET_PED_POPULATION_BUDGET, 3);
                        Function.Call(Hash.SET_VEHICLE_POPULATION_BUDGET, 3);
                        Function.Call(Hash.SET_NUMBER_OF_PARKED_VEHICLES, -1);
                        Function.Call(Hash.PAUSE_DEATH_ARREST_RESTART, false);
                        Function.Call(Hash.SET_MAX_WANTED_LEVEL, 5);
                        Function.Call(Hash.SET_DISPATCH_COPS_FOR_PLAYER, Game.Player.Handle, true);
                        EnableAllDispatchServices(true);
                        Function.Call(Hash.SET_CREATE_RANDOM_COPS, true);
                        Function.Call(Hash.SET_CREATE_RANDOM_COPS_NOT_ON_SCENARIOS, true);
                        Function.Call(Hash.SET_CREATE_RANDOM_COPS_ON_SCENARIOS, true);
                    }

                    if (_protectedForHostCutscene)
                    {
                        _protectedForHostCutscene = false;
                        Ped me = Game.Player.Character;
                        if (me != null && me.Exists()) me.IsInvincible = false;
                    }

                    if (_buddyPlayingCutscene)
                    {
                        _buddyPlayingCutscene = false;
                        RestoreHiddenCutsceneEntities();
                        Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
                        Function.Call(Hash.REMOVE_CUTSCENE);
                    }

                    RestoreHiddenCutsceneEntities();
                    AbortSmoothRegroupAndEnsureFadedIn();
                    ClearSyncedBlips();
                    _towRopeSync.Clear();
                    _playTogether?.Stop(PlayTogetherHud.Now);
                    CleanupSyncStabilizer();
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.OnStop.Queued", coopEx); }
            });
        }

        private string BoostRageCoopEntityLimits(int pedLimit, int vehLimit, bool forceSet = false)
        {
            return RageCoopBridge.BoostEntityLimits(pedLimit, vehLimit, forceSet);
        }

        private void TickHostDynamicVehicleSoftLimit(int wanted, DateTime now)
        {
            // Keep Host near 50 vehicles during normal cruising so Partner's ~60-vehicle synced pool never overflows
            // and cars do not pop in late, while temporarily bursting to 72 for 911 dispatch calls & police chases.
            int desired = (wanted > 0 || now < _hostDispatchLimitBoostUntilUtc) ? 72 : 50;
            if (desired == _lastAppliedHostVehLimit) return;
            _lastAppliedHostVehLimit = desired;
            BoostRageCoopEntityLimits(100, desired, true);
        }

        private void InitEntityPoolReflection()
        {
            _getPedByHandle = RageCoopBridge.GetPedByHandle;
            _getVehicleByHandle = RageCoopBridge.GetVehicleByHandle;
            _pedsByIdField = RageCoopBridge.PedsByIdField;
            _vehsByIdField = RageCoopBridge.VehsByIdField;
        }

        private void SendTelemetry(string msg)
        {
            try
            {
                if (_running && API.IsOnServer)
                {
                    API.SendCustomEvent(EVT_DEBUG_LOG, msg);
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.SendTelemetry", coopEx); }
        }

        // High-signal live incident telemetry (visible immediately on server console even when DebugTelemetry=false)
        private void SendDiag(string tag, string detail, double cooldownSec = 1.5)
        {
            try
            {
                if (!_running || !API.IsOnServer) return;
                DateTime now = DateTime.UtcNow;
                string key = tag + "|" + (detail.Length > 36 ? detail.Substring(0, 36) : detail);
                DateTime last;
                if (cooldownSec > 0.0 && _diagCooldowns.TryGetValue(key, out last) && (now - last).TotalSeconds < cooldownSec)
                    return;
                _diagCooldowns[key] = now;
                if (_diagCooldowns.Count > 120) _diagCooldowns.Clear();

                string line = "DIAG:" + tag + " " + detail;
                SendTelemetry(line);
                API.SendCustomEvent(EVT_COOP_CMD, line);
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.SendDiag", coopEx); }
        }

        private void SendPeriodicTelemetry()
        {
            try
            {
                Ped me = Game.Player.Character;
                int worldPeds = me != null && me.Exists() ? World.GetNearbyPeds(me, 220f).Length : 0;
                int worldVehs = me != null && me.Exists() ? World.GetNearbyVehicles(me, 220f).Length : 0;

                int pLoc = 0, pRem = 0, vLoc = 0, vRem = 0;
                if (_pedsByIdField != null)
                {
                    Dictionary<int, SyncedPed> d = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>;
                    if (d != null)
                    {
                        foreach (SyncedPed sp in RageCoopBridge.SnapshotPeds(d))
                        {
                            if (sp == null) continue;
                            if (sp.IsLocal) pLoc++; else pRem++;
                        }
                    }
                }
                if (_vehsByIdField != null)
                {
                    Dictionary<int, SyncedVehicle> d = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                    if (d != null)
                    {
                        foreach (SyncedVehicle sv in new List<SyncedVehicle>(d.Values))
                        {
                            if (sv == null) continue;
                            if (sv.IsLocal) vLoc++; else vRem++;
                        }
                    }
                }

                string msg = string.Format(
                    CultureInfo.InvariantCulture,
                    "wPeds={0} wVehs={1} | poolPeds(loc={2},rem={3}) poolVehs(loc={4},rem={5}) | del(p={6},v={7}) | stab(vClamp={8},vLgt={9},wep={10},oos={11}) | miss={12} conv={13} cs={14} wnt={15} doors={16}",
                    worldPeds, worldVehs, pLoc, pRem, vLoc, vRem, _delPedsCount, _delVehsCount,
                    _stabVehVelocityClamps, _stabVehLightFixes, _stabPedWeaponFixes, _stabOutOfSyncSaves,
                    Game.IsMissionActive ? 1 : 0,
                    Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING) ? 1 : 0,
                    Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) ? 1 : 0,
                    Game.Player.WantedLevel,
                    _isHost ? _doorSync.LastHostDoorCount : _doorSync.ConsumeDoorsUnlockedCount()
                );
                _delPedsCount = 0;
                _delVehsCount = 0;
                _stabVehVelocityClamps = 0;
                _stabVehLightFixes = 0;
                _stabPedWeaponFixes = 0;
                _stabOutOfSyncSaves = 0;
                SendTelemetry(msg);
            }
            catch (Exception ex)
            {
                SendTelemetry("TELEM_ERR: " + ex.Message);
            }
        }

        private void BoostHostEntityFullSync()
        {
            if (!_isHost) return;
            try
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                Vector3 pos = me.Position;

                if (_vehsByIdField != null)
                {
                    Dictionary<int, SyncedVehicle> d = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                    if (d != null)
                    {
                        foreach (SyncedVehicle sv in new List<SyncedVehicle>(d.Values))
                        {
                            if (sv != null && sv.IsLocal && sv.MainVehicle != null && sv.MainVehicle.Exists())
                            {
                                if (sv.MainVehicle.Position.DistanceTo(pos) < 120f)
                                {
                                    ForceSendVehicleFullSyncNow(sv);
                                }
                            }
                        }
                    }
                }
                if (_pedsByIdField != null)
                {
                    Dictionary<int, SyncedPed> d = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>;
                    if (d != null)
                    {
                        foreach (SyncedPed sp in RageCoopBridge.SnapshotPeds(d))
                        {
                            if (sp != null && sp.IsLocal && sp.MainPed != null && sp.MainPed.Exists())
                            {
                                if (sp.MainPed.Position.DistanceTo(pos) < 120f)
                                {
                                    ForceSendPedFullSyncNow(sp);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.BoostHostEntityFullSync", coopEx); }
        }

        private bool IsRemoteSyncedPed(int handle)
        {
            if (_getPedByHandle != null)
            {
                try
                {
                    SyncedPed sp = _getPedByHandle.Invoke(null, new object[] { handle }) as SyncedPed;
                    if (sp != null) return !sp.IsLocal;
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.IsRemoteSyncedPed", coopEx); }
            }
            return false;
        }

        private bool IsRemoteSyncedVehicle(int handle)
        {
            if (_getVehicleByHandle != null)
            {
                try
                {
                    SyncedVehicle sv = _getVehicleByHandle.Invoke(null, new object[] { handle }) as SyncedVehicle;
                    if (sv != null) return !sv.IsLocal;
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.IsRemoteSyncedVehicle", coopEx); }
            }
            return false;
        }

        private void ClearSyncedBlips()
        {
            for (int i = 0; i < _syncedBlips.Count; i++)
            {
                if (_syncedBlips[i] != null && _syncedBlips[i].Exists())
                {
                    _syncedBlips[i].Delete();
                }
            }
            _syncedBlips.Clear();
            _lastBlipSignature = "";
        }

        private void OnRoleReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !RoleAssignMessage.TryDecode(e?.Args, out RoleAssignMessage roleMsg)) return;
            bool isHost = roleMsg.IsHost;
            int hostPlayerId = roleMsg.HostPlayerId;
            _partnerDialogue.Scope.SetRole(isHost, hostPlayerId);
            API.QueueAction(() =>
            {
                if (!_running || !API.IsOnServer) return;
                bool hadRole = _roleSession.RoleKnown;
                bool wasHost = _roleSession.IsHost;
                _playTogether.RoleChanged(isHost, hostPlayerId, PlayTogetherHud.Now);
                if (!_roleSession.TryApplyRole(isHost, hostPlayerId, out bool roleChanged)) return;

                CoopSessionBus.NotifyRoleChanged(hadRole, wasHost, isHost, hostPlayerId);
                _partnerSession.EvaluateCrashBaselineOnFirstRole(DateTime.UtcNow);

                Ped me = Game.Player.Character;
                if (me != null && me.Exists())
                {
                    SetMutualRel(3, me.RelationshipGroup.Hash, _syncPedGroupHash);
                    Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, me.Handle, true, false);
                }

                if (_isHost)
                {
                    ApplyHostRoleTransition(me, roleChanged);
                }
                else
                {
                    ApplyPartnerRoleTransition(roleChanged);
                }
            });
        }

        private static void EnableAllDispatchServices(bool enable)
        {
            for (int service = 1; service <= 15; service++)
            {
                Function.Call(Hash.ENABLE_DISPATCH_SERVICE, service, enable);
                if (enable)
                {
                    Function.Call(Hash.BLOCK_DISPATCH_SERVICE_RESOURCE_CREATION, service, false);
                }
            }
            if (enable)
            {
                Function.Call(Hash.SET_ALL_VEHICLE_GENERATORS_ACTIVE);
                Function.Call(Hash.SET_ALL_LOW_PRIORITY_VEHICLE_GENERATORS_ACTIVE, true);
            }
        }

        private void ApplyHostRoleTransition(Ped me, bool roleChanged)
        {
            // Restore Partner's original story state if swapping from Partner -> Host
            _partnerRoleEnteredAt = DateTime.MinValue;
            _partnerSession.ExitPartnerSession(skipRestore: false);
            _spScriptRestorer.BeginRestore(notifyIfRestored: true);

            // Restore normal GTA V spawn budgets, police dispatch & death/arrest handling (Buddy -> Host swap or initial Host)
            _cleanWorldInitialized = false;
            RageCoopBridge.SetDisableTraffic(false);
            Function.Call(Hash.SET_PED_POPULATION_BUDGET, 3);
            Function.Call(Hash.SET_VEHICLE_POPULATION_BUDGET, 3);
            Function.Call(Hash.SET_NUMBER_OF_PARKED_VEHICLES, -1);
            Function.Call(Hash.SET_RANDOM_TRAINS, true);
            Function.Call(Hash.SET_RANDOM_BOATS, true);
            Function.Call(Hash.SET_GARBAGE_TRUCKS, true);
            Function.Call(Hash.SET_DISPATCH_COPS_FOR_PLAYER, Game.Player.Handle, true);
            EnableAllDispatchServices(true);
            Function.Call(Hash.RESET_DISPATCH_SPAWN_BLOCKING_AREAS);
            Function.Call(Hash.RESET_DISPATCH_IDEAL_SPAWN_DISTANCE);
            for (int service = 1; service <= 15; service++)
            {
                Function.Call(Hash.RESET_DISPATCH_TIME_BETWEEN_SPAWN_ATTEMPTS, service);
            }
            Function.Call(Hash.SET_CREATE_RANDOM_COPS, true);
            Function.Call(Hash.SET_CREATE_RANDOM_COPS_NOT_ON_SCENARIOS, true);
            Function.Call(Hash.SET_CREATE_RANDOM_COPS_ON_SCENARIOS, true);
            Function.Call(Hash.SET_MAX_WANTED_LEVEL, 5);
            Function.Call(Hash.PAUSE_DEATH_ARREST_RESTART, false);
            try { API.Config.EnableAutoRespawn = true; } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ApplyHostRoleTransition", coopEx); }

            // Clean up any Buddy-side state
            if (_protectedForHostCutscene)
            {
                _protectedForHostCutscene = false;
                if (me != null && me.Exists()) me.IsInvincible = false;
            }
            if (_buddyDowned)
            {
                _buddyDowned = false;
                if (me != null && me.Exists()) me.IsInvincible = false;
            }
            if (_buddyPlayingCutscene)
            {
                _buddyPlayingCutscene = false;
                Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
                Function.Call(Hash.REMOVE_CUTSCENE);
            }
            _partnerDialogue.Clear();
            _pendingCutscene = "";
            _pendingCutsceneUsedMask = false;
            _pendingCutscenePlainRetry = false;
            _pendingCutsceneDeferredMask = 0;
            _lastHostFullRideAt = DateTime.MinValue;
            _buddyWaitWingmanSyncId = 0;
            _buddyRegroupAt = DateTime.MinValue;
            AbortSmoothRegroupAndEnsureFadedIn();
            RestoreHiddenCutsceneEntities();
            ClearSyncedBlips();
            _doorSync.ClearSyncedDoors();
            _towRopeSync.Clear();
            _fxAndParticipant.Clear(me, allowClearInvincible: !_protectedForHostCutscene && !_buddyDowned && !_smoothRegroupProtectApplied);
            _companions.Clear();

            // Reset Host broadcast caches so new Host immediately pushes world state & outfit
            _worldState.ResetHostWorldStateScanCache();
            _outfitSync.ResetBroadcastCache();
            _dialogueGate.Reset();
            _hostCutsceneActive = false;
            _hostCutsceneSentName = "";
            _lastHostTrackModelHash = 0;
            _lastHostTrackPos = Vector3.Zero;
            _pendingHostSwitchRegroup = false;

            _lastAppliedHostVehLimit = 50;
            string limRes = BoostRageCoopEntityLimits(100, 50, true);
            DiscoverDialogueGlobals();
            RefreshMenuState();
            SendTelemetry((roleChanged ? "SWAP_TO_HOST" : "INIT_HOST") + " dlgBase=" + _dialogueBase + " limits=" + limRes + " refPed=" + (_getPedByHandle != null) + " refVeh=" + (_getVehicleByHandle != null));
            Notification.PostTicker(
                "~g~Grand Coop V v" + CoopVersion.DisplayVersion + " (HOST):~w~ You are the Mission Host!\n" +
                "~y~F7~w~=Menu | ~y~F8~w~=Wingman | ~y~Shift+F11~w~=Unfreeze",
                false
            );
        }

        private void ApplyPartnerRoleTransition(bool roleChanged)
        {
            _spScriptRestorer.Cancel();
            _missionTriggerGuard.Reset();
            _partnerKillAttribution.Reset();
            if (roleChanged || _partnerRoleEnteredAt == DateTime.MinValue)
                _partnerRoleEnteredAt = DateTime.UtcNow;
            // Snapshot Partner's original story protagonist, money, and weapons so we restore them cleanly on disconnect
            _partnerSession.EnterPartnerSession(DateTime.UtcNow);

            // Clean up any Host-side state (Host -> Buddy swap or initial Buddy)
            RestoreHiddenCutsceneEntities();
            _dialogueGate.Reset();
            _hostCutsceneActive = false;
            _hostCutsceneSentName = "";

            // Reset Buddy sync caches so new Host's state applies immediately
            _lastHostFullRideAt = DateTime.MinValue;
            _buddyWaitWingmanSyncId = 0;
            AbortSmoothRegroupAndEnsureFadedIn();
            _lastAppliedHostMoney = -1;
            _lastAppliedHostWanted = -1;
            _lastAppliedHostArmor = -1;
            _worldState.ResetPartnerAppliedCache();
            _lastHostObjHint = "";
            _radioHud.ResetFullVehiclePrompt();
            _outfitSync.ResetHostOutfitCache();
            _fxAndParticipant.Clear(Game.Player.Character, allowClearInvincible: !_protectedForHostCutscene && !_buddyDowned && !_smoothRegroupProtectApplied);
            _companions.Clear();
            _towRopeSync.Clear();
            _cleanWorldEnabled = true;
            _cleanWorldInitialized = false;

            // CRITICAL FIX: Override RAGECOOP's 30/2=15 ped and 20/2=10 vehicle caps on Buddy!
            string limRes = BoostRageCoopEntityLimits(240, 120, roleChanged);
            SuppressLocalMissionTriggers();
            try { API.Config.EnableAutoRespawn = false; } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ApplyPartnerRoleTransition", coopEx); }
            Function.Call(Hash.PAUSE_DEATH_ARREST_RESTART, true);
            Function.Call(Hash.SET_DISPATCH_COPS_FOR_PLAYER, Game.Player.Handle, false);
            Function.Call(Hash.SET_CREATE_RANDOM_COPS, false);
            Function.Call(Hash.SET_CREATE_RANDOM_COPS_NOT_ON_SCENARIOS, false);
            Function.Call(Hash.SET_CREATE_RANDOM_COPS_ON_SCENARIOS, false);
            Function.Call(Hash.SET_RANDOM_TRAINS, false);
            Function.Call(Hash.SET_RANDOM_BOATS, false);
            Function.Call(Hash.SET_GARBAGE_TRUCKS, false);
            Function.Call(Hash.SET_NUMBER_OF_PARKED_VEHICLES, 0);
            Function.Call(Hash.SET_PED_POPULATION_BUDGET, 0);
            Function.Call(Hash.SET_VEHICLE_POPULATION_BUDGET, 0);

            RefreshMenuState();
            SendTelemetry((roleChanged ? "SWAP_TO_BUDDY" : "INIT_BUDDY") + " limits=" + limRes + " refPed=" + (_getPedByHandle != null) + " refVeh=" + (_getVehicleByHandle != null));
            Notification.PostTicker(
                "~g~Grand Coop V v" + CoopVersion.DisplayVersion + " (PARTNER):~w~ ~y~F6~w~=Online Character | ~y~F7~w~=Menu | ~y~F8~w~=Ride/Join Host",
                false
            );
        }

        private void SuppressLocalMissionTriggers()
        {
            if (_isHost || Game.IsMissionActive) return;
            SpScriptRestorer.SuppressPartnerSpScripts(_partnerRoleEnteredAt, DateTime.UtcNow);
        }

    }
}
