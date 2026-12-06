using System;

namespace GrandCoopV.Protocol
{
    public readonly struct RoleAssignMessage
    {
        public bool IsHost { get; }
        public int HostPlayerId { get; }

        public RoleAssignMessage(bool isHost, int hostPlayerId)
        {
            IsHost = isHost;
            HostPlayerId = hostPlayerId;
        }

        public static bool TryDecode(object[] args, out RoleAssignMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetBool(args, 0, out bool isHost)) return false;
            SafeArgs.TryGetInt(args, 1, out int hostId);
            message = new RoleAssignMessage(isHost, hostId);
            return true;
        }

        public object[] Encode() => new object[] { IsHost, HostPlayerId };
    }

    public readonly struct ClientHelloMessage
    {
        public const int PlayTogetherCapability = 1;

        public int Capabilities { get; }
        public bool SupportsPlayTogether => (Capabilities & PlayTogetherCapability) != 0;
        public int ProtocolVersion { get; }
        public string ClientHash { get; }

        public ClientHelloMessage(int protocolVersion, string clientHash, int capabilities = 0)
        {
            Capabilities = capabilities;
            ProtocolVersion = protocolVersion;
            ClientHash = clientHash ?? string.Empty;
        }

        public static bool TryDecode(object[] args, out ClientHelloMessage message)
        {
            SafeArgs.TryGetInt(args, 0, out int proto, 0, 100000);
            SafeArgs.TryGetString(args, 1, out string rawHash, 128);
            message = new ClientHelloMessage(proto, (rawHash ?? string.Empty).Trim().ToUpperInvariant(),
                args != null && args.Length > 2 && args[2] is int bits ? bits : 0);
            return true;
        }

        public object[] Encode() => Capabilities == 0
            ? new object[] { ProtocolVersion, ClientHash }
            : new object[] { ProtocolVersion, ClientHash, Capabilities };
    }

    public readonly struct BuddyWantedMessage
    {
        public int WantedLevel { get; }

        public BuddyWantedMessage(int wantedLevel)
        {
            WantedLevel = wantedLevel;
        }

        public static bool TryDecode(object[] args, out BuddyWantedMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetInt(args, 0, out int wanted, 0, 5)) return false;
            message = new BuddyWantedMessage(wanted);
            return true;
        }

        public object[] Encode() => new object[] { WantedLevel };
    }

    public readonly struct WorldStateMessage
    {
        public string IplCsv { get; }
        public long PropMask { get; }

        public WorldStateMessage(string iplCsv, long propMask)
        {
            IplCsv = iplCsv ?? string.Empty;
            PropMask = propMask;
        }

        public static bool TryDecode(object[] args, out WorldStateMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetString(args, 0, out string ipls, 4096)) return false;
            if (!SafeArgs.TryGetLong(args, 1, out long propMask)) return false;
            message = new WorldStateMessage(ipls, propMask);
            return true;
        }

        public object[] Encode() => new object[] { IplCsv, PropMask };
    }

    public readonly struct CutsceneStopMessage
    {
        public bool HasCoords { get; }
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public bool HostInVehicle { get; }
        public int HostVehSyncId { get; }
        public int FreeSeatIdx { get; }

        public CutsceneStopMessage(bool hasCoords, float x, float y, float z, bool hostInVeh, int hostVehSyncId, int freeSeatIdx)
        {
            HasCoords = hasCoords;
            X = x;
            Y = y;
            Z = z;
            HostInVehicle = hostInVeh;
            HostVehSyncId = hostVehSyncId;
            FreeSeatIdx = freeSeatIdx;
        }

        public static CutsceneStopMessage Decode(object[] args)
        {
            bool hasCoords = args != null && args.Length >= 3 &&
                             SafeArgs.TryGetFloat(args, 0, out float x) &&
                             SafeArgs.TryGetFloat(args, 1, out float y) &&
                             SafeArgs.TryGetFloat(args, 2, out float z);
            if (!hasCoords)
            {
                return new CutsceneStopMessage(false, 0f, 0f, 0f, false, 0, -1);
            }

            SafeArgs.TryGetFloat(args, 0, out float cx);
            SafeArgs.TryGetFloat(args, 1, out float cy);
            SafeArgs.TryGetFloat(args, 2, out float cz);
            SafeArgs.TryGetBool(args, 3, out bool inVeh);
            SafeArgs.TryGetInt(args, 4, out int vehId);
            int freeSeat = SafeArgs.TryGetInt(args, 5, out int seat, -2, 16) ? seat : -1;
            return new CutsceneStopMessage(true, cx, cy, cz, inVeh, vehId, freeSeat);
        }
    }

    public readonly struct MeleeSwingMessage
    {
        public const string DefaultDict = "melee@unarmed@streamed_core";

        public int SenderId { get; }
        // Either a bare clip name (unarmed dictionary) or "dict|clip" for weapon swings.
        public string Anim { get; }
        public bool Heavy { get; }

        public MeleeSwingMessage(int senderId, string anim, bool heavy)
        {
            SenderId = senderId;
            Anim = string.IsNullOrEmpty(anim) ? "short_0_punch" : anim;
            Heavy = heavy;
        }

        public string Dict { get { SplitAnim(Anim, out string d, out _); return d; } }
        public string Clip { get { SplitAnim(Anim, out _, out string c); return c; } }

        public static string EncodeAnim(string dict, string clip)
        {
            return string.IsNullOrEmpty(dict) || dict == DefaultDict ? clip : dict + "|" + clip;
        }

        public static void SplitAnim(string encoded, out string dict, out string clip)
        {
            int bar = encoded == null ? -1 : encoded.IndexOf('|');
            if (bar <= 0 || bar >= encoded.Length - 1)
            {
                dict = DefaultDict;
                clip = string.IsNullOrEmpty(encoded) ? "short_0_punch" : (bar < 0 ? encoded : encoded.Replace("|", string.Empty));
                return;
            }
            dict = encoded.Substring(0, bar);
            clip = encoded.Substring(bar + 1);
        }

        public static bool TryDecode(object[] args, out MeleeSwingMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetInt(args, 0, out int senderId)) return false;
            if (!SafeArgs.TryGetString(args, 1, out string anim, 96)) return false;
            bool heavy = SafeArgs.TryGetInt(args, 2, out int h, 0, 1) && h != 0;
            message = new MeleeSwingMessage(senderId, anim, heavy);
            return true;
        }

        public object[] Encode() => new object[] { SenderId, Anim, Heavy ? 1 : 0 };
    }

    public readonly struct VehDamageMessage
    {
        public int SyncId { get; }
        public int DoorMask { get; }
        public int WindowMask { get; }
        public int TyreMask { get; }
        public float BodyHealth { get; }
        public float EngineHealth { get; }
        public float DirtLevel { get; }
        public float BodyDelta { get; }

        public VehDamageMessage(int syncId, int doorMask, int windowMask, int tyreMask, float bodyHealth, float engineHealth, float dirtLevel, float bodyDelta)
        {
            SyncId = syncId;
            DoorMask = doorMask;
            WindowMask = windowMask;
            TyreMask = tyreMask;
            BodyHealth = bodyHealth;
            EngineHealth = engineHealth;
            DirtLevel = dirtLevel;
            BodyDelta = bodyDelta;
        }

        public static bool TryDecode(object[] args, out VehDamageMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetInt(args, 0, out int syncId)) return false;
            if (!SafeArgs.TryGetInt(args, 1, out int doorMask, 0, 0xFFFF)) return false;
            if (!SafeArgs.TryGetInt(args, 2, out int winMask, 0, 0xFFFF)) return false;
            if (!SafeArgs.TryGetInt(args, 3, out int tyreMask, 0, 0xFFFF)) return false;
            if (!SafeArgs.TryGetFloat(args, 4, out float bodyHp, -5000f, 5000f)) return false;
            if (!SafeArgs.TryGetFloat(args, 5, out float engHp, -5000f, 5000f)) return false;
            if (!SafeArgs.TryGetFloat(args, 6, out float dirt, 0f, 20f)) return false;
            float delta = SafeArgs.TryGetFloat(args, 7, out float d, -5000f, 5000f) ? d : 0f;
            message = new VehDamageMessage(syncId, doorMask, winMask, tyreMask, bodyHp, engHp, dirt, delta);
            return true;
        }

        public object[] Encode() => new object[] { SyncId, DoorMask, WindowMask, TyreMask, BodyHealth, EngineHealth, DirtLevel, BodyDelta };
    }

    public readonly struct OutfitSyncMessage
    {
        public int SenderId { get; }
        public int ModelHash { get; }
        public string CompStr { get; }
        public string PropStr { get; }
        public bool FromHost { get; }

        public OutfitSyncMessage(int senderId, int modelHash, string compStr, string propStr, bool fromHost)
        {
            SenderId = senderId;
            ModelHash = modelHash;
            CompStr = compStr ?? string.Empty;
            PropStr = propStr ?? string.Empty;
            FromHost = fromHost;
        }

        public static bool TryDecode(object[] args, out OutfitSyncMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetInt(args, 0, out int senderId)) return false;
            if (!SafeArgs.TryGetInt(args, 1, out int modelHash)) return false;
            if (!SafeArgs.TryGetString(args, 2, out string compStr, 1024)) return false;
            if (!SafeArgs.TryGetString(args, 3, out string propStr, 512)) return false;
            bool fromHost = SafeArgs.TryGetBool(args, 4, out bool fh) && fh;
            message = new OutfitSyncMessage(senderId, modelHash, compStr, propStr, fromHost);
            return true;
        }

        public OutfitSyncMessage WithAuthoritativeSender(int senderId, bool fromHost)
        {
            return new OutfitSyncMessage(senderId, ModelHash, CompStr, PropStr, fromHost);
        }

        public object[] Encode() => new object[] { SenderId, ModelHash, CompStr, PropStr, FromHost };
    }

    public readonly struct FlashlightSyncMessage
    {
        public int SenderId { get; }
        public bool IsOn { get; }
        public uint WeaponHash { get; }
        public int TintIndex { get; }
        public string ComponentsCsv { get; }

        public FlashlightSyncMessage(int senderId, bool isOn, uint weaponHash, int tintIndex, string componentsCsv)
        {
            SenderId = senderId;
            IsOn = isOn;
            WeaponHash = weaponHash;
            TintIndex = tintIndex;
            ComponentsCsv = componentsCsv ?? string.Empty;
        }

        public static bool TryDecode(object[] args, out FlashlightSyncMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetInt(args, 0, out int senderId)) return false;
            if (!SafeArgs.TryGetBool(args, 1, out bool isOn)) return false;
            uint wepHash = SafeArgs.TryGetInt(args, 2, out int wh) ? unchecked((uint)wh) : 0u;
            int tint = SafeArgs.TryGetInt(args, 3, out int t, 0, 64) ? t : 0;
            SafeArgs.TryGetString(args, 4, out string compsCsv, 512);
            message = new FlashlightSyncMessage(senderId, isOn, wepHash, tint, compsCsv);
            return true;
        }

        public FlashlightSyncMessage WithAuthoritativeSender(int senderId)
        {
            return new FlashlightSyncMessage(senderId, IsOn, WeaponHash, TintIndex, ComponentsCsv);
        }

        public object[] Encode() => new object[] { SenderId, IsOn, unchecked((int)WeaponHash), TintIndex, ComponentsCsv };
    }

    public readonly struct CharSyncMessage
    {
        public int SenderId { get; }
        public string ProfileData { get; }

        public CharSyncMessage(int senderId, string profileData)
        {
            SenderId = senderId;
            ProfileData = profileData ?? string.Empty;
        }

        public static bool TryDecode(object[] args, out CharSyncMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetInt(args, 0, out int senderId)) return false;
            if (!SafeArgs.TryGetString(args, 1, out string raw, 8192)) return false;
            message = new CharSyncMessage(senderId, raw);
            return true;
        }

        public object[] Encode() => new object[] { SenderId, ProfileData };
    }

    public readonly struct HostStateMessage
    {
        public int Wanted { get; }
        public int Money { get; }
        public int WeaponHash { get; }
        public int Ammo { get; }
        public bool HasObjective { get; }
        public float ObjX { get; }
        public float ObjY { get; }
        public float ObjZ { get; }
        public bool InMission { get; }
        public int Armor { get; }
        public bool InCutscene { get; }
        public string EncodedBlips { get; }
        public string EncodedDoors { get; }
        public bool HasHostPos { get; }
        public float HostX { get; }
        public float HostY { get; }
        public float HostZ { get; }
        public int MaxWanted { get; }
        public int HpPct { get; }
        public string ObjHint { get; }
        public bool NeedsWingmanRide { get; }

        public HostStateMessage(
            int wanted, int money, int weaponHash, int ammo,
            bool hasObjective, float objX, float objY, float objZ,
            bool inMission, int armor, bool inCutscene,
            string encodedBlips, string encodedDoors,
            bool hasHostPos, float hostX, float hostY, float hostZ,
            int maxWanted, int hpPct, string objHint, bool needsWingmanRide = false)
        {
            Wanted = wanted;
            Money = money;
            WeaponHash = weaponHash;
            Ammo = ammo;
            HasObjective = hasObjective;
            ObjX = objX;
            ObjY = objY;
            ObjZ = objZ;
            InMission = inMission;
            Armor = armor;
            InCutscene = inCutscene;
            EncodedBlips = encodedBlips ?? string.Empty;
            EncodedDoors = encodedDoors ?? string.Empty;
            HasHostPos = hasHostPos;
            HostX = hostX;
            HostY = hostY;
            HostZ = hostZ;
            MaxWanted = maxWanted;
            HpPct = hpPct;
            ObjHint = objHint ?? string.Empty;
            NeedsWingmanRide = needsWingmanRide;
        }

        public static bool TryDecode(object[] args, out HostStateMessage message)
        {
            message = default;
            if (args == null || args.Length < 9) return false;
            if (!SafeArgs.TryGetInt(args, 0, out int wanted, 0, 5)) return false;
            if (!SafeArgs.TryGetInt(args, 1, out int money, -1, int.MaxValue)) return false;
            if (!SafeArgs.TryGetInt(args, 2, out int weaponHash)) return false;
            if (!SafeArgs.TryGetInt(args, 3, out int ammo, 0, 999999)) return false;
            if (!SafeArgs.TryGetBool(args, 4, out bool hasObj)) return false;
            if (!SafeArgs.TryGetFloat(args, 5, out float ox)) return false;
            if (!SafeArgs.TryGetFloat(args, 6, out float oy)) return false;
            if (!SafeArgs.TryGetFloat(args, 7, out float oz)) return false;
            if (!SafeArgs.TryGetBool(args, 8, out bool inMission)) return false;

            int armor = SafeArgs.TryGetInt(args, 9, out int a, -1, 200) ? a : -1;
            SafeArgs.TryGetBool(args, 10, out bool inCutscene);
            SafeArgs.TryGetString(args, 11, out string blips, 4096);
            SafeArgs.TryGetString(args, 12, out string doors, 4096);

            float hx = 0f, hy = 0f, hz = 0f;
            bool parsedCoords = SafeArgs.TryGetFloat(args, 13, out hx) &&
                                SafeArgs.TryGetFloat(args, 14, out hy) &&
                                SafeArgs.TryGetFloat(args, 15, out hz);
            bool hasHostPos = SafeArgs.TryGetBool(args, 19, out bool explicitHasPos) ? (explicitHasPos && parsedCoords) : parsedCoords;
            int maxWanted = SafeArgs.TryGetInt(args, 16, out int mw, 0, 5) ? mw : 5;
            int hpPct = SafeArgs.TryGetInt(args, 17, out int hp, 0, 100) ? hp : 100;
            SafeArgs.TryGetString(args, 18, out string objHint, 256);
            SafeArgs.TryGetBool(args, 20, out bool needsWingmanRide);

            message = new HostStateMessage(
                wanted, money, weaponHash, ammo,
                hasObj, ox, oy, oz,
                inMission, armor, inCutscene,
                blips, doors,
                hasHostPos, hx, hy, hz,
                maxWanted, hpPct, objHint, needsWingmanRide);
            return true;
        }

        public object[] Encode()
        {
            var args = new object[]
            {
                Wanted, Money, WeaponHash, Ammo,
                HasObjective, ObjX, ObjY, ObjZ,
                InMission, Armor, InCutscene,
                EncodedBlips, EncodedDoors,
                HostX, HostY, HostZ,
                MaxWanted, HpPct, ObjHint,
                HasHostPos
            };
            if (NeedsWingmanRide)
            {
                Array.Resize(ref args, 21);
                args[20] = true;
            }
            return args;
        }
    }

    public readonly struct DialogueStartMessage
    {
        public string BlockName { get; }
        public string RootName { get; }
        public string LineName { get; }
        public string SubtitleText { get; }
        // Optional 5th argument: the Host saw a cellphone call (IS_MOBILE_PHONE_CALL_ONGOING), not world-space speech.
        public bool IsPhoneCall { get; }

        public DialogueStartMessage(string blockName, string rootName, string lineName, string subtitleText, bool isPhoneCall = false)
        {
            BlockName = blockName ?? string.Empty;
            RootName = rootName ?? string.Empty;
            LineName = lineName ?? string.Empty;
            SubtitleText = subtitleText ?? string.Empty;
            IsPhoneCall = isPhoneCall;
        }

        public static bool TryDecode(object[] args, out DialogueStartMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetString(args, 0, out string block, 128)) return false;
            if (!SafeArgs.TryGetString(args, 1, out string root, 128)) return false;
            if (!SafeArgs.TryGetString(args, 2, out string line, 512)) return false;
            SafeArgs.TryGetString(args, 3, out string sub, 1024);
            bool phone = SafeArgs.TryGetBool(args, 4, out bool p) && p;
            message = new DialogueStartMessage(block, root, line, sub, phone);
            return true;
        }

        // Four-argument form is kept for non-phone dialogue so older clients keep decoding it.
        public object[] Encode() => IsPhoneCall
            ? new object[] { BlockName, RootName, LineName, SubtitleText, true }
            : new object[] { BlockName, RootName, LineName, SubtitleText };
    }

    public readonly struct CutsceneStartMessage
    {
        public string CutsceneName { get; }

        public CutsceneStartMessage(string cutsceneName)
        {
            CutsceneName = cutsceneName ?? string.Empty;
        }

        public static bool TryDecode(object[] args, out CutsceneStartMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetString(args, 0, out string name, 128) || string.IsNullOrWhiteSpace(name)) return false;
            message = new CutsceneStartMessage(name);
            return true;
        }

        public object[] Encode() => new object[] { CutsceneName };
    }

    public readonly struct WalletSpendMessage
    {
        public const string CommandName = "WALLET_SPEND";

        public int RequestId { get; }
        public int Price { get; }

        public WalletSpendMessage(int requestId, int price)
        {
            RequestId = requestId;
            Price = price;
        }

        public static bool TryDecode(object[] args, out WalletSpendMessage message)
        {
            message = default;
            if (!SafeArgs.TryGetString(args, 0, out string cmd, 32) || cmd != CommandName) return false;
            if (!SafeArgs.TryGetInt(args, 1, out int reqId, 1, 1000000)) return false;
            if (!SafeArgs.TryGetInt(args, 2, out int price, 1, 50000000)) return false;
            message = new WalletSpendMessage(reqId, price);
            return true;
        }

        public object[] Encode() => new object[] { CommandName, RequestId, Price };
    }
}
