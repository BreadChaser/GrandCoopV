using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using GrandCoopV.Protocol;

namespace GrandCoopV.WireTest
{
    internal static partial class PlayTogetherScenarios
    {
        internal static bool RunSuite(string address, int port, string password,
            RageCoopWirePeer host, RageCoopWirePeer a, RageCoopWirePeer b, RageCoopWirePeer rejected)
        {
            try
            {
                using var legacy = new RageCoopWirePeer("WireLegacy56", 300105, password);
                Require(legacy.Connect(address, port), "legacy v56 client connects");
                Hello(legacy, capability: 0);
                foreach (var peer in new[] { host, a, b }) Hello(peer);
                var baseline = WaitFor(host, PlayTogetherOp.Session);
                Require(baseline.Sender == host.PedId && baseline[0][0] == 1 && baseline[0][1] == 1,
                    "capable Host advertises Classic initially");
                WaitFor(a, PlayTogetherOp.Session, m => m[0][0] == 1);
                WaitFor(b, PlayTogetherOp.Session, m => m[0][0] == 1);
                Require(legacy.IsHost == false, "two-argument HELLO still receives a role");

                Send(a, PlayTogetherOp.SetMode, baseline.Scope, 1, new[] { 0 });
                Send(rejected, PlayTogetherOp.SetMode, baseline.Scope, 1, new[] { 0 });
                Send(legacy, PlayTogetherOp.SetMode, baseline.Scope, 1, new[] { 0 });
                Send(host, PlayTogetherOp.SetMode, baseline.Scope, 1, new[] { 2 });
                var selected = WaitFor(a, PlayTogetherOp.Session, m => m[0][1] == 2);
                Require(selected.Scope.Revision == baseline.Scope.Revision + 1, "only Host changes mode");
                var scope = new PlayTogetherScope(selected.Scope.Epoch, selected.Scope.Revision, 1);
                ExerciseFullVehicle(host, a, b);
                ExerciseStoryRecap(host, a, b, selected.Scope);
                ExerciseRace(host, a, b, legacy, rejected, scope);

                using var late = new RageCoopWirePeer("WireLate56", 300106, password);
                Require(late.Connect(address, port), "late capable peer joins");
                Hello(late);
                Thread.Sleep(300);
                var snapshot = late.DrainCustomEvents();
                Require(Messages(snapshot).Any(m => m.Op == PlayTogetherOp.Attempt && m.Attempt.Phase == RacePhase.Finishing) &&
                    Messages(snapshot).Any(m => m.Op == PlayTogetherOp.Result) &&
                    snapshot.Any(e => IsWallet(e, 425)), "late join gets attempt, result and credited wallet");

                host.DrainCustomEvents();
                a.DrainCustomEvents();
                b.DrainCustomEvents();
                a.SendCustomEvent(CoopEvents.HostSwap, "CLAIM");
                var failover = WaitFor(b, PlayTogetherOp.Session, m => m.Sender == a.PedId);
                Require(failover.Scope.Epoch > scope.Epoch && failover.Scope.Revision == 1 && failover[0][1] == 1 &&
                    b.IsHost == false && b.HostPlayerId == a.PedId, "Partner-to-Partner Host swap resets epoch and mode");
                Send(a, PlayTogetherOp.Result, scope, 3, ResultRows(host.PedId, a.PedId, b.PedId));
                Send(a, PlayTogetherOp.Grid, scope, 8, Grid(b.PedId, 2, -82));
                Send(a, PlayTogetherOp.Recap, new PlayTogetherScope(scope.Epoch, scope.Revision, 0), 3,
                    new[] { 0, 0, 0 }, new[] { a.PedId, 0, 0, 0, 0, 0, 0 });
                Thread.Sleep(150);
                Require(!Messages(b.DrainCustomEvents()).Any(m => m.Op == PlayTogetherOp.Result || m.Op == PlayTogetherOp.Grid || m.Op == PlayTogetherOp.Recap),
                    "old epoch result, grid and recap cannot survive Host change");
                legacy.SendCustomEvent(CoopEvents.HostSwap, "CLAIM");
                var oldHost = WaitFor(b, PlayTogetherOp.Session, m => m.Sender == legacy.PedId);
                Require(oldHost[0][0] == 0 && oldHost[0][1] == 1, "capable Partner learns legacy Host uses Classic");
                late.SendCustomEvent(CoopEvents.HostSwap, "CLAIM");
                var temporaryHost = WaitFor(b, PlayTogetherOp.Session, m => m.Sender == late.PedId);
                late.Dispose();
                var afterDisconnect = WaitFor(b, PlayTogetherOp.Session, m => m.Sender != late.PedId);
                Require(afterDisconnect.Scope.Epoch > temporaryHost.Scope.Epoch && afterDisconnect.Scope.Revision == 1,
                    "Host disconnect elects a fresh Play Together epoch");
                host.SendCustomEvent(CoopEvents.HostSwap, "CLAIM");
                var restored = afterDisconnect.Sender == host.PedId ? afterDisconnect :
                    WaitFor(b, PlayTogetherOp.Session, m => m.Sender == host.PedId);
                Require(restored.Scope.Epoch > oldHost.Scope.Epoch, "returning Host receives a fresh epoch");
                Console.WriteLine("[PLAY TOGETHER] negotiation, full-vehicle wingman, recap, standings, payout, recovery, and failover passed.");
                return true;
            }
            catch (InvalidOperationException ex)
            {
                Console.WriteLine("[PLAY TOGETHER] FAIL " + ex.Message);
                return false;
            }
        }

        private static void ExerciseFullVehicle(RageCoopWirePeer host, RageCoopWirePeer partner, RageCoopWirePeer other)
        {
            const int cropduster = 970356638;
            const int pilot = 0x0D7114C9;
            const int hostRideId = -8601;
            const int wingmanId = -8602;
            var hostPosition = new Vec3(2135, 4780, 165);
            var wingmanPosition = new Vec3(2154, 4770, 168);
            var velocity = new Vec3(0, 78, -4);
            var heading = Quat.FromYawDeg(0);
            var distantPartner = new Vec3(1375, 4780, 60);
            partner.SendPedSync(distantPartner, 0, true, pilot, 0xA2719263);
            WaitUntil(() => host.HasOtherPlayerPos && host.LastOtherPlayerPos.X == distantPartner.X,
                "server receives Partner position outside the NPC streaming radius");
            var state = new HostStateMessage(0, -1, 0, 0, false, 0, 0, 0, true, 0, false, "", "",
                true, hostPosition.X, hostPosition.Y, hostPosition.Z, 5, 100, "", needsWingmanRide: true);
            host.SendCustomEvent(CoopEvents.HostState, state.Encode());
            WaitUntil(() => partner.DrainCustomEvents().Any(e => e.Hash == CoopEvents.HostState &&
                HostStateMessage.TryDecode(e.Args, out var receivedState) && receivedState.NeedsWingmanRide),
                "Host's full-vehicle status survives transport before the vehicle streams");
            host.SendVehicleSync(hostRideId, hostPosition, velocity, heading, 3, true, cropduster);
            host.SendPedSync(hostPosition, 0, true, pilot, 0xA2719263, speed: 4, vehId: hostRideId, velocity: velocity);
            WaitUntil(() => partner.LastOtherPlayerVehicleId == hostRideId, "Partner sees Host flying the one-seat plane");

            partner.SendCustomEvent(CoopEvents.CoopCmd, "SPAWN_WINGMAN_RIDE", 0, other.PedId);
            object[] request = WaitForCommand(host, "SPAWN_WINGMAN_RIDE");
            Require(request.Length == 3 && (int)request[1] == 0 && (int)request[2] == partner.PedId,
                "server stamps the requesting Partner when the Host must decide seat availability");

            var ready = new WingmanReadyMessage(wingmanId, wingmanPosition.X, wingmanPosition.Y, wingmanPosition.Z,
                partner.PedId, cropduster, velocity.X, velocity.Y, velocity.Z, velocity.Y, true, false);
            other.SendCustomEvent(CoopEvents.CoopCmd, ready.Encode());
            WaitForCommand(other, "CMD_REJECTED");
            Require(!partner.DrainCustomEvents().Any(e => e.Hash == CoopEvents.CoopCmd &&
                WingmanReadyMessage.TryDecode(e.Args, out _)), "Partner cannot publish its own Wingman assignment");

            host.SendVehicleSync(wingmanId, wingmanPosition, velocity, heading, 3, true, cropduster);
            host.SendCustomEvent(CoopEvents.CoopCmd, ready.Encode());
            Require(WingmanReadyMessage.TryDecode(WaitForCommand(partner, WingmanReadyMessage.Command), out var received) &&
                received.Player == partner.PedId && received.SyncId == wingmanId && received.Model == cropduster &&
                received.Airborne && received.VelocityY == 78 && received.VelocityZ == -4,
                "Host publishes the matching aircraft and its launch velocity for the requesting Partner");
            Require(partner.LastOtherVehicleId != received.SyncId, "empty wingman is outside the stock vehicle streaming radius");
            var stagingPosition = new Vec3(wingmanPosition.X, wingmanPosition.Y, wingmanPosition.Z + 30);
            partner.SendPedSync(stagingPosition, 0, false, pilot, 0xA2719263);
            WaitUntil(() => host.LastOtherPlayerPos.Z == stagingPosition.Z, "far Partner moves into streaming range");
            host.SendVehicleSync(wingmanId, wingmanPosition, velocity, heading, 3, true, cropduster);
            WaitUntil(() => partner.LastOtherVehicleId == received.SyncId, "assigned wingman entity sync arrives");
            Require(partner.LastOtherVehiclePos.Z == received.Z && partner.LastOtherVehicleVelocity.Y == received.VelocityY &&
                partner.LastOtherVehicleVelocity.Z == received.VelocityZ, "assignment and vehicle sync agree on airborne motion");

            partner.SendPedSync(wingmanPosition, 0, true, pilot, 0xA2719263, speed: 4,
                vehId: received.SyncId, seat: -1, velocity: velocity);
            WaitUntil(() => host.LastOtherPlayerVehicleId == received.SyncId && host.LastOtherPlayerSeat == -1,
                "Host observes Partner in the driver seat of the exact assigned aircraft");

            var offer = new WingmanReadyMessage(-8603, 2154, 4770, 168, other.PedId, cropduster, 0, 78, -4, 78, true, true);
            host.SendCustomEvent(CoopEvents.CoopCmd, offer.Encode());
            var announced = WaitForCommand(other, WingmanReadyMessage.Command, a =>
                WingmanReadyMessage.TryDecode(a, out var parsed) && parsed.SyncId == -8603);
            Require(WingmanReadyMessage.TryDecode(announced, out var staged) && staged.Automatic && staged.Player == other.PedId,
                "automatic offer carries its exact Partner and ride");
        }

        private static void ExerciseStoryRecap(RageCoopWirePeer host, RageCoopWirePeer a,
            RageCoopWirePeer b, PlayTogetherScope scope)
        {
            Send(a, PlayTogetherOp.PartnerDowned, scope, 1, new[] { 0 });
            Require(WaitFor(host, PlayTogetherOp.PartnerDowned).Sender == a.PedId,
                "instant-revive report is stamped and routed to Host");
            var rows = new[] { new[] { 4, 1, a.PedId }, new[] { host.PedId, 1, 0, 0, 0, 0, 0 },
                new[] { a.PedId, 1, 1, 1, 1, 0, 0 }, new[] { b.PedId, 0, 0, 0, 0, 0, 0 } };
            Send(a, PlayTogetherOp.Recap, scope, 1, rows);
            Send(host, PlayTogetherOp.Recap, scope, 1, rows);
            foreach (var peer in new[] { host, a, b })
            {
                var recap = WaitFor(peer, PlayTogetherOp.Recap);
                Require(recap.Sender == host.PedId && recap.Scope.Attempt == 0 &&
                    recap[0][0] == 4 && recap[0][2] == a.PedId && recap[2][4] == 1,
                    "each capable peer receives the same Host-stamped Story recap");
            }
            Send(host, PlayTogetherOp.Recap, scope, 1, rows);
            Thread.Sleep(150);
            Require(!Messages(a.DrainCustomEvents()).Any(frame => frame.Op == PlayTogetherOp.Recap),
                "duplicated recap sequence is suppressed");
        }

        private static void ExerciseRace(RageCoopWirePeer host, RageCoopWirePeer a, RageCoopWirePeer b,
            RageCoopWirePeer legacy, RageCoopWirePeer rejected, PlayTogetherScope scope)
        {
            Send(host, PlayTogetherOp.Attempt, scope, 1, Attempt(RacePhase.Staging, 0));
            WaitFor(a, PlayTogetherOp.Attempt);
            WaitFor(b, PlayTogetherOp.Attempt);
            Send(host, PlayTogetherOp.Grid, scope, 1, Grid(a.PedId, 1, -81));
            WaitFor(a, PlayTogetherOp.Grid, m => m.Grid.SyncId == -81);
            Send(host, PlayTogetherOp.Grid, scope, 2, Grid(b.PedId, 1, -99));
            Send(host, PlayTogetherOp.Grid, scope, 3, Grid(legacy.PedId, 3, -99));
            Send(a, PlayTogetherOp.Grid, scope, 7, Grid(b.PedId, 2, -99));
            b.SendCustomEvent(CoopEvents.PlayTogether, PlayTogetherMessage.Encode(PlayTogetherOp.Progress, a.PedId,
                scope, 1, new[] { 1, 0, 0, -81, 0, 0, 0 }));
            Thread.Sleep(200);
            Require(!Messages(b.DrainCustomEvents()).Any(m => m.Op == PlayTogetherOp.Grid), "Grid targets one capable Partner only");
            Require(!Messages(host.DrainCustomEvents()).Any(m => m.Op == PlayTogetherOp.Progress), "forged sender is rejected");
            Send(host, PlayTogetherOp.Grid, scope, 4, Grid(b.PedId, 2, -82));
            WaitFor(b, PlayTogetherOp.Grid, m => m.Grid.SyncId == -82);
            Send(a, PlayTogetherOp.Progress, scope, 1, new[] { 1, 0, 100, -81, 0, 0, 0 });
            Send(b, PlayTogetherOp.Progress, scope, 1, new[] { 2, 0, 100, -82, 0, 0, 0 });
            var progress = WaitFor(host, PlayTogetherOp.Progress, m => m.Sender == a.PedId);
            Require(progress[0][0] == 1, "Partner progress is stamped and routed to Host");

            Send(host, PlayTogetherOp.Gates, scope, 2, new[] { 8, 2, 1 }, Gate(2, 1));
            WaitFor(a, PlayTogetherOp.Gates, m => m[0][1] == 2);
            Send(host, PlayTogetherOp.Gates, scope, 1, new[] { 8, 1, 1 }, Gate(1, 0));
            WaitFor(a, PlayTogetherOp.Gates, m => m[0][1] == 1);
            Thread.Sleep(125);
            b.DrainCustomEvents();
            Send(b, PlayTogetherOp.Recover, scope, 1, new[] { 1, 1 });
            Send(b, PlayTogetherOp.Recover, scope, 2, new[] { 2, 1 });
            Thread.Sleep(200);
            var restoredGates = Messages(b.DrainCustomEvents()).Where(m => m.Op == PlayTogetherOp.Gates).ToArray();
            Require(restoredGates.Length == 1 && restoredGates[0][0][1] == 1, "route recovery rate limit isolates a burst");
            Require(!Messages(a.DrainCustomEvents()).Any(m => m.Op == PlayTogetherOp.Gates), "Recover is unicast to requester");

            Send(host, PlayTogetherOp.Attempt, scope, 2, Attempt(RacePhase.Running, 300));
            WaitFor(a, PlayTogetherOp.Attempt, m => m.Attempt.Phase == RacePhase.Running);
            for (int seq = 2; seq <= 16; seq++)
                Send(a, PlayTogetherOp.Progress, scope, seq, new[] { 2, 1, 400, -82, 0, 10, 0 });
            Send(a, PlayTogetherOp.Progress, new PlayTogetherScope(scope.Epoch + 1, scope.Revision, 1), 17,
                new[] { 1, 1, 400, -81, 0, 10, 0 });
            Send(host, PlayTogetherOp.Objectives, scope, 1, new[] { 1 }, new[] { 7, 1, -71, -72, 0, 0, 0, 20, 1 });
            WaitFor(a, PlayTogetherOp.Objectives);
            Send(b, PlayTogetherOp.Contact, scope, 1, new[] { 7, 0, 0, 0 });
            WaitFor(host, PlayTogetherOp.Contact, m => m.Sender == b.PedId);
            Require(!Messages(a.DrainCustomEvents()).Any(m => m.Op == PlayTogetherOp.Progress || m.Op == PlayTogetherOp.Contact),
                "Partner input is private to Host");
            Require(!Messages(host.DrainCustomEvents()).Any(m => m.Op == PlayTogetherOp.Progress && m[0][1] == 1),
                "wrong slot and epoch do not advance the roster");

            Send(host, PlayTogetherOp.Standings, scope, 1, new[] { 1300, 3 },
                new[] { 0, 0, host.PedId, 3, 2, 2, 1000 }, new[] { 1, 1, a.PedId, 3, 1, 2, 800 },
                new[] { 2, 1, b.PedId, 3, 3, 2, 1100 }, new[] { 16, 2, 0, 3, 4, 2, 1200 });
            var standings = WaitFor(a, PlayTogetherOp.Standings);
            Require(standings.RowCount == 5 && Enumerable.Range(1, 4).Select(i => standings[i][4]).Distinct().Count() == 4,
                "Host, two Partners and AI have distinct official standings");
            Send(host, PlayTogetherOp.Attempt, scope, 3, Attempt(RacePhase.Finishing, 1300));
            WaitFor(a, PlayTogetherOp.Attempt, m => m.Attempt.Phase == RacePhase.Finishing);
            var result = ResultRows(host.PedId, a.PedId, b.PedId);
            Send(a, PlayTogetherOp.Result, scope, 1, result);
            Send(rejected, PlayTogetherOp.Result, scope, 1, result);
            Send(host, PlayTogetherOp.Result, scope, 1, result);
            Thread.Sleep(250);
            var awards = a.DrainCustomEvents();
            var receipt = Messages(awards).FirstOrDefault(m => m.Op == PlayTogetherOp.Result);
            Require(receipt != null, "Partner receives official settlement");
            Require(receipt[2][4] == 300 && receipt[3][4] == 100 && awards.Any(e => IsWallet(e, 425)),
                "Host settlement adds the podium bonus once to the shared wallet");
            host.DrainCustomEvents();
            Send(host, PlayTogetherOp.Result, scope, 1, result);
            var echoed = WaitFor(host, PlayTogetherOp.Result);
            Require((string)echoed.Encode()[7] == (string)receipt.Encode()[7], "duplicate result returns the original receipt");
            Thread.Sleep(300);
            Require(!a.DrainCustomEvents().Any(e => IsWallet(e, 825)), "duplicate result does not pay again");
            var recap = new[] { new[] { 0, 0, 0 }, new[] { host.PedId, 0, 0, 0, 0, 2, 0 },
                new[] { a.PedId, 0, 0, 0, 0, 1, 300 }, new[] { b.PedId, 0, 0, 0, 0, 3, 100 } };
            var forged = recap.Select(row => row.ToArray()).ToArray();
            forged[2][6] = 200;
            Send(host, PlayTogetherOp.Recap, scope, 2, forged);
            Send(host, PlayTogetherOp.Recap, scope, 2, recap);
            var ranked = WaitFor(a, PlayTogetherOp.Recap);
            Require(ranked[2][6] == 300 && ranked[3][6] == 100 && ranked.Scope.Equals(scope),
                "ranked recap requires the verified server receipt and does not accept a forged bonus");
            Require(!Messages(legacy.DrainCustomEvents()).Any() && !Messages(rejected.DrainCustomEvents()).Any(),
                "legacy v56 and wrong-protocol peers receive zero Play Together events");
        }

        private static int[] Attempt(RacePhase phase, int elapsed) =>
            new[] { (int)phase, 1, 1, 2, 8, elapsed, 2, phase == RacePhase.Finishing ? 1 : 0 };
        private static int[] Grid(int peer, int slot, int id) => new[] { peer, slot, id, -123, 1, 50, 0, 0, 0, 2500 };
        private static int[] Gate(int ordinal, int flags) => new[] { ordinal, 0, ordinal * 10, 0, 0, 0, 50, 25, 1, flags };
        private static int[][] ResultRows(int host, int a, int b) => new[]
        {
            new[] { 0 }, new[] { 0, host, 2, 1000, 0 }, new[] { 1, a, 1, 800, 0 },
            new[] { 2, b, 3, 1100, 0 }, new[] { 16, 0, 4, 1200, 0 }
        };

        private static void Hello(RageCoopWirePeer peer, int capability = ClientHelloMessage.PlayTogetherCapability) =>
            peer.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, peer.Username, capability).Encode());

        private static void Send(RageCoopWirePeer peer, PlayTogetherOp op, PlayTogetherScope scope, int seq, params int[][] rows)
        {
            object[] packet = PlayTogetherMessage.Encode(op, 0, scope, seq, rows);
            Require(PlayTogetherMessage.TryDecode(packet, out _), "wire packet must match codec for " + op);
            peer.SendCustomEvent(CoopEvents.PlayTogether, packet);
        }

        private static IEnumerable<PlayTogetherMessage> Messages(IEnumerable<(int Hash, object[] Args)> events) =>
            events.Where(e => e.Hash == CoopEvents.PlayTogether)
                .Select(e => PlayTogetherMessage.TryDecode(e.Args, out var m) ? m : null).Where(m => m != null);

        private static PlayTogetherMessage WaitFor(RageCoopWirePeer peer, PlayTogetherOp op,
            Func<PlayTogetherMessage, bool> filter = null)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 3000)
            {
                var received = Messages(peer.DrainCustomEvents()).FirstOrDefault(msg => msg.Op == op && (filter == null || filter(msg)));
                if (received != null) return received;
                Thread.Sleep(20);
            }
            throw new InvalidOperationException(peer.Username + " timed out waiting for " + op);
        }

        private static object[] WaitForCommand(RageCoopWirePeer peer, string name, Func<object[], bool> filter = null)
        {
            object[] result = null;
            WaitUntil(() =>
            {
                result = peer.DrainCustomEvents().Where(e => e.Hash == CoopEvents.CoopCmd &&
                    e.Args.Length > 0 && e.Args[0] is string cmd && cmd == name && (filter == null || filter(e.Args)))
                    .Select(e => e.Args).FirstOrDefault();
                return result != null;
            }, peer.Username + " receives " + name);
            return result;
        }

        private static void WaitUntil(Func<bool> condition, string label)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 3000)
            {
                if (condition()) return;
                Thread.Sleep(20);
            }
            throw new InvalidOperationException(label);
        }

        private static bool IsWallet((int Hash, object[] Args) evt, int balance) =>
            evt.Hash == CoopEvents.CoopCmd && evt.Args.Length >= 2 &&
            evt.Args[0] is string command && command == "WALLET_SYNC" && evt.Args[1] is int amount && amount == balance;

        private static void Require(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException(label);
        }
    }
}
