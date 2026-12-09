using System;
using System.Collections.Generic;

namespace GrandCoopV.Core
{
    public enum OnlineVehicleCategory
    {
        Super = 0,
        SportsAndSpecial = 1,
        ArmoredAndWeaponized = 2,
        Aircraft = 3,
        OffRoadAndClassics = 4
    }

    public enum OnlineWeaponCategory
    {
        Pistols = 0,
        SmgsAndMgs = 1,
        Rifles = 2,
        ShotgunsAndSnipers = 3,
        HeavyAndSpecial = 4
    }

    public sealed class OnlineVehicleDef
    {
        public string DisplayName { get; }
        public string ModelName { get; }
        public int ModelHash { get; }
        public OnlineVehicleCategory Category { get; }
        public int Price { get; }
        public string Description { get; }

        public OnlineVehicleDef(string displayName, string modelName, OnlineVehicleCategory category, int price, string description)
        {
            DisplayName = displayName;
            ModelName = modelName;
            ModelHash = unchecked((int)WeaponAttachmentCatalog.ComputeJoaat(modelName));
            Category = category;
            Price = price;
            Description = description ?? string.Empty;
        }
    }

    public sealed class OnlineWeaponDef
    {
        public string DisplayName { get; }
        public string WeaponName { get; }
        public uint WeaponHash { get; }
        public OnlineWeaponCategory Category { get; }
        public int Price { get; }
        public int DefaultAmmo { get; }
        public string Description { get; }

        public OnlineWeaponDef(string displayName, string weaponName, OnlineWeaponCategory category, int price, int defaultAmmo, string description)
        {
            DisplayName = displayName;
            WeaponName = weaponName;
            WeaponHash = WeaponAttachmentCatalog.ComputeJoaat(weaponName);
            Category = category;
            Price = price;
            DefaultAmmo = defaultAmmo;
            Description = description ?? string.Empty;
        }
    }

    // Pure bytecode pattern helpers for locating GTA V's shop_controller MP-vehicles-in-SP global
    // across Legacy (b617..b3889+) and Enhanced game builds without hardcoding a patch-specific global index.
    public static class MpVehicleUnlockPolicy
    {
        public const int ShopControllerScriptHash = 0x39DA738B; // joaat("shop_controller")

        // Script table pointer pattern in GTA5.exe .text (Legacy: 48 03 15 ?? ?? ?? ?? 4C 23 C2 49 8B 08)
        public static readonly short[] LegacyScriptTablePattern = new short[]
        {
            0x48, 0x03, 0x15, -1, -1, -1, -1, 0x4C, 0x23, 0xC2, 0x49, 0x8B, 0x08
        };

        // Script table pointer pattern in GTA5_Enhanced.exe .text
        public static readonly short[] EnhancedScriptTablePattern = new short[]
        {
            0x48, 0x03, 0x05, -1, -1, -1, -1, 0x4C, 0x85, 0xC0, 0x0F, 0x84, -1, -1, -1, -1, 0xE9
        };

        // Modern Legacy shop_controller bytecode (b2802 through b3889+): global 24-bit index at offset +17
        private static readonly short[] Patt2802 = new short[]
        {
            0x2D, -1, -1, 0x00, 0x00, 0x2C, 0x01, -1, -1, 0x56, 0x04, 0x00, 0x71, 0x2E, -1, 0x01,
            0x62, -1, -1, -1, -1, 0x04, 0x00, 0x71, 0x2E, -1, 0x01
        };

        // Mid-era Legacy shop_controller bytecode (b1604..b2699): global 24-bit index at offset +17
        private static readonly short[] Patt1604 = new short[]
        {
            0x2D, -1, -1, -1, -1, 0x2C, 0x01, 0x00, 0x00, 0x56, 0x04, 0x00, 0x6E, 0x2E, 0x00, 0x01,
            0x5F, -1, -1, -1, -1, 0x04, 0x00, 0x6E, 0x2E, 0x00, 0x01
        };

        // Early Legacy shop_controller bytecode (b617..b1493): global 24-bit index at offset +13
        private static readonly short[] Patt617 = new short[]
        {
            0x2C, 0x01, 0x00, 0x00, 0x20, 0x56, 0x04, 0x00, 0x6E, 0x2E, 0x00, 0x01,
            0x5F, -1, -1, -1, -1, 0x04, 0x00, 0x6E, 0x2E, 0x00, 0x01
        };

        // Enhanced edition shop_controller bytecode: global 24-bit index at offset +17
        private static readonly short[] PattEnhanced = new short[]
        {
            0x2D, -1, -1, -1, -1, 0x2C, -1, -1, -1, 0x56, -1, -1, 0x71, 0x2E, -1, -1, 0x62
        };

        public static int FindPattern(byte[] buffer, int length, short[] pattern)
        {
            if (buffer == null || pattern == null || pattern.Length == 0 || length < pattern.Length) return -1;
            int maxStart = Math.Min(length, buffer.Length) - pattern.Length;
            short first = pattern[0];
            for (int i = 0; i <= maxStart; i++)
            {
                if (first >= 0 && buffer[i] != (byte)first) continue;
                bool matched = true;
                for (int j = 1; j < pattern.Length; j++)
                {
                    short expected = pattern[j];
                    if (expected >= 0 && buffer[i + j] != (byte)expected)
                    {
                        matched = false;
                        break;
                    }
                }
                if (matched) return i;
            }
            return -1;
        }

        // Extracts the 24-bit script global index from a shop_controller bytecode page.
        public static bool TryExtractShopControllerGlobalIndex(byte[] codePage, int length, out int globalIndex)
        {
            globalIndex = 0;
            if (codePage == null || length < 24) return false;

            if (TryMatchAtOffset(codePage, length, Patt2802, 17, out globalIndex)) return true;
            if (TryMatchAtOffset(codePage, length, Patt1604, 17, out globalIndex)) return true;
            if (TryMatchAtOffset(codePage, length, Patt617, 13, out globalIndex)) return true;
            if (TryMatchAtOffset(codePage, length, PattEnhanced, 17, out globalIndex)) return true;
            return false;
        }

        private static bool TryMatchAtOffset(byte[] codePage, int length, short[] pattern, int indexOffset, out int globalIndex)
        {
            globalIndex = 0;
            int pos = FindPattern(codePage, length, pattern);
            if (pos < 0 || pos + indexOffset + 3 > Math.Min(length, codePage.Length)) return false;

            int idx = codePage[pos + indexOffset]
                    | (codePage[pos + indexOffset + 1] << 8)
                    | (codePage[pos + indexOffset + 2] << 16);
            if (idx <= 0 || idx > 0xFFFFFF) return false;
            globalIndex = idx;
            return true;
        }
    }

    // Curated GTA Online DLC vehicles and weapons backported for Story Mode Co-op purchase.
    public static class OnlineContentCatalog
    {
        public static readonly OnlineVehicleDef[] Vehicles = new OnlineVehicleDef[]
        {
            // Super & Hypercars ($35k - $60k)
            new OnlineVehicleDef("Benefactor Krieger", "krieger", OnlineVehicleCategory.Super, 52000, "AWD hypercar with blistering cornering grip."),
            new OnlineVehicleDef("Progen Emerus", "emerus", OnlineVehicleCategory.Super, 50000, "Track-bred RWD supercar from Diamond Casino."),
            new OnlineVehicleDef("Principe Deveste Eight", "deveste", OnlineVehicleCategory.Super, 44000, "Long-tail Arena War top-speed monster."),
            new OnlineVehicleDef("Pegassi Ignus", "ignus", OnlineVehicleCategory.Super, 55000, "Razor-sharp Contract DLC V12 supercar."),
            new OnlineVehicleDef("Pegassi Torero XO", "torero2", OnlineVehicleCategory.Super, 58000, "Active-aero modern Countach supercar."),
            new OnlineVehicleDef("Ocelot Virtue", "virtue", OnlineVehicleCategory.Super, 48000, "Electric hypercar with explosive launch acceleration."),
            new OnlineVehicleDef("Overflod Pipistrello", "pipistrello", OnlineVehicleCategory.Super, 54000, "Bottom Dollar Bounties electric hypercar."),
            new OnlineVehicleDef("Grotti Itali RSX", "italirsx", OnlineVehicleCategory.Super, 49000, "Cayo Perico active-wing AWD supercar."),
            new OnlineVehicleDef("Ocelot XA-21", "xa21", OnlineVehicleCategory.Super, 45000, "Gunrunning active-spoiler supercar with iconic exhaust."),
            new OnlineVehicleDef("Dewbauchee Vagner", "vagner", OnlineVehicleCategory.Super, 38000, "Ultra-lightweight track hypercar."),
            new OnlineVehicleDef("Truffade Nero Custom", "nero2", OnlineVehicleCategory.Super, 44000, "Benny's widebody track hypercar."),
            new OnlineVehicleDef("Bravado Banshee GTS", "banshee3", OnlineVehicleCategory.Super, 46000, "Agents of Sabotage top-speed supercar."),
            new OnlineVehicleDef("Ubermacht Niobe", "niobe", OnlineVehicleCategory.Super, 42000, "Hybrid AWD speed demon."),

            // Sports, Tuners & Special Vehicles ($18k - $85k)
            new OnlineVehicleDef("Imponte Deluxo", "deluxo", OnlineVehicleCategory.SportsAndSpecial, 85000, "Flying gull-wing sports classic with hover mode & missiles."),
            new OnlineVehicleDef("Pegassi Toreador", "toreador", OnlineVehicleCategory.SportsAndSpecial, 80000, "Submarine rocket-boost supercar with 4 seats & missiles."),
            new OnlineVehicleDef("Declasse Scramjet", "scramjet", OnlineVehicleCategory.SportsAndSpecial, 72000, "Jump-jet + rocket boost stunt car with missiles."),
            new OnlineVehicleDef("Vigilante", "vigilante", OnlineVehicleCategory.SportsAndSpecial, 75000, "Rocket-boosted armored interceptor with missiles."),
            new OnlineVehicleDef("Imponte Ruiner 2000", "ruiner2", OnlineVehicleCategory.SportsAndSpecial, 65000, "Jump, parachute & missiles in a classic muscle car."),
            new OnlineVehicleDef("Dinka Jester RR", "jester4", OnlineVehicleCategory.SportsAndSpecial, 24000, "LS Tuners widebody street coupe."),
            new OnlineVehicleDef("Karin Calico GTF", "calico", OnlineVehicleCategory.SportsAndSpecial, 25000, "AWD rally tuner with rapid launch."),
            new OnlineVehicleDef("Annis Elegy Retro Custom", "elegy", OnlineVehicleCategory.SportsAndSpecial, 20000, "Benny's skyline street legend."),
            new OnlineVehicleDef("Karin Sultan RS", "sultanrs", OnlineVehicleCategory.SportsAndSpecial, 22000, "Benny's rally-tuned AWD beast."),
            new OnlineVehicleDef("Pfister Comet S2", "comet6", OnlineVehicleCategory.SportsAndSpecial, 28000, "LS Tuners rear-engine sports coupe."),
            new OnlineVehicleDef("Grotti Itali GTO", "italigto", OnlineVehicleCategory.SportsAndSpecial, 34000, "Fastest non-HSW sports car in Los Santos."),
            new OnlineVehicleDef("Ocelot Pariah", "pariah", OnlineVehicleCategory.SportsAndSpecial, 30000, "Doomsday Heist straight-line speed king."),
            new OnlineVehicleDef("Bravado Buffalo STX", "buffalo4", OnlineVehicleCategory.SportsAndSpecial, 35000, "4-door armored muscle sedan with bullet-resistant glass."),
            new OnlineVehicleDef("Bravado Gauntlet Hellfire", "gauntlet4", OnlineVehicleCategory.SportsAndSpecial, 20000, "Wheelie-popping supercharged muscle car."),
            new OnlineVehicleDef("Invetero Coquette D10", "coquette4", OnlineVehicleCategory.SportsAndSpecial, 32000, "Mid-engine modern Corvette sports car."),
            new OnlineVehicleDef("Nagasaki Shotaro", "shotaro", OnlineVehicleCategory.SportsAndSpecial, 36000, "Neon-lit deadline superbike."),
            new OnlineVehicleDef("Shitzu Hakuchou Drag", "hakuchou2", OnlineVehicleCategory.SportsAndSpecial, 24000, "Extended-swingarm drag superbike."),
            new OnlineVehicleDef("Nagasaki Shinobi", "shinobi", OnlineVehicleCategory.SportsAndSpecial, 26000, "Nimble Contract DLC street superbike."),

            // Armored & Weaponized ($25k - $95k)
            new OnlineVehicleDef("Karin Kuruma (Armored)", "kuruma2", OnlineVehicleCategory.ArmoredAndWeaponized, 25000, "Bulletproof 4-door heist workhorse."),
            new OnlineVehicleDef("HVY Nightshark", "nightshark", OnlineVehicleCategory.ArmoredAndWeaponized, 45000, "Fast explosion-resistant armored SUV."),
            new OnlineVehicleDef("HVY Insurgent Pick-Up Custom", "insurgent3", OnlineVehicleCategory.ArmoredAndWeaponized, 55000, "Heavy armor + roof gunner turret for co-op."),
            new OnlineVehicleDef("Pegassi Oppressor", "oppressor", OnlineVehicleCategory.ArmoredAndWeaponized, 75000, "Rocket-boosted gliding stunt motorcycle."),
            new OnlineVehicleDef("Pegassi Oppressor Mk II", "oppressor2", OnlineVehicleCategory.ArmoredAndWeaponized, 95000, "Hoverbike with boost & countermeasures."),
            new OnlineVehicleDef("TM-02 Khanjali", "khanjali", OnlineVehicleCategory.ArmoredAndWeaponized, 90000, "Stealth railgun main battle tank (4 seats)."),
            new OnlineVehicleDef("HVY APC", "apc", OnlineVehicleCategory.ArmoredAndWeaponized, 68000, "Amphibious armored cannon carrier for co-op."),
            new OnlineVehicleDef("Bravado Half-track", "halftrack", OnlineVehicleCategory.ArmoredAndWeaponized, 60000, "Bulletproof windshield + quad autocannon trailer."),
            new OnlineVehicleDef("Declasse Weaponized Tampa", "tampa3", OnlineVehicleCategory.ArmoredAndWeaponized, 52000, "Dual roof miniguns on a classic muscle car."),
            new OnlineVehicleDef("Enus Paragon R (Armored)", "paragon2", OnlineVehicleCategory.ArmoredAndWeaponized, 40000, "Fast armored GT coupe with hood machine guns."),
            new OnlineVehicleDef("Dewbauchee Champion", "champion", OnlineVehicleCategory.ArmoredAndWeaponized, 56000, "Armored Contract supercar with twin MGs."),
            new OnlineVehicleDef("Mammoth Patriot Mil-Spec", "patriot3", OnlineVehicleCategory.ArmoredAndWeaponized, 35000, "Armored military Humvee with rear armor plate."),

            // Aircraft & Helicopters ($45k - $125k)
            new OnlineVehicleDef("F-160 Raiju", "raiju", OnlineVehicleCategory.Aircraft, 125000, "VTOL stealth fighter jet with explosive cannons & missiles."),
            new OnlineVehicleDef("Mammoth Hydra", "hydra", OnlineVehicleCategory.Aircraft, 85000, "VTOL jump-jet with explosive cannon."),
            new OnlineVehicleDef("B-11 Strikeforce", "strikeforce", OnlineVehicleCategory.Aircraft, 90000, "Armored close-air-support ground attack jet."),
            new OnlineVehicleDef("Buckingham Pyro", "pyro", OnlineVehicleCategory.Aircraft, 80000, "Fastest two-seat dogfighter jet in GTA Online."),
            new OnlineVehicleDef("Western Rogue", "rogue", OnlineVehicleCategory.Aircraft, 58000, "Two-seat agile prop fighter with bombs & MGs."),
            new OnlineVehicleDef("Akula", "akula", OnlineVehicleCategory.Aircraft, 88000, "4-seat stealth attack helicopter."),
            new OnlineVehicleDef("FH-1 Hunter", "hunter", OnlineVehicleCategory.Aircraft, 85000, "Two-seat co-op gunship with copilot explosive cannon."),
            new OnlineVehicleDef("Savage", "savage", OnlineVehicleCategory.Aircraft, 68000, "Heavy Russian gunship with continuous explosive cannon."),
            new OnlineVehicleDef("Sparrow", "seasparrow2", OnlineVehicleCategory.Aircraft, 45000, "Ultra-nimble compact helicopter with missiles."),
            new OnlineVehicleDef("Buckingham Valkyrie", "valkyrie", OnlineVehicleCategory.Aircraft, 70000, "4-seat co-op chopper with nose cannon & side miniguns."),
            new OnlineVehicleDef("Mammoth Avenger", "avenger", OnlineVehicleCategory.Aircraft, 115000, "Armored VTOL flying fortress with co-op turrets."),

            // Off-Road, Trucks & Classics ($12k - $48k)
            new OnlineVehicleDef("Declasse Draugur", "draugur", OnlineVehicleCategory.OffRoadAndClassics, 24000, "Unstoppable 4x4 hill-climbing off-roader."),
            new OnlineVehicleDef("Canis Kamacho", "kamacho", OnlineVehicleCategory.OffRoadAndClassics, 15000, "4-door trail beast with serious climbing torque."),
            new OnlineVehicleDef("Vapid Caracara 4x4", "caracara2", OnlineVehicleCategory.OffRoadAndClassics, 18000, "4-door desert prerunner truck."),
            new OnlineVehicleDef("Vapid Trophy Truck", "trophytruck", OnlineVehicleCategory.OffRoadAndClassics, 16000, "Long-travel Baja trophy truck."),
            new OnlineVehicleDef("JoBuilt Phantom Wedge", "phantom2", OnlineVehicleCategory.OffRoadAndClassics, 48000, "Armored semi truck that launches traffic into orbit."),
            new OnlineVehicleDef("BF Ramp Buggy", "dune4", OnlineVehicleCategory.OffRoadAndClassics, 44000, "Low-slung wedge buggy that flips cars right over you."),
            new OnlineVehicleDef("Grotti Turismo Classic", "turismo2", OnlineVehicleCategory.OffRoadAndClassics, 22000, "Iconic F40 retro supercar."),
            new OnlineVehicleDef("Grotti Cheetah Classic", "cheetah2", OnlineVehicleCategory.OffRoadAndClassics, 22000, "Testarossa Vice City throwback."),
            new OnlineVehicleDef("Pegassi Torero", "torero", OnlineVehicleCategory.OffRoadAndClassics, 24000, "Classic wedge-shaped 80s poster supercar."),
            new OnlineVehicleDef("Bravado Gauntlet Classic", "gauntlet3", OnlineVehicleCategory.OffRoadAndClassics, 15000, "Classic Challenger muscle coupe."),
            new OnlineVehicleDef("BF Weevil Custom", "weevil2", OnlineVehicleCategory.OffRoadAndClassics, 18000, "Benny's absurdly fast hot-rod Beetle.")
        };

        public static readonly OnlineWeaponDef[] Weapons = new OnlineWeaponDef[]
        {
            // Pistols & Revolvers
            new OnlineWeaponDef("Ceramic Pistol", "WEAPON_CERAMICPISTOL", OnlineWeaponCategory.Pistols, 600, 120, "Diamond Casino compact concealed pistol."),
            new OnlineWeaponDef("Perico Pistol", "WEAPON_PERICOPISTOL", OnlineWeaponCategory.Pistols, 1100, 60, "Gold single-shot Cayo Perico high-damage pistol."),
            new OnlineWeaponDef("WM 29 Pistol", "WEAPON_PISTOLXM3", OnlineWeaponCategory.Pistols, 850, 120, "Los Santos Drug Wars precision pistol."),
            new OnlineWeaponDef("Navy Revolver", "WEAPON_NAVYREVOLVER", OnlineWeaponCategory.Pistols, 1000, 80, "Heavy-hitting classic frontier revolver."),
            new OnlineWeaponDef("Double-Action Revolver", "WEAPON_DOUBLEACTION", OnlineWeaponCategory.Pistols, 900, 80, "Rapid-fire gold six-shooter."),
            new OnlineWeaponDef("Pistol Mk II", "WEAPON_PISTOL_MK2", OnlineWeaponCategory.Pistols, 1000, 140, "Upgraded tactical sidearm with sight & compensator support."),
            new OnlineWeaponDef("Heavy Revolver Mk II", "WEAPON_REVOLVER_MK2", OnlineWeaponCategory.Pistols, 1400, 80, "High-caliber Mk II hand cannon."),
            new OnlineWeaponDef("Up-n-Atomizer", "WEAPON_RAYPISTOL", OnlineWeaponCategory.Pistols, 4500, 1, "Infinite-ammo kinetic pulse pistol — unstucks any vehicle!"),

            // SMGs & MGs
            new OnlineWeaponDef("Tactical SMG", "WEAPON_TECPISTOL", OnlineWeaponCategory.SmgsAndMgs, 1200, 240, "Mercenaries DLC high-ROF drive-by machine pistol."),
            new OnlineWeaponDef("SMG Mk II", "WEAPON_SMG_MK2", OnlineWeaponCategory.SmgsAndMgs, 1400, 240, "Compact tactical Mk II submachine gun."),
            new OnlineWeaponDef("Combat MG Mk II", "WEAPON_COMBATMG_MK2", OnlineWeaponCategory.SmgsAndMgs, 2500, 400, "Devastating heavy Mk II squad automatic weapon."),
            new OnlineWeaponDef("Unholy Hellbringer", "WEAPON_RAYCARBINE", OnlineWeaponCategory.SmgsAndMgs, 4500, 999, "Bottomless-mag plasma carbine."),

            // Assault Rifles
            new OnlineWeaponDef("Service Carbine", "WEAPON_TACTICALRIFLE", OnlineWeaponCategory.Rifles, 1600, 240, "Criminal Enterprises M16-style rifle."),
            new OnlineWeaponDef("Heavy Rifle", "WEAPON_HEAVYRIFLE", OnlineWeaponCategory.Rifles, 1500, 240, "The Contract SCAR-style heavy assault rifle."),
            new OnlineWeaponDef("Military Rifle", "WEAPON_MILITARYRIFLE", OnlineWeaponCategory.Rifles, 1700, 240, "Cayo Perico AUG bullpup rifle."),
            new OnlineWeaponDef("Battle Rifle", "WEAPON_BATTLERIFLE", OnlineWeaponCategory.Rifles, 1800, 240, "Chop Shop FAL-style high-impact battle rifle."),
            new OnlineWeaponDef("El Strickler", "WEAPON_STRICKLER", OnlineWeaponCategory.Rifles, 2000, 240, "Agents of Sabotage custom military rifle."),
            new OnlineWeaponDef("Carbine Rifle Mk II", "WEAPON_CARBINERIFLE_MK2", OnlineWeaponCategory.Rifles, 1900, 240, "Custom Mk II tactical carbine."),
            new OnlineWeaponDef("Special Carbine Mk II", "WEAPON_SPECIALCARBINE_MK2", OnlineWeaponCategory.Rifles, 2000, 240, "High-ROF Mk II special carbine."),
            new OnlineWeaponDef("Assault Rifle Mk II", "WEAPON_ASSAULTRIFLE_MK2", OnlineWeaponCategory.Rifles, 1800, 240, "Modernized Mk II AK assault rifle."),
            new OnlineWeaponDef("Bullpup Rifle Mk II", "WEAPON_BULLPUPRIFLE_MK2", OnlineWeaponCategory.Rifles, 1900, 240, "Fast-handling Mk II bullpup rifle."),

            // Shotguns & Snipers
            new OnlineWeaponDef("Combat Shotgun", "WEAPON_COMBATSHOTGUN", OnlineWeaponCategory.ShotgunsAndSnipers, 1200, 80, "Cayo Perico SPAS-12 semi-auto combat shotgun."),
            new OnlineWeaponDef("Pump Shotgun Mk II", "WEAPON_PUMPSHOTGUN_MK2", OnlineWeaponCategory.ShotgunsAndSnipers, 1400, 80, "Hard-hitting Mk II tactical pump shotgun."),
            new OnlineWeaponDef("Precision Rifle", "WEAPON_PRECISIONRIFLE", OnlineWeaponCategory.ShotgunsAndSnipers, 2400, 40, "Criminal Enterprises iron-sight bolt-action rifle."),
            new OnlineWeaponDef("Heavy Sniper Mk II", "WEAPON_HEAVYSNIPER_MK2", OnlineWeaponCategory.ShotgunsAndSnipers, 3800, 40, "Anti-materiel Mk II sniper with thermal/NV optics."),
            new OnlineWeaponDef("Marksman Rifle Mk II", "WEAPON_MARKSMANRIFLE_MK2", OnlineWeaponCategory.ShotgunsAndSnipers, 3000, 60, "Rapid semi-auto Mk II marksman rifle."),

            // Heavy & Special
            new OnlineWeaponDef("Railgun (Online)", "WEAPON_RAILGUNXM3", OnlineWeaponCategory.HeavyAndSpecial, 5000, 20, "Drug Wars high-velocity electromagnetic anti-vehicle cannon."),
            new OnlineWeaponDef("Compact EMP Launcher", "WEAPON_EMPLAUNCHER", OnlineWeaponCategory.HeavyAndSpecial, 3500, 20, "The Contract EMP launcher — disables vehicles without blowing them up."),
            new OnlineWeaponDef("Widowmaker", "WEAPON_RAYMINIGUN", OnlineWeaponCategory.HeavyAndSpecial, 5000, 999, "Plasma rotary minigun."),
            new OnlineWeaponDef("Stun Gun (Online)", "WEAPON_STUNGUN_MP", OnlineWeaponCategory.HeavyAndSpecial, 1500, 1, "Rechargeable Online taser."),
            new OnlineWeaponDef("Snowball Launcher", "WEAPON_SNOWLAUNCHER", OnlineWeaponCategory.HeavyAndSpecial, 800, 20, "Rapid-fire snowball launcher."),
            new OnlineWeaponDef("The Shocker", "WEAPON_STUNROD", OnlineWeaponCategory.HeavyAndSpecial, 700, 1, "Electrified melee stun baton."),
            new OnlineWeaponDef("Candy Cane", "WEAPON_CANDYCANE", OnlineWeaponCategory.HeavyAndSpecial, 300, 1, "Festive melee club.")
        };

        public static string GetVehicleCategoryName(OnlineVehicleCategory category)
        {
            switch (category)
            {
                case OnlineVehicleCategory.Super: return "Super & Hypercars";
                case OnlineVehicleCategory.SportsAndSpecial: return "Sports, Tuners & Special";
                case OnlineVehicleCategory.ArmoredAndWeaponized: return "Armored & Weaponized";
                case OnlineVehicleCategory.Aircraft: return "Aircraft & Helicopters";
                case OnlineVehicleCategory.OffRoadAndClassics: return "Off-Road, Trucks & Classics";
                default: return "Vehicles";
            }
        }

        public static string GetWeaponCategoryName(OnlineWeaponCategory category)
        {
            switch (category)
            {
                case OnlineWeaponCategory.Pistols: return "Pistols & Revolvers";
                case OnlineWeaponCategory.SmgsAndMgs: return "SMGs & Machine Guns";
                case OnlineWeaponCategory.Rifles: return "Assault Rifles";
                case OnlineWeaponCategory.ShotgunsAndSnipers: return "Shotguns & Snipers";
                case OnlineWeaponCategory.HeavyAndSpecial: return "Heavy & Special";
                default: return "Weapons";
            }
        }

        public static List<OnlineVehicleDef> GetVehiclesByCategory(OnlineVehicleCategory category)
        {
            var list = new List<OnlineVehicleDef>();
            for (int i = 0; i < Vehicles.Length; i++)
            {
                if (Vehicles[i].Category == category) list.Add(Vehicles[i]);
            }
            return list;
        }

        public static List<OnlineWeaponDef> GetWeaponsByCategory(OnlineWeaponCategory category)
        {
            var list = new List<OnlineWeaponDef>();
            for (int i = 0; i < Weapons.Length; i++)
            {
                if (Weapons[i].Category == category) list.Add(Weapons[i]);
            }
            return list;
        }

        public static OnlineVehicleDef FindVehicleByModelHash(int modelHash)
        {
            for (int i = 0; i < Vehicles.Length; i++)
            {
                if (Vehicles[i].ModelHash == modelHash) return Vehicles[i];
            }
            return null;
        }
    }

    // Pure line-based store for purchased GTA Online catalog vehicles & weapons so any bought item
    // can be re-summoned or re-equipped for free anytime from the F7 menu.
    public static class OnlineOwnedStore
    {
        public static string Serialize(IEnumerable<string> ownedVehicles, IEnumerable<string> ownedWeapons)
        {
            var sb = new System.Text.StringBuilder();
            if (ownedVehicles != null)
            {
                var sorted = new List<string>(ownedVehicles);
                sorted.Sort(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < sorted.Count; i++)
                {
                    string m = sorted[i]?.Trim();
                    if (!string.IsNullOrEmpty(m)) sb.Append("veh=").AppendLine(m.ToLowerInvariant());
                }
            }
            if (ownedWeapons != null)
            {
                var sorted = new List<string>(ownedWeapons);
                sorted.Sort(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < sorted.Count; i++)
                {
                    string w = sorted[i]?.Trim();
                    if (!string.IsNullOrEmpty(w)) sb.Append("wep=").AppendLine(w.ToUpperInvariant());
                }
            }
            return sb.ToString();
        }

        public static void Deserialize(string raw, out HashSet<string> ownedVehicles, out HashSet<string> ownedWeapons)
        {
            ownedVehicles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ownedWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return;

            string[] lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith("veh=", StringComparison.OrdinalIgnoreCase))
                {
                    string val = line.Substring(4).Trim();
                    if (!string.IsNullOrEmpty(val)) ownedVehicles.Add(val.ToLowerInvariant());
                }
                else if (line.StartsWith("wep=", StringComparison.OrdinalIgnoreCase))
                {
                    string val = line.Substring(4).Trim();
                    if (!string.IsNullOrEmpty(val)) ownedWeapons.Add(val.ToUpperInvariant());
                }
            }
        }
    }
}
