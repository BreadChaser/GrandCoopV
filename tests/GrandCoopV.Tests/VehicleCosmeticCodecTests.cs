using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class VehicleCosmeticCodecTests
    {
        [Fact]
        public void RoundTrip_PreservesAllExtraCosmeticFields()
        {
            int neonRgb = VehicleCosmeticCodec.PackRgb(35, 110, 255);
            var original = new VehicleCosmeticState(126277255, 111, 82, 1, 7, 3, 2, "coop 01", neonMask: 0xF, neonRgb: neonRgb);
            string wire = VehicleCosmeticCodec.EncodeRelayPayload(original);

            Assert.True(wire.Length <= 96);
            Assert.True(MeleeSwingMessage.TryDecode(new object[] { 1, wire, 0 }, out MeleeSwingMessage msg));
            Assert.True(VehicleCosmeticCodec.IsPacket(msg.Dict));
            Assert.True(VehicleCosmeticCodec.TryDecode(msg.Dict, msg.Clip, out VehicleCosmeticState decoded));

            Assert.Equal(126277255, decoded.VehSyncId);
            Assert.Equal(111, decoded.PearlColor);
            Assert.Equal(82, decoded.RimColor);
            Assert.Equal(1, decoded.WindowTint);
            Assert.Equal(7, decoded.WheelType);
            Assert.Equal(3, decoded.Livery);
            Assert.Equal(2, decoded.PlateIndex);
            Assert.Equal("COOP 01", decoded.PlateText);
            Assert.Equal(0xF, decoded.NeonMask);
            VehicleCosmeticCodec.UnpackRgb(decoded.NeonRgb, out int r, out int g, out int b);
            Assert.Equal(35, r);
            Assert.Equal(110, g);
            Assert.Equal(255, b);
            Assert.Equal(original, decoded);

            // Legacy 8-field payload (without neon fields) still decodes cleanly with neon off
            Assert.True(VehicleCosmeticCodec.TryDecode(VehicleCosmeticCodec.PacketDict, "126277255,111,82,1,7,3,2,COOP 01", out VehicleCosmeticState legacy));
            Assert.Equal(0, legacy.NeonMask);
            Assert.Equal(0, legacy.NeonRgb);
        }

        [Fact]
        public void EncodeAndDecode_SanitizePlateAndClampOutOfRangeValues()
        {
            var dirty = new VehicleCosmeticState(-2062475599, 999, -50, 99, 42, 500, 99, "ab|c,d!123456");
            string wire = VehicleCosmeticCodec.EncodeRelayPayload(dirty);

            Assert.True(MeleeSwingMessage.TryDecode(new object[] { 2, wire, 0 }, out MeleeSwingMessage msg));
            Assert.True(VehicleCosmeticCodec.TryDecode(msg.Dict, msg.Clip, out VehicleCosmeticState decoded));

            Assert.Equal(-2062475599, decoded.VehSyncId);
            Assert.Equal(255, decoded.PearlColor);
            Assert.Equal(-1, decoded.RimColor);
            Assert.Equal(10, decoded.WindowTint);
            Assert.Equal(20, decoded.WheelType);
            Assert.Equal(128, decoded.Livery);
            Assert.Equal(12, decoded.PlateIndex);
            Assert.Equal("ABCD1234", decoded.PlateText);
        }

        [Fact]
        public void TryDecode_RejectsInvalidPacketsAndZeroSyncId()
        {
            Assert.False(VehicleCosmeticCodec.TryDecode("__cp__", "0,1,2,3,4,5,6,AB", out _));
            Assert.False(VehicleCosmeticCodec.TryDecode(VehicleCosmeticCodec.PacketDict, "0,1,2,3,4,5,6,AB", out _));
            Assert.False(VehicleCosmeticCodec.TryDecode(VehicleCosmeticCodec.PacketDict, "123,1,2", out _));
            Assert.False(VehicleCosmeticCodec.TryDecode(VehicleCosmeticCodec.PacketDict, "bad,1,2,3,4,5,6", out _));
        }

        [Fact]
        public void PartnerStrayLocalVehicle_NotDroppedWhenSuppressionInactiveDuringFarRoam()
        {
            bool dropWhenFarRoam = DuplicateVehiclePolicy.ShouldPartnerDropStrayLocalVehicle(
                new PartnerLocalVehicleCheck
                {
                    CleanWorldEnabled = false, // _suppressingLocalWorld == false beyond 620m
                    PartnerPlayingCutscene = false,
                    PartnerInsideVehicle = false,
                    IsWingmanVehicle = false,
                    IsHostOriginated = false,
                    IsProtectedVehicle = false,
                    IsPartnerLastVehicle = false
                });
            Assert.False(dropWhenFarRoam);
        }
    }
}
