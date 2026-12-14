using System;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Ecology;
using InModifiedYear.Simulation;

namespace InModifiedYear.Audio;

// Work on the published CPU snapshot only. Choose an occupied cell rather
// than a centroid which could fall on dry land or between two forest stands.
internal sealed class AcousticField
{
    private SimulationSnapshot _s = null!;
    private SimulationPipeline _pipe = null!;
    private EcologySimulationSystem _life = null!;
    private float[] _proximity = [];
    internal int Ridge, Breeze, RainCell, SnowCell, Shore, Brook, Current, Forest, Meadow, Marsh;
    internal float Rain, Snow, Flow, Canopy, Activity;

    private Vector2 Uv(int i) => new Vector2(i % _s.Resolution + .5f, i / _s.Resolution + .5f) / _s.Resolution;
    internal Vector3 Point(int i) => Position(_pipe, _s, Uv(i));

    internal static Vector3 Position(SimulationPipeline pipe, SimulationSnapshot s, Vector2 uv)
    {
        float size = pipe.Config!.WorldSize;
        Vector2 offset = uv - Vector2.One * .5f;
        Vector2 p = offset * size;
        s.SampleWorld(p.X, p.Y, size, out float height, out _, out float depth, out _, out _, out _, out _, out _);
        float extent = SimulationPipeline.BasinMeters / pipe.DomainMeters;
        float relief = pipe.DisplayHeightScale * Mathf.Pow(Mathf.Min(1, extent * extent + 3 * offset.LengthSquared()), .28f);
        return new(p.X, Mathf.Max(.25f - pipe.Config.BaseThickness, height * relief) + depth * relief, p.Y);
    }

    internal void Scan(GameBootstrap game, SimulationSnapshot s)
    {
        _s = s;
        _pipe = game.Pipeline!;
        _life = game.Ecology!;
        var pivot = game.CameraController!.GlobalPosition;
        var look = new Vector2(pivot.X, pivot.Z) / _pipe.Config!.WorldSize + Vector2.One * .5f;
        var source = _pipe.CurrentSourceMeters / _pipe.DomainMeters + Vector2.One * .5f;
        int n = s.Resolution;
        if (_proximity.Length != n*n) _proximity = new float[n*n];
        Ridge = Breeze = RainCell = SnowCell = Shore = Brook = Current = Forest = Meadow = Marsh = -1;
        float ridge = 0, air = 0, rain = 0, snow = 0, coast = 0, brook = 0, current = 0, wet = 0;
        Flow = Canopy = Activity = Rain = Snow = 0;
        for (int i = 0; i < n*n; i++)
        {
            float near = _proximity[i] = 1 / (1 + 6 * Uv(i).DistanceSquaredTo(look));
            float height = s.SurfaceHeight[i], depth = s.WaterDepth[i];
            Pick(ref Ridge, ref ridge, i, near * Mathf.Max(0, height));
            Pick(ref Breeze, ref air, i, near * (depth < .05f ? 1 : .5f));
            Pick(ref RainCell, ref rain, i, near * s.RainRate[i]);
            Pick(ref SnowCell, ref snow, i, near * s.SnowRate[i]);
            Rain += s.RainRate[i];
            Snow += s.SnowRate[i];
            if (s.SoilMoisture[i] > .46f && depth < .35f && s.Salinity[i] < .16f && s.TemperatureC[i] > 9)
                Pick(ref Marsh, ref wet, i, near * s.SoilMoisture[i]);
            if (depth < .025f) continue;
            Pick(ref Current, ref current, i, Mathf.Min(1, depth) / (1 + 28 * Uv(i).DistanceSquaredTo(source)));
            if (s.Salinity[i] > .13f || height < -.3f)
            {
                int x = i % n, z = i / n;
                if (s.WaterDepth[s.GetCellIndex(x-1,z)] < .025f || s.WaterDepth[s.GetCellIndex(x+1,z)] < .025f ||
                    s.WaterDepth[s.GetCellIndex(x,z-1)] < .025f || s.WaterDepth[s.GetCellIndex(x,z+1)] < .025f)
                    Pick(ref Shore, ref coast, i, near * Mathf.Min(depth, .7f));
            }
            else if (depth < 1.8f && height > .1f)
            {
                float flow = Mathf.SmoothStep(.02f, .18f, depth) * Mathf.SmoothStep(.4f, 12, s.SlopeDegrees[i]);
                if (Pick(ref Brook, ref brook, i, near * flow)) Flow = Mathf.Sqrt(flow);
            }
        }
        // A small front near the camera must survive averaging over the board.
        Rain = Precipitation(Rain / (n*n), rain);
        Snow = Precipitation(Snow / (n*n), snow);
    }

    // Suppress sparse residual droplets while retaining intense local fronts.
    private static float Precipitation(float mean, float core) =>
        1000 * Mathf.Lerp(mean, Mathf.Max(mean, core * .8f), Mathf.SmoothStep(.0001f, .00065f, mean));

    private static bool Pick(ref int cell, ref float score, int i, float weight)
    {
        if (weight <= score) return false;
        score = weight;
        cell = i;
        return true;
    }

    internal (int, float) Foliage(string[] species, string id)
    {
        int cell = -1;
        float best = 0, density = 0;
        foreach (var name in species)
        {
            if (!_life.Plants.TryGetValue(name, out var stand)) continue;
            for (int i = 0; i < _proximity.Length; i++)
            {
                float mass = stand.Biomass[_life.StandAtCell(i)];
                if (mass < stand.Species.VisibleThreshold) continue;
                float warmth = Mathf.SmoothStep(19, 26, _s.TemperatureC[i]);
                float weight = mass * _proximity[i] * (id switch
                {
                    "palm" => warmth,
                    "leaves" => 1 - warmth,
                    _ => 1
                });
                if (Pick(ref cell, ref best, i, weight)) density = weight / _proximity[i];
                if (id != "grass" && name != "core:meadow_grass")
                    Pick(ref Forest, ref Canopy, i, weight);
                Pick(ref Meadow, ref Activity, i, weight * Mathf.SmoothStep(5, 18, _s.TemperatureC[i]));
            }
        }
        return (cell, Mathf.Sqrt(density));
    }

    internal (int, float) Animals(string[] species)
    {
        int cell = -1;
        float best = 0, density = 0;
        foreach (string name in species)
        {
            if (!_life.Animals.TryGetValue(name, out var habitat) || !_life.ActiveFaunaCounts.TryGetValue(name, out int count) || count <= 0) continue;
            float amount = Mathf.Min(1, .42f + .17f * count);
            foreach (int i in habitat.Hotspots)
                if (Pick(ref cell, ref best, i, amount * _proximity[i])) density = amount;
        }
        return (cell, density);
    }
}
