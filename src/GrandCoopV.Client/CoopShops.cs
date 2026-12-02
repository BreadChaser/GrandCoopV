using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using LemonUI;
using LemonUI.Menus;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    public partial class StoryCoopCharacterStudio
    {
        private struct ShopInteractZone
        {
            public float X, Y, Z;
            public float Radius;
            public CoopShopKind Kind;
            public ShopInteractZone(float x, float y, float z, float radius, CoopShopKind kind)
            {
                X = x; Y = y; Z = z; Radius = radius; Kind = kind;
            }
        }

        private struct ShopWeaponDef
        {
            public string Name;
            public uint Hash;
            public int Price;
            public int DefaultAmmo;
            public ShopWeaponDef(string name, WeaponHash hash, int price, int defaultAmmo)
            {
                Name = name; Hash = unchecked((uint)(int)hash); Price = price; DefaultAmmo = defaultAmmo;
            }
            public ShopWeaponDef(string name, string weaponKey, int price, int defaultAmmo)
            {
                Name = name; Hash = WeaponAttachmentCatalog.ComputeJoaat(weaponKey); Price = price; DefaultAmmo = defaultAmmo;
            }
        }

        public static bool IsNearAmmuNation(GTA.Math.Vector3 pos, float extraMargin = 22f)
        {
            for (int i = 0; i < CoopShopZones.Length; i++)
            {
                ShopInteractZone z = CoopShopZones[i];
                if (z.Kind != CoopShopKind.AmmuNation) continue;
                float r = z.Radius + extraMargin;
                float dx = pos.X - z.X, dy = pos.Y - z.Y, dz = pos.Z - z.Z;
                if (dx * dx + dy * dy + dz * dz <= r * r) return true;
            }
            return false;
        }

        // All GTA V Story Mode shops, bars, car washes, masks & safehouses where Partners can press E directly
        // as their Online character without ever morphing into Michael/Franklin/Trevor.
        private static readonly ShopInteractZone[] CoopShopZones = new ShopInteractZone[]
        {
            // All 11 Ammu-Nations (including Sandy Shores!)
            new ShopInteractZone(22.0f, -1107.0f, 29.8f, 11f, CoopShopKind.AmmuNation),
            new ShopInteractZone(810.0f, -2157.0f, 29.6f, 11f, CoopShopKind.AmmuNation),
            new ShopInteractZone(252.0f, -50.0f, 69.9f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(842.0f, -1033.0f, 28.2f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(-662.0f, -935.0f, 21.8f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(-1306.0f, -394.0f, 36.7f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(-3172.0f, 1088.0f, 20.8f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(-1117.0f, 2698.0f, 18.6f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(1693.0f, 3760.0f, 34.7f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(-330.0f, 6084.0f, 31.5f, 10f, CoopShopKind.AmmuNation),
            new ShopInteractZone(2567.0f, 294.0f, 108.7f, 10f, CoopShopKind.AmmuNation),
            // Los Santos Customs, Beeker's Garage & Benny's (generous radius so driveway & bay both trigger)
            new ShopInteractZone(-356.0f, -134.0f, 39.0f, 22f, CoopShopKind.LSCustoms),
            new ShopInteractZone(731.0f, -1088.0f, 22.2f, 22f, CoopShopKind.LSCustoms),
            new ShopInteractZone(-1155.0f, -2007.0f, 13.2f, 22f, CoopShopKind.LSCustoms),
            new ShopInteractZone(1175.0f, 2640.0f, 37.8f, 22f, CoopShopKind.LSCustoms),
            new ShopInteractZone(110.0f, 6626.0f, 31.8f, 22f, CoopShopKind.LSCustoms),
            new ShopInteractZone(-211.0f, -1324.0f, 30.9f, 22f, CoopShopKind.LSCustoms),
            // Car Washes (Strawberry & Little Seoul)
            new ShopInteractZone(26.5f, -1391.9f, 29.3f, 10f, CoopShopKind.CarWash),
            new ShopInteractZone(-699.6f, -933.0f, 19.0f, 10f, CoopShopKind.CarWash),
            // 24/7, LTD Gasoline & Rob's Liquor
            new ShopInteractZone(25.0f, -1347.0f, 29.5f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-48.0f, -1757.0f, 29.4f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-707.0f, -914.0f, 19.2f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-1222.0f, -907.0f, 12.3f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-1487.0f, -379.0f, 40.2f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(1135.0f, -982.0f, 46.4f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(374.0f, 326.0f, 103.6f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(1163.0f, -323.0f, 69.2f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(2557.0f, 382.0f, 108.6f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-3039.0f, 585.0f, 7.9f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(-3242.0f, 1001.0f, 12.8f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(547.0f, 2671.0f, 42.2f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(1961.0f, 3740.0f, 32.3f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(1698.0f, 4924.0f, 42.1f, 9f, CoopShopKind.Convenience),
            new ShopInteractZone(1729.0f, 6414.0f, 35.0f, 9f, CoopShopKind.Convenience),
            // Vespucci Movie Masks
            new ShopInteractZone(-1338.1f, -1278.2f, 4.9f, 7f, CoopShopKind.Masks),
            // Vanilla Unicorn & Story Mode Bars
            new ShopInteractZone(129.2f, -1283.9f, 29.3f, 8f, CoopShopKind.Bar),
            new ShopInteractZone(1983.5f, 3053.5f, 47.2f, 9f, CoopShopKind.Bar),
            new ShopInteractZone(-561.7f, 286.6f, 82.2f, 9f, CoopShopKind.Bar),
            new ShopInteractZone(-302.5f, 6260.4f, 31.5f, 9f, CoopShopKind.Bar),
            new ShopInteractZone(-2195.8f, 4291.7f, 49.2f, 9f, CoopShopKind.Bar),
            new ShopInteractZone(-1393.0f, -606.7f, 30.3f, 10f, CoopShopKind.Bar),
            // Story Mode Safehouses (Wardrobe, Rest/Heal, Drinks & Bong/Relax!)
            new ShopInteractZone(-806.5f, 175.0f, 72.8f, 9f, CoopShopKind.Safehouse),    // Michael's Mansion interior
            new ShopInteractZone(-14.3f, -1434.5f, 31.1f, 7f, CoopShopKind.Safehouse),   // Franklin's Aunt Denise's
            new ShopInteractZone(3.7f, 528.7f, 174.6f, 10f, CoopShopKind.Safehouse),     // Franklin's Vinewood Hills
            new ShopInteractZone(1975.0f, 3818.5f, 33.4f, 7f, CoopShopKind.Safehouse),   // Trevor's Trailer
            new ShopInteractZone(-1150.7f, -1520.7f, 10.6f, 7f, CoopShopKind.Safehouse), // Floyd's Apartment
            new ShopInteractZone(96.0f, -1291.5f, 29.3f, 6f, CoopShopKind.Safehouse),    // Vanilla Unicorn Office
            // Clothing Stores, Barbers & Tattoo Parlors -> open F6 Character Studio directly!
            new ShopInteractZone(75.0f, -1392.0f, 29.4f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-710.0f, -153.0f, 37.4f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-163.0f, -303.0f, 39.7f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(425.0f, -806.0f, 29.5f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-822.0f, -1073.0f, 11.3f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-1450.0f, -237.0f, 49.8f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(4.0f, 6512.0f, 31.9f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(125.0f, -223.0f, 54.6f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1693.0f, 4822.0f, 42.1f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(615.0f, 2762.0f, 42.1f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1196.0f, 2709.0f, 38.2f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-1193.0f, -772.0f, 17.3f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-3170.0f, 1044.0f, 20.9f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-1101.0f, 2710.0f, 19.1f, 10f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-814.0f, -183.0f, 37.6f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(136.0f, -1708.0f, 29.3f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-1282.0f, -1117.0f, 7.0f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1931.0f, 3729.0f, 32.8f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1212.0f, -472.0f, 66.2f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-32.0f, -152.0f, 57.1f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-278.0f, 6228.0f, 31.7f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1322.0f, -1651.0f, 52.3f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-1153.0f, -1425.0f, 4.9f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(322.0f, 180.0f, 103.6f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-3170.0f, 1075.0f, 20.8f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(1864.0f, 3747.0f, 33.0f, 8f, CoopShopKind.WardrobeStudio),
            new ShopInteractZone(-293.0f, 6200.0f, 31.5f, 8f, CoopShopKind.WardrobeStudio)
        };

        private static readonly ShopWeaponDef[] ShopCatalogWeapons = new ShopWeaponDef[]
        {
            // Pistols
            new ShopWeaponDef("Pistol", WeaponHash.Pistol, 350, 120),
            new ShopWeaponDef("Combat Pistol", WeaponHash.CombatPistol, 600, 120),
            new ShopWeaponDef("AP Pistol", WeaponHash.APPistol, 1000, 180),
            new ShopWeaponDef("Pistol .50", WeaponHash.Pistol50, 1200, 90),
            new ShopWeaponDef("Heavy Pistol", WeaponHash.HeavyPistol, 950, 120),
            new ShopWeaponDef("SNS Pistol", WeaponHash.SNSPistol, 450, 120),
            new ShopWeaponDef("Vintage Pistol", WeaponHash.VintagePistol, 750, 120),
            new ShopWeaponDef("Heavy Revolver", WeaponHash.Revolver, 1400, 72),
            new ShopWeaponDef("Marksman Pistol", WeaponHash.MarksmanPistol, 1100, 48),
            new ShopWeaponDef("Ceramic Pistol", "WEAPON_CERAMICPISTOL", 1300, 120),
            new ShopWeaponDef("WM 29 Pistol", "WEAPON_PISTOLXM3", 1450, 120),
            new ShopWeaponDef("Flare Gun", WeaponHash.FlareGun, 350, 20),
            new ShopWeaponDef("Stun Gun", WeaponHash.StunGun, 200, 1),
            // SMGs & MGs
            new ShopWeaponDef("Micro SMG", WeaponHash.MicroSMG, 850, 240),
            new ShopWeaponDef("SMG", WeaponHash.SMG, 1300, 240),
            new ShopWeaponDef("Assault SMG", WeaponHash.AssaultSMG, 1800, 240),
            new ShopWeaponDef("Combat PDW", WeaponHash.CombatPDW, 1950, 240),
            new ShopWeaponDef("Machine Pistol", WeaponHash.MachinePistol, 1100, 240),
            new ShopWeaponDef("Mini SMG", WeaponHash.MiniSMG, 1200, 240),
            new ShopWeaponDef("Tactical SMG", "WEAPON_TECPISTOL", 2200, 240),
            new ShopWeaponDef("Gusenberg Sweeper", WeaponHash.Gusenberg, 2400, 300),
            new ShopWeaponDef("MG", WeaponHash.MG, 2500, 300),
            new ShopWeaponDef("Combat MG", WeaponHash.CombatMG, 3500, 300),
            // Shotguns
            new ShopWeaponDef("Pump Shotgun", WeaponHash.PumpShotgun, 550, 64),
            new ShopWeaponDef("Sawed-Off Shotgun", WeaponHash.SawnOffShotgun, 600, 64),
            new ShopWeaponDef("Assault Shotgun", WeaponHash.AssaultShotgun, 1800, 96),
            new ShopWeaponDef("Bullpup Shotgun", WeaponHash.BullpupShotgun, 1100, 64),
            new ShopWeaponDef("Heavy Shotgun", WeaponHash.HeavyShotgun, 2100, 80),
            new ShopWeaponDef("Sweeper Shotgun", WeaponHash.SweeperShotgun, 1500, 80),
            new ShopWeaponDef("Combat Shotgun", "WEAPON_COMBATSHOTGUN", 2400, 80),
            new ShopWeaponDef("Musket", WeaponHash.Musket, 900, 40),
            // Rifles
            new ShopWeaponDef("Assault Rifle", WeaponHash.AssaultRifle, 1400, 240),
            new ShopWeaponDef("Carbine Rifle", WeaponHash.CarbineRifle, 2100, 240),
            new ShopWeaponDef("Advanced Rifle", WeaponHash.AdvancedRifle, 2800, 240),
            new ShopWeaponDef("Special Carbine", WeaponHash.SpecialCarbine, 2900, 240),
            new ShopWeaponDef("Bullpup Rifle", WeaponHash.BullpupRifle, 2600, 240),
            new ShopWeaponDef("Compact Rifle", WeaponHash.CompactRifle, 1750, 240),
            new ShopWeaponDef("Service Carbine", "WEAPON_TACTICALRIFLE", 3400, 240),
            new ShopWeaponDef("Heavy Rifle", "WEAPON_HEAVYRIFLE", 3300, 240),
            new ShopWeaponDef("Military Rifle", "WEAPON_MILITARYRIFLE", 3500, 240),
            new ShopWeaponDef("Battle Rifle", "WEAPON_BATTLERIFLE", 3600, 240),
            // Sniper Rifles
            new ShopWeaponDef("Sniper Rifle", WeaponHash.SniperRifle, 5000, 40),
            new ShopWeaponDef("Heavy Sniper", WeaponHash.HeavySniper, 9500, 30),
            new ShopWeaponDef("Marksman Rifle", WeaponHash.MarksmanRifle, 7000, 48),
            new ShopWeaponDef("Precision Rifle", "WEAPON_PRECISIONRIFLE", 6500, 40),
            // Heavy & Throwables
            new ShopWeaponDef("Grenade Launcher", WeaponHash.GrenadeLauncher, 8000, 10),
            new ShopWeaponDef("Compact Grenade Launcher", WeaponHash.CompactGrenadeLauncher, 7200, 10),
            new ShopWeaponDef("RPG", WeaponHash.RPG, 10000, 8),
            new ShopWeaponDef("Homing Launcher", WeaponHash.HomingLauncher, 12000, 6),
            new ShopWeaponDef("Minigun", WeaponHash.Minigun, 15000, 1000),
            new ShopWeaponDef("Firework Launcher", WeaponHash.Firework, 4000, 10),
            new ShopWeaponDef("Grenade (x5)", WeaponHash.Grenade, 250, 5),
            new ShopWeaponDef("Sticky Bomb (x5)", WeaponHash.StickyBomb, 600, 5),
            new ShopWeaponDef("Proximity Mine (x5)", WeaponHash.ProximityMine, 750, 5),
            new ShopWeaponDef("Pipe Bomb (x5)", WeaponHash.PipeBomb, 450, 5),
            new ShopWeaponDef("Tear Gas (x5)", WeaponHash.BZGas, 200, 5),
            new ShopWeaponDef("Molotov (x5)", WeaponHash.Molotov, 200, 5),
            new ShopWeaponDef("Jerry Can", WeaponHash.PetrolCan, 100, 4500),
            // Melee
            new ShopWeaponDef("Knife", WeaponHash.Knife, 100, 1),
            new ShopWeaponDef("Nightstick", WeaponHash.Nightstick, 100, 1),
            new ShopWeaponDef("Baseball Bat", WeaponHash.Bat, 100, 1),
            new ShopWeaponDef("Crowbar", WeaponHash.Crowbar, 100, 1),
            new ShopWeaponDef("Flashlight", WeaponHash.Flashlight, 100, 1),
            new ShopWeaponDef("Hatchet", WeaponHash.Hatchet, 150, 1),
            new ShopWeaponDef("Machete", WeaponHash.Machete, 150, 1),
            new ShopWeaponDef("Switchblade", WeaponHash.SwitchBlade, 150, 1),
            new ShopWeaponDef("Knuckle Duster", WeaponHash.KnuckleDuster, 150, 1)
        };

        private static readonly string[] WeaponTintNames = new string[]
        {
            "Black", "Green", "Gold", "Pink", "Army", "LSPD", "Orange", "Platinum"
        };

        private ObjectPool _shopPool = null;
        private NativeMenu _ammuMenu = null;
        private NativeMenu _ammuWeaponsMenu = null;
        private NativeMenu _ammuOwnedMenu = null;
        private NativeMenu _ammuAttachMenu = null;
        private NativeMenu _convMenu = null;
        private CoopWorldInteractions _worldInteractions = null;
        private uint _selectedCustomizeWeaponHash = 0u;
        private CoopShopKind _activeShopKind = CoopShopKind.None;
        private int _activeShopZoneIdx = -1;

        // Script lifecycle & networking state (role state read from single owner RoleSessionController via CoopSessionBus)
        private bool _running = false;
        private bool _roleKnown => CoopSessionBus.RoleSession != null && CoopSessionBus.RoleSession.RoleKnown;
        private bool _isHostRole => CoopSessionBus.RoleSession != null && CoopSessionBus.RoleSession.IsHost;
        private int _currentHostPlayerId => CoopSessionBus.RoleSession != null ? CoopSessionBus.RoleSession.CurrentHostPlayerId : 0;
        private bool _profileRequested = false;
        private bool _profileLoadedFromServer = false;
        private int _reqAttempts = 0;

        private void RequestShopPurchase(int price, Action onApproved)
        {
            if (onApproved == null) return;
            if (price <= 0)
            {
                onApproved();
                return;
            }

            if (!_isHostRole)
            {
                Action<int, Action, Action<string>> purchase = CoopSessionBus.RequestPartnerShopPurchase;
                if (purchase == null)
                {
                    Notification.PostTicker("~r~Shop purchase declined:~w~ Session not ready.", false);
                    return;
                }
                purchase(
                    price,
                    onApproved,
                    reason => Notification.PostTicker("~r~Shop purchase declined:~w~ " + reason, false));
                return;
            }

            if (Game.Player.Money >= price)
            {
                Game.Player.Money -= price;
                onApproved();
                return;
            }
            Notification.PostTicker("~r~Not enough cash!~w~ Need ~g~$" + price, false);
        }

        private void EnsureShopMenusInitialized()
        {
            if (_shopPool != null) return;
            _shopPool = new ObjectPool();
            _worldInteractions = new CoopWorldInteractions(RequestShopPurchase, OpenStudio);

            BuildAmmuNationMenus();
            BuildConvenienceStoreMenu();
            _worldInteractions.RegisterMenus(_shopPool);

            _shopPool.Add(_ammuMenu);
            _shopPool.Add(_ammuWeaponsMenu);
            _shopPool.Add(_ammuOwnedMenu);
            _shopPool.Add(_ammuAttachMenu);
            _shopPool.Add(_convMenu);
        }

        private void BuildAmmuNationMenus()
        {
            _ammuMenu = new NativeMenu("AMMU-NATION", "Co-op Weapons, Ammo & Attachments");
            _ammuWeaponsMenu = new NativeMenu("AMMU-NATION", "Buy Weapons");
            _ammuOwnedMenu = new NativeMenu("AMMU-NATION", "Select Owned Weapon to Customize");
            _ammuAttachMenu = new NativeMenu("AMMU-NATION", "Attachments & Tints");

            NativeItem refillItem = new NativeItem("Refill All Ammo", "Restock ammo on every weapon you own.", "$150");
            refillItem.Activated += (s, a) => RequestShopPurchase(150, () =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                List<SavedWeaponEntry> owned = PlayerModelService.SnapshotPedWeapons(me);
                for (int i = 0; i < owned.Count; i++)
                {
                    OutputArgument maxArg = new OutputArgument();
                    int maxAmmo = 250;
                    if (Function.Call<bool>(Hash.GET_MAX_AMMO, me.Handle, owned[i].WeaponHash, maxArg))
                    {
                        int m = maxArg.GetResult<int>();
                        if (m > 0) maxAmmo = m;
                    }
                    Function.Call(Hash.SET_PED_AMMO, me.Handle, owned[i].WeaponHash, maxAmmo);
                }
                CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                Notification.PostTicker("~g~Ammu-Nation:~w~ Refilled ammo for all weapons!", false);
            });
            _ammuMenu.Add(refillItem);

            NativeItem armorItem = new NativeItem("Super Heavy Armor", "Restore body armor to 100%.", "$500");
            armorItem.Activated += (s, a) => RequestShopPurchase(500, () =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                me.Armor = 100;
                Notification.PostTicker("~g~Ammu-Nation:~w~ Equipped Super Heavy Armor!", false);
            });
            _ammuMenu.Add(armorItem);

            NativeItem chuteItem = new NativeItem("Parachute", "Equip a reserve parachute.", "$500");
            chuteItem.Activated += (s, a) => RequestShopPurchase(500, () =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                Function.Call(Hash.GIVE_WEAPON_TO_PED, me.Handle, unchecked((uint)WeaponHash.Parachute), 1, false, false);
                CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                Notification.PostTicker("~g~Ammu-Nation:~w~ Equipped Parachute!", false);
            });
            _ammuMenu.Add(chuteItem);

            NativeSubmenuItem buySub = _ammuMenu.AddSubMenu(_ammuWeaponsMenu);
            buySub.Title = "Buy Weapons";
            buySub.Description = "Pistols, SMGs, Shotguns, Rifles, Snipers, Heavy & Melee.";

            NativeSubmenuItem ownedSub = _ammuMenu.AddSubMenu(_ammuOwnedMenu);
            ownedSub.Title = "Attachments & Tints (All Owned Guns)";
            ownedSub.Description = "Pick ANY weapon you own to equip suppressors, scopes, extended/drum mags, grips, flashlights & tints.";
            ownedSub.Activated += (s, a) => RebuildOwnedWeaponsCustomizeList();

            PopulateAmmuWeaponsCatalog();
        }

        private void PopulateAmmuWeaponsCatalog()
        {
            for (int i = 0; i < ShopCatalogWeapons.Length; i++)
            {
                ShopWeaponDef def = ShopCatalogWeapons[i];
                if (def.Hash == 0) continue;
                NativeItem wItem = new NativeItem(def.Name, "Purchase or top off ammo for " + def.Name + ".", "$" + def.Price);
                wItem.Activated += (s, a) =>
                {
                    Ped checkPed = Game.Player.Character;
                    if (checkPed == null || !checkPed.Exists()) return;
                    bool already = Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, checkPed.Handle, def.Hash, false);
                    int cost = already ? Math.Min(def.Price, 200) : def.Price;
                    RequestShopPurchase(cost, () =>
                    {
                        Ped me = Game.Player.Character;
                        if (me == null || !me.Exists()) return;
                        Function.Call(Hash.GIVE_WEAPON_TO_PED, me.Handle, def.Hash, def.DefaultAmmo, false, true);
                        Function.Call(Hash.SET_CURRENT_PED_WEAPON, me.Handle, def.Hash, true);
                        CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                        Notification.PostTicker("~g~Ammu-Nation:~w~ " + (already ? "Restocked " : "Purchased ") + def.Name + "!", false);
                    });
                };
                _ammuWeaponsMenu.Add(wItem);
            }
        }

        private void RebuildOwnedWeaponsCustomizeList()
        {
            if (_ammuOwnedMenu == null) return;
            _ammuOwnedMenu.Clear();

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            uint heldHash = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, me.Handle);
            List<SavedWeaponEntry> owned = PlayerModelService.SnapshotPedWeapons(me);
            var customizable = new List<SavedWeaponEntry>();
            for (int i = 0; i < owned.Count; i++)
            {
                uint wh = owned[i].WeaponHash;
                if (PlayerModelService.GetCandidateComponentsForWeapon(wh).Length > 0)
                {
                    customizable.Add(owned[i]);
                }
            }

            if (customizable.Count == 0)
            {
                _ammuOwnedMenu.Add(new NativeItem("No customizable guns owned", "Buy a firearm in 'Buy Weapons' first."));
                return;
            }

            // Show currently held weapon first, then alphabetical by weapon name
            customizable.Sort((a, b) =>
            {
                bool aHeld = a.WeaponHash == heldHash;
                bool bHeld = b.WeaponHash == heldHash;
                if (aHeld != bHeld) return aHeld ? -1 : 1;
                return string.Compare(
                    PlayerModelService.GetFriendlyWeaponName(a.WeaponHash),
                    PlayerModelService.GetFriendlyWeaponName(b.WeaponHash),
                    StringComparison.OrdinalIgnoreCase);
            });

            for (int i = 0; i < customizable.Count; i++)
            {
                uint wh = customizable[i].WeaponHash;
                string wName = PlayerModelService.GetFriendlyWeaponName(wh);
                int eqCount = customizable[i].Components != null ? customizable[i].Components.Count : 0;
                string title = (wh == heldHash) ? (wName + " [Held]") : wName;
                NativeSubmenuItem item = _ammuOwnedMenu.AddSubMenu(_ammuAttachMenu);
                item.Title = title;
                item.Description = "Customize all attachments & tint for " + wName + ".";
                item.AltTitle = eqCount + " mods";
                item.Activated += (s, a) =>
                {
                    _selectedCustomizeWeaponHash = wh;
                    RebuildWeaponAttachmentsMenu(wh);
                };
            }
        }

        private void RebuildWeaponAttachmentsMenu(uint weaponHash)
        {
            if (_ammuAttachMenu == null) return;
            _ammuAttachMenu.Clear();

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || weaponHash == 0) return;

            string weaponName = PlayerModelService.GetFriendlyWeaponName(weaponHash);
            _ammuAttachMenu.Name = weaponName + " Mods";

            // 1. Weapon Tint selector
            int curTint = Clamp(Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, me.Handle, weaponHash), 0, WeaponTintNames.Length - 1);
            NativeListItem<string> tintList = new NativeListItem<string>("Weapon Tint ($200)", "Press Enter to apply tint to " + weaponName + ".", WeaponTintNames);
            tintList.SelectedIndex = curTint;
            tintList.Activated += (s, a) =>
            {
                int selectedTint = tintList.SelectedIndex;
                RequestShopPurchase(200, () =>
                {
                    Ped p = Game.Player.Character;
                    if (p == null || !p.Exists()) return;
                    Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, p.Handle, weaponHash, selectedTint);
                    CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                    Notification.PostTicker("~g~Ammu-Nation:~w~ Applied " + WeaponTintNames[selectedTint] + " tint to " + weaponName + "!", false);
                });
            };
            _ammuAttachMenu.Add(tintList);

            List<WeaponAttachmentInfo> available = PlayerModelService.GetValidAttachmentsForWeapon(weaponHash);
            if (available.Count == 0)
            {
                _ammuAttachMenu.Add(new NativeItem("No attachments for this weapon", "Switch to another firearm to add scopes, suppressors, grips, or mags."));
                return;
            }

            // 2. 1-Click "Equip All Best Attachments" bundle (Suppressor + Best Scope + Largest Mag + Flashlight + Grip + Heavy Barrel)
            List<WeaponAttachmentInfo> bestBundle = WeaponAttachmentCatalog.SelectBestAttachmentsPerSlot(available);
            var itemRefs = new List<KeyValuePair<WeaponAttachmentInfo, NativeItem>>(available.Count);
            if (bestBundle.Count > 0)
            {
                AddBestAttachmentsBundleItem(me, weaponHash, weaponName, bestBundle, itemRefs);
            }

            // 3. Individual categorized attachments (stock defaults free/safe; live status refresh across mutually exclusive slots!)
            for (int i = 0; i < available.Count; i++)
            {
                WeaponAttachmentInfo info = available[i];
                bool hasComp = Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, me.Handle, weaponHash, info.Hash);
                string label = WeaponAttachmentCatalog.GetSlotTag(info.Slot) + " " + info.DisplayName;
                string badge = FormatAttachmentBadge(info, hasComp);
                string desc = info.IsStockDefault
                    ? "Restore factory default part (free)."
                    : "Press Enter to equip or remove " + info.DisplayName + ".";

                NativeItem cItem = new NativeItem(label, desc, badge);
                itemRefs.Add(new KeyValuePair<WeaponAttachmentInfo, NativeItem>(info, cItem));
                cItem.Activated += (s, a) => HandleAttachmentToggle(weaponHash, info, itemRefs);
                _ammuAttachMenu.Add(cItem);
            }
        }

        private void AddBestAttachmentsBundleItem(
            Ped me,
            uint weaponHash,
            string weaponName,
            List<WeaponAttachmentInfo> bestBundle,
            List<KeyValuePair<WeaponAttachmentInfo, NativeItem>> itemRefs)
        {
            int missing = 0;
            for (int i = 0; i < bestBundle.Count; i++)
            {
                if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, me.Handle, weaponHash, bestBundle[i].Hash))
                {
                    missing++;
                }
            }

            int bundlePrice = missing * 250;
            string priceBadge = missing == 0 ? "~g~Maxed" : ("$" + bundlePrice);
            NativeItem bundleItem = new NativeItem(
                "Equip All Best Attachments",
                "Installs top Suppressor, Scope, Extended/Drum Mag, Flashlight, Grip & Barrel for " + weaponName + ".",
                priceBadge);
            bundleItem.Activated += (s, a) =>
            {
                Ped p = Game.Player.Character;
                if (p == null || !p.Exists()) return;
                var toBuy = new List<WeaponAttachmentInfo>();
                for (int i = 0; i < bestBundle.Count; i++)
                {
                    if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, p.Handle, weaponHash, bestBundle[i].Hash))
                    {
                        toBuy.Add(bestBundle[i]);
                    }
                }
                if (toBuy.Count == 0)
                {
                    Notification.PostTicker("~g~Ammu-Nation:~w~ " + weaponName + " already has all best attachments!", false);
                    return;
                }
                RequestShopPurchase(toBuy.Count * 250, () =>
                {
                    Ped activePed = Game.Player.Character;
                    if (activePed == null || !activePed.Exists()) return;
                    for (int k = 0; k < toBuy.Count; k++)
                    {
                        Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, activePed.Handle, weaponHash, toBuy[k].Hash);
                    }
                    bundleItem.AltTitle = "~g~Maxed";
                    RefreshAttachmentBadges(activePed, weaponHash, itemRefs);
                    CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                    Notification.PostTicker("~g~Ammu-Nation:~w~ Equipped " + toBuy.Count + " top attachments on " + weaponName + "!", false);
                });
            };
            _ammuAttachMenu.Add(bundleItem);
        }

        private void HandleAttachmentToggle(
            uint weaponHash,
            WeaponAttachmentInfo info,
            List<KeyValuePair<WeaponAttachmentInfo, NativeItem>> itemRefs)
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.Exists()) return;

            bool nowHas = Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, p.Handle, weaponHash, info.Hash);
            if (info.IsStockDefault)
            {
                Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, p.Handle, weaponHash, info.Hash);
                RefreshAttachmentBadges(p, weaponHash, itemRefs);
                CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                Notification.PostTicker("~y~Ammu-Nation:~w~ Restored " + info.DisplayName + ".", false);
                return;
            }

            if (nowHas)
            {
                Function.Call(Hash.REMOVE_WEAPON_COMPONENT_FROM_PED, p.Handle, weaponHash, info.Hash);
                RefreshAttachmentBadges(p, weaponHash, itemRefs);
                CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                Notification.PostTicker("~y~Ammu-Nation:~w~ Removed " + info.DisplayName + ".", false);
                return;
            }

            RequestShopPurchase(350, () =>
            {
                Ped activePed = Game.Player.Character;
                if (activePed == null || !activePed.Exists()) return;
                Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, activePed.Handle, weaponHash, info.Hash);
                RefreshAttachmentBadges(activePed, weaponHash, itemRefs);
                CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                Notification.PostTicker("~g~Ammu-Nation:~w~ Equipped " + info.DisplayName + "!", false);
            });
        }

        private static string FormatAttachmentBadge(WeaponAttachmentInfo info, bool equipped)
        {
            if (equipped) return "~g~Equipped";
            return info.IsStockDefault ? "Free" : "$350";
        }

        private static void RefreshAttachmentBadges(Ped ped, uint weaponHash, List<KeyValuePair<WeaponAttachmentInfo, NativeItem>> itemRefs)
        {
            if (ped == null || !ped.Exists() || itemRefs == null) return;
            for (int i = 0; i < itemRefs.Count; i++)
            {
                WeaponAttachmentInfo info = itemRefs[i].Key;
                bool hasComp = Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, ped.Handle, weaponHash, info.Hash);
                itemRefs[i].Value.AltTitle = FormatAttachmentBadge(info, hasComp);
            }
        }

        private void BuildConvenienceStoreMenu()
        {
            _convMenu = new NativeMenu("STORE COUNTER", "Snacks, Drinks & Supplies");

            AddStoreConsumable("P's & Q's", "Quick candy snack (+30 HP).", 5, 30, "WORLD_HUMAN_STAND_IMPATIENT");
            AddStoreConsumable("EgoChaser Bar", "Protein bar (+50 HP).", 10, 50, "WORLD_HUMAN_STAND_IMPATIENT");
            AddStoreConsumable("eCola / Sprunk", "Cold soda (+35 HP).", 5, 35, "WORLD_HUMAN_DRINKING");
            AddStoreConsumable("Pißwasser Beer", "Cold beer (+40 HP).", 15, 40, "WORLD_HUMAN_PARTYING");
            AddStoreConsumable("Full Meal & Drinks", "Restore health to 100%.", 25, 200, "WORLD_HUMAN_DRINKING");

            NativeItem storeArmor = new NativeItem("Light Body Armor", "Add +50 body armor.", "$250");
            storeArmor.Activated += (s, a) => RequestShopPurchase(250, () =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                me.Armor = Math.Min(100, me.Armor + 50);
                Notification.PostTicker("~g~Store:~w~ Equipped Light Body Armor!", false);
            });
            _convMenu.Add(storeArmor);

            NativeItem heavyArmor = new NativeItem("Super Heavy Armor", "Restore body armor to 100%.", "$500");
            heavyArmor.Activated += (s, a) => RequestShopPurchase(500, () =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                me.Armor = 100;
                Notification.PostTicker("~g~Store:~w~ Equipped Super Heavy Armor!", false);
            });
            _convMenu.Add(heavyArmor);
        }

        private void AddStoreConsumable(string title, string desc, int price, int heal, string scenario)
        {
            NativeItem item = new NativeItem(title, desc, "$" + price);
            item.Activated += (s, a) => RequestShopPurchase(price, () =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                me.Health = Math.Min(me.MaxHealth, me.Health + heal);
                CoopWorldInteractions.PlayBriefActionScenario(me, scenario, 2500);
                Notification.PostTicker("~g~Store:~w~ Enjoyed " + title + "!", false);
            });
            _convMenu.Add(item);
        }

        private void TickCoopShops()
        {
            Ped me = Game.Player.Character;
            bool inCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            if (me == null || !me.Exists() || me.IsDead || !Game.Player.IsAlive || inCutscene)
            {
                if (_shopPool != null && _shopPool.AreAnyVisible) _shopPool.HideAll();
                _activeShopKind = CoopShopKind.None;
                _activeShopZoneIdx = -1;
                return;
            }

            if (_shopPool != null && _shopPool.AreAnyVisible)
            {
                CloseShopMenuIfWalkedAway(me);
                return;
            }

            bool studioVisible = _studioPool != null && _studioPool.AreAnyVisible;
            bool isFreeAiming = Function.Call<bool>(Hash.IS_PLAYER_FREE_AIMING, Game.Player.Handle);
            if (!WorldInteractionPolicy.CanShowInteractionPrompt(
                    me.IsDead, inCutscene, studioVisible, API.IsChatFocused, me.IsShooting, isFreeAiming))
            {
                return;
            }

            if (TryFindActiveShopZone(me, out int foundIdx, out CoopShopKind foundKind))
            {
                _activeShopZoneIdx = foundIdx;
                _activeShopKind = foundKind;
                ShowShopPromptAndHandlePress(foundKind);
                return;
            }

            _activeShopZoneIdx = -1;
            _activeShopKind = CoopShopKind.None;
            EnsureShopMenusInitialized();
            _worldInteractions?.TickDynamicWorldPropInteraction(me, DateTime.UtcNow);
        }

        private void CloseShopMenuIfWalkedAway(Ped me)
        {
            if (_activeShopZoneIdx < 0 || _activeShopZoneIdx >= CoopShopZones.Length) return;
            ShopInteractZone az = CoopShopZones[_activeShopZoneIdx];
            float dx = me.Position.X - az.X;
            float dy = me.Position.Y - az.Y;
            float dz = me.Position.Z - az.Z;
            float maxR = az.Radius + 8f;
            if (dx * dx + dy * dy + dz * dz > maxR * maxR)
            {
                _shopPool.HideAll();
            }
        }

        private bool TryFindActiveShopZone(Ped me, out int foundIdx, out CoopShopKind foundKind)
        {
            GTA.Math.Vector3 pos = me.Position;
            bool inVeh = me.IsInVehicle();
            foundIdx = -1;
            foundKind = CoopShopKind.None;

            for (int i = 0; i < CoopShopZones.Length; i++)
            {
                ShopInteractZone z = CoopShopZones[i];
                float dx = pos.X - z.X;
                float dy = pos.Y - z.Y;
                float dz = pos.Z - z.Z;
                if (dx * dx + dy * dy + dz * dz > z.Radius * z.Radius) continue;

                bool vehicleOnly = z.Kind == CoopShopKind.LSCustoms || z.Kind == CoopShopKind.CarWash;
                if (vehicleOnly && !inVeh) continue;
                if (!vehicleOnly && inVeh) continue;

                foundIdx = i;
                foundKind = z.Kind;
                return true;
            }
            return false;
        }

        private void ShowShopPromptAndHandlePress(CoopShopKind kind)
        {
            string prompt = GetShopZonePrompt(kind);
            if (!string.IsNullOrEmpty(prompt))
            {
                Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, prompt);
                Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, false, -1);
            }

            bool pressedE = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 51) ||
                            Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 51);
            if (!pressedE) return;

            if (kind == CoopShopKind.WardrobeStudio || kind == CoopShopKind.Masks)
            {
                OpenStudio();
                return;
            }

            EnsureShopMenusInitialized();
            if (kind == CoopShopKind.AmmuNation && _ammuMenu != null) _ammuMenu.Visible = true;
            else if (kind == CoopShopKind.LSCustoms) _worldInteractions?.OpenLsc();
            else if (kind == CoopShopKind.Convenience && _convMenu != null) _convMenu.Visible = true;
            else if (kind == CoopShopKind.CarWash) _worldInteractions?.TriggerCarWash();
            else if (kind == CoopShopKind.Bar) _worldInteractions?.OpenBar();
            else if (kind == CoopShopKind.Safehouse) _worldInteractions?.OpenSafehouse();
        }

        private static string GetShopZonePrompt(CoopShopKind kind)
        {
            switch (kind)
            {
                case CoopShopKind.AmmuNation: return "Press ~INPUT_CONTEXT~ to browse weapons & attachments at Ammu-Nation";
                case CoopShopKind.LSCustoms: return "Press ~INPUT_CONTEXT~ to customize vehicle at Los Santos Customs";
                case CoopShopKind.Convenience: return "Press ~INPUT_CONTEXT~ to buy snacks, drinks & supplies";
                case CoopShopKind.WardrobeStudio: return "Press ~INPUT_CONTEXT~ to customize your look in Character Studio";
                case CoopShopKind.Masks: return "Press ~INPUT_CONTEXT~ to browse masks in Character Studio";
                case CoopShopKind.CarWash: return "Press ~INPUT_CONTEXT~ to wash & wax vehicle ($15)";
                case CoopShopKind.Bar: return "Press ~INPUT_CONTEXT~ to order a drink at the bar";
                case CoopShopKind.Safehouse: return "Press ~INPUT_CONTEXT~ to use Safehouse (Wardrobe, Rest, Drinks)";
                default: return "";
            }
        }
    }
}
