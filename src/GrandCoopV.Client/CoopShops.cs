using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows.Forms;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using LemonUI;
using LemonUI.Menus;
using RageCoop.Client;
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
            public WeaponHash Hash;
            public int Price;
            public int DefaultAmmo;
            public ShopWeaponDef(string name, WeaponHash hash, int price, int defaultAmmo)
            {
                Name = name; Hash = hash; Price = price; DefaultAmmo = defaultAmmo;
            }
        }

        // All GTA V Story Mode shops where Partners can press E to shop directly as their Online character
        // (NEVER morphs into Michael/Franklin/Trevor and NEVER gets locked out by SP "shop closed" states!).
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
            // Los Santos Customs, Beeker's Garage & Benny's
            new ShopInteractZone(-356.0f, -134.0f, 39.0f, 18f, CoopShopKind.LSCustoms),
            new ShopInteractZone(731.0f, -1088.0f, 22.2f, 18f, CoopShopKind.LSCustoms),
            new ShopInteractZone(-1155.0f, -2007.0f, 13.2f, 18f, CoopShopKind.LSCustoms),
            new ShopInteractZone(1175.0f, 2640.0f, 37.8f, 18f, CoopShopKind.LSCustoms),
            new ShopInteractZone(110.0f, 6626.0f, 31.8f, 18f, CoopShopKind.LSCustoms),
            new ShopInteractZone(-211.0f, -1324.0f, 30.9f, 18f, CoopShopKind.LSCustoms),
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
            new ShopWeaponDef("Stun Gun", WeaponHash.StunGun, 200, 1),
            // SMGs & MGs
            new ShopWeaponDef("Micro SMG", WeaponHash.MicroSMG, 850, 240),
            new ShopWeaponDef("SMG", WeaponHash.SMG, 1300, 240),
            new ShopWeaponDef("Assault SMG", WeaponHash.AssaultSMG, 1800, 240),
            new ShopWeaponDef("MG", WeaponHash.MG, 2500, 300),
            new ShopWeaponDef("Combat MG", WeaponHash.CombatMG, 3500, 300),
            // Shotguns
            new ShopWeaponDef("Pump Shotgun", WeaponHash.PumpShotgun, 550, 64),
            new ShopWeaponDef("Sawed-Off Shotgun", WeaponHash.SawnOffShotgun, 600, 64),
            new ShopWeaponDef("Assault Shotgun", WeaponHash.AssaultShotgun, 1800, 96),
            new ShopWeaponDef("Bullpup Shotgun", WeaponHash.BullpupShotgun, 1100, 64),
            // Rifles
            new ShopWeaponDef("Assault Rifle", WeaponHash.AssaultRifle, 1400, 240),
            new ShopWeaponDef("Carbine Rifle", WeaponHash.CarbineRifle, 2100, 240),
            new ShopWeaponDef("Advanced Rifle", WeaponHash.AdvancedRifle, 2800, 240),
            new ShopWeaponDef("Special Carbine", WeaponHash.SpecialCarbine, 2900, 240),
            new ShopWeaponDef("Bullpup Rifle", WeaponHash.BullpupRifle, 2600, 240),
            // Sniper Rifles
            new ShopWeaponDef("Sniper Rifle", WeaponHash.SniperRifle, 5000, 40),
            new ShopWeaponDef("Heavy Sniper", WeaponHash.HeavySniper, 9500, 30),
            new ShopWeaponDef("Marksman Rifle", WeaponHash.MarksmanRifle, 7000, 48),
            // Heavy & Throwables
            new ShopWeaponDef("Grenade Launcher", WeaponHash.GrenadeLauncher, 8000, 10),
            new ShopWeaponDef("RPG", WeaponHash.RPG, 10000, 8),
            new ShopWeaponDef("Minigun", WeaponHash.Minigun, 15000, 1000),
            new ShopWeaponDef("Grenade (x5)", WeaponHash.Grenade, 250, 5),
            new ShopWeaponDef("Sticky Bomb (x5)", WeaponHash.StickyBomb, 600, 5),
            new ShopWeaponDef("Tear Gas (x5)", WeaponHash.BZGas, 200, 5),
            new ShopWeaponDef("Molotov (x5)", WeaponHash.Molotov, 200, 5),
            // Melee
            new ShopWeaponDef("Knife", WeaponHash.Knife, 100, 1),
            new ShopWeaponDef("Nightstick", WeaponHash.Nightstick, 100, 1),
            new ShopWeaponDef("Baseball Bat", WeaponHash.Bat, 100, 1),
            new ShopWeaponDef("Crowbar", WeaponHash.Crowbar, 100, 1),
            new ShopWeaponDef("Flashlight", WeaponHash.Flashlight, 100, 1)
        };

        private static readonly string[] WeaponTintNames = new string[]
        {
            "Black", "Green", "Gold", "Pink", "Army", "LSPD", "Orange", "Platinum"
        };

        private static readonly string[] LscColorNames = new string[]
        {
            "Black", "Graphite", "Silver", "Pure White", "Red", "Torino Red",
            "Dark Blue", "Racing Blue", "Ultra Blue", "Midnight Blue",
            "Racing Green", "Lime Green", "Yellow", "Race Yellow", "Orange",
            "Purple", "Hot Pink", "Gold", "Chrome", "Matte Black"
        };

        private static readonly int[] LscColorIds = new int[]
        {
            0, 1, 4, 111, 27, 28,
            62, 73, 70, 141,
            50, 92, 88, 89, 38,
            145, 135, 158, 120, 12
        };

        private static readonly string[] LscWindowTintNames = new string[]
        {
            "None", "Pure Black (Limo)", "Dark Smoke", "Light Smoke", "Stock", "Green"
        };

        private static readonly int[] LscWindowTintIds = new int[] { 0, 1, 2, 3, 4, 6 };

        private ObjectPool _shopPool = null;
        private NativeMenu _ammuMenu = null;
        private NativeMenu _ammuWeaponsMenu = null;
        private NativeMenu _ammuAttachMenu = null;
        private NativeMenu _lscMenu = null;
        private NativeMenu _convMenu = null;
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

        // NATIVE E-TO-INTERACT CO-OP SHOPS
        // ============================================================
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

        private static string FormatComponentDisplayName(string enumName)
        {
            if (string.IsNullOrEmpty(enumName)) return "Attachment";
            string s = enumName;
            int idx = s.LastIndexOf('_');
            if (idx >= 0 && idx < s.Length - 1)
            {
                // Keep meaningful suffix words from WeaponComponentHash enum names
            }
            StringBuilder sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (i > 0 && char.IsUpper(ch) && !char.IsUpper(s[i - 1]))
                {
                    sb.Append(' ');
                }
                sb.Append(ch);
            }
            string pretty = sb.ToString();
            if (pretty.Length > 34) pretty = pretty.Substring(0, 34);
            return pretty;
        }

        private void EnsureShopMenusInitialized()
        {
            if (_shopPool != null) return;
            _shopPool = new ObjectPool();

            BuildAmmuNationMenus();
            BuildLsCustomsMenu();
            BuildConvenienceStoreMenu();

            _shopPool.Add(_ammuMenu);
            _shopPool.Add(_ammuWeaponsMenu);
            _shopPool.Add(_ammuAttachMenu);
            _shopPool.Add(_lscMenu);
            _shopPool.Add(_convMenu);
        }

        private void BuildAmmuNationMenus()
        {
            _ammuMenu = new NativeMenu("AMMU-NATION", "Co-op Weapons, Ammo & Attachments");
            _ammuWeaponsMenu = new NativeMenu("AMMU-NATION", "Buy Weapons");
            _ammuAttachMenu = new NativeMenu("AMMU-NATION", "Held Weapon Attachments & Tints");

            NativeItem refillItem = new NativeItem("Refill All Ammo", "Restock ammo on every weapon you own.", "$150");
            refillItem.Activated += (s, a) =>
            {
                RequestShopPurchase(150, () =>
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
                    Notification.PostTicker("~g~Ammu-Nation:~w~ Refilled ammo for all weapons!", false);
                });
            };
            _ammuMenu.Add(refillItem);

            NativeItem armorItem = new NativeItem("Super Heavy Armor", "Restore body armor to 100%.", "$500");
            armorItem.Activated += (s, a) =>
            {
                RequestShopPurchase(500, () =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists()) return;
                    me.Armor = 100;
                    Notification.PostTicker("~g~Ammu-Nation:~w~ Equipped Super Heavy Armor!", false);
                });
            };
            _ammuMenu.Add(armorItem);

            NativeItem chuteItem = new NativeItem("Parachute", "Equip a reserve parachute.", "$500");
            chuteItem.Activated += (s, a) =>
            {
                RequestShopPurchase(500, () =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists()) return;
                    Function.Call(Hash.GIVE_WEAPON_TO_PED, me.Handle, unchecked((uint)WeaponHash.Parachute), 1, false, false);
                    Notification.PostTicker("~g~Ammu-Nation:~w~ Equipped Parachute!", false);
                });
            };
            _ammuMenu.Add(chuteItem);

            NativeSubmenuItem buySub = _ammuMenu.AddSubMenu(_ammuWeaponsMenu);
            buySub.Title = "Buy Weapons";
            buySub.Description = "Pistols, SMGs, Shotguns, Rifles, Snipers, Heavy & Throwables.";

            NativeSubmenuItem attachSub = _ammuMenu.AddSubMenu(_ammuAttachMenu);
            attachSub.Title = "Attachments & Tints (Held Gun)";
            attachSub.Description = "Suppressors, scopes, flashlights, extended mags, grips & tints for your active weapon.";
            attachSub.Activated += (s, a) => RebuildHeldWeaponAttachmentsMenu();

            for (int i = 0; i < ShopCatalogWeapons.Length; i++)
            {
                ShopWeaponDef def = ShopCatalogWeapons[i];
                NativeItem wItem = new NativeItem(def.Name, "Purchase or top off ammo for " + def.Name + ".", "$" + def.Price);
                wItem.Activated += (s, a) =>
                {
                    Ped checkPed = Game.Player.Character;
                    if (checkPed == null || !checkPed.Exists()) return;
                    uint wh = unchecked((uint)def.Hash);
                    bool already = Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, checkPed.Handle, wh, false);
                    int cost = already ? Math.Min(def.Price, 200) : def.Price;
                    RequestShopPurchase(cost, () =>
                    {
                        Ped me = Game.Player.Character;
                        if (me == null || !me.Exists()) return;
                        Function.Call(Hash.GIVE_WEAPON_TO_PED, me.Handle, wh, def.DefaultAmmo, false, true);
                        Function.Call(Hash.SET_CURRENT_PED_WEAPON, me.Handle, wh, true);
                        Notification.PostTicker("~g~Ammu-Nation:~w~ " + (already ? "Restocked " : "Purchased ") + def.Name + "!", false);
                    });
                };
                _ammuWeaponsMenu.Add(wItem);
            }
        }

        private void BuildLsCustomsMenu()
        {
            _lscMenu = new NativeMenu("LOS SANTOS CUSTOMS", "Co-op Vehicle Repair & Upgrades");

            NativeItem repairItem = new NativeItem("Repair & Wash Vehicle", "Fix all body/engine damage and wash off dirt.", "$250");
            repairItem.Activated += (s, a) =>
            {
                RequestShopPurchase(250, () =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                    Vehicle v = me.CurrentVehicle;
                    Function.Call(Hash.SET_VEHICLE_FIXED, v.Handle);
                    Function.Call(Hash.SET_VEHICLE_DIRT_LEVEL, v.Handle, 0.0f);
                    Notification.PostTicker("~g~LS Customs:~w~ Vehicle repaired & detailed!", false);
                });
            };
            _lscMenu.Add(repairItem);

            NativeItem maxTuneItem = new NativeItem("Max Performance Upgrade", "Max Engine, Brakes, Transmission, Suspension, Armor, Turbo & Bulletproof Tires.", "$2500");
            maxTuneItem.Activated += (s, a) =>
            {
                RequestShopPurchase(2500, () =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                    Vehicle v = me.CurrentVehicle;
                    Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                    int[] perfSlots = new int[] { 11, 12, 13, 15, 16 };
                    for (int i = 0; i < perfSlots.Length; i++)
                    {
                        int cnt = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, perfSlots[i]);
                        if (cnt > 0) Function.Call(Hash.SET_VEHICLE_MOD, v.Handle, perfSlots[i], cnt - 1, false);
                    }
                    Function.Call(Hash.TOGGLE_VEHICLE_MOD, v.Handle, 18, true);
                    Function.Call(Hash.SET_VEHICLE_TYRES_CAN_BURST, v.Handle, false);
                    Notification.PostTicker("~g~LS Customs:~w~ Max performance tune installed!", false);
                });
            };
            _lscMenu.Add(maxTuneItem);

            NativeListItem<string> primCol = new NativeListItem<string>("Primary Paint ($200)", "Select primary color and press Enter to paint.", LscColorNames);
            primCol.Activated += (s, a) =>
            {
                int colorIdx = Clamp(primCol.SelectedIndex, 0, LscColorIds.Length - 1);
                RequestShopPurchase(200, () =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                    Vehicle v = me.CurrentVehicle;
                    Function.Call(Hash.SET_VEHICLE_COLOURS, v.Handle, LscColorIds[colorIdx], (int)v.Mods.SecondaryColor);
                    Notification.PostTicker("~g~LS Customs:~w~ Painted primary " + LscColorNames[colorIdx] + "!", false);
                });
            };
            _lscMenu.Add(primCol);

            NativeListItem<string> secCol = new NativeListItem<string>("Secondary Paint ($200)", "Select secondary color and press Enter to paint.", LscColorNames);
            secCol.Activated += (s, a) =>
            {
                int colorIdx = Clamp(secCol.SelectedIndex, 0, LscColorIds.Length - 1);
                RequestShopPurchase(200, () =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                    Vehicle v = me.CurrentVehicle;
                    Function.Call(Hash.SET_VEHICLE_COLOURS, v.Handle, (int)v.Mods.PrimaryColor, LscColorIds[colorIdx]);
                    Notification.PostTicker("~g~LS Customs:~w~ Painted secondary " + LscColorNames[colorIdx] + "!", false);
                });
            };
            _lscMenu.Add(secCol);

            NativeListItem<string> tintItem = new NativeListItem<string>("Window Tint ($150)", "Select window tint and press Enter to apply.", LscWindowTintNames);
            tintItem.Activated += (s, a) =>
            {
                int tintIdx = Clamp(tintItem.SelectedIndex, 0, LscWindowTintIds.Length - 1);
                RequestShopPurchase(150, () =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                    Vehicle v = me.CurrentVehicle;
                    Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                    Function.Call(Hash.SET_VEHICLE_WINDOW_TINT, v.Handle, LscWindowTintIds[tintIdx]);
                    Notification.PostTicker("~g~LS Customs:~w~ Applied " + LscWindowTintNames[tintIdx] + " window tint!", false);
                });
            };
            _lscMenu.Add(tintItem);

            NativeItem xenonItem = new NativeItem("Xenon Headlights", "Install bright Xenon headlights.", "$300");
            xenonItem.Activated += (s, a) =>
            {
                RequestShopPurchase(300, () =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists()) return;
                    Vehicle v = me.CurrentVehicle;
                    Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                    Function.Call(Hash.TOGGLE_VEHICLE_MOD, v.Handle, 22, true);
                    Notification.PostTicker("~g~LS Customs:~w~ Installed Xenon Headlights!", false);
                });
            };
            _lscMenu.Add(xenonItem);
        }

        private void BuildConvenienceStoreMenu()
        {
            _convMenu = new NativeMenu("STORE COUNTER", "Snacks & Supplies");

            NativeItem snackItem = new NativeItem("Buy Snacks (Full Health)", "Restore your health to 100%.", "$25");
            snackItem.Activated += (s, a) =>
            {
                RequestShopPurchase(25, () =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists()) return;
                    me.Health = me.MaxHealth;
                    Notification.PostTicker("~g~Store:~w~ Health restored!", false);
                });
            };
            _convMenu.Add(snackItem);

            NativeItem storeArmor = new NativeItem("Light Body Armor", "Add +50 body armor.", "$250");
            storeArmor.Activated += (s, a) =>
            {
                RequestShopPurchase(250, () =>
                {
                    Ped me = Game.Player.Character;
                    if (me == null || !me.Exists()) return;
                    me.Armor = Math.Min(100, me.Armor + 50);
                    Notification.PostTicker("~g~Store:~w~ Equipped Body Armor!", false);
                });
            };
            _convMenu.Add(storeArmor);
        }

        private void RebuildHeldWeaponAttachmentsMenu()
        {
            if (_ammuAttachMenu == null) return;
            _ammuAttachMenu.Clear();

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            uint curWeapon = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, me.Handle);
            if (curWeapon == 0 || curWeapon == unchecked((uint)WeaponHash.Unarmed))
            {
                _ammuAttachMenu.Add(new NativeItem("Equip a gun first!", "Pull out the weapon you want to customize (e.g. Sniper Rifle, Pistol, Rifle)."));
                return;
            }

            // Weapon Tint selector
            int curTint = Clamp(Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, me.Handle, curWeapon), 0, WeaponTintNames.Length - 1);
            NativeListItem<string> tintList = new NativeListItem<string>("Weapon Tint ($200)", "Press Enter to apply tint to held weapon.", WeaponTintNames);
            tintList.SelectedIndex = curTint;
            tintList.Activated += (s, a) =>
            {
                int selectedTint = tintList.SelectedIndex;
                RequestShopPurchase(200, () =>
                {
                    Ped p = Game.Player.Character;
                    if (p == null || !p.Exists()) return;
                    Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, p.Handle, curWeapon, selectedTint);
                    Notification.PostTicker("~g~Ammu-Nation:~w~ Applied " + WeaponTintNames[selectedTint] + " tint!", false);
                });
            };
            _ammuAttachMenu.Add(tintList);

            // Dynamically discover EVERY real attachment valid for the held weapon!
            Array compVals = Enum.GetValues(typeof(WeaponComponentHash));
            int added = 0;
            HashSet<uint> seen = new HashSet<uint>();
            for (int i = 0; i < compVals.Length; i++)
            {
                WeaponComponentHash wch = (WeaponComponentHash)compVals.GetValue(i);
                uint ch = unchecked((uint)wch);
                if (ch == 0 || ch == unchecked((uint)WeaponComponentHash.Invalid) || !seen.Add(ch)) continue;
                if (!Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, curWeapon, ch)) continue;

                string niceName = FormatComponentDisplayName(wch.ToString());
                bool hasComp = Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, me.Handle, curWeapon, ch);
                NativeItem cItem = new NativeItem(niceName, "Press Enter to equip or remove this attachment.", hasComp ? "~g~Equipped" : "$350");
                uint capturedHash = ch;
                cItem.Activated += (s, a) =>
                {
                    Ped p = Game.Player.Character;
                    if (p == null || !p.Exists()) return;
                    bool nowHas = Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, p.Handle, curWeapon, capturedHash);
                    if (nowHas)
                    {
                        Function.Call(Hash.REMOVE_WEAPON_COMPONENT_FROM_PED, p.Handle, curWeapon, capturedHash);
                        cItem.AltTitle = "$350";
                        SaveAndSyncProfile(false);
                        Notification.PostTicker("~y~Ammu-Nation:~w~ Removed " + niceName + ".", false);
                    }
                    else
                    {
                        RequestShopPurchase(350, () =>
                        {
                            Ped activePed = Game.Player.Character;
                            if (activePed == null || !activePed.Exists()) return;
                            Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, activePed.Handle, curWeapon, capturedHash);
                            cItem.AltTitle = "~g~Equipped";
                            Notification.PostTicker("~g~Ammu-Nation:~w~ Equipped " + niceName + "!", false);
                        });
                    }
                };
                _ammuAttachMenu.Add(cItem);
                added++;
            }

            if (added == 0)
            {
                _ammuAttachMenu.Add(new NativeItem("No attachments for this weapon", "Switch to a firearm to add scopes, suppressors, flashlights, grips, or mags."));
            }
        }

        private void TickCoopShops()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead || !Game.Player.IsAlive ||
                Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
            {
                if (_shopPool != null && _shopPool.AreAnyVisible) _shopPool.HideAll();
                _activeShopKind = CoopShopKind.None;
                _activeShopZoneIdx = -1;
                return;
            }

            // Close shop menu cleanly if Partner walked far away from the shop
            if (_shopPool != null && _shopPool.AreAnyVisible)
            {
                if (_activeShopZoneIdx >= 0 && _activeShopZoneIdx < CoopShopZones.Length)
                {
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
                return;
            }

            if ((_studioPool != null && _studioPool.AreAnyVisible) || API.IsChatFocused || me.IsInCombat)
                return;

            GTA.Math.Vector3 pos = me.Position;
            int foundIdx = -1;
            CoopShopKind foundKind = CoopShopKind.None;
            for (int i = 0; i < CoopShopZones.Length; i++)
            {
                ShopInteractZone z = CoopShopZones[i];
                float dx = pos.X - z.X;
                float dy = pos.Y - z.Y;
                float dz = pos.Z - z.Z;
                if (dx * dx + dy * dy + dz * dz <= z.Radius * z.Radius)
                {
                    if (z.Kind == CoopShopKind.LSCustoms && !me.IsInVehicle()) continue;
                    if (z.Kind != CoopShopKind.LSCustoms && me.IsInVehicle()) continue;
                    if (z.Kind == CoopShopKind.WardrobeStudio && !IsLocalFreemodeActive) continue;
                    foundIdx = i;
                    foundKind = z.Kind;
                    break;
                }
            }

            _activeShopZoneIdx = foundIdx;
            _activeShopKind = foundKind;
            if (foundKind == CoopShopKind.None) return;

            string prompt = "";
            if (foundKind == CoopShopKind.AmmuNation)
                prompt = "Press ~INPUT_CONTEXT~ to browse weapons & attachments at Ammu-Nation";
            else if (foundKind == CoopShopKind.LSCustoms)
                prompt = "Press ~INPUT_CONTEXT~ to customize vehicle at Los Santos Customs";
            else if (foundKind == CoopShopKind.Convenience)
                prompt = "Press ~INPUT_CONTEXT~ to buy snacks & supplies";
            else if (foundKind == CoopShopKind.WardrobeStudio)
                prompt = "Press ~INPUT_CONTEXT~ to customize your look in Character Studio";

            if (!string.IsNullOrEmpty(prompt))
            {
                Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, prompt);
                Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, false, -1);
            }

            bool pressedE = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 51) ||
                            Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 51);
            if (!pressedE) return;

            if (foundKind == CoopShopKind.WardrobeStudio)
            {
                OpenStudio();
                return;
            }

            EnsureShopMenusInitialized();
            if (foundKind == CoopShopKind.AmmuNation && _ammuMenu != null)
            {
                _ammuMenu.Visible = true;
            }
            else if (foundKind == CoopShopKind.LSCustoms && _lscMenu != null)
            {
                _lscMenu.Visible = true;
            }
            else if (foundKind == CoopShopKind.Convenience && _convMenu != null)
            {
                _convMenu.Visible = true;
            }
        }

    }
}
