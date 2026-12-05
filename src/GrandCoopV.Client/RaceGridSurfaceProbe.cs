using System;
using System.Collections.Generic;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal sealed class RaceGridSurfaceProbe
    {
        private readonly Dictionary<(int, int, int, int), (int Handle, bool? Clear, long Time)> _casts =
            new Dictionary<(int, int, int, int), (int, bool?, long)>();

        public GridSurfaceSample? Sample(Vec3F p, RaceMedium medium)
        {
            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, p.X, p.Y, p.Z);
            var ground = new OutputArgument();
            var normal = new OutputArgument();
            if (!Function.Call<bool>(Hash.GET_GROUND_Z_AND_NORMAL_FOR_3D_COORD, p.X, p.Y, p.Z + 1.5f, ground, normal))
                return null;
            var water = new OutputArgument();
            bool waterFound = Function.Call<bool>(Hash.GET_WATER_HEIGHT_NO_WAVES, p.X, p.Y, p.Z + 1.5f, water);
            float floor = ground.GetResult<float>();
            float surface = waterFound ? water.GetResult<float>() : floor;
            if (waterFound && surface > floor + 0.2f)
                return new GridSurfaceSample(RaceSurface.Water, surface, 1, surface - floor);
            if (PlayTogetherProfileCatalog.Surface(medium) != RaceSurface.Dry) return null;
            return new GridSurfaceSample(RaceSurface.Dry, floor, normal.GetResult<Vector3>().Z);
        }

        public bool HasClearance(GridFootprint footprint, long now)
        {
            Vec3F p = footprint.Center;
            var key = (RaceGeometry.Dm(p.X), RaceGeometry.Dm(p.Y), RaceGeometry.Dm(p.Z), RaceGeometry.Heading10(footprint.Heading));
            if (_casts.TryGetValue(key, out var probe))
            {
                if (probe.Clear.HasValue && now - probe.Time < 400) return probe.Clear.Value;
                if (!probe.Clear.HasValue && now - probe.Time < 600)
                {
                    var hit = new OutputArgument();
                    int status = Function.Call<int>(Hash.GET_SHAPE_TEST_RESULT, probe.Handle, hit,
                        new OutputArgument(), new OutputArgument(), new OutputArgument());
                    if (status == 1) return false;
                    bool clear = status == 2 && !hit.GetResult<bool>();
                    _casts[key] = (probe.Handle, clear, now);
                    return clear;
                }
            }

            if (_casts.Count >= 32 && !_casts.ContainsKey(key)) return false;
            // Intersect world geometry, objects and fences. Entity footprints are checked again before spawn.
            int handle = Function.Call<int>(Hash.START_SHAPE_TEST_BOX, p.X, p.Y, p.Z + 1.05f,
                footprint.HalfWidth * 2, footprint.HalfLength * 2, 0.9f, 0f, 0f, footprint.Heading, 2, 81, 0, 7);
            _casts[key] = (handle, null, now);
            return false;
        }

        public void Clear() => _casts.Clear();
    }
}
