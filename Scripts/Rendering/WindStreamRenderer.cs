using Godot;
using InModifiedYear.Simulation;
using InModifiedYear.Tools;

namespace InModifiedYear.Rendering;

public partial class WindStreamRenderer : MeshInstance3D
{
    [Export] public SimulationPipeline? Pipeline { get; set; }
    [Export] public DioramaToolController? Tools { get; set; }

    private ShaderMaterial? _material;
    private double _u, _v;
    private float _focus;

    public override void _Ready()
    {
        if (Pipeline?.Config is not { } config) return;
        // One static draw. Both sides of every strip share a wrapping center.
        using var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        var random = new System.Random(342);
        const int segments = 36;
        for (int i = 0; i < 132; i++)
        {
            var seed = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
            for (int j = 0; j <= segments; j++)
            {
                for (int side = 0; side < 2; side++)
                {
                    surface.SetUV(new Vector2((float)j / segments, side));
                    surface.AddVertex(seed);
                }
                if (j == segments) continue;
                int k = 2 * (i * (segments + 1) + j);
                surface.AddIndex(k);
                surface.AddIndex(k + 1);
                surface.AddIndex(k + 2);
                surface.AddIndex(k + 2);
                surface.AddIndex(k + 1);
                surface.AddIndex(k + 3);
            }
        }
        Mesh = surface.Commit();
        CastShadow = ShadowCastingSetting.Off;
        float size = config.WorldSize;
        CustomAabb = new(new(-size / 2, -config.BaseThickness, -size / 2),
            new(size, config.BaseThickness + 85 * config.HeightScale + 6, size));
        _material = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/Spatial/wind_stream.gdshader") };
        _material.SetShaderParameter("state_geo_tex", Pipeline.GeoTexture);
        _material.SetShaderParameter("state_water_tex", Pipeline.WaterTexture);
        Pipeline.BindSurface(_material);
        _material.SetShaderParameter("base_thickness", config.BaseThickness);
        _material.SetShaderParameter("world_size", size);
        MaterialOverride = _material;
    }

    public override void _Process(double delta)
    {
        if (_material == null || Pipeline?.Parameters is not { } p) return;
        Visible = Pipeline.IsInitialized;
        bool active = Tools?.ActiveTool?.KernelOpId == "wind";
        float dt = (float)delta;
        _focus = Mathf.MoveToward(_focus, active ? Tools!.IsPainting ? 1 : 0.72f : 0, dt * 4);
        var dir = p.GetNormalizedWindDirection();
        double step = delta * p.WindSpeed * (0.85 + 1.25 * _focus) / Pipeline.Config!.WorldSize;
        _u = (_u + dir.X * step) % 1;
        _v = (_v + dir.Y * step) % 1;
        _material.SetShaderParameter("offset_uv", new Vector2((float)_u, (float)_v).PosMod(1));
        _material.SetShaderParameter("direction", dir);
        _material.SetShaderParameter("intensity", _focus);
        _material.SetShaderParameter("strength", Mathf.Clamp(p.WindSpeed / 2, 0, 1));
    }

    public override void _ExitTree()
    {
        MaterialOverride = null;
        Mesh = null;
        _material = null;
    }
}
