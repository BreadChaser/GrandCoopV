using System;
using System.Collections.Generic;

namespace GrandCoopV.Core
{
    // Tracks pending server-authoritative shop purchases on Partner clients so items are
    // NEVER granted locally before the server approves the wallet deduction.
    public sealed class PendingPurchaseTracker
    {
        private sealed class PendingEntry
        {
            public int RequestId;
            public int Price;
            public DateTime CreatedUtc;
            public Action OnApproved;
            public Action<string> OnDenied;
        }

        private readonly TimeSpan _timeout;
        private readonly Dictionary<int, PendingEntry> _pending = new Dictionary<int, PendingEntry>();
        private int _nextId = 1;

        public PendingPurchaseTracker(int timeoutSeconds = 8)
        {
            _timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds));
        }

        public int PendingCount => _pending.Count;

        public int Register(int price, Action onApproved, Action<string> onDenied, DateTime nowUtc)
        {
            PruneExpired(nowUtc);
            int id = _nextId++;
            if (_nextId > 1000000) _nextId = 1;
            _pending[id] = new PendingEntry
            {
                RequestId = id,
                Price = price,
                CreatedUtc = nowUtc,
                OnApproved = onApproved,
                OnDenied = onDenied
            };
            return id;
        }

        public bool ResolveApproved(int requestId)
        {
            if (!_pending.TryGetValue(requestId, out PendingEntry entry))
                return false;
            _pending.Remove(requestId);
            entry.OnApproved?.Invoke();
            return true;
        }

        public bool ResolveDenied(int requestId, string reason)
        {
            if (!_pending.TryGetValue(requestId, out PendingEntry entry))
                return false;
            _pending.Remove(requestId);
            entry.OnDenied?.Invoke(reason ?? "Purchase denied.");
            return true;
        }

        public int PruneExpired(DateTime nowUtc)
        {
            if (_pending.Count == 0) return 0;
            List<PendingEntry> expired = null;
            foreach (var kv in _pending)
            {
                if (nowUtc - kv.Value.CreatedUtc > _timeout)
                {
                    if (expired == null) expired = new List<PendingEntry>();
                    expired.Add(kv.Value);
                }
            }
            if (expired == null) return 0;
            for (int i = 0; i < expired.Count; i++)
            {
                _pending.Remove(expired[i].RequestId);
                expired[i].OnDenied?.Invoke("Shop purchase timed out waiting for server confirmation.");
            }
            return expired.Count;
        }

        public void Clear()
        {
            _pending.Clear();
        }
    }
}
