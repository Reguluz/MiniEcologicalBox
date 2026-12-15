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
    private Label _previewTitle = null!, _question = null!, _action = null!, _watch = null!,
        _why = null!, _again = null!, _warning = null!, _feedback = null!;
    private Control? _previousFocus;
    private SimulationClock.SpeedPreset _previousSpeed;
    private bool _cameraActive, _waitingForStroke, _warming;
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

    private string Gesture(TeachingScenario lesson)
    {
        var step = lesson.Tutorial[0];
        var tool = _game.ToolController!.Tools.GetOrDefault(step.ToolId)!;
        string time = step.Seconds > 0 ? $"约 {step.Seconds:0.#} 秒" : "";
        string mode = step.Reverse ? "按住 Alt，" : "";
        return $"{tool.ShortcutKeyLabel}   {tool.DisplayName}    ·    {mode}{step.Instruction}{time}";
    }

    private void BuildLessonPicker()
    {
        _lessons = _game.Scenarios.All.OfType<TeachingScenario>().Where(lesson =>
        {
            var step = lesson.Tutorial[0];
            if (_game.ToolController!.Tools.TryGet(step.ToolId, out var tool) &&
                (!step.Reverse || tool.SupportsReverseMode)) return true;
            GD.PushWarning($"Missing tool or mode for {lesson.Id}");
            return false;
        }).ToArray();
        _game.SimClock!.SimulationTicked += PrepareLesson;
        _picker = Put(this, new ColorRect
        {
            Name = "LessonPicker", Color = new Color("182e32a8"), Visible = false,
            MouseFilter = MouseFilterEnum.Stop, MouseForcePassScrollEvents = false
        });
        _picker.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var center = Put(_picker, new CenterContainer());
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var paper = Put(center, new PanelContainer { CustomMinimumSize = new(1260, 820) });
        paper.AddThemeStyleboxOverride("panel", Box(new Color("fff9ed"), 26, 36, 30));
        var layout = Column(paper, 20);
        var head = Row(layout);
        Text(head, "自然观察课", 30);
        Text(head, "     自由选课  ·  随时重试或离开", 17, true);
        var close = Chip(head, "关闭  Esc", CloseLessonPicker);
        close.Name = "CloseLessons";
        close.FocusMode = FocusModeEnum.All;
        var pages = Row(layout);
        pages.SizeFlagsVertical = SizeFlags.ExpandFill;
        pages.AddThemeConstantOverride("separation", 30);
        var list = ScrollColumn(pages, 350);
        _choices = new Button[_lessons.Length];
        string last = "";
        for (int i = 0; i < _lessons.Length; i++)
        {
            int index = i;
            var lesson = _lessons[i];
            if (lesson.Section != last)
            {
                Text(list, lesson.Section, 18).AddThemeColorOverride("font_color", new Color("95612a"));
                last = lesson.Section;
            }
            var button = Chip(list, "", () => PreviewLesson(index));
            button.Name = $"Lesson{i+1:00}";
            button.Alignment = HorizontalAlignment.Left;
            button.ToggleMode = true;
            button.FocusMode = FocusModeEnum.All;
            button.CustomMinimumSize = new(0, 40);
            button.AddThemeFontSizeOverride("font_size", 17);
            _choices[i] = button;
        }
        Put(pages, new VSeparator());
        var preview = ScrollColumn(pages, 740);
        preview.AddThemeConstantOverride("separation", 18);
        _previewTitle = Text(preview, "", 27);
        _question = Paragraph(preview, "", 22, 690);
        var experiment = LessonInset(preview, new Color("e2efdd"), 20);
        _action = Paragraph(experiment, "", 20, 654);
        _watch = Paragraph(experiment, "", 18, 654);
        Text(preview, "为什么会这样", 18).AddThemeColorOverride("font_color", new Color("95612a"));
        _why = Paragraph(preview, "", 19, 690);
        Text(preview, "换个做法", 18).AddThemeColorOverride("font_color", new Color("95612a"));
        _again = Paragraph(preview, "", 19, 690);
        Put(layout, new HSeparator());
        var footer = Row(layout);
        _warning = Text(footer, "", 16, true);
        _leave = Chip(footer, "回沙盒", () => { CloseLessonPicker(); _game.ReturnToSandbox(); });
        _leave.Name = "LeaveLessons";
        _leave.FocusMode = FocusModeEnum.All;
        _enter = Chip(footer, "进入本课", () =>
        {
            CloseLessonPicker();
            _game.SwitchScenario(_lessons[_selection].Id);
        }, Honey);
        _enter.Name = "EnterLesson";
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
            _choices[i].Text = $"{i+1:00}     {_lessons[i].DisplayName}" + (Scenario == _lessons[i] ? "     ·  当前" : "");
            _choices[i].SetPressedNoSignal(i == index);
        }
        _previewTitle.Text = $"{index+1:00}    {lesson.DisplayName}";
        _question.Text = lesson.Description;
        _action.Text = Gesture(lesson);
        _watch.Text = $"{SampleArea(lesson)}    {LessonReadings.Label(lesson.Readings[0])}  /  {LessonReadings.Label(lesson.Readings[1])}";
        _why.Text = lesson.Tutorial[0].Explanation;
        _again.Text = lesson.GuideHint;
        _enter.Text = Scenario == lesson ? "重新开始本课" : "进入本课";
    }

    private void OpenLessonPicker()
    {
        if (BlockingWorldInput || _viewing || _lessons.Length == 0) return;
        _previousFocus = GetViewport().GuiGetFocusOwner();
        if (_guide.Visible) ShowGuide(false);
        _mixer.Hide();
        _previousSpeed = _game.SimClock!.CurrentSpeed;
        _game.SimClock.SetSpeed(SimulationClock.SpeedPreset.Paused);
        _cameraActive = _game.CameraController!.IsProcessing();
        _game.CameraController.SetProcess(false);
        _game.ToolController!.SetViewing(true);
        _picker.MoveToFront();
        _picker.Show();
        _warning.Text = Scenario.IsCreative
            ? "进入课程会清除当前沙盒的编辑与演替。返回时会按原种子和尺度重新生成。"
            : "切换课程或回沙盒会重置本次实验。关闭选课可继续观察。";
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

    // Stop on the first real climate sample so a player can take time to read.
    // A manual pause after that point belongs to the player.
    private void PrepareLesson(long tick, float dt)
    {
        if (!Scenario.IsTeaching) return;
        if (_waitingForStroke && tick > Climate.ReadbackIntervalTicks)
        {
            _waitingForStroke = false;
            _feedback.Text = "正在自然演变，随时可以动手。";
        }
        if (!_warming || tick != Climate.ReadbackIntervalTicks) return;
        _warming = false;
        _waitingForStroke = true;
        _game.SimClock!.SetSpeed(SimulationClock.SpeedPreset.Paused);
    }

    private void OnLessonStroke(string id, bool reverse, Vector2 start, Vector2 uv)
    {
        _warming = false;
        if (_waitingForStroke)
        {
            _waitingForStroke = false;
            _game.SimClock!.SetSpeed(SimulationClock.SpeedPreset.Normal);
        }
        var step = Scenario.Tutorial[0];
        _feedback.Text = id != step.ToolId || reverse != step.Reverse
            ? "正在自由试验。按推荐工具的快捷键可切回。"
            : start.DistanceTo(step.StartUv) > step.RadiusUv
                ? "本次在圈外起笔，读数仍取自原来的位置。"
                : step.Drag && uv.DistanceTo(step.EndUv) > step.RadiusUv
                    ? "沿箭头继续拖动，比较圈内读数。"
                    : "观察读数和地表变化，也可以反复操作。";
    }

    private static string SampleArea(TeachingScenario lesson) =>
        lesson.Readings.Contains("neighbor") ? "圈内与邻坡" : "薄荷圈内";

    private void BuildLessonCard(TeachingScenario lesson)
    {
        int index = Array.IndexOf(_lessons, lesson);
        _selection = Math.Max(0, index);
        _title.Text = $"{index+1:00}   {lesson.DisplayName}";
        _warming = true;
        _waitingForStroke = false;
        _game.SimClock!.SetSpeed(SimulationClock.SpeedPreset.Normal);
        _game.ToolController!.SelectTool(lesson.Tutorial[0].ToolId);
        _game.CameraController!.ResetView();
        Paragraph(_body, lesson.Description, 18, 338);
        var trial = LessonInset(_body, new Color("e3efdb"));
        var step = lesson.Tutorial[0];
        string gesture = Gesture(lesson);
        var instruction = Paragraph(trial, gesture, 16, 310);
        _feedback = Paragraph(trial, "正在读取初始环境…", 15, 310);
        _feedback.Name = "LessonFeedback";
        _feedback.AddThemeColorOverride("font_color", new Color("50644c"));

        var measurements = Column(_body, 4);
        var headings = Row(measurements);
        Text(headings, "观察指标", 14, true);
        foreach (string label in new[] { "起始", "当前" })
        {
            var cell = Text(headings, label, 14);
            cell.CustomMinimumSize = new(104, 0);
            cell.HorizontalAlignment = HorizontalAlignment.Right;
        }
        foreach (string id in lesson.Readings)
        {
            var row = Row(measurements);
            Text(row, LessonReadings.Label(id), 16, true);
            var initial = Text(row, "—", 16);
            var now = Text(row, "—", 16);
            now.Name = $"Reading_{id}";
            now.AddThemeColorOverride("font_color", new Color("22734f"));
            initial.CustomMinimumSize = now.CustomMinimumSize = new(104, 0);
            initial.HorizontalAlignment = now.HorizontalAlignment = HorizontalAlignment.Right;
            float? start = null;
            _refresh.Add(() =>
            {
                if (Pipeline.LatestSnapshot is not { TickIndex: > 0 } snapshot) return;
                float? value = LessonReadings.Measure(id, step, snapshot, Ecology);
                start ??= value;
                initial.Text = LessonReadings.Format(id, start);
                now.Text = LessonReadings.Format(id, value);
            });
        }
        var status = Paragraph(_body, "", 14, 338);
        string area = SampleArea(lesson);
        _sync.Add(() =>
        {
            var clock = _game.SimClock!;
            var tools = _game.ToolController!;
            instruction.Text = tools.ActiveTool?.Id != step.ToolId ? $"按 {gesture}"
                : tools.Reverse != step.Reverse ? "切换工具模式    " + gesture : gesture;
            if (Pipeline.LatestSnapshot is not { TickIndex: > 0 })
                _feedback.Text = !Pipeline.IsInitialized && !Pipeline.IsInitializing ? "模拟暂不可用，未取得观测数据。"
                    : clock.IsPaused && !_waitingForStroke ? "按空格继续，等待初始读数。" : "正在读取初始环境…";
            else if (_waitingForStroke) _feedback.Text = tools.ActiveTool?.Id == step.ToolId
                ? "起笔自动运行，按空格先看自然变化。" : "切回推荐工具，或试试其他工具。";
            status.Text = clock.IsPaused && !_waitingForStroke ? "模拟已暂停  ·  空格继续演变"
                : $"{area}  ·  模拟 {Pipeline.LatestSnapshot?.SimTime ?? 0:0.0} 秒";
        });
        Put(_body, new HSeparator());
        Text(_body, "为什么会这样", 16).AddThemeColorOverride("font_color", new Color("99652c"));
        Paragraph(_body, lesson.Tutorial[0].Explanation, 16, 338);
        Paragraph(_body, "再试试    " + lesson.GuideHint, 15, 338);
        var nav = Row(_body);
        var retry = Chip(nav, "再试一次", Pipeline.ResetSimulation, Sage);
        retry.Name = "RetryLesson";
        bool last = index == _lessons.Length - 1;
        var next = Chip(nav, last ? "返回选课" : "下一课   ›",
            last ? OpenLessonPicker : () => _game.SwitchScenario(_lessons[index+1].Id), Honey);
        next.Name = "NextLesson";
        retry.SizeFlagsHorizontal = next.SizeFlagsHorizontal = SizeFlags.ExpandFill;
    }
}
