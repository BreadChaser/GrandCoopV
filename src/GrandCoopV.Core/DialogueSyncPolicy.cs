using System;
using System.Collections.Generic;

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
        private bool _suppressed;
        private string _key = string.Empty;
        private long _idleSinceMs = -1;

        public bool IsActive => _active;

        // Host sees a conversation. Returns true when a START must be sent to Partners.
        public bool OnOngoing(string key, long nowMs)
        {
            _idleSinceMs = -1;
            if (_active && key == _key) return false;

            _active = true;
            _key = key;
            if (_lastStartMs.TryGetValue(key, out long last) && nowMs - last < RepeatCooldownMs)
            {
                _suppressed = true;
                return false;
            }

            _suppressed = false;
            if (_lastStartMs.Count >= MaxKeys) _lastStartMs.Clear();
            _lastStartMs[key] = nowMs;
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

            bool sendStop = !_suppressed;
            Reset();
            return sendStop;
        }

        public void Reset()
        {
            _active = false;
            _suppressed = false;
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

        // Wait up to 5.5s before falling back to plain REQUEST_CUTSCENE so distant Partners streaming
        // multi-branch concat cutscenes (e.g. car_1_int_concat|s=13) load the Host's exact POV branch
        // instead of aborting early into section 0.
        public static bool ShouldFallbackToPlainCutsceneRequest(bool usedPlaybackMask, double elapsedSeconds)
        {
            return usedPlaybackMask && elapsedSeconds >= 5.5;
        }
    }
}
