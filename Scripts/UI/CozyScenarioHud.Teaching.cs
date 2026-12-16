using System;
using System.Linq;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Data;
using InModifiedYear.Teaching;
using static InModifiedYear.UI.PaperHud;

namespace InModifiedYear.UI;

public partial class CozyScenarioHud
{
    private TeachingScenario[] _lessons = [];
    private Button _return = null!, _leave = null!, _enter = null!;
    private Button[] _choices = [];
    private ColorRect _picker = null!;
    private Label _previewTitle = null!, _purpose = null!, _watch = null!,
        _region = null!, _warning = null!, _feedback = null!;
    private TextureRect _landscape = null!;
    private (HBoxContainer Row, TextureRect Icon, Label Tool, Label Text)[] _route = [];
    private int[] _sectionIndex = [];
    private Control? _previousFocus;
    private SimulationClock.SpeedPreset _previousSpeed;
    private bool _cameraActive;
    private int _selection;
    private bool LessonPickerOpen => _picker?.Visible == true;
    internal bool BlockingWorldInput => JournalOpen || LessonPickerOpen;

    private static Label Paragraph(Node parent, string text, int size, int width)
    {
        var label = Text(parent, text, size);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.CustomMinimumSize = new(width, 0);
        label.AddThemeConstantOverride("line_spacing", 3);
        return label;
    }

    private static VBoxContainer LessonInset(Node parent, Color color, int padding = 14)
    {
        var panel = Put(parent, new PanelContainer());
        panel.AddThemeStyleboxOverride("panel", Box(color, 15, padding, padding));
        return Column(panel, 7);
    }

    private static VBoxContainer ScrollColumn(Node parent, float width)
    {
        var scroll = Put(parent, new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new(width, 0),
            MouseForcePassScrollEvents = false, FollowFocus = true
        });
        var column = Column(scroll, 6);
        column.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return column;
    }

    private string ToolLine(TutorialStep step)
    {
        var tool = _game.ToolController!.Tools.GetOrDefault(step.ToolId)!;
        return $"{tool.ShortcutKeyLabel}   {Copy(tool.DisplayName)}";
    }

    private static string Duration(TutorialStep step) => step.Seconds <= 0 ? "" :
        L($"约 {step.Seconds:0.#} 秒", $"~{step.Seconds:0.#} s");

    private string Gesture(TutorialStep step, bool inMode = false)
    {
        string action = Copy(step.Instruction);
        if (!step.Reverse) return action;
        var mode = Copy(_game.ToolController!.Tools.GetOrDefault(step.ToolId)!.SecondaryModeLabel);
        return inMode ? $"{mode}  ·  {action}" :
            L($"切到「{mode}」或按住 Alt\n", $"Switch to {mode} or hold Alt.\n") + action;
    }

    private static TextureRect Illustration(Node parent, string name, int width, int height) =>
        Put(parent, new TextureRect
        {
            Name = name, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            CustomMinimumSize = new(width, height), MouseFilter = MouseFilterEnum.Ignore
        });

    private void BuildLessonPicker()
    {
        _lessons = _game.Scenarios.All.OfType<TeachingScenario>().Where(lesson =>
        {
            if (lesson.Tutorial.All(step => _game.ToolController!.Tools.TryGet(step.ToolId, out var tool) &&
                (!step.Reverse || tool.SupportsReverseMode))) return true;
            GD.PushWarning($"Missing tool or mode for {lesson.Id}");
            return false;
        }).ToArray();
        _picker = Put(this, new ColorRect
        {
            Name = "LessonPicker", Color = new Color("33251569"), Visible = false,
            MouseFilter = MouseFilterEnum.Stop, MouseForcePassScrollEvents = false
        });
        _picker.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var center = Put(_picker, new CenterContainer());
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var paper = Put(center, new PanelContainer { Name = "JourneyBook", CustomMinimumSize = new(1110, English ? 688 : 644) });
        _paper.Frame(paper, 26, 23);
        var layout = Column(paper, 13);
        var head = Row(layout);
        head.AddThemeConstantOverride("separation", 12);
        Illustration(head, "JourneyMark", 38, 38).Texture = _paper.Icon(1);
        var heading = Text(head, L("山海之旅", "Peaks & Tides"), 27);
        heading.CustomMinimumSize = new(English ? 198 : 108, 0);
        Emphasize(heading, 740);
        Text(head, L("从山谷出发，或去任意一处探索", "Start in the valley or explore any stage."), 15, true)
            .AddThemeColorOverride("font_color", new Color("80613e"));
        var close = Chip(head, L("关闭  Esc", "Close  Esc"), CloseLessonPicker);
        close.Name = "CloseLessons";
        close.FocusMode = FocusModeEnum.All;
        PaperHud.FocusRing(close);
        var pages = Row(layout);
        pages.SizeFlagsVertical = SizeFlags.ExpandFill;
        pages.AddThemeConstantOverride("separation", 20);
        var list = ScrollColumn(pages, English ? 656 : 624);
        list.AddThemeConstantOverride("separation", 7);
        _choices = new Button[_lessons.Length];
        _sectionIndex = new int[_lessons.Length];
        GridContainer? group = null;
        int section = -1;
        for (int i = 0; i < _lessons.Length; i++)
        {
            int index = i;
            var lesson = _lessons[i];
            if (i == 0 || lesson.Section != _lessons[i-1].Section)
            {
                section++;
                var chapter = Row(list);
                chapter.AddThemeConstantOverride("separation", 9);
                var chapterTitle = Text(chapter, Copy(lesson.Section), 17);
                Emphasize(chapterTitle);
                chapterTitle.AddThemeColorOverride("font_color", new Color("76532a"));
                Put(chapter, new ColorRect
                {
                    Color = new Color("b07d4066"), CustomMinimumSize = new(0, 1),
                    SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter
                });
                group = Put(list, new GridContainer { Columns = 3 });
                group.AddThemeConstantOverride("h_separation", 10);
            }
            _sectionIndex[i] = section % 5;
            var button = Chip(group!, "", () => PreviewLesson(index));
            button.Name = $"Lesson{i+1:00}";
            button.Alignment = HorizontalAlignment.Left;
            button.ToggleMode = true;
            PaperHud.ButtonStyle(button);
            PaperHud.FocusRing(button);
            button.FocusMode = FocusModeEnum.All;
            button.CustomMinimumSize = new(English ? 210 : 194, 48);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.AddThemeFontSizeOverride("font_size", English ? 15 : 16);
            _choices[i] = button;
        }
        Put(pages, new VSeparator());
        var preview = ScrollColumn(pages, English ? 420 : 396);
        preview.AddThemeConstantOverride("separation", 7);
        _landscape = Illustration(preview, "JourneyLandscape", 0, English ? 140 : 164);
        _region = Text(preview, "", 15);
        _region.Name = "JourneyRegion";
        _region.AddThemeColorOverride("font_color", new Color("95612a"));
        _previewTitle = Paragraph(preview, "", 24, 358);
        _previewTitle.Name = "JourneyTitle";
        Emphasize(_previewTitle, 740);
        _purpose = Paragraph(preview, "", 16, 358);
        _purpose.Name = "JourneyPurpose";
        _purpose.AddThemeColorOverride("font_color", Muted);
        var route = LessonInset(preview, new Color("f8e3b7"), 11);
        int maxSteps = _lessons.Select(l => l.Tutorial.Length).DefaultIfEmpty().Max();
        _route = new (HBoxContainer, TextureRect, Label, Label)[maxSteps];
        for (int i = 0; i < _route.Length; i++)
        {
            var row = Row(route);
            row.AddThemeConstantOverride("separation", 10);
            var icon = Illustration(row, $"GestureMark{i+1}", 36, 36);
            icon.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            var instructions = Column(row, 1);
            instructions.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var tool = Text(instructions, "", 14);
            tool.AddThemeColorOverride("font_color", Ochre);
            Emphasize(tool);
            var text = Paragraph(instructions, "", 16, 298);
            text.AddThemeConstantOverride("line_spacing", 0);
            text.Name = $"JourneyGesture{i+1}";
            _route[i] = (row, icon, tool, text);
        }
        _watch = Paragraph(preview, "", 15, 358);
        _watch.Name = "JourneyReadings";
        _watch.AddThemeColorOverride("font_color", new Color("496139"));
        Put(layout, new HSeparator());
        var footer = Row(layout);
        _warning = Paragraph(footer, "", 15, 520);
        _warning.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _warning.AddThemeColorOverride("font_color", Muted);
        _leave = Chip(footer, L("自由沙盒", "Sandbox"), () => { CloseLessonPicker(); _game.ReturnToSandbox(); });
        _leave.Name = "LeaveLessons";
        _leave.FocusMode = FocusModeEnum.All;
        PaperHud.FocusRing(_leave);
        _enter = Chip(footer, "进入关卡", () =>
        {
            CloseLessonPicker();
            if (Scenario != _lessons[_selection]) _game.SwitchScenario(_lessons[_selection].Id);
        }, Honey);
        _enter.Name = "EnterLesson";
        PaperHud.ButtonStyle(_enter, PaperHud.Green);
        Emphasize(_enter);
        _enter.CustomMinimumSize = new(168, 48);
        _enter.FocusMode = FocusModeEnum.All;
        PaperHud.FocusRing(_enter);
        _enter.AddThemeFontSizeOverride("font_size", 19);
        _enter.FocusNext = _enter.GetPathTo(close);
        close.FocusPrevious = close.GetPathTo(_enter);
    }

    private void PreviewLesson(int index)
    {
        _selection = index;
        var lesson = _lessons[index];
        for (int i = 0; i < _choices.Length; i++)
        {
            _choices[i].Text = $"{i+1:00}   {Copy(_lessons[i].DisplayName)}" + (Scenario == _lessons[i] ? " •" : "");
            _choices[i].TooltipText = Copy(_lessons[i].Description);
            _choices[i].SetPressedNoSignal(i == index);
        }
        _landscape.Texture = _paper.Landscape(_sectionIndex[index]);
        _region.Text = Copy(lesson.Section) + L($"   ·   第 {index+1:00} 关", $"   ·   Stage {index+1:00}") +
            (Scenario == lesson ? L("   ·   正在游玩", "   ·   Playing") : "");
        _previewTitle.Text = Copy(lesson.DisplayName);
        _purpose.Text = Copy(lesson.Description);
        for (int i = 0; i < _route.Length; i++)
        {
            var (row, icon, caption, text) = _route[i];
            row.Visible = i < lesson.Tutorial.Length;
            if (!row.Visible) continue;
            var step = lesson.Tutorial[i];
            var tool = _game.ToolController!.Tools.GetOrDefault(step.ToolId)!;
            icon.Texture = _paper.Icon(PaperHud.ToolIcon(tool.KernelOpId));
            caption.Text = ToolLine(step) + (step.Seconds > 0 ? "   ·   " + Duration(step) : "");
            text.Text = Gesture(step);
        }
        _watch.Text = $"{SampleArea(lesson)}    {string.Join("  /  ", lesson.Readings.Select(id => Copy(LessonReadings.Label(id))))}";
        _enter.Text = Scenario == lesson ? L("继续游玩", "Resume") : L("进入关卡", "Play stage");
    }

    private void OpenLessonPicker()
    {
        if (BlockingWorldInput || _viewing || _lessons.Length == 0) return;
        _previousFocus = GetViewport().GuiGetFocusOwner();
        CloseOptions();
        _previousSpeed = _game.SimClock!.CurrentSpeed;
        _game.SimClock.SetSpeed(SimulationClock.SpeedPreset.Paused);
        _cameraActive = _game.CameraController!.IsProcessing();
        _game.CameraController.SetProcess(false);
        _game.ToolController!.SetViewing(true);
        _picker.MoveToFront();
        _picker.Show();
        _warning.Text = Scenario.IsCreative
            ? L("进入关卡会清除沙盒的编辑与演替。返回时按原种子和尺度重新生成。", "Leaving resets your sandbox. Only its seed and scale carry over.")
            : L("切换地点会重新生成地形。按 Esc 回到原处。", "Switching stages resets terrain. Press Esc to keep playing here.");
        _leave.Visible = !Scenario.IsCreative;
        PreviewLesson(Scenario is TeachingScenario current ? Math.Max(0, Array.IndexOf(_lessons, current)) : _selection);
        _choices[_selection].GrabFocus();
    }

    private void CloseLessonPicker()
    {
        _picker.Hide();
        _game.CameraController!.SetProcess(_cameraActive);
        _game.ToolController!.SetViewing(false);
        _game.SimClock!.SetSpeed(_previousSpeed);
        if (IsInstanceValid(_previousFocus) && _previousFocus!.IsVisibleInTree()) _previousFocus.GrabFocus();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (LessonPickerOpen) GetViewport().SetInputAsHandled();
    }

    private static readonly Color Muted = new("725c43"), Ochre = new("83491c"), Pine = new("375828");
    private PanelContainer _stageNumber = null!;
    private Label _number = null!, _toolKey = null!, _toolCaption = null!, _duration = null!;
    private PanelContainer[] _readingRows = [];
    private Label[] _currentLabels = [];
    private Button[] _actions = [];
    private TextureRect _toolMark = null!;
    private bool _reverseReady;
    private Button _hint = null!;
    private Label _instruction = null!, _reason = null!;
    private VBoxContainer _details = null!;
    private float?[] _live = [], _before = [];
    private Label[] _baselineLabels = [];
    private bool _observed;
    private string _prompt = "";

    private static string SampleArea(TeachingScenario lesson) =>
        lesson.Readings.Contains("neighbor") ? L("绿圈与邻坡", "Circle & slope") : L("绿圈内", "In the circle");

    private void UpdateFold(Button toggle)
    {
        bool open = _body.Visible;
        string label = open ? L("收起", "Collapse") : L("展开", "Expand");
        toggle.Text = Scenario.IsTeaching ? open ? "−" : "+" : label;
        toggle.AccessibilityName = toggle.TooltipText = label;
        toggle.CustomMinimumSize = new(34, 34);
        ButtonStyle(toggle, quiet: Scenario.IsTeaching);
        toggle.AddThemeFontSizeOverride("font_size", Scenario.IsTeaching ? 21 : 15);
    }

    private void ReadingLabel(Node row, string metric)
    {
        var entry = metric switch { "meadow" => "core:meadow_grass", "deer" => "core:sika_deer", _ => null };
        string label = Copy(LessonReadings.Label(metric));
        if (entry == null || _journal?.HasEntry(entry) != true)
        {
            Text(row, label, 16, true);
            return;
        }
        var link = Put(row, new Button
        {
            Name = "Observe_" + metric, Text = label, Flat = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = HorizontalAlignment.Left,
            FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = metric == "deer" ? L("查看梅花鹿图鉴。读数是适合栖息的格数。", "Sika deer · suitable habitat cells") :
                L("查看野花草甸图鉴", "View wild meadow")
        });
        _paper.Mark(link, 2, 18);
        link.AddThemeFontSizeOverride("font_size", 16);
        foreach (var state in new[] { "normal", "hover", "pressed" })
        {
            link.AddThemeStyleboxOverride(state, Box(state == "normal" ? Colors.Transparent : PaperHud.Leaf, 5));
            link.AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color", new Color("496139"));
        }
        link.Pressed += () => _journal.ShowBook(entry);
    }

    private void ShowClue(bool show)
    {
        _details.Visible = show;
        _hint.Text = show ? L("收起原理", "Hide tips") : L("看原理", "Why?");
    }

    private void SelectAction(int index, bool selectTool)
    {
        _stepIndex = index;
        var step = Scenario.Tutorial[index];
        var tools = _game.ToolController!;
        if (selectTool) tools.SelectTool(step.ToolId);
        tools.GuideTool(step.ToolId);
        for (int i = 0; i < _actions.Length; i++)
            _actions[i].SetPressedNoSignal(i == index);
        var tool = tools.Tools.GetOrDefault(step.ToolId)!;
        _toolMark.Texture = _paper.Icon(ToolIcon(tool.KernelOpId));
        _toolKey.Text = tool.ShortcutKeyLabel;
        _toolCaption.Text = Copy(tool.DisplayName);
        _duration.Text = Duration(step);
        _reverseReady = step.Reverse && tools.ActiveTool?.Id == step.ToolId && tools.Reverse;
        _instruction.Text = Gesture(step, _reverseReady);
        _reason.Text = Copy(step.Explanation);
        for (int i = 0; i < _readingRows.Length; i++)
        {
            bool watching = ((TeachingScenario)Scenario).Readings[i] == step.Watch;
            var rowStyle = Box(watching ? new Color("e1eaba") : Colors.Transparent, 7, 9, 3);
            rowStyle.BorderColor = new Color("779044");
            rowStyle.BorderWidthLeft = watching ? 3 : 0;
            _readingRows[i].AddThemeStyleboxOverride("panel", rowStyle);
            _currentLabels[i].AddThemeColorOverride("font_color", watching ? Pine : Ink);
            _currentLabels[i].AddThemeFontSizeOverride("font_size", watching ? 18 : 16);
        }
        _observed = false;
        _prompt = "";
        Array.Clear(_before);
        foreach (var label in _baselineLabels) label.Text = "—";
        ShowClue(false);
    }

    private void OnLessonStroke(string id, bool reverse, Vector2 start, Vector2 uv)
    {
        // A shortcut or the dock can select the second action too. Do not
        // reselect its tool here: doing so would abort an in-flight stroke.
        int index = Array.FindIndex(Scenario.Tutorial, s => s.ToolId == id && s.Reverse == reverse);
        if (index < 0) return;
        if (index != _stepIndex) SelectAction(index, false);
        var step = Scenario.Tutorial[index];
        if (start.DistanceTo(step.StartUv) > step.RadiusUv)
            _prompt = L("请从绿圈内起笔，读数取自圈内。", "Start inside the green circle to compare readings.");
        else
        {
            if (_before.All(value => value == null) && Scenario is TeachingScenario lesson)
            {
                Array.Copy(_live, _before, _live.Length);
                for (int i = 0; i < _before.Length; i++)
                    _baselineLabels[i].Text = LessonReadings.Format(lesson.Readings[i], _before[i], English);
            }
            _prompt = step.Drag && uv.DistanceTo(step.EndUv) > step.RadiusUv
                ? L("拖到金色箭头末端再松手。", "Release at the tip of the gold arrow.") : "";
        }
    }

    private void BuildLessonCard(TeachingScenario lesson)
    {
        int index = Array.IndexOf(_lessons, lesson);
        _selection = Math.Max(0, index);
        _number.Text = $"{index+1:00}";
        _title.Text = Copy(lesson.DisplayName);
        _game.SimClock!.SetSpeed(SimulationClock.SpeedPreset.Normal);
        _game.CameraController!.ResetView();

        int width = English ? 410 : 360;
        var purpose = Paragraph(_body, Copy(lesson.Description), 16, width);
        purpose.Name = "StagePurpose";
        purpose.AddThemeColorOverride("font_color", Muted);
        purpose.AddThemeConstantOverride("line_spacing", 0);
        _actions = [];
        if (lesson.Tutorial.Length > 1)
        {
            var route = Row(_body);
            route.AddThemeConstantOverride("separation", 8);
            _actions = new Button[lesson.Tutorial.Length];
            for (int i = 0; i < _actions.Length; i++)
            {
                int action = i;
                var button = Chip(route, $"{i+1}   {Copy(lesson.Tutorial[i].ActionLabel)}", () =>
                {
                    if (action != _stepIndex) SelectAction(action, true);
                    else
                    {
                        // Re-focus this tool without losing the comparison or restarting a stroke.
                        _actions[action].SetPressedNoSignal(true);
                        var tool = lesson.Tutorial[action].ToolId;
                        if (_game.ToolController!.ActiveTool?.Id != tool) _game.ToolController.SelectTool(tool);
                    }
                });
                button.Name = $"StageAction{i+1}";
                button.ToggleMode = true;
                PaperHud.ButtonStyle(button);
                Emphasize(button);
                button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                button.TooltipText = Gesture(lesson.Tutorial[i]);
                _actions[i] = button;
            }
        }
        var trial = LessonInset(_body, new Color("f7dfa8"), 11);
        trial.GetParent().Name = "ActionBlock";
        trial.AddThemeConstantOverride("separation", 4);
        var gesture = Row(trial);
        gesture.AddThemeConstantOverride("separation", 11);
        _toolMark = Illustration(gesture, "ActiveGestureMark", 42, 42);
        _toolMark.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        var actionText = Column(gesture, 3);
        actionText.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var meta = Row(actionText);
        meta.AddThemeConstantOverride("separation", 7);
        var key = Put(meta, new PanelContainer { CustomMinimumSize = new(24, 22) });
        key.AddThemeStyleboxOverride("panel", Box(new Color("fff4d5"), 6, 4, 0));
        _toolKey = Text(key, "", 14);
        _toolKey.Name = "Shortcut";
        Emphasize(_toolKey);
        _toolKey.HorizontalAlignment = HorizontalAlignment.Center;
        _toolCaption = Text(meta, "", 15, true);
        _toolCaption.Name = "ActiveToolName";
        _toolCaption.AddThemeColorOverride("font_color", Ochre);
        Emphasize(_toolCaption);
        _duration = Text(meta, "", 14);
        _duration.Name = "GestureDuration";
        _duration.AddThemeColorOverride("font_color", Muted);
        _instruction = Paragraph(actionText, "", 17, width-75);
        _instruction.AddThemeConstantOverride("line_spacing", 0);
        Emphasize(_instruction);
        _instruction.Name = "StageGesture";
        _feedback = Paragraph(trial, "", 14, width-22);
        _feedback.Name = "LessonFeedback";
        _feedback.AddThemeColorOverride("font_color", Ochre);

        var measurements = Column(_body, 2);
        var headingInset = Put(measurements, new PanelContainer());
        headingInset.AddThemeStyleboxOverride("panel", Box(Colors.Transparent, 0, 9, 0));
        var headings = Row(headingInset);
        Text(headings, SampleArea(lesson), 14, true).AddThemeColorOverride("font_color", Muted);
        foreach (string label in new[] { L("动手前", "Before"), L("现在", "Now") })
        {
            var cell = Text(headings, label, 14);
            cell.AddThemeColorOverride("font_color", Muted);
            cell.CustomMinimumSize = new(104, 0);
            cell.HorizontalAlignment = HorizontalAlignment.Right;
        }
        int count = lesson.Readings.Length;
        _live = new float?[count];
        _before = new float?[count];
        _baselineLabels = new Label[count];
        _readingRows = new PanelContainer[count];
        _currentLabels = new Label[count];
        for (int i = 0; i < count; i++)
        {
            var panel = _readingRows[i] = Put(measurements, new PanelContainer { Name = "Measure_" + lesson.Readings[i] });
            var row = Row(panel);
            string id = lesson.Readings[i];
            ReadingLabel(row, id);
            _baselineLabels[i] = Text(row, "—", 16);
            _currentLabels[i] = Text(row, "—", 16);
            _baselineLabels[i].Name = $"Before_{id}";
            _baselineLabels[i].AddThemeColorOverride("font_color", Muted);
            _currentLabels[i].Name = $"Reading_{id}";
            Emphasize(_currentLabels[i]);
            _baselineLabels[i].CustomMinimumSize = _currentLabels[i].CustomMinimumSize = new(104, 0);
            _baselineLabels[i].HorizontalAlignment = _currentLabels[i].HorizontalAlignment = HorizontalAlignment.Right;
        }
        _refresh.Add(() =>
        {
            if (Pipeline.LatestSnapshot is not { TickIndex: > 0 } snapshot) return;
            var step = lesson.Tutorial[_stepIndex];
            for (int i = 0; i < count; i++)
            {
                string id = lesson.Readings[i];
                _live[i] = LessonReadings.Measure(id, step, snapshot, Ecology);
                _currentLabels[i].Text = LessonReadings.Format(id, _live[i], English);
            }

            // Only explain a measured change. The change never gates navigation,
            // advances the player's tool, or creates journal progress.
            int watch = Array.IndexOf(lesson.Readings, step.Watch);
            if (_observed || _before[watch] is not float before || _live[watch] is not float now) return;
            float delta = now - before;
            if (step.HighlightDelta > 0 ? delta < step.HighlightDelta : delta > step.HighlightDelta) return;
            _observed = true;
            ShowClue(true);
        });
        _sync.Add(() =>
        {
            var step = lesson.Tutorial[_stepIndex];
            var tools = _game.ToolController!;
            var tool = tools.Tools.GetOrDefault(step.ToolId)!;
            bool ready = step.Reverse && tools.ActiveTool?.Id == step.ToolId && tools.Reverse;
            if (ready != _reverseReady)
            {
                _reverseReady = ready;
                _instruction.Text = Gesture(step, ready);
            }
            // Reserve the second line for recovery. The selected action and watched
            // measurement already tell the player what to do and where to look.
            string feedback = JournalOpen ? ""
                : !Pipeline.IsInitialized && !Pipeline.IsInitializing ? L("等待模拟恢复。", "Waiting for the simulation.")
                : _game.SimClock!.IsPaused ? L("已暂停，按空格继续。", "Paused. Press Space to resume.")
                : Pipeline.LatestSnapshot is not { TickIndex: > 0 } ? L("正在生成地形…", "Generating terrain…")
                : tools.ActiveTool?.Id != step.ToolId ? L($"按 {tool.ShortcutKeyLabel} 切回{tool.DisplayName}。", $"Press {tool.ShortcutKeyLabel} to reselect {Copy(tool.DisplayName)}.")
                : !_observed && tools.Reverse && !step.Reverse ? L($"切回「{tool.PrimaryModeLabel}」模式。", $"Switch to {Copy(tool.PrimaryModeLabel)}.")
                : _observed ? "" : _prompt;
            _feedback.Visible = feedback.Length > 0;
            _feedback.Text = feedback;
        });

        _details = Column(_body, 4);
        var heading = Row(_details);
        heading.AddThemeConstantOverride("separation", 9);
        var why = Text(heading, L("背后的原理", "Why it happens"), 15);
        why.AddThemeColorOverride("font_color", Ochre);
        Emphasize(why);
        Put(heading, new ColorRect
        {
            Color = new Color("ac793d77"), CustomMinimumSize = new(0, 1),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter
        });
        _reason = Paragraph(_details, "", 15, width);
        _reason.AddThemeConstantOverride("line_spacing", 1);
        _reason.Name = "StageReason";
        var follow = Row(_details);
        follow.AddThemeConstantOverride("separation", 8);
        var tryIt = Text(follow, L("再试试", "Tip"), 15);
        tryIt.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        tryIt.AddThemeColorOverride("font_color", Pine);
        Emphasize(tryIt);
        var suggestion = Paragraph(follow, Copy(lesson.GuideHint), 15, width - 57);
        suggestion.Name = "StageSuggestion";
        suggestion.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        suggestion.AddThemeColorOverride("font_color", Pine);
        suggestion.AddThemeConstantOverride("line_spacing", 1);
        var nav = Row(_body);
        nav.AddThemeConstantOverride("separation", 8);
        _hint = Chip(nav, "", () => ShowClue(!_details.Visible));
        _hint.Name = "StageHint";
        _hint.CustomMinimumSize = new(English ? 100 : 92, 38);
        var retry = Chip(nav, L("重来", "Retry"), Pipeline.ResetSimulation);
        retry.CustomMinimumSize = new(80, 38);
        retry.Name = "RetryLesson";
        bool last = index == _lessons.Length - 1;
        var next = Chip(nav, last ? L("去自由沙盒", "Open sandbox") : L("下一关   ›", "Next stage   ›"),
            last ? _game.ReturnToSandbox : () => _game.SwitchScenario(_lessons[index+1].Id), Honey);
        next.Name = "NextLesson";
        PaperHud.ButtonStyle(next, PaperHud.Green);
        Emphasize(next);
        next.AddThemeFontSizeOverride("font_size", 16);
        next.TooltipText = last ? L("在自由沙盒里组合所有工具", "Experiment with all tools in the sandbox.") : Copy(_lessons[index+1].DisplayName);
        next.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SelectAction(0, true);
    }
}
