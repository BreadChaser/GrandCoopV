using System;
using System.Collections.Generic;

namespace GrandCoopV.Core
{
    public enum EnemyFaction
    {
        None = 0,
        NorthYanktonPolice = 1,
        PoliceSwat = 2,
        Military = 3,
        Merryweather = 4,
        Ballas = 5,
        Vagos = 6,
        LostMC = 7,
        ONeil = 8,
        Triads = 9,
        Cartel = 10,
        FibIaa = 11,
        Security = 12,
        Aztecas = 13,
        Wildlife = 14
    }

    public enum DirectorScalingMode
    {
        None = 0,
        Light = 1,
        Standard = 2,
        Heavy = 3,
        AerialEscort = 4,
        WildlifeHunt = 5,
        BonusStash = 6,
        HybridEscort = 7
    }

    public sealed class PartnerMissionSpec
    {
        public string ScriptName { get; }
        public int ScriptHash { get; }
        public string MissionName { get; }
        public string PartnerRole { get; }
        public string PartnerBrief { get; }
        public EnemyFaction Faction { get; }
        public DirectorScalingMode ScalingMode { get; }
        public int PreferredWingmanVehicleHash { get; }
        public bool AllowsHostagePartnerKill { get; }
        public bool RequiresCombatToScale { get; }
        public string StashObjectiveLabel { get; }
        public int StashTargetCount { get; }

        public PartnerMissionSpec(
            string scriptName,
            string missionName,
            string partnerRole,
            string partnerBrief,
            EnemyFaction faction,
            DirectorScalingMode scalingMode,
            int preferredWingmanVehicleHash = 0,
            bool allowsHostagePartnerKill = false,
            bool requiresCombatToScale = true,
            string stashObjectiveLabel = "",
            int stashTargetCount = 0)
        {
            ScriptName = scriptName ?? "";
            ScriptHash = unchecked((int)WeaponAttachmentCatalog.ComputeJoaat(ScriptName));
            MissionName = missionName ?? "";
            PartnerRole = partnerRole ?? "";
            PartnerBrief = partnerBrief ?? "";
            Faction = faction;
            ScalingMode = scalingMode;
            PreferredWingmanVehicleHash = preferredWingmanVehicleHash;
            AllowsHostagePartnerKill = allowsHostagePartnerKill;
            RequiresCombatToScale = requiresCombatToScale;
            StashObjectiveLabel = stashObjectiveLabel ?? "";
            StashTargetCount = stashTargetCount;
        }
    }

    public sealed class FactionLoadout
    {
        public string DisplayName { get; }
        public int[] PedModelHashes { get; }
        public int[] WeaponHashes { get; }
        public int DriveByWeaponHash { get; }
        public int PursuitVehicleHash { get; }
        public int EscortAircraftHash { get; }
        public int PatrolBoatHash { get; }

        public FactionLoadout(
            string displayName,
            int[] pedModelHashes,
            int[] weaponHashes,
            int driveByWeaponHash,
            int pursuitVehicleHash,
            int escortAircraftHash,
            int patrolBoatHash = PartnerMissionCatalog.VehDinghy)
        {
            DisplayName = displayName ?? "Enemy";
            PedModelHashes = pedModelHashes;
            WeaponHashes = weaponHashes;
            DriveByWeaponHash = driveByWeaponHash;
            PursuitVehicleHash = pursuitVehicleHash;
            EscortAircraftHash = escortAircraftHash;
            PatrolBoatHash = patrolBoatHash;
        }
    }

    /// <summary>
    /// Authoritative Story Mode mission catalog mapping all 69 GTA V Story missions to
    /// Partner co-op roles, faction-accurate enemy scaling, solo-section support jobs, and
    /// mission-matched F8 Wingman vehicles.
    /// </summary>
    public static class PartnerMissionCatalog
    {
        public const string PacketDict = "MROLE";
        public const string ClearClip = "clear";
        public const string PursuitAlertPrefix = "pursuit:";
        public const string HuntAlertPrefix = "hunt:";
        public const string BoatAlertPrefix = "boat:";
        public const string StashStatePrefix = "stash:";
        public const string PayBonusPrefix = "pay:";
        public const string ProgressPrefix = "prog:";

        public static string EncodeProgressPacket(int completed, int target, string unitTag)
        {
            string tag = string.IsNullOrWhiteSpace(unitTag) ? "KILLS" : unitTag.Trim().ToUpperInvariant();
            if (tag.Length > 10) tag = tag.Substring(0, 10);
            return PacketDict + "|" + ProgressPrefix + completed + "/" + target + ":" + tag;
        }

        public static bool TryDecodeProgressPacket(string dict, string clip, out int completed, out int target, out string unitTag)
        {
            completed = 0;
            target = 0;
            unitTag = "";
            if (!string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(clip))
                return false;
            string trimmed = clip.Trim();
            if (!trimmed.StartsWith(ProgressPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            string body = trimmed.Substring(ProgressPrefix.Length);
            int colon = body.IndexOf(':');
            if (colon <= 0) return false;
            string[] frac = body.Substring(0, colon).Split('/');
            if (frac.Length != 2 || !int.TryParse(frac[0], out completed) || !int.TryParse(frac[1], out target))
                return false;
            unitTag = body.Substring(colon + 1).Trim().ToUpperInvariant();
            return target > 0;
        }

        public static string EncodePursuitAlertPacket(EnemyFaction faction)
        {
            return PacketDict + "|" + PursuitAlertPrefix + ((int)faction).ToString();
        }

        public static string EncodeBoatAlertPacket(EnemyFaction faction)
        {
            return PacketDict + "|" + BoatAlertPrefix + ((int)faction).ToString();
        }

        public static string EncodeHuntAlertPacket(string animalTag = "elk")
        {
            string tag = string.IsNullOrWhiteSpace(animalTag) ? "elk" : animalTag.Trim().ToLowerInvariant();
            return PacketDict + "|" + HuntAlertPrefix + tag;
        }

        public static string EncodeStashStatePacket(int completed, int total, int x, int y, int z)
        {
            return PacketDict + "|" + StashStatePrefix + completed + "/" + total + ":" + x + ":" + y + ":" + z;
        }

        public static string EncodeStashClearPacket(int completed, int total)
        {
            return PacketDict + "|" + StashStatePrefix + completed + "/" + total + ":done";
        }

        public static string EncodePayBonusPacket(int amount, string reasonTag)
        {
            string tag = string.IsNullOrWhiteSpace(reasonTag) ? "job" : reasonTag.Trim().ToLowerInvariant();
            if (tag.Length > 18) tag = tag.Substring(0, 18);
            return PacketDict + "|" + PayBonusPrefix + amount + ":" + tag;
        }

        public static bool TryDecodeHuntAlertPacket(string dict, string clip)
        {
            return TryDecodeHuntAlertPacket(dict, clip, out _);
        }

        public static bool TryDecodeHuntAlertPacket(string dict, string clip, out string animalTag)
        {
            animalTag = "elk";
            if (!string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(clip))
                return false;
            string trimmed = clip.Trim();
            if (!trimmed.StartsWith(HuntAlertPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            string suffix = trimmed.Substring(HuntAlertPrefix.Length).Trim();
            if (!string.IsNullOrEmpty(suffix)) animalTag = suffix.ToLowerInvariant();
            return true;
        }

        public static bool TryDecodeBoatAlertPacket(string dict, string clip, out EnemyFaction faction)
        {
            faction = EnemyFaction.None;
            if (!string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(clip))
                return false;
            string trimmed = clip.Trim();
            if (!trimmed.StartsWith(BoatAlertPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            if (int.TryParse(trimmed.Substring(BoatAlertPrefix.Length), out int val) &&
                Enum.IsDefined(typeof(EnemyFaction), val))
            {
                faction = (EnemyFaction)val;
                return faction != EnemyFaction.None;
            }
            return false;
        }

        public static bool TryDecodeStashStatePacket(
            string dict,
            string clip,
            out int completed,
            out int total,
            out bool hasCoord,
            out int x,
            out int y,
            out int z)
        {
            completed = 0;
            total = 0;
            hasCoord = false;
            x = 0;
            y = 0;
            z = 0;
            if (!string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(clip))
                return false;
            string trimmed = clip.Trim();
            if (!trimmed.StartsWith(StashStatePrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            string body = trimmed.Substring(StashStatePrefix.Length);
            string[] parts = body.Split(':');
            if (parts.Length < 2) return false;
            string[] frac = parts[0].Split('/');
            if (frac.Length != 2 || !int.TryParse(frac[0], out completed) || !int.TryParse(frac[1], out total))
                return false;
            if (parts.Length == 2 && string.Equals(parts[1], "done", StringComparison.OrdinalIgnoreCase))
            {
                hasCoord = false;
                return true;
            }
            if (parts.Length == 4 &&
                int.TryParse(parts[1], out x) &&
                int.TryParse(parts[2], out y) &&
                int.TryParse(parts[3], out z))
            {
                hasCoord = true;
                return true;
            }
            return false;
        }

        public static bool TryDecodePayBonusPacket(string dict, string clip, out int amount, out string reasonTag)
        {
            amount = 0;
            reasonTag = "";
            if (!string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(clip))
                return false;
            string trimmed = clip.Trim();
            if (!trimmed.StartsWith(PayBonusPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            string body = trimmed.Substring(PayBonusPrefix.Length);
            int sep = body.IndexOf(':');
            if (sep <= 0) return false;
            if (!int.TryParse(body.Substring(0, sep), out amount) || amount <= 0) return false;
            reasonTag = body.Substring(sep + 1).Trim().ToLowerInvariant();
            return true;
        }

        public static bool TryDecodePursuitAlertPacket(string dict, string clip, out EnemyFaction faction)
        {
            faction = EnemyFaction.None;
            if (!string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(clip))
                return false;
            string trimmed = clip.Trim();
            if (!trimmed.StartsWith(PursuitAlertPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            if (int.TryParse(trimmed.Substring(PursuitAlertPrefix.Length), out int val) &&
                Enum.IsDefined(typeof(EnemyFaction), val))
            {
                faction = (EnemyFaction)val;
                return faction != EnemyFaction.None;
            }
            return false;
        }

        public static string GetWingmanVehicleShortName(int vehHash)
        {
            switch (vehHash)
            {
                case VehBuzzard: return "Armed Buzzard";
                case VehBuzzard2: return "Buzzard";
                case VehLazer: return "Lazer";
                case VehSanchez: return "Sanchez";
                case VehSeashark: return "Seashark";
                case VehDinghy: return "Dinghy";
                case VehForklift: return "Forklift";
                case VehBuffalo2: return "Buffalo";
                case VehSultan: return "Sultan";
                case VehBati: return "Bati";
                case VehMesa3: return "Mesa";
                default: return "Ride";
            }
        }

        // Vanilla GTA V Story Mode vehicle, ped, and prop hashes for mission-matched Partner jobs
        public const int VehBuzzard = 0x2F03547B;    // buzzard (armed rockets/miniguns)
        public const int VehBuzzard2 = 0x2C75F0DD;   // buzzard2 (unarmed scout)
        public const int VehLazer = unchecked((int)0xB39B0AE6); // lazer (fighter escort)
        public const int VehSanchez = 0x2EF89E46;    // sanchez
        public const int VehSeashark = unchecked((int)0xC2974024); // seashark
        public const int VehDinghy = 0x3D961290;     // dinghy
        public const int VehPredator = unchecked((int)0xE2E7D4AB); // predator (police patrol boat)
        public const int VehForklift = 0x58E49664;   // forklift
        public const int VehBuffalo2 = 0x2BEC3CBE;   // buffalo2
        public const int VehSultan = 0x39DA2754;     // sultan
        public const int VehBati = unchecked((int)0xF9300CC5); // bati
        public const int VehMesa3 = unchecked((int)0x84F42E51); // mesa3 (Merryweather)
        public const int PropSecurityCase = unchecked((int)0xB58259BD); // prop_security_case_01
        public const int PedDeer = unchecked((int)0xD86B5A95); // a_c_deer
        public const int PedCoyote = 0x644AC75E;     // a_c_coyote

        private static readonly PartnerMissionSpec[] Specs = new PartnerMissionSpec[]
        {
            // Act 1: Prologue & Los Santos intro
            new PartnerMissionSpec("prologue1", "Prologue", "Hostage Rescue & Point Man",
                "Cover the vault exit; when Michael is grabbed, shoot the guard yourself to save him!",
                EnemyFaction.NorthYanktonPolice, DirectorScalingMode.Light, 0, allowsHostagePartnerKill: true),
            new PartnerMissionSpec("armenian1", "Franklin and Lamar", "Wingman Driver",
                "Race alongside Franklin & Lamar and help shake LSPD.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("armenian2", "Repossession", "Alley Flanker",
                "Flank the Vagos ambush and cover the repo bike escape.",
                EnemyFaction.Vagos, DirectorScalingMode.Light, VehBati),
            new PartnerMissionSpec("armenian3", "Complications", "Perimeter Lookout",
                "Keep watch outside Michael's house and back Franklin up at Simeon's.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("franklin0", "Chop", "Railyard Flanker",
                "Cut off D's escape across the railyard and watch Franklin's back.",
                EnemyFaction.Ballas, DirectorScalingMode.Light),
            new PartnerMissionSpec("family1", "Father/Son", "Highway Intercept",
                "Pull alongside the yacht trailer on the freeway to screen traffic.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("family2", "Daddy's Little Girl", "Water Escort",
                "Grab a Seashark (F8) and escort Jimmy & Michael back to the beach.",
                EnemyFaction.None, DirectorScalingMode.None, VehSeashark),
            new PartnerMissionSpec("family3", "Marriage Counseling", "Chase Support",
                "Defend the pickup from Madrazo's cartel pursuers.",
                EnemyFaction.Cartel, DirectorScalingMode.Light),
            new PartnerMissionSpec("lester1", "Friend Request", "Tech Lookout",
                "Watch the Lifeinvader lobby and hold the getaway car outside.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("family4", "Fame or Shame", "Pursuit Wingman",
                "Box in Lazlow's Dilettante through the LS River storm drains.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),

            // Jewel Store Job
            new PartnerMissionSpec("jewelry_setup1", "Casing the Jewel Store", "Getaway Recon",
                "Scout the alleyways and escape route while Michael cases Vangelico.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("jewelry_prep1a", "Carbine Rifles", "Convoy Ambush",
                "Hit the LSPD tactical van escort and cover the rifle transfer.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light),
            new PartnerMissionSpec("jewelry_prep1b", "Bugstars Equipment", "Warehouse Overwatch",
                "Cover the dock entrance while the Bugstars van is boosted.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("jewelry_prep2a", "BZ Gas Grenades", "Highway Interception",
                "Slow down the Humane Labs van and clear security pursuit.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("jewelry_heist", "The Jewel Store Job", "Tunnel Escape Wingman",
                "Clear LSPD roadblocks and ride wingman through the storm tunnels (F8: Sanchez).",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Standard, VehSanchez),

            // Act 2: Trevor in Blaine County
            new PartnerMissionSpec("trevor1", "Mr. Philips", "Trailer Park Assault",
                "Flank the Lost MC bikers at Stab City and cover Trevor's push.",
                EnemyFaction.LostMC, DirectorScalingMode.Standard),
            new PartnerMissionSpec("chinese1", "Trevor Philips Industries", "Meth Lab Defense",
                "Hold the balcony and stairs against Azteca reinforcements.",
                EnemyFaction.Aztecas, DirectorScalingMode.Standard),
            new PartnerMissionSpec("trevor2", "Nervous Ron", "Airfield Sniper & Escort",
                "Clear Lost MC airfield defenders and escort Trevor's Cuban 800 (F8: Armed Buzzard).",
                EnemyFaction.LostMC, DirectorScalingMode.Standard, VehBuzzard),
            new PartnerMissionSpec("chinese2", "Crystal Maze", "Farmhouse Flanker",
                "Push the O'Neil ranch flank and stop reinforcements before the burn.",
                EnemyFaction.ONeil, DirectorScalingMode.Standard),
            new PartnerMissionSpec("trevor3", "Friends Reunited", "Camp Demolition",
                "Cover Trevor while planting sticky bombs across the Lost MC camp.",
                EnemyFaction.LostMC, DirectorScalingMode.Standard),

            // Reuniting in Los Santos & FIB Early Ops
            new PartnerMissionSpec("fbi1", "Dead Man Walking", "Morgue Extraction",
                "Fight off FIB agents outside the morgue and stage the getaway car.",
                EnemyFaction.FibIaa, DirectorScalingMode.Standard),
            new PartnerMissionSpec("family5", "Did Somebody Say Yoga?", "Yoga & Skyfall Wingman",
                "Join the yoga session (E) and glide beside Michael during the skyfall trip!",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("fbi2", "Three's Company", "Chopper Gunner & Overwatch",
                "Engage IAA choppers & window gunners while Michael extracts Mr. K (F8: Buzzard).",
                EnemyFaction.FibIaa, DirectorScalingMode.Standard, VehBuzzard),
            new PartnerMissionSpec("franklin1", "Hood Safari", "Grove Street Backup",
                "Break through the Ballas ambush and clear the canal escape (F8: Seashark).",
                EnemyFaction.Ballas, DirectorScalingMode.Standard, VehSeashark),
            new PartnerMissionSpec("fbi3", "By the Book", "Chumash Villa Overwatch",
                "Clear Merryweather/bodyguard lookouts near the villa while Michael lines up the shot.",
                EnemyFaction.Security, DirectorScalingMode.Light),

            // Merryweather Heist & Docks
            new PartnerMissionSpec("docks_setup", "Scouting the Port", "Dock Perimeter Security",
                "Patrol the pier & fend off hostile dock security while Trevor runs the crane (F8: Forklift).",
                EnemyFaction.Merryweather, DirectorScalingMode.Light, VehForklift, requiresCombatToScale: false),
            new PartnerMissionSpec("docks_prep1", "Minisub", "Harbor Cover",
                "Clear Merryweather dock guards while the submersible is hoisted.",
                EnemyFaction.Merryweather, DirectorScalingMode.Light, VehDinghy),
            new PartnerMissionSpec("docks_prep2b", "Cargobob", "Fort Zancudo Air Support",
                "Suppress base guards & pursuit choppers during the Cargobob steal (F8: Armed Buzzard).",
                EnemyFaction.Military, DirectorScalingMode.Standard, VehBuzzard),
            new PartnerMissionSpec("docks_heista", "The Merryweather Heist (Freighter)", "Freighter Assault",
                "Clear deck mercs and cover the bomb run across the cargo ship.",
                EnemyFaction.Merryweather, DirectorScalingMode.Heavy, VehDinghy),
            new PartnerMissionSpec("docks_heistb", "The Merryweather Heist (Offshore)", "Offshore Air Escort",
                "Shoot down Merryweather Buzzards & gunboats defending the sub (F8: Armed Buzzard).",
                EnemyFaction.Merryweather, DirectorScalingMode.AerialEscort, VehBuzzard),

            // Blitz Play & Devin Weston
            new PartnerMissionSpec("fbi4_prep1", "Trash Truck", "Convoy Distraction",
                "Clear resistance and escort the Trashmaster to the drop.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("fbi4_prep2", "Boiler Suits", "Gear Runner",
                "Ride along and handle any heat during prep pickups.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("fbi4_prep3", "Masks", "Gear Runner",
                "Ride along and grab masks at Vespucci Beach.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("fbi4_prep4", "Tow Truck", "Yard Cover",
                "Clear the salvage yard and escort the tow truck.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("fbi4_prep5", "Getaway Vehicle", "Scout Driver",
                "Escort the stashed getaway vehicle into position.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("fbi4_intro", "Blitz Play Intro", "Staging Crew",
                "Move to the Cypress Flats staging point.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("fbi4", "Blitz Play", "Heavy Perimeter Defense",
                "Hold off LSPD & NOOSE waves flanking the armored van ambush.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Heavy),
            new PartnerMissionSpec("carsteal1", "I Fought the Law...", "High-Speed Wingman",
                "Draft alongside the street racers and box them in.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("carsteal2", "Eye in the Sky", "Ground Pursuit",
                "Intercept the stolen Z-Type on the streets while Trevor scans from above.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("carsteal3", "Deep Inside", "Studio Getaway",
                "Clear studio security and block pursuit cars behind the JB 700.",
                EnemyFaction.Security, DirectorScalingMode.Light),

            // Exile, Paleto Score & Big Mid-Game Setpieces
            new PartnerMissionSpec("martin1", "Caida Libre", "Dirtbike Intercept",
                "Ride alongside Trevor (F8: Sanchez) and clear cartel blockers chasing the crash site.",
                EnemyFaction.Cartel, DirectorScalingMode.Standard, VehSanchez),
            new PartnerMissionSpec("exile1", "Minor Turbulence", "Aerial Fighter Escort",
                "Press F8 for an armed escort jet/heli and shoot down Merryweather interceptors guarding the Cargo Plane!",
                EnemyFaction.Merryweather, DirectorScalingMode.AerialEscort, VehBuzzard, requiresCombatToScale: false),
            new PartnerMissionSpec("rural_bank_setup", "Paleto Score Setup", "Town Recon",
                "Watch the sheriff response and escort the crew back to the meth lab.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light),
            new PartnerMissionSpec("exile2", "Predator", "Forest Overwatch & Air Escort",
                "Hunt O'Neil ambushers in the woods or fly escort (F8: Armed Buzzard; leave Chop's seat free!).",
                EnemyFaction.ONeil, DirectorScalingMode.Standard, VehBuzzard),
            new PartnerMissionSpec("rural_bank_prep1", "Military Hardware", "Convoy Ambush",
                "Intercept Fort Zancudo Crusader escorts & military flankers while the armor truck is hijacked (F8: Mesa).",
                EnemyFaction.Military, DirectorScalingMode.Standard, VehMesa3, requiresCombatToScale: false),
            new PartnerMissionSpec("rural_bank_heist", "The Paleto Score", "Heavy Juggernaut Support",
                "Hold the flanks against Paleto PD, NOOSE, and National Guard Crusader waves (F8: Mesa).",
                EnemyFaction.Military, DirectorScalingMode.Heavy, VehMesa3),
            new PartnerMissionSpec("exile3", "Derailed", "Rail & River Escort",
                "Ride escort (F8: Sanchez), fend off Merryweather gunboats on the river, and clear extraction choppers!",
                EnemyFaction.Merryweather, DirectorScalingMode.HybridEscort, VehSanchez, requiresCombatToScale: false),
            new PartnerMissionSpec("fbi5a", "Monkey Business", "Lab Breach & Air Extraction",
                "Push through Humane Labs mercs, clear river gunboats, and shoot down pursuing choppers (F8: Armed Buzzard).",
                EnemyFaction.Merryweather, DirectorScalingMode.HybridEscort, VehBuzzard),
            new PartnerMissionSpec("trevor4", "Hang Ten", "Club Cash Runner",
                "Collect 2 hidden Vanilla Unicorn cash stashes (yellow beacons) while Trevor handles Floyd's apartment!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "Club Cash Stash", stashTargetCount: 2),

            // Act 3: Solomon, North Yankton, Bureau Raid & Finale
            new PartnerMissionSpec("solomon1", "Mr. Richards", "Studio Enforcer",
                "Clear Rocco's goons on the lot and intercept chopper backup if airborne (F8: Buzzard).",
                EnemyFaction.Security, DirectorScalingMode.HybridEscort, VehBuzzard2),
            new PartnerMissionSpec("solomon2", "The Ballad of Rocco", "Pursuit Enforcer",
                "Fight off Rocco's cartel backup SUVs trying to box you in during the pursuit (F8: Buffalo).",
                EnemyFaction.Cartel, DirectorScalingMode.Light, VehBuffalo2, requiresCombatToScale: false),
            new PartnerMissionSpec("solomon3", "Legal Trouble", "Airport Pursuit",
                "Draw off LSPD cruisers chasing you and Molly on the run to LSIA (F8: Buffalo).",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light, VehBuffalo2, requiresCombatToScale: false),
            new PartnerMissionSpec("finale_heist1", "Surveying the Score", "Union Depository Recon",
                "Fly or drive through 3 glowing Recon Beacons around the Union Depository for $500 each + $1,000 bonus (F8: Buzzard)!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuzzard2, requiresCombatToScale: false,
                stashObjectiveLabel: "Recon Beacon", stashTargetCount: 3),
            new PartnerMissionSpec("michael1", "Bury the Hatchet", "Graveyard Defense",
                "Hold off Wei Cheng's Triad hitmen and Dubsta pursuit cars across North Yankton!",
                EnemyFaction.Triads, DirectorScalingMode.Standard, VehBuffalo2),
            new PartnerMissionSpec("carsteal4", "Pack Man", "Car Carrier Escort",
                "Intercept LSPD highway cruisers trying to ram you while escorting the car carrier (F8: Buffalo).",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Standard, VehBuffalo2, requiresCombatToScale: false),
            new PartnerMissionSpec("michael2", "Fresh Meat", "Slaughterhouse Assault",
                "Storm the meatpacking plant with Franklin, flank Triad gunmen, and clear Dubsta pursuit cars!",
                EnemyFaction.Triads, DirectorScalingMode.Heavy, VehBuffalo2),
            new PartnerMissionSpec("agency_heist1", "Cleaning Out the Bureau", "FIB Dead-Drop Runner",
                "Grab 3 FIB Dead-Drop Briefcases (yellow beacons) for $500 each while Michael silently tails the janitor!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "FIB Dead-Drop", stashTargetCount: 3),
            new PartnerMissionSpec("agency_heist2", "Architect's Plans", "Blueprint Cache Runner",
                "Collect 3 Construction Blueprint Caches outside the tower (yellow beacons) while Franklin infiltrates!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "Blueprint Cache", stashTargetCount: 3),
            new PartnerMissionSpec("agency_prep1", "Fire Truck", "Rescue Escort",
                "Draw off LSPD cruisers chasing the stolen Fire Truck back to the garment factory (F8: Buffalo).",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light, VehBuffalo2, requiresCombatToScale: false),
            new PartnerMissionSpec("agency_prep2", "Getaway Vehicle (Bureau)", "Staging Supply Runner",
                "Secure 2 Bureau Staging Supply Drops (yellow beacons) along the route for $500 each!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "Staging Drop", stashTargetCount: 2),
            new PartnerMissionSpec("agency_heist3a", "The Bureau Raid (Fire Crew)", "FIB Breach Support",
                "Fight through FIB tactical teams in the burning tower and intercept FIB SUVs on the escape!",
                EnemyFaction.FibIaa, DirectorScalingMode.Heavy, VehBuffalo2),
            new PartnerMissionSpec("agency_heist3b", "The Bureau Raid (Roof Entry)", "Rooftop Overwatch & Air Cover",
                "Clear FIB server-floor defenders, then shoot down pursuing FIB choppers during extraction (F8: Armed Buzzard).",
                EnemyFaction.FibIaa, DirectorScalingMode.HybridEscort, VehBuzzard),
            new PartnerMissionSpec("michael3", "The Wrap Up", "Courtyard Crossfire & Air Cover",
                "Hold Kortz Center against FIB/Merryweather waves and clear pursuit choppers & SUVs on exit (F8: Armed Buzzard).",
                EnemyFaction.FibIaa, DirectorScalingMode.HybridEscort, VehBuzzard),
            new PartnerMissionSpec("lamar1", "Lamar Down", "Sawmill Assault",
                "Flank the Ballas sawmill defenses and clear Buccaneer pursuit cars guarding Lamar's escape (F8: Sanchez).",
                EnemyFaction.Ballas, DirectorScalingMode.Heavy, VehSanchez),
            new PartnerMissionSpec("michael4", "Meltdown", "Mansion Defense",
                "Intercept Merryweather Mesa hit squads storming Michael's mansion (F8: Buffalo).",
                EnemyFaction.Merryweather, DirectorScalingMode.Heavy, VehBuffalo2),
            new PartnerMissionSpec("family6", "Reuniting the Family", "Family Fixer",
                "Grab 2 Vinewood Errand Drops (yellow beacons) for $500 each while Michael rounds up the family!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "Errand Drop", stashTargetCount: 2),

            // The Big Score & Endings
            new PartnerMissionSpec("finale_heist_prepa", "Stingers", "Precinct Cover",
                "Draw off LSPD cruisers around the precinct while grabbing the police van (F8: Buffalo).",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light, VehBuffalo2, requiresCombatToScale: false),
            new PartnerMissionSpec("finale_heist_prepb", "Gauntlet", "Gold-Haul Parts Runner",
                "Pick up 2 Custom Gold-Haul Parts Caches (yellow beacons) for $500 each while escorting the Gauntlet!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "Parts Cache", stashTargetCount: 2),
            new PartnerMissionSpec("finale_heist_prepc", "Driller", "Flatbed Escort",
                "Clear depot security & pursuit Grangers while escorting the Cutter flatbed (F8: Buffalo).",
                EnemyFaction.Security, DirectorScalingMode.Light, VehBuffalo2, requiresCombatToScale: false),
            new PartnerMissionSpec("finale_heist_prepd", "Sidetracked", "Train Yard Escort",
                "Clear railyard security flankers & pursuit trucks while hijacking the locomotive (F8: Sanchez).",
                EnemyFaction.Security, DirectorScalingMode.Light, VehSanchez, requiresCombatToScale: false),
            new PartnerMissionSpec("finale_heist2a", "The Big Score (Subtle)", "Gold Convoy Defense",
                "Fight off Merryweather ambushers, highway Mesa pursuit cars, and air support defending the gold (F8: Buffalo)!",
                EnemyFaction.Merryweather, DirectorScalingMode.HybridEscort, VehBuffalo2),
            new PartnerMissionSpec("finale_heist2b", "The Big Score (Obvious)", "Vault Breach & Air Escort",
                "Hold the street against NOOSE/Merryweather, then fly air escort against enemy choppers (F8: Armed Buzzard)!",
                EnemyFaction.Merryweather, DirectorScalingMode.HybridEscort, VehBuzzard),
            new PartnerMissionSpec("finale_a", "Something Sensible", "Pursuit Support",
                "Clear security pursuit cars trying to box Franklin in on the highway chase (F8: Buffalo).",
                EnemyFaction.Security, DirectorScalingMode.Light, VehBuffalo2, requiresCombatToScale: false),
            new PartnerMissionSpec("finale_b", "The Time's Come", "Power Plant Overwatch",
                "Clear security flankers & pursuit cars at the Palmer-Taylor power station (F8: Buffalo).",
                EnemyFaction.Security, DirectorScalingMode.Light, VehBuffalo2, requiresCombatToScale: false),
            new PartnerMissionSpec("finale_c1", "The Third Way (Foundry)", "Foundry Siege Defense",
                "Hold the foundry catwalks against heavy waves of FIB & Merryweather forces!",
                EnemyFaction.Merryweather, DirectorScalingMode.Heavy),
            new PartnerMissionSpec("finale_c2", "The Third Way (Hit List)", "Target Sweep Wingman",
                "Clear target guards, pursuit cars, and enemy choppers across Los Santos (F8: Armed Buzzard)!",
                EnemyFaction.Merryweather, DirectorScalingMode.HybridEscort, VehBuzzard),

            // Lester's Assassinations (all 5)
            new PartnerMissionSpec("assassin_valet", "The Hotel Assassination", "Hotel Lookout & Escape",
                "Watch the hotel exit and clear security pursuit after the hit.",
                EnemyFaction.Security, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("assassin_multi", "The Multi Target Assassination", "Hitman Wingman",
                "Chase down target escorts across Los Santos and cover Franklin.",
                EnemyFaction.Security, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("assassin_hooker", "The Vice Assassination", "Street Overwatch",
                "Hold the block and intercept security backup during the escape.",
                EnemyFaction.Security, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("assassin_bus", "The Bus Assassination", "Pursuit Blocker",
                "Trail the bus route and block pursuit cars after the hit.",
                EnemyFaction.Security, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("assassin_construction", "The Construction Assassination", "Tower Breach & Air Support",
                "Clear mob guards across Mile High Club and intercept rooftop choppers (F8: Armed Buzzard).",
                EnemyFaction.Cartel, DirectorScalingMode.Standard, VehBuzzard),

            // Trevor's Rampages (all 5)
            new PartnerMissionSpec("rampage1", "Rampage (Rednecks)", "Rampage Partner",
                "Tear through the redneck waves alongside Trevor!",
                EnemyFaction.ONeil, DirectorScalingMode.Standard),
            new PartnerMissionSpec("rampage2", "Rampage (Vagos)", "Rampage Partner",
                "Hold the Rancho block against Vagos waves with Trevor!",
                EnemyFaction.Vagos, DirectorScalingMode.Standard),
            new PartnerMissionSpec("rampage3", "Rampage (Ballas)", "Rampage Partner",
                "Fight off Ballas waves in Davis alongside Trevor!",
                EnemyFaction.Ballas, DirectorScalingMode.Standard),
            new PartnerMissionSpec("rampage4", "Rampage (Military)", "Rampage Partner",
                "Hold out against Fort Zancudo military waves with Trevor!",
                EnemyFaction.Military, DirectorScalingMode.Heavy),
            new PartnerMissionSpec("rampage5", "Rampage (Hipsters)", "Rampage Partner",
                "Clear Mirror Park hipster waves alongside Trevor!",
                EnemyFaction.Security, DirectorScalingMode.Standard),

            // Strangers & Freaks (all major chains)
            new PartnerMissionSpec("minute1", "The Civil Border Patrol", "Patrol Wingman",
                "Ride backup for Joe & Josef and help intercept suspects.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("minute2", "An American Welcome", "Patrol Wingman",
                "Escort the border patrol truck and watch the flanks.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("minute3", "Minute Man Blues", "Farm Takedown",
                "Help Trevor hunt down Joe & Josef at the farm.",
                EnemyFaction.ONeil, DirectorScalingMode.Light),
            new PartnerMissionSpec("tonya1", "Pulling Favors", "Tow Supply Runner",
                "Grab 2 Roadside Salvage Drops (yellow beacons) for $500 each while escorting Franklin's tow truck!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "Salvage Drop", stashTargetCount: 2),
            new PartnerMissionSpec("tonya2", "Pulling Another Favor", "Tow Supply Runner",
                "Grab 2 Roadside Salvage Drops (yellow beacons) for $500 each while watching the streets!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "Salvage Drop", stashTargetCount: 2),
            new PartnerMissionSpec("tonya3", "Pulling Favors Again", "Tow Supply Runner",
                "Grab 2 Roadside Salvage Drops (yellow beacons) for $500 each on the run back to the impound!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "Salvage Drop", stashTargetCount: 2),
            new PartnerMissionSpec("tonya4", "Still Pulling Favors", "Tow Supply Runner",
                "Grab 2 Roadside Salvage Drops (yellow beacons) for $500 each through downtown!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "Salvage Drop", stashTargetCount: 2),
            new PartnerMissionSpec("tonya5", "Pulling One Last Favor", "Railroad Rescue Escort",
                "Grab 2 Roadside Salvage Drops (yellow beacons) for $500 each while Franklin clears the tracks!",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehBuffalo2, requiresCombatToScale: false,
                stashObjectiveLabel: "Salvage Drop", stashTargetCount: 2),
            new PartnerMissionSpec("barry1", "Grass Roots (Michael)", "Alien Defense",
                "Watch Michael's back at Legion Square.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("barry2", "Grass Roots (Trevor)", "Clown Defense",
                "Help Trevor survive the clown ambush!",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("barry3", "Grass Roots (Franklin)", "Stash Scout",
                "Help Franklin locate Barry's weed stashes.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("barry3a", "Grass Roots (The Pickup)", "Stash Convoy Cover",
                "Cover the stash truck and shake any LSPD pursuit.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("barry3c", "Grass Roots (The Drag)", "Tow & Pursuit Cover",
                "Escort the towed stash car back to Barry's apartment.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("barry4", "Grass Roots (The Smoke-In)", "Rally Lookout",
                "Keep watch at City Hall.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("maude1", "Bail Bond", "Bounty Hunter Wingman",
                "Help box in the bail jumper — keep them alive for the bonus!",
                EnemyFaction.ONeil, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("hunting1", "Target Practice", "Co-op Coyote Hunter",
                "Track and bag your own roaming coyotes nearby (red blip) for a $350 hunting bonus!",
                EnemyFaction.Wildlife, DirectorScalingMode.WildlifeHunt, VehSanchez, requiresCombatToScale: false),
            new PartnerMissionSpec("hunting2", "Fair Game", "Co-op Elk Hunter",
                "Track and bag your own trophy elk in the woods (red blip) for a $350 hunting bonus!",
                EnemyFaction.Wildlife, DirectorScalingMode.WildlifeHunt, VehSanchez, requiresCombatToScale: false),
            new PartnerMissionSpec("fanatic1", "Exercising Demons (Michael)", "Pace Wingman",
                "Pace Michael through the race.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("fanatic2", "Exercising Demons (Franklin)", "Pace Wingman",
                "Pace Franklin through the triathlon.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("fanatic3", "Exercising Demons (Trevor)", "Cycle Escort",
                "Ride alongside Trevor on the bike race.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("paparazzo1", "Paparazzo", "Chase Driver",
                "Keep up with Beverly's target on the streets (F8: Bati).",
                EnemyFaction.None, DirectorScalingMode.None, VehBati),
            new PartnerMissionSpec("paparazzo2", "Paparazzo (The Sex Tape)", "Mansion Lookout",
                "Watch the garden perimeter and cover the getaway.",
                EnemyFaction.Security, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("paparazzo3", "Paparazzo (The Partnership)", "Street Scout",
                "Roll with Franklin on Beverly's leads.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("paparazzo3a", "Paparazzo (The Meltdown)", "High-Speed Chase",
                "Trail the celebrity chase through Vinewood.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("paparazzo3b", "Paparazzo (The Highness)", "Alley Lookout",
                "Cover the alley behind the deal and escort the exit.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("paparazzo4", "Paparazzo (Reality Check)", "Crew Backup",
                "Watch Franklin's back on the set.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("extreme1", "Risk Assessment", "Basejump Wingman",
                "Jump with Franklin & Dom and fly/ride to the drop zone (F8: Sanchez).",
                EnemyFaction.None, DirectorScalingMode.None, VehSanchez),
            new PartnerMissionSpec("extreme2", "Liquidity Risk", "ATV & Sky Wingman",
                "Ride alongside Dom & Franklin out of the cargo plane (F8: Sanchez).",
                EnemyFaction.None, DirectorScalingMode.None, VehSanchez),
            new PartnerMissionSpec("extreme3", "Targeted Risk", "Rooftop Jump Wingman",
                "Parachute down to the flatbed truck alongside Franklin.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuzzard2),
            new PartnerMissionSpec("extreme4", "Uncalculated Risk", "Dam Jump Wingman",
                "Follow Franklin off the Land Act Dam.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("hao1", "Shift Work", "Street Race Wingman",
                "Race alongside Franklin through South LS (F8: Buffalo).",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("nigel1", "Vinewood Souvenirs", "Celebrity Scout",
                "Help Trevor track down Nigel's celebrity targets.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("nigel1a", "Vinewood Souvenirs (Willy)", "Club Backup",
                "Back Trevor up inside Tequi-la-la.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("nigel1b", "Vinewood Souvenirs (Tyler)", "Poolside Lookout",
                "Watch the villa entrance and cover the escape.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("nigel1c", "Vinewood Souvenirs (Kerry)", "Pursuit Wingman",
                "Help corner the dog through Vinewood Hills.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("nigel1d", "Vinewood Souvenirs (Mark)", "Golf Course Flanker",
                "Cut off Mark Fostenburg on the golf course.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("nigel2", "Vinewood Souvenirs (Al Di Napoli)", "Hospital Pursuit",
                "Chase Al Di Napoli through downtown (F8: Buffalo).",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("nigel3", "Vinewood Souvenirs (The Last Act)", "Railroad Escort",
                "Escort Trevor to the tracks.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("josh1", "Extra Commission", "Sign Sweep Wingman",
                "Help Trevor smash Lenny Avery's real-estate signs.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("josh2", "Closing the Deal", "Motel Backup",
                "Back Trevor up at the motel.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("josh3", "Surreal Estate", "Arson Escape Cover",
                "Watch the street and shake the cops after the house goes up.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("josh4", "Breach of Contract", "Cops Escape Wingman",
                "Hold off LSPD while Trevor escapes Josh's trap!",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Standard, VehBuffalo2),
            new PartnerMissionSpec("omega1", "Far Out", "Desert Recon",
                "Explore Blaine County with Franklin.",
                EnemyFaction.None, DirectorScalingMode.None, VehSanchez),
            new PartnerMissionSpec("omega2", "The Final Frontier", "Spaceship Escort",
                "Roll with Franklin to Omega's garage.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("abigail1", "Death at Sea", "Salvage Scout",
                "Boat escort & collect 3 Coastal Salvage Drops (yellow beacons) while Michael dives (F8: Dinghy).",
                EnemyFaction.None, DirectorScalingMode.BonusStash, VehDinghy, requiresCombatToScale: false,
                stashObjectiveLabel: "Salvage Drop", stashTargetCount: 3),
            new PartnerMissionSpec("abigail2", "What Lies Beneath", "Dock Backup",
                "Back Michael up at the sonar docks.",
                EnemyFaction.None, DirectorScalingMode.None, VehDinghy),
            new PartnerMissionSpec("dreyfuss1", "A Starlet in Vinewood", "Suspect Intercept",
                "Cut off Peter Dreyfuss's getaway car.",
                EnemyFaction.Security, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("epsilon1", "Seeking the Truth", "Desert Lookout",
                "Keep watch in Raton Canyon.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("epsilon2", "Accepting the Truth", "Warehouse Lookout",
                "Watch the alley outside the Epsilon warehouse.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("epsilon3", "Assuming the Truth", "Car Delivery Escort",
                "Escort Michael's target cars to the Epsilon garage.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("epsilon4", "Chasing the Truth", "Desert Recon",
                "Scout the desert hills with Michael.",
                EnemyFaction.None, DirectorScalingMode.None, VehSanchez),
            new PartnerMissionSpec("epsilon5", "Bearing the Truth", "Robes Escort",
                "Roll with Michael.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("epsilon6", "Delivering the Truth", "Air Escort",
                "Fly wingman while Michael delivers the Velum (F8: Buzzard).",
                EnemyFaction.None, DirectorScalingMode.None, VehBuzzard2),
            new PartnerMissionSpec("epsilon7", "Exercising the Truth", "Desert Escort",
                "Escort Michael across the Grand Senora Desert.",
                EnemyFaction.None, DirectorScalingMode.None, VehSanchez),
            new PartnerMissionSpec("epsilon8", "Unknowing the Truth", "Convoy Ambush & Heist",
                "Fight Epsilon security and cover Michael's $2.1M escape!",
                EnemyFaction.Security, DirectorScalingMode.Standard, VehBuffalo2),
            new PartnerMissionSpec("mrsphilips1", "Mrs. Philips", "Trailer Backup",
                "Roll with Trevor.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("mrsphilips2", "Damaged Goods", "Van Escort",
                "Escort the Deludamol van back to Trevor's trailer.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2)
        };

        /// <summary>
        /// Universal fallback role activated whenever ANY uncataloged mission is running
        /// (heist preps, random encounters, custom missions) so Partner always gets a clear
        /// role banner, HUD job line, and combat/pursuit scaling when fighting starts.
        /// </summary>
        public static readonly PartnerMissionSpec GenericMissionSpec = new PartnerMissionSpec(
            "generic_mission",
            "Active Mission",
            "Co-op Wingman",
            "Support the Host, fight flanking enemies/pursuit cars, and press F8 for a ride.",
            EnemyFaction.Security,
            DirectorScalingMode.Light,
            VehBuffalo2);

        private static readonly Dictionary<string, PartnerMissionSpec> ByScriptName = BuildByName();

        private static Dictionary<string, PartnerMissionSpec> BuildByName()
        {
            var map = new Dictionary<string, PartnerMissionSpec>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Specs.Length; i++)
            {
                map[Specs[i].ScriptName] = Specs[i];
            }
            map[GenericMissionSpec.ScriptName] = GenericMissionSpec;
            return map;
        }

        public static PartnerMissionSpec[] AllSpecs => Specs;

        public static bool IsPacket(string dict)
            => string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase);

        public static string EncodeRolePacket(string scriptName)
            => PacketDict + "|" + (string.IsNullOrEmpty(scriptName) ? ClearClip : scriptName.Trim().ToLowerInvariant());

        public static bool TryDecodeRolePacket(string dict, string clip, out string scriptName)
        {
            scriptName = null;
            if (!IsPacket(dict) || string.IsNullOrWhiteSpace(clip)) return false;
            string trimmed = clip.Trim();
            if (trimmed.StartsWith(PursuitAlertPrefix, StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith(HuntAlertPrefix, StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith(BoatAlertPrefix, StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith(StashStatePrefix, StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith(PayBonusPrefix, StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith(ProgressPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.Equals(trimmed, ClearClip, StringComparison.OrdinalIgnoreCase))
            {
                scriptName = "";
                return true;
            }
            scriptName = trimmed.ToLowerInvariant();
            return true;
        }

        public static bool TryGetByScriptName(string scriptName, out PartnerMissionSpec spec)
        {
            spec = null;
            if (string.IsNullOrWhiteSpace(scriptName)) return false;
            return ByScriptName.TryGetValue(scriptName.Trim(), out spec);
        }

        public static FactionLoadout GetFactionLoadout(EnemyFaction faction)
        {
            // All hashes are vanilla GTA V Story Mode peds, weapons, and vehicles (never DLC-dependent).
            const int WepPistol = 0x1B06D571;
            const int WepSmg = 0x2BE6766B;
            const int WepMicroSmg = 0x13532244;
            const int WepCarbine = unchecked((int)0x83BF0278);
            const int WepAssaultRifle = unchecked((int)0xBFEFFF6D);
            const int WepPumpShotgun = 0x1D073A89;

            const int VehRancherXl = 0x6210CBB0;
            const int VehGBurrito = unchecked((int)0x97FA4F36);
            const int VehCrusader = 0x132D5A1A;
            const int VehPolice3 = 0x71FA16EA;
            const int VehPoliceOld2 = unchecked((int)0x95F4C618);
            const int VehBuccaneer = unchecked((int)0xD756460C);
            const int VehTornado = 0x1BB290BC;
            const int VehDubsta = 0x462FE277;
            const int VehCavalcade2 = unchecked((int)0xD0EB2BE5);
            const int VehFbi2 = unchecked((int)0x9DC66994);
            const int VehEmperor = unchecked((int)0xD7278283);
            const int VehGranger = unchecked((int)0x9628879C);

            switch (faction)
            {
                case EnemyFaction.NorthYanktonPolice:
                    return new FactionLoadout(
                        "Police",
                        new[] { unchecked((int)0x5E3DA4A4), unchecked((int)0x72C0CAD2) },
                        new[] { WepPistol, WepPumpShotgun },
                        WepPistol, VehPoliceOld2, VehBuzzard);

                case EnemyFaction.PoliceSwat:
                    return new FactionLoadout(
                        "LSPD / NOOSE",
                        new[] { unchecked((int)0x8D8F1B10), 0x5E3DA4A4 },
                        new[] { WepCarbine, WepPumpShotgun, WepSmg },
                        WepMicroSmg, VehPolice3, VehBuzzard, VehPredator);

                case EnemyFaction.Military:
                    return new FactionLoadout(
                        "Military",
                        new[] { unchecked((int)0xF2DAA2ED), 0x72C0CAD2 },
                        new[] { WepCarbine, WepAssaultRifle },
                        WepMicroSmg, VehCrusader, VehBuzzard, VehPredator);

                case EnemyFaction.Merryweather:
                    return new FactionLoadout(
                        "Merryweather",
                        new[] { 0x613E626C, unchecked((int)0x8D8F1B10) },
                        new[] { WepCarbine, WepSmg, WepAssaultRifle },
                        WepMicroSmg, VehMesa3, VehBuzzard, VehDinghy);

                case EnemyFaction.Ballas:
                    return new FactionLoadout(
                        "Ballas",
                        new[] { 0x231AF63F, 0x242C34A7 },
                        new[] { WepMicroSmg, WepPistol, WepAssaultRifle },
                        WepMicroSmg, VehBuccaneer, VehBuzzard2);

                case EnemyFaction.Vagos:
                    return new FactionLoadout(
                        "Vagos",
                        new[] { unchecked((int)0x837B64DE), 0x5AA42C21 },
                        new[] { WepMicroSmg, WepPistol, WepPumpShotgun },
                        WepMicroSmg, VehTornado, VehBuzzard2);

                case EnemyFaction.LostMC:
                    return new FactionLoadout(
                        "Lost MC",
                        new[] { 0x4F46D607, 0x32B11CDC },
                        new[] { WepPumpShotgun, WepMicroSmg, WepAssaultRifle },
                        WepMicroSmg, VehGBurrito, VehBuzzard2);

                case EnemyFaction.ONeil:
                    return new FactionLoadout(
                        "O'Neil Brothers",
                        new[] { 0x6C9B2849, 0x709220C7 },
                        new[] { WepPumpShotgun, WepAssaultRifle, WepPistol },
                        WepMicroSmg, VehRancherXl, VehBuzzard2);

                case EnemyFaction.Triads:
                    return new FactionLoadout(
                        "Triads",
                        new[] { 0x5265F707, unchecked((int)0x90769A8F) },
                        new[] { WepAssaultRifle, WepSmg, WepPistol },
                        WepMicroSmg, VehDubsta, VehBuzzard2);

                case EnemyFaction.Cartel:
                    return new FactionLoadout(
                        "Madrazo Cartel",
                        new[] { 0x7ED5AD78, unchecked((int)0x837B64DE) },
                        new[] { WepAssaultRifle, WepMicroSmg },
                        WepMicroSmg, VehCavalcade2, VehBuzzard);

                case EnemyFaction.FibIaa:
                    return new FactionLoadout(
                        "FIB / IAA",
                        new[] { 0x5CDEF405, 0x613E626C },
                        new[] { WepCarbine, WepSmg },
                        WepMicroSmg, VehFbi2, VehBuzzard);

                case EnemyFaction.Aztecas:
                    return new FactionLoadout(
                        "Aztecas",
                        new[] { 0x68709618, unchecked((int)0x837B64DE) },
                        new[] { WepMicroSmg, WepAssaultRifle },
                        WepMicroSmg, VehEmperor, VehBuzzard2);

                case EnemyFaction.Wildlife:
                    return new FactionLoadout(
                        "Trophy Elk",
                        new[] { unchecked((int)0xD86B5A95) }, // a_c_deer (elk/deer in Paleto Forest)
                        new[] { WepPistol },
                        WepPistol, VehRancherXl, VehBuzzard2);

                case EnemyFaction.Security:
                default:
                    return new FactionLoadout(
                        "Security",
                        new[] { 0x2A797197, 0x5CDEF405 },
                        new[] { WepPistol, WepSmg },
                        WepPistol, VehGranger, VehBuzzard2);
            }
        }
    }
}
