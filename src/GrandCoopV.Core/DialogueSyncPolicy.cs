using System;
using System.Collections.Generic;
using System.Globalization;

namespace GrandCoopV.Core
{
    // Pure Host-side dialogue capture gate and Partner-side phone detection.
    public static class DialogueSyncPolicy
    {
        // True for a cellphone call: the Host's native flag, or a conversation root that follows Rockstar's phone naming.
        public static bool IsPhoneCall(bool hostSawPhoneCall, string rootLabel)
        {
            if (hostSawPhoneCall) return true;
            if (string.IsNullOrEmpty(rootLabel)) return false;
            string r = rootLabel.ToUpperInvariant();
            return r.EndsWith("PH", StringComparison.Ordinal) ||
                   r.EndsWith("_PHONE", StringComparison.Ordinal) ||
                   r.EndsWith("_CALL", StringComparison.Ordinal);
        }

        public static List<DialogueConversationLine> ResolveLines(string root, string receivedLabels, int defaultSpeaker,
            Func<string, string> readAudioLabel, Func<string, bool> hasSubtitle)
        {
            string slData = readAudioLabel(root + "SL") ?? "";
            var lines = new List<DialogueConversationLine>();
            if (!string.IsNullOrEmpty(receivedLabels))
            {
                string[] labels = receivedLabels.Split('|');
                for (int i = 0; i < labels.Length; i++)
                    TryAddLine(labels[i], i, false);
                return lines;
            }

            // Older Hosts may send only a root. Their lines use numbered or single-line GXT labels.
            for (int i = 0; i < 40; i++)
            {
                string label = root + "_" + (i + 1).ToString(CultureInfo.InvariantCulture);
                if (!TryAddLine(label, i, false)) break;
            }
            if (lines.Count == 0) TryAddLine(root, 0, true);
            return lines;

            bool TryAddLine(string label, int index, bool single)
            {
                if (string.IsNullOrWhiteSpace(label)) return false;
                string audio = readAudioLabel(label + "A");
                if (string.IsNullOrWhiteSpace(audio) || audio.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return false;
                int pos = index * 3;
                lines.Add(new DialogueConversationLine(audio, hasSubtitle(label) ? label : audio,
                    ReadSlIndex(slData, pos, defaultSpeaker), ReadSlIndex(slData, pos + 1, 0),
                    ReadSlIndex(slData, pos + 2, 1), single));
                return true;
            }
        }

        // Encodes speaker slots within the wire cap, prioritizing speakers actually referenced by SL data
        // so long multi-cast missions (e.g. Monkey Business) never overflow the server's speaker string limit.
        public static string CompactSpeakersPayload(IReadOnlyList<KeyValuePair<int, string>> speakers, string slData, int maxLength = 128)
        {
            if (speakers == null || speakers.Count == 0 || maxLength <= 0) return string.Empty;
            var prioritySlots = new HashSet<int>();
            if (!string.IsNullOrEmpty(slData))
            {
                for (int pos = 0; pos < slData.Length; pos += 3)
                {
                    int slot = ReadSlIndex(slData, pos, -1);
                    if (slot >= 0) prioritySlots.Add(slot);
                }
            }

            var sb = new System.Text.StringBuilder();
            var added = new HashSet<int>();
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < speakers.Count; i++)
                {
                    KeyValuePair<int, string> kv = speakers[i];
                    if (string.IsNullOrWhiteSpace(kv.Value) || added.Contains(kv.Key)) continue;
                    if (pass == 0 && !prioritySlots.Contains(kv.Key)) continue;
                    string token = kv.Key.ToString(CultureInfo.InvariantCulture) + ":" + kv.Value.Trim();
                    int needed = token.Length + (sb.Length > 0 ? 1 : 0);
                    if (sb.Length + needed > maxLength) continue;
                    if (sb.Length > 0) sb.Append('|');
                    sb.Append(token);
                    added.Add(kv.Key);
                }
            }
            return sb.ToString();
        }

        public static string CompactLinesPayload(IReadOnlyList<string> labels, int maxLength = 512)
        {
            if (labels == null || labels.Count == 0 || maxLength <= 0) return string.Empty;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < labels.Count; i++)
            {
                string lbl = labels[i];
                if (string.IsNullOrWhiteSpace(lbl)) continue;
                int needed = lbl.Length + (sb.Length > 0 ? 1 : 0);
                if (sb.Length + needed > maxLength) break;
                if (sb.Length > 0) sb.Append('|');
                sb.Append(lbl);
            }
            return sb.ToString();
        }

        private static int ReadSlIndex(string slData, int pos, int fallback)
        {
            if (pos >= slData.Length) return fallback;
            char c = char.ToUpperInvariant(slData[pos]);
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'Z') return 10 + (c - 'A');
            return fallback;
        }
    }

    public readonly struct DialogueConversationLine
    {
        public string Audio { get; }
        public string Subtitle { get; }
        public int Speaker { get; }
        public int Listener { get; }
        public int Audibility { get; }
        public bool Single { get; }

        internal DialogueConversationLine(string audio, string subtitle, int speaker, int listener, int audibility, bool single)
        {
            Audio = audio;
            Subtitle = subtitle;
            Speaker = speaker;
            Listener = listener;
            Audibility = audibility;
            Single = single;
        }

    }

    // Stops repeating banter roots (e.g. HUNT1_BANTER) from restarting every second and stops brief gaps between
    // lines from sending a STOP: the same textBlock|rootLabel key is sent at most once per cooldown window.
    public sealed class DialogueCaptureGate
    {
        public const int RepeatCooldownMs = 8000;
        public const int StopDebounceMs = 1500;
        private const int MaxKeys = 32;

        private readonly Dictionary<string, long> _lastStartMs = new Dictionary<string, long>();
        private bool _active;
        private bool _sentStart;
        private string _key = string.Empty;
        private long _idleSinceMs = -1;

        public bool IsActive => _active;

        // The engine can report activity while the script's block and root globals are still unavailable.
        public void OnActivity() => _idleSinceMs = -1;

        // Host sees a conversation. Returns true when a START must be sent to Partners.
        public bool OnOngoing(string key, long nowMs)
        {
            OnActivity();
            if (_active && key == _key)
            {
                if (_sentStart) _lastStartMs[key] = nowMs;
                return false;
            }

            _active = true;
            _key = key;
            if (_lastStartMs.TryGetValue(key, out long last) && nowMs - last < RepeatCooldownMs)
                return false;

            if (_lastStartMs.Count >= MaxKeys && !_lastStartMs.ContainsKey(key))
                EvictOldestStart();
            _lastStartMs[key] = nowMs;
            _sentStart = true;
            return true;
        }

        // Host sees no conversation. Returns true once the silence has lasted long enough to send a STOP.
        public bool OnIdle(long nowMs)
        {
            if (!_active) return false;
            if (_idleSinceMs < 0)
            {
                _idleSinceMs = nowMs;
                return false;
            }
            if (nowMs - _idleSinceMs < StopDebounceMs) return false;

            bool sendStop = _sentStart;
            ResetEpisode();
            return sendStop;
        }

        private void EvictOldestStart()
        {
            string oldestKey = null;
            long oldestMs = long.MaxValue;
            foreach (KeyValuePair<string, long> start in _lastStartMs)
            {
                if (start.Value >= oldestMs) continue;
                oldestKey = start.Key;
                oldestMs = start.Value;
            }
            if (oldestKey != null) _lastStartMs.Remove(oldestKey);
        }

        public void Reset()
        {
            ResetEpisode();
            _lastStartMs.Clear();
        }

        private void ResetEpisode()
        {
            _active = false;
            _sentStart = false;
            _key = string.Empty;
            _idleSinceMs = -1;
        }
    }

    // Pure section-mask & mid-scene jump policy for multi-branch GTA V concat/alt cutscenes.
    // Prevents Partners from playing unused alternate protagonist sections when Host used a playback list.
    public static class CutsceneSectionPolicy
    {
        public static string EncodeStartPayload(string cutsceneName, int section, bool isJump)
        {
            if (string.IsNullOrWhiteSpace(cutsceneName)) return string.Empty;
            if (isJump && section > 0 && section <= 30)
                return cutsceneName + "|j=" + section.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!isJump && section > 0 && section <= 30)
                return cutsceneName + "|s=" + section.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return cutsceneName;
        }

        public static bool TryParsePayload(string raw, out string cutsceneName, out int startSection, out bool isJump)
        {
            cutsceneName = string.Empty;
            startSection = 0;
            isJump = false;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            int bar = raw.IndexOf('|');
            if (bar < 0)
            {
                cutsceneName = raw.Trim();
                return cutsceneName.Length > 0;
            }

            cutsceneName = raw.Substring(0, bar).Trim();
            if (cutsceneName.Length == 0) return false;

            string tag = raw.Substring(bar + 1).Trim();
            if (tag.StartsWith("j=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(tag.Substring(2), out int jSec) && jSec > 0 && jSec <= 30)
            {
                startSection = jSec;
                isJump = true;
            }
            else if (tag.StartsWith("s=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(tag.Substring(2), out int sSec) && sSec > 0 && sSec <= 30)
            {
                startSection = sSec;
            }
            return true;
        }

        // Returns a GTA V REQUEST_CUTSCENE_WITH_PLAYBACK_LIST bitmask enabling sections [startSection..30],
        // or 0 when startSection <= 0 (use standard REQUEST_CUTSCENE).
        public static int ComputePlaybackListMaskFromSection(int startSection)
        {
            if (startSection <= 0 || startSection > 30) return 0;
            uint lowerMask = (1u << startSection) - 1u;
            return unchecked((int)(0x7FFFFFFFu & ~lowerMask));
        }

        public static bool ShouldJumpCutsceneSection(int prevHostSection, int curHostSection)
        {
            return prevHostSection >= 0 && curHostSection > prevHostSection + 1 && curHostSection <= 30;
        }

        // Wait up to 9.5s before falling back to plain REQUEST_CUTSCENE so heavy multi-protagonist
        // concat cutscenes (e.g. fin_c_ext taking 7s+ even on Host's SSD) finish streaming the
        // Host's exact POV branch instead of aborting early into section 0.
        public static bool ShouldFallbackToPlainCutsceneRequest(bool usedPlaybackMask, double elapsedSeconds)
        {
            return usedPlaybackMask && elapsedSeconds >= 9.5;
        }

        // GTA V's REMOVE_CUTSCENE clears the cutscene manager asynchronously on the same frame, so
        // calling REQUEST_CUTSCENE_WITH_PLAYBACK_LIST immediately after REMOVE_CUTSCENE drops the
        // masked request (forcing a 5.5s timeout fallback into section 0). Only remove & defer to
        // the next frame when a cutscene is actually active or already loaded.
        public static bool ShouldRemoveAndDeferCutsceneRequest(bool isCutsceneActive, bool hasCutsceneLoaded)
        {
            return isCutsceneActive || hasCutsceneLoaded;
        }
    }
}
