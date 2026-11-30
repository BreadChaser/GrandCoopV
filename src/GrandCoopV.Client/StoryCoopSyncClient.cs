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
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.OnStop", coopEx); }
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
                    ApplyHostRoleTransition(me, roleChanged);
                }
                else
                {
                    ApplyPartnerRoleTransition(roleChanged);
                }
            });
        }

        private void ApplyHostRoleTransition(Ped me, bool roleChanged)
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

        private void ApplyPartnerRoleTransition(bool roleChanged)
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
            for (int i = 0; i < SpTriggerScripts.Length; i++)
            {
                Function.Call(Hash.TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME, SpTriggerScripts[i]);
            }
        }

    }
}
