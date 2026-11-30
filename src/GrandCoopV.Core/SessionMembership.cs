using System.Collections.Generic;

namespace GrandCoopV.Core
{
    // Single authoritative tracker of protocol-verified (accepted) client IDs,
    // shared across StoryCoopSyncServer and CharacterProfileServer so wrong-protocol
    // peers are completely isolated from every server event handler.
    public sealed class SessionMembership
    {
        private readonly object _lock = new object();
        private readonly HashSet<long> _acceptedPeerIds = new HashSet<long>();

        public void Accept(long clientId)
        {
            lock (_lock)
            {
                _acceptedPeerIds.Add(clientId);
            }
        }

        public void Remove(long clientId)
        {
            lock (_lock)
            {
                _acceptedPeerIds.Remove(clientId);
            }
        }

        public bool IsAccepted(long clientId)
        {
            lock (_lock)
            {
                return _acceptedPeerIds.Contains(clientId);
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _acceptedPeerIds.Clear();
            }
        }
    }
}
