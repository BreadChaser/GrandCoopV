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
    // Dev-only periodic structured world-state collector for live Host-vs-Partner world diffing.
    // Line 1 is the compact WorldTelemetrySnapshot; following lines carry full self/peer outfits,
    // velocities, nearby vehicles, mission/dead NPCs (with cause/source of death), and mission/moving props.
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

            public Context(
                bool isHost, bool buddyPlayingCutscene, string activeCutsceneName, string lastDialogueTag,
                int hostMissionPropCount, int partnerMissionPropMirrorCount, bool hasHostObjBlip, Vector3 hostObjPos,
                Func<int, Ped> getRemotePlayerPed, Func<int, bool> isRemoteSyncedVehicle,
                Func<Vehicle, int> getVehicleSyncId, Func<int, bool> isManagedMissionProp)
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
            }
        }

        private DateTime _lastSentAt = DateTime.MinValue;
        private const double IntervalSeconds = 3.0;
        private const int MaxPayloadChars = 14000;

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

                var full = new StringBuilder(4096);
                full.Append(snap.Serialize());
                AppendSelfAndPeerDetails(full, me, peerPed);
                AppendDetailedVehicles(full, me, in ctx);
                AppendDetailedPeds(full, me);
                AppendDetailedProps(full, me, in ctx);

                string payload = full.Length > MaxPayloadChars ? full.ToString(0, MaxPayloadChars) : full.ToString();
                API.SendCustomEvent(CoopEvents.SnapshotChunk, "world_telem", 0, 0, string.Empty, payload, false);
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
                "\nSELF_DET|vel={0:F1},{1:F1},{2:F1}|spd={3:F1}|arm={4}|sht={5}|out={6}",
                v.X, v.Y, v.Z, v.Length(), me.Armor, shooting ? 1 : 0, ReadOutfitSignature(me.Handle));

            if (peer != null && peer.Exists())
            {
                Vector3 pp = peer.Position;
                Vector3 pv = peer.Velocity;
                bool pShoot = peer.IsShooting || Function.Call<bool>(Hash.IS_PED_SHOOTING, peer.Handle);
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "\nPEER_DET|mod={0:X}|pos={1:F1},{2:F1},{3:F1}|vel={4:F1},{5:F1},{6:F1}|spd={7:F1}|hp={8}|sht={9}|out={10}",
                    peer.Model.Hash, pp.X, pp.Y, pp.Z, pv.X, pv.Y, pv.Z, pv.Length(), peer.Health, pShoot ? 1 : 0, ReadOutfitSignature(peer.Handle));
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
            int limit = Math.Min(ranked.Count, 14);
            for (int i = 0; i < limit; i++)
            {
                Vehicle v = ranked[i].Value;
                bool rem = ctx.IsRemoteSyncedVehicle != null && ctx.IsRemoteSyncedVehicle(v.Handle);
                bool mis = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle);
                int sid = ctx.GetVehicleSyncId != null ? ctx.GetVehicleSyncId(v) : 0;
                Vector3 p = v.Position;
                Vector3 vel = v.Velocity;
                float hAbv = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, v.Handle);
                Ped drv = v.Driver;
                int drvMod = (drv != null && drv.Exists()) ? drv.Model.Hash : 0;
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "|{0:X}:{1}:{2}:{3}:{4:F1},{5:F1},{6:F1}:v{7:F1},{8:F1},{9:F1}:s{10:F1}:z{11:F1}:hp{12}:e{13:F0}:d{14:X}",
                    v.Model.Hash, rem ? 1 : 0, mis ? 1 : 0, sid,
                    p.X, p.Y, p.Z, vel.X, vel.Y, vel.Z, vel.Length(), hAbv, v.Health, v.EngineHealth, drvMod);
            }
        }

        private static void AppendDetailedPeds(StringBuilder sb, Ped me)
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
                bool interesting = mis || ally || p.IsDead || p.IsRagdoll || p.Velocity.LengthSquared() > 9f;
                float d = origin.DistanceTo(p.Position);
                if (!interesting && d > 40f) continue;
                float score = d - (ally ? 200f : 0f) - (p.IsDead ? 150f : 0f) - (mis ? 80f : 0f);
                ranked.Add(new KeyValuePair<float, Ped>(score, p));
            }
            ranked.Sort((a, b) => a.Key.CompareTo(b.Key));

            sb.Append("\nNPCS");
            int limit = Math.Min(ranked.Count, 20);
            for (int i = 0; i < limit; i++)
            {
                Ped p = ranked[i].Value;
                bool mis = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle);
                bool rem = RageCoopBridge.GetPedByHandle != null &&
                           (RageCoopBridge.GetPedByHandle.Invoke(null, new object[] { p.Handle }) is SyncedPed sp && !sp.IsLocal);
                Vector3 pos = p.Position;
                Vector3 vel = p.Velocity;
                int cod = p.IsDead ? Function.Call<int>(Hash.GET_PED_CAUSE_OF_DEATH, p.Handle) : 0;
                int sodEnt = p.IsDead ? Function.Call<int>(Hash.GET_PED_SOURCE_OF_DEATH, p.Handle) : 0;
                int sodMod = (sodEnt != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, sodEnt))
                    ? Function.Call<int>(Hash.GET_ENTITY_MODEL, sodEnt)
                    : 0;
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "|{0:X}:{1}:{2}:hp{3}/{4}:d{5}:r{6}:v{7}:iv{8}:{9:F1},{10:F1},{11:F1}:vel{12:F1},{13:F1},{14:F1}:o{15:X}:cod{16:X}:sod{17:X}",
                    p.Model.Hash, rem ? 1 : 0, mis ? 1 : 0, p.Health, p.MaxHealth,
                    p.IsDead ? 1 : 0, p.IsRagdoll ? 1 : 0, p.IsVisible ? 1 : 0, p.IsInVehicle() ? 1 : 0,
                    pos.X, pos.Y, pos.Z, vel.X, vel.Y, vel.Z, ComputeOutfitQuickHash(p.Handle), cod, sodMod);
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
            int limit = Math.Min(ranked.Count, 20);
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

        private static string ReadOutfitSignature(int pedHandle)
        {
            var sb = new StringBuilder(96);
            for (int c = 0; c < 12; c++)
            {
                if (c > 0) sb.Append(',');
                int d = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, pedHandle, c);
                int t = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, pedHandle, c);
                sb.Append(d).Append(':').Append(t);
            }
            sb.Append(';');
            for (int p = 0; p < 8; p++)
            {
                if (p > 0) sb.Append(',');
                int pd = Function.Call<int>(Hash.GET_PED_PROP_INDEX, pedHandle, p);
                sb.Append(pd);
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
