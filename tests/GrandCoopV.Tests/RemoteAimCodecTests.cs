using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class RemoteAimCodecTests
    {
        [Fact]
        public void EncodeDecode_RoundTripsAimCoordsAndReleasePacket()
        {
            string payload = RemoteAimCodec.EncodeRelayPayload(true, new Vec3F(1073.6f, -1946.7f, 30.4f));
            string[] split = payload.Split('|');
            Assert.Equal(2, split.Length);
            Assert.True(RemoteAimCodec.IsPacket(split[0]));
            Assert.True(RemoteAimCodec.TryDecode(split[0], split[1], out bool aiming, out Vec3F pos));
            Assert.True(aiming);
            Assert.InRange(pos.X, 1073.5f, 1073.7f);
            Assert.InRange(pos.Y, -1946.8f, -1946.6f);
            Assert.InRange(pos.Z, 30.3f, 30.5f);

            string off = RemoteAimCodec.EncodeRelayPayload(false, default(Vec3F));
            string[] offSplit = off.Split('|');
            Assert.True(RemoteAimCodec.TryDecode(offSplit[0], offSplit[1], out bool offAim, out _));
            Assert.False(offAim);
            Assert.False(RemoteAimCodec.TryDecode("OTHER", "1,0,0,0", out _, out _));
        }

        [Fact]
        public void CameraAimAndMoveLookahead_ProjectAlongDirectionAndVelocity()
        {
            Vec3F aim = RemoteAimCodec.ComputeCameraAimTarget(new Vec3F(10f, 20f, 30f), new Vec3F(0f, 2f, 0f), 65f);
            Assert.Equal(10f, aim.X, 3);
            Assert.Equal(85f, aim.Y, 3);
            Assert.Equal(30f, aim.Z, 3);

            Vec3F move = RemoteAimCodec.ComputeAimMoveTarget(new Vec3F(0f, 0f, 5f), new Vec3F(1.4f, 0f, 0f), 12f);
            Assert.Equal(12f, move.X, 3);
            Assert.Equal(0f, move.Y, 3);
            Assert.Equal(5f, move.Z, 3);
        }

        [Fact]
        public void ShouldReissueAimTask_Suppresses60fpsRestartsAndUpdatesOnShiftOrTurn()
        {
            var aimA = new Vec3F(100f, 200f, 30f);
            var aimSmall = new Vec3F(100.3f, 200.2f, 30f);
            var aimBig = new Vec3F(104.0f, 200.0f, 30f);
            var dirFwd = new Vec3F(1f, 0f, 0f);
            var dirTurn = new Vec3F(0f, 1f, 0f);

            // First entry always issues
            Assert.True(RemoteAimCodec.ShouldReissueAimTask(false, false, false, default(Vec3F), aimA, default(Vec3F), default(Vec3F), 0));
            // 16ms next frame with tiny jitter: DO NOT restart aim task!
            Assert.False(RemoteAimCodec.ShouldReissueAimTask(true, false, false, aimA, aimSmall, default(Vec3F), default(Vec3F), 16));
            // 250ms with small jitter: still steady
            Assert.False(RemoteAimCodec.ShouldReissueAimTask(true, false, false, aimA, aimSmall, default(Vec3F), default(Vec3F), 250));
            // 220ms with real aim shift > 1.6m: smoothly re-target
            Assert.True(RemoteAimCodec.ShouldReissueAimTask(true, false, false, aimA, aimBig, default(Vec3F), default(Vec3F), 220));
            // Moving -> stopped transition: immediate switch
            Assert.True(RemoteAimCodec.ShouldReissueAimTask(true, true, false, aimA, aimA, dirFwd, default(Vec3F), 50));
            // Strafe direction turned 90 deg after 200ms: update move target
            Assert.True(RemoteAimCodec.ShouldReissueAimTask(true, true, true, aimA, aimA, dirFwd, dirTurn, 220));
        }
    }
}
