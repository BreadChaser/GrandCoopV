using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class PlayTogetherProtocolTests
    {
        [Theory]
        [InlineData(PlayTogetherOp.Session, "1,2", "0,2")]
        [InlineData(PlayTogetherOp.SetMode, "0", "3")]
        [InlineData(PlayTogetherOp.Attempt, "1,1,1,2,9,0,2,0", "1,1,1,2,9,0,129,0")]
        [InlineData(PlayTogetherOp.Grid, "-8,1,-19,-2147483648,1,120000,-120000,30000,3599,4000", "-8,1,55,0,0,0,0,0,0,200")]
        [InlineData(PlayTogetherOp.Gates, "9,1,1;1,-120000,120000,-30000,3599,-900,500,500,1,0;2,0,22,0,0,0,10,5,1,1",
            "9,1,1;2,0,22,0,0,0,10,5,1,1")]
        [InlineData(PlayTogetherOp.Standings, "1000,2;0,0,-3,2,1,1,0;1,1,-8,1,2,1,0;16,2,0,1,3,1,0",
            "1000,2;0,0,-3,2,1,1,0;1,1,-3,1,2,1,0")]
        [InlineData(PlayTogetherOp.Progress, "1,2,400,-19,0,0,0", "1,2,400,-19,0,0,30001")]
        [InlineData(PlayTogetherOp.Objectives, "1;4,1,-65,-39,0,0,0,30,5;5,0,0,0,0,0,0,30,8", "1;4,1,-65,-39,0,0,0,30,3")]
        [InlineData(PlayTogetherOp.Contact, "65535,0,0,-5", "65536,0,0,-5")]
        [InlineData(PlayTogetherOp.Result, "0;0,-3,2,3000,0;1,-8,1,2000,300", "0;1,-8,1,2000,301")]
        [InlineData(PlayTogetherOp.Recover, "121,8", "122,8")]
        [InlineData(PlayTogetherOp.Recap, "2,1,-3;-3,1,1,1,0,0,0;-8,0,0,0,1,0,0", "0,0,0;-3,1,0,0,0,0,0")]
        [InlineData(PlayTogetherOp.PartnerDowned, "0", "1")]
        public void StrictRoundTripAndMalformedPayloadsForEveryOperation(PlayTogetherOp op, string good, string bad)
        {
            int attempt = op == PlayTogetherOp.Session || op == PlayTogetherOp.SetMode || op == PlayTogetherOp.PartnerDowned ? 0 : 4;
            int seq = op == PlayTogetherOp.Session ? 0 : 1;
            object[] data = { 1, (int)op, -3, 1, 2, attempt, seq, good };
            Assert.True(PlayTogetherMessage.TryDecode(data, out var msg));
            Assert.Equal(data, msg.Encode());
            Assert.False(PlayTogetherMessage.TryDecode(data.Take(7).ToArray(), out _));
            Assert.False(PlayTogetherMessage.TryDecode(data.Concat(new object[] { 0 }).ToArray(), out _));
            data[7] = bad;
            Assert.False(PlayTogetherMessage.TryDecode(data, out _));
            data[7] = good + " ";
            Assert.False(PlayTogetherMessage.TryDecode(data, out _));
            data[7] = "١" + good;
            Assert.False(PlayTogetherMessage.TryDecode(data, out _));
            data[7] = good;
            data[4] = 2L;
            Assert.False(PlayTogetherMessage.TryDecode(data, out _));
            data[4] = 2;
            data[3] = int.MaxValue;
            Assert.False(PlayTogetherMessage.TryDecode(data, out _));
            data[3] = 1;
            data[0] = 2;
            Assert.False(PlayTogetherMessage.TryDecode(data, out _));
        }

        [Fact]
        public void HelloTailUsesBoxedIntAndLegacyEncodingIsIdentical()
        {
            var legacy = new object[] { 56, "HASH" };
            Assert.True(ClientHelloMessage.TryDecode(legacy, out var older));
            Assert.False(older.SupportsPlayTogether);
            Assert.Equal(legacy, older.Encode());
            Assert.True(ClientHelloMessage.TryDecode(new object[] { 56, "hash", 1 }, out var newer));
            Assert.True(newer.SupportsPlayTogether);
            Assert.Equal(new object[] { 56, "HASH", 1 }, newer.Encode());
            Assert.True(ClientHelloMessage.TryDecode(new object[] { 56, "hash", "1" }, out var coerced));
            Assert.False(coerced.SupportsPlayTogether);
        }

        [Fact]
        public void NumericOverflowUnknownOpAndOversizedPayloadRejectBeforeParsing()
        {
            object[] data = { 1, 9, 0, 1, 1, 1, 1, "1,99999999999,0,0" };
            Assert.False(PlayTogetherMessage.TryDecode(data, out _));
            data[7] = new string('1', 851);
            Assert.False(PlayTogetherMessage.TryDecode(data, out _));
            data[1] = 14;
            data[7] = "1,2,3,4";
            Assert.False(PlayTogetherMessage.TryDecode(data, out _));
        }

        [Fact]
        public void GatesAssembleAnOutOfOrderFrontierAndRejectChanges()
        {
            var scope = new PlayTogetherScope(1, 2, 1);
            var route = new RaceRouteBuffer(8, 2);
            PlayTogetherMessage Chunk(int ordinal, int y, int finish)
            {
                Assert.True(PlayTogetherMessage.TryDecode(PlayTogetherMessage.Encode(PlayTogetherOp.Gates, 1, scope, ordinal,
                    new[] { 8, ordinal, 1 }, new[] { ordinal, 0, y, 0, 0, 0, 40, 25, 1, finish }), out var msg));
                return msg;
            }

            Assert.True(route.Append(Chunk(2, 100, 1)));
            Assert.Null(route.Gate(2));
            Assert.False(route.Full);
            Assert.True(route.Append(Chunk(1, 0, 0)));
            Assert.True(route.Append(Chunk(2, 100, 1)));
            Assert.True(route.Full);
            Assert.False(route.Append(Chunk(2, 90, 1)));
            Assert.Equal(10f, route.Gate(2).Value.Position.Y);
        }

        [Fact]
        public void LegacyHostAndReadyMismatchNeverAcquireTheFeature()
        {
            var world = new Session();
            world.Join(1, 0);
            var join = Assert.Single(world.Join(2, 1));
            Assert.Equal(2, join.Peer);
            Assert.Equal(new[] { 0, 1 }, join.Message[0]);
            Assert.Empty(world.Join(3, 1, 55));
            world.Send(3, PlayTogetherOp.Recover, join.Message.Scope, 1, new[] { 0, 0 });
            world.Send(2, PlayTogetherOp.SetMode, join.Message.Scope, 1, new[] { 2 });
            Assert.Empty(world.FeatureEvents());
        }

        [Fact]
        public void AuthorityScopeRatesRecoveryAndFailoverAreEnforced()
        {
            var world = Session.Modern();
            var scope = world.Enable();
            world.Send(1, PlayTogetherOp.Attempt, scope, 1, Stage);
            world.FeatureEvents();
            world.Send(1, PlayTogetherOp.Grid, scope, 1, Grid(2, 1, -77));
            var grid = Assert.Single(world.FeatureEvents());
            Assert.True(grid.Unicast);
            Assert.Equal(2, grid.Peer);
            world.Send(1, PlayTogetherOp.Grid, scope, 2, Grid(4, 2, -78));
            world.Send(1, PlayTogetherOp.Grid, scope, 3, Grid(3, 1, -79));
            world.Send(2, PlayTogetherOp.Grid, scope, 4, Grid(3, 2, -78));
            Assert.Empty(world.FeatureEvents());
            world.Send(2, PlayTogetherOp.Progress, scope, 1, new[] { 1, 0, 100, -77, 0, 0, 0 });
            var progress = Assert.Single(world.FeatureEvents());
            Assert.True(progress.Unicast);
            Assert.Equal(1, progress.Peer);
            Assert.Equal(2, progress.Message.Sender);

            world.Send(1, PlayTogetherOp.Gates, scope, 2, GateHead(2), Gate(2));
            world.Send(1, PlayTogetherOp.Gates, scope, 1, GateHead(1), Gate(1));
            Assert.Equal(6, world.FeatureEvents().Length);
            world.Send(3, PlayTogetherOp.Recover, scope, 1, new[] { 1, 1 });
            world.Send(3, PlayTogetherOp.Recover, scope, 2, new[] { 2, 1 });
            var replay = world.FeatureEvents().Where(e => e.Message.Op == PlayTogetherOp.Gates).ToArray();
            Assert.Equal(1, Assert.Single(replay).Message[0][1]);
            Assert.Equal(3, replay[0].Peer);
            Assert.True(replay[0].Unicast);

            world.Router.HandleHostSwap(3, new object[] { "CLAIM" });
            var sessions = world.FeatureEvents();
            Assert.Equal(3, sessions.Length);
            Assert.All(sessions, newHost =>
            {
                Assert.Equal(3, newHost.Message.Sender);
                Assert.Equal(scope.Epoch + 1, newHost.Message.Scope.Epoch);
                Assert.Equal(1, newHost.Message.Scope.Revision);
            });
            world.Send(3, PlayTogetherOp.Result, scope, 1, SagaResult);
            Assert.Empty(world.FeatureEvents());
            world.Router.HandleHostSwap(1, new object[] { "CLAIM" });
            Assert.All(world.FeatureEvents(), oldHost => Assert.Equal(scope.Epoch + 2, oldHost.Message.Scope.Epoch));
        }

        [Fact]
        public void StaleAttemptExpiresAndOnlyNextAttemptCanOpen()
        {
            var world = Session.Modern();
            var scope = world.Enable();
            world.Send(1, PlayTogetherOp.Attempt, scope, 1, Stage);
            world.FeatureEvents();
            world.Now += PlayTogetherSessionPolicy.ServerLeaseMs;
            world.Router.MaintainPlayTogether();
            world.Send(1, PlayTogetherOp.Attempt, scope, 2, Running);
            world.Send(2, PlayTogetherOp.Recover, scope, 1, new[] { 0, 0 });
            var stale = Assert.Single(world.FeatureEvents().Where(e => e.Message.Op == PlayTogetherOp.Attempt));
            Assert.Equal(RacePhase.Aborted, stale.Message.Attempt.Phase);
            var second = new PlayTogetherScope(scope.Epoch, scope.Revision, 2);
            world.Send(1, PlayTogetherOp.Attempt, second, 1, Stage);
            Assert.Equal(3, world.FeatureEvents().Length);
        }

        [Theory]
        [InlineData(600, 850, 300)]
        [InlineData(-1, -1, 0)]
        [InlineData(2147483600, 2147483647, 47)]
        public void ConcurrentFinishReplayAndWalletSpendSettleAtMostOnce(int balance, int expected, int credit)
        {
            var world = Session.Modern();
            var scope = world.StartRace(balance);
            world.Send(1, PlayTogetherOp.Result, scope, 1, new[] { new[] { 0 }, new[] { 1, 2, 1, 900, 200 } });
            Assert.Empty(world.FeatureEvents());
            world.Now += 400;
            Parallel.Invoke(
                () => world.Send(1, PlayTogetherOp.Result, scope, 2, SagaResult),
                () => world.Send(1, PlayTogetherOp.Result, scope, 2, SagaResult),
                () => { if (balance == 600) world.Router.HandleCoopCmd(2, "p2", new WalletSpendMessage(3, 50).Encode()); });
            Assert.Equal(expected, world.Router.CurrentWalletBalance);
            var results = world.FeatureEvents();
            Assert.Equal(4, results.Length);
            Assert.All(results, packet => Assert.Equal(credit, packet.Message[2][4]));
            var late = world.Join(12, 1);
            Assert.Contains(late, packet => packet.Message.Op == PlayTogetherOp.Result && packet.Message[2][4] == credit);
        }

        private static readonly int[] Stage = { 1, 1, 1, 2, 8, 0, 2, 0 };
        private static readonly int[] Running = { 2, 1, 1, 2, 8, 100, 2, 0 };
        private static readonly int[][] SagaResult = { new[] { 0 }, new[] { 0, 1, 2, 1000, 0 },
            new[] { 1, 2, 1, 900, 0 }, new[] { 16, 0, 3, 1100, 0 } };
        private static int[] GateHead(int n) => new[] { 8, n, 1 };
        private static int[] Gate(int n) => new[] { n, 0, 10 * n, 0, 0, 0, 40, 25, 1, n == 2 ? 1 : 0 };
        private static int[] Grid(int peer, int slot, int id) => new[] { peer, slot, id, -432, 1, 0, 0, 0, 0, 2500 };

        private sealed class Session : IServerSessionTransport
        {
            private readonly Dictionary<int, ConnectedPeerInfo> _peers = new Dictionary<int, ConnectedPeerInfo>();
            private readonly ConcurrentQueue<(int Peer, int Event, object[] Data, bool Unicast)> _sent =
                new ConcurrentQueue<(int, int, object[], bool)>();

            public long Now = 10000;
            public ServerSessionRouter Router { get; }

            public Session()
            {
                Router = new ServerSessionRouter(this, new ServerSessionSettings(), clockMs: () => Now);
            }

            public static Session Modern()
            {
                var world = new Session();
                world.Join(1, 1);
                world.Join(2, 1);
                world.Join(3, 1);
                world.Join(4, 0);
                return world;
            }

            public (int Peer, PlayTogetherMessage Message, bool Unicast)[] Join(int id, int capability, int version = 56)
            {
                var peer = new ConnectedPeerInfo { Id = id, Username = "p" + id, IsLocalhost = id == 1 };
                _peers[id] = peer;
                Router.HandleClientHello(peer, new ClientHelloMessage(version, "hello", capability).Encode(), out _);
                return FeatureEvents();
            }

            public PlayTogetherScope Enable()
            {
                Send(1, PlayTogetherOp.SetMode, new PlayTogetherScope(1, 1, 0), 1, new[] { 2 });
                var session = FeatureEvents();
                Assert.Equal(3, session.Length);
                Assert.All(session, e => Assert.Equal(2, e.Message[0][1]));
                return new PlayTogetherScope(1, 2, 1);
            }

            public PlayTogetherScope StartRace(int money)
            {
                var scope = Enable();
                if (money >= 0)
                    Router.HandleHostState(1, "p1", new HostStateMessage(0, money, 0, 0, false, 0, 0, 0,
                        true, 0, false, "", "", true, 0, 0, 0, 5, 100, "").Encode());
                Send(1, PlayTogetherOp.Attempt, scope, 1, Stage);
                Send(1, PlayTogetherOp.Grid, scope, 1, Grid(2, 1, -77));
                Send(2, PlayTogetherOp.Progress, scope, 1, new[] { 1, 0, 100, -77, 0, 0, 0 });
                Send(1, PlayTogetherOp.Gates, scope, 1, GateHead(1), Gate(1), Gate(2));
                Send(1, PlayTogetherOp.Attempt, scope, 2, Running);
                Send(1, PlayTogetherOp.Standings, scope, 1, new[] { 1250, 3 },
                    new[] { 0, 0, 1, 3, 2, 2, 1000 }, new[] { 1, 1, 2, 3, 1, 2, 900 }, new[] { 16, 2, 0, 3, 3, 2, 1100 });
                Send(1, PlayTogetherOp.Attempt, scope, 3, new[] { 3, 1, 1, 2, 8, 1250, 2, 1 });
                FeatureEvents();
                return scope;
            }

            public void Send(int id, PlayTogetherOp op, PlayTogetherScope scope, int seq, params int[][] rows)
            {
                Router.HandlePlayTogether(id, PlayTogetherMessage.Encode(op, 0, scope, seq, rows));
            }

            public (int Peer, PlayTogetherMessage Message, bool Unicast)[] FeatureEvents()
            {
                var found = new List<(int, PlayTogetherMessage, bool)>();
                while (_sent.TryDequeue(out var e))
                {
                    if (e.Event != CoopEvents.PlayTogether) continue;
                    Assert.True(PlayTogetherMessage.TryDecode(e.Data, out var msg));
                    found.Add((e.Peer, msg, e.Unicast));
                }
                return found.ToArray();
            }

            public List<ConnectedPeerInfo> SnapshotReadyPeers(int? excludeClientId = null) =>
                _peers.Values.Where(p => p.Id != excludeClientId).OrderBy(p => p.Id).ToList();
            public void SendToClient(int clientId, int eventId, params object[] args) => _sent.Enqueue((clientId, eventId, args, true));
            public void SendToClients(IReadOnlyList<int> clientIds, int eventId, params object[] args)
            {
                foreach (int peer in clientIds) _sent.Enqueue((peer, eventId, args, false));
            }
            public void LogInfo(string message) { }
            public void LogWarning(string message) { }
        }
    }
}
