using System;
using System.Linq;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Data;
using InModifiedYear.Teaching;

namespace InModifiedYear.UI;

public partial class CozyScenarioHud
{
    private TeachingScenario[] _lessons = [];
    private Button _return = null!, _leave = null!, _enter = null!;
    private Button[] _choices = [];
    private ColorRect _picker = null!;
    private Label _previewTitle = null!, _purpose = null!, _action = null!, _watch = null!,
        _region = null!, _warning = null!, _feedback = null!;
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

    private string Gesture(TutorialStep step)
    {
        var tool = _game.ToolController!.Tools.GetOrDefault(step.ToolId)!;
        string time = step.Seconds > 0 ? $"约 {step.Seconds:0.#} 秒" : "";
        string mode = step.Reverse ? "按住 Alt，" : "";
        return $"{tool.ShortcutKeyLabel}   {tool.DisplayName}\n{mode}{step.Instruction}{time}";
    }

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
        var paper = Put(center, new PanelContainer { Name = "JourneyBook", CustomMinimumSize = new(1110, 700) });
        _paper.Frame(paper, 26, 23);
        var layout = Column(paper, 13);
        var head = Row(layout);
        Text(head, "山海之旅", 30);
        Text(head, "     从山谷出发，也可以直接去想玩的地方", 17, true);
        var close = Chip(head, "关闭  Esc", CloseLessonPicker);
        close.Name = "CloseLessons";
        close.FocusMode = FocusModeEnum.All;
        var pages = Row(layout);
        pages.SizeFlagsVertical = SizeFlags.ExpandFill;
        pages.AddThemeConstantOverride("separation", 20);
        var list = ScrollColumn(pages, 624);
        list.AddThemeConstantOverride("separation", 7);
        _choices = new Button[_lessons.Length];
        GridContainer? group = null;
        for (int i = 0; i < _lessons.Length; i++)
        {
            int index = i;
            var lesson = _lessons[i];
            if (i == 0 || lesson.Section != _lessons[i-1].Section)
            {
                Text(list, lesson.Section, 18).AddThemeColorOverride("font_color", new Color("95612a"));
                group = Put(list, new GridContainer { Columns = 3 });
                group.AddThemeConstantOverride("h_separation", 10);
            }
            var button = Chip(group!, "", () => PreviewLesson(index));
            button.Name = $"Lesson{i+1:00}";
            button.Alignment = HorizontalAlignment.Left;
            button.ToggleMode = true;
            PaperHud.ButtonStyle(button);
            button.FocusMode = FocusModeEnum.All;
            button.CustomMinimumSize = new(194, 52);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.AddThemeFontSizeOverride("font_size", 17);
            _choices[i] = button;
        }
        Put(pages, new VSeparator());
        var preview = ScrollColumn(pages, 396);
        preview.AddThemeConstantOverride("separation", 18);
        _region = Text(preview, "", 17);
        _region.AddThemeColorOverride("font_color", new Color("95612a"));
        _previewTitle = Paragraph(preview, "", 27, 358);
        _purpose = Paragraph(preview, "", 20, 358);
        var route = LessonInset(preview, new Color("f6e2b4"), 18);
        _action = Paragraph(route, "", 17, 322);
        _watch = Paragraph(preview, "", 16, 358);
        Put(layout, new HSeparator());
        var footer = Row(layout);
        _warning = Text(footer, "", 16, true);
        _leave = Chip(footer, "自由沙盒", () => { CloseLessonPicker(); _game.ReturnToSandbox(); });
        _leave.Name = "LeaveLessons";
        _leave.FocusMode = FocusModeEnum.All;
        _enter = Chip(footer, "进入关卡", () =>
        {
            CloseLessonPicker();
            if (Scenario != _lessons[_selection]) _game.SwitchScenario(_lessons[_selection].Id);
        }, Honey);
        _enter.Name = "EnterLesson";
        PaperHud.ButtonStyle(_enter, PaperHud.Green);
        _enter.CustomMinimumSize = new(168, 48);
        _enter.FocusMode = FocusModeEnum.All;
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
            _choices[i].Text = $"{i+1:00}   {_lessons[i].DisplayName}" + (Scenario == _lessons[i] ? "  •" : "");
            _choices[i].SetPressedNoSignal(i == index);
        }
        _region.Text = $"第 {index+1} 关    ·    {lesson.Section}" + (Scenario == lesson ? "    ·    正在游玩" : "");
        _previewTitle.Text = lesson.DisplayName;
        _purpose.Text = lesson.Description;
        _action.Text = string.Join("\n\n", lesson.Tutorial.Select(Gesture));
        _watch.Text = $"{SampleArea(lesson)}    {string.Join("  /  ", lesson.Readings.Select(LessonReadings.Label))}";
        _enter.Text = Scenario == lesson ? "继续游玩" : "进入关卡";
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
            ? "进入关卡会清除沙盒的编辑与演替。返回时按原种子和尺度重新生成。"
            : "切换地点会重新生成地形。按 Esc 回到原处。";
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

    private Button[] _actions = [];
    private Button _hint = null!;
    private Label _instruction = null!, _reason = null!;
    private VBoxContainer _details = null!;
    private float?[] _live = [], _before = [];
    private Label[] _baselineLabels = [];
    private bool _observed;
    private string _prompt = "";

    private static string SampleArea(TeachingScenario lesson) =>
        lesson.Readings.Contains("neighbor") ? "圈内与邻坡" : "绿圈内";

    private void ShowClue(bool show)
    {
        _details.Visible = show;
        _hint.Text = show ? "收起提示" : "看提示";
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
        _instruction.Text = Gesture(step);
        _reason.Text = step.Explanation;
        _observed = false;
        _prompt = step.Drag ? "从绿圈出发，沿金色箭头拖动。" : $"工具已选好，留意绿圈里的{LessonReadings.Label(step.Watch)}。";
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
            _prompt = "这一笔从圈外开始。读数仍取自绿圈。";
        else
        {
            if (_before.All(value => value == null) && Scenario is TeachingScenario lesson)
            {
                Array.Copy(_live, _before, _live.Length);
                for (int i = 0; i < _before.Length; i++)
                    _baselineLabels[i].Text = LessonReadings.Format(lesson.Readings[i], _before[i]);
            }
            _prompt = step.Drag && uv.DistanceTo(step.EndUv) > step.RadiusUv
                ? "沿金色箭头拖到末端，再松手。"
                : $"留意{LessonReadings.Label(step.Watch)}的变化。";
        }
    }

    private void BuildLessonCard(TeachingScenario lesson)
    {
        int index = Array.IndexOf(_lessons, lesson);
        _selection = Math.Max(0, index);
        _title.Text = $"{index+1:00}   {lesson.DisplayName}";
        _game.SimClock!.SetSpeed(SimulationClock.SpeedPreset.Normal);
        _game.CameraController!.ResetView();

        var purpose = Paragraph(_body, lesson.Description, 18, 348);
        purpose.Name = "StagePurpose";
        _actions = [];
        if (lesson.Tutorial.Length > 1)
        {
            var route = Row(_body);
            _actions = new Button[lesson.Tutorial.Length];
            for (int i = 0; i < _actions.Length; i++)
            {
                int action = i;
                var button = Chip(route, $"{i+1}   {lesson.Tutorial[i].ActionLabel}", () => SelectAction(action, true));
                button.Name = $"StageAction{i+1}";
                button.ToggleMode = true;
                PaperHud.ButtonStyle(button);
                button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                button.TooltipText = Gesture(lesson.Tutorial[i]);
                _actions[i] = button;
            }
        }
        var trial = LessonInset(_body, new Color("f6e2b4"));
        _instruction = Paragraph(trial, "", 17, 320);
        _instruction.Name = "StageGesture";
        _feedback = Paragraph(trial, "", 15, 320);
        _feedback.Name = "LessonFeedback";
        _feedback.AddThemeColorOverride("font_color", new Color("50644c"));

        var measurements = Column(_body, 4);
        var headings = Row(measurements);
        Text(headings, SampleArea(lesson), 14, true);
        foreach (string label in new[] { "动手前", "现在" })
        {
            var cell = Text(headings, label, 14);
            cell.CustomMinimumSize = new(104, 0);
            cell.HorizontalAlignment = HorizontalAlignment.Right;
        }
        int count = lesson.Readings.Length;
        _live = new float?[count];
        _before = new float?[count];
        _baselineLabels = new Label[count];
        var current = new Label[count];
        for (int i = 0; i < count; i++)
        {
            var row = Row(measurements);
            string id = lesson.Readings[i];
            Text(row, LessonReadings.Label(id), 16, true);
            _baselineLabels[i] = Text(row, "—", 16);
            current[i] = Text(row, "—", 16);
            _baselineLabels[i].Name = $"Before_{id}";
            current[i].Name = $"Reading_{id}";
            current[i].AddThemeColorOverride("font_color", new Color("22734f"));
            _baselineLabels[i].CustomMinimumSize = current[i].CustomMinimumSize = new(104, 0);
            _baselineLabels[i].HorizontalAlignment = current[i].HorizontalAlignment = HorizontalAlignment.Right;
        }
        _refresh.Add(() =>
        {
            if (Pipeline.LatestSnapshot is not { TickIndex: > 0 } snapshot) return;
            var step = lesson.Tutorial[_stepIndex];
            for (int i = 0; i < count; i++)
            {
                string id = lesson.Readings[i];
                _live[i] = LessonReadings.Measure(id, step, snapshot, Ecology);
                current[i].Text = LessonReadings.Format(id, _live[i]);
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
            _feedback.Text = !Pipeline.IsInitialized && !Pipeline.IsInitializing ? "模拟暂不可用，等待地形恢复。"
                : _game.SimClock!.IsPaused ? "已暂停，按空格让时间继续。"
                : Pipeline.LatestSnapshot is not { TickIndex: > 0 } ? "正在生成地形…"
                : tools.ActiveTool?.Id != step.ToolId ? $"按 {tool.ShortcutKeyLabel} 切回{tool.DisplayName}，也可以自由发挥。"
                : !_observed && tools.Reverse != step.Reverse ? $"切换到「{(step.Reverse ? tool.SecondaryModeLabel : tool.PrimaryModeLabel)}」模式。"
                : !_observed ? _prompt
                : _stepIndex + 1 < _actions.Length ? $"点「{lesson.Tutorial[_stepIndex+1].ActionLabel}」接着改变这里。"
                : index + 1 == _lessons.Length ? "带着这些发现，去自由沙盒试试吧。"
                : "可以继续探索，也可以前往下一关。";
        });

        _details = Column(_body, 6);
        _reason = Paragraph(_details, "", 16, 348);
        _reason.Name = "StageReason";
        Paragraph(_details, lesson.GuideHint, 15, 348).AddThemeColorOverride("font_color", new Color("825420"));
        var nav = Row(_body);
        _hint = Chip(nav, "看提示", () => ShowClue(!_details.Visible));
        _hint.Name = "StageHint";
        var retry = Chip(nav, "重来", Pipeline.ResetSimulation, Sage);
        retry.Name = "RetryLesson";
        bool last = index == _lessons.Length - 1;
        var next = Chip(nav, last ? "去自由沙盒" : "下一关   ›",
            last ? _game.ReturnToSandbox : () => _game.SwitchScenario(_lessons[index+1].Id), Honey);
        next.Name = "NextLesson";
        PaperHud.ButtonStyle(next, PaperHud.Green);
        next.TooltipText = last ? "在自由沙盒里组合所有工具" : _lessons[index+1].DisplayName;
        next.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SelectAction(0, true);
    }
}
