using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Simulation;

namespace InModifiedYear.Ecology;

public partial class FloraMultiMeshRenderer : Node3D
{
    [Export] public EcologySimulationSystem? Ecology { get; set; }

    private sealed class Batch(MultiMesh mesh, uint seed, int cells, int level, int[] density)
    {
        public readonly MultiMesh Mesh = mesh;
        public readonly uint Seed = seed;
        public readonly float[] Previous = new float[cells];
        public readonly float[] Target = new float[cells];
        public readonly float[] Velocity = new float[cells];
        public float[] Buffer = [];
        public readonly int Level = level;
        public readonly int[] Density = density;
        public int Visible;
        public int[] Slots = [];
    }

    private readonly List<(EcologySimulationSystem.Stand Stand, Batch Batch)> _batches = [];
    private ShaderMaterial? _material;
    // Exact critically damped response. Keep velocity in units of normalized
    // time so a speed change only changes playback, never the trajectory.
    private float _elapsed;
    private float _frequency;

    internal static ShaderMaterial SurfaceMaterial(SimulationPipeline pipeline)
    {
        var config = pipeline.Config!;
        var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/Spatial/flora_multimesh.gdshader") };
        material.SetShaderParameter("state_geo_tex", pipeline.GeoTexture);
        material.SetShaderParameter("state_water_tex", pipeline.WaterTexture);
        material.SetShaderParameter("state_env_tex", pipeline.EnvTexture);
        pipeline.BindSurface(material);
        material.SetShaderParameter("base_thickness", config.BaseThickness);
        material.SetShaderParameter("world_size", config.WorldSize);
        return material;
    }

    public override void _Ready()
    {
        if (Ecology?.Pipeline is not { Config: { } config } pipeline) return;
        _material = SurfaceMaterial(pipeline);
        int n = pipeline.Parameters!.DownsampleResolution;
        float half = config.WorldSize * (1 << (EcologySimulationSystem.Levels - 2)) + 3;
        float bottom = -half;
        foreach (var (id, stand) in Ecology.Plants)
        {
            var full = LowPolyBiotaMeshFactory.Create(stand.Species);
            var bounds = full.GetAabb();
            var distant = LowPolyBiotaMeshFactory.CreateDistantPlant(stand.Species, bounds);
            uint hash = 2166136261;
            foreach (char c in id) hash = unchecked((hash ^ c) * 16777619);
            for (int level = 0; level < EcologySimulationSystem.Levels; level++)
            {
                var mesh = new MultiMesh
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    UseColors = true, UseCustomData = true, Mesh = level == 0 ? full : distant,
                    CustomAabb = new(new(-half, bottom, -half), new(half * 2, half * 2, half * 2))
                };
                var plants = new MultiMeshInstance3D
                {
                    // Ground cover receives shadows but need not enter every shadow cascade.
                    CastShadow = stand.Species.InstancesPerCell > 1 ? GeometryInstance3D.ShadowCastingSetting.Off
                        : GeometryInstance3D.ShadowCastingSetting.On,
                    Name = id.Replace(':', '_') + (level == 0 ? "" : $"_ring{level}"), Multimesh = mesh, MaterialOverride = _material
                };
                plants.SetInstanceShaderParameter("plant_span", new Vector2(bounds.Position.Y, bounds.Size.Y));
                AddChild(plants);
                int[] density = Scatter(n, level, stand.Species.InstancesPerCell, hash);
                _batches.Add((stand, new Batch(mesh, hash, n*n, level, density)));
            }
        }
        pipeline.DomainChanged += Project;
        Ecology.EcologyUpdated += Refresh;
    }

    // Accumulate the projected area of a small stand into a distant crown.
    // Vary stocking continuously in metre space, independently of tile LOD.
    private static float StandWidth(float radius, int authored) =>
        MathF.Pow(1 + Math.Max(0, radius - 1.35f), authored == 1 ? 0.65f : 0.92f);

    private static float Grove(Vector2 p, uint seed)
    {
        int x = Mathf.FloorToInt(p.X), y = Mathf.FloorToInt(p.Y);
        float Sample(int a, int b)
        {
            uint key = unchecked(seed ^ (uint)a * 0x9e3779b9u ^ (uint)b * 0x85ebca6bu);
            return Random01(ref key);
        }
        float t = Mathf.SmoothStep(0, 1, p.X-x);
        return Mathf.Lerp(Mathf.Lerp(Sample(x,y), Sample(x+1,y), t),
            Mathf.Lerp(Sample(x,y+1), Sample(x+1,y+1), t), Mathf.SmoothStep(0, 1, p.Y-y));
    }

    private static int[] Scatter(int n, int level, int authored, uint seed)
    {
        var counts = new int[n*n];
        float span = 1 << level;
        uint groveSeed = seed;
        for (int i = 0; i < counts.Length; i++)
        {
            if (level == 0) { counts[i] = authored; continue; }
            float x = (i % n + 0.5f) * 2 / n - 1, z = (i / n + 0.5f) * 2 / n - 1;
            float radius = span * MathF.Sqrt(x*x + z*z);
            float width = StandWidth(radius, authored);
            Vector2 m = new Vector2(x,z) * (span * SimulationPipeline.BasinMeters / 2);
            float patch = 0.64f * Grove(m / 187, groveSeed) + 0.36f * Grove(m / 73, groveSeed + 13);
            float clumps = Mathf.SmoothStep(0.26f, 0.79f, patch);
            float stocking = Mathf.Lerp(1, 0.12f + 0.78f * clumps, Mathf.SmoothStep(1, 3, radius));
            float samples = authored * span * span * stocking / (width * width);
            counts[i] = (int)(samples + Random01(ref seed));
        }
        return counts;
    }

    private void Project(float previous)
    {
        Scale = Vector3.One * (SimulationPipeline.BasinMeters / Ecology!.Pipeline!.DomainMeters);
        foreach (var (_, batch) in _batches) ShowRing(batch);
    }

    private void ShowRing(Batch batch)
    {
        int last = Math.Max(0, (int)MathF.Ceiling(MathF.Log2(Ecology!.Pipeline!.DomainMeters / SimulationPipeline.BasinMeters)));
        batch.Mesh.VisibleInstanceCount = batch.Level <= last ? batch.Visible : 0;
    }

    public override void _ExitTree()
    {
        if (Ecology?.Pipeline != null) Ecology.Pipeline.DomainChanged -= Project;
        if (Ecology != null) Ecology.EcologyUpdated -= Refresh;
    }

    public override void _Process(double delta)
    {
        if (_material == null) return;
        var parameters = Ecology!.Pipeline!.Parameters!;
        _material.SetShaderParameter("wind", parameters.GetNormalizedWindDirection() * parameters.WindSpeed);
        _elapsed = Math.Min(32, _elapsed + (float)delta * Ecology.Pipeline.Clock!.SpeedMultiplier * _frequency);
        _material.SetShaderParameter("growth_time", _elapsed);
    }

    private static float Random01(ref uint seed)
    {
        seed = unchecked(seed * 747796405u + 2891336453u);
        uint word = unchecked(((seed >> (int)((seed >> 28) + 4)) ^ seed) * 277803737u);
        return ((word >> 22) ^ word) / 4294967296f;
    }

    private void Refresh()
    {
        var pipeline = Ecology!.Pipeline!;
        var parameters = pipeline.Parameters!;
        int n = parameters.DownsampleResolution;
        float cell = pipeline.Config!.WorldSize / n;
        _material!.SetShaderParameter("wind", parameters.GetNormalizedWindDirection() * parameters.WindSpeed);
        float t = _elapsed;
        float decay = MathF.Exp(-t);
        _frequency = 2.4f / (parameters.ReadbackIntervalTicks * pipeline.Clock!.FixedTickInterval);
        _elapsed = 0;
        _material.SetShaderParameter("growth_time", 0f);

        foreach (var (stand, batch) in _batches)
        {
            var d = stand.Species;
            int level = batch.Level;
            int first = level * n*n;
            float spacing = cell * (1 << level);
            int capacity = 0;
            for (int i = 0; i < n*n; i++)
            {
                if (stand.Biomass[first+i] == 0 && batch.Previous[i] == 0 && batch.Target[i] == 0) continue;
                // Evaluate the same solution as the vertex shader, even when
                // an edit interrupts a segment or two snapshots arrive together.
                float error = batch.Previous[i] - batch.Target[i];
                float drift = (batch.Velocity[i] + error) * t;
                float start = batch.Target[i] + (error + drift) * decay;
                float velocity = (batch.Velocity[i] - drift) * decay;
                if (pipeline.LatestSnapshot == null ||
                    (batch.Target[i] == 0 && start < 0.0001f && Math.Abs(velocity) < 0.0001f))
                    start = velocity = 0;
                batch.Velocity[i] = velocity;
                float fraction = Math.Max(0, (stand.Biomass[first+i] - d.VisibleThreshold) / (1 - d.VisibleThreshold));
                batch.Previous[i] = start;
                batch.Target[i] = fraction * (2 - fraction);
                if (start > 0 || fraction > 0) capacity += batch.Density[i];
            }
            // Godot's packed 3D buffer uses three rows of four floats, then RGBA and custom data.
            const int stride = 20;
            if (capacity > batch.Mesh.InstanceCount)
            {
                int size = Math.Max(capacity, Math.Max(32, batch.Mesh.InstanceCount * 2));
                batch.Mesh.InstanceCount = size;
                batch.Buffer = new float[size * stride];
                batch.Slots = new int[size];
            }
            var buffer = batch.Buffer;
            int count = 0;
            for (int i = 0; i < n*n; i++)
            {
                float previous = batch.Previous[i];
                float target = batch.Target[i];
                if (previous <= 0 && target <= 0) continue;
                int x = i % n, z = i / n;
                int density = batch.Density[i];
                float radius = 2 * (1 << level) * MathF.Sqrt(
                    MathF.Pow((x + 0.5f) / n - 0.5f, 2) + MathF.Pow((z + 0.5f) / n - 0.5f, 2));
                float width = level == 0 ? 1 : StandWidth(radius, d.InstancesPerCell);
                for (int j = 0; j < density; j++)
                {
                    int k = count * stride;
                    buffer[k + 15] = previous;
                    buffer[k + 16] = target;
                    buffer[k + 17] = stand.Health[first+i];
                    buffer[k + 18] = batch.Velocity[i];
                    // Recompute placement only when compaction moved a seed.
                    int key = (i + 1) * 256 + j;
                    if (batch.Slots[count++] == key) continue;
                    batch.Slots[count - 1] = key;
                    uint seed = unchecked(batch.Seed ^ (uint)level * 97u ^ (uint)x * 0x9e3779b9u ^ (uint)z * 0x85ebca6bu ^ (uint)j * 0xc2b2ae35u);
                    float angle = Random01(ref seed) * Mathf.Tau;
                    float scale = d.BaseScale * (0.87f + 0.23f * Random01(ref seed));
                    float cos = MathF.Cos(angle) * scale * width, sin = MathF.Sin(angle) * scale * width;
                    buffer[k] = buffer[k + 10] = cos;
                    buffer[k + 2] = sin;
                    buffer[k + 8] = -sin;
                    buffer[k + 5] = scale;
                    var offset = new Vector2(Random01(ref seed), Random01(ref seed));
                    if (density > 4)
                    {
                        // Jitter a low-discrepancy sequence without repeating
                        // the four quadrants used by the authored basin.
                        uint phaseSeed = unchecked(batch.Seed ^ (uint)i * 0x9e3779b9u);
                        Vector2 phase = new(Random01(ref phaseSeed), Random01(ref phaseSeed));
                        offset = (phase + new Vector2(0.755f, 0.570f) * j + offset * 0.28f).PosMod(1f);
                    }
                    else if (density >= 3)
                    {
                        // Rotate the missing quadrant of three-tuft desert patches.
                        int quadrant = (j + x + 3 * z) % 4;
                        offset = new Vector2(quadrant % 2, quadrant / 2) * 0.48f + Vector2.One * 0.04f + offset * 0.44f;
                    }
                    else offset = Vector2.One * 0.09f + offset * 0.82f;
                    buffer[k + 3] = (x + offset.X - n * 0.5f) * spacing;
                    buffer[k + 11] = (z + offset.Y - n * 0.5f) * spacing;
                    // MultiMesh multiplies linear vertex colors before vertex(). Keep the
                    // authored palette neutral, with just a little variation in brightness.
                    float variation = Random01(ref seed);
                    float tint = d.CustomMesh != null ? 0.95f + 0.1f * variation : 0.8f + 0.32f * variation;
                    buffer[k + 12] = tint;
                    buffer[k + 13] = d.CustomMesh != null ? tint : 0.66f + tint * 0.34f;
                    buffer[k + 14] = d.CustomMesh != null ? tint : 1.7f - tint * 0.7f;
                    buffer[k + 19] = d.SwayAmplitude;
                }
            }
            if (count > 0) batch.Mesh.Buffer = buffer;
            batch.Visible = count;
            ShowRing(batch);
        }
    }
}
