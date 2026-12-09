using System.Collections.Generic;
using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class SavedOutfitSlotStoreTests
    {
        [Fact]
        public void SerializeRoundTrip_PreservesSlotsAndApplyKeepsFaceAndHair()
        {
            int[] draw = new int[12];
            int[] tex = new int[12];
            int[] pDraw = new int[] { 4, 5, -1, -1, -1, -1, 2, -1 };
            int[] pTex = new int[] { 1, 2, 0, 0, 0, 0, 3, 0 };
            draw[0] = 9;
            draw[2] = 17;
            draw[11] = 42;
            tex[11] = 3;
            draw[4] = 10;

            var slots = new Dictionary<int, SavedOutfitSlot>
            {
                [2] = SavedOutfitSlot.Capture(2, 0, draw, tex, pDraw, pTex)
            };

            string raw = SavedOutfitSlotStore.Serialize(slots);
            Dictionary<int, SavedOutfitSlot> loaded = SavedOutfitSlotStore.Deserialize(raw);

            Assert.Single(loaded);
            Assert.True(loaded.ContainsKey(2));
            SavedOutfitSlot restored = loaded[2];
            Assert.Equal(42, restored.CompDraw[11]);
            Assert.Equal(3, restored.CompTex[11]);
            Assert.Equal(4, restored.PropDraw[0]);
            Assert.Equal(2, restored.PropDraw[6]);

            // Applying onto a profile with different head/hair keeps head (0) & hair (2) intact!
            int[] targetDraw = new int[12];
            int[] targetTex = new int[12];
            int[] targetPDraw = new int[] { -1, -1, -1, -1, -1, -1, -1, -1 };
            int[] targetPTex = new int[8];
            targetDraw[0] = 3;
            targetDraw[2] = 25;

            restored.ApplyTo(targetDraw, targetTex, targetPDraw, targetPTex);
            Assert.Equal(3, targetDraw[0]);
            Assert.Equal(25, targetDraw[2]);
            Assert.Equal(42, targetDraw[11]);
            Assert.Equal(3, targetTex[11]);
            Assert.Equal(10, targetDraw[4]);
            Assert.Equal(4, targetPDraw[0]);
            Assert.Equal(1, targetPTex[0]);
        }

        [Fact]
        public void ShouldAdoptActualWornComponent_AdoptsInvalidDlcGapAndHighDrawables()
        {
            // Blank/invalid DLC slot (463 rejected by GTA V, ped stayed on 464): adopt 464 so peers don't wrap to 208.
            Assert.True(SavedOutfitSlotStore.ShouldAdoptActualWornComponent(463, 0, 464, 0, configuredSlotValid: false));

            // Engine-redirected high DLC top (hood/hat swap 463 -> 464): still adopt >= 256 so peers stay in sync.
            Assert.True(SavedOutfitSlotStore.ShouldAdoptActualWornComponent(463, 0, 464, 0, configuredSlotValid: true));

            // Invalid low slot (e.g. out-of-range pants 172 -> actual 171): adopt actual worn drawable.
            Assert.True(SavedOutfitSlotStore.ShouldAdoptActualWornComponent(172, 0, 171, 0, configuredSlotValid: false));

            // Already matching or valid low slot temporarily overridden by mission gear: keep configured profile.
            Assert.False(SavedOutfitSlotStore.ShouldAdoptActualWornComponent(464, 0, 464, 0, configuredSlotValid: true));
            Assert.False(SavedOutfitSlotStore.ShouldAdoptActualWornComponent(15, 2, 22, 0, configuredSlotValid: true));
            Assert.False(SavedOutfitSlotStore.ShouldAdoptActualWornComponent(15, 0, -1, 0, configuredSlotValid: false));
        }

        [Fact]
        public void AutoSwitchProtagonistSetting_RoundTripsAndMapsHostProtagonistsToSlots1Through3()
        {
            Assert.Equal(1, SavedOutfitSlotStore.GetAutoSlotForHostProtagonist(SavedOutfitSlotStore.HashMichael));
            Assert.Equal(2, SavedOutfitSlotStore.GetAutoSlotForHostProtagonist(SavedOutfitSlotStore.HashFranklin));
            Assert.Equal(3, SavedOutfitSlotStore.GetAutoSlotForHostProtagonist(SavedOutfitSlotStore.HashTrevor));
            Assert.Equal(0, SavedOutfitSlotStore.GetAutoSlotForHostProtagonist(0x705E61F2));
            Assert.Equal("Michael", SavedOutfitSlotStore.GetProtagonistLabelForSlot(1));
            Assert.Equal("Franklin", SavedOutfitSlotStore.GetProtagonistLabelForSlot(2));
            Assert.Equal("Trevor", SavedOutfitSlotStore.GetProtagonistLabelForSlot(3));
            Assert.Null(SavedOutfitSlotStore.GetProtagonistLabelForSlot(4));

            // Persists even with zero saved slots when enabled
            string enabledEmpty = SavedOutfitSlotStore.Serialize(new Dictionary<int, SavedOutfitSlot>(), true);
            Dictionary<int, SavedOutfitSlot> loadedEmpty = SavedOutfitSlotStore.Deserialize(enabledEmpty, out bool autoEmpty);
            Assert.True(autoEmpty);
            Assert.Empty(loadedEmpty);

            // Round-trips alongside saved slots
            var slots = new Dictionary<int, SavedOutfitSlot>
            {
                [1] = SavedOutfitSlot.Capture(1, 0, new int[12], new int[12], new int[8], new int[8]),
                [3] = SavedOutfitSlot.Capture(3, 0, new int[12], new int[12], new int[8], new int[8])
            };
            string rawOn = SavedOutfitSlotStore.Serialize(slots, true);
            Dictionary<int, SavedOutfitSlot> loadedOn = SavedOutfitSlotStore.Deserialize(rawOn, out bool autoOn);
            Assert.True(autoOn);
            Assert.Equal(2, loadedOn.Count);
            Assert.True(loadedOn.ContainsKey(1));
            Assert.True(loadedOn.ContainsKey(3));

            // Legacy / disabled file defaults to false
            string rawOff = SavedOutfitSlotStore.Serialize(slots, false);
            Dictionary<int, SavedOutfitSlot> loadedOff = SavedOutfitSlotStore.Deserialize(rawOff, out bool autoOff);
            Assert.False(autoOff);
            Assert.Equal(2, loadedOff.Count);
        }

        [Fact]
        public void HelmetClearAndLocalPropReapply_HandlesHelmetToHatAndVehicleExit()
        {
            // Swapping from combat helmet (118:17) to fedora (12:0) or bare head (-1) must clear helmet first
            Assert.True(SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(0, 12, 0, 118, 17, isWearingHelmet: true));
            Assert.True(SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(0, -1, 0, 118, 17, isWearingHelmet: true));
            Assert.True(SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(0, -1, 0, -1, -1, isWearingHelmet: true));

            // Already wearing exact target hat/helmet or bare head: no clear (no flicker)
            Assert.False(SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(0, 118, 17, 118, 17, isWearingHelmet: true));
            Assert.False(SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(0, -1, 0, -1, -1, isWearingHelmet: false));
            Assert.False(SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(1, 5, 0, 2, 0, isWearingHelmet: true));

            // On foot after in-car auto-swap or stripped hat: reapply hat; inside vehicle: don't force hat
            Assert.False(SavedOutfitSlotStore.ShouldReapplyLocalProp(0, 12, 0, -1, -1, isInVehicle: true, isWearingHelmet: false));
            Assert.True(SavedOutfitSlotStore.ShouldReapplyLocalProp(0, 12, 0, -1, -1, isInVehicle: false, isWearingHelmet: false));
            Assert.True(SavedOutfitSlotStore.ShouldReapplyLocalProp(0, 12, 0, 118, 17, isInVehicle: false, isWearingHelmet: true));
            Assert.False(SavedOutfitSlotStore.ShouldReapplyLocalProp(0, 12, 0, 12, 0, isInVehicle: false, isWearingHelmet: false));
            Assert.True(SavedOutfitSlotStore.ShouldReapplyLocalProp(0, -1, 0, -1, -1, isInVehicle: false, isWearingHelmet: true));
            Assert.True(SavedOutfitSlotStore.ShouldReapplyLocalProp(1, 5, 0, -1, -1, isInVehicle: true, isWearingHelmet: false));
        }
    }
}
