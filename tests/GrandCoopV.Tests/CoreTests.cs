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
        public void ServerPaths_RootedAtDataFolderAndMigratesRealRageCoopLayout()
        {
            string tmpRoot = Path.Combine(Path.GetTempPath(), "grandcoopv-layout-" + Guid.NewGuid().ToString("N"));
            try
            {
                string dataFolder = Path.Combine(tmpRoot, "Resources", "Server", "data", "GrandCoopV");
                string legacyDir = Path.Combine(tmpRoot, "Resources", "Server", "StoryCoopSync");
                string legacyProfiles = Path.Combine(legacyDir, "profiles");
                Directory.CreateDirectory(legacyProfiles);
                Directory.CreateDirectory(Path.Combine(dataFolder, "profiles"));

                // Seed a legacy config + legacy profile + duplicate slug-only profile inside data/profiles
                File.WriteAllText(Path.Combine(legacyDir, "StoryCoopConfig.json"), "{\"HostUsername\":\"PlayerOne\"}");
                File.WriteAllText(Path.Combine(legacyProfiles, "player_alpha.json"), "{\"Username\":\"Player_Alpha\",\"Profile\":\"v=2;en=1\"}");
                File.WriteAllText(Path.Combine(dataFolder, "profiles", "player_beta.json"), "{\"Username\":\"Player_Beta\",\"Profile\":\"v=2;en=1\"}");

                // Both explicit DataFolder and default fallback resolve to Resources/Server/data/GrandCoopV
                var explicitPaths = new ServerPaths(tmpRoot, "GrandCoopV", dataFolder);
                var defaultPaths = new ServerPaths(tmpRoot, "GrandCoopV", null);
                Assert.Equal(explicitPaths.DataDir, defaultPaths.DataDir);
                Assert.Equal(Path.GetFullPath(Path.Combine(dataFolder, "StoryCoopConfig.json")), explicitPaths.ConfigPath);
                Assert.Equal(Path.GetFullPath(Path.Combine(dataFolder, "profiles")), explicitPaths.ProfilesDir);

                Assert.True(ServerDataMigration.MigrateConfigIfNeeded(explicitPaths, out string migratedFrom));
                Assert.Contains("StoryCoopSync", migratedFrom);
                Assert.Contains("PlayerOne", File.ReadAllText(explicitPaths.ConfigPath));

                int migratedProfiles = ServerDataMigration.MigrateLegacyProfiles(explicitPaths);
                Assert.Equal(2, migratedProfiles);

                string expectedAlpha = Path.Combine(explicitPaths.ProfilesDir, ProfileStorage.BuildProfileFileName("Player_Alpha"));
                string expectedBeta = Path.Combine(explicitPaths.ProfilesDir, ProfileStorage.BuildProfileFileName("Player_Beta"));
                Assert.True(File.Exists(expectedAlpha));
                Assert.True(File.Exists(expectedBeta));
                // Legacy slug-only duplicate inside data/profiles is removed after consolidation
                Assert.False(File.Exists(Path.Combine(explicitPaths.ProfilesDir, "player_beta.json")));
            }
            finally
            {
                if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true);
            }
        }

        [Fact]
        public void ChunkReassembler_HandlesOutOfOrderAndRejectsBadHashOrOverflow()
        {
            var reassembler = new ChunkReassembler(maxTotalBytes: 1024, maxChunks: 8);
            byte[] payload = Encoding.UTF8.GetBytes("GrandCoopV-verified-payload-123456");
            string hash = ChunkReassembler.ComputeFullSha256Upper(payload);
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

        private sealed class RecordingPartnerSaveBackend : IPartnerSaveBackend
        {
            public int ModelHash = unchecked((int)0x9B810FA2);
            public int Money = 4500;
            public int RestoreCalls = 0;
            public int MoneyWriteCalls = 0;
            public int RemoveAllCalls = 0;
            public List<uint> RemovedWeapons = new List<uint>();
            public List<SavedWeaponEntry> Weapons = new List<SavedWeaponEntry>();

            public PartnerSaveSnapshot CaptureCurrentState()
            {
                var copy = new List<SavedWeaponEntry>(Weapons.Count);
                for (int i = 0; i < Weapons.Count; i++)
                {
                    copy.Add(Weapons[i].Clone());
                }
                return new PartnerSaveSnapshot
                {
                    OriginalModelHash = ModelHash,
                    OriginalMoney = Money,
                    OriginalWeapons = copy
                };
            }

            public void GrantCoopWeapon(uint weaponHash, int ammo)
            {
                for (int i = 0; i < Weapons.Count; i++)
                {
                    if (Weapons[i].WeaponHash == weaponHash)
                    {
                        if (Weapons[i].Ammo < 80 && ammo > 80)
                            Weapons[i].Ammo = Math.Max(Weapons[i].Ammo, ammo);
                        return;
                    }
                }
                Weapons.Add(new SavedWeaponEntry { WeaponHash = weaponHash, Ammo = Math.Max(250, ammo), TintIndex = 0 });
            }

            public void ApplyRestorePlan(PartnerSaveSnapshot baseline, WeaponRestorePlan plan)
            {
                RestoreCalls++;
                ModelHash = baseline.OriginalModelHash;

                for (int i = 0; i < plan.WeaponsToRemove.Count; i++)
                {
                    uint rem = plan.WeaponsToRemove[i];
                    RemovedWeapons.Add(rem);
                    Weapons.RemoveAll(w => w.WeaponHash == rem);
                }

                for (int i = 0; i < plan.WeaponsToRestore.Count; i++)
                {
                    WeaponRestoreEntry r = plan.WeaponsToRestore[i];
                    SavedWeaponEntry existing = Weapons.Find(w => w.WeaponHash == r.WeaponHash);
                    if (existing == null)
                    {
                        existing = new SavedWeaponEntry { WeaponHash = r.WeaponHash };
                        Weapons.Add(existing);
                    }
                    existing.Ammo = r.TargetAmmo;
                    existing.TintIndex = r.TargetTintIndex;
                    for (int k = 0; k < r.ComponentsToRemove.Count; k++)
                        existing.Components.Remove(r.ComponentsToRemove[k]);
                    for (int k = 0; k < r.ComponentsToAdd.Count; k++)
                        if (!existing.Components.Contains(r.ComponentsToAdd[k]))
                            existing.Components.Add(r.ComponentsToAdd[k]);
                }

                if (Money != baseline.OriginalMoney)
                {
                    MoneyWriteCalls++;
                    Money = baseline.OriginalMoney;
                }
            }
        }

        private static List<SavedWeaponEntry> BuildEndgame55WeaponFixture()
        {
            // Synthetic 55-weapon endgame story loadout including base + DLC weapons, tints, and multiple attachments
            var list = new List<SavedWeaponEntry>(55);
            uint[] dlcAndBaseHashes = new uint[]
            {
                0x1B06D571, 0x5EF9FEC4, 0x22D8FE39, 0x99AEEB3B, 0xD205520E, // Pistols + Heavy Pistol (DLC)
                0xBFD21232, 0xBFEFFF6D, 0x83BF0278, 0xAF113F99, 0xC0A3098D, // SNS Pistol (DLC) + Special Carbine (DLC)
                0x7F229F94, 0x61012683, 0xC734385A, 0xA89CB99E, 0x0A3D4D34, // Bullpup, Gusenberg, Marksman, Musket, Combat PDW (DLC)
                0xD8DF3C3C, 0xDD5DF8D9, 0x47757124, 0x63AB0442, 0x13532244  // Knuckle, Machete, Flare Gun, Homing Launcher, MicroSMG
            };
            for (int i = 0; i < 55; i++)
            {
                uint hash = i < dlcAndBaseHashes.Length ? dlcAndBaseHashes[i] : (0x50000000u + (uint)i);
                var comps = new List<uint>();
                if (i % 2 == 0) comps.Add(0x40000000u + (uint)(i * 3 + 1));
                if (i % 3 == 0) comps.Add(0x40000000u + (uint)(i * 3 + 2));
                if (i % 5 == 0) comps.Add(0x40000000u + (uint)(i * 3 + 3));
                list.Add(new SavedWeaponEntry
                {
                    WeaponHash = hash,
                    Ammo = 100 + i * 17,
                    TintIndex = i % 8,
                    Components = comps
                });
            }
            return list;
        }

        [Fact]
        public void PartnerSaveGuard_PreservesAll55EndgameWeaponsAttachmentsAndTintsWithDiffOnlyRestore()
        {
            var backend = new RecordingPartnerSaveBackend
            {
                Weapons = BuildEndgame55WeaponFixture()
            };
            var expectedBaseline = BuildEndgame55WeaponFixture();
            var guard = new PartnerSaveGuard();

            guard.EnterPartnerSession(backend);
            guard.UpdateAuthoritativeWalletBalance(100000);
            Assert.True(guard.TrySpendCoopCash(250));
            Assert.Equal(99750, guard.CoopWalletCash);
            Assert.Equal(4500, backend.Money);

            // Simulate temporary co-op session changes: model swap, 3 new co-op weapons, spent ammo, altered tint & component
            backend.ModelHash = 0x705E61F2;
            guard.GrantSessionWeapon(backend, 0xB1CA77B1u, 15);   // RPG added in co-op
            guard.GrantSessionWeapon(backend, 0x42BF8A85u, 900);  // Minigun added in co-op
            guard.GrantSessionWeapon(backend, 0xA284510Bu, 12);   // Grenade Launcher added in co-op
            backend.Weapons[0].Ammo = 12;
            backend.Weapons[0].TintIndex = 6;
            backend.Weapons[0].Components.Add(0x99990001u);       // Temporary co-op suppressor
            backend.Weapons[6].Components.Clear();                // Lost attachments during co-op

            guard.ExitPartnerSession(backend);

            Assert.Equal(1, backend.RestoreCalls);
            Assert.Equal(0, backend.RemoveAllCalls);
            Assert.Equal(0, backend.MoneyWriteCalls);
            Assert.Equal(3, backend.RemovedWeapons.Count);
            Assert.Contains(0xB1CA77B1u, backend.RemovedWeapons);
            Assert.Contains(0x42BF8A85u, backend.RemovedWeapons);
            Assert.Contains(0xA284510Bu, backend.RemovedWeapons);

            Assert.Equal(unchecked((int)0x9B810FA2), backend.ModelHash);
            Assert.Equal(4500, backend.Money);
            Assert.Equal(55, backend.Weapons.Count);

            for (int i = 0; i < expectedBaseline.Count; i++)
            {
                SavedWeaponEntry exp = expectedBaseline[i];
                SavedWeaponEntry actual = backend.Weapons.Find(w => w.WeaponHash == exp.WeaponHash);
                Assert.NotNull(actual);
                Assert.Equal(exp.Ammo, actual.Ammo);
                Assert.Equal(exp.TintIndex, actual.TintIndex);
                Assert.Equal(exp.Components.Count, actual.Components.Count);
                for (int c = 0; c < exp.Components.Count; c++)
                {
                    Assert.Contains(exp.Components[c], actual.Components);
                }
            }
            Assert.Equal(-1, guard.CoopWalletCash);
        }

        [Fact]
        public void PartnerSaveGuard_SkipRestoreOnHotReloadLeavesInventoryUntouched()
        {
            var backend = new RecordingPartnerSaveBackend
            {
                Weapons = BuildEndgame55WeaponFixture()
            };
            var guard = new PartnerSaveGuard();
            guard.EnterPartnerSession(backend);
            guard.GrantSessionWeapon(backend, 0xB1CA77B1u, 10);

            guard.ExitPartnerSession(backend, skipRestore: true);

            Assert.Equal(0, backend.RestoreCalls);
            Assert.Equal(56, backend.Weapons.Count);
        }

        [Fact]
        public void CoopWalletEngine_SharesSingleAuthoritativePoolAcrossMultiplePartners()
        {
            var wallet = new CoopWalletEngine();
            Assert.True(wallet.SyncHostBalance(100000));
            Assert.Equal(100000, wallet.CurrentBalance);

            // Partner A spends $12,000 and Partner B spends $8,000 from the same session pool
            Assert.True(wallet.TrySpend(12000, out int afterA));
            Assert.Equal(88000, afterA);
            Assert.True(wallet.TrySpend(8000, out int afterB));
            Assert.Equal(80000, afterB);

            // Overdraft by Partner C fails without corrupting the balance
            Assert.False(wallet.TrySpend(85000, out int afterOverdraft));
            Assert.Equal(80000, afterOverdraft);

            // Host earns a $25,000 mission payout -> shared pool increases by delta (+$25,000) without refunding spends
            Assert.True(wallet.SyncHostBalance(125000));
            Assert.Equal(105000, wallet.CurrentBalance);

            // Reset on Host swap clears state cleanly
            wallet.Reset();
            Assert.False(wallet.IsInitialized);
        }

        [Fact]
        public void SaveRateLimiter_ThrottlesBurstAndRecoversAfterWindow()
        {
            var limiter = new SaveRateLimiter(maxEventsInWindow: 3, windowSeconds: 5);
            DateTime t0 = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);

            Assert.True(limiter.Allow(1, t0));
            Assert.True(limiter.Allow(1, t0.AddSeconds(1)));
            Assert.True(limiter.Allow(1, t0.AddSeconds(2)));
            Assert.False(limiter.Allow(1, t0.AddSeconds(3)));

            // Different client is unaffected
            Assert.True(limiter.Allow(2, t0.AddSeconds(3)));

            // After window passes, client 1 is allowed again
            Assert.True(limiter.Allow(1, t0.AddSeconds(6)));
        }
    }
}
