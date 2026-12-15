using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using GrandCoopV.Protocol;
using Lidgren.Network;

namespace GrandCoopV.WireTest
{
    public readonly struct Vec3
    {
        public readonly float X, Y, Z;
        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public override string ToString() => $"({X:F1},{Y:F1},{Z:F1})";
    }

    public readonly struct Quat
    {
        public readonly float X, Y, Z, W;
        public Quat(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
        public static Quat FromYawDeg(float deg)
        {
            double rad = deg * Math.PI / 180.0 * 0.5;
            return new Quat(0f, 0f, (float)Math.Sin(rad), (float)Math.Cos(rad));
        }
    }

    public sealed class RageCoopWirePeer : IDisposable
    {
        public string Username { get; }
        public int PedId { get; }
        public string Password { get; }
        public bool Connected { get; private set; }
        public bool Ready { get; private set; }
        public bool? IsHost { get; private set; }
        public int HostPlayerId { get; private set; }
        public Vec3 LastOtherPlayerPos { get; private set; }
        public float LastOtherPlayerHeading { get; private set; }
        public bool HasOtherPlayerPos { get; private set; }
        public bool HasOtherPlayerHeading { get; private set; }
        public int ReceivedPedSyncs { get; private set; }
        public int ReceivedVehSyncs { get; private set; }
        public int LastOtherVehicleId { get; private set; }
        public Vec3 LastOtherVehiclePos { get; private set; }
        public Vec3 LastOtherVehicleVelocity { get; private set; }
        public int LastOtherPlayerVehicleId { get; private set; }
        public int LastOtherPlayerSeat { get; private set; }
        public int LastHostHpPct { get; private set; } = -1;
        public Action<byte, byte[]> OnRawDataPacket { get; set; }

        private readonly object _evtLock = new object();
        private readonly List<(int Hash, object[] Args)> _receivedCustomEvents = new List<(int, object[])>();
        private NetPeer _peer;
        private NetConnection _conn;
        private RSA _serverRsa;
        private readonly Aes _aes;
        private readonly AutoResetEvent _pubKeyWait = new AutoResetEvent(false);
        private readonly AutoResetEvent _readyWait = new AutoResetEvent(false);
        private Thread _pumpThread;
        private volatile bool _stop;

        public RageCoopWirePeer(string username, int pedId, string password = "")
        {
            Username = username;
            PedId = pedId;
            Password = password ?? string.Empty;
            _aes = Aes.Create();
            _aes.GenerateKey();
            _aes.GenerateIV();
        }

        public List<(int Hash, object[] Args)> DrainCustomEvents()
        {
            lock (_evtLock)
            {
                var copy = new List<(int, object[])>(_receivedCustomEvents);
                _receivedCustomEvents.Clear();
                return copy;
            }
        }

        public bool Connect(string host, int port, int timeoutMs = 10000)
        {
            var cfg = new NetPeerConfiguration("623c92c287cc392406e7aaaac1c0f3b0")
            {
                AutoFlushSendQueue = true,
                AcceptIncomingConnections = true,
                MaximumConnections = 16,
                PingInterval = 5f
            };
            cfg.EnableMessageType(NetIncomingMessageType.UnconnectedData);
            cfg.EnableMessageType(NetIncomingMessageType.NatIntroductionSuccess);

            _peer = new NetPeer(cfg);
            _peer.Start();

            _pumpThread = new Thread(PumpLoop) { IsBackground = true };
            _pumpThread.Start();

            var pkMsg = _peer.CreateMessage();
            pkMsg.Write((byte)4); // PublicKeyRequest
            _peer.SendUnconnectedMessage(pkMsg, host, port);

            if (!_pubKeyWait.WaitOne(timeoutMs) || _serverRsa == null)
            {
                Console.WriteLine($"[{Username}] ERROR: Timed out waiting for server public key");
                return false;
            }

            byte[] aesKeyEnc = _serverRsa.Encrypt(_aes.Key, RSAEncryptionPadding.Pkcs1);
            byte[] aesIvEnc = _serverRsa.Encrypt(_aes.IV, RSAEncryptionPadding.Pkcs1);
            byte[] passEnc = AesEncrypt(Encoding.UTF8.GetBytes(Password));

            var hail = _peer.CreateMessage();
            hail.Write((byte)0); // Handshake
            hail.Write(PedId);
            hail.Write(Username);
            hail.Write("1.5.12.15");
            hail.Write($"127.0.0.1:{_peer.Port}");
            WriteBytes(hail, aesKeyEnc);
            WriteBytes(hail, aesIvEnc);
            WriteBytes(hail, passEnc);

            _conn = _peer.Connect(host, port, hail);
            if (!_readyWait.WaitOne(timeoutMs))
            {
                Console.WriteLine($"[{Username}] ERROR: Timed out waiting for server ready (Connected={Connected}, Ready={Ready})");
                return false;
            }
            return true;
        }

        public void SendCustomEvent(int eventHash, params object[] args)
        {
            if (_conn == null || _peer == null) return;
            var msg = _peer.CreateMessage();
            msg.Write((byte)16); // CustomEvent
            msg.Write(eventHash);
            msg.Write(args?.Length ?? 0);
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++) WriteCustomArg(msg, args[i]);
            }
            _peer.SendMessage(msg, _conn, NetDeliveryMethod.ReliableOrdered, 6);
        }

        public void SendRawDataPacket(byte packetType, byte[] payload, NetDeliveryMethod method, int channel)
        {
            if (_conn == null || _peer == null || !Connected) return;
            var msg = _peer.CreateMessage();
            msg.Write(packetType);
            if (payload != null && payload.Length > 0) msg.Write(payload);
            _peer.SendMessage(msg, _conn, method, channel);
        }

        public void SendPedSync(
            Vec3 pos,
            float heading,
            bool full,
            int modelHash,
            uint weaponHash,
            Dictionary<uint, bool> wepComps = null,
            byte speed = 0,
            int vehId = 0,
            sbyte seat = -1,
            Vec3 velocity = default,
            ushort extraFlags = 0,
            Vec3 aimCoords = default,
            int entityId = 0)
        {
            if (_conn == null || _peer == null || !Connected) return;
            var m = _peer.CreateMessage();
            m.Write((byte)23); // PedSync
            m.Write(entityId == 0 ? PedId : entityId);
            m.Write(PedId); // OwnerID
            ushort flags = (ushort)(extraFlags | (full ? 0x8000 : 0)); // IsFullSync = 0x8000
            m.Write(flags);
            m.Write(200); // Health
            m.Write(speed);
            if (speed >= 4)
            {
                m.Write(vehId);
                m.Write((byte)(seat + 3));
            }
            m.Write(pos.X); m.Write(pos.Y); m.Write(pos.Z);
            m.Write(0f); m.Write(0f); m.Write(heading);
            m.Write(velocity.X); m.Write(velocity.Y); m.Write(velocity.Z);
            if ((flags & 0x0001) != 0) // PedDataFlags.IsAiming
            {
                m.Write(aimCoords.X); m.Write(aimCoords.Y); m.Write(aimCoords.Z);
            }
            m.Write(heading);
            if (full)
            {
                m.Write(modelHash);
                m.Write(weaponHash);
                m.Write(new byte[36]);
                if (wepComps != null && wepComps.Count > 0)
                {
                    m.Write(true);
                    m.Write((ushort)wepComps.Count);
                    foreach (var kv in wepComps)
                    {
                        m.Write(kv.Key);
                        m.Write(kv.Value);
                    }
                }
                else
                {
                    m.Write(false);
                }
                m.Write((byte)0); // WeaponTint
                m.Write((byte)3); // BlipColor (blue)
                m.Write((ushort)1); // BlipSprite
                m.Write(1.0f); // BlipScale
            }
            _peer.SendMessage(m, _conn, NetDeliveryMethod.UnreliableSequenced, 15);
        }

        public void SendVehicleSync(
            int vehId,
            Vec3 pos,
            Vec3 vel,
            Quat quat,
            ushort flags,
            bool full,
            int modelHash,
            byte lockStatus = 1,
            byte primaryColor = 27,
            float steeringDeg = 0f)
        {
            if (_conn == null || _peer == null || !Connected) return;
            if (full) flags |= 0x2000; // IsFullSync
            var m = _peer.CreateMessage();
            m.Write((byte)24); // VehicleSync
            m.Write(vehId);
            m.Write(PedId); // OwnerID
            m.Write(flags);
            m.Write(pos.X); m.Write(pos.Y); m.Write(pos.Z);
            m.Write(quat.X); m.Write(quat.Y); m.Write(quat.Z); m.Write(quat.W);
            m.Write(vel.X); m.Write(vel.Y); m.Write(vel.Z);
            m.Write(0f); m.Write(0f); m.Write(0f);
            m.Write(vel.X != 0 || vel.Y != 0 ? 0.5f : 0f);
            m.Write((flags & 4) != 0 ? 1.0f : 0f);
            m.Write(steeringDeg);
            if (full)
            {
                m.Write(modelHash);
                m.Write(1000f);
                m.Write(primaryColor);
                m.Write((byte)0);
                m.Write((short)0);
                m.Write(false);
                m.Write(lockStatus);
                m.Write((byte)255);
                m.Write("COOPTEST");
                m.Write((byte)0);
            }
            _peer.SendMessage(m, _conn, NetDeliveryMethod.UnreliableSequenced, 14);
        }

        public void SendBulletShot(uint weaponHash, Vec3 start, Vec3 end)
        {
            if (_conn == null || _peer == null || !Connected) return;
            var m = _peer.CreateMessage();
            m.Write((byte)31); // PacketType.BulletShot
            m.Write(PedId);    // OwnerID
            m.Write(weaponHash);
            m.Write(start.X); m.Write(start.Y); m.Write(start.Z);
            m.Write(end.X); m.Write(end.Y); m.Write(end.Z);
            _peer.SendMessage(m, _conn, NetDeliveryMethod.ReliableOrdered, 12);
        }

        public void Dispose()
        {
            if (_stop) return;
            _stop = true;
            try { _conn?.Disconnect("wire-test-disconnect"); } catch { }
            try { _peer?.Shutdown("wire-test-shutdown"); } catch { }
            try { _pumpThread?.Join(500); } catch { }
            _pubKeyWait.Dispose();
            _readyWait.Dispose();
            _aes.Dispose();
            _serverRsa?.Dispose();
        }

        private byte[] AesEncrypt(byte[] data)
        {
            using var ms = new MemoryStream(data);
            using var cs = new CryptoStream(ms, _aes.CreateEncryptor(), CryptoStreamMode.Read);
            using var outMs = new MemoryStream();
            cs.CopyTo(outMs);
            return outMs.ToArray();
        }

        private void PumpLoop()
        {
            while (!_stop)
            {
                NetIncomingMessage msg;
                while ((msg = _peer.ReadMessage()) != null)
                {
                    try { HandleMessage(msg); }
                    catch (Exception ex) { Console.WriteLine($"[{Username}] MsgErr: {ex.Message}"); }
                    finally { _peer.Recycle(msg); }
                }
                Thread.Sleep(5);
            }
        }

        private void HandleMessage(NetIncomingMessage m)
        {
            switch (m.MessageType)
            {
                case NetIncomingMessageType.UnconnectedData:
                {
                    byte pt = m.ReadByte();
                    if (pt == 5) // PublicKeyResponse
                    {
                        byte[] mod = ReadBytes(m);
                        byte[] exp = ReadBytes(m);
                        _serverRsa = RSA.Create(new RSAParameters { Modulus = mod, Exponent = exp });
                        _pubKeyWait.Set();
                    }
                    break;
                }
                case NetIncomingMessageType.StatusChanged:
                {
                    var st = (NetConnectionStatus)m.ReadByte();
                    if (st == NetConnectionStatus.Connected) Connected = true;
                    else if (st == NetConnectionStatus.Disconnected)
                    {
                        Connected = false;
                        Ready = false;
                    }
                    break;
                }
                case NetIncomingMessageType.Data:
                {
                    if (m.LengthBytes == 0) break;
                    byte pt = m.ReadByte();
                    if (pt == 6) // Request
                    {
                        int reqId = m.ReadInt32();
                        byte reqType = m.ReadByte();
                        if (reqType == 12) // FileTransferRequest
                        {
                            int fileId = m.ReadInt32();
                            _ = m.ReadString();
                            _ = m.ReadInt64();
                            var resp = _peer.CreateMessage();
                            resp.Write((byte)7); // Response
                            resp.Write(reqId);
                            resp.Write((byte)13); // FileTransferResponse
                            resp.Write(fileId);
                            resp.Write((byte)1); // AlreadyExists
                            _peer.SendMessage(resp, _conn, NetDeliveryMethod.ReliableOrdered, m.SequenceChannel);
                        }
                        else if (reqType == 15) // AllResourcesSent
                        {
                            var resp = _peer.CreateMessage();
                            resp.Write((byte)7);
                            resp.Write(reqId);
                            resp.Write((byte)13);
                            resp.Write(0);
                            resp.Write((byte)3); // Loaded
                            _peer.SendMessage(resp, _conn, NetDeliveryMethod.ReliableOrdered, m.SequenceChannel);
                            Ready = true;
                            _readyWait.Set();
                        }
                    }
                    else if (pt == 16 || pt == 17) // CustomEvent / CustomEventQueued
                    {
                        if (OnRawDataPacket != null && m.LengthBytes > 1)
                        {
                            byte[] rawCopy = new byte[m.LengthBytes - 1];
                            Buffer.BlockCopy(m.Data, 1, rawCopy, 0, rawCopy.Length);
                            OnRawDataPacket(pt, rawCopy);
                        }
                        int hash = m.ReadInt32();
                        int count = m.ReadInt32();
                        var args = new object[count];
                        for (int i = 0; i < count; i++) args[i] = ReadCustomArg(m);

                        lock (_evtLock)
                        {
                            _receivedCustomEvents.Add((hash, args));
                            if (hash == CoopEvents.Role && RoleAssignMessage.TryDecode(args, out RoleAssignMessage rm))
                            {
                                IsHost = rm.IsHost;
                                HostPlayerId = rm.HostPlayerId;
                            }
                            else if (hash == CoopEvents.HostState && HostStateMessage.TryDecode(args, out HostStateMessage hs))
                            {
                                LastHostHpPct = hs.HpPct;
                                if (hs.HasHostPos && (Math.Abs(hs.HostX) + Math.Abs(hs.HostY) > 1f))
                                {
                                    LastOtherPlayerPos = new Vec3(hs.HostX, hs.HostY, hs.HostZ);
                                    HasOtherPlayerPos = true;
                                }
                            }
                        }
                    }
                    else if (pt == 23) // PedSync
                    {
                        ReceivedPedSyncs++;
                        if (OnRawDataPacket != null && m.LengthBytes > 1)
                        {
                            byte[] rawCopy = new byte[m.LengthBytes - 1];
                            Buffer.BlockCopy(m.Data, 1, rawCopy, 0, rawCopy.Length);
                            OnRawDataPacket(pt, rawCopy);
                        }
                        int id = m.ReadInt32();
                        int ownerId = m.ReadInt32();
                        ushort flags = m.ReadUInt16();
                        _ = m.ReadInt32(); // Health
                        byte speed = m.ReadByte();
                        Vec3 pos;
                        int vehicleId = 0;
                        int seat = 0;
                        bool hasHeading = false;
                        float heading = 0f;
                        if ((flags & 0x10) != 0) // IsRagdoll
                        {
                            pos = new Vec3(m.ReadFloat(), m.ReadFloat(), m.ReadFloat());
                        }
                        else
                        {
                            if (speed >= 4)
                            {
                                vehicleId = m.ReadInt32();
                                seat = m.ReadByte() - 3;
                            }
                            pos = new Vec3(m.ReadFloat(), m.ReadFloat(), m.ReadFloat());
                            if (m.PositionInBytes + 28 <= m.LengthBytes)
                            {
                                _ = m.ReadFloat(); _ = m.ReadFloat(); _ = m.ReadFloat(); // rot
                                _ = m.ReadFloat(); _ = m.ReadFloat(); _ = m.ReadFloat(); // vel
                                heading = m.ReadFloat();
                                hasHeading = true;
                            }
                        }
                        if (id == ownerId && id != PedId && (Math.Abs(pos.X) + Math.Abs(pos.Y) > 1f))
                        {
                            LastOtherPlayerPos = pos;
                            LastOtherPlayerSeat = seat;
                            LastOtherPlayerVehicleId = vehicleId;
                            HasOtherPlayerPos = true;
                            if (hasHeading)
                            {
                                LastOtherPlayerHeading = heading;
                                HasOtherPlayerHeading = true;
                            }
                        }
                    }
                    else if (pt == 24) // VehicleSync
                    {
                        ReceivedVehSyncs++;
                        if (OnRawDataPacket != null && m.LengthBytes > 1)
                        {
                            byte[] rawCopy = new byte[m.LengthBytes - 1];
                            Buffer.BlockCopy(m.Data, 1, rawCopy, 0, rawCopy.Length);
                            OnRawDataPacket(pt, rawCopy);
                        }
                        if (m.LengthBytes >= 51)
                        {
                            int vehId = m.ReadInt32();
                            int ownerId = m.ReadInt32();
                            _ = m.ReadUInt16(); // flags
                            Vec3 vpos = new Vec3(m.ReadFloat(), m.ReadFloat(), m.ReadFloat());
                            for (int field = 0; field < 4; field++) _ = m.ReadFloat(); // quaternion
                            Vec3 velocity = new Vec3(m.ReadFloat(), m.ReadFloat(), m.ReadFloat());
                            if (ownerId != PedId && vehId != 0 && (Math.Abs(vpos.X) + Math.Abs(vpos.Y) > 1f))
                            {
                                LastOtherVehiclePos = vpos;
                                LastOtherVehicleVelocity = velocity;
                                LastOtherVehicleId = vehId;
                            }
                        }
                    }
                    else if (pt == 3) // PlayerInfoUpdate
                    {
                        int id = m.ReadInt32();
                        _ = m.ReadString();
                        _ = m.ReadFloat();
                        Vec3 pos = new Vec3(m.ReadFloat(), m.ReadFloat(), m.ReadFloat());
                        if (id != PedId && (Math.Abs(pos.X) + Math.Abs(pos.Y) > 1f))
                        {
                            LastOtherPlayerPos = pos;
                            HasOtherPlayerPos = true;
                        }
                    }
                    break;
                }
            }
        }

        private static void WriteBytes(NetOutgoingMessage m, byte[] data)
        {
            m.Write(data.Length);
            m.Write(data);
        }

        private static byte[] ReadBytes(NetIncomingMessage m)
        {
            int len = m.ReadInt32();
            return m.ReadBytes(len);
        }

        private static void WriteCustomArg(NetOutgoingMessage m, object arg)
        {
            switch (arg)
            {
                case byte v: m.Write((byte)1); m.Write(v); break;
                case short v: m.Write((byte)2); m.Write(v); break;
                case ushort v: m.Write((byte)3); m.Write(v); break;
                case int v: m.Write((byte)4); m.Write(v); break;
                case uint v: m.Write((byte)5); m.Write(v); break;
                case long v: m.Write((byte)6); m.Write(v); break;
                case ulong v: m.Write((byte)7); m.Write(v); break;
                case float v: m.Write((byte)8); m.Write(v); break;
                case bool v: m.Write((byte)9); m.Write(v); break;
                case string v: m.Write((byte)16); m.Write(v ?? string.Empty); break;
                default: m.Write((byte)16); m.Write(arg?.ToString() ?? string.Empty); break;
            }
        }

        private static object ReadCustomArg(NetIncomingMessage m)
        {
            byte t = m.ReadByte();
            return t switch
            {
                1 => m.ReadByte(),
                2 => m.ReadInt16(),
                3 => m.ReadUInt16(),
                4 => m.ReadInt32(),
                5 => m.ReadUInt32(),
                6 => m.ReadInt64(),
                7 => m.ReadUInt64(),
                8 => m.ReadFloat(),
                9 => m.ReadBoolean(),
                16 => m.ReadString(),
                17 => (m.ReadFloat(), m.ReadFloat(), m.ReadFloat()),
                18 => (m.ReadFloat(), m.ReadFloat(), m.ReadFloat(), m.ReadFloat()),
                19 => m.ReadInt32(),
                20 => (m.ReadFloat(), m.ReadFloat()),
                21 => ReadBytes(m),
                _ => null
            };
        }
    }

    internal static class Program
    {
        private static object[] BuildHostStateArgs(int money, int weaponHash = 0x1B06D571, float hx = -805f, float hy = 175f, float hz = 72.5f)
        {
            return new HostStateMessage(
                0, money, weaponHash, 120, false, 0f, 0f, 0f,
                false, 50, false, string.Empty, string.Empty, true,
                hx, hy, hz, 5, 100, string.Empty).Encode();
        }

        public static int Main(string[] args)
        {
            if (args.Length < 3)
            {
                Console.WriteLine("Usage:");
                Console.WriteLine("  GrandCoopV.WireTest suite <host> <port> [password]");
                Console.WriteLine("  GrandCoopV.WireTest standby-host <host> <port> <durationSec> <money> [password]");
                Console.WriteLine("  GrandCoopV.WireTest choreo <host> <port> [partner|host] [durationSec] [zOffset] [password]");
                Console.WriteLine("  GrandCoopV.WireTest pose <host> <port> <name> <stand|car> <fwd> <right> <faceDeg> [durationSec] [password]");
                Console.WriteLine("  GrandCoopV.WireTest physics-fight <host> <port> [zOffset] [password]");
                Console.WriteLine("  GrandCoopV.WireTest anim-stress <host> <port> [zOffset] [password]");
                Console.WriteLine("  GrandCoopV.WireTest coop-bugs <host> <port> [zOffset] [password]");
                Console.WriteLine("  GrandCoopV.WireTest record <host> <port> <tape.jsonl> [durationSec] [password]");
                Console.WriteLine("  GrandCoopV.WireTest race-sim <host> <port> <partner|host> <fixture> [password]");
                Console.WriteLine("  GrandCoopV.WireTest replay <host> <port> <tape.jsonl> [password]");
                return 1;
            }

            string mode = args[0];
            string host = args[1];
            int port = int.Parse(args[2]);

            if (mode == "suite")
            {
                string pass = args.Length > 3 ? args[3] : string.Empty;
                return RunWireSuite(host, port, pass);
            }
            if (mode == "race-sim")
            {
                if (args.Length < 5) return 1;
                return PlayTogetherScenarios.RaceSim(host, port, args[3], args[4], args.Length > 5 ? args[5] : string.Empty);
            }
            if (mode == "standby-host")
            {
                int durationSec = args.Length > 3 ? int.Parse(args[3]) : 300;
                int money = args.Length > 4 ? int.Parse(args[4]) : 600;
                string pass = args.Length > 5 ? args[5] : string.Empty;
                bool atAmmu = pass == "ammu";
                if (atAmmu) pass = string.Empty;
                return RunStandbyHost(host, port, durationSec, money, pass, atAmmu);
            }
            if (mode == "choreo")
            {
                string role = args.Length > 3 ? args[3] : "partner";
                int durationSec = args.Length > 4 ? int.Parse(args[4]) : 76;
                float zOffset = args.Length > 5 ? float.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture) : 0f;
                string pass = args.Length > 6 ? args[6] : string.Empty;
                return ChoreoAndReplay.RunChoreo(host, port, role, durationSec, zOffset, pass);
            }
            if (mode == "pose")
            {
                if (args.Length < 8) return 1;
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                return ChoreoAndReplay.RunPose(host, port, args[3], args[4], float.Parse(args[5], inv), float.Parse(args[6], inv),
                    float.Parse(args[7], inv), args.Length > 8 ? int.Parse(args[8]) : 120, args.Length > 9 ? args[9] : string.Empty);
            }
            if (mode == "physics-fight")
            {
                float zOffset = args.Length > 3 ? float.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : -0.9f;
                string pass = args.Length > 4 ? args[4] : string.Empty;
                return ChoreoAndReplay.RunPhysicsFight(host, port, zOffset, pass);
            }
            if (mode == "anim-stress")
            {
                float zOffset = args.Length > 3 ? float.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : -0.9f;
                string pass = args.Length > 4 ? args[4] : string.Empty;
                return ChoreoAndReplay.RunAnimStress(host, port, zOffset, pass);
            }
            if (mode == "coop-bugs")
            {
                float zOffset = args.Length > 3 ? float.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : -0.9f;
                string pass = args.Length > 4 ? args[4] : string.Empty;
                return ChoreoAndReplay.RunCoopBugsStress(host, port, zOffset, pass);
            }
            if (mode == "record")
            {
                if (args.Length < 4) { Console.WriteLine("Missing tape path."); return 1; }
                string tapePath = args[3];
                int durationSec = args.Length > 4 ? int.Parse(args[4]) : 120;
                string pass = args.Length > 5 ? args[5] : string.Empty;
                return ChoreoAndReplay.RunRecord(host, port, tapePath, durationSec, pass);
            }
            if (mode == "replay")
            {
                if (args.Length < 4) { Console.WriteLine("Missing tape path."); return 1; }
                string tapePath = args[3];
                string pass = args.Length > 4 ? args[4] : string.Empty;
                return ChoreoAndReplay.RunReplay(host, port, tapePath, pass);
            }

            Console.WriteLine($"Unknown mode '{mode}'");
            return 1;
        }

        private static int RunWireSuite(string hostAddr, int port, string pass)
        {
            Console.WriteLine($"=== GRAND COOP V WIRE SUITE (v{CoopVersion.DisplayVersion}, proto {CoopVersion.ProtocolVersion}) -> {hostAddr}:{port} ===");
            using var host = new RageCoopWirePeer("WireHost", 300101, pass);
            using var pA = new RageCoopWirePeer("WirePartnerA", 300102, pass);
            using var pB = new RageCoopWirePeer("WirePartnerB", 300103, pass);
            using var oldPeer = new RageCoopWirePeer("WireOldProto", 300104, pass);

            // 1. 3-player HELLO handshake & role assignment
            if (!host.Connect(hostAddr, port)) return 2;
            host.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "WIRE_HOST").Encode());
            Thread.Sleep(500);

            if (!pA.Connect(hostAddr, port)) return 3;
            pA.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "WIRE_PA").Encode());
            if (!pB.Connect(hostAddr, port)) return 4;
            pB.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "WIRE_PB").Encode());
            Thread.Sleep(700);

            Console.WriteLine($"[CHECK 1: ROLES] Host={host.IsHost} (id={host.HostPlayerId}), PA={pA.IsHost}, PB={pB.IsHost}");
            if (host.IsHost != true || pA.IsHost != false || pB.IsHost != false) return 10;

            // 2. HostState WALLET_SYNC ($600 -> both Partners)
            pA.DrainCustomEvents();
            pB.DrainCustomEvents();
            host.SendCustomEvent(CoopEvents.HostState, BuildHostStateArgs(600));
            Thread.Sleep(500);

            var evA0 = pA.DrainCustomEvents();
            var evB0 = pB.DrainCustomEvents();
            bool syncA = evA0.Exists(e => e.Hash == CoopEvents.CoopCmd && e.Args.Length >= 2 && (e.Args[0] as string) == "WALLET_SYNC" && Convert.ToInt32(e.Args[1]) == 600);
            bool syncB = evB0.Exists(e => e.Hash == CoopEvents.CoopCmd && e.Args.Length >= 2 && (e.Args[0] as string) == "WALLET_SYNC" && Convert.ToInt32(e.Args[1]) == 600);
            Console.WriteLine($"[CHECK 2: WALLET_SYNC] PA_600={syncA}, PB_600={syncB}");
            if (!syncA || !syncB) return 11;

            // 3. Concurrent 3-player low-balance purchase race ($500 + $500 vs $600 -> exactly 1 OK, 1 DENIED, $100 left)
            pA.SendCustomEvent(CoopEvents.CoopCmd, new WalletSpendMessage(101, 500).Encode());
            pB.SendCustomEvent(CoopEvents.CoopCmd, new WalletSpendMessage(102, 500).Encode());
            Thread.Sleep(700);

            var raceA = pA.DrainCustomEvents();
            var raceB = pB.DrainCustomEvents();
            bool okA = raceA.Exists(e => e.Hash == CoopEvents.CoopCmd && e.Args.Length >= 3 && (e.Args[0] as string) == "WALLET_SPEND_OK" && Convert.ToInt32(e.Args[2]) == 100);
            bool denA = raceA.Exists(e => e.Hash == CoopEvents.CoopCmd && e.Args.Length >= 3 && (e.Args[0] as string) == "WALLET_SPEND_DENIED" && Convert.ToInt32(e.Args[2]) == 100);
            bool okB = raceB.Exists(e => e.Hash == CoopEvents.CoopCmd && e.Args.Length >= 3 && (e.Args[0] as string) == "WALLET_SPEND_OK" && Convert.ToInt32(e.Args[2]) == 100);
            bool denB = raceB.Exists(e => e.Hash == CoopEvents.CoopCmd && e.Args.Length >= 3 && (e.Args[0] as string) == "WALLET_SPEND_DENIED" && Convert.ToInt32(e.Args[2]) == 100);
            int okCount = (okA ? 1 : 0) + (okB ? 1 : 0);
            int denCount = (denA ? 1 : 0) + (denB ? 1 : 0);
            Console.WriteLine($"[CHECK 3: WALLET_RACE] okCount={okCount}, deniedCount={denCount} (A:ok={okA},den={denA}; B:ok={okB},den={denB})");
            if (okCount != 1 || denCount != 1) return 12;

            // 4. Wrong-protocol client isolation across BOTH ServerSessionRouter AND CharacterProfileRouter
            if (!oldPeer.Connect(hostAddr, port)) return 5;
            oldPeer.DrainCustomEvents();
            host.DrainCustomEvents();
            pA.DrainCustomEvents();
            pB.DrainCustomEvents();

            int oldProto = CoopVersion.ProtocolVersion - 1;
            oldPeer.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(oldProto, "OLD_HASH").Encode());
            Thread.Sleep(500);
            var oldEv = oldPeer.DrainCustomEvents();
            bool gotMismatch = oldEv.Exists(e => e.Hash == CoopEvents.CoopCmd && e.Args.Length >= 3 &&
                (e.Args[0] as string) == "PROTOCOL_MISMATCH" &&
                Convert.ToInt32(e.Args[1]) == CoopVersion.ProtocolVersion &&
                Convert.ToInt32(e.Args[2]) == oldProto);
            bool oldGotRole = oldPeer.IsHost.HasValue;

            oldPeer.SendCustomEvent(CoopEvents.CoopCmd, new WalletSpendMessage(999, 50).Encode());
            oldPeer.SendCustomEvent(CoopEvents.OutfitSync, new OutfitSyncMessage(oldPeer.PedId, 12345, "0:0", "", false).Encode());
            oldPeer.SendCustomEvent(CoopEvents.HostSwap, "CLAIM");
            oldPeer.SendCustomEvent(CoopEvents.CoopCmd, "SPAWN_WINGMAN_RIDE", 1);
            oldPeer.SendCustomEvent(CoopEvents.CharSave, "v=1;en=1;g=0;hd=12", oldPeer.PedId);
            oldPeer.SendCustomEvent(CoopEvents.CharReq, oldPeer.PedId);
            Thread.Sleep(600);

            var oldAfter = oldPeer.DrainCustomEvents();
            var hostAfterOld = host.DrainCustomEvents();
            var pAAfterOld = pA.DrainCustomEvents();

            // Accepted peer profile save must NOT leak CharSync to rejected peer either
            pA.SendCustomEvent(CoopEvents.CharSave, "v=1;en=1;g=0;hd=14", pA.PedId);
            Thread.Sleep(400);
            var oldAfterAcceptedSave = oldPeer.DrainCustomEvents();
            var hostAfterAcceptedSave = host.DrainCustomEvents();
            bool hostGotAcceptedCharSync = hostAfterAcceptedSave.Exists(e => e.Hash == CoopEvents.CharSync);

            // Confirm wallet balance is still $100 ($75 spend from pA leaves $25)
            pA.SendCustomEvent(CoopEvents.CoopCmd, new WalletSpendMessage(103, 75).Encode());
            Thread.Sleep(400);
            var verifyBal = pA.DrainCustomEvents();
            bool balStill100 = verifyBal.Exists(e => e.Hash == CoopEvents.CoopCmd && e.Args.Length >= 3 &&
                (e.Args[0] as string) == "WALLET_SPEND_OK" &&
                Convert.ToInt32(e.Args[1]) == 103 &&
                Convert.ToInt32(e.Args[2]) == 25);

            Console.WriteLine($"[CHECK 4: MISMATCH_ISOLATION] mismatch={gotMismatch}, gotRole={oldGotRole}, oldReplies={oldAfter.Count}, oldSawCharSync={oldAfterAcceptedSave.Count}, hostGotCharSync={hostGotAcceptedCharSync}, leakedToHost={hostAfterOld.Count}, leakedToPA={pAAfterOld.Count}, balStill100={balStill100}");
            if (!gotMismatch || oldGotRole || oldAfter.Count > 0 || oldAfterAcceptedSave.Count > 0 ||
                !hostGotAcceptedCharSync || hostAfterOld.Count > 0 || pAAfterOld.Count > 0 || !balStill100)
                return 13;

            if (!PlayTogetherScenarios.RunSuite(hostAddr, port, pass, host, pA, pB, oldPeer)) return 17;
            oldPeer.Dispose();
            Thread.Sleep(300);

            // 5. Live Host Swap both ways (CLAIM + PASS)
            pA.SendCustomEvent(CoopEvents.HostSwap, "CLAIM");
            Thread.Sleep(600);
            bool afterClaimOk = (pA.IsHost == true && host.IsHost == false && pB.IsHost == false);
            Console.WriteLine($"[CHECK 5a: HOST_SWAP_CLAIM] PA={pA.IsHost}, Host={host.IsHost}, PB={pB.IsHost}");
            if (!afterClaimOk) return 14;

            pA.SendCustomEvent(CoopEvents.HostSwap, "PASS");
            Thread.Sleep(600);
            int hostCountAfterPass = (host.IsHost == true ? 1 : 0) + (pA.IsHost == true ? 1 : 0) + (pB.IsHost == true ? 1 : 0);
            bool afterPassOk = (pA.IsHost == false && hostCountAfterPass == 1);
            Console.WriteLine($"[CHECK 5b: HOST_SWAP_PASS] PA={pA.IsHost}, Host={host.IsHost}, PB={pB.IsHost}");
            if (!afterPassOk) return 15;

            // 6. Real Host Disconnect Failover (regression test for cached client ID lookup on OnPlayerDisconnected)
            RageCoopWirePeer curHost = host.IsHost == true ? host : pB;
            RageCoopWirePeer other1 = curHost == host ? pA : host;
            RageCoopWirePeer other2 = curHost == host ? pB : pA;
            curHost.Dispose();
            Thread.Sleep(1000);
            int remHosts = (other1.IsHost == true ? 1 : 0) + (other2.IsHost == true ? 1 : 0);
            Console.WriteLine($"[CHECK 6: HOST_DISCONNECT_FAILOVER] remainingHostCount={remHosts} (other1={other1.IsHost}, other2={other2.IsHost})");
            if (remHosts != 1) return 16;

            Console.WriteLine("=== ALL 6 REAL-SERVER WIRE INTEGRATION CHECKS PASSED ===");
            return 0;
        }

        private static int RunStandbyHost(string hostAddr, int port, int durationSec, int money, string pass, bool atAmmu = false)
        {
            Console.WriteLine($"=== STANDBY HOST (duration={durationSec}s, money=${money}, atAmmu={atAmmu}) -> {hostAddr}:{port} ===");
            using var host = new RageCoopWirePeer("WireHost", 300201, pass);
            if (!host.Connect(hostAddr, port)) return 2;
            host.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "STANDBY_HOST").Encode());
            Thread.Sleep(600);
            if (host.IsHost != true)
            {
                host.SendCustomEvent(CoopEvents.HostSwap, "CLAIM");
                Thread.Sleep(500);
            }
            float hx = atAmmu ? 1693.5f : -805f;
            float hy = atAmmu ? 3760.5f : 175f;
            float hz = atAmmu ? 34.7f : 72.5f;
            int wepHash = atAmmu ? unchecked((int)0x83BF0278u) : 0x1B06D571; // CarbineRifle when testing Ammu-Nation
            Console.WriteLine($"[WireHost] Active as Host={host.IsHost} (id={host.HostPlayerId}), pos=({hx:F1},{hy:F1},{hz:F1}), money=${money}");
            DateTime t0 = DateTime.UtcNow;
            while ((DateTime.UtcNow - t0).TotalSeconds < durationSec)
            {
                if (host.IsHost == true)
                {
                    host.SendCustomEvent(CoopEvents.HostState, BuildHostStateArgs(money, wepHash, hx, hy, hz));
                    if (atAmmu)
                    {
                        host.SendPedSync(new Vec3(hx, hy, hz), 0f, true, 0x0D7114C9, speed: 0, weaponHash: unchecked((uint)wepHash));
                    }
                }
                Thread.Sleep(500);
            }
            return 0;
        }
    }
}
