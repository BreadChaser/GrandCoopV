using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    // Captures and respawns personal vehicles with every LS Customs upgrade, color, pearlescent,
    // neon underglow, window tint, plate, turbo, xenon, bulletproof tires, and livery intact.
    internal static class PersonalVehicleFactory
    {
        public static SavedGarageVehicle CaptureVehicle(Vehicle v, int slot)
        {
            if (v == null || !v.Exists()) return null;

            int h = v.Handle;
            int modelHash = v.Model.Hash;
            string dispName = ResolveVehicleDisplayName(modelHash);

            int prim = 0, sec = 0, pearl = 0, wheelCol = 0;
            using (OutputArgument a1 = new OutputArgument())
            using (OutputArgument a2 = new OutputArgument())
            {
                Function.Call(Hash.GET_VEHICLE_COLOURS, h, a1, a2);
                prim = a1.GetResult<int>();
                sec = a2.GetResult<int>();
            }
            using (OutputArgument a1 = new OutputArgument())
            using (OutputArgument a2 = new OutputArgument())
            {
                Function.Call(Hash.GET_VEHICLE_EXTRA_COLOURS, h, a1, a2);
                pearl = a1.GetResult<int>();
                wheelCol = a2.GetResult<int>();
            }

            bool neonAny = Function.Call<bool>(Hash.GET_VEHICLE_NEON_ENABLED, h, 0) ||
                           Function.Call<bool>(Hash.GET_VEHICLE_NEON_ENABLED, h, 1) ||
                           Function.Call<bool>(Hash.GET_VEHICLE_NEON_ENABLED, h, 2) ||
                           Function.Call<bool>(Hash.GET_VEHICLE_NEON_ENABLED, h, 3);
            int nr = 0, ng = 0, nb = 0;
            if (neonAny)
            {
                using (OutputArgument r = new OutputArgument())
                using (OutputArgument g = new OutputArgument())
                using (OutputArgument b = new OutputArgument())
                {
                    Function.Call(Hash.GET_VEHICLE_NEON_COLOUR, h, r, g, b);
                    nr = r.GetResult<int>();
                    ng = g.GetResult<int>();
                    nb = b.GetResult<int>();
                }
            }

            string plate = Function.Call<string>(Hash.GET_VEHICLE_NUMBER_PLATE_TEXT, h) ?? "COOP";
            int plateIdx = Function.Call<int>(Hash.GET_VEHICLE_NUMBER_PLATE_TEXT_INDEX, h);
            int winTint = Math.Max(0, Function.Call<int>(Hash.GET_VEHICLE_WINDOW_TINT, h));
            int wheelType = Math.Max(0, Function.Call<int>(Hash.GET_VEHICLE_WHEEL_TYPE, h));
            int livery = Function.Call<int>(Hash.GET_VEHICLE_LIVERY, h);
            bool turbo = Function.Call<bool>(Hash.IS_TOGGLE_MOD_ON, h, 18);
            bool xenon = Function.Call<bool>(Hash.IS_TOGGLE_MOD_ON, h, 22);
            bool bpTires = !Function.Call<bool>(Hash.GET_VEHICLE_TYRES_CAN_BURST, h);

            var mods = new Dictionary<int, int>();
            for (int modSlot = 0; modSlot <= 48; modSlot++)
            {
                if (modSlot == 18 || modSlot == 20 || modSlot == 22) continue;
                int val = Function.Call<int>(Hash.GET_VEHICLE_MOD, h, modSlot);
                if (val >= 0) mods[modSlot] = val;
            }

            return new SavedGarageVehicle
            {
                Slot = slot,
                DisplayName = dispName,
                ModelHash = modelHash,
                PlateText = plate.Trim(),
                PlateIndex = plateIdx,
                PrimaryColor = prim,
                SecondaryColor = sec,
                PearlColor = pearl,
                WheelColor = wheelCol,
                WindowTint = winTint,
                WheelType = wheelType,
                Livery = livery,
                Turbo = turbo,
                Xenon = xenon,
                BulletproofTires = bpTires,
                NeonEnabled = neonAny,
                NeonR = nr,
                NeonG = ng,
                NeonB = nb,
                Mods = mods
            };
        }

        public static Vehicle SpawnVehicle(SavedGarageVehicle data, Vector3 pos, float heading, bool showroomDisplay)
        {
            if (data == null || data.ModelHash == 0) return null;

            Model model = new Model(data.ModelHash);
            if (!model.IsValid || !model.IsInCdImage) return null;
            if (!model.IsLoaded) model.Request(1500);
            if (!model.IsLoaded) return null;

            Vehicle veh = GameApi.CreateVehicle(model, pos, heading);
            model.MarkAsNoLongerNeeded();
            if (veh == null || !veh.Exists()) return null;

            int handle = veh.Handle;
            OnlineBackportController.PrepareSpawnedOnlineVehicle(handle);
            ApplyVehicleAppearance(veh, data);

            Function.Call(Hash.SET_VEHICLE_ON_GROUND_PROPERLY, handle, 5.0f);
            Function.Call(Hash.SET_VEHICLE_DIRT_LEVEL, handle, 0.0f);
            veh.LockStatus = VehicleLockStatus.Unlocked;
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, handle, 1);
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED_FOR_ALL_PLAYERS, handle, false);

            if (showroomDisplay)
            {
                veh.IsInvincible = true;
                veh.IsPositionFrozen = true;
                Function.Call(Hash.SET_VEHICLE_ENGINE_ON, handle, false, true, true);
            }
            return veh;
        }

        public static void ApplyVehicleAppearance(Vehicle veh, SavedGarageVehicle data)
        {
            if (veh == null || !veh.Exists() || data == null) return;
            int h = veh.Handle;

            Function.Call(Hash.SET_VEHICLE_MOD_KIT, h, 0);
            Function.Call(Hash.SET_VEHICLE_WHEEL_TYPE, h, data.WheelType);
            Function.Call(Hash.SET_VEHICLE_COLOURS, h, data.PrimaryColor, data.SecondaryColor);
            Function.Call(Hash.SET_VEHICLE_EXTRA_COLOURS, h, data.PearlColor, data.WheelColor);
            Function.Call(Hash.SET_VEHICLE_WINDOW_TINT, h, data.WindowTint);
            Function.Call(Hash.SET_VEHICLE_NUMBER_PLATE_TEXT_INDEX, h, data.PlateIndex);
            if (!string.IsNullOrWhiteSpace(data.PlateText))
            {
                Function.Call(Hash.SET_VEHICLE_NUMBER_PLATE_TEXT, h, data.PlateText);
            }
            if (data.Livery >= 0)
            {
                Function.Call(Hash.SET_VEHICLE_LIVERY, h, data.Livery);
            }

            Function.Call(Hash.TOGGLE_VEHICLE_MOD, h, 18, data.Turbo);
            Function.Call(Hash.TOGGLE_VEHICLE_MOD, h, 22, data.Xenon);
            Function.Call(Hash.SET_VEHICLE_TYRES_CAN_BURST, h, !data.BulletproofTires);

            for (int side = 0; side < 4; side++)
            {
                Function.Call(Hash.SET_VEHICLE_NEON_ENABLED, h, side, data.NeonEnabled);
            }
            if (data.NeonEnabled)
            {
                Function.Call(Hash.SET_VEHICLE_NEON_COLOUR, h, data.NeonR, data.NeonG, data.NeonB);
            }

            if (data.Mods != null)
            {
                foreach (KeyValuePair<int, int> kv in data.Mods)
                {
                    if (kv.Key >= 0 && kv.Key <= 48 && kv.Value >= 0)
                    {
                        Function.Call(Hash.SET_VEHICLE_MOD, h, kv.Key, kv.Value, false);
                    }
                }
            }
        }

        public static void FindSafeRoadSpawn(Vector3 nearPos, float fallbackHeading, out Vector3 outPos, out float outHeading)
        {
            outPos = nearPos + new Vector3(3.5f, 3.5f, 0.5f);
            outHeading = fallbackHeading;
            using (OutputArgument posArg = new OutputArgument())
            using (OutputArgument hdgArg = new OutputArgument())
            {
                if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING,
                    nearPos.X, nearPos.Y, nearPos.Z, posArg, hdgArg, 1, 3.0f, 0))
                {
                    Vector3 roadPos = posArg.GetResult<Vector3>();
                    if (roadPos.LengthSquared() > 1f && roadPos.DistanceTo(nearPos) < 80f)
                    {
                        outPos = roadPos + new Vector3(0f, 0f, 0.4f);
                        outHeading = hdgArg.GetResult<float>();
                    }
                }
            }
        }

        private static string ResolveVehicleDisplayName(int modelHash)
        {
            string gxt = Function.Call<string>(Hash.GET_DISPLAY_NAME_FROM_VEHICLE_MODEL, modelHash);
            if (!string.IsNullOrWhiteSpace(gxt))
            {
                string label = Function.Call<string>(Hash.GET_FILENAME_FOR_AUDIO_CONVERSATION, gxt);
                if (!string.IsNullOrWhiteSpace(label) && !string.Equals(label, "NULL", StringComparison.OrdinalIgnoreCase))
                {
                    return label.Trim();
                }
                return gxt.Trim();
            }
            return "Vehicle";
        }
    }
}
