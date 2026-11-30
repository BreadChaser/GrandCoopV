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
    public sealed class RageCoopWirePeer : IDisposable
    {
        public string Username { get; }
        public int PedId { get; }
        public string Password { get; }
        public bool Connected { get; private set; }
        public bool Ready { get; private set; }
        public bool? IsHost { get; private set; }
        public int HostPlayerId { get; private set; }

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

        public void Dispose()
        {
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
        private static object[] BuildHostStateArgs(int money)
        {
            return new HostStateMessage(
                0, money, 0x1B06D571, 120, false, 0f, 0f, 0f,
                false, 50, false, string.Empty, string.Empty, true,
                -805f, 175f, 72.5f, 5, 100, string.Empty).Encode();
        }

        public static int Main(string[] args)
        {
            if (args.Length < 3)
            {
                Console.WriteLine("Usage:");
                Console.WriteLine("  GrandCoopV.WireTest suite <host> <port> [password]");
                Console.WriteLine("  GrandCoopV.WireTest standby-host <host> <port> <durationSec> <money> [password]");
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
            if (mode == "standby-host")
            {
                int durationSec = args.Length > 3 ? int.Parse(args[3]) : 300;
                int money = args.Length > 4 ? int.Parse(args[4]) : 600;
                string pass = args.Length > 5 ? args[5] : string.Empty;
                return RunStandbyHost(host, port, durationSec, money, pass);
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

        private static int RunStandbyHost(string hostAddr, int port, int durationSec, int money, string pass)
        {
            Console.WriteLine($"=== STANDBY HOST (duration={durationSec}s, money=${money}) -> {hostAddr}:{port} ===");
            using var host = new RageCoopWirePeer("WireHost", 300201, pass);
            if (!host.Connect(hostAddr, port)) return 2;
            host.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "STANDBY_HOST").Encode());
            Thread.Sleep(600);
            if (host.IsHost != true)
            {
                host.SendCustomEvent(CoopEvents.HostSwap, "CLAIM");
                Thread.Sleep(500);
            }
            Console.WriteLine($"[WireHost] Active as Host={host.IsHost} (id={host.HostPlayerId}), broadcasting money=${money}");
            DateTime t0 = DateTime.UtcNow;
            while ((DateTime.UtcNow - t0).TotalSeconds < durationSec)
            {
                if (host.IsHost == true)
                {
                    host.SendCustomEvent(CoopEvents.HostState, BuildHostStateArgs(money));
                }
                Thread.Sleep(1000);
            }
            return 0;
        }
    }
}
