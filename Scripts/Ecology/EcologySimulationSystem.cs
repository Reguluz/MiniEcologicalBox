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
    // Disjoint square rings. Index and seed never change as the view moves.
    internal const int Levels = 5;
    // Sublinear in area to bound the number of independently animated agents.
    internal float PopulationFactor => MathF.Pow(Pipeline!.DomainMeters / SimulationPipeline.BasinMeters, 0.75f);
    internal int AgentLimit(SpeciesDefinition d) => Mathf.RoundToInt(d.MaxAgentCount * PopulationFactor);
    private int[] _standAt = [];
    internal int StandAtCell(int cell) => _standAt[cell];
    private Vector2[] _sample = [];
    private Site[] _sites = [];
    private readonly record struct Site(float Height, float Sediment, float Depth, float Slope,
        float Temperature, float Moisture, float Salinity);
    private byte[] _cover = [];

    internal float DisplayFit(SpeciesDefinition form, int index, bool companion)
    {
        if (!_sample[index].IsFinite()) return 0;
        var site = _sites[index];
        if (!companion) return Trap(site.Temperature, form.DisplayTemperatureC);
        return Trap(site.Temperature, form.TemperatureRangeC)
            * Trap(site.Moisture, form.MoistureRange)
            * Trap(site.Depth, form.WaterDepthRangeM);
    }

    private void MapDomain(float previous)
    {
        var pipe = Pipeline!;
        int n = pipe.Parameters!.DownsampleResolution;
        float width = pipe.DomainMeters;
        _lastTime = pipe.Clock!.TotalSimTime;
        Array.Fill(_sample, Vector2.Inf);
        for (int level = 0; level < Levels; level++)
        {
            float side = SimulationPipeline.BasinMeters * (1 << level);
            float step = side / n;
            for (int j = 0; j < n*n; j++)
            {
                float x = (j % n + 0.5f - n/2f) * step, z = (j / n + 0.5f - n/2f) * step;
                float radius = Math.Max(Math.Abs(x), Math.Abs(z));
                // A full cell must have been exposed before even its outermost
                // jittered seed is allowed to sprout.
                if ((level > 0 && radius < side/4) || radius + step/2 > width/2) continue;
                _sample[level*n*n+j] = new Vector2(x, z);
            }
        }
        for (int i = 0; i < n*n; i++)
        {
            float x = ((i % n + 0.5f)/n - 0.5f)*width, z = ((i / n + 0.5f)/n - 0.5f)*width;
            int level = 0;
            float side = SimulationPipeline.BasinMeters;
            while (Math.Max(Math.Abs(x), Math.Abs(z)) >= side/2) { side *= 2; level++; }
            _standAt[i] = level*n*n + (int)((x/side+0.5f)*n) + n*(int)((z/side+0.5f)*n);
        }
        foreach (var habitat in Animals.Values)
        {
            float radius = habitat.Species.DependencyRadiusMeters * n / width;
            int extent = (int)Math.Min(n - 1, radius);
            List<Vector2I> offsets = [];
            for (int y = -extent; y <= extent; y++)
            for (int x = -extent; x <= extent; x++)
                if (x*x+y*y <= radius*radius) offsets.Add(new(x,y));
            habitat.Offsets = offsets.ToArray();
        }
    }

    private void UploadCover()
    {
        int n = Pipeline!.Parameters!.DownsampleResolution;
        // Populate the unused centre of each coarse cover tile from the
        // preceding tile. Only the display field overlaps, never the stands.
        for (int level = 1; level < Levels; level++)
        for (int y = 0; y < n/2; y++)
        for (int x = 0; x < n/2; x++)
        {
            int src = (level-1)*n*n + 2*y*n + 2*x;
            int dst = level*n*n + (y+n/4)*n + x+n/4;
            for (int c = 0; c < 2; c++)
            {
                int k = src*2+c;
                _cover[dst*2+c] = (byte)((_cover[k]+_cover[k+2]+_cover[k+2*n]+_cover[k+2*n+2]+2)/4);
            }
        }
        using var image = Image.CreateFromData(n, n*Levels, false, Image.Format.Rg8, _cover);
        if (Pipeline.PlantCover == null) Pipeline.PlantCover = ImageTexture.CreateFromImage(image);
        else Pipeline.PlantCover.Update(image);
    }

    internal sealed class Stand(SpeciesDefinition definition, int cells)
    {
        public readonly SpeciesDefinition Species = definition;
        public readonly float[] Biomass = new float[cells];
        public readonly float[] Health = new float[cells];
    }

    internal sealed class Habitat(SpeciesDefinition definition, Stand[] food, int[] standAt)
    {
        public readonly SpeciesDefinition Species = definition;
        public readonly Stand[] Food = food;
        public Vector2I[] Offsets = [];
        public readonly int[] StandAt = standAt;
        public readonly List<int> Hotspots = [];
    }

    internal Dictionary<string, Stand> Plants { get; } = new();
    internal Dictionary<string, Habitat> Animals { get; } = new();

    public override void _Ready()
    {
        if (Pipeline?.Config == null || Pipeline.Parameters is not { } parameters)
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
        _sample = new Vector2[n*n*Levels];
        _sites = new Site[_sample.Length];
        _standAt = new int[n*n];
        _cover = new byte[_sample.Length * 2];
        UploadCover();
        foreach (var d in Species.All.Where(d => d.CategoryId == "plant"))
        {
            Plants.Add(d.Id, new Stand(d, _sample.Length));
            _flora.Add(d.Id, 0);
        }
        foreach (var d in Species.All.Where(d => d.CategoryId == "animal"))
        {
            var food = d.RequiredFloraIds.Where(Plants.ContainsKey).Select(id => Plants[id]).ToArray();
            if (food.Length != d.RequiredFloraIds.Length)
                GD.PushWarning($"{d.Id} references unavailable flora.");
            Animals.Add(d.Id, new Habitat(d, food, _standAt));
            _fauna.Add(d.Id, 0);
        }
        MapDomain(0);
        Pipeline.DomainChanged += MapDomain;
        Pipeline.SnapshotUpdated += UpdateEcology;
        Pipeline.SimulationReset += Reset;
    }

    public override void _ExitTree()
    {
        if (Pipeline == null) return;
        Pipeline.DomainChanged -= MapDomain;
        Pipeline.SnapshotUpdated -= UpdateEcology;
        Pipeline.SimulationReset -= Reset;
    }

    private void Reset()
    {
        _lastTime = 0;
        Array.Clear(_cover);
        UploadCover();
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

    internal static float Suitability(SpeciesDefinition d, SimulationSnapshot s, int i) =>
        Suitability(d, new Site(s.SurfaceHeight[i], s.SedimentHeight[i], s.WaterDepth[i], s.SlopeDegrees[i],
            s.TemperatureC[i], s.SoilMoisture[i], s.Salinity[i]));

    private static float Suitability(SpeciesDefinition d, in Site site)
    {
        if (site.Height < d.MinElevationMeters) return 0;
        float score = d.UseTemperature ? Trap(site.Temperature, d.TemperatureRangeC) : 1;
        if (d.UseMoisture) score *= Trap(site.Moisture, d.MoistureRange);
        if (d.UseWaterDepth) score *= Trap(site.Depth, d.WaterDepthRangeM);
        if (d.UseSalinity) score *= Trap(site.Salinity, d.SalinityRange);
        if (d.UseSlope) score *= Trap(site.Slope, d.SlopeRangeDeg);
        if (d.MinSedimentMeters > 0)
            score *= Mathf.SmoothStep(d.MinSedimentMeters * 0.5f, d.MinSedimentMeters, site.Sediment);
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
            foreach (var stand in habitat.Food) cover = Math.Max(cover, stand.Biomass[habitat.StandAt[y * n + x]]);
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
        // A macro snapshot cell can span many central stands. Interpolate
        // the climate at each stand before applying species thresholds.
        for (int i = 0; i < _sample.Length; i++)
        {
            var point = _sample[i];
            if (!point.IsFinite()) continue;
            s.SampleWorld(point.X, point.Y, Pipeline.DomainMeters, out float height, out float sediment,
                out float depth, out float slope, out float temperature, out float moisture, out float salinity, out _);
            _sites[i] = new Site(height, sediment, depth, slope, temperature, moisture, salinity);
            _cover[2*i] = _cover[2*i+1] = 0;
        }
        foreach (var (id, stand) in Plants)
        {
            var d = stand.Species;
            int active = 0;
            for (int i = 0; i < stand.Biomass.Length; i++)
            {
                if (!_sample[i].IsFinite()) continue;
                float fit = Suitability(d, _sites[i]);
                float b = stand.Biomass[i];
                float rate = d.GrowthRate * fit * (1 - b) - d.DecayRate * (1 - fit) * (1 - fit) * b;
                float next = Math.Clamp(b + rate * dt, 0, 1);
                stand.Biomass[i] = next;
                // Keep total cover and woody cover independent. The latter
                // supplies sub-pixel crown shade between distant mesh groups.
                _cover[2*i] = Math.Max(_cover[2*i], (byte)(255 * next));
                if (next > d.VisibleThreshold)
                {
                    float wood = d.InstancesPerCell == 1 ? d.Stocking * Trap(_sites[i].Temperature, d.DisplayTemperatureC) : 0;
                    foreach (var form in d.CompanionForms)
                        if (form != null) wood = Math.Max(wood, form.Stocking * DisplayFit(form, i, true));
                    _cover[2*i+1] = Math.Max(_cover[2*i+1], (byte)(255 * Math.Clamp(wood*next, 0, 1)));
                }
                // Partial suitability can still sustain a healthy stand at equilibrium.
                float health = Mathf.SmoothStep(0, 0.48f, fit);
                stand.Health[i] = b < d.VisibleThreshold ? health :
                    Mathf.MoveToward(stand.Health[i], health, d.DecayRate * dt);
                if (next >= d.VisibleThreshold) active++;
            }
            _flora[id] = active;
        }

        UploadCover();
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
            _fauna[id] = (int)Math.Min(Math.Min(AgentLimit(d), habitat.Hotspots.Count),
                MathF.Ceiling(capacity * PopulationFactor / d.CellsPerAgent));
        }
        EmitSignal(SignalName.EcologyUpdated);
    }
}
