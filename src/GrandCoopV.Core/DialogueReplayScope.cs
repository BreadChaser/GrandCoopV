namespace GrandCoopV.Core
{
    public readonly struct DialogueReplayInstance
    {
        public long RoleEpoch { get; }
        public long Number { get; }
        public bool IsValid => Number != 0;

        internal DialogueReplayInstance(long roleEpoch, long number)
        {
            RoleEpoch = roleEpoch;
            Number = number;
        }

        public bool Matches(DialogueReplayInstance other) =>
            IsValid && RoleEpoch == other.RoleEpoch && Number == other.Number;
    }

    // v56 STOP has no arguments. Capture its target at receipt, before queueing native work.
    public sealed class DialogueReplayScope
    {
        private readonly object _sync = new object();
        private bool? _isHost;
        private int _hostPlayerId;
        private long _epoch;
        private long _nextInstance;
        private DialogueReplayInstance _latest;

        public void SetRole(bool? isHost, int hostPlayerId)
        {
            lock (_sync)
            {
                if (_isHost == isHost && _hostPlayerId == hostPlayerId) return;
                _isHost = isHost;
                _hostPlayerId = hostPlayerId;
                Invalidate();
            }
        }

        public void Invalidate()
        {
            lock (_sync)
            {
                _epoch++;
                _latest = default;
            }
        }

        public DialogueReplayInstance ReceiveStart()
        {
            lock (_sync)
            {
                if (_isHost != false) return default;
                _latest = new DialogueReplayInstance(_epoch, ++_nextInstance);
                return _latest;
            }
        }

        public DialogueReplayInstance ReceiveStop()
        {
            lock (_sync)
            {
                DialogueReplayInstance instance = _latest;
                _latest = default;
                return instance;
            }
        }

        public bool CanStart(DialogueReplayInstance instance)
        {
            lock (_sync) return _latest.Matches(instance);
        }

        public bool IsInCurrentRole(DialogueReplayInstance instance)
        {
            lock (_sync) return instance.IsValid && instance.RoleEpoch == _epoch;
        }

        public bool CanStop(DialogueReplayInstance stop, DialogueReplayInstance active) =>
            stop.Matches(active) && IsInCurrentRole(stop);
    }
}
