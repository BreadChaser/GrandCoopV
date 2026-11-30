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

namespace StoryCoopSync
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

        private static readonly string[] SpTriggerScripts = new string[]
        {
            "mission_triggerer_a",
            "mission_triggerer_b",
            "mission_triggerer_c",
            "mission_triggerer_d",
            "randomchar_controller",
            "re_controller",
            "respawn_controller",
            "vehicle_gen_controller",
            "family_scene_m",
            "family_scene_f",
            "family_scene_t",
            "controller_taxi",
            "controller_towing",
            "controller_trafficking"
        };

        private static readonly int[] MissionBlipSprites = new int[]
        {
            1,   // Standard dot (objective / enemy / ally)
            225, // Mission car
            226, // Mission bike
            422, // Mission helicopter
            423, // Mission plane
            427  // Mission boat
        };

        private bool _running = false;
        private bool _roleKnown = false;
        private bool _isHost = false;
        private int _currentHostPlayerId = 0;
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
        private DateTime _lastHelloSend = DateTime.MinValue;
        private DateTime _lastMeleeSend = DateTime.MinValue;
        private int _meleeAnimToggle = 0;
        private int _lastVehHandle = 0;

        // Active remote player melee animation playback (per-player dictionary for unlimited players!)
        private sealed class RemoteMeleeState
        {
            public string Anim;
            public DateTime Start;
            public int DurationMs;
        }
        private readonly Dictionary<int, RemoteMeleeState> _activeRemoteMelees = new Dictionary<int, RemoteMeleeState>();

        private static readonly string[] WatchedMeleeAnims = new string[]
        {
            "kick_close_a", "kick_close_b", "kick_far_a", "vehicle_kick",
            "heavy_punch_a", "heavy_punch_b", "heavy_punch_c",
            "short_0_punch", "long_0_punch", "walking_punch", "running_punch"
        };
        private int _delPedsCount = 0;
        private int _delVehsCount = 0;

        // Host dialogue & cutscene capture state
        private int _dialogueBase = -1;
        private bool _dialogueDiscoveryDone = false;
        private bool _hostConvActive = false;
        private string _lastHostConvKey = "";
        private bool _hostCutsceneActive = false;
        private string _hostCutsceneSentName = "";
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

        // Key story teammates whose AI must NEVER shoot Co-op Partners (Prologue Brad/Trevor/Michael, Lamar, Ron, etc.)
        private static readonly HashSet<int> ProtectedStoryAllyModels = BuildProtectedStoryAllyModels();

        private static HashSet<int> BuildProtectedStoryAllyModels()
        {
            string[] names = new string[]
            {
                "player_zero", "player_one", "player_two",
                "ig_brad", "cs_brad", "ig_lamardavis", "ig_nervousron",
                "ig_wade", "ig_lestercrest", "ig_chef", "ig_floyd",
                "ig_davenorton", "ig_stretch", "ig_jimmy", "ig_amandatownley", "ig_tracey"
            };
            HashSet<int> set = new HashSet<int>();
            for (int i = 0; i < names.Length; i++) set.Add(ComputeJoaatHash(names[i]));
            return set;
        }

        // Shopkeeper / service NPC model hashes that Clean World MUST NEVER delete on Partners
        private static readonly HashSet<int> ProtectedShopClerkModels = BuildProtectedShopClerkModels();

        private static HashSet<int> BuildProtectedShopClerkModels()
        {
            string[] names = new string[]
            {
                "s_m_y_ammucity_01", "s_m_m_ammucountry", "s_m_m_autoshop_01", "s_m_m_autoshop_02",
                "s_m_m_hairdress_01", "s_f_m_fembarber", "u_m_y_tattoo_01",
                "s_f_y_shop_low", "s_f_y_shop_mid", "s_f_y_shop_high", "s_f_m_shop_high",
                "mp_m_shopkeep_01", "s_m_y_barman_01", "s_f_y_bartender_01",
                "s_m_m_bouncer_01", "s_f_y_stripper_01", "s_f_y_stripper_02",
                "csb_stripper_01", "csb_stripper_02", "mp_f_stripperlite"
            };
            HashSet<int> set = new HashSet<int>();
            for (int i = 0; i < names.Length; i++)
            {
                set.Add(ComputeJoaatHash(names[i]));
            }
            return set;
        }

        private static int ComputeJoaatHash(string key)
        {
            uint hash = 0;
            if (!string.IsNullOrEmpty(key))
            {
                string lower = key.ToLowerInvariant();
                for (int i = 0; i < lower.Length; i++)
                {
                    hash += lower[i];
                    hash += (hash << 10);
                    hash ^= (hash >> 6);
                }
                hash += (hash << 3);
                hash ^= (hash >> 11);
                hash += (hash << 15);
            }
            return unchecked((int)hash);
        }

        // Buddy synced state
        private int _lastAppliedHostMoney = -1;
        private int _lastAppliedHostWanted = -1;
        private int _lastAppliedHostArmor = -1;
        private bool _protectedForHostCutscene = false;
        private readonly List<Blip> _syncedBlips = new List<Blip>();
        private string _lastBlipSignature = "";

        // Buddy pending native dialogue replay
        private bool _pendingDlg = false;
        private string _pendingDlgBlock = "";
        private string _pendingDlgRoot = "";
        private string _pendingDlgSpeakers = "";
        private string _pendingDlgLines = "";
        private int _pendingDlgSlot = 7;
        private DateTime _pendingDlgRequestedAt = DateTime.MinValue;

        // Buddy pending native cutscene replay & auto-regroup / auto-respawn
        private string _pendingCutscene = "";
        private string _activeCutsceneName = "";
        private DateTime _pendingCutsceneRequestedAt = DateTime.MinValue;
        private DateTime _lastCutsceneStartAt = DateTime.MinValue;
        private bool _buddyPlayingCutscene = false;
        private readonly List<Entity> _hiddenForCutscene = new List<Entity>();
        private readonly List<Vehicle> _collisionDisabledCutsceneVehs = new List<Vehicle>();
        private readonly HashSet<int> _hostPreCutsceneRemoteVehIds = new HashSet<int>();
        private readonly HashSet<int> _hostCutsceneSpawnedRemoteVehIds = new HashSet<int>();
        private readonly HashSet<int> _hostOriginatedVehIds = new HashSet<int>();
        private readonly HashSet<int> _hostOriginatedVehHandles = new HashSet<int>();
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
        private DateTime _buddySpawnProtectUntil = DateTime.MinValue;
        private Vector3 _lastSeenHostPos = Vector3.Zero;

        public override void OnStart()
        {
            _running = true;
            _skipPartnerRestoreOnStop = false;

            RageCoopBridge.InitializeAndVerify();
            InitEntityPoolReflection();
            InitSyncStabilizerReflection();

            API.RegisterCustomEventHandler(EVT_ROLE, OnRoleReceived);
            CoopSessionBus.ResolveRemotePlayerPed = ResolveRemotePlayerPedForBus;
            CoopSessionBus.RequestPartnerShopPurchase = RequestPartnerShopPurchaseInternal;
            API.RegisterCustomEventHandler(EVT_HOST_STATE, OnHostStateReceived);
            API.RegisterCustomEventHandler(EVT_BUDDY_WANTED, OnBuddyWantedReceived);
            API.RegisterCustomEventHandler(EVT_DIALOGUE_START, OnDialogueStartReceived);
            API.RegisterCustomEventHandler(EVT_DIALOGUE_STOP, OnDialogueStopReceived);
            API.RegisterCustomEventHandler(EVT_CUTSCENE_START, OnCutsceneStartReceived);
            API.RegisterCustomEventHandler(EVT_CUTSCENE_STOP, OnCutsceneStopReceived);
            API.RegisterCustomEventHandler(EVT_COOP_CMD, OnCoopCmdReceived);
            API.RegisterCustomEventHandler(EVT_WORLD_STATE, OnWorldStateReceived);
            API.RegisterCustomEventHandler(EVT_MELEE_SWING, OnMeleeSwingReceived);
            API.RegisterCustomEventHandler(EVT_VEH_DAMAGE, OnVehDamageReceived);
            API.RegisterCustomEventHandler(EVT_OUTFIT_SYNC, OnOutfitSyncReceived);
            API.RegisterCustomEventHandler(EVT_FLASHLIGHT_SYNC, OnFlashlightSyncReceived);
#if GRANDCOOP_DEVTOOLS
            API.RegisterCustomEventHandler(EVT_CLIENT_HOTRELOAD, OnClientHotReloadChunk);
#endif

            API.QueueAction(() =>
            {
                if (!_running || IsSuperseded()) return;

                _syncPedGroupHash = Function.Call<int>(Hash.GET_HASH_KEY, "SYNCPED");
                _buddyGroup = World.AddRelationshipGroup("COOP_BUDDY");
                Function.Call(Hash.REQUEST_ANIM_DICT, "melee@unarmed@streamed_core");

                API.Events.OnTick += OnTick;
                API.Events.OnKeyDown += OnKeyDown;

                // Client-initiated handshake so EVT_ROLE can NEVER be missed on fast connect!
                _lastHelloSend = DateTime.UtcNow;
                API.SendCustomEvent(EVT_HELLO, SCRIPT_VER, GetLoadedClientHash());
            });
        }

        private readonly PartnerSaveGuard _partnerSaveGuard = new PartnerSaveGuard(
            BuildPartnerBaselinePath(),
            msg => CoopLog.Warning(msg));
        private readonly GtaPartnerSaveBackend _partnerSaveBackend = new GtaPartnerSaveBackend();
        private readonly PendingPurchaseTracker _pendingPurchases = new PendingPurchaseTracker(timeoutSeconds: 8);
        private bool _checkedCrashBaselineOnConnect = false;
        private DateTime _lastPurchasePruneAt = DateTime.MinValue;
        private DateTime _lastRestoreRetryAt = DateTime.MinValue;

        private static string BuildPartnerBaselinePath()
        {
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(root)) root = System.IO.Path.GetTempPath();
                return System.IO.Path.Combine(root, "GrandCoopV", "partner-baseline.dat");
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerBaselinePath", ex);
                return null;
            }
        }

        // Requests server approval before delivering any Partner shop item.
        // Items are granted exclusively inside onApproved after WALLET_SPEND_OK returns.
        private void RequestPartnerShopPurchaseInternal(int price, Action onApproved, Action<string> onDenied)
        {
            if (price <= 0)
            {
                onApproved?.Invoke();
                return;
            }
            if (!_running)
            {
                onDenied?.Invoke("Not connected to Grand Coop V session.");
                return;
            }
            int knownBalance = _partnerSaveGuard.CoopWalletCash;
            if (knownBalance >= 0 && knownBalance < price)
            {
                onDenied?.Invoke("Have $" + knownBalance + " / Need $" + price);
                return;
            }
            int reqId = _pendingPurchases.Register(price, onApproved, onDenied, DateTime.UtcNow);
            API.SendCustomEvent(EVT_COOP_CMD, "WALLET_SPEND", reqId, price);
        }

        private Ped ResolveRemotePlayerPedForBus(int playerId)
        {
            if (_running && !IsSuperseded())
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
            try
            {
                API.Events.OnTick -= OnTick;
                API.Events.OnKeyDown -= OnKeyDown;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L356", coopEx); }
#if GRANDCOOP_DEVTOOLS
            RageCoopBridge.UnregisterScriptHandlers(typeof(StoryCoopSyncClient));
#endif
            bool skipRestore = _skipPartnerRestoreOnStop;

            API.QueueAction(() =>
            {
                API.Events.OnTick -= OnTick;
                API.Events.OnKeyDown -= OnKeyDown;

                // Restore normal GTA V traffic/ped budgets, police dispatch, Prologue minimap & respawn controller on disconnect
                if (_menuPool != null) _menuPool.HideAll();
                Function.Call(Hash.SET_MINIMAP_IN_PROLOGUE, false);
                Function.Call(Hash.USE_SNOW_FOOT_VFX_WHEN_UNSHELTERED, false);
                if (!_isHost)
                {
                    if (!_partnerSaveGuard.ExitPartnerSession(_partnerSaveBackend, skipRestore: skipRestore, out string failNotice) &&
                        !string.IsNullOrEmpty(failNotice))
                    {
                        Notification.PostTicker("~r~Grand Coop V:~w~ " + failNotice, false);
                    }
                    Function.Call(Hash.SET_PED_POPULATION_BUDGET, 3);
                    Function.Call(Hash.SET_VEHICLE_POPULATION_BUDGET, 3);
                    Function.Call(Hash.SET_NUMBER_OF_PARKED_VEHICLES, -1);
                    Function.Call(Hash.PAUSE_DEATH_ARREST_RESTART, false);
                    Function.Call(Hash.SET_MAX_WANTED_LEVEL, 5);
                    Function.Call(Hash.SET_DISPATCH_COPS_FOR_PLAYER, Game.Player.Handle, true);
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
                CleanupSyncStabilizer();
            });
        }

        private string BoostRageCoopEntityLimits(int pedLimit, int vehLimit, bool forceSet = false)
        {
            return RageCoopBridge.BoostEntityLimits(pedLimit, vehLimit, forceSet);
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
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L429", coopEx); }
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
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L450", coopEx); }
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
                        foreach (SyncedPed sp in new List<SyncedPed>(d.Values))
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
                    _isHost ? _lastHostDoorCount : _doorsUnlockedCount
                );
                _delPedsCount = 0;
                _delVehsCount = 0;
                _doorsUnlockedCount = 0;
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
                        foreach (SyncedPed sp in new List<SyncedPed>(d.Values))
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
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L557", coopEx); }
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
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L569", coopEx); }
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
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L583", coopEx); }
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
            if (!RoleAssignMessage.TryDecode(e?.Args, out RoleAssignMessage roleMsg)) return;
            bool isHost = roleMsg.IsHost;
            int hostPlayerId = roleMsg.HostPlayerId;
            API.QueueAction(() =>
            {
                if (!_running) return;
                _currentHostPlayerId = hostPlayerId;

                bool wasRoleKnown = _roleKnown;
                bool roleChanged = wasRoleKnown && (_isHost != isHost);
                if (wasRoleKnown && !roleChanged) return;

                _roleKnown = true;
                _isHost = isHost;

                if (!_checkedCrashBaselineOnConnect)
                {
                    _checkedCrashBaselineOnConnect = true;
                    _partnerSaveGuard.RecoverOrDiscardStaleBaseline(_partnerSaveBackend, DateTime.UtcNow, out string recNotice);
                    if (!string.IsNullOrEmpty(recNotice))
                    {
                        Notification.PostTicker("~y~Grand Coop V:~w~ " + recNotice, false);
                    }
                }

                Ped me = Game.Player.Character;
                if (me != null && me.Exists())
                {
                    SetMutualRel(3, me.RelationshipGroup.Hash, _syncPedGroupHash);
                    Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, me.Handle, true, false);
                }

                if (_isHost)
                {
                    // Restore Partner's original story state if swapping from Partner -> Host
                    if (!_partnerSaveGuard.ExitPartnerSession(_partnerSaveBackend, skipRestore: false, out string swapFailNotice) &&
                        !string.IsNullOrEmpty(swapFailNotice))
                    {
                        Notification.PostTicker("~r~Grand Coop V:~w~ " + swapFailNotice, false);
                    }

                    // Restore normal GTA V spawn budgets, police dispatch & death/arrest handling (Buddy -> Host swap or initial Host)
                    Function.Call(Hash.SET_PED_POPULATION_BUDGET, 3);
                    Function.Call(Hash.SET_VEHICLE_POPULATION_BUDGET, 3);
                    Function.Call(Hash.SET_NUMBER_OF_PARKED_VEHICLES, -1);
                    Function.Call(Hash.SET_RANDOM_TRAINS, true);
                    Function.Call(Hash.SET_RANDOM_BOATS, true);
                    Function.Call(Hash.SET_GARBAGE_TRUCKS, true);
                    Function.Call(Hash.SET_DISPATCH_COPS_FOR_PLAYER, Game.Player.Handle, true);
                    Function.Call(Hash.SET_CREATE_RANDOM_COPS, true);
                    Function.Call(Hash.SET_CREATE_RANDOM_COPS_NOT_ON_SCENARIOS, true);
                    Function.Call(Hash.SET_CREATE_RANDOM_COPS_ON_SCENARIOS, true);
                    Function.Call(Hash.SET_MAX_WANTED_LEVEL, 5);
                    Function.Call(Hash.PAUSE_DEATH_ARREST_RESTART, false);
                    try { API.Config.EnableAutoRespawn = true; } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L644", coopEx); }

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
                    _pendingDlg = false;
                    _pendingCutscene = "";
                    _buddyWaitWingmanSyncId = 0;
                    _buddyRegroupAt = DateTime.MinValue;
                    AbortSmoothRegroupAndEnsureFadedIn();
                    RestoreHiddenCutsceneEntities();
                    ClearSyncedBlips();
                    ClearSyncedDoors();

                    // Reset Host broadcast caches so new Host immediately pushes world state & outfit
                    ResetHostWorldStateScanCache();
                    _lastLocalOutfitSig = "";
                    _hostConvActive = false;
                    _lastHostConvKey = "";
                    _hostCutsceneActive = false;
                    _hostCutsceneSentName = "";
                    _lastHostTrackModelHash = 0;
                    _lastHostTrackPos = Vector3.Zero;
                    _pendingHostSwitchRegroup = false;

                    string limRes = BoostRageCoopEntityLimits(100, 50, roleChanged);
                    DiscoverDialogueGlobals();
                    RefreshMenuState();
                    SendTelemetry((roleChanged ? "SWAP_TO_HOST" : "INIT_HOST") + " dlgBase=" + _dialogueBase + " limits=" + limRes + " refPed=" + (_getPedByHandle != null) + " refVeh=" + (_getVehicleByHandle != null));
                    Notification.PostTicker(
                        "~g~Grand Coop V v" + CoopVersion.DisplayVersion + " (HOST):~w~ You are the Mission Host!\n" +
                        "~y~F7~w~=Menu | ~y~F8~w~=Wingman | ~y~Shift+F11~w~=Unfreeze",
                        false
                    );
                }
                else
                {
                    // Snapshot Partner's original story protagonist, money, and weapons so we restore them cleanly on disconnect
                    _partnerSaveGuard.EnterPartnerSession(_partnerSaveBackend);

                    // Clean up any Host-side state (Host -> Buddy swap or initial Buddy)
                    RestoreHiddenCutsceneEntities();
                    _hostConvActive = false;
                    _lastHostConvKey = "";
                    _hostCutsceneActive = false;
                    _hostCutsceneSentName = "";
                    _pendingWingmanQueue.Clear();
                    _waitingWingmanSyncs.Clear();
                    _wingmanNoColPairs.Clear();

                    // Reset Buddy sync caches so new Host's state applies immediately
                    AbortSmoothRegroupAndEnsureFadedIn();
                    _lastAppliedHostMoney = -1;
                    _lastAppliedHostWanted = -1;
                    _lastAppliedHostArmor = -1;
                    _lastAppliedIplStr = "";
                    _lastAppliedPropMask = -1;
                    _lastHostObjHint = "";
                    _lastFullVehPromptHandle = 0;
                    _hasHostOutfit = false;
                    _cleanWorldEnabled = true;

                    // CRITICAL FIX: Override RAGECOOP's 30/2=15 ped and 20/2=10 vehicle caps on Buddy!
                    string limRes = BoostRageCoopEntityLimits(240, 120, roleChanged);
                    SuppressLocalMissionTriggers();
                    try { API.Config.EnableAutoRespawn = false; } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L723", coopEx); }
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
            });
        }

        private void SuppressLocalMissionTriggers()
        {
            if (_isHost || Game.IsMissionActive) return;
            for (int i = 0; i < SpTriggerScripts.Length; i++)
            {
                Function.Call(Hash.TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME, SpTriggerScripts[i]);
            }
        }

        // ============================================================
        // HOST: VERSION-INDEPENDENT DIALOGUE GLOBAL AUTO-DISCOVERY
        // ============================================================
        private void DiscoverDialogueGlobals()
        {
            if (_dialogueDiscoveryDone) return;
            _dialogueDiscoveryDone = true;

            try
            {
                // Exact Rockstar dialogue_handler.ysc array-length fingerprint:
                // base - 421 == 70 (line labels), base == 16 (active speakers),
                // base + 165 == 16 (queued speakers), base + 336 == 30, base + 517 == 30
                for (int b = 18000; b <= 26500; b++)
                {
                    if (ReadGlobalInt(b) != 16) continue;
                    if (ReadGlobalInt(b + 165) != 16) continue;
                    if (ReadGlobalInt(b - 421) == 70 &&
                        ReadGlobalInt(b + 336) == 30 &&
                        ReadGlobalInt(b + 517) == 30)
                    {
                        _dialogueBase = b;
                        if (API.Logger != null) API.Logger.Info("[StoryCoopSync] Auto-discovered dialogue_handler base global = " + b);
                        return;
                    }
                }
                // Secondary fallback if only 16 / 16 / -99 matches
                for (int b = 18000; b <= 26500; b++)
                {
                    if (ReadGlobalInt(b) == 16 &&
                        ReadGlobalInt(b + 165) == 16 &&
                        ReadGlobalInt(b + 161) == -99)
                    {
                        _dialogueBase = b;
                        if (API.Logger != null) API.Logger.Info("[StoryCoopSync] Fallback dialogue_handler base global = " + b);
                        return;
                    }
                }
                if (API.Logger != null) API.Logger.Warning("[StoryCoopSync] Could not auto-discover dialogue_handler global base");
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L795", coopEx); }
        }

        private static int ReadGlobalInt(int index)
        {
            try
            {
                GlobalVariable gv = GlobalVariable.Get(index);
                if (gv.MemoryAddress == IntPtr.Zero) return 0;
                return gv.Read<int>();
            }
            catch { return 0; }
        }

        private static string ReadGlobalString(int index, int maxLen)
        {
            try
            {
                GlobalVariable gv = GlobalVariable.Get(index);
                IntPtr addr = gv.MemoryAddress;
                if (addr == IntPtr.Zero) return "";
                StringBuilder sb = new StringBuilder(maxLen);
                for (int i = 0; i < maxLen; i++)
                {
                    byte b = Marshal.ReadByte(addr, i);
                    if (b == 0) break;
                    if (b < 32 || b > 126) return "";
                    sb.Append((char)b);
                }
                return sb.ToString().Trim();
            }
            catch { return ""; }
        }

        // ============================================================
        // HOST: PER-FRAME CUTSCENE TRANSITIONS & 200ms DIALOGUE CAPTURE
        // ============================================================
        private void TickHostCutsceneState()
        {
            bool csPlaying = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            if (csPlaying)
            {
                if (!_hostCutsceneActive)
                {
                    _hostCutsceneActive = true;
                    _hostWaitControlAfterCutscene = false;
                    _hostControlRegainedAt = DateTime.MinValue;
                    _hostCutsceneSentName = "";
                    _hostCutsceneStartTime = DateTime.UtcNow;
                    SnapshotHostPreCutsceneRemoteVehicles();
                    SyncHostLiveCutsceneOutfits(true);
                }
                HideSyncedEntitiesDuringCutscene();
            }
            else if (_hostCutsceneActive)
            {
                _hostCutsceneActive = false;
                _hostCutsceneEndedAt = DateTime.UtcNow;
                RestoreHiddenCutsceneEntities();
                _hostCutsceneSentName = "";
                _lastHostCutsceneOutfitSigs.Clear();
                SendHostCutsceneStop();
                _hostWaitControlAfterCutscene = true;
                _hostControlRegainedAt = DateTime.MinValue;
                ProtectHostAllyMissionVehicles();
                GuardHostAgainstDuplicateRemoteVehicles();
            }
            else if (_hiddenForCutscene.Count > 0)
            {
                RestoreHiddenCutsceneEntities();
            }
        }

        private void CheckHostDialogueAndCutscene()
        {
            // 1. Cutscene name resolution + periodic outfit sync (transitions handled per-frame in TickHostCutsceneState)
            if (_hostCutsceneActive)
            {
                SyncHostLiveCutsceneOutfits(false);

                if (string.IsNullOrEmpty(_hostCutsceneSentName) &&
                    (DateTime.UtcNow - _hostCutsceneStartTime).TotalSeconds <= 4.0)
                {
                    for (int i = 0; i < CutsceneNames.All.Length; i++)
                    {
                        string cname = CutsceneNames.All[i];
                        if (Function.Call<bool>(Hash.HAS_THIS_CUTSCENE_LOADED, cname))
                        {
                            _hostCutsceneSentName = cname;
                            SyncHostLiveCutsceneOutfits(true);
                            API.SendCustomEvent(EVT_CUTSCENE_START, cname);
                            if (API.Logger != null) API.Logger.Info("[StoryCoopSync] Captured cutscene: " + cname);
                            break;
                        }
                    }
                }
            }

            // 2. Mission Dialogue Audio + Subtitles capture
            bool convOngoing = Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING);
            if (convOngoing)
            {
                if (!_dialogueDiscoveryDone) DiscoverDialogueGlobals();
                if (_dialogueBase > 0)
                {
                    string textBlock = ReadGlobalString(_dialogueBase + 787, 24);
                    string rootLabel = ReadGlobalString(_dialogueBase + 330, 24);

                    if (!string.IsNullOrEmpty(textBlock) && !string.IsNullOrEmpty(rootLabel))
                    {
                        string key = textBlock + "|" + rootLabel;
                        if (!_hostConvActive || key != _lastHostConvKey)
                        {
                            _hostConvActive = true;
                            _lastHostConvKey = key;

                            // Gather active speakers (slots 0..15)
                            StringBuilder spkSb = new StringBuilder();
                            for (int i = 0; i <= 15; i++)
                            {
                                int entry = _dialogueBase + 1 + i * 10;
                                if (ReadGlobalInt(entry + 7) == 1)
                                {
                                    string voice = ReadGlobalString(entry + 1, 24);
                                    if (!string.IsNullOrEmpty(voice))
                                    {
                                        if (spkSb.Length > 0) spkSb.Append('|');
                                        spkSb.Append(i).Append(':').Append(voice);
                                    }
                                }
                            }

                            // Gather resolved line labels from Global_21293 (base - 421)
                            StringBuilder lineSb = new StringBuilder();
                            for (int j = 0; j < 40; j++)
                            {
                                string lbl = ReadGlobalString(_dialogueBase - 421 + 1 + j * 6, 24);
                                if (string.IsNullOrEmpty(lbl) || lbl == "END") break;
                                if (lineSb.Length > 0) lineSb.Append('|');
                                lineSb.Append(lbl);
                            }

                            API.SendCustomEvent(EVT_DIALOGUE_START, textBlock, rootLabel, spkSb.ToString(), lineSb.ToString());
                            if (API.Logger != null) API.Logger.Info("[StoryCoopSync] Captured dialogue: " + textBlock + " / " + rootLabel + " (" + spkSb + ")");
                        }
                    }
                }
            }
            else if (_hostConvActive)
            {
                _hostConvActive = false;
                _lastHostConvKey = "";
                API.SendCustomEvent(EVT_DIALOGUE_STOP);
            }
        }

        // ============================================================
        // BUDDY: NATIVE DIALOGUE & CUTSCENE REPLAY HANDLERS
        // ============================================================
        private void OnDialogueStartReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !_mediaSyncEnabled || e.Args == null || e.Args.Length < 3) return;
            string block = e.Args[0] as string ?? "";
            string root = e.Args[1] as string ?? "";
            string speakers = e.Args[2] as string ?? "";
            string lines = e.Args.Length >= 4 ? (e.Args[3] as string ?? "") : "";
            if (string.IsNullOrEmpty(block) || string.IsNullOrEmpty(root)) return;

            API.QueueAction(() =>
            {
                if (_isHost || !_running) return;
                _pendingDlg = true;
                _pendingDlgBlock = block;
                _pendingDlgRoot = root;
                _pendingDlgSpeakers = speakers;
                _pendingDlgLines = lines;
                _pendingDlgSlot = 7;
                _pendingDlgRequestedAt = DateTime.UtcNow;

                Function.Call(Hash.REQUEST_ADDITIONAL_TEXT, block, 7);
            });
        }

        private void OnDialogueStopReceived(CustomEventReceivedArgs e)
        {
            if (!_running) return;
            API.QueueAction(() =>
            {
                if (_isHost || !_running) return;
                _pendingDlg = false;
                if (Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING))
                {
                    Function.Call(Hash.STOP_SCRIPTED_CONVERSATION, false);
                }
            });
        }

        private void TickPendingDialogue()
        {
            if (!_pendingDlg || _isHost) return;

            double elapsed = (DateTime.UtcNow - _pendingDlgRequestedAt).TotalMilliseconds;
            bool loaded = Function.Call<bool>(Hash.HAS_ADDITIONAL_TEXT_LOADED, _pendingDlgSlot);

            if (!loaded)
            {
                // Fallback to slot 6 if slot 7 didn't load within 700ms
                if (elapsed > 700 && _pendingDlgSlot == 7)
                {
                    _pendingDlgSlot = 6;
                    Function.Call(Hash.REQUEST_ADDITIONAL_TEXT, _pendingDlgBlock, 6);
                }
                else if (elapsed > 3500)
                {
                    _pendingDlg = false;
                    SendTelemetry("DLG_TIMEOUT block=" + _pendingDlgBlock + " root=" + _pendingDlgRoot);
                }
                return;
            }

            _pendingDlg = false;

            try
            {
                if (Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING))
                {
                    Function.Call(Hash.STOP_SCRIPTED_CONVERSATION, false);
                }

                Function.Call(Hash.CREATE_NEW_SCRIPTED_CONVERSATION);

                int defaultSpeaker = 0;
                bool hasDefaultSpeaker = false;
                if (!string.IsNullOrEmpty(_pendingDlgSpeakers))
                {
                    string[] spkParts = _pendingDlgSpeakers.Split('|');
                    for (int i = 0; i < spkParts.Length; i++)
                    {
                        int colon = spkParts[i].IndexOf(':');
                        if (colon <= 0) continue;
                        int slot;
                        if (!int.TryParse(spkParts[i].Substring(0, colon), out slot)) continue;
                        string voice = spkParts[i].Substring(colon + 1);
                        if (string.IsNullOrEmpty(voice)) continue;

                        Function.Call(Hash.ADD_PED_TO_CONVERSATION, slot, 0, voice);
                        if (!hasDefaultSpeaker)
                        {
                            defaultSpeaker = slot;
                            hasDefaultSpeaker = true;
                        }
                    }
                }

                string slData = "";
                string slLabel = _pendingDlgRoot + "SL";
                if (Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, slLabel))
                {
                    slData = Function.Call<string>(Hash.GET_FILENAME_FOR_AUDIO_CONVERSATION, slLabel) ?? "";
                }

                int added = 0;
                List<string> lineLabels = new List<string>();
                if (!string.IsNullOrEmpty(_pendingDlgLines))
                {
                    string[] rawLines = _pendingDlgLines.Split('|');
                    for (int i = 0; i < rawLines.Length; i++)
                    {
                        if (!string.IsNullOrEmpty(rawLines[i])) lineLabels.Add(rawLines[i]);
                    }
                }

                if (lineLabels.Count > 0)
                {
                    for (int i = 0; i < lineLabels.Count; i++)
                    {
                        string lbl = lineLabels[i];
                        string audioLbl = lbl + "A";
                        if (!Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, audioLbl)) continue;

                        string audioFile = Function.Call<string>(Hash.GET_FILENAME_FOR_AUDIO_CONVERSATION, audioLbl);
                        if (string.IsNullOrEmpty(audioFile)) continue;

                        int spk = GetSlIndex(slData, i * 3, defaultSpeaker);
                        int lst = GetSlIndex(slData, i * 3 + 1, 0);
                        int aud = GetSlIndex(slData, i * 3 + 2, 1);
                        string sub = Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, lbl) ? lbl : audioFile;

                        Function.Call(Hash.ADD_LINE_TO_CONVERSATION, spk, audioFile, sub, lst, aud, false, false, false, false, 0, false, false, false);
                        added++;
                    }
                }

                if (added == 0)
                {
                    // Standard numbered lines: ROOT_1A, ROOT_2A, ...
                    for (int i = 0; i < 40; i++)
                    {
                        string lbl = _pendingDlgRoot + "_" + (i + 1);
                        string audioLbl = lbl + "A";
                        if (!Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, audioLbl)) break;

                        string audioFile = Function.Call<string>(Hash.GET_FILENAME_FOR_AUDIO_CONVERSATION, audioLbl);
                        if (string.IsNullOrEmpty(audioFile)) break;

                        int spk = GetSlIndex(slData, i * 3, defaultSpeaker);
                        int lst = GetSlIndex(slData, i * 3 + 1, 0);
                        int aud = GetSlIndex(slData, i * 3 + 2, 1);
                        string sub = Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, lbl) ? lbl : audioFile;

                        Function.Call(Hash.ADD_LINE_TO_CONVERSATION, spk, audioFile, sub, lst, aud, false, false, false, false, 0, false, false, false);
                        added++;
                    }
                }

                if (added == 0)
                {
                    // Single-line conversation: ROOTA
                    string singleAudioLbl = _pendingDlgRoot + "A";
                    if (Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, singleAudioLbl))
                    {
                        string audioFile = Function.Call<string>(Hash.GET_FILENAME_FOR_AUDIO_CONVERSATION, singleAudioLbl);
                        if (!string.IsNullOrEmpty(audioFile))
                        {
                            int spk = GetSlIndex(slData, 0, defaultSpeaker);
                            int lst = GetSlIndex(slData, 1, 0);
                            int aud = GetSlIndex(slData, 2, 1);
                            string sub = Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, _pendingDlgRoot) ? _pendingDlgRoot : audioFile;

                            Function.Call(Hash.ADD_LINE_TO_CONVERSATION, spk, audioFile, sub, lst, aud, true, false, false, false, 0, false, false, false);
                            added++;
                        }
                    }
                }

                if (added > 0)
                {
                    Function.Call(Hash.START_SCRIPT_CONVERSATION, true, true, false, false);
                }
                SendTelemetry("DLG_REPLAY block=" + _pendingDlgBlock + " root=" + _pendingDlgRoot + " slot=" + _pendingDlgSlot + " added=" + added + " slLen=" + slData.Length);
            }
            catch (Exception ex) { SendTelemetry("DLG_ERR: " + ex.Message); }
        }

        private static int GetSlIndex(string sl, int pos, int fallback)
        {
            if (string.IsNullOrEmpty(sl) || pos < 0 || pos >= sl.Length) return fallback;
            char c = sl[pos];
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'Z') return 10 + (c - 'A');
            if (c >= 'a' && c <= 'z') return 10 + (c - 'a');
            return fallback;
        }

        private void SnapshotHostPreCutsceneRemoteVehicles()
        {
            _hostPreCutsceneRemoteVehIds.Clear();
            _hostCutsceneSpawnedRemoteVehIds.Clear();
            if (!_isHost || _vehsByIdField == null) return;
            try
            {
                Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv == null) return;
                foreach (KeyValuePair<int, SyncedVehicle> kv in dv)
                {
                    if (kv.Value != null && !kv.Value.IsLocal)
                    {
                        _hostPreCutsceneRemoteVehIds.Add(kv.Key);
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1166", coopEx); }
        }

        private void HideSyncedEntitiesDuringCutscene()
        {
            try
            {
                // Hide floating RAGECOOP player nametags during cutscenes on BOTH Host & Buddy
                SetPlayerNameTagsVisible(false);

                if (_isHost)
                {
                    // On HOST: hide ALL remote synced peds coming back from Buddies (remote players + cutscene actors!)
                    // using cutscene visibility + alpha=0 so Host NEVER sees doubled cutscene actors,
                    // and alpha resets cleanly on the exact frame the cutscene ends!
                    if (_pedsByIdField != null)
                    {
                        Dictionary<int, SyncedPed> d = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>;
                        if (d != null)
                        {
                            foreach (SyncedPed sp in new List<SyncedPed>(d.Values))
                            {
                                if (sp != null && !sp.IsLocal && sp.MainPed != null && sp.MainPed.Exists())
                                {
                                    Function.Call(Hash.SET_ENTITY_VISIBLE_IN_CUTSCENE, sp.MainPed.Handle, false, false);
                                    Function.Call(Hash.SET_ENTITY_ALPHA, sp.MainPed.Handle, 0, false);
                                    if (!_hiddenForCutscene.Contains(sp.MainPed))
                                        _hiddenForCutscene.Add(sp.MainPed);
                                }
                            }
                        }
                    }
                    // Also hide, ghost, and fire/explosion-proof remote synced vehicles from Buddy during Host cutscenes
                    // so Buddy's cutscene vehicles can NEVER clip into or detonate Host's cutscene planes/vehicles!
                    if (_vehsByIdField != null)
                    {
                        Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                        if (dv != null)
                        {
                            foreach (SyncedVehicle sv in new List<SyncedVehicle>(dv.Values))
                            {
                                if (sv != null && !sv.IsLocal && sv.MainVehicle != null && sv.MainVehicle.Exists())
                                {
                                    Vehicle rv = sv.MainVehicle;
                                    Function.Call(Hash.SET_ENTITY_VISIBLE_IN_CUTSCENE, rv.Handle, false, false);
                                    Function.Call(Hash.SET_ENTITY_ALPHA, rv.Handle, 0, false);
                                    Function.Call(Hash.SET_ENTITY_COLLISION, rv.Handle, false, false);
                                    Function.Call(Hash.SET_ENTITY_PROOFS, rv.Handle, true, true, true, true, true, true, true, true);
                                    if (!_hostPreCutsceneRemoteVehIds.Contains(sv.ID) && !_activeWingmanSyncIds.Contains(sv.ID))
                                    {
                                        // Spawned BY Buddy's cutscene -> guaranteed duplicate! Freeze & banish immediately; NEVER restore collision!
                                        _hostCutsceneSpawnedRemoteVehIds.Add(sv.ID);
                                        rv.IsPositionFrozen = true;
                                        rv.PositionNoOffset = new Vector3(0f, 0f, -500f);
                                    }
                                    else
                                    {
                                        if (!_hiddenForCutscene.Contains(rv))
                                            _hiddenForCutscene.Add(rv);
                                        if (!_collisionDisabledCutsceneVehs.Contains(rv))
                                            _collisionDisabledCutsceneVehs.Add(rv);
                                    }
                                }
                            }
                        }
                    }
                    return;
                }

                // On BUDDY: hide synced PED clones from Host so cutscene actors don't double,
                // while KEEPING synced vehicles visible inside the cutscene!
                if (_pedsByIdField != null)
                {
                    Dictionary<int, SyncedPed> d = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>;
                    if (d != null)
                    {
                        foreach (SyncedPed sp in new List<SyncedPed>(d.Values))
                        {
                            if (sp != null && !sp.IsLocal && sp.MainPed != null && sp.MainPed.Exists())
                            {
                                if (sp.MainPed.IsVisible)
                                {
                                    sp.MainPed.IsVisible = false;
                                    _hiddenForCutscene.Add(sp.MainPed);
                                }
                            }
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
                            if (sv != null && !sv.IsLocal && sv.MainVehicle != null && sv.MainVehicle.Exists())
                            {
                                // Hide remote synced world vehicles during cutscenes so they NEVER double-up
                                // on top of the cutscene's own animated vehicles!
                                if (sv.MainVehicle.IsVisible)
                                {
                                    sv.MainVehicle.IsVisible = false;
                                    Function.Call(Hash.SET_ENTITY_VISIBLE_IN_CUTSCENE, sv.MainVehicle.Handle, false, false);
                                    _hiddenForCutscene.Add(sv.MainVehicle);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1277", coopEx); }
        }

        private void RestoreHiddenCutsceneEntities()
        {
            SetPlayerNameTagsVisible(true);

            // On HOST: FIRST purge every remote vehicle that was spawned by Buddy's cutscene BEFORE restoring any collision!
            // Re-enabling collision on cutscene-cloned planes (like Cuban 800s in Nervous Ron) detonated Ron's plane on frame 0!
            if (_isHost && _vehsByIdField != null && _hostCutsceneSpawnedRemoteVehIds.Count > 0)
            {
                try
                {
                    Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                    if (dv != null)
                    {
                        foreach (int csId in new List<int>(_hostCutsceneSpawnedRemoteVehIds))
                        {
                            SyncedVehicle sv;
                            if (dv.TryGetValue(csId, out sv) && sv != null && !sv.IsLocal && sv.MainVehicle != null && sv.MainVehicle.Exists())
                            {
                                Vehicle rv = sv.MainVehicle;
                                int mHash = rv.Model.Hash;
                                Function.Call(Hash.SET_ENTITY_COLLISION, rv.Handle, false, false);
                                Function.Call(Hash.SET_ENTITY_ALPHA, rv.Handle, 0, false);
                                rv.IsPositionFrozen = true;
                                rv.PositionNoOffset = new Vector3(0f, 0f, -500f);
                                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, rv.Handle, true, true);
                                rv.Delete();
                                _delVehsCount++;
                                _dupVehKillsCount++;
                                API.SendCustomEvent(EVT_COOP_CMD, "KILL_DUP_VEH", csId);
                                SendDiag("CS_DUP_PURGE", string.Format(CultureInfo.InvariantCulture,
                                    "rvId={0} model=0x{1:X} total={2}", csId, mHash, _dupVehKillsCount), 0.5);
                            }
                            else
                            {
                                API.SendCustomEvent(EVT_COOP_CMD, "KILL_DUP_VEH", csId);
                            }
                        }
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1319", coopEx); }
            }

            // Build list of nearby local Host mission vehicles so we apply pairwise no-collision BEFORE restoring world collision
            List<Vehicle> hostMissionVehs = null;
            if (_isHost)
            {
                try
                {
                    Ped me = Game.Player.Character;
                    if (me != null && me.Exists())
                    {
                        Vehicle[] allNear = World.GetNearbyVehicles(me.Position, 160f);
                        if (allNear != null && allNear.Length > 0)
                        {
                            hostMissionVehs = new List<Vehicle>();
                            for (int k = 0; k < allNear.Length; k++)
                            {
                                Vehicle lv = allNear[k];
                                if (lv == null || !lv.Exists() || IsRemoteSyncedVehicle(lv.Handle)) continue;
                                if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, lv.Handle))
                                    hostMissionVehs.Add(lv);
                            }
                        }
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1345", coopEx); }
            }

            for (int i = 0; i < _hiddenForCutscene.Count; i++)
            {
                try
                {
                    if (_hiddenForCutscene[i] != null && _hiddenForCutscene[i].Exists())
                    {
                        Function.Call(Hash.RESET_ENTITY_ALPHA, _hiddenForCutscene[i].Handle);
                        _hiddenForCutscene[i].IsVisible = true;
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1358", coopEx); }
            }
            for (int i = 0; i < _collisionDisabledCutsceneVehs.Count; i++)
            {
                try
                {
                    Vehicle cv = _collisionDisabledCutsceneVehs[i];
                    if (cv != null && cv.Exists())
                    {
                        // Pre-apply pairwise no-collision against EVERY Host mission vehicle BEFORE turning world collision back on!
                        if (hostMissionVehs != null)
                        {
                            for (int m = 0; m < hostMissionVehs.Count; m++)
                            {
                                Vehicle lv = hostMissionVehs[m];
                                if (lv != null && lv.Exists() && lv.Handle != cv.Handle)
                                {
                                    float noColRad = Math.Max(GetVehicleNoColRadius(cv), GetVehicleNoColRadius(lv));
                                    if (cv.Position.DistanceTo(lv.Position) < noColRad + 6f)
                                    {
                                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, cv.Handle, lv.Handle, false);
                                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, lv.Handle, cv.Handle, false);
                                    }
                                }
                            }
                        }
                        Function.Call(Hash.SET_ENTITY_PROOFS, cv.Handle, false, false, false, false, false, false, false, false);
                        Function.Call(Hash.SET_ENTITY_COLLISION, cv.Handle, true, true);
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1388", coopEx); }
            }
            _collisionDisabledCutsceneVehs.Clear();
            _hiddenForCutscene.Clear();
            CleanupCutsceneStandInPeds();
            try
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists()) me.IsVisible = true;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1398", coopEx); }
        }

        private void OnCutsceneStartReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !_mediaSyncEnabled || e.Args == null || e.Args.Length < 1) return;
            string cname = e.Args[0] as string ?? "";
            if (string.IsNullOrEmpty(cname)) return;

            API.QueueAction(() =>
            {
                if (_isHost || !_running) return;
                // Guard against duplicate triggers of the same cutscene
                if (cname == _pendingCutscene) return;
                if (_buddyPlayingCutscene && cname == _activeCutsceneName) return;
                if (cname == _activeCutsceneName && (DateTime.UtcNow - _lastCutsceneStartAt).TotalSeconds < 10.0) return;

                _pendingCutscene = cname;
                _pendingCutsceneRequestedAt = DateTime.UtcNow;
                PreloadCutsceneStandInModels();
                Function.Call(Hash.REQUEST_CUTSCENE, cname, 8);
            });
        }

        private void GetHostPositionAndVehicleSyncInfo(out Vector3 pos, out bool inVeh, out int vehSyncId, out int freeSeatIdx)
        {
            pos = Vector3.Zero;
            inVeh = false;
            vehSyncId = 0;
            freeSeatIdx = -1;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            pos = me.Position;
            if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists())
            {
                inVeh = true;
                Vehicle v = me.CurrentVehicle;
                VehicleSeat freeSeat;
                if (TryFindFreePassengerSeat(v, out freeSeat))
                {
                    freeSeatIdx = (int)freeSeat;
                    v.LockStatus = VehicleLockStatus.Unlocked;
                    Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, v.Handle, 1);
                    Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED_FOR_ALL_PLAYERS, v.Handle, false);
                }
                if (_getVehicleByHandle != null)
                {
                    try
                    {
                        SyncedVehicle sv = _getVehicleByHandle.Invoke(null, new object[] { v.Handle }) as SyncedVehicle;
                        if (sv != null && sv.ID != 0)
                        {
                            ForceSendVehicleFullSyncNow(sv);
                            vehSyncId = sv.ID;
                        }
                    }
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1456", coopEx); }
                }
            }
        }

        private static bool IsPedInAircraftOrParachute(Ped p)
        {
            if (p == null || !p.Exists()) return false;
            try
            {
                if (p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Exists())
                {
                    Vehicle v = p.CurrentVehicle;
                    if (v.IsPlane || v.IsHelicopter) return true;
                }
                int chute = Function.Call<int>(Hash.GET_PED_PARACHUTE_STATE, p.Handle);
                if (chute > 0) return true;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1474", coopEx); }
            return false;
        }

        private static bool TryFindSafeGroundZ(Vector3 refPos, bool allowDeepDrop, out float groundZ)
        {
            groundZ = refPos.Z;
            float[] offsets = allowDeepDrop
                ? new float[] { 2.5f, 12.0f, 50.0f, 200.0f, 600.0f }
                : new float[] { 2.5f, 10.0f, 30.0f };

            for (int i = 0; i < offsets.Length; i++)
            {
                float probeZ = refPos.Z + offsets[i];
                if (probeZ > 1200f) probeZ = 1200f;
                OutputArgument outZ = new OutputArgument();
                bool ok = Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, refPos.X, refPos.Y, probeZ, outZ, false);
                if (ok)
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

        private void SendHostCutsceneStop()
        {
            if (!_isHost || !_running) return;
            Vector3 pos;
            bool inVeh;
            int vehSyncId;
            int freeSeatIdx;
            GetHostPositionAndVehicleSyncInfo(out pos, out inVeh, out vehSyncId, out freeSeatIdx);

            // Guard against transient cutscene staging Z up in the sky if Host is on foot / ground car
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && !IsPedInAircraftOrParachute(me) && !inVeh)
            {
                float hAbove = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle);
                if (hAbove > 4.0f || Function.Call<bool>(Hash.IS_ENTITY_IN_AIR, me.Handle))
                {
                    float gz;
                    if (TryFindSafeGroundZ(pos, true, out gz))
                    {
                        pos.Z = gz + 0.25f;
                    }
                }
            }

            API.SendCustomEvent(EVT_CUTSCENE_STOP, pos.X, pos.Y, pos.Z, inVeh, vehSyncId, freeSeatIdx);
        }

        private static bool IsStoryProtagonistModel(int modelHash)
        {
            return modelHash == unchecked((int)PedHash.Michael) ||
                   modelHash == unchecked((int)PedHash.Franklin) ||
                   modelHash == unchecked((int)PedHash.Trevor);
        }

        private void CheckHostProtagonistSwitch()
        {
            if (!_isHost || !_running) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            if (me.IsDead)
            {
                _lastHostTrackPos = Vector3.Zero;
                _pendingHostSwitchRegroup = false;
                return;
            }

            // Cutscenes handle their own smooth post-cutscene regroup via EVT_CUTSCENE_STOP
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
            {
                _lastHostTrackModelHash = me.Model.Hash;
                _lastHostTrackPos = me.Position;
                _pendingHostSwitchRegroup = false;
                return;
            }

            // Wait for sky-zoom character switch transition to finish landing on the new protagonist
            if (Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS))
            {
                _pendingHostSwitchRegroup = true;
                return;
            }

            // Wait until Host ACTUALLY regains gameplay control after a cutscene (handles fades, teleports,
            // North Yankton -> Los Santos jumps, interior exits) and snap Partner RIGHT NEXT TO HOST!
            if (_hostWaitControlAfterCutscene)
            {
                DateTime now = DateTime.UtcNow;
                if ((now - _hostCutsceneEndedAt).TotalSeconds > 18.0)
                {
                    _hostWaitControlAfterCutscene = false;
                    _hostControlRegainedAt = DateTime.MinValue;
                }
                else
                {
                    bool hasControl = Function.Call<bool>(Hash.IS_PLAYER_CONTROL_ON, Game.Player.Handle) &&
                                      !Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) &&
                                      !Function.Call<bool>(Hash.IS_SCREEN_FADING_OUT) &&
                                      !Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) &&
                                      !Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS);
                    if (hasControl)
                    {
                        if (_hostControlRegainedAt == DateTime.MinValue)
                        {
                            _hostControlRegainedAt = now;
                        }
                        else if ((now - _hostControlRegainedAt).TotalMilliseconds >= 260.0)
                        {
                            _hostWaitControlAfterCutscene = false;
                            _hostControlRegainedAt = DateTime.MinValue;
                            Vector3 sendPos;
                            bool inVeh;
                            int vehSyncId;
                            int freeSeatIdx;
                            GetHostPositionAndVehicleSyncInfo(out sendPos, out inVeh, out vehSyncId, out freeSeatIdx);
                            if (sendPos.LengthSquared() > 1f)
                            {
                                if (!inVeh && !IsPedInAircraftOrParachute(me))
                                {
                                    float gz;
                                    if (TryFindSafeGroundZ(sendPos, true, out gz)) sendPos.Z = gz + 0.20f;
                                }
                                API.SendCustomEvent(EVT_COOP_CMD, "HOST_CONTROL_REGROUP", sendPos.X, sendPos.Y, sendPos.Z, inVeh, vehSyncId, freeSeatIdx);
                                SendDiag("HOST_CTRL_REGROUP", string.Format(CultureInfo.InvariantCulture,
                                    "pos=({0:F0},{1:F0},{2:F1}) inVeh={3} seat={4}",
                                    sendPos.X, sendPos.Y, sendPos.Z, inVeh ? 1 : 0, freeSeatIdx), 0.5);
                            }
                        }
                    }
                    else
                    {
                        _hostControlRegainedAt = DateTime.MinValue;
                    }
                }
            }

            int curModel = me.Model.Hash;
            Vector3 curPos = me.Position;

            bool switchedProtagonist = _lastHostTrackModelHash != 0 &&
                                       curModel != _lastHostTrackModelHash &&
                                       IsStoryProtagonistModel(_lastHostTrackModelHash) &&
                                       IsStoryProtagonistModel(curModel);

            bool missionTeleport = Game.IsMissionActive &&
                                   _lastHostTrackPos.LengthSquared() > 1f &&
                                   curPos.DistanceTo(_lastHostTrackPos) > 180f;

            if (_pendingHostSwitchRegroup || switchedProtagonist || missionTeleport)
            {
                _pendingHostSwitchRegroup = false;
                DateTime now = DateTime.UtcNow;
                if ((now - _lastHostSwitchRegroupSentAt).TotalSeconds >= 2.5 && curPos.LengthSquared() > 1f)
                {
                    _lastHostSwitchRegroupSentAt = now;
                    Vector3 sendPos;
                    bool inVeh;
                    int vehSyncId;
                    int freeSeatIdx;
                    GetHostPositionAndVehicleSyncInfo(out sendPos, out inVeh, out vehSyncId, out freeSeatIdx);
                    API.SendCustomEvent(EVT_COOP_CMD, "HOST_SWITCH_REGROUP", sendPos.X, sendPos.Y, sendPos.Z, inVeh, vehSyncId, freeSeatIdx);
                    SendTelemetry("HOST_SWITCH_REGROUP model=" + curModel + " warp=" + (missionTeleport ? 1 : 0) + " inVeh=" + (inVeh ? 1 : 0));
                }
            }

            _lastHostTrackModelHash = curModel;
            _lastHostTrackPos = curPos;
        }

        private void HandleKillDupVehCommand(int syncId)
        {
            if (_isHost || !_running || syncId == 0 || _vehsByIdField == null) return;
            if (syncId == _buddyMyWingmanSyncId) return;
            try
            {
                Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv == null || !dv.ContainsKey(syncId)) return;
                SyncedVehicle sv = dv[syncId];
                if (sv == null || !sv.IsLocal) return;
                Vehicle v = sv.MainVehicle;
                if (v == null || !v.Exists()) return;

                Ped me = Game.Player.Character;
                if (me != null && me.Exists() && me.IsInVehicle() && me.CurrentVehicle == v) return;

                Function.Call(Hash.SET_ENTITY_COLLISION, v.Handle, false, false);
                Function.Call(Hash.SET_ENTITY_ALPHA, v.Handle, 0, false);
                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v.Handle, true, true);
                v.Delete();
                _delVehsCount++;
                SendDiag("BUDDY_KILL_DUP", "id=" + syncId + " m=0x" + v.Model.Hash.ToString("X"), 0.5);
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1693", coopEx); }
        }

        private void OnCutsceneStopReceived(CustomEventReceivedArgs e)
        {
            if (!_running) return;

            CutsceneStopMessage msg = CutsceneStopMessage.Decode(e?.Args);
            bool hasCoords = msg.HasCoords;
            Vector3 hostPos = hasCoords ? new Vector3(msg.X, msg.Y, msg.Z) : Vector3.Zero;
            bool hostInVeh = msg.HostInVehicle;
            int hostVehSyncId = msg.HostVehSyncId;
            int freeSeatIdx = msg.FreeSeatIdx;

            API.QueueAction(() =>
            {
                if (_isHost || !_running) return;
                _pendingCutscene = "";
                _buddyRegroupAt = DateTime.MinValue;

                bool wasInCutscene = _buddyPlayingCutscene ||
                                     Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) ||
                                     Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);

                if (wasInCutscene)
                {
                    _buddyPlayingCutscene = false;
                    Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
                    Function.Call(Hash.REMOVE_CUTSCENE);
                    RestoreHiddenCutsceneEntities();
                }

                Vector3 targetPos = hostPos.LengthSquared() > 1f ? hostPos : _lastSeenHostPos;
                Ped me = Game.Player.Character;
                bool farFromHost = me != null && me.Exists() && targetPos.LengthSquared() > 1f && me.Position.DistanceTo(targetPos) > 28f;
                bool shouldSeat = hostInVeh && freeSeatIdx >= 0 && (me == null || !me.Exists() || !me.IsInVehicle());

                if (wasInCutscene || _protectedForHostCutscene || farFromHost || shouldSeat)
                {
                    _protectedForHostCutscene = false;
                    BeginSmoothRegroup(targetPos, hostInVeh, hostVehSyncId, freeSeatIdx, "cutscene_stop");
                }
            });
        }

        private void BeginSmoothRegroup(Vector3 targetPos, bool hostInVeh, int hostVehSyncId, int freeSeatIdx, string reason)
        {
            if (_isHost || !_running || _buddyDowned) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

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
                if (me != null && me.Exists() && !_protectedForHostCutscene && !_buddyDowned && _buddySpawnProtectUntil == DateTime.MinValue)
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
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1789", coopEx); }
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
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L1833", coopEx); }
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

            // 2. Clean warp beside Host (request collision, probe real ground Z near Host, freeze until collision loads!)
            if (destPos.LengthSquared() > 1f)
            {
                Vector3 warpPos = destPos;
                if (hostPed != null && hostPed.Exists())
                {
                    warpPos = destPos - hostPed.ForwardVector * 2.4f + new Vector3(0f, 0f, 0.25f);
                }
                else
                {
                    warpPos = destPos + new Vector3(1.8f, 1.8f, 0.25f);
                }

                Function.Call(Hash.REQUEST_COLLISION_AT_COORD, warpPos.X, warpPos.Y, warpPos.Z);

                if (!hostInAirVeh)
                {
                    float gz;
                    if (TryFindSafeGroundZ(warpPos, true, out gz))
                    {
                        warpPos.Z = gz + 0.20f;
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
                HandleBuddySeatInHostVeh(_smoothRegroupHostVehSyncId, _smoothRegroupFreeSeatIdx, destPos);
                _buddyWarpedForSeat = true;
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
                    // Now that collision is loaded, re-snap to exact ground Z before unfreezing so Partner NEVER spawns in the sky!
                    if (me != null && me.Exists() && !me.IsInVehicle())
                    {
                        Ped hostPed = GetHostRemotePed();
                        if (!IsPedInAircraftOrParachute(hostPed))
                        {
                            float finalGz;
                            if (TryFindSafeGroundZ(me.Position, true, out finalGz))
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
                    ApplyLiveCutsceneActorOutfits();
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

            if (Function.Call<bool>(Hash.CAN_REQUEST_ASSETS_FOR_CUTSCENE_ENTITY))
            {
                ApplyHostOutfitToCutsceneProtagonist();
            }

            if (Function.Call<bool>(Hash.HAS_CUTSCENE_LOADED))
            {
                string played = _pendingCutscene;
                _pendingCutscene = "";
                _activeCutsceneName = played;
                _lastCutsceneStartAt = DateTime.UtcNow;
                _buddyPlayingCutscene = true;
                HideSyncedEntitiesDuringCutscene();

                // Register dressed Michael/Franklin/Trevor stand-in peds (usage=0, Rockstar-native!)
                // with Host's exact clothes & props, plus cutscene vehicles!
                RegisterProtagonistsWithHostOutfitsForCutscene();
                ApplyHostOutfitToCutsceneProtagonist();
                RegisterCutsceneVehiclesAndKeepVisible();

                Function.Call(Hash.START_CUTSCENE, 0);
                SendTelemetry("CS_STARTED name=" + played);
                return;
            }

            if ((DateTime.UtcNow - _pendingCutsceneRequestedAt).TotalSeconds > 6.0)
            {
                SendTelemetry("CS_TIMEOUT name=" + _pendingCutscene);
                _pendingCutscene = "";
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
                if (!_protectedForHostCutscene && !_buddyDowned && !_smoothRegroupProtectApplied)
                {
                    me.IsInvincible = false;
                }
            }

            // 1. Instant-kill fallback (RPG/explosion dropped Health straight to 0 in 1 frame):
            //    Resurrect IMMEDIATELY on frame 0 so GTA V's WASTED/hospital fade never begins!
            if (me.IsDead || me.Health <= 0)
            {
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
                    me.Health = 125;
                    me.IsInvincible = true;
                    Function.Call(Hash.SET_PED_TO_RAGDOLL, me.Handle, 2000, 2000, 0, false, false, false);
                }
                if (!_buddyDowned)
                {
                    _buddyDowned = true;
                    _buddyDownedAt = now;
                    SendTelemetry("BUDDY_DOWNED (instant-revive) -> regrouping at host in 2s");
                }
            }
            // 2. Normal lethal-hit catch (GTA V ped death threshold is 100; <= 118 catches lethal damage BEFORE WASTED!)
            else if (!_buddyDowned && me.Health <= 118)
            {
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

            // 3. Downed countdown -> clean revive beside Host (zero hospital screen, zero slow-mo!)
            if (_buddyDowned)
            {
                double secs = (now - _buddyDownedAt).TotalSeconds;
                if (secs < 2.0)
                {
                    GTA.UI.Screen.ShowSubtitle("~r~Downed!~w~ Reviving beside Host...", 500);
                    return;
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

                TeleportToBuddy(false);
                Notification.PostTicker("~g~Co-op Revive:~w~ Back beside Host! (3s shield)", false);
                SendTelemetry("BUDDY_RESPAWNED cleanly at host");
                return;
            }

            // Post-cutscene airborne safety net: if GTA V drops Partner high in the air after a cutscene ends,
            // snap them cleanly down onto safe ground beside Host before they plummet!
            if (_postCutsceneGroundWatchUntil != DateTime.MinValue && now < _postCutsceneGroundWatchUntil &&
                _smoothRegroupPhase == SmoothRegroupPhase.Idle && !_buddyPlayingCutscene &&
                !me.IsInVehicle() && !IsPedInAircraftOrParachute(me) &&
                (now - _lastAirSnapAt).TotalMilliseconds >= 350.0)
            {
                float hAbove = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle);
                bool airborne = hAbove > 3.8f || (Function.Call<bool>(Hash.IS_ENTITY_IN_AIR, me.Handle) && hAbove > 2.2f);
                if (airborne)
                {
                    Ped hp = GetHostRemotePed();
                    if (!IsPedInAircraftOrParachute(hp))
                    {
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
                }
            }

            // Fallback post-cutscene regroup if Buddy's cutscene finished before EVT_CUTSCENE_STOP arrived
            if (_buddyRegroupAt != DateTime.MinValue && now >= _buddyRegroupAt)
            {
                _buddyRegroupAt = DateTime.MinValue;
                if (!me.IsInVehicle() && _smoothRegroupPhase == SmoothRegroupPhase.Idle)
                {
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
                        bool badHeight = myHeightAbove > 3.5f || (hostPos.Length() > 1f && Math.Abs(me.Position.Z - hostPos.Z) > 6.5f);
                        if (hostPos.Length() > 1f && (me.Position.DistanceTo(hostPos) > 45f || badHeight))
                        {
                            BeginSmoothRegroup(hostPos, false, 0, -1, "cutscene_fallback");
                        }
                    }
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L2222", coopEx); }
                }
            }
        }

        // ============================================================
        // STATE SYNC (POLICE, MONEY, ARMOR, WEAPONS, BLIPS, CUTSCENE)
        // ============================================================
        private void OnHostStateReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !HostStateMessage.TryDecode(e?.Args, out HostStateMessage msg)) return;
            int hostWanted = msg.Wanted;
            int hostMoney = msg.Money;
            int hostWeapon = msg.WeaponHash;
            int hostAmmo = msg.Ammo;
            bool hasObj = msg.HasObjective;
            float ox = msg.ObjX;
            float oy = msg.ObjY;
            float oz = msg.ObjZ;
            bool hostMission = msg.InMission;
            int hostArmor = msg.Armor;
            bool hostCutscene = msg.InCutscene;
            string encodedBlips = msg.EncodedBlips;
            string encodedDoors = msg.EncodedDoors;
            bool hasHostPos = msg.HasHostPos;
            float hx = msg.HostX;
            float hy = msg.HostY;
            float hz = msg.HostZ;
            int hostMaxWanted = msg.MaxWanted;
            int hostHpPct = msg.HpPct;
            string hostObjHint = msg.ObjHint;

            API.QueueAction(() =>
            {
                if (_isHost || !_running) return;
                if (hasHostPos) _lastSeenHostPos = new Vector3(hx, hy, hz);
                _lastHostInMission = hostMission;
                _lastHostHpPct = hostHpPct;
                _lastHostArmorVal = Math.Max(0, hostArmor);
                _lastHostHasObj = hasObj;
                _lastHostObjPos = new Vector3(ox, oy, oz);
                _lastHostObjHint = hostObjHint;
                ApplySyncedHostDoors(encodedDoors);
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;

                // 1. Sync Max Wanted Level & Police Stars (exact match to Rockstar's mission cop rules!)
                int clampedMax = Math.Max(0, Math.Min(5, hostMaxWanted));
                Function.Call(Hash.SET_MAX_WANTED_LEVEL, clampedMax);

                int myWanted = Game.Player.WantedLevel;
                if (clampedMax == 0)
                {
                    if (myWanted > 0)
                    {
                        Game.Player.WantedLevel = 0;
                        Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player.Handle, false);
                    }
                    _lastAppliedHostWanted = 0;
                }
                else if (myWanted > hostWanted && hostWanted == _lastAppliedHostWanted)
                {
                    int reportWanted = Math.Min(myWanted, clampedMax);
                    if (reportWanted > hostWanted && (DateTime.UtcNow - _lastBuddyWantedSent).TotalSeconds >= 2.0)
                    {
                        _lastBuddyWantedSent = DateTime.UtcNow;
                        API.SendCustomEvent(EVT_BUDDY_WANTED, reportWanted);
                    }
                    _lastAppliedHostWanted = hostWanted;
                }
                else if (myWanted != hostWanted)
                {
                    int targetW = Math.Min(hostWanted, clampedMax);
                    Game.Player.WantedLevel = targetW;
                    Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player.Handle, false);
                    _lastAppliedHostWanted = targetW;
                }
                else
                {
                    _lastAppliedHostWanted = hostWanted;
                }

                // 2. Co-op Wallet is driven authoritatively by server WALLET_SYNC; seed once before first server sync if unset
                if (hostMoney >= 0 && _partnerSaveGuard.CoopWalletCash < 0)
                {
                    _partnerSaveGuard.UpdateAuthoritativeWalletBalance(hostMoney);
                    _lastAppliedHostMoney = hostMoney;
                }

                // 3. Sync Armor upward
                if (hostArmor >= 0 && hostArmor != _lastAppliedHostArmor)
                {
                    if (hostArmor > me.Armor) me.Armor = hostArmor;
                    _lastAppliedHostArmor = hostArmor;
                }

                // 4. Sync Weapons + Ammo through the single PartnerSaveGuard inventory owner
                _partnerSaveGuard.GrantSessionWeapon(_partnerSaveBackend, unchecked((uint)hostWeapon), hostAmmo);

                // 5. Cutscene protection fallback (when buddy isn't already playing the synced cutscene)
                if (hostCutscene)
                {
                    if (!_protectedForHostCutscene)
                    {
                        _protectedForHostCutscene = true;
                        me.IsInvincible = true;
                    }
                    if (!_buddyPlayingCutscene && string.IsNullOrEmpty(_pendingCutscene))
                    {
                        GTA.UI.Screen.ShowSubtitle("~y~Host is in a cutscene...~w~ (protected until it ends)", 1200);
                    }
                }
                else if (_protectedForHostCutscene)
                {
                    _protectedForHostCutscene = false;
                    if (!_smoothRegroupProtectApplied && !_buddyDowned && _buddySpawnProtectUntil == DateTime.MinValue)
                    {
                        me.IsInvincible = false;
                    }
                }

                // 6. Auto-regroup disabled during live missions (use F11 or F7 -> Summon Buddy when wanted!)

                // 7. Sync ALL Mission Blips
                if (!string.IsNullOrEmpty(encodedBlips))
                {
                    ApplyEncodedBlips(encodedBlips, hostMission);
                }
                else if (hasObj)
                {
                    string fallback = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:F0},{1:F0},{2:F0},{3},1",
                        ox, oy, oz, hostMission ? 5 : 27
                    );
                    ApplyEncodedBlips(fallback, hostMission);
                }
                else if (_syncedBlips.Count > 0)
                {
                    ClearSyncedBlips();
                }
            });
        }

        private void ApplyEncodedBlips(string encoded, bool hostMission)
        {
            if (encoded == _lastBlipSignature) return;

            ClearSyncedBlips();
            _lastBlipSignature = encoded;

            string[] entries = encoded.Split(';');
            bool routeSet = false;

            for (int i = 0; i < entries.Length && i < 12; i++)
            {
                string entry = entries[i];
                if (string.IsNullOrEmpty(entry)) continue;
                string[] parts = entry.Split(',');
                if (parts.Length < 5) continue;

                float x, y, z;
                int color, sprite;
                if (!float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)) continue;
                if (!float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) continue;
                if (!float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z)) continue;
                if (!int.TryParse(parts[3], out color)) continue;
                if (!int.TryParse(parts[4], out sprite)) continue;

                Blip b = World.CreateBlip(new Vector3(x, y, z));
                if (b == null || !b.Exists()) continue;

                b.Sprite = (BlipSprite)sprite;
                b.Color = (BlipColor)color;

                if (color == 5 || color == 66)
                {
                    b.Name = "Mission Objective (Host)";
                    if (!routeSet) { b.ShowRoute = true; routeSet = true; }
                }
                else if (color == 1)
                {
                    b.Name = "Mission Target";
                }
                else if (color == 3)
                {
                    b.Name = "Mission Ally / Vehicle";
                }
                else
                {
                    b.Name = hostMission ? "Mission Marker" : "Host Waypoint";
                    if (!routeSet && !hostMission) { b.ShowRoute = true; routeSet = true; }
                }

                _syncedBlips.Add(b);
            }
        }

        private void OnBuddyWantedReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !BuddyWantedMessage.TryDecode(e?.Args, out BuddyWantedMessage msg)) return;
            int buddyWanted = msg.WantedLevel;
            API.QueueAction(() =>
            {
                if (!_isHost || !_running) return;
                // Never give Host stars if the active mission disabled cops (SET_MAX_WANTED_LEVEL == 0)!
                int curMax = Function.Call<int>(Hash.GET_MAX_WANTED_LEVEL);
                if (curMax <= 0) return;
                int clamped = Math.Min(buddyWanted, curMax);
                if (clamped > Game.Player.WantedLevel)
                {
                    Game.Player.WantedLevel = clamped;
                    Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player.Handle, false);
                }
            });
        }

        // ============================================================
        // MAIN TICK LOOP
        // ============================================================
        private void OnTick()
        {
            if (!_running || IsSuperseded())
            {
                OnStop();
                return;
            }

            if (!API.IsOnServer)
                return;

            DrawMenuIfOpen();
            TickSyncStabilizer();
            TickVehicleRadioSync();
            CheckLocalMeleeSwing();
            TickRemoteMeleeAnim();

            DateTime now = DateTime.UtcNow;

            if ((now - _lastPurchasePruneAt).TotalSeconds >= 1.0)
            {
                _lastPurchasePruneAt = now;
                _pendingPurchases.PruneExpired(now);
            }

            if (_partnerSaveGuard.HasPendingRestoreRetry && (now - _lastRestoreRetryAt).TotalSeconds >= 2.0)
            {
                _lastRestoreRetryAt = now;
                _partnerSaveGuard.TryRetryPendingRestore(_partnerSaveBackend, out string retryNotice);
                if (!string.IsNullOrEmpty(retryNotice))
                {
                    Notification.PostTicker("~y~Grand Coop V:~w~ " + retryNotice, false);
                }
            }

            // Retry handshake every 2s until server confirms role
            if (!_roleKnown && (now - _lastHelloSend).TotalSeconds >= 2.0)
            {
                _lastHelloSend = now;
                API.SendCustomEvent(EVT_HELLO, SCRIPT_VER, GetLoadedClientHash());
            }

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
                TickHostWorldStateScan(now);
                // EVERY FRAME on Host: stop double vehicles & physics clipping BEFORE GTA V resolves a single crash impulse!
                GuardHostAgainstDuplicateRemoteVehicles();
            }

            // On Buddy: zero local spawn densities every frame (replaces buggy RAGECOOP WorldThread.Traffic!)
            if (_roleKnown && !_isHost)
            {
                if (_cleanWorldEnabled)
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
                TickPendingDialogue();
                TickPendingCutscene();
                TickBuddyAutoRespawnAndRegroup();
                TickBuddyDoorSync();
                TickBuddyWingmanSeat();
                DrawBuddyMissionHud();
            }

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
                if (_roleKnown && !_isHost)
                {
                    CheckPartnerFullVehiclePrompt();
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
            if (_roleKnown && (now - _lastVehDmgSend).TotalMilliseconds >= 750)
            {
                _lastVehDmgSend = now;
                CheckAndSendVehicleDamage();
            }

            // Every 1.2s on both Host & Buddy: sync outfits, hats, glasses, helmets & cutscene clothes
            if (_roleKnown && (now - _lastOutfitCheck).TotalMilliseconds >= 1200)
            {
                _lastOutfitCheck = now;
                CheckAndSendLocalOutfit();
                ReapplyRemotePlayerProps();
            }

            // Every 5s on both Host & Buddy: stream live diagnostics to server console
            if (_roleKnown && (now - _lastTelemSend).TotalSeconds >= 5.0)
            {
                _lastTelemSend = now;
                SendPeriodicTelemetry();
            }
        }

        private void RunPeriodicSync()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            int myGroup = me.RelationshipGroup.Hash;
            int buddyGroupHash = _buddyGroup.Hash;

            // Safety guarantee: whenever no cutscene is playing, ensure nothing stays stuck invisible!
            if (_hiddenForCutscene.Count > 0 && !Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
            {
                RestoreHiddenCutsceneEntities();
            }

            // CRITICAL: Keep SYNCPED (all synced NPCs & enemies) NEUTRAL so Buddy can shoot EVERY enemy!
            SetMutualRel(3, myGroup, _syncPedGroupHash);
            Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, me.Handle, true, false);

            // Put ONLY actual remote player peds into COOP_BUDDY (separate from SYNCPED NPCs!)
            HashSet<int> remotePlayerHandles = new HashSet<int>();
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null)
                {
                    foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                    {
                        if (kv.Key == API.LocalPlayerID) continue;
                        RageCoop.Client.Player pl = kv.Value;
                        Ped pPed = GetRemotePlayerPed(kv.Key);
                        if (pPed != null && pPed.Exists())
                        {
                            remotePlayerHandles.Add(pPed.Handle);
                            if (pPed.RelationshipGroup.Hash != buddyGroupHash)
                            {
                                pPed.RelationshipGroup = _buddyGroup;
                                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, pPed.Handle, buddyGroupHash);
                                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_DEFAULT_HASH, pPed.Handle, buddyGroupHash);
                            }
                        }
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L2613", coopEx); }

            // CRITICAL: 0 = Companion (NOT 2 = Like!), so teammates in PLAYER's group (Prologue Trevor/Brad, etc.)
            // treat Co-op Partners as full squadmates and NEVER shoot them!
            SetMutualRel(0, myGroup, buddyGroupHash);

            if (_isHost)
            {
                // Make Host's real cops chase & shoot BOTH Host and Buddy when wanted > 0!
                int copGroup = Function.Call<int>(Hash.GET_HASH_KEY, "COP");
                int armyGroup = Function.Call<int>(Hash.GET_HASH_KEY, "ARMY");
                int hostWantedNow = Game.Player.WantedLevel;
                int mySquadGroup = Function.Call<int>(Hash.GET_PLAYER_GROUP, Game.Player.Handle);
                SetMutualRel(hostWantedNow > 0 ? 5 : 3, copGroup, buddyGroupHash);
                SetMutualRel(hostWantedNow >= 4 ? 5 : 3, armyGroup, buddyGroupHash);

                Ped[] peds = World.GetNearbyPeds(me, 220f);

                // PASS 1: Detect which hostile groups are ACTUALLY in active combat right now!
                // Prevents mission guards/gangs from shooting Buddy during stealth, walk-ups, or pre-fight dialogue
                // when Rockstar only called SET_EVERYONE_IGNORE_PLAYER on Host.
                HashSet<int> activeHostileGroups = new HashSet<int>();
                for (int i = 0; i < peds.Length; i++)
                {
                    Ped p = peds[i];
                    if (p == null || !p.Exists() || p.IsDead || p == me) continue;
                    if (remotePlayerHandles.Contains(p.Handle)) continue;

                    int pGroup = p.RelationshipGroup.Hash;
                    if (pGroup == buddyGroupHash || pGroup == _syncPedGroupHash || pGroup == copGroup || pGroup == armyGroup || pGroup == myGroup) continue;
                    if (ProtectedStoryAllyModels.Contains(p.Model.Hash)) continue;
                    if (Function.Call<bool>(Hash.IS_PED_IN_GROUP, p.Handle) &&
                        Function.Call<int>(Hash.GET_PED_GROUP_INDEX, p.Handle) == mySquadGroup) continue;

                    int relToMe = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                    int relGroup = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_GROUPS, pGroup, myGroup);
                    if ((relToMe >= 0 && relToMe <= 2) || (relGroup >= 0 && relGroup <= 2)) continue;

                    bool hostileToHost = (relToMe == 5 || relGroup == 5);
                    if (!hostileToHost) continue;

                    bool fightingHostOrAllies = p.IsInCombat && p.CombatTarget != null && p.CombatTarget.Exists() &&
                                                !remotePlayerHandles.Contains(p.CombatTarget.Handle);
                    bool activelyShooting = p.IsShooting;
                    bool damagedInFight = p.Health > 0 && p.Health < p.MaxHealth;

                    if (fightingHostOrAllies || activelyShooting || damagedInFight)
                    {
                        activeHostileGroups.Add(pGroup);
                    }
                }

                // PASS 2: Apply exact relationships per group
                for (int i = 0; i < peds.Length; i++)
                {
                    Ped p = peds[i];
                    if (p == null || !p.Exists() || p.IsDead || p == me) continue;
                    if (remotePlayerHandles.Contains(p.Handle)) continue;

                    int pGroup = p.RelationshipGroup.Hash;
                    if (pGroup == buddyGroupHash || pGroup == _syncPedGroupHash || pGroup == copGroup || pGroup == armyGroup) continue;

                    int relToMe = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                    int relGroup = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_GROUPS, pGroup, myGroup);
                    bool inMySquad = Function.Call<bool>(Hash.IS_PED_IN_GROUP, p.Handle) &&
                                     Function.Call<int>(Hash.GET_PED_GROUP_INDEX, p.Handle) == mySquadGroup;
                    bool isKnownAlly = (pGroup == myGroup) || inMySquad || ProtectedStoryAllyModels.Contains(p.Model.Hash) ||
                                       (relToMe >= 0 && relToMe <= 2) || (relGroup >= 0 && relGroup <= 2);

                    // Mission allies (Prologue Trevor/Brad, Lamar, Ron, heist crew) -> Companion with COOP_BUDDY!
                    if (isKnownAlly)
                    {
                        SetMutualRel(0, pGroup, buddyGroupHash);
                        Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, p.Handle, false, false);
                        if (p.IsInCombat)
                        {
                            Ped target = p.CombatTarget;
                            if (target != null && target.Exists() && remotePlayerHandles.Contains(target.Handle))
                            {
                                p.Task.ClearAll();
                                Function.Call(Hash.CLEAR_PED_SECONDARY_TASK, p.Handle);
                                SendDiag("ALLY_FF_STOP", string.Format(CultureInfo.InvariantCulture,
                                    "m=0x{0:X} grp=0x{1:X} relMe={2} relGrp={3} squad={4}",
                                    p.Model.Hash, pGroup, relToMe, relGroup, inMySquad ? 1 : 0), 1.5);
                            }
                        }
                    }
                    // Actively fighting enemies -> Hate COOP_BUDDY so gunfights engage BOTH players!
                    else if (activeHostileGroups.Contains(pGroup))
                    {
                        SetMutualRel(5, pGroup, buddyGroupHash);
                    }
                    // Pre-combat guards/gangs (stealth, walk-up, dialogue) -> Respect COOP_BUDDY so they DON'T shoot Buddy early!
                    else if (relToMe >= 4 || relGroup >= 4)
                    {
                        SetMutualRel(1, pGroup, buddyGroupHash);
                        if (p.IsInCombat)
                        {
                            Ped target = p.CombatTarget;
                            if (target != null && target.Exists() && remotePlayerHandles.Contains(target.Handle))
                            {
                                p.Task.ClearAll();
                            }
                        }
                    }
                }

                if (Game.IsMissionActive)
                {
                    CheckMissionVehicles(me, remotePlayerHandles);
                }
            }
            else if (_roleKnown)
            {
                // BUDDY: EntityPool-safe Clean World + full combat targeting on all synced NPCs!
                bool buddyInCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) || _buddyPlayingCutscene;

                // Record every vehicle that originated from Host (!sv.IsLocal) so if Buddy drives it
                // and RAGECOOP temporarily flips sv.IsLocal=true, Clean World still knows it's Host's car!
                // Prune only vanished entries instead of clearing the whole set (which previously caused despawns!).
                if (_vehsByIdField != null)
                {
                    try
                    {
                        Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                        if (dv != null)
                        {
                            if (_hostOriginatedVehIds.Count > 500)
                            {
                                List<int> dropIds = new List<int>();
                                foreach (int id in _hostOriginatedVehIds)
                                {
                                    if (!dv.ContainsKey(id)) dropIds.Add(id);
                                }
                                for (int k = 0; k < dropIds.Count; k++) _hostOriginatedVehIds.Remove(dropIds[k]);
                            }
                            if (_hostOriginatedVehHandles.Count > 500)
                            {
                                HashSet<int> liveHandles = new HashSet<int>();
                                foreach (SyncedVehicle svCheck in new List<SyncedVehicle>(dv.Values))
                                {
                                    if (svCheck != null && svCheck.MainVehicle != null && svCheck.MainVehicle.Exists())
                                        liveHandles.Add(svCheck.MainVehicle.Handle);
                                }
                                _hostOriginatedVehHandles.IntersectWith(liveHandles);
                                _buddyProtectedVehHandles.IntersectWith(liveHandles);
                            }
                            foreach (SyncedVehicle sv in new List<SyncedVehicle>(dv.Values))
                            {
                                if (sv != null && !sv.IsLocal)
                                {
                                    _hostOriginatedVehIds.Add(sv.ID);
                                    if (sv.MainVehicle != null && sv.MainVehicle.Exists())
                                        _hostOriginatedVehHandles.Add(sv.MainVehicle.Handle);
                                }
                            }
                        }
                    }
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L2771", coopEx); }
                }

                Ped[] peds = World.GetNearbyPeds(me, 220f);
                for (int i = 0; i < peds.Length; i++)
                {
                    Ped p = peds[i];
                    if (p == null || !p.Exists() || p == me) continue;
                    if (remotePlayerHandles.Contains(p.Handle)) continue;

                    bool isSyncedFromHost = IsRemoteSyncedPed(p.Handle) || p.RelationshipGroup.Hash == _syncPedGroupHash;
                    if (isSyncedFromHost)
                    {
                        // NEVER delete synced NPCs/drivers from Host — AND ensure Buddy can target & shoot them!
                        if (!p.IsDead)
                        {
                            Function.Call(Hash.SET_PED_CAN_BE_TARGETTED, p.Handle, true);
                            Function.Call(Hash.SET_PED_CAN_BE_TARGETTED_BY_PLAYER, p.Handle, Game.Player.Handle, true);
                        }
                        continue;
                    }

                    // Local un-synced ped on Buddy (NEVER delete shopkeepers/mechanics/clerks so shops stay open!)
                    if (!_cleanWorldEnabled || buddyInCutscene) continue;
                    if (p.IsInVehicle() && p.CurrentVehicle == me.CurrentVehicle) continue;
                    if (ProtectedShopClerkModels.Contains(p.Model.Hash)) continue;

                    if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle))
                    {
                        Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, p.Handle, true, true);
                    }
                    p.Delete();
                    _delPedsCount++;
                }

                if (_cleanWorldEnabled && !buddyInCutscene)
                {
                    Function.Call(Hash.SET_DISPATCH_COPS_FOR_PLAYER, Game.Player.Handle, false);

                    // 1. Delete ALL local non-Host-originated vehicles within 220m (EVEN IF IS_ENTITY_A_MISSION_ENTITY!)
                    //    This kills duplicate vehicle_gen_controller personal/safehouse cars, leftover cutscene vehicles,
                    //    and local prop trailers before RAGECOOP can sync them back into Host's mission —
                    //    while NEVER deleting any car a player is riding in, recently drove, or that originated from Host!
                    int myLastVehHandle = (me.LastVehicle != null && me.LastVehicle.Exists()) ? me.LastVehicle.Handle : 0;
                    Vehicle[] vehs = World.GetNearbyVehicles(me, 220f);
                    for (int i = 0; i < vehs.Length; i++)
                    {
                        Vehicle v = vehs[i];
                        if (v == null || !v.Exists()) continue;
                        if (v == me.CurrentVehicle) continue;
                        if (myLastVehHandle != 0 && v.Handle == myLastVehHandle) continue;
                        if (IsRemoteSyncedVehicle(v.Handle)) continue;
                        if (_hostOriginatedVehHandles.Contains(v.Handle)) continue;
                        if (_buddyProtectedVehHandles.Contains(v.Handle)) continue;

                        if (_getVehicleByHandle != null)
                        {
                            try
                            {
                                SyncedVehicle sv = _getVehicleByHandle.Invoke(null, new object[] { v.Handle }) as SyncedVehicle;
                                if (sv != null && (_hostOriginatedVehIds.Contains(sv.ID) || sv.ID == _buddyMyWingmanSyncId)) continue;
                            }
                            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L2833", coopEx); }
                        }

                        Ped drv = v.Driver;
                        if (drv != null && drv.Exists() && (remotePlayerHandles.Contains(drv.Handle) || IsRemoteSyncedPed(drv.Handle)))
                            continue;

                        Function.Call(Hash.SET_ENTITY_COLLISION, v.Handle, false, false);
                        if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle))
                        {
                            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v.Handle, true, true);
                        }
                        v.Delete();
                        _delVehsCount++;
                    }

                    // 2. Also sweep EntityPool.VehiclesByID for any further-away local non-Host vehicles still syncing to Host!
                    if (_vehsByIdField != null)
                    {
                        try
                        {
                            Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                            if (dv != null)
                            {
                                foreach (SyncedVehicle sv in new List<SyncedVehicle>(dv.Values))
                                {
                                    if (sv == null || !sv.IsLocal) continue;
                                    if (_hostOriginatedVehIds.Contains(sv.ID) || sv.ID == _buddyMyWingmanSyncId) continue;
                                    Vehicle v = sv.MainVehicle;
                                    if (v == null || !v.Exists()) continue;
                                    if (v == me.CurrentVehicle) continue;
                                    if (myLastVehHandle != 0 && v.Handle == myLastVehHandle) continue;
                                    if (_hostOriginatedVehHandles.Contains(v.Handle)) continue;
                                    if (_buddyProtectedVehHandles.Contains(v.Handle)) continue;

                                    Ped drv = v.Driver;
                                    if (drv != null && drv.Exists() && (remotePlayerHandles.Contains(drv.Handle) || IsRemoteSyncedPed(drv.Handle)))
                                        continue;

                                    Function.Call(Hash.SET_ENTITY_COLLISION, v.Handle, false, false);
                                    Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v.Handle, true, true);
                                    v.Delete();
                                    _delVehsCount++;
                                }
                            }
                        }
                        catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L2879", coopEx); }
                    }
                }
            }
        }

        // ============================================================
        // HOST: PER-FRAME ANTI-DOUBLE-VEHICLE & ZERO-COLLISION SHIELD
        // ============================================================
        private static float GetVehicleNoColRadius(Vehicle v)
        {
            if (v == null || !v.Exists()) return 3.8f;
            if (v.IsPlane || v.IsHelicopter) return 18.0f;
            if (v.IsBoat) return 10.0f;
            VehicleClass vc = v.ClassType;
            if (vc == VehicleClass.Commercial || vc == VehicleClass.Industrial || vc == VehicleClass.Military || vc == VehicleClass.Utility)
                return 7.5f;
            return 3.8f;
        }

        private static float GetVehicleDuplicateRadius(Vehicle v)
        {
            if (v == null || !v.Exists()) return 6.5f;
            if (v.IsPlane || v.IsHelicopter) return 20.0f;
            if (v.IsBoat) return 14.0f;
            VehicleClass vc = v.ClassType;
            if (vc == VehicleClass.Commercial || vc == VehicleClass.Industrial || vc == VehicleClass.Military || vc == VehicleClass.Utility)
                return 10.0f;
            return 6.5f;
        }

        private void GuardHostAgainstDuplicateRemoteVehicles()
        {
            if (!_isHost || !_running || _vehsByIdField == null) return;
            // NEVER mutate or delete entities during cutscenes, character switches, or map-unload fades (e.g. North Yankton -> LS)!
            if (Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) ||
                Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS) ||
                Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) ||
                Function.Call<bool>(Hash.IS_SCREEN_FADING_OUT))
                return;

            try
            {
                Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv == null || dv.Count == 0) return;

                // Fast exit before any world scan if no remote synced vehicles exist in EntityPool
                bool hasAnyRemoteVeh = false;
                foreach (SyncedVehicle checkSv in dv.Values)
                {
                    if (checkSv != null && !checkSv.IsLocal && checkSv.MainVehicle != null && checkSv.MainVehicle.Exists())
                    {
                        hasAnyRemoteVeh = true;
                        break;
                    }
                }
                if (!hasAnyRemoteVeh) return;

                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                Vehicle myVeh = me.IsInVehicle() ? me.CurrentVehicle : null;
                int myVehHandle = (myVeh != null && myVeh.Exists()) ? myVeh.Handle : 0;

                // Fetch Host's local mission/ally vehicles ONCE per tick (zero per-vehicle world scans!)
                Vehicle[] allNearby = World.GetNearbyVehicles(me.Position, 160f);
                if (allNearby == null || allNearby.Length == 0) return;
                List<Vehicle> hostMissionVehs = new List<Vehicle>();
                for (int k = 0; k < allNearby.Length; k++)
                {
                    Vehicle lv = allNearby[k];
                    if (lv == null || !lv.Exists()) continue;
                    if (IsRemoteSyncedVehicle(lv.Handle)) continue;
                    bool localIsMission = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, lv.Handle) ||
                                          (myVehHandle != 0 && lv.Handle == myVehHandle) ||
                                          _boostedAllyVehHandles.Contains(lv.Handle);
                    if (localIsMission) hostMissionVehs.Add(lv);
                }
                if (hostMissionVehs.Count == 0) return;

                HashSet<int> remotePlayerHandles = new HashSet<int>();
                List<Vector3> remotePlayerPositions = new List<Vector3>();
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null)
                {
                    foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                    {
                        if (kv.Key == API.LocalPlayerID) continue;
                        RageCoop.Client.Player pl = kv.Value;
                        Ped rp = GetRemotePlayerPed(kv.Key);
                        if (rp != null && rp.Exists())
                        {
                            remotePlayerHandles.Add(rp.Handle);
                            remotePlayerPositions.Add(rp.Position);
                        }
                        else if (pl != null && pl.Position.LengthSquared() > 1f)
                        {
                            remotePlayerPositions.Add(pl.Position);
                        }
                    }
                }

                foreach (SyncedVehicle sv in new List<SyncedVehicle>(dv.Values))
                {
                    if (sv == null || sv.IsLocal) continue;
                    Vehicle rv = sv.MainVehicle;
                    if (rv == null || !rv.Exists()) continue;

                    bool isWingman = _activeWingmanSyncIds.Contains(sv.ID);
                    bool postCutsceneWindow = _hostCutsceneEndedAt != DateTime.MinValue &&
                                              (DateTime.UtcNow - _hostCutsceneEndedAt).TotalSeconds < 6.0;
                    bool isCutsceneClone = postCutsceneWindow && !isWingman && _hostCutsceneSpawnedRemoteVehIds.Contains(sv.ID);
                    if (isCutsceneClone)
                    {
                        int killedId = sv.ID;
                        int killedModel = rv.Model.Hash;
                        Function.Call(Hash.SET_ENTITY_COLLISION, rv.Handle, false, false);
                        Function.Call(Hash.SET_ENTITY_ALPHA, rv.Handle, 0, false);
                        rv.IsPositionFrozen = true;
                        rv.PositionNoOffset = new Vector3(0f, 0f, -500f);
                        Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, rv.Handle, true, true);
                        rv.Delete();
                        _delVehsCount++;
                        _dupVehKillsCount++;
                        DateTime nowK = DateTime.UtcNow;
                        DateTime lastK;
                        if (!_lastKillDupSentAt.TryGetValue(killedId, out lastK) || (nowK - lastK).TotalSeconds >= 1.5)
                        {
                            _lastKillDupSentAt[killedId] = nowK;
                            API.SendCustomEvent(EVT_COOP_CMD, "KILL_DUP_VEH", killedId);
                        }
                        SendDiag("CS_DUP_PURGE", string.Format(CultureInfo.InvariantCulture,
                            "rvId={0} model=0x{1:X} restream=1 total={2}", killedId, killedModel, _dupVehKillsCount), 1.0);
                        continue;
                    }

                    bool hasRemotePlayer = false;
                    Ped drv = rv.Driver;
                    if (drv != null && drv.Exists() && remotePlayerHandles.Contains(drv.Handle))
                    {
                        hasRemotePlayer = true;
                    }
                    else
                    {
                        Ped[] occ = rv.Occupants;
                        if (occ != null)
                        {
                            for (int o = 0; o < occ.Length; o++)
                            {
                                if (occ[o] != null && occ[o].Exists() && remotePlayerHandles.Contains(occ[o].Handle))
                                {
                                    hasRemotePlayer = true;
                                    break;
                                }
                            }
                        }
                    }

                    // Also check if a remote player is physically inside/riding right on this vehicle's position
                    // (protects Partner's driven car even if RageCoop's remote ped seating lags 1 frame!)
                    bool peerDrivingOrAtVeh = hasRemotePlayer || rv.Speed > 1.5f;
                    if (!peerDrivingOrAtVeh)
                    {
                        for (int rp = 0; rp < remotePlayerPositions.Count; rp++)
                        {
                            if (rv.Position.DistanceTo(remotePlayerPositions[rp]) < 6.0f)
                            {
                                peerDrivingOrAtVeh = true;
                                break;
                            }
                        }
                    }

                    // NEVER delete a vehicle that still has ANY occupant inside (prevents void-dropping a player's MainPed!)
                    bool hasAnyOccupant = false;
                    try
                    {
                        Ped[] allOcc = rv.Occupants;
                        if (allOcc != null && allOcc.Length > 0) hasAnyOccupant = true;
                    }
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3058", coopEx); }

                    float rvNoCol = GetVehicleNoColRadius(rv);
                    float rvDup = (rv.IsPlane || rv.IsHelicopter) ? 14.0f : 2.0f;

                    for (int i = 0; i < hostMissionVehs.Count; i++)
                    {
                        Vehicle lv = hostMissionVehs[i];
                        if (lv == null || !lv.Exists() || lv.Handle == rv.Handle) continue;

                        float noColRad = Math.Max(rvNoCol, GetVehicleNoColRadius(lv));
                        float dist = rv.Position.DistanceTo(lv.Position);
                        if (dist >= noColRad) continue;

                        float dupRad = Math.Max(rvDup, (lv.IsPlane || lv.IsHelicopter) ? 14.0f : 2.0f);
                        bool sameModel = (rv.Model.Hash == lv.Model.Hash);

                        // Bidirectional zero-collision on frame 0: makes it physically impossible for a remote/duplicate
                        // vehicle or aircraft to clip, smash, or detonate Ron's plane or any Host mission vehicle!
                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, rv.Handle, lv.Handle, false);
                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, lv.Handle, rv.Handle, false);
                        _dupNoColPairsCount++;
                        SendDiag("DUP_NOCOL", string.Format(CultureInfo.InvariantCulture,
                            "rvId={0} rvM=0x{1:X} lvM=0x{2:X} d={3:F1}m same={4} remPl={5} wing={6}",
                            sv.ID, rv.Model.Hash, lv.Model.Hash, dist, sameModel ? 1 : 0, peerDrivingOrAtVeh ? 1 : 0, isWingman ? 1 : 0), 5.0);

                        bool shouldPurge = DuplicateVehiclePolicy.ShouldHostPurgeRemoteVehicle(new HostRemoteVehicleCheck
                        {
                            IsWingman = isWingman,
                            IsCutsceneSpawnedClone = false,
                            InPostCutsceneWindow = postCutsceneWindow,
                            SameModelAsMissionVehicle = sameModel,
                            IsAircraft = rv.IsPlane || rv.IsHelicopter,
                            HasRemotePlayerSeated = hasRemotePlayer,
                            PeerNearOrMoving = peerDrivingOrAtVeh,
                            HasAnyOccupant = hasAnyOccupant,
                            DistanceToMissionVehicle = dist,
                            DuplicateRadius = dupRad
                        });
                        if (shouldPurge)
                        {
                            int killedId = sv.ID;
                            int killedModel = rv.Model.Hash;
                            float killedSpeed = rv.Speed;
                            Function.Call(Hash.SET_ENTITY_COLLISION, rv.Handle, false, false);
                            Function.Call(Hash.SET_ENTITY_ALPHA, rv.Handle, 0, false);
                            rv.IsPositionFrozen = true;
                            rv.PositionNoOffset = new Vector3(0f, 0f, -500f);
                            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, rv.Handle, true, true);
                            rv.Delete();
                            _delVehsCount++;
                            _dupVehKillsCount++;

                            DateTime nowKill = DateTime.UtcNow;
                            DateTime lastSent;
                            if (!_lastKillDupSentAt.TryGetValue(killedId, out lastSent) || (nowKill - lastSent).TotalSeconds >= 2.0)
                            {
                                _lastKillDupSentAt[killedId] = nowKill;
                                if (_lastKillDupSentAt.Count > 64) _lastKillDupSentAt.Clear();
                                API.SendCustomEvent(EVT_COOP_CMD, "KILL_DUP_VEH", killedId);
                            }

                            SendDiag("DUP_VEH_KILL", string.Format(CultureInfo.InvariantCulture,
                                "rvId={0} model=0x{1:X} d={2:F1}m same={3} spd={4:F1} lvHP={5} total={6}",
                                killedId, killedModel, dist, sameModel ? 1 : 0, killedSpeed, lv.Health, _dupVehKillsCount), 1.0);
                            break;
                        }
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3128", coopEx); }
        }

        // ============================================================
        // HOST: ALLY MISSION VEHICLE DURABILITY & ANTI-EXPLOSION SHIELD
        // (Protects ally rides like Ron's plane / Lamar's van from co-op
        // bumps & physics glitches while keeping enemy vehicles 100% destroyable!)
        // ============================================================
        private void ProtectHostAllyMissionVehicles()
        {
            if (!_isHost || !_running) return;
            if (Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) ||
                Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS) ||
                Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) ||
                Function.Call<bool>(Hash.IS_SCREEN_FADING_OUT))
                return;
            if (!Game.IsMissionActive)
            {
                if (_boostedAllyVehHandles.Count > 0) _boostedAllyVehHandles.Clear();
                if (_reportedDeadAllyVehHandles.Count > 0) _reportedDeadAllyVehHandles.Clear();
                return;
            }

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            try
            {
                // Keep every remote player ped pinned in COOP_BUDDY every 200ms and interrupt any ally friendly-fire fast!
                int buddyGroupHash = _buddyGroup.Hash;
                int myGroup = me.RelationshipGroup.Hash;
                int mySquadGroup = Function.Call<int>(Hash.GET_PLAYER_GROUP, Game.Player.Handle);
                SetMutualRel(0, myGroup, buddyGroupHash);

                HashSet<int> remotePlayerHandles = new HashSet<int>();
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null)
                {
                    foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                    {
                        if (kv.Key == API.LocalPlayerID) continue;
                        RageCoop.Client.Player pl = kv.Value;
                        Ped rp = GetRemotePlayerPed(kv.Key);
                        if (rp != null && rp.Exists())
                        {
                            remotePlayerHandles.Add(rp.Handle);
                            if (rp.RelationshipGroup.Hash != buddyGroupHash)
                            {
                                rp.RelationshipGroup = _buddyGroup;
                                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, rp.Handle, buddyGroupHash);
                                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_DEFAULT_HASH, rp.Handle, buddyGroupHash);
                            }
                        }
                    }
                }

                // Fast 200ms teammate friendly-fire guard (catches Prologue Trevor/Brad & squad AI instantly!)
                if (remotePlayerHandles.Count > 0)
                {
                    Ped[] nearPeds = World.GetNearbyPeds(me, 85f);
                    for (int i = 0; i < nearPeds.Length; i++)
                    {
                        Ped p = nearPeds[i];
                        if (p == null || !p.Exists() || p.IsDead || p == me || remotePlayerHandles.Contains(p.Handle)) continue;
                        int pGrp = p.RelationshipGroup.Hash;
                        bool inSquad = Function.Call<bool>(Hash.IS_PED_IN_GROUP, p.Handle) &&
                                       Function.Call<int>(Hash.GET_PED_GROUP_INDEX, p.Handle) == mySquadGroup;
                        int relMe = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                        bool isAlly = (pGrp == myGroup) || inSquad || ProtectedStoryAllyModels.Contains(p.Model.Hash) || (relMe >= 0 && relMe <= 2);
                        if (!isAlly) continue;

                        SetMutualRel(0, pGrp, buddyGroupHash);
                        Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, p.Handle, false, false);
                        if (p.IsInCombat && p.CombatTarget != null && p.CombatTarget.Exists() && remotePlayerHandles.Contains(p.CombatTarget.Handle))
                        {
                            p.Task.ClearAll();
                            Function.Call(Hash.CLEAR_PED_SECONDARY_TASK, p.Handle);
                            SendDiag("ALLY_FF_STOP", string.Format(CultureInfo.InvariantCulture,
                                "fast m=0x{0:X} grp=0x{1:X} relMe={2} squad={3}",
                                p.Model.Hash, pGrp, relMe, inSquad ? 1 : 0), 1.5);
                        }
                    }
                }

                Vehicle myVeh = me.IsInVehicle() ? me.CurrentVehicle : null;
                int myVehHandle = (myVeh != null && myVeh.Exists()) ? myVeh.Handle : 0;

                Vehicle[] nearby = World.GetNearbyVehicles(me.Position, 220f);
                if (nearby == null) return;

                for (int i = 0; i < nearby.Length; i++)
                {
                    Vehicle v = nearby[i];
                    if (v == null || !v.Exists()) continue;
                    if (IsRemoteSyncedVehicle(v.Handle)) continue;
                    if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle)) continue;

                    // Log immediately if a previously shielded ally mission vehicle ever dies/explodes!
                    if (v.IsDead)
                    {
                        if (_boostedAllyVehHandles.Contains(v.Handle) && _reportedDeadAllyVehHandles.Add(v.Handle))
                        {
                            SendDiag("ALLY_VEH_DEAD", string.Format(CultureInfo.InvariantCulture,
                                "h={0} model=0x{1:X} eng={2:F0} body={3:F0} pos=({4:F0},{5:F0},{6:F0})",
                                v.Handle, v.Model.Hash, v.EngineHealth, v.BodyHealth, v.Position.X, v.Position.Y, v.Position.Z), 0.2);
                        }
                        continue;
                    }

                    bool isHostVeh = (myVehHandle != 0 && v.Handle == myVehHandle);
                    bool hasAllyNpc = false;
                    bool hasHostileNpc = false;

                    Ped[] occ = v.Occupants;
                    if (occ != null)
                    {
                        for (int o = 0; o < occ.Length; o++)
                        {
                            Ped p = occ[o];
                            if (p == null || !p.Exists() || p.IsDead || p == me) continue;
                            if (remotePlayerHandles.Contains(p.Handle)) continue;

                            int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                            int grpRel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_GROUPS, p.RelationshipGroup.Hash, me.RelationshipGroup.Hash);
                            if (rel >= 4 || grpRel >= 4)
                            {
                                hasHostileNpc = true;
                                break;
                            }
                            if ((rel >= 0 && rel <= 2) || (grpRel >= 0 && grpRel <= 2))
                            {
                                hasAllyNpc = true;
                            }
                        }
                    }

                    // NEVER buff enemy vehicles!
                    if (hasHostileNpc) continue;
                    bool postCsMissionAir = _hostCutsceneEndedAt != DateTime.MinValue &&
                                            (DateTime.UtcNow - _hostCutsceneEndedAt).TotalSeconds < 6.0 &&
                                            (v.IsPlane || v.IsHelicopter);
                    if (!hasAllyNpc && !isHostVeh && !postCsMissionAir) continue;

                    bool firstBoost = _boostedAllyVehHandles.Add(v.Handle);

                    Function.Call(Hash.SET_VEHICLE_STRONG, v.Handle, true);
                    Function.Call(Hash.SET_VEHICLE_EXPLODES_ON_HIGH_EXPLOSION_DAMAGE, v.Handle, false);

                    if (hasAllyNpc || postCsMissionAir)
                    {
                        // AI-driven ally mission vehicles (Ron's plane, Lamar's van, etc.) + Frame-0 post-cutscene mission aircraft:
                        // fire-proof + explosion-proof + collision-proof + 4x HP so co-op bumps/desync NEVER blow them up!
                        Function.Call(Hash.SET_ENTITY_PROOFS, v.Handle, false, true, true, true, true, false, false, false);
                        if (firstBoost)
                        {
                            if (v.MaxHealth < 4000) v.MaxHealth = 4000;
                            if (v.Health < 4000) v.Health = 4000;
                            if (v.BodyHealth < 2500f) v.BodyHealth = 2500f;
                            if (v.EngineHealth < 2500f) v.EngineHealth = 2500f;
                            if (v.PetrolTankHealth < 1500f) v.PetrolTankHealth = 1500f;
                            SendDiag("ALLY_SHIELD", string.Format(CultureInfo.InvariantCulture,
                                "h={0} model=0x{1:X} air={2} hp={3} eng={4:F0}",
                                v.Handle, v.Model.Hash, (v.IsPlane || v.IsHelicopter) ? 1 : 0, v.Health, v.EngineHealth), 1.0);
                        }
                        else
                        {
                            // Prevent spontaneous fuel-tank / engine fire detonation from minor clips
                            if (v.PetrolTankHealth > 0f && v.PetrolTankHealth < 1000f)
                            {
                                SendDiag("ALLY_SAVE", string.Format(CultureInfo.InvariantCulture,
                                    "h={0} model=0x{1:X} petrol={2:F0}->1200 eng={3:F0}",
                                    v.Handle, v.Model.Hash, v.PetrolTankHealth, v.EngineHealth), 3.0);
                                v.PetrolTankHealth = 1200f;
                            }
                            if (v.EngineHealth > 0f && v.EngineHealth < 650f)
                            {
                                SendDiag("ALLY_SAVE", string.Format(CultureInfo.InvariantCulture,
                                    "h={0} model=0x{1:X} eng={2:F0}->1000 hp={3}",
                                    v.Handle, v.Model.Hash, v.EngineHealth, v.Health), 3.0);
                                v.EngineHealth = 1000f;
                            }
                        }

                        // Keep ally NPCs inside the vehicle safe from collision/fire bumps
                        if (occ != null)
                        {
                            for (int o = 0; o < occ.Length; o++)
                            {
                                Ped p = occ[o];
                                if (p == null || !p.Exists() || p.IsDead || p == me || remotePlayerHandles.Contains(p.Handle)) continue;
                                Function.Call(Hash.SET_ENTITY_PROOFS, p.Handle, false, true, false, true, false, false, false, false);
                                if (p.MaxHealth < 500) p.MaxHealth = 500;
                                if (p.Health < 350) p.Health = 500;
                            }
                        }
                    }
                    else if (isHostVeh && firstBoost)
                    {
                        // Host's own mission vehicle: 2x health & strong chassis without removing normal crash feel
                        if (v.MaxHealth < 2500) v.MaxHealth = 2500;
                        if (v.Health < 2500) v.Health = 2500;
                        if (v.BodyHealth < 1800f) v.BodyHealth = 1800f;
                        if (v.EngineHealth < 1800f) v.EngineHealth = 1800f;
                        if (v.PetrolTankHealth < 1200f) v.PetrolTankHealth = 1200f;
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3335", coopEx); }
        }

        private static string GetSafeLocationLabel(Vector3 pos)
        {
            if (pos.LengthSquared() <= 1f) return "";
            try
            {
                string zone = World.GetZoneLocalizedName(pos);
                if (!string.IsNullOrWhiteSpace(zone) && !zone.Equals("San Andreas", StringComparison.OrdinalIgnoreCase))
                {
                    return zone.Trim();
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3349", coopEx); }
            try
            {
                string street = World.GetStreetName(pos);
                if (!string.IsNullOrWhiteSpace(street))
                {
                    return street.Trim();
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3358", coopEx); }
            return "";
        }

        private void BroadcastHostState()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            int wanted = Game.Player.WantedLevel;
            int money = Game.Player.Money;
            int armor = me.Armor;
            int weaponHash = (int)me.Weapons.Current.Hash;
            int ammo = me.Weapons.Current.Ammo;
            bool isMission = Game.IsMissionActive;
            // Use IS_CUTSCENE_PLAYING (NOT IS_CUTSCENE_ACTIVE!) so GTA V background cutscene preloading
            // near mission zones does NOT falsely tell Buddy "Host is in a cutscene..." while Host is still driving/flying!
            bool inCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);

            bool hasObj = false;
            Vector3 objPos = Vector3.Zero;
            int primaryBlipColor = 0;
            int primaryBlipSprite = 0;
            StringBuilder blipsSb = new StringBuilder();
            int blipCount = 0;

            if (isMission)
            {
                int myHandle = me.Handle;
                int myVehHandle = (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists()) ? me.CurrentVehicle.Handle : 0;
                bool addedYellow = false;
                int extraCount = 0;

                // Pass 1: Find the ONE real active yellow mission objective blip (visible, non-short-range)
                int bh = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, 1);
                while (Function.Call<bool>(Hash.DOES_BLIP_EXIST, bh) && !addedYellow)
                {
                    int alpha = Function.Call<int>(Hash.GET_BLIP_ALPHA, bh);
                    int disp = Function.Call<int>(Hash.GET_BLIP_INFO_ID_DISPLAY, bh);
                    int col = Function.Call<int>(Hash.GET_BLIP_COLOUR, bh);
                    if (alpha > 0 && disp != 0 && (col == 5 || col == 66))
                    {
                        Vector3 coords = Function.Call<Vector3>(Hash.GET_BLIP_COORDS, bh);
                        if (coords.Length() > 1f)
                        {
                            float rx = (float)Math.Round(coords.X / 2f) * 2f;
                            float ry = (float)Math.Round(coords.Y / 2f) * 2f;
                            float rz = (float)Math.Round(coords.Z / 2f) * 2f;
                            blipsSb.AppendFormat(CultureInfo.InvariantCulture, "{0:F0},{1:F0},{2:F0},{3},1", rx, ry, rz, col);
                            blipCount++;
                            addedYellow = true;
                            hasObj = true;
                            objPos = coords;
                            primaryBlipColor = col;
                            primaryBlipSprite = 1;
                        }
                    }
                    bh = Function.Call<int>(Hash.GET_NEXT_BLIP_INFO_ID, 1);
                }

                // Pass 2: Add up to 4 visible blips attached to REAL mission entities (red enemies / blue allies/mission cars)
                for (int s = 0; s < MissionBlipSprites.Length && extraCount < 4; s++)
                {
                    int spriteId = MissionBlipSprites[s];
                    int blipHandle = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, spriteId);
                    while (Function.Call<bool>(Hash.DOES_BLIP_EXIST, blipHandle) && extraCount < 4)
                    {
                        int alpha = Function.Call<int>(Hash.GET_BLIP_ALPHA, blipHandle);
                        int disp = Function.Call<int>(Hash.GET_BLIP_INFO_ID_DISPLAY, blipHandle);
                        int color = Function.Call<int>(Hash.GET_BLIP_COLOUR, blipHandle);
                        bool shortRange = Function.Call<bool>(Hash.IS_BLIP_SHORT_RANGE, blipHandle);

                        if (alpha > 0 && disp != 0 && !shortRange && (color == 1 || color == 3))
                        {
                            int ent = Function.Call<int>(Hash.GET_BLIP_INFO_ID_ENTITY_INDEX, blipHandle);
                            if (ent != 0 && ent != myHandle && ent != myVehHandle &&
                                Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, ent))
                            {
                                Vector3 coords = Function.Call<Vector3>(Hash.GET_BLIP_COORDS, blipHandle);
                                if (coords.Length() > 1f && coords.DistanceTo(me.Position) < 600f)
                                {
                                    float rx = (float)Math.Round(coords.X / 2f) * 2f;
                                    float ry = (float)Math.Round(coords.Y / 2f) * 2f;
                                    float rz = (float)Math.Round(coords.Z / 2f) * 2f;

                                    if (blipCount > 0) blipsSb.Append(';');
                                    blipsSb.AppendFormat(CultureInfo.InvariantCulture, "{0:F0},{1:F0},{2:F0},{3},{4}", rx, ry, rz, color, spriteId);
                                    blipCount++;
                                    extraCount++;

                                    if (!hasObj)
                                    {
                                        hasObj = true;
                                        objPos = coords;
                                        primaryBlipColor = color;
                                        primaryBlipSprite = spriteId;
                                    }
                                }
                            }
                        }
                        blipHandle = Function.Call<int>(Hash.GET_NEXT_BLIP_INFO_ID, spriteId);
                    }
                }
            }

            if (blipCount == 0 && Game.IsWaypointActive)
            {
                Vector3 wp = World.WaypointPosition;
                if (wp.Length() > 1f)
                {
                    hasObj = true;
                    objPos = wp;
                    primaryBlipColor = 27;
                    primaryBlipSprite = 1;
                    blipsSb.AppendFormat(CultureInfo.InvariantCulture, "{0:F0},{1:F0},{2:F0},27,1", wp.X, wp.Y, wp.Z);
                }
            }

            // Build clean version-safe objective status hint from native mission/blip/zone APIs
            string objHint = "";
            if (isMission)
            {
                string loc = hasObj ? GetSafeLocationLabel(objPos) : "";
                if (primaryBlipColor == 5 || primaryBlipColor == 66)
                {
                    objHint = !string.IsNullOrEmpty(loc) ? ("Go to " + loc) : "Mission Objective";
                }
                else if (primaryBlipColor == 1)
                {
                    objHint = !string.IsNullOrEmpty(loc) ? ("Target: " + loc) : "Mission Target";
                }
                else if (primaryBlipColor == 3)
                {
                    bool isVehSprite = (primaryBlipSprite == 225 || primaryBlipSprite == 226 ||
                                        primaryBlipSprite == 422 || primaryBlipSprite == 423 || primaryBlipSprite == 427);
                    string kind = isVehSprite ? "Mission Vehicle" : "Mission Ally";
                    objHint = !string.IsNullOrEmpty(loc) ? (kind + ": " + loc) : kind;
                }
                else
                {
                    objHint = "Mission Active";
                }
            }
            else if (hasObj && primaryBlipColor == 27)
            {
                string loc = GetSafeLocationLabel(objPos);
                objHint = !string.IsNullOrEmpty(loc) ? ("Waypoint: " + loc) : "Host Waypoint";
            }

            string encodedDoors = BuildHostDoorsPayload(me);
            Vector3 hostPos = me.Position;
            int maxWanted = Function.Call<int>(Hash.GET_MAX_WANTED_LEVEL);
            int hpPct = Math.Max(0, Math.Min(100, (int)(((me.Health - 100f) / Math.Max(1f, me.MaxHealth - 100f)) * 100f)));

            var hostMsg = new HostStateMessage(
                wanted,
                money,
                weaponHash,
                ammo,
                hasObj,
                objPos.X,
                objPos.Y,
                objPos.Z,
                isMission,
                armor,
                inCutscene,
                blipsSb.ToString(),
                encodedDoors,
                true,
                hostPos.X,
                hostPos.Y,
                hostPos.Z,
                maxWanted,
                hpPct,
                objHint
            );
            API.SendCustomEvent(EVT_HOST_STATE, hostMsg.Encode());
        }

        private void CheckMissionVehicles(Ped me, HashSet<int> remotePlayerHandles)
        {
            if (me.IsInVehicle())
            {
                Vehicle v = me.CurrentVehicle;
                if (v != null && v.Exists() && v.Handle != _lastVehHandle)
                {
                    _lastVehHandle = v.Handle;
                    if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle))
                    {
                        v.LockStatus = VehicleLockStatus.Unlocked;
                    }
                }
            }
            else
            {
                _lastVehHandle = 0;
            }

            if ((DateTime.UtcNow - _lastMissionVehWarn).TotalSeconds >= 8)
            {
                Vehicle[] nearbyVehs = World.GetNearbyVehicles(me, 80f);
                for (int i = 0; i < nearbyVehs.Length; i++)
                {
                    Vehicle v = nearbyVehs[i];
                    if (v == null || !v.Exists()) continue;
                    if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle)) continue;

                    Ped driver = v.Driver;
                    if (driver != null && driver.Exists() && driver != me && remotePlayerHandles.Contains(driver.Handle))
                    {
                        _lastMissionVehWarn = DateTime.UtcNow;
                        Notification.PostTicker(
                            "~y~Co-op Warning:~w~ Buddy is driving a ~b~Mission Vehicle~w~! Host should drive mission vehicles so triggers don't freeze.",
                            false
                        );
                        break;
                    }
                }
            }
        }

        private static void SetMutualRel(int rel, int groupA, int groupB)
        {
            if (groupA == 0 || groupB == 0 || groupA == groupB) return;
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, rel, groupA, groupB);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, rel, groupB, groupA);
        }

        private void CheckLocalMeleeSwing()
        {
            if (_menuOpen || API.IsChatFocused) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead || me.IsInVehicle()) return;

            DateTime now = DateTime.UtcNow;
            if ((now - _lastMeleeSend).TotalMilliseconds < 320) return;

            const string dict = "melee@unarmed@streamed_core";
            string detectedAnim = null;
            bool heavy = false;

            // 1. Check exact GTA V melee punch/kick animation currently playing on local player!
            for (int i = 0; i < WatchedMeleeAnims.Length; i++)
            {
                if (Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, me.Handle, dict, WatchedMeleeAnims[i], 3))
                {
                    detectedAnim = WatchedMeleeAnims[i];
                    heavy = detectedAnim.Contains("kick") || detectedAnim.Contains("heavy");
                    break;
                }
            }

            // 2. Fallback: melee attack key press detection (R / Q / Left-Click unarmed)
            if (detectedAnim == null)
            {
                bool unarmed = (me.Weapons.Current.Hash == WeaponHash.Unarmed ||
                                me.Weapons.Current.Group == WeaponGroup.Melee);
                bool isKickKey = Game.IsControlJustPressed(GTA.Control.MeleeAttackAlternate) ||
                                 Game.IsControlJustPressed(GTA.Control.MeleeAttackHeavy);
                bool isPunchKey = Game.IsControlJustPressed(GTA.Control.MeleeAttack1) ||
                                  Game.IsControlJustPressed(GTA.Control.MeleeAttack2) ||
                                  Game.IsControlJustPressed(GTA.Control.MeleeAttackLight) ||
                                  (unarmed && Game.IsControlJustPressed(GTA.Control.Attack));

                if (isKickKey)
                {
                    detectedAnim = "kick_close_a";
                    heavy = true;
                }
                else if (isPunchKey)
                {
                    _meleeAnimToggle = (_meleeAnimToggle + 1) % 3;
                    detectedAnim = _meleeAnimToggle == 0 ? "short_0_punch" : (_meleeAnimToggle == 1 ? "heavy_punch_a" : "walking_punch");
                    heavy = (_meleeAnimToggle == 1);
                }
            }

            if (detectedAnim != null)
            {
                _lastMeleeSend = now;
                API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, detectedAnim, heavy ? 1 : 0);
            }
        }

        private void OnMeleeSwingReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !MeleeSwingMessage.TryDecode(e?.Args, out MeleeSwingMessage msg)) return;
            int senderId = msg.SenderId;
            string anim = msg.Anim;
            bool heavy = msg.Heavy;

            API.QueueAction(() =>
            {
                if (!_running) return;
                _activeRemoteMelees[senderId] = new RemoteMeleeState
                {
                    Anim = anim,
                    Start = DateTime.UtcNow,
                    DurationMs = anim.Contains("kick") ? 720 : 600
                };

                Ped remotePed = GetRemotePlayerPed(senderId);
                if (remotePed == null || !remotePed.Exists() || remotePed.IsInVehicle()) return;

                // On Host: apply realistic melee impact to nearby non-ally NPC right in front of Buddy's punch/kick!
                if (_isHost)
                {
                    Ped me = Game.Player.Character;
                    Vector3 hitCenter = remotePed.Position + remotePed.ForwardVector * 1.2f;
                    Ped[] nearby = World.GetNearbyPeds(hitCenter, 1.55f);
                    for (int i = 0; i < nearby.Length; i++)
                    {
                        Ped target = nearby[i];
                        if (target == null || !target.Exists() || target.IsDead || target == remotePed || target == me) continue;
                        if (target.RelationshipGroup.Hash == _buddyGroup.Hash) continue;

                        // Don't hurt mission allies (Lamar, etc.)
                        int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, target.Handle, me.Handle);
                        if (rel >= 0 && rel <= 2) continue;

                        target.ApplyDamage(heavy ? 35 : 22);
                        if (heavy)
                        {
                            Function.Call(Hash.SET_PED_TO_RAGDOLL, target.Handle, 900, 900, 0, false, false, false);
                        }
                        break;
                    }
                }
            });
        }

        private void TickRemoteMeleeAnim()
        {
            if (_activeRemoteMelees.Count == 0) return;

            const string dict = "melee@unarmed@streamed_core";
            Function.Call(Hash.REQUEST_ANIM_DICT, dict);
            if (!Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, dict)) return;

            DateTime now = DateTime.UtcNow;
            List<int> expired = null;

            foreach (KeyValuePair<int, RemoteMeleeState> kv in _activeRemoteMelees)
            {
                RemoteMeleeState st = kv.Value;
                double elapsedMs = (now - st.Start).TotalMilliseconds;
                if (elapsedMs >= st.DurationMs)
                {
                    if (expired == null) expired = new List<int>();
                    expired.Add(kv.Key);
                    continue;
                }

                Ped remotePed = GetRemotePlayerPed(kv.Key);
                if (remotePed == null || !remotePed.Exists() || remotePed.IsInVehicle()) continue;

                // Keep playing at exact current phase even when RAGECOOP WalkTo() calls ClearAll() every frame!
                if (!Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, remotePed.Handle, dict, st.Anim, 3))
                {
                    float phase = (float)(elapsedMs / st.DurationMs);
                    if (phase < 0f) phase = 0f;
                    if (phase > 0.92f) phase = 0.92f;
                    int flag = (st.Anim.Contains("kick") || remotePed.Velocity.Length() < 1.8f) ? 0 : 48;
                    Function.Call(Hash.TASK_PLAY_ANIM, remotePed.Handle, dict, st.Anim, 100.0f, -8.0f, st.DurationMs, flag, phase, false, false, false);
                }
            }

            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++) _activeRemoteMelees.Remove(expired[i]);
            }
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
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3751", coopEx); }
            return null;
        }

        // Bulletproof live remote-player Ped resolver:
        // RageCoop's pl.Character.MainPed can go NULL or point to a recycled random NPC handle after respawns/cutscenes/model swaps!
        // Always prefer EntityPool.PedsByID[pl.PedID] or live SyncedPed (IsPlayer / OwnerID) verified against pl.Position!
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
                        // 1. Direct lookup via Player.PedID (exact live SyncedPed!)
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
                            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3787", coopEx); }
                        }

                        // 2. Scan live SyncedPeds in EntityPool for IsPlayer / matching OwnerID / closest to netPos
                        Ped bestByOwner = null;
                        float bestOwnerDist = float.MaxValue;
                        Ped bestByPos = null;
                        float bestPosDist = 14f;

                        foreach (SyncedPed sp in new List<SyncedPed>(dp.Values))
                        {
                            if (sp == null || sp.IsLocal || sp.MainPed == null || !sp.MainPed.Exists()) continue;

                            bool isPlayerPed = false;
                            if (_spIsPlayerProp != null)
                            {
                                try { isPlayerPed = (bool)_spIsPlayerProp.GetValue(sp, null); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3803", coopEx); }
                            }

                            int ownerId = 0;
                            if (_spOwnerIdProp != null)
                            {
                                try { ownerId = Convert.ToInt32(_spOwnerIdProp.GetValue(sp, null)); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3809", coopEx); }
                            }
                            if (ownerId == 0 && _spPlayerProp != null)
                            {
                                try
                                {
                                    RageCoop.Client.Player spPl = _spPlayerProp.GetValue(sp, null) as RageCoop.Client.Player;
                                    if (spPl != null) ownerId = spPl.ID;
                                }
                                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3818", coopEx); }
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
                        try { charIsPlayer = (bool)_spIsPlayerProp.GetValue(pl.Character, null); } catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3851", coopEx); }
                    }
                    if (charIsPlayer && (!hasNetPos || pl.Character.MainPed.Position.DistanceTo(netPos) < 35f))
                    {
                        return pl.Character.MainPed;
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3859", coopEx); }
            return null;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (!_running || IsSuperseded())
            {
                OnStop();
                return;
            }
            if (API.IsChatFocused) return;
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

            Notification.PostTicker("~g~Story Co-op:~w~ Unfroze controls, vehicle, death-FX & camera!", false);
        }

        private void TeleportToBuddy(bool autoSeatPassenger, int preferredPlayerId = 0)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            Vector3 dest = Vector3.Zero;
            Vehicle buddyVeh = null;
            bool found = false;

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
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.L3981", coopEx); }

            if (!found)
            {
                Notification.PostTicker("~y~Story Co-op:~w~ No connected buddy found.", false);
                return;
            }

            if (autoSeatPassenger && buddyVeh != null && buddyVeh.Exists())
            {
                VehicleSeat freeSeat;
                if (TryFindFreePassengerSeat(buddyVeh, out freeSeat))
                {
                    buddyVeh.LockStatus = VehicleLockStatus.Unlocked;
                    me.SetIntoVehicle(buddyVeh, freeSeat);
                    Notification.PostTicker("~g~Story Co-op:~w~ Warped into buddy's vehicle!", false);
                    return;
                }
            }

            if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists())
            {
                me.CurrentVehicle.Position = dest + new Vector3(0, 0, 1.0f);
            }
            else
            {
                me.Position = dest;
            }
            Notification.PostTicker("~g~Story Co-op:~w~ Teleported to buddy!", false);
        }
    }
}
