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
        public void ProfileStorage_PreservesVoiceAcrossLegacySavesAndLocalPreferenceRoundTrip()
        {
            string existing = "v=1;en=1;g=0;sp=0;vc=5;fa=0";
            string legacyIncoming = "v=1;en=1;g=0;sp=0;fa=0";
            string modernIncoming = "v=1;en=1;g=0;sp=0;vc=0;fa=0";

            Assert.Equal("v=1;en=1;g=0;sp=0;fa=0;vc=5", ProfileStorage.PreserveVoiceIfOmitted(existing, legacyIncoming));
            Assert.Equal(modernIncoming, ProfileStorage.PreserveVoiceIfOmitted(existing, modernIncoming));
            Assert.Equal("5", ProfileStorage.SerializeVoicePreference(5, 13));
            Assert.Equal("13", ProfileStorage.SerializeVoicePreference(99, 13));
            Assert.True(ProfileStorage.TryParseVoicePreference(" 5\r\n", 13, out int parsed));
            Assert.Equal(5, parsed);
            Assert.False(ProfileStorage.TryParseVoicePreference("99", 13, out _));
            Assert.False(ProfileStorage.TryParseVoicePreference("abc", 13, out _));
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

                // Seed a legacy config + legacy profile with UTF-8 BOM & mixed-case Username + duplicate slug-only profile
                File.WriteAllText(Path.Combine(legacyDir, "StoryCoopConfig.json"), "{\"HostUsername\":\"PlayerOne\"}");
                File.WriteAllBytes(
                    Path.Combine(legacyProfiles, "player_alpha.json"),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetBytes("{\"Username\":\"Player_Alpha\",\"Profile\":\"v=2;en=1;g=0\"}"));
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

            // Evict stale overlapping checkpoint/recycled remote vehicle on Partner immediately
            Assert.True(DuplicateVehiclePolicy.ShouldPartnerEvictStaleOverlappingRemoteVehicle(
                isPartner: true, sameModel: true, distanceMeters: 0.4f,
                thisElapsedMs: 2200L, otherElapsedMs: 120L,
                localPlayerInside: false, remotePlayerInside: false, isProtectedWingmanOrRace: false));
            Assert.False(DuplicateVehiclePolicy.ShouldPartnerEvictStaleOverlappingRemoteVehicle(
                isPartner: true, sameModel: true, distanceMeters: 0.4f,
                thisElapsedMs: 2200L, otherElapsedMs: 120L,
                localPlayerInside: true, remotePlayerInside: false, isProtectedWingmanOrRace: false));
            Assert.False(DuplicateVehiclePolicy.ShouldPartnerEvictStaleOverlappingRemoteVehicle(
                isPartner: true, sameModel: true, distanceMeters: 0.4f,
                thisElapsedMs: 400L, otherElapsedMs: 120L,
                localPlayerInside: false, remotePlayerInside: false, isProtectedWingmanOrRace: false));
        }

        private sealed class RecordingPartnerSaveBackend : IPartnerSaveBackend
        {
            public int ModelHash = unchecked((int)0x9B810FA2);
            public int Money = 4500;
            public int PlayTimeSeconds = 3600;
            public bool FailNextModelSwap = false;
            public int RestoreCalls = 0;
            public int ModelSwapCalls = 0;
            public int MoneyWriteCalls = 0;
            public List<uint> RemovedWeapons = new List<uint>();
            public List<SavedWeaponEntry> Weapons = new List<SavedWeaponEntry>();

            public PartnerSaveIdentity GetCurrentIdentity()
            {
                bool isFreemode = ModelHash == 0x705E61F2 || ModelHash == unchecked((int)0x9C9EFFD8);
                return new PartnerSaveIdentity(ModelHash, isFreemode ? 0 : PlayTimeSeconds, isFreemode);
            }

            public int ReadStoryPlayTimeForModel(int storyModelHash)
            {
                return PlayTimeSeconds;
            }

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
                    SavePlayTimeSeconds = PlayTimeSeconds,
                    CapturedUtc = DateTime.UtcNow,
                    OriginalWeapons = copy
                };
            }

            // Mirrors real GTA V SET_PLAYER_MODEL: replacing the player ped clears its weapon inventory!
            public bool RestoreOriginalModelIfNeeded(int targetModelHash)
            {
                if (targetModelHash == 0 || ModelHash == targetModelHash) return true;
                if (FailNextModelSwap)
                {
                    FailNextModelSwap = false;
                    return false;
                }
                ModelSwapCalls++;
                ModelHash = targetModelHash;
                Weapons.Clear();
                return true;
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

            public bool ApplyRestorePlan(PartnerSaveSnapshot baseline, WeaponRestorePlan plan)
            {
                RestoreCalls++;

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
                return true;
            }
        }

        private static List<SavedWeaponEntry> BuildEndgame55RealWeaponFixture()
        {
            // 55 real GTA V base + DLC weapon hashes (melee, pistols, SMGs, shotguns, rifles, MGs, snipers, heavy, throwables)
            uint[] realHashes = new uint[]
            {
                0x99B507EA, 0x678B81B1, 0x4E875F73, 0x958A4A8F, 0x84BD7BFD, 0x440E4788, 0xF9E6AA4B, 0xD8DF3C3C, 0xDD5DF8D9, 0x8BB05FD7,
                0x1B06D571, 0x5EF9FEC4, 0x22D8FE39, 0x99AEEB3B, 0xBFD21232, 0xD205520E, 0xC1B3C3D1, 0x47757124, 0x3656C8C1, 0x83839C4,
                0x13532244, 0x2BE6766B, 0xEFE7E2DF, 0x0A3D4D34, 0xDB1AA450, 0xBD248B55, 0x1D073A89, 0x7846A318, 0xE284C527, 0x9D61E50F,
                0xA89CB99E, 0x3AABBBAA, 0xEF951FBB, 0x12E82D3D, 0xBFEFFF6D, 0x83BF0278, 0xAF113F99, 0xC0A3098D, 0x7F229F94, 0x624FE830,
                0x9D07F764, 0x7FD62962, 0x61012683, 0x05FC3C11, 0x0C472FE2, 0xC734385A, 0xB1CA77B1, 0xA284510B, 0x42BF8A85, 0x7F7497E5,
                0x63AB0442, 0x93E220BD, 0x2C3731D9, 0x24B17070, 0x34A67B97
            };
            // Real GTA V weapon component hashes (clips, flashlights, scopes, suppressors, grips)
            uint[] realComponents = new uint[]
            {
                0xED265A1C, 0x359B7AAE, 0x65EA7EBB, 0xD67B4F2D, 0x9D2FBF29,
                0x7BC4CDDC, 0xA0D89C42, 0x837445AA, 0xC164F53,  0x91109691
            };

            var list = new List<SavedWeaponEntry>(realHashes.Length);
            for (int i = 0; i < realHashes.Length; i++)
            {
                var comps = new List<uint>();
                if (i >= 10 && i < 46)
                {
                    comps.Add(realComponents[i % realComponents.Length]);
                    if (i % 2 == 0) comps.Add(realComponents[(i + 3) % realComponents.Length]);
                }
                list.Add(new SavedWeaponEntry
                {
                    WeaponHash = realHashes[i],
                    Ammo = 100 + i * 17,
                    TintIndex = i % 8,
                    Components = comps
                });
            }
            return list;
        }

        [Fact]
        public void PartnerSaveGuard_FreemodeModelSwapDisconnectRestoresAll55RealWeaponsAndAttachments()
        {
            var backend = new RecordingPartnerSaveBackend
            {
                Weapons = BuildEndgame55RealWeaponFixture()
            };
            var expectedBaseline = BuildEndgame55RealWeaponFixture();
            var guard = new PartnerSaveGuard();

            guard.EnterPartnerSession(backend);

            // Simulate Freemode Partner with ZERO inventory modifications during session
            backend.ModelHash = 0x705E61F2;

            Assert.True(guard.ExitPartnerSession(backend, skipRestore: false, out _));

            // Model swap clears the ped's weapons; guard MUST re-capture post-swap and restore all 55!
            Assert.Equal(1, backend.ModelSwapCalls);
            Assert.Equal(1, backend.RestoreCalls);
            Assert.Equal(0, backend.MoneyWriteCalls);
            Assert.Equal(unchecked((int)0x9B810FA2), backend.ModelHash);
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
        }

        [Fact]
        public void PartnerSaveGuard_SameModelDiffOnlyRestoreRemovesOnlyCoopAddedWeapons()
        {
            var backend = new RecordingPartnerSaveBackend
            {
                Weapons = BuildEndgame55RealWeaponFixture()
            };
            var guard = new PartnerSaveGuard();
            guard.EnterPartnerSession(backend);

            // Grant 2 brand-new weapons that aren't in the 55-weapon fixture (Railgun + RailgunXM3)
            guard.GrantSessionWeapon(backend, 0x6D544C99u, 20);
            guard.GrantSessionWeapon(backend, 0xFEA23564u, 20);
            backend.Weapons[10].Ammo = 5;
            backend.Weapons[10].TintIndex = 7;

            Assert.True(guard.ExitPartnerSession(backend, skipRestore: false, out _));

            Assert.Equal(0, backend.ModelSwapCalls);
            Assert.Equal(2, backend.RemovedWeapons.Count);
            Assert.Contains(0x6D544C99u, backend.RemovedWeapons);
            Assert.Contains(0xFEA23564u, backend.RemovedWeapons);
            Assert.Equal(55, backend.Weapons.Count);
            Assert.Equal(100 + 10 * 17, backend.Weapons[10].Ammo);
            Assert.Equal(10 % 8, backend.Weapons[10].TintIndex);
        }

        [Fact]
        public void PartnerSaveGuard_StaleOrDifferentSaveBaselineIsDiscardedAndNeverRollsBackProgress()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), "grandcoopv-stale-" + Guid.NewGuid().ToString("N") + ".dat");
            try
            {
                DateTime t0 = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
                var backend = new RecordingPartnerSaveBackend
                {
                    ModelHash = unchecked((int)0x0D7114C9), // Michael
                    Money = 4500,
                    PlayTimeSeconds = 3600,
                    Weapons = BuildEndgame55RealWeaponFixture()
                };

                var guard1 = new PartnerSaveGuard(tmpPath);
                guard1.EnterPartnerSession(backend, t0);
                Assert.True(File.Exists(tmpPath));

                // Crash happens -> player later loads Franklin's save with $2M and new SP weapon
                backend.ModelHash = unchecked((int)0x9B22DBAF); // Franklin
                backend.Money = 2000000;
                backend.PlayTimeSeconds = 9000;
                backend.Weapons.Add(new SavedWeaponEntry { WeaponHash = 0x6D544C99u, Ammo = 10 });

                var guard2 = new PartnerSaveGuard(tmpPath);
                BaselineRecoveryOutcome outcome = guard2.RecoverOrDiscardStaleBaseline(backend, t0.AddMinutes(30), out string notice);
                Assert.Equal(BaselineRecoveryOutcome.DiscardedStaleOrMismatch, outcome);
                Assert.NotNull(notice);
                Assert.False(File.Exists(tmpPath));
                // Franklin's save is 100% untouched!
                Assert.Equal(unchecked((int)0x9B22DBAF), backend.ModelHash);
                Assert.Equal(2000000, backend.Money);
                Assert.Equal(56, backend.Weapons.Count);

                // Also test aged crash baseline (>4h) on same model -> discarded!
                guard1 = new PartnerSaveGuard(tmpPath);
                guard1.EnterPartnerSession(backend, t0);
                var guard3 = new PartnerSaveGuard(tmpPath);
                Assert.Equal(BaselineRecoveryOutcome.DiscardedStaleOrMismatch,
                    guard3.RecoverOrDiscardStaleBaseline(backend, t0.AddHours(6), out _));
                Assert.False(File.Exists(tmpPath));
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void PartnerSaveGuard_ExitRestoreFailureKeepsFileAndRetriesOnNextTick()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), "grandcoopv-retry-" + Guid.NewGuid().ToString("N") + ".dat");
            try
            {
                DateTime t0 = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
                var backend = new RecordingPartnerSaveBackend
                {
                    ModelHash = unchecked((int)0x0D7114C9),
                    Money = 4500,
                    PlayTimeSeconds = 3600,
                    Weapons = BuildEndgame55RealWeaponFixture()
                };

                var guard = new PartnerSaveGuard(tmpPath);
                guard.EnterPartnerSession(backend, t0);
                backend.ModelHash = 0x705E61F2; // Freemode
                guard.GrantSessionWeapon(backend, 0x6D544C99u, 20);

                // Simulate model swap failure on disconnect -> baseline file MUST stay and queue retry!
                backend.FailNextModelSwap = true;
                Assert.False(guard.ExitPartnerSession(backend, skipRestore: false, out string failNotice));
                Assert.NotNull(failNotice);
                Assert.True(File.Exists(tmpPath));
                Assert.True(guard.HasPendingRestoreRetry);

                // Next tick retry succeeds -> model & all 55 weapons restored, file deleted!
                Assert.True(guard.TryRetryPendingRestore(backend, out string retryNotice));
                Assert.NotNull(retryNotice);
                Assert.False(File.Exists(tmpPath));
                Assert.Equal(unchecked((int)0x0D7114C9), backend.ModelHash);
                Assert.Equal(55, backend.Weapons.Count);

                // Strict parser rejects incomplete, missing-money, wrong-version, and tampered-SHA files
                Assert.Null(PartnerBaselinePersistence.Deserialize("garbage"));
                Assert.Null(PartnerBaselinePersistence.Deserialize("v=2\nmodel=123\nsaveId=1\nutc=2026-11-30T10:00:00Z\nsha256=BAD\n"));
                Assert.Null(PartnerBaselinePersistence.Deserialize("v=1\nmodel=123\nmoney=50\nsaveId=1\nutc=2026-11-30T10:00:00Z\nsha256=BAD\n"));
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void PartnerSaveGuard_CoversEveryBaselineRecoveryOutcome()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), "grandcoopv-outcomes-" + Guid.NewGuid().ToString("N") + ".dat");
            try
            {
                DateTime t0 = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
                var backend = new RecordingPartnerSaveBackend
                {
                    ModelHash = unchecked((int)0x0D7114C9),
                    Money = 12345,
                    PlayTimeSeconds = 7200,
                    Weapons = BuildEndgame55RealWeaponFixture()
                };

                // 1. None when no baseline file exists
                var gNone = new PartnerSaveGuard(tmpPath);
                Assert.Equal(BaselineRecoveryOutcome.None, gNone.RecoverOrDiscardStaleBaseline(backend, t0, out _));

                // 2. DiscardedCorrupt when baseline file is truncated/tampered
                File.WriteAllText(tmpPath, "v=2\nmodel=123\nsha256=WRONG\n");
                var gCorrupt = new PartnerSaveGuard(tmpPath);
                Assert.Equal(BaselineRecoveryOutcome.DiscardedCorrupt, gCorrupt.RecoverOrDiscardStaleBaseline(backend, t0, out _));
                Assert.False(File.Exists(tmpPath));

                // 3. RestoredNow on matching crash (Freemode or same save with co-op weapon)
                var gStart = new PartnerSaveGuard(tmpPath);
                gStart.EnterPartnerSession(backend, t0);
                backend.ModelHash = 0x705E61F2; // Freemode during crash
                gStart.GrantSessionWeapon(backend, 0x6D544C99u, 15);

                var gRestore = new PartnerSaveGuard(tmpPath);
                Assert.Equal(BaselineRecoveryOutcome.RestoredNow,
                    gRestore.RecoverOrDiscardStaleBaseline(backend, t0.AddMinutes(5), out string okNotice));
                Assert.NotNull(okNotice);
                Assert.False(File.Exists(tmpPath));
                Assert.Equal(unchecked((int)0x0D7114C9), backend.ModelHash);
                Assert.Equal(12345, backend.Money);
                Assert.Equal(55, backend.Weapons.Count);

                // 4. RestoreFailedWillRetry when swap fails on recovery
                var gStart2 = new PartnerSaveGuard(tmpPath);
                gStart2.EnterPartnerSession(backend, t0);
                backend.ModelHash = 0x705E61F2;
                backend.FailNextModelSwap = true;

                var gFail = new PartnerSaveGuard(tmpPath);
                Assert.Equal(BaselineRecoveryOutcome.RestoreFailedWillRetry,
                    gFail.RecoverOrDiscardStaleBaseline(backend, t0.AddMinutes(5), out string retryNotice));
                Assert.NotNull(retryNotice);
                Assert.True(File.Exists(tmpPath));
                Assert.True(gFail.HasPendingRestoreRetry);

                // 5. Unknown/unreadable playtime (0) on story ped is discarded safely rather than blindly matched
                backend.ModelHash = unchecked((int)0x0D7114C9);
                backend.PlayTimeSeconds = 0;
                var gZero = new PartnerSaveGuard(tmpPath);
                Assert.Equal(BaselineRecoveryOutcome.DiscardedStaleOrMismatch,
                    gZero.RecoverOrDiscardStaleBaseline(backend, t0.AddMinutes(5), out _));
                Assert.False(File.Exists(tmpPath));
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void PartnerSaveGuard_FailedRecoveryDefersAcrossSessionKeepsHeartbeatAndRestoresOnExit()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), "grandcoopv-m2-chained-" + Guid.NewGuid().ToString("N") + ".dat");
            try
            {
                DateTime t0 = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
                var backend = new RecordingPartnerSaveBackend
                {
                    ModelHash = unchecked((int)0x0D7114C9), // Michael
                    Money = 4500,
                    PlayTimeSeconds = 3600,
                    Weapons = BuildEndgame55RealWeaponFixture()
                };

                var gPrev = new PartnerSaveGuard(tmpPath);
                gPrev.EnterPartnerSession(backend, t0);

                // Crash in Freemode with a co-op weapon -> reconnect -> recovery fails -> enters new Partner session
                backend.ModelHash = 0x705E61F2;
                gPrev.GrantSessionWeapon(backend, 0x6D544C99u, 20);
                backend.FailNextModelSwap = true;

                var gNext = new PartnerSaveGuard(tmpPath);
                Assert.Equal(BaselineRecoveryOutcome.RestoreFailedWillRetry,
                    gNext.RecoverOrDiscardStaleBaseline(backend, t0.AddMinutes(5), out _));
                Assert.True(gNext.HasPendingRestoreRetry);

                gNext.EnterPartnerSession(backend, t0.AddMinutes(6));

                // Retry MUST be deferred while active in the new session (no mid-session swap!)
                Assert.False(gNext.HasPendingRestoreRetry);
                Assert.False(gNext.TryRetryPendingRestore(backend, out _));
                Assert.Equal(0x705E61F2, backend.ModelHash);
                Assert.True(File.Exists(tmpPath));

                // Heartbeat during the session MUST advance the preserved original backup's hbSaveId
                // using Michael's playtime even if wearing Freemode or another protagonist fallback (L3)
                backend.PlayTimeSeconds = 3600 + 1800;
                Assert.True(gNext.RecordSessionHeartbeat(backend, t0.AddMinutes(36)));
                PartnerSaveSnapshot onDisk = PartnerBaselinePersistence.Deserialize(File.ReadAllText(tmpPath));
                Assert.NotNull(onDisk);
                Assert.Equal(unchecked((int)0x0D7114C9), onDisk.OriginalModelHash); // Original pre-crash baseline preserved!
                Assert.Equal(55, onDisk.OriginalWeapons.Count);
                Assert.Equal(3600 + 1800, onDisk.LastHeartbeatPlayTimeSeconds);

                // If exit restore fails again, retry MUST re-arm and finish on the next tick!
                backend.FailNextModelSwap = true;
                Assert.False(gNext.ExitPartnerSession(backend, skipRestore: false, out _));
                Assert.True(gNext.HasPendingRestoreRetry);
                Assert.True(File.Exists(tmpPath));

                Assert.True(gNext.TryRetryPendingRestore(backend, out string doneNotice));
                Assert.NotNull(doneNotice);
                Assert.False(File.Exists(tmpPath));
                Assert.Equal(unchecked((int)0x0D7114C9), backend.ModelHash);
                Assert.Equal(55, backend.Weapons.Count);
                Assert.DoesNotContain(backend.Weapons, w => w.WeaponHash == 0x6D544C99u);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void PartnerSaveGuard_LongSessionHeartbeatAllowsRecoveryAfter30MinAutosaveCrash()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), "grandcoopv-m2-" + Guid.NewGuid().ToString("N") + ".dat");
            try
            {
                DateTime t0 = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
                var backend = new RecordingPartnerSaveBackend
                {
                    ModelHash = unchecked((int)0x0D7114C9),
                    Money = 9000,
                    PlayTimeSeconds = 3600,
                    Weapons = BuildEndgame55RealWeaponFixture()
                };

                var gSession = new PartnerSaveGuard(tmpPath);
                gSession.EnterPartnerSession(backend, t0);

                // Partner switches to Freemode and plays 30 minutes with 60s heartbeats;
                // GTA autosaves at minute 20 with co-op weapon while story-protagonist playtime still ticks
                backend.ModelHash = 0x705E61F2;
                gSession.GrantSessionWeapon(backend, 0x6D544C99u, 20);
                for (int min = 1; min <= 30; min++)
                {
                    backend.PlayTimeSeconds = 3600 + min * 60;
                    Assert.True(gSession.RecordSessionHeartbeat(backend, t0.AddMinutes(min)));
                }

                // Confirm hbSaveId advanced even while wearing Freemode
                PartnerSaveSnapshot persisted = PartnerBaselinePersistence.Deserialize(File.ReadAllText(tmpPath));
                Assert.NotNull(persisted);
                Assert.Equal(3600 + 30 * 60, persisted.LastHeartbeatPlayTimeSeconds);

                // Crash at minute 30 -> relaunch loads Michael's autosave from minute 20 (+1200s past start, within heartbeat range!)
                backend.ModelHash = unchecked((int)0x0D7114C9);
                backend.PlayTimeSeconds = 3600 + 20 * 60;
                backend.Money = 9000;

                var gRecover = new PartnerSaveGuard(tmpPath);
                BaselineRecoveryOutcome outcome = gRecover.RecoverOrDiscardStaleBaseline(backend, t0.AddMinutes(35), out _);
                Assert.Equal(BaselineRecoveryOutcome.RestoredNow, outcome);
                Assert.False(File.Exists(tmpPath));
                Assert.Equal(55, backend.Weapons.Count);
                Assert.DoesNotContain(backend.Weapons, w => w.WeaponHash == 0x6D544C99u);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void PendingPurchaseTracker_GrantsOnlyOnServerApprovalAndRejectsDeniedOrTimedOut()
        {
            var tracker = new PendingPurchaseTracker(timeoutSeconds: 5);
            DateTime t0 = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
            int granted = 0;
            string lastDenied = null;

            int req1 = tracker.Register(500, () => granted++, r => lastDenied = r, t0);
            int req2 = tracker.Register(800, () => granted++, r => lastDenied = r, t0);
            int req3 = tracker.Register(300, () => granted++, r => lastDenied = r, t0);

            // Nothing granted before server reply
            Assert.Equal(0, granted);
            Assert.Equal(3, tracker.PendingCount);

            // Server denies req2 -> item NOT granted
            Assert.True(tracker.ResolveDenied(req2, "Insufficient funds"));
            Assert.Equal(0, granted);
            Assert.Equal("Insufficient funds", lastDenied);

            // Server approves req1 -> item granted once
            Assert.True(tracker.ResolveApproved(req1));
            Assert.Equal(1, granted);
            Assert.False(tracker.ResolveApproved(req1)); // idempotent

            // req3 expires cleanly without granting
            Assert.Equal(1, tracker.PruneExpired(t0.AddSeconds(10)));
            Assert.Equal(1, granted);
            Assert.Equal(0, tracker.PendingCount);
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
