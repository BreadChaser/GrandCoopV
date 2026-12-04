using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace GrandCoopV.Core
{
    public readonly struct StoryAnimDictEntry
    {
        public string Dict { get; }
        public string[] Clips { get; }
        public bool IsMissionPriority { get; }

        public StoryAnimDictEntry(string dict, string[] clips, bool isMissionPriority)
        {
            Dict = dict;
            Clips = clips;
            IsMissionPriority = isMissionPriority;
        }
    }

    /// <summary>
    /// Complete compressed index of GTA V Story Mode in-world animation dictionaries and clips
    /// (all miss*, rcm*, timetable@*, switch@*, mini@*, random@*, friends@*, oddjobs@*,
    /// special_ped@*, amb@*, gestures@*, mp_arrest*, anim@heists@*, cellphone@*, creatures@*).
    /// Sorted with miss*/rcm* mission dicts first for fast time-sliced HAS_ANIM_DICT_LOADED sweeps.
    /// </summary>
    public static class StoryAnimIndex
    {
        public const string ResourceName = "GrandCoopV.Core.StoryAnimIndex.txt.gz";
        public const int FlagLoop = 1;
        public const int FlagHoldLast = 2;

        private static readonly Lazy<LoadedIndex> _loaded = new Lazy<LoadedIndex>(LoadFromEmbeddedResource);

        public static StoryAnimDictEntry[] Dicts => _loaded.Value.Dicts;
        public static int MissionPriorityCount => _loaded.Value.MissionPriorityCount;

        private sealed class LoadedIndex
        {
            public StoryAnimDictEntry[] Dicts;
            public int MissionPriorityCount;
        }

        private static LoadedIndex LoadFromEmbeddedResource()
        {
            var list = new List<StoryAnimDictEntry>(4096);
            int missionCount = 0;

            using (Stream rawStream = typeof(StoryAnimIndex).Assembly.GetManifestResourceStream(ResourceName))
            {
                if (rawStream == null)
                {
                    return new LoadedIndex { Dicts = Array.Empty<StoryAnimDictEntry>(), MissionPriorityCount = 0 };
                }

                using (var gz = new GZipStream(rawStream, CompressionMode.Decompress))
                using (var reader = new StreamReader(gz, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        int tab = line.IndexOf('\t');
                        if (tab <= 0 || tab >= line.Length - 1) continue;
                        string dict = line.Substring(0, tab);
                        string[] clips = line.Substring(tab + 1).Split('|');
                        if (clips.Length == 0) continue;

                        bool isMission = dict.StartsWith("miss", StringComparison.OrdinalIgnoreCase) ||
                                         dict.StartsWith("rcm", StringComparison.OrdinalIgnoreCase);
                        if (isMission) missionCount++;
                        list.Add(new StoryAnimDictEntry(dict, clips, isMission));
                    }
                }
            }

            return new LoadedIndex
            {
                Dicts = list.ToArray(),
                MissionPriorityCount = missionCount
            };
        }

        public static bool TryGet(int dictIndex, int clipIndex, out string dict, out string clip)
        {
            StoryAnimDictEntry[] all = Dicts;
            if (dictIndex >= 0 && dictIndex < all.Length)
            {
                StoryAnimDictEntry entry = all[dictIndex];
                if (clipIndex >= 0 && clipIndex < entry.Clips.Length)
                {
                    dict = entry.Dict;
                    clip = entry.Clips[clipIndex];
                    return true;
                }
            }
            dict = null;
            clip = null;
            return false;
        }

        public static int SelectPlayFlags(string clipName)
        {
            if (string.IsNullOrEmpty(clipName)) return FlagLoop;
            string lo = clipName.ToLowerInvariant();
            if (lo.Contains("loop") || lo.Contains("idle") || lo.Contains("base") ||
                lo.Contains("stand") || lo.Contains("sit") || lo.Contains("sleep") ||
                lo.Contains("dance") || lo.Contains("wait") || lo.Contains("cower") ||
                lo.Contains("hold"))
            {
                return FlagLoop;
            }
            return FlagHoldLast;
        }

        public static int QuantizePhase(float normalizedTime)
        {
            if (float.IsNaN(normalizedTime) || float.IsInfinity(normalizedTime) || normalizedTime <= 0f) return 0;
            if (normalizedTime >= 1f) return 100;
            return (int)Math.Round(normalizedTime * 100f);
        }
    }
}
