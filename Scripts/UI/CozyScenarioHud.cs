using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;
using InModifiedYear.Audio;
using InModifiedYear.Core;
using InModifiedYear.Data;
using InModifiedYear.Ecology;
using InModifiedYear.Goals;
using InModifiedYear.Modding;
using InModifiedYear.Simulation;
using InModifiedYear.Rendering;

namespace InModifiedYear.UI;

public partial class CozyScenarioHud : Control
{
    private GameBootstrap _game = null!;
    private Func<bool> _journalIsOpen = static () => false;
    private bool JournalOpen => _journalIsOpen();
    partial void BuildJournal(Node header);
    private ScenarioDefinition Scenario => _game.Scenario!;
    private SimulationPipeline Pipeline => _game.Pipeline!;
    private EcologySimulationSystem Ecology => _game.Ecology!;
    private SimulationParameters Climate => Pipeline.Parameters!;
    private PanelContainer _guide = null!, _banner = null!, _toast = null!; // Inline sections of the navigation panel.
    private VBoxContainer _body = null!, _metrics = null!;
    private Label _title = null!, _notice = null!, _progressText = null!, _holdText = null!;
    private ProgressBar _progress = null!, _hold = null!;
    private readonly List<Action> _refresh = [];
    private readonly List<Action> _sync = [];
    private string[] _preview = [];
    private ImageTexture? _map;
    private double _toastTime;
    private static readonly Color Ink = PaperHud.Ink, Sage = PaperHud.Leaf, Honey = PaperHud.Gold;

    private static StyleBoxFlat Box(Color color, int radius, int x = 0, int y = 0)
    {
        var style = new StyleBoxFlat
        {
            BgColor = color, ContentMarginLeft = x, ContentMarginRight = x,
            ContentMarginTop = y, ContentMarginBottom = y
        };
        style.SetCornerRadiusAll(radius);
        return style;
    }

    private static T Put<T>(Node parent, T control) where T : Control
    {
        parent.AddChild(control);
        return control;
    }

    private static HBoxContainer Row(Node parent) => Put(parent, new HBoxContainer());
    private static VBoxContainer Column(Node parent, int gap = 7)
    {
        var column = Put(parent, new VBoxContainer());
        column.AddThemeConstantOverride("separation", gap);
        return column;
    }

    private static Label Text(Node parent, string text, int size = 16, bool expand = false)
    {
        var label = Put(parent, new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore });
        if (expand) label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", Ink);
        return label;
    }

    private Button Chip(Node parent, string text, Action? pressed, Color? color = null)
    {
        var b = Put(parent, new Button
        {
            Text = text, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop,
            CustomMinimumSize = new(0, 34)
        });
        PaperHud.ButtonStyle(b, color);
        b.Pressed += () => _game.Audio.Touch();
        if (pressed != null) b.Pressed += pressed;
        return b;
    }

    private static ProgressBar Meter(Node parent, Color color)
    {
        var bar = Put(parent, new ProgressBar
        {
            MaxValue = 1, Step = 0.001, ShowPercentage = false, CustomMinimumSize = new(155, 6)
        });
        bar.AddThemeStyleboxOverride("background", Box(new Color("e3dece"), 3));
        bar.AddThemeStyleboxOverride("fill", Box(color, 3));
        return bar;
    }

    public void Initialize(GameBootstrap game)
    {
        _game = game;
        _paper = new PaperHud();
        BuildStatus();
        var header = BuildNavigation();
        _metrics = Column(_page, 2);
        _metrics.CustomMinimumSize = new(212, 0);
        var labels = Row(_metrics);
        _progressText = Text(labels, "", 14, true);
        _holdText = Text(labels, "", 14);
        _progress = Meter(_metrics, new Color("69ad87"));
        _hold = Meter(_metrics, new Color("e3a75b"));
        var column = Column(_page, 7);
        var title = Row(column);
        title.AddThemeConstantOverride("separation", 9);
        _stageNumber = Put(title, new PanelContainer { Name = "StageNumber", CustomMinimumSize = new(36, 32) });
        _stageNumber.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _stageNumber.AddThemeStyleboxOverride("panel", Box(new Color("88512e"), 10, 4, 1));
        _number = Text(_stageNumber, "", 17);
        _number.AddThemeColorOverride("font_color", new Color("fff6d8"));
        _number.HorizontalAlignment = HorizontalAlignment.Center;
        PaperHud.Emphasize(_number);
        _title = Text(title, "", 19, true);
        _title.Name = "StageTitle";
        PaperHud.Emphasize(_title, 740);
        var toggle = Chip(title, "收起", null);
        toggle.Name = "Fold";
        _body = Column(column, 6);
        _body.CustomMinimumSize = new(292, 0);
        toggle.Pressed += () =>
        {
            if (Scenario.IsCreative)
            {
                _sandboxOpen = false;
                RefreshPage();
                return;
            }
            _body.Visible = !_body.Visible;
            UpdateFold(toggle);
            Highlight([]);
        };
        _banner = Inset(_right, "Celebration");
        var glow = Box(new Color("fff5dffa"), 28, 18, 13);
        glow.SetBorderWidthAll(2);
        glow.BorderColor = new Color("fffdf2");
        glow.ShadowColor = new Color("fff0ae85");
        glow.ShadowSize = 14;
        _banner.AddThemeStyleboxOverride("panel", glow);
        var band = Row(_banner);
        band.AddThemeConstantOverride("separation", 12);
        Text(band, "✦", 23).AddThemeColorOverride("font_color", new Color("c77e2c"));
        Text(band, "气候已稳定  ·  目标达成", 19);
        Chip(band, "继续游玩", () => _banner.Hide(), Sage);
        Chip(band, "下一站  ›", () =>
        {
            var list = game.Scenarios.All.ToArray();
            game.SwitchScenario(list[(Array.IndexOf(list, Scenario) + 1) % list.Length].Id);
        }, Honey);
        _toast = Inset(_right, "Toast");
        _notice = Text(_toast, "");
        _notice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _notice.CustomMinimumSize = new(280, 0);
        _toast.Hide();
        BuildTutorial();
        BuildGuide();
        BuildLessonPicker();
        BuildJournal(header);
        if (header.GetNodeOrNull<Button>("JournalButton") is { } journalButton)
        {
            header.MoveChild(journalButton, 1);
            _paper.Mark(journalButton, 2);
            journalButton.AddThemeFontSizeOverride("font_size", 14);
            journalButton.CustomMinimumSize = new(PaperHud.English ? 162 : 137, 34);
            journalButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        }
        _picker.VisibilityChanged += RefreshPanels;
        _mixer.VisibilityChanged += RefreshPage;
        _guide.VisibilityChanged += RefreshPage;
        game.Goals.ScenarioCompleted += Celebrate;
        Pipeline.SimulationReset += Rebuild;
        Pipeline.SnapshotUpdated += Snapshot;
        Rebuild();
    }

    private CanvasLayer _hudLayer = null!;
    private Button _restore = null!;
    private Tween? _fade;
    private bool _viewing;

    private void BuildViewToggle(Node row)
    {
        var hide = Chip(row, "隐藏界面  F1", () => SetViewing(true), Sage);
        hide.Name = "HideInterface";
        hide.TooltipText = "纯净观景  ·  按 F1 或 Esc 恢复界面";

        // A sibling layer leaves exactly one hit target when the whole HUD is hidden.
        var corner = new CanvasLayer { Name = "ViewCorner", Layer = _hudLayer.Layer + 1 };
        _game.AddChild(corner);
        _restore = Chip(corner, "显示界面  F1", () => SetViewing(false), new Color("fff8ea"));
        _restore.Name = "RestoreInterface";
        _restore.Theme = Theme;
        _restore.Hide();
        _restore.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight);
        _restore.GrowHorizontal = GrowDirection.Begin;
        _restore.OffsetRight = -18;
        _restore.OffsetLeft = -154;
        _restore.OffsetTop = 18;
        _restore.OffsetBottom = 52;
        _restore.MouseEntered += () => FadeRestore(1);
        _restore.MouseExited += () => FadeRestore(0.08f);
    }

    private void FadeRestore(float alpha)
    {
        _fade?.Kill();
        _fade = CreateTween();
        _fade.TweenProperty(_restore, "modulate:a", alpha, 0.14);
    }

    private void SetViewing(bool viewing)
    {
        if (_viewing == viewing) return;
        _viewing = viewing;
        GetViewport().GuiReleaseFocus();
        _game.ToolController!.SetViewing(viewing);
        _game.Compass.ResetInteraction(Scenario.IsCreative);
        _game.Compass.Visible = !viewing;
        _game.Renderer!.SetOverlayVisible(!viewing);
        if (viewing)
        {
            Highlight([]);
            _game.Renderer.SetTutorial(default, default);
            _guideAlpha = 0;
        }
        // Preserve each drawer, fold, banner and debug panel's own visibility.
        _hudLayer.Visible = !viewing;
        _fade?.Kill();
        _restore.Modulate = new Color(1, 1, 1, 0.08f);
        _restore.Visible = viewing;
    }

    private PanelContainer _mixer = null!;
    private const string ViewConfig = "user://view.cfg";
    private ulong _saveFocusAfter;

    private void BuildFocusControl(Node content)
    {
        using var config = new ConfigFile();
        if (config.Load(ViewConfig) == Error.Ok)
        {
            var saved = config.GetValue("camera", "focus_width", 0f);
            if (saved.VariantType is Variant.Type.Float or Variant.Type.Int && double.IsFinite(saved.AsDouble()))
                _game.FocusWidth = (float)Math.Clamp(saved.AsDouble(), 0, 1);
        }

        var row = Row(content);
        row.AddThemeConstantOverride("separation", 9);
        Text(row, "对焦范围").CustomMinimumSize = new(84, 0);
        var width = Put(row, new HSlider
        {
            Name = "FocusWidth", Value = Math.Round(100 * _game.FocusWidth), Step = 1,
            Scrollable = false, CustomMinimumSize = new(146, 32), FocusMode = FocusModeEnum.None,
            TooltipText = "保持画面中心清晰  ·  向右拉宽景深，从微缩移轴到全景清晰"
        });
        width.AddThemeStyleboxOverride("slider", Box(new Color("e1dfd3"), 4, 0, 4));
        width.AddThemeStyleboxOverride("grabber_area", Box(new Color("669e94"), 4, 0, 4));
        width.AddThemeStyleboxOverride("grabber_area_highlight", Box(new Color("45877b"), 4, 0, 4));
        var value = Text(row, "", 15);
        value.CustomMinimumSize = new(43, 0);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        void Refresh() => value.Text = width.Value switch { 0 => "微缩", 100 => "全景", _ => $"{width.Value:0}%" };
        width.ValueChanged += v =>
        {
            _game.FocusWidth = (float)v / 100;
            _saveFocusAfter = Time.GetTicksMsec() + 250;
            Refresh();
        };
        Chip(row, "默认", () => width.Value = 0, Sage);
        Refresh();
    }

    private void SaveFocusWidth()
    {
        if (_saveFocusAfter == 0) return;
        _saveFocusAfter = 0;
        using var config = new ConfigFile();
        config.Load(ViewConfig);
        config.SetValue("camera", "focus_width", _game.FocusWidth);
        var result = config.Save(ViewConfig);
        if (result != Error.Ok) GD.PushWarning($"Cannot save focus width: {result}");
    }

    private void BuildMixer(Node header)
    {
        var mix = _game.Audio.Mix;
        _mixer = Inset(_right, "AudioMixer");
        _mixer.Hide();
        var toggle = Chip(header, "声音与景深", () =>
        {
            if (_guide.Visible) ShowGuide(false);
            _menu.Hide();
            _mixer.Visible = !_mixer.Visible;
        }, Sage);
        toggle.Name = "Volume";
        toggle.TooltipText = "调节音量与对焦范围";
        toggle.CustomMinimumSize = new(126, 34);
        toggle.Alignment = HorizontalAlignment.Right;
        toggle.Draw += () =>
        {
            Vector2 c = new(23, toggle.Size.Y / 2);
            toggle.DrawColoredPolygon([c + new Vector2(-10,-3), c + new Vector2(-6,-3),
                c + new Vector2(-1,-8), c + new Vector2(-1,8), c + new Vector2(-6,3), c + new Vector2(-10,3)], Ink);
            if (mix.Muted(0) || mix.Level(0) == 0)
            {
                toggle.DrawLine(c + new Vector2(3,-3), c + new Vector2(9,3), Ink, 2, true);
                toggle.DrawLine(c + new Vector2(3,3), c + new Vector2(9,-3), Ink, 2, true);
            }
            else for (int r = 5; r <= 10; r += 5)
                toggle.DrawArc(c, r, -.85f, .85f, 20, Ink, 2, true);
        };
        var content = Column(_mixer, 11);
        var heading = Row(content);
        Text(heading, "声音与景深", 19, true);
        Chip(heading, "收起", _mixer.Hide);
        string[] labels = ["总音量", "天气音量", "水域海浪", "动植物音量", "工具与界面"];
        string[] colors = ["ca9251", "8496b3", "479dba", "6aa276", "b28b73"];
        for (int index = 0; index < labels.Length; ++index)
        {
            int i = index;
            var row = Row(content);
            row.AddThemeConstantOverride("separation", 9);
            Text(row, labels[i]).CustomMinimumSize = new(84, 0);
            var slider = Put(row, new HSlider
            {
                Name = AudioMix.Buses[i] + "Level", Value = Math.Round(100 * mix.Level(i)),
                Step = 1, Scrollable = false, CustomMinimumSize = new(146, 32),
                FocusMode = FocusModeEnum.None, TooltipText = labels[i]
            });
            slider.AddThemeStyleboxOverride("slider", Box(new Color("e1dfd3"), 4, 0, 4));
            slider.AddThemeStyleboxOverride("grabber_area", Box(new Color(colors[i]), 4, 0, 4));
            slider.AddThemeStyleboxOverride("grabber_area_highlight", Box(new Color(colors[i]).Darkened(.12f), 4, 0, 4));
            var value = Text(row, "", 15);
            value.CustomMinimumSize = new(43, 0);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            var mute = Chip(row, "", null, Sage);
            mute.Name = AudioMix.Buses[i] + "Mute";
            void Refresh()
            {
                mute.Text = mix.Muted(i) ? "恢复" : "静音";
                mute.TooltipText = mute.Text + labels[i];
                slider.Modulate = mix.Muted(i) ? new Color(1,1,1,.45f) : Colors.White;
                value.Text = $"{slider.Value:0}%";
                if (i == 0) toggle.QueueRedraw();
            }
            slider.ValueChanged += v => { mix.Set(i, (float)v / 100, mix.Muted(i)); Refresh(); };
            mute.Pressed += () => { mix.Set(i, mix.Level(i), !mix.Muted(i)); Refresh(); };
            Refresh();
        }
        BuildFocusControl(content);
    }

    private PanelContainer _tutorial = null!;
    private VBoxContainer _stepBody = null!;
    private Label _stepTitle = null!, _gesture = null!, _cause = null!, _toolName = null!;
    private ProgressBar _stepMeter = null!;
    private Button _foldStep = null!, _skipStep = null!;
    private int _stepIndex;
    private float _stepTime, _travel, _guideAlpha;
    private bool _skipped;
    private TutorialStep? _shown;
    private TutorialStep? Step => !_skipped && _stepIndex < Scenario.Tutorial.Length ? Scenario.Tutorial[_stepIndex] : null;

    private void BuildTutorial()
    {
        _tutorial = Inset(_page, "Tutorial");
        var stack = Column(_tutorial, 10);
        var row = Row(stack);
        _stepTitle = Text(row, "", 17, true);
        _foldStep = Chip(row, "收起", () =>
        {
            _stepBody.Visible = !_stepBody.Visible;
            _foldStep.Text = _stepBody.Visible ? "收起" : "展开";
        });
        _skipStep = Chip(row, "跳过", () =>
        {
            _skipped = true;
            _stepBody.Hide();
            UpdateStep();
        });
        Chip(row, "重看", RestartTutorial, Sage).TooltipText = "从第一步重看，保留现有地形和气候";
        _stepBody = Column(stack, 9);
        _stepBody.CustomMinimumSize = new(308, 0);
        _toolName = Text(_stepBody, "", 17);
        _toolName.AddThemeColorOverride("font_color", new Color("986324"));
        _gesture = Text(_stepBody, "", 16);
        _stepMeter = Meter(_stepBody, new Color("62ae90"));
        _cause = Text(_stepBody, "", 15);
        _cause.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _cause.CustomMinimumSize = new(292, 0);
        _game.ToolController!.StrokeApplied += TrackStep;
    }

    private void RestartTutorial()
    {
        var steps = Scenario.Tutorial;
        bool valid = steps.All(s => _game.ToolController!.Tools.TryGet(s.ToolId, out var tool) &&
            (!s.Reverse || tool.SupportsReverseMode));
        if (!valid) GD.PushWarning($"Unknown tool or unsupported tutorial mode in {Scenario.Id}.");
        _tutorial.Visible = !Scenario.IsTeaching && steps.Length > 0 && valid;
        _stepIndex = 0;
        _skipped = !valid;
        _shown = null;
        _game.Renderer!.SetTutorial(default, default);
        _guideAlpha = 0;
        _stepBody.Show();
        _foldStep.Text = "收起";
        _cause.Text = "从薄荷色圆圈起笔，跟随金色提示操作。";
        UpdateStep();
    }

    private void UpdateStep()
    {
        _stepTime = _travel = 0;
        _foldStep.Visible = !_skipped;
        _skipStep.Visible = Step != null;
        _game.ToolController!.GuideTool(Step?.ToolId);
        if (Step == null)
        {
            _stepTitle.Text = _skipped ? "已跳过教学" : "教学完成";
            _toolName.Text = "观察目标区";
            _gesture.Text = "让模拟继续，观察达标面积与稳定时间。";
            _stepMeter.Value = 1;
            return;
        }
        var step = Step;
        _stepTitle.Text = $"引导   {_stepIndex+1} / {Scenario.Tutorial.Length}";
        var tool = _game.ToolController.Tools.GetOrDefault(step.ToolId);
        _toolName.Text = $"{tool?.ShortcutKeyLabel}   {tool?.DisplayName}   ·   " + (step.Reverse ? "按住 Alt 反向" : "不按 Alt");
        _gesture.Text = "左键  " + step.Instruction + (step.Seconds > 0 ? $" {step.Seconds:0.#} 秒" : "");
        _stepMeter.Value = 0;
    }

    private void TrackStep(string id, bool reverse, Vector2 start, Vector2 uv, float dt)
    {
        if (Scenario.IsTeaching)
        {
            OnLessonStroke(id, reverse, start, uv);
            return;
        }
        if (Step is not { } step || id != step.ToolId || reverse != step.Reverse ||
            start.DistanceTo(step.StartUv) > step.RadiusUv) return;
        var path = step.EndUv - step.StartUv;
        float t = step.Drag ? Mathf.Clamp((uv - step.StartUv).Dot(path) / path.LengthSquared(), 0, 1) : 1;
        if (uv.DistanceTo(step.StartUv + path * t) > step.RadiusUv) return;
        if (step.Drag && step.Seconds > 0 && t > _travel + 0.22f) return;
        _travel = Mathf.Max(_travel, t);
        _stepTime += dt;
        float duration = step.Seconds > 0 ? Mathf.Min(1, _stepTime / (0.92f * step.Seconds)) : 1;
        _stepMeter.Value = Mathf.Min(duration, _travel);
        if (duration < 1 || uv.DistanceTo(step.EndUv) > step.RadiusUv) return;
        _cause.Text = "✓  " + step.Explanation;
        _stepIndex++;
        _game.Audio.Touch("step");
        UpdateStep();
    }

    private void AnimateTutorial(float dt)
    {
        if (_shown == null && Step == null) return;
        if (_shown != Step && _guideAlpha == 0) _shown = Step;
        float target = _shown == Step && _shown != null && !_guide.Visible && !BlockingWorldInput ? 1 : 0;
        _guideAlpha = Mathf.MoveToward(_guideAlpha, target, 4 * dt);
        if (_shown is { } step)
        {
            var a = step.StartUv;
            var b = step.EndUv;
            _game.Renderer!.SetTutorial(new(a.X, a.Y, b.X, b.Y), new(step.RadiusUv, _guideAlpha));
        }
        if (_guideAlpha == 0) _shown = null;
    }

    private Label? _time;
    private HSlider _scale = null!;
    private Label _span = null!, _pixels = null!;
    private float _lastDomain;

    private void BuildScaleControl(VBoxContainer location)
    {
        var heading = Row(location);
        _span = Text(heading, "", 18, true);
        Text(heading, "主图 8192 × 8192", 14);
        _scale = Put(location, new HSlider
        {
            Name = "TerrainScaleSlider", MinValue = 0, MaxValue = 4, Step = 0, TickCount = 5,
            CustomMinimumSize = new(292, 30), FocusMode = FocusModeEnum.None, Scrollable = false
        });
        _scale.AddThemeStyleboxOverride("slider", Box(new Color("e7dbc5"), 4, 0, 4));
        _scale.AddThemeStyleboxOverride("grabber_area", Box(new Color("ca9251"), 4, 0, 4));
        _scale.AddThemeStyleboxOverride("grabber_area_highlight", Box(new Color("b77639"), 4, 0, 4));
        _scale.DragEnded += _ => Pipeline.SaveEcoboxScale();
        _scale.ValueChanged += octave => Pipeline.SetDomainMeters((float)(SimulationPipeline.MinMeters * Math.Pow(2, octave)));
        var info = Row(location);
        Text(info, "250 m", 13);
        _pixels = Text(info, "", 13, true);
        _pixels.HorizontalAlignment = HorizontalAlignment.Center;
        Text(info, "4.0 km", 13);
        Put(location, new HSeparator());
    }

    private HSlider _latitude = null!;
    private Label _south = null!, _north = null!;
    private Label _latitudeReading = null!, _dayLength = null!, _zone = null!, _offsets = null!;
    private readonly ModRegistry<WeatherPresetDefinition> _weatherPresets = new();
    private Button? _auto;
    private float _lastLatitude = float.NaN;
    private int _lastMinute = -1;
    private readonly List<(Button Button, float Hour)> _times = [];

    private void BuildDayControls()
    {
        var clock = _game.Lighting;
        var location = Column(_environment, 2);
        location.Name = "Latitude";
        BuildScaleControl(location);
        var caption = Row(location);
        Text(caption, "纬度", 16);
        _south = Text(caption, "", 14);
        _latitudeReading = Text(caption, "", 18);
        _north = Text(caption, "", 14);
        _south.CustomMinimumSize = _north.CustomMinimumSize = new(46, 0);
        _latitudeReading.CustomMinimumSize = new(58, 0);
        _south.HorizontalAlignment = _north.HorizontalAlignment =
            _latitudeReading.HorizontalAlignment = HorizontalAlignment.Center;
        _dayLength = Text(caption, "", 14, true);
        _dayLength.HorizontalAlignment = HorizontalAlignment.Right;
        _zone = Text(location, "", 15);
        _offsets = Text(location, "", 14);
        _offsets.MouseFilter = MouseFilterEnum.Stop;
        var band = Row(location);
        Text(band, "南", 14);
        _latitude = Put(band, new HSlider
        {
            Name = "LatitudeSlider", MinValue = -LatitudeClimate.Limit, MaxValue = LatitudeClimate.Limit,
            Step = 0.1, TickCount = 9, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new(225, 30), FocusMode = FocusModeEnum.None,
            TooltipText = "拖动调节纬度，滚轮每格 1°  ·  纬度决定基温、光照与昼长"
        });
        _latitude.AddThemeStyleboxOverride("slider", Box(new Color("ccdcd7"), 4, 0, 4));
        _latitude.AddThemeStyleboxOverride("grabber_area", Box(new Color("669e94"), 4, 0, 4));
        _latitude.AddThemeStyleboxOverride("grabber_area_highlight", Box(new Color("45877b"), 4, 0, 4));
        _latitude.Scrollable = false;
        _latitude.MouseEntered += () => _game.Compass.Hovering = Scenario.IsCreative;
        _latitude.MouseExited += () => _game.Compass.Hovering = false;
        _latitude.GuiInput += input =>
        {
            if (!Scenario.IsCreative || input is not InputEventMouseButton
                { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel) return;
            _latitude.Value += (wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1) *
                (wheel.Factor > 0 ? wheel.Factor : 1);
            _latitude.AcceptEvent();
        };
        _latitude.ValueChanged += value =>
        {
            if (!_game.TrySetLatitude((float)value)) _latitude.SetValueNoSignal(Pipeline.Climate.Degrees);
            else UpdateDayControls();
        };
        _latitude.DragStarted += () => _game.Compass.Dragging = Scenario.IsCreative;
        _latitude.DragEnded += _ => _game.Compass.Dragging = false;
        Text(band, "北", 14);
        // Keep the scale control independent of custom lighting profile validation.
        if (!clock.Initialized)
        {
            _dayLength.Text = "光照配置不可用";
            return;
        }
        var row = Row(_environment);
        row.Name = "DayControls";
        row.AddThemeConstantOverride("separation", 5);
        _auto = Chip(row, "自动", () => clock.Automatic = !clock.Automatic, Honey);
        _auto.TooltipText = "自动流转跟随暂停与倍速  ·  再按锁定当前时刻";
        _auto.ToggleMode = true;
        PaperHud.ButtonStyle(_auto);
        foreach (var phase in clock.Profile.Phases.Where(p => p.Shortcut).OrderBy(p => p.Hour == 0 ? 24 : p.Hour))
        {
            var button = Chip(row, phase.DisplayName, () => clock.LockPhase(phase.Id),
                phase.Zenith.Lerp(Colors.White, 0.72f));
            button.ToggleMode = true;
            PaperHud.ButtonStyle(button);
            button.TooltipText = $"锁定光照  ·  {TimeText((int)(phase.Hour * 60))}";
            _times.Add((button, phase.Hour));
        }
    }

    private static string TimeText(int minute) => $"{minute / 60:00}:{minute % 60:00}";

    private void UpdateDayControls()
    {
        var clock = _game.Lighting;
        _scale.Editable = Pipeline.IsInitialized && !Scenario.IsTeaching;
        float meters = Pipeline.DomainMeters;
        if (_lastDomain != meters)
        {
            _lastDomain = meters;
            _scale.SetValueNoSignal(Math.Log2(meters / SimulationPipeline.MinMeters));
            _span.Text = (Scenario.IsTeaching ? "尺度锁定   " : "地形尺度   ") +
                (meters < 1000 ? $"{meters:0} m" : $"{meters/1000:0.0} km");
            int n = Pipeline.ActivePixels;
            _pixels.Text = $"{n} × {n}   ·   {SimulationPipeline.PixelMeters:0.0} m/px";
        }
        if (Scenario.IsCreative)
        {
            float alpha = _game.Compass.VisibilityWeight * 0.55f;
            _south.Modulate = _north.Modulate = new Color(1, 1, 1, alpha);
        }
        if (_lastLatitude != clock.Latitude)
        {
            _lastLatitude = clock.Latitude;
            _latitude.SetValueNoSignal(clock.Latitude);
            var band = Pipeline.Climate;
            _south.Text = TimeOfDay.FormatLatitude(band.Degrees - 10);
            _north.Text = TimeOfDay.FormatLatitude(band.Degrees + 10);
            _latitudeReading.Text = (Scenario.IsCreative ? "" : "锁定   ") + TimeOfDay.FormatLatitude(band.Degrees);
            _zone.Text = $"{band.Zone}  ·  海平面 {band.SeaLevelC:0.0} °C   ({band.SeaLevelC - band.RangeC:0.#}～{band.SeaLevelC + band.RangeC:0.#})";
            _offsets.Text = "运行模拟后显示气温偏移";
            if (clock.Initialized) _dayLength.Text = clock.DaylightHours switch
            {
                24 => "极昼", 0 => "极夜", _ => $"昼长   {TimeText(Mathf.RoundToInt(clock.DaylightHours * 60))}"
            };
        }
        if (_time == null || _auto == null) return;
        int minute = (int)(clock.Hour * 60);
        if (minute != _lastMinute) _time.Text = TimeText(_lastMinute = minute);
        _auto.SetPressedNoSignal(clock.Automatic);
        foreach (var (button, hour) in _times)
            button.SetPressedNoSignal(!clock.Automatic && clock.Hour == hour);
    }

    public override void _ExitTree()
    {
        if (_game == null) return;
        SaveFocusWidth();
        _game.ToolController!.StrokeApplied -= TrackStep;
        _game.Goals.ScenarioCompleted -= Celebrate;
        Pipeline.SimulationReset -= Rebuild;
        Pipeline.SnapshotUpdated -= Snapshot;
    }

    private void Celebrate(string id)
    {
        _game.Audio.Touch("complete");
        _restoreBanner = true;
        _banner.Visible = !_guide.Visible;
        _banner.Modulate = new Color(1, 1, 1, 0);
        CreateTween().TweenProperty(_banner, "modulate:a", 1f, 0.5);
    }

    private void Rebuild()
    {
        if (LessonPickerOpen) CloseLessonPicker();
        SetViewing(false);
        _mixer.Hide();
        Highlight([]);
        _toast.Hide();
        _banner.Hide();
        _guide.Hide();
        _restoreBanner = false;
        RestartTutorial();
        _deficit = null;
        _refresh.Clear();
        _sync.Clear();
        foreach (var child in _body.GetChildren())
        {
            _body.RemoveChild(child);
            child.QueueFree();
        }
        _body.Show();
        var fold = _title.GetParent().GetNode<Button>("Fold");
        fold.Visible = !Scenario.IsCreative;
        _stageNumber.Visible = Scenario.IsTeaching;
        _title.AddThemeFontSizeOverride("font_size", Scenario.IsTeaching ? 23 : 19);
        _body.AddThemeConstantOverride("separation", Scenario.IsTeaching ? 9 : 6);
        UpdateFold(fold);
        _sandboxOpen = false;
        _environment.Hide();
        _game.DebugPanel!.Hide();
        CloseOptions();
        RefreshPanels();
        _return.Visible = !Scenario.IsCreative;
        _lastDomain = 0;
        _scale.TooltipText = Scenario.IsTeaching ? "本关范围固定，在自由沙盒中可调节尺度。" :
            "以盒心为原点，每格边长翻倍。新露出的土地会随时间长出植物。";
        _metrics.Visible = Scenario.HasGoals;
        _latitude.Editable = Scenario.IsCreative;
        _latitude.GetParent<Control>().Visible = Scenario.IsCreative;
        _south.Visible = _north.Visible = Scenario.IsCreative;
        _game.Compass.ResetInteraction(Scenario.IsCreative);
        _game.Compass.Hovering = Scenario.IsCreative && GetViewport().GuiGetHoveredControl() == _latitude;
        _lastLatitude = float.NaN;
        _offsets.TooltipText = (Scenario.HasGoals ? "目标区" : "全盘") +
            "上次模拟快照的平均偏移。风含海陆热容差，地形含海拔与焚风，天气含温泉。";
        UpdateDayControls();
        _title.Text = !Scenario.IsCreative ? Scenario.DisplayName :
            Pipeline.TerrainSeed == 0 ? "沙盒  ·  默认生态" : $"沙盒  ·  种子 {Pipeline.TerrainSeed}";
        _title.TooltipText = "";
        if (Pipeline.TerrainSeed > 0)
        {
            string kind = Scenario.CurrentStrength > 0 ? "暖流" : "寒流";
            _title.TooltipText = $"初始海水盐度 {Scenario.SeaSalinity:P0}  ·  {kind}向{GameBootstrap.Bearing(Scenario.CurrentDirection)}";
            _title.MouseFilter = MouseFilterEnum.Pass;
        }
        else _title.MouseFilter = MouseFilterEnum.Ignore;
        if (Scenario is TeachingScenario lesson)
        {
            BuildLessonCard(lesson);
            return;
        }
        if (_game.Goals.Target is { } target)
        {
            ClimateCard(target);
            Snapshot(0);
            return;
        }
        var legend = _body;
        if (Scenario.IsCreative) legend = Creative();
        else
        {
            Text(_body, "生态配方   /   悬停查看适生区", 14);
            foreach (var condition in Scenario.Conditions)
            {
                var c = condition;
                SpeciesRow(_body, c.ConditionLabel, c.TargetIds, () => _game.Goals.Counts[c.Id], c.RequiredThreshold);
            }
            var hint = Text(_body, Scenario.GuideHint, 15);
            hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            hint.CustomMinimumSize = new(286, 0);
        }
        var key = Row(legend);
        Text(key, "●  适宜", 14, true).AddThemeColorOverride("font_color", new Color("337851"));
        Text(key, "●  接近适宜，需调节", 14).AddThemeColorOverride("font_color", new Color("a46c23"));
        Snapshot(0);
    }

    private string? _diagnostic;
    private Label? _deficit;
    private void ClimateCard(ClimateDefinition target)
    {
        var goals = _game.Goals;
        var hint = Row(_body);
        Text(hint, "目标区实测气候", 14, true);
        Text(hint, "目标气候", 14);
        var names = Row(_body);
        var current = Text(names, "", 17, true);
        Text(names, " ──▶  ", 16);
        Text(names, target.DisplayName, 18).AddThemeColorOverride("font_color", new Color("23744e"));
        _refresh.Add(() => current.Text = goals.CurrentClimateName);

        void Rule(string id, string label, Func<float> fraction, Color color)
        {
            var button = Chip(_body, "", null, color);
            button.Name = id.Length == 0 ? "Joint" : id.Split(':').Last();
            var row = Row(button);
            row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            row.OffsetLeft = 12;
            row.OffsetRight = -12;
            row.MouseFilter = MouseFilterEnum.Ignore;
            Text(row, label, 15, true);
            var value = Text(row, "", 15);
            button.MouseEntered += () => Diagnose(id);
            button.MouseExited += () => Highlight([]);
            _refresh.Add(() =>
            {
                float portion = fraction();
                value.Text = $"{portion * 100:0.#}%";
                value.AddThemeColorOverride("font_color", portion >= target.RequiredCoverage
                    ? new Color("247548") : new Color("99511e"));
            });
        }
        Rule("", $"同时达标面积  ≥  {target.RequiredCoverage * 100:0}%", () => goals.Coverage, Sage);
        foreach (var c in target.Conditions)
        {
            Rule(c.Id, c.ConditionLabel, () => (float)goals.Counts[c.Id] / Math.Max(1, goals.RegionCells), new Color("efeedf"));
            var measured = Text(_body, "", 14);
            _refresh.Add(() =>
            {
                if (!goals.Means.TryGetValue(c.Id, out float mean)) { measured.Text = "  等待采样"; return; }
                string Format(float x) => c.MetricTypeId switch
                {
                    "core:rain_mm" => $"{x:0.00} mm/s",
                    "core:temperature" => $"{x:0.0} °C",
                    "core:moisture" => $"{100*x:0.#}%",
                    "core:salinity" => $"{x:0.000}",
                    _ => $"{x:0.00} m"
                };
                string gap = mean < c.Range.X ? "还差 " + Format(c.Range.X-mean) :
                    mean > c.Range.Y ? "超出 " + Format(mean-c.Range.Y) : "均值达标";
                measured.Text = $"  实测均值 {Format(mean)}   ·   {gap}";
            });
        }
        var legend = Row(_body);
        Text(legend, "百分比为达标面积", 14, true);
        Text(legend, "● 达标   ", 14).AddThemeColorOverride("font_color", new Color("337851"));
        _deficit = Text(legend, "● 未达标", 14);
        _deficit.AddThemeColorOverride("font_color", new Color("a46018"));
        if (Scenario.Lessons.Length > 0) Text(_body, "本关调整   ·   ★ 推荐工具", 16);
        foreach (string lesson in Scenario.Lessons)
            Text(_body, lesson, 15);
    }

    private void Diagnose(string id)
    {
        if (Pipeline.LatestSnapshot is not { } s || _game.Goals.Target is not { } target) return;
        if (_diagnostic != id && _deficit != null)
            _deficit.Text = "● " + (target.Conditions.FirstOrDefault(c => c.Id == id)?.DeficitLabel ?? "未达标");
        _diagnostic = id;
        int n = s.Resolution;
        using var image = Image.CreateEmpty(n, n, false, Image.Format.Rgbaf);
        for (int i = 0; i < n * n; i++)
        {
            if (!_game.Goals.InRegion(i, n)) continue;
            bool met = true;
            foreach (var rule in target.Conditions)
                if (id.Length == 0 || id == rule.Id) met &= GoalEvaluator.Matches(rule, s, i);
            image.SetPixel(i % n, i / n, met ? new Color(1, 0, 0) : new Color(0, 1, 0));
        }
        ShowMap(image);
    }

    private void SpeciesRow(Node parent, string name, string[] ids, Func<int> read, float threshold = 0)
    {
        var b = Chip(parent, "", () => Highlight(ids), new Color("efeedf"));
        var row = Row(b);
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.OffsetLeft = 12;
        row.OffsetRight = -12;
        row.MouseFilter = MouseFilterEnum.Ignore;
        Text(row, name, 15, true);
        var number = Text(row, "", 15);
        if (ids.Length > 0)
        {
            b.MouseEntered += () => Highlight(ids);
            b.MouseExited += () => Highlight([]);
        }
        _refresh.Add(() =>
        {
            int value = read();
            number.Text = threshold > 0 ? $"{value}  /  {threshold:0.##}" : value.ToString();
            number.AddThemeColorOverride("font_color", threshold > 0 && value >= threshold ? new Color("318553") : Ink);
        });
    }

    private void Snapshot(long tick)
    {
        if (Pipeline.LatestSnapshot is { TickIndex: > 0 } snapshot)
        {
            Vector4 mean = default;
            int count = 0;
            for (int i = 0; i < snapshot.ThermalOffsets.Length; i++)
            {
                if (Scenario.HasGoals && !_game.Goals.InRegion(i, snapshot.Resolution)) continue;
                mean += snapshot.ThermalOffsets[i];
                count++;
            }
            mean /= Math.Max(1, count);
            static string Delta(float value) => value.ToString("+0.0;-0.0;0");
            _offsets.Text = $"风 {Delta(mean.X)}  地形 {Delta(mean.Y)}  洋流 {Delta(mean.Z)}  天气 {Delta(mean.W)} °C";
        }
        foreach (var refresh in _refresh) refresh();
        var goals = _game.Goals;
        _progress.Value = goals.Progress;
        _progressText.Text = $"达成 {goals.Progress * 100:0}%   ";
        _holdText.Text = $"稳定 {goals.StabilityElapsedSeconds:0.#} / {Scenario.RequiredStabilitySeconds:0} 秒";
        if (tick == 0) _hold.Value = 0;
        if (_diagnostic != null) Diagnose(_diagnostic);
        if (_preview.Length > 0) Highlight(_preview);
    }

    public override void _Process(double delta)
    {
        if (_game == null) return;
        if (_saveFocusAfter != 0 && Time.GetTicksMsec() >= _saveFocusAfter) SaveFocusWidth();
        UpdateDayControls();
        RefreshStatus();
        if (!_viewing) AnimateTutorial((float)delta);
        if (_metrics.Visible)
        {
            double duration = Math.Max(0.01f, Scenario.RequiredStabilitySeconds);
            double target = _game.Goals.StabilityElapsedSeconds / duration;
            _hold.Value = _game.Goals.Completed ? 1 : Mathf.MoveToward(_hold.Value, target, delta * 8 / duration);
        }
        foreach (var sync in _sync) sync();
        if (!_viewing && _toastTime > 0 && (_toastTime -= delta) <= 0) _toast.Hide();
    }

    private VBoxContainer Creative()
    {
        var tabs = Row(_body);
        var weather = Column(_body);
        var box = Column(_body);
        var monitor = Column(_body);
        var pages = new[] { weather, box, monitor };
        var selectors = new List<Button>();
        void Select(VBoxContainer page)
        {
            Highlight([]);
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i].Visible = pages[i] == page;
                selectors[i].SetPressedNoSignal(pages[i].Visible);
            }
        }
        void Tab(string id, string label, int icon, VBoxContainer page)
        {
            page.Name = id + "Page";
            var button = Chip(tabs, label, () => Select(page));
            button.Name = id;
            button.ToggleMode = true;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _paper.Mark(button, icon);
            PaperHud.ButtonStyle(button, quiet: true);
            selectors.Add(button);
        }
        Tab("ClimateTab", "天气", 0, weather);
        Tab("BoxTab", "沙盘", 1, box);
        Tab("SpeciesTab", "监测", 4, monitor);
        Select(weather);
        var actions = Row(box);
        Chip(actions, "回到初始", _game.RestoreSandbox, Sage).TooltipText =
            "清除种子和编辑，恢复 256 m 默认溪谷、北纬 38° 和闭环玻璃缸";
        Chip(actions, "重置当前", Pipeline.ResetSimulation).TooltipText =
            "Backspace  ·  保留种子与尺度，清除编辑，从当前盒的初始地形和气候重新演替";
        Chip(actions, "随机", _game.RandomizeSandbox, Honey).TooltipText =
            "保留尺度，换一颗新种子生成地貌与气候，仍可编辑和调纬";
        var demos = Row(weather);
        Text(demos, "开放海域", 15);
        _weatherPresets.Clear();
        foreach (var preset in Scenario.WeatherPresets)
        {
            if (!_weatherPresets.Register(preset, out string error)) GD.PushWarning(error);
        }
        foreach (var preset in _weatherPresets.All)
        {
            Chip(demos, preset.DisplayName, () => Pipeline.ApplyWeather(preset), Sage).TooltipText =
                $"切至开放海域与 {TimeOfDay.FormatLatitude(preset.LatitudeDegrees)}，改变风、洋流和降水。运行模拟后生效。";
        }
        void Slider(string title, double min, double max, double step, Func<double> get, Action<double> set, string unit)
        {
            var row = Row(weather);
            Text(row, title, 15);
            var slider = Put(row, new HSlider
            {
                MinValue = min, MaxValue = max, Step = step, SizeFlagsHorizontal = SizeFlags.ExpandFill,
                FocusMode = FocusModeEnum.None, CustomMinimumSize = new(115, 30)
            });
            var reading = Text(row, "", 14);
            reading.CustomMinimumSize = new(92, 0);
            reading.HorizontalAlignment = HorizontalAlignment.Right;
            slider.AddThemeStyleboxOverride("slider", Box(new Color("d2d8cb"), 4, 0, 4));
            slider.AddThemeStyleboxOverride("grabber_area", Box(new Color("69ad87"), 4, 0, 4));
            slider.AddThemeStyleboxOverride("grabber_area_highlight", Box(new Color("569878"), 4, 0, 4));
            slider.ValueChanged += set.Invoke;
            double last = double.NaN;
            _sync.Add(() =>
            {
                double value = get();
                if (last == value) return;
                last = value;
                slider.SetValueNoSignal(value);
                reading.Text = $"{value:0.##} {unit}";
            });
        }
        Slider("风速", 0.05, 2.5, 0.01, () => Climate.WindSpeed, v => Climate.WindSpeed = (float)v, "m/s");
        Slider("降水", 0, 5, 0.01, () => Climate.BasePrecipitation * 1000, v => Climate.BasePrecipitation = (float)v / 1000, "mm/s");

        void Pair(string a, string b, Func<bool> first, Action<bool> select)
        {
            var row = Row(box);
            var left = Chip(row, a, () => select(true));
            var right = Chip(row, b, () => select(false));
            left.ToggleMode = right.ToggleMode = true;
            PaperHud.ButtonStyle(left);
            PaperHud.ButtonStyle(right);
            left.SizeFlagsHorizontal = right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _sync.Add(() =>
            {
                left.SetPressedNoSignal(first());
                right.SetPressedNoSignal(!first());
            });
        }
        Pair("温润木托盘", "圆角玻璃方缸", () => _game.Renderer!.ContainerStyle!.Id == "core:wooden_tray",
            wood => _game.Renderer!.ApplyContainerStyle(wood ? "core:wooden_tray" : "core:glass_terrarium_cube"));
        Pair("开放海域", "闭环生态瓶", () => Climate.BoundaryPolicyId == "core:open_sea",
            open => Climate.BoundaryPolicyId = open ? "core:open_sea" : "core:closed_terrarium");
        box.MoveChild(actions, -1);
        Chip(box, "导出生态瓶预设 JSON", ExportPreset, Honey);
        var scroll = Put(monitor, new ScrollContainer
        {
            CustomMinimumSize = new(280, 235),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, MouseForcePassScrollEvents = false
        });
        var list = Column(scroll, 3);
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        foreach (var d in Ecology.Species.All.OrderByDescending(d => d.CategoryId))
        {
            bool plant = d.CategoryId == "plant";
            var counts = plant ? Ecology.ActiveFloraCells : Ecology.ActiveFaunaCounts;
            SpeciesRow(list, d.DisplayName + (plant ? "  ·  格" : "  ·  只"), [d.Id], () => counts.GetValueOrDefault(d.Id));
        }
        foreach (var sync in _sync) sync();
        return monitor;
    }

    private void ExportPreset()
    {
        const string folder = "user://terrariums/";
        var now = DateTime.UtcNow;
        string id = $"terrarium_{now:yyyyMMdd_HHmmss_fffffff}";
        var style = _game.Renderer!.ContainerStyle!;
        var direction = Climate.GetNormalizedWindDirection();
        var mods = Ecology.Species.All.Where(d => Ecology.ActiveFloraCells.GetValueOrDefault(d.Id) > 0 ||
                Ecology.ActiveFaunaCounts.GetValueOrDefault(d.Id) > 0)
            .Select(d => d.SourceModId).Append(style.SourceModId).Append(Scenario.SourceModId)
            .Where(m => m != "core" && !string.IsNullOrWhiteSpace(m)).Distinct().Order().ToArray();
        string version = ProjectSettings.GetSetting("application/config/version").AsString();
        var preset = new
        {
            schema_version = 2, preset_id = id, title = style.DisplayName,
            created_at_utc = now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
            game_version = string.IsNullOrWhiteSpace(version) ? "0.1.0" : version,
            source_scenario_id = Scenario.Id, container_style_id = style.Id,
            boundary_policy_id = Climate.BoundaryPolicyId, terrain_preset_code = Pipeline.TerrainPresetCode,
            terrain_seed = Pipeline.TerrainSeed,
            grid_resolution = Pipeline.Config!.GridResolution,
            world_size_meters = Pipeline.DomainMeters,
            environment = new
            {
                latitude_degrees = Pipeline.Climate.Degrees,
                current_direction = new[] { Pipeline.CurrentDirection.X, Pipeline.CurrentDirection.Y },
                current_strength = Pipeline.CurrentStrength, current_radius_m = Pipeline.CurrentRadius,
                current_source_m = new[] { Pipeline.CurrentSourceMeters.X, Pipeline.CurrentSourceMeters.Y },
                wind_direction = new[] { direction.X, direction.Y },
                wind_speed = Climate.WindSpeed, base_precipitation = Climate.BasePrecipitation,
                sea_level_m = Pipeline.Config.SeaLevel, sea_salinity = Climate.SeaSalinity
            },
            required_mods = mods, notes = Scenario.GuideHint, state_snapshot_file = ""
        };
        try
        {
            if (DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(folder)) != Error.Ok)
                throw new System.IO.IOException("Cannot create terrariums folder.");
            using var file = FileAccess.Open(folder + id + ".json", FileAccess.ModeFlags.Write);
            if (file == null || !file.StoreString(JsonSerializer.Serialize(preset, new JsonSerializerOptions { WriteIndented = true })))
                throw new System.IO.IOException("Cannot write preset.");
            file.Flush();
            if (file.GetError() != Error.Ok) throw new System.IO.IOException("Cannot flush preset.");
            _notice.Text = "预设已保存到 " + folder + "  ·  不含手工地形快照";
        }
        catch (Exception ex)
        {
            GD.PushWarning(ex.Message);
            _notice.Text = "导出失败，请检查存储空间与目录权限";
        }
        if (_guide.Visible) ShowGuide(false);
        _toast.Show();
        _toastTime = 4;
    }

    private void Highlight(string[] ids)
    {
        if (_deficit != null) _deficit.Text = "● 未达标";
        _diagnostic = null;
        _preview = ids;
        if (ids.Length == 0 || Pipeline.LatestSnapshot is not { } s)
        {
            _game.Renderer?.SetNiche(null);
            return;
        }
        int n = s.Resolution;
        using var image = Image.CreateEmpty(n, n, false, Image.Format.Rgbaf);
        foreach (string id in ids)
        {
            if (!Ecology.Species.TryGet(id, out var d)) continue;
            Ecology.Animals.TryGetValue(id, out var animal);
            for (int i = 0; i < n * n; i++)
            {
                float fit = EcologySimulationSystem.Suitability(d, s, i);
                bool food = animal == null || EcologySimulationSystem.HasFood(animal, i, n);
                bool green = food && fit >= 0.99f;
                if (!green && !(fit > 0 || Near(d, s, i))) continue;
                if (green || image.GetPixel(i % n, i / n).R == 0)
                    image.SetPixel(i % n, i / n, green ? new Color(1, 0, 0) : new Color(0, 1, 0));
            }
        }
        ShowMap(image);
    }

    private void ShowMap(Image image)
    {
        if (_map == null) _map = ImageTexture.CreateFromImage(image);
        else _map.Update(image);
        _game.Renderer?.SetNiche(_map);
    }

    // Only show a marginal cell when a single small correction can rescue it.
    private static bool Near(SpeciesDefinition d, SimulationSnapshot s, int i)
    {
        static float Gap(float v, Vector4 r) => Math.Max(0, Math.Max(r.X - v, v - r.W));
        float deficit = Math.Max(0, d.MinSedimentMeters - s.SedimentHeight[i]) / 0.15f;
        if (d.UseTemperature) deficit += Gap(s.TemperatureC[i], d.TemperatureRangeC) / 3;
        if (d.UseMoisture) deficit += Gap(s.SoilMoisture[i], d.MoistureRange) / 0.15f;
        if (d.UseWaterDepth) deficit += Gap(s.WaterDepth[i], d.WaterDepthRangeM) / 0.12f;
        if (d.UseSalinity) deficit += Gap(s.Salinity[i], d.SalinityRange) / 0.10f;
        if (d.UseSlope) deficit += Gap(s.SlopeDegrees[i], d.SlopeRangeDeg) / 5;
        return deficit <= 1 && s.SurfaceHeight[i] >= d.MinElevationMeters;
    }

    private bool _restoreBanner;
    private void ShowGuide(bool show)
    {
        if (show)
        {
            _mixer.Hide();
            _menu.Hide();
            _restoreBanner = _banner.Visible;
            _banner.Hide();
            _toast.Hide();
        }
        else if (_restoreBanner) _banner.Show();
        _guide.Visible = show;
    }

    public override void _Input(InputEvent e)
    {
        if (_game == null || JournalOpen) return;
        // A reset is asynchronous. Never let an edit on the previous display
        // texture become part of the new lesson's baseline.
        if (Scenario.IsTeaching && Pipeline.LatestSnapshot is not { TickIndex: > 0 } &&
            e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } &&
            GetViewport().GuiGetHoveredControl() == null)
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (e is not InputEventKey { Pressed: true } key) return;
        if (LessonPickerOpen)
        {
            if (key.Keycode == Key.Escape && !key.Echo) CloseLessonPicker();
            else if (key.Keycode is Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right or Key.Enter or Key.KpEnter or Key.Space) return;
            GetViewport().SetInputAsHandled();
            return;
        }
        if (key.Keycode == Key.F1 || (_viewing && key.Keycode == Key.Escape))
        {
            if (!key.Echo) SetViewing(!_viewing);
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_viewing)
        {
            if (key.Keycode != Key.R)
                GetViewport().SetInputAsHandled();
            return;
        }
        if (key.Keycode != Key.Escape || key.Echo) return;
        if (_menu.Visible || _mixer.Visible || _guide.Visible) CloseOptions();
        else if (_game.DebugPanel!.Visible) _game.DebugPanel.Hide();
        else if (_environment.Visible) _environment.Hide();
        else if (_sandboxOpen)
        {
            _sandboxOpen = false;
            RefreshPage();
        }
        else return;
        GetViewport().SetInputAsHandled();
    }

    private void BuildGuide()
    {
        _guide = Inset(_right, "GuideDrawer");
        _guide.Hide();
        var drawer = Column(_guide, 14);
        var head = Row(drawer);
        Text(head, "玩法与地形指引", 21, true);
        Chip(head, "关闭  Esc", () => ShowGuide(false));
        var tabs = Row(drawer);
        var scroller = Put(drawer, new ScrollContainer
        {
            CustomMinimumSize = new(490, 540),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, MouseForcePassScrollEvents = false
        });
        var terrain = Column(scroller, 9);
        var scroll = Put(drawer, new ScrollContainer
        {
            CustomMinimumSize = new(490, Mathf.Clamp(Size.Y - 260, 250, 620)),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, MouseForcePassScrollEvents = false
        });
        var tools = Column(scroll, 8);
        scroll.Hide();
        var a = Chip(tabs, "地表颜色与材质", scroller.Show, Sage);
        var b = Chip(tabs, "工具与气候", scroll.Show, Honey);
        a.Pressed += scroll.Hide;
        b.Pressed += scroller.Hide;
        a.SizeFlagsHorizontal = b.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var license = ScrollColumn(drawer, 490);
        var licenseScroll = license.GetParent<ScrollContainer>();
        licenseScroll.CustomMinimumSize = new(490, 540);
        licenseScroll.Hide();
        var fonts = Chip(tabs, PaperHud.L("字体许可", "Font license"), licenseScroll.Show);
        fonts.Name = "FontLicense";
        fonts.Pressed += scroller.Hide;
        fonts.Pressed += scroll.Hide;
        a.Pressed += licenseScroll.Hide;
        b.Pressed += licenseScroll.Hide;
        PaperHud.Emphasize(Text(license, "Noto Sans SC", 18));
        Paragraph(license, FileAccess.GetFileAsString("res://Resources/Fonts/OFL.txt"), 15, 451);

        static void Entry(Node parent, string color, string title, string body)
        {
            var row = Row(parent);
            row.AddThemeConstantOverride("separation", 12);
            var swatch = Put(row, new Panel { CustomMinimumSize = new(12, 0) });
            swatch.AddThemeStyleboxOverride("panel", Box(new Color(color), 6));
            var copy = Column(row, 2);
            Text(copy, title, 17);
            var label = Text(copy, body, 15);
            label.AddThemeColorOverride("font_color", new Color("615b50"));
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.CustomMinimumSize = new(434, 0);
        }
        Entry(terrain, "e8c782", "暖黄浅米  ·  干沙土", "松散而缺水的沙洲和河堤适合梭梭、沙棘。靠近溪水会长出胡杨和野花草甸。");
        Entry(terrain, "936747", "深暖褐  ·  湿润土", "潮滩退水或雨后，湿土利于芦苇、野花和水青冈幼苗扎根。");
        Entry(terrain, "8ab67a", "柔绿  ·  苔衣表土", "低盐温润的缓坡上，草本、灌木和乔木逐层生长。林缘的草甸会引来梅花鹿。");
        Entry(terrain, "859ca3", "青灰条纹  ·  裸露基岩", "陡坡或 N 疏浚后常见。缺土时树木和芦苇无法扎根。引浑水淤积、用 X 震碎表岩，或等风化出薄土，再让先锋草本定居。");
        Entry(terrain, "d6e6ed", "纯白  ·  高寒积雪", "山顶低至 1.5°C 时开始积雪。融水滋养雪线下的嵩草和雪绒花，也会引来岩羊。");
        Entry(terrain, "77cacc", "浅青与白沫  ·  浅水", "淡水浅滩育芦苇，温暖微咸的滩地育红树。白鹭在水边觅食，深水可见鱼群。");
        Entry(terrain, "c89753", "棕黄  ·  含沙浊流", "流速放缓后泥沙沉降，形成沙洲和三角洲，也能为疏浚后的裸岩补土。");
        Entry(terrain, "826052", "四壁剖面  ·  地层", "从下往上看深褐基岩、浅灰硬岩、黄土，再到雪冠与青绿水体。沿边造山或疏浚能看到剖面变化。");

        Entry(tools, "dfa56b", "左键施作  ·  Alt 反向  ·  Esc 收起", "点工具旁的 − 或 ＋，也可以用 [ ] 或 Ctrl + 滚轮调整半径。右键旋转，中键平移，滚轮缩放。");
        Entry(tools, "8ab67a", "空格暂停  ·  1 / 2 / 3 变速", "点左上角气温展开环境与光照。F1 隐藏界面，F2 查看模拟详情，Tab 切换视图，J 打开图鉴。");
        var controller = _game.ToolController!;
        foreach (var category in controller.Categories.All)
        {
            Text(tools, category.DisplayName + "   /   " + category.Description, 16);
            foreach (var tool in controller.Tools.All.Where(t => t.CategoryId == category.Id))
            {
                var line = Row(tools);
                var name = Text(line, $"{tool.ShortcutKeyLabel}  {tool.DisplayName}", 15);
                name.CustomMinimumSize = new(100, 0);
                var desc = Text(line, tool.Description, 14);
                desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                desc.CustomMinimumSize = new(348, 0);
                desc.AddThemeColorOverride("font_color", new Color("615b50"));
            }
        }
        Entry(tools, "93bacc", "纬度与来风  ·  从哪里吹来", "沙盒可拖动或滚轮调纬，随机生成后也能修改。关卡中纬度固定。沿罗盘拖 C，来自赤道的风偏暖，来自极地的风偏冷，南北半球相反。山地可冷到海平面温区以下。");
        Entry(tools, "57afbf", "洋流  ·  暖橙与冷蓝", "G 从海平面下的水域起笔，拖向下游，Alt 选寒流。每次重设一处来源。筑堤或抬山可截流，开渠灌水后可复通。海风会把水汽和冷暖带上岸。");
        Entry(tools, "57afbf", "雪线供水与溢流", "山顶凝霜，雪底缓慢排水。下游遇堤先蓄湖，持续来水会漫顶并冲刷松土。闭环瓶的供水受瓶内水量限制。");
    }
}
