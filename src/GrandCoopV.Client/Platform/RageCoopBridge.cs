using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using GTA;
using GTA.UI;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Single platform boundary for all non-public RAGECOOP-V interop.
    // All members are resolved once and verified at startup so upstream updates report missing symbols cleanly.
    internal static class RageCoopBridge
    {
        private static bool _initialized;

        public static MethodInfo GetPedByHandle { get; private set; }
        public static MethodInfo GetVehicleByHandle { get; private set; }
        public static FieldInfo PedsByIdField { get; private set; }
        public static FieldInfo VehsByIdField { get; private set; }

        public static FieldInfo MainTickedField { get; private set; }
        public static FieldInfo MainSettingsField { get; private set; }
        public static MethodInfo NetSendVehicleMethod { get; private set; }
        public static MethodInfo NetSendPedMethod { get; private set; }

        public static PropertyInfo SvPosProp { get; private set; }
        public static PropertyInfo SvVelProp { get; private set; }
        public static PropertyInfo SvQuatProp { get; private set; }
        public static PropertyInfo SvIsReadyProp { get; private set; }
        public static PropertyInfo SvRotVelProp { get; private set; }
        public static PropertyInfo SvFlagsProp { get; private set; }
        public static FieldInfo SvIsAircraftField { get; private set; }
        public static Type VehFlagsEnumType { get; private set; }

        public static FieldInfo SpWeaponObjField { get; private set; }
        public static FieldInfo SpLastWeaponCompField { get; private set; }
        public static PropertyInfo SpWeaponCompProp { get; private set; }
        public static PropertyInfo SpCurWeaponHashProp { get; private set; }
        public static PropertyInfo SpSpeedProp { get; private set; }
        public static PropertyInfo SpIsPlayerProp { get; private set; }
        public static PropertyInfo SpOwnerIdProp { get; private set; }
        public static PropertyInfo SpPlayerProp { get; private set; }
        public static PropertyInfo SpIsRagdollProp { get; private set; }
        public static PropertyInfo SpCurrentVehProp { get; private set; }
        public static PropertyInfo SpSeatProp { get; private set; }
        public static PropertyInfo SpIsParaFreeFallProp { get; private set; }
        public static PropertyInfo SpIsParaOpenProp { get; private set; }
        public static PropertyInfo SpIsOnLadderProp { get; private set; }
        public static PropertyInfo SpHeadingProp { get; private set; }
        public static PropertyInfo SpIsAimingProp { get; private set; }
        public static PropertyInfo SpIsReloadingProp { get; private set; }
        public static PropertyInfo SpIsInCoverProp { get; private set; }
        public static PropertyInfo SpAimCoordsProp { get; private set; }
        public static PropertyInfo SpIsJumpingProp { get; private set; }
        public static PropertyInfo SpIsVaultingProp { get; private set; }
        public static PropertyInfo SpIsStealthProp { get; private set; }
        public static PropertyInfo SpIsOnFireProp { get; private set; }
        public static PropertyInfo SpHealthProp { get; private set; }
        public static PropertyInfo SpClothesProp { get; private set; }
        public static FieldInfo SpLastClothesField { get; private set; }
        public static PropertyInfo SvModelProp { get; private set; }
        public static PropertyInfo PlPedIdProp { get; private set; }

        private static PropertyInfo _settingsPedLimitProp;
        private static PropertyInfo _settingsVehLimitProp;
        private static PropertyInfo _settingsShowNameTagProp;
        private static PropertyInfo _settingsDisableTrafficProp;
        private static PropertyInfo _settingsPassengerKeyProp;
        private static PropertyInfo _settingsMenuKeyProp;
        private static MethodInfo _worldThreadTrafficMethod;
        private static FieldInfo _worldThreadTrafficEnabledField;
        private static bool _typingHotkeysSuppressed;
        private static Keys _savedPassengerKey = Keys.None;
        private static Keys _savedMenuKey = Keys.None;
        private static FieldInfo _mainChatField;
        private static PropertyInfo _chatFocusedProp;
        private static PropertyInfo _chatInputProp;
        private static PropertyInfo _apiConfigShowNameTagProp;
        private static PropertyInfo _playerDisplayNameTagProp;
        private static PropertyInfo _syncedPedDisplayNameTagProp;
        private static FieldInfo _syncedPedShowNameTagField;

        public static List<string> InitializeAndVerify()
        {
            var missing = new List<string>();
            if (_initialized) return missing;
            _initialized = true;

            try
            {
                Assembly asm = typeof(SyncedPed).Assembly;
                BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                BindingFlags statFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

                Type poolType = asm.GetType("RageCoop.Client.EntityPool");
                if (poolType != null)
                {
                    GetPedByHandle = poolType.GetMethod("GetPedByHandle", statFlags, null, new Type[] { typeof(int) }, null);
                    GetVehicleByHandle = poolType.GetMethod("GetVehicleByHandle", statFlags, null, new Type[] { typeof(int) }, null);
                    PedsByIdField = poolType.GetField("PedsByID", statFlags);
                    VehsByIdField = poolType.GetField("VehiclesByID", statFlags);
                }

                Type mainType = asm.GetType("RageCoop.Client.Main");
                if (mainType != null)
                {
                    MainTickedField = mainType.GetField("Ticked", statFlags);
                    _mainChatField = mainType.GetField("MainChat", statFlags);
                    if (_mainChatField != null)
                    {
                        Type ct = _mainChatField.FieldType;
                        _chatFocusedProp = ct.GetProperty("Focused", instFlags);
                        _chatInputProp = ct.GetProperty("CurrentInput", instFlags);
                    }
                    MainSettingsField = mainType.GetField("Settings", statFlags | BindingFlags.DeclaredOnly)
                                     ?? mainType.GetField("Settings", statFlags);
                    object settings = MainSettingsField?.GetValue(null);
                    if (settings != null)
                    {
                        Type st = settings.GetType();
                        _settingsPedLimitProp = st.GetProperty("WorldPedSoftLimit", instFlags);
                        _settingsVehLimitProp = st.GetProperty("WorldVehicleSoftLimit", instFlags);
                        _settingsShowNameTagProp = st.GetProperty("ShowPlayerNameTag", instFlags);
                        _settingsDisableTrafficProp = st.GetProperty("DisableTraffic", instFlags);
                        _settingsPassengerKeyProp = st.GetProperty("PassengerKey", instFlags);
                        _settingsMenuKeyProp = st.GetProperty("MenuKey", instFlags);
                    }
                }

                Type cfgType = typeof(API.Config);
                _apiConfigShowNameTagProp = cfgType.GetProperty("ShowPlayerNameTag", statFlags)
                                         ?? cfgType.GetProperty("DisplayNameTag", statFlags);

                Type netType = asm.GetType("RageCoop.Client.Networking");
                if (netType != null)
                {
                    NetSendVehicleMethod = netType.GetMethod("SendVehicle", statFlags, null, new Type[] { typeof(SyncedVehicle), typeof(bool) }, null);
                    NetSendPedMethod = netType.GetMethod("SendPed", statFlags, null, new Type[] { typeof(SyncedPed), typeof(bool) }, null);
                }

                Type worldThreadType = asm.GetType("RageCoop.Client.WorldThread");
                if (worldThreadType != null)
                {
                    _worldThreadTrafficMethod = worldThreadType.GetMethod("Traffic", statFlags, null, new Type[] { typeof(bool) }, null);
                    _worldThreadTrafficEnabledField = worldThreadType.GetField("_trafficEnabled", statFlags);
                }

                Type seType = typeof(SyncedEntity);
                SvPosProp = seType.GetProperty("Position", instFlags);
                SvVelProp = seType.GetProperty("Velocity", instFlags);
                SvQuatProp = seType.GetProperty("Quaternion", instFlags);
                SvIsReadyProp = seType.GetProperty("IsReady", instFlags);
                SvModelProp = seType.GetProperty("Model", instFlags);

                Type svType = typeof(SyncedVehicle);
                SvRotVelProp = svType.GetProperty("RotationVelocity", instFlags);
                SvFlagsProp = svType.GetProperty("Flags", instFlags);
                SvIsAircraftField = svType.GetField("IsAircraft", instFlags);
                if (SvFlagsProp != null) VehFlagsEnumType = SvFlagsProp.PropertyType;

                Type spType = typeof(SyncedPed);
                SpWeaponObjField = spType.GetField("_weaponObj", instFlags);
                SpLastWeaponCompField = spType.GetField("_lastWeaponComponents", instFlags);
                SpWeaponCompProp = spType.GetProperty("WeaponComponents", instFlags);
                SpCurWeaponHashProp = spType.GetProperty("CurrentWeaponHash", instFlags);
                SpSpeedProp = spType.GetProperty("Speed", instFlags);
                SpIsPlayerProp = spType.GetProperty("IsPlayer", instFlags) ?? seType.GetProperty("IsPlayer", instFlags);
                SpOwnerIdProp = spType.GetProperty("OwnerID", instFlags) ?? seType.GetProperty("OwnerID", instFlags);
                SpPlayerProp = spType.GetProperty("Player", instFlags) ?? spType.GetProperty("Owner", instFlags) ?? seType.GetProperty("Owner", instFlags);
                SpIsRagdollProp = spType.GetProperty("IsRagdoll", instFlags);
                SpCurrentVehProp = spType.GetProperty("CurrentVehicle", instFlags);
                SpSeatProp = spType.GetProperty("Seat", instFlags);
                SpIsParaFreeFallProp = spType.GetProperty("IsInParachuteFreeFall", instFlags);
                SpIsParaOpenProp = spType.GetProperty("IsParachuteOpen", instFlags);
                SpIsOnLadderProp = spType.GetProperty("IsOnLadder", instFlags);
                SpHeadingProp = spType.GetProperty("Heading", instFlags);
                SpIsAimingProp = spType.GetProperty("IsAiming", instFlags);
                SpIsReloadingProp = spType.GetProperty("IsReloading", instFlags);
                SpIsInCoverProp = spType.GetProperty("IsInCover", instFlags);
                SpAimCoordsProp = spType.GetProperty("AimCoords", instFlags);
                SpIsJumpingProp = spType.GetProperty("IsJumping", instFlags);
                SpIsVaultingProp = spType.GetProperty("IsVaulting", instFlags);
                SpIsStealthProp = spType.GetProperty("IsInStealthMode", instFlags);
                SpIsOnFireProp = spType.GetProperty("IsOnFire", instFlags);
                SpHealthProp = spType.GetProperty("Health", instFlags);
                SpClothesProp = spType.GetProperty("Clothes", instFlags);
                SpLastClothesField = spType.GetField("_lastClothes", instFlags);
                _syncedPedDisplayNameTagProp = spType.GetProperty("DisplayNameTag", instFlags);
                _syncedPedShowNameTagField = spType.GetField("_showNametag", instFlags);

                Type plType = typeof(RageCoop.Client.Player);
                // Upstream RAGECOOP-V keys a player by their ped's ID (Player.ID == SyncedPed.ID);
                // some forks expose it as PedID. Both are the EntityPool.PedsByID key.
                PlPedIdProp = plType.GetProperty("PedID", instFlags) ?? plType.GetProperty("ID", instFlags);
                _playerDisplayNameTagProp = plType.GetProperty("DisplayNameTag", instFlags);

                if (PedsByIdField == null) missing.Add("EntityPool.PedsByID");
                if (VehsByIdField == null) missing.Add("EntityPool.VehiclesByID");
                if (GetPedByHandle == null) missing.Add("EntityPool.GetPedByHandle");
                if (GetVehicleByHandle == null) missing.Add("EntityPool.GetVehicleByHandle");
                if (MainSettingsField == null) missing.Add("Main.Settings");
                if (MainTickedField == null) missing.Add("Main.Ticked");
                if (NetSendVehicleMethod == null) missing.Add("Networking.SendVehicle");
                if (NetSendPedMethod == null) missing.Add("Networking.SendPed");
                if (SvPosProp == null) missing.Add("SyncedEntity.Position");
                if (SvVelProp == null) missing.Add("SyncedEntity.Velocity");
                if (SvFlagsProp == null) missing.Add("SyncedVehicle.Flags");
                if (SpIsPlayerProp == null) missing.Add("SyncedPed.IsPlayer");
                if (SpOwnerIdProp == null) missing.Add("SyncedPed.OwnerID");
                if (SpCurrentVehProp == null) missing.Add("SyncedPed.CurrentVehicle");

                if (missing.Count > 0)
                {
                    string summary = string.Join(", ", missing);
                    CoopLog.Warning("RAGECOOP bridge missing required member(s): " + summary);
                    Notification.PostTicker("~y~Grand Coop V:~w~ RAGECOOP compatibility notice (missing: " + summary + ")", false);
                }

                var optionalMissing = new List<string>();
                if (PlPedIdProp == null) optionalMissing.Add("Player.PedID/ID");
                if (_playerDisplayNameTagProp == null) optionalMissing.Add("Player.DisplayNameTag");
                if (optionalMissing.Count > 0)
                {
                    CoopLog.Info("RAGECOOP optional member(s) absent on this build (using fallback): " + string.Join(", ", optionalMissing));
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("RageCoopBridge.Init", ex);
            }

            return missing;
        }

        public static ulong ReadTicked()
        {
            if (MainTickedField == null) return 0UL;
            try
            {
                object val = MainTickedField.GetValue(null);
                if (val is ulong) return (ulong)val;
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("RageCoopBridge.ReadTicked", ex);
            }
            return 0UL;
        }

        // True when model, held weapon and clothes already match (so RAGECOOP's full-sync block has nothing to rebuild).
        // Health is synced inline during bypass so MaxHealth clamping on freemode peds never breaks animation bypass.
        public static bool IsPedFullStateInSync(SyncedPed sp)
        {
            Ped p = sp?.MainPed;
            if (p == null || !p.Exists()) return false;
            if (SvModelProp == null || SpClothesProp == null ||
                SpLastClothesField == null || SpCurWeaponHashProp == null)
                return false;
            try
            {
                Model model = (Model)SvModelProp.GetValue(sp, null);
                if (model.Hash != p.Model.Hash) return false;
                if ((uint)(int)p.Weapons.Current.Hash != Convert.ToUInt32(SpCurWeaponHashProp.GetValue(sp, null), CultureInfo.InvariantCulture)) return false;
                if (!ClothesEqual(SpClothesProp.GetValue(sp, null) as byte[], SpLastClothesField.GetValue(sp) as byte[])) return false;
                if (SpHealthProp != null)
                {
                    int hp = Convert.ToInt32(SpHealthProp.GetValue(sp, null), CultureInfo.InvariantCulture);
                    if (hp <= 0) return false;
                    int clamped = Math.Min(hp, Math.Max(100, p.MaxHealth));
                    if (p.Health != clamped) p.Health = clamped;
                }
                return true;
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("RageCoopBridge.IsPedFullStateInSync", ex);
                return false;
            }
        }

        private static bool ClothesEqual(byte[] a, byte[] b)
        {
            if (a == null) return b == null;
            if (b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        public static string BoostEntityLimits(int pedLimit, int vehLimit, bool forceSet)
        {
            try
            {
                object settings = MainSettingsField?.GetValue(null);
                if (settings == null) return "nullSettings";

                int oldP = _settingsPedLimitProp != null ? (int)_settingsPedLimitProp.GetValue(settings, null) : -1;
                int oldV = _settingsVehLimitProp != null ? (int)_settingsVehLimitProp.GetValue(settings, null) : -1;

                if (_settingsPedLimitProp != null && (forceSet || oldP < pedLimit))
                    _settingsPedLimitProp.SetValue(settings, pedLimit, null);
                if (_settingsVehLimitProp != null && (forceSet || oldV < vehLimit))
                    _settingsVehLimitProp.SetValue(settings, vehLimit, null);

                int newP = _settingsPedLimitProp != null ? (int)_settingsPedLimitProp.GetValue(settings, null) : -1;
                int newV = _settingsVehLimitProp != null ? (int)_settingsVehLimitProp.GetValue(settings, null) : -1;
                return string.Format(CultureInfo.InvariantCulture, "ped({0}->{1}) veh({2}->{3})", oldP, newP, oldV, newV);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("RageCoopBridge.BoostLimits", ex);
                return "ERR:" + ex.Message;
            }
        }

        public static void SuppressChatWhileTyping()
        {
            try
            {
                object chat = _mainChatField?.GetValue(null);
                if (chat == null) return;
                if (_chatFocusedProp != null && _chatFocusedProp.CanWrite && (bool)_chatFocusedProp.GetValue(chat, null))
                {
                    _chatFocusedProp.SetValue(chat, false, null);
                }
                if (_chatInputProp != null && _chatInputProp.CanWrite)
                {
                    string cur = _chatInputProp.GetValue(chat, null) as string;
                    if (!string.IsNullOrEmpty(cur)) _chatInputProp.SetValue(chat, string.Empty, null);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RageCoopBridge.SuppressChatWhileTyping", ex); }
        }

        // Temporarily unbinds RAGECOOP's raw KeyDown hotkeys (G = passenger enter, F9 = menu) while typing
        // in the on-screen bug report box, because DISABLE_ALL_CONTROL_ACTIONS does not block WinForms KeyDown.
        public static void SetTypingHotkeySuppression(bool suppress)
        {
            try
            {
                object settings = MainSettingsField?.GetValue(null);
                if (settings == null) return;

                if (suppress)
                {
                    SuppressChatWhileTyping();
                    if (!_typingHotkeysSuppressed)
                    {
                        if (_settingsPassengerKeyProp != null && _settingsPassengerKeyProp.CanRead)
                        {
                            object v = _settingsPassengerKeyProp.GetValue(settings, null);
                            if (v is Keys pk && pk != Keys.None) _savedPassengerKey = pk;
                        }
                        if (_settingsMenuKeyProp != null && _settingsMenuKeyProp.CanRead)
                        {
                            object v = _settingsMenuKeyProp.GetValue(settings, null);
                            if (v is Keys mk && mk != Keys.None) _savedMenuKey = mk;
                        }
                        _typingHotkeysSuppressed = true;
                    }
                    if (_settingsPassengerKeyProp != null && _settingsPassengerKeyProp.CanWrite)
                        _settingsPassengerKeyProp.SetValue(settings, Keys.None, null);
                    if (_settingsMenuKeyProp != null && _settingsMenuKeyProp.CanWrite)
                        _settingsMenuKeyProp.SetValue(settings, Keys.None, null);
                }
                else if (_typingHotkeysSuppressed)
                {
                    _typingHotkeysSuppressed = false;
                    if (_savedPassengerKey != Keys.None && _settingsPassengerKeyProp != null && _settingsPassengerKeyProp.CanWrite)
                        _settingsPassengerKeyProp.SetValue(settings, _savedPassengerKey, null);
                    if (_savedMenuKey != Keys.None && _settingsMenuKeyProp != null && _settingsMenuKeyProp.CanWrite)
                        _settingsMenuKeyProp.SetValue(settings, _savedMenuKey, null);
                    _savedPassengerKey = Keys.None;
                    _savedMenuKey = Keys.None;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RageCoopBridge.SetTypingHotkeySuppression", ex); }
        }

        public static void SetDisableTraffic(bool disable)
        {
            try
            {
                object settings = MainSettingsField?.GetValue(null);
                if (settings != null && _settingsDisableTrafficProp != null && _settingsDisableTrafficProp.CanWrite)
                {
                    _settingsDisableTrafficProp.SetValue(settings, disable, null);
                }
                // WorldThread.OnTick gates traffic on its private _trafficEnabled field, not Main.Settings.DisableTraffic.
                // Invoke WorldThread.Traffic(true) when resuming traffic so RAGECOOP clears its scenario-blocking area
                // and restores vehicle generators, but never invoke Traffic(false) because upstream ChangeTraffic(false)
                // deletes nearby player vehicles and shop clerks.
                if (!disable && _worldThreadTrafficMethod != null)
                {
                    _worldThreadTrafficMethod.Invoke(null, new object[] { true });
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("RageCoopBridge.SetDisableTraffic", ex);
            }
        }

        public static void ApplyPartnerTrafficSuppression(bool suppressNow)
        {
            SetDisableTraffic(suppressNow);
            if (!suppressNow)
            {
                // Use balanced population budget (2) so far-roam traffic stays lightweight, restore far-draw vehicles
                // (omitted by upstream WorldThread.ChangeTraffic(true)), and keep random cops Host-authoritative.
                GTA.Native.Function.Call(GTA.Native.Hash.SET_CREATE_RANDOM_COPS, false);
                GTA.Native.Function.Call(GTA.Native.Hash.SET_VEHICLE_POPULATION_BUDGET, 2);
                GTA.Native.Function.Call(GTA.Native.Hash.SET_PED_POPULATION_BUDGET, 2);
                GTA.Native.Function.Call(GTA.Native.Hash.SET_NUMBER_OF_PARKED_VEHICLES, -1);
                GTA.Native.Function.Call(GTA.Native.Hash.SET_FAR_DRAW_VEHICLES, true);
                GTA.Native.Function.Call(GTA.Native.Hash.SET_RANDOM_BOATS, true);
                GTA.Native.Function.Call(GTA.Native.Hash.SET_RANDOM_TRAINS, true);
            }
            else
            {
                GTA.Native.Function.Call(GTA.Native.Hash.SET_ALL_LOW_PRIORITY_VEHICLE_GENERATORS_ACTIVE, false);
                GTA.Native.Function.Call(GTA.Native.Hash.SET_DISTANT_CARS_ENABLED, false);
                GTA.Native.Function.Call(GTA.Native.Hash.SET_NUMBER_OF_PARKED_VEHICLES, 0);
            }
        }

        public static int ReadTrafficEnabledState()
        {
            if (_worldThreadTrafficEnabledField == null) return -1;
            try
            {
                object val = _worldThreadTrafficEnabledField.GetValue(null);
                if (val is bool b) return b ? 1 : 0;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RageCoopBridge.ReadTrafficEnabledState", ex); }
            return -1;
        }

        public static SyncedVehicle LookupSyncedVehicle(Vehicle v)
        {
            if (v == null || !v.Exists() || GetVehicleByHandle == null) return null;
            try { return GetVehicleByHandle.Invoke(null, new object[] { v.Handle }) as SyncedVehicle; }
            catch (Exception ex) { CoopLog.WarnThrottled("RageCoopBridge.LookupSyncedVehicle", ex); return null; }
        }

        public static SyncedVehicle LookupSyncedVehicle(int id)
        {
            try
            {
                var vehicles = VehsByIdField?.GetValue(null) as Dictionary<int, SyncedVehicle>;
                return vehicles != null && vehicles.TryGetValue(id, out var vehicle) ? vehicle : null;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RageCoopBridge.LookupSyncedVehicleById", ex); return null; }
        }

        public static Ped LookupSyncedPed(int id)
        {
            try
            {
                var peds = PedsByIdField?.GetValue(null) as Dictionary<int, SyncedPed>;
                return peds != null && peds.TryGetValue(id, out var ped) ? ped?.MainPed : null;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RageCoopBridge.LookupSyncedPed", ex); return null; }
        }

        public static int LookupSyncedPedId(Ped ped)
        {
            try
            {
                var synced = GetPedByHandle?.Invoke(null, new object[] { ped.Handle }) as SyncedPed;
                return synced?.ID ?? 0;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RageCoopBridge.LookupSyncedPedId", ex); return 0; }
        }

        public static List<SyncedPed> SnapshotPeds(Dictionary<int, SyncedPed> dp)
        {
            if (dp == null || dp.Count == 0) return new List<SyncedPed>(0);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try { return new List<SyncedPed>(dp.Values); }
                catch (Exception ex)
                {
                    if (attempt == 2) CoopLog.WarnThrottled("RageCoopBridge.SnapshotPeds", ex);
                }
            }
            return new List<SyncedPed>(0);
        }

        public static List<SyncedVehicle> SnapshotVehicles(Dictionary<int, SyncedVehicle> dv)
        {
            if (dv == null || dv.Count == 0) return new List<SyncedVehicle>(0);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try { return new List<SyncedVehicle>(dv.Values); }
                catch (Exception ex)
                {
                    if (attempt == 2) CoopLog.WarnThrottled("RageCoopBridge.SnapshotVehicles", ex);
                }
            }
            return new List<SyncedVehicle>(0);
        }

        public static void ReadEntityPoolSummary(out int pedTot, out int pedLoc, out int pedRem, out int vehTot, out int vehLoc, out int vehRem)
        {
            pedTot = pedLoc = pedRem = vehTot = vehLoc = vehRem = 0;
            try
            {
                Dictionary<int, SyncedPed> dp = PedsByIdField?.GetValue(null) as Dictionary<int, SyncedPed>;
                if (dp != null)
                {
                    foreach (SyncedPed sp in dp.Values)
                    {
                        if (sp == null) continue;
                        pedTot++;
                        if (sp.IsLocal) pedLoc++; else pedRem++;
                    }
                }
                Dictionary<int, SyncedVehicle> dv = VehsByIdField?.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv != null)
                {
                    foreach (SyncedVehicle sv in dv.Values)
                    {
                        if (sv == null) continue;
                        vehTot++;
                        if (sv.IsLocal) vehLoc++; else vehRem++;
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RageCoopBridge.ReadEntityPoolSummary", ex); }
        }

        public static void SetPlayerNameTagsVisible(bool visible, ref bool savedShowNameTag)
        {
            try
            {
                object settings = MainSettingsField?.GetValue(null);
                if (settings != null && _settingsShowNameTagProp != null && _settingsShowNameTagProp.CanWrite)
                {
                    if (!visible)
                    {
                        object cur = _settingsShowNameTagProp.GetValue(settings, null);
                        savedShowNameTag = (cur is bool) ? (bool)cur : true;
                        _settingsShowNameTagProp.SetValue(settings, false, null);
                    }
                    else
                    {
                        _settingsShowNameTagProp.SetValue(settings, savedShowNameTag, null);
                    }
                }

                if (_apiConfigShowNameTagProp != null && _apiConfigShowNameTagProp.CanWrite)
                {
                    _apiConfigShowNameTagProp.SetValue(null, visible ? savedShowNameTag : false, null);
                }

                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null)
                {
                    foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                    {
                        RageCoop.Client.Player pl = kv.Value;
                        if (pl == null) continue;
                        if (_playerDisplayNameTagProp != null && _playerDisplayNameTagProp.CanWrite)
                            _playerDisplayNameTagProp.SetValue(pl, visible, null);

                        if (pl.Character != null)
                        {
                            if (_syncedPedDisplayNameTagProp != null && _syncedPedDisplayNameTagProp.CanWrite)
                                _syncedPedDisplayNameTagProp.SetValue(pl.Character, visible, null);
                            if (_syncedPedShowNameTagField != null)
                                _syncedPedShowNameTagField.SetValue(pl.Character, visible);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("RageCoopBridge.NameTags", ex);
            }
        }

#if GRANDCOOP_DEVTOOLS
        public static void SetScriptCurrentResource(ClientScript script, ClientResource res)
        {
            if (script == null || res == null) return;
            try
            {
                PropertyInfo curResProp = typeof(ClientScript).GetProperty(
                    "CurrentResource",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                curResProp?.SetValue(script, res, null);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("RageCoopBridge.SetResource", ex);
            }
        }

        public static void UnregisterScriptHandlers(Type scriptType)
        {
            if (scriptType == null) return;
            try
            {
                FieldInfo fi = typeof(API).GetField(
                    "CustomEventHandlers",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (fi == null) return;

                Dictionary<int, List<Action<CustomEventReceivedArgs>>> dict =
                    fi.GetValue(null) as Dictionary<int, List<Action<CustomEventReceivedArgs>>>;
                if (dict == null) return;

                lock (dict)
                {
                    List<int> keys = new List<int>(dict.Keys);
                    for (int i = 0; i < keys.Count; i++)
                    {
                        if (!dict.TryGetValue(keys[i], out List<Action<CustomEventReceivedArgs>> list) || list == null)
                            continue;

                        var filtered = new List<Action<CustomEventReceivedArgs>>(list.Count);
                        bool removedAny = false;
                        for (int j = 0; j < list.Count; j++)
                        {
                            Action<CustomEventReceivedArgs> h = list[j];
                            if (h != null && h.Method != null && h.Method.DeclaringType == scriptType)
                            {
                                removedAny = true;
                                continue;
                            }
                            filtered.Add(h);
                        }

                        if (removedAny) dict[keys[i]] = filtered;
                    }
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("RageCoopBridge.UnregisterHandlers", ex);
            }
        }
#endif
    }
}
