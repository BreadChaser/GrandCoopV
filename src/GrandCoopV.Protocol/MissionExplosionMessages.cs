namespace GrandCoopV.Protocol
{
    // Host -> Partners: a scripted mission explosion or fire (house blow-up, sticky-bomb trailer, burning wreck).
    // Compact: position, GTA explosion type and a fire flag. The server relays it unchanged after validation.
    public readonly struct ExplosionSyncMessage
    {
        public const int MaxExplosionType = 82;

        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public int ExplosionType { get; }
        public bool IsFire { get; }

        public ExplosionSyncMessage(float x, float y, float z, int explosionType, bool isFire)
        {
            X = x;
            Y = y;
            Z = z;
            ExplosionType = explosionType;
            IsFire = isFire;
        }

        public object[] Encode() => new object[] { X, Y, Z, ExplosionType, IsFire ? 1 : 0 };

        public static bool TryDecode(object[] args, out ExplosionSyncMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetFloat(args, 0, out float x, -1e6f, 1e6f)) return false;
            if (!SafeArgs.TryGetFloat(args, 1, out float y, -1e6f, 1e6f)) return false;
            if (!SafeArgs.TryGetFloat(args, 2, out float z, -1e6f, 1e6f)) return false;
            if (!SafeArgs.TryGetInt(args, 3, out int type, 0, MaxExplosionType)) return false;
            if (!SafeArgs.TryGetInt(args, 4, out int fire, 0, 1)) return false;
            message = new ExplosionSyncMessage(x, y, z, type, fire != 0);
            return true;
        }
    }
}
