using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    public partial class StoryCoopSyncClient
    {
        private const int EVT_FLASHLIGHT_SYNC = GrandCoopV.Protocol.CoopEvents.FlashlightSync;
#if GRANDCOOP_DEVTOOLS
        private const int EVT_SNAPSHOT_CHUNK = GrandCoopV.Protocol.CoopEvents.SnapshotChunk;
#endif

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
        private PropertyInfo _spIsPlayerProp = null;
        private PropertyInfo _spOwnerIdProp = null;
        private PropertyInfo _spPlayerProp = null;
        private PropertyInfo _spIsRagdollProp = null;
        private PropertyInfo _spCurrentVehProp = null;
        private PropertyInfo _spSeatProp = null;
        private PropertyInfo _spIsParaFreeFallProp = null;
        private PropertyInfo _spIsParaOpenProp = null;
        private PropertyInfo _spIsOnLadderProp = null;
        private PropertyInfo _plPedIdProp = null;

        // Explicit bike/bicycle/quad seat sync & desynced vehicle knock-off ejection
        private readonly RemoteBikeSeatController _bikeSeatSync = new RemoteBikeSeatController();
        private readonly RemoteAimSync _aimSync = new RemoteAimSync();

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
            _mainTickedField = RageCoopBridge.MainTickedField;
            _netSendVehicleMethod = RageCoopBridge.NetSendVehicleMethod;
            _netSendPedMethod = RageCoopBridge.NetSendPedMethod;
            _svPosProp = RageCoopBridge.SvPosProp;
            _svVelProp = RageCoopBridge.SvVelProp;
            _svQuatProp = RageCoopBridge.SvQuatProp;
            _svIsReadyProp = RageCoopBridge.SvIsReadyProp;
            _svRotVelProp = RageCoopBridge.SvRotVelProp;
            _svFlagsProp = RageCoopBridge.SvFlagsProp;
            _svIsAircraftField = RageCoopBridge.SvIsAircraftField;
            _vehFlagsEnumType = RageCoopBridge.VehFlagsEnumType;
            _spWeaponObjField = RageCoopBridge.SpWeaponObjField;
            _spLastWeaponCompField = RageCoopBridge.SpLastWeaponCompField;
            _spWeaponCompProp = RageCoopBridge.SpWeaponCompProp;
            _spCurWeaponHashProp = RageCoopBridge.SpCurWeaponHashProp;
            _spSpeedProp = RageCoopBridge.SpSpeedProp;
            _spIsPlayerProp = RageCoopBridge.SpIsPlayerProp;
            _spOwnerIdProp = RageCoopBridge.SpOwnerIdProp;
            _spPlayerProp = RageCoopBridge.SpPlayerProp;
            _spIsRagdollProp = RageCoopBridge.SpIsRagdollProp;
            _spCurrentVehProp = RageCoopBridge.SpCurrentVehProp;
            _spSeatProp = RageCoopBridge.SpSeatProp;
            _spIsParaFreeFallProp = RageCoopBridge.SpIsParaFreeFallProp;
            _spIsParaOpenProp = RageCoopBridge.SpIsParaOpenProp;
            _spIsOnLadderProp = RageCoopBridge.SpIsOnLadderProp;
            _plPedIdProp = RageCoopBridge.PlPedIdProp;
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
            _bikeSeatSync.Clear();
            _aimSync.Clear();
            VehicleSeatSwapper.ClearPendingSwapGuard();
            RemotePedAnimStabilizer.ClearCaches();
            _meleeSync.Clear();
            _fxAndParticipant.Clear(Game.Player.Character, allowClearInvincible: true);
            _companions.Clear();
            _vehCosmetics.Clear();
            _vehDoorStabilizer.Clear();
            _npcAnims.Clear();
            _missionProps?.Clear();
            _explosions?.Clear();
        }

        private ulong GetRageCoopTicked() => RageCoopBridge.ReadTicked();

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
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ForceSendVehicleFullSyncNow", coopEx); }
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
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ForceSendPedFullSyncNow", coopEx); }
        }

        // ============================================================
        // PER-FRAME SYNC STABILIZER (RUNS IMMEDIATELY AFTER EntityPool.DoSync())
        // ============================================================
        private void TickSyncStabilizer()
        {
            if (!_running || !_roleKnown) return;

            StabilizeRemoteVehicles();
            StabilizeRemotePedWeapons();
            TickBikeSeatAndPedAnimStabilizer();
            VehicleSeatSwapper.TickPendingSeatSwapGuard(DateTime.UtcNow);
            TickLocalAndRemoteFlashlight();
            TickLocalAndRemoteCover();
        }

        private void StabilizeRemoteVehicles()
        {
            if (_vehsByIdField == null) return;

            Dictionary<int, SyncedVehicle> dv = null;
            try { dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>; }
            catch (Exception ex) { CoopLog.WarnThrottled("VehicleStabilizer.ReadVehsDict", ex); return; }
            if (dv == null || dv.Count == 0) return;

            Ped me = Game.Player.Character;
            bool meValid = (me != null && me.Exists());
            Vector3 myPos = meValid ? me.Position : Vector3.Zero;
            Vehicle myCurVeh = (meValid && me.IsInVehicle()) ? me.CurrentVehicle : null;
            int myCurVehHandle = (myCurVeh != null && myCurVeh.Exists()) ? myCurVeh.Handle : 0;

            ProtectLocalPlayerVehicles(me, meValid, myCurVeh, myCurVehHandle);
            HashSet<int> remotePlayerHandles = CollectRemotePlayerHandlesForStabilizer();

            ulong ticked = GetRageCoopTicked();
            DateTime now = DateTime.UtcNow;
            if (meValid)
            {
                _vehCosmetics.TickLocal(me, now, RageCoopBridge.LookupSyncedVehicle, p => API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, p, 0));
                if (!_isHost) VehicleSeatSwapper.TickAttachedCompanionSeatGuard(false, now, null, null, null);
            }
            bool tickDoors = meValid && _vehDoorStabilizer.ShouldTick(now);
            bool myVehDoorsTicked = false;

            List<SyncedVehicle> snapshot = null;
            Exception snapshotErr = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    snapshot = new List<SyncedVehicle>(dv.Values);
                    snapshotErr = null;
                    break;
                }
                catch (Exception ex)
                {
                    snapshotErr = ex;
                }
            }
            if (snapshot == null)
            {
                CoopLog.WarnThrottled("VehicleStabilizer.SnapshotVehs", snapshotErr);
                return;
            }

            List<Vehicle> remoteVehs = new List<Vehicle>();
            Vehicle myLastVeh = (meValid && me.LastVehicle != null && me.LastVehicle.Exists()) ? me.LastVehicle : null;
            int myLastVehHandle = myLastVeh != null ? myLastVeh.Handle : 0;

            HashSet<int> evictedRemoteIds = !_isHost
                ? EvictStaleOverlappingRemoteVehicles(snapshot, dv, myCurVehHandle, remotePlayerHandles)
                : null;

            for (int i = 0; i < snapshot.Count; i++)
            {
                SyncedVehicle sv = snapshot[i];
                if (sv == null) continue;
                if (evictedRemoteIds != null && evictedRemoteIds.Contains(sv.ID)) continue;
                Vehicle v = sv.MainVehicle;
                if (v == null || !v.Exists()) continue;

                if (tickDoors)
                {
                    _vehDoorStabilizer.TickVehicle(v, !sv.IsLocal, me, myPos, now);
                    if (myCurVehHandle != 0 && v.Handle == myCurVehHandle) myVehDoorsTicked = true;
                }

                if (sv.IsLocal)
                {
                    if (!_isHost) HandlePartnerLocalSyncedVehicle(sv, v, me, myCurVehHandle);
                    continue;
                }

                if (!_isHost)
                {
                    _hostOriginatedVehIds.Add(sv.ID);
                    _hostOriginatedVehHandles.Add(v.Handle);
                }

                remoteVehs.Add(v);
                StabilizeSingleRemoteVehicle(sv, v, meValid, myPos, myCurVehHandle, remotePlayerHandles, ticked, now);
            }

            if (tickDoors)
            {
                if (myCurVeh != null && !myVehDoorsTicked)
                    _vehDoorStabilizer.TickVehicle(myCurVeh, false, me, myPos, now);
                _vehDoorStabilizer.PruneStale(now);
            }

            RemoteVehicleCollisionShield.Apply(
                remoteVehs, _isHost, myCurVeh, myCurVehHandle, myLastVeh, myLastVehHandle,
                IsRemoteSyncedVehicle, GetVehicleNoColRadius, _playTogether.Wingman.ProtectsHandle);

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

        private HashSet<int> EvictStaleOverlappingRemoteVehicles(
            List<SyncedVehicle> snapshot,
            Dictionary<int, SyncedVehicle> dv,
            int myCurVehHandle,
            HashSet<int> remotePlayerHandles)
        {
            HashSet<int> evicted = null;
            for (int i = 0; i < snapshot.Count; i++)
            {
                SyncedVehicle sv = snapshot[i];
                if (sv == null || sv.IsLocal || sv.LastSyncedStopWatch == null) continue;
                Vehicle v = sv.MainVehicle;
                if (v == null || !v.Exists()) continue;
                long thisElapsed = sv.LastSyncedStopWatch.ElapsedMilliseconds;
                if (thisElapsed < 1500L) continue;

                bool localIn = myCurVehHandle != 0 && v.Handle == myCurVehHandle;
                bool remoteIn = remotePlayerHandles != null && DoesVehicleContainRemotePlayer(v, remotePlayerHandles);
                bool protectedRide = _playTogether.ProtectVehicle(v, sv.ID) || _playTogether.Wingman.Protects(0, sv.ID);
                if (localIn || remoteIn || protectedRide) continue;

                int modelHash = v.Model.Hash;
                Vector3 pos = v.Position;
                for (int j = 0; j < snapshot.Count; j++)
                {
                    if (i == j) continue;
                    SyncedVehicle other = snapshot[j];
                    if (other == null || other.IsLocal || other.LastSyncedStopWatch == null) continue;
                    Vehicle ov = other.MainVehicle;
                    if (ov == null || !ov.Exists() || ov.Handle == v.Handle) continue;

                    long otherElapsed = other.LastSyncedStopWatch.ElapsedMilliseconds;
                    if (!GrandCoopV.Core.DuplicateVehiclePolicy.ShouldPartnerEvictStaleOverlappingRemoteVehicle(
                        isPartner: true,
                        sameModel: ov.Model.Hash == modelHash,
                        distanceMeters: pos.DistanceTo(ov.Position),
                        thisElapsedMs: thisElapsed,
                        otherElapsedMs: otherElapsed,
                        localPlayerInside: false,
                        remotePlayerInside: false,
                        isProtectedWingmanOrRace: false))
                        continue;

                    try
                    {
                        Function.Call(Hash.SET_ENTITY_COLLISION, v.Handle, false, false);
                        Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v.Handle, true, true);
                        v.Delete();
                        dv.Remove(sv.ID);
                        _delVehsCount++;
                        if (evicted == null) evicted = new HashSet<int>();
                        evicted.Add(sv.ID);
                    }
                    catch (Exception ex)
                    {
                        CoopLog.WarnThrottled("VehicleStabilizer.EvictStaleOverlappingRemoteVehicles", ex);
                    }
                    break;
                }
            }
            return evicted;
        }

        private void ProtectLocalPlayerVehicles(Ped me, bool meValid, Vehicle myCurVeh, int myCurVehHandle)
        {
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
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ProtectLocalPlayerVehicles", coopEx); }
                }
            }
            if (meValid && me.LastVehicle != null && me.LastVehicle.Exists())
            {
                _buddyProtectedVehHandles.Add(me.LastVehicle.Handle);
            }
        }

        private HashSet<int> CollectRemotePlayerHandlesForStabilizer()
        {
            HashSet<int> remotePlayerHandles = null;
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null && players.Count > 1)
                {
                    remotePlayerHandles = new HashSet<int>();
                    foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                    {
                        if (kv.Key == API.LocalPlayerID) continue;
                        Ped rped = GetRemotePlayerPed(kv.Key);
                        if (rped != null && rped.Exists()) remotePlayerHandles.Add(rped.Handle);
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.CollectRemotePlayerHandlesForStabilizer", coopEx); }
            return remotePlayerHandles;
        }

        private void HandlePartnerLocalSyncedVehicle(SyncedVehicle sv, Vehicle v, Ped me, int myCurVehHandle)
        {
            bool buddyInThisVeh = (myCurVehHandle != 0 && v.Handle == myCurVehHandle);
            if (_playTogether.ProtectVehicle(v, sv.ID)) return;
            bool isWingmanVeh = (sv.ID == _buddyMyWingmanSyncId);

            if (!buddyInThisVeh && !isWingmanVeh)
            {
                bool isLastVeh = me != null && me.Exists() && me.LastVehicle != null && me.LastVehicle.Exists() && v.Handle == me.LastVehicle.Handle;
                bool strayNonHostVeh = GrandCoopV.Core.DuplicateVehiclePolicy.ShouldPartnerDropStrayLocalVehicle(
                    new GrandCoopV.Core.PartnerLocalVehicleCheck
                    {
                        CleanWorldEnabled = _suppressingLocalWorld,
                        PartnerPlayingCutscene = _buddyPlayingCutscene,
                        PartnerInsideVehicle = buddyInThisVeh,
                        IsWingmanVehicle = isWingmanVeh,
                        IsHostOriginated = _hostOriginatedVehIds.Contains(sv.ID) || _hostOriginatedVehHandles.Contains(v.Handle),
                        IsProtectedVehicle = _buddyProtectedVehHandles.Contains(v.Handle),
                        IsPartnerLastVehicle = isLastVeh
                    });

                if (strayNonHostVeh)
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
                            "id={0} m=0x{1:X} air={2} stray=1 tot={3}",
                            dropId, dropModel, isAir ? 1 : 0, _buddyHijackDropsCount), 1.0);
                    }
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.HandlePartnerLocalSyncedVehicle.DropHijack", coopEx); }
                    return;
                }
            }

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
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.HandlePartnerLocalSyncedVehicle.VerifyOwner", coopEx); }
            }
        }

        private void StabilizeSingleRemoteVehicle(
            SyncedVehicle sv, Vehicle v, bool meValid, Vector3 myPos, int myCurVehHandle,
            HashSet<int> remotePlayerHandles, ulong ticked, DateTime now)
        {
            bool localPlayerInside = (myCurVehHandle != 0 && v.Handle == myCurVehHandle);
            bool raceRide = _playTogether.ProtectVehicle(v, sv.ID);
            bool remotePlayerInside = remotePlayerHandles != null && DoesVehicleContainRemotePlayer(v, remotePlayerHandles);

            if (!_isHost || remotePlayerInside || _playTogether.Wingman.Protects(0, sv.ID))
            {
                try
                {
                    if (!v.IsPersistent)
                    {
                        v.IsPersistent = true;
                        _markedPersistentVehHandles.Add(v.Handle);
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.StabilizeSingleRemoteVehicle.FlagsCheck", coopEx); }
            }

            if (!_isHost) ApplyRemoteVehicleFalseFireGuard(v, localPlayerInside);

            if (ticked > 120UL && sv.LastSynced > 0UL && sv.LastSyncedStopWatch != null)
            {
                long elapsedMs = sv.LastSyncedStopWatch.ElapsedMilliseconds;
                bool keepAlive = raceRide || localPlayerInside || remotePlayerInside || _playTogether.Wingman.Protects(0, sv.ID) ||
                                 (meValid && v.Position.DistanceTo(myPos) < 95f && elapsedMs < 6000L);
                if (keepAlive && elapsedMs < 8000L && ticked > sv.LastSynced && (ticked - sv.LastSynced) > 120UL)
                {
                    sv.LastSynced = ticked - 50UL;
                    _stabOutOfSyncSaves++;
                }
            }

            if (_svIsReadyProp != null)
            {
                try { if (!(bool)_svIsReadyProp.GetValue(sv, null)) return; }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.StabilizeSingleRemoteVehicle.IsReadyProp", coopEx); }
            }

            if (!raceRide) ApplyRemoteVehicleAntiFlyingGuard(sv, v, localPlayerInside);
            ApplyRemoteVehicleLightDebounce(sv, v, now);
            _vehCosmetics.ApplyIfCached(sv.ID, v, now);
        }

        private void ApplyRemoteVehicleFalseFireGuard(Vehicle v, bool localPlayerInside)
        {
            try
            {
                if (!v.IsDead && v.EngineHealth > 100f)
                {
                    if (localPlayerInside || v.IsPlane || v.IsHelicopter)
                    {
                        Function.Call(Hash.SET_ENTITY_PROOFS, v.Handle, false, true, true, true, true, false, false, false);
                    }
                    if (v.Health < 500)
                    {
                        if (v.MaxHealth < 1000) v.MaxHealth = 1000;
                        v.Health = 1000;
                    }
                    if (v.PetrolTankHealth > 0f && v.PetrolTankHealth < 800f) v.PetrolTankHealth = 1000f;
                    if (v.IsOnFire) Function.Call(Hash.STOP_ENTITY_FIRE, v.Handle);
                }
                else if (v.EngineHealth <= -3000f)
                {
                    Function.Call(Hash.SET_ENTITY_PROOFS, v.Handle, false, false, false, false, false, false, false, false);
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ApplyRemoteVehicleFalseFireGuard", coopEx); }
        }

        private void ApplyRemoteVehicleAntiFlyingGuard(SyncedVehicle sv, Vehicle v, bool localPlayerInside)
        {
            if (_svPosProp == null || _svVelProp == null || _svQuatProp == null) return;
            try
            {
                Vector3 syncPos = (Vector3)_svPosProp.GetValue(sv, null);
                if (syncPos.LengthSquared() <= 1f) return;

                Vector3 syncVel = (Vector3)_svVelProp.GetValue(sv, null);
                Quaternion syncQuat = (Quaternion)_svQuatProp.GetValue(sv, null);
                bool isAir = _svIsAircraftField != null && (bool)_svIsAircraftField.GetValue(sv);

                Vector3 curPos = v.Position;
                Vector3 curVel = v.Velocity;
                float dist = syncPos.DistanceTo(curPos);

                GrandCoopV.Core.RemoteVehiclePhysicsDecision decision = GrandCoopV.Core.VehiclePhysicsPolicy.Evaluate(
                    new GrandCoopV.Core.RemoteVehiclePhysicsInput(
                        isAircraft: isAir,
                        localPlayerInside: localPlayerInside,
                        positionDistance: dist,
                        currentMinusSyncZ: curPos.Z - syncPos.Z,
                        currentVelocity: new GrandCoopV.Core.Vec3F(curVel.X, curVel.Y, curVel.Z),
                        syncVelocity: new GrandCoopV.Core.Vec3F(syncVel.X, syncVel.Y, syncVel.Z),
                        syncMinusCurrentPos: new GrandCoopV.Core.Vec3F(syncPos.X - curPos.X, syncPos.Y - curPos.Y, syncPos.Z - curPos.Z)));

                if (decision.SanitizeSyncVelocity)
                {
                    _svVelProp.SetValue(sv, new Vector3(
                        decision.SanitizedSyncVelocity.X,
                        decision.SanitizedSyncVelocity.Y,
                        decision.SanitizedSyncVelocity.Z), null);
                }

                if (decision.ClampVelocity)
                {
                    _stabVehVelocityClamps++;
                    v.Velocity = new Vector3(
                        decision.ClampedVelocity.X,
                        decision.ClampedVelocity.Y,
                        decision.ClampedVelocity.Z);
                }

                if (decision.SnapPositionToSync)
                {
                    v.PositionNoOffset = syncPos;
                    v.Quaternion = syncQuat;
                }

                // Counteract RAGECOOP's DisplayVehicle() adding degrees*0.2 directly to radians/sec RotationVelocity.
                Vector3 curAng = v.WorldRotationVelocity;
                float maxAng = isAir ? 6.0f : 3.2f;
                if (curAng.Length() > maxAng)
                {
                    v.WorldRotationVelocity = ClampRotVelocity(curAng, isAir ? 3.0f : 1.8f);
                    if (!isAir && !decision.SnapPositionToSync)
                    {
                        v.Quaternion = Quaternion.Slerp(v.Quaternion, syncQuat, 0.35f);
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ApplyRemoteVehicleAntiFlyingGuard", coopEx); }
        }

        private void ApplyRemoteVehicleLightDebounce(SyncedVehicle sv, Vehicle v, DateTime now)
        {
            if (_svFlagsProp == null || _vehFlagsEnumType == null) return;
            try
            {
                ushort rawFlags = Convert.ToUInt16(_svFlagsProp.GetValue(sv, null));
                bool lightsFlag = (rawFlags & 2) != 0;
                bool brakeFlag = (rawFlags & 4) != 0;
                bool highBeamsFlag = (rawFlags & 8) != 0;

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
                    wantOn = true;
                }
                else
                {
                    track.LastOn = false;
                }

                if (wantOn && !lightsFlag)
                {
                    ushort fixedFlags = (ushort)(rawFlags | 2);
                    _svFlagsProp.SetValue(sv, Enum.ToObject(_vehFlagsEnumType, fixedFlags), null);
                    _stabVehLightFixes++;
                }

                if (!track.AppliedInit || track.AppliedLightsOn != wantOn || track.AppliedHighBeams != highBeamsFlag)
                {
                    Function.Call(Hash.SET_VEHICLE_LIGHTS, v.Handle, wantOn ? 3 : 4);
                    Function.Call(Hash.SET_VEHICLE_FULLBEAM, v.Handle, wantOn && highBeamsFlag);
                    track.AppliedInit = true;
                    track.AppliedLightsOn = wantOn;
                    track.AppliedHighBeams = highBeamsFlag;
                }

                if (brakeFlag) Function.Call(Hash.SET_VEHICLE_BRAKE_LIGHTS, v.Handle, true);
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.ApplyRemoteVehicleLightDebounce", coopEx); }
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

    }
}
