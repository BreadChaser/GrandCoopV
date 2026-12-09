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

        // Answering a passenger's RADIO_REQ only reads GET_PLAYER_RADIO_STATION_NAME and sends a packet;
        // it never writes to GTA V audio and is safe during mission conversations and phone calls.
        public static bool CanReplyToRadioRequest(bool cutsceneActive, bool cutscenePlaying)
        {
            return !cutsceneActive && !cutscenePlaying;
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
