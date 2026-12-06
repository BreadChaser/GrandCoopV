using System;
using System.Collections.Generic;
using System.Diagnostics;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;

namespace GrandCoopV.Client
{
    internal sealed class PartnerDialogueReplay
    {
        private sealed class Replay
        {
            public DialogueReplayInstance Instance;
            public string Block;
            public string Root;
            public string Speakers;
            public string Lines;
            public bool Phone;
            public int TextSlot = 7;
            public long RequestedAtMs;
            public bool StopRequested;
        }

        public readonly DialogueReplayScope Scope = new DialogueReplayScope();
        public string LastTag { get; private set; } = "";

        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Replay _pending;
        private Replay _activeReplay;
        private long _startedAtMs;
        private bool _observedPlayback;
        private int _lastNativeLine;

        public void Request(DialogueReplayInstance instance, DialogueStartMessage message)
        {
            if (!Scope.CanStart(instance)) return;
            LastTag = message.BlockName + ":" + message.RootName;
            _pending = new Replay
            {
                Instance = instance,
                Block = message.BlockName,
                Root = message.RootName,
                Speakers = message.LineName,
                Lines = message.SubtitleText,
                Phone = DialogueSyncPolicy.IsPhoneCall(message.IsPhoneCall, message.RootName),
                RequestedAtMs = _clock.ElapsedMilliseconds
            };
            Function.Call(Hash.REQUEST_ADDITIONAL_TEXT, _pending.Block, _pending.TextSlot);
        }

        public void Stop(DialogueReplayInstance instance)
        {
            if (_pending != null && Scope.CanStop(instance, _pending.Instance)) _pending = null;
            if (_activeReplay == null || !Scope.CanStop(instance, _activeReplay.Instance)) return;
            _activeReplay.StopRequested = true;
            if (ObserveActiveReplay()) StopActiveReplay();
        }

        public void Clear()
        {
            _pending = null;
            _activeReplay = null;
            LastTag = "";
        }

        public void Tick(Action<string> sendTelemetry)
        {
            try
            {
                bool ownsPlayback = ObserveActiveReplay();
                if (ownsPlayback && _activeReplay.StopRequested)
                {
                    StopActiveReplay();
                    ownsPlayback = false;
                }
                Replay request = _pending;
                if (request == null) return;
                if (!Scope.CanStart(request.Instance))
                {
                    _pending = null;
                    return;
                }

                long elapsed = _clock.ElapsedMilliseconds - request.RequestedAtMs;
                if (elapsed >= 3500)
                {
                    _pending = null;
                    sendTelemetry("DLG_TIMEOUT block=" + request.Block + " root=" + request.Root);
                    return;
                }
                if (!Function.Call<bool>(Hash.HAS_THIS_ADDITIONAL_TEXT_LOADED, request.Block, request.TextSlot))
                {
                    if (elapsed >= 700 && request.TextSlot == 7)
                    {
                        request.TextSlot = 6;
                        Function.Call(Hash.REQUEST_ADDITIONAL_TEXT, request.Block, request.TextSlot);
                    }
                    return;
                }

                if (!ownsPlayback)
                {
                    if (_activeReplay != null || Function.Call<bool>(Hash.IS_MOBILE_PHONE_CALL_ONGOING)) return;
                    if (Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING))
                    {
                        if (elapsed < 1200) return;
                        Function.Call(Hash.STOP_SCRIPTED_CONVERSATION, false);
                    }
                }

                _pending = null;
                var speakers = DecodeSpeakers(request.Speakers);
                int defaultSpeaker = speakers.Count > 0 ? speakers[0].Key : 0;
                List<DialogueConversationLine> lines = DialogueSyncPolicy.ResolveLines(
                    request.Root, request.Lines, defaultSpeaker, ReadAudioLabel, HasTextLabel);
                if (lines.Count > 0 && Scope.CanStart(request.Instance))
                    Start(request, speakers, lines, ownsPlayback);
                sendTelemetry("DLG_REPLAY block=" + request.Block + " root=" + request.Root + " slot=" + request.TextSlot +
                    " added=" + lines.Count + (request.Phone ? " phone=1" : ""));
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerDialogueReplay.Tick", ex); }
        }

        private bool ObserveActiveReplay()
        {
            if (_activeReplay == null) return false;
            if (!Scope.IsInCurrentRole(_activeReplay.Instance))
            {
                _activeReplay = null;
                return false;
            }
            bool phone = Function.Call<bool>(Hash.IS_MOBILE_PHONE_CALL_ONGOING);
            bool playing = _activeReplay.Phone ? phone : !phone && Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING);
            if (!playing)
            {
                // Give the audio engine a short startup window before treating silence as completion.
                if (_observedPlayback || phone || _clock.ElapsedMilliseconds - _startedAtMs >= 500)
                    _activeReplay = null;
                return false;
            }

            int line = Function.Call<int>(Hash.GET_CURRENT_SCRIPTED_CONVERSATION_LINE);
            if (line >= 0 && _lastNativeLine >= 0 && line < _lastNativeLine)
            {
                _activeReplay = null;
                return false;
            }
            _observedPlayback = true;
            if (line >= 0) _lastNativeLine = line;
            return true;
        }

        private void StopActiveReplay()
        {
            Function.Call(Hash.STOP_SCRIPTED_CONVERSATION, false);
            _activeReplay = null;
        }

        private void Start(Replay request, List<KeyValuePair<int, string>> speakers, List<DialogueConversationLine> lines, bool ownsPlayback)
        {
            if (ownsPlayback) StopActiveReplay();
            Function.Call(Hash.CREATE_NEW_SCRIPTED_CONVERSATION);
            foreach (KeyValuePair<int, string> speaker in speakers)
                Function.Call(Hash.ADD_PED_TO_CONVERSATION, speaker.Key, 0, speaker.Value);
            foreach (DialogueConversationLine line in lines)
            {
                Function.Call(Hash.ADD_LINE_TO_CONVERSATION, line.Speaker, line.Audio, line.Subtitle, line.Listener,
                    line.Audibility, line.Single, request.Phone, request.Phone, false, 0, false, false, false);
            }

            if (request.Phone) Function.Call(Hash.START_SCRIPT_PHONE_CONVERSATION, true, true);
            else Function.Call(Hash.START_SCRIPT_CONVERSATION, true, true, false, false);
            _activeReplay = request;
            _startedAtMs = _clock.ElapsedMilliseconds;
            _observedPlayback = false;
            _lastNativeLine = -1;
            ObserveActiveReplay();
        }

        private static List<KeyValuePair<int, string>> DecodeSpeakers(string input)
        {
            var speakers = new List<KeyValuePair<int, string>>();
            foreach (string entry in input.Split('|'))
            {
                int colon = entry.IndexOf(':');
                if (colon <= 0 || !int.TryParse(entry.Substring(0, colon), out int slot) || slot < 0 || slot > 15) continue;
                string voice = entry.Substring(colon + 1);
                if (!string.IsNullOrWhiteSpace(voice)) speakers.Add(new KeyValuePair<int, string>(slot, voice));
            }
            return speakers;
        }

        private static bool HasTextLabel(string label) => Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, label);

        private static string ReadAudioLabel(string label) => HasTextLabel(label)
            ? Function.Call<string>(Hash.GET_FILENAME_FOR_AUDIO_CONVERSATION, label)
            : null;
    }
}
