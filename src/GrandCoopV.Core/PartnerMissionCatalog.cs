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
        Aztecas = 13
    }

    public enum DirectorScalingMode
    {
        None = 0,
        Light = 1,
        Standard = 2,
        Heavy = 3,
        AerialEscort = 4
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

        public PartnerMissionSpec(
            string scriptName,
            string missionName,
            string partnerRole,
            string partnerBrief,
            EnemyFaction faction,
            DirectorScalingMode scalingMode,
            int preferredWingmanVehicleHash = 0,
            bool allowsHostagePartnerKill = false,
            bool requiresCombatToScale = true)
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

        public FactionLoadout(
            string displayName,
            int[] pedModelHashes,
            int[] weaponHashes,
            int driveByWeaponHash,
            int pursuitVehicleHash,
            int escortAircraftHash)
        {
            DisplayName = displayName ?? "Enemy";
            PedModelHashes = pedModelHashes;
            WeaponHashes = weaponHashes;
            DriveByWeaponHash = driveByWeaponHash;
            PursuitVehicleHash = pursuitVehicleHash;
            EscortAircraftHash = escortAircraftHash;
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

        public static string EncodePursuitAlertPacket(EnemyFaction faction)
        {
            return PacketDict + "|" + PursuitAlertPrefix + ((int)faction).ToString();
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

        // Vanilla GTA V Story Mode vehicle hashes for mission-matched F8 Wingman rides
        public const int VehBuzzard = 0x2F03547B;    // buzzard (armed rockets/miniguns)
        public const int VehBuzzard2 = 0x2C75F0DD;   // buzzard2 (unarmed scout)
        public const int VehLazer = unchecked((int)0xB39B0AE6); // lazer (fighter escort)
        public const int VehSanchez = 0x2EF89E46;    // sanchez
        public const int VehSeashark = unchecked((int)0xC2974024); // seashark
        public const int VehDinghy = 0x3D961290;     // dinghy
        public const int VehForklift = 0x58E49664;   // forklift
        public const int VehBuffalo2 = 0x2BEC3CBE;   // buffalo2
        public const int VehSultan = 0x39DA2754;     // sultan
        public const int VehBati = unchecked((int)0xF9300CC5); // bati
        public const int VehMesa3 = unchecked((int)0x84F42E51); // mesa3 (Merryweather)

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
                "Ambush the Fort Zancudo convoy escort and cover the armor pickup.",
                EnemyFaction.Military, DirectorScalingMode.Standard, VehMesa3),
            new PartnerMissionSpec("rural_bank_heist", "The Paleto Score", "Heavy Juggernaut Support",
                "Hold the flanks against Paleto PD, NOOSE, and National Guard waves.",
                EnemyFaction.Military, DirectorScalingMode.Heavy),
            new PartnerMissionSpec("exile3", "Derailed", "Rail & River Escort",
                "Escort Trevor on Sanchez (F8) then defend the river extraction from Merryweather boats & helis.",
                EnemyFaction.Merryweather, DirectorScalingMode.AerialEscort, VehSanchez),
            new PartnerMissionSpec("fbi5a", "Monkey Business", "Lab Breach & Air Extraction",
                "Push through Humane Labs mercs and shoot down pursuing Merryweather choppers (F8: Buzzard).",
                EnemyFaction.Merryweather, DirectorScalingMode.Heavy, VehBuzzard),
            new PartnerMissionSpec("trevor4", "Hang Ten", "Club Backup",
                "Back Trevor up at the Vanilla Unicorn.",
                EnemyFaction.None, DirectorScalingMode.None),

            // Act 3: Solomon, North Yankton, Bureau Raid & Finale
            new PartnerMissionSpec("solomon1", "Mr. Richards", "Studio Enforcer",
                "Clear Rocco's goons on the lot and fly escort if needed (F8: Buzzard).",
                EnemyFaction.Security, DirectorScalingMode.Light, VehBuzzard2),
            new PartnerMissionSpec("solomon2", "The Ballad of Rocco", "Pursuit Enforcer",
                "Cut off Rocco's getaway SUV before he escapes.",
                EnemyFaction.Cartel, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("solomon3", "Legal Trouble", "Airport Pursuit",
                "Block LSPD cruisers chasing Molly through LSIA.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light, VehBuffalo2),
            new PartnerMissionSpec("finale_heist1", "Surveying the Score", "Aerial Recon Wingman",
                "Fly wingman over the Union Depository route (F8: Buzzard).",
                EnemyFaction.None, DirectorScalingMode.None, VehBuzzard2),
            new PartnerMissionSpec("michael1", "Bury the Hatchet", "Graveyard Defense",
                "Fight off Wei Cheng's Triad hitmen in North Yankton.",
                EnemyFaction.Triads, DirectorScalingMode.Standard),
            new PartnerMissionSpec("carsteal4", "Pack Man", "Car Carrier Escort",
                "Protect the car carrier from LSPD & interceptors along the Great Ocean Highway.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Standard, VehBuffalo2),
            new PartnerMissionSpec("michael2", "Fresh Meat", "Slaughterhouse Assault",
                "Storm the meatpacking plant with Franklin and flank Triad gunmen.",
                EnemyFaction.Triads, DirectorScalingMode.Heavy),
            new PartnerMissionSpec("agency_heist1", "Cleaning Out the Bureau", "Tail & Recon",
                "Shadow the FIB janitor and keep watch outside his apartment.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("agency_heist2", "Architect's Plans", "Construction Overwatch",
                "Cover Franklin on the construction site and guard the escape.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("agency_prep1", "Fire Truck", "Rescue Escort",
                "Help shake the LSPD after boosting the Fire Truck.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light),
            new PartnerMissionSpec("agency_prep2", "Getaway Vehicle (Bureau)", "Staging Driver",
                "Escort the getaway car to the Bureau drop point.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("agency_heist3a", "The Bureau Raid (Fire Crew)", "FIB Breach Support",
                "Fight through FIB tactical teams in the burning tower and cover the extraction.",
                EnemyFaction.FibIaa, DirectorScalingMode.Heavy),
            new PartnerMissionSpec("agency_heist3b", "The Bureau Raid (Roof Entry)", "Rooftop Overwatch & Assault",
                "Clear FIB defenders across the server floors and defend the chopper extraction (F8: Buzzard).",
                EnemyFaction.FibIaa, DirectorScalingMode.Heavy, VehBuzzard),
            new PartnerMissionSpec("michael3", "The Wrap Up", "Courtyard Crossfire",
                "Hold the Kortz Center terrace against FIB, IAA, and Merryweather waves.",
                EnemyFaction.FibIaa, DirectorScalingMode.Heavy),
            new PartnerMissionSpec("lamar1", "Lamar Down", "Sawmill Assault",
                "Flank the Ballas sawmill defenses and guard Lamar's escape.",
                EnemyFaction.Ballas, DirectorScalingMode.Heavy),
            new PartnerMissionSpec("michael4", "Meltdown", "Mansion Defense",
                "Intercept Merryweather hit squads storming Michael's house.",
                EnemyFaction.Merryweather, DirectorScalingMode.Heavy),
            new PartnerMissionSpec("family6", "Reuniting the Family", "Backup Driver",
                "Ride along and help Michael bring the family back together.",
                EnemyFaction.None, DirectorScalingMode.None),

            // The Big Score & Endings
            new PartnerMissionSpec("finale_heist_prepa", "Stingers", "Precinct Cover",
                "Watch the garage perimeter while grabbing the police van.",
                EnemyFaction.PoliceSwat, DirectorScalingMode.Light),
            new PartnerMissionSpec("finale_heist_prepb", "Gauntlet", "Convoy Escort",
                "Escort the modified Gauntlet to the lockup.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("finale_heist_prepc", "Driller", "Flatbed Escort",
                "Clear security and escort the Cutter flatbed out of the depot.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("finale_heist_prepd", "Sidetracked", "Train Yard Escort",
                "Protect the railyard crew while hijacking the locomotive.",
                EnemyFaction.Security, DirectorScalingMode.Light),
            new PartnerMissionSpec("finale_heist2a", "The Big Score (Subtle)", "Gold Convoy Defense",
                "Defend the gold Gauntlets against Merryweather ambushers & LSPD.",
                EnemyFaction.Merryweather, DirectorScalingMode.Heavy, VehBuffalo2),
            new PartnerMissionSpec("finale_heist2b", "The Big Score (Obvious)", "Vault Breach & Air Escort",
                "Hold the street against NOOSE/Merryweather, then fly air escort for the gold choppers (F8: Armed Buzzard).",
                EnemyFaction.Merryweather, DirectorScalingMode.Heavy, VehBuzzard),
            new PartnerMissionSpec("finale_a", "Something Sensible", "Pursuit Support",
                "Back Franklin up on the highway chase.",
                EnemyFaction.None, DirectorScalingMode.None, VehBuffalo2),
            new PartnerMissionSpec("finale_b", "The Time's Come", "Power Plant Overwatch",
                "Back Franklin up at the Palmer-Taylor power station.",
                EnemyFaction.None, DirectorScalingMode.None),
            new PartnerMissionSpec("finale_c1", "The Third Way (Foundry)", "Foundry Siege Defense",
                "Hold the foundry catwalks against waves of FIB & Merryweather forces!",
                EnemyFaction.Merryweather, DirectorScalingMode.Heavy),
            new PartnerMissionSpec("finale_c2", "The Third Way (Hit List)", "Target Sweep Wingman",
                "Eliminate Stretch, Cheng, Haines & Weston's guards across Los Santos (F8: Armed Buzzard).",
                EnemyFaction.Merryweather, DirectorScalingMode.Heavy, VehBuzzard)
        };

        private static readonly Dictionary<string, PartnerMissionSpec> ByScriptName = BuildByName();

        private static Dictionary<string, PartnerMissionSpec> BuildByName()
        {
            var map = new Dictionary<string, PartnerMissionSpec>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Specs.Length; i++)
            {
                map[Specs[i].ScriptName] = Specs[i];
            }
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
            if (trimmed.StartsWith(PursuitAlertPrefix, StringComparison.OrdinalIgnoreCase)) return false;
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
                        WepMicroSmg, VehPolice3, VehBuzzard);

                case EnemyFaction.Military:
                    return new FactionLoadout(
                        "Military",
                        new[] { unchecked((int)0xF2DAA2ED), 0x72C0CAD2 },
                        new[] { WepCarbine, WepAssaultRifle },
                        WepMicroSmg, VehCrusader, VehBuzzard);

                case EnemyFaction.Merryweather:
                    return new FactionLoadout(
                        "Merryweather",
                        new[] { 0x613E626C, unchecked((int)0x8D8F1B10) },
                        new[] { WepCarbine, WepSmg, WepAssaultRifle },
                        WepMicroSmg, VehMesa3, VehBuzzard);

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
