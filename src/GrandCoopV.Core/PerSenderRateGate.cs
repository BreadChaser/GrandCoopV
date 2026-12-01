using System.Collections.Generic;

namespace GrandCoopV.Core
{
    // Bounded per-sender minimum-interval gate (used to rate-limit client-originated events on the server).
    public sealed class PerSenderRateGate
    {
        private const int MaxTracked = 64;
        private readonly Dictionary<int, long> _lastMs = new Dictionary<int, long>();
        private readonly object _lock = new object();

        public bool TryAcquire(int senderId, long nowMs, int minIntervalMs)
        {
            lock (_lock)
            {
                if (_lastMs.TryGetValue(senderId, out long last) && nowMs - last < minIntervalMs) return false;
                if (_lastMs.Count >= MaxTracked && !_lastMs.ContainsKey(senderId)) _lastMs.Clear();
                _lastMs[senderId] = nowMs;
                return true;
            }
        }

        public void Forget(int senderId)
        {
            lock (_lock) _lastMs.Remove(senderId);
        }
    }
}
