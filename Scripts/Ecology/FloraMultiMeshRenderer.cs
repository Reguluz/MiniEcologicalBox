using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Simulation;

namespace InModifiedYear.Ecology;

public partial class FloraMultiMeshRenderer : Node3D
{
    [Export] public EcologySimulationSystem? Ecology { get; set; }

    private sealed class Batch(MultiMeshInstance3D node, SpeciesDefinition form, uint seed, int cells,
        int level, int[] density, Mesh full, Mesh middle, Mesh far)
    {
        public readonly MultiMeshInstance3D Node = node;
        public readonly MultiMesh Mesh = node.Multimesh;
        public readonly SpeciesDefinition Form = form;
        public readonly Mesh[] Lods = [full, middle, far];
        public int Lod = -1;
        public float Elapsed;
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
    // Integrate angular velocity, so changing wind cannot rephase past frames.
    private double _swayPhase;
    private int _cursor, _pending, _lastLevel;
    private float _lastProjection;
    private const float MinCoverPixels = 3.5f;
    private static readonly StringName GrowthTime = "growth_time";
    internal static double AdvancePhase(double phase, double delta, double speed) =>
        (phase + delta * (1.6 + 0.56 * speed)) % Math.Tau;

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
        if (Ecology?.Pipeline is not { Config: not null } pipeline) return;
        _material = SurfaceMaterial(pipeline);
        int n = pipeline.Parameters!.DownsampleResolution;
        foreach (var stand in Ecology.Plants.Values)
        {
            Register(stand, stand.Species);
            foreach (var form in stand.Species.CompanionForms)
            {
                if (form != null && form.Validate(out _) && form.CategoryId == "plant")
                    Register(stand, form);
                else GD.PushWarning($"Invalid companion on {stand.Species.Id}");
            }
        }
        Project(0);
        pipeline.DomainChanged += Project;
        Ecology.EcologyUpdated += Refresh;

        void Register(EcologySimulationSystem.Stand stand, SpeciesDefinition form)
        {
            var full = LowPolyBiotaMeshFactory.Create(form);
            var bounds = full.GetAabb();
            var middle = LowPolyBiotaMeshFactory.CreateDistantPlant(form, bounds);
            var far = LowPolyBiotaMeshFactory.CreateDistantPlant(form, bounds, true);
            uint hash = 2166136261;
            foreach (char c in form.Id) hash = unchecked((hash ^ c) * 16777619);
            for (int level = 0; level < EcologySimulationSystem.Levels; level++)
            {
                var mesh = new MultiMesh
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    UseColors = true, UseCustomData = true, Mesh = middle
                };
                var plants = new MultiMeshInstance3D
                {
                    Name = form.Id.Replace(':', '_') + (level == 0 ? "" : $"_ring{level}"),
                    Multimesh = mesh, MaterialOverride = _material
                };
                plants.SetInstanceShaderParameter("plant_span", new Vector2(bounds.Position.Y, bounds.Size.Y));
                AddChild(plants);
                int[] density = Scatter(n, level, form.InstancesPerCell, hash, form.Stocking);
                _batches.Add((stand, new Batch(plants, form, hash, n*n, level, density, full, middle, far)));
            }
        }
    }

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

    private static int[] Scatter(int n, int level, int authored, uint seed, float density)
    {
        var counts = new int[n*n];
        float span = 1 << level;
        uint groveSeed = seed;
        for (int i = 0; i < counts.Length; i++)
        {
            if (level == 0) { counts[i] = (int)(authored * density + Random01(ref seed)); continue; }
            float x = (i % n + 0.5f) * 2 / n - 1, z = (i / n + 0.5f) * 2 / n - 1;
            float radius = span * MathF.Sqrt(x*x + z*z);
            Vector2 m = new Vector2(x,z) * (span * SimulationPipeline.BasinMeters / 2);
            float patch = 0.64f * Grove(m / 187, groveSeed) + 0.36f * Grove(m / 73, groveSeed + 13);
            float clumps = Mathf.SmoothStep(0.26f, 0.79f, patch);
            float stocking = Mathf.Lerp(1, 0.12f + 0.78f * clumps, Mathf.SmoothStep(1, 3, radius));
            // Thin the sample sequence, never the basis. Outer samples
            // represent small groups of independently grounded crowns.
            float samples = density * authored * span * span * stocking /
                (1 + MathF.Pow(Math.Max(0, radius - 1), authored == 1 ? 1.36f : 2.1f));
            counts[i] = (int)(samples + Random01(ref seed));
        }
        return counts;
    }

    private void Project(float previous)
    {
        var pipe = Ecology!.Pipeline!;
        float ratio = pipe.DomainMeters / SimulationPipeline.BasinMeters;
        Scale = Vector3.One / ratio;
        _lastLevel = Math.Max(0, (int)MathF.Ceiling(MathF.Log2(ratio)));
        foreach (var (_, batch) in _batches)
        {
            // Per-ring culling bounds in the unscaled parent. Heights are
            // shader displaced, so convert the entire relief range back too.
            float half = pipe.Config!.WorldSize * (1 << batch.Level) * 0.5f + 16;
            batch.Mesh.CustomAabb = new(new(-half, -12*ratio, -half), new(2*half, 48*ratio, 2*half));
            batch.Mesh.VisibleInstanceCount = batch.Level <= _lastLevel ? batch.Visible : 0;
        }
    }

    private void SelectLod(Batch batch, float projected)
    {
        bool grass = batch.Form.InstancesPerCell > 1;
        // Hysteresis keeps tiny camera motions from swapping silhouettes.
        float pixels = projected * batch.Form.BaseScale;
        int lod = pixels > (batch.Lod == 0 ? 13 : 16) && batch.Level == 0 ? 0 :
            pixels > (batch.Lod == 2 ? 5 : 4) ? 1 : 2;
        if (batch.Lod != lod)
        {
            batch.Mesh.Mesh = batch.Lods[lod];
            batch.Node.CastShadow = !grass && lod < 2 && batch.Level <= 1
                ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off;
            batch.Node.SetInstanceShaderParameter("clustered", lod == 2 && !grass);
            batch.Lod = lod;
        }
        // Sub-pixel ground cover is already integrated by plant_cover.
        batch.Node.Visible = batch.Visible > 0 && (!grass || pixels > MinCoverPixels);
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
        _swayPhase = AdvancePhase(_swayPhase, delta, parameters.WindSpeed);
        _material.SetShaderParameter("sway_phase", (float)_swayPhase);
        var clock = Ecology.Pipeline.Clock!;
        float step = (float)delta * clock.SpeedMultiplier * 2.4f /
            (parameters.ReadbackIntervalTicks * clock.FixedTickInterval);
        var view = GetViewport();
        var camera = view.GetCamera3D();
        float projected = camera == null ? 20 : view.GetVisibleRect().Size.Y * Scale.X /
            (2 * Mathf.Tan(Mathf.DegToRad(camera.Fov * 0.5f)) * Math.Max(1, camera.Position.Length()));
        foreach (var (_, batch) in _batches)
        {
            if (batch.Level > _lastLevel) continue;
            // Rebuild skipped ground cover immediately on zoom-in, even
            // when paused with no pending ecology updates.
            if (batch.Form.InstancesPerCell > 1 && _lastProjection * batch.Form.BaseScale <= MinCoverPixels &&
                projected * batch.Form.BaseScale > MinCoverPixels && Ecology.Pipeline.LatestSnapshot != null)
                _pending = _batches.Count;
            batch.Elapsed = Math.Min(32, batch.Elapsed + step);
            if (batch.Visible == 0) continue;
            SelectLod(batch, projected);
            batch.Node.SetInstanceShaderParameter(GrowthTime, batch.Elapsed);
        }
        _lastProjection = projected;
        // Consume the latest stand values, coalescing repeated snapshots
        // without starving the last rings when running at four times speed.
        for (int budget = 8; _pending > 0 && budget > 0; _pending--)
        {
            var (stand, batch) = _batches[_cursor];
            _cursor = (_cursor + 1) % _batches.Count;
            if (batch.Level > _lastLevel) continue;
            if (batch.Form.InstancesPerCell > 1 && projected * batch.Form.BaseScale <= MinCoverPixels)
                continue;
            Rebuild(stand, batch);
            SelectLod(batch, projected);
            budget--;
        }
    }

    private static float Random01(ref uint seed)
    {
        seed = unchecked(seed * 747796405u + 2891336453u);
        uint word = unchecked(((seed >> (int)((seed >> 28) + 4)) ^ seed) * 277803737u);
        return ((word >> 22) ^ word) / 4294967296f;
    }

    private void Refresh()
    {
        if (Ecology!.Pipeline!.LatestSnapshot != null)
        {
            _pending = _batches.Count;
            return;
        }
        _pending = _cursor = 0;
        foreach (var (_, batch) in _batches)
        {
            Array.Clear(batch.Previous);
            Array.Clear(batch.Target);
            Array.Clear(batch.Velocity);
            batch.Mesh.VisibleInstanceCount = batch.Visible = 0;
            batch.Elapsed = 0;
        }
    }

    private void Rebuild(EcologySimulationSystem.Stand stand, Batch batch)
    {
        var pipeline = Ecology!.Pipeline!;
        int n = pipeline.Parameters!.DownsampleResolution;
        float cell = pipeline.Config!.WorldSize / n;
        float t = batch.Elapsed;
        float decay = MathF.Exp(-t);
        batch.Elapsed = 0;
        batch.Node.SetInstanceShaderParameter(GrowthTime, 0f);
        var d = batch.Form;
        float threshold = stand.Species.VisibleThreshold;
        int level = batch.Level;
        int first = level * n*n;
        float spacing = cell * (1 << level);
        int capacity = 0;
        for (int i = 0; i < n*n; i++)
        {
            if (batch.Density[i] == 0 || (stand.Biomass[first+i] == 0 && batch.Previous[i] == 0 && batch.Target[i] == 0)) continue;
            // Evaluate the same solution as the vertex shader, even when
            // an edit interrupts a segment or two snapshots arrive together.
            float error = batch.Previous[i] - batch.Target[i];
            float drift = (batch.Velocity[i] + error) * t;
            float start = batch.Target[i] + (error + drift) * decay;
            float velocity = (batch.Velocity[i] - drift) * decay;
            if (batch.Target[i] == 0 && start < 0.0001f && Math.Abs(velocity) < 0.0001f)
                start = velocity = 0;
            batch.Velocity[i] = velocity;
            float fraction = Math.Max(0, (stand.Biomass[first+i] - threshold) / (1 - threshold));
            fraction *= Ecology.DisplayFit(d, first+i, d != stand.Species);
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
                float cos = MathF.Cos(angle) * scale, sin = MathF.Sin(angle) * scale;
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
        batch.Mesh.VisibleInstanceCount = count;
    }
}
