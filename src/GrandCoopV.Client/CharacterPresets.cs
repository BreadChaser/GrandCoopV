using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows.Forms;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using LemonUI;
using LemonUI.Menus;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    public partial class StoryCoopCharacterStudio
    {
        private const int CHAR_STUDIO_VER = CoopVersion.ProtocolVersion;

        private const int EVT_ROLE = CoopEvents.Role;
        private const int EVT_CHAR_SAVE = CoopEvents.CharSave;
        private const int EVT_CHAR_REQ = CoopEvents.CharReq;
        private const int EVT_CHAR_LOAD = CoopEvents.CharLoad;
        private const int EVT_CHAR_SYNC = CoopEvents.CharSync;

        private static readonly int HashFreemodeMale = unchecked((int)PedHash.FreemodeMale01);
        private static readonly int HashFreemodeFemale = unchecked((int)PedHash.FreemodeFemale01);
        private static readonly int HashMichael = unchecked((int)PedHash.Michael);
        private static readonly int HashFranklin = unchecked((int)PedHash.Franklin);
        private static readonly int HashTrevor = unchecked((int)PedHash.Trevor);

        private static readonly int[] ClothingComponentIds = new int[] { 1, 3, 4, 5, 6, 7, 8, 9, 11 };
        private static readonly int[] PropSlotIds = new int[] { 0, 1, 2, 6, 7 };

        private static readonly string[] TabNames = new string[]
        {
            "Presets",
            "Face & Hair",
            "Clothing",
            "Gear",
            "Props"
        };

        private static readonly string[] StoryPedNames = new string[]
        {
            "Michael",
            "Franklin",
            "Trevor"
        };

        private static readonly string[] ParentNames = new string[]
        {
            "Benjamin", "Daniel", "Joshua", "Noah", "Andrew", "Juan", "Alex", "Isaac",
            "Evan", "Ethan", "Vincent", "Angel", "Diego", "Adrian", "Gabriel", "Michael",
            "Santiago", "Kevin", "Louis", "Samuel", "Anthony", "Hannah", "Audrey", "Jasmine",
            "Giselle", "Amelia", "Isabella", "Zoe", "Ava", "Camila", "Violet", "Sophia",
            "Evelyn", "Nicole", "Ashley", "Grace", "Brianna", "Natalie", "Olivia", "Elizabeth",
            "Charlotte", "Emma", "Claude", "Niko", "John", "Misty"
        };

        private static readonly string[] EyeColorNames = new string[]
        {
            "Green", "Emerald", "Light Blue", "Ocean Blue", "Light Brown", "Dark Brown",
            "Hazel", "Dark Gray", "Light Gray", "Pink", "Yellow", "Purple", "Blackout",
            "Shades of Gray", "Tequila Sunrise", "Atomic", "Warp", "ECola", "Space Ranger",
            "Ying Yang", "Bullseye", "Lizard", "Dragon", "Extra Terrestrial", "Goat",
            "Smiley", "Possessed", "Demon", "Infected", "Alien", "Undead", "Zombie"
        };

        /// <summary>
        /// Public hook so CoopMenu.cs (or any other script) can open the F6 Character Studio in one line.
        /// </summary>
        public static Action OpenStudioAction;

        /// <summary>
        /// Shared status flag so OutfitSync.cs yields immediately whenever local or remote players use custom Freemode characters.
        /// </summary>
        public static bool IsLocalFreemodeActive { get; private set; }

        private static readonly object _sharedFreemodeLock = new object();
        private static readonly HashSet<int> _sharedFreemodePlayerIds = new HashSet<int>();
        private static readonly Dictionary<int, int> _sharedVoiceByPlayerId = new Dictionary<int, int>();

        public static int GetVoicePreference(int playerId)
        {
            if (playerId == 0) return 0;
            lock (_sharedFreemodeLock)
            {
                return _sharedVoiceByPlayerId.TryGetValue(playerId, out int voice) ? voice : 0;
            }
        }

        public static bool HasFreemodeProfile(int playerId)
        {
            if (playerId <= 0) return false;
            try
            {
                if (IsLocalFreemodeActive && playerId == API.LocalPlayerID)
                    return true;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopCharacterStudio.HasFreemodeProfile", coopEx); }
            lock (_sharedFreemodeLock)
            {
                return _sharedFreemodePlayerIds.Contains(playerId);
            }
        }

        private sealed class CharProfile
        {
            public bool Enabled = false;
            public int Gender = 0; // 0 = Male (mp_m_freemode_01), 1 = Female (mp_f_freemode_01)
            public int StoryPed = 0; // 0 = Michael, 1 = Franklin, 2 = Trevor
            public int Voice = 0; // 0 = Auto (Match Gender), 1..12 = GTA voice banks, 13 = Silent

            // Face heritage (0..45) & blend (0..100)
            public int Father = 0;
            public int Mother = 21;
            public int ShapeMix = 50;
            public int SkinMix = 50;

            // Hair & eyes
            public int HairDrawable = 12;
            public int HairColor = 1;
            public int HairHighlight = 2;
            public int EyeColor = 0;

            // Head overlays
            public int Beard = 1; // -1 = None, 0..28
            public int BeardColor = 1;
            public int Eyebrows = 1; // 0..33
            public int EyebrowColor = 1;
            public int Makeup = -1; // -1 = None, 0..74
            public int Lipstick = -1; // -1 = None, 0..9
            public int LipstickColor = 0;

            // Components: indices 0..11 (we serialize 1, 3, 4, 5, 6, 7, 8, 9, 11)
            public int[] CompDraw = new int[12];
            public int[] CompTex = new int[12];

            // Props: indices 0..7 (we serialize 0, 1, 2, 6, 7; -1 = None)
            public int[] PropDraw = new int[] { -1, -1, -1, -1, -1, -1, -1, -1 };
            public int[] PropTex = new int[8];

            public int TargetModelHash
            {
                get
                {
                    if (Enabled)
                    {
                        return Gender == 1 ? HashFreemodeFemale : HashFreemodeMale;
                    }
                    if (StoryPed == 1) return HashFranklin;
                    if (StoryPed == 2) return HashTrevor;
                    return HashMichael;
                }
            }

            public string Serialize()
            {
                StringBuilder sb = new StringBuilder(256);
                sb.Append("v=1");
                sb.Append(";en=").Append(Enabled ? 1 : 0);
                sb.Append(";g=").Append(Gender);
                sb.Append(";sp=").Append(StoryPed);
                sb.Append(";vc=").Append(Voice);
                sb.Append(";fa=").Append(Father);
                sb.Append(";mo=").Append(Mother);
                sb.Append(";sm=").Append(ShapeMix);
                sb.Append(";sk=").Append(SkinMix);
                sb.Append(";hd=").Append(HairDrawable);
                sb.Append(";hc=").Append(HairColor);
                sb.Append(";hh=").Append(HairHighlight);
                sb.Append(";ec=").Append(EyeColor);
                sb.Append(";bd=").Append(Beard);
                sb.Append(";bc=").Append(BeardColor);
                sb.Append(";eb=").Append(Eyebrows);
                sb.Append(";ebc=").Append(EyebrowColor);
                sb.Append(";mk=").Append(Makeup);
                sb.Append(";lp=").Append(Lipstick);
                sb.Append(";lpc=").Append(LipstickColor);

                for (int i = 0; i < ClothingComponentIds.Length; i++)
                {
                    int c = ClothingComponentIds[i];
                    sb.Append(";c").Append(c).Append("d=").Append(CompDraw[c]);
                    sb.Append(";c").Append(c).Append("t=").Append(CompTex[c]);
                }

                for (int i = 0; i < PropSlotIds.Length; i++)
                {
                    int p = PropSlotIds[i];
                    sb.Append(";p").Append(p).Append("d=").Append(PropDraw[p]);
                    sb.Append(";p").Append(p).Append("t=").Append(PropTex[p]);
                }

                return sb.ToString();
            }

            public static CharProfile Deserialize(string raw)
            {
                CharProfile p = CreateDefault(0);
                if (string.IsNullOrWhiteSpace(raw)) return p;

                string[] parts = raw.Split(';');
                for (int i = 0; i < parts.Length; i++)
                {
                    int eq = parts[i].IndexOf('=');
                    if (eq <= 0) continue;

                    string k = parts[i].Substring(0, eq).Trim();
                    string v = parts[i].Substring(eq + 1).Trim();
                    if (k == "wp") continue; // Ignore legacy weapon suffix in old profiles
                    int iv;
                    if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv))
                        continue;

                    switch (k)
                    {
                        case "en": p.Enabled = (iv != 0); break;
                        case "g": p.Gender = Clamp(iv, 0, 1); break;
                        case "sp": p.StoryPed = Clamp(iv, 0, 2); break;
                        case "vc": p.Voice = Clamp(iv, 0, GrandCoopV.Core.PartnerBanterCatalog.MaxVoiceIndex); break;
                        case "fa": p.Father = Clamp(iv, 0, 45); break;
                        case "mo": p.Mother = Clamp(iv, 0, 45); break;
                        case "sm": p.ShapeMix = Clamp(iv, 0, 100); break;
                        case "sk": p.SkinMix = Clamp(iv, 0, 100); break;
                        case "hd": p.HairDrawable = Math.Max(0, iv); break;
                        case "hc": p.HairColor = Clamp(iv, 0, 63); break;
                        case "hh": p.HairHighlight = Clamp(iv, 0, 63); break;
                        case "ec": p.EyeColor = Clamp(iv, 0, 31); break;
                        case "bd": p.Beard = Clamp(iv, -1, 28); break;
                        case "bc": p.BeardColor = Clamp(iv, 0, 63); break;
                        case "eb": p.Eyebrows = Clamp(iv, 0, 33); break;
                        case "ebc": p.EyebrowColor = Clamp(iv, 0, 63); break;
                        case "mk": p.Makeup = Clamp(iv, -1, 74); break;
                        case "lp": p.Lipstick = Clamp(iv, -1, 9); break;
                        case "lpc": p.LipstickColor = Clamp(iv, 0, 63); break;
                        default:
                            if (k.Length >= 3 && (k[0] == 'c' || k[0] == 'p'))
                            {
                                char kind = k[0];
                                char field = k[k.Length - 1];
                                int slot;
                                if (int.TryParse(k.Substring(1, k.Length - 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out slot))
                                {
                                    if (kind == 'c' && slot >= 0 && slot < 12)
                                    {
                                        if (field == 'd') p.CompDraw[slot] = Math.Max(0, iv);
                                        else if (field == 't') p.CompTex[slot] = Math.Max(0, iv);
                                    }
                                    else if (kind == 'p' && slot >= 0 && slot < 8)
                                    {
                                        if (field == 'd') p.PropDraw[slot] = Math.Max(-1, iv);
                                        else if (field == 't') p.PropTex[slot] = Math.Max(0, iv);
                                    }
                                }
                            }
                            break;
                    }
                }

                return p;
            }

            public static CharProfile CreateDefault(int gender)
            {
                CharProfile p = new CharProfile();
                p.Gender = Clamp(gender, 0, 1);
                ApplyPresetValues(p, 0); // Street Boss default look
                p.Enabled = true;        // Default ON for Co-op Partners (Mission Host always stays Story Protagonist)
                return p;
            }
        }

        private enum CoopShopKind
        {
            None = 0,
            AmmuNation = 1,
            LSCustoms = 2,
            Convenience = 3,
            WardrobeStudio = 4,
            CarWash = 5,
            Bar = 6,
            Safehouse = 7,
            Masks = 8
        }


        // ============================================================
        // CURATED SWAG PRESETS & RANDOMIZER
        // ============================================================
        private static void ClearClothingAndProps(CharProfile p)
        {
            for (int i = 0; i < 12; i++) { p.CompDraw[i] = 0; p.CompTex[i] = 0; }
            for (int i = 0; i < 8; i++) { p.PropDraw[i] = -1; p.PropTex[i] = 0; }
        }

        private static void ApplyPresetValues(CharProfile p, int presetIndex)
        {
            ClearClothingAndProps(p);
            p.Makeup = -1;
            p.Lipstick = -1;
            p.LipstickColor = 0;

            if (p.Gender == 1)
                ApplyFemalePresetValues(p, presetIndex);
            else
                ApplyMalePresetValues(p, presetIndex);
        }

        private static void ApplyMalePresetValues(CharProfile p, int presetIndex)
        {
            switch (presetIndex)
            {
                case 0: // Street Boss
                    p.HairDrawable = 12; p.HairColor = 1; p.HairHighlight = 2;
                    p.Beard = 1; p.BeardColor = 1; p.Eyebrows = 1; p.EyebrowColor = 1;
                    p.CompDraw[11] = 7;  p.CompTex[11] = 0;  // Street Hoodie
                    p.CompDraw[8]  = 15; p.CompTex[8]  = 0;  // Clean undershirt (no clip)
                    p.CompDraw[3]  = 1;  p.CompTex[3]  = 0;  // Long sleeves
                    p.CompDraw[4]  = 4;  p.CompTex[4]  = 0;  // Fitted Jeans
                    p.CompDraw[6]  = 1;  p.CompTex[6]  = 0;  // Sneakers
                    p.CompDraw[7]  = 51; p.CompTex[7]  = 0;  // Gold Chain (clamped safely if unavailable)
                    p.PropDraw[0]  = 4;  p.PropTex[0]  = 0;  // Street Cap
                    p.PropDraw[1]  = 5;  p.PropTex[1]  = 0;  // Sport Shades
                    p.PropDraw[6]  = 1;  p.PropTex[6]  = 0;  // Watch
                    break;

                case 1: // High Roller Suit
                    p.HairDrawable = 11; p.HairColor = 1; p.HairHighlight = 3;
                    p.Beard = 10; p.BeardColor = 1; p.Eyebrows = 2; p.EyebrowColor = 1;
                    p.CompDraw[11] = 4;  p.CompTex[11] = 0;  // Classic Suit Jacket
                    p.CompDraw[8]  = 10; p.CompTex[8]  = 0;  // Collared Dress Shirt
                    p.CompDraw[3]  = 4;  p.CompTex[3]  = 0;  // Suit Arms
                    p.CompDraw[4]  = 10; p.CompTex[4]  = 0;  // Tailored Slacks
                    p.CompDraw[6]  = 10; p.CompTex[6]  = 0;  // Dress Loafers
                    p.CompDraw[7]  = 12; p.CompTex[7]  = 0;  // Necktie
                    p.PropDraw[1]  = 1;  p.PropTex[1]  = 0;  // Aviator Shades
                    p.PropDraw[6]  = 3;  p.PropTex[6]  = 0;  // Gold Watch
                    break;

                case 2: // Tactical Heist
                    p.HairDrawable = 2;  p.HairColor = 1; p.HairHighlight = 1;
                    p.Beard = 0; p.BeardColor = 1; p.Eyebrows = 1; p.EyebrowColor = 1;
                    p.CompDraw[11] = 53; p.CompTex[11] = 0;  // Tactical Combat Jacket
                    p.CompDraw[8]  = 15; p.CompTex[8]  = 0;  // No-clip undershirt
                    p.CompDraw[3]  = 17; p.CompTex[3]  = 0;  // Tactical Gloves + Sleeves
                    p.CompDraw[4]  = 31; p.CompTex[4]  = 0;  // Combat Cargo Pants
                    p.CompDraw[6]  = 25; p.CompTex[6]  = 0;  // Combat Boots
                    p.CompDraw[1]  = 35; p.CompTex[1]  = 0;  // Tactical Ski Mask / Balaclava
                    p.CompDraw[9]  = 16; p.CompTex[9]  = 2;  // Heavy Armored Vest
                    p.CompDraw[5]  = 45; p.CompTex[5]  = 0;  // Heist Duffel Bag
                    p.PropDraw[0]  = 39; p.PropTex[0]  = 0;  // Bulletproof Tactical Helmet
                    p.PropDraw[1]  = 5;  p.PropTex[1]  = 0;  // Tactical Shades
                    break;

                case 3: // Biker Outlaw
                    p.HairDrawable = 9;  p.HairColor = 4; p.HairHighlight = 6;
                    p.Beard = 4; p.BeardColor = 4; p.Eyebrows = 4; p.EyebrowColor = 4;
                    p.CompDraw[11] = 37; p.CompTex[11] = 0;  // Leather Biker Jacket
                    p.CompDraw[8]  = 1;  p.CompTex[8]  = 0;  // Dark Tee
                    p.CompDraw[3]  = 1;  p.CompTex[3]  = 0;  // Jacket Sleeves
                    p.CompDraw[4]  = 4;  p.CompTex[4]  = 1;  // Dark Denim Jeans
                    p.CompDraw[6]  = 12; p.CompTex[6]  = 0;  // Leather Boots
                    p.PropDraw[1]  = 3;  p.PropTex[1]  = 0;  // Biker Shades
                    p.PropDraw[6]  = 2;  p.PropTex[6]  = 0;  // Watch
                    p.PropDraw[7]  = 0;  p.PropTex[7]  = 0;  // Leather Bracelet
                    break;

                case 4: // Beach Casual
                    p.HairDrawable = 14; p.HairColor = 11; p.HairHighlight = 13;
                    p.Beard = 10; p.BeardColor = 11; p.Eyebrows = 1; p.EyebrowColor = 11;
                    p.CompDraw[11] = 0;  p.CompTex[11] = 2;  // Casual Tee
                    p.CompDraw[8]  = 15; p.CompTex[8]  = 0;  // None
                    p.CompDraw[3]  = 0;  p.CompTex[3]  = 0;  // Bare Arms
                    p.CompDraw[4]  = 15; p.CompTex[4]  = 0;  // Board Shorts
                    p.CompDraw[6]  = 5;  p.CompTex[6]  = 0;  // Flip-Flops
                    p.PropDraw[0]  = 7;  p.PropTex[0]  = 0;  // Casual Cap
                    p.PropDraw[1]  = 2;  p.PropTex[1]  = 0;  // Shades
                    p.PropDraw[6]  = 0;  p.PropTex[6]  = 0;  // Watch
                    break;
            }
        }

        private static void ApplyFemalePresetValues(CharProfile p, int presetIndex)
        {
            p.Beard = -1;
            switch (presetIndex)
            {
                case 0: // Street Boss
                    p.HairDrawable = 4;  p.HairColor = 1; p.HairHighlight = 3;
                    p.Eyebrows = 2; p.EyebrowColor = 1; p.Makeup = 1; p.Lipstick = 2; p.LipstickColor = 1;
                    p.CompDraw[11] = 3;  p.CompTex[11] = 0;  // Bomber / Track Jacket
                    p.CompDraw[8]  = 2;  p.CompTex[8]  = 0;  // Tank / Tee
                    p.CompDraw[3]  = 3;  p.CompTex[3]  = 0;  // Long Sleeves
                    p.CompDraw[4]  = 4;  p.CompTex[4]  = 0;  // Skinny Jeans
                    p.CompDraw[6]  = 1;  p.CompTex[6]  = 0;  // Sneakers
                    p.PropDraw[0]  = 4;  p.PropTex[0]  = 0;  // Street Cap
                    p.PropDraw[1]  = 3;  p.PropTex[1]  = 0;  // Shades
                    p.PropDraw[2]  = 0;  p.PropTex[2]  = 0;  // Earrings
                    p.PropDraw[6]  = 1;  p.PropTex[6]  = 0;  // Watch
                    break;

                case 1: // High Roller Suit
                    p.HairDrawable = 11; p.HairColor = 2; p.HairHighlight = 5;
                    p.Eyebrows = 1; p.EyebrowColor = 2; p.Makeup = 2; p.Lipstick = 1; p.LipstickColor = 4;
                    p.CompDraw[11] = 6;  p.CompTex[11] = 0;  // Tailored Suit Blazer
                    p.CompDraw[8]  = 3;  p.CompTex[8]  = 0;  // Dress Blouse
                    p.CompDraw[3]  = 6;  p.CompTex[3]  = 0;  // Blazer Sleeves
                    p.CompDraw[4]  = 6;  p.CompTex[4]  = 0;  // Tailored Slacks
                    p.CompDraw[6]  = 6;  p.CompTex[6]  = 0;  // Dress Heels / Loafers
                    p.PropDraw[1]  = 1;  p.PropTex[1]  = 0;  // Designer Shades
                    p.PropDraw[2]  = 2;  p.PropTex[2]  = 0;  // Earrings
                    p.PropDraw[6]  = 2;  p.PropTex[6]  = 0;  // Gold Watch
                    break;

                case 2: // Tactical Heist
                    p.HairDrawable = 1;  p.HairColor = 1; p.HairHighlight = 1;
                    p.Eyebrows = 1; p.EyebrowColor = 1;
                    p.CompDraw[11] = 46; p.CompTex[11] = 0;  // Tactical Combat Top
                    p.CompDraw[8]  = 14; p.CompTex[8]  = 0;  // No-clip undershirt
                    p.CompDraw[3]  = 18; p.CompTex[3]  = 0;  // Tactical Gloves + Sleeves
                    p.CompDraw[4]  = 30; p.CompTex[4]  = 0;  // Combat Cargo Pants
                    p.CompDraw[6]  = 25; p.CompTex[6]  = 0;  // Combat Boots
                    p.CompDraw[1]  = 35; p.CompTex[1]  = 0;  // Tactical Balaclava
                    p.CompDraw[9]  = 18; p.CompTex[9]  = 0;  // Heavy Tactical Vest
                    p.CompDraw[5]  = 45; p.CompTex[5]  = 0;  // Heist Duffel Bag
                    p.PropDraw[0]  = 38; p.PropTex[0]  = 0;  // Bulletproof Helmet
                    p.PropDraw[1]  = 5;  p.PropTex[1]  = 0;  // Tactical Shades
                    break;

                case 3: // Biker Outlaw
                    p.HairDrawable = 10; p.HairColor = 4; p.HairHighlight = 7;
                    p.Eyebrows = 3; p.EyebrowColor = 4; p.Makeup = 3; p.Lipstick = 2; p.LipstickColor = 2;
                    p.CompDraw[11] = 35; p.CompTex[11] = 0;  // Leather Biker Jacket
                    p.CompDraw[8]  = 2;  p.CompTex[8]  = 0;  // Tee
                    p.CompDraw[3]  = 3;  p.CompTex[3]  = 0;  // Jacket Sleeves
                    p.CompDraw[4]  = 4;  p.CompTex[4]  = 1;  // Dark Jeans
                    p.CompDraw[6]  = 12; p.CompTex[6]  = 0;  // Leather Boots
                    p.PropDraw[1]  = 2;  p.PropTex[1]  = 0;  // Biker Shades
                    p.PropDraw[2]  = 1;  p.PropTex[2]  = 0;  // Earrings
                    p.PropDraw[6]  = 1;  p.PropTex[6]  = 0;  // Watch
                    break;

                case 4: // Beach Casual
                    p.HairDrawable = 7;  p.HairColor = 12; p.HairHighlight = 15;
                    p.Eyebrows = 1; p.EyebrowColor = 12; p.Makeup = 0; p.Lipstick = 0; p.LipstickColor = 0;
                    p.CompDraw[11] = 0;  p.CompTex[11] = 1;  // Casual Tee
                    p.CompDraw[8]  = 14; p.CompTex[8]  = 0;  // None
                    p.CompDraw[3]  = 0;  p.CompTex[3]  = 0;  // Bare Arms
                    p.CompDraw[4]  = 10; p.CompTex[4]  = 0;  // Shorts
                    p.CompDraw[6]  = 5;  p.CompTex[6]  = 0;  // Sandals
                    p.PropDraw[0]  = 7;  p.PropTex[0]  = 0;  // Sun Cap
                    p.PropDraw[1]  = 1;  p.PropTex[1]  = 0;  // Shades
                    p.PropDraw[2]  = 0;  p.PropTex[2]  = 0;  // Earrings
                    p.PropDraw[6]  = 0;  p.PropTex[6]  = 0;  // Watch
                    break;
            }
        }

        private void ApplyPreset(int presetIndex, string name)
        {
            RememberCurrentStoryPed();
            _profile.Enabled = true;
            ApplyPresetValues(_profile, presetIndex);
            MarkModifiedAndApply(true);
            Notification.PostTicker("~g~Character Studio:~w~ Applied ~y~" + name + "~w~ preset!", false);
        }

        private void RandomizeLook()
        {
            RememberCurrentStoryPed();
            _profile.Enabled = true;

            // Start from a random clean preset base so arms/sleeves match cleanly, then randomize face/hair/colors/textures!
            int basePreset = _rng.Next(0, 5);
            ApplyPresetValues(_profile, basePreset);

            int[] maleParents = new int[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 42, 43, 44 };
            int[] femaleParents = new int[] { 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 45 };

            _profile.Father = maleParents[_rng.Next(maleParents.Length)];
            _profile.Mother = femaleParents[_rng.Next(femaleParents.Length)];
            _profile.ShapeMix = _rng.Next(2, 19) * 5;
            _profile.SkinMix = _rng.Next(2, 19) * 5;

            int hairColor = _rng.Next(0, 29);
            _profile.HairColor = hairColor;
            _profile.HairHighlight = Clamp(hairColor + _rng.Next(0, 5), 0, 63);
            _profile.EyeColor = _rng.Next(0, 10);
            _profile.Eyebrows = _rng.Next(0, 18);
            _profile.EyebrowColor = hairColor;

            Ped me = Game.Player.Character;
            int maxHair = (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
                ? Math.Max(1, Function.Call<int>(Hash.GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS, me.Handle, 2))
                : 22;
            _profile.HairDrawable = _rng.Next(1, Math.Min(maxHair, 35));

            if (_profile.Gender == 0)
            {
                _profile.Beard = _rng.Next(0, 4) == 0 ? -1 : _rng.Next(0, 18);
                _profile.BeardColor = hairColor;
                _profile.Makeup = -1;
                _profile.Lipstick = -1;
            }
            else
            {
                _profile.Beard = -1;
                _profile.Makeup = _rng.Next(0, 3) == 0 ? -1 : _rng.Next(0, 10);
                _profile.Lipstick = _rng.Next(0, 3) == 0 ? -1 : _rng.Next(0, 7);
                _profile.LipstickColor = _rng.Next(0, 14);
            }

            // Randomize safe clothing textures if already on matching freemode model
            if (me != null && me.Exists() && me.Model.Hash == _profile.TargetModelHash)
            {
                int[] texSlots = new int[] { 11, 4, 6 };
                for (int i = 0; i < texSlots.Length; i++)
                {
                    int c = texSlots[i];
                    int maxT = Function.Call<int>(Hash.GET_NUMBER_OF_PED_TEXTURE_VARIATIONS, me.Handle, c, _profile.CompDraw[c]);
                    if (maxT > 1) _profile.CompTex[c] = _rng.Next(0, Math.Min(maxT, 8));
                }
            }

            MarkModifiedAndApply(true);
            Notification.PostTicker("~g~Character Studio:~w~ Randomized Online character!", false);
        }

        private void MarkModifiedAndApply(bool immediateModelCheck)
        {
            _dirty = true;
            UpdateSharedFreemodeFlags();
            if (immediateModelCheck)
            {
                _pendingLocalApply = true;
            }
            else if (_profile.Enabled)
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists() && me.Model.Hash == _profile.TargetModelHash)
                {
                    ApplyFreemodeAppearanceToPed(me, _profile, true);
                    _lastLocalAppliedPedHandle = me.Handle;
                    _lastLocalAppliedProfileHash = ComputeProfileHash(_profile.Serialize());
                    _lastLocalAppliedModelHash = me.Model.Hash;
                }
                else
                {
                    _pendingLocalApply = true;
                }
            }

            // Throttle live peer preview sync while scrubbing sliders (save full profile on close or Save button)
            if (API.IsOnServer && (DateTime.UtcNow - _lastLiveSyncSentAt).TotalMilliseconds >= 1200.0)
            {
                _lastLiveSyncSentAt = DateTime.UtcNow;
                API.SendCustomEvent(EVT_CHAR_SAVE, _profile.Serialize(), API.LocalPlayerID);
                _dirty = false;
            }
        }

    }
}
