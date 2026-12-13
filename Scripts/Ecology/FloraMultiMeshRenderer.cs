using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Simulation;

namespace InModifiedYear.Ecology;

public partial class FloraMultiMeshRenderer : Node3D
{
    [Export] public EcologySimulationSystem? Ecology { get; set; }

    private sealed class Batch(MultiMesh mesh, uint seed, int cells)
    {
        public readonly MultiMesh Mesh = mesh;
        public readonly uint Seed = seed;
        public readonly float[] Previous = new float[cells];
        public readonly float[] Target = new float[cells];
        public readonly float[] Velocity = new float[cells];
        public float[] Buffer = [];
    }

    private readonly Dictionary<string, Batch> _batches = new();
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
        material.SetShaderParameter("height_scale", config.HeightScale);
        material.SetShaderParameter("base_thickness", config.BaseThickness);
        material.SetShaderParameter("world_size", config.WorldSize);
        return material;
    }

    public override void _Ready()
    {
        if (Ecology?.Pipeline is not { Config: { } config } pipeline) return;
        _material = SurfaceMaterial(pipeline);
        float half = config.WorldSize * 0.5f + 3;
        float bottom = -config.BaseThickness - 2;
        foreach (var (id, stand) in Ecology.Plants)
        {
            var mesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseColors = true, UseCustomData = true, Mesh = LowPolyBiotaMeshFactory.Create(stand.Species),
                CustomAabb = new(new(-half, bottom, -half), new(half * 2, 85 * config.HeightScale + 5 - bottom, half * 2))
            };
            var plants = new MultiMeshInstance3D
            {
                // Ground cover receives shadows but need not enter every shadow cascade.
                CastShadow = stand.Species.InstancesPerCell > 1 ? GeometryInstance3D.ShadowCastingSetting.Off
                    : GeometryInstance3D.ShadowCastingSetting.On,
                Name = id.Replace(':', '_'), Multimesh = mesh, MaterialOverride = _material
            };
            var bounds = mesh.Mesh.GetAabb();
            plants.SetInstanceShaderParameter("plant_span", new Vector2(bounds.Position.Y, bounds.Size.Y));
            AddChild(plants);
            uint hash = 2166136261;
            foreach (char c in id) hash = unchecked((hash ^ c) * 16777619);
            _batches[id] = new Batch(mesh, hash, stand.Biomass.Length);
        }
        Ecology.EcologyUpdated += Refresh;
    }

    public override void _ExitTree()
    {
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

        foreach (var (id, batch) in _batches)
        {
            var stand = Ecology.Plants[id];
            var d = stand.Species;
            int capacity = 0;
            for (int i = 0; i < stand.Biomass.Length; i++)
            {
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
                float fraction = Math.Max(0, (stand.Biomass[i] - d.VisibleThreshold) / (1 - d.VisibleThreshold));
                batch.Previous[i] = start;
                batch.Target[i] = fraction * (2 - fraction);
                if (start > 0 || fraction > 0) capacity += d.InstancesPerCell;
            }
            // Godot's packed 3D buffer uses three rows of four floats, then RGBA and custom data.
            const int stride = 20;
            if (capacity > batch.Mesh.InstanceCount)
            {
                int size = Math.Max(capacity, Math.Max(32, batch.Mesh.InstanceCount * 2));
                batch.Mesh.InstanceCount = size;
                batch.Buffer = new float[size * stride];
            }
            var buffer = batch.Buffer;
            int count = 0;
            for (int i = 0; i < stand.Biomass.Length; i++)
            {
                float previous = batch.Previous[i];
                float target = batch.Target[i];
                if (previous <= 0 && target <= 0) continue;
                int x = i % n, z = i / n;
                for (int j = 0; j < d.InstancesPerCell; j++)
                {
                    uint seed = unchecked(batch.Seed ^ (uint)x * 0x9e3779b9u ^ (uint)z * 0x85ebca6bu ^ (uint)j * 0xc2b2ae35u);
                    float angle = Random01(ref seed) * Mathf.Tau;
                    float scale = d.BaseScale * (0.87f + 0.23f * Random01(ref seed));
                    float cos = MathF.Cos(angle) * scale, sin = MathF.Sin(angle) * scale;
                    int k = count++ * stride;
                    buffer[k] = buffer[k + 10] = cos;
                    buffer[k + 2] = sin;
                    buffer[k + 8] = -sin;
                    buffer[k + 5] = scale;
                    var offset = new Vector2(Random01(ref seed), Random01(ref seed));
                    if (d.InstancesPerCell >= 3)
                    {
                        // Rotate the missing quadrant of three-tuft desert patches.
                        int quadrant = (j + x + 3 * z) % 4;
                        offset = new Vector2(quadrant % 2, quadrant / 2) * 0.48f + Vector2.One * 0.04f + offset * 0.44f;
                    }
                    else offset = Vector2.One * 0.09f + offset * 0.82f;
                    buffer[k + 3] = (x + offset.X - n * 0.5f) * cell;
                    buffer[k + 11] = (z + offset.Y - n * 0.5f) * cell;
                    // MultiMesh multiplies linear vertex colors before vertex(). Keep the
                    // authored palette neutral, with just a little variation in brightness.
                    float variation = Random01(ref seed);
                    float tint = d.CustomMesh != null ? 0.95f + 0.1f * variation : 0.8f + 0.32f * variation;
                    buffer[k + 12] = tint;
                    buffer[k + 13] = d.CustomMesh != null ? tint : 0.66f + tint * 0.34f;
                    buffer[k + 14] = d.CustomMesh != null ? tint : 1.7f - tint * 0.7f;
                    buffer[k + 15] = previous;
                    buffer[k + 16] = target;
                    buffer[k + 17] = stand.Health[i];
                    buffer[k + 18] = batch.Velocity[i];
                    buffer[k + 19] = d.SwayAmplitude;
                }
            }
            if (count > 0) batch.Mesh.Buffer = buffer;
            batch.Mesh.VisibleInstanceCount = count;
        }
    }
}
