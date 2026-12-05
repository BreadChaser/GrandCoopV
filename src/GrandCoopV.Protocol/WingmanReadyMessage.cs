namespace GrandCoopV.Protocol
{
    public readonly struct WingmanReadyMessage
    {
        public const string Command = "WINGMAN_READY";

        public int SyncId { get; }
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public int Player { get; }
        public int Model { get; }
        public float VelocityX { get; }
        public float VelocityY { get; }
        public float VelocityZ { get; }
        public float ForwardSpeed { get; }
        public bool Airborne { get; }
        public bool Automatic { get; }

        public WingmanReadyMessage(int syncId, float x, float y, float z, int player, int model,
            float vx, float vy, float vz, float forwardSpeed, bool airborne, bool automatic)
        {
            SyncId = syncId;
            X = x;
            Y = y;
            Z = z;
            Player = player;
            Model = model;
            VelocityX = vx;
            VelocityY = vy;
            VelocityZ = vz;
            ForwardSpeed = forwardSpeed;
            Airborne = airborne;
            Automatic = automatic;
        }

        public object[] Encode() => new object[] { Command, SyncId, X, Y, Z, Player, Model,
            VelocityX, VelocityY, VelocityZ, ForwardSpeed, Airborne, Automatic };

        public static bool TryDecode(object[] args, out WingmanReadyMessage ready)
        {
            ready = default;
            if (args == null || (args.Length != 5 && args.Length != 6 && args.Length != 13) ||
                !SafeArgs.TryGetString(args, 0, out string command) || command != Command ||
                !SafeArgs.TryGetInt(args, 1, out int id) || id == 0 ||
                !SafeArgs.TryGetFloat(args, 2, out float x, -12000f, 12000f) ||
                !SafeArgs.TryGetFloat(args, 3, out float y, -12000f, 12000f) ||
                !SafeArgs.TryGetFloat(args, 4, out float z, -3000f, 3000f)) return false;

            SafeArgs.TryGetInt(args, 5, out int player);
            if (args.Length < 13)
            {
                ready = new WingmanReadyMessage(id, x, y, z, player, 0, 0, 0, 0, 0, false, false);
                return true;
            }

            if (player == 0 || !SafeArgs.TryGetInt(args, 6, out int model) || model == 0 ||
                !SafeArgs.TryGetFloat(args, 7, out float vx, -160f, 160f) ||
                !SafeArgs.TryGetFloat(args, 8, out float vy, -160f, 160f) ||
                !SafeArgs.TryGetFloat(args, 9, out float vz, -160f, 160f) ||
                !SafeArgs.TryGetFloat(args, 10, out float forward, -160f, 160f) ||
                !SafeArgs.TryGetBool(args, 11, out bool airborne) ||
                !SafeArgs.TryGetBool(args, 12, out bool automatic)) return false;
            ready = new WingmanReadyMessage(id, x, y, z, player, model, vx, vy, vz, forward, airborne, automatic);
            return true;
        }
    }
}
