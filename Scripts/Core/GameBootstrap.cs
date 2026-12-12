using Godot;
using InModifiedYear.Camera;
using InModifiedYear.Data;
using InModifiedYear.Modding;
using InModifiedYear.Rendering;
using InModifiedYear.Simulation;
using InModifiedYear.Tools;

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
    [Export] public DioramaRenderer? Renderer { get; set; }
    [Export] public DioramaToolController? ToolController { get; set; }
    [Export] public HBoxContainer? ToolDock { get; set; }

    public ModRegistry<DioramaConfig> Configs { get; } = new();
    public ModRegistry<SimulationParameters> SimulationConfigs { get; } = new();

    private string _gpuStats = "GPU 初始化中";
    private double _resetFeedback;
    private CameraAttributesPractical? _focus;

    public override void _Ready()
    {
        ActiveConfig ??= GD.Load<DioramaConfig>("res://Resources/Configs/DefaultDioramaConfig.tres")
            ?? new DioramaConfig { Id = "core:default_diorama", HeightScale = 0.25f };
        if (!Configs.Register(ActiveConfig, out string error))
        {
            GD.PushWarning($"Invalid diorama config: {error}");
            ActiveConfig = new DioramaConfig { Id = "core:default_diorama", HeightScale = 0.25f };
            Configs.Register(ActiveConfig, out _);
        }

        if (CameraController != null)
            CameraController.Config = ActiveConfig;

        if (Pipeline != null)
        {
            if (Pipeline.Parameters != null && !SimulationConfigs.Register(Pipeline.Parameters, out error))
                GD.PushWarning($"Invalid simulation parameters: {error}");
            Pipeline.SnapshotUpdated += OnSnapshotUpdated;
            Pipeline.SimulationReset += OnSimulationReset;
            if (Renderer != null && ToolDock != null)
                ToolController?.Initialize(Pipeline, Renderer, ToolDock);
        }

        _focus = CameraController?.GetNodeOrNull<Camera3D>("Camera3D")?.Attributes as CameraAttributesPractical;
        ProcessPriority = 1; // Update the HUD after the clock and camera.
        UpdateHud();
    }

    public override void _Process(double delta)
    {
        if (_resetFeedback > 0) _resetFeedback -= delta;
        if (_focus != null && CameraController != null)
        {
            // Keep the pivot in focus through the full orbit zoom range.
            _focus.DofBlurNearDistance = CameraController.Distance * 0.57f;
            _focus.DofBlurFarDistance = CameraController.Distance * 1.32f;
        }
        UpdateHud();
    }

    public override void _ExitTree()
    {
        if (Pipeline == null) return;
        Pipeline.SnapshotUpdated -= OnSnapshotUpdated;
        Pipeline.SimulationReset -= OnSimulationReset;
    }

    private void OnSimulationReset()
    {
        SimClock?.Reset();
        _gpuStats = "GPU 重置中";
        _resetFeedback = 1.5;
        UpdateHud();
    }

    public override void _Input(InputEvent @event)
    {
        // Stop-filtered HUD controls must not interrupt an orbit or pan crossing them.
        if (@event is InputEventMouseMotion motion &&
            (motion.ButtonMask & (MouseButtonMask.Right | MouseButtonMask.Middle)) != 0 &&
            GetViewport().GuiGetHoveredControl() != null)
            CameraController?._UnhandledInput(motion);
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
        // Bind only after the persistent display textures have received their initial RIDs.
        if (GeoPreview is { Texture: null }) GeoPreview.Texture = Pipeline.GeoTexture;
        if (WaterPreview is { Texture: null }) WaterPreview.Texture = Pipeline.WaterTexture;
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
        string feedback = _resetFeedback > 0 ? "  · 已重置地形" : string.Empty;
        string view = Renderer?.CurrentOverlayName ?? "纯净视图";
        StatusLabel.Text =
            $"{speed}  ·  Tick {SimClock.TotalTicks}  ·  {SimClock.TotalSimTime:F2} s{feedback}\n" +
            $"[Tab/F3] 视图: {view}\n" +
            "空格 暂停    1–3 变速    R 复位\n" +
            "右键 旋转    中键 平移    滚轮 缩放\n" +
            "F2 详情    Backspace 重置地形";
        if (DebugPanel?.Visible == true)
            StatusLabel.Text += $"\n距离 {CameraController.Distance:F1} m  ·  俯角 {CameraController.PitchDeg:F1}°\n{gpu}";
        else if (Pipeline?.IsInitialized != true)
            StatusLabel.Text += $"\n{gpu}";
    }
}
