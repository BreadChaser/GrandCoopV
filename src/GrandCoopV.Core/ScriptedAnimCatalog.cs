using System;
using System.Collections.Generic;

namespace GrandCoopV.Core
{
    public sealed class ScriptedAnimGroup
    {
        public string Dict { get; }
        public string[] Clips { get; }
        public int PlayFlags { get; }
        public bool AllowInVehicle { get; }
        public bool JoinableActivity { get; }

        public ScriptedAnimGroup(
            string dict,
            string[] clips,
            int playFlags,
            bool allowInVehicle = false,
            bool joinableActivity = false)
        {
            Dict = dict;
            Clips = clips;
            PlayFlags = playFlags;
            AllowInVehicle = allowInVehicle;
            JoinableActivity = joinableActivity;
        }
    }

    // Catalog of Story Mode scripted mission, activity, minigame, safehouse, scenario, and emote animations.
    // Dicts are probed ONLY when HAS_ANIM_DICT_LOADED(dict) is true on the sender, and scenarios ONLY when
    // IS_PED_USING_ANY_SCENARIO is true, keeping steady-state overhead near zero.
    public static class ScriptedAnimCatalog
    {
        public const string StopSentinelDict = "ANIM_STOP";
        public const string StopSentinelClip = "0";
        public const string ScenarioSentinelDict = "SCEN_SET";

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
            }, FlagHoldLast, allowInVehicle: false, joinableActivity: true),
            new ScriptedAnimGroup("timetable@amanda@ig_4", new[] { "ig_4_base", "ig_4_idle" }, FlagLoop, joinableActivity: true),
            new ScriptedAnimGroup("amb@world_human_yoga@male@base", new[] { "base_a", "base_b", "base_c" }, FlagLoop, joinableActivity: true),
            new ScriptedAnimGroup("amb@world_human_yoga@female@base", new[] { "base_a", "base_b", "base_c" }, FlagLoop, joinableActivity: true),

            // Story Mode heists, hacking, drilling, C4, rappelling, sniping, interrogation, scouting
            new ScriptedAnimGroup("anim@heists@ornate_bank@hack", new[] { "hack_enter", "hack_loop", "hack_exit" }, FlagHoldLast),
            new ScriptedAnimGroup("anim@heists@humane_labs@emp@hack_door", new[] { "hack_intro", "hack_loop", "hack_outro" }, FlagHoldLast),
            new ScriptedAnimGroup("missheist_jewel@hacking", new[] { "hack_intro", "hack_loop", "hack_outro" }, FlagHoldLast),
            new ScriptedAnimGroup("missheist_jewel", new[] { "smash_case", "smash_case_b", "smash_case_c", "smash_case_d", "smash_case_e", "smash_case_f", "smash_case_tray_a", "smash_case_tray_b" }, FlagHoldLast),
            new ScriptedAnimGroup("anim@heists@fleeca_bank@drilling", new[] { "drill_straight_start", "drill_straight_idle", "drill_straight_fail" }, FlagLoop),
            new ScriptedAnimGroup("anim@heists@ornate_bank@thermal_charge", new[] { "thermal_charge" }, FlagHoldLast),
            new ScriptedAnimGroup("weapons@first_person@aim_rng@generic@projectile@thermal_charge@", new[] { "plant_floor", "plant_vertical" }, FlagHoldLast),
            new ScriptedAnimGroup("misstrevor2ig_7", new[] { "plant_bomb" }, FlagHoldLast),
            new ScriptedAnimGroup("missfbi2", new[] { "rappel_idle", "rappel_walk", "rappel_jump_a", "rappel_jump_b", "rappel_jump_c" }, FlagLoop),
            new ScriptedAnimGroup("missfbi3_sniping", new[] { "prone_michael", "prone_idle_michael", "prone_aim_michael" }, FlagHoldLast),
            new ScriptedAnimGroup("missfbi3_toothpull", new[] { "pull_tooth_loop_trevor", "pull_tooth_trevor" }, FlagHoldLast),
            new ScriptedAnimGroup("missfbi3_waterboard", new[] { "waterboard_loop_player", "waterboard_outro_player" }, FlagHoldLast),
            new ScriptedAnimGroup("missfbi3_electrocute", new[] { "electrocute_both_loop_player", "electrocute_left_loop_player", "electrocute_right_loop_player" }, FlagHoldLast),
            new ScriptedAnimGroup("missfbi3_wrench", new[] { "wrench_attack_left_player", "wrench_attack_mid_player", "wrench_attack_right_player" }, FlagHoldLast),
            new ScriptedAnimGroup("missheist_agency3aig_23", new[] { "urinal_sink_loop", "urinal_sink_exit" }, FlagHoldLast),
            new ScriptedAnimGroup("missheistdockssetup1ig_12@base", new[] { "talk_gantry_idle_base_worker1", "talk_gantry_idle_base_worker2" }, FlagLoop),
            new ScriptedAnimGroup("missheistdockssetup1ig_13@main_action", new[] { "guard_beatup_mainaction_dockworker" }, FlagHoldLast),
            new ScriptedAnimGroup("missheistfbi4prepsnap", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("missfbi5ig_0", new[] { "lyinginpain_loop_steve" }, FlagLoop),
            new ScriptedAnimGroup("missfbi5ig_21", new[] { "holdupscience_scientist_a", "holdupscience_scientist_b" }, FlagLoop),
            new ScriptedAnimGroup("missfbi5ig_30mon", new[] { "monkeys_loop" }, FlagLoop),
            new ScriptedAnimGroup("misslester1aig_1", new[] { "idle_a", "idle_b", "base" }, FlagLoop),
            new ScriptedAnimGroup("misslester1aig_2", new[] { "idle_a", "idle_b", "base" }, FlagLoop),
            new ScriptedAnimGroup("missarmenian2", new[] { "corpse_search_exit_ped", "drunk_loop" }, FlagLoop),
            new ScriptedAnimGroup("missfinale_c2leadinoutfin_c_int", new[] { "_leadin_loop_m_f_t" }, FlagLoop),
            new ScriptedAnimGroup("skydive@freefall", new[] { "free_idle", "free_forward", "free_back", "free_left", "free_right" }, FlagLoop),

            // Safehouse activities (bong, wine, whiskey, beer, sofa, bed, chair, shower, TV)
            new ScriptedAnimGroup("anim@safehouse@bong", new[] { "bong_stage1", "bong_stage2", "bong_stage3", "bong_stage4" }, FlagHoldLast, joinableActivity: true),
            new ScriptedAnimGroup("safe@michael@ig_1", new[] { "fifth_shot_base", "fifth_shot_idle_a", "fifth_shot_idle_b", "fifth_shot_idle_c" }, FlagHoldLast, joinableActivity: true),
            new ScriptedAnimGroup("safe@michael@ig_3", new[] { "base_michael", "cigar_1_michael", "cigar_2_michael", "cigar_3_michael" }, FlagHoldLast, joinableActivity: true),
            new ScriptedAnimGroup("safe@michael@ig_4", new[] { "enter_michael", "idle_a_michael", "idle_b_michael", "exit_michael" }, FlagHoldLast),
            new ScriptedAnimGroup("safe@franklin@ig_10", new[] { "base_0", "bong_stage1", "bong_stage2", "bong_stage3" }, FlagHoldLast, joinableActivity: true),
            new ScriptedAnimGroup("safe@franklin@ig_11", new[] { "base_0", "drink_wine_1", "drink_wine_2" }, FlagHoldLast, joinableActivity: true),
            new ScriptedAnimGroup("safe@franklin@ig_13", new[] { "base", "tv_base", "tv_idle_a" }, FlagLoop),
            new ScriptedAnimGroup("safe@franklin@ig_14", new[] { "base", "idle_a" }, FlagLoop),
            new ScriptedAnimGroup("safe@trevor@ig_5", new[] { "enter_trevor", "idle_a_trevor", "exit_trevor" }, FlagHoldLast, joinableActivity: true),
            new ScriptedAnimGroup("safe@trevor@ig_6", new[] { "base_0", "base_1", "gas_huff_0" }, FlagHoldLast, joinableActivity: true),
            new ScriptedAnimGroup("safe@trevor@ig_8", new[] { "enter", "idle_a", "exit" }, FlagHoldLast),
            new ScriptedAnimGroup("timetable@michael@on_sofaidle_a", new[] { "sit_sofa_a", "sit_sofa_b", "sit_sofa_c" }, FlagLoop),
            new ScriptedAnimGroup("timetable@michael@on_chairidle_a", new[] { "sit_chair_a", "sit_chair_b", "sit_chair_c" }, FlagLoop),
            new ScriptedAnimGroup("timetable@michael@on_chairbase", new[] { "sit_chair_base" }, FlagLoop),
            new ScriptedAnimGroup("switch@michael@sitting", new[] { "idle" }, FlagLoop),
            new ScriptedAnimGroup("switch@franklin@bed", new[] { "sleep_loop", "sleep_getup_rubeyes" }, FlagHoldLast),
            new ScriptedAnimGroup("switch@trevor@bed", new[] { "bed_sleep_trevor", "bed_getup_trevor" }, FlagHoldLast),
            new ScriptedAnimGroup("timetable@jimmy@mics3_ig_15@", new[] { "idle_a_jimmy", "mics3_15_base_jimmy" }, FlagLoop),

            // Sports, bars, strip club, ambient drinking/smoking/dancing/cheering/workout
            new ScriptedAnimGroup("mini@tennis", new[] { "forehand_ts_md", "backhand_ts_md", "serve_idle_01", "ready_2_idle" }, FlagHoldLast),
            new ScriptedAnimGroup("mini@golfai", new[] { "iron_idle_a", "iron_swing_action", "putt_idle_a", "putt_action" }, FlagHoldLast),
            new ScriptedAnimGroup("mini@strip_club@drink@one", new[] { "one_bartender", "one_player" }, FlagHoldLast, joinableActivity: true),
            new ScriptedAnimGroup("amb@world_human_drinking@beer@male@idle_a", new[] { "idle_a", "idle_b", "idle_c" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("amb@world_human_drinking@coffee@male@idle_a", new[] { "idle_a", "idle_b", "idle_c" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("amb@world_human_smoking@male@male_a@idle_a", new[] { "idle_a", "idle_b", "idle_c" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("amb@world_human_smoking@male@male_b@idle_a", new[] { "idle_a", "idle_b", "idle_c" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("amb@world_human_cheering@male_a", new[] { "base" }, FlagLoop, joinableActivity: true),
            new ScriptedAnimGroup("amb@world_human_push_ups@male@base", new[] { "base" }, FlagLoop, joinableActivity: true),
            new ScriptedAnimGroup("amb@world_human_sit_ups@male@base", new[] { "base" }, FlagLoop, joinableActivity: true),
            new ScriptedAnimGroup("amb@medic@standing@kneel@base", new[] { "base" }, FlagLoop),

            // Phone, drinking, smoking, emotes & upper-body gestures (work on foot AND in vehicles)
            new ScriptedAnimGroup("cellphone@", new[] { "cellphone_call_listen_base", "cellphone_text_read_base", "cellphone_text_in", "cellphone_call_in", "cellphone_photo_idle" }, FlagUpperLoop, allowInVehicle: true),
            new ScriptedAnimGroup("mp_player_intdrink", new[] { "intro_bottle", "loop_bottle", "outro_bottle" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_intsmoke", new[] { "mp_player_int_smoke_enter", "mp_player_int_smoke", "mp_player_int_smoke_exit" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("anim@mp_player_intcelebrationmale@wave", new[] { "wave" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("anim@mp_player_intcelebrationmale@salute", new[] { "salute" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("anim@mp_player_intcelebrationmale@air_guitar", new[] { "air_guitar" }, FlagLoop, joinableActivity: true),
            new ScriptedAnimGroup("anim@mp_player_intselfiethe_bird", new[] { "idle_a" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_int_upperfinger", new[] { "mp_player_int_finger_01", "mp_player_int_finger_02" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_int_uppersalute", new[] { "mp_player_int_salute" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_int_upperwave", new[] { "mp_player_int_wave" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_int_upperrock", new[] { "mp_player_int_rock" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_int_upperpeace", new[] { "mp_player_int_peace_01" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_int_upperface_palm", new[] { "mp_player_int_face_palm" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_int_upperslow_clap", new[] { "mp_player_int_slow_clap" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_int_upperjazz_hands", new[] { "mp_player_int_jazz_hands" }, FlagUpperLoop, allowInVehicle: true, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_int_upperair_guitar", new[] { "mp_player_int_air_guitar" }, FlagUpperLoop, joinableActivity: true),
            new ScriptedAnimGroup("mp_player_int_upperdj", new[] { "mp_player_int_dj" }, FlagUpperLoop, joinableActivity: true),
            new ScriptedAnimGroup("mp_arresting", new[] { "idle" }, FlagUpperLoop),
        };

        // Curated Story/World scenarios synced whenever IS_PED_USING_ANY_SCENARIO(ped) is true.
        public static readonly string[] Scenarios = new string[]
        {
            "WORLD_HUMAN_YOGA",
            "WORLD_HUMAN_SMOKING",
            "WORLD_HUMAN_SMOKING_POT",
            "WORLD_HUMAN_DRINKING",
            "WORLD_HUMAN_PARTYING",
            "WORLD_HUMAN_CHEERING",
            "WORLD_HUMAN_PUSH_UPS",
            "WORLD_HUMAN_SIT_UPS",
            "WORLD_HUMAN_JOG_STANDING",
            "WORLD_HUMAN_MUSICIAN",
            "WORLD_HUMAN_LEANING",
            "WORLD_HUMAN_BINOCULARS",
            "WORLD_HUMAN_PAPARAZZI",
            "WORLD_HUMAN_MOBILE_FILM_SHOCKING",
            "WORLD_HUMAN_STAND_MOBILE",
            "WORLD_HUMAN_TOURIST_MAP",
            "WORLD_HUMAN_CLIPBOARD",
            "WORLD_HUMAN_WELDING",
            "WORLD_HUMAN_HAMMERING",
            "WORLD_HUMAN_AA_COFFEE",
            "WORLD_HUMAN_AA_SMOKE",
            "WORLD_HUMAN_STUPOR",
            "WORLD_HUMAN_SUNBATHE",
            "WORLD_HUMAN_SUNBATHE_BACK",
            "WORLD_HUMAN_TENNIS_PLAYER",
            "WORLD_HUMAN_GOLF_PLAYER",
            "WORLD_HUMAN_STRIP_WATCH_STAND",
            "WORLD_HUMAN_GUARD_STAND",
            "WORLD_HUMAN_HANG_OUT_STREET",
            "PROP_HUMAN_ATM",
            "PROP_HUMAN_SEAT_BENCH",
            "PROP_HUMAN_SEAT_CHAIR",
            "PROP_HUMAN_SEAT_ARMCHAIR",
            "PROP_HUMAN_SEAT_BAR",
            "PROP_HUMAN_SEAT_DECKCHAIR",
            "PROP_HUMAN_SEAT_STRIP_WATCH",
            "PROP_HUMAN_BBQ",
            "PROP_HUMAN_MUSCLE_CHIN_UPS",
        };

        private static readonly HashSet<string> JoinableScenarios = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WORLD_HUMAN_YOGA",
            "WORLD_HUMAN_SMOKING",
            "WORLD_HUMAN_SMOKING_POT",
            "WORLD_HUMAN_DRINKING",
            "WORLD_HUMAN_PARTYING",
            "WORLD_HUMAN_CHEERING",
            "WORLD_HUMAN_PUSH_UPS",
            "WORLD_HUMAN_SIT_UPS",
            "WORLD_HUMAN_JOG_STANDING",
            "WORLD_HUMAN_MUSICIAN",
            "WORLD_HUMAN_LEANING",
            "WORLD_HUMAN_SUNBATHE",
            "WORLD_HUMAN_SUNBATHE_BACK",
            "WORLD_HUMAN_AA_COFFEE",
            "WORLD_HUMAN_AA_SMOKE",
        };

        private static readonly Dictionary<string, ScriptedAnimGroup> GroupByDict = BuildLookup();
        private static readonly HashSet<string> KnownScenarios = new HashSet<string>(Scenarios, StringComparer.OrdinalIgnoreCase);

        private static Dictionary<string, ScriptedAnimGroup> BuildLookup()
        {
            var map = new Dictionary<string, ScriptedAnimGroup>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Groups.Length; i++) map[Groups[i].Dict] = Groups[i];
            return map;
        }

        public static bool IsStopSentinel(string dict)
            => string.Equals(dict, StopSentinelDict, StringComparison.OrdinalIgnoreCase);

        public static bool IsScenarioSentinel(string dict)
            => string.Equals(dict, ScenarioSentinelDict, StringComparison.OrdinalIgnoreCase);

        public static bool IsKnownScenario(string scenario)
            => !string.IsNullOrEmpty(scenario) && KnownScenarios.Contains(scenario);

        public static bool IsKnownScriptedDict(string dict)
            => !string.IsNullOrEmpty(dict) && GroupByDict.ContainsKey(dict);

        public static bool IsScriptedOrStopDict(string dict)
            => IsStopSentinel(dict) || IsScenarioSentinel(dict) || IsKnownScriptedDict(dict);

        // True for any non-melee packet relayed over CoopEvents.MeleeSwing (never apply melee damage!).
        public static bool IsNonMeleePacket(string dict)
            => IsScriptedOrStopDict(dict) ||
               ScreenEffectCatalog.IsEffectPacket(dict) ||
               CoopParticipantPolicy.IsActivityPacket(dict) ||
               CompanionProtagonistCore.IsPacket(dict) ||
               VehicleCosmeticCodec.IsPacket(dict) ||
               NpcAnimCatalog.IsPacket(dict) ||
               PartnerMissionCatalog.IsPacket(dict);

        public static int GetPlayFlags(string dict)
            => (!string.IsNullOrEmpty(dict) && GroupByDict.TryGetValue(dict, out ScriptedAnimGroup g)) ? g.PlayFlags : FlagHoldLast;

        public static bool AllowsInVehicle(string dict)
            => !string.IsNullOrEmpty(dict) && GroupByDict.TryGetValue(dict, out ScriptedAnimGroup g) && g.AllowInVehicle;

        public static bool IsJoinableActivity(string dict, string clipOrScenario)
        {
            if (IsScenarioSentinel(dict))
            {
                return !string.IsNullOrEmpty(clipOrScenario) && JoinableScenarios.Contains(clipOrScenario);
            }
            return !string.IsNullOrEmpty(dict) && GroupByDict.TryGetValue(dict, out ScriptedAnimGroup g) && g.JoinableActivity;
        }
    }
}
