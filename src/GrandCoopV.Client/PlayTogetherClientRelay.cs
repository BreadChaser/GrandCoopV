using System;
using System.Collections.Generic;
using GrandCoopV.Protocol;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    internal sealed class PlayTogetherClientRelay
    {
        private const int MaxQueue = 96;
        private readonly object _lock = new object();
        private readonly Queue<PlayTogetherMessage> _incoming = new Queue<PlayTogetherMessage>();
        private bool _accepting = true;

        public void OnReceived(CustomEventReceivedArgs e)
        {
            if (!PlayTogetherMessage.TryDecode(e?.Args, out var message)) return;
            lock (_lock)
            {
                if (!_accepting) return;
                if (_incoming.Count >= MaxQueue) _incoming.Dequeue();
                _incoming.Enqueue(message);
            }
        }

        public void Drain(Action<PlayTogetherMessage> accept)
        {
            for (int i = 0; i < MaxQueue; i++)
            {
                PlayTogetherMessage msg;
                lock (_lock)
                {
                    if (_incoming.Count == 0) return;
                    msg = _incoming.Dequeue();
                }
                accept(msg);
            }
        }

        public void Reset(bool stopped)
        {
            lock (_lock)
            {
                _incoming.Clear();
                _accepting = !stopped;
            }
        }

        public static bool Send(PlayTogetherOp op, PlayTogetherScope scope, int sequence, params int[][] rows)
        {
            object[] args = PlayTogetherMessage.Encode(op, 0, scope, sequence, rows);
            if (!PlayTogetherMessage.TryDecode(args, out _)) return false;
            API.SendCustomEvent(CoopEvents.PlayTogether, args);
            return true;
        }
    }
}
