using System;

namespace GrandCoopV.Client
{
    // Standalone owner of client role state (Host vs Partner), Host player ID tracking, and HELLO handshake retry cadence.
    internal sealed class RoleSessionController
    {
        private const double HelloRetryIntervalSeconds = 2.0;

        private DateTime _lastHelloSend = DateTime.MinValue;

        public bool RoleKnown { get; private set; }
        public bool IsHost { get; private set; }
        public int CurrentHostPlayerId { get; private set; }

        public bool TryApplyRole(bool isHost, int hostPlayerId, out bool roleChanged)
        {
            CurrentHostPlayerId = hostPlayerId;
            bool wasKnown = RoleKnown;
            roleChanged = wasKnown && (IsHost != isHost);
            if (wasKnown && !roleChanged)
            {
                return false;
            }

            RoleKnown = true;
            IsHost = isHost;
            return true;
        }

        public void MarkHandshakeSent(DateTime nowUtc)
        {
            _lastHelloSend = nowUtc;
        }

        public void MaybeRetryHandshake(DateTime nowUtc, Action sendHello)
        {
            if (RoleKnown || sendHello == null) return;
            if ((nowUtc - _lastHelloSend).TotalSeconds >= HelloRetryIntervalSeconds)
            {
                _lastHelloSend = nowUtc;
                sendHello();
            }
        }

        public void Reset()
        {
            RoleKnown = false;
            IsHost = false;
            CurrentHostPlayerId = 0;
            _lastHelloSend = DateTime.MinValue;
        }
    }
}
