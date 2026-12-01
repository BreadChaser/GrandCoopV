using System;
using System.Collections.Generic;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class PersonalGarageTests
    {
        private sealed class FakeTransport : IServerSessionTransport
        {
            public readonly List<(int ClientId, int EventId, object[] Args)> Sent = new List<(int, int, object[])>();
            public List<ConnectedPeerInfo> SnapshotReadyPeers(int? excludeClientId = null) => new List<ConnectedPeerInfo>();
            public void SendToClient(int clientId, int eventId, params object[] args) => Sent.Add((clientId, eventId, args));
            public void SendToClients(IReadOnlyList<int> clientIds, int eventId, params object[] args) { }
            public void LogInfo(string message) { }
            public void LogWarning(string message) { }
        }

        private sealed class MemoryGarageStore : IGaragePersistence
        {
            public readonly Dictionary<string, string> Store = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public bool SaveGarage(string username, string garageData) { Store[username] = garageData; return true; }
            public string LoadGarage(string username) => Store.TryGetValue(username, out string v) ? v : string.Empty;
        }

        [Fact]
        public void CleanWorldPolicy_UsesHysteresisNearVsFarFromHost()
        {
            // Free roam: anywhere inside 550m (beyond 500m NPC streaming bubble) stays Host-authoritative
            Assert.True(CleanWorldPolicy.ShouldSuppressLocalWorld(true, true, 120f, false, true));
            Assert.True(CleanWorldPolicy.ShouldSuppressLocalWorld(true, true, 490f, false, false));
            Assert.True(CleanWorldPolicy.ShouldSuppressLocalWorld(true, true, 550f, false, false));
            // Between 550m and 620m stays in current state (no flicker)
            Assert.True(CleanWorldPolicy.ShouldSuppressLocalWorld(true, true, 585f, false, true));
            Assert.False(CleanWorldPolicy.ShouldSuppressLocalWorld(true, true, 585f, false, false));
            // Past 620m pauses suppression so far Partner gets living traffic/peds outside Host's stream bubble
            Assert.False(CleanWorldPolicy.ShouldSuppressLocalWorld(true, true, 650f, false, true));
            // Driving back inside 550m re-engages Clean World well before reaching Host's traffic
            Assert.True(CleanWorldPolicy.ShouldSuppressLocalWorld(true, true, 540f, false, false));
            // Disabled setting always returns false
            Assert.False(CleanWorldPolicy.ShouldSuppressLocalWorld(false, true, 10f, true, true));
            // Active mission ALWAYS keeps Host as sole traffic authority regardless of distance
            Assert.True(CleanWorldPolicy.ShouldSuppressLocalWorld(true, true, 400f, true, false));
            Assert.True(CleanWorldPolicy.ShouldSuppressLocalWorld(true, true, 1800f, true, false));
            // Before first HostState arrives, default to Host-authoritative so joining next to Host spawns zero stray traffic
            Assert.True(CleanWorldPolicy.ShouldSuppressLocalWorld(true, false, 0f, false, false));
        }

        [Fact]
        public void PlayerGarageState_RoundTripsPropertiesAndFullLscMods()
        {
            var state = new PlayerGarageState();
            state.GrantProperty(4); // Eclipse Towers (10-car)
            state.ActivePropertyId = 4;
            state.UpsertVehicle(new SavedGarageVehicle
            {
                Slot = 0,
                DisplayName = "Buffalo STX",
                ModelHash = unchecked((int)0x2F3856A4u),
                PlateText = "COOP01",
                PlateIndex = 1,
                PrimaryColor = 27,
                SecondaryColor = 0,
                PearlColor = 111,
                WheelColor = 156,
                WindowTint = 1,
                WheelType = 7,
                Livery = 2,
                Turbo = true,
                Xenon = true,
                BulletproofTires = true,
                NeonEnabled = true,
                NeonR = 255,
                NeonG = 5,
                NeonB = 190,
                Mods = new Dictionary<int, int> { [0] = 3, [11] = 3, [12] = 2, [13] = 2, [15] = 3, [16] = 4 }
            });

            string serialized = state.Serialize();
            PlayerGarageState parsed = PlayerGarageState.Deserialize(serialized);

            Assert.True(parsed.OwnsProperty(0));
            Assert.True(parsed.OwnsProperty(4));
            Assert.Equal(4, parsed.ActivePropertyId);
            Assert.Equal(10, parsed.GetEffectiveCapacity());
            Assert.Single(parsed.Vehicles);

            SavedGarageVehicle v = parsed.Vehicles[0];
            Assert.Equal("Buffalo STX", v.DisplayName);
            Assert.Equal("COOP01", v.PlateText);
            Assert.Equal(27, v.PrimaryColor);
            Assert.Equal(111, v.PearlColor);
            Assert.True(v.Turbo && v.Xenon && v.BulletproofTires && v.NeonEnabled);
            Assert.Equal(255, v.NeonR);
            Assert.Equal(190, v.NeonB);
            Assert.Equal(3, v.Mods[0]);
            Assert.Equal(4, v.Mods[16]);
        }

        [Fact]
        public void PersonalGarageRouter_EnforcesMembershipRateLimitAndRoundTripLoad()
        {
            var transport = new FakeTransport();
            var store = new MemoryGarageStore();
            var membership = new SessionMembership();
            var router = new PersonalGarageRouter(transport, store, maxSavesPerWindow: 2, windowSeconds: 10, membership: membership);

            var sample = new PlayerGarageState();
            sample.GrantProperty(2);
            sample.ActivePropertyId = 2;
            string payload = sample.Serialize();
            DateTime now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

            // Unaccepted peer is rejected
            Assert.False(router.HandleGarageSave(10, "Guest", new object[] { payload }, now));

            membership.Accept(10);
            Assert.True(router.HandleGarageSave(10, "Partner1", new object[] { payload }, now));
            Assert.True(router.HandleGarageSave(10, "Partner1", new object[] { payload }, now.AddSeconds(1)));
            // 3rd save inside 10s window is rate-limited
            Assert.False(router.HandleGarageSave(10, "Partner1", new object[] { payload }, now.AddSeconds(2)));

            router.HandleGarageReq(10, "Partner1");
            Assert.Single(transport.Sent);
            Assert.Equal(CoopEvents.GarageLoad, transport.Sent[0].EventId);
            PlayerGarageState loaded = PlayerGarageState.Deserialize(transport.Sent[0].Args[0] as string);
            Assert.True(loaded.OwnsProperty(2));
            Assert.Equal(2, loaded.ActivePropertyId);
        }

        [Fact]
        public void ApartmentCatalog_HasValidBaysForAllCapacities()
        {
            Assert.Equal(2, ApartmentCatalog.GetBaysForCapacity(2).Length);
            Assert.Equal(6, ApartmentCatalog.GetBaysForCapacity(6).Length);
            Assert.Equal(10, ApartmentCatalog.GetBaysForCapacity(10).Length);
            Assert.Equal(0, ApartmentCatalog.Properties[0].Price);
        }
    }
}
