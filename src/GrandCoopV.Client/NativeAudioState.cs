using GTA.Native;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    internal readonly struct NativeAudioState
    {
        private readonly bool _cutsceneActive;
        private readonly bool _cutscenePlaying;
        private readonly bool _scriptedConversation;
        private readonly bool _phoneCall;

        private NativeAudioState(bool cutsceneActive, bool cutscenePlaying, bool scriptedConversation, bool phoneCall)
        {
            _cutsceneActive = cutsceneActive;
            _cutscenePlaying = cutscenePlaying;
            _scriptedConversation = scriptedConversation;
            _phoneCall = phoneCall;
        }

        public static NativeAudioState Read() => new NativeAudioState(
            Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE),
            Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING),
            Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING),
            Function.Call<bool>(Hash.IS_MOBILE_PHONE_CALL_ONGOING));

        public bool CanClearAllyTasks(int ped) => AudioFidelityPolicy.CanClearAllyTasks(
            _cutsceneActive, _cutscenePlaying, _scriptedConversation, _phoneCall,
            Function.Call<bool>(Hash.IS_ANY_SPEECH_PLAYING, ped),
            Function.Call<bool>(Hash.IS_SCRIPTED_SPEECH_PLAYING, ped));

        public bool CanSyncRadio(bool missionActive) => AudioFidelityPolicy.CanSyncRadio(
            _cutsceneActive, _cutscenePlaying, missionActive, _scriptedConversation, _phoneCall);

        public bool CanReplyToRadioRequest() => AudioFidelityPolicy.CanReplyToRadioRequest(
            _cutsceneActive, _cutscenePlaying);
    }
}
