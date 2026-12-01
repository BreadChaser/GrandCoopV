using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class ProtocolTests
    {
        [Theory]
        [InlineData("SUMMON")]
        [InlineData("HEAL")]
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
        public void ClearWanted_AllowedFromHostAndPartner_RelayedToOthers()
        {
            Assert.Equal(CommandRoute.PeerToOthers, CommandPermissions.Authorize("CLEAR_WANTED", senderIsHost: true, devToolsEnabled: false));
            Assert.Equal(CommandRoute.PeerToOthers, CommandPermissions.Authorize("CLEAR_WANTED", senderIsHost: false, devToolsEnabled: false));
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

        [Fact]
        public void TypedMessages_RoundTripAndStampAuthoritativeSender()
        {
            var role = new RoleAssignMessage(true, 7);
            Assert.True(RoleAssignMessage.TryDecode(role.Encode(), out RoleAssignMessage decRole));
            Assert.True(decRole.IsHost);
            Assert.Equal(7, decRole.HostPlayerId);
            Assert.False(RoleAssignMessage.TryDecode(new object[] { "bad" }, out _));

            var outfit = new OutfitSyncMessage(999, 0x1234, "0:1:0", "0:2:1", true);
            OutfitSyncMessage stamped = outfit.WithAuthoritativeSender(senderId: 42, fromHost: false);
            Assert.True(OutfitSyncMessage.TryDecode(stamped.Encode(), out OutfitSyncMessage decOutfit));
            Assert.Equal(42, decOutfit.SenderId);
            Assert.False(decOutfit.FromHost);
            Assert.Equal(0x1234, decOutfit.ModelHash);
            Assert.False(OutfitSyncMessage.TryDecode(new object[] { "spoof" }, out _));

            var vehDmg = new VehDamageMessage(15, 3, 2, 1, 850.5f, 910f, 4.2f, 12.5f);
            Assert.True(VehDamageMessage.TryDecode(vehDmg.Encode(), out VehDamageMessage decVeh));
            Assert.Equal(15, decVeh.SyncId);
            Assert.Equal(850.5f, decVeh.BodyHealth);
            Assert.False(VehDamageMessage.TryDecode(new object[] { 15, 0, 0, 0, float.NaN, 100f, 1f }, out _));

            var flash = new FlashlightSyncMessage(999, true, 0x1B06D571u, 3, "100,200");
            Assert.True(FlashlightSyncMessage.TryDecode(flash.WithAuthoritativeSender(8).Encode(), out FlashlightSyncMessage decFlash));
            Assert.Equal(8, decFlash.SenderId);
            Assert.True(decFlash.IsOn);
            Assert.Equal(0x1B06D571u, decFlash.WeaponHash);

            var world = new WorldStateMessage("1,2,3", 1024L);
            Assert.True(WorldStateMessage.TryDecode(world.Encode(), out WorldStateMessage decWorld));
            Assert.Equal("1,2,3", decWorld.IplCsv);
            Assert.Equal(1024L, decWorld.PropMask);

            var melee = new MeleeSwingMessage(5, "short_0_punch", true);
            Assert.True(MeleeSwingMessage.TryDecode(melee.Encode(), out MeleeSwingMessage decMelee));
            Assert.Equal(5, decMelee.SenderId);
            Assert.True(decMelee.Heavy);
            Assert.Equal(MeleeSwingMessage.DefaultDict, decMelee.Dict);

            var gunBash = new MeleeSwingMessage(5, MeleeSwingMessage.EncodeAnim("melee@pistol@streamed_core", "short_0_punch"), false);
            Assert.True(MeleeSwingMessage.TryDecode(gunBash.Encode(), out MeleeSwingMessage decBash));
            Assert.Equal("melee@pistol@streamed_core", decBash.Dict);
            Assert.Equal("short_0_punch", decBash.Clip);

            var csStop = CutsceneStopMessage.Decode(new object[] { 10f, 20f, 30f, true, 99, 2 });
            Assert.True(csStop.HasCoords);
            Assert.Equal(99, csStop.HostVehSyncId);
            Assert.Equal(2, csStop.FreeSeatIdx);
            Assert.False(CutsceneStopMessage.Decode(null).HasCoords);

            var charSync = new CharSyncMessage(12, "v=2;en=1;g=0");
            Assert.True(CharSyncMessage.TryDecode(charSync.Encode(), out CharSyncMessage decChar));
            Assert.Equal(12, decChar.SenderId);
            Assert.Equal("v=2;en=1;g=0", decChar.ProfileData);

            // HostStateMessage preserves Money distinct from WeaponHash across Encode -> Decode
            var hostState = new HostStateMessage(
                wanted: 3, money: 12345, weaponHash: unchecked((int)0x83BF0278), ammo: 420,
                hasObjective: true, objX: 100f, objY: 200f, objZ: 30f,
                inMission: true, armor: 85, inCutscene: false,
                encodedBlips: "b1", encodedDoors: "d1",
                hasHostPos: true, hostX: 10f, hostY: 20f, hostZ: 3f,
                maxWanted: 5, hpPct: 92, objHint: "Airfield");
            Assert.True(HostStateMessage.TryDecode(hostState.Encode(), out HostStateMessage decHost));
            Assert.Equal(12345, decHost.Money);
            Assert.Equal(unchecked((int)0x83BF0278), decHost.WeaponHash);
            Assert.Equal(3, decHost.Wanted);
            Assert.Equal("Airfield", decHost.ObjHint);
            Assert.False(HostStateMessage.TryDecode(new object[] { 0, 1 }, out _));

            var dlg = new DialogueStartMessage("T2AUD", "TRV2_1", "LINE_A", "Get in the plane");
            Assert.True(DialogueStartMessage.TryDecode(dlg.Encode(), out DialogueStartMessage decDlg));
            Assert.Equal("T2AUD", decDlg.BlockName);
            Assert.Equal("Get in the plane", decDlg.SubtitleText);

            var cs = new CutsceneStartMessage("trv2_mcs_8");
            Assert.True(CutsceneStartMessage.TryDecode(cs.Encode(), out CutsceneStartMessage decCs));
            Assert.Equal("trv2_mcs_8", decCs.CutsceneName);
            Assert.False(CutsceneStartMessage.TryDecode(new object[] { "" }, out _));

            var spend = new WalletSpendMessage(42, 1500);
            Assert.True(WalletSpendMessage.TryDecode(spend.Encode(), out WalletSpendMessage decSpend));
            Assert.Equal(42, decSpend.RequestId);
            Assert.Equal(1500, decSpend.Price);
            Assert.False(WalletSpendMessage.TryDecode(new object[] { "WALLET_SPEND", 0, 100 }, out _));
            Assert.False(WalletSpendMessage.TryDecode(new object[] { "WALLET_SPEND", 5, -10 }, out _));
            Assert.False(WalletSpendMessage.TryDecode(new object[] { "OTHER", 5, 100 }, out _));
        }
    }
}
