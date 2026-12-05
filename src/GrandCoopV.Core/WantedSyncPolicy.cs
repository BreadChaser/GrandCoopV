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
        /// <summary>
        /// Single-player ambient/mission trigger and restricted-area scripts that must be
        /// terminated on Partner clients so Partner's freeroam save never starts local
        /// missions or unilaterally slaps both players with restricted-area stars when Host
        /// has mission clearance or property access (e.g., LSIA hangar, Fort Zancudo, Prison).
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
            "family_scene_f",
            "family_scene_t",
            "controller_taxi",
            "controller_towing",
            "controller_trafficking",
            "restrictedareas",
            "re_lossantosintl",
            "re_armybase",
            "re_prison"
        };

        /// <summary>
        /// Persistent Story Mode controller scripts that must be restarted whenever a player
        /// transitions from Partner -> Host (or disconnects from Partner mode), otherwise
        /// Story Mode mission markers remain dead until the save is reloaded.
        /// </summary>
        public static readonly RestorableSpScript[] HostRestorableSpScripts = new RestorableSpScript[]
        {
            new RestorableSpScript("mission_triggerer_a", 3100),
            new RestorableSpScript("mission_triggerer_b", 3100),
            new RestorableSpScript("mission_triggerer_c", 3100),
            new RestorableSpScript("mission_triggerer_d", 3100),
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
