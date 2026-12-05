using System.Collections.Generic;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class PartnerMissionDirectorTests
    {
        [Fact]
        public void Catalog_CoversAllStoryMissionsWithUniqueScriptNamesAndValidPackets()
        {
            PartnerMissionSpec[] specs = PartnerMissionCatalog.AllSpecs;
            Assert.True(specs.Length >= 69, $"Expected at least 69 Story mission specs, found {specs.Length}");

            var seenScripts = new HashSet<string>();
            for (int i = 0; i < specs.Length; i++)
            {
                PartnerMissionSpec s = specs[i];
                Assert.False(string.IsNullOrWhiteSpace(s.ScriptName));
                Assert.True(seenScripts.Add(s.ScriptName), $"Duplicate script name: {s.ScriptName}");
                Assert.False(string.IsNullOrWhiteSpace(s.MissionName));
                Assert.False(string.IsNullOrWhiteSpace(s.PartnerRole));
                Assert.False(string.IsNullOrWhiteSpace(s.PartnerBrief));
                Assert.NotEqual(0, s.ScriptHash);

                // Every MROLE relay packet must fit cleanly in MeleeSwingMessage (<= 96 chars)
                string payload = PartnerMissionCatalog.EncodeRolePacket(s.ScriptName);
                Assert.True(payload.Length <= 96, $"Payload too long: {payload}");
                Assert.True(PartnerMissionCatalog.TryDecodeRolePacket(PartnerMissionCatalog.PacketDict, s.ScriptName, out string decoded));
                Assert.Equal(s.ScriptName, decoded);
            }

            // Clear packet roundtrip + non-melee classification
            Assert.True(ScriptedAnimCatalog.IsNonMeleePacket(PartnerMissionCatalog.PacketDict));
            Assert.True(PartnerMissionCatalog.TryDecodeRolePacket(PartnerMissionCatalog.PacketDict, PartnerMissionCatalog.ClearClip, out string cleared));
            Assert.Equal("", cleared);
        }

        [Fact]
        public void Catalog_KeySoloHeavyMissionsHaveCuratedPartnerRoles()
        {
            // Prologue: Partner can shoot the guard holding Michael
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("prologue1", out PartnerMissionSpec prologue));
            Assert.True(prologue.AllowsHostagePartnerKill);
            Assert.Equal(EnemyFaction.NorthYanktonPolice, prologue.Faction);

            // Minor Turbulence (Trevor's Cropduster heist): Aerial Escort + armed Buzzard + active without ground combat
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("exile1", out PartnerMissionSpec minorTurb));
            Assert.Equal(DirectorScalingMode.AerialEscort, minorTurb.ScalingMode);
            Assert.Equal(PartnerMissionCatalog.VehBuzzard, minorTurb.PreferredWingmanVehicleHash);
            Assert.False(minorTurb.RequiresCombatToScale);

            // Scouting the Port: Dock Perimeter Security + Forklift option
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("docks_setup", out PartnerMissionSpec docks));
            Assert.Equal(PartnerMissionCatalog.VehForklift, docks.PreferredWingmanVehicleHash);
            Assert.False(docks.RequiresCombatToScale);

            // Paleto Score & Third Way: Heavy scaling
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("rural_bank_heist", out PartnerMissionSpec paleto));
            Assert.Equal(DirectorScalingMode.Heavy, paleto.ScalingMode);
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("finale_c1", out PartnerMissionSpec thirdWay));
            Assert.Equal(DirectorScalingMode.Heavy, thirdWay.ScalingMode);

            // Lester Assassinations, Rampages, Strangers & Freaks, and Generic fallback
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("assassin_construction", out PartnerMissionSpec constr));
            Assert.Equal(PartnerMissionCatalog.VehBuzzard, constr.PreferredWingmanVehicleHash);
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("assassin_hooker", out _));
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("rampage1", out _));
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("epsilon8", out _));
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("generic_mission", out PartnerMissionSpec genericSpec));
            Assert.Same(PartnerMissionCatalog.GenericMissionSpec, genericSpec);
        }

        [Fact]
        public void DirectorPolicy_ScalesGroundAndAirWavesSafelyWithCaps()
        {
            // Off or solo player -> 0
            Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(
                DirectorScalingMode.Heavy, DirectorIntensity.Off, connectedPlayerCount: 2, existingMissionHostiles: 8, requiresCombatToScale: true));
            Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(
                DirectorScalingMode.Heavy, DirectorIntensity.Normal, connectedPlayerCount: 1, existingMissionHostiles: 8, requiresCombatToScale: true));

            // Quiet driving (0 mission hostiles) when combat required -> 0 (never ruins stealth/dialogue)
            Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(
                DirectorScalingMode.Standard, DirectorIntensity.Normal, connectedPlayerCount: 2, existingMissionHostiles: 0, requiresCombatToScale: true));

            // Active combat -> scales with player count & intensity, respects hard cap
            Assert.Equal(3, PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(
                DirectorScalingMode.Standard, DirectorIntensity.Normal, connectedPlayerCount: 2, existingMissionHostiles: 6, requiresCombatToScale: true));
            Assert.Equal(5, PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(
                DirectorScalingMode.Standard, DirectorIntensity.Heavy, connectedPlayerCount: 2, existingMissionHostiles: 6, requiresCombatToScale: true));
            Assert.Equal(PartnerMissionDirectorPolicy.HardMaxDirectorPeds, PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(
                DirectorScalingMode.Heavy, DirectorIntensity.Heavy, connectedPlayerCount: 4, existingMissionHostiles: 10, requiresCombatToScale: true));

            // Aerial Escort (Minor Turbulence): only when Host is airborne > 45m with Partner connected
            Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredEscortAircraft(
                DirectorScalingMode.AerialEscort, DirectorIntensity.Normal, connectedPlayerCount: 2, hostAirborneAbove45m: false));
            Assert.Equal(1, PartnerMissionDirectorPolicy.ComputeDesiredEscortAircraft(
                DirectorScalingMode.AerialEscort, DirectorIntensity.Normal, connectedPlayerCount: 2, hostAirborneAbove45m: true));
            Assert.Equal(2, PartnerMissionDirectorPolicy.ComputeDesiredEscortAircraft(
                DirectorScalingMode.AerialEscort, DirectorIntensity.Heavy, connectedPlayerCount: 2, hostAirborneAbove45m: true));
        }

        [Fact]
        public void DirectorPolicy_EnforcesPoolSafetyCleanupAndPrologueRescue()
        {
            // Pool safety gate prevents spawning when GTA pools are crowded
            Assert.False(PartnerMissionDirectorPolicy.CanSpawnWave(
                missionActive: true, inCutsceneOrSwitch: false, partnerDistToHost: 30f,
                currentPedPoolUsed: PartnerMissionDirectorPolicy.MaxSafePedPoolUsed, currentVehPoolUsed: 40,
                secondsSinceLastWave: 30.0, isAerialWave: false));
            Assert.True(PartnerMissionDirectorPolicy.CanSpawnWave(
                missionActive: true, inCutsceneOrSwitch: false, partnerDistToHost: 30f,
                currentPedPoolUsed: 45, currentVehPoolUsed: 40,
                secondsSinceLastWave: 20.0, isAerialWave: false));

            // Cleanup on mission end, cutscene, far distance, or stale corpse
            Assert.True(PartnerMissionDirectorPolicy.ShouldCleanupDirectorEntity(false, false, 10f, false, 0));
            Assert.True(PartnerMissionDirectorPolicy.ShouldCleanupDirectorEntity(true, true, 10f, false, 0));
            Assert.True(PartnerMissionDirectorPolicy.ShouldCleanupDirectorEntity(true, false, 250f, false, 0));
            Assert.True(PartnerMissionDirectorPolicy.ShouldCleanupDirectorEntity(true, false, 10f, true, 12.0));
            Assert.False(PartnerMissionDirectorPolicy.ShouldCleanupDirectorEntity(true, false, 50f, false, 0));

            // Prologue hostage rescue triggers when Host is control-locked & Partner shoots the guard
            Assert.True(PartnerMissionDirectorPolicy.ShouldTriggerPrologueHostageAssist(
                allowsHostagePartnerKill: true, hostControlLocked: true, guardDistToHost: 1.2f,
                partnerDistToGuard: 8.0f, partnerShootingTowardGuard: true, guardTookRecentDamage: false));
            Assert.False(PartnerMissionDirectorPolicy.ShouldTriggerPrologueHostageAssist(
                allowsHostagePartnerKill: true, hostControlLocked: false, guardDistToHost: 1.2f,
                partnerDistToGuard: 8.0f, partnerShootingTowardGuard: true, guardTookRecentDamage: false));

            // Kill bonus and intensity cycle
            Assert.Equal(500, PartnerMissionDirectorPolicy.ComputeKillBonusCash(EnemyFaction.Merryweather, isAircraftKill: true));
            Assert.Equal(250, PartnerMissionDirectorPolicy.ComputeKillBonusCash(EnemyFaction.Military, isAircraftKill: false));
            Assert.Equal(DirectorIntensity.Heavy, PartnerMissionDirectorPolicy.CycleIntensity(DirectorIntensity.Normal));
            Assert.Equal(DirectorIntensity.Off, PartnerMissionDirectorPolicy.CycleIntensity(DirectorIntensity.Heavy));
            Assert.Equal(DirectorIntensity.Normal, PartnerMissionDirectorPolicy.CycleIntensity(DirectorIntensity.Off));
        }

        [Fact]
        public void DirectorPolicy_PursuitCarsElevationSafetyAndAlertPacketsWorkCleanly()
        {
            Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredPursuitVehicles(
                DirectorScalingMode.Standard, DirectorIntensity.Normal, connectedPlayerCount: 2,
                anyPlayerInGroundVehicle: false, existingMissionHostiles: 4, requiresCombatToScale: true));
            Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredPursuitVehicles(
                DirectorScalingMode.Standard, DirectorIntensity.Normal, connectedPlayerCount: 2,
                anyPlayerInGroundVehicle: true, existingMissionHostiles: 0, requiresCombatToScale: true));
            Assert.Equal(1, PartnerMissionDirectorPolicy.ComputeDesiredPursuitVehicles(
                DirectorScalingMode.Standard, DirectorIntensity.Normal, connectedPlayerCount: 2,
                anyPlayerInGroundVehicle: true, existingMissionHostiles: 4, requiresCombatToScale: true));
            Assert.Equal(2, PartnerMissionDirectorPolicy.ComputeDesiredPursuitVehicles(
                DirectorScalingMode.Heavy, DirectorIntensity.Heavy, connectedPlayerCount: 2,
                anyPlayerInGroundVehicle: true, existingMissionHostiles: 6, requiresCombatToScale: true));

            Assert.False(PartnerMissionDirectorPolicy.CanSpawnPursuitVehicle(
                missionActive: true, inCutsceneOrSwitch: false, partnerDistToHost: 35f,
                currentPedPoolUsed: 40, currentVehPoolUsed: 40, secondsSinceLastPursuit: 10.0, DirectorIntensity.Normal));
            Assert.True(PartnerMissionDirectorPolicy.CanSpawnPursuitVehicle(
                missionActive: true, inCutsceneOrSwitch: false, partnerDistToHost: 35f,
                currentPedPoolUsed: 40, currentVehPoolUsed: 40, secondsSinceLastPursuit: 25.0, DirectorIntensity.Normal));

            Assert.True(PartnerMissionDirectorPolicy.IsSpawnElevationSafe(18f, 10f));
            Assert.False(PartnerMissionDirectorPolicy.IsSpawnElevationSafe(101f, 10f));

            FactionLoadout oneil = PartnerMissionCatalog.GetFactionLoadout(EnemyFaction.ONeil);
            Assert.NotEqual(0, oneil.PursuitVehicleHash);
            Assert.NotEqual(0, oneil.DriveByWeaponHash);
            Assert.Equal("O'Neil Brothers", oneil.DisplayName);
            Assert.Equal("Armed Buzzard", PartnerMissionCatalog.GetWingmanVehicleShortName(PartnerMissionCatalog.VehBuzzard));

            string alertPayload = PartnerMissionCatalog.EncodePursuitAlertPacket(EnemyFaction.ONeil);
            string[] parts = alertPayload.Split('|');
            Assert.True(PartnerMissionCatalog.TryDecodePursuitAlertPacket(parts[0], parts[1], out EnemyFaction decodedFaction));
            Assert.Equal(EnemyFaction.ONeil, decodedFaction);
            Assert.False(PartnerMissionCatalog.TryDecodeRolePacket(parts[0], parts[1], out _));

            // Fair Game (hunting2) gives Partner their own trophy elk target
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("hunting2", out PartnerMissionSpec huntSpec));
            Assert.Equal(DirectorScalingMode.WildlifeHunt, huntSpec.ScalingMode);
            Assert.Equal(EnemyFaction.Wildlife, huntSpec.Faction);
            Assert.Equal(1, PartnerMissionDirectorPolicy.ComputeDesiredWildlifeTargets(DirectorScalingMode.WildlifeHunt, DirectorIntensity.Normal, 2));
            Assert.Equal(2, PartnerMissionDirectorPolicy.ComputeDesiredWildlifeTargets(DirectorScalingMode.WildlifeHunt, DirectorIntensity.Heavy, 2));
            Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(DirectorScalingMode.WildlifeHunt, DirectorIntensity.Normal, 2, 3, false));
            Assert.Equal(350, PartnerMissionDirectorPolicy.ComputeKillBonusCash(EnemyFaction.Wildlife, false));
            string[] huntParts = PartnerMissionCatalog.EncodeHuntAlertPacket().Split('|');
            Assert.True(PartnerMissionCatalog.TryDecodeHuntAlertPacket(huntParts[0], huntParts[1]));
            Assert.False(PartnerMissionCatalog.TryDecodeRolePacket(huntParts[0], huntParts[1], out _));
        }

        [Fact]
        public void RemainingStoryMissions_HaveBespokeMiniObjectivesAndHybridEscort()
        {
            // Quiet / recon / stealth missions get BonusStash objectives (no enemy spawns to ruin stealth!)
            string[] stashScripts =
            {
                "trevor4", "finale_heist1", "agency_heist1", "agency_heist2",
                "agency_prep2", "family6", "finale_heist_prepb", "abigail1", "tonya1"
            };
            for (int i = 0; i < stashScripts.Length; i++)
            {
                Assert.True(PartnerMissionCatalog.TryGetByScriptName(stashScripts[i], out PartnerMissionSpec spec), $"Missing {stashScripts[i]}");
                Assert.Equal(DirectorScalingMode.BonusStash, spec.ScalingMode);
                Assert.False(string.IsNullOrWhiteSpace(spec.StashObjectiveLabel));
                Assert.True(spec.StashTargetCount >= 2);
                Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(spec.ScalingMode, DirectorIntensity.Heavy, 2, 10, false));
                Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredPursuitVehicles(spec.ScalingMode, DirectorIntensity.Heavy, 2, true, 10, false));
            }

            // Multi-phase Story setpieces use HybridEscort (ground flankers + pursuit cars + patrol boats + air escort)
            string[] hybridScripts =
            {
                "exile3", "fbi5a", "solomon1", "agency_heist3b", "michael3",
                "finale_heist2a", "finale_heist2b", "finale_c2"
            };
            for (int i = 0; i < hybridScripts.Length; i++)
            {
                Assert.True(PartnerMissionCatalog.TryGetByScriptName(hybridScripts[i], out PartnerMissionSpec spec), $"Missing {hybridScripts[i]}");
                Assert.Equal(DirectorScalingMode.HybridEscort, spec.ScalingMode);
            }

            // HybridEscort scales across ground, water, and air phases (never spawns ground pursuit car tails on train/river chases)
            Assert.Equal(3, PartnerMissionDirectorPolicy.ComputeDesiredExtraGroundEnemies(DirectorScalingMode.HybridEscort, DirectorIntensity.Normal, 2, 4, true));
            Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredPursuitVehicles(DirectorScalingMode.HybridEscort, DirectorIntensity.Normal, 2, true, 4, true));
            Assert.Equal(0, PartnerMissionDirectorPolicy.ComputeDesiredPursuitVehicles(DirectorScalingMode.Standard, DirectorIntensity.Normal, 2, true, 1, true));
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("exile3", out PartnerMissionSpec derailedSpec));
            Assert.True(derailedSpec.RequiresCombatToScale);
            Assert.Equal(1, PartnerMissionDirectorPolicy.ComputeDesiredPatrolBoats(DirectorScalingMode.HybridEscort, DirectorIntensity.Normal, 2, true, 0, false));
            Assert.Equal(1, PartnerMissionDirectorPolicy.ComputeDesiredEscortAircraft(DirectorScalingMode.HybridEscort, DirectorIntensity.Normal, 2, true));
            Assert.Equal(2, PartnerMissionDirectorPolicy.ComputeDesiredEscortAircraft(DirectorScalingMode.HybridEscort, DirectorIntensity.Heavy, 2, true));

            // Stash pickup policy (foot + Buzzard flyover) & completion bonus cash
            Assert.True(PartnerMissionDirectorPolicy.ShouldCollectStash(3.2f, false, 3.2f, 0.5f));
            Assert.False(PartnerMissionDirectorPolicy.ShouldCollectStash(8.0f, false, 8.0f, 0.5f));
            Assert.True(PartnerMissionDirectorPolicy.ShouldCollectStash(18.0f, true, 11.0f, 14.0f));
            Assert.False(PartnerMissionDirectorPolicy.ShouldCollectStash(32.0f, true, 11.0f, 30.0f));
            Assert.Equal(500, PartnerMissionDirectorPolicy.ComputeStashBonusCash(1, 3));
            Assert.Equal(1500, PartnerMissionDirectorPolicy.ComputeStashBonusCash(3, 3));

            // Target Practice (hunting1) uses Coyote while Fair Game (hunting2) uses Elk
            Assert.True(PartnerMissionCatalog.TryGetByScriptName("hunting1", out PartnerMissionSpec coyoteSpec));
            Assert.Equal(DirectorScalingMode.WildlifeHunt, coyoteSpec.ScalingMode);
            Assert.Equal(PartnerMissionCatalog.PedCoyote, PartnerMissionDirectorPolicy.GetWildlifeModelForScript("hunting1", out string coyoteTag, out _));
            Assert.Equal("coyote", coyoteTag);
            Assert.Equal(PartnerMissionCatalog.PedDeer, PartnerMissionDirectorPolicy.GetWildlifeModelForScript("hunting2", out string elkTag, out _));
            Assert.Equal("elk", elkTag);

            // Stash, Pay, and Boat MROLE packet roundtrips stay compact (<= 96 chars) and never collide with Role packets
            string stashPayload = PartnerMissionCatalog.EncodeStashStatePacket(1, 3, -125, 420, 35);
            Assert.True(stashPayload.Length <= 96);
            string[] sp = stashPayload.Split('|');
            Assert.True(PartnerMissionCatalog.TryDecodeStashStatePacket(sp[0], sp[1], out int done, out int total, out bool hasCoord, out int sx, out int sy, out int sz));
            Assert.Equal(1, done);
            Assert.Equal(3, total);
            Assert.True(hasCoord);
            Assert.Equal(-125, sx);
            Assert.Equal(420, sy);
            Assert.Equal(35, sz);
            Assert.False(PartnerMissionCatalog.TryDecodeRolePacket(sp[0], sp[1], out _));

            string[] sc = PartnerMissionCatalog.EncodeStashClearPacket(3, 3).Split('|');
            Assert.True(PartnerMissionCatalog.TryDecodeStashStatePacket(sc[0], sc[1], out done, out total, out hasCoord, out _, out _, out _));
            Assert.Equal(3, done);
            Assert.False(hasCoord);

            string[] payParts = PartnerMissionCatalog.EncodePayBonusPacket(1500, "stash").Split('|');
            Assert.True(PartnerMissionCatalog.TryDecodePayBonusPacket(payParts[0], payParts[1], out int paid, out string reason));
            Assert.Equal(1500, paid);
            Assert.Equal("stash", reason);
            Assert.False(PartnerMissionCatalog.TryDecodeRolePacket(payParts[0], payParts[1], out _));

            string[] boatParts = PartnerMissionCatalog.EncodeBoatAlertPacket(EnemyFaction.Merryweather).Split('|');
            Assert.True(PartnerMissionCatalog.TryDecodeBoatAlertPacket(boatParts[0], boatParts[1], out EnemyFaction bf));
            Assert.Equal(EnemyFaction.Merryweather, bf);
            Assert.False(PartnerMissionCatalog.TryDecodeRolePacket(boatParts[0], boatParts[1], out _));

            // Progress packet + Partner MROLE grace window against HostState race
            string progPayload = PartnerMissionCatalog.EncodeProgressPacket(2, 5, "kills");
            Assert.True(progPayload.Length <= 96);
            string[] pp = progPayload.Split('|');
            Assert.True(PartnerMissionCatalog.TryDecodeProgressPacket(pp[0], pp[1], out int pd, out int pt, out string pu));
            Assert.Equal(2, pd);
            Assert.Equal(5, pt);
            Assert.Equal("KILLS", pu);
            Assert.False(PartnerMissionCatalog.TryDecodeRolePacket(pp[0], pp[1], out _));

            Assert.False(PartnerMissionDirectorPolicy.ShouldClearPartnerSpecWhenHostIdle(hostMissionActive: false, secondsSinceSpecReceived: 1.0));
            Assert.True(PartnerMissionDirectorPolicy.ShouldClearPartnerSpecWhenHostIdle(hostMissionActive: false, secondsSinceSpecReceived: 4.5));
            Assert.False(PartnerMissionDirectorPolicy.ShouldClearPartnerSpecWhenHostIdle(hostMissionActive: true, secondsSinceSpecReceived: 20.0));
            Assert.Equal(5, PartnerMissionDirectorPolicy.ComputeObjectiveTargetCount(DirectorScalingMode.Standard, 0));
            Assert.Equal(8, PartnerMissionDirectorPolicy.ComputeObjectiveTargetCount(DirectorScalingMode.Heavy, 0));
            Assert.Equal(2, PartnerMissionDirectorPolicy.ComputeObjectiveTargetCount(DirectorScalingMode.WildlifeHunt, 0));

            // Quiet drive ally check: heist crew (Companion=0 / Respect=1 / Like=2 or ProtectedStoryAlly) never triggers enemy waves
            Assert.False(PartnerMissionDirectorPolicy.IsTrueMissionHostile(isStoryAlly: true, relationshipToHost: 1, isInCombat: true));
            Assert.False(PartnerMissionDirectorPolicy.IsTrueMissionHostile(isStoryAlly: false, relationshipToHost: 1, isInCombat: true));
            Assert.False(PartnerMissionDirectorPolicy.IsTrueMissionHostile(isStoryAlly: false, relationshipToHost: 3, isInCombat: true));
            Assert.False(PartnerMissionDirectorPolicy.IsTrueMissionHostile(isStoryAlly: false, relationshipToHost: 4, isInCombat: false));
            Assert.True(PartnerMissionDirectorPolicy.IsTrueMissionHostile(isStoryAlly: false, relationshipToHost: 4, isInCombat: true));
            Assert.True(PartnerMissionDirectorPolicy.IsTrueMissionHostile(isStoryAlly: false, relationshipToHost: 5, isInCombat: false));
        }
    }
}
