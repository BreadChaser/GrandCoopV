using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Host-authoritative Co-op Mission Director + Partner Role Coordinator.
    /// Detects all 69 Story Mode mission scripts, broadcasts Partner co-op roles & F8 Wingman
    /// vehicle overrides, enables Partner hostage rescue in Prologue, and spawns faction-matched
    /// scaled ground reinforcements and aerial escorts (e.g. Minor Turbulence) without ever
    /// blocking or interfering with Rockstar's Story Mode mission scripts.
    /// </summary>
    internal sealed class PartnerMissionDirector
    {
        private enum PendingWaveKind
        {
            None = 0,
            Ground = 1,
            PursuitCar = 2,
            Aerial = 3
        }

        private sealed class TrackedDirectorPed
        {
            public Ped Ped;
            public Blip Blip;
            public Vehicle AssignedVehicle;
            public bool IsAirCrew;
            public bool IsPursuitDriver;
            public DateTime LastTaskRefreshAt = DateTime.MinValue;
            public DateTime DeadSince = DateTime.MinValue;
            public bool KillRewarded;
        }

        private sealed class TrackedDirectorVeh
        {
            public Vehicle Vehicle;
            public Blip Blip;
            public bool IsPursuitCar;
            public DateTime DeadSince = DateTime.MinValue;
        }

        private readonly List<TrackedDirectorPed> _directorPeds = new List<TrackedDirectorPed>();
        private readonly List<TrackedDirectorVeh> _directorVehs = new List<TrackedDirectorVeh>();
        private readonly Dictionary<int, int> _prologueGuardLastHp = new Dictionary<int, int>();

        private PartnerMissionSpec _activeSpec;
        private string _lastBroadcastScript = "";
        private DirectorIntensity _intensity = DirectorIntensity.Normal;
        private RelationshipGroup _hostileGroup;
        private bool _hostileGroupReady;

        private bool _partnerBannerPending;
        private DateTime _partnerBannerUntil = DateTime.MinValue;

        private DateTime _lastMissionScanAt = DateTime.MinValue;
        private DateTime _lastDirectorTickAt = DateTime.MinValue;
        private DateTime _lastGroundWaveAt = DateTime.MinValue;
        private DateTime _lastPursuitWaveAt = DateTime.MinValue;
        private DateTime _lastAirWaveAt = DateTime.MinValue;
        private DateTime _lastPrologueAssistAt = DateTime.MinValue;
        private DateTime _pendingModelRequestedAt = DateTime.MinValue;
        private int _pendingPedModel;
        private int _pendingVehModel;
        private PendingWaveKind _pendingWaveKind = PendingWaveKind.None;
        private int _spawnRngSeed = 1337;

        public DirectorIntensity Intensity
        {
            get => _intensity;
            set
            {
                _intensity = value;
                if (_intensity == DirectorIntensity.Off)
                {
                    CleanupAllEntities();
                }
            }
        }

        public PartnerMissionSpec ActiveSpec => _activeSpec;

        public int PreferredWingmanVehicleHash
            => _activeSpec != null ? _activeSpec.PreferredWingmanVehicleHash : 0;

        public DirectorIntensity CycleIntensity()
        {
            Intensity = PartnerMissionDirectorPolicy.CycleIntensity(_intensity);
            return _intensity;
        }

        public void ResetAndCleanup()
        {
            CleanupAllEntities();
            _activeSpec = null;
            _lastBroadcastScript = "";
            _partnerBannerPending = false;
            _partnerBannerUntil = DateTime.MinValue;
            _prologueGuardLastHp.Clear();
            ClearPendingWave();
        }

        public void HandleRelayPacket(string dict, string clip, bool fromHost)
        {
            if (!fromHost) return;

            if (PartnerMissionCatalog.TryDecodePursuitAlertPacket(dict, clip, out EnemyFaction pursuitFaction))
            {
                FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(pursuitFaction);
                ShowPartnerHelpToast("~r~" + loadout.DisplayName + " Pursuit:~w~ Enemy car closing in on your tail!", 5000);
                PlayPartnerChime();
                return;
            }

            if (!PartnerMissionCatalog.TryDecodeRolePacket(dict, clip, out string scriptName)) return;

            if (string.IsNullOrEmpty(scriptName))
            {
                _activeSpec = null;
                _partnerBannerPending = false;
                _partnerBannerUntil = DateTime.MinValue;
                return;
            }

            if (PartnerMissionCatalog.TryGetByScriptName(scriptName, out PartnerMissionSpec spec))
            {
                bool changed = _activeSpec == null || !string.Equals(_activeSpec.ScriptName, spec.ScriptName, StringComparison.OrdinalIgnoreCase);
                _activeSpec = spec;
                if (changed)
                {
                    _partnerBannerPending = true;
                    _partnerBannerUntil = DateTime.MinValue;
                }
            }
            else
            {
                _activeSpec = null;
                _partnerBannerPending = false;
                _partnerBannerUntil = DateTime.MinValue;
            }
        }

        public void TickPartner(bool hostMissionActive, DateTime now, bool inCutscene, bool menuOpen)
        {
            if (!hostMissionActive && _activeSpec != null)
            {
                _activeSpec = null;
                _partnerBannerPending = false;
                _partnerBannerUntil = DateTime.MinValue;
                return;
            }
            if (_activeSpec == null || inCutscene || menuOpen) return;
            if (Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT)) return;

            if (_partnerBannerPending)
            {
                _partnerBannerPending = false;
                _partnerBannerUntil = now.AddSeconds(8.5);
                PlayPartnerChime();
                string f8Hint = _activeSpec.PreferredWingmanVehicleHash != 0
                    ? " (~y~F8~w~: " + PartnerMissionCatalog.GetWingmanVehicleShortName(_activeSpec.PreferredWingmanVehicleHash) + ")"
                    : "";
                ShowPartnerHelpToast("~b~CO-OP JOB — " + _activeSpec.PartnerRole + ":~w~ " + _activeSpec.PartnerBrief + f8Hint, 7500);
            }

            if (now < _partnerBannerUntil)
            {
                DrawPartnerJobBanner(_activeSpec);
            }
        }

        private static void DrawPartnerJobBanner(PartnerMissionSpec spec)
        {
            const float x = 0.50f;
            const float y = 0.095f;
            const float w = 0.52f;
            const float h = 0.088f;

            // Dark translucent banner with cyan accent top border
            Function.Call(Hash.DRAW_RECT, x, y + 0.002f, w, 0.004f, 64, 196, 255, 235);
            Function.Call(Hash.DRAW_RECT, x, y + h * 0.5f + 0.004f, w, h, 8, 12, 20, 200);

            Function.Call(Hash.SET_TEXT_FONT, 4);
            Function.Call(Hash.SET_TEXT_SCALE, 0.44f, 0.44f);
            Function.Call(Hash.SET_TEXT_COLOUR, 110, 215, 255, 255);
            Function.Call(Hash.SET_TEXT_CENTRE, true);
            Function.Call(Hash.SET_TEXT_OUTLINE);
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, "CO-OP JOB: " + spec.PartnerRole.ToUpperInvariant());
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y + 0.010f);

            Function.Call(Hash.SET_TEXT_FONT, 0);
            Function.Call(Hash.SET_TEXT_SCALE, 0.30f, 0.30f);
            Function.Call(Hash.SET_TEXT_COLOUR, 245, 248, 255, 245);
            Function.Call(Hash.SET_TEXT_CENTRE, true);
            Function.Call(Hash.SET_TEXT_OUTLINE);
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, spec.PartnerBrief);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y + 0.044f);

            if (spec.PreferredWingmanVehicleHash != 0)
            {
                string rideHint = "Press ~y~F8~w~ anytime for your mission ride: ~g~" +
                                  PartnerMissionCatalog.GetWingmanVehicleShortName(spec.PreferredWingmanVehicleHash);
                Function.Call(Hash.SET_TEXT_FONT, 0);
                Function.Call(Hash.SET_TEXT_SCALE, 0.25f, 0.25f);
                Function.Call(Hash.SET_TEXT_COLOUR, 210, 224, 240, 230);
                Function.Call(Hash.SET_TEXT_CENTRE, true);
                Function.Call(Hash.SET_TEXT_OUTLINE);
                Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, rideHint);
                Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y + 0.068f);
            }
        }

        private static void ShowPartnerHelpToast(string text, int durationMs)
        {
            try
            {
                Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, text);
                Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, true, durationMs);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.ShowPartnerHelpToast", ex); }
        }

        private static void PlayPartnerChime()
        {
            try
            {
                Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "CONFIRM_BEEP", "HUD_MINI_GAME_SOUNDSET", true);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.PlayPartnerChime", ex); }
        }

        public void TickHost(
            Ped me,
            DateTime now,
            RelationshipGroup buddyGroup,
            Func<int, Ped> getRemotePlayerPed,
            Action<string> sendRelayPacket)
        {
            if (me == null || !me.Exists()) return;

            bool missionActive = Game.IsMissionActive;
            bool inCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) ||
                              Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE);
            bool inSwitchOrFade = Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS) ||
                                  Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) ||
                                  Function.Call<bool>(Hash.IS_SCREEN_FADING_OUT);

            // 1. Detect active Story mission script every 1.5s
            if ((now - _lastMissionScanAt).TotalMilliseconds >= 1500.0)
            {
                _lastMissionScanAt = now;
                PartnerMissionSpec detected = missionActive ? DetectActiveStoryMission() : null;
                string newScript = detected != null ? detected.ScriptName : "";

                if (!string.Equals(newScript, _lastBroadcastScript, StringComparison.OrdinalIgnoreCase))
                {
                    CleanupAllEntities();
                    _prologueGuardLastHp.Clear();
                    _activeSpec = detected;
                    _lastBroadcastScript = newScript;
                    sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodeRolePacket(newScript));
                    if (detected != null)
                    {
                        Notification.PostTicker(
                            "~b~Co-op Director:~w~ " + detected.MissionName + " — Partner Role: ~g~" + detected.PartnerRole,
                            false);
                    }
                }
            }

            // 2. Prologue hostage-rescue assist (runs fast at 150ms when Prologue is active)
            if (missionActive && !inCutscene && _activeSpec != null && _activeSpec.AllowsHostagePartnerKill)
            {
                TickPrologueHostageRescue(me, now, getRemotePlayerPed);
            }

            // 3. Throttled wave & cleanup tick (500ms)
            if ((now - _lastDirectorTickAt).TotalMilliseconds < 500.0) return;
            _lastDirectorTickAt = now;

            if (!missionActive || _activeSpec == null || _intensity == DirectorIntensity.Off)
            {
                if (_directorPeds.Count > 0 || _directorVehs.Count > 0) CleanupAllEntities();
                ClearPendingWave();
                return;
            }

            List<Ped> partners = CollectConnectedPartners(getRemotePlayerPed, out int totalPlayers);
            MaintainAndCleanupTrackedEntities(me, partners, missionActive, inCutscene, now);

            if (partners.Count == 0 || inCutscene || inSwitchOrFade)
            {
                ClearPendingWave();
                return;
            }

            Ped primaryPartner = FindNearestPartner(me.Position, partners, out float partnerDist);
            if (primaryPartner == null) return;

            EnsureHostileRelationshipGroup(me, buddyGroup);

            // 4. Complete pending non-blocking model spawn if ready
            if (_pendingPedModel != 0)
            {
                TryCompletePendingWave(me, primaryPartner, now, sendRelayPacket);
                return;
            }

            // 5. Evaluate whether to schedule a new aerial escort, faction pursuit car, or ground wave
            bool hostAirborne = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle) > 45f &&
                                me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists() &&
                                (me.CurrentVehicle.IsPlane || me.CurrentVehicle.IsHelicopter);

            int pedPoolUsed = World.GetAllPeds().Length;
            int vehPoolUsed = World.GetAllVehicles().Length;

            int desiredAir = PartnerMissionDirectorPolicy.ComputeDesiredEscortAircraft(
                _activeSpec.ScalingMode, _intensity, totalPlayers, hostAirborne);
            int liveAir = CountLiveDirectorVehicles(pursuitOnly: false, airOnly: true);

            if (desiredAir > liveAir)
            {
                double sinceAir = (now - _lastAirWaveAt).TotalSeconds;
                if (PartnerMissionDirectorPolicy.CanSpawnWave(
                    missionActive, inCutscene || inSwitchOrFade, partnerDist, pedPoolUsed, vehPoolUsed, sinceAir, isAerialWave: true))
                {
                    FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(_activeSpec.Faction);
                    RequestWaveModels(loadout.PedModelHashes[0], loadout.EscortAircraftHash, PendingWaveKind.Aerial, now);
                    return;
                }
            }

            if (_activeSpec.ScalingMode != DirectorScalingMode.AerialEscort && !hostAirborne)
            {
                int existingHostiles = CountExistingMissionHostiles(me, partners);
                bool anyGroundVeh = IsInGroundVehicle(me) || IsInGroundVehicle(primaryPartner);
                EnemyFaction activeFaction = ResolveEffectiveFaction(_activeSpec);

                // When Host or Partner is driving/chasing in a car, spawn a faction pursuit car to chase Partner
                if (anyGroundVeh)
                {
                    int desiredPursuit = PartnerMissionDirectorPolicy.ComputeDesiredPursuitVehicles(
                        _activeSpec.ScalingMode, _intensity, totalPlayers, anyGroundVeh, existingHostiles, _activeSpec.RequiresCombatToScale);
                    int livePursuit = CountLiveDirectorVehicles(pursuitOnly: true, airOnly: false);
                    if (desiredPursuit > livePursuit)
                    {
                        double sincePursuit = (now - _lastPursuitWaveAt).TotalSeconds;
                        if (PartnerMissionDirectorPolicy.CanSpawnPursuitVehicle(
                            missionActive, inCutscene || inSwitchOrFade, partnerDist, pedPoolUsed, vehPoolUsed, sincePursuit, _intensity))
                        {
                            FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(activeFaction);
                            int pedHash = loadout.PedModelHashes[NextRng(loadout.PedModelHashes.Length)];
                            RequestWaveModels(pedHash, loadout.PursuitVehicleHash, PendingWaveKind.PursuitCar, now);
                            return;
                        }
                    }
                    // Avoid spawning slow on-foot stragglers that players drive straight past
                    return;
                }

                int desiredGround = PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(
                    _activeSpec.ScalingMode, _intensity, totalPlayers, existingHostiles, _activeSpec.RequiresCombatToScale);
                int liveGround = CountLiveDirectorGroundPeds();

                if (desiredGround > liveGround)
                {
                    double sinceGround = (now - _lastGroundWaveAt).TotalSeconds;
                    if (PartnerMissionDirectorPolicy.CanSpawnWave(
                        missionActive, inCutscene || inSwitchOrFade, partnerDist, pedPoolUsed, vehPoolUsed, sinceGround, isAerialWave: false))
                    {
                        FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(activeFaction);
                        int modelHash = loadout.PedModelHashes[NextRng(loadout.PedModelHashes.Length)];
                        RequestWaveModels(modelHash, 0, PendingWaveKind.Ground, now);
                    }
                }
            }
        }

        private static EnemyFaction ResolveEffectiveFaction(PartnerMissionSpec spec)
        {
            if (spec == null) return EnemyFaction.Security;
            if (string.Equals(spec.ScriptName, PartnerMissionCatalog.GenericMissionSpec.ScriptName, StringComparison.OrdinalIgnoreCase))
            {
                return Game.Player.WantedLevel > 0 ? EnemyFaction.PoliceSwat : EnemyFaction.Security;
            }
            return spec.Faction;
        }

        private PartnerMissionSpec DetectActiveStoryMission()
        {
            PartnerMissionSpec[] specs = PartnerMissionCatalog.AllSpecs;
            for (int i = 0; i < specs.Length; i++)
            {
                try
                {
                    if (Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, specs[i].ScriptHash) > 0)
                    {
                        return specs[i];
                    }
                }
                catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.DetectActiveStoryMission", ex); }
            }
            return PartnerMissionCatalog.GenericMissionSpec;
        }

        private void TickPrologueHostageRescue(Ped me, DateTime now, Func<int, Ped> getRemotePlayerPed)
        {
            if ((now - _lastPrologueAssistAt).TotalMilliseconds < 150.0) return;
            _lastPrologueAssistAt = now;

            bool hostLocked = !Game.Player.CanControlCharacter;
            if (!hostLocked)
            {
                _prologueGuardLastHp.Clear();
                return;
            }

            List<Ped> partners = CollectConnectedPartners(getRemotePlayerPed, out _);
            if (partners.Count == 0) return;

            try
            {
                Ped[] nearHost = World.GetNearbyPeds(me.Position, 2.8f);
                if (nearHost == null) return;

                for (int i = 0; i < nearHost.Length; i++)
                {
                    Ped g = nearHost[i];
                    if (g == null || !g.Exists() || g.IsDead || g.Handle == me.Handle) continue;
                    if (RemotePedAnimStabilizer.ProtectedStoryAllyModels.Contains(g.Model.Hash)) continue;
                    if (IsAnyPartnerHandle(g.Handle, partners)) continue;

                    // Allow Partner's shots to hurt the hostage-taking guard even if script locked damage to Trevor
                    Function.Call(Hash.SET_ENTITY_INVINCIBLE, g.Handle, false);
                    Function.Call(Hash.SET_ENTITY_ONLY_DAMAGED_BY_PLAYER, g.Handle, false);

                    int hp = g.Health;
                    bool tookDmg = _prologueGuardLastHp.TryGetValue(g.Handle, out int prevHp) && hp < prevHp;
                    _prologueGuardLastHp[g.Handle] = hp;

                    float guardDistToHost = g.Position.DistanceTo(me.Position);
                    for (int pIdx = 0; pIdx < partners.Count; pIdx++)
                    {
                        Ped rp = partners[pIdx];
                        float pDist = rp.Position.DistanceTo(g.Position);
                        bool aimingAndShooting = false;
                        if (Function.Call<bool>(Hash.IS_PED_SHOOTING, rp.Handle) && pDist <= 22f)
                        {
                            Vector3 toGuard = g.Position - rp.Position;
                            if (toGuard.LengthSquared() > 0.01f)
                            {
                                toGuard.Normalize();
                                aimingAndShooting = Vector3.Dot(rp.ForwardVector, toGuard) > 0.78f;
                            }
                        }

                        if (PartnerMissionDirectorPolicy.ShouldTriggerPrologueHostageAssist(
                            true, hostLocked, guardDistToHost, pDist, aimingAndShooting, tookDmg))
                        {
                            Function.Call(Hash.APPLY_DAMAGE_TO_PED, g.Handle, 500, true);
                            if (!g.IsDead) g.Health = 0;
                            Notification.PostTicker("~g~Co-op Rescue:~w~ Your partner took out the hostage-taker!", false);
                            _prologueGuardLastHp.Remove(g.Handle);
                            return;
                        }
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.TickPrologueHostageRescue", ex); }
        }

        private void RequestWaveModels(int pedModel, int vehModel, PendingWaveKind kind, DateTime now)
        {
            _pendingPedModel = pedModel;
            _pendingVehModel = vehModel;
            _pendingWaveKind = kind;
            _pendingModelRequestedAt = now;
            try
            {
                Function.Call(Hash.REQUEST_MODEL, pedModel);
                if (vehModel != 0) Function.Call(Hash.REQUEST_MODEL, vehModel);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.RequestWaveModels", ex); }
        }

        private void ClearPendingWave()
        {
            if (_pendingPedModel != 0)
            {
                try { Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, _pendingPedModel); }
                catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.ClearPendingPedModel", ex); }
            }
            if (_pendingVehModel != 0)
            {
                try { Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, _pendingVehModel); }
                catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.ClearPendingVehModel", ex); }
            }
            _pendingPedModel = 0;
            _pendingVehModel = 0;
            _pendingWaveKind = PendingWaveKind.None;
            _pendingModelRequestedAt = DateTime.MinValue;
        }

        private void TryCompletePendingWave(Ped me, Ped partner, DateTime now, Action<string> sendRelayPacket)
        {
            if ((now - _pendingModelRequestedAt).TotalSeconds > 4.5)
            {
                ClearPendingWave();
                return;
            }

            bool pedReady = Function.Call<bool>(Hash.HAS_MODEL_LOADED, _pendingPedModel);
            bool vehReady = _pendingVehModel == 0 || Function.Call<bool>(Hash.HAS_MODEL_LOADED, _pendingVehModel);
            if (!pedReady || !vehReady) return;

            int pedHash = _pendingPedModel;
            int vehHash = _pendingVehModel;
            PendingWaveKind kind = _pendingWaveKind;
            ClearPendingWave();

            if (kind == PendingWaveKind.Aerial)
            {
                SpawnAerialEscortWave(me, partner, pedHash, vehHash, now);
            }
            else if (kind == PendingWaveKind.PursuitCar)
            {
                SpawnPursuitCarWave(me, partner, pedHash, vehHash, now, sendRelayPacket);
            }
            else if (kind == PendingWaveKind.Ground)
            {
                SpawnGroundReinforcementWave(me, partner, pedHash, now);
            }
        }

        private void SpawnGroundReinforcementWave(Ped me, Ped partner, int pedHash, DateTime now)
        {
            if (_activeSpec == null) return;
            _lastGroundWaveAt = now;

            FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(_activeSpec.Faction);
            int spawnCount = Math.Min(2, PartnerMissionDirectorPolicy.HardMaxDirectorPeds - CountLiveDirectorGroundPeds());
            if (spawnCount <= 0) return;

            // Pick a reachable flanking point 28m-46m from Partner with safe vertical elevation (never stranded on cliffs)
            Vector3 anchor = partner.Position;
            Vector3 safePos = Vector3.Zero;
            bool foundSafe = false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                float angle = (float)(NextRng(360) * Math.PI / 180.0);
                float dist = 28f + NextRng(18);
                Vector3 candidate = new Vector3(
                    anchor.X + (float)Math.Cos(angle) * dist,
                    anchor.Y + (float)Math.Sin(angle) * dist,
                    anchor.Z + 1.0f);
                if (candidate.DistanceTo(me.Position) < 22f)
                {
                    candidate = new Vector3(
                        anchor.X - (float)Math.Cos(angle) * dist,
                        anchor.Y - (float)Math.Sin(angle) * dist,
                        anchor.Z + 1.0f);
                }
                Vector3 resolved = ResolveSafeGroundPos(candidate, anchor.Z);
                if (PartnerMissionDirectorPolicy.IsSpawnElevationSafe(resolved.Z, anchor.Z))
                {
                    safePos = resolved;
                    foundSafe = true;
                    break;
                }
            }
            if (!foundSafe) return;

            for (int i = 0; i < spawnCount; i++)
            {
                try
                {
                    Vector3 pos = safePos + new Vector3((i - 0.5f) * 2.0f, (i % 2) * 1.4f, 0.2f);
                    Ped p = Ped.Create(new Model(pedHash), pos, (float)NextRng(360));
                    if (p == null || !p.Exists()) continue;

                    int wep = loadout.WeaponHashes[NextRng(loadout.WeaponHashes.Length)];
                    ConfigureDirectorPed(p, wep, partner, isAirCrew: false, assignedVeh: null, isPursuitDriver: false);
                }
                catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.SpawnGroundPed", ex); }
            }
        }

        private void SpawnPursuitCarWave(Ped me, Ped partner, int pedHash, int vehHash, DateTime now, Action<string> sendRelayPacket)
        {
            if (_activeSpec == null || vehHash == 0) return;
            _lastPursuitWaveAt = now;

            try
            {
                Vector3 anchor = partner.Position;
                Vector3 backDir = -partner.ForwardVector;
                if (backDir.LengthSquared() < 0.01f) backDir = new Vector3(1f, 0f, 0f);
                backDir.Normalize();
                Vector3 probe = anchor + backDir * (58f + NextRng(22));

                if (!TryFindRoadNodeNear(probe, anchor, me.Position, out Vector3 roadPos, out float roadHeading))
                    return;

                Vehicle v = Vehicle.Create(new Model(vehHash), roadPos, roadHeading);
                if (v == null || !v.Exists()) return;

                v.IsEngineRunning = true;
                v.Health = 850;
                FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(_activeSpec.Faction);

                Blip vb = v.AddBlip();
                if (vb != null && vb.Exists())
                {
                    vb.Sprite = BlipSprite.PersonalVehicleCar;
                    vb.Color = BlipColor.Red;
                    vb.Scale = 0.72f;
                    vb.Name = loadout.DisplayName + " Pursuit";
                }
                _directorVehs.Add(new TrackedDirectorVeh { Vehicle = v, Blip = vb, IsPursuitCar = true });

                Ped driver = Ped.Create(new Model(pedHash), roadPos + new Vector3(0f, 0f, 1.5f), roadHeading);
                if (driver != null && driver.Exists())
                {
                    Function.Call(Hash.SET_PED_INTO_VEHICLE, driver.Handle, v.Handle, -1);
                    ConfigureDirectorPed(driver, loadout.DriveByWeaponHash, partner, isAirCrew: false, assignedVeh: v, isPursuitDriver: true);
                    AssignPursuitChaseTask(driver, partner);
                }

                if (v.PassengerCapacity >= 1)
                {
                    Ped shooter = Ped.Create(new Model(pedHash), roadPos + new Vector3(1f, 0f, 1.5f), roadHeading);
                    if (shooter != null && shooter.Exists())
                    {
                        Function.Call(Hash.SET_PED_INTO_VEHICLE, shooter.Handle, v.Handle, 0);
                        ConfigureDirectorPed(shooter, loadout.DriveByWeaponHash, partner, isAirCrew: false, assignedVeh: v, isPursuitDriver: false);
                        Function.Call(Hash.TASK_COMBAT_PED, shooter.Handle, partner.Handle, 0, 16);
                    }
                }

                sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodePursuitAlertPacket(_activeSpec.Faction));
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.SpawnPursuitCarWave", ex); }
        }

        private static void AssignPursuitChaseTask(Ped driver, Ped target)
        {
            if (driver == null || !driver.Exists() || target == null || !target.Exists()) return;
            try
            {
                Function.Call(Hash.TASK_VEHICLE_CHASE, driver.Handle, target.Handle);
                Function.Call(Hash.SET_TASK_VEHICLE_CHASE_BEHAVIOR_FLAG, driver.Handle, 1, true);
                Function.Call(Hash.SET_TASK_VEHICLE_CHASE_IDEAL_PURSUIT_DISTANCE, driver.Handle, 12f);
                Function.Call(Hash.SET_DRIVE_TASK_MAX_CRUISE_SPEED, driver.Handle, 42f);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.AssignPursuitChaseTask", ex); }
        }

        private static bool TryFindRoadNodeNear(Vector3 probe, Vector3 partnerPos, Vector3 hostPos, out Vector3 nodePos, out float heading)
        {
            nodePos = Vector3.Zero;
            heading = 0f;
            try
            {
                OutputArgument outPos = new OutputArgument();
                OutputArgument outHdg = new OutputArgument();
                if (!Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING,
                    probe.X, probe.Y, probe.Z, outPos, outHdg, 1, 3.0f, 0))
                    return false;
                Vector3 pos = outPos.GetResult<Vector3>();
                float hdg = outHdg.GetResult<float>();
                if (pos.LengthSquared() < 1f) return false;
                if (!PartnerMissionDirectorPolicy.IsSpawnElevationSafe(pos.Z, partnerPos.Z)) return false;
                if (pos.DistanceTo(partnerPos) < 32f || pos.DistanceTo(hostPos) < 28f) return false;
                nodePos = pos;
                heading = hdg;
                return true;
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerMissionDirector.TryFindRoadNodeNear", ex);
                return false;
            }
        }

        private void SpawnAerialEscortWave(Ped me, Ped partner, int pedHash, int vehHash, DateTime now)
        {
            if (_activeSpec == null) return;
            _lastAirWaveAt = now;

            try
            {
                Vector3 center = partner.Position.DistanceTo(me.Position) < 180f ? partner.Position : me.Position;
                float angle = (float)(NextRng(360) * Math.PI / 180.0);
                Vector3 spawnPos = new Vector3(
                    center.X + (float)Math.Cos(angle) * 135f,
                    center.Y + (float)Math.Sin(angle) * 135f,
                    Math.Max(center.Z + 22f, 90f));

                Vehicle v = Vehicle.Create(new Model(vehHash), spawnPos, (float)NextRng(360));
                if (v == null || !v.Exists()) return;

                v.IsEngineRunning = true;
                Function.Call(Hash.SET_HELI_BLADES_FULL_SPEED, v.Handle);
                v.Health = 900;

                Blip vb = v.AddBlip();
                if (vb != null && vb.Exists())
                {
                    vb.Sprite = BlipSprite.Helicopter;
                    vb.Color = BlipColor.Red;
                    vb.Scale = 0.72f;
                    vb.Name = "Co-op Aerial Escort";
                }
                _directorVehs.Add(new TrackedDirectorVeh { Vehicle = v, Blip = vb });

                FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(_activeSpec.Faction);
                int wep = loadout.WeaponHashes[0];

                Ped pilot = Ped.Create(new Model(pedHash), spawnPos + new Vector3(0, 0, 2f), 0f);
                if (pilot != null && pilot.Exists())
                {
                    Function.Call(Hash.SET_PED_INTO_VEHICLE, pilot.Handle, v.Handle, -1);
                    ConfigureDirectorPed(pilot, wep, partner, isAirCrew: true, assignedVeh: v, isPursuitDriver: false);
                    // Engage Partner first so Partner gets the dogfight without unfairly insta-shredding Host's Cropduster
                    Function.Call(Hash.TASK_COMBAT_PED, pilot.Handle, partner.Handle, 0, 16);
                }

                if (v.PassengerCapacity >= 1)
                {
                    Ped gunner = Ped.Create(new Model(pedHash), spawnPos + new Vector3(1, 0, 2f), 0f);
                    if (gunner != null && gunner.Exists())
                    {
                        Function.Call(Hash.SET_PED_INTO_VEHICLE, gunner.Handle, v.Handle, 0);
                        ConfigureDirectorPed(gunner, wep, partner, isAirCrew: true, assignedVeh: v, isPursuitDriver: false);
                        Function.Call(Hash.TASK_COMBAT_PED, gunner.Handle, partner.Handle, 0, 16);
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.SpawnAerialEscortWave", ex); }
        }

        private void ConfigureDirectorPed(Ped p, int weaponHash, Ped primaryTarget, bool isAirCrew, Vehicle assignedVeh, bool isPursuitDriver)
        {
            p.RelationshipGroup = _hostileGroup;
            Function.Call(Hash.GIVE_WEAPON_TO_PED, p.Handle, weaponHash, 240, false, true);
            Function.Call(Hash.SET_PED_ACCURACY, p.Handle, isAirCrew ? 24 : 36);
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, p.Handle, 2, true);  // BF_CanDoDrivebys
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, p.Handle, 3, true);  // BF_CanLeaveVehicle
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, p.Handle, 5, true);  // BF_CanFightArmedPedsWhenNotArmed
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, p.Handle, 46, true); // BF_AlwaysFight
            Function.Call(Hash.SET_PED_COMBAT_MOVEMENT, p.Handle, 2);          // WillAdvance (actively pushes toward Partner)
            Function.Call(Hash.SET_PED_COMBAT_RANGE, p.Handle, 2);             // Far
            Function.Call(Hash.SET_PED_SEEING_RANGE, p.Handle, 160f);
            Function.Call(Hash.SET_PED_HEARING_RANGE, p.Handle, 160f);
            Function.Call(Hash.SET_PED_ALERTNESS, p.Handle, 3);
            Function.Call(Hash.SET_PED_TARGET_LOSS_RESPONSE, p.Handle, 1);     // NeverLoseTarget
            Function.Call(Hash.SET_PED_FLEE_ATTRIBUTES, p.Handle, 0, false);
            p.Armor = _intensity == DirectorIntensity.Heavy ? 60 : 25;

            Blip b = null;
            if (!isAirCrew && assignedVeh == null)
            {
                b = p.AddBlip();
                if (b != null && b.Exists())
                {
                    b.Color = BlipColor.Red;
                    b.Scale = 0.62f;
                    b.Name = "Co-op Reinforcement";
                }
            }

            if (!isPursuitDriver && primaryTarget != null && primaryTarget.Exists())
            {
                Function.Call(Hash.TASK_COMBAT_PED, p.Handle, primaryTarget.Handle, 0, 16);
            }

            _directorPeds.Add(new TrackedDirectorPed
            {
                Ped = p,
                Blip = b,
                AssignedVehicle = assignedVeh,
                IsAirCrew = isAirCrew,
                IsPursuitDriver = isPursuitDriver,
                LastTaskRefreshAt = DateTime.UtcNow
            });
        }

        private void MaintainAndCleanupTrackedEntities(Ped me, List<Ped> partners, bool missionActive, bool inCutscene, DateTime now)
        {
            for (int i = _directorPeds.Count - 1; i >= 0; i--)
            {
                TrackedDirectorPed tp = _directorPeds[i];
                if (tp.Ped == null || !tp.Ped.Exists())
                {
                    RemoveBlipSafe(tp.Blip);
                    _directorPeds.RemoveAt(i);
                    continue;
                }

                bool dead = tp.Ped.IsDead;
                if (dead)
                {
                    if (tp.DeadSince == DateTime.MinValue) tp.DeadSince = now;
                    RemoveBlipSafe(tp.Blip);
                    tp.Blip = null;
                    if (!tp.KillRewarded && _activeSpec != null)
                    {
                        tp.KillRewarded = true;
                        int bonus = PartnerMissionDirectorPolicy.ComputeKillBonusCash(_activeSpec.Faction, tp.IsAirCrew);
                        Notification.PostTicker("~g~Co-op Director:~w~ Reinforcement eliminated (~g~+$" + bonus + "~w~)", false);
                    }
                }

                float minDist = MinDistToPlayers(tp.Ped.Position, me, partners);
                double deadSec = tp.DeadSince == DateTime.MinValue ? 0.0 : (now - tp.DeadSince).TotalSeconds;
                if (PartnerMissionDirectorPolicy.ShouldCleanupDirectorEntity(missionActive, inCutscene, minDist, dead, deadSec))
                {
                    RemoveBlipSafe(tp.Blip);
                    DeleteEntitySafe(tp.Ped);
                    _directorPeds.RemoveAt(i);
                    continue;
                }

                // Periodically refresh combat/chase orders so spawned enemies actively pursue Partner instead of standing idle
                if (!dead && !inCutscene && partners.Count > 0 && (now - tp.LastTaskRefreshAt).TotalSeconds >= 2.5)
                {
                    tp.LastTaskRefreshAt = now;
                    Ped target = FindNearestPartner(tp.Ped.Position, partners, out float distToPartner);
                    if (target != null && target.Exists())
                    {
                        try
                        {
                            if (tp.IsPursuitDriver && tp.Ped.IsInVehicle() && tp.AssignedVehicle != null && tp.AssignedVehicle.Exists() &&
                                (target.IsInVehicle() || distToPartner > 24f))
                            {
                                AssignPursuitChaseTask(tp.Ped, target);
                            }
                            else if (!tp.Ped.IsInCombat)
                            {
                                Function.Call(Hash.TASK_COMBAT_PED, tp.Ped.Handle, target.Handle, 0, 16);
                            }
                        }
                        catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.RefreshCombat", ex); }
                    }
                }
            }

            for (int i = _directorVehs.Count - 1; i >= 0; i--)
            {
                TrackedDirectorVeh tv = _directorVehs[i];
                if (tv.Vehicle == null || !tv.Vehicle.Exists())
                {
                    RemoveBlipSafe(tv.Blip);
                    _directorVehs.RemoveAt(i);
                    continue;
                }

                bool dead = tv.Vehicle.IsDead;
                if (dead)
                {
                    if (tv.DeadSince == DateTime.MinValue) tv.DeadSince = now;
                    RemoveBlipSafe(tv.Blip);
                    tv.Blip = null;
                }

                float minDist = MinDistToPlayers(tv.Vehicle.Position, me, partners);
                double deadSec = tv.DeadSince == DateTime.MinValue ? 0.0 : (now - tv.DeadSince).TotalSeconds;
                if (PartnerMissionDirectorPolicy.ShouldCleanupDirectorEntity(missionActive, inCutscene, minDist, dead, deadSec))
                {
                    RemoveBlipSafe(tv.Blip);
                    DeleteEntitySafe(tv.Vehicle);
                    _directorVehs.RemoveAt(i);
                }
            }
        }

        private void CleanupAllEntities()
        {
            for (int i = _directorPeds.Count - 1; i >= 0; i--)
            {
                RemoveBlipSafe(_directorPeds[i].Blip);
                DeleteEntitySafe(_directorPeds[i].Ped);
            }
            _directorPeds.Clear();

            for (int i = _directorVehs.Count - 1; i >= 0; i--)
            {
                RemoveBlipSafe(_directorVehs[i].Blip);
                DeleteEntitySafe(_directorVehs[i].Vehicle);
            }
            _directorVehs.Clear();
        }

        private void EnsureHostileRelationshipGroup(Ped me, RelationshipGroup buddyGroup)
        {
            try
            {
                if (!_hostileGroupReady)
                {
                    _hostileGroup = World.AddRelationshipGroup("GRANDCOOP_DIR_HOSTILE");
                    _hostileGroupReady = true;
                }
                int dirHash = _hostileGroup.Hash;
                int myHash = me.RelationshipGroup.Hash;
                int budHash = buddyGroup.Hash;
                Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, dirHash, myHash);
                Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, myHash, dirHash);
                Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, dirHash, budHash);
                Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, budHash, dirHash);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.EnsureHostileGroup", ex); }
        }

        private int CountExistingMissionHostiles(Ped me, List<Ped> partners)
        {
            int count = 0;
            try
            {
                Ped[] near = World.GetNearbyPeds(me.Position, 115f);
                if (near == null) return 0;
                for (int i = 0; i < near.Length; i++)
                {
                    Ped p = near[i];
                    if (p == null || !p.Exists() || p.IsDead || p.Handle == me.Handle) continue;
                    if (IsDirectorPedHandle(p.Handle) || IsAnyPartnerHandle(p.Handle, partners)) continue;
                    if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle)) continue;
                    int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                    if (rel >= 4 || p.IsInCombat) count++;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.CountExistingMissionHostiles", ex); }
            return count;
        }

        private int CountLiveDirectorGroundPeds()
        {
            int n = 0;
            for (int i = 0; i < _directorPeds.Count; i++)
            {
                TrackedDirectorPed tp = _directorPeds[i];
                if (!tp.IsAirCrew && tp.Ped != null && tp.Ped.Exists() && !tp.Ped.IsDead) n++;
            }
            return n;
        }

        private int CountLiveDirectorVehicles(bool pursuitOnly, bool airOnly)
        {
            int n = 0;
            for (int i = 0; i < _directorVehs.Count; i++)
            {
                TrackedDirectorVeh tv = _directorVehs[i];
                Vehicle v = tv.Vehicle;
                if (v == null || !v.Exists() || v.IsDead) continue;
                if (pursuitOnly && !tv.IsPursuitCar) continue;
                if (airOnly && tv.IsPursuitCar) continue;
                n++;
            }
            return n;
        }

        private static bool IsInGroundVehicle(Ped p)
        {
            if (p == null || !p.Exists() || !p.IsInVehicle()) return false;
            Vehicle v = p.CurrentVehicle;
            if (v == null || !v.Exists()) return false;
            return !v.IsPlane && !v.IsHelicopter && !v.IsBoat && !v.IsSubmarine;
        }

        private bool IsDirectorPedHandle(int handle)
        {
            for (int i = 0; i < _directorPeds.Count; i++)
            {
                if (_directorPeds[i].Ped != null && _directorPeds[i].Ped.Handle == handle) return true;
            }
            return false;
        }

        private static bool IsAnyPartnerHandle(int handle, List<Ped> partners)
        {
            for (int i = 0; i < partners.Count; i++)
            {
                if (partners[i].Handle == handle) return true;
            }
            return false;
        }

        private static List<Ped> CollectConnectedPartners(Func<int, Ped> getRemotePlayerPed, out int totalPlayers)
        {
            var list = new List<Ped>(4);
            totalPlayers = 1;
            if (getRemotePlayerPed == null) return list;
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players == null) return list;
                totalPlayers = Math.Max(1, players.Count);
                foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                {
                    if (kv.Key == API.LocalPlayerID) continue;
                    Ped rp = getRemotePlayerPed(kv.Key);
                    if (rp != null && rp.Exists() && !rp.IsDead) list.Add(rp);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.CollectConnectedPartners", ex); }
            return list;
        }

        private static Ped FindNearestPartner(Vector3 origin, List<Ped> partners, out float bestDist)
        {
            Ped best = null;
            bestDist = float.MaxValue;
            for (int i = 0; i < partners.Count; i++)
            {
                float d = partners[i].Position.DistanceTo(origin);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = partners[i];
                }
            }
            return best;
        }

        private static float MinDistToPlayers(Vector3 pos, Ped me, List<Ped> partners)
        {
            float best = pos.DistanceTo(me.Position);
            for (int i = 0; i < partners.Count; i++)
            {
                float d = pos.DistanceTo(partners[i].Position);
                if (d < best) best = d;
            }
            return best;
        }

        private static Vector3 ResolveSafeGroundPos(Vector3 candidate, float fallbackZ)
        {
            try
            {
                OutputArgument safeOut = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_SAFE_COORD_FOR_PED, candidate.X, candidate.Y, candidate.Z, true, safeOut, 16))
                {
                    Vector3 s = safeOut.GetResult<Vector3>();
                    if (s.LengthSquared() > 1f) return s;
                }
                float gz = World.GetGroundHeight(new Vector2(candidate.X, candidate.Y));
                if (gz > -50f && Math.Abs(gz - fallbackZ) < 40f)
                {
                    return new Vector3(candidate.X, candidate.Y, gz + 0.3f);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.ResolveSafeGroundPos", ex); }
            return candidate;
        }

        private static void RemoveBlipSafe(Blip b)
        {
            try { if (b != null && b.Exists()) b.Delete(); }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.RemoveBlipSafe", ex); }
        }

        private static void DeleteEntitySafe(Entity e)
        {
            try
            {
                if (e == null || !e.Exists()) return;
                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, e.Handle, false, true);
                e.Delete();
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.DeleteEntitySafe", ex); }
        }

        private int NextRng(int maxExclusive)
        {
            if (maxExclusive <= 1) return 0;
            _spawnRngSeed = unchecked(_spawnRngSeed * 1103515245 + 12345);
            return ((_spawnRngSeed >> 16) & 0x7FFF) % maxExclusive;
        }
    }
}
