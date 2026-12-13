using System.Collections.Generic;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Modding;
using InModifiedYear.Rendering;
using InModifiedYear.Simulation;

namespace InModifiedYear.Tools;

public partial class DioramaToolController : Node
{
    public ModRegistry<ToolDefinition> Tools { get; } = new();
    public ToolDefinition? ActiveTool { get; private set; }
    public float RadiusMeters { get; private set; }
    public bool Reverse => ActiveTool?.SupportsReverseMode == true && (_reverse != _alt);

    private readonly Dictionary<string, Button> _buttons = new();
    private SimulationPipeline _pipeline = null!;
    private DioramaRenderer _renderer = null!;
    private HBoxContainer _dock = null!;
    private Label _radius = null!;
    private Button _mode = null!;
    private Button _cooler = null!, _warmer = null!;
    private Label _temperature = null!;
    public bool IsPainting => _painting;
    private bool _windStarted;
    private Vector2 _initialWind;
    private float _initialSpeed;
    private float _initialTemperature;
    private const float MinTemperature = -8, MaxTemperature = 34;
    private ShaderMaterial? _terrain, _water;
    private bool _reverse, _alt, _painting, _visible;
    private Vector2 _startUv;

    private float DomainMeters => _pipeline.Config!.GridResolution * _pipeline.Parameters!.CellLength;

    public void Initialize(SimulationPipeline pipeline, DioramaRenderer renderer, HBoxContainer dock)
    {
        _pipeline = pipeline;
        _renderer = renderer;
        _dock = dock;
        _radius = dock.GetNode<Label>("Radius");
        _mode = dock.GetNode<Button>("Mode");
        _mode.Pressed += ToggleMode;
        var controls = dock.GetNode<HBoxContainer>("Temperature/Controls");
        _temperature = controls.GetNode<Label>("Reading");
        _cooler = controls.GetNode<Button>("Decrease");
        _warmer = controls.GetNode<Button>("Increase");
        _cooler.Pressed += Cool;
        _warmer.Pressed += Warm;
        foreach (var button in new[] { _cooler, _warmer })
        {
            var color = button == _cooler ? new Color("a9d5d6") : new Color("fba77d");
            button.AddThemeStyleboxOverride("normal", Pill(color));
            button.AddThemeStyleboxOverride("hover", Pill(color.Lightened(0.2f)));
            button.AddThemeStyleboxOverride("pressed", Pill(color.Darkened(0.1f)));
            button.AddThemeStyleboxOverride("disabled", Pill(new Color(color, 0.35f)));
        }
        _initialTemperature = pipeline.Parameters!.BaseTemperatureC;
        SetTemperature(_initialTemperature);
        _initialWind = pipeline.Parameters.WindDirection;
        _initialSpeed = pipeline.Parameters.WindSpeed;
        _pipeline.SimulationReset += ResetTools;
        foreach (string asset in new[] { "TectonicShift", "SeismicTremor", "PrevailingWind", "ClimateShift", "ArtificialReclamation" })
        {
            var tool = GD.Load<ToolDefinition>($"res://Resources/Tools/{asset}Tool.tres");
            string error = "missing definition";
            if (tool == null || !RegisterTool(tool, out error))
                GD.PushError($"Cannot register {asset}: {error}");
        }
        UpdateDock();
    }

    public bool RegisterTool(ToolDefinition tool, out string error)
    {
        if (!Tools.Register(tool, out error)) return false;
        string id = tool.Id;
        if (!_buttons.TryGetValue(id, out var button))
        {
            button = new Button
            {
                FocusMode = Control.FocusModeEnum.None, MouseFilter = Control.MouseFilterEnum.Stop,
                ToggleMode = true, CustomMinimumSize = new Vector2(92, 40)
            };
            button.Pressed += () => SelectTool(ActiveTool?.Id == id ? null : id);
            _buttons.Add(id, button);
            _dock.AddChild(button);
            _dock.MoveChild(button, _buttons.Count - 1);
        }
        button.Text = $"{tool.ShortcutKeyLabel}   {tool.DisplayName}";
        string hint = tool.KernelOpId switch
        {
            "tectonic" => "沿拖拽方向隆起山脊拦雨，反向下切成谷。",
            "seismic" => "震碎裸岩成土，陡坡可能滑落堵河。",
            "wind" => "轻拖转向增风，迎风坡多雨，背风坡升温变干。Alt 平息风力。",
            "climate" or "thermal_source" => "点按或涂抹让泉水渗出、局部融雪，反向只消散热源。",
            "reclamation" => "筑堤挡水阻盐，反向疏浚露出青灰裸岩。引浑水淤积或按 X 震岩成土，恢复生草。",
            _ => ""
        };
        button.TooltipText = tool.PrimaryModeLabel + (tool.SupportsReverseMode ? $"  /  Alt  {tool.SecondaryModeLabel}" : "")
            + (hint.Length > 0 ? $"\n{hint}" : "");
        button.AddThemeStyleboxOverride("normal", Pill(new Color(tool.AccentColor, 0.14f)));
        button.AddThemeStyleboxOverride("hover", Pill(new Color(tool.AccentColor, 0.4f)));
        button.AddThemeStyleboxOverride("pressed", Pill(tool.AccentColor));
        button.AddThemeStyleboxOverride("hover_pressed", Pill(tool.AccentColor.Lightened(0.1f)));
        if (ActiveTool?.Id == id) SelectTool(id);
        return true;
    }

    private static StyleBoxFlat Pill(Color color)
    {
        var style = new StyleBoxFlat { BgColor = color, ContentMarginLeft = 15, ContentMarginRight = 15 };
        style.SetCornerRadiusAll(20);
        return style;
    }

    public void SelectTool(string? id)
    {
        EndStroke();
        HideBrush();
        ActiveTool = id == null ? null : Tools.GetOrDefault(id);
        RadiusMeters = ActiveTool?.DefaultRadiusMeters ?? 0;
        _reverse = false;
        UpdateDock();
    }

    private void Cool() => SetTemperature(_pipeline.Parameters!.BaseTemperatureC - 1);
    private void Warm() => SetTemperature(_pipeline.Parameters!.BaseTemperatureC + 1);

    public void SetTemperature(float value)
    {
        value = Mathf.Clamp(value, MinTemperature, MaxTemperature);
        _pipeline.Parameters!.BaseTemperatureC = value;
        _temperature.Text = $"{value:0.#}°C";
        _cooler.Disabled = value <= MinTemperature;
        _warmer.Disabled = value >= MaxTemperature;
    }

    private void ResetTools()
    {
        EndStroke();
        _pipeline.Parameters!.WindDirection = _initialWind;
        _pipeline.Parameters.WindSpeed = _initialSpeed;
        SetTemperature(_initialTemperature);
    }

    private void ToggleMode()
    {
        _reverse = !_reverse;
        UpdateDock();
    }

    private void UpdateDock()
    {
        foreach (var (id, button) in _buttons)
            button.SetPressedNoSignal(ActiveTool?.Id == id);
        _radius.Text = ActiveTool == null ? "选择工具" : $"半径  {RadiusMeters:0.#} m";
        _mode.Disabled = ActiveTool?.SupportsReverseMode != true;
        _mode.Text = ActiveTool == null ? "观察模式" :
            Reverse ? ActiveTool.SecondaryModeLabel : ActiveTool.PrimaryModeLabel;
        _mode.TooltipText = _mode.Disabled ? "" : "点击切换模式，按住 Alt 临时反向";
    }

    private void ResizeBrush(float step)
    {
        if (ActiveTool == null) return;
        RadiusMeters = Mathf.Clamp(RadiusMeters + 2 * step, ActiveTool.MinRadiusMeters, ActiveTool.MaxRadiusMeters);
        UpdateDock();
    }

    public override void _Input(InputEvent @event)
    {
        if (_dock == null) return;
        // A release over a Control never reaches _UnhandledInput.
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } release)
        {
            if (_painting && !_windStarted && ActiveTool?.KernelOpId == "wind" && Pick(release.Position, out var uv))
                Apply(uv, 1f / 60);
            EndStroke();
        }
        if (@event is InputEventKey { Keycode: Key.Alt, Echo: false } key)
        {
            _alt = key.Pressed;
            UpdateDock();
        }
        if (ActiveTool != null && @event is InputEventMouseButton
            { CtrlPressed: true, Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel)
        {
            ResizeBrush(wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1);
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_dock == null) return;
        if (@event is InputEventKey { Pressed: true } key)
        {
            if (key.Keycode == Key.Escape && ActiveTool != null)
                SelectTool(null);
            else if (!key.CtrlPressed && !key.MetaPressed && key.Keycode is Key.Minus or Key.Equal)
            {
                if (key.Keycode == Key.Minus) Cool();
                else Warm();
            }
            else if (ActiveTool != null && key.Keycode is Key.Bracketleft or Key.Bracketright)
                ResizeBrush(key.Keycode == Key.Bracketright ? 1 : -1);
            else
            {
                if (key.Echo || key.CtrlPressed || key.MetaPressed) return;
                string shortcut = OS.GetKeycodeString(key.Keycode);
                foreach (var tool in Tools.All)
                {
                    if (tool.ShortcutKeyLabel != shortcut) continue;
                    SelectTool(tool.Id);
                    GetViewport().SetInputAsHandled();
                    return;
                }
                return;
            }
        }
        else if (ActiveTool != null && @event is InputEventMouseButton
            { ButtonIndex: MouseButton.Left, Pressed: true } click && Pick(click.Position, out _startUv))
        {
            _painting = !ActiveTool.IsSinglePulse;
            // A tap must clear the 1°C seep threshold even on a fast display.
            bool spring = ActiveTool.KernelOpId is "thermal_source" or "climate";
            Apply(_startUv, ActiveTool.IsSinglePulse ? 1 : spring ? 0.35f : 1f / 60);
        }
        else return;
        GetViewport().SetInputAsHandled();
    }

    private bool Pick(Vector2 screen, out Vector2 uv)
    {
        uv = default;
        var viewport = GetViewport();
        return _pipeline.IsInitialized && viewport.GuiGetHoveredControl() == null &&
            viewport.GetCamera3D() is { } camera &&
            DioramaRayPicker.TryPick(camera, screen, _pipeline.Config!, _pipeline.LatestSnapshot,
                ActiveTool?.KernelOpId == "reclamation", out _, out uv);
    }

    private void Apply(Vector2 uv, float dt)
    {
        var tool = ActiveTool!;
        Vector2 drag = tool.RequiresDragVector ? (uv - _startUv) * DomainMeters : Vector2.Zero;
        if (tool.KernelOpId == "wind" && !_windStarted)
        {
            if (!Reverse && drag.Length() < ToolStrokeCommand.WindDragMeters) return;
            // One initial impulse per gesture, independent of render frame rate.
            dt += Reverse ? 0.12f : 0.20f;
            _windStarted = true;
        }
        _pipeline.EnqueueToolStroke(new ToolStrokeRequest(tool.KernelOpId, uv, RadiusMeters,
            tool.StrengthPerSecond * dt, drag, Reverse, tool.IsSinglePulse, tool.FalloffExponent, tool.TargetHardness));
    }

    public override void _Process(double delta)
    {
        if (ActiveTool == null) return;
        if (!Pick(GetViewport().GetMousePosition(), out Vector2 uv))
        {
            HideBrush();
            EndStroke();
            return;
        }

        if (_painting && delta > 0) Apply(uv, Mathf.Min((float)delta, 0.1f));
        _terrain ??= _renderer.GetNodeOrNull<MeshInstance3D>("TerrainSurface")?.MaterialOverride as ShaderMaterial;
        _water ??= _renderer.GetNodeOrNull<MeshInstance3D>("WaterVolume")?.MaterialOverride as ShaderMaterial;
        if (_terrain == null || _water == null) return;
        Vector2 dir = _painting && ActiveTool.RequiresDragVector ? (uv - _startUv).Normalized() : Vector2.Zero;
        if (dir == Vector2.Zero && ActiveTool.KernelOpId == "wind")
            dir = _pipeline.Parameters!.GetNormalizedWindDirection();
        void Show(ShaderMaterial material)
        {
            material.SetShaderParameter("brush_active", true);
            material.SetShaderParameter("brush_uv", uv);
            material.SetShaderParameter("brush_radius_uv", RadiusMeters / DomainMeters);
            material.SetShaderParameter("brush_drag_dir", dir);
            material.SetShaderParameter("brush_color", ActiveTool.AccentColor);
        }
        Show(_terrain);
        Show(_water);
        _visible = true;
    }

    private void HideBrush()
    {
        if (!_visible) return;
        _terrain?.SetShaderParameter("brush_active", false);
        _water?.SetShaderParameter("brush_active", false);
        _visible = false;
    }

    private void EndStroke()
    {
        if (_painting) _pipeline.FinishToolStroke();
        _painting = _windStarted = false;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut && _dock != null)
        {
            EndStroke();
            _alt = false;
            UpdateDock();
        }
    }

    public override void _ExitTree()
    {
        if (_pipeline == null) return;
        _pipeline.SimulationReset -= ResetTools;
        _cooler.Pressed -= Cool;
        _warmer.Pressed -= Warm;
        _mode.Pressed -= ToggleMode;
        HideBrush();
    }
}
