using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class MissionTriggerGuardPolicyTests
    {
        [Fact]
        public void PreMissionGuard_OnlyRunsOnHostOutsideMissionAndCutsceneWithRemotePeer()
        {
            Assert.True(MissionTriggerGuardPolicy.ShouldRunPreMissionGuard(
                isHost: true, missionActive: false, inCutscene: false, remotePlayerCount: 1));
            Assert.False(MissionTriggerGuardPolicy.ShouldRunPreMissionGuard(
                isHost: false, missionActive: false, inCutscene: false, remotePlayerCount: 1));
            Assert.False(MissionTriggerGuardPolicy.ShouldRunPreMissionGuard(
                isHost: true, missionActive: true, inCutscene: false, remotePlayerCount: 1));
            Assert.False(MissionTriggerGuardPolicy.ShouldRunPreMissionGuard(
                isHost: true, missionActive: false, inCutscene: true, remotePlayerCount: 1));
            Assert.False(MissionTriggerGuardPolicy.ShouldRunPreMissionGuard(
                isHost: true, missionActive: false, inCutscene: false, remotePlayerCount: 0));
        }

        [Fact]
        public void PreMissionTriggerCandidate_FiltersToLiveNonPlayerMissionEntitiesInRadius()
        {
            Assert.True(MissionTriggerGuardPolicy.IsPreMissionTriggerCandidate(
                isMissionEntity: true, isLocalPlayer: false, isRemotePlayer: false, isDead: false, distToHostMeters: 25f));
            Assert.False(MissionTriggerGuardPolicy.IsPreMissionTriggerCandidate(
                isMissionEntity: false, isLocalPlayer: false, isRemotePlayer: false, isDead: false, distToHostMeters: 10f));
            Assert.False(MissionTriggerGuardPolicy.IsPreMissionTriggerCandidate(
                isMissionEntity: true, isLocalPlayer: true, isRemotePlayer: false, isDead: false, distToHostMeters: 0f));
            Assert.False(MissionTriggerGuardPolicy.IsPreMissionTriggerCandidate(
                isMissionEntity: true, isLocalPlayer: false, isRemotePlayer: true, isDead: false, distToHostMeters: 5f));
            Assert.False(MissionTriggerGuardPolicy.IsPreMissionTriggerCandidate(
                isMissionEntity: true, isLocalPlayer: false, isRemotePlayer: false, isDead: true, distToHostMeters: 10f));
            Assert.False(MissionTriggerGuardPolicy.IsPreMissionTriggerCandidate(
                isMissionEntity: true, isLocalPlayer: false, isRemotePlayer: false, isDead: false, distToHostMeters: 80f));
        }

        [Fact]
        public void DistanceAndPassengerWarningRules_MatchGuardAndDisarmRadii()
        {
            Assert.True(MissionTriggerGuardPolicy.ShouldProtectTriggerEntityFromRemote(60f));
            Assert.False(MissionTriggerGuardPolicy.ShouldProtectTriggerEntityFromRemote(70f));
            Assert.True(MissionTriggerGuardPolicy.ShouldDisarmRemoteNearTrigger(35f));
            Assert.False(MissionTriggerGuardPolicy.ShouldDisarmRemoteNearTrigger(45f));

            Assert.True(MissionTriggerGuardPolicy.ShouldWarnHostPassengerAtTrigger(
                hostInVehicle: true, hostIsDriver: false, driverIsRemotePlayer: true, nearestTriggerDistMeters: 30f));
            Assert.False(MissionTriggerGuardPolicy.ShouldWarnHostPassengerAtTrigger(
                hostInVehicle: true, hostIsDriver: true, driverIsRemotePlayer: false, nearestTriggerDistMeters: 10f));
            Assert.False(MissionTriggerGuardPolicy.ShouldWarnHostPassengerAtTrigger(
                hostInVehicle: true, hostIsDriver: false, driverIsRemotePlayer: true, nearestTriggerDistMeters: 55f));
        }

        [Fact]
        public void ResolveEffectiveRemoteWeaponHash_ForcesUnarmedOnlyWhileDisarmed()
        {
            const uint serviceCarbine = 0xD1D5F52Bu;
            Assert.Equal(MissionTriggerGuardPolicy.UnarmedWeaponHash,
                MissionTriggerGuardPolicy.ResolveEffectiveRemoteWeaponHash(serviceCarbine, disarmedByTriggerGuard: true));
            Assert.Equal(serviceCarbine,
                MissionTriggerGuardPolicy.ResolveEffectiveRemoteWeaponHash(serviceCarbine, disarmedByTriggerGuard: false));
            Assert.Equal(0u,
                MissionTriggerGuardPolicy.ResolveEffectiveRemoteWeaponHash(0u, disarmedByTriggerGuard: false));
        }

        [Fact]
        public void DisarmAndShopFilter_IgnoresShopClerksBouncersAndDifferentInteriors()
        {
            Assert.True(MissionTriggerGuardPolicy.IsAmbientShopOrBouncerPedModel(unchecked((int)0x9E08633Du))); // Ammu-Nation clerk
            Assert.True(MissionTriggerGuardPolicy.IsAmbientShopOrBouncerPedModel(unchecked((int)0x9FD4292Du))); // Vanilla Unicorn bouncer
            Assert.False(MissionTriggerGuardPolicy.IsAmbientShopOrBouncerPedModel(unchecked((int)0x14EC17EAu))); // Chop / story ped

            Assert.False(MissionTriggerGuardPolicy.ShouldDisarmRemoteForTriggerPed(10f, 0, 0, isAmbientShopOrBouncerModel: true));
            Assert.False(MissionTriggerGuardPolicy.ShouldDisarmRemoteForTriggerPed(15f, 0, 48130, isAmbientShopOrBouncerModel: false));
            Assert.True(MissionTriggerGuardPolicy.ShouldDisarmRemoteForTriggerPed(15f, 48130, 48130, isAmbientShopOrBouncerModel: false));
            Assert.True(MissionTriggerGuardPolicy.ShouldDisarmRemoteForTriggerPed(25f, 0, 0, isAmbientShopOrBouncerModel: false));
        }

        [Fact]
        public void ShouldRepairMissingRemoteWeaponVisual_OnlyReEquipsLoadedMissingArmedWeaponOnFoot()
        {
            const uint tecPistol = 0x14E5AFD5u;
            Assert.True(MissionTriggerGuardPolicy.ShouldRepairMissingRemoteWeaponVisual(
                tecPistol, tecPistol, inVehicle: false, hasVisibleWeaponObject: false, weaponAssetLoaded: true, secondsSinceLastRepair: 3.0));
            Assert.False(MissionTriggerGuardPolicy.ShouldRepairMissingRemoteWeaponVisual(
                tecPistol, tecPistol, inVehicle: false, hasVisibleWeaponObject: false, weaponAssetLoaded: false, secondsSinceLastRepair: 10.0));
            Assert.False(MissionTriggerGuardPolicy.ShouldRepairMissingRemoteWeaponVisual(
                tecPistol, tecPistol, inVehicle: false, hasVisibleWeaponObject: true, weaponAssetLoaded: true, secondsSinceLastRepair: 10.0));
            Assert.False(MissionTriggerGuardPolicy.ShouldRepairMissingRemoteWeaponVisual(
                tecPistol, tecPistol, inVehicle: true, hasVisibleWeaponObject: false, weaponAssetLoaded: true, secondsSinceLastRepair: 10.0));
            Assert.False(MissionTriggerGuardPolicy.ShouldRepairMissingRemoteWeaponVisual(
                tecPistol, tecPistol, inVehicle: false, hasVisibleWeaponObject: false, weaponAssetLoaded: true, secondsSinceLastRepair: 1.0));
            Assert.False(MissionTriggerGuardPolicy.ShouldRepairMissingRemoteWeaponVisual(
                MissionTriggerGuardPolicy.UnarmedWeaponHash, MissionTriggerGuardPolicy.UnarmedWeaponHash, false, false, true, 10.0));
        }
    }
}
