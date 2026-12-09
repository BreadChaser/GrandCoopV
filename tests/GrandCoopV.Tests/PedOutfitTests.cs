using System.Linq;
using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class PedOutfitTests
    {
        private static readonly string Components = string.Join(";", Enumerable.Repeat("256,2,3", PedOutfit.ComponentCount));
        private static readonly string Props = string.Join(";", Enumerable.Repeat("-1,0", PedOutfit.PropCount));

        [Fact]
        public void ParsesV56TuplesIncludingHighDrawablesAndClearedProps()
        {
            Assert.True(PedOutfit.TryParse(123, Components, Props, out PedOutfit outfit));
            Assert.Equal(123, outfit.ModelHash);
            Assert.All(outfit.Draw, item => Assert.Equal(256, item));
            Assert.All(outfit.Tex, item => Assert.Equal(2, item));
            Assert.All(outfit.Pal, item => Assert.Equal(3, item));
            Assert.All(outfit.PropIdx, item => Assert.Equal(-1, item));
            Assert.All(outfit.PropTex, item => Assert.Equal(0, item));
        }

        [Theory]
        [InlineData("12x,0,0")]
        [InlineData("12,0.1,0")]
        [InlineData("12,0,")]
        [InlineData("12,,0")]
        [InlineData("12,0")]
        [InlineData("12,0,0,0")]
        [InlineData("2147483648,0,0")]
        [InlineData("12,0,0\0")]
        [InlineData(" 12,0,0")]
        public void RejectsAnyMalformedComponentWithoutProducingAnOutfit(string badTuple)
        {
            string components = Components.Substring(0, Components.LastIndexOf(';') + 1) + badTuple;
            Assert.False(PedOutfit.TryParse(123, components, Props, out PedOutfit outfit));
            Assert.Null(outfit);
        }

        [Theory]
        [InlineData("junk,0")]
        [InlineData("-1,junk")]
        [InlineData("0,")]
        [InlineData("0")]
        [InlineData("0,0,3")]
        public void RejectsAnyMalformedPropWithoutProducingAnOutfit(string badTuple)
        {
            string props = Props.Substring(0, Props.LastIndexOf(';') + 1) + badTuple;
            Assert.False(PedOutfit.TryParse(123, Components, props, out PedOutfit outfit));
            Assert.Null(outfit);
        }

        [Fact]
        public void RejectsMissingOrExtraSlots()
        {
            Assert.False(PedOutfit.TryParse(123, null, Props, out _));
            Assert.False(PedOutfit.TryParse(123, Components, "", out _));
            Assert.False(PedOutfit.TryParse(123, Components.Substring(0, Components.LastIndexOf(';')), Props, out _));
            Assert.False(PedOutfit.TryParse(123, Components + ";0,0,0", Props, out _));
            Assert.False(PedOutfit.TryParse(123, Components, Props.Substring(0, Props.LastIndexOf(';')), out _));
            Assert.False(PedOutfit.TryParse(123, Components, Props + ";-1,0", out _));
        }

        [Theory]
        [InlineData(256, 2, 3, false)]
        [InlineData(257, 2, 3, true)]
        [InlineData(256, 1, 3, true)]
        [InlineData(256, 2, 0, true)]
        public void DetectsPaletteOnlyChanges(int drawable, int texture, int palette, bool expected)
        {
            Assert.Equal(expected, PedOutfit.ComponentChanged(256, 2, 3, drawable, texture, palette));
        }

        [Fact]
        public void FindUniqueModelHashesExcludesDuplicateAndZeroModels()
        {
            // Two joggers sharing model 0x2222 must be excluded so outfit sync does not clone them.
            var unique = PedOutfit.FindUniqueModelHashes(new[] { 0, 0x1111, 0x2222, 0x3333, 0x2222, 0x4444, 0x2222 });
            Assert.Contains(0x1111, unique);
            Assert.Contains(0x3333, unique);
            Assert.Contains(0x4444, unique);
            Assert.DoesNotContain(0, unique);
            Assert.DoesNotContain(0x2222, unique);
            Assert.Equal(3, unique.Count);
        }

        [Fact]
        public void HasSameBodyUniform_IgnoresHeadMaskHair_AndRejectsBodyOrModelMismatch()
        {
            string crewA = "0,0,0;1,0,0;2,0,0;10,1,0;11,2,0;0,0,0;5,0,0;0,0,0;8,0,0;0,0,0;0,0,0;12,3,0";
            string crewB = "4,1,0;0,0,0;7,2,0;10,1,0;11,2,0;0,0,0;5,0,0;0,0,0;8,0,0;0,0,0;0,0,0;12,3,0";
            string diffTop = "4,1,0;0,0,0;7,2,0;10,1,0;11,2,0;0,0,0;5,0,0;0,0,0;8,0,0;0,0,0;0,0,0;15,0,0";

            Assert.True(PedOutfit.TryParse(0x7777, crewA, Props, out PedOutfit a));
            Assert.True(PedOutfit.TryParse(0x7777, crewB, Props, out PedOutfit b));
            Assert.True(PedOutfit.TryParse(0x7777, diffTop, Props, out PedOutfit c));
            Assert.True(PedOutfit.TryParse(0x8888, crewB, Props, out PedOutfit otherModel));

            Assert.True(PedOutfit.HasSameBodyUniform(a, b));
            Assert.False(PedOutfit.HasSameBodyUniform(a, c));
            Assert.False(PedOutfit.HasSameBodyUniform(a, otherModel));
            Assert.False(PedOutfit.HasSameBodyUniform(a, null));
        }
    }
}
