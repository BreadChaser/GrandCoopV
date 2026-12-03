using System;
using System.Collections.Generic;

namespace GrandCoopV.Core
{
    public sealed class ScriptedAnimGroup
    {
        public string Dict { get; }
        public string[] Clips { get; }
        public int PlayFlags { get; }

        public ScriptedAnimGroup(string dict, string[] clips, int playFlags)
        {
            Dict = dict;
            Clips = clips;
            PlayFlags = playFlags;
        }
    }

    // Catalog of Story Mode scripted mission, activity, minigame, and emote animations synced across peers.
    // Probed only when HAS_ANIM_DICT_LOADED(dict) is true on the sender, so inactive dicts cost zero runtime work.
    public static class ScriptedAnimCatalog
    {
        public const string StopSentinelDict = "ANIM_STOP";
        public const string StopSentinelClip = "0";

        // GTA V eAnimationFlags: 1 = Loop, 2 = HoldLastFrame, 16 = UpperBody, 32 = AllowPlayerControl
        private const int FlagHoldLast = 2;
        private const int FlagLoop = 1;
        private const int FlagUpperLoop = 49; // 1 | 16 | 32

        public static readonly ScriptedAnimGroup[] Groups = new ScriptedAnimGroup[]
        {
            // Did Somebody Say Yoga? (family5) + safehouse yoga
            new ScriptedAnimGroup("missfam5_yoga", new[]
            {
                "start_pose", "start_to_a1", "a1_pose", "a1_to_a2", "a2_pose", "a2_to_a3", "a3_pose",
                "a3_to_a1", "a2_to_a1", "a3_to_a2", "a1_to_start", "a3_to_start",
                "a1_fail", "a2_fail", "a3_fail", "a2_fail_to_start", "a3_fail_to_start",
                "c1_pose", "c2_pose", "c3_pose", "c4_pose", "c5_pose", "c6_pose", "c7_pose", "c8_pose",
                "c1_to_c2", "c2_to_c3", "c3_to_c4", "c4_to_c5", "c5_to_c6", "c6_to_c7", "c7_to_c8",
                "c1_fail", "c2_fail", "c3_fail", "c4_fail", "c5_fail", "c6_fail", "c7_fail", "c8_fail",
                "c8_to_start", "f_getup_l", "f_getup_r", "f_idle_a", "f_idle_b", "f_idle_c", "f_outro",
                "outro_a", "outro_b", "outro_c"
            }, FlagHoldLast),
            new ScriptedAnimGroup("timetable@amanda@ig_4", new[] { "ig_4_base", "ig_4_idle" }, FlagLoop),

            // Story Mode heists, hacking, drilling, C4, rappelling, sniping
            new ScriptedAnimGroup("anim@heists@ornate_bank@hack", new[] { "hack_enter", "hack_loop", "hack_exit" }, FlagHoldLast),
            new ScriptedAnimGroup("anim@heists@humane_labs@emp@hack_door", new[] { "hack_intro", "hack_loop", "hack_outro" }, FlagHoldLast),
            new ScriptedAnimGroup("missheist_jewel@hacking", new[] { "hack_intro", "hack_loop", "hack_outro" }, FlagHoldLast),
            new ScriptedAnimGroup("missheist_jewel", new[] { "smash_case", "smash_case_b", "smash_case_c", "smash_case_d", "smash_case_e", "smash_case_f", "smash_case_tray_a", "smash_case_tray_b" }, FlagHoldLast),
            new ScriptedAnimGroup("anim@heists@fleeca_bank@drilling", new[] { "drill_straight_start", "drill_straight_idle", "drill_straight_fail" }, FlagLoop),
            new ScriptedAnimGroup("anim@heists@ornate_bank@thermal_charge", new[] { "thermal_charge" }, FlagHoldLast),
            new ScriptedAnimGroup("weapons@first_person@aim_rng@generic@projectile@thermal_charge@", new[] { "plant_floor", "plant_vertical" }, FlagHoldLast),
            new ScriptedAnimGroup("misstrevor2ig_7", new[] { "plant_bomb" }, FlagHoldLast),
            new ScriptedAnimGroup("missfbi2", new[] { "rappel_idle", "rappel_walk", "rappel_jump_a", "rappel_jump_b", "rappel_jump_c" }, FlagLoop),
            new ScriptedAnimGroup("missfbi3_sniping", new[] { "prone_michael" }, FlagHoldLast),

            // Safehouse & activity animations (couch, bed, tennis, golf, phone, drink, smoke, emotes)
            new ScriptedAnimGroup("timetable@michael@on_sofaidle_a", new[] { "sit_sofa_a", "sit_sofa_b", "sit_sofa_c" }, FlagLoop),
            new ScriptedAnimGroup("switch@michael@sitting", new[] { "idle" }, FlagLoop),
            new ScriptedAnimGroup("switch@franklin@bed", new[] { "sleep_loop", "sleep_getup_rubeyes" }, FlagHoldLast),
            new ScriptedAnimGroup("switch@trevor@bed", new[] { "bed_sleep_trevor", "bed_getup_trevor" }, FlagHoldLast),
            new ScriptedAnimGroup("mini@tennis", new[] { "forehand_ts_md", "backhand_ts_md", "serve_idle_01", "ready_2_idle" }, FlagHoldLast),
            new ScriptedAnimGroup("mini@golfai", new[] { "iron_idle_a", "iron_swing_action", "putt_idle_a", "putt_action" }, FlagHoldLast),
            new ScriptedAnimGroup("cellphone@", new[] { "cellphone_call_listen_base", "cellphone_text_read_base", "cellphone_text_in", "cellphone_call_in", "cellphone_photo_idle" }, FlagUpperLoop),
            new ScriptedAnimGroup("mp_player_intdrink", new[] { "intro_bottle", "loop_bottle", "outro_bottle" }, FlagUpperLoop),
            new ScriptedAnimGroup("mp_player_intsmoke", new[] { "mp_player_int_smoke_enter", "mp_player_int_smoke", "mp_player_int_smoke_exit" }, FlagUpperLoop),
            new ScriptedAnimGroup("anim@mp_player_intcelebrationmale@wave", new[] { "wave" }, FlagUpperLoop),
            new ScriptedAnimGroup("anim@mp_player_intcelebrationmale@salute", new[] { "salute" }, FlagUpperLoop),
            new ScriptedAnimGroup("anim@mp_player_intcelebrationmale@air_guitar", new[] { "air_guitar" }, FlagLoop),
            new ScriptedAnimGroup("anim@mp_player_intselfiethe_bird", new[] { "idle_a" }, FlagUpperLoop),
        };

        private static readonly Dictionary<string, int> FlagsByDict = BuildLookup();

        private static Dictionary<string, int> BuildLookup()
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Groups.Length; i++) map[Groups[i].Dict] = Groups[i].PlayFlags;
            return map;
        }

        public static bool IsStopSentinel(string dict)
            => string.Equals(dict, StopSentinelDict, StringComparison.OrdinalIgnoreCase);

        public static bool IsKnownScriptedDict(string dict)
            => !string.IsNullOrEmpty(dict) && FlagsByDict.ContainsKey(dict);

        public static bool IsScriptedOrStopDict(string dict)
            => IsStopSentinel(dict) || IsKnownScriptedDict(dict);

        public static int GetPlayFlags(string dict)
            => (!string.IsNullOrEmpty(dict) && FlagsByDict.TryGetValue(dict, out int flags)) ? flags : FlagHoldLast;
    }
}
