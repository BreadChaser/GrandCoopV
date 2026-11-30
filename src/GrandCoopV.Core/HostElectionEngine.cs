using System;
using System.Collections.Generic;

namespace GrandCoopV.Core
{
    public sealed class ConnectedPeerInfo
    {
        public long Id { get; set; }
        public string Username { get; set; } = string.Empty;
        public bool IsLocalhost { get; set; }
    }

    public sealed class HostElectionOptions
    {
        public string ConfiguredHostUsername { get; set; } = string.Empty;
        public bool PreferLocalhostHost { get; set; } = true;
        public bool AutoAssignFirstHost { get; set; } = true;
    }

    public sealed class HostElectionEngine
    {
        public long? CurrentHostId { get; private set; }
        public bool ExplicitlySwapped { get; private set; }

        public bool TryElectHost(IReadOnlyList<ConnectedPeerInfo> readyPeers, HostElectionOptions options, out long electedHostId)
        {
            electedHostId = 0;
            if (readyPeers == null || readyPeers.Count == 0)
            {
                CurrentHostId = null;
                ExplicitlySwapped = false;
                return false;
            }

            options = options ?? new HostElectionOptions();

            // Keep current host if still connected and explicitly swapped or matches priority
            if (CurrentHostId.HasValue)
            {
                for (int i = 0; i < readyPeers.Count; i++)
                {
                    if (readyPeers[i].Id == CurrentHostId.Value)
                    {
                        if (ExplicitlySwapped)
                        {
                            electedHostId = CurrentHostId.Value;
                            return true;
                        }
                        break;
                    }
                }
            }

            // Priority 1: configured HostUsername
            if (!string.IsNullOrWhiteSpace(options.ConfiguredHostUsername))
            {
                for (int i = 0; i < readyPeers.Count; i++)
                {
                    if (string.Equals(readyPeers[i].Username, options.ConfiguredHostUsername, StringComparison.OrdinalIgnoreCase))
                    {
                        CurrentHostId = readyPeers[i].Id;
                        electedHostId = readyPeers[i].Id;
                        return true;
                    }
                }
            }

            // Priority 2: keep existing connected host if valid
            if (CurrentHostId.HasValue)
            {
                for (int i = 0; i < readyPeers.Count; i++)
                {
                    if (readyPeers[i].Id == CurrentHostId.Value)
                    {
                        electedHostId = CurrentHostId.Value;
                        return true;
                    }
                }
            }

            // Priority 3: localhost client
            if (options.PreferLocalhostHost)
            {
                for (int i = 0; i < readyPeers.Count; i++)
                {
                    if (readyPeers[i].IsLocalhost)
                    {
                        CurrentHostId = readyPeers[i].Id;
                        electedHostId = readyPeers[i].Id;
                        return true;
                    }
                }
            }

            // Priority 4: first ready player
            if (options.AutoAssignFirstHost)
            {
                CurrentHostId = readyPeers[0].Id;
                electedHostId = readyPeers[0].Id;
                return true;
            }

            CurrentHostId = null;
            return false;
        }

        public bool ClaimHost(long requesterId, IReadOnlyList<ConnectedPeerInfo> readyPeers)
        {
            if (readyPeers == null) return false;
            for (int i = 0; i < readyPeers.Count; i++)
            {
                if (readyPeers[i].Id == requesterId)
                {
                    CurrentHostId = requesterId;
                    ExplicitlySwapped = true;
                    return true;
                }
            }
            return false;
        }

        public bool PassHostToNext(long requesterId, IReadOnlyList<ConnectedPeerInfo> readyPeers, out long newHostId)
        {
            newHostId = 0;
            if (!CurrentHostId.HasValue || CurrentHostId.Value != requesterId || readyPeers == null || readyPeers.Count < 2)
                return false;

            for (int i = 0; i < readyPeers.Count; i++)
            {
                if (readyPeers[i].Id != requesterId)
                {
                    CurrentHostId = readyPeers[i].Id;
                    ExplicitlySwapped = true;
                    newHostId = readyPeers[i].Id;
                    return true;
                }
            }
            return false;
        }

        public bool OnPeerDisconnected(long peerId, IReadOnlyList<ConnectedPeerInfo> remainingReadyPeers, HostElectionOptions options, out long? newHostId)
        {
            newHostId = CurrentHostId;
            if (!CurrentHostId.HasValue || CurrentHostId.Value != peerId)
                return false;

            CurrentHostId = null;
            ExplicitlySwapped = false;
            if (TryElectHost(remainingReadyPeers, options, out long elected))
            {
                newHostId = elected;
            }
            else
            {
                newHostId = null;
            }
            return true;
        }
    }
}
