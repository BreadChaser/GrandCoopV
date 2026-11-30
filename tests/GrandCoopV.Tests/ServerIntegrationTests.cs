using System;
using System.Collections.Generic;
using System.Linq;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class ServerIntegrationTests
    {
        private sealed class FakeServerTransport : IServerSessionTransport
        {
            public readonly Dictionary<int, ConnectedPeerInfo> Peers = new Dictionary<int, ConnectedPeerInfo>();
            public readonly List<(int ClientId, int EventId, object[] Args)> Sent = new List<(int, int, object[])>();
            public readonly List<string> Warnings = new List<string>();

            public void Connect(int id, string username, bool isLocalhost = false)
            {
                Peers[id] = new ConnectedPeerInfo { Id = id, Username = username, IsLocalhost = isLocalhost };
            }

            public void Disconnect(int id)
            {
                Peers.Remove(id);
            }

            public List<ConnectedPeerInfo> SnapshotReadyPeers(int? excludeClientId = null)
            {
                return Peers.Values
                    .Where(p => !excludeClientId.HasValue || p.Id != excludeClientId.Value)
                    .OrderBy(p => p.Id)
                    .ToList();
            }

            public void SendToClient(int clientId, int eventId, params object[] args)
            {
                Sent.Add((clientId, eventId, args));
            }

            public void SendToClients(IReadOnlyList<int> clientIds, int eventId, params object[] args)
            {
                for (int i = 0; i < clientIds.Count; i++)
                {
                    Sent.Add((clientIds[i], eventId, args));
                }
            }

            public void LogInfo(string message) { }
            public void LogWarning(string message) { Warnings.Add(message); }

            public List<(int ClientId, int EventId, object[] Args)> DrainEvents()
            {
                var copy = new List<(int, int, object[])>(Sent);
                Sent.Clear();
                return copy;
            }
        }

        [Fact]
        public void FourPlayerSession_HostStateWalletSync_MultiPartnerSpends_SwapAndFailover()
        {
            var transport = new FakeServerTransport();
            var router = new ServerSessionRouter(transport, new ServerSessionSettings
            {
                PreferLocalhostHost = true,
                AutoAssignFirstHost = true,
                AllowLiveHostSwap = true
            });

            // 4 clients join: Player1 (localhost -> Host), Player2, Player3, Player4 (Partners)
            transport.Connect(1, "Player1", isLocalhost: true);
            router.HandleClientHello(transport.Peers[1], new ClientHelloMessage(CoopVersion.ProtocolVersion, "HASH1").Encode(), out _);
            transport.Connect(2, "Player2");
            router.HandleClientHello(transport.Peers[2], new ClientHelloMessage(CoopVersion.ProtocolVersion, "HASH2").Encode(), out _);
            transport.Connect(3, "Player3");
            router.HandleClientHello(transport.Peers[3], new ClientHelloMessage(CoopVersion.ProtocolVersion, "HASH3").Encode(), out _);
            transport.Connect(4, "Player4");
            router.HandleClientHello(transport.Peers[4], new ClientHelloMessage(CoopVersion.ProtocolVersion, "HASH4").Encode(), out _);

            Assert.Equal(1, router.CurrentHostId);
            transport.DrainEvents();

            // Host broadcasts HostState with Money=100000 and Carbine Rifle hash (negative signed int!)
            var hostState = new HostStateMessage(
                wanted: 2, money: 100000, weaponHash: unchecked((int)0x83BF0278), ammo: 300,
                hasObjective: true, objX: 10f, objY: 20f, objZ: 30f,
                inMission: true, armor: 100, inCutscene: false,
                encodedBlips: "", encodedDoors: "",
                hasHostPos: true, hostX: 1f, hostY: 2f, hostZ: 3f,
                maxWanted: 5, hpPct: 100, objHint: "Target");
            router.HandleHostState(1, "Player1", hostState.Encode());

            // Server MUST decode Money=100000 (not WeaponHash!) and broadcast WALLET_SYNC=100000 to Partners 2,3,4
            Assert.Equal(100000, router.CurrentWalletBalance);
            var stateEvents = transport.DrainEvents();
            var walletSyncs = stateEvents.Where(e => e.EventId == CoopEvents.CoopCmd && (string)e.Args[0] == "WALLET_SYNC").ToList();
            Assert.Equal(3, walletSyncs.Count);
            Assert.All(walletSyncs, e => Assert.Equal(100000, (int)e.Args[1]));

            // Partner 2 spends $60,000 -> approved, all 3 Partners updated to $40,000
            router.HandleCoopCmd(2, "Player2", new object[] { "WALLET_SPEND", 101, 60000 });
            Assert.Equal(40000, router.CurrentWalletBalance);
            var spend1Events = transport.DrainEvents();
            Assert.Contains(spend1Events, e => e.ClientId == 2 && e.EventId == CoopEvents.CoopCmd && (string)e.Args[0] == "WALLET_SPEND_OK" && (int)e.Args[1] == 101 && (int)e.Args[2] == 40000);
            Assert.Equal(3, spend1Events.Count(e => e.EventId == CoopEvents.CoopCmd && (string)e.Args[0] == "WALLET_SYNC" && (int)e.Args[1] == 40000));

            // Partner 3 tries to spend $50,000 from the same shared pool -> DENIED, balance stays $40,000
            router.HandleCoopCmd(3, "Player3", new object[] { "WALLET_SPEND", 102, 50000 });
            Assert.Equal(40000, router.CurrentWalletBalance);
            var spend2Events = transport.DrainEvents();
            Assert.Contains(spend2Events, e => e.ClientId == 3 && e.EventId == CoopEvents.CoopCmd && (string)e.Args[0] == "WALLET_SPEND_DENIED" && (int)e.Args[1] == 102 && (int)e.Args[2] == 40000);
            Assert.DoesNotContain(spend2Events, e => e.EventId == CoopEvents.CoopCmd && (string)e.Args[0] == "WALLET_SPEND_OK");

            // Partner 4 claims Host -> wallet resets, all 4 clients notified of new Host (Player4)
            router.HandleHostSwap(4, new object[] { "CLAIM" });
            Assert.Equal(4, router.CurrentHostId);
            Assert.Equal(-1, router.CurrentWalletBalance);
            var swapEvents = transport.DrainEvents();
            Assert.Equal(4, swapEvents.Count(e => e.EventId == CoopEvents.CoopCmd && (string)e.Args[0] == "HOST_CHANGED" && (string)e.Args[1] == "Player4"));

            // Host (Player4) disconnects -> automatic failover elects Player1 (localhost)
            transport.Disconnect(4);
            router.HandlePlayerDisconnected(4, "Player4");
            Assert.Equal(1, router.CurrentHostId);
            var failoverEvents = transport.DrainEvents();
            Assert.Equal(3, failoverEvents.Count(e => e.EventId == CoopEvents.CoopCmd && (string)e.Args[0] == "HOST_CHANGED" && (string)e.Args[1] == "Player1"));
        }

        [Fact]
        public void SecurityInvariants_StampsOutfitSender_RejectsUnauthorizedCmd_RejectsProtocolMismatch()
        {
            var transport = new FakeServerTransport();
            var router = new ServerSessionRouter(transport, new ServerSessionSettings());

            transport.Connect(1, "HostUser", isLocalhost: true);
            router.HandleClientHello(transport.Peers[1], new ClientHelloMessage(CoopVersion.ProtocolVersion, "H1").Encode(), out _);
            transport.Connect(2, "PartnerUser");
            router.HandleClientHello(transport.Peers[2], new ClientHelloMessage(CoopVersion.ProtocolVersion, "H2").Encode(), out _);
            transport.DrainEvents();

            // Partner tries to spoof Host's outfit (claims senderId=1, fromHost=true)
            var spoofedOutfit = new OutfitSyncMessage(senderId: 1, modelHash: 0x1234, compStr: "c", propStr: "p", fromHost: true);
            router.HandleOutfitSync(2, "PartnerUser", spoofedOutfit.Encode());
            var outfitEvents = transport.DrainEvents();
            Assert.Single(outfitEvents);
            Assert.True(OutfitSyncMessage.TryDecode(outfitEvents[0].Args, out OutfitSyncMessage relayed));
            Assert.Equal(2, relayed.SenderId);
            Assert.False(relayed.FromHost);

            // Partner tries Host-only SUMMON -> rejected & notified via CMD_REJECTED
            router.HandleCoopCmd(2, "PartnerUser", new object[] { "SUMMON", 2 });
            var rejEvents = transport.DrainEvents();
            Assert.Single(rejEvents);
            Assert.Equal(2, rejEvents[0].ClientId);
            Assert.Equal("CMD_REJECTED", (string)rejEvents[0].Args[0]);

            // Partner sends TAKE_DRIVER_SEAT -> stamped with sender ID=2 and relayed to Host (1)
            router.HandleCoopCmd(2, "PartnerUser", new object[] { "TAKE_DRIVER_SEAT", 999 });
            var seatEvents = transport.DrainEvents();
            Assert.Single(seatEvents);
            Assert.Equal(1, seatEvents[0].ClientId);
            Assert.Equal("TAKE_DRIVER_SEAT", (string)seatEvents[0].Args[0]);
            Assert.Equal(2, (int)seatEvents[0].Args[1]);

            // Mismatched protocol client -> receives PROTOCOL_MISMATCH and is NOT assigned role
            transport.Connect(3, "OldClient");
            bool accepted = router.HandleClientHello(transport.Peers[3], new ClientHelloMessage(CoopVersion.ProtocolVersion - 1, "OLD").Encode(), out _);
            Assert.False(accepted);
            var mismatchEvents = transport.DrainEvents();
            Assert.Single(mismatchEvents);
            Assert.Equal("PROTOCOL_MISMATCH", (string)mismatchEvents[0].Args[0]);
        }
    }
}
