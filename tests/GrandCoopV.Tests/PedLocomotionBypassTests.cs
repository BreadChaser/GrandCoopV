using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class PedLocomotionBypassTests
    {
        private static RemotePedBypassInput Plain(
            byte speed = 3, bool ready = true, bool hasPed = true, bool dead = false, bool inVeh = false,
            bool aiming = false, bool reloading = false, bool jumping = false, bool vaulting = false,
            bool ragdoll = false, bool ladder = false, bool para = false, bool fire = false, bool cover = false,
            bool fullSyncPending = false, bool inSync = true)
        {
            return new RemotePedBypassInput(ready, hasPed, dead, inVeh, speed, aiming, reloading, jumping, vaulting,
                ragdoll, ladder, para, fire, cover, fullSyncPending, inSync);
        }

        [Theory]
        [InlineData((byte)0)]
        [InlineData((byte)1)]
        [InlineData((byte)2)]
        [InlineData((byte)3)]
        public void PlainOnFootGaits_BypassWalkTo(byte speed)
        {
            Assert.True(PedLocomotionPolicy.CanBypassWalkTo(Plain(speed: speed)));
        }

        [Fact]
        public void EverySpecialStateOrMismatch_HandsBackToRageCoop()
        {
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(speed: 4)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(ready: false)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(hasPed: false)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(dead: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(inVeh: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(aiming: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(reloading: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(jumping: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(vaulting: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(ragdoll: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(ladder: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(para: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(fire: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(cover: true)));
            // Heartbeat full-sync packet with nothing changed stays in bypass; actual state mismatch hands back.
            Assert.True(PedLocomotionPolicy.CanBypassWalkTo(Plain(fullSyncPending: true, inSync: true)));
            Assert.False(PedLocomotionPolicy.CanBypassWalkTo(Plain(inSync: false)));
        }

        [Fact]
        public void LastUpdated_PausesRageCoopWhileBypassing()
        {
            Assert.Equal(1006UL, PedLocomotionPolicy.ComputeLastUpdated(true, 1000, 1000, 400));
            Assert.Equal(1006UL, PedLocomotionPolicy.ComputeLastUpdated(true, 1000, 1006, 400));
        }

        [Fact]
        public void LastUpdated_HandBackLowersToLastFullSyncSoPendingFullSyncRuns()
        {
            // Previously paused (LastUpdated ahead of ticked): drop to the last full sync.
            Assert.Equal(400UL, PedLocomotionPolicy.ComputeLastUpdated(false, 1000, 1002, 400));
            Assert.Equal(1001UL, PedLocomotionPolicy.ComputeLastUpdated(false, 1000, 1001, 1500));
            // Never paused: untouched.
            Assert.Equal(990UL, PedLocomotionPolicy.ComputeLastUpdated(false, 1000, 990, 400));
        }

        [Fact]
        public void LerpHeading_TakesTheShortWayAroundTheCircle()
        {
            Assert.Equal(5f, PedLocomotionPolicy.LerpHeading(350f, 20f), 3);
            Assert.Equal(355f, PedLocomotionPolicy.LerpHeading(10f, 340f), 3);
            Assert.Equal(90f, PedLocomotionPolicy.LerpHeading(90f, 90f), 3);
            Assert.Equal(45f, PedLocomotionPolicy.LerpHeading(0f, 90f), 3);
        }

        [Fact]
        public void MoveTask_IsNotReissuedEveryFrameWhileAlreadyInGait()
        {
            var cur = new Vec3F(0f, 0f, 0f);
            var last = new Vec3F(0f, 8f, 0f);
            // already sprinting toward a target that barely moved -> keep the running task untouched
            Assert.False(PedLocomotionPolicy.ShouldReissueMoveTask(true, false, true, last, new Vec3F(0f, 8.3f, 0f), cur));
            // target moved on meaningfully
            Assert.True(PedLocomotionPolicy.ShouldReissueMoveTask(true, false, true, last, new Vec3F(0f, 12f, 0f), cur));
            // nearly there -> refresh the target
            Assert.True(PedLocomotionPolicy.ShouldReissueMoveTask(true, false, true, last, new Vec3F(0f, 8.2f, 0f), new Vec3F(0f, 7.4f, 0f)));
            // not in the gait yet / gait changed / no task issued yet
            Assert.True(PedLocomotionPolicy.ShouldReissueMoveTask(false, false, true, last, last, cur));
            Assert.True(PedLocomotionPolicy.ShouldReissueMoveTask(true, true, true, last, last, cur));
            Assert.True(PedLocomotionPolicy.ShouldReissueMoveTask(true, false, false, last, last, cur));
        }

        [Fact]
        public void EvaluateBypass_UsesGentleCatchUpNotQuadraticShove()
        {
            // Sprinting ped 2.5m behind its synced position: RAGECOOP would add 5*2.5^2 = 31 m/s.
            var input = new RemotePedLocomotionInput(
                syncSpeed: 3, isAiming: false, isReloading: false, isInCover: false,
                currentPos: new Vec3F(0f, 0f, 30f), syncPos: new Vec3F(0f, 2.5f, 30f),
                currentVel: new Vec3F(0f, 5.5f, 0f), syncVel: new Vec3F(0f, 5.5f, 0f));

            RemotePedLocomotionDecision d = PedLocomotionPolicy.EvaluateBypass(input);

            Assert.True(d.OverrideVelocity);
            Assert.False(d.SnapPositionToSync);
            Assert.True(d.TargetVelocity.Y > 5.5f);
            Assert.True(d.TargetVelocity.Y <= 8.0f);
        }

        [Fact]
        public void EvaluateBypass_OnTargetLeavesVelocityToTheAnimation_AndFarAwaySnaps()
        {
            var onTarget = new RemotePedLocomotionInput(
                2, false, false, false,
                new Vec3F(0f, 0f, 30f), new Vec3F(0f, 0.3f, 30f), new Vec3F(0f, 3.5f, 0f), new Vec3F(0f, 3.5f, 0f));
            Assert.False(PedLocomotionPolicy.EvaluateBypass(onTarget).OverrideVelocity);

            var far = new RemotePedLocomotionInput(
                2, false, false, false,
                new Vec3F(0f, 0f, 30f), new Vec3F(0f, 20f, 30f), new Vec3F(0f, 3.5f, 0f), new Vec3F(0f, 3.5f, 0f));
            Assert.True(PedLocomotionPolicy.EvaluateBypass(far).SnapPositionToSync);

            var crane = new RemotePedLocomotionInput(
                0, false, false, false,
                new Vec3F(-52f, -2416f, 8.8f), new Vec3F(-52f, -2416f, 20.7f),
                new Vec3F(0f, 0f, 0f), new Vec3F(0f, 0f, -44.3f));
            RemotePedLocomotionDecision craneDec = PedLocomotionPolicy.EvaluateBypass(crane);
            Assert.True(craneDec.SnapPositionToSync);
            Assert.Equal(0f, craneDec.TargetVelocity.Z);
        }

        [Fact]
        public void EvaluateRagdollSync_EntryTriggersRagdollWithClampedLaunchVelocity()
        {
            var d = PedLocomotionPolicy.EvaluateRagdollSync(
                isDead: false, inVehicle: false, syncRagdoll: true,
                localIsRagdoll: false, localIsGettingUp: false, wasSyncRagdoll: false,
                syncVel: new Vec3F(0f, 80f, 0f));

            Assert.True(d.CanRagdoll);
            Assert.True(d.HoldBypass);
            Assert.False(d.ReleaseBypass);
            Assert.True(d.ClearTasksBeforeRagdoll);
            Assert.True(d.TriggerRagdoll);
            Assert.True(d.ApplyLaunchVelocity);
            Assert.InRange(d.LaunchVelocity.Y, 34.9f, 35.1f);
            Assert.True(d.SkipNormalLocomotion);
        }

        [Fact]
        public void EvaluateRagdollSync_SustainedRagdollHoldsBypassAndDoesNotReClearTasks()
        {
            var d = PedLocomotionPolicy.EvaluateRagdollSync(
                isDead: false, inVehicle: false, syncRagdoll: true,
                localIsRagdoll: true, localIsGettingUp: false, wasSyncRagdoll: true,
                syncVel: new Vec3F(5f, 0f, 0f));

            Assert.True(d.CanRagdoll);
            Assert.True(d.HoldBypass);
            Assert.False(d.ReleaseBypass);
            Assert.False(d.ClearTasksBeforeRagdoll);
            Assert.False(d.TriggerRagdoll);
            Assert.False(d.ApplyLaunchVelocity);
            Assert.True(d.SkipNormalLocomotion);
        }

        [Fact]
        public void EvaluateRagdollSync_DeadCorpseHoldsBypassUntilRespawnThenClearsResurrectedRagdoll()
        {
            var deadStillZero = PedLocomotionPolicy.EvaluateRagdollSync(
                isDead: true, inVehicle: false, syncRagdoll: true,
                localIsRagdoll: true, localIsGettingUp: false, wasSyncRagdoll: true,
                syncVel: default(Vec3F), syncHealth: 0, wasDead: true);
            Assert.True(deadStillZero.HoldBypass);
            Assert.False(deadStillZero.ReleaseBypass);
            Assert.True(deadStillZero.SkipNormalLocomotion);

            var deadRespawning = PedLocomotionPolicy.EvaluateRagdollSync(
                isDead: true, inVehicle: false, syncRagdoll: false,
                localIsRagdoll: true, localIsGettingUp: false, wasSyncRagdoll: false,
                syncVel: default(Vec3F), syncHealth: 200, wasDead: true);
            Assert.False(deadRespawning.HoldBypass);
            Assert.True(deadRespawning.ReleaseBypass);

            var justResurrected = PedLocomotionPolicy.EvaluateRagdollSync(
                isDead: false, inVehicle: false, syncRagdoll: false,
                localIsRagdoll: true, localIsGettingUp: false, wasSyncRagdoll: false,
                syncVel: default(Vec3F), syncHealth: 200, wasDead: true);
            Assert.True(justResurrected.ClearResurrectedRagdoll);
            Assert.True(justResurrected.CancelLocalRagdoll);
            Assert.False(justResurrected.CanRagdoll);
        }

        [Fact]
        public void EvaluateRagdollSync_ExitCancelsRagdollAndRespectsGetUp()
        {
            var exit = PedLocomotionPolicy.EvaluateRagdollSync(
                isDead: false, inVehicle: false, syncRagdoll: false,
                localIsRagdoll: true, localIsGettingUp: false, wasSyncRagdoll: true,
                syncVel: default(Vec3F));
            Assert.True(exit.CancelLocalRagdoll);
            Assert.False(exit.CanRagdoll);

            var gettingUp = PedLocomotionPolicy.EvaluateRagdollSync(
                isDead: false, inVehicle: false, syncRagdoll: false,
                localIsRagdoll: false, localIsGettingUp: true, wasSyncRagdoll: false,
                syncVel: default(Vec3F));
            Assert.True(gettingUp.CanRagdoll);
            Assert.True(gettingUp.ReleaseBypass);
            Assert.True(gettingUp.SkipNormalLocomotion);

            var normal = PedLocomotionPolicy.EvaluateRagdollSync(
                isDead: false, inVehicle: false, syncRagdoll: false,
                localIsRagdoll: false, localIsGettingUp: false, wasSyncRagdoll: false,
                syncVel: default(Vec3F));
            Assert.False(normal.CanRagdoll);
            Assert.False(normal.ReleaseBypass);
            Assert.False(normal.SkipNormalLocomotion);
        }
    }
}
