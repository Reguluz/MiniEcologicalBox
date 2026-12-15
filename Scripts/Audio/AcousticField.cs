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
    private bool[] _visited = [];
    private int[] _queue = [];
    internal int Ridge, Breeze, RainCell, SnowCell, Shore, Brook, Current, Forest, Meadow, Marsh;
    internal float Rain, RainPresence, Snow, Flow, Exposure, CurrentLevel, Canopy, Activity;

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
        float sea = _pipe.Config.SeaLevel;
        int n = s.Resolution;
        if (_proximity.Length != n*n)
        {
            _proximity = new float[n*n];
            _queue = new int[n*n];
            _visited = new bool[n*n];
        }
        Ridge = Breeze = RainCell = SnowCell = Shore = Brook = Current = Forest = Meadow = Marsh = -1;
        float ridge = 0, air = 0, rain = 0, snow = 0, brook = 0, wet = 0;
        int showers = 0;
        float stormCore = 0;
        Flow = Exposure = CurrentLevel = Canopy = Activity = Rain = Snow = 0;
        for (int i = 0; i < n*n; i++)
        {
            float near = _proximity[i] = 1 / (1 + 6 * Uv(i).DistanceSquaredTo(look));
            float height = s.SurfaceHeight[i], depth = s.WaterDepth[i];
            Pick(ref Ridge, ref ridge, i, near * Mathf.Max(0, height));
            Pick(ref Breeze, ref air, i, near * (depth < .05f ? 1 : .5f));
            Pick(ref RainCell, ref rain, i, near * s.RainRate[i]);
            Pick(ref SnowCell, ref snow, i, near * s.SnowRate[i]);
            if (s.RainRate[i] >= .0012f) showers++;
            stormCore += Mathf.SmoothStep(2, 4.2f, 1000 * s.RainRate[i]);
            Rain += s.RainRate[i];
            Snow += s.SnowRate[i];
            if (s.SoilMoisture[i] > .46f && depth < .35f && s.Salinity[i] < .16f && s.TemperatureC[i] > 9)
                Pick(ref Marsh, ref wet, i, near * s.SoilMoisture[i]);
            // Require actual fresh, moving water in a connected reach. A
            // sloping cell alone can be a bank, a puddle or a thin rain film.
            if (height > sea + .25f && depth is > .05f and < 1.8f && s.Salinity[i] < .13f &&
                s.StreamSpeed[i] > .06f && RunningNeighbors(i, n) >= 2)
            {
                float flow = Mathf.SmoothStep(.05f, .23f, depth) * Mathf.SmoothStep(.06f, .65f, s.StreamSpeed[i]);
                if (Pick(ref Brook, ref brook, i, near * flow)) Flow = Mathf.Sqrt(flow);
            }
        }
        if (s.MinElevation < sea && _pipe.Parameters!.BoundaryPolicyId == "core:open_sea")
            FindCoast(n, sea);
        // Decide whether rain is audible before boosting a nearby peak. Match
        // UpdateWeather's light rain / shower thresholds and WeatherRenderer's
        // narrow storm fronts. Ground water can be absent even in real rain.
        float area = n*n;
        float meanRain = Rain / area;
        RainPresence = Mathf.Max(Mathf.SmoothStep(.45f, .8f, 1000 * meanRain),
            Mathf.Max(Mathf.SmoothStep(.01f, .06f, showers / area),
                      Mathf.SmoothStep(.003f, .032f, stormCore / area)));
        Rain = Precipitation(meanRain, rain);
        Snow = Precipitation(Snow / (n*n), snow);
    }

    private int RunningNeighbors(int i, int n)
    {
        int x = i % n;
        bool Running(int j) => _s.WaterDepth[j] > .04f && _s.StreamSpeed[j] > .04f && _s.Salinity[j] < .13f;
        return (x > 0 && Running(i-1) ? 1 : 0) + (x+1 < n && Running(i+1) ? 1 : 0) +
               (i >= n && Running(i-n) ? 1 : 0) + (i+n < n*n && Running(i+n) ? 1 : 0);
    }

    // Flood each boundary-connected sea separately. A narrow edge strip,
    // inland hollow or clipped corner cannot lend its coast to another pool.
    private void FindCoast(int n, float sea)
    {
        Array.Clear(_visited);
        float bestShore = 0, bestCurrent = 0;
        bool Marine(int i) => _s.SurfaceHeight[i] < sea - .04f && _s.WaterDepth[i] > .06f &&
            Mathf.Abs(_s.SurfaceHeight[i] + _s.WaterDepth[i] - sea) < .26f;
        for (int edge = 0; edge < 4*n; edge++)
        {
            int start = (edge / n) switch
            {
                0 => edge, 1 => n*(n-1) + edge%n, 2 => (edge%n)*n, _ => (edge%n)*n+n-1
            };
            if (_visited[start] || !Marine(start)) continue;
            _visited[start] = true;
            _queue[0] = start;
            int count = 1, interior = 0, beach = 0, shore = -1, current = -1;
            float coast = 0, strength = 0;
            for (int k = 0; k < count; k++)
            {
                int i = _queue[k], x = i%n;
                int wet = 0;
                bool land = false;
                void Visit(int j)
                {
                    if (!Marine(j))
                    {
                        land |= _s.SurfaceHeight[j] >= sea && _s.WaterDepth[j] < .08f;
                        return;
                    }
                    wet++;
                    if (_visited[j]) return;
                    _visited[j] = true;
                    _queue[count++] = j;
                }
                if (x > 0) Visit(i-1);
                if (x+1 < n) Visit(i+1);
                if (i >= n) Visit(i-n);
                if (i+n < n*n) Visit(i+n);
                if (wet == 4 && _s.WaterDepth[i] > .32f)
                {
                    interior++;
                    // Z is the signed contribution of the simulated current.
                    Pick(ref current, ref strength, i, Mathf.Abs(_s.ThermalOffsets[i].Z) * _proximity[i]);
                }
                if (land && wet >= 2 && _s.SlopeDegrees[i] < 23 && _s.SnowHeight[i] < .008f)
                {
                    beach++;
                    Pick(ref shore, ref coast, i, _proximity[i]);
                }
            }
            if (count < 16 || interior < 4 || beach < 2) continue;
            // A sheltered pocket should not sound like a long, exposed beach.
            // Keep the nearest real shore cell as the spatial anchor.
            float exposure = Mathf.Sqrt(Mathf.SmoothStep(0, n, beach) *
                                        Mathf.SmoothStep(0, .08f * n * n, interior));
            if (Pick(ref Shore, ref bestShore, shore, coast * (.65f + .35f * exposure)))
                Exposure = exposure;
            // sim_pass1_climate scales the local signed flow by 4.6 °C.
            // Bound this proxy by the live setting when the inlet changes.
            if (Pick(ref Current, ref bestCurrent, current, strength))
                CurrentLevel = Mathf.Min(Mathf.Abs(_pipe.CurrentStrength), Mathf.Abs(_s.ThermalOffsets[current].Z) / 4.6f);
        }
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
