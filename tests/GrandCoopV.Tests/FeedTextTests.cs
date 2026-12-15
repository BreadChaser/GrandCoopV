using System.Linq;
using System.Text;
using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class FeedTextTests
    {
        [Fact]
        public void ShortTextIsOnePiece()
        {
            Assert.Equal(new[] { "~g~Partner joined" }, FeedText.Split("~g~Partner joined").ToArray());
        }

        [Fact]
        public void EmptyAndNullGiveNoPieces()
        {
            Assert.Empty(FeedText.Split(""));
            Assert.Empty(FeedText.Split(null));
        }

        [Fact]
        public void LongTextSplitsAt99BytesAndRejoins()
        {
            string text = new string('a', 250);
            string[] parts = FeedText.Split(text).ToArray();
            Assert.Equal(new[] { 99, 99, 52 }, parts.Select(p => p.Length).ToArray());
            Assert.Equal(text, string.Concat(parts));
        }

        [Fact]
        public void MultiByteCharactersAndSurrogatePairsStayWhole()
        {
            string text = string.Concat(Enumerable.Repeat("é😀", 40));
            string[] parts = FeedText.Split(text).ToArray();
            Assert.Equal(text, string.Concat(parts));
            Assert.All(parts, p =>
            {
                Assert.True(Encoding.UTF8.GetByteCount(p) <= FeedText.MaxComponentBytes);
                Assert.False(char.IsHighSurrogate(p[p.Length - 1]));
            });
        }
    }
}
