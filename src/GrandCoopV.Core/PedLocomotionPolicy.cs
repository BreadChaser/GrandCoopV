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

    // Pure remote-ped locomotion & cover stabilization policy.
    // Counteracts RAGECOOP's quadratic 5*dist^2 velocity shove, hardcoded 1.0f walk blend ratio
    // during run/sprint, and TASK_STAY_IN_COVER position runaway.
    public static class PedLocomotionPolicy
    {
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

        private static float HorizLength(Vec3F v) => (float)Math.Sqrt((double)v.X * v.X + (double)v.Y * v.Y);
    }
}
