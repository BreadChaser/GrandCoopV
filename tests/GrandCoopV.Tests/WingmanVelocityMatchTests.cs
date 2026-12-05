using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class WingmanVelocityMatchTests
    {
        [Theory]
        [InlineData(WingmanMedium.Road, false, 52f, 5f)]
        [InlineData(WingmanMedium.Water, false, 35f, 8f)]
        [InlineData(WingmanMedium.Plane, false, 19f, 5f)]
        [InlineData(WingmanMedium.Plane, true, 105f, 18f)]
        [InlineData(WingmanMedium.Helicopter, true, 72f, 18f)]
        public void MatchesHeadingAndMotionAtMediumSpecificOffsets(WingmanMedium medium, bool airborne,
            float speed, float minLateral)
        {
            var origin = new Vec3F(55, 100, airborne ? 400 : 20);
            var velocity = new Vec3F(-speed, 2, airborne ? -4 : 0);
            var result = WingmanVelocityMatchPolicy.Place(origin, 90, new Vec3F(-1, 0, 0), velocity,
                medium, airborne, 3, 0, 0);

            Assert.True(result.Position.X > origin.X);
            Assert.True(result.Position.Y >= origin.Y + minLateral);
            Assert.Equal(origin.Z + (airborne ? 3 : 0.5f), result.Position.Z);
            Assert.Equal(90f, result.Heading);
            Assert.Equal(speed, result.ForwardSpeed);
            Assert.Equal(velocity, result.Velocity);
            Assert.Equal(airborne, result.Airborne);
        }

        [Theory]
        [InlineData(WingmanMedium.Road, 100)]
        [InlineData(WingmanMedium.Bicycle, 35)]
        [InlineData(WingmanMedium.Water, 65)]
        [InlineData(WingmanMedium.Plane, 135)]
        [InlineData(WingmanMedium.Helicopter, 95)]
        public void BoundsClassSpeedWithoutChangingDirection(WingmanMedium medium, float cap)
        {
            var result = WingmanVelocityMatchPolicy.ClampVelocity(new Vec3F(-300, 400, -120), medium);
            Assert.Equal(cap, result.Length(), 4);
            Assert.Equal(-0.75f, result.X / result.Y, 5);
            Assert.Equal(-0.30f, result.Z / result.Y, 5);
            Assert.Equal(Vec3F.Zero, WingmanVelocityMatchPolicy.ClampVelocity(new Vec3F(float.NaN, 5, 0), medium));
        }

        [Fact]
        public void WideAircraftAndMultiplePartnersMaintainSeparateFootprints()
        {
            var f = new Vec3F(0, 1, 0);
            var first = WingmanVelocityMatchPolicy.Place(Vec3F.Zero, 0, f, f * 75, WingmanMedium.Plane, true, 26, 0, 0);
            var second = WingmanVelocityMatchPolicy.Place(Vec3F.Zero, 0, f, f * 75, WingmanMedium.Plane, true, 26, 1, 0);
            var third = WingmanVelocityMatchPolicy.Place(Vec3F.Zero, 0, f, f * 75, WingmanMedium.Plane, true, 26, 2, 0);
            var alternate = WingmanVelocityMatchPolicy.Place(Vec3F.Zero, 0, f, f * 75, WingmanMedium.Plane, true, 26, 0, 2);
            Assert.Equal(32f, first.Position.X);
            Assert.Equal(-first.Position.X, second.Position.X);
            Assert.True(third.Position.Y < first.Position.Y);
            Assert.True(alternate.Position.X > first.Position.X && alternate.Position.Y < first.Position.Y);
            Assert.Equal(3000, WingmanVelocityMatchPolicy.NoCollisionMs);
        }

        [Fact]
        public void PreservesReverseMotionAndNeverTreatsAJumpingCarAsAnAircraft()
        {
            var result = WingmanVelocityMatchPolicy.Place(Vec3F.Zero, 0, new Vec3F(0, 1, 0),
                new Vec3F(0, -24, 2), WingmanMedium.Road, true, 2, 0, 0);
            Assert.Equal(-24f, result.ForwardSpeed);
            Assert.False(result.Airborne);
        }

        [Theory]
        [InlineData(false, false, 45, true)]
        [InlineData(false, true, 45, false)]
        [InlineData(true, false, 45, false)]
        [InlineData(false, false, 200, false)]
        [InlineData(false, true, 400, true)]
        [InlineData(true, false, 400, false)]
        public void AutoMatchesStrandedPartnersAndRegroupsAtDistance(bool withHost, bool hasRide, float range, bool expected) =>
            Assert.Equal(expected, WingmanVelocityMatchPolicy.NeedsMatch(withHost, hasRide, range));

        [Fact]
        public void HostStateCarriesTheFullRideHintBeforeVehicleStreaming()
        {
            var state = new HostStateMessage(0, 100, 0, 0, false, 0, 0, 0, true, 0, false,
                "", "", true, 40, 50, 60, 5, 100, "", needsWingmanRide: true);
            var args = state.Encode();
            Assert.True(HostStateMessage.TryDecode(args, out var active));
            Assert.True(active.NeedsWingmanRide);
            Assert.Equal(args, active.Encode());
            System.Array.Resize(ref args, 20);
            Assert.True(HostStateMessage.TryDecode(args, out var legacy));
            Assert.False(legacy.NeedsWingmanRide);
            Assert.Equal(args, legacy.Encode());
        }

        [Fact]
        public void ReadyCodecAcceptsLegacyAndRejectsUnboundedOrUntargetedMotion()
        {
            var ready = new WingmanReadyMessage(-81, -1150, 4650, 190, 34, -113,
                28f, -68f, -6f, 70, true, true);
            object[] payload = ready.Encode();
            Assert.True(WingmanReadyMessage.TryDecode(payload, out var read));
            Assert.Equal(payload, read.Encode());
            Assert.True(WingmanReadyMessage.TryDecode(new object[] { WingmanReadyMessage.Command, -81, -1150f, 4650f, 190f, 34 }, out var legacy));
            Assert.Equal(0, legacy.Model);
            payload[7] = float.PositiveInfinity;
            Assert.False(WingmanReadyMessage.TryDecode(payload, out _));
            payload[7] = 28f;
            payload[5] = 0;
            Assert.False(WingmanReadyMessage.TryDecode(payload, out _));
        }
    }
}
