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
    private ShaderMaterial? _terrain;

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
        _tray.Mesh = DioramaMeshBuilder.BuildWoodenTrayMesh(Config, style);
        if (Tabletop != null)
            Tabletop.Position = Vector3.Down * (Config.BaseThickness + style.PlinthThickness + 0.02f);
        return true;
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
        _terrain.SetShaderParameter("state_climate_tex", Pipeline.ClimateTexture);
        _terrain.SetShaderParameter("world_size", size);
        _terrain.SetShaderParameter("sea_level", Config.SeaLevel);
        _terrain.SetShaderParameter("substrates", TerrainDetail.Create());
        _terrain.SetShaderParameter("overlay_mode", CurrentOverlayMode);
        Field("StrataSkirt", DioramaMeshBuilder.BuildStrataSkirtMesh(n, size, thickness), StrataShader);
        var water = Field("WaterVolume", DioramaMeshBuilder.BuildWaterVolumeMesh(n, size), WaterShader, true);
        water.SetShaderParameter("state_water_tex", Pipeline.WaterTexture);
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
