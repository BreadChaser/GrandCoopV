using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class InteriorSyncPolicyTests
    {
        [Fact]
        public void ShouldPinInterior_PinsDisabledCappedOrUnreadyInteriorsOnly()
        {
            // Normal open & ready interior (e.g. tunnel or loaded shop): no pin needed.
            Assert.False(InteriorSyncPolicy.ShouldPinInterior(isDisabled: false, isCapped: false, isReady: true));

            // Open shop whose MLO failed to stream (e.g. Pillbox Ammu-Nation grey void): must pin.
            Assert.True(InteriorSyncPolicy.ShouldPinInterior(isDisabled: false, isCapped: false, isReady: false));
            Assert.False(InteriorSyncPolicy.ShouldRefreshInterior(isDisabled: false, isCapped: false));

            // Story mission interior disabled or capped: must pin AND refresh once.
            Assert.True(InteriorSyncPolicy.ShouldPinInterior(isDisabled: true, isCapped: false, isReady: true));
            Assert.True(InteriorSyncPolicy.ShouldRefreshInterior(isDisabled: true, isCapped: false));
            Assert.True(InteriorSyncPolicy.ShouldPinInterior(isDisabled: false, isCapped: true, isReady: true));
            Assert.True(InteriorSyncPolicy.ShouldRefreshInterior(isDisabled: false, isCapped: true));
        }

        [Fact]
        public void ShouldUnpinInterior_OnlyUnpinsWhenBothPlayersLeftAndMovedFarAway()
        {
            Assert.False(InteriorSyncPolicy.ShouldUnpinInterior(0, 0, 0, 500f, 500f));
            Assert.False(InteriorSyncPolicy.ShouldUnpinInterior(48130, 48130, 0, 500f, 500f));
            Assert.False(InteriorSyncPolicy.ShouldUnpinInterior(48130, 0, 48130, 500f, 500f));
            Assert.False(InteriorSyncPolicy.ShouldUnpinInterior(48130, 0, 0, 80f, 400f));
            Assert.False(InteriorSyncPolicy.ShouldUnpinInterior(48130, 0, 0, 400f, 80f));
            Assert.True(InteriorSyncPolicy.ShouldUnpinInterior(48130, 0, 0, 150f, 150f));
        }
    }
}
