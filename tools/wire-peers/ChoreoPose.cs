using System;
using System.Diagnostics;
using System.Threading;
using GrandCoopV.Protocol;

namespace GrandCoopV.WireTest
{
    // "pose": a named Partner with a custom Online character holds still next to the real player,
    // standing ("stand") or in a parked car ("car"), so the session can be photographed.
    internal static partial class ChoreoAndReplay
    {
        public static int RunPose(string hostAddr, int port, string name, string mode, float fwdDist, float rightDist,
            float faceOffsetDeg, int durationSec, string pass)
        {
            using var peer = new RageCoopWirePeer(name, 777011, pass);
            if (!peer.Connect(hostAddr, port)) return 2;
            peer.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "POSE_PEER").Encode());
            Thread.Sleep(700);
            if (peer.IsHost == true)
            {
                peer.SendCustomEvent(CoopEvents.HostSwap, "PASS");
                Thread.Sleep(500);
            }

            var wait = Stopwatch.StartNew();
            while (!peer.HasOtherPlayerPos && wait.Elapsed.TotalSeconds < 25.0) Thread.Sleep(100);
            if (!peer.HasOtherPlayerPos)
            {
                Console.WriteLine("[Pose] ERROR: no player position from the server");
                return 3;
            }
            Thread.Sleep(1000);

            Vec3 anchor = peer.LastOtherPlayerPos;
            float anchorHdg = peer.HasOtherPlayerHeading ? peer.LastOtherPlayerHeading : 0f;
            double rad = anchorHdg * Math.PI / 180.0;
            var fwd = new Vec3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
            var right = new Vec3((float)Math.Cos(rad), (float)Math.Sin(rad), 0f);
            Vec3 pos = Offset(anchor, fwd, fwdDist, right, rightDist, 0f);
            float heading = NormalizeHeading(anchorHdg + faceOffsetDeg);
            peer.SendCustomEvent(CoopEvents.CharSave, StreetBossProfile, peer.PedId);
            Console.WriteLine($"[Pose] {name} {mode} at {pos} heading {heading:F0}");

            const int vehId = 777911;
            var sw = Stopwatch.StartNew();
            for (int tick = 0; sw.Elapsed.TotalSeconds < durationSec && peer.Connected; tick++)
            {
                bool full = tick % 10 == 0;
                if (mode == "car")
                {
                    peer.SendVehicleSync(vehId, pos, default, Quat.FromYawDeg(heading), 1 | 2, full, ModelBuffalo2,
                        lockStatus: 1, primaryColor: 27);
                    peer.SendPedSync(pos, heading, full, ModelFreemodeMale, WeaponUnarmed, null, speed: 4, vehId: vehId, seat: -1);
                }
                else
                {
                    peer.SendPedSync(pos, heading, full, ModelFreemodeMale, WeaponUnarmed, null, speed: 0);
                }
                Thread.Sleep(50);
            }
            Console.WriteLine("[Pose] done");
            return 0;
        }
    }
}
