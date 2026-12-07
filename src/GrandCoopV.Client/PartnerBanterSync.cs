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
        private const float AutoMaxDist = 12.0f;
        private const float ManualMaxDist = 16.0f;
        private const float OnFootTalkDist = 10.0f;
        private const double ManualCooldownSec = 5.0;
        private const double CrashCooldownSec = 15.0;
        private const double MinReplyDelaySec = 1.1;
        private const double MaxReplyDelaySec = 3.2;
        private const double PostSpeechPauseSec = 0.45;

        private readonly Random _rng = new Random();
        private DateTime _nextAutoBanterUtc = DateTime.UtcNow.AddSeconds(18);
        private DateTime _lastBanterUtc = DateTime.MinValue;
        private DateTime _lastCrashBanterUtc = DateTime.MinValue;
        private DateTime _lastPartnerReqUtc = DateTime.MinValue;
        private float _lastVehSpeed;
        private int _lastExchangeIndex = -1;

        private bool _pendingReply;
        private bool _replySpeakerIsPartner;
        private string _replySpeech = string.Empty;
        private int _replyVoiceIndex;
        private DateTime _beat1SentUtc = DateTime.MinValue;
        private DateTime _initiatorQuietSinceUtc = DateTime.MinValue;

        public void Reset()
        {
            _pendingReply = false;
            _replySpeech = string.Empty;
            _lastVehSpeed = 0f;
            _nextAutoBanterUtc = DateTime.UtcNow.AddSeconds(15);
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
                _pendingReply = false;
                _lastVehSpeed = 0f;
                return;
            }

            if (IsScriptedConversationBusy())
            {
                _pendingReply = false;
                return;
            }

            Ped partner = FindSoloPartnerPed(getRemotePlayerPed);
            if (partner == null || !partner.Exists() || partner.IsDead || partner.IsRagdoll)
            {
                _pendingReply = false;
                _lastVehSpeed = 0f;
                return;
            }

            if (_pendingReply)
            {
                TickPendingReply(me, partner, now, sendRelay);
                return;
            }

            bool sameVeh;
            bool soloInVeh;
            float dist = MeasureProximity(me, partner, out sameVeh, out soloInVeh);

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
                    StartExchange(me, partner, BanterContext.DrivingWild, now, sendRelay);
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
                StartExchange(me, partner, BanterContext.HostManual, now, sendRelay);
                return;
            }

            bool inMission = Game.IsMissionActive;
            if (!inMission && now >= _nextAutoBanterUtc &&
                ((sameVeh && soloInVeh) || (!sameVeh && dist <= AutoMaxDist)) &&
                !IsCombatBusy(me) && !IsAnySpeechPlaying(me) && !IsAnySpeechPlaying(partner))
            {
                StartExchange(me, partner, BanterContext.Chill, now, sendRelay);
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

            Ped host = hostPlayerId != 0 ? getRemotePlayerPed(hostPlayerId) : FindSoloPartnerPed(getRemotePlayerPed);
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
                if (_pendingReply || (now - _lastBanterUtc).TotalSeconds < ManualCooldownSec) return;
                Ped partner = FindSoloPartnerPed(getRemotePlayerPed);
                if (partner == null || !partner.Exists() || partner.IsDead) return;

                bool sameVeh;
                bool soloInVeh;
                float dist = MeasureProximity(me, partner, out sameVeh, out soloInVeh);
                if (!sameVeh && dist > ManualMaxDist) return;
                if (sameVeh && !soloInVeh) return;

                StartExchange(me, partner, BanterContext.HostManual, now, sendRelay);
            }
            else
            {
                if ((now - _lastPartnerReqUtc).TotalSeconds < ManualCooldownSec) return;
                Ped host = hostPlayerId != 0 ? getRemotePlayerPed(hostPlayerId) : FindSoloPartnerPed(getRemotePlayerPed);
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
                if (_pendingReply || (now - _lastBanterUtc).TotalSeconds < ManualCooldownSec) return;
                Ped partner = getRemotePlayerPed(senderId);
                if (partner == null || !partner.Exists() || partner.IsDead) return;

                bool sameVeh;
                bool soloInVeh;
                float dist = MeasureProximity(me, partner, out sameVeh, out soloInVeh);
                if (!sameVeh && dist > ManualMaxDist) return;
                if (sameVeh && !soloInVeh) return;

                StartExchange(me, partner, BanterContext.PartnerManual, now, sendRelay);
                return;
            }

            if (hostPlayerId != 0 && senderId != hostPlayerId) return;
            if (!PartnerBanterCatalog.TryDecodeSpeakClip(clip, out BanterSpeakPacket pkt)) return;

            Ped speaker = pkt.SpeakerIsPartner ? me : getRemotePlayerPed(senderId);
            if (speaker == null || !speaker.Exists() || speaker.IsDead) return;
            PlaySpeech(speaker, pkt.SpeechName, pkt.VoiceIndex);
        }

        private void StartExchange(Ped host, Ped partner, BanterContext context, DateTime now, Action<string> sendRelay)
        {
            BanterExchange ex = PartnerBanterCatalog.PickExchange(context, _rng.Next(0, 10000), ref _lastExchangeIndex);
            int partnerVoice = PartnerBanterCatalog.ResolveVoiceIndex(unchecked((uint)partner.Model.Hash));
            int hostVoice = PartnerBanterCatalog.ResolveVoiceIndex(unchecked((uint)host.Model.Hash));

            bool firstIsPartner = ex.PartnerInitiates;
            Ped firstPed = firstIsPartner ? partner : host;
            int firstVoice = firstIsPartner ? partnerVoice : hostVoice;

            PlaySpeech(firstPed, ex.InitiatorSpeech, firstVoice);
            sendRelay(PartnerBanterCatalog.EncodeSpeakPacket(firstIsPartner, ex.InitiatorSpeech, firstVoice));

            _pendingReply = true;
            _replySpeakerIsPartner = !firstIsPartner;
            _replySpeech = ex.ResponderSpeech;
            _replyVoiceIndex = _replySpeakerIsPartner ? partnerVoice : hostVoice;
            _beat1SentUtc = now;
            _initiatorQuietSinceUtc = DateTime.MinValue;
            _lastBanterUtc = now;
            _nextAutoBanterUtc = now.AddSeconds(_rng.Next(36, 62));
        }

        private void TickPendingReply(Ped host, Ped partner, DateTime now, Action<string> sendRelay)
        {
            double elapsed = (now - _beat1SentUtc).TotalSeconds;
            if (elapsed < MinReplyDelaySec) return;

            Ped initiator = _replySpeakerIsPartner ? host : partner;
            bool initiatorStillTalking = IsAnySpeechPlaying(initiator);
            if (!initiatorStillTalking)
            {
                if (_initiatorQuietSinceUtc == DateTime.MinValue) _initiatorQuietSinceUtc = now;
            }
            else
            {
                _initiatorQuietSinceUtc = DateTime.MinValue;
            }

            bool quietLongEnough = _initiatorQuietSinceUtc != DateTime.MinValue &&
                                   (now - _initiatorQuietSinceUtc).TotalSeconds >= PostSpeechPauseSec;
            if (!quietLongEnough && elapsed < MaxReplyDelaySec) return;

            _pendingReply = false;
            Ped responder = _replySpeakerIsPartner ? partner : host;
            PlaySpeech(responder, _replySpeech, _replyVoiceIndex);
            sendRelay(PartnerBanterCatalog.EncodeSpeakPacket(_replySpeakerIsPartner, _replySpeech, _replyVoiceIndex));
        }

        private static Ped FindSoloPartnerPed(Func<int, Ped> getRemotePlayerPed)
        {
            int[] others = API.Players.Keys.Where(id => id != API.LocalPlayerID).ToArray();
            if (others.Length != 1) return null;
            return getRemotePlayerPed(others[0]);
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

        private static void PlaySpeech(Ped ped, string speechName, int voiceIndex)
        {
            if (ped == null || !ped.Exists() || string.IsNullOrEmpty(speechName)) return;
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
