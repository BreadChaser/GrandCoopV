using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using GTA;
using GTA.Math;
using GTA.Native;

namespace GrandCoopV.Client
{
    internal sealed class DoorSyncController
    {
        private readonly Func<bool> _isRunning;
        private readonly Func<bool> _isHost;
        private readonly Func<Vector3> _getLastSeenHostPos;

        public DoorSyncController(Func<bool> isRunning, Func<bool> isHost, Func<Vector3> getLastSeenHostPos)
        {
            _isRunning = isRunning;
            _isHost = isHost;
            _getLastSeenHostPos = getLastSeenHostPos;
        }

        public int LastHostDoorCount => _lastHostDoorCount;

        public int ConsumeDoorsUnlockedCount()
        {
            int count = _doorsUnlockedCount;
            _doorsUnlockedCount = 0;
            return count;
        }

        private class SyncedDoorInfo
        {
            public int HostDoorHash;
            public int ModelHash;
            public Vector3 Pos;
            public bool HostUnlocked;
            public int HostState;
            public float OpenRatio;
            public float AutoDist;
            public int BuddyDoorHash;
            public bool BuddyHashResolved;
        }

        private struct SafehouseZone
        {
            public Vector3 Center;
            public float Radius;
            public SafehouseZone(float x, float y, float z, float r)
            {
                Center = new Vector3(x, y, z);
                Radius = r;
            }
        }

        // Protagonist safehouses, story hubs & Ammu-Nation gun stores
        // (GTA V's door_controller & shop_controller lock these for Freemode / non-matching protagonists)
        private static readonly SafehouseZone[] StorySafehouses = new SafehouseZone[]
        {
            new SafehouseZone(-813.60f, 179.47f, 72.16f, 40f),   // Michael's Mansion + Driveway Gate + Garage
            new SafehouseZone(-14.38f, -1438.51f, 31.11f, 25f),  // Franklin's Aunt Denise's House + Garage
            new SafehouseZone(3.74f, 528.71f, 174.63f, 40f),     // Franklin's Vinewood Hills House + Garage + Gate
            new SafehouseZone(1975.0f, 3819.0f, 33.4f, 25f),     // Trevor's Trailer
            new SafehouseZone(-1150.70f, -1520.71f, 10.63f, 22f),// Floyd's Apartment
            new SafehouseZone(115.0f, -1296.0f, 29.2f, 28f),     // Vanilla Unicorn / Trevor's Office
            new SafehouseZone(1273.0f, -1712.0f, 54.8f, 22f),    // Lester's House
            new SafehouseZone(716.84f, -962.05f, 31.59f, 32f),   // Lester's Garment Factory
            new SafehouseZone(-38.62f, -1099.01f, 27.31f, 35f),  // Simeon's Dealership
            new SafehouseZone(408.8f, -1638.8f, 29.3f, 38f),     // LSPD Auto Impound / Tow Lot
            // All 11 Ammu-Nation Gun Stores (shop_controller locks these for Freemode Partners!)
            new SafehouseZone(22.0f, -1107.0f, 29.8f, 28f),      // Pillbox Hill (Range)
            new SafehouseZone(810.0f, -2157.0f, 29.6f, 28f),     // Cypress Flats (Range)
            new SafehouseZone(252.0f, -50.0f, 69.9f, 24f),       // Hawick
            new SafehouseZone(842.0f, -1033.0f, 28.2f, 24f),     // La Mesa
            new SafehouseZone(-662.0f, -935.0f, 21.8f, 24f),     // Little Seoul
            new SafehouseZone(-1306.0f, -394.0f, 36.7f, 24f),    // Morningwood
            new SafehouseZone(-3172.0f, 1088.0f, 20.8f, 24f),    // Chumash
            new SafehouseZone(-1117.0f, 2698.0f, 18.6f, 24f),    // Zancudo / Route 68
            new SafehouseZone(1693.0f, 3760.0f, 34.7f, 24f),     // Sandy Shores
            new SafehouseZone(-330.0f, 6084.0f, 31.5f, 24f),     // Paleto Bay
            new SafehouseZone(2567.0f, 294.0f, 108.7f, 24f),     // Tataviam Mountains
            // Los Santos Customs, Beeker's Garage & Benny's
            new SafehouseZone(-356.0f, -134.0f, 39.0f, 32f),     // LSC Burton
            new SafehouseZone(731.0f, -1088.0f, 22.2f, 32f),     // LSC La Mesa
            new SafehouseZone(-1155.0f, -2007.0f, 13.2f, 32f),   // LSC LSIA
            new SafehouseZone(1175.0f, 2640.0f, 37.8f, 32f),     // LSC Route 68
            new SafehouseZone(110.0f, 6626.0f, 31.8f, 32f),      // Beeker's Garage Paleto Bay
            new SafehouseZone(-211.0f, -1324.0f, 30.9f, 32f),    // Benny's Original Motor Works
            // Bars, Nightlife & Vespucci Movie Masks
            new SafehouseZone(-1338.1f, -1278.2f, 4.9f, 18f),    // Vespucci Movie Masks
            new SafehouseZone(1983.5f, 3053.5f, 47.2f, 22f),     // Yellow Jack Inn
            new SafehouseZone(-561.7f, 286.6f, 82.2f, 24f),      // Tequi-la-la
            new SafehouseZone(-302.5f, 6260.4f, 31.5f, 22f),     // Hen House Paleto Bay
            new SafehouseZone(-2195.8f, 4291.7f, 49.2f, 22f),    // Hookies
            new SafehouseZone(-1393.0f, -606.7f, 30.3f, 26f),    // Bahama Mamas
            // Clothing Stores (Ponsonbys, Suburban, Binco / Discount)
            new SafehouseZone(-710.0f, -153.0f, 37.4f, 22f),     // Ponsonbys Rockford Hills
            new SafehouseZone(-163.0f, -303.0f, 39.7f, 22f),     // Ponsonbys Burton
            new SafehouseZone(-1450.0f, -237.0f, 49.8f, 22f),    // Ponsonbys Morningwood
            new SafehouseZone(125.0f, -223.0f, 54.6f, 22f),      // Suburban Hawick
            new SafehouseZone(-1193.0f, -768.0f, 17.3f, 22f),    // Suburban Del Perro
            new SafehouseZone(614.0f, 2762.0f, 42.1f, 22f),      // Suburban Harmony
            new SafehouseZone(-3170.0f, 1044.0f, 20.9f, 22f),    // Suburban Chumash
            new SafehouseZone(75.0f, -1392.0f, 29.4f, 22f),      // Discount Strawberry
            new SafehouseZone(425.0f, -806.0f, 29.5f, 22f),      // Binco Textile City
            new SafehouseZone(-822.0f, -1073.0f, 11.3f, 22f),    // Binco Vespucci
            new SafehouseZone(1693.0f, 4822.0f, 42.1f, 22f),     // Discount Grapeseed
            new SafehouseZone(1196.0f, 2710.0f, 38.2f, 22f),     // Discount Route 68
            new SafehouseZone(-1101.0f, 2710.0f, 19.1f, 22f),    // Discount Zancudo
            new SafehouseZone(4.0f, 6512.0f, 31.9f, 22f),        // Discount Paleto Bay
            // Barber Shops & Tattoo Parlors
            new SafehouseZone(-814.0f, -184.0f, 37.6f, 20f),     // Bob Mulet Rockford
            new SafehouseZone(136.0f, -1708.0f, 29.3f, 20f),     // Herr Kutz Davis
            new SafehouseZone(-1282.0f, -1117.0f, 7.0f, 20f),    // Beachcombover Vespucci
            new SafehouseZone(1931.0f, 3729.0f, 32.8f, 20f),     // O'Sheas Sandy Shores
            new SafehouseZone(1212.0f, -472.0f, 66.2f, 20f),     // Herr Kutz Mirror Park
            new SafehouseZone(-33.0f, -152.0f, 57.1f, 20f),      // Herr Kutz Hawick
            new SafehouseZone(-278.0f, 6228.0f, 31.7f, 20f),     // Herr Kutz Paleto Bay
            new SafehouseZone(1322.0f, -1652.0f, 52.3f, 20f),    // Tattoo El Burro
            new SafehouseZone(-1154.0f, -1425.0f, 5.0f, 20f),    // Tattoo Vespucci
            new SafehouseZone(322.0f, 180.0f, 103.6f, 20f),      // Tattoo Vinewood
            new SafehouseZone(-3170.0f, 1075.0f, 20.8f, 20f),    // Tattoo Chumash
            new SafehouseZone(1864.0f, 3747.0f, 33.0f, 20f),     // Tattoo Sandy Shores
            new SafehouseZone(-293.0f, 6200.0f, 31.5f, 20f),     // Tattoo Paleto Bay
            // 24/7, LTD & Rob's Liquor Convenience Stores
            new SafehouseZone(25.0f, -1347.0f, 29.5f, 20f),      // 24/7 Strawberry
            new SafehouseZone(-48.0f, -1757.0f, 29.4f, 20f),     // LTD Davis
            new SafehouseZone(-707.0f, -914.0f, 19.2f, 20f),     // LTD Little Seoul
            new SafehouseZone(-1222.0f, -907.0f, 12.3f, 20f),    // Rob's Liquor Vespucci
            new SafehouseZone(-1487.0f, -379.0f, 40.2f, 20f),    // Rob's Liquor Morningwood
            new SafehouseZone(1135.0f, -982.0f, 46.4f, 20f),     // Rob's Liquor El Burro
            new SafehouseZone(374.0f, 326.0f, 103.6f, 20f),      // 24/7 Clinton Ave
            new SafehouseZone(1163.0f, -323.0f, 69.2f, 20f),     // LTD Mirror Park
            new SafehouseZone(2557.0f, 382.0f, 108.6f, 20f),     // 24/7 Palomino Fwy
            new SafehouseZone(-3039.0f, 585.0f, 7.9f, 20f),      // 24/7 Inseno Rd
            new SafehouseZone(-3242.0f, 1001.0f, 12.8f, 20f),    // 24/7 Barbareno Rd
            new SafehouseZone(547.0f, 2671.0f, 42.2f, 20f),      // 24/7 Harmony
            new SafehouseZone(1961.0f, 3740.0f, 32.3f, 20f),     // 24/7 Sandy Shores
            new SafehouseZone(1698.0f, 4924.0f, 42.1f, 20f),     // LTD Grapeseed
            new SafehouseZone(1729.0f, 6414.0f, 35.0f, 20f),     // 24/7 Mount Chiliad
        };

        private static readonly HashSet<int> AutoOpenGarageDoorModels = BuildAutoOpenGarageDoorModels();
        private static readonly HashSet<int> SlidingGateModels = BuildSlidingGateModels();

        public static bool IsGateOrGarageDoorModel(int modelHash)
        {
            return modelHash != 0 && (SlidingGateModels.Contains(modelHash) || AutoOpenGarageDoorModels.Contains(modelHash));
        }

        private static HashSet<int> BuildSlidingGateModels()
        {
            string[] names = new string[]
            {
                "prop_facgate_01", "prop_facgate_01b", "prop_facgate_02_l", "prop_facgate_03_l", "prop_facgate_03_r",
                "prop_facgate_04_l", "prop_facgate_04_r", "prop_facgate_05_r", "prop_facgate_06_l", "prop_facgate_06_r",
                "prop_facgate_07", "prop_facgate_07b", "prop_facgate_08",
                "prop_gate_airport_01", "prop_gate_cult_01_l", "prop_gate_cult_01_r", "prop_gate_docks_ld",
                "prop_gate_farm_01a", "prop_gate_military_01", "prop_gate_prison_01",
                "prop_lrggate_01_l", "prop_lrggate_01_r", "prop_lrggate_02", "prop_lrggate_03a", "prop_lrggate_05a", "prop_lrggate_06a",
                "prop_fnclink_02gate1", "prop_fnclink_02gate2", "prop_fnclink_02gate6_l", "prop_fnclink_02gate6_r", "prop_fnclink_02gate7",
                "prop_fnclink_03gate1", "prop_fnclink_03gate2", "prop_fnclink_03gate5",
                "prop_sec_barier_02a", "prop_sec_barier_02b", "prop_sec_barier_04a", "prop_sec_barier_04b",
                "prop_sec_gate_01b", "prop_sec_gate_01c", "prop_sec_gate_01d", "v_ilev_rc_door2"
            };
            var set = new HashSet<int>();
            for (int i = 0; i < names.Length; i++)
            {
                set.Add(unchecked((int)GrandCoopV.Core.WeaponAttachmentCatalog.ComputeJoaat(names[i])));
            }
            return set;
        }

        private static HashSet<int> BuildAutoOpenGarageDoorModels()
        {
            string[] names = new string[]
            {
                "v_ilev_carmod3door", "lr_prop_supermod_door_01",
                "prop_gar_door_01", "prop_gar_door_02", "prop_gar_door_03", "prop_gar_door_04", "prop_gar_door_05",
                "prop_ch2_09b_hs01_garagedoor", "prop_ch1_07_door_01l", "prop_ch1_07_door_01r",
                "v_ilev_ta_door", "prop_com_gar_door_01", "prop_cs4_10_tr_gd_01"
            };
            var set = new HashSet<int>();
            for (int i = 0; i < names.Length; i++)
            {
                set.Add(unchecked((int)GrandCoopV.Core.WeaponAttachmentCatalog.ComputeJoaat(names[i])));
            }
            return set;
        }

        private sealed class LocalUnlockedDoor
        {
            public int DoorHash;
            public int ModelHash;
            public int PropHandle;
            public Vector3 Pos;
        }
        private readonly List<LocalUnlockedDoor> _localUnlockedDoors = new List<LocalUnlockedDoor>();

        private readonly List<SyncedDoorInfo> _syncedDoors = new List<SyncedDoorInfo>();
        private readonly HashSet<int> _hostLockedDoorHashes = new HashSet<int>();
        private readonly List<Vector3> _hostLockedDoorPositions = new List<Vector3>();
        private readonly HashSet<int> _ratioForcedDoors = new HashSet<int>();
        private readonly Dictionary<int, Vector3> _noColDoorProps = new Dictionary<int, Vector3>();
        private DateTime _lastBuddyLocalDoorScan = DateTime.MinValue;
        private int _doorsUnlockedCount = 0;
        private int _lastHostDoorCount = 0;

        public void ClearSyncedDoors()
        {
            foreach (int hash in _ratioForcedDoors)
            {
                if (hash != 0 && Function.Call<bool>(Hash.IS_DOOR_REGISTERED_WITH_SYSTEM, hash))
                {
                    Function.Call(Hash.DOOR_SYSTEM_SET_OPEN_RATIO, hash, 0.0f, false, false);
                    Function.Call(Hash.DOOR_SYSTEM_SET_DOOR_STATE, hash, 0, false, false);
                }
            }
            foreach (KeyValuePair<int, Vector3> kv in _noColDoorProps)
            {
                if (kv.Key != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, kv.Key))
                {
                    Function.Call(Hash.SET_ENTITY_COLLISION, kv.Key, true, true);
                }
            }
            _syncedDoors.Clear();
            _hostLockedDoorHashes.Clear();
            _hostLockedDoorPositions.Clear();
            _ratioForcedDoors.Clear();
            _noColDoorProps.Clear();
            _localUnlockedDoors.Clear();
        }

        // ============================================================
        // HOST: SCAN NEARBY REGISTERED DOORS & ENCODE FOR BUDDY
        // ============================================================
        public string BuildHostDoorsPayload(Ped hostPed)
        {
            if (hostPed == null || !hostPed.Exists()) { _lastHostDoorCount = 0; return ""; }
            Vector3 hostPos = hostPed.Position;

            Prop[] props = World.GetNearbyProps(hostPos, 80f);
            if (props == null || props.Length == 0) { _lastHostDoorCount = 0; return ""; }

            var seenHashes = new HashSet<int>();
            var found = new List<SyncedDoorInfo>();

            for (int i = 0; i < props.Length; i++)
            {
                Prop p = props[i];
                if (p == null || !p.Exists()) continue;

                Vector3 pos = p.Position;
                int model = p.Model.Hash;
                int doorHash = 0;
                bool inDoorSystem = false;

                using (OutputArgument outHash = new OutputArgument())
                {
                    if (Function.Call<bool>(Hash.DOOR_SYSTEM_FIND_EXISTING_DOOR, pos.X, pos.Y, pos.Z, model, outHash))
                    {
                        doorHash = outHash.GetResult<int>();
                        inDoorSystem = doorHash != 0;
                    }
                }

                if (!inDoorSystem)
                {
                    // Also sync script-slid gates & garage doors that aren't registered in DOOR_SYSTEM (e.g. Impound / mission gates)
                    if (!SlidingGateModels.Contains(model) && !AutoOpenGarageDoorModels.Contains(model))
                        continue;

                    int syntheticKey = unchecked(model ^ ((int)Math.Round(pos.X) * 73856093) ^ ((int)Math.Round(pos.Y) * 19349663));
                    if (!seenHashes.Add(syntheticKey)) continue;

                    bool legLocked = false;
                    float legHeading = 0f;
                    using (OutputArgument outLocked = new OutputArgument())
                    using (OutputArgument outHeading = new OutputArgument())
                    {
                        Function.Call(Hash.GET_STATE_OF_CLOSEST_DOOR_OF_TYPE, model, pos.X, pos.Y, pos.Z, outLocked, outHeading);
                        legLocked = outLocked.GetResult<bool>();
                        legHeading = outHeading.GetResult<float>();
                    }

                    found.Add(new SyncedDoorInfo
                    {
                        HostDoorHash = 0,
                        ModelHash = model,
                        Pos = pos,
                        HostUnlocked = !legLocked || Math.Abs(legHeading) > 0.1f,
                        HostState = 5,
                        OpenRatio = Math.Abs(legHeading) > 0.1f ? legHeading : 1.0f,
                        AutoDist = 12.0f
                    });
                    continue;
                }

                if (!seenHashes.Add(doorHash)) continue;

                int state = Function.Call<int>(Hash.DOOR_SYSTEM_GET_DOOR_STATE, doorHash);
                float ratio = Function.Call<float>(Hash.DOOR_SYSTEM_GET_OPEN_RATIO, doorHash);
                float autoDist = Function.Call<float>(Hash.DOOR_SYSTEM_GET_AUTOMATIC_DISTANCE, doorHash);

                bool legacyLocked = false;
                using (OutputArgument outLocked = new OutputArgument())
                using (OutputArgument outHeading = new OutputArgument())
                {
                    Function.Call(Hash.GET_STATE_OF_CLOSEST_DOOR_OF_TYPE, model, pos.X, pos.Y, pos.Z, outLocked, outHeading);
                    legacyLocked = outLocked.GetResult<bool>();
                }

                bool visiblyOpen = Math.Abs(ratio) > 0.12f;
                bool isUnlocked = visiblyOpen || ((state == 0 || state == 3 || state == 4 || state == 5 || state == 6) && !legacyLocked);

                found.Add(new SyncedDoorInfo
                {
                    HostDoorHash = doorHash,
                    ModelHash = model,
                    Pos = pos,
                    HostUnlocked = isUnlocked,
                    HostState = state,
                    OpenRatio = ratio,
                    AutoDist = autoDist
                });
            }

            if (found.Count == 0) { _lastHostDoorCount = 0; return ""; }

            // Sort closest first and cap at 28 doors to keep packet compact
            found.Sort((a, b) => a.Pos.DistanceToSquared(hostPos).CompareTo(b.Pos.DistanceToSquared(hostPos)));
            int count = Math.Min(found.Count, 28);
            _lastHostDoorCount = count;

            StringBuilder sb = new StringBuilder(count * 48);
            for (int i = 0; i < count; i++)
            {
                SyncedDoorInfo d = found[i];
                if (i > 0) sb.Append(';');
                sb.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "{0},{1},{2:F2},{3:F2},{4:F2},{5},{6},{7:F2},{8:F2}",
                    d.HostDoorHash,
                    d.ModelHash,
                    d.Pos.X,
                    d.Pos.Y,
                    d.Pos.Z,
                    d.HostUnlocked ? 1 : 0,
                    d.HostState,
                    d.OpenRatio,
                    d.AutoDist
                );
            }
            return sb.ToString();
        }

        // ============================================================
        // BUDDY: RECEIVE HOST DOORS SNAPSHOT
        // ============================================================
        public void ApplySyncedHostDoors(string encodedDoors)
        {
            _syncedDoors.Clear();
            _hostLockedDoorHashes.Clear();
            _hostLockedDoorPositions.Clear();

            if (string.IsNullOrEmpty(encodedDoors)) return;

            string[] entries = encodedDoors.Split(';');
            for (int i = 0; i < entries.Length; i++)
            {
                string[] f = entries[i].Split(',');
                if (f.Length < 9) continue;

                int doorHash, modelHash, unlockedInt, hostState;
                float x, y, z, ratio, autoDist;
                if (!int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out doorHash)) continue;
                if (!int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out modelHash)) continue;
                if (!float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out x)) continue;
                if (!float.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) continue;
                if (!float.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out z)) continue;
                if (!int.TryParse(f[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out unlockedInt)) continue;
                if (!int.TryParse(f[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out hostState)) continue;
                if (!float.TryParse(f[7], NumberStyles.Float, CultureInfo.InvariantCulture, out ratio)) continue;
                if (!float.TryParse(f[8], NumberStyles.Float, CultureInfo.InvariantCulture, out autoDist)) continue;

                Vector3 pos = new Vector3(x, y, z);
                bool unlocked = (unlockedInt != 0);

                if (!unlocked)
                {
                    _hostLockedDoorHashes.Add(doorHash);
                    _hostLockedDoorPositions.Add(pos);
                }

                _syncedDoors.Add(new SyncedDoorInfo
                {
                    HostDoorHash = doorHash,
                    ModelHash = modelHash,
                    Pos = pos,
                    HostUnlocked = unlocked,
                    HostState = hostState,
                    OpenRatio = ratio,
                    AutoDist = autoDist,
                    BuddyDoorHash = 0,
                    BuddyHashResolved = false
                });
            }
        }

        // ============================================================
        // BUDDY: ENFORCE HOST DOOR STATES EVERY FRAME (BEATS door_controller!)
        // ============================================================
        public void TickBuddyDoorSync()
        {
            if (_isHost() || !_isRunning()) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            Vector3 myPos = me.Position;

            // 1. Apply all doors Host explicitly reported as unlocked/open
            for (int i = 0; i < _syncedDoors.Count; i++)
            {
                ApplyHostSyncedDoor(_syncedDoors[i], myPos);
            }

            // 2. Enforce cached local shop/safehouse/proximity doors EVERY FRAME (beats shop_controller & door_controller!)
            for (int i = 0; i < _localUnlockedDoors.Count; i++)
            {
                EnforceLocalUnlockedDoor(_localUnlockedDoors[i], myPos);
            }

            // 2b. Restore collision on any temporarily pass-through shop door once Partner walks away (never leave doors non-solid!)
            if (_noColDoorProps.Count > 0)
            {
                List<int> restoreProps = null;
                foreach (KeyValuePair<int, Vector3> kv in _noColDoorProps)
                {
                    bool exists = kv.Key != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, kv.Key);
                    if (!exists || myPos.DistanceToSquared(kv.Value) >= 3.0f * 3.0f)
                    {
                        if (exists) Function.Call(Hash.SET_ENTITY_COLLISION, kv.Key, true, true);
                        if (restoreProps == null) restoreProps = new List<int>();
                        restoreProps.Add(kv.Key);
                    }
                }
                if (restoreProps != null)
                {
                    for (int i = 0; i < restoreProps.Count; i++) _noColDoorProps.Remove(restoreProps[i]);
                }
            }

            // 2c. Release any ratio-forced door that is no longer in Host's active door snapshot so it cannot stay stuck open
            if (_ratioForcedDoors.Count > 0)
            {
                List<int> orphanHashes = null;
                foreach (int forcedHash in _ratioForcedDoors)
                {
                    bool stillSynced = false;
                    for (int i = 0; i < _syncedDoors.Count; i++)
                    {
                        if (_syncedDoors[i].BuddyDoorHash == forcedHash || _syncedDoors[i].HostDoorHash == forcedHash)
                        {
                            stillSynced = true;
                            break;
                        }
                    }
                    if (!stillSynced)
                    {
                        if (forcedHash != 0 && Function.Call<bool>(Hash.IS_DOOR_REGISTERED_WITH_SYSTEM, forcedHash))
                        {
                            Function.Call(Hash.DOOR_SYSTEM_SET_OPEN_RATIO, forcedHash, 0.0f, false, false);
                            Function.Call(Hash.DOOR_SYSTEM_SET_DOOR_STATE, forcedHash, 0, false, false);
                        }
                        if (orphanHashes == null) orphanHashes = new List<int>();
                        orphanHashes.Add(forcedHash);
                    }
                }
                if (orphanHashes != null)
                {
                    for (int i = 0; i < orphanHashes.Count; i++) _ratioForcedDoors.Remove(orphanHashes[i]);
                }
            }

            // 3. Every 350ms: local proximity scan for doors locked ONLY on Buddy
            //    (e.g., Ammu-Nations/shops locked by shop_controller for Freemode peds, safehouses, or legacy non-DOOR_SYSTEM doors)
            DateTime now = DateTime.UtcNow;
            if ((now - _lastBuddyLocalDoorScan).TotalMilliseconds >= 350)
            {
                _lastBuddyLocalDoorScan = now;
                ScanBuddyNearbyLockedDoors(myPos);
            }
        }

        private void ApplyHostSyncedDoor(SyncedDoorInfo d, Vector3 myPos)
        {
            if (!d.HostUnlocked) return;

            float distSq = myPos.DistanceToSquared(d.Pos);
            if (distSq > 65f * 65f) return;

            if (!d.BuddyHashResolved)
            {
                int bHash = 0;
                using (OutputArgument outHash = new OutputArgument())
                {
                    if (Function.Call<bool>(Hash.DOOR_SYSTEM_FIND_EXISTING_DOOR, d.Pos.X, d.Pos.Y, d.Pos.Z, d.ModelHash, outHash))
                    {
                        bHash = outHash.GetResult<int>();
                    }
                }
                if (bHash == 0 && d.HostDoorHash != 0 &&
                    Function.Call<bool>(Hash.IS_DOOR_REGISTERED_WITH_SYSTEM, d.HostDoorHash))
                {
                    bHash = d.HostDoorHash;
                }
                if (bHash == 0)
                {
                    // Sliding gates move 4-8m sideways when open on Host, so search nearby matching props at Partner's closed position!
                    Prop localGate = FindClosestPropByModel(d.Pos, d.ModelHash, 12f);
                    if (localGate != null && localGate.Exists())
                    {
                        Vector3 lp = localGate.Position;
                        using (OutputArgument outHash = new OutputArgument())
                        {
                            if (Function.Call<bool>(Hash.DOOR_SYSTEM_FIND_EXISTING_DOOR, lp.X, lp.Y, lp.Z, d.ModelHash, outHash))
                            {
                                bHash = outHash.GetResult<int>();
                            }
                        }
                    }
                }
                if (bHash != 0)
                {
                    d.BuddyDoorHash = bHash;
                    d.BuddyHashResolved = true;
                }
            }

            if (d.BuddyDoorHash == 0 && (SlidingGateModels.Contains(d.ModelHash) || AutoOpenGarageDoorModels.Contains(d.ModelHash)))
            {
                // Non-DOOR_SYSTEM script-slid gate/garage door: mirror Host's live open position directly!
                Prop localGate = FindClosestPropByModel(d.Pos, d.ModelHash, 12f);
                if (localGate != null && localGate.Exists())
                {
                    float gap = localGate.Position.DistanceTo(d.Pos);
                    if (gap > 0.35f && gap < 12f)
                    {
                        localGate.IsPositionFrozen = true;
                        localGate.PositionNoOffset = Vector3.Lerp(localGate.Position, d.Pos, 0.35f);
                    }
                }
            }

            if (d.BuddyDoorHash != 0)
            {
                int curState = Function.Call<int>(Hash.DOOR_SYSTEM_GET_DOOR_STATE, d.BuddyDoorHash);
                if (curState != 0 && curState != 3 && curState != 5)
                {
                    Function.Call(Hash.DOOR_SYSTEM_SET_DOOR_STATE, d.BuddyDoorHash, 0, false, true);
                    _doorsUnlockedCount++;
                }

                // Sync automatic opening distance (garage doors, mansion driveway gates, sliding doors)
                if (d.AutoDist > 0.1f)
                {
                    float curAuto = Function.Call<float>(Hash.DOOR_SYSTEM_GET_AUTOMATIC_DISTANCE, d.BuddyDoorHash);
                    if (curAuto < d.AutoDist - 0.5f)
                    {
                        Function.Call(Hash.DOOR_SYSTEM_SET_AUTOMATIC_DISTANCE, d.BuddyDoorHash, d.AutoDist, false, true);
                    }
                }

                // Mirror open ratio ONLY for automatic / garage / scripted-forced doors (never latch normal hinged doors open!)
                float curRatio = Function.Call<float>(Hash.DOOR_SYSTEM_GET_OPEN_RATIO, d.BuddyDoorHash);
                GrandCoopV.Core.DoorRatioAction ratioAct = GrandCoopV.Core.DoorSyncPolicy.EvaluateHostDoorRatio(
                    d.AutoDist, d.HostState, d.OpenRatio, curRatio, _ratioForcedDoors.Contains(d.BuddyDoorHash));
                if (ratioAct == GrandCoopV.Core.DoorRatioAction.MirrorOpenRatio)
                {
                    Function.Call(Hash.DOOR_SYSTEM_SET_OPEN_RATIO, d.BuddyDoorHash, d.OpenRatio, false, true);
                    _ratioForcedDoors.Add(d.BuddyDoorHash);
                }
                else if (ratioAct == GrandCoopV.Core.DoorRatioAction.ReleaseToNaturalPhysics)
                {
                    Function.Call(Hash.DOOR_SYSTEM_SET_OPEN_RATIO, d.BuddyDoorHash, 0.0f, false, false);
                    Function.Call(Hash.DOOR_SYSTEM_SET_DOOR_STATE, d.BuddyDoorHash, 0, false, false);
                    _ratioForcedDoors.Remove(d.BuddyDoorHash);
                }
            }

            // Also clear legacy lock if Buddy is close to the door (preserving current swing heading!)
            if (distSq <= 22f * 22f)
            {
                bool bLocked = false;
                float bHeading = 0f;
                using (OutputArgument outLocked = new OutputArgument())
                using (OutputArgument outHeading = new OutputArgument())
                {
                    Function.Call(Hash.GET_STATE_OF_CLOSEST_DOOR_OF_TYPE, d.ModelHash, d.Pos.X, d.Pos.Y, d.Pos.Z, outLocked, outHeading);
                    bLocked = outLocked.GetResult<bool>();
                    bHeading = outHeading.GetResult<float>();
                }
                if (bLocked)
                {
                    Function.Call(Hash.SET_STATE_OF_CLOSEST_DOOR_OF_TYPE, d.ModelHash, d.Pos.X, d.Pos.Y, d.Pos.Z, false, bHeading, false);
                    _doorsUnlockedCount++;
                }
            }
        }

        private void EnforceLocalUnlockedDoor(LocalUnlockedDoor ld, Vector3 myPos)
        {
            float dSq = myPos.DistanceToSquared(ld.Pos);
            if (dSq > 30f * 30f) return;

            bool inShopOrSafehouse = IsInsideAnySafehouse(ld.Pos);
            // Outside shops/safehouses, respect Host-locked doors; INSIDE shops/safehouses (Ammu-Nation, LSC, 24/7, etc.)
            // ALWAYS keep doors unlocked so Partners can walk straight in even if shop_controller fights it!
            if (!inShopOrSafehouse && IsHostExplicitlyLockingDoor(ld.DoorHash, ld.Pos)) return;

            if (ld.DoorHash != 0)
            {
                int curState = Function.Call<int>(Hash.DOOR_SYSTEM_GET_DOOR_STATE, ld.DoorHash);
                if (curState != 0 && curState != 3 && curState != 5)
                {
                    Function.Call(Hash.DOOR_SYSTEM_SET_DOOR_STATE, ld.DoorHash, 0, false, true);
                    _doorsUnlockedCount++;
                }
                if (inShopOrSafehouse && AutoOpenGarageDoorModels.Contains(ld.ModelHash))
                {
                    float curAuto = Function.Call<float>(Hash.DOOR_SYSTEM_GET_AUTOMATIC_DISTANCE, ld.DoorHash);
                    if (curAuto < 10.0f)
                    {
                        Function.Call(Hash.DOOR_SYSTEM_SET_AUTOMATIC_DISTANCE, ld.DoorHash, 12.0f, false, true);
                    }
                }
            }

            bool bLocked = false;
            float bHeading = 0f;
            using (OutputArgument outLocked = new OutputArgument())
            using (OutputArgument outHeading = new OutputArgument())
            {
                Function.Call(Hash.GET_STATE_OF_CLOSEST_DOOR_OF_TYPE, ld.ModelHash, ld.Pos.X, ld.Pos.Y, ld.Pos.Z, outLocked, outHeading);
                bLocked = outLocked.GetResult<bool>();
                bHeading = outHeading.GetResult<float>();
            }
            if (bLocked)
            {
                Function.Call(Hash.SET_STATE_OF_CLOSEST_DOOR_OF_TYPE, ld.ModelHash, ld.Pos.X, ld.Pos.Y, ld.Pos.Z, false, bHeading, false);
                _doorsUnlockedCount++;
            }
            if (ld.PropHandle != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, ld.PropHandle))
            {
                Function.Call(Hash.FREEZE_ENTITY_POSITION, ld.PropHandle, false);
                if (inShopOrSafehouse)
                {
                    // Temporary pass-through ONLY if shop_controller still locks a door right in front of Partner;
                    // _noColDoorProps guarantees collision restores cleanly once Partner moves >= 3.0m away.
                    if (bLocked && dSq <= 2.2f * 2.2f)
                    {
                        Function.Call(Hash.SET_ENTITY_COLLISION, ld.PropHandle, false, false);
                        _noColDoorProps[ld.PropHandle] = ld.Pos;
                    }
                    else if (dSq >= 3.0f * 3.0f && _noColDoorProps.Remove(ld.PropHandle))
                    {
                        Function.Call(Hash.SET_ENTITY_COLLISION, ld.PropHandle, true, true);
                    }
                }
            }
        }

        private bool IsHostExplicitlyLockingDoor(int doorHash, Vector3 pos)
        {
            if (doorHash != 0 && _hostLockedDoorHashes.Contains(doorHash)) return true;
            for (int i = 0; i < _hostLockedDoorPositions.Count; i++)
            {
                if (_hostLockedDoorPositions[i].DistanceToSquared(pos) < 4.0f) return true;
            }
            return false;
        }

        private static bool IsInsideAnySafehouse(Vector3 pos)
        {
            for (int i = 0; i < StorySafehouses.Length; i++)
            {
                if (pos.DistanceToSquared(StorySafehouses[i].Center) <= StorySafehouses[i].Radius * StorySafehouses[i].Radius)
                    return true;
            }
            return false;
        }

        private void ScanBuddyNearbyLockedDoors(Vector3 myPos)
        {
            _localUnlockedDoors.Clear();

            Vector3 lastSeenHostPos = _getLastSeenHostPos();
            bool hostNearby = (lastSeenHostPos.LengthSquared() > 1f && myPos.DistanceToSquared(lastSeenHostPos) <= 70f * 70f);
            bool inSafehouse = IsInsideAnySafehouse(myPos);
            if (!hostNearby && !inSafehouse) return;

            Prop[] nearby = World.GetNearbyProps(myPos, 16f);
            if (nearby == null || nearby.Length == 0) return;

            for (int i = 0; i < nearby.Length; i++)
            {
                Prop p = nearby[i];
                if (p == null || !p.Exists()) continue;

                Vector3 pos = p.Position;
                int model = p.Model.Hash;
                int bHash = 0;

                using (OutputArgument outHash = new OutputArgument())
                {
                    if (Function.Call<bool>(Hash.DOOR_SYSTEM_FIND_EXISTING_DOOR, pos.X, pos.Y, pos.Z, model, outHash))
                    {
                        bHash = outHash.GetResult<int>();
                    }
                }

                bool hostCoversDoor = hostNearby && pos.DistanceToSquared(lastSeenHostPos) <= 72f * 72f;
                bool inZone = IsInsideAnySafehouse(pos);
                if (!hostCoversDoor && !inZone) continue;

                // Never unlock a non-shop door that Host explicitly reported as locked (always unlock shop/safehouse doors!)
                if (!inZone && IsHostExplicitlyLockingDoor(bHash, pos)) continue;

                bool bLocked = false;
                float bHeading = 0f;
                using (OutputArgument outLocked = new OutputArgument())
                using (OutputArgument outHeading = new OutputArgument())
                {
                    Function.Call(Hash.GET_STATE_OF_CLOSEST_DOOR_OF_TYPE, model, pos.X, pos.Y, pos.Z, outLocked, outHeading);
                    bLocked = outLocked.GetResult<bool>();
                    bHeading = outHeading.GetResult<float>();
                }

                // If this prop is neither registered in DOOR_SYSTEM nor legacy-locked, it's just a normal prop (not a locked door)
                if (bHash == 0 && !bLocked) continue;

                if (bHash != 0)
                {
                    int curState = Function.Call<int>(Hash.DOOR_SYSTEM_GET_DOOR_STATE, bHash);
                    if (curState != 0 && curState != 3 && curState != 5)
                    {
                        Function.Call(Hash.DOOR_SYSTEM_SET_DOOR_STATE, bHash, 0, false, true);
                        _doorsUnlockedCount++;
                    }
                }

                if (bLocked)
                {
                    Function.Call(Hash.SET_STATE_OF_CLOSEST_DOOR_OF_TYPE, model, pos.X, pos.Y, pos.Z, false, bHeading, false);
                    Function.Call(Hash.FREEZE_ENTITY_POSITION, p.Handle, false);
                    _doorsUnlockedCount++;
                }

                if (_localUnlockedDoors.Count < 16)
                {
                    _localUnlockedDoors.Add(new LocalUnlockedDoor
                    {
                        DoorHash = bHash,
                        ModelHash = model,
                        PropHandle = p.Handle,
                        Pos = pos
                    });
                }
            }
        }

        private static Prop FindClosestPropByModel(Vector3 center, int modelHash, float radius)
        {
            if (modelHash == 0) return null;
            Prop[] nearby = World.GetNearbyProps(center, radius);
            if (nearby == null || nearby.Length == 0) return null;
            Prop best = null;
            float bestDistSq = radius * radius;
            for (int i = 0; i < nearby.Length; i++)
            {
                Prop p = nearby[i];
                if (p == null || !p.Exists() || p.Model.Hash != modelHash) continue;
                float dSq = p.Position.DistanceToSquared(center);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = p;
                }
            }
            return best;
        }
    }
}
