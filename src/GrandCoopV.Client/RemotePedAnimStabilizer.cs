using System;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using RageCoop.Client;

namespace GrandCoopV.Client
{
    // Per-frame remote ped locomotion and cover-position stabilizer.
    // Runs immediately after RAGECOOP's EntityPool.DoSync() to fix Run/Sprint move blend ratios,
    // counteract quadratic 5*dist^2 velocity ice-skating, and stop TASK_STAY_IN_COVER runaway drift.
    internal static class RemotePedAnimStabilizer
    {
        public static void ApplyOnFoot(
            SyncedPed sp,
            Ped p,
            bool explicitCoverActive,
            bool explicitCoverAiming,
            float explicitCoverHeading,
            bool activeMelee)
        {
            if (sp == null || p == null || !p.Exists() || p.IsDead || p.IsInVehicle())
                return;
            if (RageCoopBridge.SvPosProp == null || RageCoopBridge.SvVelProp == null)
                return;

            Vector3 syncPos = (Vector3)RageCoopBridge.SvPosProp.GetValue(sp, null);
            if (syncPos.LengthSquared() <= 1f) return;

            Vector3 syncVel = (Vector3)RageCoopBridge.SvVelProp.GetValue(sp, null);
            byte syncSpeed = ReadByteProp(RageCoopBridge.SpSpeedProp, sp);
            bool syncAiming = ReadBoolProp(RageCoopBridge.SpIsAimingProp, sp);
            bool syncReloading = ReadBoolProp(RageCoopBridge.SpIsReloadingProp, sp);
            bool syncInCover = ReadBoolProp(RageCoopBridge.SpIsInCoverProp, sp);
            float syncHeading = ReadFloatProp(RageCoopBridge.SpHeadingProp, sp, p.Heading);

            bool inCover = explicitCoverActive || syncInCover;
            bool aiming = syncAiming || (explicitCoverActive && explicitCoverAiming);

            Vector3 curPos = p.Position;
            Vector3 curVel = p.Velocity;

            RemotePedLocomotionDecision decision = PedLocomotionPolicy.Evaluate(
                new RemotePedLocomotionInput(
                    syncSpeed: syncSpeed,
                    isAiming: aiming,
                    isReloading: syncReloading,
                    isInCover: inCover,
                    currentPos: new Vec3F(curPos.X, curPos.Y, curPos.Z),
                    syncPos: new Vec3F(syncPos.X, syncPos.Y, syncPos.Z),
                    currentVel: new Vec3F(curVel.X, curVel.Y, curVel.Z),
                    syncVel: new Vec3F(syncVel.X, syncVel.Y, syncVel.Z)));

            if (decision.SnapPositionToSync)
            {
                // Clear RAGECOOP's runaway TASK_STAY_IN_COVER before anchoring back to the real cover spot
                if (inCover && !aiming)
                {
                    p.Task.ClearAllImmediately();
                }
                p.PositionNoOffset = syncPos;
            }

            if (inCover && !aiming)
            {
                p.Velocity = Vector3.Zero;
                p.Heading = explicitCoverActive ? explicitCoverHeading : syncHeading;
                return;
            }

            if (decision.OverrideVelocity)
            {
                p.Velocity = new Vector3(
                    decision.TargetVelocity.X,
                    decision.TargetVelocity.Y,
                    decision.TargetVelocity.Z);
            }

            if (activeMelee || aiming || syncReloading)
                return;

            if (decision.ShouldReinforceRunOrSprintTask)
            {
                float blend = decision.DesiredMoveBlendRatio;
                bool needTask = (blend >= 2.5f && !p.IsSprinting) ||
                                (blend >= 1.8f && !p.IsRunning && !p.IsSprinting);
                if (needTask)
                {
                    Vector3 target = syncPos + syncVel;
                    Function.Call(Hash.TASK_GO_STRAIGHT_TO_COORD,
                        p.Handle, target.X, target.Y, target.Z, blend, -1, syncHeading, 0.0f);
                }
                Function.Call(Hash.SET_PED_DESIRED_MOVE_BLEND_RATIO, p.Handle, blend);
            }
            else if (decision.DesiredMoveBlendRatio > 0.1f)
            {
                Function.Call(Hash.SET_PED_DESIRED_MOVE_BLEND_RATIO, p.Handle, decision.DesiredMoveBlendRatio);
            }
        }

        private static byte ReadByteProp(System.Reflection.PropertyInfo prop, object obj)
        {
            if (prop == null) return 0;
            try { return Convert.ToByte(prop.GetValue(obj, null)); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.ReadByteProp", ex); return 0; }
        }

        private static bool ReadBoolProp(System.Reflection.PropertyInfo prop, object obj)
        {
            if (prop == null) return false;
            try { return (bool)prop.GetValue(obj, null); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.ReadBoolProp", ex); return false; }
        }

        private static float ReadFloatProp(System.Reflection.PropertyInfo prop, object obj, float fallback)
        {
            if (prop == null) return fallback;
            try { return Convert.ToSingle(prop.GetValue(obj, null)); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.ReadFloatProp", ex); return fallback; }
        }
    }
}
