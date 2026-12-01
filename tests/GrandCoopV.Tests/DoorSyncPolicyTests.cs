using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class DoorSyncPolicyTests
    {
        [Fact]
        public void NormalHingedDoor_NeverForcesOpenRatio_AndReleasesIfPreviouslyForced()
        {
            var act1 = DoorSyncPolicy.EvaluateHostDoorRatio(
                automaticDistance: 0f, hostDoorState: 0, hostOpenRatio: 0.75f, localOpenRatio: 0.0f, wasRatioForced: false);
            Assert.Equal(DoorRatioAction.None, act1);

            var act2 = DoorSyncPolicy.EvaluateHostDoorRatio(
                automaticDistance: 0f, hostDoorState: 0, hostOpenRatio: 0.75f, localOpenRatio: 0.75f, wasRatioForced: true);
            Assert.Equal(DoorRatioAction.ReleaseToNaturalPhysics, act2);
        }

        [Fact]
        public void AutomaticGarageDoor_MirrorsOpenAndReleasesWhenClosed()
        {
            var openAct = DoorSyncPolicy.EvaluateHostDoorRatio(
                automaticDistance: 8.0f, hostDoorState: 0, hostOpenRatio: 0.90f, localOpenRatio: 0.0f, wasRatioForced: false);
            Assert.Equal(DoorRatioAction.MirrorOpenRatio, openAct);

            var closeAct = DoorSyncPolicy.EvaluateHostDoorRatio(
                automaticDistance: 8.0f, hostDoorState: 0, hostOpenRatio: 0.05f, localOpenRatio: 0.90f, wasRatioForced: true);
            Assert.Equal(DoorRatioAction.ReleaseToNaturalPhysics, closeAct);
        }

        [Fact]
        public void ScriptForcedVaultDoor_MirrorsOpenRatio()
        {
            var act = DoorSyncPolicy.EvaluateHostDoorRatio(
                automaticDistance: 0f, hostDoorState: 5, hostOpenRatio: 1.0f, localOpenRatio: 0.0f, wasRatioForced: false);
            Assert.Equal(DoorRatioAction.MirrorOpenRatio, act);
        }

        [Fact]
        public void RemoteMeleeHit_LandsWhenCloseAndFacing_BlockedInCutsceneOrFar()
        {
            Assert.True(DoorSyncPolicy.ShouldApplyRemoteMeleeHitToLocalPlayer(true, false, false, 1.2f, 0.85f));
            Assert.False(DoorSyncPolicy.ShouldApplyRemoteMeleeHitToLocalPlayer(true, false, true, 1.0f, 0.95f));
            Assert.False(DoorSyncPolicy.ShouldApplyRemoteMeleeHitToLocalPlayer(true, true, false, 1.0f, 0.95f));
            Assert.False(DoorSyncPolicy.ShouldApplyRemoteMeleeHitToLocalPlayer(true, false, false, 2.5f, 0.95f));
            Assert.False(DoorSyncPolicy.ShouldApplyRemoteMeleeHitToLocalPlayer(true, false, false, 1.0f, -0.5f));
        }
    }
}
