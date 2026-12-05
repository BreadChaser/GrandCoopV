using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GrandCoopV.Core;
using RageCoop.Client;

namespace GrandCoopV.Client
{
    // Syncs extra vehicle cosmetics (pearlescent paint, rim color, window tint, wheel type,
    // livery, plate style & text) that upstream RAGECOOP SyncedVehicle does not transmit.
    internal sealed class VehicleCosmeticSync
    {
        private sealed class CachedEntry
        {
            public VehicleCosmeticState State;
            public int Version;
            public int LastAppliedVersion;
            public int LastAppliedHandle;
            public DateTime LastAppliedAt;
            public DateTime ReceivedAt;
        }

        private readonly Dictionary<int, CachedEntry> _remote = new Dictionary<int, CachedEntry>();
        private DateTime _lastLocalPoll = DateTime.MinValue;
        private DateTime _lastLocalSentAt = DateTime.MinValue;
        private bool _hasLastSent;
        private VehicleCosmeticState _lastSent;

        public void Clear()
        {
            _remote.Clear();
            _lastLocalPoll = DateTime.MinValue;
            _lastLocalSentAt = DateTime.MinValue;
            _hasLastSent = false;
            _lastSent = default;
        }

        public void TickLocal(
            Ped me,
            DateTime now,
            Func<Vehicle, SyncedVehicle> lookupSyncedVeh,
            Action<string> sendRelay)
        {
            if (me == null || !me.Exists() || !me.IsInVehicle() || lookupSyncedVeh == null || sendRelay == null)
                return;
            if ((now - _lastLocalPoll).TotalMilliseconds < VehicleCosmeticCodec.PollIntervalMs)
                return;
            _lastLocalPoll = now;

            Vehicle v = me.CurrentVehicle;
            if (v == null || !v.Exists()) return;

            SyncedVehicle sv = lookupSyncedVeh(v);
            if (sv == null || !sv.IsLocal || sv.ID == 0) return;

            VehicleCosmeticState cur = ReadVehicleCosmetics(sv.ID, v.Handle);
            bool changed = !_hasLastSent || !cur.Equals(_lastSent);
            bool heartbeat = (now - _lastLocalSentAt).TotalMilliseconds >= VehicleCosmeticCodec.HeartbeatIntervalMs;
            if (!changed && !heartbeat) return;

            _hasLastSent = true;
            _lastSent = cur;
            _lastLocalSentAt = now;
            sendRelay(VehicleCosmeticCodec.EncodeRelayPayload(cur));
        }

        public void HandleRelayPacket(string dict, string clip)
        {
            if (!VehicleCosmeticCodec.TryDecode(dict, clip, out VehicleCosmeticState state)) return;
            DateTime now = DateTime.UtcNow;

            if (_remote.TryGetValue(state.VehSyncId, out CachedEntry existing))
            {
                if (!existing.State.Equals(state))
                {
                    existing.State = state;
                    existing.Version++;
                }
                existing.ReceivedAt = now;
                return;
            }

            if (_remote.Count >= VehicleCosmeticCodec.MaxCachedVehicles)
            {
                EvictOldest();
            }

            _remote[state.VehSyncId] = new CachedEntry
            {
                State = state,
                Version = 1,
                LastAppliedVersion = 0,
                LastAppliedHandle = 0,
                LastAppliedAt = DateTime.MinValue,
                ReceivedAt = now
            };
        }

        public void ApplyIfCached(int vehSyncId, Vehicle v, DateTime now)
        {
            if (vehSyncId == 0 || v == null || !v.Exists()) return;
            if (!_remote.TryGetValue(vehSyncId, out CachedEntry entry)) return;

            int h = v.Handle;
            bool forceApply = entry.LastAppliedVersion != entry.Version || entry.LastAppliedHandle != h;
            if (!forceApply && (now - entry.LastAppliedAt).TotalMilliseconds < VehicleCosmeticCodec.RemoteApplyIntervalMs)
                return;

            entry.LastAppliedVersion = entry.Version;
            entry.LastAppliedHandle = h;
            entry.LastAppliedAt = now;

            try
            {
                ApplyCosmeticsToHandle(h, entry.State);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("VehicleCosmeticSync.ApplyIfCached", ex);
            }
        }

        private static VehicleCosmeticState ReadVehicleCosmetics(int vehSyncId, int h)
        {
            var pearlArg = new OutputArgument();
            var rimArg = new OutputArgument();
            Function.Call(Hash.GET_VEHICLE_EXTRA_COLOURS, h, pearlArg, rimArg);
            int pearl = pearlArg.GetResult<int>();
            int rim = rimArg.GetResult<int>();
            int tint = Function.Call<int>(Hash.GET_VEHICLE_WINDOW_TINT, h);
            int wheelType = Function.Call<int>(Hash.GET_VEHICLE_WHEEL_TYPE, h);
            int livery = Function.Call<int>(Hash.GET_VEHICLE_LIVERY, h);
            int plateIdx = Function.Call<int>(Hash.GET_VEHICLE_NUMBER_PLATE_TEXT_INDEX, h);
            string plate = Function.Call<string>(Hash.GET_VEHICLE_NUMBER_PLATE_TEXT, h) ?? string.Empty;
            int neonMask = 0;
            for (int side = 0; side < 4; side++)
            {
                if (Function.Call<bool>(Hash.GET_VEHICLE_NEON_ENABLED, h, side))
                    neonMask |= (1 << side);
            }
            int neonRgb = 0;
            if (neonMask != 0)
            {
                var nr = new OutputArgument();
                var ng = new OutputArgument();
                var nb = new OutputArgument();
                Function.Call(Hash.GET_VEHICLE_NEON_COLOUR, h, nr, ng, nb);
                neonRgb = VehicleCosmeticCodec.PackRgb(nr.GetResult<int>(), ng.GetResult<int>(), nb.GetResult<int>());
            }
            return new VehicleCosmeticState(vehSyncId, pearl, rim, tint, wheelType, livery, plateIdx, plate, neonMask, neonRgb);
        }

        private static void ApplyCosmeticsToHandle(int h, in VehicleCosmeticState target)
        {
            var pearlArg = new OutputArgument();
            var rimArg = new OutputArgument();
            Function.Call(Hash.GET_VEHICLE_EXTRA_COLOURS, h, pearlArg, rimArg);
            int curPearl = pearlArg.GetResult<int>();
            int curRim = rimArg.GetResult<int>();
            if (curPearl != target.PearlColor || curRim != target.RimColor)
            {
                Function.Call(Hash.SET_VEHICLE_EXTRA_COLOURS, h, target.PearlColor, target.RimColor);
            }

            int curTint = Function.Call<int>(Hash.GET_VEHICLE_WINDOW_TINT, h);
            if (curTint != target.WindowTint)
            {
                Function.Call(Hash.SET_VEHICLE_MOD_KIT, h, 0);
                Function.Call(Hash.SET_VEHICLE_WINDOW_TINT, h, target.WindowTint);
            }

            if (target.WheelType >= 0)
            {
                int curWheelType = Function.Call<int>(Hash.GET_VEHICLE_WHEEL_TYPE, h);
                if (curWheelType != target.WheelType)
                {
                    int frontMod = Function.Call<int>(Hash.GET_VEHICLE_MOD, h, 23);
                    int rearMod = Function.Call<int>(Hash.GET_VEHICLE_MOD, h, 24);
                    Function.Call(Hash.SET_VEHICLE_MOD_KIT, h, 0);
                    Function.Call(Hash.SET_VEHICLE_WHEEL_TYPE, h, target.WheelType);
                    if (frontMod >= 0) Function.Call(Hash.SET_VEHICLE_MOD, h, 23, frontMod, false);
                    if (rearMod >= 0) Function.Call(Hash.SET_VEHICLE_MOD, h, 24, rearMod, false);
                }
            }

            if (target.Livery >= 0)
            {
                int curLiv = Function.Call<int>(Hash.GET_VEHICLE_LIVERY, h);
                if (curLiv != target.Livery)
                {
                    Function.Call(Hash.SET_VEHICLE_LIVERY, h, target.Livery);
                }
            }

            if (target.PlateIndex >= 0)
            {
                int curPlateIdx = Function.Call<int>(Hash.GET_VEHICLE_NUMBER_PLATE_TEXT_INDEX, h);
                if (curPlateIdx != target.PlateIndex)
                {
                    Function.Call(Hash.SET_VEHICLE_NUMBER_PLATE_TEXT_INDEX, h, target.PlateIndex);
                }
            }

            if (!string.IsNullOrEmpty(target.PlateText))
            {
                string curPlate = VehicleCosmeticCodec.SanitizePlateText(Function.Call<string>(Hash.GET_VEHICLE_NUMBER_PLATE_TEXT, h));
                if (!string.Equals(curPlate, target.PlateText, StringComparison.Ordinal))
                {
                    Function.Call(Hash.SET_VEHICLE_NUMBER_PLATE_TEXT, h, target.PlateText);
                }
            }

            for (int side = 0; side < 4; side++)
            {
                bool wantSide = (target.NeonMask & (1 << side)) != 0;
                bool curSide = Function.Call<bool>(Hash.GET_VEHICLE_NEON_ENABLED, h, side);
                if (curSide != wantSide)
                {
                    Function.Call(Hash.SET_VEHICLE_NEON_ENABLED, h, side, wantSide);
                }
            }

            if (target.NeonMask != 0)
            {
                VehicleCosmeticCodec.UnpackRgb(target.NeonRgb, out int tr, out int tg, out int tb);
                var cr = new OutputArgument();
                var cg = new OutputArgument();
                var cb = new OutputArgument();
                Function.Call(Hash.GET_VEHICLE_NEON_COLOUR, h, cr, cg, cb);
                if (cr.GetResult<int>() != tr || cg.GetResult<int>() != tg || cb.GetResult<int>() != tb)
                {
                    Function.Call(Hash.SET_VEHICLE_NEON_COLOUR, h, tr, tg, tb);
                }
            }
        }

        private void EvictOldest()
        {
            int oldestKey = 0;
            DateTime oldestAt = DateTime.MaxValue;
            foreach (KeyValuePair<int, CachedEntry> kv in _remote)
            {
                if (kv.Value.ReceivedAt < oldestAt)
                {
                    oldestAt = kv.Value.ReceivedAt;
                    oldestKey = kv.Key;
                }
            }
            if (oldestKey != 0) _remote.Remove(oldestKey);
        }
    }
}
