using System;
using System.Diagnostics;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    // Game calls that exist in every ScriptHookVDotNet 3.x we support (stable 3.6.0, which the
    // RAGECOOP-V 1.5.4.7 release asks for, and the 3.7 nightlies). The 3.7-only wrappers
    // (Notification.PostTicker, Ped.Create, Vehicle.Create, Blip.Create, Ped.CombatTarget,
    // Ped.PedType, World.GetGroundHeight(..., mode), Game.FileVersion, LocalRotationVelocity)
    // would throw MissingMethodException on 3.6; scripts/compat-check.sh fails the build on them.
    internal static class GameApi
    {
        public const int PedTypeCop = 6;
        public const int PedTypeSwat = 27;
        public const int PedTypeArmy = 29;

        // Posts a feed ticker through the natives (SHVDN's wrapper can also throw mid-play).
        public static int Ticker(string message, bool isImportant = false, bool cacheMessage = true)
        {
            Function.Call(Hash.BEGIN_TEXT_COMMAND_THEFEED_POST, "CELL_EMAIL_BCON");
            foreach (string chunk in FeedText.Split(message))
            {
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, chunk);
            }
            return Function.Call<int>(Hash.END_TEXT_COMMAND_THEFEED_POST_TICKER, isImportant, cacheMessage);
        }

        public static Ped CreatePed(Model model, Vector3 position, float heading) => World.CreatePed(model, position, heading);

        public static Vehicle CreateVehicle(Model model, Vector3 position, float heading) => World.CreateVehicle(model, position, heading);

        public static Blip CreateBlip(Vector3 position) => World.CreateBlip(position);

        // Handle of the ped this ped is fighting, or 0 when it is not in combat or the target is gone.
        public static int CombatTargetHandle(Ped ped)
        {
            if (ped == null || !ped.IsInCombat) return 0;
            int handle = Function.Call<int>(Hash.GET_PED_TARGET_FROM_COMBAT_PED, ped.Handle, 0);
            return handle != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, handle) ? handle : 0;
        }

        public static int PedType(Ped ped) => ped == null ? -1 : Function.Call<int>(Hash.GET_PED_TYPE, ped.Handle);

        public static bool TryGetGroundZ(Vector3 probe, out float groundZ)
        {
            using (var z = new OutputArgument())
            {
                bool found = Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, probe.X, probe.Y, probe.Z, z, false, false);
                groundZ = found ? z.GetResult<float>() : 0f;
                return found;
            }
        }

        private static readonly Lazy<int> s_gameBuild = new Lazy<int>(ReadGameBuild);

        // GTA5.exe file build, e.g. 3889. Zero when the version cannot be read.
        public static int GameBuild() => s_gameBuild.Value;

        private static int ReadGameBuild()
        {
            try
            {
                using (Process self = Process.GetCurrentProcess())
                {
                    return self.MainModule?.FileVersionInfo.FileBuildPart ?? 0;
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("GameApi.GameBuild", ex);
                return 0;
            }
        }
    }
}
