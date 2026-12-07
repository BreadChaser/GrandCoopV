using System;

namespace GrandCoopV.Core
{
    public enum BanterContext
    {
        Chill = 0,
        DrivingWild = 1,
        HostManual = 2,
        PartnerManual = 3
    }

    public readonly struct BanterExchange
    {
        public string InitiatorSpeech { get; }
        public string ResponderSpeech { get; }
        public bool PartnerInitiates { get; }

        public BanterExchange(string initiatorSpeech, string responderSpeech, bool partnerInitiates)
        {
            InitiatorSpeech = initiatorSpeech ?? string.Empty;
            ResponderSpeech = responderSpeech ?? string.Empty;
            PartnerInitiates = partnerInitiates;
        }
    }

    public readonly struct BanterSpeakPacket
    {
        public bool SpeakerIsPartner { get; }
        public string SpeechName { get; }
        public int VoiceIndex { get; }

        public BanterSpeakPacket(bool speakerIsPartner, string speechName, int voiceIndex)
        {
            SpeakerIsPartner = speakerIsPartner;
            SpeechName = speechName ?? string.Empty;
            VoiceIndex = voiceIndex;
        }
    }

    public static class PartnerBanterCatalog
    {
        public const string PacketDict = "__BNT__";
        public const uint MpMaleFreemodeHash = 0x705E61F2u;
        public const uint MpFemaleFreemodeHash = 0x9C9EFFD8u;

        public const int VoiceNative = 0;
        public const int VoiceMpMale = 1;
        public const int VoiceMpFemale = 2;

        private const string MpMaleVoiceName = "A_M_Y_STWHI_01_WHITE_FULL_01";
        private const string MpFemaleVoiceName = "A_F_Y_HIPSTER_01_WHITE_FULL_01";

        private static readonly BanterExchange[] ChillExchanges =
        {
            new BanterExchange("GENERIC_HI", "GENERIC_HI", false),
            new BanterExchange("GENERIC_HOWS_IT_GOING", "CHAT_RESP", false),
            new BanterExchange("CHAT_STATE", "CHAT_RESP", false),
            new BanterExchange("GENERIC_HI", "GENERIC_HOWS_IT_GOING", true),
            new BanterExchange("GENERIC_HOWS_IT_GOING", "CHAT_RESP", true),
            new BanterExchange("CHAT_STATE", "CHAT_RESP", true),
            new BanterExchange("GENERIC_THANKS", "GENERIC_YES", false),
            new BanterExchange("GENERIC_CHEER", "GENERIC_CHEER", false),
            new BanterExchange("GENERIC_INSULT_MED", "GENERIC_WHATEVER", false),
            new BanterExchange("GENERIC_INSULT_MED", "GENERIC_CURSE_MED", false),
            new BanterExchange("GENERIC_CURSE_MED", "GENERIC_WHATEVER", false),
            new BanterExchange("GENERIC_THANKS", "GENERIC_YES", true)
        };

        private static readonly BanterExchange[] HostManualExchanges =
        {
            new BanterExchange("GENERIC_HI", "GENERIC_HI", false),
            new BanterExchange("GENERIC_HOWS_IT_GOING", "CHAT_RESP", false),
            new BanterExchange("CHAT_STATE", "CHAT_RESP", false),
            new BanterExchange("GENERIC_THANKS", "GENERIC_YES", false),
            new BanterExchange("GENERIC_CHEER", "GENERIC_CHEER", false),
            new BanterExchange("GENERIC_INSULT_MED", "GENERIC_WHATEVER", false),
            new BanterExchange("GENERIC_INSULT_MED", "GENERIC_CURSE_MED", false),
            new BanterExchange("GENERIC_CURSE_MED", "GENERIC_WHATEVER", false)
        };

        private static readonly BanterExchange[] PartnerManualExchanges =
        {
            new BanterExchange("GENERIC_HI", "GENERIC_HOWS_IT_GOING", true),
            new BanterExchange("GENERIC_HOWS_IT_GOING", "CHAT_RESP", true),
            new BanterExchange("CHAT_STATE", "CHAT_RESP", true),
            new BanterExchange("GENERIC_THANKS", "GENERIC_YES", true),
            new BanterExchange("GENERIC_CHEER", "GENERIC_CHEER", true),
            new BanterExchange("GENERIC_CURSE_MED", "GENERIC_WHATEVER", true)
        };

        private static readonly BanterExchange[] DrivingWildExchanges =
        {
            new BanterExchange("CRASH_CAR", "GENERIC_SHOCKED_MED", false),
            new BanterExchange("GENERIC_CURSE_MED", "GENERIC_FRIGHTENED_MED", false),
            new BanterExchange("GENERIC_SHOCKED_MED", "GENERIC_CURSE_MED", true)
        };

        public static bool IsPacket(string dict)
        {
            return string.Equals(dict, PacketDict, StringComparison.Ordinal);
        }

        public static int ResolveVoiceIndex(uint modelHash)
        {
            if (modelHash == MpMaleFreemodeHash) return VoiceMpMale;
            if (modelHash == MpFemaleFreemodeHash) return VoiceMpFemale;
            return VoiceNative;
        }

        public static string ResolveVoiceName(int voiceIndex)
        {
            if (voiceIndex == VoiceMpMale) return MpMaleVoiceName;
            if (voiceIndex == VoiceMpFemale) return MpFemaleVoiceName;
            return string.Empty;
        }

        public static BanterExchange PickExchange(BanterContext context, int seed, ref int lastIndex)
        {
            BanterExchange[] pool = GetPool(context);
            if (pool.Length == 0) return new BanterExchange("GENERIC_HI", "GENERIC_HI", false);
            int idx = Math.Abs(seed) % pool.Length;
            if (pool.Length > 1 && idx == lastIndex)
            {
                idx = (idx + 1) % pool.Length;
            }
            lastIndex = idx;
            return pool[idx];
        }

        public static string EncodeRequestPacket()
        {
            return PacketDict + "|R";
        }

        public static string EncodeSpeakPacket(bool speakerIsPartner, string speechName, int voiceIndex)
        {
            string role = speakerIsPartner ? "P" : "H";
            string safeSpeech = SanitizeSpeech(speechName);
            int safeVoice = voiceIndex == VoiceMpMale || voiceIndex == VoiceMpFemale ? voiceIndex : VoiceNative;
            return PacketDict + "|S|" + role + "|" + safeSpeech + "|" + safeVoice;
        }

        public static bool IsRequestClip(string clip)
        {
            return string.Equals(clip, "R", StringComparison.Ordinal);
        }

        public static bool TryDecodeSpeakClip(string clip, out BanterSpeakPacket packet)
        {
            packet = default;
            if (string.IsNullOrEmpty(clip)) return false;
            string[] parts = clip.Split('|');
            if (parts.Length != 4 || !string.Equals(parts[0], "S", StringComparison.Ordinal)) return false;

            bool speakerIsPartner;
            if (string.Equals(parts[1], "P", StringComparison.Ordinal)) speakerIsPartner = true;
            else if (string.Equals(parts[1], "H", StringComparison.Ordinal)) speakerIsPartner = false;
            else return false;

            string speech = SanitizeSpeech(parts[2]);
            if (string.IsNullOrEmpty(speech)) return false;

            if (!int.TryParse(parts[3], out int voiceIdx)) return false;
            if (voiceIdx < VoiceNative || voiceIdx > VoiceMpFemale) voiceIdx = VoiceNative;

            packet = new BanterSpeakPacket(speakerIsPartner, speech, voiceIdx);
            return true;
        }

        private static BanterExchange[] GetPool(BanterContext context)
        {
            switch (context)
            {
                case BanterContext.DrivingWild: return DrivingWildExchanges;
                case BanterContext.HostManual: return HostManualExchanges;
                case BanterContext.PartnerManual: return PartnerManualExchanges;
                default: return ChillExchanges;
            }
        }

        private static string SanitizeSpeech(string speech)
        {
            if (string.IsNullOrWhiteSpace(speech)) return string.Empty;
            string trimmed = speech.Trim();
            if (trimmed.Length > 40) trimmed = trimmed.Substring(0, 40);
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                bool ok = (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
                if (!ok) return string.Empty;
            }
            return trimmed;
        }
    }
}
