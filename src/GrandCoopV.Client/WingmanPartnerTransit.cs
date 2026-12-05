using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Protocol;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    // RageCoop distance-culls an unoccupied vehicle. A far Partner streams it
    // under a local fade, frozen clear of traffic until the exact sync ID arrives.
    internal sealed class WingmanPartnerTransit
    {
        private Ped _ped;
        private Vehicle _originRide;
        private VehicleSeat _originSeat;
        private Vector3 _origin;
        private Vector3 _velocity;
        private bool _originCollision;
        private bool _originVisible;
        private bool _leftVehicle;
        private bool _moved;
        private long _until;

        public bool Active => _ped != null;
        public bool ReadyToSeat => !Active || Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT);
        public bool Expired(long now) => Active && now >= _until;

        public void Begin(Ped ped, WingmanReadyMessage ready, long now)
        {
            var target = new Vector3(ready.X, ready.Y, ready.Z);
            if (Active || ready.Model == 0 || ped.Position.DistanceTo(target) < 300f ||
                ped.IsPositionFrozen || !ped.IsVisible) return;
            _ped = ped;
            _origin = ped.Position;
            _velocity = ped.Velocity;
            _originRide = ped.IsInVehicle() ? ped.CurrentVehicle : null;
            _originSeat = ped.SeatIndex;
            _originVisible = ped.IsVisible;
            _originCollision = ped.IsCollisionEnabled;
            _until = now + 3200;
            Function.Call(Hash.DO_SCREEN_FADE_OUT, 160);
        }

        public void Stage(WingmanReadyMessage ready)
        {
            if (!Active || !ReadyToSeat || _moved) return;
            if (_ped.IsInVehicle())
            {
                Function.Call(Hash.TASK_LEAVE_VEHICLE, _ped.Handle, _ped.CurrentVehicle.Handle, 16);
                _leftVehicle = true;
                if (_ped.IsInVehicle()) return;
            }

            var position = new Vector3(ready.X, ready.Y, ready.Z + 30f);
            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, ready.X, ready.Y, ready.Z);
            _ped.IsPositionFrozen = true;
            _ped.IsVisible = false;
            _ped.IsCollisionEnabled = false;
            _ped.PositionNoOffset = position;
            _ped.Velocity = Vector3.Zero;
            _moved = true;
        }

        public void SetFrozen(bool frozen)
        {
            if (_moved && Exists(_ped)) _ped.IsPositionFrozen = frozen;
        }

        public void Finish(bool seated, bool fadeIn = true)
        {
            if (!Active) return;
            if (Exists(_ped))
            {
                if (_moved)
                {
                    _ped.IsPositionFrozen = false;
                    _ped.IsVisible = _originVisible;
                    _ped.IsCollisionEnabled = _originCollision;
                }
                if (!seated && !_ped.IsDead && (_leftVehicle || _moved))
                {
                    if (Exists(_originRide) && (_originRide.IsSeatFree(_originSeat) ||
                        _originRide.GetPedOnSeat(_originSeat)?.Handle == _ped.Handle))
                        Function.Call(Hash.SET_PED_INTO_VEHICLE, _ped.Handle, _originRide.Handle, (int)_originSeat);
                    else
                    {
                        _ped.PositionNoOffset = _origin;
                        _ped.Velocity = _velocity;
                    }
                }
            }

            _ped = null;
            _originRide = null;
            _leftVehicle = _moved = false;
            if (fadeIn) Function.Call(Hash.DO_SCREEN_FADE_IN, 220);
        }
    }
}
