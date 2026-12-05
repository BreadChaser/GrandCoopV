using System;

namespace GrandCoopV.Core
{
    public static class AudioFidelityPolicy
    {
        public static bool CanClearAllyTasks(bool cutsceneActive, bool cutscenePlaying,
            bool scriptedConversation, bool phoneCall, bool pedSpeaking, bool pedScriptedSpeech)
        {
            return !cutsceneActive && !cutscenePlaying && !scriptedConversation && !phoneCall &&
                   !pedSpeaking && !pedScriptedSpeech;
        }

        public static bool CanSyncRadio(bool cutsceneActive, bool cutscenePlaying, bool missionActive,
            bool scriptedConversation, bool phoneCall)
        {
            return !cutsceneActive && !cutscenePlaying && !(missionActive && (scriptedConversation || phoneCall));
        }

        public static bool ShouldWriteRadioStation(string current, string requested) =>
            !string.IsNullOrEmpty(current) && !string.IsNullOrEmpty(requested) &&
            !string.Equals(current, requested, StringComparison.OrdinalIgnoreCase);

        public static bool MatchesRadioVehicle(int localSyncId, int senderSyncId, bool sharesVehicle,
            bool missionActive, bool nearbySameModel)
        {
            if (localSyncId != 0 && senderSyncId != 0) return localSyncId == senderSyncId;
            return sharesVehicle || (!missionActive && nearbySameModel);
        }
    }
}
