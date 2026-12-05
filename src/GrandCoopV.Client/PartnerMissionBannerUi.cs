using System;
using GTA.Native;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Renders Partner-side Co-op Mission Director banners, help toasts, and chimes
    /// once cutscenes finish so Partners always see their active role and pursuit/hunt alerts.
    /// </summary>
    internal static class PartnerMissionBannerUi
    {
        public static void DrawPartnerJobBanner(PartnerMissionSpec spec)
        {
            if (spec == null) return;
            const float x = 0.50f;
            const float y = 0.095f;
            const float w = 0.52f;
            const float h = 0.088f;

            // Dark translucent banner with cyan accent top border
            Function.Call(Hash.DRAW_RECT, x, y + 0.002f, w, 0.004f, 64, 196, 255, 235);
            Function.Call(Hash.DRAW_RECT, x, y + h * 0.5f + 0.004f, w, h, 8, 12, 20, 200);

            Function.Call(Hash.SET_TEXT_FONT, 4);
            Function.Call(Hash.SET_TEXT_SCALE, 0.44f, 0.44f);
            Function.Call(Hash.SET_TEXT_COLOUR, 110, 215, 255, 255);
            Function.Call(Hash.SET_TEXT_CENTRE, true);
            Function.Call(Hash.SET_TEXT_OUTLINE);
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, "CO-OP JOB: " + spec.PartnerRole.ToUpperInvariant());
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y + 0.010f);

            Function.Call(Hash.SET_TEXT_FONT, 0);
            Function.Call(Hash.SET_TEXT_SCALE, 0.30f, 0.30f);
            Function.Call(Hash.SET_TEXT_COLOUR, 245, 248, 255, 245);
            Function.Call(Hash.SET_TEXT_CENTRE, true);
            Function.Call(Hash.SET_TEXT_OUTLINE);
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, spec.PartnerBrief);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y + 0.044f);

            if (spec.PreferredWingmanVehicleHash != 0)
            {
                string rideHint = "Press ~y~F8~w~ anytime for your mission ride: ~g~" +
                                  PartnerMissionCatalog.GetWingmanVehicleShortName(spec.PreferredWingmanVehicleHash);
                Function.Call(Hash.SET_TEXT_FONT, 0);
                Function.Call(Hash.SET_TEXT_SCALE, 0.25f, 0.25f);
                Function.Call(Hash.SET_TEXT_COLOUR, 210, 224, 240, 230);
                Function.Call(Hash.SET_TEXT_CENTRE, true);
                Function.Call(Hash.SET_TEXT_OUTLINE);
                Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, rideHint);
                Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y + 0.068f);
            }
        }

        public static void ShowHelpToast(string text, int durationMs)
        {
            try
            {
                Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, text);
                Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, true, durationMs);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionBannerUi.ShowHelpToast", ex); }
        }

        public static void PlayChime()
        {
            try
            {
                Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "CONFIRM_BEEP", "HUD_MINI_GAME_SOUNDSET", true);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMissionBannerUi.PlayChime", ex); }
        }
    }
}
