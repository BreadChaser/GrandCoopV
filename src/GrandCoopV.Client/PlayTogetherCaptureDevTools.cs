#if GRANDCOOP_DEVTOOLS
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using GTA;
using GTA.Native;
using GrandCoopV.Protocol;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal sealed class PlayTogetherCaptureDevTools
    {
        private const int Limit = 4 * 1024 * 1024;
        private static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GrandCoopV");
        private readonly string _output = Path.Combine(DirectoryPath,
            "play-together-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
        private readonly StringBuilder _pending = new StringBuilder();
        private long _nextSample;
        private long _nextFlush;
        private long _nextOptIn;
        private long _nextActors;
        private long _bytes;
        private bool _enabled;

        public bool IsEnabled(long now)
        {
            if (now >= _nextOptIn)
            {
                _nextOptIn = now + 1000;
                _enabled = _bytes < Limit && File.Exists(Path.Combine(DirectoryPath, "capture-play-together"));
            }
            return _enabled;
        }

        public void Tick(Ped player, PlayTogetherMissionObserver observer, PlayTogetherMessage attempt, long now, bool blocked)
        {
            if (!IsEnabled(now) || !Exists(player) || now < _nextSample || !Game.IsMissionActive && observer.CurrentProfile == null) return;
            _nextSample = now + 100;
            var profile = observer.CurrentProfile;
            var ride = DriverRide(player);
            var p = Position(player);
            Append(now, "sample", observer.GameBuild, profile?.Script, profile?.Leg, attempt?.Scope.Epoch,
                attempt?.Scope.Revision, attempt?.Scope.Attempt, attempt?.Attempt.Phase, blocked ? 1 : 0,
                p.X, p.Y, p.Z, player.Heading, player.Model.Hash, ride?.Model.Hash, ride?.Speed);
            foreach (var blip in observer.CaptureBlips)
                Append(now, "blip", blip.Handle, blip.Sprite, blip.Color, blip.Type, blip.Entity,
                    blip.Position.X, blip.Position.Y, blip.Position.Z);
            if (now >= _nextActors)
            {
                _nextActors = now + 250;
                foreach (Ped ped in World.GetNearbyPeds(player, 35f).Where(Exists).Take(24))
                {
                    var at = Position(ped);
                    var car = DriverRide(ped);
                    Append(now, "actor", ped.Handle, ped.Model.Hash, ped.IsPlayer ? 1 : 0,
                        Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, ped.Handle) ? 1 : 0,
                        car?.Handle, car?.Model.Hash, at.X, at.Y, at.Z);
                }
            }
            if (now >= _nextFlush)
            {
                _nextFlush = now + 1000;
                Flush();
            }
        }

        public void Frame(PlayTogetherMessage msg, long now)
        {
            if (_enabled && msg.Op != PlayTogetherOp.Session)
                Append(now, "event", (int)msg.Op, msg.Sender, msg.Scope.Epoch, msg.Scope.Revision,
                    msg.Scope.Attempt, msg.Sequence, "\"" + msg.Encode()[7] + "\"");
        }

        public void Resource(string action, PlayTogetherGridVehicles.Ride ride)
        {
            if (!_enabled) return;
            Append(PlayTogetherHud.Now, action, ride.Peer, ride.Slot, ride.BoundHandle, ride.SyncId, ride.Model,
                ride.Position.X, ride.Position.Y, ride.Position.Z, ride.Heading);
        }

        private void Append(params object[] values)
        {
            if (_pending.Length > 16000) return;
            _pending.AppendLine(string.Join(",", values.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture))));
        }

        public void Flush()
        {
            if (_pending.Length == 0) return;
            string data = _pending.ToString();
            _pending.Clear();
            int size = Encoding.UTF8.GetByteCount(data);
            if (_bytes + size > Limit) { _bytes = Limit; return; }
            try
            {
                File.AppendAllText(_output, data, new UTF8Encoding(false));
                _bytes += size;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PlayTogetherCaptureDevTools.Flush", ex); }
        }
    }
}
#endif
