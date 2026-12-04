using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class CompanionProtagonistTests
    {
        [Fact]
        public void EncodeDecode_PresentState_RoundTripsWithinMeleeSwingLimit()
        {
            var original = new CompanionPedState(
                slot: CompanionProtagonistCore.SlotFranklin,
                present: true,
                x: -1388.7f,
                y: 6164.4f,
                z: -179.1f,
                heading: 250.4f,
                vehSyncId: -2017481915,
                seatIndex: 1,
                weaponHash: 0x1B06D571u,
                flags: CompanionPedFlags.Running | CompanionPedFlags.Aiming);

            string payload = CompanionProtagonistCore.EncodePayload(original);
            Assert.True(payload.Length <= 96, $"Payload '{payload}' exceeded MeleeSwingMessage 96-char cap ({payload.Length})");
            Assert.True(MeleeSwingMessage.TryDecode(new object[] { 42, payload, 0 }, out MeleeSwingMessage wire));
            Assert.True(CompanionProtagonistCore.IsPacket(wire.Dict));
            Assert.True(ScriptedAnimCatalog.IsNonMeleePacket(wire.Dict));

            Assert.True(CompanionProtagonistCore.TryDecodeClip(wire.Clip, out CompanionPedState decoded));
            Assert.Equal(original.Slot, decoded.Slot);
            Assert.True(decoded.Present);
            Assert.Equal(-1388.7f, decoded.X, 1);
            Assert.Equal(6164.4f, decoded.Y, 1);
            Assert.Equal(-179.1f, decoded.Z, 1);
            Assert.Equal(250f, decoded.Heading, 0);
            Assert.Equal(original.VehSyncId, decoded.VehSyncId);
            Assert.Equal(original.SeatIndex, decoded.SeatIndex);
            Assert.Equal(original.WeaponHash, decoded.WeaponHash);
            Assert.Equal(original.Flags, decoded.Flags);
        }

        [Fact]
        public void EncodeDecode_AbsentState_RoundTrips()
        {
            var absent = CompanionPedState.Absent(CompanionProtagonistCore.SlotMichael);
            string payload = CompanionProtagonistCore.EncodePayload(absent);
            Assert.True(MeleeSwingMessage.TryDecode(new object[] { 1, payload, 0 }, out MeleeSwingMessage wire));
            Assert.True(CompanionProtagonistCore.TryDecodeClip(wire.Clip, out CompanionPedState decoded));
            Assert.Equal(CompanionProtagonistCore.SlotMichael, decoded.Slot);
            Assert.False(decoded.Present);
        }

        [Theory]
        [InlineData("")]
        [InlineData("3:off")]
        [InlineData("-1:off")]
        [InlineData("0:bad,1,2:0:0:0:0:0")]
        [InlineData("0:NaN,0,0:0:0:0:0:0")]
        [InlineData("0:1,2,3:0:0:99:0:0")]
        public void TryDecodeClip_RejectsMalformedPayloads(string badClip)
        {
            Assert.False(CompanionProtagonistCore.TryDecodeClip(badClip, out _));
        }

        [Fact]
        public void ShouldSendUpdate_HandlesAppearanceMovementHeartbeatAndDisappearance()
        {
            var absent = CompanionPedState.Absent(0);
            Assert.False(CompanionProtagonistCore.ShouldSendUpdate(absent, false, absent, 5000));

            var atA = new CompanionPedState(0, true, 10f, 20f, 30f, 90f, 0, -2, 0xA2719263u, CompanionPedFlags.None);
            Assert.True(CompanionProtagonistCore.ShouldSendUpdate(absent, false, atA, 0));
            Assert.False(CompanionProtagonistCore.ShouldSendUpdate(atA, true, atA, 200));
            Assert.True(CompanionProtagonistCore.ShouldSendUpdate(atA, true, atA, CompanionProtagonistCore.HeartbeatIntervalMs));

            var moved = new CompanionPedState(0, true, 10.4f, 20f, 30f, 90f, 0, -2, 0xA2719263u, CompanionPedFlags.None);
            Assert.True(CompanionProtagonistCore.ShouldSendUpdate(atA, true, moved, 100));

            var seated = new CompanionPedState(0, true, 10f, 20f, 30f, 90f, 12345, 0, 0xA2719263u, CompanionPedFlags.None);
            Assert.True(CompanionProtagonistCore.ShouldSendUpdate(atA, true, seated, 100));

            Assert.True(CompanionProtagonistCore.ShouldSendUpdate(atA, true, absent, 100));
            Assert.False(CompanionProtagonistCore.ShouldSendUpdate(absent, true, absent, 5000));
        }

        [Fact]
        public void SuppressesSlotOnlyWhenHostControlsThatProtagonist()
        {
            Assert.True(CompanionProtagonistCore.ShouldSuppressSlotForHostModel(
                CompanionProtagonistCore.SlotMichael, CompanionProtagonistCore.HashMichael));
            Assert.False(CompanionProtagonistCore.ShouldSuppressSlotForHostModel(
                CompanionProtagonistCore.SlotFranklin, CompanionProtagonistCore.HashMichael));
            Assert.False(CompanionProtagonistCore.ShouldSuppressSlotForHostModel(
                CompanionProtagonistCore.SlotTrevor, CompanionProtagonistCore.HashMichael));
            Assert.Equal(CompanionProtagonistCore.HashFranklin,
                CompanionProtagonistCore.SlotToModelHash(CompanionProtagonistCore.SlotFranklin));
        }

        [Fact]
        public void MissionPropSyncCore_CoversOffshoreHeistDepthAndLodDistance()
        {
            Assert.True(MissionPropSyncCore.ScanRadius >= 450f);
            Assert.True(MissionPropSyncCore.MirrorLodDistance >= 2500);
            Assert.True(CompanionProtagonistCore.ScanRadius >= 800f);
        }
    }
}
