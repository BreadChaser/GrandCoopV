using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using RageCoop.Client;

namespace GrandCoopV.Client
{
    // Per-frame remote ped locomotion, in-vehicle animation, door-close, and PvP/group stabilizer.
    // Runs immediately after RAGECOOP's EntityPool.DoSync().
    internal static class RemotePedAnimStabilizer
    {
        private static readonly Dictionary<int, int> LastVehHandleByOwner = new Dictionary<int, int>();

        // Key story teammates whose AI must NEVER shoot Co-op Partners (Prologue Brad/Trevor/Michael, Lamar, Ron, etc.)
        public static readonly HashSet<int> ProtectedStoryAllyModels = BuildHashSet(new string[]
        {
            "player_zero", "player_one", "player_two",
            "ig_michael", "ig_franklin", "ig_trevor",
            "ig_brad", "cs_brad", "csb_prolsec", "ig_prolsec_02",
            "ig_lamardavis", "ig_nervousron", "ig_wade", "ig_lestercrest", "ig_chef", "ig_floyd",
            "ig_davenorton", "ig_stretch", "ig_jimmy", "ig_amandatownley", "ig_tracey",
            "ig_packie", "ig_gustavo", "ig_talina", "ig_karim", "ig_norm", "ig_eddie", "ig_paige", "ig_rickie", "ig_daryl", "ig_hugh", "ig_karl"
        });

        // Shopkeeper / service NPC model hashes that Clean World MUST NEVER delete on Partners
        public static readonly HashSet<int> ProtectedShopClerkModels = BuildHashSet(new string[]
        {
            "s_m_y_ammucity_01", "s_m_m_ammucountry", "s_m_m_autoshop_01", "s_m_m_autoshop_02",
            "s_m_m_hairdress_01", "s_f_m_fembarber", "u_m_y_tattoo_01",
            "s_f_y_shop_low", "s_f_y_shop_mid", "s_f_y_shop_high", "s_f_m_shop_high",
            "mp_m_shopkeep_01", "s_m_y_barman_01", "s_f_y_bartender_01",
            "s_m_m_bouncer_01", "s_f_y_stripper_01", "s_f_y_stripper_02",
            "csb_stripper_01", "csb_stripper_02", "mp_f_stripperlite",
            "s_f_y_sweatshop_01", "s_f_m_sweatshop_01", "s_m_m_cntrybar_01",
            "s_m_y_xmech_01", "s_m_y_xmech_02", "ig_benny", "mp_m_weapexp_01", "s_m_y_shop_mask"
        });

        private static HashSet<int> BuildHashSet(string[] names)
        {
            var set = new HashSet<int>();
            for (int i = 0; i < names.Length; i++) set.Add(unchecked((int)WeaponAttachmentCatalog.ComputeJoaat(names[i])));
            return set;
        }

        public static void ClearCaches()
        {
            LastVehHandleByOwner.Clear();
        }

        // Enforces per-frame COOP_BUDDY group membership and friendly-fire flags so:
        // 1) Prologue/story allies never have a 200-500ms window to target a newly spawned SYNCPED partner, and
        // 2) Remote player bullets relayed by RAGECOOP World.ShootBullet(..., owner: p) can actually damage local player.
        public static void EnsureRemotePlayerGroupAndPvp(Ped p, RelationshipGroup buddyGroup)
        {
            if (p == null || !p.Exists()) return;
            int buddyHash = buddyGroup.Hash;
            if (p.RelationshipGroup.Hash != buddyHash)
            {
                p.RelationshipGroup = buddyGroup;
                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, p.Handle, buddyHash);
                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_DEFAULT_HASH, p.Handle, buddyHash);
            }
            Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, p.Handle, true, false);
            Function.Call(Hash.SET_PED_CAN_BE_TARGETTED, p.Handle, true);
            Function.Call(Hash.SET_PED_CAN_BE_TARGETTED_BY_PLAYER, p.Handle, Game.Player.Handle, true);
        }

        public static void ApplyInVehicleAndTransitions(SyncedPed sp, Ped p, int ownerId)
        {
            if (sp == null || p == null || !p.Exists() || p.IsDead) return;

            byte syncSpeed = ReadByteProp(RageCoopBridge.SpSpeedProp, sp);
            bool syncAiming = ReadBoolProp(RageCoopBridge.SpIsAimingProp, sp);
            Ped me = Game.Player.Character;
            Vehicle myCurVeh = (me != null && me.Exists() && me.IsInVehicle()) ? me.CurrentVehicle : null;
            int myCurVehHandle = (myCurVeh != null && myCurVeh.Exists()) ? myCurVeh.Handle : 0;

            if (p.IsInVehicle())
            {
                Vehicle curVeh = p.CurrentVehicle;
                if (ownerId != 0 && curVeh != null && curVeh.Exists())
                {
                    LastVehHandleByOwner[ownerId] = curVeh.Handle;
                }

                // Prevent seated remote peds from flying through windscreens or getting knocked sideways off seats/bikes
                Function.Call(Hash.SET_PED_CONFIG_FLAG, p.Handle, 32, false); // CPED_CONFIG_FLAG_WillFlyThruWindscreen
                Function.Call(Hash.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE, p.Handle, 1);

                // Stop zero-AimCoords drive-by spine twist (aiming toward world origin (0,0,0))
                if (syncAiming && RageCoopBridge.SpAimCoordsProp != null)
                {
                    Vector3 aim = ReadVector3Prop(RageCoopBridge.SpAimCoordsProp, sp);
                    if (aim.LengthSquared() < 1.0f && Function.Call<bool>(Hash.IS_PED_DOING_DRIVEBY, p.Handle))
                    {
                        p.Task.ClearSecondary();
                        Function.Call(Hash.CLEAR_PED_SECONDARY_TASK, p.Handle);
                    }
                }
                return;
            }

            // Prevent RAGECOOP's EnterVehicleFlags.JackAnyone (Speed == 5) from ripping the local player out of their own seat
            if (syncSpeed == 5 && myCurVehHandle != 0 && me != null && me.Exists())
            {
                Vehicle entering = p.VehicleTryingToEnter;
                int tryingSeat = Function.Call<int>(Hash.GET_SEAT_PED_IS_TRYING_TO_ENTER, p.Handle);
                if (entering != null && entering.Exists() && entering.Handle == myCurVehHandle && tryingSeat == (int)me.SeatIndex)
                {
                    p.Task.ClearAll();
                }
            }

            // Smoothly close car doors left flung open when RAGECOOP's Speed 6 -> 0 WarpOut snapped the ped outside
            if (ownerId != 0 && syncSpeed < 4 && LastVehHandleByOwner.TryGetValue(ownerId, out int lastVehHandle))
            {
                LastVehHandleByOwner.Remove(ownerId);
                if (lastVehHandle != 0 && lastVehHandle != myCurVehHandle && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, lastVehHandle))
                {
                    for (int d = 0; d < 4; d++)
                    {
                        float angle = Function.Call<float>(Hash.GET_VEHICLE_DOOR_ANGLE_RATIO, lastVehHandle, d);
                        bool damaged = Function.Call<bool>(Hash.IS_VEHICLE_DOOR_DAMAGED, lastVehHandle, d);
                        if (angle > 0.15f && !damaged)
                        {
                            Function.Call(Hash.SET_VEHICLE_DOOR_SHUT, lastVehHandle, d, false);
                        }
                    }
                }
            }
        }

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

        private static Vector3 ReadVector3Prop(System.Reflection.PropertyInfo prop, object obj)
        {
            if (prop == null) return Vector3.Zero;
            try { return (Vector3)prop.GetValue(obj, null); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.ReadVector3Prop", ex); return Vector3.Zero; }
        }
    }
}
