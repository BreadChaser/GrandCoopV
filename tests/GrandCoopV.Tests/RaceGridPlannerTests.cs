using System;
using System.Collections.Generic;
using System.Linq;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class RaceGridPlannerTests
    {
        private static readonly Vec3F Anchor = new Vec3F(500, 250, 22);
        private static readonly GridBounds Lane = new GridBounds(10, 10, 10, 4);

        private static IReadOnlyList<RaceGridSlot> Plan(float heading, int[] peers,
            GridFootprint[] obstacles = null, Func<Vec3F, RaceMedium, GridSurfaceSample?> surface = null,
            bool clear = true, RaceMedium medium = RaceMedium.Road, int vehicleClass = 6, int capacity = 3)
        {
            var host = new GridFootprint(Anchor, heading, 1, 2);
            var rival = new GridFootprint(Anchor + RaceGeometry.Right(heading) * 3.25f, heading, 1, 2);
            bool vehicle = PlayTogetherProfileCatalog.NeedsVehicle(medium);
            return RaceGridPlanner.Plan(Anchor, heading, Lane, new[] { host, rival }, obstacles ?? Array.Empty<GridFootprint>(),
                peers.Select(peer => new RaceGridRequest(peer, vehicle ? -321 : 0, vehicleClass, medium, 1.2f, 2.1f)),
                surface ?? ((p, m) => new GridSurfaceSample(RaceSurface.Dry, p.Z, 0.99f)),
                _ => clear, capacity);
        }

        [Theory]
        [InlineData(0f)]
        [InlineData(359.9f)]
        [InlineData(90f)]
        [InlineData(218.7f)]
        public void HostLamarAndOnePartnerHaveThreeSpacedPositions(float heading)
        {
            var slot = Assert.Single(Plan(heading, new[] { 44 }));
            Assert.Equal(1, slot.Slot);
            Assert.Equal(44, slot.Request.Peer);
            var host = new GridFootprint(Anchor, heading, 1, 2);
            var rival = new GridFootprint(Anchor + RaceGeometry.Right(heading) * 3.25f, heading, 1, 2);
            Assert.False(slot.Footprint.Overlaps(host, 1.25f, 2));
            Assert.False(slot.Footprint.Overlaps(rival, 1.25f, 2));
        }

        [Fact]
        public void SortsPeerIdsAndEnforcesCapacityIncludingRetiringRides()
        {
            var slots = Plan(0, new[] { 24, -5, 31, -5, 18 }, capacity: 2);
            Assert.Equal(new[] { -5, 18 }, slots.Select(s => s.Request.Peer));
            Assert.Equal(new[] { 1, 2 }, slots.Select(s => s.Slot));
            Assert.Empty(Plan(0, new[] { 24 }, capacity: 0));
            Assert.False(slots[0].Footprint.Overlaps(slots[1].Footprint, 1.25f, 2));
        }

        [Fact]
        public void RejectsBlockedSlotAndUnresolvedClearance()
        {
            var initial = Assert.Single(Plan(0, new[] { 1 }));
            var blocked = Assert.Single(Plan(0, new[] { 1 }, obstacles: new[] { initial.Footprint }));
            Assert.False(blocked.Footprint.Overlaps(initial.Footprint));
            Assert.Empty(Plan(0, new[] { 1 }, clear: false));
            Assert.Empty(Plan(0, new[] { 1 }, obstacles: new[] { new GridFootprint(Anchor, 33, 50, 50) }));
        }

        [Fact]
        public void RejectsSlopeStackedSurfacesAndMismatchedMedia()
        {
            Assert.Empty(Plan(0, new[] { 1 }, surface: (p, m) => new GridSurfaceSample(RaceSurface.Dry, p.Z, 0.8f)));
            Assert.Empty(Plan(0, new[] { 1 }, surface: (p, m) => new GridSurfaceSample(RaceSurface.Dry, p.Z + 2f, 1f)));
            Assert.Empty(Plan(0, new[] { 1 }, medium: RaceMedium.Water, vehicleClass: 14));
            Assert.Empty(Plan(0, new[] { 1 }, vehicleClass: 14));
            Assert.Empty(Plan(0, new[] { 1 }, medium: RaceMedium.Cycle, vehicleClass: 8));
            Assert.Single(Plan(0, new[] { 1 }, medium: RaceMedium.Foot, vehicleClass: -1));
            Assert.Single(Plan(0, new[] { 1 }, medium: RaceMedium.Cycle, vehicleClass: 13));
            Assert.Single(Plan(0, new[] { 1 }, vehicleClass: 8));
        }

        [Fact]
        public void WaterGridRequiresFiveConsistentDepthSamples()
        {
            Assert.Empty(Plan(0, new[] { 1 }, medium: RaceMedium.Water, vehicleClass: 14,
                surface: (p, m) => new GridSurfaceSample(RaceSurface.Water, p.Z, 1, 0.6f)));
            Assert.Single(Plan(0, new[] { 1 }, medium: RaceMedium.Water, vehicleClass: 14,
                surface: (p, m) => new GridSurfaceSample(RaceSurface.Water, p.Z, 1, 2f)));
            var box = new GridFootprint(Anchor, 0, 1, 2);
            Assert.False(RaceGridPlanner.TrySurface(box, RaceMedium.Road,
                (p, m) => new GridSurfaceSample(RaceSurface.Dry, p.Z + (p.X > Anchor.X ? 1f : 0f), 1),
                0, out _));
        }
    }
}
