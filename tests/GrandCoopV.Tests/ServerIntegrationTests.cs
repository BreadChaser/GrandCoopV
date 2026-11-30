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

        [Fact]
        public void ProtocolGate_MismatchedFirstClientNeverBecomesHost_AndUninitializedWalletReportsWaiting()
        {
            var transport = new FakeServerTransport();
            var router = new ServerSessionRouter(transport, new ServerSessionSettings());

            // Mismatched client connects FIRST (even on localhost!) and fires OnPlayerReady + bad HELLO
            transport.Connect(1, "StaleClient", isLocalhost: true);
            router.HandlePlayerReady(transport.Peers[1]);
            Assert.Null(router.CurrentHostId);
            Assert.Empty(transport.DrainEvents());

            Assert.False(router.HandleClientHello(transport.Peers[1], new ClientHelloMessage(CoopVersion.ProtocolVersion - 1, "OLD").Encode(), out _));
            Assert.Null(router.CurrentHostId);
            var badEvts = transport.DrainEvents();
            Assert.DoesNotContain(badEvts, e => e.EventId == CoopEvents.Role);

            // Valid client joins second -> becomes Host
            transport.Connect(2, "GoodHost");
            Assert.True(router.HandleClientHello(transport.Peers[2], new ClientHelloMessage(CoopVersion.ProtocolVersion, "GOOD").Encode(), out _));
            Assert.Equal(2, router.CurrentHostId);

            // Valid Partner joins third -> tries purchase BEFORE first HostState arrives -> "Waiting for Host..."
            transport.Connect(3, "GoodPartner");
            Assert.True(router.HandleClientHello(transport.Peers[3], new ClientHelloMessage(CoopVersion.ProtocolVersion, "P3").Encode(), out _));
            transport.DrainEvents();

            router.HandleCoopCmd(3, "GoodPartner", new object[] { "WALLET_SPEND", 77, 500 });
            var waitEvts = transport.DrainEvents();
            Assert.Contains(waitEvts, e => e.ClientId == 3 && (string)e.Args[0] == "WALLET_SPEND_DENIED" && (int)e.Args[1] == 77 && ((string)e.Args[3]).Contains("Waiting for Host"));

            // Host sends WALLET_SPEND (e.g. role swapped mid-flight) -> resolves with WALLET_SPEND_DENIED(reqId)
            router.HandleCoopCmd(2, "GoodHost", new object[] { "WALLET_SPEND", 88, 500 });
            var hostSpendEvts = transport.DrainEvents();
            Assert.Contains(hostSpendEvts, e => e.ClientId == 2 && (string)e.Args[0] == "WALLET_SPEND_DENIED" && (int)e.Args[1] == 88);

            // Seed real Host balance ($10,000), then confirm rejected client 1 is 100% isolated from ALL events, wallet, and profiles
            var profilePersistence = new FakeProfilePersistence();
            var profileRouter = new CharacterProfileRouter(transport, profilePersistence, membership: router.Membership);

            router.HandleHostState(2, "GoodHost", new HostStateMessage(0, 10000, 0, 0, false, 0, 0, 0, false, 0, false, "", "", true, 0, 0, 0, 5, 100, "").Encode());
            transport.DrainEvents();
            Assert.Equal(10000, router.CurrentWalletBalance);

            router.HandleCoopCmd(1, "StaleClient", new object[] { "WALLET_SPEND", 99, 500 });
            router.HandleCoopCmd(1, "StaleClient", new object[] { "SPAWN_WINGMAN_RIDE", 1 });
            router.HandleHostSwap(1, new object[] { "CLAIM" });
            router.HandleOutfitSync(1, "StaleClient", new OutfitSyncMessage(1, 123, "0:0", "", false).Encode());
            router.HandleFlashlightSync(1, new FlashlightSyncMessage(1, true, 100u, 0, "").Encode());
            router.HandleMeleeSwing(1, new object[] { 1, "swing", 0 });
            router.HandleVehDamage(1, "StaleClient", new VehDamageMessage(1, 0, 0, 0, 100f, 100f, 0f, 0f).Encode());
            router.HandleBuddyWanted(1, new BuddyWantedMessage(3).Encode());

            // Rejected peer MUST also be isolated from CharacterProfileRouter (no save, no CharLoad, no CharSync!)
            DateTime now = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
            Assert.False(profileRouter.HandleCharSave(1, "StaleClient", new object[] { "EN=1;GEN=0;HAIR=12" }, now));
            profileRouter.HandleCharReq(1, "StaleClient");
            Assert.Empty(profilePersistence.Saved);
            Assert.Equal(10000, router.CurrentWalletBalance);
            Assert.Equal(2, router.CurrentHostId);
            Assert.Empty(transport.DrainEvents());

            // Accepted peer saving a profile MUST sync to other accepted peers only (NEVER to rejected client 1!)
            Assert.True(profileRouter.HandleCharSave(3, "GoodPartner", new object[] { "EN=1;GEN=0;HAIR=15" }, now));
            var profileEvts = transport.DrainEvents();
            Assert.Contains(profileEvts, e => e.ClientId == 2 && e.EventId == CoopEvents.CharSync);
            Assert.DoesNotContain(profileEvts, e => e.ClientId == 1);
        }

        private sealed class FakeProfilePersistence : IProfilePersistence
        {
            public readonly Dictionary<string, string> Saved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public bool FailSaves = false;

            public bool SaveProfile(string username, string appearanceOnly)
            {
                if (FailSaves) return false;
                Saved[username] = appearanceOnly;
                return true;
            }

            public string LoadProfile(string username) => Saved.TryGetValue(username, out string v) ? v : string.Empty;
        }

        [Fact]
        public void CharacterProfileRouter_EnforcesSizeRateLimitAuthoritativeIdAndErrors()
        {
            var transport = new FakeServerTransport();
            var persistence = new FakeProfilePersistence();
            var router = new CharacterProfileRouter(transport, persistence, maxSavesPerWindow: 2, windowSeconds: 10);

            transport.Connect(10, "Alice");
            transport.Connect(20, "Bob");
            DateTime t0 = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);

            // Empty save rejected with PROFILE_SAVE_ERR
            Assert.False(router.HandleCharSave(10, "Alice", new object[] { "" }, t0));
            Assert.Contains(transport.DrainEvents(), e => e.ClientId == 10 && (string)e.Args[0] == "PROFILE_SAVE_ERR");

            // Oversized save (>8192) rejected with PROFILE_SAVE_ERR
            Assert.False(router.HandleCharSave(10, "Alice", new object[] { new string('a', ProfileStorage.MaxProfileLength + 1) }, t0));
            Assert.Contains(transport.DrainEvents(), e => e.ClientId == 10 && (string)e.Args[0] == "PROFILE_SAVE_ERR");

            // Valid save strips legacy ;wp=... and broadcasts with authoritative sender ID=10 (ignoring any spoofed arg1)
            Assert.True(router.HandleCharSave(10, "Alice", new object[] { "v=1;en=1;g=0;wp=123:99:0:", 999 }, t0));
            Assert.Equal("v=1;en=1;g=0", persistence.Saved["Alice"]);
            var syncEvts = transport.DrainEvents();
            Assert.Single(syncEvts);
            Assert.Equal(20, syncEvts[0].ClientId);
            Assert.True(CharSyncMessage.TryDecode(syncEvts[0].Args, out CharSyncMessage synced));
            Assert.Equal(10, synced.SenderId);
            Assert.Equal("v=1;en=1;g=0", synced.ProfileData);

            // Rate limit triggers on 3rd save within 10s
            Assert.True(router.HandleCharSave(10, "Alice", new object[] { "v=1;en=1;g=1" }, t0.AddSeconds(1)));
            transport.DrainEvents();
            Assert.False(router.HandleCharSave(10, "Alice", new object[] { "v=1;en=1;g=0" }, t0.AddSeconds(2)));
            Assert.Contains(transport.DrainEvents(), e => e.ClientId == 10 && (string)e.Args[0] == "PROFILE_SAVE_ERR");

            // Disconnect cleans up active state
            router.HandlePlayerDisconnected(10, "Alice");
            router.HandleCharReq(20, "Bob");
            var reqEvts = transport.DrainEvents();
            Assert.DoesNotContain(reqEvts, e => e.EventId == CoopEvents.CharSync);
        }
    }
}
