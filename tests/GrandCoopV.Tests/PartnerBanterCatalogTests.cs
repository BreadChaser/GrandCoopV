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
        public void ResolveVoiceMapsFreemodeModelsAndFallsBackToNative()
        {
            Assert.Equal(PartnerBanterCatalog.VoiceMpMale, PartnerBanterCatalog.ResolveVoiceIndex(PartnerBanterCatalog.MpMaleFreemodeHash));
            Assert.Equal(PartnerBanterCatalog.VoiceMpFemale, PartnerBanterCatalog.ResolveVoiceIndex(PartnerBanterCatalog.MpFemaleFreemodeHash));
            Assert.Equal(PartnerBanterCatalog.VoiceNative, PartnerBanterCatalog.ResolveVoiceIndex(0x9B810FA2u));
            Assert.False(string.IsNullOrEmpty(PartnerBanterCatalog.ResolveVoiceName(PartnerBanterCatalog.VoiceMpMale)));
            Assert.False(string.IsNullOrEmpty(PartnerBanterCatalog.ResolveVoiceName(PartnerBanterCatalog.VoiceMpFemale)));
            Assert.Equal(string.Empty, PartnerBanterCatalog.ResolveVoiceName(PartnerBanterCatalog.VoiceNative));
        }

        [Fact]
        public void PickConversationIsMultiBeatAvoidsRepeatAndRespectsManualInitiator()
        {
            int last = -1;
            BanterConversation first = PartnerBanterCatalog.PickConversation(BanterContext.HostManual, 0, ref last);
            Assert.True(first.Turns.Length >= 3);
            Assert.False(first.Turns[0].SpeakerIsPartner);
            int firstIdx = last;

            BanterConversation second = PartnerBanterCatalog.PickConversation(BanterContext.HostManual, 0, ref last);
            Assert.NotEqual(firstIdx, last);
            Assert.True(second.Turns.Length >= 3);
            Assert.False(second.Turns[0].SpeakerIsPartner);

            int partnerLast = -1;
            BanterConversation partnerFirst = PartnerBanterCatalog.PickConversation(BanterContext.PartnerManual, 1, ref partnerLast);
            Assert.True(partnerFirst.Turns.Length >= 3);
            Assert.True(partnerFirst.Turns[0].SpeakerIsPartner);

            int rideLast = -1;
            BanterConversation ride = PartnerBanterCatalog.PickConversation(BanterContext.CarRideStart, 0, ref rideLast);
            Assert.True(ride.Turns.Length >= 3);

            int chaseLast = -1;
            BanterConversation chase = PartnerBanterCatalog.PickConversation(BanterContext.Chase, 0, ref chaseLast);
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
