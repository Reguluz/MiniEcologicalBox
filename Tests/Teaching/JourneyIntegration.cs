using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Data;
using InModifiedYear.Simulation;
using InModifiedYear.UI;

namespace InModifiedYear.Tests;

// Run with --headless --audio-driver Dummy --fixed-fps 30 in a fresh profile
// under imy-journey-test-*. Checks UI transitions, not GPU physics.
public partial class JourneyIntegration : Node
{
    private GameBootstrap _game = null!;
    private CozyScenarioHud _hud = null!;
    private SimulationPipeline Pipe => _game.Pipeline!;
    private SimulationClock Clock => _game.SimClock!;
    private Control Find(string name) => (Control)(_hud.FindChild(name, true, false)
        ?? throw new InvalidOperationException($"Missing {name}"));

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        GD.Print("PASS ", message);
    }

    private async Task Frames(int count = 3)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Start()
    {
        _game = GD.Load<PackedScene>("res://Scenes/Main/DioramaStage.tscn").Instantiate<GameBootstrap>();
        AddChild(_game);
        _hud = _game.GetNode<CozyScenarioHud>("CozyHud/ScenarioHud");
        await Frames(6);
    }

    private async Task Stop()
    {
        foreach (var player in _game.Audio.GetChildren().OfType<AudioStreamPlayer>()) player.Stop();
        _game.QueueFree();
        await Frames(2);
        OS.DelayMsec(180); // Let the dummy driver drain its mix queue.
        await Frames();
    }

    private void Press(string name)
    {
        var button = (Button)Find(name);
        if (!button.IsVisibleInTree() || button.Disabled) throw new InvalidOperationException($"Unavailable {name}");
        button.EmitSignal(Button.SignalName.Pressed);
    }

    // Only the readings are fixtures. Use the game's real board and retry flow.
    private void Sample(float soil, float rain = 0)
    {
        int n = Pipe.Parameters!.DownsampleResolution;
        byte[] pixels = new byte[n * n * 16];
        long tick = (Pipe.LatestSnapshot?.TickIndex ?? 0) + 10;
        var s = new SimulationSnapshot(tick, tick / 20.0, n, pixels, pixels);
        Array.Fill(s.SedimentHeight, soil);
        Array.Fill(s.RainRate, rain);
        typeof(SimulationPipeline).GetProperty(nameof(Pipe.LatestSnapshot))!.SetValue(Pipe, s);
        Pipe.EmitSignal(SimulationPipeline.SignalName.SnapshotUpdated, s.TickIndex);
    }

    private void Stroke(TutorialStep step, bool outside = false)
    {
        typeof(CozyScenarioHud).GetMethod("TrackStep", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(_hud, [step.ToolId, step.Reverse, outside ? Vector2.Zero : step.StartUv, step.EndUv, step.Seconds]);
    }

    private void CheckReadings(TeachingScenario first)
    {
        Sample(0.1f);
        Stroke(first.Tutorial[0], outside: true);
        Sample(0.4f);
        Check(((Label)Find("Before_sediment")).Text == "—" && !Find("StageReason").IsVisibleInTree(),
            "a change without a stroke in the circle does not trigger feedback");
        Stroke(first.Tutorial[0]);
        Sample(0.4f);
        Check(!Find("StageReason").IsVisibleInTree() && !Clock.IsPaused, "an unchanged reading keeps play running");
        Sample(0.9f);
        Check(Find("StageReason").IsVisibleInTree() &&
            ((Label)Find("Before_sediment")).Text != ((Label)Find("Reading_sediment")).Text,
            "a measured increase reveals the explanation and preserves the baseline");
        Press("RetryLesson");
        Check(_game.Scenario == first && Pipe.LatestSnapshot == null && !Find("StageReason").IsVisibleInTree() &&
            ((Label)Find("Before_sediment")).Text == "—", "retry clears observations on the same board");
    }

    private void CheckSequence(TeachingScenario board)
    {
        Sample(0.4f, 0.003f);
        Stroke(board.Tutorial[0]);
        var prior = Pipe.LatestSnapshot;
        Clock.SetSpeed(SimulationClock.SpeedPreset.Paused);
        Press("StageAction2");
        Check(Clock.IsPaused && Pipe.LatestSnapshot == prior && _game.ToolController!.ActiveTool?.Id == board.Tutorial[1].ToolId &&
            ((Label)Find("Before_" + board.Readings[0])).Text == "—", "switching tools keeps terrain and pause in " + board.Id);
        Clock.SetSpeed(SimulationClock.SpeedPreset.Normal);
        if (board.Id == "core:observe_clear")
        {
            Stroke(board.Tutorial[1]);
            Sample(0.4f, 0.004f);
            Check(!Find("StageReason").IsVisibleInTree(), "more rain does not count as clearing");
            Sample(0.4f, 0.001f);
            Check(Find("StageReason").IsVisibleInTree(), "falling rain rate reveals the second explanation");
            var baseline = ((Label)Find("Before_rain")).Text;
            Press("StageAction2");
            Check(((Button)Find("StageAction2")).ButtonPressed && baseline != "—" &&
                ((Label)Find("Before_rain")).Text == baseline && Find("StageReason").IsVisibleInTree(),
                "pressing the selected step keeps its reading and explanation");
        }
        Press("StageAction1");
        Check(_game.ToolController!.ActiveTool?.Id == board.Tutorial[0].ToolId &&
            !Find("StageReason").IsVisibleInTree(), "can revisit the first action");
    }

    public override async void _Ready()
    {
        try
        {
            Check(DisplayServer.GetName() == "headless" && OS.GetUserDataDir().Contains("imy-journey-test-") &&
                !FileAccess.FileExists("user://journey.cfg"), "fresh isolated headless profile");
            GetWindow().ContentScaleAspect = Window.ContentScaleAspectEnum.Ignore;
            await Frames();
            await Start();
            var boards = _game.Scenarios.All.OfType<TeachingScenario>().ToArray();
            Check(boards.Length == 15 && boards[0].Id == "core:observe_debris" && _game.Scenario == boards[0] &&
                boards.Count(b => b.Tutorial.Length == 2) == 4, "fresh start goes straight to the first of fifteen stages");
            CheckReadings(boards[0]);
            var body = Find("StagePurpose").GetThemeFont("font");
            var title = Find("StageTitle").GetThemeFont("font");
            Check(body is FontVariation { BaseFont: FontFile bodyFont } && title is FontVariation { BaseFont: FontFile titleFont } &&
                bodyFont == titleFont && bodyFont.HasChar('鹿') && bodyFont.HasChar('G') && bodyFont.HasChar('°') &&
                body.GetStringSize("Mountain Stage", fontSize: 24).X != title.GetStringSize("Mountain Stage", fontSize: 24).X,
                "bundled Noto Sans SC has Chinese and Latin glyphs and distinct weights");
            for (int i = 0; i < boards.Length; i++)
            {
                var board = boards[i];
                Check(_game.Scenario == board && !board.HasGoals && !Clock.IsPaused &&
                    _game.ToolController!.ActiveTool?.Id == board.Tutorial[0].ToolId &&
                    ((Label)Find("StagePurpose")).Text == PaperHud.Copy(board.Description), $"playable stage {i+1} {board.DisplayName}");
                if (board.Tutorial.Length > 1) CheckSequence(board);
                foreach (string metric in board.Readings.Where(id => id is "deer" or "meadow"))
                {
                    var tool = _game.ToolController!.ActiveTool;
                    Press("Observe_" + metric);
                    await Frames();
                    Check(Clock.IsPaused && Find("SpeciesDetail").IsVisibleInTree() &&
                        Find("Track").IsVisibleInTree() && Find("Recipe").IsVisibleInTree() &&
                        !_game.ToolDock!.IsVisibleInTree(), $"{metric} opens an uncollected entry beside the stage");
                    Press("BackToList");
                    await Frames();
                    var expected = metric == "deer" ? "core_sika_deer" : "core_meadow_grass";
                    Check(GetViewport().GuiGetFocusOwner() == Find(expected), $"back focuses {expected}");
                    Press("CloseBook");
                    Check(!Clock.IsPaused && _game.ToolController.ActiveTool == tool, "close restores play");
                }
                if (board.Tutorial[0].Reverse)
                {
                    var gesture = (Label)Find("StageGesture");
                    var dock = _game.ToolDock!.GetParent<Control>();
                    var toggle = (Button)dock.FindChild("Mode", true, false);
                    Check(gesture.Text.Contains("Alt"), "reverse action describes the shortcut");
                    toggle.EmitSignal(Button.SignalName.Pressed);
                    await Frames();
                    Check(!gesture.Text.Contains("Alt") && gesture.Text.Contains(PaperHud.L("寒流", "Cold current")), "latched cold current needs no Alt");
                    toggle.EmitSignal(Button.SignalName.Pressed);
                    _game.ToolController!._Input(new InputEventKey { Keycode = Key.Alt, Pressed = true });
                    await Frames();
                    Check(!gesture.Text.Contains("Alt"), "temporary reverse mode uses the same guidance");
                    _game.ToolController._Input(new InputEventKey { Keycode = Key.Alt, Pressed = false });
                    await Frames();
                    Check(gesture.Text.Contains("Alt"), "guidance resets when released");
                }
                Press("StageHint");
                await Frames(5);
                Check(Find("StageReason").IsVisibleInTree() && Find("Recipe").GetGlobalRect().End.Y <
                    _game.ToolDock!.GetParent<Control>().GlobalPosition.Y, $"expanded card clears brush dock in {board.Id}");
                var watch = board.Tutorial[0].Watch;
                Check(Find("Recipe").Size.X <= (PaperHud.English ? 455 : 410) &&
                    board.Readings.All(id => (Find("Measure_" + id).GetThemeStylebox("panel") as StyleBoxFlat)?.BorderWidthLeft ==
                        (id == watch ? 3 : 0)) &&
                    Find("Reading_" + watch).GetThemeFontSize("font_size") == 18 &&
                    ((Label)Find("StageTitle")).GetLineCount() == 1,
                    $"one highlighted reading and a compact title for {board.Id}");
                Press("NextLesson");
                if (Pipe.LatestSnapshot != null) throw new InvalidOperationException("Stale readings after a board switch");
            }
            Check(_game.Scenario?.IsCreative == true, "last stage leads to sandbox without a score");
            Clock.SetSpeed(SimulationClock.SpeedPreset.Fast);
            Press("ChooseLesson");
            await Frames(5);
            var grid = Find("Lesson01").GetParent().GetParent().GetParent<ScrollContainer>();
            var preview = Find("JourneyLandscape").GetParent().GetParent<ScrollContainer>();
            var pictures = new System.Collections.Generic.HashSet<Texture2D>();
            for (int i = 0; i < boards.Length; i++)
            {
                var item = Find($"Lesson{i+1:00}");
                if (!grid.GetGlobalRect().Encloses(item.GetGlobalRect()))
                    throw new InvalidOperationException($"Stage {i+1} clipped {item.GetGlobalRect()} in {grid.GetGlobalRect()}");
                Press(item.Name);
                await Frames(4);
                pictures.Add(((TextureRect)Find("JourneyLandscape")).Texture);
                Check(((Label)Find("JourneyTitle")).Text == PaperHud.Copy(boards[i].DisplayName) &&
                    Find("JourneyGesture2").IsVisibleInTree() == (boards[i].Tutorial.Length == 2) &&
                    preview.GetGlobalRect().Encloses(Find("JourneyReadings").GetGlobalRect()) &&
                    grid.GetGlobalRect().Encloses(Find("Lesson15").GetGlobalRect()),
                    $"illustration, actions and readings fit without scrolling for {boards[i].DisplayName}");
            }
            Check(pictures.Count == 5, "each section has its own landscape");
            Press("Lesson12");
            Check(Clock.IsPaused && _game.Scenario?.IsCreative == true && _hud.BlockingWorldInput, "preview pauses and isolates the sandbox");
            Press("CloseLessons");
            Check(Clock.CurrentSpeed == SimulationClock.SpeedPreset.Fast && !_hud.BlockingWorldInput, "cancel restores speed");
            Press("ChooseLesson");
            Press("Lesson12");
            Press("EnterLesson");
            Sample(0.3f);
            var prior = Pipe.LatestSnapshot;
            Press("ChooseLesson");
            Press("EnterLesson");
            Check(_game.Scenario == boards[11] && Pipe.LatestSnapshot == prior, "continue the current board without rebuilding");
            await Stop();
            await Start();
            Check(_game.Scenario?.Id == boards[11].Id, "last selected stage survives restart");
            Press("ReturnToSandbox");
            await Stop();
            await Start();
            Check(_game.Scenario?.IsCreative == true, "sandbox choice survives restart");
            await Stop();
            GD.Print("JOURNEY_INTEGRATION_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
