using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class ScreenEffectAndParticipantTests
    {
        [Fact]
        public void ScreenEffectMask_EncodeDecodeAndTransitions_WorkCleanly()
        {
            ulong mask = (1UL << 1) | (1UL << 5); // DMT_flight + DrugsMichaelAliensFight
            string encoded = ScreenEffectCatalog.EncodeMaskPayload(mask);
            Assert.True(encoded.Length <= 96);

            var msg = new MeleeSwingMessage(42, encoded, false);
            Assert.True(ScreenEffectCatalog.TryParseMask(msg.Dict, msg.Clip, out ulong parsed));
            Assert.Equal(mask, parsed);
            Assert.True(ScreenEffectCatalog.ShouldApplyDrunkShake(parsed));
            Assert.True(ScreenEffectCatalog.HasDrugSkyfallEffect(parsed));
            Assert.True(ScriptedAnimCatalog.IsNonMeleePacket(msg.Dict));

            ulong next = (1UL << 5) | (1UL << 15); // keep aliens, stop DMT_flight, start Rampage
            ScreenEffectCatalog.ComputeTransitions(parsed, next, out ulong toStart, out ulong toStop);
            Assert.Equal(1UL << 15, toStart);
            Assert.Equal(1UL << 1, toStop);

            // If Rampage (looped, bit 15) was cleared locally when a cutscene ended, ComputeMissingLooped flags it
            // without re-triggering one-shot effects like SuccessTrevor (bit 32).
            ulong desiredWithOneShot = (1UL << 15) | (1UL << 32);
            Assert.Equal(1UL << 15, ScreenEffectCatalog.ComputeMissingLooped(desiredWithOneShot, actuallyRunningMask: 0UL));
            Assert.Equal(0UL, ScreenEffectCatalog.ComputeMissingLooped(desiredWithOneShot, actuallyRunningMask: 1UL << 15));
        }

        [Fact]
        public void ScreenEffectMask_RejectsInvalidOrNonFxPackets()
        {
            Assert.False(ScreenEffectCatalog.TryParseMask("missfam5_yoga", "a1_pose", out _));
            Assert.False(ScreenEffectCatalog.TryParseMask(ScreenEffectCatalog.PacketDict, "NOT_HEX", out _));
            Assert.False(ScreenEffectCatalog.TryParseMask(ScreenEffectCatalog.PacketDict, "", out _));
        }

        [Fact]
        public void ParticipantActivity_EncodeDecodeAndClassification_WorkCleanly()
        {
            Assert.Equal(
                ParticipantActivityMode.DrugSkyfall,
                CoopParticipantPolicy.ClassifyHostAirborneActivity(
                    inVehicle: false, heightAboveGround: 180f, parachuteState: -1,
                    isParaFreeFall: false, isFalling: true, hasDrugSkyfallFx: true));

            Assert.Equal(
                ParticipantActivityMode.ParachuteFreefall,
                CoopParticipantPolicy.ClassifyHostAirborneActivity(
                    inVehicle: false, heightAboveGround: 220f, parachuteState: 0,
                    isParaFreeFall: true, isFalling: true, hasDrugSkyfallFx: false));

            Assert.Equal(
                ParticipantActivityMode.ParachuteCanopy,
                CoopParticipantPolicy.ClassifyHostAirborneActivity(
                    inVehicle: false, heightAboveGround: 140f, parachuteState: 2,
                    isParaFreeFall: false, isFalling: false, hasDrugSkyfallFx: false));

            Assert.Equal(
                ParticipantActivityMode.None,
                CoopParticipantPolicy.ClassifyHostAirborneActivity(
                    inVehicle: true, heightAboveGround: 300f, parachuteState: -1,
                    isParaFreeFall: false, isFalling: false, hasDrugSkyfallFx: true));

            var sent = new ParticipantActivityState(ParticipantActivityMode.DrugSkyfall, -318f, -565f, 303f, -11.4f);
            string payload = CoopParticipantPolicy.EncodePayload(sent);
            Assert.True(payload.Length <= 96);

            var wire = new MeleeSwingMessage(7, payload, false);
            Assert.True(ScriptedAnimCatalog.IsNonMeleePacket(wire.Dict));
            Assert.True(CoopParticipantPolicy.TryParse(wire.Dict, wire.Clip, out ParticipantActivityState parsed));
            Assert.Equal(ParticipantActivityMode.DrugSkyfall, parsed.Mode);
            Assert.Equal(-318f, parsed.HostX);
            Assert.Equal(-565f, parsed.HostY);
            Assert.Equal(303f, parsed.HostZ);
            Assert.InRange(parsed.HostVelZ, -11.5f, -11.3f);
        }

        [Fact]
        public void ParticipantPolicy_DrugSkyfallSnapsGroundedPartnerAndMatchesSlowDescent()
        {
            Assert.True(CoopParticipantPolicy.ShouldSnapPartnerIntoSkyfall(
                ParticipantActivityMode.DrugSkyfall, distToHost: 190f, hostHeightAboveGround: 150f,
                partnerHeightAboveGround: 1.0f, partnerInVehicle: false));

            Assert.False(CoopParticipantPolicy.ShouldSnapPartnerIntoSkyfall(
                ParticipantActivityMode.DrugSkyfall, distToHost: 12f, hostHeightAboveGround: 150f,
                partnerHeightAboveGround: 148f, partnerInVehicle: false));

            // Partner falling way faster (-35 m/s) and below Host (-10m) gets lifted/slowed toward Host's -8 m/s glide
            float adjustedVz = CoopParticipantPolicy.ComputeDrugSkyfallVerticalVelocity(
                currentVz: -35f, hostVz: -8f, partnerZ: 140f, hostZ: 150f);
            Assert.True(adjustedVz > -35f);
            Assert.True(adjustedVz < 0f);
        }

        [Fact]
        public void ParticipantPolicy_AutoRegroupRespectsPartnerAutonomyOnSwitchesAndNearbyControl()
        {
            // Same-scene character switches (e.g. Predator heli <-> ground 200m apart) never yank Partner
            Assert.False(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostCharacterSwitch, distToHost: 220f, deltaZ: 80f,
                partnerInVehicle: false, hostInVehicle: true, wasInCutscene: false, protectedForCutscene: false));
            Assert.False(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostCharacterSwitch, distToHost: 400f, deltaZ: 50f,
                partnerInVehicle: true, hostInVehicle: true, wasInCutscene: false, protectedForCutscene: false));

            // True cross-map character switches still regroup
            Assert.True(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostCharacterSwitch, distToHost: 420f, deltaZ: 10f,
                partnerInVehicle: false, hostInVehicle: false, wasInCutscene: false, protectedForCutscene: false));
            Assert.True(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostCharacterSwitch, distToHost: 550f, deltaZ: 10f,
                partnerInVehicle: true, hostInVehicle: true, wasInCutscene: false, protectedForCutscene: false));

            // Host regaining control in the same area doesn't yank Partner out of their Wingman vehicle or force-seat them
            Assert.False(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostGotControl, distToHost: 40f, deltaZ: 5f,
                partnerInVehicle: false, hostInVehicle: true, wasInCutscene: false, protectedForCutscene: false));
            Assert.False(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostGotControl, distToHost: 180f, deltaZ: 60f,
                partnerInVehicle: true, hostInVehicle: true, wasInCutscene: false, protectedForCutscene: false));

            // Checkpoint teleport far away or high airborne spawn when Partner is stranded on foot DOES regroup
            Assert.True(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostGotControl, distToHost: 140f, deltaZ: 2f,
                partnerInVehicle: false, hostInVehicle: false, wasInCutscene: false, protectedForCutscene: false));
            Assert.True(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostGotControl, distToHost: 20f, deltaZ: 60f,
                partnerInVehicle: false, hostInVehicle: true, wasInCutscene: false, protectedForCutscene: false));

            // Cutscene stop regroups if Partner watched cutscene and ended up displaced
            Assert.True(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.CutsceneStop, distToHost: 25f, deltaZ: 0f,
                partnerInVehicle: false, hostInVehicle: false, wasInCutscene: true, protectedForCutscene: false));

            // Host dying / reloading a mission checkpoint regroups Partner even 45m away (unless already right beside Host)
            Assert.True(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostMissionRespawn, distToHost: 45f, deltaZ: 1f,
                partnerInVehicle: false, hostInVehicle: false, wasInCutscene: false, protectedForCutscene: false));
            Assert.False(CoopParticipantPolicy.ShouldAutoRegroupPartner(
                RegroupTrigger.HostMissionRespawn, distToHost: 8f, deltaZ: 1f,
                partnerInVehicle: false, hostInVehicle: false, wasInCutscene: false, protectedForCutscene: false));
        }

        [Fact]
        public void ScriptedAnimCatalog_RecognizesScenariosJoinableActivitiesAndWireBounds()
        {
            Assert.True(ScriptedAnimCatalog.IsScenarioSentinel(ScriptedAnimCatalog.ScenarioSentinelDict));
            Assert.True(ScriptedAnimCatalog.IsKnownScenario("WORLD_HUMAN_YOGA"));
            Assert.True(ScriptedAnimCatalog.IsJoinableActivity(ScriptedAnimCatalog.ScenarioSentinelDict, "WORLD_HUMAN_YOGA"));
            Assert.True(ScriptedAnimCatalog.IsJoinableActivity("missfam5_yoga", "a1_pose"));
            Assert.False(ScriptedAnimCatalog.IsJoinableActivity("anim@heists@ornate_bank@hack", "hack_loop"));
            Assert.True(ScriptedAnimCatalog.AllowsInVehicle("cellphone@"));
            Assert.False(ScriptedAnimCatalog.AllowsInVehicle("missfam5_yoga"));
            Assert.True(ScriptedAnimCatalog.IsNonMeleePacket(ScriptedAnimCatalog.ScenarioSentinelDict));
            Assert.True(ScriptedAnimCatalog.IsNonMeleePacket(ScriptedAnimCatalog.StopSentinelDict));

            // Every scenario payload fits within the 96-byte EVT_MELEE_SWING relay limit
            for (int i = 0; i < ScriptedAnimCatalog.Scenarios.Length; i++)
            {
                string encoded = MeleeSwingMessage.EncodeAnim(ScriptedAnimCatalog.ScenarioSentinelDict, ScriptedAnimCatalog.Scenarios[i]);
                Assert.True(encoded.Length <= 96, $"Scenario payload too long: {encoded}");
            }
        }
    }
}
