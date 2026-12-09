using System.Collections.Generic;
using GrandCoopV.Core;
using Xunit;

namespace GrandCoopV.Tests
{
    public sealed class EnvAndTowSyncTests
    {
        // Realistic 9-field door entry as produced by DoorSyncController.BuildHostDoorsPayload
        private const string RealDoorEntry = "123456,7890,-813.60,179.47,72.16,1,5,0.80,12.00";

        [Fact]
        public void EnvToken_StandaloneRoundTrip()
        {
            var sample = new EnvSyncSample(3, 4.56f, 3.14f);
            string token = EnvAndTowSyncCodec.EncodeEnvToken(sample);
            Assert.Equal("ENV:3,46,314", token);

            EnvSyncSample parsed;
            Assert.True(EnvAndTowSyncCodec.TryParseEnvToken(token, out parsed));
            Assert.Equal(3, parsed.DayOfWeek);
            Assert.Equal(4.6f, parsed.WindSpeed, 3);
            Assert.Equal(3.14f, parsed.WindDirection, 3);
        }

        [Fact]
        public void EnvToken_ClampsOutOfRangeValues()
        {
            var sample = new EnvSyncSample(9, 80f, -1f);
            string token = EnvAndTowSyncCodec.EncodeEnvToken(sample);
            Assert.Equal("ENV:6,500,0", token);

            EnvSyncSample parsed;
            Assert.True(EnvAndTowSyncCodec.TryParseEnvToken(token, out parsed));
            Assert.Equal(6, parsed.DayOfWeek);
            Assert.Equal(50f, parsed.WindSpeed, 3);
            Assert.Equal(0f, parsed.WindDirection, 3);
        }

        [Fact]
        public void EnvToken_RoundTripsMixedWithRealDoorEntries()
        {
            string encoded = EnvAndTowSyncCodec.AppendTokens(
                RealDoorEntry + ";999,111,1.00,2.00,3.00,0,2,0.00,8.00",
                EnvAndTowSyncCodec.EncodeEnvToken(new EnvSyncSample(5, 12f, 6.28f)));

            EnvSyncSample parsed;
            Assert.True(EnvAndTowSyncCodec.TryParseEnvToken(encoded, out parsed));
            Assert.Equal(5, parsed.DayOfWeek);
            Assert.Equal(12f, parsed.WindSpeed, 3);
            Assert.Equal(6.28f, parsed.WindDirection, 3);
        }

        [Fact]
        public void EnvToken_MissingOrMalformed_ReturnsFalse()
        {
            EnvSyncSample parsed;
            Assert.False(EnvAndTowSyncCodec.TryParseEnvToken("", out parsed));
            Assert.False(EnvAndTowSyncCodec.TryParseEnvToken(null, out parsed));
            Assert.False(EnvAndTowSyncCodec.TryParseEnvToken(RealDoorEntry, out parsed));
            Assert.False(EnvAndTowSyncCodec.TryParseEnvToken("ENV:3,46", out parsed));
            Assert.False(EnvAndTowSyncCodec.TryParseEnvToken("ENV:3,46,x", out parsed));
            Assert.False(EnvAndTowSyncCodec.TryParseEnvToken("ENV:x,46,314", out parsed));
        }

        [Fact]
        public void AppendTokens_JoinsNonEmptyWithSemicolons()
        {
            Assert.Equal("A;B", EnvAndTowSyncCodec.AppendTokens("A", "B"));
            Assert.Equal("A", EnvAndTowSyncCodec.AppendTokens("A", ""));
            Assert.Equal("A", EnvAndTowSyncCodec.AppendTokens("A", null));
            Assert.Equal("B", EnvAndTowSyncCodec.AppendTokens("", "B"));
            Assert.Equal("", EnvAndTowSyncCodec.AppendTokens("", ""));
            Assert.Equal("", EnvAndTowSyncCodec.AppendTokens(null, null));
        }

        [Fact]
        public void TowTokens_RoundTrip()
        {
            var links = new List<TowLinkEntry>
            {
                new TowLinkEntry(11, 22, false),
                new TowLinkEntry(33, 44, true),
            };
            string encoded = EnvAndTowSyncCodec.EncodeTowTokens(links);
            Assert.Equal("TOW:11,22,0;TOW:33,44,1", encoded);

            List<TowLinkEntry> parsed = EnvAndTowSyncCodec.ParseTowTokens(encoded);
            Assert.Equal(2, parsed.Count);
            Assert.Equal(11, parsed[0].CarrierSyncId);
            Assert.Equal(22, parsed[0].CargoSyncId);
            Assert.False(parsed[0].IsCargobob);
            Assert.Equal(33, parsed[1].CarrierSyncId);
            Assert.Equal(44, parsed[1].CargoSyncId);
            Assert.True(parsed[1].IsCargobob);
        }

        [Fact]
        public void TowTokens_CapsAtMaxTowLinks()
        {
            var links = new List<TowLinkEntry>();
            for (int i = 1; i <= 8; i++) links.Add(new TowLinkEntry(i, 100 + i, false));

            string encoded = EnvAndTowSyncCodec.EncodeTowTokens(links);
            Assert.Equal(EnvAndTowSyncCodec.MaxTowLinks, encoded.Split(';').Length);

            List<TowLinkEntry> parsed = EnvAndTowSyncCodec.ParseTowTokens(encoded + ";TOW:9,10,0;TOW:11,12,1");
            Assert.Equal(EnvAndTowSyncCodec.MaxTowLinks, parsed.Count);
        }

        [Fact]
        public void TowTokens_SkipsInvalidAndSelfTowLinks()
        {
            var links = new List<TowLinkEntry>
            {
                new TowLinkEntry(0, 22, false),   // zero carrier
                new TowLinkEntry(11, 0, false),   // zero cargo
                new TowLinkEntry(33, 33, true),   // self tow
            };
            Assert.Equal("", EnvAndTowSyncCodec.EncodeTowTokens(links));
            Assert.Equal("", EnvAndTowSyncCodec.EncodeTowTokens(null));

            Assert.Empty(EnvAndTowSyncCodec.ParseTowTokens("TOW:0,22,0;TOW:11,0,0;TOW:33,33,1"));
            Assert.Empty(EnvAndTowSyncCodec.ParseTowTokens(""));
            Assert.Empty(EnvAndTowSyncCodec.ParseTowTokens(null));
        }

        [Fact]
        public void TowTokens_IgnoreMalformedEntries()
        {
            Assert.Empty(EnvAndTowSyncCodec.ParseTowTokens("TOW:11,22"));
            Assert.Empty(EnvAndTowSyncCodec.ParseTowTokens("TOW:11,22,x,0"));
            Assert.Empty(EnvAndTowSyncCodec.ParseTowTokens("TOW:a,b,0"));
            Assert.Equal(2, EnvAndTowSyncCodec.ParseTowTokens("TOW:11,22,0;garbage;TOW:33,44,1").Count);
        }

        [Fact]
        public void TowTokens_DoNotCollideWithNineFieldDoorEntries()
        {
            // Mixed payload: real door entries + ENV + TOW tokens, ';'-delimited
            string encoded = EnvAndTowSyncCodec.AppendTokens(
                RealDoorEntry + ";TOW:11,22,0",
                EnvAndTowSyncCodec.AppendTokens(
                    EnvAndTowSyncCodec.EncodeEnvToken(new EnvSyncSample(2, 3.5f, 1.0f)),
                    EnvAndTowSyncCodec.EncodeTowTokens(new List<TowLinkEntry> { new TowLinkEntry(55, 66, true) })));

            // DoorSync-style parsing: TOW/ENV entries have < 9 comma fields and are skipped
            int doorCount = 0;
            foreach (string entry in encoded.Split(';'))
            {
                if (entry.Split(',').Length >= 9) doorCount++;
            }
            Assert.Equal(1, doorCount);

            // Codec parsing only sees its own tokens
            EnvSyncSample env;
            Assert.True(EnvAndTowSyncCodec.TryParseEnvToken(encoded, out env));
            Assert.Equal(2, env.DayOfWeek);
            List<TowLinkEntry> links = EnvAndTowSyncCodec.ParseTowTokens(encoded);
            Assert.Equal(2, links.Count);
            Assert.Equal(11, links[0].CarrierSyncId);
            Assert.Equal(55, links[1].CarrierSyncId);
            Assert.True(links[1].IsCargobob);
        }

        [Fact]
        public void ShouldApplyWind_UsesThresholdOfOneAndHalf()
        {
            Assert.False(EnvAndTowSyncCodec.ShouldApplyWind(4.0f, 5.0f));   // delta 1.0
            Assert.False(EnvAndTowSyncCodec.ShouldApplyWind(5.0f, 5.0f));   // delta 0
            Assert.True(EnvAndTowSyncCodec.ShouldApplyWind(3.4f, 5.0f));    // delta 1.6
            Assert.True(EnvAndTowSyncCodec.ShouldApplyWind(5.0f, 3.5f));    // delta 1.5 (boundary)
            Assert.True(EnvAndTowSyncCodec.ShouldApplyWind(5.0f, 6.6f));    // negative delta
        }

        [Fact]
        public void ComputeAdjustedDayForWeekday_ForwardAndBackward()
        {
            // Same weekday -> unchanged
            Assert.Equal(15, EnvAndTowSyncCodec.ComputeAdjustedDayForWeekday(15, 2, 2));
            // Forward shift stays inside 1..28
            Assert.Equal(18, EnvAndTowSyncCodec.ComputeAdjustedDayForWeekday(15, 1, 4));
            // -3 weekday difference is applied as +4 (mod 7): day 2 -> day 6
            Assert.Equal(6, EnvAndTowSyncCodec.ComputeAdjustedDayForWeekday(2, 5, 2));
        }

        [Fact]
        public void ComputeAdjustedDayForWeekday_WrapsWithin28Days()
        {
            // Day 28 + 3 days wraps to day 3
            Assert.Equal(3, EnvAndTowSyncCodec.ComputeAdjustedDayForWeekday(28, 0, 3));
            // Day 26 + 6 days wraps to day 4
            Assert.Equal(4, EnvAndTowSyncCodec.ComputeAdjustedDayForWeekday(26, 0, 6));
            // Full-week target lands back on the same day number
            Assert.Equal(20, EnvAndTowSyncCodec.ComputeAdjustedDayForWeekday(20, 3, 3));
            // Result is always a valid 1..28 day for arbitrary inputs
            for (int day = 1; day <= 31; day++)
            {
                for (int cur = 0; cur < 7; cur++)
                {
                    for (int target = 0; target < 7; target++)
                    {
                        int adjusted = EnvAndTowSyncCodec.ComputeAdjustedDayForWeekday(day, cur, target);
                        Assert.InRange(adjusted, 1, 28);
                    }
                }
            }
        }

        [Fact]
        public void ComputeRopeLength_ClampsPerVehicleType()
        {
            // Cargobob: [2, 30]
            Assert.Equal(2.0f, EnvAndTowSyncCodec.ComputeRopeLength(0.5f, true), 3);
            Assert.Equal(30.0f, EnvAndTowSyncCodec.ComputeRopeLength(45f, true), 3);
            Assert.Equal(17.5f, EnvAndTowSyncCodec.ComputeRopeLength(17.5f, true), 3);
            // Tow truck: [1.5, 12]
            Assert.Equal(1.5f, EnvAndTowSyncCodec.ComputeRopeLength(0.2f, false), 3);
            Assert.Equal(12.0f, EnvAndTowSyncCodec.ComputeRopeLength(20f, false), 3);
            Assert.Equal(6.0f, EnvAndTowSyncCodec.ComputeRopeLength(6.0f, false), 3);
        }
    }
}