using System;
using System.Collections.Generic;
using System.Globalization;

namespace GrandCoopV.Core
{
    public enum NpcAnimKind
    {
        None = 0,
        Scenario = 1,
        ScriptedAnim = 2,
        Behavior = 3,
        VehicleSeat = 4,
        StoryAnim = 5
    }

    public enum NpcBehaviorCode
    {
        None = 0,
        Cower = 1,
        Stealth = 2
    }

    public readonly struct NpcAnimState : IEquatable<NpcAnimState>
    {
        public int PedSyncId { get; }
        public NpcAnimKind Kind { get; }
        public int IndexA { get; }
        public int IndexB { get; }
        public int PhasePct { get; }

        public NpcAnimState(int pedSyncId, NpcAnimKind kind, int indexA, int indexB, int phasePct = 0)
        {
            PedSyncId = pedSyncId;
            Kind = kind;
            IndexA = indexA;
            IndexB = indexB;
            PhasePct = phasePct < 0 ? 0 : (phasePct > 100 ? 100 : phasePct);
        }

        public static NpcAnimState Clear(int pedSyncId) => new NpcAnimState(pedSyncId, NpcAnimKind.None, 0, 0);
        public static NpcAnimState Scenario(int pedSyncId, int scenIndex) => new NpcAnimState(pedSyncId, NpcAnimKind.Scenario, scenIndex, 0);
        public static NpcAnimState Scripted(int pedSyncId, int groupIndex, int clipIndex) => new NpcAnimState(pedSyncId, NpcAnimKind.ScriptedAnim, groupIndex, clipIndex);
        public static NpcAnimState Story(int pedSyncId, int dictIndex, int clipIndex, int phasePct) => new NpcAnimState(pedSyncId, NpcAnimKind.StoryAnim, dictIndex, clipIndex, phasePct);
        public static NpcAnimState Behavior(int pedSyncId, NpcBehaviorCode code) => new NpcAnimState(pedSyncId, NpcAnimKind.Behavior, (int)code, 0);
        public static NpcAnimState Seat(int pedSyncId, int vehSyncId, int seatIndex) => new NpcAnimState(pedSyncId, NpcAnimKind.VehicleSeat, vehSyncId, seatIndex);

        public bool Equals(NpcAnimState other)
            => PedSyncId == other.PedSyncId && Kind == other.Kind && IndexA == other.IndexA && IndexB == other.IndexB;

        public override bool Equals(object obj) => obj is NpcAnimState other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = PedSyncId;
                h = (h * 397) ^ (int)Kind;
                h = (h * 397) ^ IndexA;
                h = (h * 397) ^ IndexB;
                return h;
            }
        }
    }

    // Pure catalog and wire codec for syncing Host NPC scenarios, scripted mission/world animations,
    // and fallback behavior states (cower, stealth) to Partners over the existing relay channel.
    public static class NpcAnimCatalog
    {
        public const string PacketDict = "__na__";
        public const double HostScanIntervalMs = 250.0;
        public const double HostHeartbeatIntervalMs = 6000.0;
        public const double HostStoryPhaseHeartbeatMs = 3500.0;
        public const double PartnerReapplyScenarioMs = 700.0;
        public const double PartnerReapplyAnimMs = 450.0;
        public const double PartnerStaleExpiryMs = 15000.0;
        public const float HostScanRadius = 70.0f;
        public const int MaxHostScannedNpcs = 24;
        public const int MaxPacketsPerScan = 8;
        public const int MaxPartnerTrackedNpcs = 48;
        public const float StuckSeatedSyncPosDivergenceMeters = 4.5f;
        public const float UnseatedRecoverMaxVehicleDistMeters = 6.5f;
        public const float ParkedVehicleMaxSpeedMps = 1.5f;

        /// <summary>
        /// True when a remote NPC is still physically seated inside a vehicle on Partner even though
        /// Host says they exited (no active VehicleSeat override and either sync CurrentVehicle is null
        /// or the vehicle is parked while Host's live synced position has moved away from it).
        /// Never ejects a driver from a moving vehicle due to highway network-interpolation lag.
        /// </summary>
        public static bool ShouldForceDismountStuckRemoteNpc(
            bool localInVehicle,
            bool hasActiveVehicleSeatOverride,
            bool syncHasCurrentVehicle,
            float distFromVehicleToSyncPos,
            float vehicleSpeedMps)
        {
            if (!localInVehicle || hasActiveVehicleSeatOverride) return false;
            if (!syncHasCurrentVehicle) return true;
            if (float.IsNaN(vehicleSpeedMps) || vehicleSpeedMps > ParkedVehicleMaxSpeedMps) return false;
            return !float.IsNaN(distFromVehicleToSyncPos) && distFromVehicleToSyncPos >= StuckSeatedSyncPosDivergenceMeters;
        }

        /// <summary>
        /// True when an unseated remote NPC should be recovered into sp.CurrentVehicle:
        /// always seat into moving vehicles (so fast highway traffic never becomes driverless),
        /// and for parked vehicles only seat if Host's synced position is still near that vehicle.
        /// </summary>
        public static bool ShouldRecoverUnseatedRemoteNpc(
            bool localInVehicle,
            bool syncHasCurrentVehicle,
            float distFromVehicleToSyncPos,
            float vehicleSpeedMps)
        {
            if (localInVehicle || !syncHasCurrentVehicle) return false;
            if (!float.IsNaN(vehicleSpeedMps) && vehicleSpeedMps > ParkedVehicleMaxSpeedMps) return true;
            return !float.IsNaN(distFromVehicleToSyncPos) && distFromVehicleToSyncPos <= UnseatedRecoverMaxVehicleDistMeters;
        }

        /// <summary>
        /// True when Host's own player ped is eligible for Story Mode in-engine scripted animation sync
        /// (e.g. non-mocap mission intros/outros and synchronized scenes where IS_CUTSCENE_PLAYING is false).
        /// </summary>
        public static bool ShouldSyncHostPlayerStoryAnim(
            bool inVehicle,
            bool isDead,
            bool isRagdoll,
            bool inMocapCutscene)
        {
            return !inVehicle && !isDead && !isRagdoll && !inMocapCutscene;
        }

        /// <summary>
        /// Restricts player-ped animation overrides on Partner strictly to Story/Scripted/Scenario
        /// playback so vehicle seats and NPC flee/stealth behaviors are never forced onto players.
        /// </summary>
        public static bool IsPlayerAllowedNpcAnimKind(NpcAnimKind kind)
        {
            return kind == NpcAnimKind.StoryAnim ||
                   kind == NpcAnimKind.ScriptedAnim ||
                   kind == NpcAnimKind.Scenario;
        }

        private const int FlagLoop = 1;
        private const int FlagHoldLast = 2;
        private const int FlagUpperLoop = 49;

        private static readonly string[] ExtraNpcScenarios = new string[]
        {
            "WORLD_HUMAN_STAND_IMPATIENT",
            "WORLD_HUMAN_STAND_IMPATIENT_UPRIGHT",
            "WORLD_HUMAN_STAND_MOBILE_UPRIGHT",
            "WORLD_HUMAN_STAND_FIRE",
            "WORLD_HUMAN_STAND_FISHING",
            "WORLD_HUMAN_COP_IDLES",
            "WORLD_HUMAN_SECURITY_SHINE_TORCH",
            "WORLD_HUMAN_BUM_SLUMPED",
            "WORLD_HUMAN_BUM_STANDING",
            "WORLD_HUMAN_BUM_FREEWAY",
            "WORLD_HUMAN_BUM_WASH",
            "WORLD_HUMAN_PROSTITUTE_HIGH_CLASS",
            "WORLD_HUMAN_PROSTITUTE_LOW_CLASS",
            "WORLD_HUMAN_JANITOR",
            "WORLD_HUMAN_GARDENER_LEAF_BLOWER",
            "WORLD_HUMAN_GARDENER_PLANT",
            "WORLD_HUMAN_MAID_CLEAN",
            "WORLD_HUMAN_WINDOW_SHOP_BROWSE",
            "WORLD_HUMAN_TOURIST_MOBILE",
            "WORLD_HUMAN_PICNIC",
            "WORLD_HUMAN_SEAT_STEPS",
            "WORLD_HUMAN_SEAT_LEDGE",
            "WORLD_HUMAN_SEAT_LEDGE_EATING",
            "WORLD_HUMAN_SEAT_WALL",
            "WORLD_HUMAN_SEAT_WALL_EATING",
            "WORLD_HUMAN_SEAT_WALL_TABLET",
            "WORLD_HUMAN_SUPERHERO",
            "WORLD_HUMAN_VEHICLE_MECHANIC",
            "WORLD_HUMAN_CONST_DRILL",
            "WORLD_HUMAN_HUMAN_STATUE",
            "WORLD_HUMAN_CAR_PARK_ATTENDANT",
            "WORLD_HUMAN_DRUG_DEALER",
            "WORLD_HUMAN_DRUG_DEALER_HARD",
            "WORLD_HUMAN_GUARD_PATROL",
            "WORLD_HUMAN_MUSCLE_FLEX",
            "WORLD_HUMAN_MUSCLE_FREE_WEIGHTS",
            "WORLD_HUMAN_VALET",
            "CODE_HUMAN_MEDIC_KNEEL",
            "CODE_HUMAN_MEDIC_TEND_TO_DEAD",
            "CODE_HUMAN_MEDIC_TIME_OF_DEATH",
            "CODE_HUMAN_POLICE_INVESTIGATE",
            "CODE_HUMAN_POLICE_CROWD_CONTROL",
            "CODE_HUMAN_CROSS_ROAD_WAIT",
            "PROP_HUMAN_BUM_BIN",
            "PROP_HUMAN_BUM_SHOPPING_CART",
            "PROP_HUMAN_PARKING_METER",
            "PROP_HUMAN_SEAT_BUS_STOP_WAIT",
            "PROP_HUMAN_SEAT_SUNLOUNGER",
            "PROP_HUMAN_SEAT_CHAIR_DRINK",
            "PROP_HUMAN_SEAT_CHAIR_DRINK_BEER",
            "PROP_HUMAN_SEAT_CHAIR_FOOD",
            "PROP_HUMAN_SEAT_CHAIR_UPRIGHT",
            "PROP_HUMAN_SEAT_CHAIR_MP_PLAYER",
            "PROP_HUMAN_STAND_IMPATIENT",
        };

        private static readonly ScriptedAnimGroup[] ExtraNpcAnimGroups = new ScriptedAnimGroup[]
        {
            // Paparazzo Strangers & Freaks (Beverly, Poppy, dumpsters, filming)
            new ScriptedAnimGroup("rcmpaparazzo_2", new[]
            {
                "shag_loop_a", "shag_loop_poppy", "shag_action_a", "shag_action_poppy",
                "paparazzo_loop", "idle_a", "idle_b", "idle_c"
            }, FlagLoop),
            new ScriptedAnimGroup("rcmpaparazzo_3", new[]
            {
                "pap_3_rcm-0", "pap_3_rcm_base", "idle_a", "idle_b", "base"
            }, FlagLoop),
            new ScriptedAnimGroup("rcmpaparazzo_3big_1", new[]
            {
                "base", "idle_a", "idle_b", "action", "cuff_cop", "cuff_poppy", "arrest_cop", "arrest_poppy"
            }, FlagLoop),
            new ScriptedAnimGroup("rcmpaparazzo_3a", new[]
            {
                "base", "idle_a", "idle_b", "cuff_cop", "cuff_poppy", "walk_cuffed"
            }, FlagLoop),
            new ScriptedAnimGroup("rcmpaparazzo_3b", new[]
            {
                "base", "idle_a", "idle_b"
            }, FlagLoop),
            new ScriptedAnimGroup("rcmpaparazzo1ig_1_loop", new[]
            {
                "pap_1_ig_1_loop_beverly", "idle_a", "base"
            }, FlagLoop),

            // Hostages, hands up, arrest, handcuffs, cowering
            new ScriptedAnimGroup("mp_arrest_paired", new[] { "cop_p2_back_right", "crook_p2_back_right", "cop_p2_back_left", "crook_p2_back_left" }, FlagHoldLast),
            new ScriptedAnimGroup("anim@move_m@prisoner_cuffed", new[] { "idle", "walk", "run" }, FlagLoop),
            new ScriptedAnimGroup("anim@move_f@prisoner_cuffed", new[] { "idle", "walk", "run" }, FlagLoop),
            new ScriptedAnimGroup("random@mugging3", new[] { "handsup_standing_base", "handsup_standing_enter", "handsup_standing_exit" }, FlagLoop),
            new ScriptedAnimGroup("missminuteman_1ig_2", new[] { "handsup_base", "handsup_enter" }, FlagLoop),
            new ScriptedAnimGroup("random@arrests", new[] { "idle_2_hands_up", "kneeling_arrest_idle", "kneeling_arrest_get_up" }, FlagHoldLast),
            new ScriptedAnimGroup("random@arrests@busted", new[] { "enter", "idle_a", "idle_b", "idle_c", "exit" }, FlagLoop),
            new ScriptedAnimGroup("amb@code_human_cower@male@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@code_human_cower@female@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@code_human_cower_stand@male@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@code_human_cower_stand@female@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("anim@heists@ornate_bank@hostages@hit", new[] { "hit_loop_ped_a", "hit_loop_ped_b", "hit_loop_ped_c", "hit_loop_ped_d" }, FlagLoop),
            new ScriptedAnimGroup("anim@heists@ornate_bank@hostages@cashier_a@", new[] { "flinch_loop_underfire", "idle_a" }, FlagLoop),
            new ScriptedAnimGroup("anim@heists@ornate_bank@hostages@ped_a@", new[] { "flinch_loop_underfire", "idle_a" }, FlagLoop),
            new ScriptedAnimGroup("anim@heists@ornate_bank@hostages@ped_b@", new[] { "flinch_loop_underfire", "idle_a" }, FlagLoop),
            new ScriptedAnimGroup("anim@heists@ornate_bank@hostages@ped_c@", new[] { "flinch_loop_underfire", "idle_a" }, FlagLoop),
            new ScriptedAnimGroup("anim@heists@ornate_bank@hostages@ped_d@", new[] { "flinch_loop_underfire", "idle_a" }, FlagLoop),

            // Strip club & dancing NPCs
            new ScriptedAnimGroup("mini@strip_club@pole_dance@pole_dance1", new[] { "pd_dance_01" }, FlagLoop),
            new ScriptedAnimGroup("mini@strip_club@pole_dance@pole_dance2", new[] { "pd_dance_02" }, FlagLoop),
            new ScriptedAnimGroup("mini@strip_club@pole_dance@pole_dance3", new[] { "pd_dance_03" }, FlagLoop),
            new ScriptedAnimGroup("mini@strip_club@private_dance@part1", new[] { "priv_dance_p1" }, FlagLoop),
            new ScriptedAnimGroup("mini@strip_club@private_dance@part2", new[] { "priv_dance_p2" }, FlagLoop),
            new ScriptedAnimGroup("mini@strip_club@private_dance@part3", new[] { "priv_dance_p3" }, FlagLoop),
            new ScriptedAnimGroup("mini@strip_club@lap_dance@ld_girl_a_song_a_p1", new[] { "ld_girl_a_song_a_p1_f" }, FlagLoop),
            new ScriptedAnimGroup("mini@strip_club@idles@stripper", new[] { "stripper_idle_01", "stripper_idle_02", "stripper_idle_03", "stripper_idle_04", "stripper_idle_05" }, FlagLoop),
            new ScriptedAnimGroup("mini@strip_club@idles@bouncer@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_partying@female@partying_beer@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_strip_watch_stand@male_a@base", new[] { "base" }, FlagLoop),

            // Common ambient leaning, sitting, talking, gestures, phone, sleeping, sunbathing
            new ScriptedAnimGroup("amb@world_human_leaning@male@wall@back@foot_up@idle_a", new[] { "idle_a", "idle_b", "idle_c" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_leaning@male@wall@back@hands_together@idle_a", new[] { "idle_a", "idle_b", "idle_c" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_leaning@female@wall@back@hand_up@idle_a", new[] { "idle_a", "idle_b", "idle_c" }, FlagLoop),
            new ScriptedAnimGroup("amb@prop_human_seat_chair@male@generic@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@prop_human_seat_chair@female@proper@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@prop_human_seat_bar@male@elbows_on_bar@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_stand_mobile@male@text@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_stand_mobile@female@text@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_hang_out_street@male_a@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_hang_out_street@female_arms_crossed@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_bum_slumped@male@laying_on_left_side@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_sunbathe@male@back@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("amb@world_human_sunbathe@female@back@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("gestures@m@standing@casual", new[] { "gesture_hello", "gesture_nod_yes_soft", "gesture_shrug_hard", "gesture_hand_down", "gesture_point", "gesture_pleased" }, FlagUpperLoop),
            new ScriptedAnimGroup("gestures@f@standing@casual", new[] { "gesture_hello", "gesture_nod_yes_soft", "gesture_shrug_hard", "gesture_hand_down", "gesture_point", "gesture_pleased" }, FlagUpperLoop),

            // Story family / safehouse / Strangers & Freaks NPCs
            new ScriptedAnimGroup("timetable@ron@ig_3_couch", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("timetable@tracy@ig_5@idle_a", new[] { "idle_a", "idle_b", "idle_c" }, FlagLoop),
            new ScriptedAnimGroup("timetable@amanda@ig_2", new[] { "ig_2_base_amanda" }, FlagLoop),
            new ScriptedAnimGroup("timetable@jimmy@ig_2@ig_2_p2", new[] { "ig_2_idle_a_jimmy", "ig_2_idle_b_jimmy" }, FlagLoop),
            new ScriptedAnimGroup("timetable@denice@ig_1", new[] { "base", "idle_a" }, FlagLoop),
            new ScriptedAnimGroup("timetable@floyd@cryingonbed@base", new[] { "base" }, FlagLoop),
            new ScriptedAnimGroup("misscarsteal4@actor", new[] { "actor_berating_loop", "stumble" }, FlagLoop),
            new ScriptedAnimGroup("rcmbarry", new[] { "base", "idle_a", "idle_b" }, FlagLoop),
            new ScriptedAnimGroup("rcm_epsilonism4", new[] { "eps_4_ig_1_base" }, FlagLoop),
            new ScriptedAnimGroup("rcmfanatic1", new[] { "base", "idle_a" }, FlagLoop),
            new ScriptedAnimGroup("rcmcollect_paperleadinout@", new[] { "meditiate_idle" }, FlagLoop),
        };

        public static readonly string[] AllScenarios = BuildAllScenarios();
        public static readonly ScriptedAnimGroup[] AllAnimGroups = BuildAllAnimGroups();

        private static string[] BuildAllScenarios()
        {
            var list = new List<string>(ScriptedAnimCatalog.Scenarios.Length + ExtraNpcScenarios.Length);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ScriptedAnimCatalog.Scenarios.Length; i++)
            {
                if (seen.Add(ScriptedAnimCatalog.Scenarios[i])) list.Add(ScriptedAnimCatalog.Scenarios[i]);
            }
            for (int i = 0; i < ExtraNpcScenarios.Length; i++)
            {
                if (seen.Add(ExtraNpcScenarios[i])) list.Add(ExtraNpcScenarios[i]);
            }
            return list.ToArray();
        }

        private static ScriptedAnimGroup[] BuildAllAnimGroups()
        {
            var list = new List<ScriptedAnimGroup>(ScriptedAnimCatalog.Groups.Length + ExtraNpcAnimGroups.Length);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ScriptedAnimCatalog.Groups.Length; i++)
            {
                if (seen.Add(ScriptedAnimCatalog.Groups[i].Dict)) list.Add(ScriptedAnimCatalog.Groups[i]);
            }
            for (int i = 0; i < ExtraNpcAnimGroups.Length; i++)
            {
                if (seen.Add(ExtraNpcAnimGroups[i].Dict)) list.Add(ExtraNpcAnimGroups[i]);
            }
            return list.ToArray();
        }

        public static bool IsPacket(string dict)
            => string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase);

        public static string EncodeRelayPayload(in NpcAnimState state)
        {
            switch (state.Kind)
            {
                case NpcAnimKind.Scenario:
                    return string.Format(CultureInfo.InvariantCulture, "{0}|S,{1},{2}", PacketDict, state.PedSyncId, state.IndexA);
                case NpcAnimKind.ScriptedAnim:
                    return string.Format(CultureInfo.InvariantCulture, "{0}|A,{1},{2},{3}", PacketDict, state.PedSyncId, state.IndexA, state.IndexB);
                case NpcAnimKind.Behavior:
                    return string.Format(CultureInfo.InvariantCulture, "{0}|B,{1},{2}", PacketDict, state.PedSyncId, state.IndexA);
                case NpcAnimKind.VehicleSeat:
                    return string.Format(CultureInfo.InvariantCulture, "{0}|V,{1},{2},{3}", PacketDict, state.PedSyncId, state.IndexA, state.IndexB);
                case NpcAnimKind.StoryAnim:
                    return string.Format(CultureInfo.InvariantCulture, "{0}|D,{1},{2},{3},{4}", PacketDict, state.PedSyncId, state.IndexA, state.IndexB, state.PhasePct);
                default:
                    return string.Format(CultureInfo.InvariantCulture, "{0}|0,{1}", PacketDict, state.PedSyncId);
            }
        }

        public static bool TryDecode(string dict, string clip, out NpcAnimState state)
        {
            state = default;
            if (!IsPacket(dict) || string.IsNullOrEmpty(clip)) return false;

            string[] parts = clip.Split(',');
            if (parts.Length < 2 || parts.Length > 5) return false;
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pedSyncId) || pedSyncId == 0)
                return false;

            string tag = parts[0];
            if (tag == "0" && parts.Length == 2)
            {
                state = NpcAnimState.Clear(pedSyncId);
                return true;
            }
            if (tag == "S" && parts.Length == 3 &&
                int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int scenIdx) &&
                scenIdx >= 0 && scenIdx < AllScenarios.Length)
            {
                state = NpcAnimState.Scenario(pedSyncId, scenIdx);
                return true;
            }
            if (tag == "A" && parts.Length == 4 &&
                int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int gIdx) &&
                int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cIdx) &&
                gIdx >= 0 && gIdx < AllAnimGroups.Length &&
                cIdx >= 0 && cIdx < AllAnimGroups[gIdx].Clips.Length)
            {
                state = NpcAnimState.Scripted(pedSyncId, gIdx, cIdx);
                return true;
            }
            if (tag == "D" && parts.Length == 5 &&
                int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int dIdx) &&
                int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int dcIdx) &&
                int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int phasePct) &&
                StoryAnimIndex.TryGet(dIdx, dcIdx, out _, out _))
            {
                state = NpcAnimState.Story(pedSyncId, dIdx, dcIdx, phasePct);
                return true;
            }
            if (tag == "B" && parts.Length == 3 &&
                int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int behCode) &&
                (behCode == (int)NpcBehaviorCode.Cower || behCode == (int)NpcBehaviorCode.Stealth))
            {
                state = NpcAnimState.Behavior(pedSyncId, (NpcBehaviorCode)behCode);
                return true;
            }
            if (tag == "V" && parts.Length == 4 &&
                int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int vehSyncId) &&
                vehSyncId != 0 &&
                int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seatIdx) &&
                seatIdx >= -1 && seatIdx <= 14)
            {
                state = NpcAnimState.Seat(pedSyncId, vehSyncId, seatIdx);
                return true;
            }
            return false;
        }
    }
}
