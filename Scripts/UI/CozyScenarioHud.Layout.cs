using Godot;
using InModifiedYear.Core;

namespace InModifiedYear.UI;

public partial class CozyScenarioHud
{
    private PaperHud _paper = null!;
    private PanelContainer _status = null!, _recipe = null!, _tools = null!;
    private VBoxContainer _environment = null!, _right = null!, _page = null!;
    private HBoxContainer _menu = null!;
    private Button _conditions = null!, _pause = null!, _speed = null!, _sandbox = null!, _more = null!;
    private Label _weatherData = null!, _life = null!, _wind = null!, _overlay = null!;
    private bool _sandboxOpen;

    private static PanelContainer Inset(Node parent, string name)
    {
        var inset = Put(parent, new PanelContainer { Name = name });
        inset.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        return inset;
    }

    private void BuildStatus()
    {
        _hudLayer = GetParent<CanvasLayer>();
        _tools = _game.ToolDock!.GetParent<PanelContainer>();
        _game.ToolController!.ApplyPaper(_paper);
        _paper.Frame(_tools);
        // ResetSize alone retains the old left edge when the row shrinks.
        void FitDock()
        {
            _tools.ResetSize();
            _tools.Position = new Vector2(Mathf.Round((Size.X - _tools.Size.X) * .5f), Size.Y - _tools.Size.Y - 22);
        }
        _tools.MinimumSizeChanged += FitDock;
        Resized += FitDock;
        FitDock();

        _status = _hudLayer.GetNode<PanelContainer>("Card");
        _status.Theme = Theme;
        _status.MouseForcePassScrollEvents = false;
        _paper.Frame(_status);
        _status.MinimumSizeChanged += _status.ResetSize;
        var statusStack = _status.GetNode<VBoxContainer>("StatusStack");
        var row = Row(statusStack);
        statusStack.MoveChild(row, 0);
        row.AddThemeConstantOverride("separation", 6);
        _conditions = Chip(row, "气象", () =>
        {
            bool open = !_environment.Visible;
            _game.DebugPanel!.Hide();
            _environment.Visible = open;
        });
        _conditions.Name = "Environment";
        _conditions.TooltipText = "展开天气、光照、尺度与纬度  ·  F2 查看模拟详情";
        _conditions.CustomMinimumSize = new(140, 34);
        _conditions.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        PaperHud.ButtonStyle(_conditions, quiet: true);
        _paper.Mark(_conditions, 0, 25);

        _time = Text(row, "—", 16);
        _time.CustomMinimumSize = new(48, 0);
        var clock = _game.SimClock!;
        _pause = Chip(row, "暂停", clock.TogglePause);
        _pause.Name = "PauseSimulation";
        _pause.TooltipText = "空格  ·  暂停或按原倍速继续";
        _speed = Chip(row, "1×", () => clock.SetSpeed(clock.PlaybackSpeed switch
        {
            SimulationClock.SpeedPreset.Normal => SimulationClock.SpeedPreset.Fast,
            SimulationClock.SpeedPreset.Fast => SimulationClock.SpeedPreset.Ultra,
            _ => SimulationClock.SpeedPreset.Normal
        }), Sage);
        _speed.Name = "CycleSpeed";
        _speed.CustomMinimumSize = new(44, 34);
        _speed.TooltipText = "切换 1×、2×、4×  ·  快捷键 1、2、3";

        _overlay = Text(statusStack, "", 14);
        _overlay.Name = "OverlayName";
        _overlay.Hide();
        _environment = Column(statusStack);
        _environment.Name = "EnvironmentDetails";
        _environment.Hide();
        _weatherData = Text(_environment, "");
        _wind = Text(_environment, "");
        _life = Text(_environment, "");
        Put(_environment, new HSeparator());
        BuildDayControls();
        var detail = Chip(_environment, "模拟详情  F2", _game.DebugPanel!.Show);
        detail.Name = "Details";
        _game.DebugPanel.VisibilityChanged += () =>
        {
            if (_game.DebugPanel.Visible) _environment.Hide();
        };
        _status.ResetSize();
    }

    private void RefreshStatus()
    {
        var clock = _game.SimClock!;
        _pause.Text = clock.IsPaused ? PaperHud.L("继续", "Resume") : PaperHud.L("暂停", "Pause");
        _speed.Text = $"{(int)clock.PlaybackSpeed}×";
        _overlay.Visible = _game.Renderer!.CurrentOverlayMode != 0;
        if (_overlay.Visible) _overlay.Text = _game.Renderer.CurrentOverlayName + "    ·    Tab 切换";
        bool rain = _game.Sky.Contains('雨') || _game.Sky.Contains('雪');
        var icon = _paper.Icon(rain ? 6 : 0);
        if (_conditions.Icon != icon) _conditions.Icon = icon;
        string temperature = Pipeline.LatestSnapshot is { TickIndex: > 0 } s
            ? $"{s.MeanTemperatureC:0.0} °C" : Pipeline.IsInitializing ? PaperHud.L("准备中", "Loading") : PaperHud.L("气象", "Weather");
        _conditions.Text = temperature + (_environment.Visible ? "  −" : "  ＋");
        if (!_environment.Visible) return;
        _weatherData.Text = _game.Conditions.Length > 0 ? _game.Conditions.TrimEnd() :
            Pipeline.IsInitialized || Pipeline.IsInitializing ? "等待气象读数" : "模拟暂不可用，请查看 F2 详情";
        _wind.Text = $"风吹向{GameBootstrap.Bearing(Climate.GetNormalizedWindDirection())}   ·   {Climate.WindSpeed:F1} m/s";
        _life.Text = _game.LifeSummary.TrimEnd();
    }

    // The right frame owns one navigation row and one page. Opening settings,
    // help or the sound controls replaces that page without resetting the board.
    private HBoxContainer BuildNavigation(bool hasLessons)
    {
        _recipe = Put(this, new PanelContainer
        {
            Name = "Recipe", MouseFilter = MouseFilterEnum.Stop, MouseForcePassScrollEvents = false,
            AnchorLeft = 1, AnchorRight = 1, GrowHorizontal = GrowDirection.Begin
        });
        _paper.Frame(_recipe);
        void FitPage()
        {
            _recipe.ResetSize();
            _recipe.Position = new Vector2(Size.X - _recipe.Size.X - 22, 22);
        }
        _recipe.MinimumSizeChanged += FitPage;
        Resized += FitPage;
        FitPage();
        _right = Column(_recipe, 8);
        var rail = Row(_right);
        rail.Name = "ChapterBar";
        rail.AddThemeConstantOverride("separation", 6);
        if (hasLessons)
        {
            var stages = Chip(rail, PaperHud.L("关卡", "Stages"), OpenLessonPicker);
            stages.Name = "ChooseLesson";
            stages.CustomMinimumSize = new(PaperHud.English ? 97 : 80, 34);
            _paper.Mark(stages, 1);
        }
        _return = Chip(rail, PaperHud.L("自由沙盒", "Sandbox"), _game.ReturnToSandbox);
        _return.Name = "ReturnToSandbox";
        _return.CustomMinimumSize = new(PaperHud.English ? 86 : 81, 34);
        _return.TooltipText = "离开当前关卡，按之前的种子与尺度重新生成自由沙盒";
        _sandbox = Chip(rail, "沙盒", () =>
        {
            _sandboxOpen = !_page.Visible;
            Highlight([]);
            CloseOptions();
        });
        _sandbox.Name = "SandboxSettings";
        _sandbox.TooltipText = "天气、边界、物种监测与地形管理";
        _more = Chip(rail, "更多", () =>
        {
            bool show = !_menu.Visible && !_mixer.Visible && !_guide.Visible;
            if (!show) CloseOptions();
            _menu.Visible = show;
            RefreshPage();
        });
        _more.Name = "Options";
        // Keep navigation visually quieter than the selected gesture and next action.
        PaperHud.ButtonStyle(_return, quiet: true);
        PaperHud.ButtonStyle(_more, quiet: true);
        _more.CustomMinimumSize = new(PaperHud.English ? 58 : 48, 34);
        _menu = Row(_right);
        _menu.Name = "QuickOptions";
        _menu.Hide();
        Chip(_menu, "玩法指引", () => ShowGuide(true), Honey).Name = "GuideButton";
        BuildMixer(_menu);
        BuildViewToggle(_menu);
        _page = Column(_right, 6);
        _page.Name = "ContextPage";
        return rail;
    }

    private void CloseOptions()
    {
        _menu.Hide();
        _mixer.Hide();
        if (_guide.Visible) ShowGuide(false);
        RefreshPage();
    }

    private void RefreshPage()
    {
        bool other = _menu.Visible || _guide.Visible || _mixer.Visible;
        _more.Text = other ? PaperHud.L("返回", "Back") : PaperHud.L("更多", "More");
        _page.Visible = !other && (!Scenario.IsCreative || _sandboxOpen);
        _sandbox.Visible = Scenario.IsCreative;
        _sandbox.Text = _page.Visible ? PaperHud.L("收起", "Close") : PaperHud.L("沙盒", "Sandbox");
    }

    private void RefreshPanels()
    {
        _status.Visible = _recipe.Visible = !LessonPickerOpen;
        _tools.Visible = !_game.ToolController!.ObservationOnly && !LessonPickerOpen && !JournalOpen;
    }
}
