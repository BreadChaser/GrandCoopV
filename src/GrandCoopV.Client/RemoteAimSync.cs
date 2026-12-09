using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using RageCoop.Client;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Broadcasts accurate GameplayCamera aim targets and drives smooth on-foot remote aiming
    /// without RAGECOOP's weapon.RightVector offset bug or 60fps aim-task restarts.
    /// </summary>
    internal sealed class RemoteAimSync
    {
        private sealed class RemoteAimState
        {
            public bool IsAiming;
            public Vector3 AimPos;
            public DateTime UpdatedAt;
        }

        private sealed class ActiveAimTrack
        {
            public bool Moving;
            public Vector3 LastAimPos;
            public Vec3F LastMoveDir;
            public DateTime IssuedAt;
        }

        private const uint UnarmedHash = 0xA2719263u;
        private const uint FiringPatternFullAuto = 0xC6EE6B4Cu;

        private readonly Dictionary<int, RemoteAimState> _remoteByOwner = new Dictionary<int, RemoteAimState>();
        private readonly Dictionary<int, ActiveAimTrack> _activeByPedId = new Dictionary<int, ActiveAimTrack>();

        private DateTime _lastLocalPoll = DateTime.MinValue;
        private DateTime _lastLocalSend = DateTime.MinValue;
        private bool _wasLocalAiming;
        private Vec3F _lastSentAim;

        public void Clear()
        {
            _remoteByOwner.Clear();
            _activeByPedId.Clear();
            _lastLocalPoll = DateTime.MinValue;
            _lastLocalSend = DateTime.MinValue;
            _wasLocalAiming = false;
            _lastSentAim = default(Vec3F);
        }

        public void HandleRelayPacket(int senderId, string dict, string clip)
        {
            if (senderId == 0) return;
            if (!RemoteAimCodec.TryDecode(dict, clip, out bool isAiming, out Vec3F aim)) return;

            if (!_remoteByOwner.TryGetValue(senderId, out RemoteAimState st))
            {
                st = new RemoteAimState();
                _remoteByOwner[senderId] = st;
            }
            st.IsAiming = isAiming;
            if (isAiming) st.AimPos = new Vector3(aim.X, aim.Y, aim.Z);
            st.UpdatedAt = DateTime.UtcNow;
        }

        public void TickLocal(Ped me, DateTime now, Action<string> sendRelay)
        {
            if (me == null || !me.Exists() || sendRelay == null) return;
            if ((now - _lastLocalPoll).TotalMilliseconds < RemoteAimCodec.LocalPollIntervalMs) return;
            _lastLocalPoll = now;

            try
            {
                uint wep = unchecked((uint)(int)me.Weapons.Current.Hash);
                bool inCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
                bool aimingNow = !me.IsDead && !inCutscene && wep != 0u && wep != UnarmedHash &&
                    (Function.Call<bool>(Hash.IS_PLAYER_FREE_AIMING, Game.Player.Handle) || me.IsAiming || me.IsShooting);

                if (!aimingNow)
                {
                    if (_wasLocalAiming)
                    {
                        _wasLocalAiming = false;
                        _lastLocalSend = now;
                        sendRelay(RemoteAimCodec.EncodeRelayPayload(false, default(Vec3F)));
                    }
                    return;
                }

                Vector3 camPos = GameplayCamera.Position;
                Vector3 camDir = GameplayCamera.Direction;
                Vec3F target = RemoteAimCodec.ComputeCameraAimTarget(
                    new Vec3F(camPos.X, camPos.Y, camPos.Z),
                    new Vec3F(camDir.X, camDir.Y, camDir.Z),
                    65.0f);

                float dx = target.X - _lastSentAim.X;
                float dy = target.Y - _lastSentAim.Y;
                float dz = target.Z - _lastSentAim.Z;
                bool shifted = (dx * dx + dy * dy + dz * dz) >= 0.36f;
                bool heartbeat = (now - _lastLocalSend).TotalMilliseconds >= RemoteAimCodec.LocalHeartbeatMs;

                if (!_wasLocalAiming || shifted || heartbeat)
                {
                    _wasLocalAiming = true;
                    _lastSentAim = target;
                    _lastLocalSend = now;
                    sendRelay(RemoteAimCodec.EncodeRelayPayload(true, target));
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemoteAimSync.TickLocal", ex); }
        }

        // Injects accurate AimCoords into SyncedPed (improving in-vehicle drive-bys, cover aim, and flashlight beams)
        // and drives smooth on-foot aiming directly so RAGECOOP's 60fps DisplayAiming() never twitches or aims sideways.
        public bool TryApplyOverride(
            SyncedPed sp,
            Ped p,
            int ownerId,
            DateTime now,
            bool inCover,
            bool isReloading,
            bool activeMelee)
        {
            if (sp == null || p == null || !p.Exists()) return false;

            RemoteAimState st = null;
            bool hasFreshState = ownerId != 0 &&
                _remoteByOwner.TryGetValue(ownerId, out st) && st != null &&
                (now - st.UpdatedAt).TotalSeconds <= RemoteAimCodec.RemoteFreshSeconds;

            if (hasFreshState && st.IsAiming && st.AimPos.LengthSquared() > 1f && RageCoopBridge.SpAimCoordsProp != null)
            {
                try { RageCoopBridge.SpAimCoordsProp.SetValue(sp, st.AimPos, null); }
                catch (Exception ex) { CoopLog.WarnThrottled("RemoteAimSync.WriteAimCoords", ex); }
            }

            if (p.IsDead || p.IsInVehicle() || inCover || isReloading || activeMelee)
            {
                ClearTrack(sp);
                return false;
            }

            if (ReadBoolProp(RageCoopBridge.SpIsJumpingProp, sp) ||
                ReadBoolProp(RageCoopBridge.SpIsVaultingProp, sp) ||
                ReadBoolProp(RageCoopBridge.SpIsRagdollProp, sp) ||
                ReadBoolProp(RageCoopBridge.SpIsOnFireProp, sp) ||
                p.IsOnFire)
            {
                ClearTrack(sp);
                return false;
            }

            bool syncAiming = ReadBoolProp(RageCoopBridge.SpIsAimingProp, sp);
            bool effectiveAiming = (hasFreshState && st.IsAiming) || (syncAiming && !hasFreshState);
            uint curWep = unchecked((uint)(int)p.Weapons.Current.Hash);
            if (!effectiveAiming || curWep == 0u || curWep == UnarmedHash)
            {
                if (_activeByPedId.Remove(sp.ID))
                {
                    RemotePedAnimStabilizer.ReleaseBypass(sp);
                }
                return false;
            }

            Vector3 aimPos = (hasFreshState && st.IsAiming && st.AimPos.LengthSquared() > 1f)
                ? st.AimPos
                : ReadVector3Prop(RageCoopBridge.SpAimCoordsProp, sp);
            if (aimPos.LengthSquared() < 1f)
            {
                ClearTrack(sp);
                return false;
            }

            // Pause RAGECOOP's DisplayAiming() while we drive smooth aiming + clamped movement.
            RemotePedAnimStabilizer.HoldBypass(sp);

            Vector3 syncPos = ReadVector3Prop(RageCoopBridge.SvPosProp, sp);
            Vector3 syncVel = ReadVector3Prop(RageCoopBridge.SvVelProp, sp);
            byte syncSpeed = ReadByteProp(RageCoopBridge.SpSpeedProp, sp);
            if (syncPos.LengthSquared() > 1f)
            {
                var loco = new RemotePedLocomotionInput(
                    syncSpeed: syncSpeed,
                    isAiming: true,
                    isReloading: false,
                    isInCover: false,
                    currentPos: new Vec3F(p.Position.X, p.Position.Y, p.Position.Z),
                    syncPos: new Vec3F(syncPos.X, syncPos.Y, syncPos.Z),
                    currentVel: new Vec3F(p.Velocity.X, p.Velocity.Y, p.Velocity.Z),
                    syncVel: new Vec3F(syncVel.X, syncVel.Y, syncVel.Z));
                RemotePedLocomotionDecision dec = PedLocomotionPolicy.EvaluateBypass(loco);
                if (dec.SnapPositionToSync) p.PositionNoOffset = syncPos;
                if (dec.OverrideVelocity) p.Velocity = new Vector3(dec.TargetVelocity.X, dec.TargetVelocity.Y, dec.TargetVelocity.Z);
            }

            float horizVel = (float)Math.Sqrt((double)syncVel.X * syncVel.X + (double)syncVel.Y * syncVel.Y);
            bool moving = horizVel >= 0.35f;
            Vec3F moveDir = moving ? new Vec3F(syncVel.X / horizVel, syncVel.Y / horizVel, 0f) : default(Vec3F);

            bool hadTrack = _activeByPedId.TryGetValue(sp.ID, out ActiveAimTrack tr) && tr != null;
            double elapsedMs = hadTrack ? (now - tr.IssuedAt).TotalMilliseconds : 9999.0;
            Vec3F lastAim = hadTrack ? new Vec3F(tr.LastAimPos.X, tr.LastAimPos.Y, tr.LastAimPos.Z) : default(Vec3F);
            Vec3F newAim = new Vec3F(aimPos.X, aimPos.Y, aimPos.Z);

            if (RemoteAimCodec.ShouldReissueAimTask(
                hadTrack, hadTrack && tr.Moving, moving,
                lastAim, newAim, hadTrack ? tr.LastMoveDir : default(Vec3F), moveDir, elapsedMs))
            {
                if (moving)
                {
                    Vector3 basePos = syncPos.LengthSquared() > 1f ? syncPos : p.Position;
                    Vec3F moveTarget = RemoteAimCodec.ComputeAimMoveTarget(
                        new Vec3F(basePos.X, basePos.Y, basePos.Z),
                        new Vec3F(syncVel.X, syncVel.Y, syncVel.Z));
                    Function.Call(Hash.TASK_GO_TO_COORD_WHILE_AIMING_AT_COORD,
                        p.Handle,
                        moveTarget.X, moveTarget.Y, moveTarget.Z,
                        aimPos.X, aimPos.Y, aimPos.Z,
                        1.5f, false, 0.2f, 0.4f, false, 0, false, FiringPatternFullAuto);
                }
                else
                {
                    Function.Call(Hash.TASK_AIM_GUN_AT_COORD,
                        p.Handle, aimPos.X, aimPos.Y, aimPos.Z, 4000, false, false);
                }

                if (!hadTrack)
                {
                    tr = new ActiveAimTrack();
                    _activeByPedId[sp.ID] = tr;
                }
                tr.Moving = moving;
                tr.LastAimPos = aimPos;
                tr.LastMoveDir = moveDir;
                tr.IssuedAt = now;
            }

            return true;
        }

        private void ClearTrack(SyncedPed sp)
        {
            if (sp != null) _activeByPedId.Remove(sp.ID);
        }

        private static bool ReadBoolProp(System.Reflection.PropertyInfo prop, SyncedPed sp)
        {
            if (prop == null) return false;
            try { return (bool)prop.GetValue(sp, null); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemoteAimSync.ReadBool", ex); return false; }
        }

        private static byte ReadByteProp(System.Reflection.PropertyInfo prop, SyncedPed sp)
        {
            if (prop == null) return 0;
            try { return Convert.ToByte(prop.GetValue(sp, null)); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemoteAimSync.ReadByte", ex); return 0; }
        }

        private static Vector3 ReadVector3Prop(System.Reflection.PropertyInfo prop, SyncedPed sp)
        {
            if (prop == null) return Vector3.Zero;
            try { return (Vector3)prop.GetValue(sp, null); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemoteAimSync.ReadVec3", ex); return Vector3.Zero; }
        }
    }
}
