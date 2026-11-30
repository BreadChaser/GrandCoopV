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

namespace StoryCoopSync
{
    public class StoryCoopCharacterStudio : ClientScript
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

        private static WeaponHash[] _allWeaponsCache = null;
        private static uint[] _allWeaponComponentsCache = null;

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

        public static bool HasFreemodeProfile(int playerId)
        {
            if (playerId <= 0) return false;
            try
            {
                if (IsLocalFreemodeActive && playerId == API.LocalPlayerID)
                    return true;
            }
            catch { }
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

            // Persistent weapon arsenal + attachments + tints (hash:ammo:tint:c1.c2|...)
            public string WeaponsData = "";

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

                if (!string.IsNullOrEmpty(WeaponsData))
                {
                    sb.Append(";wp=").Append(WeaponsData);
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
                    if (k == "wp")
                    {
                        p.WeaponsData = v;
                        continue;
                    }
                    int iv;
                    if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv))
                        continue;

                    switch (k)
                    {
                        case "en": p.Enabled = (iv != 0); break;
                        case "g": p.Gender = Clamp(iv, 0, 1); break;
                        case "sp": p.StoryPed = Clamp(iv, 0, 2); break;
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

        private struct SavedWeapon
        {
            public uint Hash;
            public int Ammo;
            public int Tint;
            public List<uint> Components;
        }

        private enum CoopShopKind
        {
            None = 0,
            AmmuNation = 1,
            LSCustoms = 2,
            Convenience = 3,
            WardrobeStudio = 4
        }

        private struct ShopInteractZone
        {
            public float X, Y, Z;
            public float Radius;
            public CoopShopKind Kind;
            public ShopInteractZone(float x, float y, float z, float radius, CoopShopKind kind)
            {
                X = x; Y = y; Z = z; Radius = radius; Kind = kind;
            }
        }

        private struct ShopWeaponDef
        {
            public string Name;
            public WeaponHash Hash;
            public int Price;
            public int DefaultAmmo;
            public ShopWeaponDef(string name, WeaponHash hash, int price, int defaultAmmo)
            {
                Name = name; Hash = hash; Price = price; DefaultAmmo = defaultAmmo;
            }
        }

        // All GTA V Story Mode shops where Partners can press E to shop directly as their Online character
        // (NEVER morphs into Michael/Franklin/Trevor and NEVER gets locked out by SP "shop closed" states!).
        private static readonly ShopInteractZone[] CoopShopZones = new ShopInteractZone[]
        {
            // All 11 Ammu-Nations (including Sandy Shores!)
            new ShopInteractZone(22.0f, -1107.0f, 29.8f, 11f, CoopShopKind.AmmuNation),
            new ShopInteractZone(810.0f, -2157.0f, 29.6f, 11f, CoopShopKind.AmmuNation),
            new ShopInteractZone(252.0f, -50.0f, 69.9f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(842.0f, -1033.0f, 28.2f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(-662.0f, -935.0f, 21.8f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(-1306.0f, -394.0f, 36.7f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(-3172.0f, 1088.0f, 20.8f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(-1117.0f, 2698.0f, 18.6f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(1693.0f, 3760.0f, 34.7f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(-330.0f, 6084.0f, 31.5f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(2567.0f, 294.0f, 108.7f, 10f, CoopShopKind.AmmuNation),
            // Los Santos Customs, Beeker's Garage & Benny's
            new ShopInteractZone(-356.0f, -134.0f, 39.0f, 18f, CoopShopKind.LSCustoms),
            new ShopInteractZone(731.0f, -1088.0f, 22.2f, 18f, CoopShopKind.LSCustoms),
            new ShopInteractZone(-1155.0f, -2007.0f, 13.2f, 18f, CoopShopKind.LSCustoms),
            new ShopInteractZone(1175.0f, 2640.0f, 37.8f, 18f, CoopShopKind.LSCustoms),
            new ShopInteractZone(110.0f, 6626.0f, 31.8f, 18f, CoopShopKind.LSCustoms),
            new ShopInteractZone(-211.0f, -1324.0f, 30.9f, 18f, CoopShopKind.LSCustoms),
            // 24/7, LTD Gasoline & Rob's Liquor
            new ShopInteractZone(25.0f, -1347.0f, 29.5f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-48.0f, -1757.0f, 29.4f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-707.0f, -914.0f, 19.2f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-1222.0f, -907.0f, 12.3f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-1487.0f, -379.0f, 40.2f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(1135.0f, -982.0f, 46.4f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(374.0f, 326.0f, 103.6f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(1163.0f, -323.0f, 69.2f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(2557.0f, 382.0f, 108.6f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-3039.0f, 585.0f, 7.9f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-3242.0f, 1001.0f, 12.8f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(547.0f, 2671.0f, 42.2f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(1961.0f, 3740.0f, 32.3f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(1698.0f, 4924.0f, 42.1f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(1729.0f, 6414.0f, 35.0f, 9f, CoopShopKind.Convenience),
            // Clothing Stores, Barbers & Tattoo Parlors -> open F6 Character Studio directly!
            new ShopInteractZone(75.0f, -1392.0f, 29.4f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-710.0f, -153.0f, 37.4f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-163.0f, -303.0f, 39.7f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(425.0f, -806.0f, 29.5f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-822.0f, -1073.0f, 11.3f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-1450.0f, -237.0f, 49.8f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(4.0f, 6512.0f, 31.9f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(125.0f, -223.0f, 54.6f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1693.0f, 4822.0f, 42.1f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(615.0f, 2762.0f, 42.1f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1196.0f, 2709.0f, 38.2f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-1193.0f, -772.0f, 17.3f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-3170.0f, 1044.0f, 20.9f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-1101.0f, 2710.0f, 19.1f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-814.0f, -183.0f, 37.6f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(136.0f, -1708.0f, 29.3f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-1282.0f, -1117.0f, 7.0f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1931.0f, 3729.0f, 32.8f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1212.0f, -472.0f, 66.2f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-32.0f, -152.0f, 57.1f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-278.0f, 6228.0f, 31.7f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1322.0f, -1651.0f, 52.3f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-1153.0f, -1425.0f, 4.9f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(322.0f, 180.0f, 103.6f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-3170.0f, 1075.0f, 20.8f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1864.0f, 3747.0f, 33.0f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-293.0f, 6200.0f, 31.5f, 8f, CoopShopKind.WardrobeStudio)
        };

        private static readonly ShopWeaponDef[] ShopCatalogWeapons = new ShopWeaponDef[]
        {
            // Pistols
            new ShopWeaponDef("Pistol", WeaponHash.Pistol, 350, 120),
            new ShopWeaponDef("Combat Pistol", WeaponHash.CombatPistol, 600, 120),
            new ShopWeaponDef("AP Pistol", WeaponHash.APPistol, 1000, 180),
            new ShopWeaponDef("Pistol .50", WeaponHash.Pistol50, 1200, 90),
            new ShopWeaponDef("Heavy Pistol", WeaponHash.HeavyPistol, 950, 120),
            new ShopWeaponDef("Stun Gun", WeaponHash.StunGun, 200, 1),
            // SMGs & MGs
            new ShopWeaponDef("Micro SMG", WeaponHash.MicroSMG, 850, 240),
            new ShopWeaponDef("SMG", WeaponHash.SMG, 1300, 240),
            new ShopWeaponDef("Assault SMG", WeaponHash.AssaultSMG, 1800, 240),
            new ShopWeaponDef("MG", WeaponHash.MG, 2500, 300),
            new ShopWeaponDef("Combat MG", WeaponHash.CombatMG, 3500, 300),
            // Shotguns
            new ShopWeaponDef("Pump Shotgun", WeaponHash.PumpShotgun, 550, 64),
            new ShopWeaponDef("Sawed-Off Shotgun", WeaponHash.SawnOffShotgun, 600, 64),
            new ShopWeaponDef("Assault Shotgun", WeaponHash.AssaultShotgun, 1800, 96),
            new ShopWeaponDef("Bullpup Shotgun", WeaponHash.BullpupShotgun, 1100, 64),
            // Rifles
            new ShopWeaponDef("Assault Rifle", WeaponHash.AssaultRifle, 1400, 240),
            new ShopWeaponDef("Carbine Rifle", WeaponHash.CarbineRifle, 2100, 240),
            new ShopWeaponDef("Advanced Rifle", WeaponHash.AdvancedRifle, 2800, 240),
            new ShopWeaponDef("Special Carbine", WeaponHash.SpecialCarbine, 2900, 240),
            new ShopWeaponDef("Bullpup Rifle", WeaponHash.BullpupRifle, 2600, 240),
            // Sniper Rifles
            new ShopWeaponDef("Sniper Rifle", WeaponHash.SniperRifle, 5000, 40),
            new ShopWeaponDef("Heavy Sniper", WeaponHash.HeavySniper, 9500, 30),
            new ShopWeaponDef("Marksman Rifle", WeaponHash.MarksmanRifle, 7000, 48),
            // Heavy & Throwables
            new ShopWeaponDef("Grenade Launcher", WeaponHash.GrenadeLauncher, 8000, 10),
            new ShopWeaponDef("RPG", WeaponHash.RPG, 10000, 8),
            new ShopWeaponDef("Minigun", WeaponHash.Minigun, 15000, 1000),
            new ShopWeaponDef("Grenade (x5)", WeaponHash.Grenade, 250, 5),
            new ShopWeaponDef("Sticky Bomb (x5)", WeaponHash.StickyBomb, 600, 5),
            new ShopWeaponDef("Tear Gas (x5)", WeaponHash.BZGas, 200, 5),
            new ShopWeaponDef("Molotov (x5)", WeaponHash.Molotov, 200, 5),
            // Melee
            new ShopWeaponDef("Knife", WeaponHash.Knife, 100, 1),
            new ShopWeaponDef("Nightstick", WeaponHash.Nightstick, 100, 1),
            new ShopWeaponDef("Baseball Bat", WeaponHash.Bat, 100, 1),
            new ShopWeaponDef("Crowbar", WeaponHash.Crowbar, 100, 1),
            new ShopWeaponDef("Flashlight", WeaponHash.Flashlight, 100, 1)
        };

        private static readonly string[] WeaponTintNames = new string[]
        {
            "Black", "Green", "Gold", "Pink", "Army", "LSPD", "Orange", "Platinum"
        };

        private static readonly string[] LscColorNames = new string[]
        {
            "Black", "Graphite", "Silver", "Pure White", "Red", "Torino Red",
            "Dark Blue", "Racing Blue", "Ultra Blue", "Midnight Blue",
            "Racing Green", "Lime Green", "Yellow", "Race Yellow", "Orange",
            "Purple", "Hot Pink", "Gold", "Chrome", "Matte Black"
        };

        private static readonly int[] LscColorIds = new int[]
        {
            0, 1, 4, 111, 27, 28,
            62, 73, 70, 141,
            50, 92, 88, 89, 38,
            145, 135, 158, 120, 12
        };

        private static readonly string[] LscWindowTintNames = new string[]
        {
            "None", "Pure Black (Limo)", "Dark Smoke", "Light Smoke", "Stock", "Green"
        };

        private static readonly int[] LscWindowTintIds = new int[] { 0, 1, 2, 3, 4, 6 };

        private ObjectPool _shopPool = null;
        private NativeMenu _ammuMenu = null;
        private NativeMenu _ammuWeaponsMenu = null;
        private NativeMenu _ammuAttachMenu = null;
        private NativeMenu _lscMenu = null;
        private NativeMenu _convMenu = null;
        private CoopShopKind _activeShopKind = CoopShopKind.None;
        private int _activeShopZoneIdx = -1;
        private DateTime _lastWeaponPersistCheck = DateTime.MinValue;
        private bool _savedWeaponsMergedOnce = false;

        // Script lifecycle & networking state
        private bool _running = false;
        private bool _roleKnown = false;
        private bool _isHostRole = false;
        private int _currentHostPlayerId = 0;
        private bool _profileRequested = false;
        private bool _profileLoadedFromServer = false;
        private int _reqAttempts = 0;
        private DateTime _lastReqSentAt = DateTime.MinValue;
        private DateTime _lastRemoteSyncTick = DateTime.MinValue;
        private DateTime _lastLocalMaintainTick = DateTime.MinValue;
        private DateTime _lastLiveSyncSentAt = DateTime.MinValue;

        // Local profile & non-blocking model swap state
        private CharProfile _profile = CharProfile.CreateDefault(0);
        private bool _dirty = false;
        private bool _pendingLocalApply = false;
        private bool _pendingSyncAfterApply = false;
        private int _streamingModelHash = 0;
        private DateTime _streamingStartedAt = DateTime.MinValue;
        private bool _wasDead = false;

        private struct AppliedRemoteState
        {
            public int PedHandle;
            public int ProfileHash;
            public int ModelHash;
        }

        // Remote player profiles synced from server + change-tracking cache (no redundant 1.5s re-apply!)
        private readonly Dictionary<int, CharProfile> _remoteProfiles = new Dictionary<int, CharProfile>();
        private readonly Dictionary<int, int> _remoteProfileHashes = new Dictionary<int, int>();
        private readonly Dictionary<int, AppliedRemoteState> _appliedRemoteStates = new Dictionary<int, AppliedRemoteState>();

        // Local appearance change-tracking cache (preserves battle decals/blood)
        private int _lastLocalAppliedPedHandle = 0;
        private int _lastLocalAppliedProfileHash = 0;
        private int _lastLocalAppliedModelHash = 0;

        // Native LemonUI pool & menus
        private ObjectPool _studioPool = null;
        private NativeMenu _studioMain = null;
        private NativeMenu _presetsMenu = null;
        private NativeMenu _faceMenu = null;
        private NativeMenu _clothingMenu = null;
        private NativeMenu _gearMenu = null;
        private NativeMenu _propsMenu = null;
        private bool _syncingStudioUi = false;

        private NativeCheckboxItem _uiEnabledChk = null;
        private NativeListItem<string> _uiGenderList = null;
        private NativeListItem<string> _uiStoryPedList = null;
        private NativeListItem<string> _uiFatherList = null;
        private NativeListItem<string> _uiMotherList = null;
        private NativeSliderItem _uiShapeMix = null;
        private NativeSliderItem _uiSkinMix = null;
        private NativeSliderItem _uiHairDraw = null;
        private NativeSliderItem _uiHairCol = null;
        private NativeSliderItem _uiHairHi = null;
        private NativeListItem<string> _uiEyeCol = null;
        private NativeSliderItem _uiBeard = null;
        private NativeSliderItem _uiBeardCol = null;
        private NativeSliderItem _uiEyebrows = null;
        private NativeSliderItem _uiEyebrowCol = null;
        private NativeSliderItem _uiMakeup = null;
        private NativeSliderItem _uiLipstick = null;
        private NativeSliderItem _uiLipstickCol = null;
        private readonly Dictionary<int, NativeSliderItem> _uiCompDraw = new Dictionary<int, NativeSliderItem>();
        private readonly Dictionary<int, NativeSliderItem> _uiCompTex = new Dictionary<int, NativeSliderItem>();
        private readonly Dictionary<int, NativeSliderItem> _uiPropDraw = new Dictionary<int, NativeSliderItem>();
        private readonly Dictionary<int, NativeSliderItem> _uiPropTex = new Dictionary<int, NativeSliderItem>();
        private readonly Random _rng = new Random();
        private int _myStudioGen = 0;

        public override void OnStart()
        {
            _running = true;
            try
            {
                int nextGen = 1;
                object curGen = AppDomain.CurrentDomain.GetData("StoryCoopCharStudio_ActiveGen");
                if (curGen is int) nextGen = (int)curGen + 1;
                _myStudioGen = nextGen;
                AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_ActiveGen", _myStudioGen);
                AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_ActiveVer", CHAR_STUDIO_VER);
                AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_StopAction", (Action)OnStop);
                AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_OpenAction", (Action)OpenStudio);
                AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_CloseAction", (Action)CloseStudioSilently);
                AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_IsFreemodeActive", false);
                AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_HasFreemodeProfileFn", (Func<int, bool>)HasFreemodeProfile);
            }
            catch { }

            UpdateSharedFreemodeFlags();
            OpenStudioAction = OpenStudio;

            API.RegisterCustomEventHandler(EVT_ROLE, OnRoleReceived);
            API.RegisterCustomEventHandler(EVT_CHAR_LOAD, OnCharLoadReceived);
            API.RegisterCustomEventHandler(EVT_CHAR_SYNC, OnCharSyncReceived);

            API.QueueAction(() =>
            {
                if (!_running || IsSupersededByNewerVersion()) return;
                API.Events.OnTick += OnTick;
                API.Events.OnKeyDown += OnKeyDown;

                // Request saved profile + all peers' active profiles immediately if already connected
                if (API.IsOnServer)
                {
                    SendProfileRequest();
                }
            });
        }

        public override void OnStop()
        {
            _running = false;
            if (_studioPool != null) _studioPool.HideAll();
            if (_shopPool != null) _shopPool.HideAll();
            _streamingModelHash = 0;

            try
            {
                API.Events.OnTick -= OnTick;
                API.Events.OnKeyDown -= OnKeyDown;
            }
            catch { }

            StoryCoopSyncClient.UnregisterScriptHandlersFromRageCoop(typeof(StoryCoopCharacterStudio));

            try
            {
                object curGen = AppDomain.CurrentDomain.GetData("StoryCoopCharStudio_ActiveGen");
                if (curGen is int && (int)curGen == _myStudioGen)
                {
                    AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_StopAction", null);
                    AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_OpenAction", null);
                    AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_CloseAction", null);
                    AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_IsFreemodeActive", false);
                    AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_HasFreemodeProfileFn", null);
                    IsLocalFreemodeActive = false;
                    lock (_sharedFreemodeLock) { _sharedFreemodePlayerIds.Clear(); }
                    if (OpenStudioAction == OpenStudio)
                    {
                        OpenStudioAction = null;
                    }
                }
            }
            catch { }

            API.QueueAction(() =>
            {
                API.Events.OnTick -= OnTick;
                API.Events.OnKeyDown -= OnKeyDown;
            });
        }

        private bool IsSupersededByNewerVersion()
        {
            try
            {
                object g = AppDomain.CurrentDomain.GetData("StoryCoopCharStudio_ActiveGen");
                if (g is int && _myStudioGen > 0 && (int)g > _myStudioGen)
                {
                    return true;
                }
                object v = AppDomain.CurrentDomain.GetData("StoryCoopCharStudio_ActiveVer");
                if (v is int && (int)v > CHAR_STUDIO_VER)
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        public void OpenStudio()
        {
            if (!_running || IsSupersededByNewerVersion()) return;
            API.QueueAction(() =>
            {
                if (!_running) return;
                if (_isHostRole)
                {
                    Notification.PostTicker("~y~Character Studio:~w~ Mission Host must play as Michael, Franklin, or Trevor so story missions work. Custom Online characters are for Co-op Partners.", false);
                    return;
                }
                EnsureStudioMenusInitialized();
                if (_shopPool != null) _shopPool.HideAll();
                RememberCurrentStoryPed();
                SyncStudioUiFromProfile();
                if (_studioMain != null) _studioMain.Visible = true;
            });
        }

        private void CloseStudioSilently()
        {
            if (_studioPool != null) _studioPool.HideAll();
            if (_shopPool != null) _shopPool.HideAll();
        }

        // ============================================================
        // NETWORK HANDLERS
        // ============================================================
        private void SendProfileRequest()
        {
            _profileRequested = true;
            _reqAttempts++;
            _lastReqSentAt = DateTime.UtcNow;
            API.SendCustomEvent(EVT_CHAR_REQ, API.LocalPlayerID);
        }

        private void SaveAndSyncProfile(bool showNotification)
        {
            _dirty = false;
            if (!_isHostRole && _profile != null)
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists() && !me.IsDead)
                {
                    string wp = SerializeWeaponsFromPed(me);
                    if (!string.IsNullOrEmpty(wp)) _profile.WeaponsData = wp;
                }
            }
            UpdateSharedFreemodeFlags();
            string data = _profile.Serialize();
            _lastLiveSyncSentAt = DateTime.UtcNow;

            if (API.IsOnServer)
            {
                API.SendCustomEvent(EVT_CHAR_SAVE, data, API.LocalPlayerID);
            }

            if (showNotification)
            {
                if (_profile.Enabled)
                {
                    Notification.PostTicker("~g~Character Studio:~w~ Saved & synced custom Online look!", false);
                }
                else
                {
                    Notification.PostTicker("~y~Character Studio:~w~ Saved preference (Story Protagonist).", false);
                }
            }
        }

        private int GetStoryTargetModelHash()
        {
            if (_profile != null)
            {
                if (_profile.StoryPed == 1) return HashFranklin;
                if (_profile.StoryPed == 2) return HashTrevor;
            }
            return HashMichael;
        }

        private void OnRoleReceived(CustomEventReceivedArgs e)
        {
            if (!_running || e == null || e.Args == null || e.Args.Length < 1) return;
            bool isHost = false;
            int hostId = 0;
            try { isHost = Convert.ToBoolean(e.Args[0]); } catch { return; }
            if (e.Args.Length >= 2)
            {
                try { hostId = Convert.ToInt32(e.Args[1]); } catch { }
            }

            API.QueueAction(() =>
            {
                if (!_running) return;
                bool wasHost = _isHostRole;
                bool hadRole = _roleKnown;
                _isHostRole = isHost;
                _currentHostPlayerId = hostId;
                _roleKnown = true;
                if (hostId > 0) _appliedRemoteStates.Remove(hostId);
                UpdateSharedFreemodeFlags();

                if (_isHostRole)
                {
                    if (_studioPool != null) _studioPool.HideAll();
                    Ped me = Game.Player.Character;
                    if (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
                    {
                        _pendingLocalApply = true;
                        _pendingSyncAfterApply = false;
                        Notification.PostTicker("~y~Grand Coop V:~w~ Mission Host uses Story Protagonist (Michael/Franklin/Trevor) so story missions trigger. Your Online character stays saved for Partner mode.", false);
                    }
                }
                else
                {
                    // Partner role: apply saved custom GTA Online character automatically!
                    if (_profileLoadedFromServer && _profile != null && _profile.Enabled)
                    {
                        Ped me = Game.Player.Character;
                        bool needApply = (!hadRole || wasHost) || (me != null && me.Exists() && !IsFreemodeModel(me.Model.Hash));
                        if (needApply)
                        {
                            RememberCurrentStoryPed();
                            _pendingLocalApply = true;
                            _pendingSyncAfterApply = true;
                            if (hadRole && wasHost)
                            {
                                Notification.PostTicker("~g~Character Studio:~w~ Restored your saved GTA Online character! (~y~F6~w~ to edit)", false);
                            }
                        }
                    }
                }
            });
        }

        private void OnCharLoadReceived(CustomEventReceivedArgs e)
        {
            if (!_running || e == null || e.Args == null || e.Args.Length < 1) return;
            string raw = e.Args[0] as string ?? "";

            API.QueueAction(() =>
            {
                if (!_running) return;
                _profileLoadedFromServer = true;

                if (string.IsNullOrWhiteSpace(raw))
                {
                    _profile = CharProfile.CreateDefault(0);
                    _dirty = false;
                    UpdateSharedFreemodeFlags();

                    if (_profile.Enabled && _roleKnown && !_isHostRole)
                    {
                        RememberCurrentStoryPed();
                        _pendingLocalApply = true;
                        _pendingSyncAfterApply = true;
                        Notification.PostTicker("~g~Character Studio:~w~ Custom Online character active! Press ~y~F6~w~ to customize.", false);
                    }
                    return;
                }

                _profile = CharProfile.Deserialize(raw);
                _dirty = false;
                UpdateSharedFreemodeFlags();

                if (!_isHostRole && !_savedWeaponsMergedOnce && !string.IsNullOrEmpty(_profile.WeaponsData))
                {
                    _savedWeaponsMergedOnce = true;
                    Ped me = Game.Player.Character;
                    if (me != null && me.Exists() && !me.IsDead)
                    {
                        MergeWeaponsDataIntoPed(me, _profile.WeaponsData);
                    }
                }

                if (_profile.Enabled && _roleKnown && !_isHostRole)
                {
                    RememberCurrentStoryPed();
                    _pendingLocalApply = true;
                    _pendingSyncAfterApply = true;
                    Notification.PostTicker("~g~Character Studio:~w~ Loaded your saved GTA Online character! (~y~F6~w~ to edit)", false);
                }
            });
        }

        private static int ComputeProfileHash(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return 0;
            // Strip ";wp=..." weapon loadout suffix so ammo/weapon updates don't re-apply remote ped appearance
            int wpIdx = raw.IndexOf(";wp=", StringComparison.Ordinal);
            int len = (wpIdx >= 0) ? wpIdx : raw.Length;
            unchecked
            {
                const uint fnvPrime = 16777619u;
                uint h = 2166136261u;
                for (int i = 0; i < len; i++)
                {
                    h ^= (uint)raw[i];
                    h *= fnvPrime;
                }
                return (int)h;
            }
        }

        private void UpdateSharedFreemodeFlags()
        {
            bool localActive = !_isHostRole && _profile != null && _profile.Enabled;
            IsLocalFreemodeActive = localActive;
            try
            {
                AppDomain.CurrentDomain.SetData("StoryCoopCharStudio_IsFreemodeActive", localActive);
            }
            catch { }

            lock (_sharedFreemodeLock)
            {
                _sharedFreemodePlayerIds.Clear();
                if (localActive && API.LocalPlayerID > 0)
                {
                    _sharedFreemodePlayerIds.Add(API.LocalPlayerID);
                }
                foreach (KeyValuePair<int, CharProfile> kv in _remoteProfiles)
                {
                    if (kv.Key == _currentHostPlayerId) continue;
                    if (kv.Value != null && kv.Value.Enabled)
                    {
                        _sharedFreemodePlayerIds.Add(kv.Key);
                    }
                }
            }
        }

        private void OnCharSyncReceived(CustomEventReceivedArgs e)
        {
            if (!_running || e == null || e.Args == null || e.Args.Length < 2) return;

            int senderId;
            try
            {
                senderId = Convert.ToInt32(e.Args[0]);
            }
            catch
            {
                return;
            }
            string raw = e.Args[1] as string ?? "";

            API.QueueAction(() =>
            {
                if (!_running) return;
                if (senderId == API.LocalPlayerID) return;

                if (string.IsNullOrWhiteSpace(raw))
                {
                    _remoteProfiles.Remove(senderId);
                    _remoteProfileHashes.Remove(senderId);
                    _appliedRemoteStates.Remove(senderId);
                    UpdateSharedFreemodeFlags();
                    return;
                }

                CharProfile remote = CharProfile.Deserialize(raw);
                if (!remote.Enabled)
                {
                    _remoteProfiles.Remove(senderId);
                    _remoteProfileHashes.Remove(senderId);
                    _appliedRemoteStates.Remove(senderId);
                    UpdateSharedFreemodeFlags();
                    return;
                }

                int revHash = ComputeProfileHash(raw);
                _remoteProfiles[senderId] = remote;
                _remoteProfileHashes[senderId] = revHash;
                UpdateSharedFreemodeFlags();

                ApplyRemoteProfileIfNeeded(senderId, remote, revHash);
            });
        }

        // ============================================================
        // MAIN TICK & NON-BLOCKING MODEL APPLY
        // ============================================================
        private void OnTick()
        {
            if (!_running) return;

            if (IsSupersededByNewerVersion())
            {
                OnStop();
                return;
            }

            if (!API.IsOnServer)
            {
                _profileRequested = false;
                _profileLoadedFromServer = false;
                _reqAttempts = 0;
                return;
            }

            DateTime now = DateTime.UtcNow;

            // Handshake retry until server replies with EVT_CHAR_LOAD (even if empty)
            if (!_profileLoadedFromServer && _reqAttempts < 10)
            {
                if (!_profileRequested || (now - _lastReqSentAt).TotalSeconds >= 2.0)
                {
                    SendProfileRequest();
                }
            }

            // Detect death -> respawn transition to safely re-apply custom Freemode character (Partners only)
            Ped me = Game.Player.Character;
            if (me != null && me.Exists())
            {
                bool deadNow = me.IsDead || !Game.Player.IsAlive;
                if (_wasDead && !deadNow && !_isHostRole && _profile.Enabled)
                {
                    _pendingLocalApply = true;
                }
                _wasDead = deadNow;
            }

            // Handle deferred / non-blocking model request & swap
            TickPendingLocalApply(now);

            // Periodic remote player enforcement (every 1.5s) so head blend/hair/overlays/props NEVER revert!
            if ((now - _lastRemoteSyncTick).TotalMilliseconds >= 1500.0)
            {
                _lastRemoteSyncTick = now;
                EnforceRemoteProfiles();
            }

            // Periodic local overlay/hair maintenance (every 2.5s when already on Freemode ped as Partner)
            if (!_isHostRole && _profile.Enabled && !_pendingLocalApply && (now - _lastLocalMaintainTick).TotalMilliseconds >= 2500.0)
            {
                _lastLocalMaintainTick = now;
                MaintainLocalFreemodeAppearance();
            }

            // Auto-persist Partner's weapons + attachments + tints every 30s ONLY when owned weapon/attachment structure changes
            // (never on bullet/ammo count ticks!)
            if (!_isHostRole && _roleKnown && _profileLoadedFromServer && !_pendingLocalApply &&
                _profile != null && (now - _lastWeaponPersistCheck).TotalSeconds >= 30.0)
            {
                _lastWeaponPersistCheck = now;
                if (me != null && me.Exists() && !me.IsDead && Game.Player.IsAlive)
                {
                    string curWp = SerializeWeaponsFromPed(me);
                    string curSig = ExtractWeaponStructureSignature(curWp);
                    string prevSig = ExtractWeaponStructureSignature(_profile.WeaponsData);
                    if (!string.IsNullOrEmpty(curWp) && curSig != prevSig)
                    {
                        _profile.WeaponsData = curWp;
                        SaveAndSyncProfile(false);
                    }
                }
            }

            // Debounced live save & sync flush while editing in Studio
            if (_dirty && !_pendingLocalApply && (now - _lastLiveSyncSentAt).TotalMilliseconds >= 1500.0)
            {
                SaveAndSyncProfile(false);
            }

            // Native E-to-Interact Co-op Shops for Partners (Ammu-Nation, LSC, 24/7, Clothing/Barber/Tattoo)
            // Keeps Partner's GTA Online character 100% intact — NEVER morphs into Michael!
            if (!_isHostRole && _roleKnown)
            {
                TickCoopShops();
            }

            // Process LemonUI F6 Studio & Co-op Shop menus
            if (_studioPool != null)
            {
                try { _studioPool.Process(); } catch { }
            }
            if (_shopPool != null)
            {
                try { _shopPool.Process(); } catch { }
            }
        }

        private bool IsSafeToSwapModel()
        {
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
                return false;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead || !Game.Player.IsAlive)
                return false;

            return true;
        }

        // ============================================================
        // NATIVE E-TO-INTERACT CO-OP SHOPS (ZERO MODEL MORPHING!)
        // ============================================================
        private static string ExtractWeaponStructureSignature(string weaponsData)
        {
            if (string.IsNullOrWhiteSpace(weaponsData)) return string.Empty;
            string[] entries = weaponsData.Split('|');
            StringBuilder sb = new StringBuilder(weaponsData.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                if (string.IsNullOrEmpty(entries[i])) continue;
                string[] parts = entries[i].Split(':');
                // Format: hash:ammo:tint:comp1,comp2 -> keep hash, tint, and components; ignore ammo
                string h = parts.Length > 0 ? parts[0] : "";
                string tint = parts.Length > 2 ? parts[2] : "0";
                string comps = parts.Length > 3 ? parts[3] : "";
                if (sb.Length > 0) sb.Append('|');
                sb.Append(h).Append(':').Append(tint).Append(':').Append(comps);
            }
            return sb.ToString();
        }

        private bool TrySpendShopCash(int price)
        {
            if (price <= 0) return true;
            // Partners spend exclusively from the in-memory Co-op Wallet (never mutates SP0/1/2 story saves)
            if (!_isHostRole)
            {
                if (StoryCoopSyncClient.TrySpendPartnerCoopCash(price))
                {
                    return true;
                }
                int available = Math.Max(0, StoryCoopSyncClient.SyncedCoopCash);
                Notification.PostTicker("~r~Not enough co-op cash!~w~ Have ~g~$" + available + "~w~ / Need ~g~$" + price, false);
                return false;
            }

            if (Game.Player.Money >= price)
            {
                Game.Player.Money -= price;
                return true;
            }
            Notification.PostTicker("~r~Not enough cash!~w~ Need ~g~$" + price, false);
            return false;
        }

        private static string FormatComponentDisplayName(string enumName)
        {
            if (string.IsNullOrEmpty(enumName)) return "Attachment";
            string s = enumName;
            int idx = s.LastIndexOf('_');
            if (idx >= 0 && idx < s.Length - 1)
            {
                // Keep meaningful suffix words from WeaponComponentHash enum names
            }
            StringBuilder sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (i > 0 && char.IsUpper(ch) && !char.IsUpper(s[i - 1]))
                {
                    sb.Append(' ');
                }
                sb.Append(ch);
            }
            string pretty = sb.ToString();
            if (pretty.Length > 34) pretty = pretty.Substring(0, 34);
            return pretty;
        }

        private void EnsureShopMenusInitialized()
        {
            if (_shopPool != null) return;
            _shopPool = new ObjectPool();

            // 1. Ammu-Nation Main Menu
            _ammuMenu = new NativeMenu("AMMU-NATION", "Co-op Weapons, Ammo & Attachments");
            _ammuWeaponsMenu = new NativeMenu("AMMU-NATION", "Buy Weapons");
            _ammuAttachMenu = new NativeMenu("AMMU-NATION", "Held Weapon Attachments & Tints");

            NativeItem refillItem = new NativeItem("Refill All Ammo", "Restock ammo on every weapon you own.", "$150");
            refillItem.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                if (!TrySpendShopCash(150)) return;
                List<SavedWeapon> owned = SnapshotWeapons(me);
                for (int i = 0; i < owned.Count; i++)
                {
                    OutputArgument maxArg = new OutputArgument();
                    int maxAmmo = 250;
                    if (Function.Call<bool>(Hash.GET_MAX_AMMO, me.Handle, owned[i].Hash, maxArg))
                    {
                        int m = maxArg.GetResult<int>();
                        if (m > 0) maxAmmo = m;
                    }
                    Function.Call(Hash.SET_PED_AMMO, me.Handle, owned[i].Hash, maxAmmo);
                }
                SaveAndSyncProfile(false);
                Notification.PostTicker("~g~Ammu-Nation:~w~ Refilled ammo for all weapons!", false);
            };
            _ammuMenu.Add(refillItem);

            NativeItem armorItem = new NativeItem("Super Heavy Armor", "Restore body armor to 100%.", "$500");
            armorItem.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                if (!TrySpendShopCash(500)) return;
                me.Armor = 100;
                Notification.PostTicker("~g~Ammu-Nation:~w~ Equipped Super Heavy Armor!", false);
            };
            _ammuMenu.Add(armorItem);

            NativeItem chuteItem = new NativeItem("Parachute", "Equip a reserve parachute.", "$500");
            chuteItem.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                if (!TrySpendShopCash(500)) return;
                Function.Call(Hash.GIVE_WEAPON_TO_PED, me.Handle, unchecked((uint)WeaponHash.Parachute), 1, false, false);
                SaveAndSyncProfile(false);
                Notification.PostTicker("~g~Ammu-Nation:~w~ Equipped Parachute!", false);
            };
            _ammuMenu.Add(chuteItem);

            NativeSubmenuItem buySub = _ammuMenu.AddSubMenu(_ammuWeaponsMenu);
            buySub.Title = "Buy Weapons";
            buySub.Description = "Pistols, SMGs, Shotguns, Rifles, Snipers, Heavy & Throwables.";

            NativeSubmenuItem attachSub = _ammuMenu.AddSubMenu(_ammuAttachMenu);
            attachSub.Title = "Attachments & Tints (Held Gun)";
            attachSub.Description = "Suppressors, scopes, flashlights, extended mags, grips & tints for your active weapon.";
            attachSub.Activated += (s, a) => RebuildHeldWeaponAttachmentsMenu();

            for (int i = 0; i < ShopCatalogWeapons.Length; i++)
            {
                ShopWeaponDef def = ShopCatalogWeapons[i];
                NativeItem wItem = new NativeItem(def.Name, "Purchase or top off ammo for " + def.Name + ".", "$" + def.Price);
                wItem.Activated += (s, a) =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists()) return;
                    uint wh = unchecked((uint)def.Hash);
                    bool already = Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, me.Handle, wh, false);
                    int cost = already ? Math.Min(def.Price, 200) : def.Price;
                    if (!TrySpendShopCash(cost)) return;
                    Function.Call(Hash.GIVE_WEAPON_TO_PED, me.Handle, wh, def.DefaultAmmo, false, true);
                    Function.Call(Hash.SET_CURRENT_PED_WEAPON, me.Handle, wh, true);
                    SaveAndSyncProfile(false);
                    Notification.PostTicker("~g~Ammu-Nation:~w~ " + (already ? "Restocked " : "Purchased ") + def.Name + "!", false);
                };
                _ammuWeaponsMenu.Add(wItem);
            }

            // 2. Los Santos Customs Menu
            _lscMenu = new NativeMenu("LOS SANTOS CUSTOMS", "Co-op Vehicle Repair & Upgrades");

            NativeItem repairItem = new NativeItem("Repair & Wash Vehicle", "Fix all body/engine damage and wash off dirt.", "$250");
            repairItem.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                if (!TrySpendShopCash(250)) return;
                Vehicle v = me.CurrentVehicle;
                Function.Call(Hash.SET_VEHICLE_FIXED, v.Handle);
                Function.Call(Hash.SET_VEHICLE_DIRT_LEVEL, v.Handle, 0.0f);
                Notification.PostTicker("~g~LS Customs:~w~ Vehicle repaired & detailed!", false);
            };
            _lscMenu.Add(repairItem);

            NativeItem maxTuneItem = new NativeItem("Max Performance Upgrade", "Max Engine, Brakes, Transmission, Suspension, Armor, Turbo & Bulletproof Tires.", "$2500");
            maxTuneItem.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                if (!TrySpendShopCash(2500)) return;
                Vehicle v = me.CurrentVehicle;
                Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                int[] perfSlots = new int[] { 11, 12, 13, 15, 16 }; // Engine, Brakes, Trans, Suspension, Armor
                for (int i = 0; i < perfSlots.Length; i++)
                {
                    int cnt = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, perfSlots[i]);
                    if (cnt > 0) Function.Call(Hash.SET_VEHICLE_MOD, v.Handle, perfSlots[i], cnt - 1, false);
                }
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, v.Handle, 18, true); // Turbo
                Function.Call(Hash.SET_VEHICLE_TYRES_CAN_BURST, v.Handle, false); // Bulletproof tires
                Notification.PostTicker("~g~LS Customs:~w~ Max performance tune installed!", false);
            };
            _lscMenu.Add(maxTuneItem);

            NativeListItem<string> primCol = new NativeListItem<string>("Primary Paint ($200)", "Select primary color and press Enter to paint.", LscColorNames);
            primCol.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                if (!TrySpendShopCash(200)) return;
                Vehicle v = me.CurrentVehicle;
                int pCol = LscColorIds[Clamp(primCol.SelectedIndex, 0, LscColorIds.Length - 1)];
                int sCol = (int)v.Mods.SecondaryColor;
                Function.Call(Hash.SET_VEHICLE_COLOURS, v.Handle, pCol, sCol);
                Notification.PostTicker("~g~LS Customs:~w~ Painted primary " + LscColorNames[primCol.SelectedIndex] + "!", false);
            };
            _lscMenu.Add(primCol);

            NativeListItem<string> secCol = new NativeListItem<string>("Secondary Paint ($200)", "Select secondary color and press Enter to paint.", LscColorNames);
            secCol.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                if (!TrySpendShopCash(200)) return;
                Vehicle v = me.CurrentVehicle;
                int pCol = (int)v.Mods.PrimaryColor;
                int sCol = LscColorIds[Clamp(secCol.SelectedIndex, 0, LscColorIds.Length - 1)];
                Function.Call(Hash.SET_VEHICLE_COLOURS, v.Handle, pCol, sCol);
                Notification.PostTicker("~g~LS Customs:~w~ Painted secondary " + LscColorNames[secCol.SelectedIndex] + "!", false);
            };
            _lscMenu.Add(secCol);

            NativeListItem<string> tintItem = new NativeListItem<string>("Window Tint ($150)", "Select window tint and press Enter to apply.", LscWindowTintNames);
            tintItem.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                if (!TrySpendShopCash(150)) return;
                Vehicle v = me.CurrentVehicle;
                Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                Function.Call(Hash.SET_VEHICLE_WINDOW_TINT, v.Handle, LscWindowTintIds[Clamp(tintItem.SelectedIndex, 0, LscWindowTintIds.Length - 1)]);
                Notification.PostTicker("~g~LS Customs:~w~ Applied " + LscWindowTintNames[tintItem.SelectedIndex] + " window tint!", false);
            };
            _lscMenu.Add(tintItem);

            NativeItem xenonItem = new NativeItem("Xenon Headlights", "Install bright Xenon headlights.", "$300");
            xenonItem.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                if (!TrySpendShopCash(300)) return;
                Vehicle v = me.CurrentVehicle;
                Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, v.Handle, 22, true);
                Notification.PostTicker("~g~LS Customs:~w~ Installed Xenon Headlights!", false);
            };
            _lscMenu.Add(xenonItem);

            // 3. 24/7 / LTD / Liquor Store Menu
            _convMenu = new NativeMenu("STORE COUNTER", "Snacks & Supplies");

            NativeItem snackItem = new NativeItem("Buy Snacks (Full Health)", "Restore your health to 100%.", "$25");
            snackItem.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                if (!TrySpendShopCash(25)) return;
                me.Health = me.MaxHealth;
                Notification.PostTicker("~g~Store:~w~ Health restored!", false);
            };
            _convMenu.Add(snackItem);

            NativeItem storeArmor = new NativeItem("Light Body Armor", "Add +50 body armor.", "$250");
            storeArmor.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                if (!TrySpendShopCash(250)) return;
                me.Armor = Math.Min(100, me.Armor + 50);
                Notification.PostTicker("~g~Store:~w~ Equipped Body Armor!", false);
            };
            _convMenu.Add(storeArmor);

            _shopPool.Add(_ammuMenu);
            _shopPool.Add(_ammuWeaponsMenu);
            _shopPool.Add(_ammuAttachMenu);
            _shopPool.Add(_lscMenu);
            _shopPool.Add(_convMenu);
        }

        private void RebuildHeldWeaponAttachmentsMenu()
        {
            if (_ammuAttachMenu == null) return;
            _ammuAttachMenu.Clear();

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            uint curWeapon = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, me.Handle);
            if (curWeapon == 0 || curWeapon == unchecked((uint)WeaponHash.Unarmed))
            {
                _ammuAttachMenu.Add(new NativeItem("Equip a gun first!", "Pull out the weapon you want to customize (e.g. Sniper Rifle, Pistol, Rifle)."));
                return;
            }

            // Weapon Tint selector
            int curTint = Clamp(Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, me.Handle, curWeapon), 0, WeaponTintNames.Length - 1);
            NativeListItem<string> tintList = new NativeListItem<string>("Weapon Tint ($200)", "Press Enter to apply tint to held weapon.", WeaponTintNames);
            tintList.SelectedIndex = curTint;
            tintList.Activated += (s, a) =>
            {
                Ped p = Game.Player.Character;
                if (p == null || !p.Exists()) return;
                if (!TrySpendShopCash(200)) return;
                Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, p.Handle, curWeapon, tintList.SelectedIndex);
                SaveAndSyncProfile(false);
                Notification.PostTicker("~g~Ammu-Nation:~w~ Applied " + WeaponTintNames[tintList.SelectedIndex] + " tint!", false);
            };
            _ammuAttachMenu.Add(tintList);

            // Dynamically discover EVERY real attachment valid for the held weapon!
            Array compVals = Enum.GetValues(typeof(WeaponComponentHash));
            int added = 0;
            HashSet<uint> seen = new HashSet<uint>();
            for (int i = 0; i < compVals.Length; i++)
            {
                WeaponComponentHash wch = (WeaponComponentHash)compVals.GetValue(i);
                uint ch = unchecked((uint)wch);
                if (ch == 0 || ch == unchecked((uint)WeaponComponentHash.Invalid) || !seen.Add(ch)) continue;
                if (!Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, curWeapon, ch)) continue;

                string niceName = FormatComponentDisplayName(wch.ToString());
                bool hasComp = Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, me.Handle, curWeapon, ch);
                NativeItem cItem = new NativeItem(niceName, "Press Enter to equip or remove this attachment.", hasComp ? "~g~Equipped" : "$350");
                uint capturedHash = ch;
                cItem.Activated += (s, a) =>
                {
                    Ped p = Game.Player.Character;
                    if (p == null || !p.Exists()) return;
                    bool nowHas = Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, p.Handle, curWeapon, capturedHash);
                    if (nowHas)
                    {
                        Function.Call(Hash.REMOVE_WEAPON_COMPONENT_FROM_PED, p.Handle, curWeapon, capturedHash);
                        cItem.AltTitle = "$350";
                        SaveAndSyncProfile(false);
                        Notification.PostTicker("~y~Ammu-Nation:~w~ Removed " + niceName + ".", false);
                    }
                    else
                    {
                        if (!TrySpendShopCash(350)) return;
                        Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, p.Handle, curWeapon, capturedHash);
                        cItem.AltTitle = "~g~Equipped";
                        SaveAndSyncProfile(false);
                        Notification.PostTicker("~g~Ammu-Nation:~w~ Equipped " + niceName + "!", false);
                    }
                };
                _ammuAttachMenu.Add(cItem);
                added++;
            }

            if (added == 0)
            {
                _ammuAttachMenu.Add(new NativeItem("No attachments for this weapon", "Switch to a firearm to add scopes, suppressors, flashlights, grips, or mags."));
            }
        }

        private void TickCoopShops()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead || !Game.Player.IsAlive ||
                Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
            {
                if (_shopPool != null && _shopPool.AreAnyVisible) _shopPool.HideAll();
                _activeShopKind = CoopShopKind.None;
                _activeShopZoneIdx = -1;
                return;
            }

            // Close shop menu cleanly if Partner walked far away from the shop
            if (_shopPool != null && _shopPool.AreAnyVisible)
            {
                if (_activeShopZoneIdx >= 0 && _activeShopZoneIdx < CoopShopZones.Length)
                {
                    ShopInteractZone az = CoopShopZones[_activeShopZoneIdx];
                    float dx = me.Position.X - az.X;
                    float dy = me.Position.Y - az.Y;
                    float dz = me.Position.Z - az.Z;
                    float maxR = az.Radius + 8f;
                    if (dx * dx + dy * dy + dz * dz > maxR * maxR)
                    {
                        _shopPool.HideAll();
                    }
                }
                return;
            }

            if ((_studioPool != null && _studioPool.AreAnyVisible) || API.IsChatFocused || me.IsInCombat)
                return;

            GTA.Math.Vector3 pos = me.Position;
            int foundIdx = -1;
            CoopShopKind foundKind = CoopShopKind.None;
            for (int i = 0; i < CoopShopZones.Length; i++)
            {
                ShopInteractZone z = CoopShopZones[i];
                float dx = pos.X - z.X;
                float dy = pos.Y - z.Y;
                float dz = pos.Z - z.Z;
                if (dx * dx + dy * dy + dz * dz <= z.Radius * z.Radius)
                {
                    if (z.Kind == CoopShopKind.LSCustoms && !me.IsInVehicle()) continue;
                    if (z.Kind != CoopShopKind.LSCustoms && me.IsInVehicle()) continue;
                    if (z.Kind == CoopShopKind.WardrobeStudio && !IsLocalFreemodeActive) continue;
                    foundIdx = i;
                    foundKind = z.Kind;
                    break;
                }
            }

            _activeShopZoneIdx = foundIdx;
            _activeShopKind = foundKind;
            if (foundKind == CoopShopKind.None) return;

            string prompt = "";
            if (foundKind == CoopShopKind.AmmuNation)
                prompt = "Press ~INPUT_CONTEXT~ to browse weapons & attachments at Ammu-Nation";
            else if (foundKind == CoopShopKind.LSCustoms)
                prompt = "Press ~INPUT_CONTEXT~ to customize vehicle at Los Santos Customs";
            else if (foundKind == CoopShopKind.Convenience)
                prompt = "Press ~INPUT_CONTEXT~ to buy snacks & supplies";
            else if (foundKind == CoopShopKind.WardrobeStudio)
                prompt = "Press ~INPUT_CONTEXT~ to customize your look in Character Studio";

            if (!string.IsNullOrEmpty(prompt))
            {
                Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, prompt);
                Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, false, -1);
            }

            bool pressedE = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 51) ||
                            Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 51);
            if (!pressedE) return;

            if (foundKind == CoopShopKind.WardrobeStudio)
            {
                OpenStudio();
                return;
            }

            EnsureShopMenusInitialized();
            if (foundKind == CoopShopKind.AmmuNation && _ammuMenu != null)
            {
                _ammuMenu.Visible = true;
            }
            else if (foundKind == CoopShopKind.LSCustoms && _lscMenu != null)
            {
                _lscMenu.Visible = true;
            }
            else if (foundKind == CoopShopKind.Convenience && _convMenu != null)
            {
                _convMenu.Visible = true;
            }
        }

        private void TickPendingLocalApply(DateTime now)
        {
            if (!_pendingLocalApply) return;
            if (!IsSafeToSwapModel()) return;

            Ped me = Game.Player.Character;
            int targetHash = _isHostRole ? GetStoryTargetModelHash() : _profile.TargetModelHash;

            // If we're already on the target model, just apply appearance immediately (no swap needed!)
            if (me.Model.Hash == targetHash)
            {
                if (_streamingModelHash != 0)
                {
                    Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, _streamingModelHash);
                    _streamingModelHash = 0;
                }

                if (_profile.Enabled && IsFreemodeModel(me.Model.Hash))
                {
                    ApplyFreemodeAppearanceToPed(me, _profile, true);
                    _lastLocalAppliedPedHandle = me.Handle;
                    _lastLocalAppliedProfileHash = ComputeProfileHash(_profile.Serialize());
                    _lastLocalAppliedModelHash = me.Model.Hash;
                }
                UpdateSharedFreemodeFlags();

                _pendingLocalApply = false;
                if (_pendingSyncAfterApply)
                {
                    _pendingSyncAfterApply = false;
                    SaveAndSyncProfile(false);
                }
                return;
            }

            // Non-blocking model streaming
            if (_streamingModelHash != targetHash)
            {
                if (_streamingModelHash != 0)
                {
                    Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, _streamingModelHash);
                }
                _streamingModelHash = targetHash;
                _streamingStartedAt = now;
                Function.Call(Hash.REQUEST_MODEL, targetHash);
                return;
            }

            if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, targetHash))
            {
                if ((now - _streamingStartedAt).TotalSeconds > 8.0)
                {
                    Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, targetHash);
                    _streamingModelHash = 0;
                    _pendingLocalApply = false;
                    Notification.PostTicker("~r~Character Studio:~w~ Model failed to stream in time.", false);
                }
                return;
            }

            // Model is loaded! Swap cleanly while preserving weapons, health, armor & vehicle seat.
            SwapPlayerModelSafely(targetHash);
            _streamingModelHash = 0;
            _pendingLocalApply = false;

            if (_pendingSyncAfterApply)
            {
                _pendingSyncAfterApply = false;
                SaveAndSyncProfile(false);
            }
        }

        private void SwapPlayerModelSafely(int targetHash)
        {
            Ped oldPed = Game.Player.Character;
            if (oldPed == null || !oldPed.Exists()) return;

            // Snapshot health & armor
            int savedHealth = oldPed.Health;
            int savedArmor = oldPed.Armor;

            // Snapshot vehicle & seat index
            Vehicle savedVeh = null;
            int savedSeat = -2;
            if (oldPed.IsInVehicle())
            {
                Vehicle v = oldPed.CurrentVehicle;
                if (v != null && v.Exists())
                {
                    savedVeh = v;
                    int cap = Math.Max(v.PassengerCapacity, 4);
                    for (int s = -1; s < cap; s++)
                    {
                        if (Function.Call<int>(Hash.GET_PED_IN_VEHICLE_SEAT, v.Handle, s) == oldPed.Handle)
                        {
                            savedSeat = s;
                            break;
                        }
                    }
                    if (savedSeat < -1) savedSeat = -1;
                }
            }

            // Snapshot owned weapons & ammo
            List<SavedWeapon> savedWeapons = SnapshotWeapons(oldPed);
            uint selectedWeapon = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, oldPed.Handle);

            // Perform model swap
            Function.Call(Hash.SET_PLAYER_MODEL, Game.Player.Handle, targetHash);
            Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, targetHash);

            Ped newPed = Game.Player.Character;
            if (newPed == null || !newPed.Exists()) return;

            // Immediately set default component variation & Freemode blend so ped is NEVER invisible/checkerboarded!
            Function.Call(Hash.SET_PED_DEFAULT_COMPONENT_VARIATION, newPed.Handle);
            if (_profile.Enabled && IsFreemodeModel(newPed.Model.Hash))
            {
                ApplyFreemodeAppearanceToPed(newPed, _profile, true);
                _lastLocalAppliedPedHandle = newPed.Handle;
                _lastLocalAppliedProfileHash = ComputeProfileHash(_profile.Serialize());
                _lastLocalAppliedModelHash = newPed.Model.Hash;
            }
            UpdateSharedFreemodeFlags();

            // Restore health & armor
            int maxH = Function.Call<int>(Hash.GET_PED_MAX_HEALTH, newPed.Handle);
            if (maxH < 100) maxH = 200;
            int targetHealth = Clamp(savedHealth, 100, maxH);
            Function.Call(Hash.SET_ENTITY_HEALTH, newPed.Handle, targetHealth, 0);
            Function.Call(Hash.SET_PED_ARMOUR, newPed.Handle, Clamp(savedArmor, 0, 100));

            // Restore weapons, ammo, tints & attachments (suppressors, scopes, flashlights, extended mags, grips)
            for (int i = 0; i < savedWeapons.Count; i++)
            {
                SavedWeapon sw = savedWeapons[i];
                Function.Call(Hash.GIVE_WEAPON_TO_PED, newPed.Handle, sw.Hash, sw.Ammo, false, false);
                Function.Call(Hash.SET_PED_AMMO, newPed.Handle, sw.Hash, sw.Ammo);
                if (sw.Tint > 0)
                {
                    Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, newPed.Handle, sw.Hash, sw.Tint);
                }
                if (sw.Components != null)
                {
                    for (int c = 0; c < sw.Components.Count; c++)
                    {
                        Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, newPed.Handle, sw.Hash, sw.Components[c]);
                    }
                }
            }
            if (selectedWeapon != 0 && Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, newPed.Handle, selectedWeapon, false))
            {
                Function.Call(Hash.SET_CURRENT_PED_WEAPON, newPed.Handle, selectedWeapon, true);
            }

            // Restore vehicle seat
            if (savedVeh != null && savedVeh.Exists() && savedSeat >= -1)
            {
                Function.Call(Hash.SET_PED_INTO_VEHICLE, newPed.Handle, savedVeh.Handle, savedSeat);
            }
        }

        private static List<SavedWeapon> SnapshotWeapons(Ped ped)
        {
            List<SavedWeapon> list = new List<SavedWeapon>();
            if (ped == null || !ped.Exists()) return list;

            if (_allWeaponsCache == null)
            {
                Array rawVals = Enum.GetValues(typeof(WeaponHash));
                List<WeaponHash> filtered = new List<WeaponHash>(rawVals.Length);
                for (int i = 0; i < rawVals.Length; i++)
                {
                    WeaponHash wh = (WeaponHash)rawVals.GetValue(i);
                    if (wh == WeaponHash.Unarmed) continue;
                    filtered.Add(wh);
                }
                _allWeaponsCache = filtered.ToArray();
            }

            if (_allWeaponComponentsCache == null)
            {
                try
                {
                    Array compVals = Enum.GetValues(typeof(WeaponComponentHash));
                    List<uint> comps = new List<uint>(compVals.Length);
                    for (int i = 0; i < compVals.Length; i++)
                    {
                        uint ch = unchecked((uint)(WeaponComponentHash)compVals.GetValue(i));
                        if (ch == 0 || ch == unchecked((uint)WeaponComponentHash.Invalid)) continue;
                        comps.Add(ch);
                    }
                    _allWeaponComponentsCache = comps.ToArray();
                }
                catch
                {
                    _allWeaponComponentsCache = new uint[0];
                }
            }

            int h = ped.Handle;
            for (int i = 0; i < _allWeaponsCache.Length; i++)
            {
                uint wh = unchecked((uint)_allWeaponsCache[i]);
                if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, h, wh, false))
                {
                    int ammo = Function.Call<int>(Hash.GET_AMMO_IN_PED_WEAPON, h, wh);
                    int tint = Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, h, wh);
                    List<uint> ownedComps = null;
                    for (int c = 0; c < _allWeaponComponentsCache.Length; c++)
                    {
                        uint ch = _allWeaponComponentsCache[c];
                        if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, h, wh, ch))
                        {
                            if (ownedComps == null) ownedComps = new List<uint>(4);
                            ownedComps.Add(ch);
                        }
                    }

                    SavedWeapon sw;
                    sw.Hash = wh;
                    sw.Ammo = Math.Max(0, ammo);
                    sw.Tint = tint;
                    sw.Components = ownedComps;
                    list.Add(sw);
                }
            }
            return list;
        }

        private static string SerializeWeaponsFromPed(Ped ped)
        {
            List<SavedWeapon> list = SnapshotWeapons(ped);
            if (list == null || list.Count == 0) return "";
            StringBuilder sb = new StringBuilder(list.Count * 28);
            for (int i = 0; i < list.Count; i++)
            {
                SavedWeapon sw = list[i];
                if (i > 0) sb.Append('|');
                sb.Append(sw.Hash.ToString(CultureInfo.InvariantCulture));
                sb.Append(':').Append(sw.Ammo.ToString(CultureInfo.InvariantCulture));
                sb.Append(':').Append(sw.Tint.ToString(CultureInfo.InvariantCulture));
                sb.Append(':');
                if (sw.Components != null)
                {
                    for (int c = 0; c < sw.Components.Count; c++)
                    {
                        if (c > 0) sb.Append('.');
                        sb.Append(sw.Components[c].ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
            return sb.ToString();
        }

        // Non-destructively merges saved co-op weapons/attachments/tints onto whatever weapons the player brought from their own save
        private static void MergeWeaponsDataIntoPed(Ped ped, string weaponsData)
        {
            if (ped == null || !ped.Exists() || string.IsNullOrEmpty(weaponsData)) return;
            int h = ped.Handle;
            string[] entries = weaponsData.Split('|');
            for (int i = 0; i < entries.Length; i++)
            {
                string[] f = entries[i].Split(':');
                if (f.Length < 3) continue;
                uint wh;
                int ammo, tint;
                if (!uint.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out wh) || wh == 0) continue;
                if (!int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ammo)) ammo = 120;
                if (!int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out tint)) tint = 0;

                if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, h, wh, false))
                {
                    Function.Call(Hash.GIVE_WEAPON_TO_PED, h, wh, Math.Max(0, ammo), false, false);
                }
                else
                {
                    int curAmmo = Function.Call<int>(Hash.GET_AMMO_IN_PED_WEAPON, h, wh);
                    if (ammo > curAmmo)
                    {
                        Function.Call(Hash.SET_PED_AMMO, h, wh, ammo);
                    }
                }
                if (tint > 0)
                {
                    Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, h, wh, tint);
                }
                if (f.Length >= 4 && !string.IsNullOrEmpty(f[3]))
                {
                    string[] compParts = f[3].Split('.');
                    for (int c = 0; c < compParts.Length; c++)
                    {
                        uint ch;
                        if (uint.TryParse(compParts[c], NumberStyles.Integer, CultureInfo.InvariantCulture, out ch) && ch != 0)
                        {
                            if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, h, wh, ch))
                            {
                                Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, h, wh, ch);
                            }
                        }
                    }
                }
            }
        }

        private void RememberCurrentStoryPed()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            int h = me.Model.Hash;
            if (h == HashMichael) _profile.StoryPed = 0;
            else if (h == HashFranklin) _profile.StoryPed = 1;
            else if (h == HashTrevor) _profile.StoryPed = 2;
        }

        // ============================================================
        // FREEMODE APPEARANCE APPLICATION (LOCAL & REMOTE)
        // ============================================================
        private static bool IsFreemodeModel(int modelHash)
        {
            return modelHash == HashFreemodeMale || modelHash == HashFreemodeFemale;
        }

        private void MaintainLocalFreemodeAppearance()
        {
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
                return;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;
            if (!IsFreemodeModel(me.Model.Hash)) return;

            int curProfileHash = ComputeProfileHash(_profile.Serialize());
            if (_lastLocalAppliedPedHandle == me.Handle &&
                _lastLocalAppliedProfileHash == curProfileHash &&
                _lastLocalAppliedModelHash == me.Model.Hash &&
                me.Model.Hash == _profile.TargetModelHash)
            {
                return;
            }

            ApplyFreemodeAppearanceToPed(me, _profile, _lastLocalAppliedPedHandle != me.Handle || _lastLocalAppliedModelHash != me.Model.Hash);
            _lastLocalAppliedPedHandle = me.Handle;
            _lastLocalAppliedProfileHash = curProfileHash;
            _lastLocalAppliedModelHash = me.Model.Hash;
        }

        private void ApplyRemoteProfileIfNeeded(int playerId, CharProfile prof, int profileHash)
        {
            if (prof == null || !prof.Enabled) return;
            if (playerId > 0 && playerId == _currentHostPlayerId)
            {
                _appliedRemoteStates.Remove(playerId);
                return;
            }

            Ped rp = GetRemotePlayerPed(playerId);
            if (rp == null || !rp.Exists()) return;

            int pedModel = rp.Model.Hash;
            if (!IsFreemodeModel(pedModel))
            {
                // Remote ped is not a Freemode model yet — invalidate cache so it applies the instant RAGECOOP swaps it
                _appliedRemoteStates.Remove(playerId);
                return;
            }

            AppliedRemoteState prev;
            bool hasPrev = _appliedRemoteStates.TryGetValue(playerId, out prev);
            bool modelMatchesProfile = (pedModel == prof.TargetModelHash);

            // Only re-apply when ped handle changed (respawn/restream), profile content changed, or model doesn't match profile!
            // Preserves battle decals/blood and eliminates periodic frame stutters in 4+ player lobbies.
            if (hasPrev &&
                prev.PedHandle == rp.Handle &&
                prev.ProfileHash == profileHash &&
                prev.ModelHash == pedModel &&
                modelMatchesProfile)
            {
                return;
            }

            ApplyFreemodeAppearanceToPed(rp, prof, true);
            _appliedRemoteStates[playerId] = new AppliedRemoteState
            {
                PedHandle = rp.Handle,
                ProfileHash = profileHash,
                ModelHash = pedModel
            };
        }

        private void EnforceRemoteProfiles()
        {
            if (_remoteProfiles.Count == 0) return;

            // Prune stale applied-state entries for players no longer connected
            if (_appliedRemoteStates.Count > 0)
            {
                try
                {
                    Dictionary<int, RageCoop.Client.Player> players = API.Players;
                    if (players != null)
                    {
                        List<int> drop = null;
                        foreach (int pid in _appliedRemoteStates.Keys)
                        {
                            if (!players.ContainsKey(pid))
                            {
                                if (drop == null) drop = new List<int>();
                                drop.Add(pid);
                            }
                        }
                        if (drop != null)
                        {
                            for (int i = 0; i < drop.Count; i++) _appliedRemoteStates.Remove(drop[i]);
                        }
                    }
                }
                catch { }
            }

            foreach (KeyValuePair<int, CharProfile> kv in _remoteProfiles)
            {
                if (kv.Key == API.LocalPlayerID) continue;
                CharProfile prof = kv.Value;
                if (prof == null || !prof.Enabled) continue;

                int revHash;
                if (!_remoteProfileHashes.TryGetValue(kv.Key, out revHash))
                {
                    revHash = ComputeProfileHash(prof.Serialize());
                    _remoteProfileHashes[kv.Key] = revHash;
                }

                ApplyRemoteProfileIfNeeded(kv.Key, prof, revHash);
            }
        }

        private static void ApplyFreemodeAppearanceToPed(Ped ped, CharProfile p, bool applyHeadBlend)
        {
            if (ped == null || !ped.Exists() || p == null) return;
            int h = ped.Handle;

            // 1. Head Blend (Face Heritage & Skin Tone Mix)
            if (applyHeadBlend)
            {
                float shapeMix = Clamp(p.ShapeMix, 0, 100) / 100f;
                float skinMix = Clamp(p.SkinMix, 0, 100) / 100f;
                int fa = Clamp(p.Father, 0, 45);
                int mo = Clamp(p.Mother, 0, 45);
                Function.Call(Hash.SET_PED_HEAD_BLEND_DATA, h, fa, mo, 0, fa, mo, 0, shapeMix, skinMix, 0f, false);
            }

            // 2. Hair Style (comp 2) + Hair Color & Highlight + Eye Color
            int maxHair = Math.Max(1, Function.Call<int>(Hash.GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS, h, 2));
            int hairDraw = Clamp(p.HairDrawable, 0, maxHair - 1);
            if (Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, h, 2) != hairDraw)
            {
                Function.Call(Hash.SET_PED_COMPONENT_VARIATION, h, 2, hairDraw, 0, 0);
            }
            Function.Call(Hash.SET_PED_HAIR_TINT, h, Clamp(p.HairColor, 0, 63), Clamp(p.HairHighlight, 0, 63));
            Function.Call(Hash.SET_HEAD_BLEND_EYE_COLOR, h, Clamp(p.EyeColor, 0, 31));

            // 3. Facial Hair / Beard (overlay 1, colorType 1)
            if (p.Beard < 0)
            {
                Function.Call(Hash.SET_PED_HEAD_OVERLAY, h, 1, 255, 0f);
            }
            else
            {
                Function.Call(Hash.SET_PED_HEAD_OVERLAY, h, 1, Clamp(p.Beard, 0, 28), 1.0f);
                Function.Call(Hash.SET_PED_HEAD_OVERLAY_TINT, h, 1, 1, Clamp(p.BeardColor, 0, 63), Clamp(p.BeardColor, 0, 63));
            }

            // 4. Eyebrows (overlay 2, colorType 1)
            Function.Call(Hash.SET_PED_HEAD_OVERLAY, h, 2, Clamp(p.Eyebrows, 0, 33), 1.0f);
            Function.Call(Hash.SET_PED_HEAD_OVERLAY_TINT, h, 2, 1, Clamp(p.EyebrowColor, 0, 63), Clamp(p.EyebrowColor, 0, 63));

            // 5. Makeup (overlay 4)
            if (p.Makeup < 0)
            {
                Function.Call(Hash.SET_PED_HEAD_OVERLAY, h, 4, 255, 0f);
            }
            else
            {
                Function.Call(Hash.SET_PED_HEAD_OVERLAY, h, 4, Clamp(p.Makeup, 0, 74), 0.85f);
            }

            // 6. Lipstick (overlay 8, colorType 2)
            if (p.Lipstick < 0)
            {
                Function.Call(Hash.SET_PED_HEAD_OVERLAY, h, 8, 255, 0f);
            }
            else
            {
                Function.Call(Hash.SET_PED_HEAD_OVERLAY, h, 8, Clamp(p.Lipstick, 0, 9), 0.85f);
                Function.Call(Hash.SET_PED_HEAD_OVERLAY_TINT, h, 8, 2, Clamp(p.LipstickColor, 0, 63), Clamp(p.LipstickColor, 0, 63));
            }

            // 7. Clothing Components (clamped to valid drawables/textures, only set when changed)
            for (int i = 0; i < ClothingComponentIds.Length; i++)
            {
                int c = ClothingComponentIds[i];
                int maxDraw = Function.Call<int>(Hash.GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS, h, c);
                if (maxDraw <= 0) continue;

                int d = Clamp(p.CompDraw[c], 0, maxDraw - 1);
                int maxTex = Function.Call<int>(Hash.GET_NUMBER_OF_PED_TEXTURE_VARIATIONS, h, c, d);
                int t = maxTex > 0 ? Clamp(p.CompTex[c], 0, maxTex - 1) : 0;

                int curD = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, h, c);
                int curT = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, h, c);
                if (curD != d || curT != t)
                {
                    Function.Call(Hash.SET_PED_COMPONENT_VARIATION, h, c, d, t, 0);
                }
            }

            // 8. Props (Hat 0, Glasses 1, Ears 2, Watch 6, Bracelet 7)
            for (int i = 0; i < PropSlotIds.Length; i++)
            {
                int slot = PropSlotIds[i];
                int d = p.PropDraw[slot];
                int curD = Function.Call<int>(Hash.GET_PED_PROP_INDEX, h, slot);

                if (d < 0)
                {
                    if (curD >= 0)
                    {
                        Function.Call(Hash.CLEAR_PED_PROP, h, slot);
                    }
                    continue;
                }

                int maxDraw = Function.Call<int>(Hash.GET_NUMBER_OF_PED_PROP_DRAWABLE_VARIATIONS, h, slot);
                if (maxDraw <= 0)
                {
                    if (curD >= 0) Function.Call(Hash.CLEAR_PED_PROP, h, slot);
                    continue;
                }

                d = Clamp(d, 0, maxDraw - 1);
                int maxTex = Function.Call<int>(Hash.GET_NUMBER_OF_PED_PROP_TEXTURE_VARIATIONS, h, slot, d);
                int t = maxTex > 0 ? Clamp(p.PropTex[slot], 0, maxTex - 1) : 0;
                int curT = curD >= 0 ? Function.Call<int>(Hash.GET_PED_PROP_TEXTURE_INDEX, h, slot) : -1;

                if (curD != d || curT != t)
                {
                    Function.Call(Hash.SET_PED_PROP_INDEX, h, slot, d, t, true);
                }
            }
        }

        private Ped GetRemotePlayerPed(int playerId)
        {
            try
            {
                Ped resolved = StoryCoopSyncClient.ResolveRemotePlayerPed(playerId);
                if (resolved != null && resolved.Exists())
                {
                    return resolved;
                }
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null && players.ContainsKey(playerId))
                {
                    RageCoop.Client.Player pl = players[playerId];
                    if (pl != null && pl.Character != null && pl.Character.MainPed != null && pl.Character.MainPed.Exists())
                    {
                        if (pl.Position.LengthSquared() <= 1f || pl.Character.MainPed.Position.DistanceTo(pl.Position) < 35f)
                        {
                            return pl.Character.MainPed;
                        }
                    }
                }
            }
            catch { }
            return null;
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
            bool female = (p.Gender == 1);
            ClearClothingAndProps(p);

            // Reset makeup/lipstick by default
            p.Makeup = -1;
            p.Lipstick = -1;
            p.LipstickColor = 0;

            if (!female)
            {
                // ---- MALE FREEMODE PRESETS ----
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
            else
            {
                // ---- FEMALE FREEMODE PRESETS ----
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

        // ============================================================
        // MENU BUILDING & HELPERS
        // ============================================================
        private int GetCompMaxDraw(int comp)
        {
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
            {
                int n = Function.Call<int>(Hash.GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS, me.Handle, comp);
                if (n > 0) return n - 1;
            }
            return 100;
        }

        private int GetCompMaxTex(int comp, int draw)
        {
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
            {
                int n = Function.Call<int>(Hash.GET_NUMBER_OF_PED_TEXTURE_VARIATIONS, me.Handle, comp, draw);
                if (n > 0) return n - 1;
            }
            return 15;
        }

        private int GetPropMaxDraw(int slot)
        {
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
            {
                int n = Function.Call<int>(Hash.GET_NUMBER_OF_PED_PROP_DRAWABLE_VARIATIONS, me.Handle, slot);
                if (n > 0) return n - 1;
            }
            return 60;
        }

        private int GetPropMaxTex(int slot, int draw)
        {
            if (draw < 0) return 0;
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
            {
                int n = Function.Call<int>(Hash.GET_NUMBER_OF_PED_PROP_TEXTURE_VARIATIONS, me.Handle, slot, draw);
                if (n > 0) return n - 1;
            }
            return 15;
        }

        private void StepComponent(int comp, int delta, bool isTexture)
        {
            if (!_profile.Enabled)
            {
                RememberCurrentStoryPed();
                _profile.Enabled = true;
            }

            if (!isTexture)
            {
                int maxD = GetCompMaxDraw(comp);
                _profile.CompDraw[comp] = Wrap(_profile.CompDraw[comp] + delta, 0, maxD);
                _profile.CompTex[comp] = 0;
            }
            else
            {
                int maxT = GetCompMaxTex(comp, _profile.CompDraw[comp]);
                _profile.CompTex[comp] = Wrap(_profile.CompTex[comp] + delta, 0, maxT);
            }
            MarkModifiedAndApply(false);
        }

        private void StepProp(int slot, int delta, bool isTexture)
        {
            if (!_profile.Enabled)
            {
                RememberCurrentStoryPed();
                _profile.Enabled = true;
            }

            if (!isTexture)
            {
                int maxD = GetPropMaxDraw(slot);
                _profile.PropDraw[slot] = Wrap(_profile.PropDraw[slot] + delta, -1, maxD);
                _profile.PropTex[slot] = 0;
            }
            else
            {
                if (_profile.PropDraw[slot] < 0) return;
                int maxT = GetPropMaxTex(slot, _profile.PropDraw[slot]);
                _profile.PropTex[slot] = Wrap(_profile.PropTex[slot] + delta, 0, maxT);
            }
            MarkModifiedAndApply(false);
        }

        // ============================================================
        // LEMONUI CHARACTER & SWAG STUDIO (F6)
        // ============================================================
        private void EnsureStudioMenusInitialized()
        {
            if (_studioPool != null) return;

            _studioPool = new ObjectPool();

            _studioMain = new NativeMenu("CHARACTER STUDIO", "GTA ONLINE FREEMODE & SWAG", "Customize your persistent GTA Online character — saved per username on the server!")
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };
            _studioMain.Closed += (s, e) =>
            {
                if (_dirty) SaveAndSyncProfile(true);
            };

            _presetsMenu = new NativeMenu("CHARACTER STUDIO", "SWAG PRESETS", "One-click complete GTA Online outfits & styles")
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };
            _faceMenu = new NativeMenu("CHARACTER STUDIO", "FACE, HERITAGE & HAIR", "Customize parents, blend, hair, eyes & grooming")
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };
            _clothingMenu = new NativeMenu("CHARACTER STUDIO", "CLOTHING & OUTFITS", "Jackets, shirts, torso, pants & shoes")
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };
            _gearMenu = new NativeMenu("CHARACTER STUDIO", "GEAR & ACCESSORIES", "Masks, chains/ties, body armor & bags")
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };
            _propsMenu = new NativeMenu("CHARACTER STUDIO", "PROPS & JEWELRY", "Hats, glasses, earrings, watches & bracelets")
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };

            // ---- MAIN STUDIO MENU ----
            _uiEnabledChk = new NativeCheckboxItem(
                "Use Custom Online Character",
                "Toggle between your custom GTA Online Freemode character and a Story Protagonist.",
                _profile.Enabled
            );
            _uiEnabledChk.CheckboxChanged += (s, e) =>
            {
                if (_syncingStudioUi) return;
                if (!_profile.Enabled && _uiEnabledChk.Checked) RememberCurrentStoryPed();
                _profile.Enabled = _uiEnabledChk.Checked;
                MarkModifiedAndApply(true);
            };
            _studioMain.Add(_uiEnabledChk);

            _uiGenderList = new NativeListItem<string>("Gender", "Choose Male (mp_m_freemode_01) or Female (mp_f_freemode_01).", "Male", "Female");
            _uiGenderList.ItemChanged += (s, e) =>
            {
                if (_syncingStudioUi) return;
                int newG = _uiGenderList.SelectedIndex;
                if (newG != _profile.Gender)
                {
                    if (!_profile.Enabled) RememberCurrentStoryPed();
                    _profile.Enabled = true;
                    _profile.Gender = newG;
                    ApplyPreset(0, "Street Boss");
                    SyncStudioUiFromProfile();
                }
            };
            _studioMain.Add(_uiGenderList);

            _uiStoryPedList = new NativeListItem<string>("Story Protagonist Fallback", "Character used whenever Custom Online Character is turned OFF.", StoryPedNames);
            _uiStoryPedList.ItemChanged += (s, e) =>
            {
                if (_syncingStudioUi) return;
                _profile.StoryPed = _uiStoryPedList.SelectedIndex;
                if (!_profile.Enabled) MarkModifiedAndApply(true);
            };
            _studioMain.Add(_uiStoryPedList);

            _studioMain.AddSubMenu(_presetsMenu, ">>>");
            _studioMain.AddSubMenu(_faceMenu, ">>>");
            _studioMain.AddSubMenu(_clothingMenu, ">>>");
            _studioMain.AddSubMenu(_gearMenu, ">>>");
            _studioMain.AddSubMenu(_propsMenu, ">>>");

            NativeItem itemSave = new NativeItem("Save & Sync Profile Now", "Saves your look permanently to your server profile and broadcasts it to all players.");
            itemSave.Activated += (s, e) => SaveAndSyncProfile(true);
            _studioMain.Add(itemSave);

            // ---- SUBMENU: SWAG PRESETS ----
            AddPresetButton("Street Boss", "Hoodie/bomber, chains, shades, cap & sneakers.", 0);
            AddPresetButton("High Roller Suit", "Sharp tailored suit jacket, dress shirt/tie, slacks, watch & shades.", 1);
            AddPresetButton("Tactical Heist", "Armored vest, combat pants, gloves, heist mask & tactical boots.", 2);
            AddPresetButton("Biker Outlaw", "Leather jacket, denim jeans, boots, shades & outlaw style.", 3);
            AddPresetButton("Beach Casual", "Open shirt/tee, shorts, shades & laid-back kicks.", 4);

            NativeItem itemRand = new NativeItem("~y~Randomize Look!", "Generates a fresh random GTA Online heritage, hair, colors & outfit.");
            itemRand.Activated += (s, e) =>
            {
                RandomizeLook();
                SyncStudioUiFromProfile();
            };
            _presetsMenu.Add(itemRand);

            // ---- SUBMENU: FACE, HERITAGE & HAIR ----
            _uiFatherList = new NativeListItem<string>("Father Heritage", "Paternal facial structure & skin genetics.", ParentNames);
            _uiFatherList.ItemChanged += (s, e) => { if (_syncingStudioUi) return; EnsureOnlineEnabled(); _profile.Father = _uiFatherList.SelectedIndex; MarkModifiedAndApply(false); };
            _faceMenu.Add(_uiFatherList);

            _uiMotherList = new NativeListItem<string>("Mother Heritage", "Maternal facial structure & skin genetics.", ParentNames);
            _uiMotherList.ItemChanged += (s, e) => { if (_syncingStudioUi) return; EnsureOnlineEnabled(); _profile.Mother = _uiMotherList.SelectedIndex; MarkModifiedAndApply(false); };
            _faceMenu.Add(_uiMotherList);

            _uiShapeMix = AddStudioSlider(_faceMenu, "Face Shape Blend", "0% = Father, 100% = Mother.", 100, _profile.ShapeMix, 5, v => { _profile.ShapeMix = v; MarkModifiedAndApply(false); });
            _uiSkinMix = AddStudioSlider(_faceMenu, "Skin Tone Blend", "0% = Father, 100% = Mother.", 100, _profile.SkinMix, 5, v => { _profile.SkinMix = v; MarkModifiedAndApply(false); });
            _uiHairDraw = AddStudioSlider(_faceMenu, "Hair Style", "Cycle through GTA Online hairstyles.", 80, _profile.HairDrawable, 1, v => { _profile.HairDrawable = v; MarkModifiedAndApply(false); });
            _uiHairCol = AddStudioSlider(_faceMenu, "Hair Color", "Primary hair color (0-63).", 63, _profile.HairColor, 1, v => { _profile.HairColor = v; MarkModifiedAndApply(false); });
            _uiHairHi = AddStudioSlider(_faceMenu, "Hair Highlight", "Secondary highlight color (0-63).", 63, _profile.HairHighlight, 1, v => { _profile.HairHighlight = v; MarkModifiedAndApply(false); });

            _uiEyeCol = new NativeListItem<string>("Eye Color", "Choose eye lens color.", EyeColorNames);
            _uiEyeCol.ItemChanged += (s, e) => { if (_syncingStudioUi) return; EnsureOnlineEnabled(); _profile.EyeColor = _uiEyeCol.SelectedIndex; MarkModifiedAndApply(false); };
            _faceMenu.Add(_uiEyeCol);

            _uiBeard = AddStudioSlider(_faceMenu, "Beard / Facial Hair", "0 = None, 1-29 = Beard styles.", 29, _profile.Beard + 1, 1, v => { _profile.Beard = v - 1; MarkModifiedAndApply(false); });
            _uiBeardCol = AddStudioSlider(_faceMenu, "Beard Color", "Facial hair tint (0-63).", 63, _profile.BeardColor, 1, v => { _profile.BeardColor = v; MarkModifiedAndApply(false); });
            _uiEyebrows = AddStudioSlider(_faceMenu, "Eyebrows", "Eyebrow shape (0-33).", 33, _profile.Eyebrows, 1, v => { _profile.Eyebrows = v; MarkModifiedAndApply(false); });
            _uiEyebrowCol = AddStudioSlider(_faceMenu, "Eyebrow Color", "Eyebrow tint (0-63).", 63, _profile.EyebrowColor, 1, v => { _profile.EyebrowColor = v; MarkModifiedAndApply(false); });
            _uiMakeup = AddStudioSlider(_faceMenu, "Makeup", "0 = None, 1-75 = Face makeup.", 75, _profile.Makeup + 1, 1, v => { _profile.Makeup = v - 1; MarkModifiedAndApply(false); });
            _uiLipstick = AddStudioSlider(_faceMenu, "Lipstick", "0 = None, 1-10 = Lipstick styles.", 10, _profile.Lipstick + 1, 1, v => { _profile.Lipstick = v - 1; MarkModifiedAndApply(false); });
            _uiLipstickCol = AddStudioSlider(_faceMenu, "Lipstick Color", "Lipstick color (0-63).", 63, _profile.LipstickColor, 1, v => { _profile.LipstickColor = v; MarkModifiedAndApply(false); });

            // ---- SUBMENU: CLOTHING ----
            AddComponentSliders(_clothingMenu, 11, "Jacket / Top", "Outerwear, hoodies, suits, jackets & shirts.");
            AddComponentSliders(_clothingMenu, 8, "Undershirt", "Inner shirt, tee, or dress shirt (use 15 for clean fit).");
            AddComponentSliders(_clothingMenu, 3, "Arms / Torso", "Adjust sleeves & gloves so arms never clip.");
            AddComponentSliders(_clothingMenu, 4, "Pants / Legs", "Jeans, slacks, cargos, tactical pants or shorts.");
            AddComponentSliders(_clothingMenu, 6, "Shoes", "Sneakers, boots, dress shoes & sandals.");

            // ---- SUBMENU: GEAR & ACCESSORIES ----
            AddComponentSliders(_gearMenu, 1, "Mask", "0 = None, or ski/heist/tactical masks.");
            AddComponentSliders(_gearMenu, 7, "Chains / Ties", "Necklaces, gold chains, scarves & ties.");
            AddComponentSliders(_gearMenu, 9, "Body Armor / Vest", "Tactical vests & ballistic armor.");
            AddComponentSliders(_gearMenu, 5, "Bag / Parachute", "Heist duffle bags & backpacks.");

            // ---- SUBMENU: PROPS ----
            AddPropSliders(_propsMenu, 0, "Hat / Helmet", "0 = None; caps, beanies, helmets & fedoras.");
            AddPropSliders(_propsMenu, 1, "Glasses", "0 = None; aviators, shades & frames.");
            AddPropSliders(_propsMenu, 2, "Earrings", "0 = None; studs & ear accessories.");
            AddPropSliders(_propsMenu, 6, "Watch", "0 = None; gold, silver & sport watches.");
            AddPropSliders(_propsMenu, 7, "Bracelet", "0 = None; wrist cuffs & chains.");

            _studioPool.Add(_studioMain);
            _studioPool.Add(_presetsMenu);
            _studioPool.Add(_faceMenu);
            _studioPool.Add(_clothingMenu);
            _studioPool.Add(_gearMenu);
            _studioPool.Add(_propsMenu);

            SyncStudioUiFromProfile();
        }

        private void EnsureOnlineEnabled()
        {
            if (!_profile.Enabled)
            {
                RememberCurrentStoryPed();
                _profile.Enabled = true;
                if (_uiEnabledChk != null)
                {
                    _syncingStudioUi = true;
                    _uiEnabledChk.Checked = true;
                    _syncingStudioUi = false;
                }
            }
        }

        private void AddPresetButton(string name, string desc, int idx)
        {
            NativeItem item = new NativeItem(name, desc);
            item.Activated += (s, e) =>
            {
                ApplyPreset(idx, name);
                SyncStudioUiFromProfile();
            };
            _presetsMenu.Add(item);
        }

        private NativeSliderItem AddStudioSlider(NativeMenu menu, string title, string desc, int max, int val, int step, Action<int> onChanged)
        {
            int safeMax = Math.Max(1, max);
            int safeVal = Clamp(val, 0, safeMax);
            NativeSliderItem sl = new NativeSliderItem(title, desc, safeMax, safeVal) { Multiplier = step };
            sl.AltTitle = safeVal.ToString(CultureInfo.InvariantCulture);
            sl.ValueChanged += (s, e) =>
            {
                sl.AltTitle = sl.Value.ToString(CultureInfo.InvariantCulture);
                if (_syncingStudioUi) return;
                EnsureOnlineEnabled();
                onChanged(sl.Value);
            };
            menu.Add(sl);
            return sl;
        }

        private void AddComponentSliders(NativeMenu menu, int comp, string name, string desc)
        {
            NativeSliderItem drawSl = new NativeSliderItem(name + " (Style)", desc, Math.Max(1, GetCompMaxDraw(comp)), Clamp(_profile.CompDraw[comp], 0, 100));
            NativeSliderItem texSl = new NativeSliderItem(name + " (Color)", "Color/texture variant for " + name + ".", 15, Clamp(_profile.CompTex[comp], 0, 15));

            drawSl.ValueChanged += (s, e) =>
            {
                drawSl.AltTitle = drawSl.Value.ToString(CultureInfo.InvariantCulture);
                if (_syncingStudioUi) return;
                EnsureOnlineEnabled();
                _profile.CompDraw[comp] = drawSl.Value;
                _profile.CompTex[comp] = 0;
                int maxT = Math.Max(1, GetCompMaxTex(comp, drawSl.Value));
                _syncingStudioUi = true;
                texSl.Maximum = maxT;
                texSl.Value = 0;
                texSl.AltTitle = "0";
                _syncingStudioUi = false;
                MarkModifiedAndApply(false);
            };
            texSl.ValueChanged += (s, e) =>
            {
                texSl.AltTitle = texSl.Value.ToString(CultureInfo.InvariantCulture);
                if (_syncingStudioUi) return;
                EnsureOnlineEnabled();
                _profile.CompTex[comp] = texSl.Value;
                MarkModifiedAndApply(false);
            };

            menu.Add(drawSl);
            menu.Add(texSl);
            _uiCompDraw[comp] = drawSl;
            _uiCompTex[comp] = texSl;
        }

        private void AddPropSliders(NativeMenu menu, int slot, string name, string desc)
        {
            NativeSliderItem drawSl = new NativeSliderItem(name + " (Style)", desc, Math.Max(1, GetPropMaxDraw(slot) + 1), Clamp(_profile.PropDraw[slot] + 1, 0, 60));
            NativeSliderItem texSl = new NativeSliderItem(name + " (Color)", "Color/texture variant for " + name + ".", 15, Clamp(_profile.PropTex[slot], 0, 15));

            drawSl.ValueChanged += (s, e) =>
            {
                int realVal = drawSl.Value - 1;
                drawSl.AltTitle = realVal < 0 ? "None" : realVal.ToString(CultureInfo.InvariantCulture);
                if (_syncingStudioUi) return;
                EnsureOnlineEnabled();
                _profile.PropDraw[slot] = realVal;
                _profile.PropTex[slot] = 0;
                int maxT = Math.Max(1, GetPropMaxTex(slot, realVal));
                _syncingStudioUi = true;
                texSl.Maximum = maxT;
                texSl.Value = 0;
                texSl.AltTitle = "0";
                _syncingStudioUi = false;
                MarkModifiedAndApply(false);
            };
            texSl.ValueChanged += (s, e) =>
            {
                texSl.AltTitle = texSl.Value.ToString(CultureInfo.InvariantCulture);
                if (_syncingStudioUi) return;
                EnsureOnlineEnabled();
                if (_profile.PropDraw[slot] < 0) return;
                _profile.PropTex[slot] = texSl.Value;
                MarkModifiedAndApply(false);
            };

            menu.Add(drawSl);
            menu.Add(texSl);
            _uiPropDraw[slot] = drawSl;
            _uiPropTex[slot] = texSl;
        }

        private void SyncStudioUiFromProfile()
        {
            if (_studioPool == null) return;
            _syncingStudioUi = true;
            try
            {
                if (_uiEnabledChk != null) _uiEnabledChk.Checked = _profile.Enabled;
                if (_uiGenderList != null) _uiGenderList.SelectedIndex = Clamp(_profile.Gender, 0, 1);
                if (_uiStoryPedList != null) _uiStoryPedList.SelectedIndex = Clamp(_profile.StoryPed, 0, StoryPedNames.Length - 1);
                if (_uiFatherList != null) _uiFatherList.SelectedIndex = Clamp(_profile.Father, 0, ParentNames.Length - 1);
                if (_uiMotherList != null) _uiMotherList.SelectedIndex = Clamp(_profile.Mother, 0, ParentNames.Length - 1);

                SetSliderSafe(_uiShapeMix, 100, _profile.ShapeMix, _profile.ShapeMix + "%");
                SetSliderSafe(_uiSkinMix, 100, _profile.SkinMix, _profile.SkinMix + "%");
                int maxHair = Math.Max(1, GetCompMaxDraw(2));
                SetSliderSafe(_uiHairDraw, maxHair, _profile.HairDrawable, _profile.HairDrawable.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiHairCol, 63, _profile.HairColor, _profile.HairColor.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiHairHi, 63, _profile.HairHighlight, _profile.HairHighlight.ToString(CultureInfo.InvariantCulture));
                if (_uiEyeCol != null) _uiEyeCol.SelectedIndex = Clamp(_profile.EyeColor, 0, EyeColorNames.Length - 1);
                SetSliderSafe(_uiBeard, 29, _profile.Beard + 1, _profile.Beard < 0 ? "None" : _profile.Beard.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiBeardCol, 63, _profile.BeardColor, _profile.BeardColor.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiEyebrows, 33, _profile.Eyebrows, _profile.Eyebrows.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiEyebrowCol, 63, _profile.EyebrowColor, _profile.EyebrowColor.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiMakeup, 75, _profile.Makeup + 1, _profile.Makeup < 0 ? "None" : _profile.Makeup.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiLipstick, 10, _profile.Lipstick + 1, _profile.Lipstick < 0 ? "None" : _profile.Lipstick.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiLipstickCol, 63, _profile.LipstickColor, _profile.LipstickColor.ToString(CultureInfo.InvariantCulture));

                foreach (KeyValuePair<int, NativeSliderItem> kv in _uiCompDraw)
                {
                    int c = kv.Key;
                    int maxD = Math.Max(1, GetCompMaxDraw(c));
                    SetSliderSafe(kv.Value, maxD, _profile.CompDraw[c], _profile.CompDraw[c].ToString(CultureInfo.InvariantCulture));
                    NativeSliderItem tSl;
                    if (_uiCompTex.TryGetValue(c, out tSl))
                    {
                        int maxT = Math.Max(1, GetCompMaxTex(c, _profile.CompDraw[c]));
                        SetSliderSafe(tSl, maxT, _profile.CompTex[c], _profile.CompTex[c].ToString(CultureInfo.InvariantCulture));
                    }
                }

                foreach (KeyValuePair<int, NativeSliderItem> kv in _uiPropDraw)
                {
                    int slot = kv.Key;
                    int maxD = Math.Max(1, GetPropMaxDraw(slot) + 1);
                    int v = _profile.PropDraw[slot];
                    SetSliderSafe(kv.Value, maxD, v + 1, v < 0 ? "None" : v.ToString(CultureInfo.InvariantCulture));
                    NativeSliderItem tSl;
                    if (_uiPropTex.TryGetValue(slot, out tSl))
                    {
                        int maxT = Math.Max(1, GetPropMaxTex(slot, v));
                        SetSliderSafe(tSl, maxT, _profile.PropTex[slot], _profile.PropTex[slot].ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
            catch { }
            finally
            {
                _syncingStudioUi = false;
            }
        }

        private static void SetSliderSafe(NativeSliderItem sl, int max, int val, string alt)
        {
            if (sl == null) return;
            sl.Maximum = Math.Max(1, max);
            sl.Value = Clamp(val, 0, sl.Maximum);
            sl.AltTitle = alt;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (!_running || IsSupersededByNewerVersion())
            {
                OnStop();
                return;
            }
            if (API.IsChatFocused) return;

            if (e.KeyCode == Keys.F6)
            {
                if (_isHostRole)
                {
                    if (_studioPool != null) _studioPool.HideAll();
                    Notification.PostTicker("~y~Character Studio:~w~ Mission Host must play as Michael, Franklin, or Trevor so story missions work. Custom Online characters are for Co-op Partners.", false);
                    return;
                }
                EnsureStudioMenusInitialized();
                if (_studioPool.AreAnyVisible)
                {
                    _studioPool.HideAll();
                    if (_dirty) SaveAndSyncProfile(true);
                }
                else
                {
                    RememberCurrentStoryPed();
                    SyncStudioUiFromProfile();
                    _studioMain.Visible = true;
                }
            }
        }

        private static int Clamp(int val, int min, int max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        private static int Wrap(int val, int min, int max)
        {
            if (max < min) return min;
            int range = max - min + 1;
            int offset = (val - min) % range;
            if (offset < 0) offset += range;
            return min + offset;
        }
    }
}
