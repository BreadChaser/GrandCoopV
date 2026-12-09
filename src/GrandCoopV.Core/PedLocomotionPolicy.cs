using System;

namespace GrandCoopV.Core
{
    public readonly struct RemotePedLocomotionInput
    {
        public readonly byte SyncSpeed;
        public readonly bool IsAiming;
        public readonly bool IsReloading;
        public readonly bool IsInCover;
        public readonly Vec3F CurrentPos;
        public readonly Vec3F SyncPos;
        public readonly Vec3F CurrentVel;
        public readonly Vec3F SyncVel;

        public RemotePedLocomotionInput(
            byte syncSpeed,
            bool isAiming,
            bool isReloading,
            bool isInCover,
            Vec3F currentPos,
            Vec3F syncPos,
            Vec3F currentVel,
            Vec3F syncVel)
        {
            SyncSpeed = syncSpeed;
            IsAiming = isAiming;
            IsReloading = isReloading;
            IsInCover = isInCover;
            CurrentPos = currentPos;
            SyncPos = syncPos;
            CurrentVel = currentVel;
            SyncVel = syncVel;
        }
    }

    public readonly struct RemotePedLocomotionDecision
    {
        public readonly float DesiredMoveBlendRatio;
        public readonly bool OverrideVelocity;
        public readonly Vec3F TargetVelocity;
        public readonly bool SnapPositionToSync;
        public readonly bool ShouldReinforceRunOrSprintTask;

        public RemotePedLocomotionDecision(
            float desiredMoveBlendRatio,
            bool overrideVelocity,
            Vec3F targetVelocity,
            bool snapPositionToSync,
            bool shouldReinforceRunOrSprintTask)
        {
            DesiredMoveBlendRatio = desiredMoveBlendRatio;
            OverrideVelocity = overrideVelocity;
            TargetVelocity = targetVelocity;
            SnapPositionToSync = snapPositionToSync;
            ShouldReinforceRunOrSprintTask = shouldReinforceRunOrSprintTask;
        }
    }

    // Snapshot of everything that decides whether RAGECOOP's per-tick WalkTo() (ClearAll + restart
    // of the movement task, which replays the sprint-start lunge 20x/s) can safely be skipped.
    public readonly struct RemotePedBypassInput
    {
        public readonly bool IsReady;
        public readonly bool HasMainPed;
        public readonly bool IsDead;
        public readonly bool InVehicle;
        public readonly byte SyncSpeed;
        public readonly bool IsAiming;
        public readonly bool IsReloading;
        public readonly bool IsJumping;
        public readonly bool IsVaulting;
        public readonly bool IsRagdoll;
        public readonly bool IsOnLadder;
        public readonly bool IsParachute;
        public readonly bool IsOnFire;
        public readonly bool IsInCoverSync;
        public readonly bool FullSyncPending;
        public readonly bool StateInSync;

        public RemotePedBypassInput(
            bool isReady, bool hasMainPed, bool isDead, bool inVehicle, byte syncSpeed,
            bool isAiming, bool isReloading, bool isJumping, bool isVaulting, bool isRagdoll,
            bool isOnLadder, bool isParachute, bool isOnFire, bool isInCoverSync,
            bool fullSyncPending, bool stateInSync)
        {
            IsReady = isReady;
            HasMainPed = hasMainPed;
            IsDead = isDead;
            InVehicle = inVehicle;
            SyncSpeed = syncSpeed;
            IsAiming = isAiming;
            IsReloading = isReloading;
            IsJumping = isJumping;
            IsVaulting = isVaulting;
            IsRagdoll = isRagdoll;
            IsOnLadder = isOnLadder;
            IsParachute = isParachute;
            IsOnFire = isOnFire;
            IsInCoverSync = isInCoverSync;
            FullSyncPending = fullSyncPending;
            StateInSync = stateInSync;
        }
    }

    // Pure remote-ped locomotion & cover stabilization policy.
    // Counteracts RAGECOOP's quadratic 5*dist^2 velocity shove, hardcoded 1.0f walk blend ratio
    // during run/sprint, and TASK_STAY_IN_COVER position runaway.
    public static class PedLocomotionPolicy
    {
        // How many RAGECOOP ticks its Update() stays paused while we drive plain on-foot movement ourselves.
        public const ulong BypassPauseTicks = 6;

        // True for plain on-foot idle/walk/run/sprint when model, weapon and clothes are already in sync.
        // Heartbeat full-sync packets that changed nothing stay in bypass; any real mismatch or special state
        // hands the ped back to RAGECOOP untouched.
        public static bool CanBypassWalkTo(RemotePedBypassInput i)
        {
            if (!i.IsReady || !i.HasMainPed || i.IsDead || i.InVehicle) return false;
            if (i.SyncSpeed > 3) return false;
            if (i.IsAiming || i.IsReloading || i.IsJumping || i.IsVaulting) return false;
            if (i.IsRagdoll || i.IsOnLadder || i.IsParachute || i.IsOnFire || i.IsInCoverSync) return false;
            return i.StateInSync;
        }

        // Next value for SyncedEntity.LastUpdated. While bypassing, keep RAGECOOP's Update() paused.
        // When handing back after an earlier pause, drop LastUpdated to the last full sync so the next
        // RAGECOOP Update both runs and processes the pending full-sync (weapon / clothes / health) block.
        public static ulong ComputeLastUpdated(bool bypass, ulong ticked, ulong lastUpdated, ulong lastFullSynced)
        {
            if (bypass) return ticked + BypassPauseTicks;
            if (lastUpdated > ticked) return Math.Min(lastUpdated, lastFullSynced);
            return lastUpdated;
        }

        // RAGECOOP-compatible wrap-around heading lerp (t = 0.5 by default).
        public static float LerpHeading(float current, float target, float t = 0.5f)
        {
            float diff = target - current;
            while (diff > 180f) diff -= 360f;
            while (diff < -180f) diff += 360f;
            float result = current + diff * t;
            while (result >= 360f) result -= 360f;
            while (result < 0f) result += 360f;
            return result;
        }

        // Re-issue the go-to task only when the ped is not already in the gait, the target moved on
        // meaningfully, or the ped has almost reached the previous target.
        public static bool ShouldReissueMoveTask(
            bool alreadyInGait, bool gaitChanged, bool hasLastTarget, Vec3F lastTarget, Vec3F newTarget, Vec3F currentPos)
        {
            if (!hasLastTarget || gaitChanged || !alreadyInGait) return true;
            if (Horiz(newTarget, lastTarget) > 2.5f) return true;
            return Horiz(currentPos, lastTarget) < 1.0f;
        }

        // Bypass-mode motion: Evaluate() plus a gentle clamped catch-up (never RAGECOOP's 5*dist^2 shove)
        // and a hard snap when the ped is far from the synced position.
        public static RemotePedLocomotionDecision EvaluateBypass(RemotePedLocomotionInput input)
        {
            RemotePedLocomotionDecision d = Evaluate(input);
            float dx = input.SyncPos.X - input.CurrentPos.X;
            float dy = input.SyncPos.Y - input.CurrentPos.Y;
            float absDz = Math.Abs(input.SyncPos.Z - input.CurrentPos.Z);
            float horiz = (float)Math.Sqrt((double)dx * dx + (double)dy * dy);

            if ((horiz >= 8.0f && horiz < 80.0f) || (absDz >= 2.8f && absDz < 60.0f))
            {
                Vec3F snapVel = (absDz >= 2.8f && input.SyncSpeed == 0 && input.SyncVel.Z < -8.0f)
                    ? new Vec3F(input.SyncVel.X, input.SyncVel.Y, 0f)
                    : input.SyncVel;
                return new RemotePedLocomotionDecision(d.DesiredMoveBlendRatio, true, snapVel, true, false);
            }
            if (d.OverrideVelocity || input.SyncSpeed == 0 || horiz < 0.9f) return d;

            float allowed = GetAllowedMaxHorizontalSpeed(input.SyncSpeed, HorizLength(input.SyncVel), false);
            Vec3F catchup = BuildLinearVelocity(input.SyncVel, dx, dy, input.SyncVel.Z, 2.2f, allowed);
            return new RemotePedLocomotionDecision(d.DesiredMoveBlendRatio, true, catchup, false, false);
        }

        public readonly struct RagdollSyncDecision
        {
            public readonly bool CanRagdoll;
            public readonly bool ReleaseBypass;
            public readonly bool HoldBypass;
            public readonly bool ClearResurrectedRagdoll;
            public readonly bool ClearTasksBeforeRagdoll;
            public readonly bool TriggerRagdoll;
            public readonly bool ApplyLaunchVelocity;
            public readonly Vec3F LaunchVelocity;
            public readonly bool CancelLocalRagdoll;
            public readonly bool SkipNormalLocomotion;

            public RagdollSyncDecision(
                bool canRagdoll, bool releaseBypass, bool holdBypass, bool clearResurrectedRagdoll,
                bool clearTasksBeforeRagdoll, bool triggerRagdoll, bool applyLaunchVelocity,
                Vec3F launchVelocity, bool cancelLocalRagdoll, bool skipNormalLocomotion)
            {
                CanRagdoll = canRagdoll;
                ReleaseBypass = releaseBypass;
                HoldBypass = holdBypass;
                ClearResurrectedRagdoll = clearResurrectedRagdoll;
                ClearTasksBeforeRagdoll = clearTasksBeforeRagdoll;
                TriggerRagdoll = triggerRagdoll;
                ApplyLaunchVelocity = applyLaunchVelocity;
                LaunchVelocity = launchVelocity;
                CancelLocalRagdoll = cancelLocalRagdoll;
                SkipNormalLocomotion = skipNormalLocomotion;
            }
        }

        public const float MaxRagdollLaunchSpeed = 35.0f;

        // Coordinates remote ragdoll entry, initial launch velocity, NaturalMotion gravity, and death/respawn recovery.
        // Holding WalkTo bypass while ragdolling or dead prevents RAGECOOP's SmoothTransition() from applying
        // upward 5*(Position.Z - ped.Z) velocity that levitates corpses and tumbling peds upside-down in mid-air.
        public static RagdollSyncDecision EvaluateRagdollSync(
            bool isDead,
            bool inVehicle,
            bool syncRagdoll,
            bool localIsRagdoll,
            bool localIsGettingUp,
            bool wasSyncRagdoll,
            Vec3F syncVel,
            int syncHealth = 200,
            bool wasDead = false)
        {
            if (inVehicle)
            {
                return new RagdollSyncDecision(isDead, true, false, false, false, false, false, default(Vec3F), false, true);
            }

            if (isDead)
            {
                // Keep RAGECOOP paused while dead so SmoothTransition() does not levitate the corpse.
                // Release bypass the moment synced health rises above 0 so RAGECOOP runs MainPed.Resurrect().
                bool respawnReady = syncHealth > 0;
                return new RagdollSyncDecision(true, respawnReady, !respawnReady, false, false, false, false, default(Vec3F), false, true);
            }

            if (wasDead)
            {
                // Ped just resurrected from dead -> alive: clear leftover dead-ragdoll posture immediately.
                return new RagdollSyncDecision(false, true, false, true, false, false, false, default(Vec3F), true, true);
            }

            if (syncHealth <= 0)
            {
                // Peer died on remote client but local ped is still alive: let RAGECOOP run MainPed.Kill().
                return new RagdollSyncDecision(true, true, false, false, false, false, false, default(Vec3F), false, true);
            }

            if (syncRagdoll)
            {
                bool trigger = !localIsRagdoll;
                bool entering = trigger && !wasSyncRagdoll;
                float speed = (float)Math.Sqrt(
                    (double)syncVel.X * syncVel.X +
                    (double)syncVel.Y * syncVel.Y +
                    (double)syncVel.Z * syncVel.Z);
                bool applyLaunch = entering && speed >= 1.2f;
                Vec3F launch = default(Vec3F);
                if (applyLaunch)
                {
                    if (speed > MaxRagdollLaunchSpeed)
                    {
                        float s = MaxRagdollLaunchSpeed / speed;
                        launch = new Vec3F(syncVel.X * s, syncVel.Y * s, syncVel.Z * s);
                    }
                    else
                    {
                        launch = syncVel;
                    }
                }
                return new RagdollSyncDecision(true, false, true, false, entering, trigger, applyLaunch, launch, false, true);
            }

            bool canRagdoll = localIsGettingUp;
            bool releaseBypass = localIsGettingUp;
            bool cancelLocal = localIsRagdoll;
            return new RagdollSyncDecision(canRagdoll, releaseBypass, false, false, false, false, false, default(Vec3F), cancelLocal, localIsGettingUp);
        }

        private static float Horiz(Vec3F a, Vec3F b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        public static RemotePedLocomotionDecision Evaluate(RemotePedLocomotionInput input)
        {
            float dx = input.SyncPos.X - input.CurrentPos.X;
            float dy = input.SyncPos.Y - input.CurrentPos.Y;
            float dz = input.SyncPos.Z - input.CurrentPos.Z;
            float dist = (float)Math.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz);

            // 1. Cover lock: never allow AI TASK_STAY_IN_COVER to drag ped away from synced cover spot
            if (input.IsInCover && !input.IsAiming)
            {
                bool snap = dist > 0.35f && dist < 25.0f;
                return new RemotePedLocomotionDecision(
                    desiredMoveBlendRatio: 0f,
                    overrideVelocity: true,
                    targetVelocity: Vec3F.Zero,
                    snapPositionToSync: snap,
                    shouldReinforceRunOrSprintTask: false);
            }

            float syncHoriz = HorizLength(input.SyncVel);
            float curHoriz = HorizLength(input.CurrentVel);
            float blend = ComputeMoveBlendRatio(input.SyncSpeed, syncHoriz, input.IsAiming);
            bool reinforceTask = !input.IsAiming && !input.IsReloading && blend >= 1.8f;

            // 2. Stationary idle: eliminate residual foot-sliding when already on target
            if (input.SyncSpeed == 0 && syncHoriz < 0.2f && !input.IsAiming)
            {
                if (dist < 0.55f)
                {
                    bool stopDrift = curHoriz > 0.12f || Math.Abs(input.CurrentVel.Z) > 0.35f;
                    return new RemotePedLocomotionDecision(0f, stopDrift, Vec3F.Zero, false, false);
                }
                if (dist < 8.0f)
                {
                    Vec3F catchup = BuildLinearVelocity(Vec3F.Zero, dx, dy, 0f, maxCorrHoriz: 2.8f, maxTotalHoriz: 3.2f);
                    return new RemotePedLocomotionDecision(1.0f, curHoriz > 3.2f || Math.Abs(input.CurrentVel.Z) > 2.5f, catchup, false, false);
                }
            }

            // 3. Gait-proportional linear velocity cap (stops RAGECOOP's 5*dist^2 quadratic ice-skate)
            if (Math.Abs(input.SyncVel.Z) < 3.5f && dist < 8.0f)
            {
                float allowedMaxHoriz = GetAllowedMaxHorizontalSpeed(input.SyncSpeed, syncHoriz, input.IsAiming);
                if (curHoriz > allowedMaxHoriz || Math.Abs(input.CurrentVel.Z) > 3.0f)
                {
                    float maxCorr = input.IsAiming ? 2.2f : (input.SyncSpeed <= 1 ? 2.0f : 3.2f);
                    Vec3F damped = BuildLinearVelocity(input.SyncVel, dx, dy, input.SyncVel.Z, maxCorr, allowedMaxHoriz);
                    return new RemotePedLocomotionDecision(blend, true, damped, false, reinforceTask);
                }
            }

            return new RemotePedLocomotionDecision(blend, false, input.CurrentVel, false, reinforceTask);
        }

        public static float ComputeMoveBlendRatio(byte syncSpeed, float syncHorizSpeed, bool isAiming)
        {
            if (isAiming)
                return syncHorizSpeed > 0.25f ? 1.0f : 0f;

            if (syncSpeed == 3) return 3.0f;
            if (syncSpeed == 2) return 2.0f;
            if (syncSpeed == 1) return 1.0f;

            if (syncHorizSpeed >= 5.2f) return 3.0f;
            if (syncHorizSpeed >= 2.8f) return 2.0f;
            if (syncHorizSpeed >= 0.5f) return 1.0f;
            return 0f;
        }

        private static float GetAllowedMaxHorizontalSpeed(byte syncSpeed, float syncHoriz, bool isAiming)
        {
            if (isAiming) return Math.Max(syncHoriz + 1.4f, 3.0f);
            if (syncSpeed == 1) return Math.Max(syncHoriz + 1.2f, 2.8f);
            if (syncSpeed == 2) return Math.Max(syncHoriz + 1.6f, 5.2f);
            if (syncSpeed >= 3) return Math.Max(syncHoriz + 2.0f, 8.0f);
            return Math.Max(syncHoriz + 1.5f, 3.2f);
        }

        private static Vec3F BuildLinearVelocity(
            Vec3F syncVel, float dx, float dy, float syncZ, float maxCorrHoriz, float maxTotalHoriz)
        {
            float cx = dx * 2.0f;
            float cy = dy * 2.0f;
            float cLen = (float)Math.Sqrt((double)cx * cx + (double)cy * cy);
            if (cLen > maxCorrHoriz && cLen > 0.001f)
            {
                float s = maxCorrHoriz / cLen;
                cx *= s;
                cy *= s;
            }

            float vx = syncVel.X + cx;
            float vy = syncVel.Y + cy;
            float vLen = (float)Math.Sqrt((double)vx * vx + (double)vy * vy);
            if (vLen > maxTotalHoriz && vLen > 0.001f)
            {
                float s = maxTotalHoriz / vLen;
                vx *= s;
                vy *= s;
            }

            float vz = Math.Max(-2.0f, Math.Min(2.0f, syncZ));
            return new Vec3F(vx, vy, vz);
        }

        public const float RemoteAttachedPedShieldRadius = 6.5f;

        /// <summary>
        /// Decides whether Partner should shield a Host-synced non-player ped against local vehicle
        /// collision / fall / ragdoll damage. RAGECOOP does not sync ATTACH_ENTITY_TO_ENTITY, so
        /// mission peds attached to Host's vehicle (Chop in Predator, Josef &amp; detained suspects in
        /// Civil Border Patrol truck bed, etc.) appear unattached on Partner and get slammed by Host's
        /// moving vehicle until they hit 0 HP and sync death back to Host.
        /// </summary>
        public static bool ShouldShieldRemoteAttachedPedOnPartner(
            bool isHost,
            bool isPlayerPed,
            bool pedInVehicle,
            bool isProtectedAlly,
            float distToHostVehicle)
        {
            if (isHost || isPlayerPed || pedInVehicle) return false;
            if (isProtectedAlly) return true;
            return !float.IsNaN(distToHostVehicle) && !float.IsInfinity(distToHostVehicle) &&
                   distToHostVehicle >= 0f && distToHostVehicle <= RemoteAttachedPedShieldRadius;
        }

        public const double PostCutsceneWeaponSweepGraceSeconds = 2.0;

        /// <summary>
        /// Never sweep world weapon props while a cutscene is active/playing or right after it ends,
        /// because GTA V cutscenes animate character guns as standalone Prop entities that are not
        /// attached via CurrentWeaponObject and would otherwise be deleted out of actors' hands.
        /// </summary>
        public static bool ShouldSweepOrphanedWorldWeaponProps(
            bool isCutsceneActive,
            bool isCutscenePlaying,
            double secondsSinceCutsceneEnded)
        {
            if (isCutsceneActive || isCutscenePlaying) return false;
            return secondsSinceCutsceneEnded >= PostCutsceneWeaponSweepGraceSeconds;
        }

        public static bool IsProtectedWeaponPropScript(string scriptName)
        {
            if (string.IsNullOrEmpty(scriptName)) return false;
            return scriptName.IndexOf("shop", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   scriptName.IndexOf("gunclub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   scriptName.IndexOf("ammu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   scriptName.IndexOf("family_scene", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   scriptName.IndexOf("mission_triggerer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   scriptName.IndexOf("cutscene", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Decides whether a remote player ped that is still locally seated on a motorcycle/bicycle
        /// (after being knocked off on their own screen) must be ejected and moved to their
        /// authoritative network position. Strictly limited to bikes/bicycles so fast-moving enclosed
        /// cars can never eject a lagging passenger into the car's hitbox and launch the vehicle.
        /// </summary>
        public static bool ShouldForceEjectRemotePlayerFromVehicle(
            bool localInVehicle,
            bool isBikeOrBicycle,
            bool bikeSeatLockActive,
            bool explicitBikeDismounted,
            bool syncRagdoll,
            byte syncSpeed,
            bool syncHasCurrentVehicle,
            float distFromVehicleToSyncPos,
            float vehicleSpeedMps)
        {
            if (!localInVehicle || !isBikeOrBicycle || bikeSeatLockActive) return false;
            if (explicitBikeDismounted || syncRagdoll) return true;

            float safeSpeed = (!float.IsNaN(vehicleSpeedMps) && vehicleSpeedMps > 0f) ? vehicleSpeedMps : 0f;
            bool validDist = !float.IsNaN(distFromVehicleToSyncPos) && !float.IsInfinity(distFromVehicleToSyncPos) && distFromVehicleToSyncPos >= 0f;
            if (!validDist) return false;

            // Peer network state already says on-foot (no CurrentVehicle and speed 0..3): eject once clearly separated.
            if (!syncHasCurrentVehicle && syncSpeed < 4)
            {
                float onFootThreshold = Math.Max(10.0f, safeSpeed * 0.65f);
                return distFromVehicleToSyncPos > onFootThreshold;
            }

            // Even if CurrentVehicle/Speed reflection fields are stale (from an earlier bike seat lock),
            // a real bike passenger can never be 45m+ behind the bike.
            float hardSeparationThreshold = Math.Max(45.0f, safeSpeed * 1.6f);
            return distFromVehicleToSyncPos > hardSeparationThreshold;
        }

        private static float HorizLength(Vec3F v) => (float)Math.Sqrt((double)v.X * v.X + (double)v.Y * v.Y);
    }
}
