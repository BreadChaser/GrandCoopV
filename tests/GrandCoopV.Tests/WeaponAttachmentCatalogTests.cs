using System;
using System.Collections.Generic;
using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public class WeaponAttachmentCatalogTests
    {
        [Fact]
        public void ClassifyComponent_IdentifiesAllCoreAttachmentSlots()
        {
            var clip2 = WeaponAttachmentCatalog.ClassifyComponent("CarbineRifleClip02", 0x91109691u);
            var clip3 = WeaponAttachmentCatalog.ClassifyComponent("CarbineRifleClip03", 0xBA62E935u);
            var clip1 = WeaponAttachmentCatalog.ClassifyComponent("CarbineRifleClip01", 0x9FBE33ECu);
            var supp = WeaponAttachmentCatalog.ClassifyComponent("AtArSupp", 0x837445AAu);
            var scope = WeaponAttachmentCatalog.ClassifyComponent("AtScopeMedium", 0xA0D89C42u);
            var flsh = WeaponAttachmentCatalog.ClassifyComponent("AtArFlsh", 0x7BC4CDDCu);
            var grip = WeaponAttachmentCatalog.ClassifyComponent("AtArAfGrip", 0x0C164F53u);
            var barrel2 = WeaponAttachmentCatalog.ClassifyComponent("AtCrBarrel02", 0x8B3C480Bu);
            var barrel1 = WeaponAttachmentCatalog.ClassifyComponent("AtCrBarrel01", 0x833637FFu);
            var luxe = WeaponAttachmentCatalog.ClassifyComponent("CarbineRifleVarmodLuxe", 0xD89B9658u);

            Assert.Equal(AttachmentSlot.Clip, clip2.Slot);
            Assert.False(clip2.IsStockDefault);
            Assert.Equal(AttachmentSlot.Clip, clip3.Slot);
            Assert.True(clip3.BestScore > clip2.BestScore);
            Assert.True(clip1.IsStockDefault);
            Assert.Equal(AttachmentSlot.Muzzle, supp.Slot);
            Assert.Equal(AttachmentSlot.Optic, scope.Slot);
            Assert.Equal(AttachmentSlot.Rail, flsh.Slot);
            Assert.Equal(AttachmentSlot.Grip, grip.Slot);
            Assert.Equal(AttachmentSlot.Barrel, barrel2.Slot);
            Assert.False(barrel2.IsStockDefault);
            Assert.True(barrel1.IsStockDefault);
            Assert.Equal(AttachmentSlot.Finish, luxe.Slot);
        }

        [Fact]
        public void SelectBestAttachmentsPerSlot_PicksHighestTierPerFunctionalSlotAndSkipsStockAndFinish()
        {
            var available = new List<WeaponAttachmentInfo>
            {
                WeaponAttachmentCatalog.ClassifyComponent("CarbineRifleClip01", 1u),
                WeaponAttachmentCatalog.ClassifyComponent("CarbineRifleClip02", 2u),
                WeaponAttachmentCatalog.ClassifyComponent("CarbineRifleClip03", 3u),
                WeaponAttachmentCatalog.ClassifyComponent("AtScopeMacro", 4u),
                WeaponAttachmentCatalog.ClassifyComponent("AtScopeMedium", 5u),
                WeaponAttachmentCatalog.ClassifyComponent("AtArSupp", 6u),
                WeaponAttachmentCatalog.ClassifyComponent("AtArFlsh", 7u),
                WeaponAttachmentCatalog.ClassifyComponent("AtArAfGrip", 8u),
                WeaponAttachmentCatalog.ClassifyComponent("CarbineRifleVarmodLuxe", 9u)
            };

            List<WeaponAttachmentInfo> best = WeaponAttachmentCatalog.SelectBestAttachmentsPerSlot(available);
            Assert.Equal(5, best.Count);
            Assert.Contains(best, x => x.Hash == 3u && x.Slot == AttachmentSlot.Clip);
            Assert.Contains(best, x => x.Hash == 6u && x.Slot == AttachmentSlot.Muzzle);
            Assert.Contains(best, x => x.Hash == 5u && x.Slot == AttachmentSlot.Optic);
            Assert.Contains(best, x => x.Hash == 7u && x.Slot == AttachmentSlot.Rail);
            Assert.Contains(best, x => x.Hash == 8u && x.Slot == AttachmentSlot.Grip);
            Assert.DoesNotContain(best, x => x.Hash == 1u || x.Hash == 9u);
        }

        [Fact]
        public void ExtraComponentMap_ContainsKnownJoaatHashes()
        {
            IReadOnlyDictionary<uint, string> map = WeaponAttachmentCatalog.GetExtraComponentMap();
            uint carbineClip2 = WeaponAttachmentCatalog.ComputeJoaat("COMPONENT_CARBINERIFLE_CLIP_02");
            uint arSupp = WeaponAttachmentCatalog.ComputeJoaat("COMPONENT_AT_AR_SUPP");
            uint tacticalSupp = WeaponAttachmentCatalog.ComputeJoaat("COMPONENT_TACTICALRIFLE_SUPP");

            Assert.Equal(0x91109691u, carbineClip2);
            Assert.Equal(0x837445AAu, arSupp);
            Assert.True(map.ContainsKey(carbineClip2));
            Assert.True(map.ContainsKey(arSupp));
            Assert.True(map.ContainsKey(tacticalSupp));
        }

        [Fact]
        public void ThrowableAndExplosiveWeapons_AreExcludedFromOrphanWeaponSweep()
        {
            Assert.True(WeaponAttachmentCatalog.IsThrowableOrProjectileWeapon(WeaponAttachmentCatalog.ComputeJoaat("WEAPON_STICKYBOMB")));
            Assert.True(WeaponAttachmentCatalog.IsThrowableOrProjectileWeapon(WeaponAttachmentCatalog.ComputeJoaat("WEAPON_GRENADE")));
            Assert.True(WeaponAttachmentCatalog.IsThrowableOrProjectileWeapon(WeaponAttachmentCatalog.ComputeJoaat("WEAPON_PROXMINE")));
            Assert.True(WeaponAttachmentCatalog.IsThrowableOrProjectileWeapon(WeaponAttachmentCatalog.ComputeJoaat("WEAPON_PIPEBOMB")));
            Assert.True(WeaponAttachmentCatalog.IsThrowableOrProjectileWeapon(WeaponAttachmentCatalog.ComputeJoaat("WEAPON_MOLOTOV")));
            Assert.True(WeaponAttachmentCatalog.IsThrowableOrProjectileWeapon(WeaponAttachmentCatalog.ComputeJoaat("WEAPON_FLARE")));
            Assert.True(WeaponAttachmentCatalog.IsThrowableWeaponGroup(WeaponAttachmentCatalog.ComputeJoaat("GROUP_THROWN")));
            Assert.True(WeaponAttachmentCatalog.IsThrowableWeaponGroup(WeaponAttachmentCatalog.ComputeJoaat("GROUP_PETROLCAN")));

            // Regular firearms remain eligible for orphan floating-gun cleanup
            Assert.False(WeaponAttachmentCatalog.IsThrowableOrProjectileWeapon(WeaponAttachmentCatalog.ComputeJoaat("WEAPON_CARBINERIFLE")));
            Assert.False(WeaponAttachmentCatalog.IsThrowableOrProjectileWeapon(WeaponAttachmentCatalog.ComputeJoaat("WEAPON_PISTOL")));
            Assert.False(WeaponAttachmentCatalog.IsThrowableWeaponGroup(WeaponAttachmentCatalog.ComputeJoaat("GROUP_RIFLE")));
        }

        [Fact]
        public void PartnerLoadoutPersistence_RoundTripsWeaponsAndAttachmentsAndRejectsTampering()
        {
            var weapons = new List<SavedWeaponEntry>
            {
                new SavedWeaponEntry
                {
                    WeaponHash = 0x83BF0278u,
                    Ammo = 300,
                    TintIndex = 2,
                    Components = new List<uint> { 0x91109691u, 0x837445AAu, 0xA0D89C42u, 0x0C164F53u }
                },
                new SavedWeaponEntry
                {
                    WeaponHash = 0x1B06D571u,
                    Ammo = 120,
                    TintIndex = 5,
                    Components = new List<uint> { 0x65EA7EBBu }
                }
            };

            string raw = PartnerLoadoutPersistence.Serialize(weapons);
            List<SavedWeaponEntry> parsed = PartnerLoadoutPersistence.Deserialize(raw);
            Assert.NotNull(parsed);
            Assert.Equal(2, parsed.Count);
            Assert.Equal(0x83BF0278u, parsed[0].WeaponHash);
            Assert.Equal(2, parsed[0].TintIndex);
            Assert.Equal(4, parsed[0].Components.Count);
            Assert.Contains(0x837445AAu, parsed[0].Components);

            // Tampering with serialized payload invalidates SHA-256
            string tampered = raw.Replace(":300:", ":9999:");
            Assert.Null(PartnerLoadoutPersistence.Deserialize(tampered));
        }

        [Fact]
        public void PartnerLoadoutPersistence_DefaultStarterLoadoutRoundTripsCleanly()
        {
            List<SavedWeaponEntry> starter = PartnerLoadoutPersistence.CreateDefaultStarterLoadout();
            Assert.Equal(2, starter.Count);
            Assert.Equal(PartnerLoadoutPersistence.StarterPistolHash, starter[0].WeaponHash);
            Assert.Equal(120, starter[0].Ammo);
            Assert.Equal(PartnerLoadoutPersistence.StarterKnifeHash, starter[1].WeaponHash);

            List<SavedWeaponEntry> parsed = PartnerLoadoutPersistence.Deserialize(PartnerLoadoutPersistence.Serialize(starter));
            Assert.NotNull(parsed);
            Assert.Equal(2, parsed.Count);
            Assert.Equal(PartnerLoadoutPersistence.StarterPistolHash, parsed[0].WeaponHash);
        }

        [Fact]
        public void WorldInteractionPolicy_ClassifiesVendingAtmAndBenchProps()
        {
            int sodaHash = unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("prop_vend_soda_01"));
            int snackHash = unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("prop_vend_snak_01"));
            int atmHash = unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("prop_fleeca_atm"));
            int benchHash = unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("prop_bench_01a"));

            Assert.Equal(WorldPropInteractionKind.VendingSoda, WorldInteractionPolicy.ClassifyWorldProp(sodaHash));
            Assert.Equal(WorldPropInteractionKind.VendingSnack, WorldInteractionPolicy.ClassifyWorldProp(snackHash));
            Assert.Equal(WorldPropInteractionKind.Atm, WorldInteractionPolicy.ClassifyWorldProp(atmHash));
            Assert.Equal(WorldPropInteractionKind.BenchSeat, WorldInteractionPolicy.ClassifyWorldProp(benchHash));
            Assert.Equal(WorldPropInteractionKind.None, WorldInteractionPolicy.ClassifyWorldProp(12345));
        }

        [Fact]
        public void WorldInteractionPolicy_AllowsPromptWhenNotActivelyShootingOrAiming()
        {
            Assert.True(WorldInteractionPolicy.CanShowInteractionPrompt(false, false, false, false, false, false));
            Assert.False(WorldInteractionPolicy.CanShowInteractionPrompt(false, false, false, false, true, false));
            Assert.False(WorldInteractionPolicy.CanShowInteractionPrompt(false, false, false, false, false, true));
            Assert.False(WorldInteractionPolicy.CanShowInteractionPrompt(false, true, false, false, false, false));
            Assert.False(WorldInteractionPolicy.CanShowInteractionPrompt(false, false, true, false, false, false));
        }

        [Fact]
        public void ThrowableOrProjectileModel_ExcludesGrenadesMolotovsAndRocketsFromWorldPropSync()
        {
            Assert.True(WeaponAttachmentCatalog.IsThrowableOrProjectileModel(unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("w_ex_molotov"))));
            Assert.True(WeaponAttachmentCatalog.IsThrowableOrProjectileModel(unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("w_ex_grenadefrag"))));
            Assert.True(WeaponAttachmentCatalog.IsThrowableOrProjectileModel(unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("w_ex_pe"))));
            Assert.True(WeaponAttachmentCatalog.IsThrowableOrProjectileModel(unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("w_lr_rpg_rocket"))));
            Assert.False(WeaponAttachmentCatalog.IsThrowableOrProjectileModel(unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("prop_vend_soda_01"))));
            Assert.False(WeaponAttachmentCatalog.IsThrowableOrProjectileModel(0));
        }
    }
}
