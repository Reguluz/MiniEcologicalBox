using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Data;
using InModifiedYear.Ecology;
using InModifiedYear.Goals;
using InModifiedYear.Simulation;

namespace InModifiedYear.UI;

public partial class CozyScenarioHud : Control
{
    private GameBootstrap _game = null!;
    private ScenarioDefinition Scenario => _game.Scenario!;
    private SimulationPipeline Pipeline => _game.Pipeline!;
    private EcologySimulationSystem Ecology => _game.Ecology!;
    private SimulationParameters Climate => Pipeline.Parameters!;
    private PanelContainer _guide = null!, _banner = null!, _toast = null!;
    private VBoxContainer _body = null!, _metrics = null!;
    private Label _title = null!, _notice = null!, _progressText = null!, _holdText = null!;
    private ProgressBar _progress = null!, _hold = null!;
    private readonly List<Action> _refresh = [];
    private readonly Dictionary<string, Button> _tabs = new();
    private readonly List<Action> _sync = [];
    private string[] _preview = [];
    private ImageTexture? _map;
    private double _toastTime;
    private static readonly Color Ink = new("36584d"), Sage = new("d9e9ce"), Honey = new("f7dfb8");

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

    private PanelContainer Card(string name, float anchor, int x, int y, int radius = 20, bool bottom = false)
    {
        var card = Put(this, new PanelContainer
        {
            Name = name, MouseFilter = MouseFilterEnum.Stop, MouseForcePassScrollEvents = false,
            AnchorLeft = anchor, AnchorRight = anchor, OffsetLeft = x, OffsetRight = x, OffsetTop = y, OffsetBottom = y,
            AnchorTop = bottom ? 1 : 0, AnchorBottom = bottom ? 1 : 0,
            GrowVertical = bottom ? GrowDirection.Begin : GrowDirection.End,
            GrowHorizontal = anchor == 1 ? GrowDirection.Begin : anchor == 0 ? GrowDirection.End : GrowDirection.Both
        });
        var style = Box(new Color("fff8eaf2"), radius, 16, 13);
        style.ShadowSize = 8;
        style.ShadowOffset = new(0, 3);
        style.ShadowColor = new Color("37241620");
        style.BorderColor = new Color("ffffffce");
        style.SetBorderWidthAll(1);
        card.AddThemeStyleboxOverride("panel", style);
        // Follow minimum size on collapse and when changing scenarios.
        card.MinimumSizeChanged += () =>
        {
            card.ResetSize();
            card.Position = new Vector2((Size.X - card.Size.X) * anchor + x, bottom ? Size.Y - card.Size.Y + y : y);
        };
        return card;
    }

    private static Label Text(Node parent, string text, int size = 16, bool expand = false)
    {
        var label = Put(parent, new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore });
        if (expand) label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", Ink);
        return label;
    }

    private static Button Chip(Node parent, string text, Action? pressed, Color? color = null)
    {
        var b = Put(parent, new Button
        {
            Text = text, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop,
            CustomMinimumSize = new(0, 34)
        });
        b.AddThemeStyleboxOverride("normal", Box(color ?? new Color("edeadf"), 16, 13));
        b.AddThemeStyleboxOverride("hover", Box(new Color("c6e5d5"), 16, 13));
        b.AddThemeStyleboxOverride("pressed", Box(new Color("acd5be"), 16, 13));
        b.AddThemeStyleboxOverride("hover_pressed", Box(new Color("acd5be"), 16, 13));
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
        if (game.Lighting.Initialized) BuildDayControls();
        var header = Row(Card("ChapterBar", 0.5f, 0, 22, 32));
        header.AddThemeConstantOverride("separation", 9);
        int i = 0;
        foreach (var s in game.Scenarios.All)
        {
            var tab = Chip(header, s.IsCreative ? "创造 · 生态瓶" : $"Demo {++i:00}",
                () => { if (s != Scenario) game.SwitchScenario(s.Id); });
            tab.TooltipText = game.Climates.TryGet(s.TargetClimateId, out var profile)
                ? $"{s.DisplayName}  ·  {profile.DisplayName}" : s.DisplayName;
            tab.ToggleMode = true;
            tab.Pressed += () => tab.SetPressedNoSignal(s == Scenario);
            _tabs.Add(s.Id, tab);
        }
        _metrics = Column(header, 2);
        _metrics.CustomMinimumSize = new(212, 0);
        var labels = Row(_metrics);
        _progressText = Text(labels, "", 14, true);
        _holdText = Text(labels, "", 14);
        _progress = Meter(_metrics, new Color("69ad87"));
        _hold = Meter(_metrics, new Color("e3a75b"));
        Chip(header, "?  玩法与地形指引", () => ShowGuide(!_guide.Visible), Honey).Name = "GuideButton";

        var column = Column(Card("Recipe", 1, -22, 22), 10);
        var title = Row(column);
        _title = Text(title, "", 19, true);
        var toggle = Chip(title, "收起", null);
        toggle.Name = "Fold";
        _body = Column(column, 9);
        _body.CustomMinimumSize = new(292, 0);
        toggle.Pressed += () =>
        {
            _body.Visible = !_body.Visible;
            toggle.Text = _body.Visible ? "收起" : "展开";
            Highlight([]);
        };
        _banner = Card("Celebration", 0.5f, 0, 109, 27);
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
        _toast = Card("Toast", 0.5f, 0, 109);
        _notice = Text(_toast, "");
        _toast.Hide();
        BuildGuide();
        game.Goals.ScenarioCompleted += Celebrate;
        Pipeline.SimulationReset += Rebuild;
        Pipeline.SnapshotUpdated += Snapshot;
        Rebuild();
    }

    private Label? _time;
    private Button? _auto;
    private int _lastMinute = -1;
    private readonly List<(Button Button, float Hour)> _times = [];

    private void BuildDayControls()
    {
        var clock = _game.Lighting;
        var card = Card("DayControls", 0, 22, -22, 28, bottom: true);
        var row = Row(card);
        row.AddThemeConstantOverride("separation", 5);
        _time = Text(row, "", 16);
        _time.CustomMinimumSize = new(58, 0);
        _auto = Chip(row, "自动", () => clock.Automatic = !clock.Automatic, Honey);
        _auto.TooltipText = "自动流转跟随暂停与倍速  ·  再按锁定当前时刻";
        _auto.ToggleMode = true;
        foreach (var phase in clock.Profile.Phases.Where(p => p.Shortcut).OrderBy(p => p.Hour == 0 ? 24 : p.Hour))
        {
            var button = Chip(row, phase.DisplayName, () => clock.LockPhase(phase.Id),
                phase.Zenith.Lerp(Colors.White, 0.72f));
            button.ToggleMode = true;
            button.TooltipText = $"锁定光照  ·  {TimeText((int)(phase.Hour * 60))}";
            _times.Add((button, phase.Hour));
        }
    }

    private static string TimeText(int minute) => $"{minute / 60:00}:{minute % 60:00}";

    private void UpdateDayControls()
    {
        if (_time == null || _auto == null) return;
        var clock = _game.Lighting;
        int minute = (int)(clock.Hour * 60);
        if (minute != _lastMinute) _time.Text = TimeText(_lastMinute = minute);
        _auto.SetPressedNoSignal(clock.Automatic);
        foreach (var (button, hour) in _times)
            button.SetPressedNoSignal(!clock.Automatic && clock.Hour == hour);
    }

    public override void _ExitTree()
    {
        if (_game == null) return;
        _game.Goals.ScenarioCompleted -= Celebrate;
        Pipeline.SimulationReset -= Rebuild;
        Pipeline.SnapshotUpdated -= Snapshot;
    }

    private void Celebrate(string id)
    {
        _restoreBanner = true;
        _banner.Visible = !_guide.Visible;
        _banner.Modulate = new Color(1, 1, 1, 0);
        CreateTween().TweenProperty(_banner, "modulate:a", 1f, 0.5);
    }

    private void Rebuild()
    {
        Highlight([]);
        _toast.Hide();
        _banner.Hide();
        _guide.Hide();
        _restoreBanner = false;
        _deficit = null;
        _refresh.Clear();
        _sync.Clear();
        foreach (var child in _body.GetChildren())
        {
            _body.RemoveChild(child);
            child.QueueFree();
        }
        _body.Show();
        _title.GetParent().GetNode<Button>("Fold").Text = "收起";
        foreach (var (id, tab) in _tabs) tab.SetPressedNoSignal(Scenario.Id == id);
        _metrics.Visible = !Scenario.IsCreative;
        _title.Text = Scenario.IsCreative ? "自制生态瓶" : Scenario.DisplayName;
        if (_game.Goals.Target is { } target)
        {
            ClimateCard(target);
            Snapshot(0);
            return;
        }
        if (Scenario.IsCreative) Creative();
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
        var key = Row(_body);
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
        Text(hint, "当前区域气候", 14, true);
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
            Rule(c.Id, c.ConditionLabel, () => (float)goals.Counts[c.Id] / Math.Max(1, goals.RegionCells), new Color("efeedf"));
        var legend = Row(_body);
        Text(legend, "悬停诊断", 14, true);
        Text(legend, "● 达标   ", 14).AddThemeColorOverride("font_color", new Color("337851"));
        _deficit = Text(legend, "● 未达标", 14);
        _deficit.AddThemeColorOverride("font_color", new Color("a46018"));
        Text(_body, "本关调整   ·   ★ 推荐工具", 16);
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
        UpdateDayControls();
        if (_metrics.Visible)
        {
            double duration = Math.Max(0.01f, Scenario.RequiredStabilitySeconds);
            double target = _game.Goals.StabilityElapsedSeconds / duration;
            _hold.Value = _game.Goals.Completed ? 1 : Mathf.MoveToward(_hold.Value, target, delta * 8 / duration);
        }
        foreach (var sync in _sync) sync();
        if (_toastTime > 0 && (_toastTime -= delta) <= 0) _toast.Hide();
    }

    private void Creative()
    {
        Text(_body, $"全部工具已开放  ·  {_game.ToolController!.Categories.Count} 类 / {_game.ToolController.Tools.Count} 项", 15);
        void Slider(string title, double min, double max, double step, Func<double> get, Action<double> set, string unit)
        {
            var row = Row(_body);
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
        Slider("气温", -8, 34, 1, () => Climate.BaseTemperatureC, v => _game.ToolController!.SetTemperature((float)v), "°C");
        Slider("风速", 0.05, 2.5, 0.01, () => Climate.WindSpeed, v => Climate.WindSpeed = (float)v, "m/s");
        Slider("降水", 0, 5, 0.01, () => Climate.BasePrecipitation * 1000, v => Climate.BasePrecipitation = (float)v / 1000, "mm/s");

        void Pair(string a, string b, Func<bool> first, Action<bool> select)
        {
            var row = Row(_body);
            var left = Chip(row, a, () => select(true));
            var right = Chip(row, b, () => select(false));
            left.ToggleMode = right.ToggleMode = true;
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
        Chip(_body, "导出生态瓶预设 JSON", ExportPreset, Honey);
        var monitor = Chip(_body, $"物种监测  ·  {Ecology.Species.Count} 种    ＋", null, Sage);
        var scroll = Put(_body, new ScrollContainer
        {
            Visible = false, CustomMinimumSize = new(280, 363),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, MouseForcePassScrollEvents = false
        });
        monitor.Pressed += () =>
        {
            scroll.Visible = !scroll.Visible;
            monitor.Text = $"物种监测  ·  {Ecology.Species.Count} 种    " + (scroll.Visible ? "－" : "＋");
            Highlight([]);
        };
        var list = Column(scroll, 3);
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        foreach (var d in Ecology.Species.All.OrderByDescending(d => d.CategoryId))
        {
            bool plant = d.CategoryId == "plant";
            var counts = plant ? Ecology.ActiveFloraCells : Ecology.ActiveFaunaCounts;
            SpeciesRow(list, d.DisplayName + (plant ? "  ·  格" : "  ·  只"), [d.Id], () => counts.GetValueOrDefault(d.Id));
        }
        foreach (var sync in _sync) sync();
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
            schema_version = 1, preset_id = id, title = style.DisplayName,
            created_at_utc = now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
            game_version = string.IsNullOrWhiteSpace(version) ? "0.1.0" : version,
            source_scenario_id = Scenario.Id, container_style_id = style.Id,
            boundary_policy_id = Climate.BoundaryPolicyId, terrain_preset_code = Pipeline.TerrainPresetCode,
            grid_resolution = Pipeline.Config!.GridResolution,
            world_size_meters = Pipeline.Config.GridResolution * Climate.CellLength,
            environment = new
            {
                base_temperature_c = Climate.BaseTemperatureC, wind_direction = new[] { direction.X, direction.Y },
                wind_speed = Climate.WindSpeed, base_precipitation = Climate.BasePrecipitation,
                sea_level_m = Pipeline.Config.SeaLevel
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
            _restoreBanner = _banner.Visible;
            _banner.Hide();
            _toast.Hide();
        }
        else if (_restoreBanner) _banner.Show();
        _guide.Visible = show;
    }

    public override void _Input(InputEvent e)
    {
        if (_guide is { Visible: true } && e is InputEventKey { Keycode: Key.Escape, Pressed: true })
        {
            ShowGuide(false);
            GetViewport().SetInputAsHandled();
        }
    }

    private void BuildGuide()
    {
        _guide = Card("GuideDrawer", 0.5f, -212, 108);
        _guide.Hide();
        var drawer = Column(_guide, 14);
        var head = Row(drawer);
        Text(head, "玩法与地形指引", 21, true);
        Chip(head, "关闭  Esc", () => ShowGuide(false));
        var tabs = Row(drawer);
        var terrain = Column(drawer, 12);
        var tools = Column(drawer, 8);
        tools.Hide();
        var a = Chip(tabs, "地表颜色与材质", terrain.Show, Sage);
        var b = Chip(tabs, "工具与雪线", tools.Show, Honey);
        a.Pressed += tools.Hide;
        b.Pressed += terrain.Hide;
        a.SizeFlagsHorizontal = b.SizeFlagsHorizontal = SizeFlags.ExpandFill;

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

        Entry(tools, "dfa56b", "左键施作  ·  Alt 反向  ·  Esc 收起", "用 [ ] 或 Ctrl + 滚轮调整半径。悬停右侧条件查看观测区，绿色达标、橙色待调。同一格需满足所有条件，达标面积需连续保持。");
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
                desc.AddThemeColorOverride("font_color", new Color("615b50"));
            }
        }
        Entry(tools, "93bacc", "全局气温  ·  − / =  调节雪线", "底栏可调 −8 至 34°C。降温扩大积雪，升温释放融水。温泉只影响局地。");
        Entry(tools, "57afbf", "雪线供水与溢流", "山顶凝霜，雪底缓慢排水。下游遇堤先蓄湖，持续来水会漫顶并冲刷松土。闭环瓶的供水受瓶内水量限制。");
    }
}
