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
            Aerial = 3,
            Wildlife = 4,
            PatrolBoat = 5
        }

        private sealed class TrackedDirectorPed
        {
            public Ped Ped;
            public Blip Blip;
            public Vehicle AssignedVehicle;
            public bool IsAirCrew;
            public bool IsBoatCrew;
            public bool IsPursuitDriver;
            public bool IsWildlife;
            public string WildlifeTag;
            public DateTime LastTaskRefreshAt = DateTime.MinValue;
            public DateTime DeadSince = DateTime.MinValue;
            public bool KillRewarded;
        }

        private sealed class TrackedDirectorVeh
        {
            public Vehicle Vehicle;
            public Blip Blip;
            public bool IsPursuitCar;
            public bool IsPatrolBoat;
            public DateTime DeadSince = DateTime.MinValue;
        }

        private readonly List<TrackedDirectorPed> _directorPeds = new List<TrackedDirectorPed>();
        private readonly List<TrackedDirectorVeh> _directorVehs = new List<TrackedDirectorVeh>();
        private readonly Dictionary<int, int> _prologueGuardLastHp = new Dictionary<int, int>();
        private readonly PartnerMiniObjectives _miniObjectives = new PartnerMiniObjectives();

        private PartnerMissionSpec _activeSpec;
        private string _lastBroadcastScript = "";
        private DirectorIntensity _intensity = DirectorIntensity.Normal;
        private RelationshipGroup _hostileGroup;
        private bool _hostileGroupReady;

        private bool _partnerBannerPending;
        private DateTime _partnerBannerUntil = DateTime.MinValue;
        private DateTime _partnerSpecReceivedAt = DateTime.MinValue;

        private DateTime _lastMissionScanAt = DateTime.MinValue;
        private DateTime _lastRoleHeartbeatAt = DateTime.MinValue;
        private DateTime _lastDirectorTickAt = DateTime.MinValue;
        private DateTime _lastGroundWaveAt = DateTime.MinValue;
        private DateTime _lastPursuitWaveAt = DateTime.MinValue;
        private DateTime _lastBoatWaveAt = DateTime.MinValue;
        private DateTime _lastAirWaveAt = DateTime.MinValue;
        private DateTime _lastPrologueAssistAt = DateTime.MinValue;
        private DateTime _pendingModelRequestedAt = DateTime.MinValue;
        private int _pendingPedModel;
        private int _pendingVehModel;
        private PendingWaveKind _pendingWaveKind = PendingWaveKind.None;
        private int _spawnRngSeed = 1337;
        private int _hostObjectiveDone;
        private int _hostObjectiveTarget;
        private bool _hostObjectiveCompleteRewarded;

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

        public string PartnerProgressSummary => _miniObjectives.PartnerProgressSummary;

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
            _miniObjectives.Reset();
            _activeSpec = null;
            _lastBroadcastScript = "";
            _lastRoleHeartbeatAt = _lastMissionScanAt = _lastDirectorTickAt = DateTime.MinValue;
            _lastGroundWaveAt = _lastPursuitWaveAt = _lastBoatWaveAt = _lastAirWaveAt = _lastPrologueAssistAt = DateTime.MinValue;
            _partnerBannerPending = false;
            _partnerBannerUntil = DateTime.MinValue;
            _partnerSpecReceivedAt = DateTime.MinValue;
            _hostObjectiveDone = 0;
            _hostObjectiveTarget = 0;
            _hostObjectiveCompleteRewarded = false;
            _prologueGuardLastHp.Clear();
            ClearPendingWave();
        }

        public void HandleRelayPacket(string dict, string clip, bool fromHost)
        {
            if (!fromHost) return;

            if (_miniObjectives.HandlePartnerPacket(dict, clip, _activeSpec))
                return;

            if (PartnerMissionCatalog.TryDecodePursuitAlertPacket(dict, clip, out EnemyFaction pursuitFaction))
            {
                FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(pursuitFaction);
                PartnerMissionBannerUi.ShowHelpToast("~r~" + loadout.DisplayName + " Pursuit:~w~ Enemy car closing in on your tail!", 5000);
                PartnerMissionBannerUi.PlayChime();
                return;
            }

            if (PartnerMissionCatalog.TryDecodeHuntAlertPacket(dict, clip, out string animalTag))
            {
                string animalName = string.Equals(animalTag, "coyote", StringComparison.OrdinalIgnoreCase) ? "coyote" : "trophy elk";
                PartnerMissionBannerUi.ShowHelpToast("~y~Co-op Hunt:~w~ Your " + animalName + " has been spotted nearby (red blip)!", 5500);
                PartnerMissionBannerUi.PlayChime();
                return;
            }

            if (!PartnerMissionCatalog.TryDecodeRolePacket(dict, clip, out string scriptName)) return;

            if (string.IsNullOrEmpty(scriptName))
            {
                _activeSpec = null;
                _partnerBannerPending = false;
                _partnerBannerUntil = DateTime.MinValue;
                _miniObjectives.ClearPartnerState();
                return;
            }

            if (PartnerMissionCatalog.TryGetByScriptName(scriptName, out PartnerMissionSpec spec))
            {
                bool changed = _activeSpec == null || !string.Equals(_activeSpec.ScriptName, spec.ScriptName, StringComparison.OrdinalIgnoreCase);
                _activeSpec = spec;
                _partnerSpecReceivedAt = DateTime.UtcNow;
                if (changed)
                {
                    _miniObjectives.ClearPartnerState();
                    _partnerBannerPending = true;
                    _partnerBannerUntil = DateTime.MinValue;
                }
            }
            else
            {
                _activeSpec = null;
                _partnerBannerPending = false;
                _partnerBannerUntil = DateTime.MinValue;
                _partnerSpecReceivedAt = DateTime.MinValue;
                _miniObjectives.ClearPartnerState();
            }
        }

        public void TickPartner(bool hostMissionActive, DateTime now, bool inCutscene, bool menuOpen)
        {
            if (!hostMissionActive && _activeSpec != null)
            {
                double sinceSpec = _partnerSpecReceivedAt == DateTime.MinValue
                    ? PartnerMissionDirectorPolicy.PartnerSpecClearGraceSeconds
                    : (now - _partnerSpecReceivedAt).TotalSeconds;
                if (PartnerMissionDirectorPolicy.ShouldClearPartnerSpecWhenHostIdle(hostMissionActive, sinceSpec))
                {
                    _activeSpec = null;
                    _partnerBannerPending = false;
                    _partnerBannerUntil = DateTime.MinValue;
                    _partnerSpecReceivedAt = DateTime.MinValue;
                    _miniObjectives.ClearPartnerState();
                    return;
                }
            }
            if (_activeSpec == null || inCutscene || menuOpen) return;
            if (Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT)) return;

            _miniObjectives.DrawPartnerStashBeacon(inCutscene, menuOpen);

            if (_partnerBannerPending)
            {
                _partnerBannerPending = false;
                _partnerBannerUntil = now.AddSeconds(8.5);
                PartnerMissionBannerUi.PlayChime();
                string f8Hint = _activeSpec.PreferredWingmanVehicleHash != 0
                    ? " (~y~F8~w~: " + PartnerMissionCatalog.GetWingmanVehicleShortName(_activeSpec.PreferredWingmanVehicleHash) + ")"
                    : "";
                PartnerMissionBannerUi.ShowHelpToast("~b~CO-OP JOB — " + _activeSpec.PartnerRole + ":~w~ " + _activeSpec.PartnerBrief + f8Hint, 7500);
            }

            if (now < _partnerBannerUntil)
            {
                PartnerMissionBannerUi.DrawPartnerJobBanner(_activeSpec);
            }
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
                PartnerMissionSpec detected = missionActive ? PartnerDirectorSpawnHelpers.DetectActiveStoryMission() : null;
                string newScript = detected != null ? detected.ScriptName : "";

                if (!string.Equals(newScript, _lastBroadcastScript, StringComparison.OrdinalIgnoreCase))
                {
                    CleanupAllEntities();
                    _miniObjectives.Reset();
                    _prologueGuardLastHp.Clear();
                    _activeSpec = detected;
                    _lastBroadcastScript = newScript;
                    _lastRoleHeartbeatAt = now;
                    _hostObjectiveDone = 0;
                    _hostObjectiveTarget = detected != null
                        ? PartnerMissionDirectorPolicy.ComputeObjectiveTargetCount(detected.ScalingMode, detected.StashTargetCount)
                        : 0;
                    _hostObjectiveCompleteRewarded = false;
                    sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodeRolePacket(newScript));
                    if (detected != null)
                    {
                        if (detected.ScalingMode != DirectorScalingMode.BonusStash && _hostObjectiveTarget > 0)
                        {
                            sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodeProgressPacket(
                                0, _hostObjectiveTarget, GetObjectiveUnitTag(detected)));
                        }
                        GameApi.Ticker(
                            "~b~Co-op Director:~w~ " + detected.MissionName + " — Partner Role: ~g~" + detected.PartnerRole,
                            false);
                    }
                }
                else if (detected != null && !string.IsNullOrEmpty(newScript) &&
                         (now - _lastRoleHeartbeatAt).TotalSeconds >= PartnerMissionDirectorPolicy.RoleHeartbeatSeconds)
                {
                    // Heartbeat active role & progress so Partners who missed the initial packet or raced HostState always see their job
                    _lastRoleHeartbeatAt = now;
                    sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodeRolePacket(newScript));
                    if (detected.ScalingMode != DirectorScalingMode.BonusStash && _hostObjectiveTarget > 0)
                    {
                        sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodeProgressPacket(
                            _hostObjectiveDone, _hostObjectiveTarget, GetObjectiveUnitTag(detected)));
                    }
                }
            }

            // 2. Prologue hostage-rescue assist (runs fast at 150ms when Prologue is active)
            if (missionActive && !inCutscene && _activeSpec != null && _activeSpec.AllowsHostagePartnerKill &&
                (now - _lastPrologueAssistAt).TotalMilliseconds >= 150.0)
            {
                _lastPrologueAssistAt = now;
                PartnerDirectorSpawnHelpers.TickPrologueHostageRescue(me, _prologueGuardLastHp, getRemotePlayerPed);
            }

            // 3. Throttled wave & cleanup tick (500ms)
            if ((now - _lastDirectorTickAt).TotalMilliseconds < 500.0) return;
            _lastDirectorTickAt = now;

            if (!missionActive || _activeSpec == null || _intensity == DirectorIntensity.Off)
            {
                if (_directorPeds.Count > 0 || _directorVehs.Count > 0) CleanupAllEntities();
                _miniObjectives.Reset();
                ClearPendingWave();
                return;
            }

            List<Ped> partners = PartnerDirectorSpawnHelpers.CollectConnectedPartners(getRemotePlayerPed, out int totalPlayers);
            MaintainAndCleanupTrackedEntities(me, partners, missionActive, inCutscene, now, sendRelayPacket);

            if (partners.Count == 0 || inCutscene || inSwitchOrFade)
            {
                ClearPendingWave();
                return;
            }

            Ped primaryPartner = PartnerDirectorSpawnHelpers.FindNearestPartner(me.Position, partners, out float partnerDist);
            if (primaryPartner == null) return;

            if (_activeSpec.ScalingMode == DirectorScalingMode.BonusStash)
            {
                _miniObjectives.TickHostStash(_activeSpec, me, primaryPartner, now, inCutscene || inSwitchOrFade, sendRelayPacket, NextRng);
                return;
            }

            EnsureHostileRelationshipGroup(me, buddyGroup);

            // 4. Complete pending non-blocking model spawn if ready
            if (_pendingPedModel != 0)
            {
                TryCompletePendingWave(me, primaryPartner, now, sendRelayPacket);
                return;
            }

            // 5. Evaluate phase-aware aerial, wildlife, patrol boat, pursuit car, or ground wave
            EvaluateAndRequestWave(me, primaryPartner, partners, totalPlayers, partnerDist, missionActive, inCutscene || inSwitchOrFade, now);
        }

        private void EvaluateAndRequestWave(
            Ped me,
            Ped primaryPartner,
            List<Ped> partners,
            int totalPlayers,
            float partnerDist,
            bool missionActive,
            bool inCutsceneOrSwitch,
            DateTime now)
        {
            if (_hostObjectiveCompleteRewarded) return;
            bool hostAirborne = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle) > 45f &&
                                me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists() &&
                                (me.CurrentVehicle.IsPlane || me.CurrentVehicle.IsHelicopter);

            int pedPoolUsed = World.GetAllPeds().Length;
            int vehPoolUsed = World.GetAllVehicles().Length;
            EnemyFaction activeFaction = ResolveEffectiveFaction(_activeSpec);

            int desiredAir = PartnerMissionDirectorPolicy.ComputeDesiredEscortAircraft(
                _activeSpec.ScalingMode, _intensity, totalPlayers, hostAirborne);
            if (desiredAir > CountLiveDirectorVehicles(pursuitOnly: false, boatOnly: false, airOnly: true))
            {
                double sinceAir = (now - _lastAirWaveAt).TotalSeconds;
                if (PartnerMissionDirectorPolicy.CanSpawnWave(
                    missionActive, inCutsceneOrSwitch, partnerDist, pedPoolUsed, vehPoolUsed, sinceAir, isAerialWave: true))
                {
                    FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(activeFaction);
                    RequestWaveModels(loadout.PedModelHashes[0], loadout.EscortAircraftHash, PendingWaveKind.Aerial, now);
                }
                return;
            }

            if (_activeSpec.ScalingMode == DirectorScalingMode.WildlifeHunt && !hostAirborne)
            {
                int desiredWild = PartnerMissionDirectorPolicy.ComputeDesiredWildlifeTargets(
                    _activeSpec.ScalingMode, _intensity, totalPlayers);
                if (desiredWild > CountLiveWildlifePeds())
                {
                    double sinceWild = (now - _lastGroundWaveAt).TotalSeconds;
                    if (PartnerMissionDirectorPolicy.CanSpawnWave(
                        missionActive, inCutsceneOrSwitch, partnerDist, pedPoolUsed, vehPoolUsed, sinceWild, isAerialWave: false) ||
                        (_lastGroundWaveAt == DateTime.MinValue && pedPoolUsed < PartnerMissionDirectorPolicy.MaxSafePedPoolUsed))
                    {
                        int wildHash = PartnerMissionDirectorPolicy.GetWildlifeModelForScript(_activeSpec.ScriptName, out _, out _);
                        RequestWaveModels(wildHash, 0, PendingWaveKind.Wildlife, now);
                    }
                }
                return;
            }

            if (_activeSpec.ScalingMode == DirectorScalingMode.AerialEscort || hostAirborne) return;

            int existingHostiles = CountExistingMissionHostiles(me, partners);
            bool anyBoat = PartnerDirectorSpawnHelpers.IsInWatercraft(me) || PartnerDirectorSpawnHelpers.IsInWatercraft(primaryPartner);
            if (anyBoat)
            {
                int desiredBoats = PartnerMissionDirectorPolicy.ComputeDesiredPatrolBoats(
                    _activeSpec.ScalingMode, _intensity, totalPlayers, anyBoat, existingHostiles, _activeSpec.RequiresCombatToScale);
                if (desiredBoats > CountLiveDirectorVehicles(pursuitOnly: false, boatOnly: true, airOnly: false))
                {
                    double sinceBoat = (now - _lastBoatWaveAt).TotalSeconds;
                    if (PartnerMissionDirectorPolicy.CanSpawnWave(
                        missionActive, inCutsceneOrSwitch, partnerDist, pedPoolUsed, vehPoolUsed, sinceBoat, isAerialWave: true))
                    {
                        FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(activeFaction);
                        int pedHash = loadout.PedModelHashes[NextRng(loadout.PedModelHashes.Length)];
                        RequestWaveModels(pedHash, loadout.PatrolBoatHash, PendingWaveKind.PatrolBoat, now);
                    }
                }
                return;
            }

            bool anyGroundVeh = PartnerDirectorSpawnHelpers.IsInGroundVehicle(me) || PartnerDirectorSpawnHelpers.IsInGroundVehicle(primaryPartner);
            if (anyGroundVeh)
            {
                int desiredPursuit = PartnerMissionDirectorPolicy.ComputeDesiredPursuitVehicles(
                    _activeSpec.ScalingMode, _intensity, totalPlayers, anyGroundVeh, existingHostiles, _activeSpec.RequiresCombatToScale);
                if (desiredPursuit > CountLiveDirectorVehicles(pursuitOnly: true, boatOnly: false, airOnly: false))
                {
                    double sincePursuit = (now - _lastPursuitWaveAt).TotalSeconds;
                    if (PartnerMissionDirectorPolicy.CanSpawnPursuitVehicle(
                        missionActive, inCutsceneOrSwitch, partnerDist, pedPoolUsed, vehPoolUsed, sincePursuit, _intensity))
                    {
                        FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(activeFaction);
                        int pedHash = loadout.PedModelHashes[NextRng(loadout.PedModelHashes.Length)];
                        RequestWaveModels(pedHash, loadout.PursuitVehicleHash, PendingWaveKind.PursuitCar, now);
                    }
                }
                return;
            }

            int desiredGround = PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(
                _activeSpec.ScalingMode, _intensity, totalPlayers, existingHostiles, _activeSpec.RequiresCombatToScale);
            if (desiredGround > CountLiveDirectorGroundPeds())
            {
                double sinceGround = (now - _lastGroundWaveAt).TotalSeconds;
                if (PartnerMissionDirectorPolicy.CanSpawnWave(
                    missionActive, inCutsceneOrSwitch, partnerDist, pedPoolUsed, vehPoolUsed, sinceGround, isAerialWave: false))
                {
                    FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(activeFaction);
                    int modelHash = loadout.PedModelHashes[NextRng(loadout.PedModelHashes.Length)];
                    RequestWaveModels(modelHash, 0, PendingWaveKind.Ground, now);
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
            else if (kind == PendingWaveKind.Wildlife)
            {
                SpawnWildlifeHuntTarget(me, partner, pedHash, now, sendRelayPacket);
            }
            else if (kind == PendingWaveKind.PatrolBoat)
            {
                SpawnPatrolBoatWave(me, partner, pedHash, vehHash, now, sendRelayPacket);
            }
        }

        private void SpawnPatrolBoatWave(Ped me, Ped partner, int pedHash, int vehHash, DateTime now, Action<string> sendRelayPacket)
        {
            if (_activeSpec == null || vehHash == 0) return;
            _lastBoatWaveAt = now;

            try
            {
                if (!PartnerMiniObjectives.TryFindWaterSpawnNear(partner.Position, me.Position, NextRng, out Vector3 waterPos, out float heading))
                    return;

                Vehicle boat = GameApi.CreateVehicle(new Model(vehHash), waterPos, heading);
                if (boat == null || !boat.Exists()) return;

                boat.IsEngineRunning = true;
                boat.Health = 850;
                EnemyFaction activeFaction = ResolveEffectiveFaction(_activeSpec);
                FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(activeFaction);

                Blip vb = boat.AddBlip();
                if (vb != null && vb.Exists())
                {
                    vb.Sprite = BlipSprite.Boat;
                    vb.Color = BlipColor.Red;
                    vb.Scale = 0.72f;
                    vb.Name = loadout.DisplayName + " Gunboat";
                }
                _directorVehs.Add(new TrackedDirectorVeh { Vehicle = boat, Blip = vb, IsPatrolBoat = true });

                Ped driver = GameApi.CreatePed(new Model(pedHash), waterPos + new Vector3(0f, 0f, 1.5f), heading);
                if (driver != null && driver.Exists())
                {
                    Function.Call(Hash.SET_PED_INTO_VEHICLE, driver.Handle, boat.Handle, -1);
                    ConfigureDirectorPed(driver, loadout.DriveByWeaponHash, partner, isAirCrew: false, isBoatCrew: true, assignedVeh: boat, isPursuitDriver: true);
                    PartnerDirectorSpawnHelpers.AssignPursuitChaseTask(driver, partner);
                }

                if (boat.PassengerCapacity >= 1)
                {
                    Ped gunner = GameApi.CreatePed(new Model(pedHash), waterPos + new Vector3(1f, 0f, 1.5f), heading);
                    if (gunner != null && gunner.Exists())
                    {
                        Function.Call(Hash.SET_PED_INTO_VEHICLE, gunner.Handle, boat.Handle, 0);
                        ConfigureDirectorPed(gunner, loadout.DriveByWeaponHash, partner, isAirCrew: false, isBoatCrew: true, assignedVeh: boat, isPursuitDriver: false);
                        Function.Call(Hash.TASK_COMBAT_PED, gunner.Handle, partner.Handle, 0, 16);
                    }
                }

                sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodeBoatAlertPacket(activeFaction));
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.SpawnPatrolBoatWave", ex); }
        }

        private void SpawnWildlifeHuntTarget(Ped me, Ped partner, int pedHash, DateTime now, Action<string> sendRelayPacket)
        {
            if (_activeSpec == null) return;
            _lastGroundWaveAt = now;
            PartnerMissionDirectorPolicy.GetWildlifeModelForScript(_activeSpec.ScriptName, out string animalTag, out string blipName);

            Vector3 anchor = partner.Position;
            Vector3 safePos = Vector3.Zero;
            bool foundSafe = false;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                float angle = (float)(NextRng(360) * Math.PI / 180.0);
                float dist = 38f + NextRng(26);
                Vector3 candidate = new Vector3(
                    anchor.X + (float)Math.Cos(angle) * dist,
                    anchor.Y + (float)Math.Sin(angle) * dist,
                    anchor.Z + 1.5f);
                if (candidate.DistanceTo(me.Position) < 25f) continue;
                Vector3 resolved = PartnerDirectorSpawnHelpers.ResolveSafeGroundPos(candidate, anchor.Z);
                if (PartnerMissionDirectorPolicy.IsSpawnElevationSafe(resolved.Z, anchor.Z))
                {
                    safePos = resolved;
                    foundSafe = true;
                    break;
                }
            }
            if (!foundSafe) return;

            try
            {
                Ped animal = GameApi.CreatePed(new Model(pedHash), safePos + new Vector3(0f, 0f, 0.25f), (float)NextRng(360));
                if (animal == null || !animal.Exists()) return;

                Function.Call(Hash.TASK_WANDER_IN_AREA, animal.Handle, safePos.X, safePos.Y, safePos.Z, 38f, 4f, 8f);
                Blip b = animal.AddBlip();
                if (b != null && b.Exists())
                {
                    b.Color = BlipColor.Red;
                    b.Scale = 0.78f;
                    b.Name = blipName;
                }
                _directorPeds.Add(new TrackedDirectorPed
                {
                    Ped = animal,
                    Blip = b,
                    IsWildlife = true,
                    WildlifeTag = animalTag,
                    LastTaskRefreshAt = now
                });
                sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodeHuntAlertPacket(animalTag));
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.SpawnWildlifeHuntTarget", ex); }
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
                Vector3 resolved = PartnerDirectorSpawnHelpers.ResolveSafeGroundPos(candidate, anchor.Z);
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
                    Ped p = GameApi.CreatePed(new Model(pedHash), pos, (float)NextRng(360));
                    if (p == null || !p.Exists()) continue;

                    int wep = loadout.WeaponHashes[NextRng(loadout.WeaponHashes.Length)];
                    ConfigureDirectorPed(p, wep, partner, isAirCrew: false, isBoatCrew: false, assignedVeh: null, isPursuitDriver: false);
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

                if (!PartnerDirectorSpawnHelpers.TryFindRoadNodeNear(probe, anchor, me.Position, out Vector3 roadPos, out float roadHeading))
                    return;

                Vehicle v = GameApi.CreateVehicle(new Model(vehHash), roadPos, roadHeading);
                if (v == null || !v.Exists()) return;

                v.IsEngineRunning = true;
                v.Health = 850;
                EnemyFaction activeFaction = ResolveEffectiveFaction(_activeSpec);
                FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(activeFaction);

                Blip vb = v.AddBlip();
                if (vb != null && vb.Exists())
                {
                    vb.Sprite = BlipSprite.PersonalVehicleCar;
                    vb.Color = BlipColor.Red;
                    vb.Scale = 0.72f;
                    vb.Name = loadout.DisplayName + " Pursuit";
                }
                _directorVehs.Add(new TrackedDirectorVeh { Vehicle = v, Blip = vb, IsPursuitCar = true });

                Ped driver = GameApi.CreatePed(new Model(pedHash), roadPos + new Vector3(0f, 0f, 1.5f), roadHeading);
                if (driver != null && driver.Exists())
                {
                    Function.Call(Hash.SET_PED_INTO_VEHICLE, driver.Handle, v.Handle, -1);
                    ConfigureDirectorPed(driver, loadout.DriveByWeaponHash, partner, isAirCrew: false, isBoatCrew: false, assignedVeh: v, isPursuitDriver: true);
                    PartnerDirectorSpawnHelpers.AssignPursuitChaseTask(driver, partner);
                }

                if (v.PassengerCapacity >= 1)
                {
                    Ped shooter = GameApi.CreatePed(new Model(pedHash), roadPos + new Vector3(1f, 0f, 1.5f), roadHeading);
                    if (shooter != null && shooter.Exists())
                    {
                        Function.Call(Hash.SET_PED_INTO_VEHICLE, shooter.Handle, v.Handle, 0);
                        ConfigureDirectorPed(shooter, loadout.DriveByWeaponHash, partner, isAirCrew: false, isBoatCrew: false, assignedVeh: v, isPursuitDriver: false);
                        Function.Call(Hash.TASK_COMBAT_PED, shooter.Handle, partner.Handle, 0, 16);
                    }
                }

                sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodePursuitAlertPacket(activeFaction));
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.SpawnPursuitCarWave", ex); }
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

                Vehicle v = GameApi.CreateVehicle(new Model(vehHash), spawnPos, (float)NextRng(360));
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

                FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(ResolveEffectiveFaction(_activeSpec));
                int wep = loadout.WeaponHashes[0];

                Ped pilot = GameApi.CreatePed(new Model(pedHash), spawnPos + new Vector3(0, 0, 2f), 0f);
                if (pilot != null && pilot.Exists())
                {
                    Function.Call(Hash.SET_PED_INTO_VEHICLE, pilot.Handle, v.Handle, -1);
                    ConfigureDirectorPed(pilot, wep, partner, isAirCrew: true, isBoatCrew: false, assignedVeh: v, isPursuitDriver: false);
                    // Engage Partner first so Partner gets the dogfight without unfairly insta-shredding Host's aircraft
                    Function.Call(Hash.TASK_COMBAT_PED, pilot.Handle, partner.Handle, 0, 16);
                }

                if (v.PassengerCapacity >= 1)
                {
                    Ped gunner = GameApi.CreatePed(new Model(pedHash), spawnPos + new Vector3(1, 0, 2f), 0f);
                    if (gunner != null && gunner.Exists())
                    {
                        Function.Call(Hash.SET_PED_INTO_VEHICLE, gunner.Handle, v.Handle, 0);
                        ConfigureDirectorPed(gunner, wep, partner, isAirCrew: true, isBoatCrew: false, assignedVeh: v, isPursuitDriver: false);
                        Function.Call(Hash.TASK_COMBAT_PED, gunner.Handle, partner.Handle, 0, 16);
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.SpawnAerialEscortWave", ex); }
        }

        private void ConfigureDirectorPed(Ped p, int weaponHash, Ped primaryTarget, bool isAirCrew, bool isBoatCrew, Vehicle assignedVeh, bool isPursuitDriver)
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
                IsBoatCrew = isBoatCrew,
                IsPursuitDriver = isPursuitDriver,
                LastTaskRefreshAt = DateTime.UtcNow
            });
        }

        private void MaintainAndCleanupTrackedEntities(
            Ped me,
            List<Ped> partners,
            bool missionActive,
            bool inCutscene,
            DateTime now,
            Action<string> sendRelayPacket)
        {
            for (int i = _directorPeds.Count - 1; i >= 0; i--)
            {
                TrackedDirectorPed tp = _directorPeds[i];
                if (tp.Ped == null || !tp.Ped.Exists())
                {
                    PartnerDirectorSpawnHelpers.RemoveBlipSafe(tp.Blip);
                    _directorPeds.RemoveAt(i);
                    continue;
                }

                bool dead = tp.Ped.IsDead;
                if (dead)
                {
                    if (tp.DeadSince == DateTime.MinValue) tp.DeadSince = now;
                    PartnerDirectorSpawnHelpers.RemoveBlipSafe(tp.Blip);
                    tp.Blip = null;
                    if (!tp.KillRewarded && _activeSpec != null)
                    {
                        tp.KillRewarded = true;
                        EnemyFaction payFaction = tp.IsWildlife ? EnemyFaction.Wildlife : ResolveEffectiveFaction(_activeSpec);
                        int bonus = PartnerMissionDirectorPolicy.ComputeKillBonusCash(payFaction, tp.IsAirCrew);
                        string payTag = tp.IsWildlife
                            ? (string.IsNullOrEmpty(tp.WildlifeTag) ? "elk" : tp.WildlifeTag)
                            : (tp.IsAirCrew ? "air" : (tp.IsBoatCrew ? "boat" : "kill"));
                        string label = tp.IsWildlife
                            ? (string.Equals(payTag, "coyote", StringComparison.OrdinalIgnoreCase) ? "Coyote bagged" : "Trophy elk bagged")
                            : (tp.IsAirCrew ? "Aerial escort downed" : (tp.IsBoatCrew ? "Patrol boat crew down" : "Reinforcement eliminated"));
                        PartnerMiniObjectives.AwardBonusCash(me, bonus, label, payTag, sendRelayPacket);
                        if (_hostObjectiveTarget > 0 && _activeSpec.ScalingMode != DirectorScalingMode.BonusStash)
                        {
                            _hostObjectiveDone++;
                            string unit = GetObjectiveUnitTag(_activeSpec);
                            sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodeProgressPacket(_hostObjectiveDone, _hostObjectiveTarget, unit));
                            if (!_hostObjectiveCompleteRewarded && _hostObjectiveDone >= _hostObjectiveTarget)
                            {
                                _hostObjectiveCompleteRewarded = true;
                                PartnerMiniObjectives.AwardBonusCash(
                                    me,
                                    PartnerMissionDirectorPolicy.StashCompletionBonusCash,
                                    "Co-op Job Target Complete (" + _hostObjectiveDone + "/" + _hostObjectiveTarget + " " + unit + ")",
                                    "job",
                                    sendRelayPacket);
                            }
                        }
                    }
                }

                float minDist = PartnerDirectorSpawnHelpers.MinDistToPlayers(tp.Ped.Position, me, partners);
                double deadSec = tp.DeadSince == DateTime.MinValue ? 0.0 : (now - tp.DeadSince).TotalSeconds;
                if (PartnerMissionDirectorPolicy.ShouldCleanupDirectorEntity(missionActive, inCutscene, minDist, dead, deadSec))
                {
                    PartnerDirectorSpawnHelpers.RemoveBlipSafe(tp.Blip);
                    PartnerDirectorSpawnHelpers.DeleteEntitySafe(tp.Ped);
                    _directorPeds.RemoveAt(i);
                    continue;
                }

                // Periodically refresh combat/chase orders so spawned enemies actively pursue Partner instead of standing idle
                if (!dead && !inCutscene && partners.Count > 0 && (now - tp.LastTaskRefreshAt).TotalSeconds >= 2.5)
                {
                    tp.LastTaskRefreshAt = now;
                    Ped target = PartnerDirectorSpawnHelpers.FindNearestPartner(tp.Ped.Position, partners, out float distToPartner);
                    if (target != null && target.Exists())
                    {
                        try
                        {
                            if (tp.IsWildlife)
                            {
                                if (distToPartner < 18f || Function.Call<bool>(Hash.IS_PED_SHOOTING, target.Handle))
                                {
                                    Function.Call(Hash.TASK_SMART_FLEE_PED, tp.Ped.Handle, target.Handle, 95f, -1, false, false);
                                }
                            }
                            else if (tp.IsPursuitDriver && tp.Ped.IsInVehicle() && tp.AssignedVehicle != null && tp.AssignedVehicle.Exists() &&
                                (target.IsInVehicle() || distToPartner > 24f))
                            {
                                PartnerDirectorSpawnHelpers.AssignPursuitChaseTask(tp.Ped, target);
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
                    PartnerDirectorSpawnHelpers.RemoveBlipSafe(tv.Blip);
                    _directorVehs.RemoveAt(i);
                    continue;
                }

                bool dead = tv.Vehicle.IsDead;
                if (dead)
                {
                    if (tv.DeadSince == DateTime.MinValue) tv.DeadSince = now;
                    PartnerDirectorSpawnHelpers.RemoveBlipSafe(tv.Blip);
                    tv.Blip = null;
                }

                float minDist = PartnerDirectorSpawnHelpers.MinDistToPlayers(tv.Vehicle.Position, me, partners);
                double deadSec = tv.DeadSince == DateTime.MinValue ? 0.0 : (now - tv.DeadSince).TotalSeconds;
                if (PartnerMissionDirectorPolicy.ShouldCleanupDirectorEntity(missionActive, inCutscene, minDist, dead, deadSec))
                {
                    PartnerDirectorSpawnHelpers.RemoveBlipSafe(tv.Blip);
                    PartnerDirectorSpawnHelpers.DeleteEntitySafe(tv.Vehicle);
                    _directorVehs.RemoveAt(i);
                }
            }
        }

        private void CleanupAllEntities()
        {
            for (int i = _directorPeds.Count - 1; i >= 0; i--)
            {
                PartnerDirectorSpawnHelpers.RemoveBlipSafe(_directorPeds[i].Blip);
                PartnerDirectorSpawnHelpers.DeleteEntitySafe(_directorPeds[i].Ped);
            }
            _directorPeds.Clear();

            for (int i = _directorVehs.Count - 1; i >= 0; i--)
            {
                PartnerDirectorSpawnHelpers.RemoveBlipSafe(_directorVehs[i].Blip);
                PartnerDirectorSpawnHelpers.DeleteEntitySafe(_directorVehs[i].Vehicle);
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
                    if (IsDirectorPedHandle(p.Handle) || PartnerDirectorSpawnHelpers.IsAnyPartnerHandle(p.Handle, partners)) continue;
                    if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle)) continue;
                    bool isAlly = RemotePedAnimStabilizer.ProtectedStoryAllyModels.Contains(p.Model.Hash);
                    int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                    if (PartnerMissionDirectorPolicy.IsTrueMissionHostile(isAlly, rel, p.IsInCombat)) count++;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionDirector.CountExistingMissionHostiles", ex); }
            return count;
        }

        private int CountLiveWildlifePeds()
        {
            int n = 0;
            for (int i = 0; i < _directorPeds.Count; i++)
            {
                TrackedDirectorPed tp = _directorPeds[i];
                if (tp.IsWildlife && tp.Ped != null && tp.Ped.Exists() && !tp.Ped.IsDead) n++;
            }
            return n;
        }

        private int CountLiveDirectorGroundPeds()
        {
            int n = 0;
            for (int i = 0; i < _directorPeds.Count; i++)
            {
                TrackedDirectorPed tp = _directorPeds[i];
                if (!tp.IsAirCrew && !tp.IsBoatCrew && !tp.IsWildlife && tp.Ped != null && tp.Ped.Exists() && !tp.Ped.IsDead) n++;
            }
            return n;
        }

        private int CountLiveDirectorVehicles(bool pursuitOnly, bool boatOnly, bool airOnly)
        {
            int n = 0;
            for (int i = 0; i < _directorVehs.Count; i++)
            {
                TrackedDirectorVeh tv = _directorVehs[i];
                Vehicle v = tv.Vehicle;
                if (v == null || !v.Exists() || v.IsDead) continue;
                if (pursuitOnly && !tv.IsPursuitCar) continue;
                if (boatOnly && !tv.IsPatrolBoat) continue;
                if (airOnly && (tv.IsPursuitCar || tv.IsPatrolBoat)) continue;
                n++;
            }
            return n;
        }

        private bool IsDirectorPedHandle(int handle)
        {
            for (int i = 0; i < _directorPeds.Count; i++)
            {
                if (_directorPeds[i].Ped != null && _directorPeds[i].Ped.Handle == handle) return true;
            }
            return false;
        }

        private static string GetObjectiveUnitTag(PartnerMissionSpec spec)
        {
            if (spec == null) return "KILLS";
            if (spec.ScalingMode == DirectorScalingMode.WildlifeHunt)
            {
                PartnerMissionDirectorPolicy.GetWildlifeModelForScript(spec.ScriptName, out string tag, out _);
                return string.Equals(tag, "coyote", StringComparison.OrdinalIgnoreCase) ? "COYOTES" : "ELK";
            }
            if (spec.ScalingMode == DirectorScalingMode.AerialEscort) return "AIR";
            return "KILLS";
        }

        private int NextRng(int maxExclusive)
        {
            if (maxExclusive <= 1) return 0;
            _spawnRngSeed = unchecked(_spawnRngSeed * 1103515245 + 12345);
            return ((_spawnRngSeed >> 16) & 0x7FFF) % maxExclusive;
        }
    }
}
