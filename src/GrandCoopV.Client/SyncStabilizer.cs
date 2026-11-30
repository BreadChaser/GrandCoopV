using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using GTA;
using GTA.Math;
using GTA.Native;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace StoryCoopSync
{
    public partial class StoryCoopSyncClient
    {
        private const int EVT_FLASHLIGHT_SYNC = 0x53430014;

        // Cached reflection handles for RageCoop.Client runtime stabilization
        private FieldInfo _mainTickedField = null;
        private MethodInfo _netSendVehicleMethod = null;
        private MethodInfo _netSendPedMethod = null;
        private PropertyInfo _svPosProp = null;
        private PropertyInfo _svVelProp = null;
        private PropertyInfo _svQuatProp = null;
        private PropertyInfo _svRotVelProp = null;
        private PropertyInfo _svFlagsProp = null;
        private PropertyInfo _svIsReadyProp = null;
        private FieldInfo _svIsAircraftField = null;
        private Type _vehFlagsEnumType = null;

        private FieldInfo _spWeaponObjField = null;
        private FieldInfo _spLastWeaponCompField = null;
        private PropertyInfo _spWeaponCompProp = null;
        private PropertyInfo _spCurWeaponHashProp = null;
        private PropertyInfo _spSpeedProp = null;

        // Shared non-null empty dictionary to fix RageCoop's Compare(null, null) == false weapon-respawn loop
        private static readonly Dictionary<uint, bool> _emptyWeaponComponents = new Dictionary<uint, bool>();

        // Vehicle light debounce & anti-despawn protection tracking
        private sealed class VehLightTrack
        {
            public bool LastOn;
            public DateTime LastOnAt;
            public bool AppliedInit;
            public bool AppliedLightsOn;
            public bool AppliedHighBeams;
        }
        private readonly Dictionary<int, VehLightTrack> _vehLightTracks = new Dictionary<int, VehLightTrack>();
        private readonly HashSet<int> _buddyProtectedVehHandles = new HashSet<int>();
        private readonly HashSet<int> _markedPersistentVehHandles = new HashSet<int>();

        // Gun flashlight + weapon attachment & tint sync across players
        private sealed class RemoteWeaponLoadout
        {
            public bool FlashlightOn;
            public uint WeaponHash;
            public int Tint;
            public uint[] Components;
            public int LastAppliedPedHandle;
            public uint LastAppliedWeaponHash;
            public string Signature;
        }
        private static uint[] _stabWeaponComponentsCache = null;
        private string _lastLocalWeaponSig = "";
        private DateTime _lastWeaponBroadcastAt = DateTime.MinValue;
        private DateTime _lastFlashlightCheck = DateTime.MinValue;
        private readonly Dictionary<int, RemoteWeaponLoadout> _remotePlayerWeapons = new Dictionary<int, RemoteWeaponLoadout>();

        // Explicit cover stance sync across players (overrides RageCoop's one-shot DisplayInCover anim bug)
        private sealed class RemoteCoverState
        {
            public bool InCover;
            public bool HighCover;
            public bool FacingLeft;
            public bool AimingFromCover;
            public float Heading;
            public DateTime UpdatedAt;
            public bool PlayingAnim;
            public string LastDict;
            public string LastClip;
        }
        private DateTime _lastLocalCoverCheck = DateTime.MinValue;
        private DateTime _lastLocalCoverSend = DateTime.MinValue;
        private string _lastLocalCoverSig = "";
        private float _lastLocalCoverHeading = 0f;
        private readonly Dictionary<int, RemoteCoverState> _remoteCoverStates = new Dictionary<int, RemoteCoverState>();

        // Telemetry counters for live verification
        private int _stabVehVelocityClamps = 0;
        private int _stabVehLightFixes = 0;
        private int _stabPedWeaponFixes = 0;
        private int _stabOutOfSyncSaves = 0;

        private void InitSyncStabilizerReflection()
        {
            try
            {
                Assembly asm = typeof(SyncedPed).Assembly;
                BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                BindingFlags statFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

                Type mainType = asm.GetType("RageCoop.Client.Main");
                if (mainType != null)
                {
                    _mainTickedField = mainType.GetField("Ticked", statFlags);
                }

                Type netType = asm.GetType("RageCoop.Client.Networking");
                if (netType != null)
                {
                    _netSendVehicleMethod = netType.GetMethod("SendVehicle", statFlags, null, new Type[] { typeof(SyncedVehicle), typeof(bool) }, null);
                    _netSendPedMethod = netType.GetMethod("SendPed", statFlags, null, new Type[] { typeof(SyncedPed), typeof(bool) }, null);
                }

                Type seType = typeof(SyncedEntity);
                _svPosProp = seType.GetProperty("Position", instFlags);
                _svVelProp = seType.GetProperty("Velocity", instFlags);
                _svQuatProp = seType.GetProperty("Quaternion", instFlags);
                _svIsReadyProp = seType.GetProperty("IsReady", instFlags);

                Type svType = typeof(SyncedVehicle);
                _svRotVelProp = svType.GetProperty("RotationVelocity", instFlags);
                _svFlagsProp = svType.GetProperty("Flags", instFlags);
                _svIsAircraftField = svType.GetField("IsAircraft", instFlags);
                if (_svFlagsProp != null)
                {
                    _vehFlagsEnumType = _svFlagsProp.PropertyType;
                }

                Type spType = typeof(SyncedPed);
                _spWeaponObjField = spType.GetField("_weaponObj", instFlags);
                _spLastWeaponCompField = spType.GetField("_lastWeaponComponents", instFlags);
                _spWeaponCompProp = spType.GetProperty("WeaponComponents", instFlags);
                _spCurWeaponHashProp = spType.GetProperty("CurrentWeaponHash", instFlags);
                _spSpeedProp = spType.GetProperty("Speed", instFlags);
            }
            catch { }
        }

        private void CleanupSyncStabilizer()
        {
            _vehLightTracks.Clear();
            _buddyProtectedVehHandles.Clear();
            _markedPersistentVehHandles.Clear();
            _remotePlayerWeapons.Clear();
            _lastLocalWeaponSig = "";
            _remoteCoverStates.Clear();
            _lastLocalCoverSig = "";
        }

        private ulong GetRageCoopTicked()
        {
            if (_mainTickedField == null) return 0UL;
            try
            {
                object val = _mainTickedField.GetValue(null);
                if (val is ulong) return (ulong)val;
            }
            catch { }
            return 0UL;
        }

        private void ForceSendVehicleFullSyncNow(SyncedVehicle sv)
        {
            if (sv == null || !sv.IsLocal || sv.MainVehicle == null || !sv.MainVehicle.Exists()) return;
            try
            {
                sv.SendFullNextFrame = true;
                if (_netSendVehicleMethod != null)
                {
                    _netSendVehicleMethod.Invoke(null, new object[] { sv, true });
                }
            }
            catch { }
        }

        private void ForceSendPedFullSyncNow(SyncedPed sp)
        {
            if (sp == null || !sp.IsLocal || sp.MainPed == null || !sp.MainPed.Exists()) return;
            try
            {
                sp.SendFullNextFrame = true;
                if (_netSendPedMethod != null)
                {
                    _netSendPedMethod.Invoke(null, new object[] { sp, true });
                }
            }
            catch { }
        }

        // ============================================================
        // PER-FRAME SYNC STABILIZER (RUNS IMMEDIATELY AFTER EntityPool.DoSync())
        // ============================================================
        private void TickSyncStabilizer()
        {
            if (!_running || !_roleKnown) return;

            StabilizeRemoteVehicles();
            StabilizeRemotePedWeapons();
            TickLocalAndRemoteFlashlight();
            TickLocalAndRemoteCover();
        }

        private void StabilizeRemoteVehicles()
        {
            if (_vehsByIdField == null) return;

            Dictionary<int, SyncedVehicle> dv = null;
            try { dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>; }
            catch { return; }
            if (dv == null || dv.Count == 0) return;

            Ped me = Game.Player.Character;
            bool meValid = (me != null && me.Exists());
            Vector3 myPos = meValid ? me.Position : Vector3.Zero;
            Vehicle myCurVeh = (meValid && me.IsInVehicle()) ? me.CurrentVehicle : null;
            int myCurVehHandle = (myCurVeh != null && myCurVeh.Exists()) ? myCurVeh.Handle : 0;

            // Always protect the vehicle local player is currently driving/riding or just exited
            if (myCurVehHandle != 0)
            {
                _buddyProtectedVehHandles.Add(myCurVehHandle);
                if (!_isHost)
                {
                    try
                    {
                        if (!myCurVeh.IsPersistent)
                        {
                            myCurVeh.IsPersistent = true;
                            _markedPersistentVehHandles.Add(myCurVehHandle);
                        }
                    }
                    catch { }
                }
            }
            if (meValid && me.LastVehicle != null && me.LastVehicle.Exists())
            {
                _buddyProtectedVehHandles.Add(me.LastVehicle.Handle);
            }

            // Collect remote player handles & positions for occupancy / proximity checks
            HashSet<int> remotePlayerHandles = null;
            List<Vector3> remotePlayerPositions = null;
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null && players.Count > 1)
                {
                    remotePlayerHandles = new HashSet<int>();
                    remotePlayerPositions = new List<Vector3>();
                    foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                    {
                        if (kv.Key == API.LocalPlayerID) continue;
                        RageCoop.Client.Player pl = kv.Value;
                        if (pl != null && pl.Character != null && pl.Character.MainPed != null && pl.Character.MainPed.Exists())
                        {
                            remotePlayerHandles.Add(pl.Character.MainPed.Handle);
                            remotePlayerPositions.Add(pl.Character.MainPed.Position);
                        }
                    }
                }
            }
            catch { }

            ulong ticked = GetRageCoopTicked();
            DateTime now = DateTime.UtcNow;

            List<SyncedVehicle> snapshot;
            try { snapshot = new List<SyncedVehicle>(dv.Values); }
            catch { return; }

            for (int i = 0; i < snapshot.Count; i++)
            {
                SyncedVehicle sv = snapshot[i];
                if (sv == null) continue;

                Vehicle v = sv.MainVehicle;
                if (v == null || !v.Exists()) continue;

                // Record Host-originated vehicles on EVERY tick (not just 500ms) so fast entries are never deleted
                if (!sv.IsLocal)
                {
                    if (!_isHost)
                    {
                        _hostOriginatedVehIds.Add(sv.ID);
                        _hostOriginatedVehHandles.Add(v.Handle);
                    }
                }
                else
                {
                    if (!_isHost)
                    {
                        bool buddyInThisVeh = (myCurVehHandle != 0 && v.Handle == myCurVehHandle);
                        bool isWingmanVeh = (sv.ID == _buddyMyWingmanSyncId);

                        // CRITICAL ANTI-DOUBLE-VEHICLE GUARD ON PARTNER (frame 0):
                        // 1. If RAGECOOP accidentally flipped ownership (IsLocal=true) of an NPC-driven vehicle
                        //    (like Ron's Cuban 800!) onto Partner while Partner isn't even inside it, immediately drop
                        //    Partner's hijacked local copy so Partner NEVER bounces a duplicate plane back onto Host!
                        if (!buddyInThisVeh && !isWingmanVeh)
                        {
                            Ped drv = null;
                            try { drv = v.Driver; } catch { }
                            bool npcDriver = (drv != null && drv.Exists() && drv != me &&
                                              (remotePlayerHandles == null || !remotePlayerHandles.Contains(drv.Handle)));
                            bool strayNonHostVeh = _cleanWorldEnabled &&
                                                   !_buddyPlayingCutscene &&
                                                   !_hostOriginatedVehIds.Contains(sv.ID) &&
                                                   !_hostOriginatedVehHandles.Contains(v.Handle) &&
                                                   !_buddyProtectedVehHandles.Contains(v.Handle) &&
                                                   (me == null || !me.Exists() || me.LastVehicle == null || !me.LastVehicle.Exists() || v.Handle != me.LastVehicle.Handle);

                            if (npcDriver || strayNonHostVeh)
                            {
                                try
                                {
                                    int dropId = sv.ID;
                                    int dropModel = v.Model.Hash;
                                    bool isAir = v.IsPlane || v.IsHelicopter;
                                    Function.Call(Hash.SET_ENTITY_COLLISION, v.Handle, false, false);
                                    Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v.Handle, true, true);
                                    v.Delete();
                                    _delVehsCount++;
                                    _buddyHijackDropsCount++;
                                    SendDiag("BUDDY_DROP_VEH", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                                        "id={0} m=0x{1:X} air={2} npcDrv={3} stray={4} tot={5}",
                                        dropId, dropModel, isAir ? 1 : 0, npcDriver ? 1 : 0, strayNonHostVeh ? 1 : 0, _buddyHijackDropsCount), 1.0);
                                }
                                catch { }
                                continue;
                            }
                        }

                        // Local vehicle owned by Buddy (e.g., Wingman car or car Buddy is driving): keep persistent
                        // so SET_VEHICLE_POPULATION_BUDGET(0) on Buddy NEVER garbage-collects it when Buddy steps out!
                        if (_hostOriginatedVehIds.Contains(sv.ID) || _buddyProtectedVehHandles.Contains(v.Handle) || isWingmanVeh)
                        {
                            try
                            {
                                if (!v.IsPersistent)
                                {
                                    v.IsPersistent = true;
                                    _markedPersistentVehHandles.Add(v.Handle);
                                }
                            }
                            catch { }
                        }
                    }
                    continue;
                }

                // ---- REMOTE VEHICLE (!sv.IsLocal) ----
                bool localPlayerInside = (myCurVehHandle != 0 && v.Handle == myCurVehHandle);
                bool remotePlayerInside = false;
                if (remotePlayerHandles != null)
                {
                    try
                    {
                        Ped drv = v.Driver;
                        if (drv != null && drv.Exists() && remotePlayerHandles.Contains(drv.Handle))
                        {
                            remotePlayerInside = true;
                        }
                        else
                        {
                            Ped[] occ = v.Occupants;
                            if (occ != null)
                            {
                                for (int o = 0; o < occ.Length; o++)
                                {
                                    if (occ[o] != null && occ[o].Exists() && remotePlayerHandles.Contains(occ[o].Handle))
                                    {
                                        remotePlayerInside = true;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }

                // 1. ANTI-DESPAWN PERSISTENCE:
                //    - On Buddy: ALL remote vehicles from Host need IsPersistent=true while in EntityPool
                //      because Buddy sets VehiclePopulationBudget=0 every frame. (EntityPool.RemoveVehicle
                //      calls MarkAsNoLongerNeeded + Delete cleanly when Host moves out of range!)
                //    - On Host: Mark remote player vehicles & Wingman rides persistent so Host never GC's Buddy's car.
                if (!_isHost || remotePlayerInside || _activeWingmanSyncIds.Contains(sv.ID))
                {
                    try
                    {
                        if (!v.IsPersistent)
                        {
                            v.IsPersistent = true;
                            _markedPersistentVehHandles.Add(v.Handle);
                        }
                    }
                    catch { }
                }

                // 2. ANTI-DESPAWN HIGH-FPS OUT-OF-SYNC PROTECTION:
                //    Upstream RageCoop checks (Main.Ticked - LastSynced > 200), which is only ~1.3s at 144 FPS!
                //    Keep live remote vehicles alive for up to 6.0s wall-clock (or while any player is inside).
                if (ticked > 120UL && sv.LastSynced > 0UL && sv.LastSyncedStopWatch != null)
                {
                    long elapsedMs = sv.LastSyncedStopWatch.ElapsedMilliseconds;
                    bool keepAlive = localPlayerInside || remotePlayerInside || _activeWingmanSyncIds.Contains(sv.ID) ||
                                     (meValid && v.Position.DistanceTo(myPos) < 95f && elapsedMs < 6000L);
                    if (keepAlive && elapsedMs < 8000L && ticked > sv.LastSynced && (ticked - sv.LastSynced) > 120UL)
                    {
                        sv.LastSynced = ticked - 50UL;
                        _stabOutOfSyncSaves++;
                    }
                }

                // Skip physics overrides if not ready yet
                if (_svIsReadyProp != null)
                {
                    try
                    {
                        if (!(bool)_svIsReadyProp.GetValue(sv, null)) continue;
                    }
                    catch { }
                }

                // 3. ANTI-FLYING & SMOOTH VEHICLE SYNC:
                //    Upstream SyncedVehicle.DisplayVehicle() just ran in EntityPool.DoSync() and applied:
                //      val2 = dist * (pred - cur) * (vel.Length < 0.1 ? 10 : 1)  --> up to 810 m/s!
                //      LocalRotationVelocity = rotVel + degError * 0.2f          --> degrees treated as rad/s!
                //    Overwrite BOTH right now BEFORE GTA V steps physics for this frame!
                if (_svPosProp != null && _svVelProp != null && _svQuatProp != null)
                {
                    try
                    {
                        Vector3 syncPos = (Vector3)_svPosProp.GetValue(sv, null);
                        if (syncPos.LengthSquared() > 1f)
                        {
                            Vector3 syncVel = (Vector3)_svVelProp.GetValue(sv, null);
                            Quaternion syncQuat = (Quaternion)_svQuatProp.GetValue(sv, null);
                            Vector3 syncRotVel = _svRotVelProp != null ? (Vector3)_svRotVelProp.GetValue(sv, null) : Vector3.Zero;
                            bool isAir = _svIsAircraftField != null && (bool)_svIsAircraftField.GetValue(sv);

                            // Bounded extrapolation (max 150ms so lag spikes never launch vehicles into walls/sky)
                            float dt = sv.LastSyncedStopWatch != null
                                ? Math.Min(0.15f, (float)sv.LastSyncedStopWatch.ElapsedMilliseconds * 0.001f)
                                : 0f;
                            Vector3 targetPos = syncPos + syncVel * dt;
                            Vector3 curPos = v.Position;
                            Vector3 diff = targetPos - curPos;
                            float dist = diff.Length();
                            float targetSpeed = syncVel.Length();

                            // Track if upstream just set an insane velocity (> targetSpeed + 22 m/s)
                            if (v.Velocity.Length() > targetSpeed + 22f)
                            {
                                _stabVehVelocityClamps++;
                            }

                            if (dist > 8.5f)
                            {
                                // Clean snap with zero explosive impulse
                                v.PositionNoOffset = targetPos;
                                v.Quaternion = syncQuat;
                                v.Velocity = ClampVehicleVelocity(syncVel, isAir ? 140f : 75f);
                            }
                            else if (targetSpeed < 0.25f)
                            {
                                // Stopped / parked vehicle — completely eliminates the 10x quadratic launch bug!
                                if (dist < 0.08f)
                                {
                                    v.Velocity = Vector3.Zero;
                                }
                                else if (localPlayerInside && dist < 1.8f)
                                {
                                    // Smooth gentle settle when local player is passenger (avoids camera snap)
                                    Vector3 gentle = diff * 3.0f;
                                    if (gentle.Length() > 4.0f) gentle = Vector3.Normalize(gentle) * 4.0f;
                                    v.Velocity = gentle;
                                }
                                else if (dist < 2.8f)
                                {
                                    v.PositionNoOffset = Vector3.Lerp(curPos, targetPos, 0.28f);
                                    v.Velocity = Vector3.Zero;
                                }
                                else
                                {
                                    v.PositionNoOffset = targetPos;
                                    v.Quaternion = syncQuat;
                                    v.Velocity = Vector3.Zero;
                                }
                            }
                            else
                            {
                                // Moving vehicle — damped linear correction instead of quadratic dist^2 explosion
                                Vector3 corr = diff * 4.2f;
                                float maxCorr = Math.Min(16f, Math.Max(5.5f, targetSpeed * 0.55f));
                                float corrLen = corr.Length();
                                if (corrLen > maxCorr && corrLen > 0.001f)
                                {
                                    corr = (corr / corrLen) * maxCorr;
                                }
                                // Prevent ground vehicles from EVER launching vertically into the sky!
                                if (!isAir && Math.Abs(syncVel.Z) < 3.5f)
                                {
                                    if (corr.Z > 4.5f) corr.Z = 4.5f;
                                    else if (corr.Z < -4.5f) corr.Z = -4.5f;
                                }
                                Vector3 finalVel = syncVel + corr;
                                v.Velocity = ClampVehicleVelocity(finalVel, isAir ? 150f : Math.Max(targetSpeed + 18f, 68f));
                            }

                            // Fix degrees-as-radians rotation velocity explosion: smooth SLERP + clamped angular velocity
                            Quaternion curQ = v.Quaternion;
                            float slerpAlpha = (dist > 3.0f || targetSpeed < 0.25f) ? 0.35f : 0.22f;
                            v.Quaternion = Quaternion.Slerp(curQ, syncQuat, slerpAlpha);
                            v.LocalRotationVelocity = ClampRotVelocity(syncRotVel, 3.5f);
                        }
                    }
                    catch { }
                }

                // 4. ANTI-FLICKER HEADLIGHTS & BRAKE LIGHTS:
                //    - Fix HighBeamsOn && !LightsOn 30Hz strobe loop in RageCoop's SyncedVehicle.Update()
                //    - Debounce lights turning OFF by 250ms so 1-frame dips never flash headlights
                //    - Call SET_VEHICLE_BRAKE_LIGHTS every frame (not only on packet frames)
                if (_svFlagsProp != null && _vehFlagsEnumType != null)
                {
                    try
                    {
                        ushort rawFlags = Convert.ToUInt16(_svFlagsProp.GetValue(sv, null));
                        bool lightsFlag = (rawFlags & 2) != 0;      // VehicleDataFlags.AreLightsOn
                        bool brakeFlag = (rawFlags & 4) != 0;       // VehicleDataFlags.AreBrakeLightsOn
                        bool highBeamsFlag = (rawFlags & 8) != 0;   // VehicleDataFlags.AreHighBeamsOn

                        VehLightTrack track;
                        if (!_vehLightTracks.TryGetValue(sv.ID, out track))
                        {
                            track = new VehLightTrack { LastOn = (lightsFlag || highBeamsFlag), LastOnAt = now };
                            _vehLightTracks[sv.ID] = track;
                        }

                        bool wantOn = lightsFlag || highBeamsFlag;
                        if (wantOn)
                        {
                            track.LastOn = true;
                            track.LastOnAt = now;
                        }
                        else if (track.LastOn && (now - track.LastOnAt).TotalMilliseconds < 250.0)
                        {
                            // Hold lights ON briefly during 250ms debounce window
                            wantOn = true;
                        }
                        else
                        {
                            track.LastOn = false;
                        }

                        // Patch sv.Flags so RageCoop.SyncedVehicle.Update() never fights SetScriptedLightSetting(4) vs AreHighBeamsOn=true!
                        if (wantOn && !lightsFlag)
                        {
                            ushort fixedFlags = (ushort)(rawFlags | 2);
                            _svFlagsProp.SetValue(sv, Enum.ToObject(_vehFlagsEnumType, fixedFlags), null);
                            _stabVehLightFixes++;
                        }

                        // Apply steady headlight & highbeam state only when desired state changes (no per-packet spam)
                        if (!track.AppliedInit || track.AppliedLightsOn != wantOn || track.AppliedHighBeams != highBeamsFlag)
                        {
                            Function.Call(Hash.SET_VEHICLE_LIGHTS, v.Handle, wantOn ? 3 : 4);
                            Function.Call(Hash.SET_VEHICLE_FULLBEAM, v.Handle, wantOn && highBeamsFlag);
                            track.AppliedInit = true;
                            track.AppliedLightsOn = wantOn;
                            track.AppliedHighBeams = highBeamsFlag;
                        }

                        // Brake lights are a per-frame native in GTA V — call EVERY frame when braking!
                        if (brakeFlag)
                        {
                            Function.Call(Hash.SET_VEHICLE_BRAKE_LIGHTS, v.Handle, true);
                        }
                    }
                    catch { }
                }
            }

            // Prune stale light tracking entries periodically
            if (_vehLightTracks.Count > 120)
            {
                List<int> stale = new List<int>();
                foreach (KeyValuePair<int, VehLightTrack> kv in _vehLightTracks)
                {
                    if (!dv.ContainsKey(kv.Key)) stale.Add(kv.Key);
                }
                for (int i = 0; i < stale.Count; i++) _vehLightTracks.Remove(stale[i]);
            }
        }

        private static Vector3 ClampVehicleVelocity(Vector3 vel, float maxSpeed)
        {
            float len = vel.Length();
            if (len > maxSpeed && len > 0.001f)
            {
                return (vel / len) * maxSpeed;
            }
            return vel;
        }

        private static Vector3 ClampRotVelocity(Vector3 rv, float maxRadPerSec)
        {
            float len = rv.Length();
            if (len > maxRadPerSec && len > 0.001f)
            {
                return (rv / len) * maxRadPerSec;
            }
            return rv;
        }

        // ============================================================
        // GUN & GUN-FLASHLIGHT ANTI-FLICKER (FIXES RageCoop CheckCurrentWeapon LOOP!)
        // ============================================================
        private void StabilizeRemotePedWeapons()
        {
            if (_pedsByIdField == null || _spWeaponObjField == null || _spCurWeaponHashProp == null) return;

            Dictionary<int, SyncedPed> dp = null;
            try { dp = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>; }
            catch { return; }
            if (dp == null || dp.Count == 0) return;

            List<SyncedPed> snapshot;
            try { snapshot = new List<SyncedPed>(dp.Values); }
            catch { return; }

            for (int i = 0; i < snapshot.Count; i++)
            {
                SyncedPed sp = snapshot[i];
                if (sp == null || sp.IsLocal) continue;
                Ped p = sp.MainPed;
                if (p == null || !p.Exists() || p.IsDead) continue;

                try
                {
                    uint targetWep = (uint)_spCurWeaponHashProp.GetValue(sp, null);
                    uint curWep = (uint)(int)p.Weapons.Current.Hash;

                    // Fix Bug #1: RageCoop's WeaponComponents.Compare(null, null) returns FALSE,
                    // causing MainPed.Weapons.RemoveAll() + recreate on EVERY full sync!
                    if (_spWeaponCompProp != null && _spLastWeaponCompField != null)
                    {
                        object curComps = _spWeaponCompProp.GetValue(sp, null);
                        object lastComps = _spLastWeaponCompField.GetValue(sp);
                        if (curComps == null)
                        {
                            _spWeaponCompProp.SetValue(sp, _emptyWeaponComponents, null);
                            if (lastComps == null && curWep == targetWep)
                            {
                                _spLastWeaponCompField.SetValue(sp, _emptyWeaponComponents);
                                _stabPedWeaponFixes++;
                            }
                        }
                    }

                    // Fix Bug #2: After GIVE_WEAPON_OBJECT_TO_PED(_weaponObj, MainPed), the standalone
                    // _weaponObj handle is consumed/invisible, so _weaponObj.IsVisible == false triggers
                    // MainPed.Weapons.RemoveAll() + recreate on EVERY full sync — making guns & gun flashlights flicker!
                    if (curWep == targetWep)
                    {
                        Entity trackedObj = _spWeaponObjField.GetValue(sp) as Entity;
                        bool trackedOk = (trackedObj != null && trackedObj.Exists() && trackedObj.IsVisible);
                        if (!trackedOk)
                        {
                            if (targetWep == 0xA2719263u) // WeaponHash.Unarmed
                            {
                                _spWeaponObjField.SetValue(sp, p);
                                _stabPedWeaponFixes++;
                            }
                            else
                            {
                                Prop liveWepObj = p.Weapons.CurrentWeaponObject;
                                if (liveWepObj != null && liveWepObj.Exists())
                                {
                                    _spWeaponObjField.SetValue(sp, liveWepObj);
                                    _stabPedWeaponFixes++;
                                }
                            }
                        }
                    }
                }
                catch { }
            }
        }

        // ============================================================
        // PLAYER WEAPON ATTACHMENTS, TINT & FLASHLIGHT SYNC (EVT_FLASHLIGHT_SYNC)
        // ============================================================
        private static uint[] GetWeaponComponentsCache()
        {
            if (_stabWeaponComponentsCache != null) return _stabWeaponComponentsCache;
            try
            {
                Array raw = Enum.GetValues(typeof(WeaponComponentHash));
                List<uint> list = new List<uint>(raw.Length);
                for (int i = 0; i < raw.Length; i++)
                {
                    uint ch = unchecked((uint)(WeaponComponentHash)raw.GetValue(i));
                    if (ch == 0 || ch == unchecked((uint)WeaponComponentHash.Invalid)) continue;
                    list.Add(ch);
                }
                _stabWeaponComponentsCache = list.ToArray();
            }
            catch
            {
                _stabWeaponComponentsCache = new uint[0];
            }
            return _stabWeaponComponentsCache;
        }

        private void TickLocalAndRemoteFlashlight()
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastFlashlightCheck).TotalMilliseconds < 200.0) return;
            _lastFlashlightCheck = now;

            Ped me = Game.Player.Character;
            if (me != null && me.Exists())
            {
                bool on = false;
                uint curWep = 0xA2719263u;
                int tint = 0;
                string compsCsv = "";
                try
                {
                    int h = me.Handle;
                    curWep = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, h);
                    on = Function.Call<bool>(Hash.IS_FLASH_LIGHT_ON, h);
                    if (curWep != 0 && curWep != 0xA2719263u)
                    {
                        tint = Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, h, curWep);
                        uint[] allComps = GetWeaponComponentsCache();
                        System.Text.StringBuilder sb = null;
                        for (int i = 0; i < allComps.Length; i++)
                        {
                            uint ch = allComps[i];
                            if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, h, curWep, ch))
                            {
                                if (sb == null) sb = new System.Text.StringBuilder(64);
                                else sb.Append(',');
                                sb.Append(ch.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            }
                        }
                        if (sb != null) compsCsv = sb.ToString();
                    }
                }
                catch { }

                string sig = (on ? "1" : "0") + "|" + curWep + "|" + tint + "|" + compsCsv;
                bool periodicRefresh = (now - _lastWeaponBroadcastAt).TotalSeconds >= 6.0;
                if (sig != _lastLocalWeaponSig || periodicRefresh)
                {
                    _lastLocalWeaponSig = sig;
                    _lastWeaponBroadcastAt = now;
                    API.SendCustomEvent(EVT_FLASHLIGHT_SYNC, API.LocalPlayerID, on, unchecked((int)curWep), tint, compsCsv);
                }
            }

            if (_remotePlayerWeapons.Count > 0)
            {
                foreach (KeyValuePair<int, RemoteWeaponLoadout> kv in _remotePlayerWeapons)
                {
                    ApplyRemoteWeaponLoadout(kv.Key, kv.Value);
                }
            }
        }

        private void ApplyRemoteWeaponLoadout(int playerId, RemoteWeaponLoadout loadout)
        {
            if (loadout == null) return;
            Ped rp = GetRemotePlayerPed(playerId);
            if (rp == null || !rp.Exists() || rp.IsDead) return;

            try
            {
                int h = rp.Handle;
                uint curWep = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, h);
                if (loadout.WeaponHash != 0 && loadout.WeaponHash != 0xA2719263u && curWep == loadout.WeaponHash)
                {
                    bool needApplyComps = (loadout.LastAppliedPedHandle != h || loadout.LastAppliedWeaponHash != curWep);
                    if (loadout.Components != null)
                    {
                        for (int i = 0; i < loadout.Components.Length; i++)
                        {
                            uint ch = loadout.Components[i];
                            if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, h, curWep, ch))
                            {
                                Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, h, curWep, ch);
                                needApplyComps = true;
                            }
                        }
                    }

                    if (needApplyComps || loadout.Tint > 0)
                    {
                        int curTint = Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, h, curWep);
                        if (curTint != loadout.Tint)
                        {
                            Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, h, curWep, loadout.Tint);
                        }
                    }

                    loadout.LastAppliedPedHandle = h;
                    loadout.LastAppliedWeaponHash = curWep;
                }

                bool curFlash = Function.Call<bool>(Hash.IS_FLASH_LIGHT_ON, h);
                if (curFlash != loadout.FlashlightOn)
                {
                    Function.Call(Hash.SET_FLASH_LIGHT_ACTIVE_HISTORY, h, loadout.FlashlightOn);
                }
            }
            catch { }
        }

        private void OnFlashlightSyncReceived(CustomEventReceivedArgs e)
        {
            if (!_running || e.Args == null || e.Args.Length < 2) return;
            int senderId = Convert.ToInt32(e.Args[0]);
            bool on = Convert.ToBoolean(e.Args[1]);
            uint wepHash = 0;
            int tint = 0;
            string compsCsv = "";
            if (e.Args.Length >= 3)
            {
                try { wepHash = unchecked((uint)Convert.ToInt32(e.Args[2])); } catch { }
            }
            if (e.Args.Length >= 4)
            {
                try { tint = Convert.ToInt32(e.Args[3]); } catch { }
            }
            if (e.Args.Length >= 5)
            {
                compsCsv = e.Args[4] as string ?? "";
            }

            uint[] comps = null;
            if (!string.IsNullOrEmpty(compsCsv))
            {
                string[] parts = compsCsv.Split(',');
                List<uint> parsed = new List<uint>(parts.Length);
                for (int i = 0; i < parts.Length; i++)
                {
                    uint ch;
                    if (uint.TryParse(parts[i], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out ch) && ch != 0)
                    {
                        parsed.Add(ch);
                    }
                }
                if (parsed.Count > 0) comps = parsed.ToArray();
            }

            string sig = (on ? "1" : "0") + "|" + wepHash + "|" + tint + "|" + compsCsv;

            API.QueueAction(() =>
            {
                if (!_running) return;
                RemoteWeaponLoadout existing;
                if (_remotePlayerWeapons.TryGetValue(senderId, out existing) && existing.Signature == sig)
                {
                    ApplyRemoteWeaponLoadout(senderId, existing);
                    return;
                }

                RemoteWeaponLoadout loadout = new RemoteWeaponLoadout
                {
                    FlashlightOn = on,
                    WeaponHash = wepHash,
                    Tint = tint,
                    Components = comps,
                    LastAppliedPedHandle = 0,
                    LastAppliedWeaponHash = 0,
                    Signature = sig
                };
                _remotePlayerWeapons[senderId] = loadout;
                ApplyRemoteWeaponLoadout(senderId, loadout);
            });
        }

        // ============================================================
        // PLAYER COVER STANCE SYNC (HOST <-> PARTNER)
        // ============================================================
        private void HandleCoverSyncReceived(int senderId, bool inCover, bool highCover, bool facingLeft, bool aimingFromCover, float heading)
        {
            if (!_running || senderId == API.LocalPlayerID) return;
            RemoteCoverState st;
            if (!_remoteCoverStates.TryGetValue(senderId, out st))
            {
                st = new RemoteCoverState();
                _remoteCoverStates[senderId] = st;
            }
            st.InCover = inCover;
            st.HighCover = highCover;
            st.FacingLeft = facingLeft;
            st.AimingFromCover = aimingFromCover;
            st.Heading = heading;
            st.UpdatedAt = DateTime.UtcNow;
        }

        private static string GetCoverAnimDictForPed(Ped p, bool highCover)
        {
            string grip = "2h";
            try
            {
                WeaponGroup wg = p.Weapons.Current.Group;
                if (wg == WeaponGroup.Unarmed || wg == WeaponGroup.Melee)
                    grip = "unarmed";
                else if (wg == WeaponGroup.Pistol || wg == WeaponGroup.Stungun || wg == WeaponGroup.Thrown)
                    grip = "1h";
                else
                    grip = "2h";
            }
            catch { }
            return "cover@idles@" + grip + "@" + (highCover ? "high" : "low") + "@_a";
        }

        private void TickLocalAndRemoteCover()
        {
            DateTime now = DateTime.UtcNow;

            // 1. Broadcast local player's exact cover stance on change (120ms poll + 2.5s heartbeat while in cover)
            if ((now - _lastLocalCoverCheck).TotalMilliseconds >= 120.0)
            {
                _lastLocalCoverCheck = now;
                Ped me = Game.Player.Character;
                if (me != null && me.Exists())
                {
                    bool inCover = !me.IsDead && !me.IsInVehicle() &&
                                   Function.Call<bool>(Hash.IS_PED_IN_COVER, me.Handle, false);
                    bool highCover = inCover && Function.Call<bool>(Hash.IS_PED_IN_HIGH_COVER, me.Handle);
                    bool facingLeft = inCover && Function.Call<bool>(Hash.IS_PED_IN_COVER_FACING_LEFT, me.Handle);
                    bool aiming = inCover && Function.Call<bool>(Hash.IS_PED_AIMING_FROM_COVER, me.Handle);
                    float hdg = me.Heading;

                    string sig = (inCover ? "1" : "0") + (highCover ? "1" : "0") + (facingLeft ? "1" : "0") + (aiming ? "1" : "0");
                    bool changed = sig != _lastLocalCoverSig;
                    bool headingShifted = inCover && Math.Abs(hdg - _lastLocalCoverHeading) > 20f;
                    bool heartbeat = inCover && (now - _lastLocalCoverSend).TotalSeconds >= 2.5;

                    if (changed || headingShifted || heartbeat)
                    {
                        bool enteredOrLeft = (string.IsNullOrEmpty(_lastLocalCoverSig) && inCover) ||
                                             (!string.IsNullOrEmpty(_lastLocalCoverSig) && (_lastLocalCoverSig[0] == '1') != inCover);
                        _lastLocalCoverSig = sig;
                        _lastLocalCoverHeading = hdg;
                        _lastLocalCoverSend = now;
                        API.SendCustomEvent(EVT_COOP_CMD, "COVER_SYNC", API.LocalPlayerID, inCover, highCover, facingLeft, aiming, hdg);
                        if (enteredOrLeft)
                        {
                            SendDiag("COVER_TX", "in=" + (inCover ? 1 : 0) + " hi=" + (highCover ? 1 : 0) + " L=" + (facingLeft ? 1 : 0), 0.5);
                        }
                    }
                }
            }

            // 2. Every frame: maintain accurate cover stance animation on remote players (survives RageCoop WalkTo ClearAll!)
            if (_remoteCoverStates.Count == 0) return;

            foreach (KeyValuePair<int, RemoteCoverState> kv in _remoteCoverStates)
            {
                RemoteCoverState st = kv.Value;
                Ped rp = GetRemotePlayerPed(kv.Key);
                if (rp == null || !rp.Exists())
                {
                    st.PlayingAnim = false;
                    continue;
                }

                bool stale = (now - st.UpdatedAt).TotalSeconds > 8.0;
                if (!st.InCover || stale || rp.IsDead || rp.IsInVehicle())
                {
                    if (st.PlayingAnim)
                    {
                        try
                        {
                            if (!string.IsNullOrEmpty(st.LastDict) && !string.IsNullOrEmpty(st.LastClip))
                            {
                                Function.Call(Hash.STOP_ANIM_TASK, rp.Handle, st.LastDict, st.LastClip, -4.0f);
                            }
                        }
                        catch { }
                        st.PlayingAnim = false;
                    }
                    continue;
                }

                // When peeking/aiming/shooting from cover, yield to RageCoop's aim/shoot animation so gunfire looks natural!
                if (st.AimingFromCover || rp.IsShooting)
                {
                    if (st.PlayingAnim)
                    {
                        try
                        {
                            if (!string.IsNullOrEmpty(st.LastDict) && !string.IsNullOrEmpty(st.LastClip))
                            {
                                Function.Call(Hash.STOP_ANIM_TASK, rp.Handle, st.LastDict, st.LastClip, -6.0f);
                            }
                        }
                        catch { }
                        st.PlayingAnim = false;
                    }
                    continue;
                }

                string dict = GetCoverAnimDictForPed(rp, st.HighCover);
                string clip = st.FacingLeft ? "idle_l_corner" : "idle_r_corner";
                Function.Call(Hash.REQUEST_ANIM_DICT, dict);
                if (!Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, dict)) continue;

                // Stop previous dict/clip if player swapped weapons or turned left/right in cover
                if (st.PlayingAnim && (st.LastDict != dict || st.LastClip != clip))
                {
                    try
                    {
                        Function.Call(Hash.STOP_ANIM_TASK, rp.Handle, st.LastDict, st.LastClip, -6.0f);
                    }
                    catch { }
                }

                if (!Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, rp.Handle, dict, clip, 3))
                {
                    Function.Call(Hash.TASK_PLAY_ANIM, rp.Handle, dict, clip, 8.0f, -8.0f, -1, 1, 0.0f, false, false, false);
                }
                st.PlayingAnim = true;
                st.LastDict = dict;
                st.LastClip = clip;
            }
        }
    }
}
