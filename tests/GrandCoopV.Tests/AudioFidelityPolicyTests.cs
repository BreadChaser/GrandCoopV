using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class AudioFidelityPolicyTests
    {
        [Theory]
        [InlineData(false, false, false, false, false, false, true)]
        [InlineData(true, false, false, false, false, false, false)]
        [InlineData(false, true, false, false, false, false, false)]
        [InlineData(false, false, true, false, false, false, false)]
        [InlineData(false, false, false, true, false, false, false)]
        [InlineData(false, false, false, false, true, false, false)]
        [InlineData(false, false, false, false, false, true, false)]
        public void AllyTaskClearProtectsScenesAndSpeech(bool cutsceneActive, bool cutscenePlaying,
            bool conversation, bool phone, bool speaking, bool scriptedSpeech, bool expected)
        {
            Assert.Equal(expected, AudioFidelityPolicy.CanClearAllyTasks(
                cutsceneActive, cutscenePlaying, conversation, phone, speaking, scriptedSpeech));
        }

        [Theory]
        [InlineData(false, false, false, false, false, true)]
        [InlineData(true, false, false, false, false, false)]
        [InlineData(false, true, false, false, false, false)]
        [InlineData(false, false, true, true, false, false)]
        [InlineData(false, false, true, false, true, false)]
        [InlineData(false, false, true, false, false, true)]
        [InlineData(false, false, false, true, true, true)]
        public void RadioSyncYieldsToCutscenesAndMissionSpeech(bool cutsceneActive, bool cutscenePlaying,
            bool mission, bool conversation, bool phone, bool expected)
        {
            Assert.Equal(expected, AudioFidelityPolicy.CanSyncRadio(cutsceneActive, cutscenePlaying, mission, conversation, phone));
        }

        [Theory]
        [InlineData(false, false, true)]
        [InlineData(true, false, false)]
        [InlineData(false, true, false)]
        public void RadioRequestReplyAllowedOutsideCutscenes(bool cutsceneActive, bool cutscenePlaying, bool expected)
        {
            Assert.Equal(expected, AudioFidelityPolicy.CanReplyToRadioRequest(cutsceneActive, cutscenePlaying));
        }

        [Theory]
        [InlineData("RADIO_01_CLASS_ROCK", "radio_01_class_rock", false)]
        [InlineData("OFF", "off", false)]
        [InlineData(null, "RADIO_01_CLASS_ROCK", false)]
        [InlineData("OFF", "RADIO_01_CLASS_ROCK", true)]
        [InlineData("RADIO_01_CLASS_ROCK", "OFF", true)]
        [InlineData("RADIO_01_CLASS_ROCK", "RADIO_02_POP", true)]
        public void RadioOnlyWritesChangedStations(string current, string requested, bool expected)
        {
            Assert.Equal(expected, AudioFidelityPolicy.ShouldWriteRadioStation(current, requested));
        }

        [Theory]
        [InlineData(7, 7, false, true, false, true)]
        [InlineData(7, 8, true, true, true, false)]
        [InlineData(7, 8, false, false, true, false)]
        [InlineData(0, 8, false, true, true, false)]
        [InlineData(7, 0, false, true, true, false)]
        [InlineData(0, 0, false, true, true, false)]
        [InlineData(0, 0, true, true, false, true)]
        [InlineData(7, 0, true, true, false, true)]
        [InlineData(0, 0, false, false, true, true)]
        [InlineData(0, 0, false, false, false, false)]
        public void RadioRequiresVehicleIdentityDuringMissions(int localId, int senderId, bool sharesVehicle,
            bool mission, bool nearbySameModel, bool expected)
        {
            Assert.Equal(expected, AudioFidelityPolicy.MatchesRadioVehicle(localId, senderId, sharesVehicle, mission, nearbySameModel));
        }
    }
}
