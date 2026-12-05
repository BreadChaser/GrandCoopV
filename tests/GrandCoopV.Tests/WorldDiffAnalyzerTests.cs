using System.Linq;
using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class WorldDiffAnalyzerTests
    {
        private static WorldTelemetrySnapshot BaseSnapshot(string role, string user)
        {
            return new WorldTelemetrySnapshot
            {
                Role = role,
                Username = user,
                UtcMs = 1_700_000_000_000L,
                PosX = 100f,
                PosY = 200f,
                PosZ = 30f,
                Health = 200,
                IsVisible = true,
                ControlEnabled = true,
                PeerPresent = true,
                PeerVisible = true,
                VehCount = 3,
                RemoteVehCount = 1,
                PedCount = 4,
                RemotePedCount = 2,
                WeatherHash = 0x36A83D84,
                ClockHour = 14,
                ClockMinute = 30,
                WantedLevel = 0,
                RadioStation = "RADIO_01_CLASS_ROCK"
            };
        }

        [Fact]
        public void SerializeRoundTrip_PreservesAllFields()
        {
            var src = BaseSnapshot("HOST", "PlayerA");
            src.InVehicle = true;
            src.VehicleSyncId = 42;
            src.InteriorId = 139265;
            src.MissionActive = true;
            src.CutsceneName = "fbi_2_int";
            src.LastDialogueTag = "FBI2_AA|line1";
            src.VehSummary = "0x1234:1:42:5.2:0.1";
            src.DuplicateVehPairs = 2;
            src.OrphanWeaponCount = 1;

            string wire = src.Serialize();
            Assert.True(WorldTelemetrySnapshot.TryDeserialize(wire, out WorldTelemetrySnapshot dst));
            Assert.Equal("HOST", dst.Role);
            Assert.Equal("PlayerA", dst.Username);
            Assert.Equal(42, dst.VehicleSyncId);
            Assert.Equal(139265, dst.InteriorId);
            Assert.True(dst.MissionActive);
            Assert.Equal("fbi_2_int", dst.CutsceneName);
            Assert.Equal("FBI2_AA_line1", dst.LastDialogueTag);
            Assert.Equal(2, dst.DuplicateVehPairs);
            Assert.Equal(1, dst.OrphanWeaponCount);
        }

        [Fact]
        public void IdenticalWorlds_ProduceZeroAlerts()
        {
            var host = BaseSnapshot("HOST", "PlayerA");
            var partner = BaseSnapshot("PARTNER", "PlayerB");
            partner.PosX = 104f;

            WorldDiffReport report = WorldDiffAnalyzer.Compare(host, partner);
            Assert.NotNull(report);
            Assert.Empty(report.Alerts);
        }

        [Fact]
        public void FlagsDuplicatesAirborneCarsMissingPeerInteriorAndDialogueMismatch()
        {
            var host = BaseSnapshot("HOST", "PlayerA");
            var partner = BaseSnapshot("PARTNER", "PlayerB");
            host.MissionActive = true;
            host.InteriorId = 99901;
            host.ScriptedConvOngoing = true;
            host.LastDialogueTag = "M1_CONV";
            host.MissionPropCount = 4;
            host.DuplicateVehPairs = 1;

            partner.PosX = 105f;
            partner.InteriorId = 0;
            partner.PeerPresent = false;
            partner.AirborneGroundVehCount = 1;
            partner.MissionPropMirrorCount = 0;
            partner.WantedLevel = 2;

            WorldDiffReport report = WorldDiffAnalyzer.Compare(host, partner);
            Assert.NotNull(report);
            string[] codes = report.Alerts.Select(a => a.Code).ToArray();
            Assert.Contains("HOST_DUP_VEH", codes);
            Assert.Contains("PARTNER_AIRBORNE_CAR", codes);
            Assert.Contains("PARTNER_PEER_MISSING", codes);
            Assert.Contains("INTERIOR_MISMATCH", codes);
            Assert.Contains("DIALOGUE_MISMATCH", codes);
            Assert.Contains("MISSION_PROP_MIRROR_MISSING", codes);
            Assert.Contains("WANTED_MISMATCH", codes);
        }

        [Theory]
        [InlineData("\n", 0)]
        [InlineData("\n", 3)]
        [InlineData("\r\n", 7)]
        public void DetailRowsCannotCorruptOrOverwriteTopLevelFields(string newline, int openDoors)
        {
            var snapshot = BaseSnapshot("HOST", "PlayerA");
            snapshot.NearbyOpenDoorCount = openDoors;
            string wire = snapshot.Serialize() + newline + "SELF_DET|door=99|hp=1" +
                newline + "PEER_DET|pos=0,0,0|mod=FFFFFFFF|role=PARTNER";

            Assert.True(WorldTelemetrySnapshot.TryDeserialize(wire, out WorldTelemetrySnapshot parsed));
            Assert.Equal(openDoors, parsed.NearbyOpenDoorCount);
            Assert.Equal(snapshot.Health, parsed.Health);
            Assert.Equal(snapshot.PosX, parsed.PosX);
            Assert.Equal(snapshot.ModelHash, parsed.ModelHash);
            Assert.Equal(snapshot.Role, parsed.Role);
        }

        [Theory]
        [InlineData(false, false, false, true)]
        [InlineData(true, false, false, false)]
        [InlineData(false, true, false, false)]
        [InlineData(false, false, true, false)]
        public void MatchingHistoricalTagsDoNotHideASilentPartner(bool conversation, bool subtitle, bool speech, bool alertExpected)
        {
            var host = BaseSnapshot("HOST", "PlayerA");
            host.MissionActive = true;
            host.ScriptedConvOngoing = true;
            host.LastDialogueTag = "BANK:ROOT";
            var partner = BaseSnapshot("PARTNER", "PlayerB");
            partner.LastDialogueTag = host.LastDialogueTag;
            partner.ScriptedConvOngoing = conversation;
            partner.SubtitleDisplayed = subtitle;
            partner.SpeechPlaying = speech;

            WorldDiffReport report = WorldDiffAnalyzer.Compare(host, partner);
            Assert.Equal(alertExpected, report.Alerts.Any(alert => alert.Code == "DIALOGUE_MISMATCH"));
        }

        [Fact]
        public void StaleSkew_ReturnsNull()
        {
            var host = BaseSnapshot("HOST", "PlayerA");
            var partner = BaseSnapshot("PARTNER", "PlayerB");
            partner.UtcMs += 15_000;

            Assert.Null(WorldDiffAnalyzer.Compare(host, partner));
        }
    }
}
