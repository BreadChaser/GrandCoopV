using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using GrandCoopV.Protocol;
using Lidgren.Network;

namespace GrandCoopV.WireTest
{
    internal static partial class ChoreoAndReplay
    {
        private const int ModelFreemodeMale = 1885233650; // mp_m_freemode_01
        private const int ModelBuffalo2 = 736902334;      // buffalo2 (4-seat sports sedan)
        private const int ModelSanchez = 788045382;       // sanchez (dirt bike)

        private const uint WeaponUnarmed = 0xA2719263;
        private const uint WeaponCarbineRifle = 0x83BF0278;
        private const uint CompArFlashlight = 0x7BC4CDDC; // 2076495324

        private const string StreetBossProfile =
            "v=1;en=1;g=0;sp=0;fa=0;mo=21;sm=50;sk=50;hd=12;hc=1;hh=2;ec=1;bd=1;bc=1;eb=1;ebc=1;mk=-1;lp=-1;lpc=0;" +
            "c3d=1;c3t=0;c4d=4;c4t=0;c6d=1;c6t=0;c7d=51;c7t=0;c8d=15;c8t=0;c11d=7;c11t=0;p0d=4;p0t=0;p1d=5;p1t=0";

        public static int RunChoreo(string hostAddr, int port, string role, int durationSec, float zOffset, string pass)
        {
            role = (role ?? "partner").Trim().ToLowerInvariant();
            if (durationSec < 12) durationSec = 76;

            Console.WriteLine($"=== GRAND COOP V CHOREOGRAPHY PEER (role={role}, duration={durationSec}s, zOffset={zOffset:F2}) -> {hostAddr}:{port} ===");
            using var peer = new RageCoopWirePeer("ChoreoPeer", 777001, pass);
            if (!peer.Connect(hostAddr, port)) return 2;

            peer.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "CHOREO_PEER").Encode());
            Thread.Sleep(700);

            if (role == "host" && peer.IsHost != true)
            {
                peer.SendCustomEvent(CoopEvents.HostSwap, "CLAIM");
                Thread.Sleep(500);
            }
            else if (role == "partner" && peer.IsHost == true)
            {
                peer.SendCustomEvent(CoopEvents.HostSwap, "PASS");
                Thread.Sleep(500);
            }

            Console.WriteLine($"[ChoreoPeer] Connected role: IsHost={peer.IsHost} (hostId={peer.HostPlayerId}). Waiting for real player position...");
            var waitSw = Stopwatch.StartNew();
            while (!peer.HasOtherPlayerPos && waitSw.Elapsed.TotalSeconds < 25.0)
            {
                Thread.Sleep(100);
            }

            if (!peer.HasOtherPlayerPos)
            {
                Console.WriteLine("[ChoreoPeer] ERROR: Never received another player's position from server within 25s.");
                return 3;
            }

            // Give heading 1s to arrive if we only got position via PlayerInfoUpdate/HostState first
            var hdgSw = Stopwatch.StartNew();
            while (!peer.HasOtherPlayerHeading && hdgSw.Elapsed.TotalSeconds < 1.5)
            {
                Thread.Sleep(50);
            }

            Vec3 rawAnchor = peer.LastOtherPlayerPos;
            Vec3 anchor = new Vec3(rawAnchor.X, rawAnchor.Y, rawAnchor.Z + zOffset);
            float anchorHdg = peer.HasOtherPlayerHeading ? peer.LastOtherPlayerHeading : 0f;
            double rad = anchorHdg * Math.PI / 180.0;
            Vec3 fwd = new Vec3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
            Vec3 right = new Vec3((float)Math.Cos(rad), (float)Math.Sin(rad), 0f);
            float facePlayerHdg = NormalizeHeading(anchorHdg + 180f);
            float rightHdg = NormalizeHeading(anchorHdg - 90f);

            Console.WriteLine($"ANCHOR_LOCKED pos={anchor} heading={anchorHdg:F1} fwd={fwd} right={right}");

            // Push custom F6 Online character profile so the real client applies Street Boss Freemode look
            peer.SendCustomEvent(CoopEvents.CharSave, StreetBossProfile, peer.PedId);

            var rifleComps = new Dictionary<uint, bool> { { CompArFlashlight, true } };
            int vehIdPrimary = 777901;
            int vehIdOverlap = 777902;
            int vehIdBike = 777903;

            int currentStage = 0;
            bool sentFlashlight = false;
            bool sentCoverEnter = false;
            bool sentCoverExit = false;
            bool sentMelee1 = false;
            bool sentMelee2 = false;
            bool sentDamage = false;
            bool sentRepair = false;
            bool sentBikeSeatOn = false;
            bool sentRadio = false;
            bool sentRoleSpecial = false;
            bool sentBikeSeatOff = false;

            int totalReceivedEvents = 0;
            int tick = 0;
            var sw = Stopwatch.StartNew();

            while (sw.Elapsed.TotalSeconds < durationSec && peer.Connected)
            {
                double t = sw.Elapsed.TotalSeconds;
                bool isFull = (tick % 10) == 0; // Full sync every 0.5s (20 Hz loop)

                // Re-anchor Z only if player moved significantly? Keep fixed stage origin so camera stays framed.
                if (t < 12.0)
                {
                    if (currentStage != 1)
                    {
                        currentStage = 1;
                        Console.WriteLine($"STAGE_START=1 t={t:F1}s FREEMODE_RIFLE_FLASHLIGHT");
                    }

                    Vec3 pedPos = Offset(anchor, fwd, 5.2f, right, 0f, 0f);
                    peer.SendPedSync(pedPos, facePlayerHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: 0);

                    if (!sentFlashlight && t >= 2.0)
                    {
                        sentFlashlight = true;
                        peer.SendCustomEvent(
                            CoopEvents.FlashlightSync,
                            new FlashlightSyncMessage(peer.PedId, true, WeaponCarbineRifle, 0, CompArFlashlight.ToString(CultureInfo.InvariantCulture)).Encode());
                        Console.WriteLine($"[Stage 1] Sent FlashlightSync ON (Carbine + {CompArFlashlight})");
                    }
                }
                else if (t < 24.0)
                {
                    if (currentStage != 2)
                    {
                        currentStage = 2;
                        Console.WriteLine($"STAGE_START=2 t={t:F1}s WALK_SPRINT_COVER_MELEE");
                    }

                    double st = t - 12.0;
                    if (st < 4.5)
                    {
                        // Walk -> Run -> Sprint across view from left (-3m) to right (+3m)
                        float frac = (float)(st / 4.5);
                        float lateral = -3.0f + 6.0f * frac;
                        byte spd = st < 1.5 ? (byte)1 : (st < 3.0 ? (byte)2 : (byte)3);
                        float velMag = spd == 1 ? 1.6f : (spd == 2 ? 3.8f : 6.2f);
                        Vec3 vel = Scale(right, velMag);
                        Vec3 pedPos = Offset(anchor, fwd, 5.8f, right, lateral, 0f);
                        peer.SendPedSync(pedPos, rightHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: spd, velocity: vel);
                    }
                    else if (st < 8.5)
                    {
                        Vec3 pedPos = Offset(anchor, fwd, 5.4f, right, 1.2f, 0f);
                        peer.SendPedSync(pedPos, facePlayerHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: 0);
                        if (!sentCoverEnter)
                        {
                            sentCoverEnter = true;
                            peer.SendCustomEvent(CoopEvents.CoopCmd, "COVER_SYNC", peer.PedId, true, true, false, true, facePlayerHdg);
                            Console.WriteLine("[Stage 2] Sent COVER_SYNC enter (highCover=true, aiming=true)");
                        }
                        else if (!sentCoverExit && st >= 7.5)
                        {
                            sentCoverExit = true;
                            peer.SendCustomEvent(CoopEvents.CoopCmd, "COVER_SYNC", peer.PedId, false, false, false, false, facePlayerHdg);
                            Console.WriteLine("[Stage 2] Sent COVER_SYNC exit");
                        }
                    }
                    else
                    {
                        Vec3 pedPos = Offset(anchor, fwd, 3.8f, right, 0f, 0f);
                        peer.SendPedSync(pedPos, facePlayerHdg, isFull, ModelFreemodeMale, WeaponUnarmed, null, speed: 0);
                        if (!sentMelee1)
                        {
                            sentMelee1 = true;
                            peer.SendCustomEvent(CoopEvents.MeleeSwing, new MeleeSwingMessage(peer.PedId, "short_0_punch", false).Encode());
                            Console.WriteLine("[Stage 2] Sent MeleeSwing light (short_0_punch)");
                        }
                        else if (!sentMelee2 && st >= 10.2)
                        {
                            sentMelee2 = true;
                            peer.SendCustomEvent(CoopEvents.MeleeSwing, new MeleeSwingMessage(peer.PedId, "heavy_0_punch", true).Encode());
                            Console.WriteLine("[Stage 2] Sent MeleeSwing heavy (heavy_0_punch)");
                        }
                    }
                }
                else if (t < 38.0)
                {
                    if (currentStage != 3)
                    {
                        currentStage = 3;
                        Console.WriteLine($"STAGE_START=3 t={t:F1}s BUFFALO2_LIGHTS_AND_ANTIFLY_SNAP");
                    }

                    double st = t - 24.0;
                    // EngineRunning(1) | BrakeLightsOn(4) | HighBeamsOn(8), NO LightsOn(2) -> tests VehicleStabilizer anti-strobe
                    ushort vehFlags = 1 | 4 | 8;
                    Vec3 carPos;
                    Vec3 carVel;
                    if (st < 7.0)
                    {
                        float lateral = -4.5f + (float)(st * 1.15);
                        carPos = Offset(anchor, fwd, 9.0f, right, lateral, 0f);
                        carVel = Scale(right, 3.2f);
                    }
                    else if (st < 9.5)
                    {
                        // Abrupt stop
                        carPos = Offset(anchor, fwd, 9.0f, right, 3.55f, 0f);
                        carVel = default;
                    }
                    else
                    {
                        // Adversarial instant position snap + absurd 28 m/s upward/lateral velocity spike -> tests anti-flying-car clamp
                        carPos = Offset(anchor, fwd, 7.5f, right, 0.0f, 0f);
                        carVel = st < 11.0 ? new Vec3(right.X * 22f, right.Y * 22f, 16f) : default;
                    }

                    Quat carQuat = Quat.FromYawDeg(rightHdg);
                    peer.SendVehicleSync(vehIdPrimary, carPos, carVel, carQuat, vehFlags, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 27);
                    peer.SendPedSync(carPos, rightHdg, isFull, ModelFreemodeMale, WeaponUnarmed, null, speed: 4, vehId: vehIdPrimary, seat: -1, velocity: carVel);
                }
                else if (t < 52.0)
                {
                    if (currentStage != 4)
                    {
                        currentStage = 4;
                        Console.WriteLine($"STAGE_START=4 t={t:F1}s ADVERSARIAL_OVERLAP_AND_DAMAGE_REPAIR");
                    }

                    double st = t - 38.0;
                    Vec3 primaryPos = Offset(anchor, fwd, 8.2f, right, 0f, 0f);
                    Quat primaryQuat = Quat.FromYawDeg(rightHdg);
                    ushort vehFlags = 1 | 2 | 4; // Engine + Lights + Brake

                    peer.SendVehicleSync(vehIdPrimary, primaryPos, default, primaryQuat, vehFlags, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 27);
                    peer.SendPedSync(primaryPos, rightHdg, isFull, ModelFreemodeMale, WeaponUnarmed, null, speed: 4, vehId: vehIdPrimary, seat: -1);

                    // Overlapping second vehicle jittering right into the primary car to stress-test physics fighting
                    float jitter = (float)Math.Sin(st * 14.0) * 0.45f;
                    Vec3 overlapPos = Offset(anchor, fwd, 8.2f + jitter * 0.6f, right, 0.65f + jitter, 0f);
                    Vec3 overlapVel = Scale(right, (float)Math.Cos(st * 14.0) * 8.0f);
                    Quat overlapQuat = Quat.FromYawDeg(NormalizeHeading(rightHdg + 15f));
                    peer.SendVehicleSync(vehIdOverlap, overlapPos, overlapVel, overlapQuat, vehFlags, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 64);

                    if (!sentDamage && st >= 2.0)
                    {
                        sentDamage = true;
                        peer.SendCustomEvent(CoopEvents.VehDamage, new VehDamageMessage(vehIdPrimary, 0x15, 0x0F, 0x03, 380f, 450f, 11f, 620f).Encode());
                        Console.WriteLine("[Stage 4] Sent VehDamage SMASH (doors=0x15, windows=0x0F, tyres=0x03, body=380)");
                    }
                    else if (!sentRepair && st >= 8.0)
                    {
                        sentRepair = true;
                        peer.SendCustomEvent(CoopEvents.VehDamage, new VehDamageMessage(vehIdPrimary, 0, 0, 0, 1000f, 1000f, 0f, 0f).Encode());
                        Console.WriteLine("[Stage 4] Sent VehDamage REPAIR (body=1000, engine=1000)");
                    }
                }
                else if (t < 64.0)
                {
                    if (currentStage != 5)
                    {
                        currentStage = 5;
                        Console.WriteLine($"STAGE_START=5 t={t:F1}s SANCHEZ_BIKE_RADIO_WINGMAN");
                    }

                    double st = t - 52.0;
                    float lateral = -3.2f + (float)(st * 0.65);
                    Vec3 bikePos = Offset(anchor, fwd, 7.2f, right, lateral, 0f);
                    Vec3 bikeVel = Scale(right, 2.2f);
                    Quat bikeQuat = Quat.FromYawDeg(rightHdg);

                    peer.SendVehicleSync(vehIdBike, bikePos, bikeVel, bikeQuat, 1 | 2, isFull, ModelSanchez, lockStatus: 1, primaryColor: 88);
                    peer.SendPedSync(bikePos, rightHdg, isFull, ModelFreemodeMale, WeaponUnarmed, null, speed: 4, vehId: vehIdBike, seat: -1, velocity: bikeVel);

                    if (!sentBikeSeatOn && st >= 1.0)
                    {
                        sentBikeSeatOn = true;
                        peer.SendCustomEvent(CoopEvents.CoopCmd, "BIKE_SEAT_SYNC", peer.PedId, vehIdBike, -1, true);
                        Console.WriteLine("[Stage 5] Sent BIKE_SEAT_SYNC ON (Sanchez driver)");
                    }
                    if (!sentRadio && st >= 2.0)
                    {
                        sentRadio = true;
                        peer.SendCustomEvent(CoopEvents.CoopCmd, "RADIO_SYNC", peer.PedId, vehIdBike, ModelSanchez, bikePos.X, bikePos.Y, bikePos.Z, "RADIO_04_PUNK");
                        Console.WriteLine("[Stage 5] Sent RADIO_SYNC (RADIO_04_PUNK)");
                    }
                    if (!sentRoleSpecial && st >= 4.0)
                    {
                        sentRoleSpecial = true;
                        if (role == "partner")
                        {
                            peer.SendCustomEvent(CoopEvents.CoopCmd, "SPAWN_WINGMAN_RIDE", 0, peer.PedId);
                            Console.WriteLine("[Stage 5] Sent SPAWN_WINGMAN_RIDE request to real Host");
                        }
                        else
                        {
                            Vec3 obj = Offset(anchor, fwd, 45f, right, 0f, 0f);
                            peer.SendCustomEvent(
                                CoopEvents.HostState,
                                new HostStateMessage(
                                    0, 25000, unchecked((int)WeaponCarbineRifle), 240,
                                    true, obj.X, obj.Y, obj.Z,
                                    true, 50, false, string.Empty, string.Empty,
                                    true, bikePos.X, bikePos.Y, bikePos.Z,
                                    5, 85, "CHOREO OBJECTIVE").Encode());
                            peer.SendCustomEvent(
                                CoopEvents.DialogueStart,
                                new DialogueStartMessage("CHOREO", "CHOREO_ROOT", "CHOREO_LINE", "Choreo Host: Stick with me, partner.").Encode());
                            Console.WriteLine("[Stage 5] Sent HostState (inMission=true) + DialogueStart");
                        }
                    }
                }
                else
                {
                    if (currentStage != 6)
                    {
                        currentStage = 6;
                        Console.WriteLine($"STAGE_START=6 t={t:F1}s DISMOUNT_SETTLE_AND_SUMMARY");
                    }

                    if (!sentBikeSeatOff)
                    {
                        sentBikeSeatOff = true;
                        peer.SendCustomEvent(CoopEvents.CoopCmd, "BIKE_SEAT_SYNC", peer.PedId, vehIdBike, -1, false);
                    }

                    Vec3 pedPos = Offset(anchor, fwd, 5.2f, right, 0f, 0f);
                    peer.SendPedSync(pedPos, facePlayerHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: 0);
                }

                var evs = peer.DrainCustomEvents();
                if (evs.Count > 0)
                {
                    totalReceivedEvents += evs.Count;
                    foreach (var ev in evs)
                    {
                        if (ev.Hash == CoopEvents.CoopCmd && ev.Args.Length > 0)
                        {
                            Console.WriteLine($"[ChoreoPeer<-Server] CoopCmd: {ev.Args[0]} (args={ev.Args.Length})");
                        }
                        else if (ev.Hash == CoopEvents.CharSync)
                        {
                            Console.WriteLine($"[ChoreoPeer<-Server] CharSync received (args={ev.Args.Length})");
                        }
                        else if (ev.Hash == CoopEvents.Role)
                        {
                            Console.WriteLine($"[ChoreoPeer<-Server] Role update: IsHost={peer.IsHost}");
                        }
                    }
                }

                tick++;
                Thread.Sleep(50);
            }

            Console.WriteLine($"=== CHOREOGRAPHY COMPLETE: ticks={tick}, rxPedSyncs={peer.ReceivedPedSyncs}, rxVehSyncs={peer.ReceivedVehSyncs}, rxCustomEvents={totalReceivedEvents} ===");
            return 0;
        }

        public static int RunPhysicsFight(string hostAddr, int port, float zOffset, string pass)
        {
            const int durationSec = 42;
            Console.WriteLine($"=== GRAND COOP V PHYSICS-FIGHT HARNESS (duration={durationSec}s, zOffset={zOffset:F2}) -> {hostAddr}:{port} ===");
            using var peer = new RageCoopWirePeer("PhysicsPeer", 777004, pass);
            if (!peer.Connect(hostAddr, port)) return 2;

            peer.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "PHYSICS_PEER").Encode());
            Thread.Sleep(700);
            if (peer.IsHost == true)
            {
                peer.SendCustomEvent(CoopEvents.HostSwap, "PASS");
                Thread.Sleep(400);
            }

            var waitSw = Stopwatch.StartNew();
            while (!peer.HasOtherPlayerPos && waitSw.Elapsed.TotalSeconds < 25.0) Thread.Sleep(100);
            if (!peer.HasOtherPlayerPos)
            {
                Console.WriteLine("[PhysicsPeer] ERROR: Never received real player position.");
                return 3;
            }
            var hdgSw = Stopwatch.StartNew();
            while (!peer.HasOtherPlayerHeading && hdgSw.Elapsed.TotalSeconds < 1.5) Thread.Sleep(50);

            Vec3 rawAnchor = peer.LastOtherPlayerPos;
            Vec3 anchor = new Vec3(rawAnchor.X, rawAnchor.Y, rawAnchor.Z + zOffset);
            float anchorHdg = peer.HasOtherPlayerHeading ? peer.LastOtherPlayerHeading : 0f;
            double rad = anchorHdg * Math.PI / 180.0;
            Vec3 fwd = new Vec3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
            Vec3 right = new Vec3((float)Math.Cos(rad), (float)Math.Sin(rad), 0f);
            float facePlayerHdg = NormalizeHeading(anchorHdg + 180f);
            float rightHdg = NormalizeHeading(anchorHdg - 90f);

            Console.WriteLine($"ANCHOR_LOCKED pos={anchor} raw={rawAnchor} heading={anchorHdg:F1} otherVehId={peer.LastOtherVehicleId}");
            peer.SendCustomEvent(CoopEvents.CharSave, StreetBossProfile, peer.PedId);

            int vehA = 777911;
            int vehB = 777912;
            int stage = 0;
            bool sentBogusHostDmg = false;
            var rifleComps = new Dictionary<uint, bool> { { CompArFlashlight, true } };
            int tick = 0;
            var sw = Stopwatch.StartNew();

            while (sw.Elapsed.TotalSeconds < durationSec && peer.Connected)
            {
                double t = sw.Elapsed.TotalSeconds;
                bool isFull = (tick % 10) == 0;

                if (t < 10.0)
                {
                    // Stage A: Clip straight into local player's parked car + send bogus VehDamage against local car!
                    if (stage != 1)
                    {
                        stage = 1;
                        Console.WriteLine($"STAGE_START=A t={t:F1}s LOCAL_CAR_CLIP_AND_BOGUS_DAMAGE (otherVehId={peer.LastOtherVehicleId})");
                    }

                    double st = t;
                    float lateral = -3.8f + (float)Math.Min(st * 1.1, 2.2);
                    Vec3 carPos = Offset(anchor, fwd, 4.6f, right, lateral, 0f);
                    Vec3 carVel = st < 4.0 ? Scale(right, 11.0f) : default;
                    Quat q = Quat.FromYawDeg(rightHdg);
                    peer.SendVehicleSync(vehA, carPos, carVel, q, 1 | 2 | 4, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 27);
                    peer.SendPedSync(carPos, rightHdg, isFull, ModelFreemodeMale, WeaponUnarmed, null, speed: 4, vehId: vehA, seat: -1, velocity: carVel);

                    if (!sentBogusHostDmg && st >= 2.5 && peer.LastOtherVehicleId != 0)
                    {
                        sentBogusHostDmg = true;
                        peer.SendCustomEvent(
                            CoopEvents.VehDamage,
                            new VehDamageMessage(peer.LastOtherVehicleId, 0x3F, 0xFF, 0x0F, 120f, 150f, 14f, 880f).Encode());
                        Console.WriteLine($"[Stage A] Sent adversarial VehDamage SMASH targeting Host's own vehicle syncId={peer.LastOtherVehicleId}");
                    }
                }
                else if (t < 20.0)
                {
                    // Stage B: Adversarial vertical physics launch spike (vel.Z = +18 m/s while car stays on road)
                    if (stage != 2)
                    {
                        stage = 2;
                        Console.WriteLine($"STAGE_START=B t={t:F1}s VERTICAL_PHYSICS_LAUNCH");
                    }

                    double st = t - 10.0;
                    Vec3 carPos = Offset(anchor, fwd, 8.2f, right, 0f, 0f);
                    Vec3 carVel = (st >= 2.0 && st < 5.0)
                        ? new Vec3(right.X * 6f, right.Y * 6f, 18.0f)
                        : default;
                    Quat q = Quat.FromYawDeg(rightHdg);
                    peer.SendVehicleSync(vehA, carPos, carVel, q, 1 | 4 | 8, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 27);
                    peer.SendPedSync(carPos, rightHdg, isFull, ModelFreemodeMale, WeaponUnarmed, null, speed: 4, vehId: vehA, seat: -1, velocity: carVel);
                }
                else if (t < 32.0)
                {
                    // Stage C: Two remote synced cars overlapping 0.35m apart with opposing +-10 m/s jitter!
                    if (stage != 3)
                    {
                        stage = 3;
                        Console.WriteLine($"STAGE_START=C t={t:F1}s TWO_REMOTE_CARS_OVERLAP_FIGHT");
                    }

                    double st = t - 20.0;
                    float j = (float)Math.Sin(st * 12.0) * 0.35f;
                    Vec3 posA = Offset(anchor, fwd, 8.0f, right, -0.25f + j, 0f);
                    Vec3 posB = Offset(anchor, fwd, 8.0f + j * 0.5f, right, 0.25f - j, 0f);
                    Vec3 velA = Scale(right, (float)Math.Cos(st * 12.0) * 9.5f);
                    Vec3 velB = Scale(right, -(float)Math.Cos(st * 12.0) * 9.5f);
                    Quat qA = Quat.FromYawDeg(rightHdg);
                    Quat qB = Quat.FromYawDeg(NormalizeHeading(rightHdg + 12f));

                    peer.SendVehicleSync(vehA, posA, velA, qA, 1 | 2, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 27);
                    peer.SendVehicleSync(vehB, posB, velB, qB, 1 | 2, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 64);
                    peer.SendPedSync(posA, rightHdg, isFull, ModelFreemodeMale, WeaponUnarmed, null, speed: 4, vehId: vehA, seat: -1, velocity: velA);
                }
                else
                {
                    // Stage D: Smooth high-speed pass + clean dismount
                    if (stage != 4)
                    {
                        stage = 4;
                        Console.WriteLine($"STAGE_START=D t={t:F1}s CLEAN_PASS_AND_DISMOUNT");
                    }

                    double st = t - 32.0;
                    if (st < 5.0)
                    {
                        float lateral = -4.0f + (float)(st * 1.8);
                        Vec3 posA = Offset(anchor, fwd, 8.5f, right, lateral, 0f);
                        Vec3 velA = Scale(right, 6.0f);
                        Quat qA = Quat.FromYawDeg(rightHdg);
                        peer.SendVehicleSync(vehA, posA, velA, qA, 1 | 4 | 8, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 27);
                        peer.SendPedSync(posA, rightHdg, isFull, ModelFreemodeMale, WeaponUnarmed, null, speed: 4, vehId: vehA, seat: -1, velocity: velA);
                    }
                    else
                    {
                        Vec3 pedPos = Offset(anchor, fwd, 5.2f, right, 0f, 0f);
                        peer.SendPedSync(pedPos, facePlayerHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: 0);
                    }
                }

                peer.DrainCustomEvents();
                tick++;
                Thread.Sleep(50);
            }

            Console.WriteLine($"=== PHYSICS-FIGHT COMPLETE: ticks={tick}, rxPed={peer.ReceivedPedSyncs}, rxVeh={peer.ReceivedVehSyncs}, otherVehId={peer.LastOtherVehicleId} ===");
            return 0;
        }

        public static int RunAnimStress(string hostAddr, int port, float zOffset, string pass)
        {
            const int durationSec = 40;
            const ushort FlagAiming = 0x0001;
            const ushort FlagInCover = 0x0400;
            const ushort FlagInLowCover = 0x0800;
            const ushort FlagCoverFacingLeft = 0x1000;

            Console.WriteLine($"=== GRAND COOP V ANIM-STRESS HARNESS (duration={durationSec}s, zOffset={zOffset:F2}) -> {hostAddr}:{port} ===");
            using var peer = new RageCoopWirePeer("AnimPeer", 777005, pass);
            if (!peer.Connect(hostAddr, port)) return 2;

            peer.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "ANIM_PEER").Encode());
            Thread.Sleep(700);
            if (peer.IsHost == true)
            {
                peer.SendCustomEvent(CoopEvents.HostSwap, "PASS");
                Thread.Sleep(400);
            }

            var waitSw = Stopwatch.StartNew();
            while (!peer.HasOtherPlayerPos && waitSw.Elapsed.TotalSeconds < 25.0) Thread.Sleep(100);
            if (!peer.HasOtherPlayerPos)
            {
                Console.WriteLine("[AnimPeer] ERROR: Never received real player position.");
                return 3;
            }
            var hdgSw = Stopwatch.StartNew();
            while (!peer.HasOtherPlayerHeading && hdgSw.Elapsed.TotalSeconds < 1.5) Thread.Sleep(50);

            Vec3 rawAnchor = peer.LastOtherPlayerPos;
            Vec3 anchor = new Vec3(rawAnchor.X, rawAnchor.Y, rawAnchor.Z + zOffset);
            float anchorHdg = peer.HasOtherPlayerHeading ? peer.LastOtherPlayerHeading : 0f;
            double rad = anchorHdg * Math.PI / 180.0;
            Vec3 fwd = new Vec3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
            Vec3 right = new Vec3((float)Math.Cos(rad), (float)Math.Sin(rad), 0f);
            float facePlayerHdg = NormalizeHeading(anchorHdg + 180f);
            float rightHdg = NormalizeHeading(anchorHdg - 90f);
            float leftHdg = NormalizeHeading(anchorHdg + 90f);

            Console.WriteLine($"ANCHOR_LOCKED pos={anchor} heading={anchorHdg:F1}");
            peer.SendCustomEvent(CoopEvents.CharSave, StreetBossProfile, peer.PedId);

            var rifleComps = new Dictionary<uint, bool> { { CompArFlashlight, true } };
            int stage = 0;
            bool sentHighCover = false;
            bool sentLowCover = false;
            bool sentExitCover = false;
            bool sentPunch1 = false;
            bool sentPunch2 = false;
            bool sentKick = false;
            int tick = 0;
            var sw = Stopwatch.StartNew();

            while (sw.Elapsed.TotalSeconds < durationSec && peer.Connected)
            {
                double t = sw.Elapsed.TotalSeconds;
                bool isFull = (tick % 10) == 0;

                if (t < 8.0)
                {
                    if (stage != 1) { stage = 1; Console.WriteLine($"STAGE_START=1 t={t:F1}s WALK_WITH_LAG_JITTER"); }
                    float lateral = -3.2f + (float)(t * 0.85);
                    // Inject periodic 1.0m lag jump to expose RAGECOOP's 5*dist^2 quadratic ice-skate
                    float lagJump = ((int)(t * 1.5) % 2 == 1) ? 0.9f : 0f;
                    Vec3 pos = Offset(anchor, fwd, 5.4f, right, lateral + lagJump, 0f);
                    Vec3 vel = Scale(right, 1.6f);
                    peer.SendPedSync(pos, rightHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: 1, velocity: vel);
                }
                else if (t < 16.0)
                {
                    if (stage != 2) { stage = 2; Console.WriteLine($"STAGE_START=2 t={t:F1}s RUN_AND_SPRINT_GAIT"); }
                    double st = t - 8.0;
                    if (st < 4.0)
                    {
                        float lateral = -4.2f + (float)(st * 2.1);
                        Vec3 pos = Offset(anchor, fwd, 5.8f, right, lateral, 0f);
                        Vec3 vel = Scale(right, 3.8f);
                        peer.SendPedSync(pos, rightHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: 2, velocity: vel);
                    }
                    else
                    {
                        float lateral = 4.2f - (float)((st - 4.0) * 2.2);
                        Vec3 pos = Offset(anchor, fwd, 5.8f, right, lateral, 0f);
                        Vec3 vel = Scale(right, -6.4f);
                        peer.SendPedSync(pos, leftHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: 3, velocity: vel);
                    }
                }
                else if (t < 24.0)
                {
                    if (stage != 3) { stage = 3; Console.WriteLine($"STAGE_START=3 t={t:F1}s AIM_AND_STRAFE"); }
                    double st = t - 16.0;
                    bool strafing = st >= 4.0;
                    float lateral = strafing ? (-1.5f + (float)((st - 4.0) * 0.9)) : 0f;
                    Vec3 pos = Offset(anchor, fwd, 5.0f, right, lateral, 0f);
                    Vec3 vel = strafing ? Scale(right, 1.6f) : default;
                    Vec3 aimTarget = Offset(anchor, fwd, 18.0f, right, 4.0f, 1.5f);
                    peer.SendPedSync(pos, anchorHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: (byte)(strafing ? 1 : 0), velocity: vel, extraFlags: FlagAiming, aimCoords: aimTarget);
                }
                else if (t < 32.0)
                {
                    if (stage != 4) { stage = 4; Console.WriteLine($"STAGE_START=4 t={t:F1}s COVER_HIGH_AND_LOW"); }
                    double st = t - 24.0;
                    Vec3 pos = Offset(anchor, fwd, 4.8f, right, 0f, 0f);
                    if (st < 4.0)
                    {
                        if (!sentHighCover)
                        {
                            sentHighCover = true;
                            peer.SendCustomEvent(CoopEvents.CoopCmd, "COVER_SYNC", peer.PedId, true, true, false, false, facePlayerHdg);
                            Console.WriteLine("[Stage 4] Sent HIGH COVER right (aiming=false)");
                        }
                        peer.SendPedSync(pos, facePlayerHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: 0, extraFlags: FlagInCover);
                    }
                    else if (st < 7.2)
                    {
                        if (!sentLowCover)
                        {
                            sentLowCover = true;
                            peer.SendCustomEvent(CoopEvents.CoopCmd, "COVER_SYNC", peer.PedId, true, false, true, false, facePlayerHdg);
                            Console.WriteLine("[Stage 4] Sent LOW COVER left (aiming=false)");
                        }
                        peer.SendPedSync(pos, facePlayerHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: 0, extraFlags: (ushort)(FlagInCover | FlagInLowCover | FlagCoverFacingLeft));
                    }
                    else
                    {
                        if (!sentExitCover)
                        {
                            sentExitCover = true;
                            peer.SendCustomEvent(CoopEvents.CoopCmd, "COVER_SYNC", peer.PedId, false, false, false, false, facePlayerHdg);
                            Console.WriteLine("[Stage 4] Sent COVER EXIT");
                        }
                        peer.SendPedSync(pos, facePlayerHdg, isFull, ModelFreemodeMale, WeaponCarbineRifle, rifleComps, speed: 0);
                    }
                }
                else
                {
                    if (stage != 5) { stage = 5; Console.WriteLine($"STAGE_START=5 t={t:F1}s MELEE_COMBO_AND_IDLE"); }
                    double st = t - 32.0;
                    Vec3 pos = Offset(anchor, fwd, 4.2f, right, 0f, 0f);
                    peer.SendPedSync(pos, facePlayerHdg, isFull, ModelFreemodeMale, WeaponUnarmed, null, speed: 0);
                    if (!sentPunch1 && st >= 0.8)
                    {
                        sentPunch1 = true;
                        peer.SendCustomEvent(CoopEvents.MeleeSwing, new MeleeSwingMessage(peer.PedId, "short_0_punch", false).Encode());
                    }
                    else if (!sentPunch2 && st >= 2.2)
                    {
                        sentPunch2 = true;
                        peer.SendCustomEvent(CoopEvents.MeleeSwing, new MeleeSwingMessage(peer.PedId, "heavy_punch_a", true).Encode());
                    }
                    else if (!sentKick && st >= 3.8)
                    {
                        sentKick = true;
                        peer.SendCustomEvent(CoopEvents.MeleeSwing, new MeleeSwingMessage(peer.PedId, "kick_close_a", true).Encode());
                    }
                }

                peer.DrainCustomEvents();
                tick++;
                Thread.Sleep(50);
            }

            Console.WriteLine($"=== ANIM-STRESS COMPLETE: ticks={tick}, rxPed={peer.ReceivedPedSyncs}, rxVeh={peer.ReceivedVehSyncs} ===");
            return 0;
        }

        public static int RunCoopBugsStress(string hostAddr, int port, float zOffset, string pass)
        {
            const int durationSec = 36;
            const uint WeaponPistol = 0x1B06D571;
            const ushort FlagAiming = 0x0001;

            Console.WriteLine($"=== GRAND COOP V COOP-BUGS HARNESS (duration={durationSec}s, zOffset={zOffset:F2}) -> {hostAddr}:{port} ===");
            using var peer = new RageCoopWirePeer("BugPeer", 777006, pass);
            if (!peer.Connect(hostAddr, port)) return 2;

            peer.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "BUG_PEER").Encode());
            Thread.Sleep(700);
            if (peer.IsHost == true)
            {
                peer.SendCustomEvent(CoopEvents.HostSwap, "PASS");
                Thread.Sleep(400);
            }

            var waitSw = Stopwatch.StartNew();
            while (!peer.HasOtherPlayerPos && waitSw.Elapsed.TotalSeconds < 25.0) Thread.Sleep(100);
            if (!peer.HasOtherPlayerPos)
            {
                Console.WriteLine("[BugPeer] ERROR: Never received real player position.");
                return 3;
            }
            var hdgSw = Stopwatch.StartNew();
            while (!peer.HasOtherPlayerHeading && hdgSw.Elapsed.TotalSeconds < 1.5) Thread.Sleep(50);

            Vec3 rawAnchor = peer.LastOtherPlayerPos;
            Vec3 anchor = new Vec3(rawAnchor.X, rawAnchor.Y, rawAnchor.Z + zOffset);
            float anchorHdg = peer.HasOtherPlayerHeading ? peer.LastOtherPlayerHeading : 0f;
            double rad = anchorHdg * Math.PI / 180.0;
            Vec3 fwd = new Vec3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
            Vec3 right = new Vec3((float)Math.Cos(rad), (float)Math.Sin(rad), 0f);
            float facePlayerHdg = NormalizeHeading(anchorHdg + 180f);
            float rightHdg = NormalizeHeading(anchorHdg - 90f);
            float leftHdg = NormalizeHeading(anchorHdg + 90f);

            Console.WriteLine($"ANCHOR_LOCKED pos={anchor} raw={rawAnchor} heading={anchorHdg:F1} initHostHp={peer.LastHostHpPct}");
            peer.SendCustomEvent(CoopEvents.CharSave, StreetBossProfile, peer.PedId);

            int vehId = 777921;
            int stage = 0;
            bool loggedBeforePvp = false;
            int bulletsSent = 0;
            bool loggedAfterBullets = false;
            bool sentPunch1 = false;
            bool sentPunch2 = false;
            bool loggedAfterMelee = false;
            int tick = 0;
            var sw = Stopwatch.StartNew();

            while (sw.Elapsed.TotalSeconds < durationSec && peer.Connected)
            {
                double t = sw.Elapsed.TotalSeconds;
                bool isFull = (tick % 10) == 0;

                if (t < 8.0)
                {
                    if (stage != 1) { stage = 1; Console.WriteLine($"STAGE_START=1 t={t:F1}s CAR_ENTER_AND_STEER"); }
                    Vec3 carPos = Offset(anchor, fwd, 7.2f, right, 0f, 0f);
                    Quat q = Quat.FromYawDeg(rightHdg);
                    float steer = t < 2.5 ? 0f : (float)Math.Sin((t - 2.5) * 2.2) * 30f;
                    peer.SendVehicleSync(vehId, carPos, default, q, 1 | 2, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 27, steeringDeg: steer);

                    if (t < 2.5)
                    {
                        Vec3 doorPos = Offset(carPos, fwd, -1.8f, right, 0f, 0f);
                        peer.SendPedSync(doorPos, anchorHdg, isFull, ModelFreemodeMale, WeaponPistol, null, speed: 5, vehId: vehId, seat: -1);
                    }
                    else
                    {
                        peer.SendPedSync(carPos, rightHdg, isFull, ModelFreemodeMale, WeaponPistol, null, speed: 4, vehId: vehId, seat: -1);
                    }
                }
                else if (t < 18.0)
                {
                    if (stage != 2) { stage = 2; Console.WriteLine($"STAGE_START=2 t={t:F1}s CAR_DRIVEBY_AIM_ZERO_AND_CLEAR"); }
                    double st = t - 8.0;
                    Vec3 carPos = Offset(anchor, fwd, 7.2f, right, 0f, 0f);
                    Quat q = Quat.FromYawDeg(rightHdg);
                    peer.SendVehicleSync(vehId, carPos, default, q, 1 | 2, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 27, steeringDeg: 18f);

                    if (st < 3.0)
                    {
                        Vec3 aimAtHost = new Vec3(rawAnchor.X, rawAnchor.Y, rawAnchor.Z + 0.35f);
                        peer.SendPedSync(carPos, rightHdg, isFull, ModelFreemodeMale, WeaponPistol, null, speed: 4, vehId: vehId, seat: -1, extraFlags: FlagAiming, aimCoords: aimAtHost);
                    }
                    else if (st < 5.5)
                    {
                        peer.SendPedSync(carPos, rightHdg, isFull, ModelFreemodeMale, WeaponPistol, null, speed: 4, vehId: vehId, seat: -1);
                    }
                    else if (st < 8.0)
                    {
                        // Adversarial zero AimCoords while IsAiming=true (tests spine-twist guard!)
                        peer.SendPedSync(carPos, rightHdg, isFull, ModelFreemodeMale, WeaponPistol, null, speed: 4, vehId: vehId, seat: -1, extraFlags: FlagAiming, aimCoords: default);
                    }
                    else
                    {
                        peer.SendPedSync(carPos, rightHdg, isFull, ModelFreemodeMale, WeaponPistol, null, speed: 4, vehId: vehId, seat: -1);
                    }
                }
                else if (t < 24.0)
                {
                    if (stage != 3) { stage = 3; Console.WriteLine($"STAGE_START=3 t={t:F1}s CAR_EXIT_AND_DOOR_STATE"); }
                    double st = t - 18.0;
                    Vec3 carPos = Offset(anchor, fwd, 7.2f, right, 0f, 0f);
                    Quat q = Quat.FromYawDeg(rightHdg);
                    peer.SendVehicleSync(vehId, carPos, default, q, 1 | 2, isFull, ModelBuffalo2, lockStatus: 1, primaryColor: 27);

                    if (st < 2.2)
                    {
                        peer.SendPedSync(carPos, rightHdg, isFull, ModelFreemodeMale, WeaponPistol, null, speed: 6, vehId: vehId, seat: -1);
                    }
                    else
                    {
                        Vec3 standPos = Offset(carPos, fwd, -2.0f, right, 0f, 0f);
                        peer.SendPedSync(standPos, facePlayerHdg, isFull, ModelFreemodeMale, WeaponPistol, null, speed: 0);
                    }
                }
                else
                {
                    if (stage != 4) { stage = 4; Console.WriteLine($"STAGE_START=4 t={t:F1}s BUDDY_SHOOT_AND_PUNCH_HOST"); }
                    double st = t - 24.0;
                    if (!loggedBeforePvp)
                    {
                        loggedBeforePvp = true;
                        Console.WriteLine($"HOST_HP_BEFORE_PVP={peer.LastHostHpPct}");
                    }

                    if (st < 6.0)
                    {
                        // Stand on open side 2.8m from Trevor aiming & shooting Pistol straight into Trevor's torso
                        Vec3 shooterPos = Offset(rawAnchor, fwd, 0.2f, right, 2.6f, 0f);
                        Vec3 chestTarget = new Vec3(rawAnchor.X, rawAnchor.Y, rawAnchor.Z + 0.25f);
                        peer.SendPedSync(shooterPos, leftHdg, isFull, ModelFreemodeMale, WeaponPistol, null, speed: 0, extraFlags: FlagAiming, aimCoords: chestTarget);

                        if ((bulletsSent == 0 && st >= 1.5) || (bulletsSent == 1 && st >= 3.0) || (bulletsSent == 2 && st >= 4.5))
                        {
                            bulletsSent++;
                            Vec3 muzzle = new Vec3(shooterPos.X, shooterPos.Y, shooterPos.Z + 0.55f);
                            peer.SendBulletShot(WeaponPistol, muzzle, chestTarget);
                            Console.WriteLine($"[Stage 4] Fired BulletShot #{bulletsSent} from {muzzle} -> {chestTarget} (hostHp={peer.LastHostHpPct})");
                        }
                    }
                    else
                    {
                        if (!loggedAfterBullets)
                        {
                            loggedAfterBullets = true;
                            Console.WriteLine($"HOST_HP_AFTER_BULLETS={peer.LastHostHpPct}");
                        }
                        // Step right next to Trevor (1.0m on his right on the porch, facing him) and throw punches!
                        Vec3 meleePos = Offset(rawAnchor, fwd, 0.0f, right, 1.0f, 0f);
                        peer.SendPedSync(meleePos, leftHdg, isFull, ModelFreemodeMale, WeaponUnarmed, null, speed: 0);

                        if (!sentPunch1 && st >= 7.2)
                        {
                            sentPunch1 = true;
                            peer.SendCustomEvent(CoopEvents.MeleeSwing, new MeleeSwingMessage(peer.PedId, "short_0_punch", false).Encode());
                            Console.WriteLine($"[Stage 4] Sent close-range MeleeSwing light (hostHp={peer.LastHostHpPct})");
                        }
                        else if (!sentPunch2 && st >= 8.8)
                        {
                            sentPunch2 = true;
                            peer.SendCustomEvent(CoopEvents.MeleeSwing, new MeleeSwingMessage(peer.PedId, "heavy_punch_a", true).Encode());
                            Console.WriteLine($"[Stage 4] Sent close-range MeleeSwing heavy (hostHp={peer.LastHostHpPct})");
                        }
                        else if (!loggedAfterMelee && st >= 11.2)
                        {
                            loggedAfterMelee = true;
                            Console.WriteLine($"HOST_HP_AFTER_MELEE={peer.LastHostHpPct}");
                        }
                    }
                }

                peer.DrainCustomEvents();
                tick++;
                Thread.Sleep(50);
            }

            Console.WriteLine($"=== COOP-BUGS COMPLETE: ticks={tick}, finalHostHp={peer.LastHostHpPct} ===");
            return 0;
        }

        public static int RunRecord(string hostAddr, int port, string tapePath, int durationSec, string pass)
        {
            if (durationSec < 5) durationSec = 120;
            Console.WriteLine($"=== GRAND COOP V WIRE RECORD ({durationSec}s -> {tapePath}) from {hostAddr}:{port} ===");

            string dir = Path.GetDirectoryName(Path.GetFullPath(tapePath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using var writer = new StreamWriter(tapePath, append: false);
            var writeLock = new object();
            var sw = Stopwatch.StartNew();
            int count = 0;

            using var peer = new RageCoopWirePeer("WireRecorder", 777002, pass);
            peer.OnRawDataPacket = (pt, payload) =>
            {
                if (pt != 16 && pt != 17 && pt != 23 && pt != 24) return;
                long ms = sw.ElapsedMilliseconds;
                string line = JsonSerializer.Serialize(new RecordedPacket
                {
                    t = ms,
                    pt = pt,
                    b64 = Convert.ToBase64String(payload)
                });
                lock (writeLock)
                {
                    writer.WriteLine(line);
                    count++;
                }
            };

            if (!peer.Connect(hostAddr, port)) return 2;
            peer.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "WIRE_RECORDER").Encode());
            Thread.Sleep(500);
            if (peer.IsHost == true)
            {
                peer.SendCustomEvent(CoopEvents.HostSwap, "PASS");
            }

            Console.WriteLine($"[WireRecorder] Recording live traffic for {durationSec}s...");
            while (sw.Elapsed.TotalSeconds < durationSec && peer.Connected)
            {
                Thread.Sleep(250);
            }

            lock (writeLock) { writer.Flush(); }
            Console.WriteLine($"=== RECORD COMPLETE: packets={count}, rxPed={peer.ReceivedPedSyncs}, rxVeh={peer.ReceivedVehSyncs}, path={tapePath} ===");
            return 0;
        }

        public static int RunReplay(string hostAddr, int port, string tapePath, string pass)
        {
            if (!File.Exists(tapePath))
            {
                Console.WriteLine($"[WireReplay] ERROR: Tape not found: {tapePath}");
                return 1;
            }

            var packets = new List<RecordedPacket>();
            foreach (string rawLine in File.ReadLines(tapePath))
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;
                var pkt = JsonSerializer.Deserialize<RecordedPacket>(rawLine);
                if (pkt != null && !string.IsNullOrEmpty(pkt.b64)) packets.Add(pkt);
            }

            if (packets.Count == 0)
            {
                Console.WriteLine("[WireReplay] ERROR: Tape is empty.");
                return 1;
            }

            Console.WriteLine($"=== GRAND COOP V WIRE REPLAY ({packets.Count} packets from {tapePath}) -> {hostAddr}:{port} ===");
            using var peer = new RageCoopWirePeer("WireReplay", 777003, pass);
            if (!peer.Connect(hostAddr, port)) return 2;

            peer.SendCustomEvent(CoopEvents.Hello, new ClientHelloMessage(CoopVersion.ProtocolVersion, "WIRE_REPLAY").Encode());
            Thread.Sleep(600);

            long baseT = packets[0].t;
            var sw = Stopwatch.StartNew();
            int sent = 0;

            foreach (var pkt in packets)
            {
                if (!peer.Connected) break;
                long targetMs = Math.Max(0, pkt.t - baseT);
                while (sw.ElapsedMilliseconds < targetMs)
                {
                    int rem = (int)(targetMs - sw.ElapsedMilliseconds);
                    Thread.Sleep(Math.Min(rem, 20));
                }

                byte[] payload = Convert.FromBase64String(pkt.b64);
                if (pkt.pt == 23 && payload.Length >= 8)
                {
                    int origId = BitConverter.ToInt32(payload, 0);
                    int origOwner = BitConverter.ToInt32(payload, 4);
                    if (origId == origOwner)
                    {
                        // Remap recorded player ped to this replay peer's PedId so the server relays it
                        Buffer.BlockCopy(BitConverter.GetBytes(peer.PedId), 0, payload, 0, 4);
                        Buffer.BlockCopy(BitConverter.GetBytes(peer.PedId), 0, payload, 4, 4);
                    }
                    else
                    {
                        Buffer.BlockCopy(BitConverter.GetBytes(peer.PedId), 0, payload, 4, 4);
                    }
                    peer.SendRawDataPacket(23, payload, NetDeliveryMethod.UnreliableSequenced, 15);
                    sent++;
                }
                else if (pkt.pt == 24 && payload.Length >= 8)
                {
                    Buffer.BlockCopy(BitConverter.GetBytes(peer.PedId), 0, payload, 4, 4);
                    peer.SendRawDataPacket(24, payload, NetDeliveryMethod.UnreliableSequenced, 14);
                    sent++;
                }
                else if (pkt.pt == 16 || pkt.pt == 17)
                {
                    peer.SendRawDataPacket(16, payload, NetDeliveryMethod.ReliableOrdered, 6);
                    sent++;
                }
            }

            Console.WriteLine($"=== REPLAY COMPLETE: sent={sent}/{packets.Count} packets in {sw.Elapsed.TotalSeconds:F1}s ===");
            return 0;
        }

        private static Vec3 Offset(Vec3 origin, Vec3 fwd, float fwdDist, Vec3 right, float rightDist, float zOff)
        {
            return new Vec3(
                origin.X + fwd.X * fwdDist + right.X * rightDist,
                origin.Y + fwd.Y * fwdDist + right.Y * rightDist,
                origin.Z + zOff);
        }

        private static Vec3 Scale(Vec3 v, float s) => new Vec3(v.X * s, v.Y * s, v.Z * s);

        private static float NormalizeHeading(float deg)
        {
            float r = deg % 360f;
            return r < 0f ? r + 360f : r;
        }

        private sealed class RecordedPacket
        {
            public long t { get; set; }
            public byte pt { get; set; }
            public string b64 { get; set; }
        }
    }
}
