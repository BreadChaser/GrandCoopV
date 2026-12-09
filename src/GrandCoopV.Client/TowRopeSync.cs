using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    // Mirrors Host's clock/wind and tow/cargobob rope links onto Partner by piggybacking
    // ENV:/TOW: tokens on HostStateMessage.EncodedDoors (see EnvAndTowSyncCodec).
    internal sealed class TowRopeSyncController
    {
        private const float TowLinkMaxDistance = 35f;
        private const float ClockApplyIntervalSec = 3.0f;

        private readonly Dictionary<long, int> _activeRopes = new Dictionary<long, int>();
        private DateTime _lastClockApplyUtc = DateTime.MinValue;

        // ============================================================
        // HOST: ENCODE ENV + ACTIVE TOW/CARGOBOB LINKS
        // ============================================================
        public string BuildHostEnvAndTowTokens(Ped hostPed, Func<int, int> getVehSyncIdByHandle)
        {
            if (hostPed == null || !hostPed.Exists() || getVehSyncIdByHandle == null) return "";

            EnvSyncSample sample = new EnvSyncSample(
                Function.Call<int>(Hash.GET_CLOCK_DAY_OF_WEEK),
                Function.Call<float>(Hash.GET_WIND_SPEED),
                ReadWindDirectionRadians());

            var links = new List<TowLinkEntry>();
            Vehicle[] vehicles = World.GetNearbyVehicles(hostPed.Position, 140f);
            if (vehicles != null)
            {
                for (int i = 0; i < vehicles.Length && links.Count < EnvAndTowSyncCodec.MaxTowLinks; i++)
                {
                    CollectTowLink(vehicles[i], false, getVehSyncIdByHandle, links);
                    CollectTowLink(vehicles[i], true, getVehSyncIdByHandle, links);
                }
            }
            return EnvAndTowSyncCodec.AppendTokens(
                EnvAndTowSyncCodec.EncodeEnvToken(sample),
                EnvAndTowSyncCodec.EncodeTowTokens(links));
        }

        private static float ReadWindDirectionRadians()
        {
            Vector3 dir = Function.Call<Vector3>(Hash.GET_WIND_DIRECTION);
            float angle = (float)Math.Atan2(dir.Y, dir.X);
            return angle < 0f ? angle + (float)(2.0 * Math.PI) : angle;
        }

        private static void CollectTowLink(
            Vehicle carrier, bool isCargobob, Func<int, int> getVehSyncIdByHandle, List<TowLinkEntry> links)
        {
            if (carrier == null || !carrier.Exists()) return;
            int cargoHandle = Function.Call<int>(
                isCargobob ? Hash.GET_VEHICLE_ATTACHED_TO_CARGOBOB : Hash.GET_ENTITY_ATTACHED_TO_TOW_TRUCK,
                carrier.Handle);
            if (cargoHandle == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, cargoHandle)) return;
            int carrierSid = getVehSyncIdByHandle(carrier.Handle);
            int cargoSid = getVehSyncIdByHandle(cargoHandle);
            if (carrierSid == 0 || cargoSid == 0) return;
            links.Add(new TowLinkEntry(carrierSid, cargoSid, isCargobob));
        }

        // ============================================================
        // PARTNER: APPLY HOST ENV + RECREATE TOW/CARGOBOB ROPES
        // ============================================================
        public void ApplyPartnerEnvAndTow(string encodedDoors, Func<int, Vehicle> getVehBySyncId)
        {
            if (string.IsNullOrEmpty(encodedDoors) || getVehBySyncId == null) return;
            ApplyHostEnv(encodedDoors);
            ApplyTowLinks(encodedDoors, getVehBySyncId);
        }

        private void ApplyHostEnv(string encodedDoors)
        {
            EnvSyncSample sample;
            if (!EnvAndTowSyncCodec.TryParseEnvToken(encodedDoors, out sample)) return;

            int curWeekday = Function.Call<int>(Hash.GET_CLOCK_DAY_OF_WEEK);
            if (sample.DayOfWeek != curWeekday) TryApplyHostClock(sample.DayOfWeek, curWeekday);

            float curWind = Function.Call<float>(Hash.GET_WIND_SPEED);
            if (EnvAndTowSyncCodec.ShouldApplyWind(curWind, sample.WindSpeed))
            {
                Function.Call(Hash.SET_WIND_SPEED, sample.WindSpeed);
                Function.Call(Hash.SET_WIND_DIRECTION, sample.WindDirection);
            }
        }

        // Throttled to at most once every 3s so a flapping weekday never flickers the clock.
        private void TryApplyHostClock(int targetWeekday, int curWeekday)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastClockApplyUtc).TotalSeconds < ClockApplyIntervalSec) return;
            _lastClockApplyUtc = now;
            int month = Function.Call<int>(Hash.GET_CLOCK_MONTH);
            int year = Function.Call<int>(Hash.GET_CLOCK_YEAR);
            int curDay = Function.Call<int>(Hash.GET_CLOCK_DAY_OF_MONTH);
            int newDay = EnvAndTowSyncCodec.ComputeAdjustedDayForWeekday(curDay, curWeekday, targetWeekday);
            Function.Call(Hash.SET_CLOCK_DATE, newDay, month, year);
        }

        private void ApplyTowLinks(string encodedDoors, Func<int, Vehicle> getVehBySyncId)
        {
            List<TowLinkEntry> links = EnvAndTowSyncCodec.ParseTowTokens(encodedDoors);

            var wanted = new HashSet<long>();
            foreach (TowLinkEntry link in links) wanted.Add(RopeKey(link.CarrierSyncId, link.CargoSyncId));

            RemoveStaleRopes(wanted, getVehBySyncId);

            foreach (TowLinkEntry link in links)
            {
                long key = RopeKey(link.CarrierSyncId, link.CargoSyncId);
                if (_activeRopes.ContainsKey(key)) continue;
                int ropeId = CreateRopeIfNeeded(link, getVehBySyncId);
                if (ropeId != 0) _activeRopes[key] = ropeId;
            }
        }

        private void RemoveStaleRopes(HashSet<long> wanted, Func<int, Vehicle> getVehBySyncId)
        {
            if (_activeRopes.Count == 0) return;
            List<long> stale = null;
            foreach (KeyValuePair<long, int> kv in _activeRopes)
            {
                bool alive = wanted.Contains(kv.Key) && RopesVehiclesExist(kv.Key, getVehBySyncId) && RopeAlive(kv.Value);
                if (!alive)
                {
                    if (stale == null) stale = new List<long>();
                    stale.Add(kv.Key);
                }
            }
            if (stale == null) return;
            for (int i = 0; i < stale.Count; i++)
            {
                DeleteRope(_activeRopes[stale[i]]);
                _activeRopes.Remove(stale[i]);
            }
        }

        private static bool RopesVehiclesExist(long key, Func<int, Vehicle> getVehBySyncId)
        {
            int carrierSid = (int)(key >> 32);
            int cargoSid = (int)(key & 0xFFFFFFFFL);
            return getVehBySyncId(carrierSid) != null && getVehBySyncId(cargoSid) != null;
        }

        private int CreateRopeIfNeeded(TowLinkEntry link, Func<int, Vehicle> getVehBySyncId)
        {
            Vehicle carrier = getVehBySyncId(link.CarrierSyncId);
            Vehicle cargo = getVehBySyncId(link.CargoSyncId);
            if (carrier == null || cargo == null) return 0;
            float dist = carrier.Position.DistanceTo(cargo.Position);
            if (dist > TowLinkMaxDistance) return 0;

            if (!Function.Call<bool>(Hash.ROPE_ARE_TEXTURES_LOADED))
            {
                Function.Call(Hash.ROPE_LOAD_TEXTURES);
                return 0;
            }

            Vector3 cPos = carrier.GetOffsetPosition(
                new Vector3(0f, link.IsCargobob ? 0f : -2.2f, link.IsCargobob ? -1.0f : 0.4f));
            Vector3 tPos = cargo.GetOffsetPosition(
                new Vector3(0f, link.IsCargobob ? 0f : 1.8f, link.IsCargobob ? 0.6f : 0.3f));
            float length = EnvAndTowSyncCodec.ComputeRopeLength(dist, link.IsCargobob);
            int ropeType = link.IsCargobob ? 2 : 4;
            Vector3 rot = carrier.Rotation;
            int ropeId = Function.Call<int>(Hash.ADD_ROPE,
                cPos.X, cPos.Y, cPos.Z,
                rot.X, rot.Y, rot.Z,
                length, ropeType, length, 1.5f, 0.5f,
                false, false, false, 1.0f, false, 0);
            if (ropeId == 0) return 0;
            new GTA.Rope(ropeId).Connect(carrier, cPos, cargo, tPos, length);
            return ropeId;
        }

        public void Clear()
        {
            foreach (int ropeId in _activeRopes.Values) DeleteRope(ropeId);
            _activeRopes.Clear();
            _lastClockApplyUtc = DateTime.MinValue;
        }

        private static long RopeKey(int carrierSyncId, int cargoSyncId)
        {
            return ((long)carrierSyncId << 32) | (uint)cargoSyncId;
        }

        private static bool RopeAlive(int ropeId)
        {
            return ropeId != 0 && new GTA.Rope(ropeId).Exists();
        }

        private static void DeleteRope(int ropeId)
        {
            if (ropeId != 0) new GTA.Rope(ropeId).Delete();
        }
    }
}