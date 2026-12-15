using System.Collections.Generic;
using System.Linq;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Modding;
using InModifiedYear.Rendering;
using InModifiedYear.Simulation;

namespace InModifiedYear.Tools;

public partial class DioramaToolController : Node
{
    public ModRegistry<ToolDefinition> Tools { get; } = new();
    public ModRegistry<ToolCategoryDefinition> Categories { get; } = new();
    public string CategoryId { get; private set; } = "";
    private readonly Dictionary<string, Button> _tabs = new();
    private string[] _recommended = [];
    private bool _viewing;
    private ToolDefinition? _selected;
    public ToolDefinition? ActiveTool => _viewing ? null : _selected;
    public float RadiusMeters { get; private set; }
    public bool Reverse => ActiveTool?.SupportsReverseMode == true && (_reverse != _alt);

    private readonly Dictionary<string, Button> _buttons = new();
    private SimulationPipeline _pipeline = null!;
    private DioramaRenderer _renderer = null!;
    private HBoxContainer _dock = null!;
    private Label _radius = null!;
    private Button _mode = null!;
    public bool IsPainting => _painting;
    public event System.Action<string, bool, Vector2, Vector2, float>? StrokeApplied;
    private readonly Panel[] _halos = [new(), new()];
    private string? _guidedTool;

    public void GuideTool(string? id)
    {
        if (_guidedTool == id) return;
        _guidedTool = id;
        UpdateDock();
        foreach (var halo in _halos) halo.Hide();
        if (id == null || !Tools.TryGet(id, out var tool)) return;
        for (int i = 0; i < _halos.Length; i++)
        {
            var halo = _halos[i];
            var button = i == 0 ? _tabs[tool.CategoryId] : _buttons[id];
            if (halo.GetParent() == null) button.AddChild(halo);
            else halo.Reparent(button, false);
            halo.MouseFilter = Control.MouseFilterEnum.Ignore;
            halo.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            var style = Pill(new Color("fff0a42a"));
            style.SetBorderWidthAll(3);
            style.BorderColor = new Color("df922e");
            style.ShadowColor = new Color("ffbd4e8c");
            style.ShadowSize = 6;
            halo.AddThemeStyleboxOverride("panel", style);
            halo.Show();
        }
    }
    private bool _dragStarted;
    private ShaderMaterial? _terrain, _water;
    private bool _reverse, _alt, _painting, _visible;
    private Vector2 _startUv;

    private float DomainMeters => _pipeline.DomainMeters;

    public void Initialize(SimulationPipeline pipeline, DioramaRenderer renderer, HBoxContainer dock)
    {
        _pipeline = pipeline;
        _renderer = renderer;
        _dock = dock;
        dock.MouseForcePassScrollEvents = false;
        dock.GetParent<Control>().MouseForcePassScrollEvents = false;
        _radius = dock.GetNode<Label>("Radius");
        _mode = dock.GetNode<Button>("Mode");
        _mode.Pressed += ToggleMode;
        _pipeline.SimulationReset += ResetTools;
        // PICO keeps the merged sandbox in observation mode even with its HUD visible.
        _dock.GetParent<Control>().Hide();
        _viewing = true;
        const string categories = "res://Resources/ToolCategories/";
        foreach (var file in ResourceLoader.ListDirectory(categories).Order(System.StringComparer.Ordinal))
        {
            if (!file.EndsWith(".tres")) continue;
            var category = GD.Load<ToolCategoryDefinition>(categories + file);
            if (category == null || !Categories.Register(category, out _)) continue;
            var tab = new Button
            {
                Text = category.DisplayName, TooltipText = category.Description, ToggleMode = true,
                FocusMode = Control.FocusModeEnum.None, MouseFilter = Control.MouseFilterEnum.Stop,
                CustomMinimumSize = new(74, 40)
            };
            tab.AddThemeStyleboxOverride("normal", Pill(new Color("ebe7d9")));
            tab.AddThemeStyleboxOverride("pressed", Pill(new Color("93caac")));
            tab.AddThemeStyleboxOverride("hover_pressed", Pill(new Color("a4d4b8")));
            tab.Pressed += () => SelectCategory(category.Id);
            _tabs.Add(category.Id, tab);
            _dock.AddChild(tab);
            _dock.MoveChild(tab, _tabs.Count - 1);
        }
        CategoryId = Categories.All.First().Id;
        const string tools = "res://Resources/Tools/";
        foreach (var file in ResourceLoader.ListDirectory(tools).Order(System.StringComparer.Ordinal))
        {
            if (!file.EndsWith(".tres")) continue;
            var tool = GD.Load<ToolDefinition>(tools + file);
            string error = "missing definition";
            if (tool == null || !RegisterTool(tool, out error))
                GD.PushError($"Cannot register {file}: {error}");
        }
        UpdateDock();
    }

    public void Recommend(string[] ids)
    {
        _recommended = ids;
        SelectCategory(ids.Length > 0 && Tools.TryGet(ids[0], out var tool)
            ? tool.CategoryId : Categories.All.First().Id);
    }

    private void SelectCategory(string id)
    {
        CategoryId = id;
        SelectTool(null);
    }

    public bool RegisterTool(ToolDefinition tool, out string error)
    {
        if (!Categories.TryGet(tool.CategoryId, out _))
        {
            error = $"Unknown category {tool.CategoryId}";
            return false;
        }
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
            _dock.MoveChild(button, _tabs.Count + _buttons.Count - 1);
        }
        string hint = tool.Description;
        button.Visible = tool.CategoryId == CategoryId;
        button.Text = $"{tool.ShortcutKeyLabel}   {tool.DisplayName}";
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
        _selected = id == null ? null : Tools.GetOrDefault(id);
        if (_selected != null) CategoryId = _selected.CategoryId;
        RadiusMeters = _selected?.DefaultRadiusMeters ?? 0;
        _reverse = false;
        UpdateDock();
    }

    private void ResetTools()
    {
        EndStroke();
        _alt = false;
    }

    internal void SetViewing(bool viewing)
    {
        // Never resume a held stroke. Keep the selected tool, radius and mode.
        EndStroke();
        HideBrush();
        _viewing = viewing;
        _alt = !viewing && Input.IsKeyPressed(Key.Alt);
        UpdateDock();
    }

    private void ToggleMode()
    {
        _reverse = !_reverse;
        UpdateDock();
    }

    private void UpdateDock()
    {
        foreach (var (id, tab) in _tabs)
        {
            tab.SetPressedNoSignal(CategoryId == id);
            bool suggested = _recommended.Any(key => Tools.GetOrDefault(key)?.CategoryId == id);
            tab.Text = Categories.GetOrDefault(id)!.DisplayName + (suggested ? " •" : "");
        }
        foreach (var (id, button) in _buttons)
        {
            var tool = Tools.GetOrDefault(id)!;
            button.Visible = tool.CategoryId == CategoryId || _guidedTool == id;
            string mark = _recommended.Contains(id) ? "★ " : "";
            button.Text = $"{mark}{tool.ShortcutKeyLabel}  {tool.DisplayName}";
            button.SetPressedNoSignal(ActiveTool?.Id == id);
        }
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
        if (_viewing || _dock == null) return;
        // A release over a Control never reaches _UnhandledInput.
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } release)
        {
            if (_painting && !_dragStarted && ActiveTool?.KernelOpId is ("wind" or "current") && Pick(release.Position, out var uv))
                Apply(uv, 1f / 60);
            EndStroke();
        }
        if (@event is InputEventKey { Keycode: Key.Alt, Echo: false } key)
        {
            _alt = key.Pressed;
            UpdateDock();
        }
        if (ActiveTool != null && GetViewport().GuiGetHoveredControl() == null && @event is InputEventMouseButton
            { CtrlPressed: true, Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel)
        {
            ResizeBrush(wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1);
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_viewing || _dock == null) return;
        if (@event is InputEventKey { Pressed: true } key)
        {
            if (key.Keycode == Key.Escape && ActiveTool != null)
                SelectTool(null);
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
        else if (ActiveTool != null && GetViewport().GuiGetHoveredControl() == null && @event is InputEventMouseButton
            { ButtonIndex: MouseButton.Left, Pressed: true } click && Pick(click.Position, out _startUv))
        {
            _painting = !ActiveTool.IsSinglePulse;
            // A tap must clear the 1°C seep threshold even on a fast display.
            bool spring = ActiveTool.KernelOpId == "thermal_source";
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
                ActiveTool?.KernelOpId is "wind" or "current" or "reclamation" or "dredge" or "front" or "subsidence", out _, out uv, _pipeline.DisplayHeightScale, DomainMeters);
    }

    private void Apply(Vector2 uv, float dt)
    {
        var tool = ActiveTool!;
        float elapsed = dt;
        Vector2 drag = tool.RequiresDragVector ? (uv - _startUv) * DomainMeters : Vector2.Zero;
        if (tool.KernelOpId == "current")
        {
            if (drag.Length() < ToolStrokeCommand.WindDragMeters) return;
            _dragStarted = true;
            dt = 1; // Directional source, independent of frame time.
        }
        else if (tool.KernelOpId == "wind" && !_dragStarted)
        {
            if (!Reverse && drag.Length() < ToolStrokeCommand.WindDragMeters) return;
            // One initial impulse per gesture, independent of render frame rate.
            dt += Reverse ? 0.12f : 0.20f;
            _dragStarted = true;
        }
        _pipeline.EnqueueToolStroke(new ToolStrokeRequest(tool.KernelOpId, uv, RadiusMeters,
            tool.StrengthPerSecond * dt, drag, Reverse, tool.IsSinglePulse, tool.FalloffExponent, tool.TargetHardness));
        StrokeApplied?.Invoke(tool.Id, Reverse, _startUv, uv, elapsed);
    }

    public override void _Process(double delta)
    {
        if (_viewing) return;
        if (_guidedTool != null)
        {
            float pulse = 0.72f + 0.27f * Mathf.Sin(Time.GetTicksMsec() * 0.0036f);
            foreach (var halo in _halos) halo.Modulate = new Color(1, 1, 1, pulse);
        }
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
        if (dir == Vector2.Zero && ActiveTool.KernelOpId == "current")
            dir = _pipeline.CurrentDirection;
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
        _painting = _dragStarted = false;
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
        foreach (var halo in _halos)
            if (GodotObject.IsInstanceValid(halo) && halo.GetParent() == null) halo.Free();
        if (_pipeline == null) return;
        _pipeline.SimulationReset -= ResetTools;
        _mode.Pressed -= ToggleMode;
        HideBrush();
    }
}
