using System.Linq;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Simulation;
using InModifiedYear.Tools;

namespace InModifiedYear.Camera;

public partial class DioramaCameraController : Node3D
{
    [Export] public DioramaConfig? Config { get; set; }
    internal SimulationPipeline? Pipeline { get; set; }

    [ExportGroup("Orbit")]
    [Export] public float MinPitchDeg { get; set; } = 18.0f;
    [Export] public float MaxPitchDeg { get; set; } = 78.0f;
    [Export] public float InitialPitchDeg { get; set; } = 42.0f;
    [Export] public float InitialYawDeg { get; set; } = 45.0f;
    [Export] public float RotationSensitivity { get; set; } = 0.25f;
    [Export] public float RotationDamping { get; set; } = 15.0f;

    [ExportGroup("Zoom")]
    [Export] public float MinDistance { get; set; } = 1.25f;
    [Export] public float MaxDistance { get; set; } = 115.0f;
    [Export] public float InitialDistance { get; set; } = 62.0f;
    [Export] public float ZoomSensitivity { get; set; } = 0.12f;
    [Export] public float ZoomDamping { get; set; } = 12.0f;

    [ExportGroup("Pan")]
    [Export] public float PanSpeed { get; set; } = 0.55f;
    [Export] public float DragSensitivity { get; set; } = 1.0f;
    [Export] public float PanDamping { get; set; } = 14.0f;

    public float Distance { get; private set; }
    public float PitchDeg { get; private set; }

    private Camera3D _camera = null!;
    private Vector3 _targetPosition;
    private float _targetYaw;
    private float _targetPitchDeg;
    private float _targetDistance;
    private float _yaw, _baseFov, _baseFar;

    public override void _Ready()
    {
        _camera = GetChildren().OfType<Camera3D>().FirstOrDefault()
            ?? new Camera3D { Name = "Camera3D", Fov = 74 };
        if (_camera.GetParent() == null)
            AddChild(_camera);
        _camera.Current = true;
        _baseFov = _camera.Fov;
        _baseFar = _camera.Far;

        ResetView();
        Position = _targetPosition;
        _yaw = _targetYaw;
        PitchDeg = _targetPitchDeg;
        Distance = _targetDistance;
        ApplyOrbit();
    }

    public void ResetView()
    {
        _targetPosition = Vector3.Zero;
        _targetYaw = Mathf.DegToRad(InitialYawDeg);
        _targetPitchDeg = Mathf.Clamp(InitialPitchDeg, MinPitchDeg, MaxPitchDeg);
        _targetDistance = Mathf.Clamp(InitialDistance, MinDistance, MaxDistance);
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        var input = new Vector2(
            Axis(Key.D, Key.Right) - Axis(Key.A, Key.Left),
            Axis(Key.S, Key.Down) - Axis(Key.W, Key.Up));
        float macro = 1 - Mathf.SmoothStep(1.25f, 6, Distance);
        if (input != Vector2.Zero)
            Pan(input.Normalized() * (PanSpeed * Distance * dt * (1 - 0.32f * macro)));

        float rotationWeight = 1 - Mathf.Exp(-RotationDamping * dt);
        _yaw = Mathf.LerpAngle(_yaw, _targetYaw, rotationWeight);
        PitchDeg = Mathf.Lerp(PitchDeg, _targetPitchDeg, rotationWeight);
        Distance = Mathf.Lerp(Distance, _targetDistance, 1 - Mathf.Exp(-ZoomDamping * dt));
        Position = Position.Lerp(_targetPosition with { Y = Position.Y }, 1 - Mathf.Exp(-PanDamping * (1 + 0.35f * macro) * dt));
        ApplyOrbit(dt);
    }

    private static int Axis(Key letter, Key arrow) =>
        Input.IsKeyPressed(letter) || Input.IsKeyPressed(arrow) ? 1 : 0;

    private void ApplyOrbit(float dt = 0)
    {
        float pitch = Mathf.DegToRad(PitchDeg);
        Rotation = new Vector3(-pitch, _yaw, 0);
        _camera.Position = Vector3.Back * Distance;
        // Frame the near corner of the tray at the overview distance. Recenter for close inspection.
        float overview = Mathf.SmoothStep(18, InitialDistance, Distance);
        float close = Mathf.SmoothStep(1.25f, 4, Distance);
        _camera.Near = 0.015f + 0.01f * close + 0.075f * Mathf.SmoothStep(4, 18, Distance);
        // Retain the 330-unit backdrop roof and outer corners in macro views.
        _camera.Far = Mathf.Lerp(Mathf.Min(500, _baseFar), _baseFar, close);
        float offset = 0.3f * InitialDistance * Mathf.Min(1, InitialDistance / Distance);
        // At a steep overview angle the far rim would disappear behind
        // the chapter bar. Keep zoomed inspection at the authored lens.
        float overhead = Mathf.SmoothStep(39, 72, PitchDeg) * overview;
        _camera.Fov = Mathf.Min(120, _baseFov + 12 * overhead);
        _camera.VOffset = -offset * Mathf.Sin(2 * pitch) * overview
            * (1 - 0.23f * Mathf.SmoothStep(37, 53, PitchDeg) * overview);
        FollowSurface(dt);
    }

    private void FollowSurface(float dt)
    {
        if (Pipeline is not { LatestSnapshot: { } snapshot, Config: { } config } pipe) return;
        float size = config.WorldSize;
        float Height(Vector3 point) => DioramaRayPicker.SurfaceHeight(snapshot, point, size,
            -config.BaseThickness, pipe.DisplayHeightScale, pipe.DomainMeters, true);

        float follow = 1 - Mathf.SmoothStep(18, 36, Distance);
        float target = follow > 0 ? Height(Position) * follow : 0;
        float macro = 1 - Mathf.SmoothStep(1.25f, 6, Distance);
        float y = Mathf.Lerp(Position.Y, target, 1 - Mathf.Exp(-(14 + 6 * macro) * dt));
        // Include the optical offset. Lift immediately over ridges, ease back down
        // once clear. Sample half a summary cell around the lens for steep slopes.
        Vector3 eye = Position + Basis.Z * Distance + Basis.Y * _camera.VOffset;
        float radius = size * 0.5f / snapshot.Resolution;
        if (Mathf.Max(Mathf.Abs(eye.X), Mathf.Abs(eye.Z)) <= size * 0.5f + radius)
        {
            Vector3 x = Vector3.Right * radius, z = Vector3.Back * radius;
            float top = Mathf.Max(Height(eye), Mathf.Max(
                Mathf.Max(Height(eye - x), Height(eye + x)), Mathf.Max(Height(eye - z), Height(eye + z))));
            // Block averages miss narrow ridges. Anticipate adjacent peaks
            // smoothly before the near plane crosses the next cell boundary.
            if (macro > 0 && snapshot.SurfacePeaks.Length > 0)
            {
                int n = snapshot.Resolution;
                var cell = (new Vector2(eye.X, eye.Z) / size + Vector2.One * 0.5f) * n;
                float scale = DioramaRayPicker.Relief(eye, size, pipe.DisplayHeightScale, pipe.DomainMeters);
                float influence = 1 - Mathf.SmoothStep(4, 6, Distance);
                float average = top;
                for (int row = (int)cell.Y - 1; row <= (int)cell.Y + 1; row++)
                for (int col = (int)cell.X - 1; col <= (int)cell.X + 1; col++)
                {
                    float gap = Mathf.Max(Mathf.Abs(cell.X - col - 0.5f), Mathf.Abs(cell.Y - row - 0.5f));
                    float weight = influence * (1 - Mathf.SmoothStep(0.61f, 1.45f, gap));
                    float peak = snapshot.SurfacePeaks[snapshot.GetCellIndex(col, row)] * scale;
                    top = Mathf.Max(top, Mathf.Lerp(average, peak, weight));
                }
            }
            // The highest wave plus two near planes fits below the lens
            // even at the minimum orbit and 18-degree pitch on flat water.
            float clearance = Mathf.Lerp(0.55f, 0.27f, macro) + 2 * _camera.Near;
            y = Mathf.Max(y, top + clearance - (eye.Y - Position.Y));
        }
        Position = Position with { Y = y };
    }

    private void Pan(Vector2 movement)
    {
        Vector3 right = Basis.X;
        Vector3 back = right.Cross(Vector3.Up);
        _targetPosition += right * movement.X + back * movement.Y;
        float limit = (Config?.WorldSize ?? 64.0f) * 0.45f;
        _targetPosition = _targetPosition.Clamp(-Vector3.One * limit, Vector3.One * limit);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventKey { Keycode: Key.R, Pressed: true, Echo: false }:
                ResetView();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel:
                float direction = wheel.ButtonIndex == MouseButton.WheelUp ? -1 : 1;
                float amount = wheel.Factor > 0 ? wheel.Factor : 1;
                float sensitivity = ZoomSensitivity * (0.38f + 0.17f * Mathf.SmoothStep(1.25f, 4, _targetDistance)
                    + 0.45f * Mathf.SmoothStep(4, 18, _targetDistance));
                _targetDistance = Mathf.Clamp(_targetDistance * Mathf.Exp(direction * amount * sensitivity),
                    MinDistance, MaxDistance);
                break;
            case InputEventMouseMotion motion:
                bool middle = (motion.ButtonMask & MouseButtonMask.Middle) != 0;
                if ((motion.ButtonMask & MouseButtonMask.Right) != 0 || (middle && motion.ShiftPressed))
                {
                    _targetYaw -= Mathf.DegToRad(motion.Relative.X * RotationSensitivity);
                    _targetPitchDeg = Mathf.Clamp(_targetPitchDeg + motion.Relative.Y * RotationSensitivity,
                        MinPitchDeg, MaxPitchDeg);
                }
                else if (middle)
                {
                    float height = Mathf.Max(1, GetViewport().GetVisibleRect().Size.Y);
                    float scale = 2 * Distance * Mathf.Tan(Mathf.DegToRad(_camera.Fov * 0.5f)) / height;
                    Pan(-motion.Relative * (scale * DragSensitivity));
                }
                else
                    return;
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }
}
