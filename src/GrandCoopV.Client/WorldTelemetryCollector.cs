#if GRANDCOOP_DEVTOOLS
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Dev-only comprehensive structured world-state collector for live Host-vs-Partner diffing.
    // Captures every dimension where two GTA V clients can diverge:
    // - Self & Peer: pos, vel, speed, HP/armor, weapon/tint/flashlight, full outfit+props, posture/cover/scenario/scripted anim
    // - Visual/Camera/HUD: active ANIMPOSTFX mask, timecycle modifiers, cam shake, scripted/cinematic cam, cutscene time/section, wanted/maxWanted/fakeWanted, radar/hud
    // - Environment: rain/snow/wind, weekday, active Story IPL bitmask, active Interior Entity-Set bitmask, nearby fires, total pool counts
    // - Vehicles (12 nearest): model, remote/mission, syncId, pos, vel, speed, height, HP/body/engine/petrol, siren/lights/doors/windows/tyres/colors/livery/lock/driver/attached
    // - NPCs (18 nearest mission/ally/dead/combat): model, remote/mission, HP/max, dead/rag/vis/alpha/inVeh, pos, vel, weapon, combat/shoot/flee/scenario, relToMe, outfitHash, cause/source of death
    // - Props (18 nearest mission/mirror/moving): handle, model, mis/mir, pos, rot, vel, frozen, attachedModel, HP
    // - Blips (up to 8 mission/waypoint blips): color, sprite, coords
    internal sealed class WorldTelemetryCollector
    {
        public readonly struct Context
        {
            public readonly bool IsHost;
            public readonly bool BuddyPlayingCutscene;
            public readonly string ActiveCutsceneName;
            public readonly string LastDialogueTag;
            public readonly int HostMissionPropCount;
            public readonly int PartnerMissionPropMirrorCount;
            public readonly bool HasHostObjBlip;
            public readonly Vector3 HostObjPos;
            public readonly Func<int, Ped> GetRemotePlayerPed;
            public readonly Func<int, bool> IsRemoteSyncedVehicle;
            public readonly Func<Vehicle, int> GetVehicleSyncId;
            public readonly Func<int, bool> IsManagedMissionProp;
            public readonly bool SuppressingLocalWorld;
            public readonly string PendingCutscene;
            public readonly bool PendingCutsceneUsedMask;
            public readonly string CompanionSummary;
            public readonly Vector3 LastSeenHostPos;

            public Context(
                bool isHost, bool buddyPlayingCutscene, string activeCutsceneName, string lastDialogueTag,
                int hostMissionPropCount, int partnerMissionPropMirrorCount, bool hasHostObjBlip, Vector3 hostObjPos,
                Func<int, Ped> getRemotePlayerPed, Func<int, bool> isRemoteSyncedVehicle,
                Func<Vehicle, int> getVehicleSyncId, Func<int, bool> isManagedMissionProp,
                bool suppressingLocalWorld = false, string pendingCutscene = "", bool pendingCutsceneUsedMask = false,
                string companionSummary = "", Vector3 lastSeenHostPos = default)
            {
                IsHost = isHost;
                BuddyPlayingCutscene = buddyPlayingCutscene;
                ActiveCutsceneName = activeCutsceneName ?? string.Empty;
                LastDialogueTag = lastDialogueTag ?? string.Empty;
                HostMissionPropCount = hostMissionPropCount;
                PartnerMissionPropMirrorCount = partnerMissionPropMirrorCount;
                HasHostObjBlip = hasHostObjBlip;
                HostObjPos = hostObjPos;
                GetRemotePlayerPed = getRemotePlayerPed;
                IsRemoteSyncedVehicle = isRemoteSyncedVehicle;
                GetVehicleSyncId = getVehicleSyncId;
                IsManagedMissionProp = isManagedMissionProp;
                SuppressingLocalWorld = suppressingLocalWorld;
                PendingCutscene = pendingCutscene ?? string.Empty;
                PendingCutsceneUsedMask = pendingCutsceneUsedMask;
                CompanionSummary = companionSummary ?? string.Empty;
                LastSeenHostPos = lastSeenHostPos;
            }
        }

        private DateTime _lastSentAt = DateTime.MinValue;
        private const double IntervalSeconds = 3.0;
        private const int MaxPayloadChars = 15200;

        public void Reset()
        {
            _lastSentAt = DateTime.MinValue;
        }

        public void Tick(DateTime now, in Context ctx)
        {
            if ((now - _lastSentAt).TotalSeconds < IntervalSeconds) return;
            _lastSentAt = now;

            try
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;

                var snap = new WorldTelemetrySnapshot
                {
                    Role = ctx.IsHost ? "HOST" : "PARTNER",
                    Username = ResolveLocalUsername(),
                    UtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };

                FillSelfAndWorld(snap, me, in ctx);
                Ped peerPed = FillPeerState(snap, in ctx);
                FillVehicles(snap, me, in ctx);
                FillPeds(snap, me);
                snap.MissionPropCount = ctx.HostMissionPropCount;
                snap.MissionPropMirrorCount = ctx.PartnerMissionPropMirrorCount;
                snap.OrphanWeaponCount = RemotePedAnimStabilizer.CountOrphanedWorldWeaponProps(me.Position, ctx.IsManagedMissionProp);

                var full = new StringBuilder(6144);
                full.Append(snap.Serialize());
                AppendSelfAndPeerDetails(full, me, peerPed);
                AppendCompanionOutfits(full, me, peerPed);
                AppendFxCamEnvAndBlips(full, me);
                AppendSyncState(full, me, peerPed, in ctx);
                AppendDetailedVehicles(full, me, in ctx);
                AppendDetailedPeds(full, me, in ctx);
                AppendDetailedProps(full, me, in ctx);

                string payload = full.Length > MaxPayloadChars ? full.ToString(0, MaxPayloadChars) : full.ToString();
                API.SendCustomEvent(CoopEvents.SnapshotChunk, "world_telem", 0, 0, string.Empty, payload, false);
                API.SendCustomEvent(CoopEvents.SnapshotChunk, "world_telem_raw", 0, 0, string.Empty, payload, false);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("WorldTelemetryCollector.Tick", ex);
            }
        }

        private static string ResolveLocalUsername()
        {
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null && players.TryGetValue(API.LocalPlayerID, out RageCoop.Client.Player pl) && pl != null && !string.IsNullOrEmpty(pl.Username))
                    return pl.Username;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("WorldTelemetryCollector.ResolveLocalUsername", ex); }
            return "player";
        }

        private static void FillSelfAndWorld(WorldTelemetrySnapshot s, Ped me, in Context ctx)
        {
            Vector3 p = me.Position;
            s.PosX = p.X;
            s.PosY = p.Y;
            s.PosZ = p.Z;
            s.Heading = me.Heading;
            s.ModelHash = me.Model.Hash;
            s.Health = me.Health;
            s.WeaponHash = unchecked((uint)(int)me.Weapons.Current.Hash);
            s.HeightAboveGround = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle);
            s.InteriorId = Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, me.Handle);
            s.RoomKey = Function.Call<int>(Hash.GET_ROOM_KEY_FROM_ENTITY, me.Handle);
            s.IsDead = me.IsDead;
            s.IsRagdoll = me.IsRagdoll;
            s.IsVisible = me.IsVisible;
            s.ControlEnabled = Function.Call<bool>(Hash.IS_PLAYER_CONTROL_ON, Game.Player.Handle);
            s.FadedOut = Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT);

            if (me.IsInVehicle())
            {
                Vehicle v = me.CurrentVehicle;
                if (v != null && v.Exists())
                {
                    s.InVehicle = true;
                    s.VehicleModelHash = v.Model.Hash;
                    s.VehicleSyncId = ctx.GetVehicleSyncId != null ? ctx.GetVehicleSyncId(v) : 0;
                    s.SeatIndex = (int)me.SeatIndex;
                }
            }

            s.MissionActive = Game.IsMissionActive;
            s.CutsceneActive = Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE);
            s.CutscenePlaying = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            s.BuddyCutscene = ctx.BuddyPlayingCutscene;
            s.CutsceneName = ctx.ActiveCutsceneName;
            s.SpeechPlaying = Function.Call<bool>(Hash.IS_ANY_SPEECH_PLAYING, me.Handle);
            s.ScriptedConvOngoing = Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING);
            s.SubtitleDisplayed = Function.Call<bool>(Hash.IS_MESSAGE_BEING_DISPLAYED);
            s.LastDialogueTag = ctx.LastDialogueTag;
            s.WeatherHash = Function.Call<int>(Hash.GET_PREV_WEATHER_TYPE_HASH_NAME);
            s.ClockHour = Function.Call<int>(Hash.GET_CLOCK_HOURS);
            s.ClockMinute = Function.Call<int>(Hash.GET_CLOCK_MINUTES);
            s.WantedLevel = Function.Call<int>(Hash.GET_PLAYER_WANTED_LEVEL, Game.Player.Handle);
            s.RadioStation = Function.Call<string>(Hash.GET_PLAYER_RADIO_STATION_NAME) ?? string.Empty;
            s.HasObjBlip = ctx.HasHostObjBlip;
            s.ObjX = ctx.HostObjPos.X;
            s.ObjY = ctx.HostObjPos.Y;
            s.ObjZ = ctx.HostObjPos.Z;
        }

        private static Ped FillPeerState(WorldTelemetrySnapshot s, in Context ctx)
        {
            Dictionary<int, RageCoop.Client.Player> players = API.Players;
            if (players == null) return null;
            foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
            {
                if (kv.Key == API.LocalPlayerID || kv.Value == null) continue;
                Ped rp = ctx.GetRemotePlayerPed != null ? ctx.GetRemotePlayerPed(kv.Key) : null;
                if (rp != null && rp.Exists())
                {
                    s.PeerPresent = true;
                    s.PeerDriftMeters = rp.Position.DistanceTo(kv.Value.Position);
                    s.PeerVisible = rp.IsVisible;
                    s.PeerDead = rp.IsDead;
                    s.PeerRagdoll = rp.IsRagdoll;
                    s.PeerInVehicle = rp.IsInVehicle();
                    s.PeerWeaponHash = unchecked((uint)(int)rp.Weapons.Current.Hash);
                    return rp;
                }
                s.PeerPresent = false;
                break;
            }
            return null;
        }

        private static void FillVehicles(WorldTelemetrySnapshot s, Ped me, in Context ctx)
        {
            Vector3 myPos = me.Position;
            Vehicle[] vehs = World.GetNearbyVehicles(myPos, 65f);
            if (vehs == null || vehs.Length == 0) return;

            var valid = new List<Vehicle>(vehs.Length);
            var sum = new StringBuilder(140);
            for (int i = 0; i < vehs.Length; i++)
            {
                Vehicle v = vehs[i];
                if (v == null || !v.Exists()) continue;
                valid.Add(v);
                bool rem = ctx.IsRemoteSyncedVehicle != null && ctx.IsRemoteSyncedVehicle(v.Handle);
                if (rem) s.RemoteVehCount++;
                if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle)) s.MissionVehCount++;

                float hAbv = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, v.Handle);
                bool isAir = v.IsPlane || v.IsHelicopter;
                if (!isAir && hAbv > 2.8f && !Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, v.Handle))
                {
                    s.AirborneGroundVehCount++;
                }

                if (valid.Count <= 5)
                {
                    int sid = ctx.GetVehicleSyncId != null ? ctx.GetVehicleSyncId(v) : 0;
                    if (sum.Length > 0) sum.Append(';');
                    sum.AppendFormat(CultureInfo.InvariantCulture, "0x{0:X}:{1}:{2}:{3:F0}m:z{4:F1}",
                        v.Model.Hash, rem ? 1 : 0, sid, myPos.DistanceTo(v.Position), hAbv);
                }
            }

            s.VehCount = valid.Count;
            s.VehSummary = sum.ToString();

            for (int i = 0; i < valid.Count; i++)
            {
                for (int j = i + 1; j < valid.Count; j++)
                {
                    if (valid[i].Model.Hash == valid[j].Model.Hash &&
                        valid[i].Position.DistanceTo(valid[j].Position) < 3.5f)
                    {
                        s.DuplicateVehPairs++;
                    }
                }
            }
        }

        private static void FillPeds(WorldTelemetrySnapshot s, Ped me)
        {
            Vector3 myPos = me.Position;
            Ped[] peds = World.GetNearbyPeds(myPos, 65f);
            if (peds == null || peds.Length == 0) return;

            var valid = new List<Ped>(peds.Length);
            for (int i = 0; i < peds.Length; i++)
            {
                Ped ped = peds[i];
                if (ped == null || !ped.Exists() || ped.Handle == me.Handle) continue;
                valid.Add(ped);
                bool isMission = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, ped.Handle);
                if (isMission) s.MissionPedCount++;
                bool isRemote = RageCoopBridge.GetPedByHandle != null &&
                                (RageCoopBridge.GetPedByHandle.Invoke(null, new object[] { ped.Handle }) is SyncedPed sp && !sp.IsLocal);
                if (isRemote)
                {
                    s.RemotePedCount++;
                    if (!ped.IsVisible) s.InvisibleRemotePedCount++;
                }
                if (!ped.IsInVehicle() && !ped.IsDead)
                {
                    float hAbv = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, ped.Handle);
                    if (hAbv > 2.8f && !Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, ped.Handle)) s.FloatingPedCount++;
                }
            }

            s.PedCount = valid.Count;
            for (int i = 0; i < valid.Count && i < 32; i++)
            {
                for (int j = i + 1; j < valid.Count && j < 32; j++)
                {
                    if (valid[i].Model.Hash == valid[j].Model.Hash &&
                        !valid[i].IsInVehicle() && !valid[j].IsInVehicle() &&
                        valid[i].Position.DistanceTo(valid[j].Position) < 1.2f)
                    {
                        s.DuplicatePedPairs++;
                    }
                }
            }
        }

        private static void AppendSelfAndPeerDetails(StringBuilder sb, Ped me, Ped peer)
        {
            Vector3 v = me.Velocity;
            bool shooting = me.IsShooting || Function.Call<bool>(Hash.IS_PED_SHOOTING, me.Handle);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "\nSELF_DET|vel={0:F1},{1:F1},{2:F1}|spd={3:F1}|arm={4}|sht={5}|alp={6}|act={7}|out={8}",
                v.X, v.Y, v.Z, v.Length(), me.Armor, shooting ? 1 : 0,
                Function.Call<int>(Hash.GET_ENTITY_ALPHA, me.Handle),
                ReadPedActivityFlags(me), ReadOutfitSignature(me.Handle));

            if (peer != null && peer.Exists())
            {
                Vector3 pp = peer.Position;
                Vector3 pv = peer.Velocity;
                bool pShoot = peer.IsShooting || Function.Call<bool>(Hash.IS_PED_SHOOTING, peer.Handle);
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "\nPEER_DET|mod={0:X}|pos={1:F1},{2:F1},{3:F1}|vel={4:F1},{5:F1},{6:F1}|spd={7:F1}|hp={8}|sht={9}|alp={10}|act={11}|out={12}",
                    peer.Model.Hash, pp.X, pp.Y, pp.Z, pv.X, pv.Y, pv.Z, pv.Length(),
                    peer.Health, pShoot ? 1 : 0,
                    Function.Call<int>(Hash.GET_ENTITY_ALPHA, peer.Handle),
                    ReadPedActivityFlags(peer), ReadOutfitSignature(peer.Handle));
            }
        }

        private static string ReadPedActivityFlags(Ped p)
        {
            int h = p.Handle;
            int flags = 0;
            if (Function.Call<bool>(Hash.IS_PED_IN_COVER, h, false)) flags |= 1;
            if (Function.Call<bool>(Hash.IS_PED_AIMING_FROM_COVER, h)) flags |= 2;
            if (Function.Call<bool>(Hash.IS_PED_CLIMBING, h)) flags |= 4;
            if (Function.Call<bool>(Hash.IS_PED_SWIMMING, h)) flags |= 8;
            if (Function.Call<bool>(Hash.IS_PED_SWIMMING_UNDER_WATER, h)) flags |= 16;
            if (Function.Call<bool>(Hash.IS_PED_IN_PARACHUTE_FREE_FALL, h)) flags |= 32;
            if (Function.Call<bool>(Hash.IS_FLASH_LIGHT_ON, h)) flags |= 64;
            if (p.IsOnFire) flags |= 128;
            if (Function.Call<bool>(Hash.GET_PED_STEALTH_MOVEMENT, h)) flags |= 256;
            if (Function.Call<bool>(Hash.IS_PED_IN_MELEE_COMBAT, h)) flags |= 512;
            if (Function.Call<bool>(Hash.IS_PED_USING_ANY_SCENARIO, h)) flags |= 1024;
            if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, h)) flags |= 2048;

            int chute = Function.Call<int>(Hash.GET_PED_PARACHUTE_STATE, h);
            string animTag = DetectActiveScriptedAnimOrScenario(p);
            return string.Format(CultureInfo.InvariantCulture, "{0:X}:ch{1}:{2}", flags, chute, animTag);
        }

        private static string DetectActiveScriptedAnimOrScenario(Ped p)
        {
            int h = p.Handle;
            if (Function.Call<bool>(Hash.IS_PED_USING_ANY_SCENARIO, h))
            {
                string[] scens = ScriptedAnimCatalog.Scenarios;
                for (int i = 0; i < scens.Length; i++)
                {
                    if (Function.Call<bool>(Hash.IS_PED_USING_SCENARIO, h, scens[i])) return "S:" + scens[i];
                }
                return "S:OTHER";
            }
            ScriptedAnimGroup[] groups = ScriptedAnimCatalog.Groups;
            for (int i = 0; i < groups.Length; i++)
            {
                ScriptedAnimGroup g = groups[i];
                if (!Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, g.Dict)) continue;
                for (int c = 0; c < g.Clips.Length; c++)
                {
                    if (Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, h, g.Dict, g.Clips[c], 3))
                        return g.Dict + "/" + g.Clips[c];
                }
            }
            return "";
        }

        private static void AppendFxCamEnvAndBlips(StringBuilder sb, Ped me)
        {
            ulong fxMask = 0UL;
            ScreenEffectEntry[] fx = ScreenEffectCatalog.Effects;
            for (int i = 0; i < fx.Length && i < 64; i++)
            {
                if (Function.Call<bool>(Hash.ANIMPOSTFX_IS_RUNNING, fx[i].Name)) fxMask |= (1UL << i);
            }

            int tcIdx = Function.Call<int>(Hash.GET_TIMECYCLE_MODIFIER_INDEX);
            int tcTr = Function.Call<int>(Hash.GET_TIMECYCLE_TRANSITION_MODIFIER_INDEX);
            bool camShk = Function.Call<bool>(Hash.IS_GAMEPLAY_CAM_SHAKING);
            int renCam = Function.Call<int>(Hash.GET_RENDERING_CAM);
            bool cinCam = Function.Call<bool>(Hash.IS_CINEMATIC_CAM_RENDERING);
            bool swProg = Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS);
            int maxWnt = Function.Call<int>(Hash.GET_MAX_WANTED_LEVEL);
            int fakeWnt = Function.Call<int>(Hash.GET_FAKE_WANTED_LEVEL);
            int csTime = Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) ? Function.Call<int>(Hash.GET_CUTSCENE_TIME) : 0;
            int csSec = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) ? Function.Call<int>(Hash.GET_CUTSCENE_SECTION_PLAYING) : -1;
            bool radHid = Function.Call<bool>(Hash.IS_RADAR_HIDDEN);
            bool hudHid = Function.Call<bool>(Hash.IS_HUD_HIDDEN);

            sb.AppendFormat(CultureInfo.InvariantCulture,
                "\nFX_CAM|fx={0:X16}|tc={1}/{2}|shk={3}|cam={4}|cin={5}|sw={6}|maxW={7}|fkW={8}|csT={9}|csS={10}|radH={11}|hudH={12}",
                fxMask, tcIdx, tcTr, camShk ? 1 : 0, renCam, cinCam ? 1 : 0, swProg ? 1 : 0,
                maxWnt, fakeWnt, csTime, csSec, radHid ? 1 : 0, hudHid ? 1 : 0);

            Vector3 pos = me.Position;
            float rain = Function.Call<float>(Hash.GET_RAIN_LEVEL);
            float snow = Function.Call<float>(Hash.GET_SNOW_LEVEL);
            float wind = Function.Call<float>(Hash.GET_WIND_SPEED);
            int dow = Function.Call<int>(Hash.GET_CLOCK_DAY_OF_WEEK);
            int fires = Function.Call<int>(Hash.GET_NUMBER_OF_FIRES_IN_RANGE, pos.X, pos.Y, pos.Z, 75f);
            long iplMask = WorldStateSyncController.ScanStoryIplsMask();
            long intPropMask = WorldStateSyncController.ScanStoryInteriorPropsMask();

            sb.AppendFormat(CultureInfo.InvariantCulture,
                "\nENV_DET|rain={0:F2}|snow={1:F2}|wind={2:F1}|dow={3}|fires={4}|ipl={5:X16}|iprp={6:X16}",
                rain, snow, wind, dow, fires, iplMask, intPropMask);

            AppendActiveMissionBlips(sb);
        }

        private static void AppendActiveMissionBlips(StringBuilder sb)
        {
            int[] sprites = new int[] { 1, 225, 226, 422, 423, 427 };
            sb.Append("\nBLIPS");
            int added = 0;
            for (int s = 0; s < sprites.Length && added < 8; s++)
            {
                int bh = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, sprites[s]);
                while (Function.Call<bool>(Hash.DOES_BLIP_EXIST, bh) && added < 8)
                {
                    int alpha = Function.Call<int>(Hash.GET_BLIP_ALPHA, bh);
                    int disp = Function.Call<int>(Hash.GET_BLIP_INFO_ID_DISPLAY, bh);
                    int col = Function.Call<int>(Hash.GET_BLIP_COLOUR, bh);
                    if (alpha > 0 && disp != 0 && (col == 1 || col == 3 || col == 5 || col == 27 || col == 66))
                    {
                        Vector3 c = Function.Call<Vector3>(Hash.GET_BLIP_COORDS, bh);
                        if (c.LengthSquared() > 1f)
                        {
                            sb.AppendFormat(CultureInfo.InvariantCulture, "|{0}:{1}:{2:F0},{3:F0},{4:F0}", col, sprites[s], c.X, c.Y, c.Z);
                            added++;
                        }
                    }
                    bh = Function.Call<int>(Hash.GET_NEXT_BLIP_INFO_ID, sprites[s]);
                }
            }
        }

        private static void AppendDetailedVehicles(StringBuilder sb, Ped me, in Context ctx)
        {
            Vector3 origin = me.Position;
            Vehicle[] vehs = World.GetNearbyVehicles(origin, 110f);
            if (vehs == null || vehs.Length == 0) return;

            var ranked = new List<KeyValuePair<float, Vehicle>>(vehs.Length);
            for (int i = 0; i < vehs.Length; i++)
            {
                Vehicle v = vehs[i];
                if (v == null || !v.Exists()) continue;
                ranked.Add(new KeyValuePair<float, Vehicle>(origin.DistanceTo(v.Position), v));
            }
            ranked.Sort((a, b) => a.Key.CompareTo(b.Key));

            sb.Append("\nVEHS");
            int limit = Math.Min(ranked.Count, 12);
            for (int i = 0; i < limit; i++)
            {
                Vehicle v = ranked[i].Value;
                int h = v.Handle;
                bool rem = ctx.IsRemoteSyncedVehicle != null && ctx.IsRemoteSyncedVehicle(h);
                bool mis = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, h);
                int sid = ctx.GetVehicleSyncId != null ? ctx.GetVehicleSyncId(v) : 0;
                Vector3 p = v.Position;
                Vector3 vel = v.Velocity;
                float hAbv = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, h);
                Ped drv = v.Driver;
                int drvMod = (drv != null && drv.Exists()) ? drv.Model.Hash : 0;
                int lockSt = Function.Call<int>(Hash.GET_VEHICLE_DOOR_LOCK_STATUS, h);
                bool siren = Function.Call<bool>(Hash.IS_VEHICLE_SIREN_ON, h);
                int c1 = 0, c2 = 0;
                var oc1 = new OutputArgument();
                var oc2 = new OutputArgument();
                Function.Call(Hash.GET_VEHICLE_COLOURS, h, oc1, oc2);
                c1 = oc1.GetResult<int>();
                c2 = oc2.GetResult<int>();
                int liv = Function.Call<int>(Hash.GET_VEHICLE_LIVERY, h);
                int doorMask = 0, winMask = 0, tyreMask = 0;
                for (int d = 0; d < 6; d++)
                    if (Function.Call<float>(Hash.GET_VEHICLE_DOOR_ANGLE_RATIO, h, d) > 0.15f) doorMask |= (1 << d);
                for (int w = 0; w < 6; w++)
                    if (!Function.Call<bool>(Hash.IS_VEHICLE_WINDOW_INTACT, h, w)) winMask |= (1 << w);
                for (int t = 0; t < 6; t++)
                    if (Function.Call<bool>(Hash.IS_VEHICLE_TYRE_BURST, h, t, false)) tyreMask |= (1 << t);

                int occCount = 0;
                Ped[] occ = v.Occupants;
                if (occ != null) occCount = occ.Length;
                int drvVis = drvMod == 0 ? -1 : ((drv != null && drv.Exists() && drv.IsVisible && Function.Call<int>(Hash.GET_ENTITY_ALPHA, drv.Handle) >= 200) ? 1 : 0);

                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "|{0:X}:{1}:{2}:{3}:{4:F1},{5:F1},{6:F1}:v{7:F1},{8:F1},{9:F1}:s{10:F1}:z{11:F1}:hp{12}/{13:F0}/{14:F0}:c{15},{16}:l{17}:lk{18}:sr{19}:dm{20:X},{21:X},{22:X}:d{23:X}:occ{24}:dv{25}",
                    v.Model.Hash, rem ? 1 : 0, mis ? 1 : 0, sid,
                    p.X, p.Y, p.Z, vel.X, vel.Y, vel.Z, vel.Length(), hAbv,
                    v.Health, v.BodyHealth, v.EngineHealth, c1, c2, liv, lockSt, siren ? 1 : 0,
                    doorMask, winMask, tyreMask, drvMod, occCount, drvVis);
            }
        }

        private static void AppendDetailedPeds(StringBuilder sb, Ped me, in Context ctx)
        {
            Vector3 origin = me.Position;
            Ped[] peds = World.GetNearbyPeds(origin, 130f);
            if (peds == null || peds.Length == 0) return;

            var ranked = new List<KeyValuePair<float, Ped>>(peds.Length);
            for (int i = 0; i < peds.Length; i++)
            {
                Ped p = peds[i];
                if (p == null || !p.Exists() || p.Handle == me.Handle) continue;
                bool mis = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle);
                bool ally = RemotePedAnimStabilizer.ProtectedStoryAllyModels.Contains(p.Model.Hash);
                bool interesting = mis || ally || p.IsDead || p.IsRagdoll || p.IsInCombat || p.Velocity.LengthSquared() > 9f;
                float d = origin.DistanceTo(p.Position);
                if (!interesting && d > 40f) continue;
                float score = d - (ally ? 200f : 0f) - (p.IsDead ? 150f : 0f) - (p.IsInCombat ? 100f : 0f) - (mis ? 80f : 0f);
                ranked.Add(new KeyValuePair<float, Ped>(score, p));
            }
            ranked.Sort((a, b) => a.Key.CompareTo(b.Key));

            sb.Append("\nNPCS");
            int limit = Math.Min(ranked.Count, 18);
            for (int i = 0; i < limit; i++)
            {
                Ped p = ranked[i].Value;
                int h = p.Handle;
                bool mis = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, h);
                bool rem = RageCoopBridge.GetPedByHandle != null &&
                           (RageCoopBridge.GetPedByHandle.Invoke(null, new object[] { h }) is SyncedPed sp && !sp.IsLocal);
                Vector3 pos = p.Position;
                Vector3 vel = p.Velocity;
                int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, h, me.Handle);
                int alp = Function.Call<int>(Hash.GET_ENTITY_ALPHA, h);
                uint wep = unchecked((uint)(int)p.Weapons.Current.Hash);
                int st = (p.IsInCombat ? 1 : 0) |
                         (Function.Call<bool>(Hash.IS_PED_SHOOTING, h) ? 2 : 0) |
                         (Function.Call<bool>(Hash.IS_PED_FLEEING, h) ? 4 : 0) |
                         (Function.Call<bool>(Hash.IS_PED_USING_ANY_SCENARIO, h) ? 8 : 0);
                int cod = p.IsDead ? Function.Call<int>(Hash.GET_PED_CAUSE_OF_DEATH, h) : 0;
                int sodEnt = p.IsDead ? Function.Call<int>(Hash.GET_PED_SOURCE_OF_DEATH, h) : 0;
                int sodMod = (sodEnt != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, sodEnt))
                    ? Function.Call<int>(Hash.GET_ENTITY_MODEL, sodEnt)
                    : 0;
                int pVehSid = 0;
                int pSeat = -2;
                if (p.IsInVehicle())
                {
                    Vehicle pv = p.CurrentVehicle;
                    if (pv != null && pv.Exists())
                    {
                        pVehSid = ctx.GetVehicleSyncId != null ? ctx.GetVehicleSyncId(pv) : 0;
                        pSeat = (int)p.SeatIndex;
                    }
                }
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "|{0:X}:{1}:{2}:hp{3}/{4}:d{5}:r{6}:v{7}:a{8}:iv{9}:rl{10}:st{11:X}:w{12:X}:{13:F1},{14:F1},{15:F1}:vel{16:F1},{17:F1},{18:F1}:o{19:X}:cod{20:X}:sod{21:X}:vs{22}@{23}",
                    p.Model.Hash, rem ? 1 : 0, mis ? 1 : 0, p.Health, p.MaxHealth,
                    p.IsDead ? 1 : 0, p.IsRagdoll ? 1 : 0, p.IsVisible ? 1 : 0, alp, p.IsInVehicle() ? 1 : 0,
                    rel, st, wep, pos.X, pos.Y, pos.Z, vel.X, vel.Y, vel.Z, ComputeOutfitQuickHash(h), cod, sodMod, pVehSid, pSeat);
            }
        }

        private static void AppendDetailedProps(StringBuilder sb, Ped me, in Context ctx)
        {
            Vector3 origin = me.Position;
            Prop[] props = World.GetNearbyProps(origin, 130f);
            if (props == null || props.Length == 0) return;

            var ranked = new List<KeyValuePair<float, Prop>>(props.Length);
            for (int i = 0; i < props.Length; i++)
            {
                Prop pr = props[i];
                if (pr == null || !pr.Exists()) continue;
                int h = pr.Handle;
                bool mis = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, h);
                bool mir = ctx.IsManagedMissionProp != null && ctx.IsManagedMissionProp(h);
                bool moving = pr.Velocity.LengthSquared() > 0.25f;
                if (!mis && !mir && !moving) continue;
                if (RemotePedAnimStabilizer.IsWeaponOrAttachmentModel(pr.Model.Hash)) continue;
                float d = origin.DistanceTo(pr.Position);
                ranked.Add(new KeyValuePair<float, Prop>(d - (mir || mis ? 100f : 0f), pr));
            }
            ranked.Sort((a, b) => a.Key.CompareTo(b.Key));

            sb.Append("\nPROPS");
            int limit = Math.Min(ranked.Count, 18);
            for (int i = 0; i < limit; i++)
            {
                Prop pr = ranked[i].Value;
                int h = pr.Handle;
                bool mis = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, h);
                bool mir = ctx.IsManagedMissionProp != null && ctx.IsManagedMissionProp(h);
                bool att = Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, h);
                int attEnt = att ? Function.Call<int>(Hash.GET_ENTITY_ATTACHED_TO, h) : 0;
                int attMod = (attEnt != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, attEnt))
                    ? Function.Call<int>(Hash.GET_ENTITY_MODEL, attEnt)
                    : 0;
                Vector3 pos = pr.Position;
                Vector3 rot = pr.Rotation;
                Vector3 vel = pr.Velocity;
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "|{0}:{1:X}:{2}:{3}:{4:F1},{5:F1},{6:F1}:r{7:F0},{8:F0},{9:F0}:v{10:F1},{11:F1},{12:F1}:fz{13}:att{14:X}:hp{15}",
                    h, pr.Model.Hash, mis ? 1 : 0, mir ? 1 : 0,
                    pos.X, pos.Y, pos.Z, rot.X, rot.Y, rot.Z, vel.X, vel.Y, vel.Z,
                    pr.IsPositionFrozen ? 1 : 0, attMod, pr.Health);
            }
        }

        private static void AppendSyncState(StringBuilder sb, Ped me, Ped peer, in Context ctx)
        {
            RageCoopBridge.ReadEntityPoolSummary(out int pedTot, out int pedLoc, out int pedRem, out int vehTot, out int vehLoc, out int vehRem);
            int rcTraf = RageCoopBridge.ReadTrafficEnabledState();
            float hDist = (!ctx.IsHost && ctx.LastSeenHostPos.LengthSquared() > 1f)
                ? me.Position.DistanceTo(ctx.LastSeenHostPos)
                : 0f;

            int drvMiss = 0;
            int drvInvis = 0;
            Vehicle[] vehs = World.GetNearbyVehicles(me.Position, 130f);
            if (vehs != null)
            {
                for (int i = 0; i < vehs.Length; i++)
                {
                    Vehicle v = vehs[i];
                    if (v == null || !v.Exists()) continue;
                    Ped drv = v.Driver;
                    if (drv != null && drv.Exists())
                    {
                        if (!drv.IsVisible || Function.Call<int>(Hash.GET_ENTITY_ALPHA, drv.Handle) < 200)
                            drvInvis++;
                    }
                    else if (v.ClassType != VehicleClass.Trains && v.Velocity.LengthSquared() > 12.25f) // > 3.5 m/s moving with no driver
                    {
                        drvMiss++;
                    }
                }
            }

            string vehMods = string.Empty;
            if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists())
            {
                vehMods = ReadVehicleModsSignature(me.CurrentVehicle.Handle);
            }
            string sOvl = ReadHeadOverlaySummary(me.Handle);
            string pOvl = (peer != null && peer.Exists()) ? ReadHeadOverlaySummary(peer.Handle) : string.Empty;

            sb.AppendFormat(CultureInfo.InvariantCulture,
                "\nSYNC_STATE|cwSup={0}|rcTraf={1}|hDist={2:F0}|pedPool={3}/{4}/{5}|vehPool={6}/{7}/{8}|cp={9}|csPend={10}|csMask={11}|drvMiss={12}|drvInvis={13}|vehMods={14}|ovl={15}:{16}",
                ctx.SuppressingLocalWorld ? 1 : 0, rcTraf, hDist,
                pedTot, pedLoc, pedRem, vehTot, vehLoc, vehRem,
                ctx.CompanionSummary, ctx.PendingCutscene, ctx.PendingCutsceneUsedMask ? 1 : 0,
                drvMiss, drvInvis, vehMods, sOvl, pOvl);
        }

        private static string ReadHeadOverlaySummary(int pedHandle)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3}",
                Function.Call<int>(Hash.GET_PED_HEAD_OVERLAY, pedHandle, 1),
                Function.Call<int>(Hash.GET_PED_HEAD_OVERLAY, pedHandle, 2),
                Function.Call<int>(Hash.GET_PED_HEAD_OVERLAY, pedHandle, 4),
                Function.Call<int>(Hash.GET_PED_HEAD_OVERLAY, pedHandle, 8));
        }

        private static string ReadVehicleModsSignature(int vehHandle)
        {
            var c1 = new OutputArgument();
            var c2 = new OutputArgument();
            Function.Call(Hash.GET_VEHICLE_COLOURS, vehHandle, c1, c2);
            var pearl = new OutputArgument();
            var wheelCol = new OutputArgument();
            Function.Call(Hash.GET_VEHICLE_EXTRA_COLOURS, vehHandle, pearl, wheelCol);
            int tint = Function.Call<int>(Hash.GET_VEHICLE_WINDOW_TINT, vehHandle);
            int liv = Function.Call<int>(Hash.GET_VEHICLE_LIVERY, vehHandle);
            unchecked
            {
                int mHash = 17;
                for (int slot = 0; slot < 25; slot++)
                {
                    mHash = mHash * 31 + Function.Call<int>(Hash.GET_VEHICLE_MOD, vehHandle, slot);
                }
                return string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},t{4},l{5},m{6:X}",
                    c1.GetResult<int>(), c2.GetResult<int>(), pearl.GetResult<int>(), wheelCol.GetResult<int>(), tint, liv, mHash);
            }
        }

        private static void AppendCompanionOutfits(StringBuilder sb, Ped me, Ped peer)
        {
            Ped[] peds = World.GetNearbyPeds(me.Position, 160f);
            if (peds == null || peds.Length == 0) return;

            int peerHandle = (peer != null && peer.Exists()) ? peer.Handle : 0;
            bool wroteHeader = false;
            for (int i = 0; i < peds.Length; i++)
            {
                Ped p = peds[i];
                if (p == null || !p.Exists() || p.Handle == me.Handle || p.Handle == peerHandle) continue;
                int slot = CompanionProtagonistCore.ModelHashToSlot(p.Model.Hash);
                if (slot < 0) continue;
                if (!wroteHeader)
                {
                    sb.Append("\nCOMP_OUT");
                    wroteHeader = true;
                }
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "|{0:X}:v{1}:a{2}:iv{3}:{4}",
                    p.Model.Hash,
                    p.IsVisible ? 1 : 0,
                    Function.Call<int>(Hash.GET_ENTITY_ALPHA, p.Handle),
                    p.IsInVehicle() ? 1 : 0,
                    ReadOutfitSignature(p.Handle));
            }
        }

        private static string ReadOutfitSignature(int pedHandle)
        {
            var sb = new StringBuilder(128);
            for (int c = 0; c < 12; c++)
            {
                if (c > 0) sb.Append(',');
                int d = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, pedHandle, c);
                int t = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, pedHandle, c);
                int pal = Function.Call<int>(Hash.GET_PED_PALETTE_VARIATION, pedHandle, c);
                sb.Append(d).Append(':').Append(t);
                if (pal != 0) sb.Append(':').Append(pal);
            }
            sb.Append(';');
            for (int p = 0; p < 8; p++)
            {
                if (p > 0) sb.Append(',');
                int pd = Function.Call<int>(Hash.GET_PED_PROP_INDEX, pedHandle, p);
                if (pd >= 0)
                {
                    int pt = Function.Call<int>(Hash.GET_PED_PROP_TEXTURE_INDEX, pedHandle, p);
                    sb.Append(pd).Append(':').Append(pt);
                }
                else
                {
                    sb.Append(pd);
                }
            }
            return sb.ToString();
        }

        private static int ComputeOutfitQuickHash(int pedHandle)
        {
            unchecked
            {
                int hash = 17;
                for (int c = 0; c < 12; c++)
                {
                    hash = hash * 31 + Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, pedHandle, c);
                    hash = hash * 31 + Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, pedHandle, c);
                }
                return hash;
            }
        }
    }
}
#endif
