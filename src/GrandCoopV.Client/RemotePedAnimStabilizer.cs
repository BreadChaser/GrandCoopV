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
            "ig_lamardavis", "ig_nervousron", "cs_nervousron", "ig_patricia", "cs_patricia",
            "ig_wade", "cs_wade", "ig_lestercrest", "cs_lestercrest", "ig_chef", "ig_floyd", "cs_floyd", "a_c_chop",
            "ig_davenorton", "cs_davenorton", "ig_stevehains", "cs_stevehains", "ig_andreas", "cs_andreas",
            "cs_lamardavis", "ig_michelle", "ig_karen_daniels",
            "ig_stretch", "ig_jimmy", "ig_jimmydisanto", "ig_amandatownley", "ig_tracey", "ig_denise", "ig_tanisha",
            "ig_packie", "ig_gustavo", "ig_talina", "ig_karim", "ig_norm", "ig_eddie", "ig_paige", "ig_rickie", "ig_daryl", "ig_hugh", "ig_karl"
        });

        private static readonly HashSet<int> PlayableProtagonistModels = BuildHashSet(new string[]
        {
            "player_zero", "player_one", "player_two",
            "ig_michael", "ig_franklin", "ig_trevor"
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

        public static string ResolveDefaultTeleportPeerName(Dictionary<int, RageCoop.Client.Player> players, int localPlayerId, bool isHost, int hostPlayerId)
        {
            if (players == null) return null;
            int targetId = !isHost ? hostPlayerId : 0;
            if (targetId != 0 && targetId != localPlayerId && players.TryGetValue(targetId, out RageCoop.Client.Player target) && target != null)
                return target.Username;
            foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
            {
                if (kv.Key != localPlayerId && kv.Value != null && !string.IsNullOrEmpty(kv.Value.Username))
                    return kv.Value.Username;
            }
            return null;
        }

        public static void ClearCaches()
        {
            LastVehHandleByOwner.Clear();
            GaitByPedId.Clear();
            WasSyncRagdollByPedId.Clear();
            WasDeadByPedId.Clear();
        }

        // Restores visibility/alpha on any remote player ped left hidden after a cutscene or mission transition.
        public static void EnsureRemotePlayerVisible(Ped p, bool inCutscene)
        {
            if (inCutscene || p == null || !p.Exists()) return;
            if (!p.IsVisible || Function.Call<int>(Hash.GET_ENTITY_ALPHA, p.Handle) < 250)
            {
                Function.Call(Hash.RESET_ENTITY_ALPHA, p.Handle);
                Function.Call(Hash.SET_ENTITY_VISIBLE, p.Handle, true, false);
                p.IsVisible = true;
            }
        }

        public static void PruneHostRemoteStoryAllyClones(
            List<SyncedPed> snapshot,
            Dictionary<int, RageCoop.Client.Player> players,
            Func<int, Ped> getRemotePlayerPed)
        {
            if (snapshot == null || snapshot.Count == 0) return;
            HashSet<int> playerHandles = CollectRemotePlayerHandles(players, getRemotePlayerPed);
            for (int i = 0; i < snapshot.Count; i++)
            {
                SyncedPed sp = snapshot[i];
                if (sp == null || sp.IsLocal) continue;
                Ped p = sp.MainPed;
                if (p == null || !p.Exists() || playerHandles.Contains(p.Handle)) continue;
                int modelHash = p.Model.Hash;
                if (!ProtectedStoryAllyModels.Contains(modelHash) || PlayableProtagonistModels.Contains(modelHash))
                    continue;
                try
                {
                    if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle))
                        Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, p.Handle, true, true);
                    p.Delete();
                }
                catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.PruneHostRemoteStoryAllyClones", ex); }
            }
        }

        // Gives friendly mission NPCs (escorts, squadmates, detained suspects, safehouse allies)
        // a 1000 HP buffer + collision/fire/explosion protection so stray physics or co-op chaos
        // never triggers an unexpected mission fail state.
        public static void BoostHostMissionCriticalAlly(Ped p, Ped hostPed, bool isMissionActive, bool inSquad, int pGrp, int hostGrp, int relMe)
        {
            if (p == null || !p.Exists() || p.IsDead || relMe >= 4) return;
            int modelHash = p.Model.Hash;
            bool isProtectedAlly = ProtectedStoryAllyModels.Contains(modelHash) && !PlayableProtagonistModels.Contains(modelHash);
            bool isMissionEntity = isMissionActive && Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle);
            bool friendlyToHost = inSquad || pGrp == hostGrp || (relMe >= 0 && relMe <= 2);
            bool ridingWithHost = isMissionEntity && (
                Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, p.Handle) ||
                (hostPed != null && hostPed.Exists() && hostPed.IsInVehicle() && p.IsInVehicle() && p.CurrentVehicle == hostPed.CurrentVehicle));

            if (!isProtectedAlly && !(isMissionEntity && (friendlyToHost || ridingWithHost)))
                return;

            try
            {
                Function.Call(Hash.SET_ENTITY_PROOFS, p.Handle, false, true, true, true, false, false, false, false);
                if (p.MaxHealth < 1000)
                {
                    p.MaxHealth = 1000;
                    p.Health = 1000;
                }
                else if (isProtectedAlly && p.Health > 0 && p.Health < 700)
                {
                    p.Health = 1000;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.BoostHostMissionCriticalAlly", ex); }
        }

        private static HashSet<int> CollectRemotePlayerHandles(
            Dictionary<int, RageCoop.Client.Player> players,
            Func<int, Ped> getRemotePlayerPed)
        {
            HashSet<int> playerHandles = new HashSet<int>();
            try
            {
                if (players != null && getRemotePlayerPed != null)
                {
                    foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                    {
                        Ped rp = getRemotePlayerPed(kv.Key);
                        if (rp != null && rp.Exists()) playerHandles.Add(rp.Handle);
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.CollectRemotePlayerHandles", ex); }
            return playerHandles;
        }

        public static void ShieldPartnerAttachedPeds(
            List<SyncedPed> snapshot,
            Dictionary<int, RageCoop.Client.Player> players,
            Func<Ped> getHostRemotePed,
            Func<int, Ped> getRemotePlayerPed,
            Ped localPlayer)
        {
            if (snapshot == null || snapshot.Count == 0) return;
            Vehicle hostVeh = null;
            try
            {
                Ped hp = getHostRemotePed != null ? getHostRemotePed() : null;
                if (hp != null && hp.Exists() && hp.IsInVehicle() && hp.CurrentVehicle != null && hp.CurrentVehicle.Exists())
                    hostVeh = hp.CurrentVehicle;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.ShieldPartnerAttachedPeds.HostVeh", ex); }

            HashSet<int> playerHandles = CollectRemotePlayerHandles(players, getRemotePlayerPed);

            for (int i = 0; i < snapshot.Count; i++)
            {
                SyncedPed sp = snapshot[i];
                if (sp == null || sp.IsLocal) continue;
                Ped p = sp.MainPed;
                if (p == null || !p.Exists() || p.IsDead) continue;
                ShieldRemoteAttachedPedOnPartner(p, isHost: false, playerHandles.Contains(p.Handle), hostVeh, localPlayer);
            }
        }

        // Shields Host-synced NPCs riding attached to Host's vehicle (Chop, truck-bed suspects, hostages)
        // and key non-protagonist story allies (Ron, Patricia, Chop, Lamar, Wade, etc.) on Partner
        // from accidental friendly fire or unattached vehicle physics deaths.
        public static void ShieldRemoteAttachedPedOnPartner(
            Ped p,
            bool isHost,
            bool isPlayerPed,
            Vehicle hostVeh,
            Ped localPlayer)
        {
            if (p == null || !p.Exists() || p.IsDead) return;
            int modelHash = p.Model.Hash;
            bool inVeh = p.IsInVehicle();
            bool isProtectedAlly = ProtectedStoryAllyModels.Contains(modelHash);
            bool isNonProtagonistAlly = isProtectedAlly && !PlayableProtagonistModels.Contains(modelHash);
            bool hasHostVeh = hostVeh != null && hostVeh.Exists();
            float distToHostVeh = hasHostVeh ? p.Position.DistanceTo(hostVeh.Position) : float.MaxValue;

            if (!isNonProtagonistAlly && !PedLocomotionPolicy.ShouldShieldRemoteAttachedPedOnPartner(
                isHost, isPlayerPed, inVeh, isProtectedAlly, distToHostVeh))
                return;
            if (isHost || isPlayerPed) return;

            try
            {
                if (isNonProtagonistAlly)
                {
                    Function.Call(Hash.SET_ENTITY_PROOFS, p.Handle, true, true, true, true, true, true, true, true);
                    if (p.Health > 0 && p.Health < p.MaxHealth) p.Health = p.MaxHealth;
                }
                else
                {
                    Function.Call(Hash.SET_ENTITY_PROOFS, p.Handle, false, true, true, true, false, false, false, false);
                }

                if (!inVeh && hasHostVeh && distToHostVeh <= PedLocomotionPolicy.RemoteAttachedPedShieldRadius)
                {
                    Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, p.Handle, hostVeh.Handle, false);
                    Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, hostVeh.Handle, p.Handle, false);
                    Function.Call(Hash.SET_PED_CAN_RAGDOLL, p.Handle, false);
                    if (p.IsRagdoll) p.CancelRagdoll();
                }

                if (!isNonProtagonistAlly && p.Health > 0 && p.Health < p.MaxHealth)
                {
                    bool hurtByLocal = localPlayer != null && localPlayer.Exists() &&
                        Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, p.Handle, localPlayer.Handle, true);
                    if (!hurtByLocal)
                    {
                        p.Health = p.MaxHealth;
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.ShieldRemoteAttachedPedOnPartner", ex); }
        }

        private static readonly Dictionary<int, bool> WasSyncRagdollByPedId = new Dictionary<int, bool>();
        private static readonly Dictionary<int, bool> WasDeadByPedId = new Dictionary<int, bool>();

        // Coordinates remote player ragdoll entry, launch velocity, NaturalMotion gravity, and death/respawn recovery.
        // Returns true when normal on-foot locomotion should be skipped for this frame.
        public static bool HandleRagdollSync(SyncedPed sp, Ped p, bool syncRagdoll)
        {
            if (sp == null || p == null || !p.Exists()) return true;

            bool wasSyncRagdoll = false;
            WasSyncRagdollByPedId.TryGetValue(sp.ID, out wasSyncRagdoll);
            bool wasDead = false;
            WasDeadByPedId.TryGetValue(sp.ID, out wasDead);

            int syncHealth = ReadIntProp(RageCoopBridge.SpHealthProp, sp, p.IsDead ? 0 : 200);
            Vector3 syncVel = RageCoopBridge.SvVelProp != null
                ? ReadVector3Prop(RageCoopBridge.SvVelProp, sp)
                : Vector3.Zero;
            bool isDeadNow = p.IsDead;

            var d = PedLocomotionPolicy.EvaluateRagdollSync(
                isDead: isDeadNow,
                inVehicle: p.IsInVehicle(),
                syncRagdoll: syncRagdoll,
                localIsRagdoll: p.IsRagdoll,
                localIsGettingUp: p.IsGettingUp,
                wasSyncRagdoll: wasSyncRagdoll,
                syncVel: new Vec3F(syncVel.X, syncVel.Y, syncVel.Z),
                syncHealth: syncHealth,
                wasDead: wasDead);

            WasSyncRagdollByPedId[sp.ID] = syncRagdoll;
            WasDeadByPedId[sp.ID] = isDeadNow;

            Function.Call(Hash.SET_PED_CAN_RAGDOLL, p.Handle, d.CanRagdoll);
            if (d.HoldBypass) HoldBypass(sp);
            else if (d.ReleaseBypass) ReleaseBypass(sp);

            if (d.ClearResurrectedRagdoll)
            {
                p.CancelRagdoll();
                p.Task.ClearAllImmediately();
                Function.Call(Hash.SET_ENTITY_COLLISION, p.Handle, true, true);
                if (RageCoopBridge.SvPosProp != null)
                {
                    Vector3 syncPos = ReadVector3Prop(RageCoopBridge.SvPosProp, sp);
                    if (syncPos.LengthSquared() > 1f && p.Position.DistanceTo(syncPos) > 2.5f)
                    {
                        p.PositionNoOffset = syncPos;
                    }
                }
                return true;
            }

            if (d.ClearTasksBeforeRagdoll) p.Task.ClearAllImmediately();
            if (d.TriggerRagdoll)
            {
                Function.Call(Hash.SET_PED_TO_RAGDOLL, p.Handle, 4000, 4000, 0, false, false, false);
            }
            if (d.ApplyLaunchVelocity)
            {
                p.Velocity = new Vector3(d.LaunchVelocity.X, d.LaunchVelocity.Y, d.LaunchVelocity.Z);
            }
            if (d.CancelLocalRagdoll)
            {
                p.CancelRagdoll();
            }

            // Dead corpse whose synced health is still 0: damp any residual upward hover so it settles on the ground.
            if (isDeadNow && syncHealth <= 0)
            {
                Vector3 curVel = p.Velocity;
                if (curVel.Z > 0.25f)
                {
                    p.Velocity = new Vector3(curVel.X * 0.5f, curVel.Y * 0.5f, 0f);
                }
            }

            if (syncRagdoll && p.IsRagdoll && RageCoopBridge.SvPosProp != null)
            {
                Vector3 syncPos = ReadVector3Prop(RageCoopBridge.SvPosProp, sp);
                if (syncPos.LengthSquared() > 1f && p.Position.DistanceTo(syncPos) > 12f)
                {
                    p.PositionNoOffset = syncPos;
                }
            }
            return d.SkipNormalLocomotion;
        }

        private static DateTime _lastDeadNpcSweepAt = DateTime.MinValue;

        // Ensures dead synced enemy/ambient NPCs collapse cleanly instead of standing upright and spinning.
        public static void EnsureDeadSyncedNpcsCollapse(Dictionary<int, SyncedPed> peds)
        {
            if (peds == null || peds.Count == 0) return;
            DateTime now = DateTime.UtcNow;
            if ((now - _lastDeadNpcSweepAt).TotalMilliseconds < 200.0) return;
            _lastDeadNpcSweepAt = now;

            try
            {
                var snapshot = new List<SyncedPed>(peds.Values);
                for (int i = 0; i < snapshot.Count; i++)
                {
                    SyncedPed sp = snapshot[i];
                    if (sp == null || sp.IsLocal) continue;
                    if (RageCoopBridge.SpIsPlayerProp != null &&
                        Convert.ToBoolean(RageCoopBridge.SpIsPlayerProp.GetValue(sp, null))) continue;
                    Ped p = sp.MainPed;
                    if (p == null || !p.Exists()) continue;

                    int syncHp = ReadIntProp(RageCoopBridge.SpHealthProp, sp, p.IsDead ? 0 : 200);
                    if (syncHp <= 0 && !p.IsDead)
                    {
                        p.IsInvincible = false;
                        Function.Call(Hash.SET_PED_CAN_RAGDOLL, p.Handle, true);
                        p.Kill();
                    }
                    if (p.IsDead && !p.IsInVehicle())
                    {
                        HoldBypass(sp);
                        if (!p.IsRagdoll)
                        {
                            Function.Call(Hash.SET_PED_CAN_RAGDOLL, p.Handle, true);
                            Function.Call(Hash.SET_PED_TO_RAGDOLL, p.Handle, 3000, 3000, 0, false, false, false);
                        }
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.EnsureDeadSyncedNpcsCollapse", ex); }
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
            {
                ReleaseBypass(sp);
                return;
            }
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

            // Skip RAGECOOP's WalkTo() (ClearAll + restart movement task every tick = sprint-start lunge replayed
            // 20x/s) whenever the ped is in plain on-foot idle/walk/run/sprint and fully in sync, OR playing a melee swing.
            bool bypass = UpdateWalkToBypass(sp, p, syncSpeed, aiming, syncReloading, syncInCover, activeMelee);

            Vector3 curPos = p.Position;
            Vector3 curVel = p.Velocity;

            var locoInput = new RemotePedLocomotionInput(
                    syncSpeed: syncSpeed,
                    isAiming: aiming,
                    isReloading: syncReloading,
                    isInCover: inCover,
                    currentPos: new Vec3F(curPos.X, curPos.Y, curPos.Z),
                    syncPos: new Vec3F(syncPos.X, syncPos.Y, syncPos.Z),
                    currentVel: new Vec3F(curVel.X, curVel.Y, curVel.Z),
                    syncVel: new Vec3F(syncVel.X, syncVel.Y, syncVel.Z));
            RemotePedLocomotionDecision decision = bypass
                ? PedLocomotionPolicy.EvaluateBypass(locoInput)
                : PedLocomotionPolicy.Evaluate(locoInput);

            if (decision.SnapPositionToSync)
            {
                if (inCover && !aiming)
                {
                    p.Task.ClearAllImmediately();
                }
                p.PositionNoOffset = syncPos;
                if (bypass) GaitByPedId.Remove(sp.ID);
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

            if (bypass && !aiming && !p.IsGettingUp)
            {
                p.Heading = PedLocomotionPolicy.LerpHeading(p.Heading, syncHeading);
            }

            if (activeMelee || aiming || syncReloading)
                return;

            if (bypass)
            {
                DriveBypassedGait(sp, p, syncSpeed, syncPos, syncVel, syncHeading);
                return;
            }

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

        // ------------------------------------------------------------
        // WalkTo() bypass: we pause RAGECOOP's Update() (LastUpdated = ticked + 2) and drive plain on-foot movement
        // ourselves, WITHOUT ClearAll() every frame.
        // ------------------------------------------------------------
        private sealed class GaitState
        {
            public bool Moving;
            public bool IdleCleared;
            public bool HasTarget;
            public byte Gait;
            public Vector3 Target;
            public DateTime IssuedAt = DateTime.MinValue;
        }

        private static readonly Dictionary<int, GaitState> GaitByPedId = new Dictionary<int, GaitState>();

        private static bool UpdateWalkToBypass(SyncedPed sp, Ped p, byte syncSpeed, bool aiming, bool reloading, bool inCoverSync, bool activeMelee)
        {
            ulong ticked = RageCoopBridge.ReadTicked();
            if (activeMelee && ticked != 0UL)
            {
                // Keep RAGECOOP's WalkTo() paused while a remote melee animation is playing so it never clears the punch.
                sp.LastUpdated = ticked + PedLocomotionPolicy.BypassPauseTicks;
                return true;
            }
            var input = new RemotePedBypassInput(
                isReady: ReadBoolProp(RageCoopBridge.SvIsReadyProp, sp),
                hasMainPed: true,
                isDead: p.IsDead,
                inVehicle: p.IsInVehicle(),
                syncSpeed: syncSpeed,
                isAiming: aiming,
                isReloading: reloading,
                isJumping: ReadBoolProp(RageCoopBridge.SpIsJumpingProp, sp),
                isVaulting: ReadBoolProp(RageCoopBridge.SpIsVaultingProp, sp),
                isRagdoll: ReadBoolProp(RageCoopBridge.SpIsRagdollProp, sp),
                isOnLadder: ReadBoolProp(RageCoopBridge.SpIsOnLadderProp, sp),
                isParachute: ReadBoolProp(RageCoopBridge.SpIsParaFreeFallProp, sp) || ReadBoolProp(RageCoopBridge.SpIsParaOpenProp, sp),
                isOnFire: ReadBoolProp(RageCoopBridge.SpIsOnFireProp, sp) || p.IsOnFire,
                isInCoverSync: inCoverSync,
                fullSyncPending: sp.LastFullSynced >= sp.LastUpdated,
                stateInSync: RageCoopBridge.IsPedFullStateInSync(sp));

            bool bypass = ticked != 0UL && PedLocomotionPolicy.CanBypassWalkTo(input);
            sp.LastUpdated = PedLocomotionPolicy.ComputeLastUpdated(bypass, ticked, sp.LastUpdated, sp.LastFullSynced);
            if (!bypass) GaitByPedId.Remove(sp.ID);
            return bypass;
        }

        // Pauses RAGECOOP's Update() for this ped so SmoothTransition() does not fight NaturalMotion gravity.
        public static void HoldBypass(SyncedPed sp)
        {
            if (sp == null) return;
            GaitByPedId.Remove(sp.ID);
            ulong ticked = RageCoopBridge.ReadTicked();
            if (ticked != 0UL)
            {
                sp.LastUpdated = ticked + PedLocomotionPolicy.BypassPauseTicks;
            }
        }

        // Hands the ped back to RAGECOOP (used when we stop running the ped ourselves).
        public static void ReleaseBypass(SyncedPed sp)
        {
            if (sp == null) return;
            GaitByPedId.Remove(sp.ID);
            ulong ticked = RageCoopBridge.ReadTicked();
            sp.LastUpdated = PedLocomotionPolicy.ComputeLastUpdated(false, ticked, sp.LastUpdated, sp.LastFullSynced);
        }

        private static void DriveBypassedGait(SyncedPed sp, Ped p, byte syncSpeed, Vector3 syncPos, Vector3 syncVel, float syncHeading)
        {
            GaitState st;
            if (!GaitByPedId.TryGetValue(sp.ID, out st))
            {
                st = new GaitState();
                GaitByPedId[sp.ID] = st;
            }

            bool stealth = ReadBoolProp(RageCoopBridge.SpIsStealthProp, sp);
            if (Function.Call<bool>(Hash.GET_PED_STEALTH_MOVEMENT, p.Handle) != stealth)
            {
                Function.Call(Hash.SET_PED_STEALTH_MOVEMENT, p.Handle, stealth, 0);
            }

            if (syncSpeed == 0)
            {
                // Moving -> idle: clear the movement task exactly once instead of every frame.
                bool stillMoving = p.IsWalking || p.IsRunning || p.IsSprinting;
                if (st.Moving || (!st.IdleCleared && stillMoving))
                {
                    Function.Call(Hash.TASK_STAND_STILL, p.Handle, 2000);
                    st.IdleCleared = true;
                }
                st.Moving = false;
                st.HasTarget = false;
                st.Gait = 0;
                return;
            }

            float blend = syncSpeed; // 1 = walk, 2 = run, 3 = sprint
            bool inGait = syncSpeed == 1 ? p.IsWalking : (syncSpeed == 2 ? p.IsRunning : p.IsSprinting);
            float dirX, dirY;
            float horizVel = (float)Math.Sqrt((double)syncVel.X * syncVel.X + (double)syncVel.Y * syncVel.Y);
            if (horizVel >= 0.35f)
            {
                dirX = syncVel.X / horizVel;
                dirY = syncVel.Y / horizVel;
            }
            else
            {
                float rad = syncHeading * (float)(Math.PI / 180.0);
                dirX = -(float)Math.Sin(rad);
                dirY = (float)Math.Cos(rad);
            }
            // Project 25m ahead so continuous straight running/sprinting never restarts TASK_GO_STRAIGHT_TO_COORD
            Vector3 target = new Vector3(syncPos.X + dirX * 25f, syncPos.Y + dirY * 25f, syncPos.Z);

            DateTime now = DateTime.UtcNow;
            bool gaitChanged = st.Gait != syncSpeed;
            bool turned = false;
            if (st.HasTarget)
            {
                Vector3 oldDir = st.Target - p.Position;
                float oldLen = (float)Math.Sqrt((double)oldDir.X * oldDir.X + (double)oldDir.Y * oldDir.Y);
                if (oldLen < 4.0f)
                {
                    turned = true;
                }
                else
                {
                    float dot = (oldDir.X / oldLen) * dirX + (oldDir.Y / oldLen) * dirY;
                    if (dot < 0.88f) turned = true; // turned > ~28 degrees
                }
            }
            bool reissue = !st.HasTarget || gaitChanged || !inGait || turned;
            if (reissue && (gaitChanged || !st.HasTarget || (now - st.IssuedAt).TotalMilliseconds >= 450.0))
            {
                Function.Call(Hash.TASK_GO_STRAIGHT_TO_COORD,
                    p.Handle, target.X, target.Y, target.Z, blend, -1, syncHeading, 0.0f);
                st.Target = target;
                st.HasTarget = true;
                st.Gait = syncSpeed;
                st.IssuedAt = now;
            }

            st.Moving = true;
            st.IdleCleared = false;
            Function.Call(Hash.SET_PED_DESIRED_MOVE_BLEND_RATIO, p.Handle, blend);
        }

        // RAGECOOP's CheckCurrentWeapon() spawns a standalone world weapon prop on every weapon switch and never
        // deletes it when the weapon ends up on the ped or when MainPed despawns, leaving guns floating in mid-air.
        public static bool DeleteOrphanedWeaponProp(SyncedPed sp, Ped p)
        {
            System.Reflection.FieldInfo field = RageCoopBridge.SpWeaponObjField;
            if (field == null || sp == null) return false;

            Entity tracked = field.GetValue(sp) as Entity;
            if (tracked == null || !tracked.Exists()) return false;

            if (p == null || !p.Exists())
            {
                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, tracked.Handle, true, true);
                tracked.Delete();
                field.SetValue(sp, null);
                return true;
            }

            if (tracked.Handle == p.Handle) return false;
            if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED_TO_ENTITY, tracked.Handle, p.Handle)) return false;

            Prop live = p.Weapons.CurrentWeaponObject;
            if (live != null && live.Exists() && live.Handle == tracked.Handle) return false;

            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, tracked.Handle, true, true);
            tracked.Delete();
            // Point RAGECOOP at the live (attached, visible) weapon object, or the ped itself, so it will not respawn it in a loop.
            field.SetValue(sp, (live != null && live.Exists() && live.IsVisible) ? (Entity)live : p);
            return true;
        }

        private static HashSet<int> _weaponModelHashes = null;
        private static readonly HashSet<uint> _learnedWeaponHashes = new HashSet<uint>();
        private static DateTime _lastOrphanWeaponSweep = DateTime.MinValue;

        private static readonly string[] ModernDlcWeaponNames = new string[]
        {
            "WEAPON_TACTICALRIFLE", "WEAPON_HEAVYRIFLE", "WEAPON_MILITARYRIFLE", "WEAPON_BATTLERIFLE",
            "WEAPON_PRECISIONRIFLE", "WEAPON_COMBATSHOTGUN", "WEAPON_GADGETPISTOL", "WEAPON_PISTOLXM3",
            "WEAPON_TECPISTOL", "WEAPON_RAILGUNXM3", "WEAPON_EMPLAUNCHER", "WEAPON_STUNGUN_MP",
            "WEAPON_SNOWLAUNCHER", "WEAPON_CANDYCANE",
            "WEAPON_STUNROD", "WEAPON_CERAMICPISTOL", "WEAPON_NAVYREVOLVER",
            "WEAPON_PERICOPISTOL", "WEAPON_STRICKLER"
        };

        private static readonly string[] ModernDlcComponentNames = new string[]
        {
            "COMPONENT_TACTICALRIFLE_CLIP_01", "COMPONENT_TACTICALRIFLE_CLIP_02",
            "COMPONENT_TACTICALRIFLE_FLSH_02", "COMPONENT_TACTICALRIFLE_SUPP",
            "COMPONENT_TACTICALRIFLE_GRIP", "COMPONENT_HEAVYRIFLE_CLIP_01",
            "COMPONENT_HEAVYRIFLE_CLIP_02", "COMPONENT_HEAVYRIFLE_SIGHT_01",
            "COMPONENT_HEAVYRIFLE_SUPP", "COMPONENT_HEAVYRIFLE_FLSH", "COMPONENT_HEAVYRIFLE_GRIP",
            "COMPONENT_MILITARYRIFLE_CLIP_01", "COMPONENT_MILITARYRIFLE_CLIP_02",
            "COMPONENT_MILITARYRIFLE_SIGHT_01", "COMPONENT_MILITARYRIFLE_SUPP",
            "COMPONENT_BATTLERIFLE_CLIP_01", "COMPONENT_BATTLERIFLE_SUPP"
        };

        public static bool IsWeaponOrAttachmentModel(int modelHash)
        {
            return modelHash != 0 && GetWeaponModelHashes().Contains(modelHash);
        }

        private static bool ShouldSkipWeaponModelForSweep(uint weaponHash)
        {
            if (weaponHash == 0 || weaponHash == 0xA2719263u) return true;
            if (WeaponAttachmentCatalog.IsThrowableOrProjectileWeapon(weaponHash)) return true;
            uint groupHash = unchecked((uint)Function.Call<int>(Hash.GET_WEAPONTYPE_GROUP, weaponHash));
            return WeaponAttachmentCatalog.IsThrowableWeaponGroup(groupHash);
        }

        // Dynamically learns weapon model hashes for any equipped/synced weapon (covers future/DLC weapons missing from old enums).
        public static void LearnWeaponHash(uint weaponHash)
        {
            if (weaponHash == 0 || weaponHash == 0xA2719263u || !_learnedWeaponHashes.Add(weaponHash)) return;
            try
            {
                if (ShouldSkipWeaponModelForSweep(weaponHash)) return;
                int modelHash = Function.Call<int>(Hash.GET_WEAPONTYPE_MODEL, weaponHash);
                if (modelHash != 0) GetWeaponModelHashes().Add(modelHash);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.LearnWeaponHash", ex); }
        }

        private static HashSet<int> GetWeaponModelHashes()
        {
            if (_weaponModelHashes != null) return _weaponModelHashes;
            var set = new HashSet<int>();
            try
            {
                Array raw = Enum.GetValues(typeof(WeaponHash));
                for (int i = 0; i < raw.Length; i++)
                {
                    uint wh = unchecked((uint)(WeaponHash)raw.GetValue(i));
                    if (ShouldSkipWeaponModelForSweep(wh)) continue;
                    int modelHash = Function.Call<int>(Hash.GET_WEAPONTYPE_MODEL, wh);
                    if (modelHash != 0) set.Add(modelHash);
                }

                for (int i = 0; i < ModernDlcWeaponNames.Length; i++)
                {
                    uint wh = WeaponAttachmentCatalog.ComputeJoaat(ModernDlcWeaponNames[i]);
                    if (ShouldSkipWeaponModelForSweep(wh)) continue;
                    int modelHash = Function.Call<int>(Hash.GET_WEAPONTYPE_MODEL, wh);
                    if (modelHash != 0) set.Add(modelHash);
                }

                Array compRaw = Enum.GetValues(typeof(WeaponComponentHash));
                for (int i = 0; i < compRaw.Length; i++)
                {
                    uint ch = unchecked((uint)(WeaponComponentHash)compRaw.GetValue(i));
                    if (ch == 0) continue;
                    int compModel = Function.Call<int>(Hash.GET_WEAPON_COMPONENT_TYPE_MODEL, ch);
                    if (compModel != 0) set.Add(compModel);
                }

                for (int i = 0; i < ModernDlcComponentNames.Length; i++)
                {
                    uint ch = WeaponAttachmentCatalog.ComputeJoaat(ModernDlcComponentNames[i]);
                    int compModel = Function.Call<int>(Hash.GET_WEAPON_COMPONENT_TYPE_MODEL, ch);
                    if (compModel != 0) set.Add(compModel);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.GetWeaponModelHashes", ex); }
            _weaponModelHashes = set;
            return set;
        }

        private static bool IsAttachedToExistingOwner(int handle, HashSet<int> heldHandles)
        {
            if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED_TO_ANY_PED, handle)) return true;
            if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED_TO_ANY_VEHICLE, handle)) return true;
            if (!Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, handle)) return false;

            int parent = Function.Call<int>(Hash.GET_ENTITY_ATTACHED_TO, handle);
            if (parent == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, parent)) return false;

            int parentType = Function.Call<int>(Hash.GET_ENTITY_TYPE, parent);
            if (parentType == 1 || parentType == 2) return true; // Ped or Vehicle (even if locally hidden in sniper scope / first-person!)
            if (parentType == 3)
            {
                // Component (scope/mag/suppressor) attached to a weapon object: only treat as orphan if parent is itself a weapon model.
                // Items stuck to regular world props (e.g. planted charges/props on doors or walls) are always kept.
                int parentModel = Function.Call<int>(Hash.GET_ENTITY_MODEL, parent);
                HashSet<int> wepModels = GetWeaponModelHashes();
                if (!wepModels.Contains(parentModel)) return true;

                if (heldHandles != null && heldHandles.Contains(parent)) return true;
                if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED_TO_ANY_PED, parent) ||
                    Function.Call<bool>(Hash.IS_ENTITY_ATTACHED_TO_ANY_VEHICLE, parent))
                    return true;
                if (!Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, parent)) return false;
                int grandParent = Function.Call<int>(Hash.GET_ENTITY_ATTACHED_TO, parent);
                return grandParent != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, grandParent);
            }
            return true;
        }

        internal static HashSet<int> CollectHeldWeaponHandles(Vector3 center)
        {
            var heldHandles = new HashSet<int>();
            Ped me = Game.Player.Character;
            if (me != null && me.Exists())
            {
                Prop myWep = me.Weapons.CurrentWeaponObject;
                if (myWep != null && myWep.Exists()) heldHandles.Add(myWep.Handle);
            }
            Ped[] peds = World.GetNearbyPeds(center, 70f);
            if (peds != null)
            {
                for (int k = 0; k < peds.Length; k++)
                {
                    Ped ped = peds[k];
                    if (ped == null || !ped.Exists()) continue;
                    Prop held = ped.Weapons.CurrentWeaponObject;
                    if (held != null && held.Exists()) heldHandles.Add(held.Handle);
                }
            }
            return heldHandles;
        }

        private static DateTime _lastCutsceneSeenAt = DateTime.MinValue;

        private static bool IsProtectedWorldWeaponProp(Prop prop, int handle)
        {
            if (Function.Call<bool>(Hash.IS_OBJECT_A_PICKUP, handle)) return true;
            if (prop.Velocity.LengthSquared() > 0.04f) return true;
            if (StoryCoopCharacterStudio.IsNearAmmuNation(prop.Position, 22f)) return true;
            try
            {
                OutputArgument outScript = new OutputArgument();
                string scriptName = Function.Call<string>(Hash.GET_ENTITY_SCRIPT, handle, outScript);
                if (PedLocomotionPolicy.IsProtectedWeaponPropScript(scriptName))
                {
                    return true;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.IsProtectedWorldWeaponProp", ex); }
            return false;
        }

        // Read-only count of unattached, non-protected world weapon/component props near `center` (for telemetry).
        public static int CountOrphanedWorldWeaponProps(Vector3 center, Func<int, bool> isManagedMissionProp)
        {
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
                return 0;
            HashSet<int> wepModels = GetWeaponModelHashes();
            if (wepModels.Count == 0) return 0;
            int count = 0;
            try
            {
                Prop[] nearby = World.GetNearbyProps(center, 35f);
                if (nearby == null || nearby.Length == 0) return 0;
                HashSet<int> heldHandles = null;
                for (int i = 0; i < nearby.Length; i++)
                {
                    Prop prop = nearby[i];
                    if (prop == null || !prop.Exists() || !wepModels.Contains(prop.Model.Hash)) continue;
                    int h = prop.Handle;
                    if (IsProtectedWorldWeaponProp(prop, h)) continue;
                    if (isManagedMissionProp != null && isManagedMissionProp(h)) continue;
                    if (heldHandles == null) heldHandles = CollectHeldWeaponHandles(center);
                    if (heldHandles.Contains(h) || IsAttachedToExistingOwner(h, heldHandles)) continue;
                    count++;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.CountOrphanedWorldWeaponProps", ex); }
            return count;
        }

        // Sweeps unattached or orphan-attached world weapon/component props leaked by RAGECOOP's CREATE_WEAPON_OBJECT.
        public static int SweepOrphanedWorldWeaponProps(Vector3 center, Func<int, bool> isManagedMissionProp)
        {
            DateTime now = DateTime.UtcNow;
            bool csActive = Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE);
            bool csPlaying = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            if (csActive || csPlaying)
            {
                _lastCutsceneSeenAt = now;
                return 0;
            }
            double sinceCs = _lastCutsceneSeenAt == DateTime.MinValue ? 999.0 : (now - _lastCutsceneSeenAt).TotalSeconds;
            if (!PedLocomotionPolicy.ShouldSweepOrphanedWorldWeaponProps(csActive, csPlaying, sinceCs))
                return 0;

            if ((now - _lastOrphanWeaponSweep).TotalMilliseconds < 250.0) return 0;
            _lastOrphanWeaponSweep = now;

            HashSet<int> wepModels = GetWeaponModelHashes();
            if (wepModels.Count == 0) return 0;

            int deleted = 0;
            try
            {
                Prop[] nearby = World.GetNearbyProps(center, 65f);
                if (nearby == null || nearby.Length == 0) return 0;

                HashSet<int> heldHandles = null;
                for (int i = 0; i < nearby.Length; i++)
                {
                    Prop prop = nearby[i];
                    if (prop == null || !prop.Exists()) continue;
                    if (!wepModels.Contains(prop.Model.Hash)) continue;
                    int h = prop.Handle;
                    if (IsProtectedWorldWeaponProp(prop, h)) continue;
                    if (isManagedMissionProp != null && isManagedMissionProp(h)) continue;

                    if (heldHandles == null) heldHandles = CollectHeldWeaponHandles(center);
                    if (heldHandles.Contains(h)) continue;
                    if (IsAttachedToExistingOwner(h, heldHandles)) continue;

                    Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, h, true, true);
                    prop.Delete();
                    deleted++;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.SweepOrphanedWorldWeaponProps", ex); }
            return deleted;
        }

        // Renders a real dynamic GTA V spotlight beam for remote players whose weapon or handheld flashlight is ON,
        // since GTA V does not cast light cones for non-local AI peds via SET_FLASH_LIGHT_ACTIVE_HISTORY alone.
        public static void RenderRemoteFlashlightBeam(SyncedPed sp, Ped p, bool flashlightOn)
        {
            if (!flashlightOn || sp == null || p == null || !p.Exists() || p.IsDead || p.IsInVehicle()) return;
            try
            {
                Vector3 origin = Vector3.Zero;
                Prop wepObj = p.Weapons.CurrentWeaponObject;
                if (wepObj != null && wepObj.Exists())
                {
                    int bIdx = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, wepObj.Handle, "WAPFlshLasr");
                    if (bIdx < 0) bIdx = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, wepObj.Handle, "WAPFlshLasr_2");
                    if (bIdx < 0) bIdx = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, wepObj.Handle, "gun_muzzle");
                    origin = bIdx >= 0
                        ? Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, wepObj.Handle, bIdx)
                        : wepObj.Position;
                }
                if (origin.LengthSquared() < 1f)
                {
                    origin = p.Bones[Bone.SkelRightHand].Position;
                }
                if (origin.LengthSquared() < 1f) return;

                Vector3 dir = Vector3.Zero;
                bool aiming = ReadBoolProp(RageCoopBridge.SpIsAimingProp, sp);
                if (aiming && RageCoopBridge.SpAimCoordsProp != null)
                {
                    Vector3 aim = ReadVector3Prop(RageCoopBridge.SpAimCoordsProp, sp);
                    if (aim.LengthSquared() > 1f)
                    {
                        Vector3 delta = aim - origin;
                        if (delta.LengthSquared() > 0.04f) dir = Vector3.Normalize(delta);
                    }
                }
                if (dir.LengthSquared() < 0.01f)
                {
                    Vector3 fwd = p.ForwardVector;
                    dir = Vector3.Normalize(new Vector3(fwd.X, fwd.Y, fwd.Z - 0.12f));
                }

                Vector3 start = origin + dir * 0.18f;
                Function.Call(Hash.DRAW_SPOT_LIGHT,
                    start.X, start.Y, start.Z,
                    dir.X, dir.Y, dir.Z,
                    255, 248, 232,
                    34.0f, 3.2f, 1.0f, 22.0f, 18.0f);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.RenderRemoteFlashlightBeam", ex); }
        }

        private static int ReadIntProp(System.Reflection.PropertyInfo prop, object obj, int fallback)
        {
            if (prop == null) return fallback;
            try { return Convert.ToInt32(prop.GetValue(obj, null)); }
            catch (Exception ex) { CoopLog.WarnThrottled("RemotePedAnimStabilizer.ReadIntProp", ex); return fallback; }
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
