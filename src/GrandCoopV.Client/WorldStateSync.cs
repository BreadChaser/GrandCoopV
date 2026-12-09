using System;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    internal sealed class WorldStateSyncController
    {
        private readonly Func<bool> _isRunning;
        private readonly Func<bool> _isHost;
        private readonly Action<string> _sendTelemetry;

        public WorldStateSyncController(Func<bool> isRunning, Func<bool> isHost, Action<string> sendTelemetry)
        {
            _isRunning = isRunning;
            _isHost = isHost;
            _sendTelemetry = sendTelemetry;
        }

        // Story-mode building & world-state IPLs (up to 62 entries fit in one 64-bit mask)
        private static readonly string[] StoryIpls = new string[]
        {
            // Simeon's Premium Deluxe Motorsport (clean vs smashed)
            "shr_int", "fakeint", "v_carshowroom",
            // Vangelico Jewelry Store
            "post_hiest_unload", "jewel2fake", "bh1_16_refurb", "bh1_16_doors_shut",
            // FIB Building (clean vs bombed lobby/roof)
            "FIBlobby", "FIBlobbyfake", "fbi_colplug", "fbi_repair",
            // O'Neil Ranch (intact vs burnt)
            "farm", "farm_props", "farmint", "farmint_cap", "farm_burnt", "farm_burnt_props", "farm_burnt_lod",
            // Pillbox Hill Hospital (default vs destroyed vs interior)
            "rc12b_default", "rc12b_fixed", "rc12b_destroyed", "rc12b_hospitalinterior", "rc12b_hospitalinterior_lod",
            // Cluckin' Bell Factory
            "CS1_02_cf_onmission1", "CS1_02_cf_onmission2", "CS1_02_cf_onmission3", "CS1_02_cf_onmission4", "CS1_02_cf_offmission",
            // Trevor's Trailer (tidy vs trashed)
            "trevorstrailertidy", "trevorstrailertrash",
            // Lifeinvader & Union Depository & Lester's Garment Factory
            "facelobby", "FINBANK", "v_garment",
            // Cargo Ship (intact vs sunk) & Train Crash & Red Carpet
            "cargoship", "sunkcargoship", "canyonriver01", "canyonriver01_traincrash", "railing_start", "railing_end",
            "redCarpet", "ch3_rd2_bishopschickengraffiti", "cs5_04_mazebillboardgraffiti", "cs5_roads_ronoilgraffiti",
            // Grapeseed / Paleto / Morgue / Torture Warehouse / Mission Interiors
            "coronertrash", "Coroner_Int_on", "Coroner_Int_off", "id2_14_during_door", "id2_14_during1", "id2_14_during2", "id2_14_on_fire", "id2_14_post_no_int", "id2_14_pre_no_int",
            "v_recycle", "v_foundry", "v_abattoir", "v_sweat"
        };

        private struct InteriorPropDef
        {
            public float X, Y, Z;
            public string SetName;
            public InteriorPropDef(float x, float y, float z, string setName)
            {
                X = x; Y = y; Z = z; SetName = setName;
            }
        }

        // Story-mode interior entity sets (Simeon's smashed glass/shutters, safehouses, Floyd, Lester, Trevor)
        private static readonly InteriorPropDef[] StoryInteriorProps = new InteriorPropDef[]
        {
            // Simeon's Dealership (-38.62, -1099.01, 27.31)
            new InteriorPropDef(-38.62f, -1099.01f, 27.31f, "csr_beforeMission"),
            new InteriorPropDef(-38.62f, -1099.01f, 27.31f, "csr_inMission"),
            new InteriorPropDef(-38.62f, -1099.01f, 27.31f, "csr_afterMissionA"),
            new InteriorPropDef(-38.62f, -1099.01f, 27.31f, "csr_afterMissionB"),
            new InteriorPropDef(-38.62f, -1099.01f, 27.31f, "shutter_open"),
            new InteriorPropDef(-38.62f, -1099.01f, 27.31f, "shutter_closed"),
            // Floyd's Apartment (-1150.70, -1520.71, 10.63)
            new InteriorPropDef(-1150.70f, -1520.71f, 10.63f, "swap_clean_apt"),
            new InteriorPropDef(-1150.70f, -1520.71f, 10.63f, "swap_sofa_A"),
            new InteriorPropDef(-1150.70f, -1520.71f, 10.63f, "swap_sofa_B"),
            new InteriorPropDef(-1150.70f, -1520.71f, 10.63f, "layer_whiskey"),
            new InteriorPropDef(-1150.70f, -1520.71f, 10.63f, "layer_sextoys_a"),
            new InteriorPropDef(-1150.70f, -1520.71f, 10.63f, "layer_mess_A"),
            new InteriorPropDef(-1150.70f, -1520.71f, 10.63f, "layer_mess_B"),
            new InteriorPropDef(-1150.70f, -1520.71f, 10.63f, "layer_mess_C"),
            new InteriorPropDef(-1150.70f, -1520.71f, 10.63f, "layer_debra_pic"),
            new InteriorPropDef(-1150.70f, -1520.71f, 10.63f, "swap_wade_sofa_A"),
            // Lester's Garment Factory (716.84, -962.05, 31.59)
            new InteriorPropDef(716.84f, -962.05f, 31.59f, "V_53_Agency_Blueprint"),
            new InteriorPropDef(716.84f, -962.05f, 31.59f, "V_35_KitBag"),
            new InteriorPropDef(716.84f, -962.05f, 31.59f, "V_35_Fireman"),
            new InteriorPropDef(716.84f, -962.05f, 31.59f, "V_35_Janitor"),
            new InteriorPropDef(716.84f, -962.05f, 31.59f, "V_53_Agency_Board"),
            // Michael's House (-813.60, 179.47, 72.16)
            new InteriorPropDef(-813.60f, 179.47f, 72.16f, "V_Michael_bed_tidy"),
            new InteriorPropDef(-813.60f, 179.47f, 72.16f, "V_Michael_bed_Messy"),
            new InteriorPropDef(-813.60f, 179.47f, 72.16f, "V_Michael_L_Items"),
            new InteriorPropDef(-813.60f, 179.47f, 72.16f, "V_Michael_S_Items"),
            new InteriorPropDef(-813.60f, 179.47f, 72.16f, "V_Michael_D_Items"),
            new InteriorPropDef(-813.60f, 179.47f, 72.16f, "V_Michael_M_Items"),
            // Franklin's Aunt's House (-14.38, -1438.51, 31.11)
            new InteriorPropDef(-14.38f, -1438.51f, 31.11f, "V_57_FranklinStuff"),
            new InteriorPropDef(-14.38f, -1438.51f, 31.11f, "V_57_GangBandana"),
            // Franklin's Hills House (3.74, 528.71, 174.63)
            new InteriorPropDef(3.74f, 528.71f, 174.63f, "franklin_settled"),
            new InteriorPropDef(3.74f, 528.71f, 174.63f, "franklin_unpacking"),
            new InteriorPropDef(3.74f, 528.71f, 174.63f, "progress_flyer"),
            new InteriorPropDef(3.74f, 528.71f, 174.63f, "progress_tux"),
            new InteriorPropDef(3.74f, 528.71f, 174.63f, "progress_tshirt"),
            new InteriorPropDef(3.74f, 528.71f, 174.63f, "locked")
        };

        private const int IplScanChunkSize = 150;
        private const double IplFullPassCooldownMs = 450.0;
        private const double PriorityIplCheckIntervalMs = 2000.0;

        private string _lastSentIplStr = "";
        private long _lastSentPropMask = -1;
        private int _lastSentWorldStateHash = 0;
        private bool _hasSentWorldState = false;
        private string _lastAppliedIplStr = "";
        private long _lastAppliedPropMask = -1;

        // Time-sliced chunked IPL scan state (prevents single-frame stutter on Host)
        private bool[] _iplScanBuffer = null;
        private int _iplScanCursor = 0;
        private bool _iplScanInProgress = false;
        private bool _forceWorldStateScan = false;
        private DateTime _lastIplPassCompleted = DateTime.MinValue;
        private DateTime _lastPriorityIplCheck = DateTime.MinValue;
        private long _lastPriorityIplMask = -1;
        private readonly System.Collections.Generic.HashSet<int> _uncappedInteriors = new System.Collections.Generic.HashSet<int>();
        private readonly System.Collections.Generic.Dictionary<int, Vector3> _pinnedInteriors = new System.Collections.Generic.Dictionary<int, Vector3>();
        private DateTime _lastVoidRescueAt = DateTime.MinValue;
        private bool _teleportLoadSceneOwned = false;
        private DateTime _teleportLoadSceneStartedAt = DateTime.MinValue;
        private bool _clearedStaleLoadSceneOnStart = false;

        public void BeginTeleportLoadScene(Vector3 pos, float radius)
        {
            try
            {
                if (Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_ACTIVE))
                {
                    Function.Call(Hash.NEW_LOAD_SCENE_STOP);
                }
                Function.Call(Hash.NEW_LOAD_SCENE_START_SPHERE, pos.X, pos.Y, pos.Z, radius, 0);
                _teleportLoadSceneOwned = true;
                _teleportLoadSceneStartedAt = DateTime.UtcNow;
                _clearedStaleLoadSceneOnStart = true;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("WorldStateSync.BeginTeleportLoadScene", ex); }
        }

        private void TickTeleportLoadSceneCleanup()
        {
            try
            {
                if (!_clearedStaleLoadSceneOnStart)
                {
                    _clearedStaleLoadSceneOnStart = true;
                    if (!_teleportLoadSceneOwned &&
                        !Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) &&
                        Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_ACTIVE))
                    {
                        Function.Call(Hash.NEW_LOAD_SCENE_STOP);
                        Function.Call(Hash.CLEAR_FOCUS);
                    }
                }
                if (!_teleportLoadSceneOwned) return;
                bool active = Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_ACTIVE);
                bool loaded = active && Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_LOADED);
                double elapsed = (DateTime.UtcNow - _teleportLoadSceneStartedAt).TotalSeconds;
                if (!active || InteriorSyncPolicy.ShouldStopTeleportLoadScene(active, loaded, elapsed))
                {
                    if (active) Function.Call(Hash.NEW_LOAD_SCENE_STOP);
                    Function.Call(Hash.CLEAR_FOCUS);
                    _teleportLoadSceneOwned = false;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("WorldStateSync.TickTeleportLoadSceneCleanup", ex); }
        }

        public void ResetPartnerAppliedCache()
        {
            _lastAppliedIplStr = "";
            _lastAppliedPropMask = -1;
            if (_teleportLoadSceneOwned)
            {
                _teleportLoadSceneOwned = false;
                try
                {
                    if (Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_ACTIVE)) Function.Call(Hash.NEW_LOAD_SCENE_STOP);
                    Function.Call(Hash.CLEAR_FOCUS);
                }
                catch (Exception ex) { CoopLog.WarnThrottled("WorldStateSync.ResetStopLoadScene", ex); }
            }
            foreach (int id in _pinnedInteriors.Keys)
            {
                try { Function.Call(Hash.UNPIN_INTERIOR, id); }
                catch (Exception ex) { CoopLog.WarnThrottled("WorldStateSync.ResetUnpinInterior", ex); }
            }
            _pinnedInteriors.Clear();
            _uncappedInteriors.Clear();
        }

        // Uncaps, enables, and pins any story mission interior (e.g. Recycling Plant, Foundry, Morgue)
        // at the Host's or Partner's position so Partners never fall through disabled mission floors.
        public void EnsurePartnerInteriorLoaded(Vector3 hostPos, Ped me, Ped hostPed)
        {
            if (_isHost() || !_isRunning()) return;
            TickTeleportLoadSceneCleanup();
            try
            {
                int hostInt = 0;
                if (hostPed != null && hostPed.Exists())
                {
                    hostInt = Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, hostPed.Handle);
                }
                if (hostInt <= 0 && hostPos.LengthSquared() > 1f)
                {
                    hostInt = Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, hostPos.X, hostPos.Y, hostPos.Z);
                }
                if (hostInt > 0)
                {
                    UncapAndPinInterior(hostInt, hostPos);
                }

                int myInt = 0;
                Vector3 myPos = Vector3.Zero;
                if (me != null && me.Exists())
                {
                    myPos = me.Position;
                    myInt = Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, me.Handle);
                    if (myInt <= 0)
                    {
                        myInt = Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, myPos.X, myPos.Y, myPos.Z);
                    }
                    if (myInt > 0 && myInt != hostInt)
                    {
                        UncapAndPinInterior(myInt, myPos);
                    }

                    // Rescue Partner if they slipped through an interior floor or outside an elevator wall into the void
                    if (hostPos.LengthSquared() > 1f &&
                        InteriorSyncPolicy.ShouldRescuePartnerFromInteriorVoid(
                            hostInt, myInt, me.IsInVehicle(), me.IsDead,
                            me.Position.Z, hostPos.Z, me.Position.DistanceTo2D(hostPos),
                            me.Velocity.Z, me.IsFalling) &&
                        (DateTime.UtcNow - _lastVoidRescueAt).TotalSeconds >= 1.5)
                    {
                        _lastVoidRescueAt = DateTime.UtcNow;
                        Function.Call(Hash.REQUEST_COLLISION_AT_COORD, hostPos.X, hostPos.Y, hostPos.Z);
                        me.PositionNoOffset = hostPos + new Vector3(0f, 0f, 0.25f);
                        me.Velocity = Vector3.Zero;
                        _sendTelemetry("PARTNER_INTERIOR_VOID_RESCUE int=" + hostInt + " myInt=" + myInt);
                    }
                }

                UnpinDistantInteriors(hostInt, myInt, hostPos, myPos);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("WorldStateSync.EnsurePartnerInteriorLoaded", ex); }
        }

        private void UncapAndPinInterior(int interiorId, Vector3 pos)
        {
            if (interiorId <= 0) return;
            bool disabled = Function.Call<bool>(Hash.IS_INTERIOR_DISABLED, interiorId);
            bool capped = Function.Call<bool>(Hash.IS_INTERIOR_CAPPED, interiorId);
            bool ready = Function.Call<bool>(Hash.IS_INTERIOR_READY, interiorId);
            if (!InteriorSyncPolicy.ShouldPinInterior(disabled, capped, ready)) return;

            if (pos.LengthSquared() > 1f)
            {
                Function.Call(Hash.REQUEST_COLLISION_AT_COORD, pos.X, pos.Y, pos.Z);
            }
            if (disabled) Function.Call(Hash.DISABLE_INTERIOR, interiorId, false);
            if (capped) Function.Call(Hash.CAP_INTERIOR, interiorId, false);
            Function.Call(Hash.PIN_INTERIOR_IN_MEMORY, interiorId);
            if (pos.LengthSquared() > 1f) _pinnedInteriors[interiorId] = pos;
            if (InteriorSyncPolicy.ShouldRefreshInterior(disabled, capped) && _uncappedInteriors.Add(interiorId))
            {
                Function.Call(Hash.REFRESH_INTERIOR, interiorId);
            }
        }

        private void UnpinDistantInteriors(int activeHostInt, int activeMyInt, Vector3 hostPos, Vector3 myPos)
        {
            if (_pinnedInteriors.Count == 0) return;
            System.Collections.Generic.List<int> drop = null;
            foreach (System.Collections.Generic.KeyValuePair<int, Vector3> kv in _pinnedInteriors)
            {
                float dHost = hostPos.LengthSquared() > 1f ? hostPos.DistanceTo(kv.Value) : float.MaxValue;
                float dLocal = myPos.LengthSquared() > 1f ? myPos.DistanceTo(kv.Value) : float.MaxValue;
                if (InteriorSyncPolicy.ShouldUnpinInterior(kv.Key, activeHostInt, activeMyInt, dHost, dLocal))
                {
                    if (drop == null) drop = new System.Collections.Generic.List<int>();
                    drop.Add(kv.Key);
                }
            }
            if (drop == null) return;
            for (int i = 0; i < drop.Count; i++)
            {
                Function.Call(Hash.UNPIN_INTERIOR, drop[i]);
                _pinnedInteriors.Remove(drop[i]);
                _uncappedInteriors.Remove(drop[i]);
            }
        }

        public void MaybeCheckAndSendVehicleDamage(DateTime now)
        {
            if ((now - _lastVehDmgSend).TotalMilliseconds >= 750)
            {
                _lastVehDmgSend = now;
                CheckAndSendVehicleDamage();
            }
        }

        public void ResetHostWorldStateScanCache()
        {
            _lastSentIplStr = "";
            _lastSentPropMask = -1;
            _lastSentWorldStateHash = 0;
            _hasSentWorldState = false;
            _iplScanCursor = 0;
            _iplScanInProgress = false;
            _forceWorldStateScan = true;
            _lastIplPassCompleted = DateTime.MinValue;
            _lastPriorityIplCheck = DateTime.MinValue;
            _lastPriorityIplMask = -1;
        }

        internal static long ScanStoryIplsMask()
        {
            long mask = 0;
            for (int i = 0; i < StoryIpls.Length && i < 62; i++)
            {
                if (Function.Call<bool>(Hash.IS_IPL_ACTIVE, StoryIpls[i])) mask |= (1L << i);
            }
            return mask;
        }

        internal static long ScanStoryInteriorPropsMask()
        {
            long propMask = 0;
            for (int i = 0; i < StoryInteriorProps.Length && i < 62; i++)
            {
                InteriorPropDef d = StoryInteriorProps[i];
                int interiorId = Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, d.X, d.Y, d.Z);
                if (interiorId > 0 && Function.Call<bool>(Hash.IS_INTERIOR_ENTITY_SET_ACTIVE, interiorId, d.SetName))
                {
                    propMask |= (1L << i);
                }
            }
            return propMask;
        }

        private static int ComputeWorldStateSnapshotHash(bool[] activeFlags, long propMask)
        {
            unchecked
            {
                const uint fnvPrime = 16777619u;
                uint h = 2166136261u;
                if (activeFlags != null)
                {
                    for (int i = 0; i < activeFlags.Length; i++)
                    {
                        if (activeFlags[i])
                        {
                            h ^= (uint)(i + 1);
                            h *= fnvPrime;
                        }
                    }
                }
                h ^= (uint)(propMask & 0xFFFFFFFFL);
                h *= fnvPrime;
                h ^= (uint)((propMask >> 32) & 0xFFFFFFFFL);
                h *= fnvPrime;
                return (int)h;
            }
        }

        public void TickHostWorldStateScan(DateTime now)
        {
            if (!_isHost() || !_isRunning()) return;

            int totalIpls = StoryIplList.All.Length;
            if (_iplScanBuffer == null || _iplScanBuffer.Length != totalIpls)
            {
                _iplScanBuffer = new bool[totalIpls];
                _iplScanCursor = 0;
                _iplScanInProgress = false;
                _forceWorldStateScan = true;
            }

            // Fast check of the ~55 high-priority StoryIpls + interior props every 2s
            if ((now - _lastPriorityIplCheck).TotalMilliseconds >= PriorityIplCheckIntervalMs)
            {
                _lastPriorityIplCheck = now;
                long prioMask = 0;
                for (int i = 0; i < StoryIpls.Length && i < 62; i++)
                {
                    if (Function.Call<bool>(Hash.IS_IPL_ACTIVE, StoryIpls[i]))
                    {
                        prioMask |= (1L << i);
                    }
                }
                long quickPropMask = ScanStoryInteriorPropsMask();
                if (prioMask != _lastPriorityIplMask || quickPropMask != _lastSentPropMask)
                {
                    _lastPriorityIplMask = prioMask;
                    _forceWorldStateScan = true;
                }
            }

            // Start a new time-sliced full scan when cooldown elapses or priority state changed
            if (!_iplScanInProgress)
            {
                if (!_forceWorldStateScan && _hasSentWorldState &&
                    (now - _lastIplPassCompleted).TotalMilliseconds < IplFullPassCooldownMs)
                {
                    return;
                }
                _iplScanInProgress = true;
                _iplScanCursor = 0;
                _forceWorldStateScan = false;
            }

            // Scan a single lightweight chunk this tick (~150 IPLs/tick)
            int end = Math.Min(_iplScanCursor + IplScanChunkSize, totalIpls);
            for (int i = _iplScanCursor; i < end; i++)
            {
                _iplScanBuffer[i] = Function.Call<bool>(Hash.IS_IPL_ACTIVE, StoryIplList.All[i]);
            }
            _iplScanCursor = end;

            if (_iplScanCursor < totalIpls)
                return;

            // Completed a full pass — hash snapshot and send EVT_WORLD_STATE ONLY if changed!
            _iplScanInProgress = false;
            _lastIplPassCompleted = now;

            long propMask = ScanStoryInteriorPropsMask();
            int snapshotHash = ComputeWorldStateSnapshotHash(_iplScanBuffer, propMask);

            if (_hasSentWorldState && snapshotHash == _lastSentWorldStateHash && propMask == _lastSentPropMask)
                return;

            System.Text.StringBuilder iplSb = new System.Text.StringBuilder();
            for (int i = 0; i < totalIpls; i++)
            {
                if (_iplScanBuffer[i])
                {
                    if (iplSb.Length > 0) iplSb.Append(',');
                    iplSb.Append(i);
                }
            }
            string iplStr = iplSb.ToString();

            if (!_hasSentWorldState || iplStr != _lastSentIplStr || propMask != _lastSentPropMask)
            {
                _hasSentWorldState = true;
                _lastSentWorldStateHash = snapshotHash;
                _lastSentIplStr = iplStr;
                _lastSentPropMask = propMask;
                API.SendCustomEvent(CoopEvents.WorldState, new WorldStateMessage(iplStr, propMask).Encode());
            }
        }

        public void OnWorldStateReceived(CustomEventReceivedArgs e)
        {
            if (!_isRunning() || !WorldStateMessage.TryDecode(e?.Args, out WorldStateMessage msg)) return;
            string iplStr = msg.IplCsv;
            long propMask = msg.PropMask;

            API.QueueAction(() =>
            {
                if (_isHost() || !_isRunning()) return;
                if (iplStr == _lastAppliedIplStr && propMask == _lastAppliedPropMask) return;

                _lastAppliedIplStr = iplStr;
                _lastAppliedPropMask = propMask;

                var activeSet = new System.Collections.Generic.HashSet<int>();
                if (!string.IsNullOrEmpty(iplStr))
                {
                    string[] parts = iplStr.Split(',');
                    for (int k = 0; k < parts.Length; k++)
                    {
                        int idx;
                        if (int.TryParse(parts[k], out idx)) activeSet.Add(idx);
                    }
                }

                int iplChanged = 0;
                bool prologueNowActive = false;
                System.Text.StringBuilder addedLog = new System.Text.StringBuilder();
                for (int i = 0; i < StoryIplList.All.Length; i++)
                {
                    bool want = activeSet.Contains(i);
                    if (want && StoryIplList.All[i] == "prologue01") prologueNowActive = true;
                    bool have = Function.Call<bool>(Hash.IS_IPL_ACTIVE, StoryIplList.All[i]);
                    if (want && !have)
                    {
                        Function.Call(Hash.REQUEST_IPL, StoryIplList.All[i]);
                        iplChanged++;
                        if (addedLog.Length < 120)
                        {
                            if (addedLog.Length > 0) addedLog.Append(',');
                            addedLog.Append('+').Append(StoryIplList.All[i]);
                        }
                    }
                    else if (!want && have)
                    {
                        Function.Call(Hash.REMOVE_IPL, StoryIplList.All[i]);
                        iplChanged++;
                    }
                }

                // Prologue (North Yankton) minimap & snow footsteps sync
                Function.Call(Hash.SET_MINIMAP_IN_PROLOGUE, prologueNowActive);
                Function.Call(Hash.USE_SNOW_FOOT_VFX_WHEN_UNSHELTERED, prologueNowActive);

                int propChanged = 0;
                int lastRefreshedInterior = -1;
                for (int i = 0; i < StoryInteriorProps.Length && i < 62; i++)
                {
                    InteriorPropDef d = StoryInteriorProps[i];
                    int interiorId = Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, d.X, d.Y, d.Z);
                    if (interiorId <= 0) continue;

                    bool want = (propMask & (1L << i)) != 0;
                    bool have = Function.Call<bool>(Hash.IS_INTERIOR_ENTITY_SET_ACTIVE, interiorId, d.SetName);
                    if (want && !have)
                    {
                        Function.Call(Hash.ACTIVATE_INTERIOR_ENTITY_SET, interiorId, d.SetName);
                        propChanged++;
                        lastRefreshedInterior = interiorId;
                    }
                    else if (!want && have)
                    {
                        Function.Call(Hash.DEACTIVATE_INTERIOR_ENTITY_SET, interiorId, d.SetName);
                        propChanged++;
                        lastRefreshedInterior = interiorId;
                    }

                    if (lastRefreshedInterior == interiorId &&
                        (i == StoryInteriorProps.Length - 1 ||
                         StoryInteriorProps[i + 1].X != d.X || StoryInteriorProps[i + 1].Y != d.Y))
                    {
                        Function.Call(Hash.REFRESH_INTERIOR, interiorId);
                        lastRefreshedInterior = -1;
                    }
                }

                if (iplChanged > 0 || propChanged > 0)
                {
                    _sendTelemetry("WORLD_STATE_APPLIED iplChg=" + iplChanged + " propChg=" + propChanged + " " + addedLog.ToString());
                }
            });
        }

        // ============================================================
        // VEHICLE DAMAGE SYNC (DOORS, WINDOWS, TIRES, BODY & ENGINE)
        // ============================================================
        private DateTime _lastVehDmgSend = DateTime.MinValue;
        private int _lastDmgVehId = 0;
        private string _lastDmgSig = "";
        private float _lastDmgBodyHealth = 1000f;

        public void CheckAndSendVehicleDamage()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle()) return;
            Vehicle v = me.CurrentVehicle;
            if (v == null || !v.Exists() || v.Driver != me) return;

            int syncId = 0;
            if (RageCoopBridge.GetVehicleByHandle != null)
            {
                try
                {
                    RageCoop.Client.SyncedVehicle sv = RageCoopBridge.GetVehicleByHandle.Invoke(null, new object[] { v.Handle }) as RageCoop.Client.SyncedVehicle;
                    if (sv != null) syncId = sv.ID;
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("WorldStateSyncController.CheckAndSendVehicleDamage", coopEx); }
            }
            if (syncId == 0) return;

            int doorMask = 0;
            for (int d = 0; d < 6; d++)
            {
                if (Function.Call<bool>(Hash.IS_VEHICLE_DOOR_DAMAGED, v.Handle, d))
                    doorMask |= (1 << d);
            }

            int winMask = 0;
            for (int w = 0; w < 8; w++)
            {
                if (!Function.Call<bool>(Hash.IS_VEHICLE_WINDOW_INTACT, v.Handle, w))
                    winMask |= (1 << w);
            }

            int tyreMask = 0;
            int[] tyreIds = new int[] { 0, 1, 2, 3, 4, 5 };
            for (int t = 0; t < tyreIds.Length; t++)
            {
                if (Function.Call<bool>(Hash.IS_VEHICLE_TYRE_BURST, v.Handle, tyreIds[t], false))
                    tyreMask |= (1 << t);
            }

            float bodyHp = v.BodyHealth;
            float engHp = v.EngineHealth;
            float dirt = v.DirtLevel;

            int bodyBucket = (int)(bodyHp / 25f);
            int engBucket = (int)(engHp / 25f);
            string sig = syncId + "|" + doorMask + "|" + winMask + "|" + tyreMask + "|" + bodyBucket + "|" + engBucket;

            if (sig != _lastDmgSig || syncId != _lastDmgVehId)
            {
                float delta = (syncId == _lastDmgVehId) ? (_lastDmgBodyHealth - bodyHp) : 0f;
                _lastDmgVehId = syncId;
                _lastDmgSig = sig;
                _lastDmgBodyHealth = bodyHp;

                API.SendCustomEvent(CoopEvents.VehDamage, new VehDamageMessage(syncId, doorMask, winMask, tyreMask, bodyHp, engHp, dirt, delta).Encode());
            }
        }

        public void OnVehDamageReceived(CustomEventReceivedArgs e)
        {
            if (!_isRunning() || !VehDamageMessage.TryDecode(e?.Args, out VehDamageMessage msg)) return;
            int syncId = msg.SyncId;
            int doorMask = msg.DoorMask;
            int winMask = msg.WindowMask;
            int tyreMask = msg.TyreMask;
            float bodyHp = msg.BodyHealth;
            float engHp = msg.EngineHealth;
            float dirt = msg.DirtLevel;
            float delta = msg.BodyDelta;

            API.QueueAction(() =>
            {
                if (!_isRunning()) return;
                Vehicle v = null;
                bool isLocalSynced = false;
                try
                {
                    if (RageCoopBridge.VehsByIdField != null)
                    {
                        var dict = RageCoopBridge.VehsByIdField.GetValue(null) as System.Collections.Generic.Dictionary<int, RageCoop.Client.SyncedVehicle>;
                        if (dict != null && dict.ContainsKey(syncId))
                        {
                            RageCoop.Client.SyncedVehicle sv = dict[syncId];
                            if (sv != null && sv.MainVehicle != null && sv.MainVehicle.Exists())
                            {
                                isLocalSynced = sv.IsLocal;
                                v = sv.MainVehicle;
                            }
                        }
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("WorldStateSyncController.OnVehDamageReceived", coopEx); }

                if (v == null || !v.Exists()) return;
                Ped me = Game.Player.Character;
                bool localIsDriver = (me != null && me.Exists() && v.Driver == me);
                if (!GrandCoopV.Core.VehiclePhysicsPolicy.ShouldAcceptRemoteVehicleDamage(isLocalSynced, localIsDriver))
                    return;

                // If sender repaired the vehicle completely, repair it here too!
                if (bodyHp >= 995f && engHp >= 995f && doorMask == 0 && winMask == 0 && tyreMask == 0 && v.BodyHealth < 980f)
                {
                    v.Repair();
                    v.DirtLevel = dirt;
                    return;
                }

                v.BodyHealth = Math.Max(100f, bodyHp);
                // Never let synced engine HP dip into GTA V's spontaneous-fire band (-300..100) unless truly wrecked
                v.EngineHealth = (engHp <= -3000f) ? engHp : Math.Max(150f, engHp);
                if (engHp > 100f)
                {
                    if (v.Health < 500)
                    {
                        if (v.MaxHealth < 1000) v.MaxHealth = 1000;
                        v.Health = 1000;
                    }
                    if (v.IsOnFire) Function.Call(Hash.STOP_ENTITY_FIRE, v.Handle);
                }
                v.DirtLevel = dirt;

                // Missing/broken doors
                for (int d = 0; d < 6; d++)
                {
                    if ((doorMask & (1 << d)) != 0 && !Function.Call<bool>(Hash.IS_VEHICLE_DOOR_DAMAGED, v.Handle, d))
                    {
                        Function.Call(Hash.SET_VEHICLE_DOOR_BROKEN, v.Handle, d, true);
                    }
                }

                // Smashed windows
                for (int w = 0; w < 8; w++)
                {
                    if ((winMask & (1 << w)) != 0 && Function.Call<bool>(Hash.IS_VEHICLE_WINDOW_INTACT, v.Handle, w))
                    {
                        Function.Call(Hash.SMASH_VEHICLE_WINDOW, v.Handle, w);
                    }
                }

                // Burst tires
                for (int t = 0; t < 6; t++)
                {
                    if ((tyreMask & (1 << t)) != 0 && !Function.Call<bool>(Hash.IS_VEHICLE_TYRE_BURST, v.Handle, t, false))
                    {
                        Function.Call(Hash.SET_VEHICLE_TYRE_BURST, v.Handle, t, true, 1000f);
                    }
                }

                // Visual body dent deformation when a crash occurred
                if (delta > 25f)
                {
                    float force = Math.Min(350f, delta * 1.8f);
                    Function.Call(Hash.SET_VEHICLE_DAMAGE, v.Handle, 0.0f, 1.4f, 0.2f, force, 90f, true);
                }
            });
        }
    }
}
