using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public class PartnerBanterCatalogTests
    {
        [Fact]
        public void SpeakPacketRoundTripsAndFitsRelayLimit()
        {
            string encoded = PartnerBanterCatalog.EncodeSpeakPacket(true, "GENERIC_HOWS_IT_GOING", PartnerBanterCatalog.VoiceMpMale);
            Assert.True(encoded.Length <= 96);
            int bar = encoded.IndexOf('|');
            Assert.True(bar > 0);
            string dict = encoded.Substring(0, bar);
            string clip = encoded.Substring(bar + 1);

            Assert.True(PartnerBanterCatalog.IsPacket(dict));
            Assert.True(PartnerBanterCatalog.TryDecodeSpeakClip(clip, out BanterSpeakPacket decoded));
            Assert.True(decoded.SpeakerIsPartner);
            Assert.Equal("GENERIC_HOWS_IT_GOING", decoded.SpeechName);
            Assert.Equal(PartnerBanterCatalog.VoiceMpMale, decoded.VoiceIndex);
        }

        [Fact]
        public void RequestPacketRoundTrips()
        {
            string encoded = PartnerBanterCatalog.EncodeRequestPacket();
            int bar = encoded.IndexOf('|');
            Assert.True(PartnerBanterCatalog.IsPacket(encoded.Substring(0, bar)));
            Assert.True(PartnerBanterCatalog.IsRequestClip(encoded.Substring(bar + 1)));
        }

        [Fact]
        public void ResolveVoiceAndProtagonistMapExpectedHashes()
        {
            Assert.Equal(PartnerBanterCatalog.VoiceMpMale, PartnerBanterCatalog.ResolveVoiceIndex(PartnerBanterCatalog.MpMaleFreemodeHash));
            Assert.Equal(PartnerBanterCatalog.VoiceMpFemale, PartnerBanterCatalog.ResolveVoiceIndex(PartnerBanterCatalog.MpFemaleFreemodeHash));
            Assert.Equal(PartnerBanterCatalog.VoiceNative, PartnerBanterCatalog.ResolveVoiceIndex(PartnerBanterCatalog.TrevorModelHash));
            Assert.Equal(5, PartnerBanterCatalog.ResolveVoiceIndex(PartnerBanterCatalog.MpMaleFreemodeHash, 5));
            Assert.True(PartnerBanterCatalog.IsMutedVoice(PartnerBanterCatalog.ResolveVoiceIndex(PartnerBanterCatalog.MpMaleFreemodeHash, PartnerBanterCatalog.VoiceMuted)));
            Assert.Equal(PartnerBanterCatalog.MaxVoiceIndex + 1, PartnerBanterCatalog.GetVoiceDisplayNames().Length);
            Assert.Equal(HostProtagonist.Michael, PartnerBanterCatalog.ResolveHostProtagonist(PartnerBanterCatalog.MichaelModelHash));
            Assert.Equal(HostProtagonist.Franklin, PartnerBanterCatalog.ResolveHostProtagonist(PartnerBanterCatalog.FranklinModelHash));
            Assert.Equal(HostProtagonist.Trevor, PartnerBanterCatalog.ResolveHostProtagonist(PartnerBanterCatalog.TrevorModelHash));
            Assert.Equal(HostProtagonist.Other, PartnerBanterCatalog.ResolveHostProtagonist(PartnerBanterCatalog.MpMaleFreemodeHash));
            for (int v = 1; v < PartnerBanterCatalog.VoiceMuted; v++)
            {
                Assert.False(string.IsNullOrEmpty(PartnerBanterCatalog.ResolveVoiceName(v)));
            }
            Assert.Equal(string.Empty, PartnerBanterCatalog.ResolveVoiceName(PartnerBanterCatalog.VoiceNative));
            Assert.Equal(string.Empty, PartnerBanterCatalog.ResolveVoiceName(PartnerBanterCatalog.VoiceMuted));

            string customPkt = PartnerBanterCatalog.EncodeSpeakPacket(true, "CHAT_RESP", 11);
            int bar = customPkt.IndexOf('|');
            Assert.True(PartnerBanterCatalog.TryDecodeSpeakClip(customPkt.Substring(bar + 1), out BanterSpeakPacket decoded));
            Assert.Equal(11, decoded.VoiceIndex);
        }

        [Fact]
        public void PickConversationIsMultiBeatProtagonistAwareAndAvoidsRepeat()
        {
            int last = -1;
            BanterConversation first = PartnerBanterCatalog.PickConversation(BanterContext.HostManual, HostProtagonist.Franklin, 0, ref last);
            Assert.True(first.Turns.Length >= 3);
            Assert.False(first.Turns[0].SpeakerIsPartner);
            int firstIdx = last;

            BanterConversation second = PartnerBanterCatalog.PickConversation(BanterContext.HostManual, HostProtagonist.Franklin, 0, ref last);
            Assert.NotEqual(firstIdx, last);
            Assert.True(second.Turns.Length >= 3);
            Assert.False(second.Turns[0].SpeakerIsPartner);

            int partnerLast = -1;
            BanterConversation partnerFirst = PartnerBanterCatalog.PickConversation(BanterContext.PartnerManual, HostProtagonist.Michael, 1, ref partnerLast);
            Assert.True(partnerFirst.Turns.Length >= 3);
            Assert.True(partnerFirst.Turns[0].SpeakerIsPartner);

            int trevorLast = -1;
            BanterConversation trevor = PartnerBanterCatalog.PickConversation(BanterContext.Chill, HostProtagonist.Trevor, 0, ref trevorLast);
            Assert.True(trevor.Turns.Length >= 3);

            int michaelLast = -1;
            BanterConversation michael = PartnerBanterCatalog.PickConversation(BanterContext.Chill, HostProtagonist.Michael, 0, ref michaelLast);
            Assert.True(michael.Turns.Length >= 3);

            int chaseLast = -1;
            BanterConversation chase = PartnerBanterCatalog.PickConversation(BanterContext.Chase, HostProtagonist.Franklin, 0, ref chaseLast);
            Assert.True(chase.Turns.Length >= 3);
        }

        [Fact]
        public void TryDecodeRejectsMalformedSpeech()
        {
            Assert.False(PartnerBanterCatalog.TryDecodeSpeakClip("S|X|GENERIC_HI|0", out _));
            Assert.False(PartnerBanterCatalog.TryDecodeSpeakClip("S|H|bad-speech!|0", out _));
            Assert.False(PartnerBanterCatalog.TryDecodeSpeakClip("S|H|GENERIC_HI|abc", out _));
        }
    }
}
