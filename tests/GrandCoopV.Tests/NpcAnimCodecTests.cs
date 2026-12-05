using System;
using System.Collections.Generic;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class NpcAnimCodecTests
    {
        [Fact]
        public void RoundTrip_ScenarioPacket()
        {
            int idx = Array.IndexOf(NpcAnimCatalog.AllScenarios, "WORLD_HUMAN_PAPARAZZI");
            Assert.True(idx >= 0);

            var state = NpcAnimState.Scenario(-1919839008, idx);
            string wire = NpcAnimCatalog.EncodeRelayPayload(state);
            Assert.True(wire.Length <= 96);

            Assert.True(MeleeSwingMessage.TryDecode(new object[] { 1, wire, 0 }, out MeleeSwingMessage msg));
            Assert.True(NpcAnimCatalog.IsPacket(msg.Dict));
            Assert.True(ScriptedAnimCatalog.IsNonMeleePacket(msg.Dict));
            Assert.True(NpcAnimCatalog.TryDecode(msg.Dict, msg.Clip, out NpcAnimState decoded));
            Assert.Equal(state, decoded);
        }

        [Fact]
        public void RoundTrip_ScriptedAnimAndBehaviorAndClearPackets()
        {
            var anim = NpcAnimState.Scripted(424242, NpcAnimCatalog.AllAnimGroups.Length - 1, 0);
            string wireAnim = NpcAnimCatalog.EncodeRelayPayload(anim);
            Assert.True(MeleeSwingMessage.TryDecode(new object[] { 1, wireAnim, 0 }, out MeleeSwingMessage msgAnim));
            Assert.True(NpcAnimCatalog.TryDecode(msgAnim.Dict, msgAnim.Clip, out NpcAnimState decAnim));
            Assert.Equal(anim, decAnim);

            var beh = NpcAnimState.Behavior(987654, NpcBehaviorCode.Cower);
            string wireBeh = NpcAnimCatalog.EncodeRelayPayload(beh);
            Assert.True(MeleeSwingMessage.TryDecode(new object[] { 1, wireBeh, 0 }, out MeleeSwingMessage msgBeh));
            Assert.True(NpcAnimCatalog.TryDecode(msgBeh.Dict, msgBeh.Clip, out NpcAnimState decBeh));
            Assert.Equal(beh, decBeh);

            var clr = NpcAnimState.Clear(987654);
            string wireClr = NpcAnimCatalog.EncodeRelayPayload(clr);
            Assert.True(MeleeSwingMessage.TryDecode(new object[] { 1, wireClr, 0 }, out MeleeSwingMessage msgClr));
            Assert.True(NpcAnimCatalog.TryDecode(msgClr.Dict, msgClr.Clip, out NpcAnimState decClr));
            Assert.Equal(clr, decClr);

            var seat = NpcAnimState.Seat(555111, 2000588005, 0);
            string wireSeat = NpcAnimCatalog.EncodeRelayPayload(seat);
            Assert.True(wireSeat.Length <= 96);
            Assert.True(MeleeSwingMessage.TryDecode(new object[] { 1, wireSeat, 0 }, out MeleeSwingMessage msgSeat));
            Assert.True(NpcAnimCatalog.TryDecode(msgSeat.Dict, msgSeat.Clip, out NpcAnimState decSeat));
            Assert.Equal(seat, decSeat);
        }

        [Fact]
        public void TryDecode_RejectsOutOfBoundsAndMalformedPackets()
        {
            Assert.False(NpcAnimCatalog.TryDecode("__cp__", "S,100,0", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "0,0", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "S,100,9999", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "S,100,-1", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "A,100,9999,0", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "A,100,0,9999", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "B,100,99", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "V,100,0,0", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "V,100,500,-2", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "D,100,99999,0,50", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "D,100,-1,0,50", out _));
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "X,100,0", out _));
        }

        [Fact]
        public void StoryAnimIndex_LoadsFullStoryCampaignAndRoundTripsStoryAnimPacket()
        {
            StoryAnimDictEntry[] dicts = StoryAnimIndex.Dicts;
            Assert.True(dicts.Length >= 4000, $"Expected >=4000 Story Mode anim dicts, got {dicts.Length}");
            Assert.True(StoryAnimIndex.MissionPriorityCount >= 700);
            Assert.True(dicts[0].IsMissionPriority);

            int pap2Idx = -1;
            int pap2Clip = -1;
            int pap3Idx = -1;
            int pap3Clip = -1;
            for (int i = 0; i < dicts.Length; i++)
            {
                if (dicts[i].Dict == "rcmpaparazzo_2")
                {
                    pap2Idx = i;
                    pap2Clip = Array.IndexOf(dicts[i].Clips, "shag_loop_poppy");
                }
                else if (dicts[i].Dict == "rcmpaparazzo_3")
                {
                    pap3Idx = i;
                    pap3Clip = Array.IndexOf(dicts[i].Clips, "poppy_arrest_cop");
                }
            }
            Assert.True(pap2Idx >= 0 && pap2Clip >= 0, "rcmpaparazzo_2/shag_loop_poppy must be indexed");
            Assert.True(pap3Idx >= 0 && pap3Clip >= 0, "rcmpaparazzo_3/poppy_arrest_cop must be indexed");

            var story = NpcAnimState.Story(-777888, pap2Idx, pap2Clip, 64);
            string wire = NpcAnimCatalog.EncodeRelayPayload(story);
            Assert.True(wire.Length <= 96);
            Assert.True(MeleeSwingMessage.TryDecode(new object[] { 1, wire, 0 }, out MeleeSwingMessage msg));
            Assert.True(NpcAnimCatalog.TryDecode(msg.Dict, msg.Clip, out NpcAnimState decoded));
            Assert.Equal(story, decoded);
            Assert.Equal(64, decoded.PhasePct);

            Assert.Equal(StoryAnimIndex.FlagLoop, StoryAnimIndex.SelectPlayFlags("shag_loop_poppy"));
            Assert.Equal(StoryAnimIndex.FlagHoldLast, StoryAnimIndex.SelectPlayFlags("poppy_arrest_cop"));
            Assert.Equal(0, StoryAnimIndex.QuantizePhase(-0.2f));
            Assert.Equal(45, StoryAnimIndex.QuantizePhase(0.452f));
            Assert.Equal(100, StoryAnimIndex.QuantizePhase(1.5f));
        }

        [Fact]
        public void RemoteNpcSeatSync_ForcesDismountWhenHostMovedOffParkedVehicle()
        {
            // Seated locally, no VehicleSeat override, Host says CurrentVehicle=null -> force dismount
            Assert.True(NpcAnimCatalog.ShouldForceDismountStuckRemoteNpc(
                localInVehicle: true, hasActiveVehicleSeatOverride: false, syncHasCurrentVehicle: false, distFromVehicleToSyncPos: 0.5f, vehicleSpeedMps: 0.0f));
            // Seated locally in PARKED vehicle, stale sync CurrentVehicle still set, Host pos ran 35m away -> force dismount
            Assert.True(NpcAnimCatalog.ShouldForceDismountStuckRemoteNpc(
                localInVehicle: true, hasActiveVehicleSeatOverride: false, syncHasCurrentVehicle: true, distFromVehicleToSyncPos: 35.0f, vehicleSpeedMps: 0.2f));
            // Seated locally in FAST MOVING highway car (24 m/s) with 12m interpolation lag -> NEVER eject driver!
            Assert.False(NpcAnimCatalog.ShouldForceDismountStuckRemoteNpc(
                localInVehicle: true, hasActiveVehicleSeatOverride: false, syncHasCurrentVehicle: true, distFromVehicleToSyncPos: 12.0f, vehicleSpeedMps: 24.0f));
            // Seated locally WITH active VehicleSeat override -> stay seated
            Assert.False(NpcAnimCatalog.ShouldForceDismountStuckRemoteNpc(
                localInVehicle: true, hasActiveVehicleSeatOverride: true, syncHasCurrentVehicle: true, distFromVehicleToSyncPos: 10.0f, vehicleSpeedMps: 0.0f));
            // Seated locally, still near parked vehicle and sync says inside -> stay seated
            Assert.False(NpcAnimCatalog.ShouldForceDismountStuckRemoteNpc(
                localInVehicle: true, hasActiveVehicleSeatOverride: false, syncHasCurrentVehicle: true, distFromVehicleToSyncPos: 1.2f, vehicleSpeedMps: 0.0f));

            // Unseated recovery: always seat into moving highway vehicles, only seat into parked vehicles when nearby
            Assert.True(NpcAnimCatalog.ShouldRecoverUnseatedRemoteNpc(false, true, 1.5f, 0.0f));
            Assert.True(NpcAnimCatalog.ShouldRecoverUnseatedRemoteNpc(false, true, 12.0f, 22.0f));
            Assert.False(NpcAnimCatalog.ShouldRecoverUnseatedRemoteNpc(false, true, 24.0f, 0.0f));
            Assert.False(NpcAnimCatalog.ShouldRecoverUnseatedRemoteNpc(true, true, 0.5f, 0.0f));

            // Host player ped StoryAnim sync policy (for in-engine scripted scenes / outros observed by Partner)
            Assert.True(NpcAnimCatalog.ShouldSyncHostPlayerStoryAnim(inVehicle: false, isDead: false, isRagdoll: false, inMocapCutscene: false));
            Assert.False(NpcAnimCatalog.ShouldSyncHostPlayerStoryAnim(inVehicle: true, isDead: false, isRagdoll: false, inMocapCutscene: false));
            Assert.False(NpcAnimCatalog.ShouldSyncHostPlayerStoryAnim(inVehicle: false, isDead: true, isRagdoll: false, inMocapCutscene: false));
            Assert.False(NpcAnimCatalog.ShouldSyncHostPlayerStoryAnim(inVehicle: false, isDead: false, isRagdoll: false, inMocapCutscene: true));

            Assert.True(NpcAnimCatalog.IsPlayerAllowedNpcAnimKind(NpcAnimKind.StoryAnim));
            Assert.True(NpcAnimCatalog.IsPlayerAllowedNpcAnimKind(NpcAnimKind.ScriptedAnim));
            Assert.True(NpcAnimCatalog.IsPlayerAllowedNpcAnimKind(NpcAnimKind.Scenario));
            Assert.False(NpcAnimCatalog.IsPlayerAllowedNpcAnimKind(NpcAnimKind.VehicleSeat));
            Assert.False(NpcAnimCatalog.IsPlayerAllowedNpcAnimKind(NpcAnimKind.Behavior));
        }

        [Fact]
        public void Catalogs_HaveUniqueEntriesAndNonEmptyClips()
        {
            var seenScen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < NpcAnimCatalog.AllScenarios.Length; i++)
            {
                Assert.False(string.IsNullOrWhiteSpace(NpcAnimCatalog.AllScenarios[i]));
                Assert.True(seenScen.Add(NpcAnimCatalog.AllScenarios[i]));
            }

            var seenDict = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < NpcAnimCatalog.AllAnimGroups.Length; i++)
            {
                ScriptedAnimGroup g = NpcAnimCatalog.AllAnimGroups[i];
                Assert.False(string.IsNullOrWhiteSpace(g.Dict));
                Assert.True(seenDict.Add(g.Dict));
                Assert.NotEmpty(g.Clips);
            }
        }
    }
}
