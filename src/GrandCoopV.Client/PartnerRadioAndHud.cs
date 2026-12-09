using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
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
    internal readonly struct BuddyHudSnapshot
    {
        public readonly bool Enabled;
        public readonly bool HostInMission;
        public readonly bool MenuOpen;
        public readonly bool PlayingCutscene;
        public readonly bool HostHasObjective;
        public readonly Vector3 HostObjectivePos;
        public readonly string HostObjectiveHint;
        public readonly int HostHealthPct;
        public readonly int HostArmor;
        public readonly PartnerMissionSpec MissionSpec;
        public readonly string MissionProgress;

        public BuddyHudSnapshot(
            bool enabled,
            bool hostInMission,
            bool menuOpen,
            bool playingCutscene,
            bool hostHasObjective,
            Vector3 hostObjectivePos,
            string hostObjectiveHint,
            int hostHealthPct,
            int hostArmor,
            PartnerMissionSpec missionSpec = null,
            string missionProgress = "")
        {
            Enabled = enabled;
            HostInMission = hostInMission;
            MenuOpen = menuOpen;
            PlayingCutscene = playingCutscene;
            HostHasObjective = hostHasObjective;
            HostObjectivePos = hostObjectivePos;
            HostObjectiveHint = hostObjectiveHint;
            HostHealthPct = hostHealthPct;
            HostArmor = hostArmor;
            MissionSpec = missionSpec;
            MissionProgress = missionProgress ?? "";
        }
    }

    internal sealed class PartnerRadioHudController
    {
        public delegate bool TryFindFreeSeatDelegate(Vehicle veh, out VehicleSeat freeSeat);

        private readonly Func<bool> _isRunning;
        private readonly Func<bool> _isHostInMission;
        private readonly RoleSessionController _roleSession;
        private readonly Func<Ped> _getHostRemotePed;
        private readonly Func<int, Ped> _getRemotePlayerPed;
        private readonly TryFindFreeSeatDelegate _tryFindFreePassengerSeat;

        private int _lastFullVehPromptHandle = 0;
        private DateTime _lastFullVehPromptAt = DateTime.MinValue;

        public void ResetFullVehiclePrompt()
        {
            _lastFullVehPromptHandle = 0;
        }

        public PartnerRadioHudController(
            Func<bool> isRunning,
            Func<bool> isHostInMission,
            RoleSessionController roleSession,
            Func<Ped> getHostRemotePed,
            Func<int, Ped> getRemotePlayerPed,
            TryFindFreeSeatDelegate tryFindFreePassengerSeat)
        {
            _isRunning = isRunning;
            _isHostInMission = isHostInMission;
            _roleSession = roleSession;
            _getHostRemotePed = getHostRemotePed;
            _getRemotePlayerPed = getRemotePlayerPed;
            _tryFindFreePassengerSeat = tryFindFreePassengerSeat;
        }

        // ============================================================
        // 3. FULL-VEHICLE F8 WINGMAN HELP TOAST (ONCE PER VEHICLE ENTRY)
        // ============================================================
        public void CheckPartnerFullVehiclePrompt(bool buddyPlayingCutscene, bool menuOpen)
        {
            if (_roleSession.IsHost || !_isRunning() || buddyPlayingCutscene || menuOpen) return;
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE)) return;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            Ped hp = _getHostRemotePed();
            if (hp == null || !hp.Exists() || !hp.IsInVehicle())
            {
                _lastFullVehPromptHandle = 0;
                return;
            }

            Vehicle hostVeh = hp.CurrentVehicle;
            if (hostVeh == null || !hostVeh.Exists())
            {
                _lastFullVehPromptHandle = 0;
                return;
            }

            // Only prompt when Partner is on foot and Host is actively driving within 35m
            if (me.IsInVehicle()) return;
            if (hostVeh.Driver != hp) return;
            if (me.Position.DistanceTo(hostVeh.Position) > 35f) return;

            if (hostVeh.Handle == _lastFullVehPromptHandle) return;

            VehicleSeat freeSeat;
            if (_tryFindFreePassengerSeat(hostVeh, out freeSeat)) return;

            DateTime now = DateTime.UtcNow;
            if ((now - _lastFullVehPromptAt).TotalSeconds < 8.0) return;

            _lastFullVehPromptHandle = hostVeh.Handle;
            _lastFullVehPromptAt = now;

            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, "Host's vehicle is full — press F8 for a synced Wingman ride");
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, true, 5500);
        }

        // ============================================================
        // 4. MINIMAL CO-OP PARTNER HUD ON BUDDY DURING MISSIONS
        // ============================================================
        public void DrawBuddyMissionHud(BuddyHudSnapshot hud)
        {
            if (_roleSession.IsHost || !_isRunning() || !hud.Enabled || !hud.HostInMission) return;
            if (hud.MenuOpen || hud.PlayingCutscene || Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE)) return;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            string objStr = "";
            if (hud.HostHasObjective && hud.HostObjectivePos.Length() > 1f)
            {
                int dist = (int)me.Position.DistanceTo(hud.HostObjectivePos);
                if (!string.IsNullOrEmpty(hud.HostObjectiveHint))
                {
                    objStr = "  |  ~y~" + hud.HostObjectiveHint + "~w~ (" + dist + "m)";
                }
                else
                {
                    objStr = "  |  ~y~Obj:~w~ " + dist + "m";
                }
            }
            else if (!string.IsNullOrEmpty(hud.HostObjectiveHint))
            {
                objStr = "  |  ~y~" + hud.HostObjectiveHint + "~w~";
            }

            string hostHpCol = hud.HostHealthPct > 50 ? "~g~" : (hud.HostHealthPct > 25 ? "~y~" : "~r~");
            string armStr = hud.HostArmor > 0 ? (" ~b~+" + hud.HostArmor + "~w~") : "";
            string f8Label = hud.MissionSpec != null && hud.MissionSpec.PreferredWingmanVehicleHash != 0
                ? PartnerMissionCatalog.GetWingmanVehicleShortName(hud.MissionSpec.PreferredWingmanVehicleHash)
                : "Ride";
            string text = "~g~CO-OP~w~  Host: " + hostHpCol + hud.HostHealthPct + "%~w~" + armStr + objStr + "  |  ~y~F8~w~ " + f8Label;

            // Compact top-center HUD pill (never overlaps minimap or subtitles)
            float x = 0.50f;
            float y = 0.012f;
            bool hasJob = hud.MissionSpec != null && !string.IsNullOrEmpty(hud.MissionSpec.PartnerRole);
            float w = hasJob || !string.IsNullOrEmpty(hud.HostObjectiveHint) ? 0.50f : 0.36f;
            float h = 0.026f;

            Function.Call(Hash.DRAW_RECT, x, y + h * 0.5f, w, h, 10, 14, 22, 175);
            Function.Call(Hash.SET_TEXT_FONT, 0);
            Function.Call(Hash.SET_TEXT_SCALE, 0.28f, 0.28f);
            Function.Call(Hash.SET_TEXT_COLOUR, 240, 244, 250, 245);
            Function.Call(Hash.SET_TEXT_CENTRE, true);
            Function.Call(Hash.SET_TEXT_OUTLINE);
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, text);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y + 0.003f);

            if (hasJob)
            {
                float jy = y + h + 0.002f;
                float jh = 0.025f;
                string brief = hud.MissionSpec.PartnerBrief ?? "";
                if (brief.Length > 98) brief = brief.Substring(0, 95) + "...";
                string prog = !string.IsNullOrEmpty(hud.MissionProgress) ? (" ~y~[" + hud.MissionProgress + "]~w~") : "";
                string jobText = "~b~JOB (~w~" + hud.MissionSpec.PartnerRole + prog + "~b~):~w~ " + brief;
                Function.Call(Hash.DRAW_RECT, x, jy + jh * 0.5f, 0.66f, jh, 12, 20, 34, 165);
                Function.Call(Hash.SET_TEXT_FONT, 0);
                Function.Call(Hash.SET_TEXT_SCALE, 0.25f, 0.25f);
                Function.Call(Hash.SET_TEXT_COLOUR, 225, 238, 255, 240);
                Function.Call(Hash.SET_TEXT_CENTRE, true);
                Function.Call(Hash.SET_TEXT_OUTLINE);
                Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "CELL_EMAIL_BCON");
                for (int offset = 0; offset < jobText.Length; offset += 90)
                {
                    int len = Math.Min(90, jobText.Length - offset);
                    Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, jobText.Substring(offset, len));
                }
                Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, jy + 0.003f);
            }
        }

        // ============================================================
        // 5. SYNCED CAR RADIO + PASSENGER RADIO CONTROL (HOST & PARTNER)
        // ============================================================
        private static readonly string[] CycleRadioStations = new string[]
        {
            "OFF",
            "RADIO_01_CLASS_ROCK",
            "RADIO_02_POP",
            "RADIO_03_HIPHOP_NEW",
            "RADIO_04_PUNK",
            "RADIO_05_TALK_01",
            "RADIO_06_COUNTRY",
            "RADIO_07_DANCE_01",
            "RADIO_08_MEXICAN",
            "RADIO_09_HIPHOP_OLD",
            "RADIO_11_TALK_02",
            "RADIO_12_REGGAE",
            "RADIO_13_JAZZ",
            "RADIO_14_DANCE_02",
            "RADIO_15_MOTOWN",
            "RADIO_16_SILVERLAKE",
            "RADIO_17_FUNK",
            "RADIO_18_90S_ROCK",
            "RADIO_20_THELAB",
            "RADIO_21_DLC_XM17",
            "RADIO_22_DLC_BATTLE_MIX1_RADIO",
            "RADIO_23_DLC_XM19_RADIO"
        };

        private static readonly Dictionary<string, string> RadioDisplayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "OFF", "Radio Off" },
            { "RADIO_01_CLASS_ROCK", "Los Santos Rock Radio" },
            { "RADIO_02_POP", "Non-Stop-Pop FM" },
            { "RADIO_03_HIPHOP_NEW", "Radio Los Santos" },
            { "RADIO_04_PUNK", "Channel X" },
            { "RADIO_05_TALK_01", "West Coast Talk Radio" },
            { "RADIO_06_COUNTRY", "Rebel Radio" },
            { "RADIO_07_DANCE_01", "Soulwax FM" },
            { "RADIO_08_MEXICAN", "East Los FM" },
            { "RADIO_09_HIPHOP_OLD", "West Coast Classics" },
            { "RADIO_11_TALK_02", "Blaine County Radio" },
            { "RADIO_12_REGGAE", "Blue Ark" },
            { "RADIO_13_JAZZ", "Worldwide FM" },
            { "RADIO_14_DANCE_02", "FlyLo FM" },
            { "RADIO_15_MOTOWN", "The Lowdown 91.1" },
            { "RADIO_16_SILVERLAKE", "Radio Mirror Park" },
            { "RADIO_17_FUNK", "Space 103.2" },
            { "RADIO_18_90S_ROCK", "Vinewood Boulevard Radio" },
            { "RADIO_19_USER", "Self Radio" },
            { "RADIO_20_THELAB", "The Lab" },
            { "RADIO_21_DLC_XM17", "Blonded Los Santos 97.8" },
            { "RADIO_22_DLC_BATTLE_MIX1_RADIO", "Los Santos Underground Radio" },
            { "RADIO_23_DLC_XM19_RADIO", "iFruit Radio" },
            { "RADIO_27_DLC_PRHEI4", "Still Slipping Los Santos" },
            { "RADIO_34_DLC_HEI4_KULT", "Kult FM" },
            { "RADIO_35_DLC_HEI4_MLR", "The Music Locker" },
            { "RADIO_36_AUDIOPLAYER", "Media Player" },
            { "RADIO_37_MOTOMAMI", "MOTOMAMI Los Santos" }
        };

        private int _lastRadioVehHandle = 0;
        private DateTime _radioVehEnteredAt = DateTime.MinValue;
        private string _lastObservedRadioStation = "";
        private DateTime _suppressRadioSendUntil = DateTime.MinValue;
        private int _lockedRadioVehHandle = 0;
        private string _lockedRadioStation = "";
        private DateTime _lockedRadioUntil = DateTime.MinValue;
        private DateTime _lastLockedRadioApply = DateTime.MinValue;
        private DateTime _lastDriverEntryBroadcastAt = DateTime.MinValue;
        private bool _pendingDriverEntryBroadcast = false;
        private int _driverSyncedPeerVehHandle = 0;
        private int _receivedRadioSyncForVehHandle = 0;
        private DateTime _lastRadioReqSentAt = DateTime.MinValue;
        private int _deferredRadioVehHandle = 0;
        private string _deferredRadioStation = "";
        private DateTime _lastLocalRadioTuneAt = DateTime.MinValue;

        // Passenger radio stepping fallback (GTA V ignores native radio controls when a remote/NPC ped drives)
        private int _pendingPassRadioStepDir = 0;
        private DateTime _pendingPassRadioCheckAt = DateTime.MinValue;
        private string _pendingPassRadioBefore = "";
        private DateTime _passWheelDownAt = DateTime.MinValue;
        private string _passWheelBefore = "";
        private bool _passWheelWasHeld = false;

        private static string NormalizeRadioStationName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Equals("OFF", StringComparison.OrdinalIgnoreCase))
                return "OFF";
            return raw.Trim();
        }

        private static string GetFriendlyRadioName(string station)
        {
            string norm = NormalizeRadioStationName(station);
            string friendly;
            if (RadioDisplayNames.TryGetValue(norm, out friendly)) return friendly;
            return norm;
        }

        private static string GetLocalRadioStationName()
        {
            try
            {
                string raw = Function.Call<string>(Hash.GET_PLAYER_RADIO_STATION_NAME);
                return NormalizeRadioStationName(raw);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerRadioHudController.GetLocalRadioStationName", ex);
                return null;
            }
        }

        public int GetVehicleSyncIdForRadio(Vehicle v)
        {
            if (v == null || !v.Exists() || RageCoopBridge.GetVehicleByHandle == null) return 0;
            try
            {
                SyncedVehicle sv = RageCoopBridge.GetVehicleByHandle.Invoke(null, new object[] { v.Handle }) as SyncedVehicle;
                if (sv != null) return sv.ID;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("PartnerRadioHudController.GetVehicleSyncIdForRadio", coopEx); }
            return 0;
        }

        private bool VehicleHasAnotherRemotePlayer(Vehicle v)
        {
            if (v == null || !v.Exists()) return false;
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players == null) return false;
                foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                {
                    if (kv.Key == API.LocalPlayerID) continue;
                    Ped rp = _getRemotePlayerPed(kv.Key);
                    if (rp == null || !rp.Exists()) continue;
                    if (rp.IsInVehicle() && rp.CurrentVehicle != null && rp.CurrentVehicle.Exists() &&
                        rp.CurrentVehicle.Handle == v.Handle)
                    {
                        return true;
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("PartnerRadioHudController.VehicleHasAnotherRemotePlayer", coopEx); }
            return false;
        }

        private static void ApplyRadioStationToVehicle(Vehicle v, string stationName, string currentStation)
        {
            if (v == null || !v.Exists()) return;
            string norm = NormalizeRadioStationName(stationName);
            if (!AudioFidelityPolicy.ShouldWriteRadioStation(currentStation, norm)) return;
            try
            {
                Function.Call(Hash.SET_USER_RADIO_CONTROL_ENABLED, true);
                Function.Call(Hash.SET_VEH_HAS_NORMAL_RADIO, v.Handle);
                Function.Call(Hash.SET_VEHICLE_RADIO_ENABLED, v.Handle, true);
                Function.Call(Hash.SET_VEH_RADIO_STATION, v.Handle, norm);
                Function.Call(Hash.SET_RADIO_TO_STATION_NAME, norm);
                if (norm.Equals("OFF", StringComparison.OrdinalIgnoreCase))
                {
                    Function.Call(Hash.SET_RADIO_TO_STATION_INDEX, 255);
                }
                else
                {
                    int hash = Function.Call<int>(Hash.GET_HASH_KEY, norm);
                    int idx = Function.Call<int>(Hash.FIND_RADIO_STATION_INDEX, hash);
                    if (idx >= 0) Function.Call(Hash.SET_RADIO_TO_STATION_INDEX, idx);
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("PartnerRadioHudController.ApplyRadioStationToVehicle", coopEx); }
        }

        public string BuildHostRadioToken(Ped hostPed)
        {
            if (hostPed == null || !hostPed.Exists() || !hostPed.IsInVehicle()) return "";
            Vehicle v = hostPed.CurrentVehicle;
            if (v == null || !v.Exists()) return "";
            int syncId = GetVehicleSyncIdForRadio(v);
            if (syncId == 0) return "";
            string station = GetLocalRadioStationName();
            return EnvAndTowSyncCodec.EncodeRadioToken(syncId, station);
        }

        public void ApplyHostStateRadioToken(string encodedDoors)
        {
            if (!_isRunning() || _roleSession.IsHost) return;
            if (!EnvAndTowSyncCodec.TryParseRadioToken(encodedDoors, out int hostVehSyncId, out string hostStation)) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle()) return;
            Vehicle myVeh = me.CurrentVehicle;
            if (myVeh == null || !myVeh.Exists()) return;
            int mySyncId = GetVehicleSyncIdForRadio(myVeh);
            if (mySyncId == 0 || mySyncId != hostVehSyncId) return;

            DateTime now = DateTime.UtcNow;
            if ((now - _lastLocalRadioTuneAt).TotalSeconds < 8.0) return;
            if (!NativeAudioState.Read().CanSyncRadio(IsMissionActive)) return;

            string cur = GetLocalRadioStationName();
            if (!AudioFidelityPolicy.ShouldWriteRadioStation(cur, hostStation)) return;
            ApplyRemoteRadioStation(myVeh, hostStation, showTicker: false);
        }

        private void BroadcastVehicleRadioStation(Vehicle v, string stationName)
        {
            if (v == null || !v.Exists() || !_isRunning() || !API.IsOnServer) return;
            string norm = NormalizeRadioStationName(stationName);
            int syncId = GetVehicleSyncIdForRadio(v);
            Vector3 p = v.Position;
            API.SendCustomEvent(CoopEvents.CoopCmd, "RADIO_SYNC", API.LocalPlayerID, syncId, v.Model.Hash, p.X, p.Y, p.Z, norm);
        }

        private static string StepRadioStation(string current, int delta)
        {
            string norm = NormalizeRadioStationName(current);
            int idx = 0;
            for (int i = 0; i < CycleRadioStations.Length; i++)
            {
                if (CycleRadioStations[i].Equals(norm, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            int next = (idx + delta) % CycleRadioStations.Length;
            if (next < 0) next += CycleRadioStations.Length;
            return CycleRadioStations[next];
        }

        private bool IsMissionActive => Game.IsMissionActive || (!_roleSession.IsHost && _isHostInMission());

        private bool IsMatchingRadioVehicle(Vehicle myVeh, int senderId, int vehSyncId, int vehModelHash, Vector3 vehPos, bool missionActive)
        {
            if (myVeh == null || !myVeh.Exists()) return false;
            int mySyncId = GetVehicleSyncIdForRadio(myVeh);
            Ped sender = senderId != 0 ? _getRemotePlayerPed(senderId) : null;
            Vehicle senderVehicle = sender != null && sender.Exists() && sender.IsInVehicle() ? sender.CurrentVehicle : null;
            bool sharesVehicle = senderVehicle != null && senderVehicle.Exists() && senderVehicle.Handle == myVeh.Handle;
            bool nearbySameModel = !missionActive && vehModelHash != 0 && myVeh.Model.Hash == vehModelHash &&
                                   vehPos.LengthSquared() > 1f && myVeh.Position.DistanceTo(vehPos) < 16f;
            return AudioFidelityPolicy.MatchesRadioVehicle(mySyncId, vehSyncId, sharesVehicle, missionActive, nearbySameModel);
        }

        private int _lastRadioTickerHandle = 0;

        private void ShowRadioTicker(string stationName)
        {
            try
            {
                if (_lastRadioTickerHandle != 0)
                {
                    Function.Call(Hash.THEFEED_REMOVE_ITEM, _lastRadioTickerHandle);
                    _lastRadioTickerHandle = 0;
                }
                // Native feed calls only: SHVDN's Notification.PostTicker wrapper can throw NullReferenceException mid-play.
                Function.Call(Hash.BEGIN_TEXT_COMMAND_THEFEED_POST, "STRING");
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, "~y~Radio:~w~ " + GetFriendlyRadioName(stationName));
                _lastRadioTickerHandle = Function.Call<int>(Hash.END_TEXT_COMMAND_THEFEED_POST_TICKER, false, false);
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("PartnerRadioHudController.ShowRadioTicker", coopEx); }
        }

        public void HandleRadioSyncReceived(int senderId, int vehSyncId, int vehModelHash, Vector3 vehPos, string stationName)
        {
            if (!_isRunning() || senderId == API.LocalPlayerID) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle()) return;
            Vehicle myVeh = me.CurrentVehicle;
            bool missionActive = IsMissionActive;
            if (!IsMatchingRadioVehicle(myVeh, senderId, vehSyncId, vehModelHash, vehPos, missionActive)) return;

            string norm = NormalizeRadioStationName(stationName);
            _receivedRadioSyncForVehHandle = myVeh.Handle;
            _pendingDriverEntryBroadcast = false;

            if (!NativeAudioState.Read().CanSyncRadio(missionActive))
            {
                // Defer application until mission speech/phone call ends instead of dropping the tune!
                _deferredRadioVehHandle = myVeh.Handle;
                _deferredRadioStation = norm;
                return;
            }

            _deferredRadioVehHandle = 0;
            _deferredRadioStation = "";
            ApplyRemoteRadioStation(myVeh, norm);
        }

        private void ApplyRemoteRadioStation(Vehicle myVeh, string norm, bool showTicker = true)
        {
            string prev = GetLocalRadioStationName();
            if (prev == null) return;
            _lastObservedRadioStation = norm;
            if (!AudioFidelityPolicy.ShouldWriteRadioStation(prev, norm))
            {
                _lockedRadioVehHandle = 0;
                return;
            }

            DateTime now = DateTime.UtcNow;
            _suppressRadioSendUntil = now.AddMilliseconds(1800);
            _lockedRadioVehHandle = myVeh.Handle;
            _lockedRadioStation = norm;
            _lockedRadioUntil = now.AddMilliseconds(2200);
            _lastLockedRadioApply = now;
            ApplyRadioStationToVehicle(myVeh, norm, prev);
            if (showTicker) ShowRadioTicker(norm);
        }

        public void HandleRadioReqReceived(int requesterId, int vehSyncId, int vehModelHash, Vector3 vehPos)
        {
            if (!_isRunning() || requesterId == API.LocalPlayerID) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle()) return;
            Vehicle myVeh = me.CurrentVehicle;
            bool missionActive = IsMissionActive;
            if (!NativeAudioState.Read().CanReplyToRadioRequest() ||
                !IsMatchingRadioVehicle(myVeh, requesterId, vehSyncId, vehModelHash, vehPos, missionActive)) return;

            // Prefer the driver to answer, or any already-seated occupant if driver isn't a local player
            if (myVeh.Driver == me || (DateTime.UtcNow - _radioVehEnteredAt).TotalSeconds >= 1.5)
            {
                string station = GetLocalRadioStationName();
                if (station != null) BroadcastVehicleRadioStation(myVeh, station);
            }
        }

        public void TickVehicleRadioSync(bool menuOpen)
        {
            if (!_isRunning() || !_roleSession.RoleKnown) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists())
            {
                _lastRadioVehHandle = 0;
                _lastObservedRadioStation = "";
                _lockedRadioVehHandle = 0;
                _pendingPassRadioStepDir = 0;
                _passWheelWasHeld = false;
                _pendingDriverEntryBroadcast = false;
                _driverSyncedPeerVehHandle = 0;
                _receivedRadioSyncForVehHandle = 0;
                _deferredRadioVehHandle = 0;
                _deferredRadioStation = "";
                return;
            }

            if (!NativeAudioState.Read().CanSyncRadio(IsMissionActive))
            {
                _lockedRadioVehHandle = 0;
                _pendingPassRadioStepDir = 0;
                _passWheelWasHeld = false;
                return;
            }

            Vehicle v = me.CurrentVehicle;
            DateTime now = DateTime.UtcNow;
            string curStation = GetLocalRadioStationName();
            if (curStation == null) return;

            // Always allow user radio control inside the vehicle
            Function.Call(Hash.SET_USER_RADIO_CONTROL_ENABLED, true);

            // Detect newly entered vehicle
            if (v.Handle != _lastRadioVehHandle)
            {
                _lastRadioVehHandle = v.Handle;
                _radioVehEnteredAt = now;
                _lastObservedRadioStation = curStation;
                _lockedRadioVehHandle = 0;
                _pendingPassRadioStepDir = 0;
                _passWheelWasHeld = false;
                _driverSyncedPeerVehHandle = 0;
                if (!_roleSession.IsHost) Function.Call(Hash.SET_VEHICLE_RADIO_ENABLED, v.Handle, true);

                if (v.Driver != me)
                {
                    // Passenger entering a car: ask existing occupants/driver for the live station first!
                    _suppressRadioSendUntil = now.AddMilliseconds(2000);
                    SendRadioRequest(v, now);
                }
                else if (VehicleHasAnotherRemotePlayer(v))
                {
                    _driverSyncedPeerVehHandle = v.Handle;
                    _pendingDriverEntryBroadcast = true;
                    _lastDriverEntryBroadcastAt = now.AddMilliseconds(450);
                }
                return;
            }

            // Apply any remote station tune that arrived while a mission conversation/phone call was active
            if (_deferredRadioVehHandle == v.Handle && !string.IsNullOrEmpty(_deferredRadioStation))
            {
                string deferred = _deferredRadioStation;
                _deferredRadioVehHandle = 0;
                _deferredRadioStation = "";
                ApplyRemoteRadioStation(v, deferred);
                return;
            }

            // If a remote player boarded after the driver entered (or during mission dialogue), push our station once;
            // reset the latch if all remote passengers leave so re-boarding re-syncs immediately.
            bool peerInCar = VehicleHasAnotherRemotePlayer(v);
            if (v.Driver == me && !peerInCar && _driverSyncedPeerVehHandle == v.Handle)
            {
                _driverSyncedPeerVehHandle = 0;
            }
            if (v.Driver == me && _driverSyncedPeerVehHandle != v.Handle && peerInCar)
            {
                _driverSyncedPeerVehHandle = v.Handle;
                _pendingDriverEntryBroadcast = true;
                _lastDriverEntryBroadcastAt = now.AddMilliseconds(450);
            }

            if (_pendingDriverEntryBroadcast && now >= _lastDriverEntryBroadcastAt)
            {
                _pendingDriverEntryBroadcast = false;
                BroadcastVehicleRadioStation(v, curStation);
            }

            // Passenger retry if initial RADIO_REQ happened before the driver boarded or during a cutscene
            if (v.Driver != me && _receivedRadioSyncForVehHandle != v.Handle &&
                (now - _lastRadioReqSentAt).TotalSeconds >= 3.5 && VehicleHasAnotherRemotePlayer(v))
            {
                SendRadioRequest(v, now);
            }

            if (v.Driver != me && !menuOpen && !API.IsChatFocused && TryStepPassengerRadio(v, curStation, now))
                return;

            // Hold recently synced remote station briefly so GTA V audio stream finishes switching cleanly
            if (_lockedRadioVehHandle == v.Handle && now < _lockedRadioUntil)
            {
                if (!curStation.Equals(_lockedRadioStation, StringComparison.OrdinalIgnoreCase) &&
                    (now - _lastLockedRadioApply).TotalMilliseconds >= 250.0)
                {
                    _lastLockedRadioApply = now;
                    ApplyRadioStationToVehicle(v, _lockedRadioStation, curStation);
                }
                return;
            }

            // Detect any native radio station change (driver or passenger) and broadcast to everyone in the car!
            if (!curStation.Equals(_lastObservedRadioStation, StringComparison.OrdinalIgnoreCase))
            {
                _lastObservedRadioStation = curStation;
                if (now >= _suppressRadioSendUntil && (now - _radioVehEnteredAt).TotalMilliseconds >= 500.0)
                {
                    _lastLocalRadioTuneAt = now;
                    BroadcastVehicleRadioStation(v, curStation);
                }
            }
        }

        private void SendRadioRequest(Vehicle v, DateTime now)
        {
            _lastRadioReqSentAt = now;
            int syncId = GetVehicleSyncIdForRadio(v);
            Vector3 vp = v.Position;
            API.SendCustomEvent(CoopEvents.CoopCmd, "RADIO_REQ", API.LocalPlayerID, syncId, v.Model.Hash, vp.X, vp.Y, vp.Z);
        }

        private bool TryStepPassengerRadio(Vehicle vehicle, string currentStation, DateTime now)
        {
            Function.Call(Hash.ENABLE_CONTROL_ACTION, 0, (int)GTA.Control.VehicleNextRadio, true);
            Function.Call(Hash.ENABLE_CONTROL_ACTION, 0, (int)GTA.Control.VehiclePrevRadio, true);
            Function.Call(Hash.ENABLE_CONTROL_ACTION, 0, (int)GTA.Control.VehicleRadioWheel, true);

            bool nextJust = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, (int)GTA.Control.VehicleNextRadio) ||
                            Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, (int)GTA.Control.VehicleNextRadio);
            bool prevJust = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, (int)GTA.Control.VehiclePrevRadio) ||
                            Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, (int)GTA.Control.VehiclePrevRadio);
            bool wheelNow = Function.Call<bool>(Hash.IS_CONTROL_PRESSED, 0, (int)GTA.Control.VehicleRadioWheel) ||
                            Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 0, (int)GTA.Control.VehicleRadioWheel);

            if (nextJust)
            {
                _pendingPassRadioStepDir = 1;
                _pendingPassRadioCheckAt = now.AddMilliseconds(70);
                _pendingPassRadioBefore = currentStation;
            }
            else if (prevJust)
            {
                _pendingPassRadioStepDir = -1;
                _pendingPassRadioCheckAt = now.AddMilliseconds(70);
                _pendingPassRadioBefore = currentStation;
            }

            // Short tap on Radio Wheel key (Q) while passenger also cycles station if native wheel didn't change it
            if (wheelNow && !_passWheelWasHeld)
            {
                _passWheelWasHeld = true;
                _passWheelDownAt = now;
                _passWheelBefore = currentStation;
            }
            else if (!wheelNow && _passWheelWasHeld)
            {
                _passWheelWasHeld = false;
                if ((now - _passWheelDownAt).TotalMilliseconds < 360.0 && currentStation == _passWheelBefore && _pendingPassRadioStepDir == 0)
                {
                    _pendingPassRadioStepDir = 1;
                    _pendingPassRadioCheckAt = now;
                    _pendingPassRadioBefore = currentStation;
                }
            }

            if (_pendingPassRadioStepDir == 0 || now < _pendingPassRadioCheckAt) return false;
            int direction = _pendingPassRadioStepDir;
            _pendingPassRadioStepDir = 0;

            // Step manually if the game's passenger radio ignored the input.
            if (!currentStation.Equals(_pendingPassRadioBefore, StringComparison.OrdinalIgnoreCase)) return false;
            string nextStation = StepRadioStation(currentStation, direction);
            ApplyRadioStationToVehicle(vehicle, nextStation, currentStation);
            _lastObservedRadioStation = nextStation;
            _lockedRadioVehHandle = vehicle.Handle;
            _lockedRadioStation = nextStation;
            _lockedRadioUntil = now.AddMilliseconds(2000);
            _lastLockedRadioApply = now;
            _suppressRadioSendUntil = now.AddMilliseconds(600);
            _lastLocalRadioTuneAt = now;
            BroadcastVehicleRadioStation(vehicle, nextStation);
            ShowRadioTicker(nextStation);
            return true;
        }
    }
}
