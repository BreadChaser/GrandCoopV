using System;
using System.Collections.Generic;

namespace GrandCoopV.Core
{
    public sealed class SaveRateLimiter
    {
        private readonly TimeSpan _window;
        private readonly int _maxEventsInWindow;
        private readonly Dictionary<int, Queue<DateTime>> _history = new Dictionary<int, Queue<DateTime>>();

        public SaveRateLimiter(int maxEventsInWindow = 4, int windowSeconds = 5)
        {
            _maxEventsInWindow = Math.Max(1, maxEventsInWindow);
            _window = TimeSpan.FromSeconds(Math.Max(1, windowSeconds));
        }

        public bool Allow(int clientId, DateTime nowUtc)
        {
            if (!_history.TryGetValue(clientId, out Queue<DateTime> q))
            {
                q = new Queue<DateTime>();
                _history[clientId] = q;
            }

            while (q.Count > 0 && nowUtc - q.Peek() > _window)
            {
                q.Dequeue();
            }

            if (q.Count >= _maxEventsInWindow)
            {
                return false;
            }

            q.Enqueue(nowUtc);
            return true;
        }

        public void Remove(int clientId)
        {
            _history.Remove(clientId);
        }

        public void Clear()
        {
            _history.Clear();
        }
    }
}
