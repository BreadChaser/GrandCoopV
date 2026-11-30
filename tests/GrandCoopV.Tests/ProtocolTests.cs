using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class ProtocolTests
    {
        [Theory]
        [InlineData("SUMMON")]
        [InlineData("HEAL")]
        [InlineData("CLEAR_WANTED")]
        [InlineData("SKIP_CUTSCENE")]
        [InlineData("CLEAN_WORLD")]
        [InlineData("MEDIA_SYNC")]
        [InlineData("KILL_DUP_VEH")]
        [InlineData("CS_OUTFIT")]
        [InlineData("HOST_CONTROL_REGROUP")]
        public void HostOnlyCommands_RejectPartner_AllowHost(string cmd)
        {
            Assert.Equal(CommandRoute.Reject, CommandPermissions.Authorize(cmd, senderIsHost: false, devToolsEnabled: false));
            Assert.Equal(CommandRoute.HostToPartners, CommandPermissions.Authorize(cmd, senderIsHost: true, devToolsEnabled: false));
        }

        [Fact]
        public void SpawnWingmanRide_AllowedOnlyFromPartnerToHost()
        {
            Assert.Equal(CommandRoute.PartnerToHost, CommandPermissions.Authorize("SPAWN_WINGMAN_RIDE", senderIsHost: false, devToolsEnabled: false));
            Assert.Equal(CommandRoute.Reject, CommandPermissions.Authorize("SPAWN_WINGMAN_RIDE", senderIsHost: true, devToolsEnabled: false));
        }

        [Fact]
        public void CaptureSyncSnap_RejectedUnlessHostAndDevToolsEnabled()
        {
            Assert.Equal(CommandRoute.Reject, CommandPermissions.Authorize("CAPTURE_SYNC_SNAP", senderIsHost: true, devToolsEnabled: false));
            Assert.Equal(CommandRoute.Reject, CommandPermissions.Authorize("CAPTURE_SYNC_SNAP", senderIsHost: false, devToolsEnabled: true));
            Assert.Equal(CommandRoute.HostToPartners, CommandPermissions.Authorize("CAPTURE_SYNC_SNAP", senderIsHost: true, devToolsEnabled: true));
        }

        [Theory]
        [InlineData("COVER_SYNC")]
        [InlineData("BIKE_SEAT_SYNC")]
        [InlineData("RADIO_SYNC")]
        [InlineData("RADIO_REQ")]
        public void PeerCommands_AllowedAndStampSenderId(string cmd)
        {
            Assert.Equal(CommandRoute.PeerToOthers, CommandPermissions.Authorize(cmd, senderIsHost: false, devToolsEnabled: false));
            Assert.Equal(CommandRoute.PeerToOthers, CommandPermissions.Authorize(cmd, senderIsHost: true, devToolsEnabled: false));
            Assert.True(CommandPermissions.OverwritesSenderIdAtArg1(cmd));
        }

        [Fact]
        public void UnknownAndEmptyCommands_Rejected()
        {
            Assert.Equal(CommandRoute.Reject, CommandPermissions.Authorize("", true, true));
            Assert.Equal(CommandRoute.Reject, CommandPermissions.Authorize(null, true, true));
            Assert.Equal(CommandRoute.Reject, CommandPermissions.Authorize("ARBITRARY_EXEC", true, true));
        }

        [Fact]
        public void SafeArgs_RejectsMalformedAndOutOfRangeInputsWithoutThrowing()
        {
            object[] bad = new object[] { null, "not-an-int", double.NaN, float.PositiveInfinity, new string('x', 500) };

            Assert.False(SafeArgs.TryGetInt(null, 0, out _));
            Assert.False(SafeArgs.TryGetInt(bad, 0, out _));
            Assert.False(SafeArgs.TryGetInt(bad, 1, out _));
            Assert.False(SafeArgs.TryGetInt(bad, 99, out _));
            Assert.False(SafeArgs.TryGetFloat(bad, 2, out _));
            Assert.False(SafeArgs.TryGetFloat(bad, 3, out _));
            Assert.False(SafeArgs.TryGetString(bad, 4, out _, maxLength: 64));
            Assert.False(SafeArgs.TryGetBool(bad, 1, out _));

            object[] good = new object[] { 42, 3.5f, true, "hello", 9999999999L };
            Assert.True(SafeArgs.TryGetInt(good, 0, out int i, 0, 100));
            Assert.Equal(42, i);
            Assert.False(SafeArgs.TryGetInt(good, 0, out _, 50, 100));
            Assert.True(SafeArgs.TryGetFloat(good, 1, out float f));
            Assert.Equal(3.5f, f);
            Assert.True(SafeArgs.TryGetBool(good, 2, out bool b));
            Assert.True(b);
            Assert.True(SafeArgs.TryGetString(good, 3, out string s, 16));
            Assert.Equal("hello", s);
            Assert.True(SafeArgs.TryGetLong(good, 4, out long l));
            Assert.Equal(9999999999L, l);
        }
    }
}
