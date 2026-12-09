using GrandCoopV.Core;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class MeleeAndDialogueTests
    {
        // ---------------- melee ----------------
        [Fact]
        public void MeleeSwing_BareClipDefaultsToUnarmedDict_AndDictClipSplits()
        {
            var bare = new MeleeSwingMessage(1, "short_0_punch", false);
            Assert.Equal(MeleeSwingMessage.DefaultDict, bare.Dict);
            Assert.Equal("short_0_punch", bare.Clip);

            string enc = MeleeSwingMessage.EncodeAnim(MeleeSwingPolicy.RifleDict, "short_0_punch");
            Assert.Equal("melee@rifle@streamed_core|short_0_punch", enc);
            var msg = new MeleeSwingMessage(2, enc, true);
            Assert.True(MeleeSwingMessage.TryDecode(msg.Encode(), out MeleeSwingMessage dec));
            Assert.Equal(MeleeSwingPolicy.RifleDict, dec.Dict);
            Assert.Equal("short_0_punch", dec.Clip);

            // unarmed dict is encoded as the bare clip (backward compatible with older clients)
            Assert.Equal("heavy_punch_a", MeleeSwingMessage.EncodeAnim(MeleeSwingMessage.DefaultDict, "heavy_punch_a"));
        }

        [Fact]
        public void MeleeSwing_MalformedSeparatorsFallBackSafely()
        {
            MeleeSwingMessage.SplitAnim("|clip", out string d1, out string c1);
            Assert.Equal(MeleeSwingMessage.DefaultDict, d1);
            Assert.Equal("clip", c1);
            MeleeSwingMessage.SplitAnim("dict|", out string d2, out string c2);
            Assert.Equal(MeleeSwingMessage.DefaultDict, d2);
            Assert.Equal("dict", c2);
            MeleeSwingMessage.SplitAnim(null, out string d3, out string c3);
            Assert.Equal(MeleeSwingMessage.DefaultDict, d3);
            Assert.Equal("short_0_punch", c3);
        }

        [Fact]
        public void KeyFallback_OnlyFiresForUnarmedAndMeleeWeaponsNeverFirearms()
        {
            Assert.True(MeleeSwingPolicy.AllowsKeyFallback(MeleeStyle.Unarmed));
            Assert.True(MeleeSwingPolicy.AllowsKeyFallback(MeleeStyle.SmallWeapon));
            Assert.True(MeleeSwingPolicy.AllowsKeyFallback(MeleeStyle.LargeWeapon));
            Assert.False(MeleeSwingPolicy.AllowsKeyFallback(MeleeStyle.PistolBash));
            Assert.False(MeleeSwingPolicy.AllowsKeyFallback(MeleeStyle.RifleBash));
            Assert.False(MeleeSwingPolicy.AllowsKeyFallback(MeleeStyle.None));

            MeleeKeyPick? p0 = MeleeSwingPolicy.PickKeyFallback(MeleeStyle.Unarmed, false, true, 0);
            Assert.True(p0.HasValue);
            Assert.Equal("short_0_punch", p0.Value.Clip);

            MeleeKeyPick? m0 = MeleeSwingPolicy.PickKeyFallback(MeleeStyle.LargeWeapon, false, true, 0);
            Assert.True(m0.HasValue);
            Assert.Equal("short_0_attack", m0.Value.Clip);

            Assert.Null(MeleeSwingPolicy.PickKeyFallback(MeleeStyle.PistolBash, true, true, 0));
            Assert.Null(MeleeSwingPolicy.PickKeyFallback(MeleeStyle.RifleBash, false, true, 1));
            Assert.Null(MeleeSwingPolicy.PickKeyFallback(MeleeStyle.None, true, true, 1));
            Assert.True(MeleeSwingPolicy.IsKnownDict(MeleeSwingPolicy.UnarmedVariationsDict));
        }

        [Fact]
        public void DoorSyncPolicy_MirrorsScriptedAndLockedOpenSlidingGatesWithoutLatchingHingedDoors()
        {
            Assert.True(DoorSyncPolicy.IsAutomaticOrScriptForcedDoor(0f, 1, 0.95f));
            Assert.True(DoorSyncPolicy.IsAutomaticOrScriptForcedDoor(0f, 4, 1.0f));
            Assert.True(DoorSyncPolicy.IsAutomaticOrScriptForcedDoor(0f, 6, 1.0f));
            Assert.False(DoorSyncPolicy.IsAutomaticOrScriptForcedDoor(0f, 0, 0.8f));
            Assert.Equal(
                DoorRatioAction.MirrorOpenRatio,
                DoorSyncPolicy.EvaluateHostDoorRatio(0f, 1, 1.0f, 0.0f, false));
            Assert.Equal(
                DoorRatioAction.None,
                DoorSyncPolicy.EvaluateHostDoorRatio(0f, 0, 0.8f, 0.0f, false));
        }

        [Fact]
        public void MeleeCatalog_MapsStylesToTheRealDicts_AndOnlyKnownDictsAreAccepted()
        {
            Assert.Equal(MeleeSwingPolicy.UnarmedDict, MeleeSwingPolicy.DictFor(MeleeStyle.Unarmed));
            Assert.Equal(MeleeSwingPolicy.SmallWeaponDict, MeleeSwingPolicy.DictFor(MeleeStyle.SmallWeapon));
            Assert.Equal(MeleeSwingPolicy.LargeWeaponDict, MeleeSwingPolicy.DictFor(MeleeStyle.LargeWeapon));
            Assert.Equal(MeleeSwingPolicy.PistolDict, MeleeSwingPolicy.DictFor(MeleeStyle.PistolBash));
            Assert.Equal(MeleeSwingPolicy.RifleDict, MeleeSwingPolicy.DictFor(MeleeStyle.RifleBash));
            Assert.All(new[] { MeleeStyle.Unarmed, MeleeStyle.SmallWeapon, MeleeStyle.LargeWeapon, MeleeStyle.PistolBash, MeleeStyle.RifleBash },
                s => Assert.NotEmpty(MeleeSwingPolicy.ClipsFor(s)));
            Assert.True(MeleeSwingPolicy.IsKnownDict("melee@rifle@streamed_core"));
            Assert.False(MeleeSwingPolicy.IsKnownDict("some@evil@dict"));
        }

        [Fact]
        public void ScriptedAnimCatalog_CoversYogaAndMissionDictsWithinWireLimit()
        {
            Assert.True(ScriptedAnimCatalog.IsKnownScriptedDict("missfam5_yoga"));
            Assert.True(ScriptedAnimCatalog.IsKnownScriptedDict("anim@heists@ornate_bank@hack"));
            Assert.True(ScriptedAnimCatalog.IsStopSentinel(ScriptedAnimCatalog.StopSentinelDict));
            Assert.False(ScriptedAnimCatalog.IsScriptedOrStopDict(MeleeSwingPolicy.UnarmedDict));
            Assert.All(ScriptedAnimCatalog.Groups, g =>
            {
                Assert.NotEmpty(g.Clips);
                Assert.All(g.Clips, c => Assert.True(MeleeSwingMessage.EncodeAnim(g.Dict, c).Length <= 96));
            });
        }

        [Fact]
        public void RemoteSwing_PlaysOnceWithSoftFlags()
        {
            Assert.Equal(0, MeleeSwingPolicy.PlayFlag("kick_close_a", true));
            Assert.Equal(48, MeleeSwingPolicy.PlayFlag("short_0_punch", true));
            Assert.Equal(0, MeleeSwingPolicy.PlayFlag("short_0_punch", false));
            Assert.Equal(720, MeleeSwingPolicy.DurationMs(MeleeSwingPolicy.UnarmedDict, "kick_close_a"));
            Assert.Equal(600, MeleeSwingPolicy.DurationMs(MeleeSwingPolicy.UnarmedDict, "short_0_punch"));
        }

        // ---------------- phone calls / dialogue ----------------
        [Fact]
        public void DialogueStart_PhoneFlagIsOptionalAndBackwardCompatible()
        {
            var normal = new DialogueStartMessage("BLK", "ROOT", "1:voice", "L1|L2");
            Assert.Equal(4, normal.Encode().Length);
            Assert.True(DialogueStartMessage.TryDecode(normal.Encode(), out DialogueStartMessage n));
            Assert.False(n.IsPhoneCall);

            var phone = new DialogueStartMessage("BLK", "CHI2_ONEILPH", "1:voice", "L1", true);
            object[] enc = phone.Encode();
            Assert.Equal(5, enc.Length);
            Assert.True(DialogueStartMessage.TryDecode(enc, out DialogueStartMessage p));
            Assert.True(p.IsPhoneCall);
            Assert.Equal("CHI2_ONEILPH", p.RootName);

            // old Host sending exactly 4 args still decodes
            Assert.True(DialogueStartMessage.TryDecode(new object[] { "B", "R", "S", "L" }, out DialogueStartMessage old));
            Assert.False(old.IsPhoneCall);
        }

        [Theory]
        [InlineData(true, "ANYTHING", true)]
        [InlineData(false, "CHI2_ONEILPH", true)]
        [InlineData(false, "FAM1_PHONE", true)]
        [InlineData(false, "SOL1_CALL", true)]
        [InlineData(false, "chi2_oneilph", true)]
        [InlineData(false, "HUNT1_BANTER", false)]
        [InlineData(false, "", false)]
        [InlineData(false, null, false)]
        public void PhoneDetection_UsesHostFlagOrRootNaming(bool hostFlag, string root, bool expected)
        {
            Assert.Equal(expected, DialogueSyncPolicy.IsPhoneCall(hostFlag, root));
        }

        [Fact]
        public void CaptureGate_RepeatingBanterIsSentOncePerCooldown_AndShortGapsDoNotStop()
        {
            var gate = new DialogueCaptureGate();
            const string key = "HUNT1AU|HUNT1_BANTER";

            Assert.True(gate.OnOngoing(key, 0));
            Assert.False(gate.OnOngoing(key, 500));

            // a brief gap between lines must not send STOP
            Assert.False(gate.OnIdle(1000));
            Assert.False(gate.OnIdle(1400));
            Assert.False(gate.OnOngoing(key, 1500)); // still same conversation, no restart

            // Banter restarts three more times inside the eight-second window.
            long t = 2000;
            int sends = 0;
            for (int i = 0; i < 3; i++)
            {
                gate.OnIdle(t);
                gate.OnIdle(t + DialogueCaptureGate.StopDebounceMs);
                if (gate.OnOngoing(key, t + 1600)) sends++;
                t += 1600;
            }
            Assert.Equal(0, sends);
        }

        [Fact]
        public void CaptureGate_AllowsTheSameKeyAgainAfterCooldown_AndSendsStopAfterRealSilence()
        {
            var gate = new DialogueCaptureGate();
            Assert.True(gate.OnOngoing("A|B", 0));
            Assert.False(gate.OnIdle(100));
            Assert.True(gate.OnIdle(100 + DialogueCaptureGate.StopDebounceMs)); // real end -> STOP once
            Assert.False(gate.OnIdle(99999));

            Assert.False(gate.OnOngoing("A|B", DialogueCaptureGate.RepeatCooldownMs - 1)); // still cooling down
            Assert.False(gate.OnIdle(DialogueCaptureGate.RepeatCooldownMs));
            Assert.False(gate.OnIdle(DialogueCaptureGate.RepeatCooldownMs + DialogueCaptureGate.StopDebounceMs)); // suppressed start never sent a STOP

            Assert.True(gate.OnOngoing("A|B", DialogueCaptureGate.RepeatCooldownMs + 5000));
            Assert.True(gate.OnOngoing("C|D", DialogueCaptureGate.RepeatCooldownMs + 5100)); // different key goes out immediately
        }

        [Fact]
        public void CutsceneSectionPolicy_EncodesParsesAndMasksSkippedSections()
        {
            Assert.Equal("fam_4_int_alt1", CutsceneSectionPolicy.EncodeStartPayload("fam_4_int_alt1", 0, false));
            Assert.Equal("fam_4_int_alt1|s=2", CutsceneSectionPolicy.EncodeStartPayload("fam_4_int_alt1", 2, false));
            Assert.Equal("fam_4_int_alt1|j=4", CutsceneSectionPolicy.EncodeStartPayload("fam_4_int_alt1", 4, true));

            Assert.True(CutsceneSectionPolicy.TryParsePayload("fam_4_int_alt1", out string n0, out int s0, out bool j0));
            Assert.Equal("fam_4_int_alt1", n0);
            Assert.Equal(0, s0);
            Assert.False(j0);

            Assert.True(CutsceneSectionPolicy.TryParsePayload("fam_4_int_alt1|s=2", out string n1, out int s1, out bool j1));
            Assert.Equal("fam_4_int_alt1", n1);
            Assert.Equal(2, s1);
            Assert.False(j1);

            Assert.True(CutsceneSectionPolicy.TryParsePayload("fam_4_int_alt1|j=4", out string n2, out int s2, out bool j2));
            Assert.Equal("fam_4_int_alt1", n2);
            Assert.Equal(4, s2);
            Assert.True(j2);

            Assert.Equal(0, CutsceneSectionPolicy.ComputePlaybackListMaskFromSection(0));
            int maskFrom2 = CutsceneSectionPolicy.ComputePlaybackListMaskFromSection(2);
            Assert.Equal(0, maskFrom2 & (1 << 0));
            Assert.Equal(0, maskFrom2 & (1 << 1));
            Assert.NotEqual(0, maskFrom2 & (1 << 2));
            Assert.NotEqual(0, maskFrom2 & (1 << 3));

            Assert.False(CutsceneSectionPolicy.ShouldJumpCutsceneSection(0, 1));
            Assert.True(CutsceneSectionPolicy.ShouldJumpCutsceneSection(0, 2));
            Assert.False(CutsceneSectionPolicy.ShouldJumpCutsceneSection(-1, 2));

            Assert.False(CutsceneSectionPolicy.ShouldFallbackToPlainCutsceneRequest(false, 10.0));
            Assert.False(CutsceneSectionPolicy.ShouldFallbackToPlainCutsceneRequest(true, 2.2));
            Assert.False(CutsceneSectionPolicy.ShouldFallbackToPlainCutsceneRequest(true, 5.4));
            Assert.True(CutsceneSectionPolicy.ShouldFallbackToPlainCutsceneRequest(true, 5.5));

            Assert.False(CutsceneSectionPolicy.ShouldRemoveAndDeferCutsceneRequest(false, false));
            Assert.True(CutsceneSectionPolicy.ShouldRemoveAndDeferCutsceneRequest(true, false));
            Assert.True(CutsceneSectionPolicy.ShouldRemoveAndDeferCutsceneRequest(false, true));
            Assert.True(CutsceneSectionPolicy.ShouldRemoveAndDeferCutsceneRequest(true, true));
        }
    }
}
