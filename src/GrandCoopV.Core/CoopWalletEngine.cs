using System;

namespace GrandCoopV.Core
{
    // Server-authoritative shared co-op wallet for Partners.
    // Anchors to the Host's Story Mode cash without writing to any Partner's Story Mode save,
    // and deducts Partner shop purchases centrally so N Partners share one session pool.
    public sealed class CoopWalletEngine
    {
        private int _lastHostBalance = -1;
        private int _currentBalance = -1;

        public int CurrentBalance => _currentBalance;
        public bool IsInitialized => _currentBalance >= 0;

        public void Reset()
        {
            _lastHostBalance = -1;
            _currentBalance = -1;
        }

        public bool SyncHostBalance(int hostCash)
        {
            if (hostCash < 0) return false;

            if (_lastHostBalance < 0)
            {
                _lastHostBalance = hostCash;
                _currentBalance = hostCash;
                return true;
            }

            int delta = hostCash - _lastHostBalance;
            if (delta == 0) return false;

            _lastHostBalance = hostCash;
            long next = (long)_currentBalance + delta;
            if (next < 0) next = 0;
            if (next > int.MaxValue) next = int.MaxValue;
            _currentBalance = (int)next;
            return true;
        }

        public int Credit(int amount)
        {
            if (!IsInitialized || amount <= 0) return 0;
            int credited = Math.Min(amount, int.MaxValue - _currentBalance);
            _currentBalance = checked(_currentBalance + credited);
            return credited;
        }

        public bool TrySpend(int amount, out int remainingBalance)
        {
            if (amount <= 0)
            {
                remainingBalance = Math.Max(0, _currentBalance);
                return true;
            }

            if (_currentBalance < amount)
            {
                remainingBalance = Math.Max(0, _currentBalance);
                return false;
            }

            _currentBalance -= amount;
            remainingBalance = _currentBalance;
            return true;
        }
    }
}
