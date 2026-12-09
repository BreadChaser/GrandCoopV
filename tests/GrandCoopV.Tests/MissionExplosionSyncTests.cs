using System.Linq;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class MissionExplosionSyncTests
    {
        [Fact]
        public void Message_RoundTripsAndRejectsMalformedPayloads()
        {
            var msg = new ExplosionSyncMessage(1.5f, -2.5f, 30f, 7, true);
            Assert.True(ExplosionSyncMessage.TryDecode(msg.Encode(), out ExplosionSyncMessage dec));
            Assert.Equal(1.5f, dec.X);
            Assert.Equal(-2.5f, dec.Y);
            Assert.Equal(30f, dec.Z);
            Assert.Equal(7, dec.ExplosionType);
            Assert.True(dec.IsFire);

            Assert.False(ExplosionSyncMessage.TryDecode(new object[] { 1f, 2f, 3f, 999, 0 }, out _));
            Assert.False(ExplosionSyncMessage.TryDecode(new object[] { 1f, 2f, 3f, -1, 0 }, out _));
            Assert.False(ExplosionSyncMessage.TryDecode(new object[] { float.NaN, 2f, 3f, 7, 0 }, out _));
            Assert.False(ExplosionSyncMessage.TryDecode(new object[] { 1f, 2f, 3f, 7, 5 }, out _));
            Assert.False(ExplosionSyncMessage.TryDecode(new object[] { 1f, 2f }, out _));
            Assert.False(ExplosionSyncMessage.TryDecode(null, out _));
        }

        [Fact]
        public void Dedupe_SuppressesNearbyRepeatsWithinWindowOnly()
        {
            var d = new ExplosionDedupe();
            Assert.True(d.TryAccept(new Vec3F(0, 0, 0), false, 1000));
            Assert.False(d.TryAccept(new Vec3F(3, 0, 0), false, 1300));   // same spot, inside 700 ms
            Assert.True(d.TryAccept(new Vec3F(20, 0, 0), false, 1300));   // far away: a different blast
            Assert.True(d.TryAccept(new Vec3F(3, 0, 0), false, 1800));    // window expired
        }

        [Fact]
        public void Dedupe_TracksFiresAndExplosionsSeparately_AndFiresUseLongerWindow()
        {
            var d = new ExplosionDedupe();
            Assert.True(d.TryAccept(new Vec3F(0, 0, 0), false, 0));
            Assert.True(d.TryAccept(new Vec3F(0, 0, 0), true, 10));
            Assert.False(d.TryAccept(new Vec3F(1, 0, 0), true, 2000));
            Assert.True(d.TryAccept(new Vec3F(1, 0, 0), true, 4500));
        }

        [Fact]
        public void Dedupe_StaysBounded()
        {
            var d = new ExplosionDedupe();
            for (int i = 0; i < 200; i++) Assert.True(d.TryAccept(new Vec3F(i * 50f, 0, 0), false, 100));
        }

        [Fact]
        public void FireRelevance_RequiresHostRangeAndObjectiveWhenPresent()
        {
            var host = new Vec3F(0, 0, 0);
            var obj = new Vec3F(500, 0, 0);
            Assert.True(MissionExplosionSyncCore.IsFireRelevant(new Vec3F(50, 0, 0), host, false, obj));
            Assert.False(MissionExplosionSyncCore.IsFireRelevant(new Vec3F(50, 0, 0), host, true, obj));
            Assert.False(MissionExplosionSyncCore.IsFireRelevant(new Vec3F(300, 0, 0), host, false, obj));
            Assert.True(MissionExplosionSyncCore.IsFireRelevant(new Vec3F(100, 0, 0), host, true, new Vec3F(150, 0, 0)));
        }

        [Fact]
        public void GetVehicleScanRadius_ShrinksInFreeRoam()
        {
            Assert.Equal(MissionExplosionSyncCore.HostScanRadius, MissionExplosionSyncCore.GetVehicleScanRadius(true));
            Assert.Equal(120f, MissionExplosionSyncCore.GetVehicleScanRadius(true));
            Assert.Equal(95f, MissionExplosionSyncCore.GetVehicleScanRadius(false));
        }

        [Fact]
        public void IsFireRelevant_FreeRoamIgnoresObjectiveAndUsesShortRadius()
        {
            var host = new Vec3F(0, 0, 0);
            var farObj = new Vec3F(500, 0, 0);

            // mission mode keeps the objective rule
            Assert.False(MissionExplosionSyncCore.IsFireRelevant(new Vec3F(50, 0, 0), host, true, true, farObj));
            Assert.True(MissionExplosionSyncCore.IsFireRelevant(new Vec3F(50, 0, 0), host, true, false, farObj));

            // free roam: objective ignored, host range only
            Assert.True(MissionExplosionSyncCore.IsFireRelevant(new Vec3F(50, 0, 0), host, false, true, farObj));
            Assert.True(MissionExplosionSyncCore.IsFireRelevant(new Vec3F(64, 0, 0), host, false, false, farObj));
            Assert.False(MissionExplosionSyncCore.IsFireRelevant(new Vec3F(70, 0, 0), host, false, false, farObj));
        }

        [Fact]
        public void GetFireProbePoints_ReturnsHostPlusFourCardinalOffsets()
        {
            var host = new Vec3F(100f, 200f, 30f);
            Vec3F[] pts = MissionExplosionSyncCore.GetFireProbePoints(host);
            Assert.Equal(5, pts.Length);
            Assert.Equal(host, pts[0]);
            Assert.Equal(new Vec3F(118f, 200f, 30f), pts[1]);
            Assert.Equal(new Vec3F(82f, 200f, 30f), pts[2]);
            Assert.Equal(new Vec3F(100f, 218f, 30f), pts[3]);
            Assert.Equal(new Vec3F(100f, 182f, 30f), pts[4]);
        }

        [Fact]
        public void CanStartFire_CapsCountAndSkipsOverlappingFires()
        {
            var fires = new System.Collections.Generic.List<Vec3F> { new Vec3F(0, 0, 0) };
            Assert.False(MissionExplosionSyncCore.CanStartFire(fires, new Vec3F(2, 0, 0)));
            Assert.True(MissionExplosionSyncCore.CanStartFire(fires, new Vec3F(30, 0, 0)));
            for (int i = 1; i < MissionExplosionSyncCore.MaxActiveFires; i++) fires.Add(new Vec3F(i * 100f, 0, 0));
            Assert.False(MissionExplosionSyncCore.CanStartFire(fires, new Vec3F(5000, 0, 0)));
        }

        [Fact]
        public void Router_RelaysHostExplosionsToPartnersOnly_ValidatedAndRateLimited()
        {
            var (router, t, _, advance) = MissionPropSyncTests.NewSession();
            object[] ok = new ExplosionSyncMessage(10f, 20f, 30f, 2, false).Encode();

            router.HandleExplosionSync(2, ok);   // a Partner cannot push explosions
            router.HandleExplosionSync(99, ok);  // unknown peer
            Assert.Empty(t.Sent);

            router.HandleExplosionSync(1, new object[] { "junk" });
            Assert.Empty(t.Sent);

            router.HandleExplosionSync(1, ok);
            Assert.Equal(new[] { 2, 3 }, t.Sent.Where(e => e.EventId == CoopEvents.ExplosionSync).Select(e => e.ClientId).OrderBy(i => i).ToArray());
            Assert.True(ExplosionSyncMessage.TryDecode(t.Sent[0].Args, out ExplosionSyncMessage m));
            Assert.Equal(2, m.ExplosionType);

            router.HandleExplosionSync(1, ok);   // same instant: rate limited
            Assert.Equal(2, t.Sent.Count);
            advance(MissionExplosionSyncCore.ServerMinIntervalMs + 10);
            router.HandleExplosionSync(1, ok);
            Assert.Equal(4, t.Sent.Count);
        }

        [Fact]
        public void EventId_IsUnique()
        {
            Assert.Equal(0x5343001D, CoopEvents.ExplosionSync);
            Assert.NotEqual(CoopEvents.MissionPropHit, CoopEvents.ExplosionSync);
        }

        [Theory]
        [InlineData(false, true, false, true, 0.5f, false)]   // driven by the other player: always collides
        [InlineData(false, false, true, true, 0.5f, false)]   // any occupant: always collides
        [InlineData(true, false, false, true, 0.5f, false)]   // Wingman ride: always collides
        [InlineData(false, false, false, false, 0.5f, false)] // different model: always collides
        [InlineData(false, false, false, true, 5.0f, false)]  // empty but not overlapping
        [InlineData(false, false, false, true, 0.5f, true)]   // empty overlapping clone about to be purged
        public void CollisionIsOnlyDisabledForEmptyOverlappingDuplicates(
            bool wingman, bool remotePlayer, bool occupant, bool sameModel, float dist, bool expected)
        {
            Assert.Equal(expected, DuplicateVehiclePolicy.ShouldDisableCollisionThisFrame(wingman, remotePlayer, occupant, sameModel, dist, 2.0f));
        }

        [Theory]
        [InlineData(true, 0.5f, true, false)]   // Partner's driven car NEVER loses collision
        [InlineData(false, 1.0f, false, false)] // Different vehicle models ALWAYS collide (no phasing into traffic)
        [InlineData(true, 2.5f, false, false)]  // Same model in adjacent lane (>1.8m): still collides
        [InlineData(true, 1.2f, false, true)]   // Exact same-model stacked overlap (non-driven): 1-frame shield
        public void RemoteVehicleCollisionShield_NeverGhostsDrivenOrDistinctVehicles(
            bool sameModel, float dist, bool localDriven, bool expected)
        {
            Assert.Equal(expected, DuplicateVehiclePolicy.ShouldShieldOverlappingRemotePairThisFrame(sameModel, dist, localDriven));
        }
    }
}
