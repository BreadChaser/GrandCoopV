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
    // Captures positions, vehicles, duplicates, airborne cars, peds, interiors, cutscenes, dialogue,
    // weather/time/wanted/radio, mission props, and orphan weapons every 4 seconds (no screenshots).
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
        private const double IntervalSeconds = 4.0;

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
                FillPeerState(snap, in ctx);
                FillVehicles(snap, me, in ctx);
                FillPeds(snap, me);
                snap.MissionPropCount = ctx.HostMissionPropCount;
                snap.MissionPropMirrorCount = ctx.PartnerMissionPropMirrorCount;
                snap.OrphanWeaponCount = RemotePedAnimStabilizer.CountOrphanedWorldWeaponProps(me.Position, ctx.IsManagedMissionProp);

                string payload = snap.Serialize();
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

        private static void FillPeerState(WorldTelemetrySnapshot s, in Context ctx)
        {
            Dictionary<int, RageCoop.Client.Player> players = API.Players;
            if (players == null) return;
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
                }
                else
                {
                    s.PeerPresent = false;
                }
                break;
            }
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
    }
}
#endif
