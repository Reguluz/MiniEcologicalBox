using System.Collections.Generic;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Data;
using InModifiedYear.Ecology;
using InModifiedYear.Modding;
using InModifiedYear.Simulation;
using ReefKind = InModifiedYear.Ecology.LowPolyBiotaMeshFactory.ReefKind;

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
    private bool _overlayVisible = true;

    internal void SetOverlayVisible(bool visible)
    {
        _overlayVisible = visible;
        _terrain?.SetShaderParameter("overlay_mode", visible ? CurrentOverlayMode : 0);
    }

    public ModRegistry<ContainerStyleDefinition> ContainerStyles { get; } = new();

    private MeshInstance3D? _tray;
    private ShaderMaterial? _terrain, _contour, _water;
    private ShaderMaterial? _reef;
    private readonly List<(MeshInstance3D Node, Mesh Full, Mesh Middle, Mesh Far)> _fields = [];
    private readonly List<MultiMeshInstance3D> _reefNodes = [];
    private int _detail;

    private void SelectGeometry()
    {
        if (_fields.Count == 0 || Pipeline == null) return;
        var camera = GetViewport().GetCamera3D();
        float distance = camera?.Position.Length() ?? 62;
        // Half-height of the visible plane at the orbit centre, normalized
        // to 1080p. Keep the dense grid for close-ups and narrow lenses.
        float halfHeight = camera?.Projection == Camera3D.ProjectionType.Orthogonal
            ? camera.Size * 0.5f
            : distance * Mathf.Tan(Mathf.DegToRad(camera?.Fov ?? 74) * 0.5f);
        float framing = halfHeight * 1080 / Mathf.Max(1, GetViewport().GetVisibleRect().Size.Y);
        // Hysteresis on both boundaries avoids swapping meshes on every
        // frame while orbit damping or the zoom wheel settles.
        int detail = distance > (_detail == 2 ? 69 : 76) && framing > (_detail == 2 ? 36 : 40) ? 2 :
            distance > (_detail >= 1 ? 46 : 52) && framing > (_detail >= 1 ? 25 : 30) ? 1 : 0;
        if (detail != _detail)
        {
            // Swap top, water and skirt together to preserve shared edge vertices.
            _detail = detail;
            foreach (var field in _fields)
                field.Node.Mesh = detail == 2 ? field.Far : detail == 1 ? field.Middle : field.Full;
        }
        foreach (var reef in _reefNodes)
            reef.Visible = Pipeline.DomainMeters * distance < 125000;
    }

    private MeshInstance3D? _guide;
    private ShaderMaterial? _guideMaterial;

    public void SetTutorial(Vector4 path, Vector2 radiusAndAlpha)
    {
        if (radiusAndAlpha.Y <= 0 || Pipeline?.IsInitialized != true)
        {
            _guide?.Hide();
            return;
        }
        if (_guide == null)
        {
            _guideMaterial = new ShaderMaterial
            {
                Shader = GD.Load<Shader>("res://Shaders/Spatial/tutorial.gdshader"), RenderPriority = 8
            };
            Pipeline.BindSurface(_guideMaterial);
            _guideMaterial.SetShaderParameter("world_size", Config!.WorldSize);
            _guide = new MeshInstance3D
            {
                Name = "TutorialPath", Mesh = new PlaneMesh { SubdivideWidth = 63, SubdivideDepth = 63 },
                MaterialOverride = _guideMaterial, ExtraCullMargin = Config.WorldSize,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(_guide);
        }
        _guideMaterial!.SetShaderParameter("guide_path", path);
        _guideMaterial.SetShaderParameter("guide_style", radiusAndAlpha);
        _guide.Show();
    }

    public void SetWeather(Vector4[] shadows, Vector4 light)
    {
        _terrain?.SetShaderParameter("cloud_shadows", shadows);
        _water?.SetShaderParameter("cloud_shadows", shadows);
        _terrain?.SetShaderParameter("storm_light", light);
        _water?.SetShaderParameter("storm_light", light);
    }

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
        int n = DioramaMeshBuilder.SurfaceSamples;
        float size = Config!.WorldSize;
        float thickness = Config.BaseThickness;
        TerrainShader ??= GD.Load<Shader>("res://Shaders/Spatial/terrain_surface.gdshader");
        StrataShader ??= GD.Load<Shader>("res://Shaders/Spatial/strata_cutaway.gdshader");
        WaterShader ??= GD.Load<Shader>("res://Shaders/Spatial/water_cutaway.gdshader");

        ShaderMaterial Field(string name, System.Func<int, ArrayMesh> build, Shader shader, bool water = false)
        {
            var material = new ShaderMaterial { Shader = shader };
            material.SetShaderParameter("state_geo_tex", Pipeline.GeoTexture);
            Pipeline.BindSurface(material);
            material.SetShaderParameter("base_thickness", thickness);
            var full = build(n);
            var instance = new MeshInstance3D { Name = name, Mesh = full, MaterialOverride = material };
            _fields.Add((instance, full, build((n - 1) / 2 + 1), build(385)));
            if (water)
            {
                instance.SortingOffset = 0.1f;
                instance.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            }
            AddChild(instance);
            return material;
        }

        _terrain = Field("TerrainSurface", resolution => DioramaMeshBuilder.BuildTerrainSurfaceMesh(resolution, size), TerrainShader);
        _terrain.SetShaderParameter("state_env_tex", Pipeline.EnvTexture);
        _terrain.SetShaderParameter("state_climate_tex", Pipeline.ClimateTexture);
        _terrain.SetShaderParameter("world_size", size);
        _terrain.SetShaderParameter("sea_level", Config.SeaLevel);
        if (Pipeline.PlantCover is { } cover) _terrain.SetShaderParameter("plant_cover", cover);
        _terrain.SetShaderParameter("substrates", TerrainDetail.Create());
        SetOverlayVisible(_overlayVisible);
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
                    VERTEX.y = surface_y(UV) + relief(UV) * water_depth(UV);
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
        Pipeline.BindSurface(_contour);
        _contour.SetShaderParameter("base_thickness", thickness);
        Field("StrataSkirt", resolution => DioramaMeshBuilder.BuildStrataSkirtMesh(resolution, size, thickness), StrataShader);
        var water = _water = Field("WaterVolume", resolution => DioramaMeshBuilder.BuildWaterVolumeMesh(resolution, size), WaterShader, true);
        water.SetShaderParameter("state_water_tex", Pipeline.WaterTexture);
        water.SetShaderParameter("current_tex", Pipeline.CurrentTexture);
        water.SetShaderParameter("state_env_tex", Pipeline.EnvTexture);
        water.SetShaderParameter("world_size", size);
        water.SetShaderParameter("state_climate_tex", Pipeline.ClimateTexture);

        // Opaque companions of the bed. Keep them outside WaterVolume so the
        // screen copy already contains their silhouettes and depths.
        _reef = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/Spatial/reef.gdshader") };
        Pipeline.BindSurface(_reef);
        _reef.SetShaderParameter("world_size", size);
        _reef.SetShaderParameter("base_thickness", thickness);
        _reef.SetShaderParameter("state_climate_tex", Pipeline.ClimateTexture);
        AddReef(ReefKind.Eelgrass, 680);
        AddReef(ReefKind.Coral, 95);
        AddReef(ReefKind.Turtle, 12);
    }

    private void AddReef(ReefKind kind, int count)
    {
        var mesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseCustomData = true, Mesh = LowPolyBiotaMeshFactory.ReefMesh(kind),
            InstanceCount = count * EcologySimulationSystem.Levels,
            CustomAabb = new(new(-36, -12, -36), new(72, 48, 72))
        };
        // Fixed metre anchors, thinned in the outer rings as the details
        // approach pixel size. Clusters leave broad stretches of sand visible.
        var random = new System.Random(741 + (int)kind);
        Vector2 Offset() => new(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f);
        Vector2 center = default;
        for (int i = 0; i < mesh.InstanceCount; i++)
        {
            int ring = i / count;
            float span = SimulationPipeline.BasinMeters * (1 << ring);
            if (i % count == 0 || kind == ReefKind.Turtle || random.NextSingle() < 0.26f)
            {
                do center = Offset() * span;
                while (ring > 0 && Mathf.Max(Mathf.Abs(center.X), Mathf.Abs(center.Y)) < span * 0.25f);
            }
            var p = center + Offset() * 7;
            mesh.SetInstanceTransform(i, Transform3D.Identity);
            mesh.SetInstanceCustomData(i, new Color(p.X, p.Y, random.NextSingle(), (int)kind));
        }
        var node = new MultiMeshInstance3D { Name = kind.ToString(), Multimesh = mesh, MaterialOverride = _reef,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(node);
        _reefNodes.Add(node);
    }

    private double _reefSeconds;
    private Vector2 _waveAxis;
    private bool _showCurrent;

    private static Vector2 WaveAxis(Vector2 previous, Vector2 current, Vector2 wind, float dt)
    {
        static bool Valid(Vector2 v) => v.LengthSquared() is > 1e-6f and < float.PositiveInfinity;
        Vector2 target = Valid(current) ? current.Normalized() :
            Valid(wind) ? wind.Normalized() : Vector2.Right;
        if (!Valid(previous)) return target;
        // Turn through 180 degrees without interpolating through a zero vector.
        float angle = previous.AngleTo(target);
        float step = Mathf.Min(1.4f * dt, Mathf.Abs(angle) * (1 - Mathf.Exp(-5 * dt)));
        return Mathf.Abs(angle) < 0.0001f ? target : previous.Rotated(Mathf.Sign(angle) * step).Normalized();
    }

    // Collapse times and strengths in render_foley.py, bracketed by the
    // last and first breakers of the neighbouring 26-second loops.
    private static readonly (double Time, float Strength)[] Breakers =
    [
        (22.49 - 26, .64f), (1.10, .94f), (3.62, .53f), (8.59, .78f),
        (12.38, 1f), (14.57, .48f), (19.28, .89f), (22.49, .64f), (26 + 1.10, .94f)
    ];

    private static Vector2 BreakerPhase(double seconds)
    {
        double t = seconds % 26;
        int i = 1;
        while (t >= Breakers[i].Time) i++;
        var a = Breakers[i - 1];
        var b = Breakers[i];
        float span = (float)(b.Time - a.Time);
        float u = (float)(t - a.Time) / span;
        float ease = u * u * (3 - 2 * u);
        // Hermite interpolation with the same speed at every arrival.
        return new(ease + .25f * span * (u - ease), Mathf.Lerp(a.Strength, b.Strength, ease));
    }

    public override void _Process(double delta)
    {
        SelectGeometry();
        if (_water != null && Pipeline?.Parameters is { } climate && GetParent() is GameBootstrap game)
        {
            bool showCurrent = _overlayVisible && (game.Scenario?.IsCreative == false ||
                game.ToolController?.ActiveTool?.KernelOpId == "current");
            if (_showCurrent != showCurrent)
            {
                _showCurrent = showCurrent;
                _water.SetShaderParameter("show_current", showCurrent);
            }
            Vector2 current = Mathf.Abs(Pipeline.CurrentStrength) > 0.001f
                ? Pipeline.LatestSnapshot?.DominantCurrent ?? Vector2.Zero : Vector2.Zero;
            _waveAxis = WaveAxis(_waveAxis, current, climate.WindDirection, (float)delta);
            _water.SetShaderParameter("wave_axis", _waveAxis);
            var wave = BreakerPhase(game.SurfTime);
            _water.SetShaderParameter("surf", new Vector4(wave.X, wave.Y,
                Mathf.SmoothStep(0, 2.5f, climate.WindSpeed), climate.BoundaryPolicyId == "core:open_sea" ? 1 : 0));
        }
        if (_reef != null && Pipeline?.Clock is { } clock)
        {
            _reefSeconds += delta * clock.SpeedMultiplier;
            float Angle(double rate) => (float)((_reefSeconds * rate) % System.Math.Tau);
            _reef.SetShaderParameter("reef_phase", new Vector3(Angle(.01), Angle(2.7), Angle(1.3)));
        }
    }

    public override void _ExitTree()
    {
        if (Pipeline != null) Pipeline.SnapshotUpdated -= CreateFields;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!_overlayVisible || @event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Tab or Key.F3 })
            return;

        CurrentOverlayMode = (CurrentOverlayMode + 1) % OverlayNames.Length;
        _terrain?.SetShaderParameter("overlay_mode", CurrentOverlayMode);
        EmitSignal(SignalName.OverlayModeChanged, CurrentOverlayMode, CurrentOverlayName);
        GetViewport().SetInputAsHandled();
    }
}
