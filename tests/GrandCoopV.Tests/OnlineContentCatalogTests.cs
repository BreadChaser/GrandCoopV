using System;
using System.Collections.Generic;
using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class OnlineContentCatalogTests
    {
        [Fact]
        public void TryExtractShopControllerGlobalIndex_MatchesModernLegacyPattern()
        {
            // Simulated b2802..b3889+ shop_controller code page with global index 4542602 (0x45508A)
            int expected = 4542602;
            byte[] page = new byte[64];
            int o = 12;
            page[o + 0] = 0x2D; page[o + 1] = 0x00; page[o + 2] = 0x02; page[o + 3] = 0x00; page[o + 4] = 0x00;
            page[o + 5] = 0x2C; page[o + 6] = 0x01; page[o + 7] = 0x1A; page[o + 8] = 0x02;
            page[o + 9] = 0x56; page[o + 10] = 0x04; page[o + 11] = 0x00;
            page[o + 12] = 0x71; page[o + 13] = 0x2E; page[o + 14] = 0x00; page[o + 15] = 0x01;
            page[o + 16] = 0x62;
            page[o + 17] = (byte)(expected & 0xFF);
            page[o + 18] = (byte)((expected >> 8) & 0xFF);
            page[o + 19] = (byte)((expected >> 16) & 0xFF);
            page[o + 20] = 0x00;
            page[o + 21] = 0x04; page[o + 22] = 0x00; page[o + 23] = 0x71; page[o + 24] = 0x2E; page[o + 25] = 0x00; page[o + 26] = 0x01;

            Assert.True(MpVehicleUnlockPolicy.TryExtractShopControllerGlobalIndex(page, page.Length, out int found));
            Assert.Equal(expected, found);
        }

        [Fact]
        public void TryExtractShopControllerGlobalIndex_MatchesEarlyLegacyPatternAndRejectsGarbage()
        {
            int expected = 4537212;
            byte[] page = new byte[48];
            int o = 4;
            page[o + 0] = 0x2C; page[o + 1] = 0x01; page[o + 2] = 0x00; page[o + 3] = 0x00; page[o + 4] = 0x20;
            page[o + 5] = 0x56; page[o + 6] = 0x04; page[o + 7] = 0x00;
            page[o + 8] = 0x6E; page[o + 9] = 0x2E; page[o + 10] = 0x00; page[o + 11] = 0x01;
            page[o + 12] = 0x5F;
            page[o + 13] = (byte)(expected & 0xFF);
            page[o + 14] = (byte)((expected >> 8) & 0xFF);
            page[o + 15] = (byte)((expected >> 16) & 0xFF);
            page[o + 16] = 0x00;
            page[o + 17] = 0x04; page[o + 18] = 0x00; page[o + 19] = 0x6E; page[o + 20] = 0x2E; page[o + 21] = 0x00; page[o + 22] = 0x01;

            Assert.True(MpVehicleUnlockPolicy.TryExtractShopControllerGlobalIndex(page, page.Length, out int found));
            Assert.Equal(expected, found);

            Assert.False(MpVehicleUnlockPolicy.TryExtractShopControllerGlobalIndex(new byte[64], 64, out _));
            Assert.False(MpVehicleUnlockPolicy.TryExtractShopControllerGlobalIndex(null, 0, out _));
        }

        [Fact]
        public void FindPattern_MatchesScriptTableWithWildcards()
        {
            byte[] code = new byte[]
            {
                0x90, 0x90, 0x48, 0x03, 0x15, 0x11, 0x22, 0x33, 0x44, 0x4C, 0x23, 0xC2, 0x49, 0x8B, 0x08, 0xC3
            };
            Assert.Equal(2, MpVehicleUnlockPolicy.FindPattern(code, code.Length, MpVehicleUnlockPolicy.LegacyScriptTablePattern));
            Assert.Equal(-1, MpVehicleUnlockPolicy.FindPattern(code, 10, MpVehicleUnlockPolicy.LegacyScriptTablePattern));
        }

        [Fact]
        public void OnlineContentCatalog_HasUniqueValidVehiclesAndWeaponsInEveryCategory()
        {
            var seenVehicles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (OnlineVehicleCategory cat in Enum.GetValues(typeof(OnlineVehicleCategory)))
            {
                List<OnlineVehicleDef> list = OnlineContentCatalog.GetVehiclesByCategory(cat);
                Assert.NotEmpty(list);
                Assert.False(string.IsNullOrWhiteSpace(OnlineContentCatalog.GetVehicleCategoryName(cat)));
                for (int i = 0; i < list.Count; i++)
                {
                    OnlineVehicleDef v = list[i];
                    Assert.True(seenVehicles.Add(v.ModelName), "Duplicate vehicle model: " + v.ModelName);
                    Assert.NotEqual(0, v.ModelHash);
                    Assert.True(v.Price > 0);
                }
            }

            var seenWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (OnlineWeaponCategory cat in Enum.GetValues(typeof(OnlineWeaponCategory)))
            {
                List<OnlineWeaponDef> list = OnlineContentCatalog.GetWeaponsByCategory(cat);
                Assert.NotEmpty(list);
                Assert.False(string.IsNullOrWhiteSpace(OnlineContentCatalog.GetWeaponCategoryName(cat)));
                for (int i = 0; i < list.Count; i++)
                {
                    OnlineWeaponDef w = list[i];
                    Assert.True(seenWeapons.Add(w.WeaponName), "Duplicate weapon: " + w.WeaponName);
                    Assert.NotEqual(0u, w.WeaponHash);
                    Assert.True(w.Price > 0);
                    Assert.True(w.DefaultAmmo > 0);
                }
            }
            for (int i = 0; i < OnlineContentCatalog.Vehicles.Length; i++)
            {
                Assert.True(OnlineContentCatalog.Vehicles[i].Price <= 125000, "Vehicle too expensive for Story Mode: " + OnlineContentCatalog.Vehicles[i].DisplayName);
            }
            for (int i = 0; i < OnlineContentCatalog.Weapons.Length; i++)
            {
                Assert.True(OnlineContentCatalog.Weapons[i].Price <= 5000, "Weapon too expensive for Story Mode: " + OnlineContentCatalog.Weapons[i].DisplayName);
            }
        }

        [Fact]
        public void OnlineOwnedStore_RoundTripsPurchasedVehiclesAndWeapons()
        {
            string raw = OnlineOwnedStore.Serialize(
                new[] { "Deluxo", "kuruma2", "raiju" },
                new[] { "weapon_raypistol", "WEAPON_HEAVYRIFLE" });

            OnlineOwnedStore.Deserialize(raw, out HashSet<string> vehicles, out HashSet<string> weapons);
            Assert.Equal(3, vehicles.Count);
            Assert.Contains("deluxo", vehicles);
            Assert.Contains("kuruma2", vehicles);
            Assert.Contains("raiju", vehicles);
            Assert.Equal(2, weapons.Count);
            Assert.Contains("WEAPON_RAYPISTOL", weapons);
            Assert.Contains("WEAPON_HEAVYRIFLE", weapons);

            OnlineVehicleDef deluxo = OnlineContentCatalog.FindVehicleByModelHash(
                unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("deluxo")));
            Assert.NotNull(deluxo);
            Assert.Equal("deluxo", deluxo.ModelName);
        }
    }
}
