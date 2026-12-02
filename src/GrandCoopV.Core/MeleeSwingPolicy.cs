using System;

namespace GrandCoopV.Core
{
    public enum MeleeStyle
    {
        None = 0,        // thrown / non-melee item: no melee sync
        Unarmed = 1,
        SmallWeapon = 2, // knife, bottle, hammer ...
        LargeWeapon = 3, // bat, crowbar, golf club ...
        PistolBash = 4,  // gun-bash with a handgun
        RifleBash = 5    // gun-bash with a long gun
    }

    public readonly struct MeleeKeyPick
    {
        public readonly string Clip;
        public readonly bool Heavy;

        public MeleeKeyPick(string clip, bool heavy)
        {
            Clip = clip;
            Heavy = heavy;
        }
    }

    // Pure melee animation catalog + key-fallback rules for Partner<->Host melee swing sync.
    public static class MeleeSwingPolicy
    {
        public const string UnarmedDict = "melee@unarmed@streamed_core";
        public const string UnarmedVariationsDict = "melee@unarmed@streamed_variations";
        public const string SmallWeaponDict = "melee@small_wpn@streamed_core";
        public const string LargeWeaponDict = "melee@large_wpn@streamed_core";
        public const string PistolDict = "melee@pistol@streamed_core";
        public const string RifleDict = "melee@rifle@streamed_core";

        private static readonly string[] UnarmedClips =
        {
            "kick_close_a", "kick_close_b", "kick_far_a", "vehicle_kick",
            "heavy_punch_a", "heavy_punch_b", "heavy_punch_c",
            "short_0_punch", "long_0_punch", "walking_punch", "running_punch",
            "ground_attack_0", "ground_attack_1", "counter_attack_l", "counter_attack_r"
        };

        private static readonly string[] UnarmedVariationClips =
        {
            "plyr_takedown_front_slap", "plyr_takedown_front_backslap",
            "plyr_takedown_front_headbutt", "plyr_takedown_rear_lefthook",
            "heavy_punch_a", "heavy_punch_b", "heavy_punch_c",
            "short_0_punch", "long_0_punch"
        };

        private static readonly string[] WeaponClips =
        {
            "short_0_attack", "long_0_attack", "ground_attack_on_spot", "walking_attack", "running_attack"
        };

        private static readonly string[] GunBashClips =
        {
            "short_0_punch", "long_0_punch", "walking_punch", "running_punch", "ground_attack_on_spot"
        };

        public static string[] UnarmedVariationsClips() => UnarmedVariationClips;

        public static string DictFor(MeleeStyle style)
        {
            switch (style)
            {
                case MeleeStyle.SmallWeapon: return SmallWeaponDict;
                case MeleeStyle.LargeWeapon: return LargeWeaponDict;
                case MeleeStyle.PistolBash: return PistolDict;
                case MeleeStyle.RifleBash: return RifleDict;
                default: return UnarmedDict;
            }
        }

        public static string[] ClipsFor(MeleeStyle style)
        {
            switch (style)
            {
                case MeleeStyle.SmallWeapon:
                case MeleeStyle.LargeWeapon: return WeaponClips;
                case MeleeStyle.PistolBash:
                case MeleeStyle.RifleBash: return GunBashClips;
                case MeleeStyle.Unarmed: return UnarmedClips;
                default: return new string[0];
            }
        }

        // Only these dictionaries may be requested from a remote swing message.
        public static bool IsKnownDict(string dict)
        {
            return dict == UnarmedDict || dict == UnarmedVariationsDict ||
                   dict == SmallWeaponDict || dict == LargeWeaponDict ||
                   dict == PistolDict || dict == RifleDict;
        }

        // Key fallback is safe ONLY for non-shared primary melee buttons (Left-Click Attack / Light Melee R)
        // when holding fists or a melee weapon — NEVER firearms and NEVER Space/Q (Jump/Sprint/Cover).
        public static bool AllowsKeyFallback(MeleeStyle style)
        {
            return style == MeleeStyle.Unarmed || style == MeleeStyle.SmallWeapon || style == MeleeStyle.LargeWeapon;
        }

        // `toggle` cycles unarmed punches; returns null when no fallback applies.
        public static MeleeKeyPick? PickKeyFallback(MeleeStyle style, bool kickKey, bool punchKey, int toggle)
        {
            if (!AllowsKeyFallback(style)) return null;
            if (style != MeleeStyle.Unarmed)
                return (kickKey || punchKey) ? new MeleeKeyPick(WeaponClips[0], false) : (MeleeKeyPick?)null;

            if (kickKey) return new MeleeKeyPick("kick_close_a", true);
            if (!punchKey) return null;
            int t = ((toggle % 3) + 3) % 3;
            return t == 0 ? new MeleeKeyPick("short_0_punch", false)
                 : t == 1 ? new MeleeKeyPick("heavy_punch_a", true)
                          : new MeleeKeyPick("walking_punch", false);
        }

        public static bool IsHeavyClip(string clip)
        {
            return clip != null && (clip.Contains("kick") || clip.Contains("heavy"));
        }

        public static int DurationMs(string dict, string clip)
        {
            if (clip != null && clip.Contains("kick")) return 720;
            return dict == UnarmedDict ? 600 : 700;
        }

        // Anim flag for the one-shot remote swing: upper-body only while the ped is moving, full body when standing.
        public static int PlayFlag(string clip, bool moving)
        {
            bool kick = clip != null && clip.Contains("kick");
            return (kick || !moving) ? 0 : 48;
        }
    }
}
