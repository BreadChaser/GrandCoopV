using System;
using System.Diagnostics;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal static class PlayTogetherHud
    {
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        public static long Now => Clock.ElapsedMilliseconds + 1;

        public static bool Blocked(bool ui, bool wingmanFade = false)
        {
            return ui || Game.IsPaused || TransitionBlocked(wingmanFade) ||
                !wingmanFade && !Function.Call<bool>(Hash.IS_PLAYER_CONTROL_ON, Game.Player.Handle);
        }

        public static bool TransitionBlocked(bool wingmanFade = false)
        {
            return Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) ||
                Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS) || !wingmanFade &&
                (Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) || Function.Call<bool>(Hash.IS_SCREEN_FADING_OUT) ||
                 Function.Call<bool>(Hash.IS_SCREEN_FADING_IN));
        }

        public static void Grid(Vec3F position, int slot, bool vehicle)
        {
            Marker(Native(position), 2, 1f, 0);
            Text(vehicle ? "Grid " + (slot + 2) + "   F8 near your ride" : "Grid " + (slot + 2), 0.16f);
        }

        public static void Gate(RaceGate gate)
        {
            Vector3 center = Native(gate.Position);
            Ped me = Game.Player.Character;
            if (!Exists(me)) return;
            float distance = me.Position.DistanceTo(center);
            if (distance > 145f)
            {
                Vector3 forward = Function.Call<Vector3>(Hash.GET_ENTITY_FORWARD_VECTOR, me.Handle);
                Vec3F direction = gate.Position - Position(me);
                Vec3F right = new Vec3F(forward.Y, -forward.X, 0);
                string cue = Vec3F.Dot(direction, ToCore(forward)) < -distance * 0.5f ? "Turn back" :
                    Vec3F.Dot(direction, right) < -distance * 0.35f ? "Left" :
                    Vec3F.Dot(direction, right) > distance * 0.35f ? "Right" : "Ahead";
                Text(cue + "   " + (int)distance + " m", 0.19f);
                return;
            }
            Vector3 ring = center;
            ring.Z -= 1;
            center.Z += 1.5f;
            Marker(ring, 1, gate.HalfWidth * 2, gate.Heading10 / 10f);
            Marker(center, 2, 1.7f, gate.Heading10 / 10f);
        }

        public static void Marker(Vector3 p, int type, float size, float heading, bool objective = false)
        {
            Function.Call(Hash.DRAW_MARKER, type, p.X, p.Y, p.Z,
                0f, 0f, 0f, 0f, 0f, heading, size, size, type == 1 ? 0.8f : size,
                objective ? 255 : 64, objective ? 205 : 196, objective ? 90 : 255, 170,
                false, type == 2, 2, false, null, null, false);
        }

        public static string Ordinal(int value) => value + (value == 1 ? "st" : value == 2 ? "nd" : value == 3 ? "rd" : "th");

        public static void Text(string value, float y)
        {
            float safeZone = Function.Call<float>(Hash.GET_SAFE_ZONE_SIZE);
            y += (1f - safeZone) * 0.5f;
            Function.Call(Hash.DRAW_RECT, 0.5f, y + 0.013f, 0.25f, 0.032f, 8, 12, 20, 198);
            Function.Call(Hash.SET_TEXT_FONT, 4);
            Function.Call(Hash.SET_TEXT_SCALE, 0.36f, 0.36f);
            Function.Call(Hash.SET_TEXT_COLOUR, 220, 245, 255, 255);
            Function.Call(Hash.SET_TEXT_CENTRE, true);
            Function.Call(Hash.SET_TEXT_OUTLINE);
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, value);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, 0.5f, y);
        }
    }
}
