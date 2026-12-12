using Godot;
using InModifiedYear.Camera;
using InModifiedYear.Data;
using InModifiedYear.Modding;
using InModifiedYear.Simulation;

namespace InModifiedYear.Core;

public partial class GameBootstrap : Node3D
{
    [Export] public DioramaConfig? ActiveConfig { get; set; }
    [Export] public SimulationClock? SimClock { get; set; }
    [Export] public SimulationPipeline? Pipeline { get; set; }
    [Export] public DioramaCameraController? CameraController { get; set; }
    [Export] public Label? StatusLabel { get; set; }
    [Export] public Control? DebugPanel { get; set; }
    [Export] public TextureRect? GeoPreview { get; set; }
    [Export] public TextureRect? WaterPreview { get; set; }
    [Export] public MeshInstance3D? PlaceholderSoilMesh { get; set; }
    [Export] public MeshInstance3D? PlaceholderTrayMesh { get; set; }

    public ModRegistry<DioramaConfig> Configs { get; } = new();
    public ModRegistry<SimulationParameters> SimulationConfigs { get; } = new();

    private string _gpuStats = string.Empty;

    public override void _Ready()
    {
        ActiveConfig ??= GD.Load<DioramaConfig>("res://Resources/Configs/DefaultDioramaConfig.tres")
            ?? new DioramaConfig { Id = "core:default_diorama" };
        if (!Configs.Register(ActiveConfig, out string error))
        {
            GD.PushWarning($"Invalid diorama config: {error}");
            ActiveConfig = new DioramaConfig { Id = "core:default_diorama" };
            Configs.Register(ActiveConfig, out _);
        }

        if (CameraController != null)
            CameraController.Config = ActiveConfig;

        if (Pipeline != null)
        {
            if (Pipeline.Parameters != null && !SimulationConfigs.Register(Pipeline.Parameters, out error))
                GD.PushWarning($"Invalid simulation parameters: {error}");
            Pipeline.SnapshotUpdated += OnSnapshotUpdated;
            if (GeoPreview != null) GeoPreview.Texture = Pipeline.GeoTexture;
            if (WaterPreview != null) WaterPreview.Texture = Pipeline.WaterTexture;
        }

        // Keep the soil surface at y = 0. The lower third of the cross section is wood.
        float width = ActiveConfig.WorldSize;
        float trayHeight = ActiveConfig.BaseThickness / 3;
        float soilHeight = ActiveConfig.BaseThickness - trayHeight;
        FitBox(PlaceholderSoilMesh, width, soilHeight, 0);
        FitBox(PlaceholderTrayMesh, width + 2, trayHeight, -soilHeight);
        if (PlaceholderTrayMesh != null && trayHeight == 0)
            PlaceholderTrayMesh.Hide();
        if (PlaceholderTrayMesh?.GetNodeOrNull<Node3D>("Tabletop") is { } tabletop)
            tabletop.Position = Vector3.Down * (trayHeight * 0.5f + 0.02f);

        ProcessPriority = 1; // Update the HUD after the clock and camera.
        UpdateHud();
    }

    private static void FitBox(MeshInstance3D? node, float width, float height, float top)
    {
        if (node?.Mesh is not BoxMesh box)
            return;

        box.Size = new Vector3(width, height, width);
        node.Position = Vector3.Up * (top - height * 0.5f);
    }

    public override void _Process(double delta) => UpdateHud();

    public override void _ExitTree()
    {
        if (Pipeline != null)
            Pipeline.SnapshotUpdated -= OnSnapshotUpdated;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (DebugPanel != null && @event is InputEventKey { Keycode: Key.F2, Pressed: true, Echo: false })
        {
            DebugPanel.Visible = !DebugPanel.Visible;
            GetViewport().SetInputAsHandled();
        }
    }

    private void OnSnapshotUpdated(long tickIndex)
    {
        if (Pipeline?.LatestSnapshot is not { } snapshot) return;
        _gpuStats =
            $"GPU 就绪    ·    快照 {tickIndex}\n" +
            $"海拔 {snapshot.MinElevation:F1} ~ {snapshot.MaxElevation:F1} m    ·    均温 {snapshot.MeanTemperatureC:F1} °C\n" +
            $"湿润 {snapshot.WetCellCount} 格    ·    积雪 {snapshot.SnowCellCount} 格";
        UpdateHud();
    }

    private void UpdateHud()
    {
        if (StatusLabel == null || SimClock == null || CameraController == null)
            return;

        string speed = SimClock.IsPaused ? "暂停" : $"{SimClock.SpeedMultiplier}×";
        string gpu = Pipeline?.IsInitialized == true ? _gpuStats :
            Pipeline?.IsInitializing == true ? "GPU 初始化中" : "GPU 不可用";
        StatusLabel.Text =
            $"{speed}    ·    Tick {SimClock.TotalTicks}    ·    {SimClock.TotalSimTime:F2} s\n" +
            $"距离 {CameraController.Distance:F1} m    ·    俯角 {CameraController.PitchDeg:F1}°\n" +
            $"{gpu}\n" +
            "空格 暂停 / 继续    1 2 3 变速\n" +
            "右键 / Shift + 中键 旋转\n" +
            "中键 / WASD / 方向键 平移\n" +
            "滚轮 缩放    R 复位\n" +
            "F2 纹理预览    Backspace 重置地形";
    }
}
