using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public class CoreTests
    {
        [Fact]
        public void HostElection_FollowsConfiguredLocalhostFirstReadyAndFailover()
        {
            var engine = new HostElectionEngine();
            var opts = new HostElectionOptions
            {
                ConfiguredHostUsername = "Alpha",
                PreferLocalhostHost = true,
                AutoAssignFirstHost = true
            };

            var peers = new List<ConnectedPeerInfo>
            {
                new ConnectedPeerInfo { Id = 1, Username = "Beta", IsLocalhost = true },
                new ConnectedPeerInfo { Id = 2, Username = "Alpha", IsLocalhost = false },
                new ConnectedPeerInfo { Id = 3, Username = "Gamma", IsLocalhost = false }
            };

            Assert.True(engine.TryElectHost(peers, opts, out long hostId));
            Assert.Equal(2, hostId);

            // Explicit swap sticks even if configured host is connected
            Assert.True(engine.PassHostToNext(2, peers, out long swapped));
            Assert.Equal(1, swapped);
            Assert.True(engine.TryElectHost(peers, opts, out long afterSwap));
            Assert.Equal(1, afterSwap);

            // Disconnect failover picks configured host again
            var remaining = new List<ConnectedPeerInfo> { peers[1], peers[2] };
            Assert.True(engine.OnPeerDisconnected(1, remaining, opts, out long? failoverHost));
            Assert.Equal(2, failoverHost);

            // Disconnect configured host falls back to remaining player
            var last = new List<ConnectedPeerInfo> { peers[2] };
            Assert.True(engine.OnPeerDisconnected(2, last, opts, out long? lastHost));
            Assert.Equal(3, lastHost);
        }

        [Fact]
        public void ProfileStorage_PreventsUsernameCollisionsAndWritesAtomically()
        {
            string f1 = ProfileStorage.BuildProfileFileName("Foo!");
            string f2 = ProfileStorage.BuildProfileFileName("Foo?");
            Assert.NotEqual(f1, f2);
            Assert.Equal(ProfileStorage.BuildProfileFileName("FOO!"), f1);

            string tmpDir = Path.Combine(Path.GetTempPath(), "grandcoopv-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                string file = Path.Combine(tmpDir, f1);
                ProfileStorage.WriteTextAtomically(file, "{\"v\":1}");
                Assert.Equal("{\"v\":1}", File.ReadAllText(file));

                ProfileStorage.WriteTextAtomically(file, "{\"v\":2}");
                Assert.Equal("{\"v\":2}", File.ReadAllText(file));
                Assert.Empty(Directory.GetFiles(tmpDir, "*.tmp"));
            }
            finally
            {
                if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
            }
        }

        [Fact]
        public void ProfileStorage_AppearanceHashIgnoresWeaponAndAmmoChanges()
        {
            string p1 = "v=2;en=1;g=0;c3=18/0;wp=0x1B06D571:250:0:";
            string p2 = "v=2;en=1;g=0;c3=18/0;wp=0x1B06D571:120:0:";
            string p3 = "v=2;en=1;g=0;c3=19/0;wp=0x1B06D571:120:0:";

            Assert.Equal(ProfileStorage.ComputeAppearanceHash(p1), ProfileStorage.ComputeAppearanceHash(p2));
            Assert.NotEqual(ProfileStorage.ComputeAppearanceHash(p2), ProfileStorage.ComputeAppearanceHash(p3));
            Assert.True(ProfileStorage.IsProfileEnabled(p1));
            Assert.False(ProfileStorage.IsProfileEnabled("v=2;en=0;g=0"));
        }

        [Fact]
        public void ServerPaths_RootedAtDataFolderIndependentOfCwd()
        {
            var paths = new ServerPaths("/opt/ragecoop", "GrandCoopV", "/srv/data/GrandCoopV");
            Assert.Equal(Path.GetFullPath("/srv/data/GrandCoopV/profiles"), paths.ProfilesDir);
            Assert.Equal(Path.GetFullPath("/srv/data/GrandCoopV/StoryCoopConfig.json"), paths.ConfigPath);
            Assert.Equal(Path.GetFullPath("/opt/ragecoop/Resources/Client/GrandCoopV"), paths.ClientResourceDir);
        }

        [Fact]
        public void ChunkReassembler_HandlesOutOfOrderAndRejectsBadHashOrOverflow()
        {
            var reassembler = new ChunkReassembler(maxTotalBytes: 1024, maxChunks: 8);
            byte[] payload = Encoding.UTF8.GetBytes("GrandCoopV-verified-payload-123456");
            string hash = ChunkReassembler.ComputeShortSha256Upper(payload);
            byte[] part0 = new byte[16];
            byte[] part1 = new byte[payload.Length - 16];
            Buffer.BlockCopy(payload, 0, part0, 0, 16);
            Buffer.BlockCopy(payload, 16, part1, 0, part1.Length);

            DateTime now = DateTime.UtcNow;
            Assert.False(reassembler.AddChunk("k1", payload.Length, 1, 2, part1, hash, now, out _));
            Assert.True(reassembler.AddChunk("k1", payload.Length, 0, 2, part0, hash, now, out byte[] assembled));
            Assert.Equal(payload, assembled);

            // Tampered hash must be rejected
            Assert.False(reassembler.AddChunk("k2", payload.Length, 0, 1, payload, "0000000000000000", now, out _));

            // Oversized payload must be rejected
            Assert.False(reassembler.AddChunk("k3", 2048, 0, 1, payload, hash, now, out _));
        }

        [Fact]
        public void DuplicateVehiclePolicy_ProtectsMovingOccupiedWingmanAndHostVehicles_PurgesCutsceneClones()
        {
            // Never purge Partner's moving car
            Assert.False(DuplicateVehiclePolicy.ShouldHostPurgeRemoteVehicle(new HostRemoteVehicleCheck
            {
                SameModelAsMissionVehicle = true,
                PeerNearOrMoving = true,
                DistanceToMissionVehicle = 1.0f,
                DuplicateRadius = 6.5f
            }));

            // Never purge Wingman car
            Assert.False(DuplicateVehiclePolicy.ShouldHostPurgeRemoteVehicle(new HostRemoteVehicleCheck
            {
                IsWingman = true,
                IsCutsceneSpawnedClone = true,
                InPostCutsceneWindow = true,
                DistanceToMissionVehicle = 0.2f,
                DuplicateRadius = 14f
            }));

            // Purge cutscene-spawned Cuban 800 clone immediately on frame 0
            Assert.True(DuplicateVehiclePolicy.ShouldHostPurgeRemoteVehicle(new HostRemoteVehicleCheck
            {
                IsCutsceneSpawnedClone = true,
                InPostCutsceneWindow = true,
                SameModelAsMissionVehicle = true,
                IsAircraft = true,
                PeerNearOrMoving = true,
                HasRemotePlayerSeated = false,
                DistanceToMissionVehicle = 4.1f,
                DuplicateRadius = 14f
            }));

            // Never drop Host-originated vehicle on Partner
            Assert.False(DuplicateVehiclePolicy.ShouldPartnerDropStrayLocalVehicle(new PartnerLocalVehicleCheck
            {
                CleanWorldEnabled = true,
                IsHostOriginated = true
            }));

            // Drop stray ambient local vehicle on Partner
            Assert.True(DuplicateVehiclePolicy.ShouldPartnerDropStrayLocalVehicle(new PartnerLocalVehicleCheck
            {
                CleanWorldEnabled = true
            }));
        }

        private sealed class FakePartnerSaveBackend : IPartnerSaveBackend
        {
            public int ModelHash = unchecked((int)0x9B810FA2);
            public int Money = 4500;
            public int RestoreCalls = 0;
            public int SaveFlaggedStatWrites = 0;
            public List<SavedWeaponEntry> Weapons = new List<SavedWeaponEntry>
            {
                new SavedWeaponEntry { WeaponHash = 0x1B06D571, Ammo = 120 }
            };

            public PartnerSaveSnapshot CaptureCurrentState()
            {
                return new PartnerSaveSnapshot
                {
                    OriginalModelHash = ModelHash,
                    OriginalMoney = Money,
                    OriginalWeapons = new List<SavedWeaponEntry>(Weapons)
                };
            }

            public void RestoreState(PartnerSaveSnapshot snapshot)
            {
                RestoreCalls++;
                ModelHash = snapshot.OriginalModelHash;
                Money = snapshot.OriginalMoney;
                Weapons = new List<SavedWeaponEntry>(snapshot.OriginalWeapons);
            }
        }

        [Fact]
        public void PartnerSaveGuard_KeepsCoopWalletInModStateAndRestoresOnExit()
        {
            var backend = new FakePartnerSaveBackend();
            var guard = new PartnerSaveGuard();

            guard.EnterPartnerSession(backend);
            guard.UpdateSyncedHostCash(100000);
            Assert.True(guard.TrySpendCoopCash(250));
            Assert.Equal(99750, guard.CoopWalletCash);
            Assert.Equal(4500, backend.Money);
            Assert.Equal(0, backend.SaveFlaggedStatWrites);

            // Simulate temporary co-op swaps
            backend.ModelHash = 0x705E61F2;
            backend.Weapons.Add(new SavedWeaponEntry { WeaponHash = 0xBFEFFF6D, Ammo = 500 });

            guard.ExitPartnerSession(backend);
            Assert.Equal(1, backend.RestoreCalls);
            Assert.Equal(unchecked((int)0x9B810FA2), backend.ModelHash);
            Assert.Equal(4500, backend.Money);
            Assert.Single(backend.Weapons);
            Assert.Equal(-1, guard.CoopWalletCash);
        }
    }
}
