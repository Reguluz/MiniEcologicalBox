using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Modding;
using InModifiedYear.Simulation;

namespace InModifiedYear.Ecology;

public partial class EcologySimulationSystem : Node
{
    [Export] public SimulationPipeline? Pipeline { get; set; }
    [Signal] public delegate void EcologyUpdatedEventHandler();

    public ModRegistry<SpeciesDefinition> Species { get; } = new();
    public IReadOnlyDictionary<string, int> ActiveFloraCells => _flora;
    public IReadOnlyDictionary<string, int> ActiveFaunaCounts => _fauna;
    private readonly Dictionary<string, int> _flora = new();
    private readonly Dictionary<string, int> _fauna = new();
    private double _lastTime;

    internal sealed class Stand(SpeciesDefinition definition, int cells)
    {
        public readonly SpeciesDefinition Species = definition;
        public readonly float[] Biomass = new float[cells];
        public readonly float[] Health = new float[cells];
    }

    internal sealed class Habitat(SpeciesDefinition definition, Stand[] food, Vector2I[] offsets)
    {
        public readonly SpeciesDefinition Species = definition;
        public readonly Stand[] Food = food;
        public readonly Vector2I[] Offsets = offsets;
        public readonly List<int> Hotspots = [];
    }

    internal Dictionary<string, Stand> Plants { get; } = new();
    internal Dictionary<string, Habitat> Animals { get; } = new();

    public override void _Ready()
    {
        if (Pipeline?.Config is not { } config || Pipeline.Parameters is not { } parameters)
        {
            GD.PushError("Ecology requires a configured simulation pipeline.");
            return;
        }

        const string folder = "res://Resources/Species/";
        foreach (string file in ResourceLoader.ListDirectory(folder).Order(StringComparer.Ordinal))
        {
            if (!file.EndsWith(".tres", StringComparison.OrdinalIgnoreCase)) continue;
            var definition = GD.Load<SpeciesDefinition>(folder + file);
            if (definition == null) continue;
            if (!Species.Register(definition, out string error))
                GD.PushWarning($"Skipping {file}: {error}");
        }

        int n = parameters.DownsampleResolution;
        float metersPerCell = config.GridResolution * parameters.CellLength / n;
        foreach (var d in Species.All.Where(d => d.CategoryId == "plant"))
        {
            Plants.Add(d.Id, new Stand(d, n * n));
            _flora.Add(d.Id, 0);
        }
        foreach (var d in Species.All.Where(d => d.CategoryId == "animal"))
        {
            var food = d.RequiredFloraIds.Where(Plants.ContainsKey).Select(id => Plants[id]).ToArray();
            if (food.Length != d.RequiredFloraIds.Length)
                GD.PushWarning($"{d.Id} references unavailable flora.");
            float radius = d.DependencyRadiusMeters / metersPerCell;
            int extent = (int)Math.Min(n - 1, radius);
            List<Vector2I> offsets = [];
            for (int y = -extent; y <= extent; y++)
            for (int x = -extent; x <= extent; x++)
                if (x * x + y * y <= radius * radius) offsets.Add(new(x, y));
            Animals.Add(d.Id, new Habitat(d, food, offsets.ToArray()));
            _fauna.Add(d.Id, 0);
        }
        Pipeline.SnapshotUpdated += UpdateEcology;
        Pipeline.SimulationReset += Reset;
    }

    public override void _ExitTree()
    {
        if (Pipeline == null) return;
        Pipeline.SnapshotUpdated -= UpdateEcology;
        Pipeline.SimulationReset -= Reset;
    }

    private void Reset()
    {
        _lastTime = 0;
        foreach (var (id, stand) in Plants)
        {
            Array.Clear(stand.Biomass);
            Array.Clear(stand.Health);
            _flora[id] = 0;
        }
        foreach (var (id, habitat) in Animals)
        {
            habitat.Hotspots.Clear();
            _fauna[id] = 0;
        }
        EmitSignal(SignalName.EcologyUpdated);
    }

    // Test the plateau first. Vertical sides include saturation (c=d=1) and dry ground (c=d=0).
    internal static float Trap(float x, Vector4 range)
    {
        if (x >= range.Y && x <= range.Z) return 1;
        if (!(x > range.X && x < range.W)) return 0;
        return x < range.Y ? (x - range.X) / (range.Y - range.X) : (range.W - x) / (range.W - range.Z);
    }

    internal static float Suitability(SpeciesDefinition d, SimulationSnapshot s, int i)
    {
        if (s.SurfaceHeight[i] < d.MinElevationMeters) return 0;
        float score = d.UseTemperature ? Trap(s.TemperatureC[i], d.TemperatureRangeC) : 1;
        if (d.UseMoisture) score *= Trap(s.SoilMoisture[i], d.MoistureRange);
        if (d.UseWaterDepth) score *= Trap(s.WaterDepth[i], d.WaterDepthRangeM);
        if (d.UseSalinity) score *= Trap(s.Salinity[i], d.SalinityRange);
        if (d.UseSlope) score *= Trap(s.SlopeDegrees[i], d.SlopeRangeDeg);
        if (d.MinSedimentMeters > 0)
            score *= Mathf.SmoothStep(d.MinSedimentMeters * 0.5f, d.MinSedimentMeters, s.SedimentHeight[i]);
        return score;
    }

    internal static bool HasFood(Habitat habitat, int i, int n)
    {
        if (habitat.Species.RequiredFloraIds.Length == 0) return true;
        if (habitat.Food.Length == 0) return false;
        float total = 0;
        int samples = 0;
        foreach (var offset in habitat.Offsets)
        {
            int x = i % n + offset.X, y = i / n + offset.Y;
            if ((uint)x >= n || (uint)y >= n) continue;
            // Alternative food sources share a footprint, counted at most once per cell.
            float cover = 0;
            foreach (var stand in habitat.Food) cover = Math.Max(cover, stand.Biomass[y * n + x]);
            total += cover;
            samples++;
        }
        return total >= habitat.Species.MinFloraCoverage * samples;
    }

    private void UpdateEcology(long tick)
    {
        if (Pipeline?.LatestSnapshot is not { } s) return;
        // Strokes also publish snapshots, sometimes several at the same simulation time.
        float dt = (float)(s.SimTime - _lastTime);
        if (dt <= 0) return;
        _lastTime = s.SimTime;
        foreach (var (id, stand) in Plants)
        {
            var d = stand.Species;
            int active = 0;
            for (int i = 0; i < stand.Biomass.Length; i++)
            {
                float fit = Suitability(d, s, i);
                float b = stand.Biomass[i];
                float rate = d.GrowthRate * fit * (1 - b) - d.DecayRate * (1 - fit) * (1 - fit) * b;
                float next = Math.Clamp(b + rate * dt, 0, 1);
                stand.Biomass[i] = next;
                // Partial suitability can still sustain a healthy stand at equilibrium.
                float health = Mathf.SmoothStep(0, 0.48f, fit);
                stand.Health[i] = b < d.VisibleThreshold ? health :
                    Mathf.MoveToward(stand.Health[i], health, d.DecayRate * dt);
                if (next >= d.VisibleThreshold) active++;
            }
            _flora[id] = active;
        }

        foreach (var (id, habitat) in Animals)
        {
            habitat.Hotspots.Clear();
            float capacity = 0;
            for (int i = 0; i < s.SurfaceHeight.Length; i++)
            {
                float fit = Suitability(habitat.Species, s, i);
                if (fit <= 0 || !HasFood(habitat, i, s.Resolution)) continue;
                habitat.Hotspots.Add(i);
                capacity += fit;
            }
            var d = habitat.Species;
            _fauna[id] = (int)Math.Min(Math.Min(d.MaxAgentCount, habitat.Hotspots.Count),
                MathF.Ceiling(capacity / d.CellsPerAgent));
        }
        EmitSignal(SignalName.EcologyUpdated);
    }
}
