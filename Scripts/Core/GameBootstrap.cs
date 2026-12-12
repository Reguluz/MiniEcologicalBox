using Godot;
using InModifiedYear.Camera;
using InModifiedYear.Data;
using InModifiedYear.Modding;

namespace InModifiedYear.Core;

public partial class GameBootstrap : Node3D
{
    [Export] public DioramaConfig? ActiveConfig { get; set; }
    [Export] public SimulationClock? SimClock { get; set; }
    [Export] public DioramaCameraController? CameraController { get; set; }
    [Export] public Label? StatusLabel { get; set; }
    [Export] public MeshInstance3D? PlaceholderSoilMesh { get; set; }
    [Export] public MeshInstance3D? PlaceholderTrayMesh { get; set; }

    public ModRegistry<DioramaConfig> Configs { get; } = new();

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

    private void UpdateHud()
    {
        if (StatusLabel == null || SimClock == null || CameraController == null)
            return;

        string speed = SimClock.IsPaused ? "暂停" : $"{SimClock.SpeedMultiplier}×";
        StatusLabel.Text =
            $"{speed}    ·    Tick {SimClock.TotalTicks}    ·    {SimClock.TotalSimTime:F2} s\n" +
            $"距离 {CameraController.Distance:F1} m    ·    俯角 {CameraController.PitchDeg:F1}°\n" +
            "空格 暂停 / 继续    1 2 3 变速\n" +
            "右键 / Shift + 中键 旋转\n" +
            "中键 / WASD / 方向键 平移\n" +
            "滚轮 缩放    R 复位";
    }
}
