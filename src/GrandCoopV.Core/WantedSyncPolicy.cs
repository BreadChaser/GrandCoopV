using System;

namespace GrandCoopV.Core
{
    public readonly struct RestorableSpScript
    {
        public string Name { get; }
        public int Hash { get; }
        public int StackSize { get; }

        public RestorableSpScript(string name, int stackSize)
        {
            Name = name ?? "";
            Hash = unchecked((int)WeaponAttachmentCatalog.ComputeJoaat(Name));
            StackSize = stackSize;
        }
    }

    /// <summary>
    /// Pure rules for Partner SP script suppression (including restricted-area wanted scripts)
    /// and co-op wanted-level escalation guards between Partner and Host.
    /// </summary>
    public static class WantedSyncPolicy
    {
        public static readonly string[] MissionTriggererScripts = new string[]
        {
            "mission_triggerer_a",
            "mission_triggerer_b",
            "mission_triggerer_c",
            "mission_triggerer_d"
        };

        /// <summary>
        /// Single-player ambient/mission trigger and restricted-area scripts that must be
        /// terminated on Partner clients so Partner's freeroam save never starts local
        /// missions, spawns duplicate safehouse family NPCs (e.g. Ron clones from family_scene_t0),
        /// or unilaterally slaps both players with restricted-area stars when Host has clearance.
        /// </summary>
        public static readonly string[] PartnerSuppressedSpScripts = new string[]
        {
            "mission_triggerer_a",
            "mission_triggerer_b",
            "mission_triggerer_c",
            "mission_triggerer_d",
            "randomchar_controller",
            "re_controller",
            "respawn_controller",
            "vehicle_gen_controller",
            "family_scene_m",
            "family_scene_f0",
            "family_scene_f1",
            "family_scene_t0",
            "family_scene_t1",
            "controller_taxi",
            "controller_towing",
            "controller_trafficking",
            "restrictedareas",
            "re_lossantosintl",
            "re_armybase",
            "re_prison"
        };

        /// <summary>
        /// Persistent Story Mode background controllers to restart when switching Partner -> Host.
        /// Note: mission_triggerer_a..d are intentionally NOT started here because GTA V's main.c
        /// runs exactly one active-act triggerer at stack size 5050 automatically; starting all four
        /// simultaneously corrupts shared mission-trigger globals.
        /// </summary>
        public static readonly RestorableSpScript[] HostRestorableSpScripts = new RestorableSpScript[]
        {
            new RestorableSpScript("randomchar_controller", 1424),
            new RestorableSpScript("re_controller", 1424),
            new RestorableSpScript("respawn_controller", 1424),
            new RestorableSpScript("vehicle_gen_controller", 1424),
            new RestorableSpScript("restrictedareas", 1424),
            new RestorableSpScript("controller_taxi", 1424),
            new RestorableSpScript("controller_towing", 1424),
            new RestorableSpScript("controller_trafficking", 1424)
        };

        public const int FallbackSpScriptStackSize = 1424;

        /// <summary>
        /// GTA V FORCE_CLEANUP_FLAG_SP_TO_MP (bit 1 = 2). Matches HAS_FORCE_CLEANUP_OCCURRED(115)
        /// in mission_triggerer_{a..d} with cause 2 != 1, causing GTA's own cleanup routine to clear
        /// Global_98596 bit 0, active candidate IDs, blips, and SET_THIS_IS_A_TRIGGER_SCRIPT(false)
        /// before exiting. Hard-killing mission_triggerer_* with TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME
        /// skips cleanup and permanently wedges Story mission triggers until a save is reloaded.
        /// </summary>
        public const int SpToMpForceCleanupFlag = 2;

        /// <summary>
        /// Grace window after entering Partner mode before suppressing mission_triggerer_{a..d},
        /// so a Host who reconnects briefly and reclaims Host never even disturbs Story triggers.
        /// </summary>
        public const double PartnerMissionTriggerGraceSeconds = 8.0;

        public static bool RequiresGracefulForceCleanup(string scriptName)
        {
            if (string.IsNullOrEmpty(scriptName)) return false;
            for (int i = 0; i < MissionTriggererScripts.Length; i++)
            {
                if (string.Equals(MissionTriggererScripts[i], scriptName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static bool ShouldSuppressMissionTriggerersNow(double secondsInPartnerRole)
        {
            return secondsInPartnerRole >= PartnerMissionTriggerGraceSeconds;
        }

        /// <summary>
        /// GTA V's main.c runs exactly one mission_triggerer_{a..d} for the current Story Act.
        /// If more than one is active (e.g. from an older build), gracefully cleaning up all four
        /// once in freeroam lets main.c cleanly relaunch only the single right triggerer on the next frame.
        /// </summary>
        public static bool ShouldResetMissionTriggerers(int activeTriggererThreadCount)
        {
            return activeTriggererThreadCount > 1;
        }

        public const double BuddyWantedCooldownSeconds = 2.0;

        public static bool ShouldPartnerReportWantedToHost(
            int partnerWanted,
            int hostWanted,
            int lastAppliedHostWanted,
            int clampedMaxWanted,
            bool inCutsceneOrRegroup,
            bool clearSuppressActive,
            double secondsSinceLastSend,
            out int reportWanted)
        {
            reportWanted = 0;
            if (inCutsceneOrRegroup || clearSuppressActive || clampedMaxWanted <= 0)
                return false;
            if (partnerWanted <= hostWanted || hostWanted != lastAppliedHostWanted)
                return false;

            int clamped = Math.Min(partnerWanted, clampedMaxWanted);
            if (clamped <= hostWanted || secondsSinceLastSend < BuddyWantedCooldownSeconds)
                return false;

            reportWanted = clamped;
            return true;
        }

        public static bool ShouldHostAcceptBuddyWanted(
            int buddyWanted,
            int hostCurrentWanted,
            int hostMaxWanted,
            bool hostInCutscene,
            bool clearSuppressActive,
            out int targetWanted)
        {
            targetWanted = hostCurrentWanted;
            if (hostInCutscene || clearSuppressActive || hostMaxWanted <= 0)
                return false;

            int clamped = Math.Max(0, Math.Min(buddyWanted, hostMaxWanted));
            if (clamped <= hostCurrentWanted)
                return false;

            targetWanted = clamped;
            return true;
        }
    }
}
