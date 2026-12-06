using System.Collections.Generic;
using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class DialogueReplayTests
    {
        [Fact]
        public void CaptureStillSendsStopAfterARecentRootSuppressesAReplacement()
        {
            var gate = new DialogueCaptureGate();
            Assert.True(gate.OnOngoing("BANK|A", 0));
            Assert.True(gate.OnOngoing("BANK|B", 500));
            Assert.False(gate.OnOngoing("BANK|A", 1000));

            Assert.False(gate.OnIdle(1200));
            Assert.False(gate.OnIdle(2699));
            Assert.True(gate.OnIdle(2700));
            Assert.False(gate.OnIdle(5000));

            Assert.False(gate.OnOngoing("BANK|A", 7999));
            Assert.False(gate.OnIdle(8000));
            Assert.False(gate.OnIdle(9500));
            Assert.True(gate.OnOngoing("BANK|A", 9501));
        }

        [Fact]
        public void NativeActivityWithoutResolvedLabelsRestartsTheIdleDebounce()
        {
            var gate = new DialogueCaptureGate();
            Assert.True(gate.OnOngoing("BANK|A", 0));
            Assert.False(gate.OnIdle(1000));
            gate.OnActivity();

            Assert.False(gate.OnIdle(3000));
            Assert.False(gate.OnIdle(4499));
            Assert.True(gate.OnIdle(4500));
        }

        [Fact]
        public void CaptureResetDropsCooldownWhenTheRoleChanges()
        {
            var gate = new DialogueCaptureGate();
            Assert.True(gate.OnOngoing("BANK|A", 0));
            gate.Reset();

            Assert.False(gate.OnIdle(100));
            Assert.True(gate.OnOngoing("BANK|A", 100));
        }

        [Fact]
        public void CaptureEvictsOnlyTheOldestCooldownWhenFull()
        {
            var gate = new DialogueCaptureGate();
            for (int i = 0; i <= 32; i++)
                Assert.True(gate.OnOngoing("BANK|" + i, i));

            Assert.False(gate.OnOngoing("BANK|31", 100));
            Assert.True(gate.OnOngoing("BANK|0", 110));
        }

        [Fact]
        public void StopInvalidatesQueuedStartAndCanOnlyStopTheInstanceItCaptured()
        {
            var scope = new DialogueReplayScope();
            scope.SetRole(false, 42);
            DialogueReplayInstance first = scope.ReceiveStart();
            Assert.True(scope.CanStart(first));

            DialogueReplayInstance stop = scope.ReceiveStop();
            Assert.False(scope.CanStart(first));
            Assert.True(scope.CanStop(stop, first));
            Assert.False(scope.CanStop(stop, default));
            Assert.False(scope.ReceiveStop().IsValid);

            DialogueReplayInstance second = scope.ReceiveStart();
            Assert.True(second.Number > first.Number);
            Assert.True(scope.CanStart(second));
            Assert.False(scope.CanStop(stop, second));
            Assert.True(scope.CanStop(scope.ReceiveStop(), second));
        }

        [Fact]
        public void ANewStartSupersedesQueuedWorkAndStopForTheNewStartCannotCancelOldPlayback()
        {
            var scope = new DialogueReplayScope();
            scope.SetRole(false, 42);
            DialogueReplayInstance active = scope.ReceiveStart();
            DialogueReplayInstance queued = scope.ReceiveStart();
            Assert.False(scope.CanStart(active));
            Assert.True(scope.CanStart(queued));

            DialogueReplayInstance stop = scope.ReceiveStop();
            Assert.False(scope.CanStart(queued));
            Assert.True(scope.CanStop(stop, queued));
            Assert.False(scope.CanStop(stop, active));
        }

        [Fact]
        public void RoleEpochInvalidatesHistoryAcrossRoleChangesAndNewHosts()
        {
            var scope = new DialogueReplayScope();
            Assert.False(scope.ReceiveStart().IsValid);
            scope.SetRole(false, 42);
            DialogueReplayInstance first = scope.ReceiveStart();
            scope.SetRole(false, 42);
            Assert.True(scope.CanStart(first));

            scope.SetRole(false, 99);
            Assert.False(scope.IsInCurrentRole(first));
            Assert.False(scope.CanStop(first, first));
            DialogueReplayInstance next = scope.ReceiveStart();
            Assert.True(next.Number > first.Number);
            Assert.True(next.RoleEpoch > first.RoleEpoch);

            scope.SetRole(true, 17);
            Assert.False(scope.ReceiveStart().IsValid);
            Assert.False(scope.ReceiveStop().IsValid);
            Assert.False(scope.CanStart(next));
            scope.SetRole(false, 99);
            Assert.False(scope.CanStart(next));
        }

        [Fact]
        public void MediaDisableInvalidatesQueuedWorkBeforeReenable()
        {
            var scope = new DialogueReplayScope();
            scope.SetRole(false, 42);
            DialogueReplayInstance replay = scope.ReceiveStart();
            DialogueReplayInstance stop = scope.ReceiveStop();
            scope.Invalidate();

            Assert.False(scope.CanStop(stop, replay));
            DialogueReplayInstance next = scope.ReceiveStart();
            Assert.True(scope.CanStart(next));
            Assert.False(scope.CanStop(stop, next));
        }

        [Fact]
        public void ResolvingExplicitLinesPreservesTheirOriginalSpeakerTripletIndices()
        {
            var bank = new Dictionary<string, string>
            {
                ["ROOTSL"] = "103214325",
                ["L1A"] = "VOICE_ONE",
                ["L3A"] = "VOICE_THREE"
            };
            List<DialogueConversationLine> lines = DialogueSyncPolicy.ResolveLines(
                "ROOT", "L1||L3", 0, name => bank.TryGetValue(name, out string value) ? value : null, label => label == "L1");

            Assert.Collection(lines,
                first =>
                {
                    Assert.Equal("VOICE_ONE", first.Audio);
                    Assert.Equal("L1", first.Subtitle);
                    Assert.Equal(1, first.Speaker);
                },
                third =>
                {
                    Assert.Equal("VOICE_THREE", third.Audio);
                    Assert.Equal("VOICE_THREE", third.Subtitle);
                    Assert.Equal(3, third.Speaker);
                    Assert.Equal(2, third.Listener);
                    Assert.Equal(5, third.Audibility);
                });
        }

        [Theory]
        [InlineData("MISSING")]
        [InlineData("||")]
        [InlineData("BAD|MISSING")]
        public void UnresolvableExplicitLinesDoNotPlayAGuessedReplacement(string labels)
        {
            var bank = new Dictionary<string, string> { ["ROOT_1A"] = "OTHER_VOICE", ["BADA"] = "NULL" };
            Assert.Empty(DialogueSyncPolicy.ResolveLines("ROOT", labels, 0,
                name => bank.TryGetValue(name, out string value) ? value : null, _ => true));
        }

        [Theory]
        [InlineData("ROOT_1A", false)]
        [InlineData("ROOTA", true)]
        public void LegacyRootOnlyPacketsCanStillResolveNamedAudio(string label, bool single)
        {
            var lines = DialogueSyncPolicy.ResolveLines("ROOT", "", 2, name => name == label ? "AUDIO" : null, _ => true);
            var line = Assert.Single(lines);
            Assert.Equal(single, line.Single);
            Assert.Equal(2, line.Speaker);
        }

        [Fact]
        public void EmptyBankDoesNotYieldPlayableLines()
        {
            Assert.Empty(DialogueSyncPolicy.ResolveLines("ROOT", "", 0, _ => null, _ => false));
        }

        [Fact]
        public void CompactSpeakersPayloadPrioritizesActiveSlSpeakersWithin128ByteWireCap()
        {
            var speakers = new List<KeyValuePair<int, string>>
            {
                new KeyValuePair<int, string>(0, "MICHAEL"),
                new KeyValuePair<int, string>(1, "FBI5A_SCIENTIST1"),
                new KeyValuePair<int, string>(2, "FBI5A_SCIENTIST2"),
                new KeyValuePair<int, string>(3, "DAVE_NORTON"),
                new KeyValuePair<int, string>(4, "STEVE_HAINES"),
                new KeyValuePair<int, string>(5, "FBI5A_GUARD_ALPHA"),
                new KeyValuePair<int, string>(6, "FBI5A_GUARD_BETA"),
                new KeyValuePair<int, string>(7, "FBI5A_INTERCOM_VOICE"),
                new KeyValuePair<int, string>(8, "FBI5A_PILOT_ONE"),
                new KeyValuePair<int, string>(9, "TREVOR")
            };

            // SL references slots 9 (Trevor) and 0 (Michael) as speakers.
            string compact = DialogueSyncPolicy.CompactSpeakersPayload(speakers, "901091", 128);
            Assert.True(compact.Length <= 128, "Speaker payload exceeded 128 chars: " + compact.Length);
            Assert.Contains("9:TREVOR", compact);
            Assert.Contains("0:MICHAEL", compact);
        }

        [Fact]
        public void CompactLinesPayloadTruncatesCleanlyOnLabelBoundary()
        {
            var labels = new List<string>();
            for (int i = 0; i < 40; i++) labels.Add("fbi5a_chat_line_" + i);
            string compact = DialogueSyncPolicy.CompactLinesPayload(labels, 100);
            Assert.True(compact.Length <= 100);
            Assert.DoesNotContain("||", compact);
            Assert.False(compact.EndsWith("|"));
        }

        [Fact]
        public void DialogueStartMessageAcceptsExpandedSpeakerListUpTo512Chars()
        {
            string longSpeakers = "0:MICHAEL|1:SCI1|2:SCI2|3:DAVE|4:STEVE|5:GUARD1|6:GUARD2|7:INTERCOM|8:PILOT1|9:TREVOR|10:FRANKLIN|11:LESTER|12:LAMAR|13:EXTRA_SPEAKER";
            Assert.True(longSpeakers.Length > 128);
            bool ok = GrandCoopV.Protocol.DialogueStartMessage.TryDecode(
                new object[] { "fbi5aAU", "fbi5a_chat", longSpeakers, "fbi5a_chat_1|fbi5a_chat_2" },
                out GrandCoopV.Protocol.DialogueStartMessage msg);
            Assert.True(ok);
            Assert.Equal(longSpeakers, msg.LineName);
        }
        [Fact]
        public void LongConversationThatPausesBrieflyDoesNotLoopFromLineOneOnResume()
        {
            var gate = new DialogueCaptureGate();
            Assert.True(gate.OnOngoing("fbi5aAU|fbi5a_chat", 0));
            // Still ongoing 30 seconds later, refreshing the cooldown timestamp.
            Assert.False(gate.OnOngoing("fbi5aAU|fbi5a_chat", 30000));
            // Brief 3.5s pause triggers STOP, then Host resumes the same root 2s later.
            Assert.False(gate.OnIdle(30500));
            Assert.True(gate.OnIdle(30500 + DialogueCaptureGate.StopDebounceMs));
            Assert.False(gate.OnOngoing("fbi5aAU|fbi5a_chat", 30500 + DialogueCaptureGate.StopDebounceMs + 2000));
        }
    }
}
