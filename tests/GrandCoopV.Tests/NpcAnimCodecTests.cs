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
            Assert.False(NpcAnimCatalog.TryDecode(NpcAnimCatalog.PacketDict, "X,100,0", out _));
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
