using Godot;
using InModifiedYear.Data;
using InModifiedYear.Modding;
using InModifiedYear.Simulation;

namespace InModifiedYear.Rendering;

public partial class DioramaRenderer : Node3D
{
    [Export] public DioramaConfig? Config { get; set; }
    [Export] public SimulationPipeline? Pipeline { get; set; }
    [Export] public ContainerStyleDefinition? ContainerStyle { get; set; }
    [Export] public MeshInstance3D? Tabletop { get; set; }
    [Export] public Shader? TerrainShader { get; set; }
    [Export] public Shader? StrataShader { get; set; }
    [Export] public Shader? WaterShader { get; set; }

    [Signal] public delegate void OverlayModeChangedEventHandler(int mode, string modeName);

    private static readonly string[] OverlayNames = ["纯净视图", "湿度与盐度", "气温分布", "坡度与高程"];
    public int CurrentOverlayMode { get; private set; }
    public string CurrentOverlayName => OverlayNames[CurrentOverlayMode];
    public ModRegistry<ContainerStyleDefinition> ContainerStyles { get; } = new();

    private MeshInstance3D? _tray;
    private ShaderMaterial? _terrain, _contour;

    public void SetNiche(ImageTexture? map)
    {
        if (_terrain == null || _contour == null) return;
        _terrain.SetShaderParameter("niche_active", map != null);
        _terrain.NextPass = map == null ? null : _contour;
        if (map == null) return;
        _terrain.SetShaderParameter("niche_highlight_tex", map);
        _contour.SetShaderParameter("niche_highlight_tex", map);
    }

    public override void _Ready()
    {
        Config ??= Pipeline?.Config;
        if (Config == null || Pipeline == null || Config.GridResolution < 2 ||
            !float.IsFinite(Config.HeightScale) || Config.HeightScale <= 0 || !Config.Validate(out _))
        {
            GD.PushError("DioramaRenderer requires a valid config and simulation pipeline.");
            return;
        }

        ContainerStyle ??= GD.Load<ContainerStyleDefinition>("res://Resources/Containers/WoodenTrayStyle.tres");
        if (!ContainerStyles.Register(ContainerStyle, out string error))
        {
            GD.PushError($"Invalid container style: {error}");
            return;
        }

        var glass = GD.Load<ContainerStyleDefinition>("res://Resources/Containers/GlassTerrariumStyle.tres");
        if (!ContainerStyles.Register(glass, out error)) GD.PushWarning(error);

        _tray = new MeshInstance3D { Name = "ContainerTray" };
        AddChild(_tray);
        if (!ApplyContainerStyle(Config.ContainerStyleId))
            ApplyContainerStyle(ContainerStyle.Id);

        // Texture2DRD wrappers receive their persistent display RIDs on the first snapshot.
        if (Pipeline.IsInitialized)
            CreateFields(0);
        else
            Pipeline.SnapshotUpdated += CreateFields;
    }

    public bool ApplyContainerStyle(string id)
    {
        if (_tray == null || Config == null || !ContainerStyles.TryGet(id, out var style))
        {
            GD.PushWarning($"Unavailable container style: {id}");
            return false;
        }

        ContainerStyle = style;
        bool glass = style.WoodAlbedo.A < 1;
        _tray.Mesh = glass ? BuildGlass(Config, style) : DioramaMeshBuilder.BuildWoodenTrayMesh(Config, style);
        _tray.CastShadow = glass ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.On;
        if (Tabletop != null)
        {
            Tabletop.Position = Vector3.Down * (Config.BaseThickness + style.PlinthThickness + 0.02f);
            if (Tabletop.MaterialOverride is ShaderMaterial backdrop)
                backdrop.SetShaderParameter("footprint", Config.WorldSize / 2 + style.RimWidth);
        }
        return true;
    }

    private static ArrayMesh BuildGlass(DioramaConfig config, ContainerStyleDefinition style)
    {
        // Sweep a continuous rounded rectangle outside the square cutaway.
        float half = config.WorldSize / 2;
        float seat = -config.BaseThickness, rim = seat + style.RimLipHeight;
        var mesh = new ArrayMesh();
        using var surface = new SurfaceTool();
        Vector3 Point(int i, float radius, float y)
        {
            int corner = (i / 13) % 4;
            float angle = (corner + i % 13 / 12f) * Mathf.Pi / 2;
            return new Vector3((corner is 0 or 3 ? half : -half) + radius * Mathf.Cos(angle),
                y, (corner < 2 ? half : -half) + radius * Mathf.Sin(angle));
        }
        void Band(float r, float y, float nextR, float nextY)
        {
            for (int i = 0; i < 52; i++)
            {
                var a = Point(i, r, y);
                var b = Point(i + 1, r, y);
                var c = Point(i + 1, nextR, nextY);
                var d = Point(i, nextR, nextY);
                surface.SetNormal((b - a).Cross(d - a).Normalized());
                surface.AddVertex(a); surface.AddVertex(d); surface.AddVertex(c);
                surface.AddVertex(a); surface.AddVertex(c); surface.AddVertex(b);
            }
        }
        void Finish(Color color, float roughness)
        {
            if (color.A < 1)
            {
                var glass = new ShaderMaterial
                {
                    Shader = GD.Load<Shader>("res://Shaders/Spatial/glass.gdshader"),
                    RenderPriority = 1
                };
                glass.SetShaderParameter("glass", color);
                glass.SetShaderParameter("polish", roughness);
                surface.SetMaterial(glass);
            }
            else
                surface.SetMaterial(new StandardMaterial3D
                {
                    AlbedoColor = color, Roughness = roughness, CullMode = BaseMaterial3D.CullModeEnum.Disabled
                });
            surface.Commit(mesh);
        }
        float width = style.RimWidth;
        surface.Begin(Mesh.PrimitiveType.Triangles);
        Band(width, seat - style.PlinthThickness, width, seat);
        Band(width, seat, 0.01f, seat);
        Finish(style.InnerLinerAlbedo, 0.8f);

        // Irregular polished river stones set in the exposed liner.
        using var stone = new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 8, Rings = 4 };
        var rng = new System.Random(107);
        surface.Begin(Mesh.PrimitiveType.Triangles);
        for (int side = 0; side < 4; side++)
        for (float x = -half; x < half; x += 0.65f)
        {
            var center = new Vector3(x, seat, half + width * (0.24f + 0.39f * rng.NextSingle()));
            var basis = Basis.Identity.Scaled(new(0.56f + rng.NextSingle() * 0.4f, 0.55f, 0.74f));
            surface.AppendFrom(stone, 0, new Transform3D(basis, center).Rotated(Vector3.Up, side * Mathf.Pi / 2));
        }
        Finish(style.InnerLinerAlbedo.Lightened(0.46f), 0.48f);
        surface.Begin(Mesh.PrimitiveType.Triangles);
        Band(width, seat, width, rim);
        Finish(style.WoodAlbedo, style.Roughness);
        surface.Begin(Mesh.PrimitiveType.Triangles);
        foreach (float y in new[] { seat, rim })
        {
            Band(width, y - 0.13f, width, y);
            Band(width, y, width - 0.24f, y + 0.06f);
            Band(width - 0.24f, y + 0.06f, width - 0.24f, y - 0.13f);
        }
        Finish(new Color(style.WoodAlbedo, 0.82f), style.Roughness);
        return mesh;
    }

    private void CreateFields(long tick)
    {
        Pipeline!.SnapshotUpdated -= CreateFields;
        int n = Config!.GridResolution;
        float size = Config.WorldSize;
        float thickness = Config.BaseThickness;
        TerrainShader ??= GD.Load<Shader>("res://Shaders/Spatial/terrain_surface.gdshader");
        StrataShader ??= GD.Load<Shader>("res://Shaders/Spatial/strata_cutaway.gdshader");
        WaterShader ??= GD.Load<Shader>("res://Shaders/Spatial/water_cutaway.gdshader");

        ShaderMaterial Field(string name, ArrayMesh mesh, Shader shader, bool water = false)
        {
            var material = new ShaderMaterial { Shader = shader };
            material.SetShaderParameter("state_geo_tex", Pipeline.GeoTexture);
            material.SetShaderParameter("height_scale", Config.HeightScale);
            material.SetShaderParameter("base_thickness", thickness);
            var instance = new MeshInstance3D { Name = name, Mesh = mesh, MaterialOverride = material };
            if (water)
            {
                instance.SortingOffset = 0.1f;
                instance.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            }
            AddChild(instance);
            return material;
        }

        _terrain = Field("TerrainSurface", DioramaMeshBuilder.BuildTerrainSurfaceMesh(n, size), TerrainShader);
        _terrain.SetShaderParameter("state_water_tex", Pipeline.WaterTexture);
        _terrain.SetShaderParameter("state_env_tex", Pipeline.EnvTexture);
        _terrain.SetShaderParameter("state_climate_tex", Pipeline.ClimateTexture);
        _terrain.SetShaderParameter("world_size", size);
        _terrain.SetShaderParameter("sea_level", Config.SeaLevel);
        _terrain.SetShaderParameter("substrates", TerrainDetail.Create());
        _terrain.SetShaderParameter("overlay_mode", CurrentOverlayMode);
        // The ground wash is hidden by mature tree crowns. Trace its boundary
        // again above the canopy and water only while a row is hovered.
        _contour = new ShaderMaterial
        {
            RenderPriority = 3,
            Shader = new Shader { Code = """
                shader_type spatial;
                render_mode unshaded, depth_test_disabled, depth_draw_never, cull_back;
                #include "res://Shaders/Spatial/field_sampling.gdshaderinc"
                uniform sampler2D niche_highlight_tex : filter_linear, repeat_disable;
                uniform sampler2D state_water_tex : filter_linear, repeat_disable;

                void vertex() {
                    VERTEX.y = surface_y(UV) + height_scale * textureLod(state_water_tex, UV, 0.0).r;
                }
                void fragment() {
                    vec2 fit = texture(niche_highlight_tex, UV).rg;
                    float mask = max(fit.r, fit.g);
                    float edge = 1.0 - smoothstep(0.0, 0.18, abs(mask - 0.5));
                    vec3 ink = mix(vec3(1.0, 0.48, 0.045), vec3(0.04, 1.0, 0.28), smoothstep(0.0, 0.45, fit.r));
                    ALBEDO = ink + edge * vec3(0.24);
                    ALPHA = 0.19 * mask + 0.83 * edge;
                }
                """ }
        };
        _contour.SetShaderParameter("state_geo_tex", Pipeline.GeoTexture);
        _contour.SetShaderParameter("state_water_tex", Pipeline.WaterTexture);
        _contour.SetShaderParameter("height_scale", Config.HeightScale);
        _contour.SetShaderParameter("base_thickness", thickness);
        Field("StrataSkirt", DioramaMeshBuilder.BuildStrataSkirtMesh(n, size, thickness), StrataShader);
        var water = Field("WaterVolume", DioramaMeshBuilder.BuildWaterVolumeMesh(n, size), WaterShader, true);
        water.SetShaderParameter("state_water_tex", Pipeline.WaterTexture);
        water.SetShaderParameter("state_env_tex", Pipeline.EnvTexture);
        water.SetShaderParameter("world_size", size);
        water.SetShaderParameter("state_climate_tex", Pipeline.ClimateTexture);
    }

    public override void _ExitTree()
    {
        if (Pipeline != null) Pipeline.SnapshotUpdated -= CreateFields;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Tab or Key.F3 })
            return;

        CurrentOverlayMode = (CurrentOverlayMode + 1) % OverlayNames.Length;
        _terrain?.SetShaderParameter("overlay_mode", CurrentOverlayMode);
        EmitSignal(SignalName.OverlayModeChanged, CurrentOverlayMode, CurrentOverlayName);
        GetViewport().SetInputAsHandled();
    }
}
