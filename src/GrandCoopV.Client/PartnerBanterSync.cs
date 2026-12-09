using System;
using System.Linq;
using GTA;
using GTA.Native;
using GrandCoopV.Core;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    internal sealed class PartnerBanterSync
    {
        private const string SpeechParams = "SPEECH_PARAMS_FORCE_NORMAL_CLEAR";
        private const float AutoMaxDist = 14.0f;
        private const float ManualMaxDist = 16.0f;
        private const float OnFootTalkDist = 10.0f;
        private const double ManualCooldownSec = 4.0;
        private const double CrashCooldownSec = 14.0;
        private const double CarRideJoinDelaySec = 2.0;
        private const double CarRideJoinCooldownSec = 22.0;
        private const double MissionQuietGraceSec = 10.0;
        private const double SpeechStartTimeoutSec = 0.50;
        private const double MinAfterStartSec = 0.45;
        private const double MaxTurnWaitSec = 4.50;
        private const double PostSpeechPauseSec = 0.18;

        private readonly Random _rng = new Random();
        private DateTime _nextAutoBanterUtc = DateTime.UtcNow.AddSeconds(7);
        private DateTime _lastBanterUtc = DateTime.MinValue;
        private DateTime _lastCrashBanterUtc = DateTime.MinValue;
        private DateTime _lastPartnerReqUtc = DateTime.MinValue;
        private DateTime _lastScriptedConvUtc = DateTime.MinValue;
        private DateTime _sameVehJoinedAtUtc = DateTime.MinValue;
        private DateTime _lastCarRideGreetingUtc = DateTime.MinValue;
        private bool _wasInSameVeh;
        private float _lastVehSpeed;
        private int _lastConversationIndex = -1;

        private BanterTurn[] _activeTurns;
        private int _activePartnerId;
        private int _nextTurnIndex;
        private bool _lastTurnWasPartner;
        private bool _speakerStartedTalking;
        private DateTime _lastTurnSentUtc = DateTime.MinValue;
        private DateTime _speakerQuietSinceUtc = DateTime.MinValue;

        public void Reset()
        {
            _activeTurns = null;
            _nextTurnIndex = 0;
            _speakerStartedTalking = false;
            _wasInSameVeh = false;
            _sameVehJoinedAtUtc = DateTime.MinValue;
            _lastVehSpeed = 0f;
            _nextAutoBanterUtc = DateTime.UtcNow.AddSeconds(7);
        }

        public void TickHost(
            Ped me,
            DateTime now,
            bool blockedByCutsceneOrMenu,
            Func<int, Ped> getRemotePlayerPed,
            Action<string> sendRelay)
        {
            if (me == null || !me.Exists() || me.IsDead || me.IsRagdoll || blockedByCutsceneOrMenu)
            {
                _activeTurns = null;
                _lastVehSpeed = 0f;
                _wasInSameVeh = false;
                return;
            }

            if (IsScriptedConversationBusy())
            {
                _lastScriptedConvUtc = now;
                _activeTurns = null;
                return;
            }

            Ped partner = FindSoloPartnerPed(getRemotePlayerPed, out int partnerId);
            if (partner == null || !partner.Exists() || partner.IsDead || partner.IsRagdoll)
            {
                _activeTurns = null;
                _lastVehSpeed = 0f;
                _wasInSameVeh = false;
                return;
            }
            _activePartnerId = partnerId;

            if (_activeTurns != null && _nextTurnIndex < _activeTurns.Length)
            {
                TickActiveConversation(me, partner, now, sendRelay);
                return;
            }
            _activeTurns = null;

            bool sameVeh;
            bool soloInVeh;
            float dist = MeasureProximity(me, partner, out sameVeh, out soloInVeh);

            if (sameVeh && soloInVeh)
            {
                if (!_wasInSameVeh)
                {
                    _wasInSameVeh = true;
                    _sameVehJoinedAtUtc = now;
                }
            }
            else
            {
                _wasInSameVeh = false;
                _sameVehJoinedAtUtc = DateTime.MinValue;
            }

            if (sameVeh && soloInVeh && me.CurrentVehicle != null && me.CurrentVehicle.Exists())
            {
                float spd = me.CurrentVehicle.Speed;
                float drop = _lastVehSpeed - spd;
                _lastVehSpeed = spd;
                if (drop >= 12.0f && (now - _lastCrashBanterUtc).TotalSeconds >= CrashCooldownSec &&
                    (now - _lastBanterUtc).TotalSeconds >= ManualCooldownSec &&
                    !IsAnySpeechPlaying(me) && !IsAnySpeechPlaying(partner))
                {
                    _lastCrashBanterUtc = now;
                    StartConversation(me, partner, BanterContext.DrivingWild, now, sendRelay);
                    return;
                }
            }
            else
            {
                _lastVehSpeed = 0f;
            }

            if (!me.IsInVehicle() && dist <= OnFootTalkDist && IsTalkControlJustPressed() &&
                !IsCombatBusy(me) && (now - _lastBanterUtc).TotalSeconds >= ManualCooldownSec)
            {
                StartConversation(me, partner, BanterContext.HostManual, now, sendRelay);
                return;
            }

            bool quietEnoughForAuto = !Game.IsMissionActive ||
                                      (sameVeh && soloInVeh && (now - _lastScriptedConvUtc).TotalSeconds >= MissionQuietGraceSec);
            if (!quietEnoughForAuto || IsCombatBusy(me) || IsAnySpeechPlaying(me) || IsAnySpeechPlaying(partner))
            {
                return;
            }

            if (sameVeh && soloInVeh && _sameVehJoinedAtUtc != DateTime.MinValue &&
                (now - _sameVehJoinedAtUtc).TotalSeconds >= CarRideJoinDelaySec &&
                (now - _lastCarRideGreetingUtc).TotalSeconds >= CarRideJoinCooldownSec &&
                (now - _lastBanterUtc).TotalSeconds >= ManualCooldownSec)
            {
                _lastCarRideGreetingUtc = now;
                _sameVehJoinedAtUtc = DateTime.MinValue;
                StartConversation(me, partner, BanterContext.CarRideStart, now, sendRelay);
                return;
            }

            if (now >= _nextAutoBanterUtc && ((sameVeh && soloInVeh) || (!sameVeh && dist <= AutoMaxDist)))
            {
                int wanted = Function.Call<int>(Hash.GET_PLAYER_WANTED_LEVEL, Game.Player.Handle);
                BanterContext ctx = wanted > 0 ? BanterContext.Chase : BanterContext.Chill;
                StartConversation(me, partner, ctx, now, sendRelay);
            }
        }

        public void TickPartner(
            Ped me,
            DateTime now,
            bool blockedByCutsceneOrMenu,
            Func<int, Ped> getRemotePlayerPed,
            int hostPlayerId,
            Action<string> sendRelay)
        {
            if (me == null || !me.Exists() || me.IsDead || me.IsRagdoll || blockedByCutsceneOrMenu) return;
            if (me.IsInVehicle() || IsCombatBusy(me) || IsScriptedConversationBusy()) return;
            if ((now - _lastPartnerReqUtc).TotalSeconds < ManualCooldownSec) return;
            if (!IsTalkControlJustPressed()) return;

            Ped host = hostPlayerId != 0 ? getRemotePlayerPed(hostPlayerId) : FindSoloPartnerPed(getRemotePlayerPed, out _);
            if (host == null || !host.Exists() || host.Position.DistanceTo(me.Position) > OnFootTalkDist) return;

            _lastPartnerReqUtc = now;
            sendRelay(PartnerBanterCatalog.EncodeRequestPacket());
        }

        public void TriggerManualFromKey(
            bool isHost,
            Ped me,
            DateTime now,
            bool blockedByCutsceneOrMenu,
            Func<int, Ped> getRemotePlayerPed,
            int hostPlayerId,
            Action<string> sendRelay)
        {
            if (me == null || !me.Exists() || me.IsDead || me.IsRagdoll || blockedByCutsceneOrMenu) return;
            if (IsScriptedConversationBusy()) return;

            if (isHost)
            {
                if (_activeTurns != null || (now - _lastBanterUtc).TotalSeconds < ManualCooldownSec) return;
                Ped partner = FindSoloPartnerPed(getRemotePlayerPed, out int partnerId);
                if (partner == null || !partner.Exists() || partner.IsDead) return;
                _activePartnerId = partnerId;

                bool sameVeh;
                bool soloInVeh;
                float dist = MeasureProximity(me, partner, out sameVeh, out soloInVeh);
                if (!sameVeh && dist > ManualMaxDist) return;
                if (sameVeh && !soloInVeh) return;

                StartConversation(me, partner, BanterContext.HostManual, now, sendRelay);
            }
            else
            {
                if ((now - _lastPartnerReqUtc).TotalSeconds < ManualCooldownSec) return;
                Ped host = hostPlayerId != 0 ? getRemotePlayerPed(hostPlayerId) : FindSoloPartnerPed(getRemotePlayerPed, out _);
                if (host == null || !host.Exists()) return;

                bool sameVeh;
                bool soloInVeh;
                float dist = MeasureProximity(me, host, out sameVeh, out soloInVeh);
                if (!sameVeh && dist > ManualMaxDist) return;
                if (sameVeh && !soloInVeh) return;

                _lastPartnerReqUtc = now;
                sendRelay(PartnerBanterCatalog.EncodeRequestPacket());
            }
        }

        public void HandleRelayPacket(
            string clip,
            bool isHost,
            int senderId,
            int hostPlayerId,
            bool blockedByCutscene,
            Func<int, Ped> getRemotePlayerPed,
            Action<string> sendRelay)
        {
            if (blockedByCutscene || IsScriptedConversationBusy()) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            if (isHost)
            {
                if (!PartnerBanterCatalog.IsRequestClip(clip)) return;
                DateTime now = DateTime.UtcNow;
                if (_activeTurns != null || (now - _lastBanterUtc).TotalSeconds < ManualCooldownSec) return;
                Ped partner = getRemotePlayerPed(senderId);
                if (partner == null || !partner.Exists() || partner.IsDead) return;
                _activePartnerId = senderId;

                bool sameVeh;
                bool soloInVeh;
                float dist = MeasureProximity(me, partner, out sameVeh, out soloInVeh);
                if (!sameVeh && dist > ManualMaxDist) return;
                if (sameVeh && !soloInVeh) return;

                StartConversation(me, partner, BanterContext.PartnerManual, now, sendRelay);
                return;
            }

            if (hostPlayerId != 0 && senderId != hostPlayerId) return;
            if (!PartnerBanterCatalog.TryDecodeSpeakClip(clip, out BanterSpeakPacket pkt)) return;

            Ped remoteHost = getRemotePlayerPed(senderId);
            Ped speaker = pkt.SpeakerIsPartner ? me : remoteHost;
            Ped listener = pkt.SpeakerIsPartner ? remoteHost : me;
            if (speaker == null || !speaker.Exists() || speaker.IsDead) return;
            PlaySpeech(speaker, listener, pkt.SpeechName, pkt.VoiceIndex);
        }

        private void StartConversation(Ped host, Ped partner, BanterContext context, DateTime now, Action<string> sendRelay)
        {
            HostProtagonist protag = PartnerBanterCatalog.ResolveHostProtagonist(unchecked((uint)host.Model.Hash));
            BanterConversation conv = PartnerBanterCatalog.PickConversation(context, protag, _rng.Next(0, 10000), ref _lastConversationIndex);
            if (conv.Turns == null || conv.Turns.Length == 0) return;

            _activeTurns = conv.Turns;
            _nextTurnIndex = 0;
            EmitTurn(host, partner, _activeTurns[0], now, sendRelay);
            _nextTurnIndex = 1;
            _lastBanterUtc = now;
            _nextAutoBanterUtc = now.AddSeconds(_rng.Next(16, 30));
        }

        private void TickActiveConversation(Ped host, Ped partner, DateTime now, Action<string> sendRelay)
        {
            double elapsed = (now - _lastTurnSentUtc).TotalSeconds;
            Ped prevSpeaker = _lastTurnWasPartner ? partner : host;
            bool stillTalking = IsAnySpeechPlaying(prevSpeaker);

            if (stillTalking)
            {
                _speakerStartedTalking = true;
                _speakerQuietSinceUtc = DateTime.MinValue;
            }
            else if (_speakerStartedTalking)
            {
                if (_speakerQuietSinceUtc == DateTime.MinValue) _speakerQuietSinceUtc = now;
            }

            bool readyAfterSpeech = _speakerStartedTalking &&
                                    elapsed >= MinAfterStartSec &&
                                    _speakerQuietSinceUtc != DateTime.MinValue &&
                                    (now - _speakerQuietSinceUtc).TotalSeconds >= PostSpeechPauseSec;
            bool skippedSpeechFallback = !_speakerStartedTalking && elapsed >= SpeechStartTimeoutSec;
            bool timedOut = elapsed >= MaxTurnWaitSec;

            if (!readyAfterSpeech && !skippedSpeechFallback && !timedOut) return;

            EmitTurn(host, partner, _activeTurns[_nextTurnIndex], now, sendRelay);
            _nextTurnIndex++;
            if (_nextTurnIndex >= _activeTurns.Length)
            {
                _activeTurns = null;
                _lastBanterUtc = now;
                _nextAutoBanterUtc = now.AddSeconds(_rng.Next(16, 30));
            }
        }

        private void EmitTurn(Ped host, Ped partner, BanterTurn turn, DateTime now, Action<string> sendRelay)
        {
            Ped speaker = turn.SpeakerIsPartner ? partner : host;
            Ped listener = turn.SpeakerIsPartner ? host : partner;
            int speakerPlayerId = turn.SpeakerIsPartner ? _activePartnerId : API.LocalPlayerID;
            int preferredVoice = StoryCoopCharacterStudio.GetVoicePreference(speakerPlayerId);
            int voiceIdx = PartnerBanterCatalog.ResolveVoiceIndex(unchecked((uint)speaker.Model.Hash), preferredVoice);
            if (!PartnerBanterCatalog.IsMutedVoice(voiceIdx))
            {
                PlaySpeech(speaker, listener, turn.SpeechName, voiceIdx);
                sendRelay(PartnerBanterCatalog.EncodeSpeakPacket(turn.SpeakerIsPartner, turn.SpeechName, voiceIdx));
            }

            _lastTurnWasPartner = turn.SpeakerIsPartner;
            _speakerStartedTalking = IsAnySpeechPlaying(speaker);
            _lastTurnSentUtc = now;
            _speakerQuietSinceUtc = DateTime.MinValue;
        }

        private static Ped FindSoloPartnerPed(Func<int, Ped> getRemotePlayerPed, out int partnerId)
        {
            partnerId = 0;
            int[] others = API.Players.Keys.Where(id => id != API.LocalPlayerID).ToArray();
            if (others.Length != 1) return null;
            partnerId = others[0];
            return getRemotePlayerPed(partnerId);
        }

        private static float MeasureProximity(Ped a, Ped b, out bool sameVeh, out bool soloInVeh)
        {
            sameVeh = false;
            soloInVeh = false;
            if (a.IsInVehicle() && b.IsInVehicle() &&
                a.CurrentVehicle != null && b.CurrentVehicle != null &&
                a.CurrentVehicle.Exists() && b.CurrentVehicle.Exists() &&
                a.CurrentVehicle.Handle == b.CurrentVehicle.Handle)
            {
                sameVeh = true;
                int occupants = a.CurrentVehicle.PassengerCount + (a.CurrentVehicle.Driver != null && a.CurrentVehicle.Driver.Exists() ? 1 : 0);
                soloInVeh = occupants <= 2;
                return 0f;
            }
            return a.Position.DistanceTo(b.Position);
        }

        private static void PlaySpeech(Ped ped, Ped listener, string speechName, int voiceIndex)
        {
            if (ped == null || !ped.Exists() || string.IsNullOrEmpty(speechName)) return;
            if (PartnerBanterCatalog.IsMutedVoice(voiceIndex)) return;
            if (listener != null && listener.Exists() && ped.Handle != Game.Player.Character.Handle && !ped.IsInVehicle())
            {
                Function.Call(Hash.TASK_LOOK_AT_ENTITY, ped.Handle, listener.Handle, 2200, 0, 2);
            }
            string voiceName = PartnerBanterCatalog.ResolveVoiceName(voiceIndex);
            if (!string.IsNullOrEmpty(voiceName))
            {
                Function.Call(Hash.PLAY_PED_AMBIENT_SPEECH_WITH_VOICE_NATIVE, ped.Handle, speechName, voiceName, SpeechParams, 0);
            }
            else
            {
                Function.Call(Hash.PLAY_PED_AMBIENT_SPEECH_NATIVE, ped.Handle, speechName, SpeechParams, 0);
            }
        }

        private static bool IsTalkControlJustPressed()
        {
            return Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, (int)Control.Talk);
        }

        private static bool IsScriptedConversationBusy()
        {
            return Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING) ||
                   Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
        }

        private static bool IsAnySpeechPlaying(Ped ped)
        {
            return ped != null && ped.Exists() && Function.Call<bool>(Hash.IS_ANY_SPEECH_PLAYING, ped.Handle);
        }

        private static bool IsCombatBusy(Ped ped)
        {
            return ped.IsShooting || ped.IsAiming || ped.IsInMeleeCombat;
        }
    }
}
