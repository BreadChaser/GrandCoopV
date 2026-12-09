using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace GrandCoopV.Core
{
    public enum AttachmentSlot
    {
        Clip = 0,
        Muzzle = 1,
        Optic = 2,
        Rail = 3,
        Grip = 4,
        Barrel = 5,
        Finish = 6,
        Other = 7
    }

    public readonly struct WeaponAttachmentInfo
    {
        public uint Hash { get; }
        public AttachmentSlot Slot { get; }
        public string DisplayName { get; }
        public bool IsStockDefault { get; }
        public int BestScore { get; }

        public WeaponAttachmentInfo(uint hash, AttachmentSlot slot, string displayName, bool isStockDefault, int bestScore)
        {
            Hash = hash;
            Slot = slot;
            DisplayName = displayName ?? "Attachment";
            IsStockDefault = isStockDefault;
            BestScore = bestScore;
        }
    }

    public enum WorldPropInteractionKind
    {
        None = 0,
        VendingSoda = 1,
        VendingSnack = 2,
        VendingCoffee = 3,
        VendingWater = 4,
        Atm = 5,
        BenchSeat = 6
    }

    // Pure catalog of GTA V Legacy weapon attachments, slot classification, best-bundle selection,
    // world prop interaction matching, and SHA-256 protected Partner co-op weapon loadout persistence.
    public static class WeaponAttachmentCatalog
    {
        private static readonly HashSet<uint> ThrowableOrProjectileWeaponHashes = BuildJoaatSet(new[]
        {
            "WEAPON_GRENADE", "WEAPON_STICKYBOMB", "WEAPON_PROXMINE", "WEAPON_PIPEBOMB",
            "WEAPON_MOLOTOV", "WEAPON_BZGAS", "WEAPON_SMOKEGRENADE", "WEAPON_FLARE",
            "WEAPON_SNOWBALL", "WEAPON_BALL", "WEAPON_ACIDPACKAGE",
            "WEAPON_PETROLCAN", "WEAPON_HAZARDCAN", "WEAPON_FERTILIZERCAN",
            "WEAPON_FIREEXTINGUISHER", "GADGET_PARACHUTE", "GADGET_NIGHTVISION"
        });

        private static readonly HashSet<uint> ThrowableWeaponGroupHashes = BuildJoaatSet(new[]
        {
            "GROUP_THROWN", "GROUP_PETROLCAN", "GROUP_FIREEXTINGUISHER", "GROUP_DIGISCANNER"
        });

        private static readonly HashSet<int> ThrowableOrProjectileModelHashes = BuildSignedJoaatSet(new[]
        {
            "w_ex_grenadefrag", "w_ex_grenadesmoke", "w_ex_molotov", "w_ex_pe",
            "w_ex_apmine", "w_ex_pipebomb", "w_ex_snowball", "w_ex_birdsh",
            "w_am_flare", "w_ex_flare", "w_am_baseball", "w_am_jerrycan",
            "w_am_fire_exting", "w_lr_rpg_rocket", "w_lr_homing_rocket",
            "w_lr_40mm", "w_lr_firework_rocket", "w_ex_vehiclemissile_1",
            "w_ex_vehiclemissile_2", "w_ex_vehiclemissile_3", "w_ex_vehiclemissile_4",
            "w_ex_vehiclemortar", "w_ex_vehiclemine", "w_ex_arena_landmine_01b",
            "xm_prop_x17_mine_01a", "xm_prop_x17_mine_02a", "w_pi_flaregun_shell",
            "prop_cs_molotov_01", "prop_gas_grenade", "w_ex_emp"
        });

        private static HashSet<uint> BuildJoaatSet(string[] names)
        {
            var set = new HashSet<uint>();
            for (int i = 0; i < names.Length; i++) set.Add(ComputeJoaat(names[i]));
            return set;
        }

        private static HashSet<int> BuildSignedJoaatSet(string[] names)
        {
            var set = new HashSet<int>();
            for (int i = 0; i < names.Length; i++) set.Add(unchecked((int)ComputeJoaat(names[i])));
            return set;
        }

        // True for throwable explosives, canisters, and gadgets whose world projectile shares the weapon model.
        // These must never be included in the orphaned-weapon prop sweeper or thrown bombs disappear / detonate early.
        public static bool IsThrowableOrProjectileWeapon(uint weaponHash)
            => ThrowableOrProjectileWeaponHashes.Contains(weaponHash);

        public static bool IsThrowableWeaponGroup(uint weaponGroupHash)
            => ThrowableWeaponGroupHashes.Contains(weaponGroupHash);

        // True for live thrown/launched projectile prop models (grenades, molotovs, sticky bombs, rockets, flares).
        // MissionPropSync must skip these so Host never echoes Partner's flying projectile back with Velocity=Zero.
        public static bool IsThrowableOrProjectileModel(int modelHash)
            => modelHash != 0 && ThrowableOrProjectileModelHashes.Contains(modelHash);

        public static readonly string[] ExtraComponentNames = new string[]
        {
            // Common suppressors, flashlights, grips, optics & barrels
            "COMPONENT_AT_PI_SUPP", "COMPONENT_AT_PI_SUPP_02",
            "COMPONENT_AT_AR_SUPP", "COMPONENT_AT_AR_SUPP_02",
            "COMPONENT_AT_SR_SUPP", "COMPONENT_AT_SR_SUPP_03",
            "COMPONENT_AT_AR_AFGRIP", "COMPONENT_AT_AR_AFGRIP_02",
            "COMPONENT_AT_AR_FLSH", "COMPONENT_AT_AR_FLSH_REH",
            "COMPONENT_AT_PI_FLSH", "COMPONENT_AT_PI_FLSH_02", "COMPONENT_AT_PI_FLSH_03",
            "COMPONENT_AT_SCOPE_MACRO", "COMPONENT_AT_SCOPE_MACRO_02",
            "COMPONENT_AT_SCOPE_SMALL", "COMPONENT_AT_SCOPE_SMALL_02",
            "COMPONENT_AT_SCOPE_MEDIUM", "COMPONENT_AT_SCOPE_LARGE",
            "COMPONENT_AT_SCOPE_LARGE_FIXED_ZOOM", "COMPONENT_AT_SCOPE_MAX",
            "COMPONENT_AT_SCOPE_NV", "COMPONENT_AT_SCOPE_THERMAL",
            "COMPONENT_AT_SIGHTS", "COMPONENT_AT_SIGHTS_SMG",
            "COMPONENT_AT_PI_RAIL", "COMPONENT_AT_PI_RAIL_02",
            "COMPONENT_AT_PI_COMP", "COMPONENT_AT_PI_COMP_02", "COMPONENT_AT_PI_COMP_03",
            "COMPONENT_AT_MUZZLE_01", "COMPONENT_AT_MUZZLE_02", "COMPONENT_AT_MUZZLE_03",
            "COMPONENT_AT_MUZZLE_04", "COMPONENT_AT_MUZZLE_05", "COMPONENT_AT_MUZZLE_06",
            "COMPONENT_AT_MUZZLE_07", "COMPONENT_AT_MUZZLE_08", "COMPONENT_AT_MUZZLE_09",
            "COMPONENT_AT_AR_BARREL_01", "COMPONENT_AT_AR_BARREL_02",
            "COMPONENT_AT_CR_BARREL_01", "COMPONENT_AT_CR_BARREL_02",
            "COMPONENT_AT_SC_BARREL_01", "COMPONENT_AT_SC_BARREL_02",
            "COMPONENT_AT_BP_BARREL_01", "COMPONENT_AT_BP_BARREL_02",
            "COMPONENT_AT_MG_BARREL_01", "COMPONENT_AT_MG_BARREL_02",
            "COMPONENT_AT_SB_BARREL_01", "COMPONENT_AT_SB_BARREL_02",
            "COMPONENT_AT_SR_BARREL_01", "COMPONENT_AT_SR_BARREL_02",
            "COMPONENT_AT_MRFL_BARREL_01", "COMPONENT_AT_MRFL_BARREL_02",
            // Classic & Story clips
            "COMPONENT_PISTOL_CLIP_01", "COMPONENT_PISTOL_CLIP_02",
            "COMPONENT_COMBATPISTOL_CLIP_01", "COMPONENT_COMBATPISTOL_CLIP_02",
            "COMPONENT_APPISTOL_CLIP_01", "COMPONENT_APPISTOL_CLIP_02",
            "COMPONENT_PISTOL50_CLIP_01", "COMPONENT_PISTOL50_CLIP_02",
            "COMPONENT_SNSPISTOL_CLIP_01", "COMPONENT_SNSPISTOL_CLIP_02",
            "COMPONENT_HEAVYPISTOL_CLIP_01", "COMPONENT_HEAVYPISTOL_CLIP_02",
            "COMPONENT_VINTAGEPISTOL_CLIP_01", "COMPONENT_VINTAGEPISTOL_CLIP_02",
            "COMPONENT_MICROSMG_CLIP_01", "COMPONENT_MICROSMG_CLIP_02",
            "COMPONENT_SMG_CLIP_01", "COMPONENT_SMG_CLIP_02", "COMPONENT_SMG_CLIP_03",
            "COMPONENT_ASSAULTSMG_CLIP_01", "COMPONENT_ASSAULTSMG_CLIP_02",
            "COMPONENT_COMBATPDW_CLIP_01", "COMPONENT_COMBATPDW_CLIP_02", "COMPONENT_COMBATPDW_CLIP_03",
            "COMPONENT_MACHINEPISTOL_CLIP_01", "COMPONENT_MACHINEPISTOL_CLIP_02", "COMPONENT_MACHINEPISTOL_CLIP_03",
            "COMPONENT_MINISMG_CLIP_01", "COMPONENT_MINISMG_CLIP_02",
            "COMPONENT_ASSAULTRIFLE_CLIP_01", "COMPONENT_ASSAULTRIFLE_CLIP_02", "COMPONENT_ASSAULTRIFLE_CLIP_03",
            "COMPONENT_CARBINERIFLE_CLIP_01", "COMPONENT_CARBINERIFLE_CLIP_02", "COMPONENT_CARBINERIFLE_CLIP_03",
            "COMPONENT_ADVANCEDRIFLE_CLIP_01", "COMPONENT_ADVANCEDRIFLE_CLIP_02",
            "COMPONENT_SPECIALCARBINE_CLIP_01", "COMPONENT_SPECIALCARBINE_CLIP_02", "COMPONENT_SPECIALCARBINE_CLIP_03",
            "COMPONENT_BULLPUPRIFLE_CLIP_01", "COMPONENT_BULLPUPRIFLE_CLIP_02",
            "COMPONENT_COMPACTRIFLE_CLIP_01", "COMPONENT_COMPACTRIFLE_CLIP_02", "COMPONENT_COMPACTRIFLE_CLIP_03",
            "COMPONENT_MG_CLIP_01", "COMPONENT_MG_CLIP_02",
            "COMPONENT_COMBATMG_CLIP_01", "COMPONENT_COMBATMG_CLIP_02",
            "COMPONENT_GUSENBERG_CLIP_01", "COMPONENT_GUSENBERG_CLIP_02",
            "COMPONENT_ASSAULTSHOTGUN_CLIP_01", "COMPONENT_ASSAULTSHOTGUN_CLIP_02",
            "COMPONENT_HEAVYSHOTGUN_CLIP_01", "COMPONENT_HEAVYSHOTGUN_CLIP_02", "COMPONENT_HEAVYSHOTGUN_CLIP_03",
            "COMPONENT_MARKSMANRIFLE_CLIP_01", "COMPONENT_MARKSMANRIFLE_CLIP_02",
            // Newer GTA V Legacy DLC weapon components (often missing from older SHVDN3 enums)
            "COMPONENT_CERAMICPISTOL_CLIP_01", "COMPONENT_CERAMICPISTOL_CLIP_02", "COMPONENT_CERAMICPISTOL_SUPP",
            "COMPONENT_PISTOLXM3_SUPP",
            "COMPONENT_MILITARYRIFLE_CLIP_01", "COMPONENT_MILITARYRIFLE_CLIP_02", "COMPONENT_MILITARYRIFLE_SIGHT_01",
            "COMPONENT_HEAVYRIFLE_CLIP_01", "COMPONENT_HEAVYRIFLE_CLIP_02", "COMPONENT_HEAVYRIFLE_SIGHT_01", "COMPONENT_HEAVYRIFLE_CAMO1",
            "COMPONENT_HEAVYRIFLE_SUPP", "COMPONENT_HEAVYRIFLE_FLSH", "COMPONENT_HEAVYRIFLE_GRIP",
            "COMPONENT_TACTICALRIFLE_CLIP_01", "COMPONENT_TACTICALRIFLE_CLIP_02", "COMPONENT_TACTICALRIFLE_SUPP",
            "COMPONENT_TACTICALRIFLE_FLSH_02", "COMPONENT_TACTICALRIFLE_GRIP", "COMPONENT_AT_AR_FLSH_REH",
            "COMPONENT_BATTLERIFLE_CLIP_01", "COMPONENT_BATTLERIFLE_CLIP_02", "COMPONENT_BATTLERIFLE_SUPP",
            "COMPONENT_TECPISTOL_CLIP_01", "COMPONENT_TECPISTOL_CLIP_02", "COMPONENT_TECPISTOL_SCOPE_01", "COMPONENT_TECPISTOL_SUPP",
            "COMPONENT_REVOLVER_VARMOD_BOSS", "COMPONENT_REVOLVER_VARMOD_GOON",
            "COMPONENT_SWITCHBLADE_VARMOD_VAR1", "COMPONENT_SWITCHBLADE_VARMOD_VAR2",
            "COMPONENT_KNUCKLE_VARMOD_PIMP", "COMPONENT_KNUCKLE_VARMOD_BALLAS", "COMPONENT_KNUCKLE_VARMOD_DOLLAR",
            "COMPONENT_KNUCKLE_VARMOD_DIAMOND", "COMPONENT_KNUCKLE_VARMOD_HATE", "COMPONENT_KNUCKLE_VARMOD_LOVE",
            "COMPONENT_KNUCKLE_VARMOD_PLAYER", "COMPONENT_KNUCKLE_VARMOD_KING", "COMPONENT_KNUCKLE_VARMOD_VAGOS"
        };

        private static readonly Dictionary<uint, string> ExtraHashToName = BuildExtraHashMap();

        private static Dictionary<uint, string> BuildExtraHashMap()
        {
            var map = new Dictionary<uint, string>(ExtraComponentNames.Length);
            for (int i = 0; i < ExtraComponentNames.Length; i++)
            {
                string n = ExtraComponentNames[i];
                uint h = ComputeJoaat(n);
                if (h != 0 && !map.ContainsKey(h))
                {
                    map[h] = n;
                }
            }
            return map;
        }

        public static IReadOnlyDictionary<uint, string> GetExtraComponentMap() => ExtraHashToName;

        public static uint ComputeJoaat(string key)
        {
            if (string.IsNullOrEmpty(key)) return 0u;
            uint hash = 0u;
            string lower = key.ToLowerInvariant();
            for (int i = 0; i < lower.Length; i++)
            {
                hash += lower[i];
                hash += (hash << 10);
                hash ^= (hash >> 6);
            }
            hash += (hash << 3);
            hash ^= (hash >> 11);
            hash += (hash << 15);
            return hash;
        }

        public static WeaponAttachmentInfo ClassifyComponent(string rawName, uint hash)
        {
            string name = rawName;
            if (string.IsNullOrWhiteSpace(name) && !ExtraHashToName.TryGetValue(hash, out name))
            {
                name = "COMP_" + hash.ToString("X8", CultureInfo.InvariantCulture);
            }

            string up = name.ToUpperInvariant().Replace("_", "");

            if (up.Contains("CLIP") || up.Contains("DRUM") || up.Contains("SHELLS"))
            {
                if (up.Contains("ARMORPIERCING")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Clip, "Armor Piercing Rounds", false, 24);
                if (up.Contains("FMJ")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Clip, "FMJ Rounds", false, 25);
                if (up.Contains("INCENDIARY")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Clip, "Incendiary Rounds", false, 23);
                if (up.Contains("HOLLOWPOINT")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Clip, "Hollow Point Rounds", false, 22);
                if (up.Contains("EXPLOSIVE")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Clip, "Explosive Rounds", false, 28);
                if (up.Contains("TRACER")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Clip, "Tracer Rounds", false, 18);
                if (up.Contains("CLIP03") || up.Contains("DRUM")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Clip, "Drum / Box Magazine", false, 30);
                if (up.Contains("CLIP02")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Clip, "Extended Clip", false, 20);
                if (up.Contains("CLIP01")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Clip, "Default Clip", true, 0);
                return new WeaponAttachmentInfo(hash, AttachmentSlot.Clip, FormatFallbackName(name), false, 15);
            }

            if (up.Contains("SUPP"))
            {
                return new WeaponAttachmentInfo(hash, AttachmentSlot.Muzzle, "Suppressor", false, 35);
            }
            if (up.Contains("MUZZLE") || up.Contains("PICOMP"))
            {
                return new WeaponAttachmentInfo(hash, AttachmentSlot.Muzzle, FormatFallbackName(name), false, 15);
            }

            if (up.Contains("SCOPE") || up.Contains("SIGHT") || up.Contains("PIRAIL"))
            {
                if (up.Contains("THERMAL")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Optic, "Thermal Scope", false, 42);
                if (up.Contains("SCOPENV")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Optic, "Night Vision Scope", false, 38);
                if (up.Contains("SCOPEMAX")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Optic, "Advanced Scope", false, 40);
                if (up.Contains("SCOPELARGE")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Optic, "Large Scope", false, 32);
                if (up.Contains("SCOPEMEDIUM")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Optic, "Medium Scope", false, 26);
                if (up.Contains("SCOPESMALL")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Optic, "Small Scope", false, 20);
                if (up.Contains("SCOPEMACRO")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Optic, "Macro Scope", false, 18);
                if (up.Contains("SIGHT01") || up.Contains("SIGHTS")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Optic, "Holographic Sight", false, 16);
                return new WeaponAttachmentInfo(hash, AttachmentSlot.Optic, FormatFallbackName(name), false, 14);
            }

            if (up.Contains("FLSH"))
            {
                return new WeaponAttachmentInfo(hash, AttachmentSlot.Rail, "Flashlight", false, 25);
            }

            if (up.Contains("GRIP"))
            {
                return new WeaponAttachmentInfo(hash, AttachmentSlot.Grip, "Tactical Grip", false, 25);
            }

            if (up.Contains("BARREL"))
            {
                if (up.Contains("BARREL01")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Barrel, "Default Barrel", true, 0);
                if (up.Contains("BARREL02")) return new WeaponAttachmentInfo(hash, AttachmentSlot.Barrel, "Heavy Barrel", false, 25);
                return new WeaponAttachmentInfo(hash, AttachmentSlot.Barrel, FormatFallbackName(name), false, 15);
            }

            if (up.Contains("VARMOD") || up.Contains("CAMO") || up.Contains("LUXE"))
            {
                string label = up.Contains("LUXE") ? "Luxury Finish" : FormatFallbackName(name);
                return new WeaponAttachmentInfo(hash, AttachmentSlot.Finish, label, false, 0);
            }

            if (up.Contains("RAILCOVER"))
            {
                return new WeaponAttachmentInfo(hash, AttachmentSlot.Other, "Rail Cover", true, 0);
            }

            return new WeaponAttachmentInfo(hash, AttachmentSlot.Other, FormatFallbackName(name), false, 5);
        }

        public static List<WeaponAttachmentInfo> SelectBestAttachmentsPerSlot(IReadOnlyList<WeaponAttachmentInfo> available)
        {
            var bestBySlot = new Dictionary<AttachmentSlot, WeaponAttachmentInfo>();
            if (available == null) return new List<WeaponAttachmentInfo>();

            for (int i = 0; i < available.Count; i++)
            {
                WeaponAttachmentInfo info = available[i];
                if (info.IsStockDefault || info.BestScore <= 0) continue;
                if (info.Slot == AttachmentSlot.Finish || info.Slot == AttachmentSlot.Other) continue;

                if (!bestBySlot.TryGetValue(info.Slot, out WeaponAttachmentInfo existing) ||
                    info.BestScore > existing.BestScore)
                {
                    bestBySlot[info.Slot] = info;
                }
            }

            var result = new List<WeaponAttachmentInfo>(bestBySlot.Values);
            result.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            return result;
        }

        public static string GetSlotTag(AttachmentSlot slot)
        {
            switch (slot)
            {
                case AttachmentSlot.Clip: return "[Mag]";
                case AttachmentSlot.Muzzle: return "[Muzzle]";
                case AttachmentSlot.Optic: return "[Optic]";
                case AttachmentSlot.Rail: return "[Rail]";
                case AttachmentSlot.Grip: return "[Grip]";
                case AttachmentSlot.Barrel: return "[Barrel]";
                case AttachmentSlot.Finish: return "[Finish]";
                default: return "[Mod]";
            }
        }

        public static string FormatFallbackName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return "Attachment";
            string s = rawName;
            if (s.StartsWith("COMPONENT_", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(10);
            }
            s = s.Replace('_', ' ');
            var sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (i > 0 && char.IsUpper(ch) && char.IsLower(s[i - 1]))
                {
                    sb.Append(' ');
                }
                sb.Append(ch);
            }
            string pretty = sb.ToString().Trim();
            while (pretty.Contains("  ")) pretty = pretty.Replace("  ", " ");
            if (pretty.Length > 30) pretty = pretty.Substring(0, 30).Trim();
            return pretty;
        }
    }

    // Pure SHA-256 verified persistence for Partner's purchased Co-op weapons, attachments & tints.
    // Stored separately from PartnerBaselinePersistence so Single-Player saves remain 100% untouched.
    public static class PartnerLoadoutPersistence
    {
        public const int FormatVersion = 1;

        public static string Serialize(IReadOnlyList<SavedWeaponEntry> weapons)
        {
            var body = new StringBuilder(512);
            body.Append("v=").Append(FormatVersion).Append('\n');
            if (weapons != null)
            {
                for (int i = 0; i < weapons.Count; i++)
                {
                    SavedWeaponEntry w = weapons[i];
                    if (w == null || w.WeaponHash == 0) continue;
                    body.Append("w=")
                        .Append(w.WeaponHash.ToString(CultureInfo.InvariantCulture)).Append(':')
                        .Append(Math.Max(0, w.Ammo).ToString(CultureInfo.InvariantCulture)).Append(':')
                        .Append(Math.Max(0, w.TintIndex).ToString(CultureInfo.InvariantCulture)).Append(':');
                    if (w.Components != null)
                    {
                        for (int c = 0; c < w.Components.Count; c++)
                        {
                            if (c > 0) body.Append(',');
                            body.Append(w.Components[c].ToString(CultureInfo.InvariantCulture));
                        }
                    }
                    body.Append('\n');
                }
            }
            string payload = body.ToString();
            string sha = HashHelper.ComputeSha256Hex(Encoding.UTF8.GetBytes(payload), byteCount: 32, upperCase: true);
            return payload + "sha256=" + sha + "\n";
        }

        public static List<SavedWeaponEntry> Deserialize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string[] lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2) return null;

            bool hasVersion = false;
            string expectedSha = null;
            var bodyBuilder = new StringBuilder(raw.Length);
            var list = new List<SavedWeaponEntry>();

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.StartsWith("sha256=", StringComparison.Ordinal))
                {
                    expectedSha = line.Substring(7).Trim();
                    continue;
                }
                bodyBuilder.Append(line).Append('\n');

                if (line.StartsWith("v=", StringComparison.Ordinal))
                {
                    if (!int.TryParse(line.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ver) || ver != FormatVersion)
                        return null;
                    hasVersion = true;
                }
                else if (line.StartsWith("w=", StringComparison.Ordinal))
                {
                    if (!TryParseWeaponLine(line.Substring(2), out SavedWeaponEntry entry))
                        return null;
                    list.Add(entry);
                }
                else
                {
                    return null;
                }
            }

            if (!hasVersion || string.IsNullOrEmpty(expectedSha)) return null;
            string computedSha = HashHelper.ComputeSha256Hex(Encoding.UTF8.GetBytes(bodyBuilder.ToString()), byteCount: 32, upperCase: true);
            if (!string.Equals(computedSha, expectedSha, StringComparison.OrdinalIgnoreCase)) return null;
            return list;
        }

        private static bool TryParseWeaponLine(string value, out SavedWeaponEntry entry)
        {
            entry = null;
            string[] parts = value.Split(':');
            if (parts.Length < 3) return false;
            if (!uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint wh) || wh == 0) return false;
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ammo) || ammo < 0) return false;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tint) || tint < 0) return false;

            var comps = new List<uint>();
            if (parts.Length >= 4 && !string.IsNullOrEmpty(parts[3]))
            {
                string[] cParts = parts[3].Split(',');
                for (int c = 0; c < cParts.Length; c++)
                {
                    if (!uint.TryParse(cParts[c], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint ch) || ch == 0)
                        return false;
                    comps.Add(ch);
                }
            }
            entry = new SavedWeaponEntry { WeaponHash = wh, Ammo = ammo, TintIndex = tint, Components = comps };
            return true;
        }

        public const uint StarterPistolHash = 0x1B06D571u; // WEAPON_PISTOL
        public const uint StarterKnifeHash = 0x99B507EAu;  // WEAPON_KNIFE

        public static List<SavedWeaponEntry> CreateDefaultStarterLoadout()
        {
            return new List<SavedWeaponEntry>
            {
                new SavedWeaponEntry { WeaponHash = StarterPistolHash, Ammo = 120, TintIndex = 0, Components = new List<uint>() },
                new SavedWeaponEntry { WeaponHash = StarterKnifeHash, Ammo = 1, TintIndex = 0, Components = new List<uint>() }
            };
        }

        public static void SaveToFile(string path, IReadOnlyList<SavedWeaponEntry> weapons)
        {
            if (string.IsNullOrWhiteSpace(path) || weapons == null) return;
            ProfileStorage.WriteTextAtomically(path, Serialize(weapons));
        }

        public static List<SavedWeaponEntry> LoadFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            return Deserialize(File.ReadAllText(path, Encoding.UTF8));
        }
    }

    public static class WorldInteractionPolicy
    {
        private static readonly Dictionary<int, WorldPropInteractionKind> PropHashMap = BuildPropMap();

        private static Dictionary<int, WorldPropInteractionKind> BuildPropMap()
        {
            var map = new Dictionary<int, WorldPropInteractionKind>();
            AddProps(map, WorldPropInteractionKind.VendingSoda, new[]
            {
                "prop_vend_soda_01", "prop_vend_soda_02", "ch_chint10_vending_smallroom_01"
            });
            AddProps(map, WorldPropInteractionKind.VendingSnack, new[]
            {
                "prop_vend_snak_01", "prop_vend_snak_01_tu", "prop_vend_fags_01"
            });
            AddProps(map, WorldPropInteractionKind.VendingCoffee, new[]
            {
                "prop_vend_coffe_01"
            });
            AddProps(map, WorldPropInteractionKind.VendingWater, new[]
            {
                "prop_vend_water_01", "prop_watercooler", "prop_watercooler_dark"
            });
            AddProps(map, WorldPropInteractionKind.Atm, new[]
            {
                "prop_atm_01", "prop_atm_02", "prop_atm_03", "prop_fleeca_atm"
            });
            AddProps(map, WorldPropInteractionKind.BenchSeat, new[]
            {
                "prop_bench_01a", "prop_bench_01b", "prop_bench_01c",
                "prop_bench_02", "prop_bench_03", "prop_bench_04", "prop_bench_05",
                "prop_bench_06", "prop_bench_07", "prop_bench_08", "prop_bench_09", "prop_bench_10", "prop_bench_11",
                "prop_fib_3b_bench", "prop_ld_bench01", "prop_wait_bench_01",
                "prop_chair_01a", "prop_chair_01b", "prop_chair_02", "prop_chair_04a", "prop_chair_04b",
                "prop_chair_05", "prop_chair_06", "prop_chair_08", "prop_chair_09", "prop_chair_10",
                "v_club_officechair", "v_corp_offchair", "prop_bar_stool_01"
            });
            return map;
        }

        private static void AddProps(Dictionary<int, WorldPropInteractionKind> map, WorldPropInteractionKind kind, string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                map[unchecked((int)WeaponAttachmentCatalog.ComputeJoaat(names[i]))] = kind;
            }
        }

        public static WorldPropInteractionKind ClassifyWorldProp(int modelHash)
        {
            return PropHashMap.TryGetValue(modelHash, out WorldPropInteractionKind kind) ? kind : WorldPropInteractionKind.None;
        }

        public static bool CanShowInteractionPrompt(
            bool isDead,
            bool inCutscene,
            bool menuVisible,
            bool chatFocused,
            bool isShooting,
            bool isFreeAiming)
        {
            return !isDead && !inCutscene && !menuVisible && !chatFocused && !isShooting && !isFreeAiming;
        }
    }
}
