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
        public void PickExchangeAvoidsImmediateRepeatAndRespectsManualInitiator()
        {
            int last = -1;
            BanterExchange first = PartnerBanterCatalog.PickExchange(BanterContext.HostManual, 0, ref last);
            Assert.False(first.PartnerInitiates);
            int firstIdx = last;
            BanterExchange second = PartnerBanterCatalog.PickExchange(BanterContext.HostManual, 0, ref last);
            Assert.NotEqual(firstIdx, last);
            Assert.False(second.PartnerInitiates);

            int partnerLast = -1;
            BanterExchange partnerFirst = PartnerBanterCatalog.PickExchange(BanterContext.PartnerManual, 2, ref partnerLast);
            Assert.True(partnerFirst.PartnerInitiates);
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
