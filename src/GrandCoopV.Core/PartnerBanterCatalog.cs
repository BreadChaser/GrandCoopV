using System;

namespace GrandCoopV.Core
{
    public enum BanterContext
    {
        Chill = 0,
        DrivingWild = 1,
        HostManual = 2,
        PartnerManual = 3,
        CarRideStart = 4,
        Chase = 5
    }

    public enum HostProtagonist
    {
        Other = 0,
        Michael = 1,
        Franklin = 2,
        Trevor = 3
    }

    public readonly struct BanterTurn
    {
        public bool SpeakerIsPartner { get; }
        public string SpeechName { get; }

        public BanterTurn(bool speakerIsPartner, string speechName)
        {
            SpeakerIsPartner = speakerIsPartner;
            SpeechName = speechName ?? string.Empty;
        }
    }

    public readonly struct BanterConversation
    {
        public BanterTurn[] Turns { get; }

        public BanterConversation(params BanterTurn[] turns)
        {
            Turns = turns ?? Array.Empty<BanterTurn>();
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
        public const uint MichaelModelHash = 0x0D7114C9u;
        public const uint FranklinModelHash = 0x9B22DBAFu;
        public const uint TrevorModelHash = 0x9B810FA2u;

        public const int VoiceNative = 0;
        public const int VoiceMpMale = 1;
        public const int VoiceMpFemale = 9;
        public const int VoiceMuted = 13;
        public const int MaxVoiceIndex = 13;

        private static readonly string[] VoiceDisplayNames =
        {
            "Auto (Match Gender)",
            "Male - Street Casual",
            "Male - Street Deep",
            "Male - Gang / Tough",
            "Male - Latino / Vagos",
            "Male - Biker / Gruff",
            "Male - Hipster / Chill",
            "Male - Business",
            "Male - Country / Raspy",
            "Female - Casual",
            "Female - Tough / Street",
            "Female - Business",
            "Female - Beach / Chill",
            "Silent (Muted)"
        };

        private static readonly string[] VoiceBankNames =
        {
            string.Empty,
            "A_M_Y_STWHI_01_WHITE_FULL_01",
            "A_M_Y_STBLA_01_BLACK_FULL_01",
            "G_M_Y_FAMCA_01_BLACK_FULL_01",
            "G_M_Y_MEXGOON_01_LATINO_FULL_01",
            "G_M_Y_LOST_01_WHITE_FULL_01",
            "A_M_Y_HIPSTER_01_WHITE_FULL_01",
            "A_M_Y_BUSINESS_01_WHITE_FULL_01",
            "A_M_M_SALTON_01_WHITE_FULL_01",
            "A_F_Y_HIPSTER_01_WHITE_FULL_01",
            "A_F_Y_EASTSA_01_LATINO_FULL_01",
            "A_F_Y_BUSINESS_01_WHITE_FULL_01",
            "A_F_Y_BEACH_01_WHITE_FULL_01",
            string.Empty
        };

        private static BanterTurn H(string speech) => new BanterTurn(false, speech);
        private static BanterTurn P(string speech) => new BanterTurn(true, speech);

        // All speech names below are verified present on Michael/Franklin/Trevor and *_FULL_01 freemode banks.
        private static readonly BanterConversation[] FranklinChill =
        {
            new BanterConversation(H("GENERIC_HI"), P("GENERIC_HOWS_IT_GOING"), H("CHAT_RESP"), P("GENERIC_YES")),
            new BanterConversation(H("CHAT_STATE"), P("CHAT_RESP"), H("CHAT_STATE"), P("GENERIC_YES")),
            new BanterConversation(P("GENERIC_HOWS_IT_GOING"), H("CHAT_RESP"), P("CHAT_STATE"), H("GENERIC_WHATEVER")),
            new BanterConversation(H("GENERIC_HOWS_IT_GOING"), P("CHAT_STATE"), H("CHAT_RESP"), P("GENERIC_THANKS")),
            new BanterConversation(P("CHAT_STATE"), H("CHAT_RESP"), P("CHAT_STATE"), H("GENERIC_YES")),
            new BanterConversation(H("CHAT_STATE"), P("GENERIC_NO"), H("GENERIC_WHATEVER"), P("CHAT_RESP")),
            new BanterConversation(H("GENERIC_INSULT_MED"), P("GENERIC_SHOCKED_MED"), H("APOLOGY_NO_TROUBLE"), P("GENERIC_WHATEVER")),
            new BanterConversation(P("GENERIC_HI"), H("GENERIC_HOWS_IT_GOING"), P("CHAT_RESP"), H("GENERIC_YES")),
            new BanterConversation(H("GENERIC_THANKS"), P("GENERIC_YES"), H("CHAT_STATE"), P("CHAT_RESP")),
            new BanterConversation(H("GENERIC_CURSE_MED"), P("CHAT_RESP"), H("GENERIC_CURSE_MED"), P("GENERIC_WHATEVER")),
            new BanterConversation(P("GENERIC_INSULT_MED"), H("GENERIC_WHATEVER"), P("APOLOGY_NO_TROUBLE"), H("GENERIC_YES")),
            new BanterConversation(H("BUMP"), P("APOLOGY_NO_TROUBLE"), H("GENERIC_THANKS"))
        };

        private static readonly BanterConversation[] MichaelChill =
        {
            new BanterConversation(H("CHAT_STATE"), P("CHAT_RESP"), H("GENERIC_WHATEVER"), P("CHAT_RESP")),
            new BanterConversation(P("GENERIC_HOWS_IT_GOING"), H("GENERIC_CURSE_MED"), P("GENERIC_SHOCKED_MED"), H("APOLOGY_NO_TROUBLE")),
            new BanterConversation(H("GENERIC_HI"), P("GENERIC_HOWS_IT_GOING"), H("CHAT_STATE"), P("GENERIC_YES")),
            new BanterConversation(H("GENERIC_INSULT_MED"), P("GENERIC_WHATEVER"), H("CHAT_RESP"), P("GENERIC_NO")),
            new BanterConversation(P("CHAT_STATE"), H("GENERIC_NO"), P("GENERIC_WHATEVER"), H("GENERIC_CURSE_MED")),
            new BanterConversation(H("GENERIC_CURSE_MED"), P("CHAT_RESP"), H("CHAT_STATE"), P("GENERIC_YES")),
            new BanterConversation(P("GENERIC_HI"), H("CHAT_RESP"), P("CHAT_STATE"), H("GENERIC_WHATEVER")),
            new BanterConversation(H("GENERIC_THANKS"), P("GENERIC_YES"), H("CHAT_RESP")),
            new BanterConversation(H("PROVOKE_GENERIC"), P("GENERIC_SHOCKED_MED"), H("GENERIC_WHATEVER"), P("GENERIC_NO")),
            new BanterConversation(P("CHAT_STATE"), H("CHAT_RESP"), P("GENERIC_THANKS"), H("GENERIC_YES"))
        };

        private static readonly BanterConversation[] TrevorChill =
        {
            new BanterConversation(H("GENERIC_INSULT_HIGH"), P("GENERIC_SHOCKED_MED"), H("PROVOKE_GENERIC"), P("APOLOGY_NO_TROUBLE")),
            new BanterConversation(H("PROVOKE_GENERIC"), P("CHALLENGE_ACCEPTED_GENERIC"), H("GENERIC_INSULT_MED"), P("GENERIC_WHATEVER")),
            new BanterConversation(P("GENERIC_HOWS_IT_GOING"), H("GENERIC_CURSE_HIGH"), P("GENERIC_FRIGHTENED_MED"), H("CHAT_RESP")),
            new BanterConversation(H("GENERIC_HI"), P("GENERIC_HOWS_IT_GOING"), H("GENERIC_INSULT_MED"), P("GENERIC_CURSE_MED"), H("GENERIC_YES")),
            new BanterConversation(H("CHAT_STATE"), P("CHAT_RESP"), H("GENERIC_CURSE_MED"), P("GENERIC_WHATEVER")),
            new BanterConversation(P("CHAT_STATE"), H("GENERIC_NO"), P("GENERIC_CURSE_MED"), H("PROVOKE_GENERIC")),
            new BanterConversation(H("GENERIC_INSULT_MED"), P("GENERIC_CURSE_MED"), H("CHALLENGE_ACCEPTED_GENERIC"), P("APOLOGY_NO_TROUBLE")),
            new BanterConversation(P("GENERIC_HI"), H("GENERIC_INSULT_MED"), P("GENERIC_WHATEVER"), H("GENERIC_THANKS")),
            new BanterConversation(H("GENERIC_CURSE_HIGH"), P("GENERIC_SHOCKED_HIGH"), H("APOLOGY_NO_TROUBLE"), P("GENERIC_YES")),
            new BanterConversation(H("CHAT_STATE"), P("GENERIC_YES"), H("CHAT_RESP"), P("CHAT_STATE"))
        };

        private static readonly BanterConversation[] CarRideStartConversations =
        {
            new BanterConversation(H("GENERIC_HI"), P("GENERIC_HOWS_IT_GOING"), H("CHAT_RESP"), P("GENERIC_YES")),
            new BanterConversation(P("GENERIC_HI"), H("CHAT_STATE"), P("CHAT_RESP"), H("GENERIC_YES")),
            new BanterConversation(H("CHAT_STATE"), P("CHAT_RESP"), H("CHAT_STATE"), P("GENERIC_WHATEVER")),
            new BanterConversation(H("GENERIC_HOWS_IT_GOING"), P("CHAT_RESP"), H("CHAT_STATE"), P("GENERIC_YES")),
            new BanterConversation(P("GENERIC_HOWS_IT_GOING"), H("CHAT_RESP"), P("CHAT_STATE"), H("GENERIC_THANKS")),
            new BanterConversation(H("GENERIC_THANKS"), P("GENERIC_YES"), H("CHAT_STATE"), P("CHAT_RESP"))
        };

        private static readonly BanterConversation[] HostManualConversations =
        {
            new BanterConversation(H("GENERIC_HI"), P("GENERIC_HOWS_IT_GOING"), H("CHAT_RESP"), P("GENERIC_YES")),
            new BanterConversation(H("CHAT_STATE"), P("CHAT_RESP"), H("CHAT_STATE"), P("GENERIC_YES")),
            new BanterConversation(H("GENERIC_HOWS_IT_GOING"), P("CHAT_STATE"), H("CHAT_RESP"), P("GENERIC_WHATEVER")),
            new BanterConversation(H("GENERIC_INSULT_MED"), P("GENERIC_SHOCKED_MED"), H("APOLOGY_NO_TROUBLE"), P("GENERIC_WHATEVER")),
            new BanterConversation(H("PROVOKE_GENERIC"), P("CHALLENGE_ACCEPTED_GENERIC"), H("GENERIC_CURSE_MED"), P("GENERIC_WHATEVER")),
            new BanterConversation(H("GENERIC_THANKS"), P("GENERIC_YES"), H("CHAT_STATE"), P("CHAT_RESP")),
            new BanterConversation(H("GENERIC_CURSE_MED"), P("CHAT_RESP"), H("GENERIC_WHATEVER"), P("GENERIC_YES")),
            new BanterConversation(H("CHAT_STATE"), P("GENERIC_NO"), H("GENERIC_INSULT_MED"), P("GENERIC_CURSE_MED"))
        };

        private static readonly BanterConversation[] PartnerManualConversations =
        {
            new BanterConversation(P("GENERIC_HI"), H("GENERIC_HOWS_IT_GOING"), P("CHAT_RESP"), H("GENERIC_YES")),
            new BanterConversation(P("GENERIC_HOWS_IT_GOING"), H("CHAT_STATE"), P("CHAT_RESP"), H("GENERIC_WHATEVER")),
            new BanterConversation(P("CHAT_STATE"), H("CHAT_RESP"), P("CHAT_STATE"), H("GENERIC_YES")),
            new BanterConversation(P("GENERIC_THANKS"), H("GENERIC_YES"), P("CHAT_STATE"), H("CHAT_RESP")),
            new BanterConversation(P("GENERIC_INSULT_MED"), H("GENERIC_CURSE_MED"), P("APOLOGY_NO_TROUBLE"), H("GENERIC_WHATEVER")),
            new BanterConversation(P("PROVOKE_GENERIC"), H("CHALLENGE_ACCEPTED_GENERIC"), P("GENERIC_FRIGHTENED_MED"), H("GENERIC_WHATEVER")),
            new BanterConversation(P("GENERIC_CURSE_MED"), H("CHAT_RESP"), P("GENERIC_WHATEVER"), H("GENERIC_YES"))
        };

        private static readonly BanterConversation[] DrivingWildConversations =
        {
            new BanterConversation(H("GENERIC_CURSE_HIGH"), P("GENERIC_SHOCKED_HIGH"), H("APOLOGY_NO_TROUBLE"), P("GENERIC_CURSE_MED")),
            new BanterConversation(P("GENERIC_SHOCKED_HIGH"), H("GENERIC_CURSE_MED"), P("GENERIC_FRIGHTENED_MED"), H("GENERIC_WHATEVER")),
            new BanterConversation(H("GENERIC_CURSE_MED"), P("GENERIC_FRIGHTENED_HIGH"), H("GENERIC_INSULT_MED"), P("GENERIC_CURSE_MED")),
            new BanterConversation(P("GENERIC_CURSE_HIGH"), H("APOLOGY_NO_TROUBLE"), P("GENERIC_SHOCKED_MED"), H("CHAT_RESP"))
        };

        private static readonly BanterConversation[] ChaseConversations =
        {
            new BanterConversation(H("GENERIC_CURSE_HIGH"), P("GENERIC_FRIGHTENED_MED"), H("PROVOKE_GENERIC"), P("GENERIC_CURSE_MED")),
            new BanterConversation(P("GENERIC_SHOCKED_HIGH"), H("GENERIC_CURSE_MED"), P("GENERIC_FRIGHTENED_MED"), H("GENERIC_YES")),
            new BanterConversation(H("PROVOKE_GENERIC"), P("GENERIC_CURSE_HIGH"), H("GENERIC_CURSE_HIGH"), P("GENERIC_YES")),
            new BanterConversation(P("GENERIC_CURSE_MED"), H("CHAT_RESP"), P("GENERIC_SHOCKED_MED"), H("GENERIC_CURSE_HIGH"))
        };

        public static bool IsPacket(string dict)
        {
            return string.Equals(dict, PacketDict, StringComparison.Ordinal);
        }

        public static HostProtagonist ResolveHostProtagonist(uint modelHash)
        {
            if (modelHash == MichaelModelHash) return HostProtagonist.Michael;
            if (modelHash == FranklinModelHash) return HostProtagonist.Franklin;
            if (modelHash == TrevorModelHash) return HostProtagonist.Trevor;
            return HostProtagonist.Other;
        }

        public static string[] GetVoiceDisplayNames()
        {
            var copy = new string[VoiceDisplayNames.Length];
            Array.Copy(VoiceDisplayNames, copy, VoiceDisplayNames.Length);
            return copy;
        }

        public static bool IsMutedVoice(int voiceIndex)
        {
            return voiceIndex == VoiceMuted;
        }

        public static int ResolveVoiceIndex(uint modelHash, int preferredVoice = 0)
        {
            if (preferredVoice > 0 && preferredVoice <= MaxVoiceIndex) return preferredVoice;
            if (modelHash == MpMaleFreemodeHash) return VoiceMpMale;
            if (modelHash == MpFemaleFreemodeHash) return VoiceMpFemale;
            return VoiceNative;
        }

        public static string ResolveVoiceName(int voiceIndex)
        {
            if (voiceIndex <= 0 || voiceIndex >= VoiceBankNames.Length) return string.Empty;
            return VoiceBankNames[voiceIndex];
        }

        public static BanterConversation PickConversation(
            BanterContext context,
            HostProtagonist protagonist,
            int seed,
            ref int lastIndex)
        {
            BanterConversation[] pool = GetPool(context, protagonist);
            if (pool.Length == 0) return new BanterConversation(H("GENERIC_HI"), P("GENERIC_HI"));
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
            int safeVoice = (voiceIndex >= VoiceNative && voiceIndex <= MaxVoiceIndex) ? voiceIndex : VoiceNative;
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
            if (voiceIdx < VoiceNative || voiceIdx > MaxVoiceIndex) voiceIdx = VoiceNative;

            packet = new BanterSpeakPacket(speakerIsPartner, speech, voiceIdx);
            return true;
        }

        private static BanterConversation[] GetPool(BanterContext context, HostProtagonist protagonist)
        {
            switch (context)
            {
                case BanterContext.DrivingWild: return DrivingWildConversations;
                case BanterContext.HostManual: return HostManualConversations;
                case BanterContext.PartnerManual: return PartnerManualConversations;
                case BanterContext.CarRideStart: return CarRideStartConversations;
                case BanterContext.Chase: return ChaseConversations;
                default:
                    if (protagonist == HostProtagonist.Trevor) return TrevorChill;
                    if (protagonist == HostProtagonist.Michael) return MichaelChill;
                    return FranklinChill;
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
