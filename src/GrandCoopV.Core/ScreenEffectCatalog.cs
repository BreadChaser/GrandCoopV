using System;
using System.Globalization;

namespace GrandCoopV.Core
{
    public readonly struct ScreenEffectEntry
    {
        public string Name { get; }
        public bool Looped { get; }
        public bool DrunkShake { get; }
        public bool IsDrugSkyfall { get; }

        public ScreenEffectEntry(string name, bool looped, bool drunkShake = false, bool isDrugSkyfall = false)
        {
            Name = name;
            Looped = looped;
            DrunkShake = drunkShake;
            IsDrugSkyfall = isDrugSkyfall;
        }
    }

    // Curated Story Mode ANIMPOSTFX screen effects synced from Host -> Partner over the existing 96-byte relay.
    // Every entry maps to one bit in a 64-bit mask (up to 64 entries) so start/stop transitions stay atomic.
    public static class ScreenEffectCatalog
    {
        public const string PacketDict = "FX_SET";

        public static readonly ScreenEffectEntry[] Effects = new ScreenEffectEntry[]
        {
            // Did Somebody Say Yoga? / Grass Roots / drug & hallucination trips
            new ScreenEffectEntry("DMT_flight_intro", looped: false, drunkShake: true, isDrugSkyfall: true),
            new ScreenEffectEntry("DMT_flight", looped: true, drunkShake: true, isDrugSkyfall: true),
            new ScreenEffectEntry("DrugsDrivingIn", looped: false, drunkShake: true, isDrugSkyfall: false),
            new ScreenEffectEntry("DrugsDrivingOut", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("DrugsMichaelAliensFightIn", looped: false, drunkShake: true, isDrugSkyfall: false),
            new ScreenEffectEntry("DrugsMichaelAliensFight", looped: true, drunkShake: true, isDrugSkyfall: false),
            new ScreenEffectEntry("DrugsMichaelAliensFightOut", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("DrugsTrevorClownsFightIn", looped: false, drunkShake: true, isDrugSkyfall: false),
            new ScreenEffectEntry("DrugsTrevorClownsFight", looped: true, drunkShake: true, isDrugSkyfall: false),
            new ScreenEffectEntry("DrugsTrevorClownsFightOut", looped: false, drunkShake: false, isDrugSkyfall: false),

            // Peyote, Chop vision, Rampage, Stun gun, Explosions
            new ScreenEffectEntry("PeyoteIn", looped: false, drunkShake: true, isDrugSkyfall: false),
            new ScreenEffectEntry("PeyoteOut", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("PeyoteEndIn", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("PeyoteEndOut", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("ChopVision", looped: true, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("Rampage", looped: true, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("RampageOut", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("Dont_tazeme_bro", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("ExplosionJosh3", looped: false, drunkShake: false, isDrugSkyfall: false),

            // Story Mode special ability / focus / transitions / celebrations
            new ScreenEffectEntry("FocusIn", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("FocusOut", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("RaceTurbo", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("MinigameTransitionIn", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("MinigameTransitionOut", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("HeistCelebPass", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("HeistCelebPassBW", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("HeistCelebEnd", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("HeistCelebToast", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("HeistLocate", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("HeistTripSkipFade", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("SuccessMichael", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("SuccessFranklin", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("SuccessTrevor", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("SuccessNeutral", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("CamPushInMichael", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("CamPushInFranklin", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("CamPushInTrevor", looped: false, drunkShake: false, isDrugSkyfall: false),
            new ScreenEffectEntry("CamPushInNeutral", looped: false, drunkShake: false, isDrugSkyfall: false),
        };

        public static readonly ulong ValidMask = Effects.Length >= 64 ? ulong.MaxValue : ((1UL << Effects.Length) - 1UL);
        public static readonly ulong LoopedMask = BuildFlagMask(e => e.Looped);
        public static readonly ulong DrunkShakeMask = BuildFlagMask(e => e.DrunkShake);
        public static readonly ulong DrugSkyfallMask = BuildFlagMask(e => e.IsDrugSkyfall);

        private static ulong BuildFlagMask(Func<ScreenEffectEntry, bool> pred)
        {
            ulong m = 0UL;
            for (int i = 0; i < Effects.Length && i < 64; i++)
            {
                if (pred(Effects[i])) m |= (1UL << i);
            }
            return m;
        }

        public static bool IsEffectPacket(string dict)
            => string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase);

        public static string EncodeMaskPayload(ulong mask)
            => PacketDict + "|" + (mask & ValidMask).ToString("X16", CultureInfo.InvariantCulture);

        public static bool TryParseMask(string dict, string clip, out ulong mask)
        {
            mask = 0UL;
            if (!IsEffectPacket(dict) || string.IsNullOrEmpty(clip)) return false;
            if (!ulong.TryParse(clip, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong raw)) return false;
            mask = raw & ValidMask;
            return true;
        }

        public static void ComputeTransitions(ulong previousMask, ulong nextMask, out ulong toStart, out ulong toStop)
        {
            ulong prev = previousMask & ValidMask;
            ulong next = nextMask & ValidMask;
            toStart = next & ~prev;
            toStop = prev & ~next;
        }

        // Returns looped effects that should be active in desiredMask but were silently cleared locally
        // (e.g. by a Partner cutscene ending right after Host started Rampage or DMT_flight).
        public static ulong ComputeMissingLooped(ulong desiredMask, ulong actuallyRunningMask)
        {
            ulong wantedLooped = desiredMask & ValidMask & LoopedMask;
            return wantedLooped & ~actuallyRunningMask;
        }

        public static bool ShouldApplyDrunkShake(ulong mask)
            => (mask & DrunkShakeMask) != 0UL;

        public static bool HasDrugSkyfallEffect(ulong mask)
            => (mask & DrugSkyfallMask) != 0UL;
    }
}
