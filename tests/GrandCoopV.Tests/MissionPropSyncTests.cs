using System;
using System.Collections.Generic;
using System.Linq;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class MissionPropSyncTests
    {
        private static MissionPropEntry Prop(int id, float x = 10f, float y = 20f, float z = 30f, int hp = 1000, int flags = 3)
            => new MissionPropEntry(id, 0x1234ABCD, x, y, z, 1.5f, -2.5f, 90f, hp, flags);

        [Fact]
        public void Codec_RoundTripsEntries_AndEmptyClears()
        {
            var entries = new List<MissionPropEntry> { Prop(11), Prop(-12, hp: 50, flags: 1) };
            Assert.True(MissionPropSnapshotCodec.TryDecode(MissionPropSnapshotCodec.Encode(entries), out List<MissionPropEntry> dec));
            Assert.Equal(2, dec.Count);
            Assert.Equal(11, dec[0].Id);
            Assert.Equal(0x1234ABCD, dec[0].ModelHash);
            Assert.Equal(10f, dec[0].X, 2);
            Assert.Equal(-2.5f, dec[0].Ry, 1);
            Assert.True(dec[0].IsVisible && dec[0].IsStationary && !dec[0].IsWorldDynamic);
            Assert.Equal(-12, dec[1].Id);
            Assert.Equal(50, dec[1].Health);
            Assert.False(dec[1].IsVisible);

            var dyn = new List<MissionPropEntry> { Prop(99, flags: MissionPropFlags.Visible | MissionPropFlags.WorldDynamic) };
            Assert.True(MissionPropSnapshotCodec.TryDecode(MissionPropSnapshotCodec.Encode(dyn), out List<MissionPropEntry> dynDec));
            Assert.Single(dynDec);
            Assert.True(dynDec[0].IsWorldDynamic && dynDec[0].IsVisible && !dynDec[0].IsStationary);

            Assert.True(MissionPropSnapshotCodec.TryDecode(MissionPropSnapshotCodec.Encode(new List<MissionPropEntry>()), out List<MissionPropEntry> empty));
            Assert.Empty(empty);
        }

        [Fact]
        public void Codec_CapsAt32_AndSkipsMalformedRows()
        {
            var many = Enumerable.Range(1, 80).Select(i => Prop(i)).ToList();
            Assert.True(MissionPropSnapshotCodec.TryDecode(MissionPropSnapshotCodec.Encode(many), out List<MissionPropEntry> dec));
            Assert.Equal(MissionPropSnapshotCodec.MaxProps, dec.Count);

            string payload = "5,1,1,2,3,0,0,0,10,3;garbage;6,1,NaN,2,3,0,0,0,10,3;0,1,1,2,3,0,0,0,10,3;7,2,4,5,6,0,0,0,20,2";
            Assert.True(MissionPropSnapshotCodec.TryDecode(new object[] { payload }, out List<MissionPropEntry> partial));
            Assert.Equal(new[] { 5, 7 }, partial.Select(e => e.Id).ToArray());
        }

        [Fact]
        public void Codec_RejectsWrongTypeAndOversizedPayload()
        {
            Assert.False(MissionPropSnapshotCodec.TryDecode(new object[] { 42 }, out _));
            Assert.False(MissionPropSnapshotCodec.TryDecode(null, out _));
            Assert.False(MissionPropSnapshotCodec.TryDecode(new object[] { new string('1', MissionPropSnapshotCodec.MaxPayloadChars + 1) }, out _));
        }

        [Fact]
        public void HitMessage_ClientAndStampedFormsRoundTrip_AndRejectGarbage()
        {
            var fromClient = new MissionPropHitMessage(0, 77, unchecked((int)0x83BF0278), 1f, 2f, 3f);
            Assert.True(MissionPropHitMessage.TryDecodeFromClient(fromClient.EncodeFromClient(), 9, out MissionPropHitMessage m));
            Assert.Equal(9, m.SenderId);
            Assert.Equal(77, m.PropId);

            Assert.True(MissionPropHitMessage.TryDecode(m.Encode(), out MissionPropHitMessage stamped));
            Assert.Equal(9, stamped.SenderId);
            Assert.Equal(unchecked((int)0x83BF0278), stamped.WeaponHash);
            Assert.Equal(3f, stamped.Z);

            Assert.False(MissionPropHitMessage.TryDecodeFromClient(new object[] { 0, 1, 1f, 2f, 3f }, 1, out _));
            Assert.False(MissionPropHitMessage.TryDecodeFromClient(new object[] { 5, 1, float.NaN, 2f, 3f }, 1, out _));
            Assert.False(MissionPropHitMessage.TryDecodeFromClient(new object[] { 5 }, 1, out _));
        }

        [Fact]
        public void TakeNearest_KeepsClosestInOrder()
        {
            var items = new List<KeyValuePair<float, MissionPropEntry>>();
            for (int i = 0; i < 40; i++) items.Add(new KeyValuePair<float, MissionPropEntry>(100f - i, Prop(i + 1)));
            List<MissionPropEntry> top = MissionPropSyncCore.TakeNearest(items);
            Assert.Equal(32, top.Count);
            Assert.Equal(40, top[0].Id);
            Assert.Equal(9, top[31].Id);
        }

        [Fact]
        public void ScanPolicy_WideDuringMission_TightInFreeRoam()
        {
            Assert.Equal(MissionPropSyncCore.ScanRadius, MissionPropSyncCore.GetScanRadius(true));
            Assert.Equal(450f, MissionPropSyncCore.GetScanRadius(true));
            Assert.Equal(MissionPropSyncCore.FreeRoamScanRadius, MissionPropSyncCore.GetScanRadius(false));
            Assert.Equal(85f, MissionPropSyncCore.GetScanRadius(false));

            Assert.Equal(MissionPropSnapshotCodec.MaxProps, MissionPropSyncCore.GetMaxMissionProps(true));
            Assert.Equal(32, MissionPropSyncCore.GetMaxMissionProps(true));
            Assert.Equal(MissionPropSyncCore.FreeRoamMaxProps, MissionPropSyncCore.GetMaxMissionProps(false));
            Assert.Equal(16, MissionPropSyncCore.GetMaxMissionProps(false));
        }

        [Fact]
        public void ShouldSend_OnlyOnChangeHeartbeatOrSingleClear()
        {
            var a = new List<MissionPropEntry> { Prop(1), Prop(2) };
            var same = new List<MissionPropEntry> { Prop(1, x: 10.05f), Prop(2) };
            var moved = new List<MissionPropEntry> { Prop(1, x: 11f), Prop(2) };
            var hurt = new List<MissionPropEntry> { Prop(1, hp: 10), Prop(2) };
            var none = new List<MissionPropEntry>();

            Assert.True(MissionPropSyncCore.ShouldSend(none, a, 0));
            Assert.False(MissionPropSyncCore.ShouldSend(a, same, 400));
            Assert.True(MissionPropSyncCore.ShouldSend(a, same, MissionPropSyncCore.HeartbeatMs));
            Assert.True(MissionPropSyncCore.ShouldSend(a, moved, 0));
            Assert.True(MissionPropSyncCore.ShouldSend(a, hurt, 0));
            Assert.True(MissionPropSyncCore.ShouldSend(a, new List<MissionPropEntry> { Prop(1) }, 0));

            // mission ended: clear once, then stay quiet
            Assert.True(MissionPropSyncCore.ShouldSend(a, none, 0));
            Assert.False(MissionPropSyncCore.ShouldSend(none, none, 99999));
        }

        [Fact]
        public void HealthIsOnlyCopiedWhenPositiveAndDifferent()
        {
            Assert.True(MissionPropSyncCore.ShouldApplyHealth(500, 1000));
            Assert.False(MissionPropSyncCore.ShouldApplyHealth(0, 1000));
            Assert.False(MissionPropSyncCore.ShouldApplyHealth(1000, 1000));
        }

        [Fact]
        public void ShouldUpdateBoundWorldProp_DetectsScriptedShutterSlidesAndWrappedAngles()
        {
            // Prologue bank garage shutter sliding up from z=82.5 -> z=84.0
            var raisedShutter = new MissionPropEntry(421932, unchecked((int)0xB297281Bu), 5320.6f, -5188.5f, 84.0f, 0f, 0f, 90f, 1000, 3);
            Assert.True(MissionPropSyncCore.ShouldUpdateBoundWorldProp(5320.6f, -5188.5f, 82.5f, 0f, 0f, 90f, raisedShutter));

            // Stationary prop within 8cm & 2 deg stays untouched
            Assert.False(MissionPropSyncCore.ShouldUpdateBoundWorldProp(5320.62f, -5188.51f, 84.02f, 0.5f, -0.5f, 91.0f, raisedShutter));

            // Wrapped yaw (359 deg vs 0.5 deg = 1.5 deg diff) stays untouched; 10 deg door swing updates
            var doorTarget = new MissionPropEntry(780588, unchecked((int)0x7A4789EEu), 5320.6f, -5188.6f, 82.5f, 0f, 0f, 0.5f, 1000, 3);
            Assert.False(MissionPropSyncCore.ShouldUpdateBoundWorldProp(5320.6f, -5188.6f, 82.5f, 0f, 0f, 359f, doorTarget));
            Assert.True(MissionPropSyncCore.ShouldUpdateBoundWorldProp(5320.6f, -5188.6f, 82.5f, 0f, 0f, 349f, doorTarget));
        }

        [Fact]
        public void ShouldReportMirrorHit_BlocksStreamOutAndVehicleBumpsWithoutRecentShot()
        {
            // Streamed-out container at 160m with no recent shot MUST NEVER fire a bullet on Host
            Assert.False(MissionPropSyncCore.ShouldReportMirrorHit(
                propGone: true, damagedByLocalPed: false, damagedByWeapon: false,
                healthDropped: false, msSinceLocalShot: 10000, distanceToProp: 160f));

            // Vehicle bump / gravity health drop with no recent shot MUST NEVER fire a bullet on Host
            Assert.False(MissionPropSyncCore.ShouldReportMirrorHit(
                propGone: false, damagedByLocalPed: true, damagedByWeapon: false,
                healthDropped: true, msSinceLocalShot: 5000, distanceToProp: 15f));

            // Partner genuinely shooting a destructible mission prop (e.g. Cletus dish) STILL relays cleanly
            Assert.True(MissionPropSyncCore.ShouldReportMirrorHit(
                propGone: false, damagedByLocalPed: true, damagedByWeapon: true,
                healthDropped: true, msSinceLocalShot: 120, distanceToProp: 45f));

            // Partner shooting a brittle prop that shatters (propGone) within 450ms STILL relays cleanly
            Assert.True(MissionPropSyncCore.ShouldReportMirrorHit(
                propGone: true, damagedByLocalPed: false, damagedByWeapon: false,
                healthDropped: false, msSinceLocalShot: 200, distanceToProp: 80f));
        }

        [Fact]
        public void HitShot_StartsOnShooterSide1p5mAwayAndEndsPastTheCentre()
        {
            var center = new Vec3F(100f, 200f, 50f);
            MissionPropShot s = MissionPropSyncCore.PlanHitShot(center, new Vec3F(100f, 180f, 50f), true, new Vec3F(100f, 199f, 50f));
            Assert.Equal(198.5f, s.Start.Y, 3);
            Assert.Equal(200.4f, s.End.Y, 3);
            Assert.Equal(100f, s.Start.X, 3);

            // no shooter ped: direction comes from the reported hit point
            MissionPropShot h = MissionPropSyncCore.PlanHitShot(center, Vec3F.Zero, false, new Vec3F(98f, 200f, 50f));
            Assert.Equal(98.5f, h.Start.X, 3);
            Assert.Equal(100.4f, h.End.X, 3);

            // degenerate input never produces NaN
            MissionPropShot d = MissionPropSyncCore.PlanHitShot(center, Vec3F.Zero, false, center);
            Assert.False(float.IsNaN(d.Start.Y) || float.IsNaN(d.End.Y));
        }

        [Fact]
        public void HitWeapon_FallsBackToPistolWhenInvalid()
        {
            Assert.Equal(MissionPropSyncCore.DefaultHitWeapon, MissionPropSyncCore.ResolveHitWeapon(0, false));
            int carbine = unchecked((int)0x83BF0278u);
            Assert.Equal(carbine, MissionPropSyncCore.ResolveHitWeapon(carbine, true));
        }

        [Fact]
        public void RateGate_BlocksBurstsPerSenderOnly()
        {
            var gate = new PerSenderRateGate();
            Assert.True(gate.TryAcquire(1, 1000, 100));
            Assert.False(gate.TryAcquire(1, 1050, 100));
            Assert.True(gate.TryAcquire(2, 1050, 100));
            Assert.True(gate.TryAcquire(1, 1100, 100));
        }

        // ---------------- server relay ----------------
        internal sealed class Transport : IServerSessionTransport
        {
            public readonly Dictionary<int, ConnectedPeerInfo> Peers = new Dictionary<int, ConnectedPeerInfo>();
            public readonly List<(int ClientId, int EventId, object[] Args)> Sent = new List<(int, int, object[])>();

            public List<ConnectedPeerInfo> SnapshotReadyPeers(int? excludeClientId = null)
                => Peers.Values.Where(p => !excludeClientId.HasValue || p.Id != excludeClientId.Value).OrderBy(p => p.Id).ToList();
            public void SendToClient(int clientId, int eventId, params object[] args) => Sent.Add((clientId, eventId, args));
            public void SendToClients(IReadOnlyList<int> ids, int eventId, params object[] args)
            {
                foreach (int id in ids) Sent.Add((id, eventId, args));
            }
            public void LogInfo(string message) { }
            public void LogWarning(string message) { }
        }

        internal static (ServerSessionRouter Router, Transport T, Func<long> Clock, Action<long> Advance) NewSession()
        {
            long now = 0;
            var t = new Transport();
            var router = new ServerSessionRouter(t, new ServerSessionSettings { PreferLocalhostHost = true, AutoAssignFirstHost = true }, null, () => now);
            for (int id = 1; id <= 3; id++)
            {
                t.Peers[id] = new ConnectedPeerInfo { Id = id, Username = "P" + id, IsLocalhost = id == 1 };
                router.HandleClientHello(t.Peers[id], new ClientHelloMessage(CoopVersion.ProtocolVersion, "H" + id).Encode(), out _);
            }
            t.Sent.Clear();
            return (router, t, () => now, ms => now += ms);
        }

        [Fact]
        public void Router_RelaysHostSnapshotsToPartnersOnly_AndDropsNonHostSnapshots()
        {
            var (router, t, _, _) = NewSession();
            Assert.Equal(1, router.CurrentHostId);
            object[] snap = MissionPropSnapshotCodec.Encode(new List<MissionPropEntry> { Prop(5) });

            router.HandleMissionPropSync(2, snap); // a Partner must not be able to push props at the Host
            Assert.Empty(t.Sent);

            router.HandleMissionPropSync(99, snap); // unknown / unaccepted peer
            Assert.Empty(t.Sent);

            router.HandleMissionPropSync(1, snap);
            Assert.Equal(new[] { 2, 3 }, t.Sent.Where(e => e.EventId == CoopEvents.MissionPropSync).Select(e => e.ClientId).OrderBy(i => i).ToArray());
            Assert.True(MissionPropSnapshotCodec.TryDecode(t.Sent[0].Args, out List<MissionPropEntry> dec));
            Assert.Equal(5, dec[0].Id);
        }

        [Fact]
        public void Router_ForwardsPartnerHitsToHostOnly_StampedAndRateLimited()
        {
            var (router, t, _, advance) = NewSession();
            object[] hit = new MissionPropHitMessage(0, 55, 0x1B06D571, 1f, 2f, 3f).EncodeFromClient();

            router.HandleMissionPropHit(1, hit); // Host cannot hit itself through the relay
            router.HandleMissionPropHit(99, hit);
            Assert.Empty(t.Sent);

            router.HandleMissionPropHit(2, hit);
            Assert.Single(t.Sent);
            Assert.Equal(1, t.Sent[0].ClientId);
            Assert.Equal(CoopEvents.MissionPropHit, t.Sent[0].EventId);
            Assert.True(MissionPropHitMessage.TryDecode(t.Sent[0].Args, out MissionPropHitMessage m));
            Assert.Equal(2, m.SenderId);
            Assert.Equal(55, m.PropId);

            router.HandleMissionPropHit(2, hit); // same instant: rate limited
            Assert.Single(t.Sent);
            advance(200);
            router.HandleMissionPropHit(2, hit);
            Assert.Equal(2, t.Sent.Count);

            router.HandleMissionPropHit(3, new object[] { "junk" });
            Assert.Equal(2, t.Sent.Count);
        }

        [Fact]
        public void ReplacedGateColumnAndSlideBindRange_CoverUnionDepositoryLiftingShutter()
        {
            // Union Depository mission shutter rises +4.2m vertically above static prop_sec_gate_01d at (-72.8, -682.3, 32.9)
            Assert.True(MissionPropSyncCore.IsWithinReplacedGateColumn(-72.8f, -682.3f, 37.1f, -72.8f, -682.3f, 32.9f));
            Assert.True(MissionPropSyncCore.IsWithinExistingWorldBindRange(-72.8f, -682.3f, 32.9f, -72.8f, -682.3f, 37.1f));

            // Neighboring gate 5m away horizontally is NOT hidden or mistakenly bound
            Assert.False(MissionPropSyncCore.IsWithinReplacedGateColumn(-72.8f, -682.3f, 37.1f, -67.5f, -682.3f, 32.9f));
            Assert.False(MissionPropSyncCore.IsWithinExistingWorldBindRange(-67.5f, -682.3f, 32.9f, -72.8f, -682.3f, 37.1f));

            // Too far vertically (>6.5m) is rejected
            Assert.False(MissionPropSyncCore.IsWithinReplacedGateColumn(-72.8f, -682.3f, 40.5f, -72.8f, -682.3f, 32.9f));
        }

        [Fact]
        public void FilterForCutscene_PreservesFerrisWheelGondolasAndDropsOtherProps()
        {
            var gondola = new MissionPropEntry(1, MissionPropSyncCore.FerrisCarModelHash, -1664f, -1135f, 18f, 0f, 0f, 0f, 1000, 3);
            var wheel = new MissionPropEntry(2, MissionPropSyncCore.FerrisWheelModelHash, -1664f, -1128f, 18f, 0f, 0f, 0f, 1000, 3);
            var crate = Prop(3);

            List<MissionPropEntry> kept = MissionPropSyncCore.FilterForCutscene(new[] { gondola, crate, wheel });
            Assert.Equal(2, kept.Count);
            Assert.Equal(1, kept[0].Id);
            Assert.Equal(2, kept[1].Id);
            Assert.True(MissionPropSyncCore.ShouldPreserveDuringCutscene(MissionPropSyncCore.FerrisCarModelHash));
            Assert.False(MissionPropSyncCore.ShouldPreserveDuringCutscene(0x1234ABCD));
        }
    }
}
