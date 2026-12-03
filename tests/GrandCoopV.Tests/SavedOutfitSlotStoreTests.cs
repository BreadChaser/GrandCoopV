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
    }
}
