using System;
using GTA;
using GTA.Native;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    internal static class PlayTogetherRecapHud
    {
        private const float CardWidth = 0.44f;
        private const float RowHeight = 0.026f;
        private const float Names = 0.300f;
        private const float Kills = 0.473f;
        private const float Vehicles = 0.535f;
        private const float Deaths = 0.600f;
        private const float Podium = 0.672f;

        public static void Draw(PlayTogetherMessage recap, int host)
        {
            float y = 0.235f + (1f - Function.Call<float>(Hash.GET_SAFE_ZONE_SIZE)) * 0.5f;
            float height = 0.099f + (recap.RowCount - 1) * RowHeight;
            Function.Call(Hash.DRAW_RECT, 0.5f, y + height * 0.5f, CardWidth, height, 8, 12, 20, 223);
            Function.Call(Hash.DRAW_RECT, 0.5f, y + 0.002f, CardWidth, 0.004f, 64, 196, 255, 230);
            Text("Co-op Mission Recap", 0.5f, y + 0.009f, 0.43f);
            Text(recap[0][0] + " enemies cleared   ·   " + recap[0][1] + " vehicles destroyed", 0.5f, y + 0.041f);
            y += 0.064f;
            Text("Kills", Kills, y);
            Text("Vehicles", Vehicles, y);
            Text("Deaths", Deaths, y);
            if (recap.Scope.Attempt != 0) Text("Place", Podium, y);

            for (int i = 1; i < recap.RowCount; i++)
            {
                var row = recap[i];
                y += RowHeight;
                string mvp = row[0] == recap[0][2] ? "~b~MVP~s~  " : "";
                Text(mvp + Name(row[0], host), Names, y, centered: false);
                Text((row[1] + row[2]).ToString(), Kills, y);
                Text(row[3].ToString(), Vehicles, y);
                Text(row[4].ToString(), Deaths, y);
                if (row[5] > 0)
                    Text(PlayTogetherHud.Ordinal(row[5]) + (row[6] > 0 ? "  +$" + row[6] : ""), Podium, y);
            }
        }

        private static string Name(int peer, int host)
        {
            string name = API.Players.TryGetValue(peer, out var player) ? player?.Username : null;
            if (string.IsNullOrWhiteSpace(name) && peer == API.LocalPlayerID) name = Game.Player.Name;
            if (string.IsNullOrWhiteSpace(name)) return peer == host ? "Host" : "Partner";
            return name.Substring(0, Math.Min(name.Length, 15)).Replace('~', ' ').Replace('\n', ' ').Replace('\r', ' ');
        }

        private static void Text(string value, float x, float y, float scale = 0.30f, bool centered = true)
        {
            Function.Call(Hash.SET_TEXT_FONT, 4);
            Function.Call(Hash.SET_TEXT_SCALE, scale, scale);
            Function.Call(Hash.SET_TEXT_COLOUR, 220, 245, 255, 255);
            Function.Call(Hash.SET_TEXT_CENTRE, centered);
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, value);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y);
        }
    }
}
