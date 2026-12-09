using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using LemonUI;
using LemonUI.Menus;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Unlocks GTA Online DLC vehicles in Story Mode (version-independent shop_controller global patch)
    // and provides an F7 Online Dealership & Online Arsenal for both Host (Story cash) and Partner (Co-op cash).
    internal sealed class OnlineBackportController
    {
        private sealed class PendingWeaponGrant
        {
            public uint WeaponHash;
            public int Ammo;
            public string DisplayName;
            public DateTime StartedAt;
        }

        private sealed class PendingVehicleDelivery
        {
            public OnlineVehicleDef Def;
            public DateTime StartedAt;
        }

        private static readonly string[] TintNames = new string[]
        {
            "Black", "Green", "Gold", "Pink", "Army", "LSPD", "Orange", "Platinum"
        };

        private readonly Func<bool> _isRunning;
        private readonly Func<bool> _isHost;
        private readonly Action<int, Action> _requestPurchase;

        private ObjectPool _pool;
        private NativeMenu _mainMenu;
        private NativeMenu _ownedVehiclesMenu;
        private NativeMenu _dealershipMenu;
        private NativeMenu _arsenalMenu;
        private readonly Dictionary<OnlineVehicleCategory, NativeMenu> _vehicleCatMenus = new Dictionary<OnlineVehicleCategory, NativeMenu>();
        private readonly Dictionary<OnlineWeaponCategory, NativeMenu> _weaponCatMenus = new Dictionary<OnlineWeaponCategory, NativeMenu>();
        private readonly Dictionary<string, NativeItem> _vehicleItemsByModel = new Dictionary<string, NativeItem>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, NativeItem> _weaponItemsByName = new Dictionary<string, NativeItem>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _ownedVehicles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _ownedWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _ownedLoaded = false;

        // Version-independent shop_controller MP-vehicles-in-SP unlocker state
        private int _mpVehicleGlobalIndex = 0;
        private int _unlockScanAttempts = 0;
        private DateTime _lastUnlockAttemptAt = DateTime.MinValue;
        private DateTime _lastUnlockAssertAt = DateTime.MinValue;
        private bool _unlockLogged = false;

        // Non-blocking pending asset deliveries
        private PendingVehicleDelivery _pendingVehicle = null;
        private readonly List<PendingWeaponGrant> _pendingWeapons = new List<PendingWeaponGrant>();
        private Blip _lastDeliveredBlip = null;
        private DateTime _lastDeliveredBlipExpiresAt = DateTime.MinValue;

        public OnlineBackportController(Func<bool> isRunning, Func<bool> isHost, Action<int, Action> requestPurchase)
        {
            _isRunning = isRunning;
            _isHost = isHost;
            _requestPurchase = requestPurchase;
        }

        public bool AreAnyMenusVisible => _pool != null && _pool.AreAnyVisible;

        public void HideAllMenus()
        {
            if (_pool != null) _pool.HideAll();
        }

        public void OpenMainMenu()
        {
            if (!_isRunning()) return;
            EnsureOwnedLoaded();
            AdoptCurrentlyCarriedOnlineItems();
            EnsureMenusInitialized();
            RefreshOwnedVehicleAndWeaponLabels();
            HideAllMenus();
            _mainMenu.Visible = true;
        }

        private static string GetOwnedFilePath()
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GrandCoopV");
            return System.IO.Path.Combine(dir, "online_owned.txt");
        }

        private void EnsureOwnedLoaded()
        {
            if (_ownedLoaded) return;
            _ownedLoaded = true;
            try
            {
                string path = GetOwnedFilePath();
                if (!System.IO.File.Exists(path)) return;
                OnlineOwnedStore.Deserialize(System.IO.File.ReadAllText(path), out _ownedVehicles, out _ownedWeapons);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("OnlineBackportController.LoadOwned", ex); }
        }

        private void PersistOwned()
        {
            try
            {
                string path = GetOwnedFilePath();
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(path, OnlineOwnedStore.Serialize(_ownedVehicles, _ownedWeapons));
            }
            catch (Exception ex) { CoopLog.WarnThrottled("OnlineBackportController.SaveOwned", ex); }
        }

        private void AdoptCurrentlyCarriedOnlineItems()
        {
            bool changed = false;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            if (me.IsInVehicle())
            {
                Vehicle curV = me.CurrentVehicle;
                if (curV != null && curV.Exists())
                {
                    OnlineVehicleDef def = OnlineContentCatalog.FindVehicleByModelHash(curV.Model.Hash);
                    if (def != null && _ownedVehicles.Add(def.ModelName)) changed = true;
                }
            }

            for (int i = 0; i < OnlineContentCatalog.Weapons.Length; i++)
            {
                OnlineWeaponDef w = OnlineContentCatalog.Weapons[i];
                if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, me.Handle, w.WeaponHash, false))
                {
                    if (_ownedWeapons.Add(w.WeaponName)) changed = true;
                }
            }
            if (changed) PersistOwned();
        }

        public void ResetAndCleanup()
        {
            HideAllMenus();
            _pendingVehicle = null;
            _pendingWeapons.Clear();
            RemoveDeliveryBlip();
        }

        public void Tick(DateTime now, bool otherMenuOpen)
        {
            if (!_isRunning()) return;

            TickMpVehicleUnlock(now);
            TickPendingVehicleDelivery(now);
            TickPendingWeaponGrants(now);

            if (_lastDeliveredBlip != null && now >= _lastDeliveredBlipExpiresAt)
            {
                RemoveDeliveryBlip();
            }

            if (otherMenuOpen && AreAnyMenusVisible)
            {
                HideAllMenus();
            }

            if (_pool != null)
            {
                try { _pool.Process(); }
                catch (Exception ex) { CoopLog.WarnThrottled("OnlineBackportController.ProcessPool", ex); }
            }
        }

        // Applies singleplayer anti-despawn flags to any spawned GTA Online DLC vehicle (dealership or garage).
        public static void PrepareSpawnedOnlineVehicle(int vehicleHandle)
        {
            if (vehicleHandle == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, vehicleHandle)) return;
            try
            {
                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, vehicleHandle, true, true);
                Function.Call(Hash.SET_VEHICLE_IS_STOLEN, vehicleHandle, false);
                if (Function.Call<bool>(Hash.DECOR_IS_REGISTERED_AS_TYPE, "MPBitset", 3))
                {
                    Function.Call(Hash.DECOR_SET_INT, vehicleHandle, "MPBitset", 0);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("OnlineBackportController.PrepareSpawnedOnlineVehicle", ex); }
        }

        // ============================================================
        // VERSION-INDEPENDENT MP-VEHICLES-IN-SP GLOBAL UNLOCKER
        // ============================================================
        private void TickMpVehicleUnlock(DateTime now)
        {
            if (_mpVehicleGlobalIndex > 0)
            {
                if ((now - _lastUnlockAssertAt).TotalSeconds >= 5.0)
                {
                    _lastUnlockAssertAt = now;
                    WriteGlobalIntSafe(_mpVehicleGlobalIndex, 1);
                }
                return;
            }

            if (_unlockScanAttempts >= 15) return;
            if ((now - _lastUnlockAttemptAt).TotalSeconds < 2.5) return;
            _lastUnlockAttemptAt = now;
            _unlockScanAttempts++;

            if (TryDiscoverMpVehicleGlobalIndex(out int globalIdx))
            {
                _mpVehicleGlobalIndex = globalIdx;
                _lastUnlockAssertAt = now;
                WriteGlobalIntSafe(globalIdx, 1);
                if (!_unlockLogged)
                {
                    _unlockLogged = true;
                    API.Logger?.Info("[OnlineBackport] Unlocked GTA Online DLC vehicles in Story Mode via shop_controller global #" + globalIdx);
                }
            }
        }

        private static void WriteGlobalIntSafe(int globalIndex, int value)
        {
            try
            {
                GlobalVariable gv = GlobalVariable.Get(globalIndex);
                if (gv.MemoryAddress != IntPtr.Zero && gv.Read<int>() != value)
                {
                    gv.Write<int>(value);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("OnlineBackportController.WriteGlobalInt", ex); }
        }

        private static bool TryDiscoverMpVehicleGlobalIndex(out int globalIndex)
        {
            globalIndex = 0;
            try
            {
                IntPtr scriptTableAddr = FindScriptTableAddress();
                if (scriptTableAddr == IntPtr.Zero) return false;

                IntPtr tablePtr = Marshal.ReadIntPtr(scriptTableAddr);
                int count = Marshal.ReadInt32(scriptTableAddr, 24);
                if (tablePtr == IntPtr.Zero || count <= 0 || count > 4096) return false;

                IntPtr shopHeader = IntPtr.Zero;
                for (int i = 0; i < count; i++)
                {
                    IntPtr itemAddr = IntPtr.Add(tablePtr, i * 16);
                    int hash = Marshal.ReadInt32(itemAddr, 12);
                    if (hash == MpVehicleUnlockPolicy.ShopControllerScriptHash)
                    {
                        shopHeader = Marshal.ReadIntPtr(itemAddr, 0);
                        break;
                    }
                }
                if (shopHeader == IntPtr.Zero) return false;

                IntPtr codeBlocksPtr = Marshal.ReadIntPtr(shopHeader, 0x10);
                int codeLength = Marshal.ReadInt32(shopHeader, 0x1C);
                if (codeBlocksPtr == IntPtr.Zero || codeLength <= 0 || codeLength > 16 * 1024 * 1024) return false;

                int pageCount = (codeLength + 0x3FFF) >> 14;
                int lastRem = codeLength & 0x3FFF;
                byte[] pageBuf = new byte[0x4000];
                for (int page = 0; page < pageCount; page++)
                {
                    int pageSize = (page == pageCount - 1 && lastRem != 0) ? lastRem : 0x4000;
                    IntPtr pageAddr = Marshal.ReadIntPtr(codeBlocksPtr, page * IntPtr.Size);
                    if (pageAddr == IntPtr.Zero) continue;
                    Marshal.Copy(pageAddr, pageBuf, 0, pageSize);
                    if (MpVehicleUnlockPolicy.TryExtractShopControllerGlobalIndex(pageBuf, pageSize, out globalIndex))
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("OnlineBackportController.DiscoverGlobal", ex); }
            return false;
        }

        private static IntPtr FindScriptTableAddress()
        {
            ProcessModule mainMod = Process.GetCurrentProcess().MainModule;
            if (mainMod == null || mainMod.BaseAddress == IntPtr.Zero) return IntPtr.Zero;

            IntPtr baseAddr = mainMod.BaseAddress;
            if (Marshal.ReadInt16(baseAddr, 0) != 0x5A4D) return IntPtr.Zero; // "MZ"
            int peOffset = Marshal.ReadInt32(baseAddr, 0x3C);
            if (peOffset <= 0 || peOffset > 0x4000) return IntPtr.Zero;

            IntPtr peAddr = IntPtr.Add(baseAddr, peOffset);
            if (Marshal.ReadInt32(peAddr, 0) != 0x00004550) return IntPtr.Zero; // "PE\0\0"

            int sectionCount = Marshal.ReadInt16(peAddr, 6) & 0xFFFF;
            int optHeaderSize = Marshal.ReadInt16(peAddr, 20) & 0xFFFF;
            IntPtr firstSection = IntPtr.Add(peAddr, 24 + optHeaderSize);

            const int chunkSize = 65536;
            const int overlap = 32;
            byte[] buf = new byte[chunkSize + overlap];

            for (int s = 0; s < sectionCount && s < 64; s++)
            {
                IntPtr sec = IntPtr.Add(firstSection, s * 40);
                uint characteristics = unchecked((uint)Marshal.ReadInt32(sec, 36));
                if ((characteristics & 0x20000000u) == 0u) continue; // IMAGE_SCN_MEM_EXECUTE only

                uint virtSize = unchecked((uint)Marshal.ReadInt32(sec, 8));
                uint virtAddr = unchecked((uint)Marshal.ReadInt32(sec, 12));
                if (virtSize < 32 || virtSize > 128u * 1024u * 1024u) continue;

                IntPtr secStart = IntPtr.Add(baseAddr, unchecked((int)virtAddr));
                uint offset = 0;
                while (offset < virtSize)
                {
                    int toRead = (int)Math.Min((uint)(chunkSize + overlap), virtSize - offset);
                    Marshal.Copy(IntPtr.Add(secStart, unchecked((int)offset)), buf, 0, toRead);

                    int hit = MpVehicleUnlockPolicy.FindPattern(buf, toRead, MpVehicleUnlockPolicy.LegacyScriptTablePattern);
                    if (hit < 0)
                    {
                        hit = MpVehicleUnlockPolicy.FindPattern(buf, toRead, MpVehicleUnlockPolicy.EnhancedScriptTablePattern);
                    }
                    if (hit >= 0)
                    {
                        IntPtr hitAddr = IntPtr.Add(secStart, unchecked((int)offset) + hit);
                        int rel32 = Marshal.ReadInt32(hitAddr, 3);
                        return IntPtr.Add(hitAddr, rel32 + 7);
                    }

                    if (toRead <= overlap) break;
                    offset += chunkSize;
                }
            }
            return IntPtr.Zero;
        }

        // ============================================================
        // LEMONUI MENUS: ONLINE DEALERSHIP & ONLINE ARSENAL
        // ============================================================
        private void EnsureMenusInitialized()
        {
            if (_pool != null) return;

            _pool = new ObjectPool();
            _mainMenu = CreateMenu("ONLINE DEALERSHIP & ARSENAL", "Buy & summon GTA Online DLC vehicles & weapons in Story Mode!");
            _ownedVehiclesMenu = CreateMenu("MY PURCHASED VEHICLES", "Summon any GTA Online vehicle you bought — FREE anytime!");
            _dealershipMenu = CreateMenu("ONLINE DEALERSHIP", "Buy once, summon free forever from My Purchased Vehicles!");
            _arsenalMenu = CreateMenu("ONLINE ARSENAL", "GTA Online DLC weapons, Mk II upgrades & max attachments.");

            _mainMenu.AddSubMenu(_ownedVehiclesMenu, ">>>");
            _mainMenu.AddSubMenu(_dealershipMenu, ">>>");
            _mainMenu.AddSubMenu(_arsenalMenu, ">>>");

            NativeItem quickAmmo = new NativeItem("Refill All Weapon Ammo", "Tops off ammo for every weapon you carry.", "$100");
            quickAmmo.Activated += (s, a) => BuyRefillAllAmmo();
            _mainMenu.Add(quickAmmo);

            NativeItem quickAttach = new NativeItem("Max Attachments (Current Gun)", "Installs best scope, suppressor, clip, grip & light on held weapon.", "$500");
            quickAttach.Activated += (s, a) => BuyMaxAttachmentsForCurrentWeapon();
            _mainMenu.Add(quickAttach);

            BuildDealershipMenus();
            BuildArsenalMenus();

            _pool.Add(_mainMenu);
            _pool.Add(_ownedVehiclesMenu);
            _pool.Add(_dealershipMenu);
            _pool.Add(_arsenalMenu);
        }

        private static NativeMenu CreateMenu(string subtitle, string description)
        {
            return new NativeMenu("GTA ONLINE CATALOG", subtitle, description)
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };
        }

        private void BuildDealershipMenus()
        {
            OnlineVehicleCategory[] categories = new OnlineVehicleCategory[]
            {
                OnlineVehicleCategory.Super,
                OnlineVehicleCategory.SportsAndSpecial,
                OnlineVehicleCategory.ArmoredAndWeaponized,
                OnlineVehicleCategory.Aircraft,
                OnlineVehicleCategory.OffRoadAndClassics
            };

            for (int c = 0; c < categories.Length; c++)
            {
                OnlineVehicleCategory cat = categories[c];
                string catTitle = OnlineContentCatalog.GetVehicleCategoryName(cat);
                NativeMenu sub = CreateMenu(catTitle.ToUpperInvariant(), "Select a GTA Online vehicle to purchase and deliver nearby.");
                List<OnlineVehicleDef> defs = OnlineContentCatalog.GetVehiclesByCategory(cat);

                int added = 0;
                for (int i = 0; i < defs.Count; i++)
                {
                    OnlineVehicleDef def = defs[i];
                    if (!Function.Call<bool>(Hash.IS_MODEL_IN_CDIMAGE, def.ModelHash) ||
                        !Function.Call<bool>(Hash.IS_MODEL_A_VEHICLE, def.ModelHash))
                    {
                        continue;
                    }
                    string priceTag = _ownedVehicles.Contains(def.ModelName)
                        ? "~g~OWNED"
                        : ("$" + def.Price.ToString("N0", CultureInfo.InvariantCulture));
                    NativeItem item = new NativeItem(def.DisplayName, def.Description, priceTag);
                    item.Activated += (s, a) => PurchaseOnlineVehicle(def);
                    sub.Add(item);
                    _vehicleItemsByModel[def.ModelName] = item;
                    added++;
                }

                if (added > 0)
                {
                    _vehicleCatMenus[cat] = sub;
                    _dealershipMenu.AddSubMenu(sub, ">>>");
                    _pool.Add(sub);
                }
            }
        }

        private void BuildArsenalMenus()
        {
            NativeItem maxAtt = new NativeItem("Max Attachments (Current Gun)", "Equips best suppressor, optic, extended clip, grip & flashlight.", "$500");
            maxAtt.Activated += (s, a) => BuyMaxAttachmentsForCurrentWeapon();
            _arsenalMenu.Add(maxAtt);

            NativeItem refill = new NativeItem("Refill All Ammo", "Refills ammo on all owned weapons.", "$100");
            refill.Activated += (s, a) => BuyRefillAllAmmo();
            _arsenalMenu.Add(refill);

            NativeListItem<string> tintItem = new NativeListItem<string>(
                "Apply Tint (Current Gun)",
                "Left/Right picks color, Enter buys tint for held weapon ($100).",
                TintNames);
            tintItem.Activated += (s, a) => BuyTintForCurrentWeapon(tintItem.SelectedIndex);
            _arsenalMenu.Add(tintItem);

            OnlineWeaponCategory[] categories = new OnlineWeaponCategory[]
            {
                OnlineWeaponCategory.Pistols,
                OnlineWeaponCategory.SmgsAndMgs,
                OnlineWeaponCategory.Rifles,
                OnlineWeaponCategory.ShotgunsAndSnipers,
                OnlineWeaponCategory.HeavyAndSpecial
            };

            for (int c = 0; c < categories.Length; c++)
            {
                OnlineWeaponCategory cat = categories[c];
                string catTitle = OnlineContentCatalog.GetWeaponCategoryName(cat);
                NativeMenu sub = CreateMenu(catTitle.ToUpperInvariant(), "Select a GTA Online DLC weapon to buy & equip.");
                List<OnlineWeaponDef> defs = OnlineContentCatalog.GetWeaponsByCategory(cat);

                int added = 0;
                for (int i = 0; i < defs.Count; i++)
                {
                    OnlineWeaponDef def = defs[i];
                    if (!Function.Call<bool>(Hash.IS_WEAPON_VALID, def.WeaponHash)) continue;
                    string priceTag = _ownedWeapons.Contains(def.WeaponName)
                        ? "~g~OWNED"
                        : ("$" + def.Price.ToString("N0", CultureInfo.InvariantCulture));
                    NativeItem item = new NativeItem(def.DisplayName, def.Description, priceTag);
                    item.Activated += (s, a) => PurchaseOnlineWeapon(def);
                    sub.Add(item);
                    _weaponItemsByName[def.WeaponName] = item;
                    added++;
                }

                if (added > 0)
                {
                    _weaponCatMenus[cat] = sub;
                    _arsenalMenu.AddSubMenu(sub, ">>>");
                    _pool.Add(sub);
                }
            }
        }

        private void RefreshOwnedVehicleAndWeaponLabels()
        {
            if (_ownedVehiclesMenu != null)
            {
                _ownedVehiclesMenu.Clear();
                int count = 0;
                for (int i = 0; i < OnlineContentCatalog.Vehicles.Length; i++)
                {
                    OnlineVehicleDef def = OnlineContentCatalog.Vehicles[i];
                    if (!_ownedVehicles.Contains(def.ModelName)) continue;
                    NativeItem item = new NativeItem(def.DisplayName, def.Description, "~g~FREE");
                    item.Activated += (s, a) => PurchaseOnlineVehicle(def);
                    _ownedVehiclesMenu.Add(item);
                    count++;
                }
                if (count == 0)
                {
                    _ownedVehiclesMenu.Add(new NativeItem("No purchased vehicles yet", "Buy any vehicle in Online Dealership to summon it free anytime!"));
                }
            }

            for (int i = 0; i < OnlineContentCatalog.Vehicles.Length; i++)
            {
                OnlineVehicleDef def = OnlineContentCatalog.Vehicles[i];
                if (_vehicleItemsByModel.TryGetValue(def.ModelName, out NativeItem item))
                {
                    item.AltTitle = _ownedVehicles.Contains(def.ModelName)
                        ? "~g~OWNED"
                        : ("$" + def.Price.ToString("N0", CultureInfo.InvariantCulture));
                }
            }

            for (int i = 0; i < OnlineContentCatalog.Weapons.Length; i++)
            {
                OnlineWeaponDef def = OnlineContentCatalog.Weapons[i];
                if (_weaponItemsByName.TryGetValue(def.WeaponName, out NativeItem item))
                {
                    item.AltTitle = _ownedWeapons.Contains(def.WeaponName)
                        ? "~g~OWNED"
                        : ("$" + def.Price.ToString("N0", CultureInfo.InvariantCulture));
                }
            }
        }

        // ============================================================
        // PURCHASE & NON-BLOCKING DELIVERY ACTIONS
        // ============================================================
        private void PurchaseOnlineVehicle(OnlineVehicleDef def)
        {
            if (def == null) return;
            if (_pendingVehicle != null)
            {
                Notification.PostTicker("~y~Online Dealership:~w~ Delivery already in progress...", false);
                return;
            }
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            EnsureOwnedLoaded();
            bool alreadyOwned = _ownedVehicles.Contains(def.ModelName);
            int price = alreadyOwned ? 0 : def.Price;

            _requestPurchase(price, () =>
            {
                if (_ownedVehicles.Add(def.ModelName))
                {
                    PersistOwned();
                    RefreshOwnedVehicleAndWeaponLabels();
                }
                HideAllMenus();
                Function.Call(Hash.REQUEST_MODEL, def.ModelHash);
                _pendingVehicle = new PendingVehicleDelivery { Def = def, StartedAt = DateTime.UtcNow };
                Notification.PostTicker(alreadyOwned
                    ? ("~g~My Vehicles:~w~ Delivering ~y~" + def.DisplayName + "~w~ (Free)...")
                    : ("~g~Purchased:~w~ ~y~" + def.DisplayName + "~w~ (now free anytime in My Purchased Vehicles)!"), false);
            });
        }

        private void TickPendingVehicleDelivery(DateTime now)
        {
            if (_pendingVehicle == null) return;
            OnlineVehicleDef def = _pendingVehicle.Def;

            if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, def.ModelHash))
            {
                if ((now - _pendingVehicle.StartedAt).TotalSeconds > 8.0)
                {
                    Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, def.ModelHash);
                    _pendingVehicle = null;
                    Notification.PostTicker("~r~Online Dealership:~w~ Failed to stream " + def.DisplayName + ".", false);
                }
                return;
            }

            _pendingVehicle = null;
            SpawnDeliveredOnlineVehicle(def);
        }

        private void SpawnDeliveredOnlineVehicle(OnlineVehicleDef def)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists())
            {
                Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, def.ModelHash);
                return;
            }

            bool isAir = def.Category == OnlineVehicleCategory.Aircraft;
            float dist = isAir ? 13.5f : 7.0f;
            Vector3 spawnPos = me.Position + me.ForwardVector * dist;
            float heading = me.Heading;

            if (!isAir)
            {
                using (OutputArgument outPos = new OutputArgument())
                using (OutputArgument outHdg = new OutputArgument())
                {
                    if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING,
                        spawnPos.X, spawnPos.Y, spawnPos.Z, outPos, outHdg, 1, 3.0f, 0))
                    {
                        Vector3 roadPos = outPos.GetResult<Vector3>();
                        if (roadPos.DistanceTo(me.Position) <= 28f)
                        {
                            spawnPos = roadPos;
                            heading = outHdg.GetResult<float>();
                        }
                    }
                }
            }

            if (World.GetGroundHeight(spawnPos + new Vector3(0f, 0f, 3f), out float groundZ, GetGroundHeightMode.Normal))
            {
                spawnPos = new Vector3(spawnPos.X, spawnPos.Y, groundZ + 0.5f);
            }

            Vehicle veh = Vehicle.Create(new Model(def.ModelHash), spawnPos, heading);
            Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, def.ModelHash);
            if (veh == null || !veh.Exists())
            {
                Notification.PostTicker("~r~Online Dealership:~w~ Could not spawn " + def.DisplayName + " here.", false);
                return;
            }

            int h = veh.Handle;
            PrepareSpawnedOnlineVehicle(h);
            Function.Call(Hash.SET_VEHICLE_ON_GROUND_PROPERLY, h, 5.0f);
            Function.Call(Hash.SET_VEHICLE_DIRT_LEVEL, h, 0.0f);
            veh.LockStatus = VehicleLockStatus.Unlocked;
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, h, 1);
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED_FOR_ALL_PLAYERS, h, false);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, h, true, true, false);
            CoopSessionBus.RegisterPersonalVehicleHandle?.Invoke(h);

            RemoveDeliveryBlip();
            _lastDeliveredBlip = veh.AddBlip();
            if (_lastDeliveredBlip != null && _lastDeliveredBlip.Exists())
            {
                _lastDeliveredBlip.Sprite = isAir ? BlipSprite.Helicopter : BlipSprite.PersonalVehicleCar;
                _lastDeliveredBlip.Color = BlipColor.Green;
                _lastDeliveredBlip.Name = def.DisplayName;
                _lastDeliveredBlipExpiresAt = DateTime.UtcNow.AddSeconds(45.0);
            }

            Notification.PostTicker("~g~Delivered:~w~ " + def.DisplayName + "! Tip: save it in ~y~F7 -> Personal Garage~w~.", false);
        }

        private void PurchaseOnlineWeapon(OnlineWeaponDef def)
        {
            if (def == null) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            EnsureOwnedLoaded();
            bool alreadyHas = _ownedWeapons.Contains(def.WeaponName) ||
                              Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, me.Handle, def.WeaponHash, false);
            int price = alreadyHas ? 0 : def.Price;

            _requestPurchase(price, () =>
            {
                if (_ownedWeapons.Add(def.WeaponName))
                {
                    PersistOwned();
                    RefreshOwnedVehicleAndWeaponLabels();
                }
                Function.Call(Hash.REQUEST_WEAPON_ASSET, def.WeaponHash, 31, 0);
                _pendingWeapons.Add(new PendingWeaponGrant
                {
                    WeaponHash = def.WeaponHash,
                    Ammo = def.DefaultAmmo,
                    DisplayName = def.DisplayName,
                    StartedAt = DateTime.UtcNow
                });
            });
        }

        private void TickPendingWeaponGrants(DateTime now)
        {
            if (_pendingWeapons.Count == 0) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            for (int i = _pendingWeapons.Count - 1; i >= 0; i--)
            {
                PendingWeaponGrant grant = _pendingWeapons[i];
                bool loaded = Function.Call<bool>(Hash.HAS_WEAPON_ASSET_LOADED, grant.WeaponHash);
                bool timedOut = (now - grant.StartedAt).TotalSeconds >= 2.5;
                if (!loaded && !timedOut) continue;

                Function.Call(Hash.GIVE_WEAPON_TO_PED, me.Handle, grant.WeaponHash, grant.Ammo, false, true);
                Function.Call(Hash.SET_CURRENT_PED_WEAPON, me.Handle, grant.WeaponHash, true);
                if (!_isHost()) CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                Notification.PostTicker("~g~Online Arsenal:~w~ Equipped ~y~" + grant.DisplayName + "~w~!", false);
                _pendingWeapons.RemoveAt(i);
            }
        }

        private void BuyRefillAllAmmo()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            _requestPurchase(100, () =>
            {
                List<SavedWeaponEntry> owned = PlayerModelService.SnapshotPedWeapons(me);
                for (int i = 0; i < owned.Count; i++)
                {
                    int maxAmmo = 0;
                    using (OutputArgument outMax = new OutputArgument())
                    {
                        if (Function.Call<bool>(Hash.GET_MAX_AMMO, me.Handle, owned[i].WeaponHash, outMax))
                        {
                            maxAmmo = outMax.GetResult<int>();
                        }
                    }
                    if (maxAmmo > 0)
                    {
                        Function.Call(Hash.SET_PED_AMMO, me.Handle, owned[i].WeaponHash, maxAmmo);
                    }
                }
                if (!_isHost()) CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                Notification.PostTicker("~g~Online Arsenal:~w~ All weapon ammo refilled!", false);
            });
        }

        private void BuyMaxAttachmentsForCurrentWeapon()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            uint wepHash = unchecked((uint)(int)me.Weapons.Current.Hash);
            if (wepHash == 0u || wepHash == 0xA2719263u)
            {
                Notification.PostTicker("~y~Online Arsenal:~w~ Hold a gun first to upgrade its attachments.", false);
                return;
            }

            List<WeaponAttachmentInfo> compatible = GetCompatibleAttachments(wepHash);
            List<WeaponAttachmentInfo> best = WeaponAttachmentCatalog.SelectBestAttachmentsPerSlot(compatible);
            if (best.Count == 0)
            {
                Notification.PostTicker("~y~Online Arsenal:~w~ No extra attachments available for this weapon.", false);
                return;
            }

            _requestPurchase(500, () =>
            {
                int applied = 0;
                for (int i = 0; i < best.Count; i++)
                {
                    if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, me.Handle, wepHash, best[i].Hash))
                    {
                        Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, me.Handle, wepHash, best[i].Hash);
                        applied++;
                    }
                }
                if (!_isHost()) CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                Notification.PostTicker(applied > 0
                    ? "~g~Online Arsenal:~w~ Installed " + applied + " max attachments!"
                    : "~y~Online Arsenal:~w~ Already fully upgraded!", false);
            });
        }

        private void BuyTintForCurrentWeapon(int tintIndex)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            uint wepHash = unchecked((uint)(int)me.Weapons.Current.Hash);
            if (wepHash == 0u || wepHash == 0xA2719263u)
            {
                Notification.PostTicker("~y~Online Arsenal:~w~ Hold a gun first to paint it.", false);
                return;
            }

            _requestPurchase(100, () =>
            {
                Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, me.Handle, wepHash, tintIndex);
                if (!_isHost()) CoopSessionBus.SavePartnerCoopLoadout?.Invoke();
                string tintName = (tintIndex >= 0 && tintIndex < TintNames.Length) ? TintNames[tintIndex] : "Custom";
                Notification.PostTicker("~g~Online Arsenal:~w~ Applied ~y~" + tintName + "~w~ tint!", false);
            });
        }

        private static List<WeaponAttachmentInfo> GetCompatibleAttachments(uint weaponHash)
        {
            var result = new List<WeaponAttachmentInfo>();
            var seen = new HashSet<uint>();
            Array all = Enum.GetValues(typeof(WeaponComponentHash));
            for (int i = 0; i < all.Length; i++)
            {
                uint compHash = unchecked((uint)(WeaponComponentHash)all.GetValue(i));
                if (compHash == 0u || !seen.Add(compHash)) continue;
                if (!Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, weaponHash, compHash)) continue;
                result.Add(WeaponAttachmentCatalog.ClassifyComponent(all.GetValue(i).ToString(), compHash));
            }
            string[] extras = WeaponAttachmentCatalog.ExtraComponentNames;
            for (int i = 0; i < extras.Length; i++)
            {
                uint compHash = WeaponAttachmentCatalog.ComputeJoaat(extras[i]);
                if (compHash == 0u || !seen.Add(compHash)) continue;
                if (!Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, weaponHash, compHash)) continue;
                result.Add(WeaponAttachmentCatalog.ClassifyComponent(extras[i], compHash));
            }
            return result;
        }

        private void RemoveDeliveryBlip()
        {
            try
            {
                if (_lastDeliveredBlip != null && _lastDeliveredBlip.Exists())
                {
                    _lastDeliveredBlip.Delete();
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("OnlineBackportController.RemoveDeliveryBlip", ex); }
            _lastDeliveredBlip = null;
        }
    }
}
