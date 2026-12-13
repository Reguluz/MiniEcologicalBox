using Godot;
using InModifiedYear.Simulation;

namespace InModifiedYear.Rendering;

// Two fixed draws. Each quad owns a column on the board, a phase and a
// threshold. Climate changes vary visibility without re-seeding particles.
public partial class WeatherRenderer : Node3D
{
    [Export] public SimulationPipeline? Pipeline { get; set; }
    private readonly ShaderMaterial[] _materials = new ShaderMaterial[2];

    public override void _Ready()
    {
        Visible = false;
        if (Pipeline?.Config is not { } config) return;
        var random = new System.Random(259);
        var quad = new QuadMesh();
        var shader = GD.Load<Shader>("res://Shaders/Spatial/weather.gdshader");
        float size = config.WorldSize;
        for (int i = 0; i < _materials.Length; i++)
        {
            bool mist = i == 1;
            int count = mist ? 1152 : 61440;
            var mesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseCustomData = true, Mesh = quad, InstanceCount = count,
                CustomAabb = new(new(-size / 2 - 3, -config.BaseThickness, -size / 2 - 3),
                    new(size + 6, config.BaseThickness + 85 * config.HeightScale + 8, size + 6))
            };
            var data = new float[count * 16];
            for (int j = 0; j < data.Length; j += 16)
            {
                data[j] = data[j+5] = data[j+10] = 1;
                for (int k = 12; k < 16; k++) data[j+k] = random.NextSingle();
            }
            mesh.Buffer = data;
            var material = _materials[i] = new ShaderMaterial { Shader = shader, RenderPriority = mist ? 1 : 2 };
            material.SetShaderParameter("state_geo_tex", Pipeline.GeoTexture);
            material.SetShaderParameter("state_water_tex", Pipeline.WaterTexture);
            material.SetShaderParameter("weather_tex", Pipeline.WeatherTexture);
            material.SetShaderParameter("environment_tex", Pipeline.EnvTexture);
            material.SetShaderParameter("height_scale", config.HeightScale);
            material.SetShaderParameter("base_thickness", config.BaseThickness);
            material.SetShaderParameter("world_size", size);
            material.SetShaderParameter("mist", mist);
            AddChild(new MultiMeshInstance3D
            {
                Name = mist ? "Mist" : "Precipitation", Multimesh = mesh, MaterialOverride = material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
    }

    public override void _Process(double delta)
    {
        if (Pipeline?.Parameters is not { } p) return;
        Visible = Pipeline.IsInitialized;
        if (!Visible) return;
        var wind = p.GetNormalizedWindDirection() * p.WindSpeed;
        foreach (var material in _materials) material.SetShaderParameter("wind", wind);
    }
}
