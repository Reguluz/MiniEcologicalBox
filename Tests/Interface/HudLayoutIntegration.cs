using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using InModifiedYear.Core;

namespace InModifiedYear.Tests;

// Use an empty imy-layout-test-* profile with --headless --audio-driver Dummy --fixed-fps 30.
public partial class HudLayoutIntegration : Node
{
    private GameBootstrap _stage = null!;
    private CanvasLayer _layer = null!;
    private Control Find(string name) => (Control)(_layer.FindChild(name, true, false)
        ?? throw new InvalidOperationException("Missing " + name));

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        GD.Print("PASS ", message);
    }

    private void Press(string name)
    {
        var button = (Button)Find(name);
        if (!button.IsVisibleInTree() || button.Disabled) throw new InvalidOperationException("Unavailable " + name);
        button.EmitSignal(Button.SignalName.Pressed);
    }

    private async Task Frames(int n = 5)
    {
        while (n-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Inspect(string state, float limit, int expected = 3)
    {
        await Frames();
        var view = GetViewport().GetVisibleRect();
        // Count only outer frames. Nested lesson instructions and the status drawer
        // belong to their parent, and the picker replaces all play controls.
        var panels = _layer.FindChildren("*", "PanelContainer", true, false).Cast<PanelContainer>()
            .Where(p => p.IsVisibleInTree() && !InsidePanel(p)).ToArray();
        var rects = panels.Select(p => p.GetGlobalRect()).ToArray();
        float coverage = rects.Sum(r => r.Area) / view.Area;
        GD.Print($"AREA {state} {coverage:P2}   " + string.Join(" / ", panels.Select(p => $"{p.Name} {p.GetGlobalRect()}")));
        Check(panels.Length == expected && coverage <= limit && rects.All(r => view.Encloses(r))
            && rects.SelectMany((r, i) => rects.Skip(i+1).Select(other => !r.Intersects(other))).All(b => b),
            $"{state} fits in {expected} panels with no overlap");
        if (expected == 3) Check(!rects.Any(r => r.HasPoint(view.GetCenter())), "clear observation centre");
        if (Find("Recipe").IsVisibleInTree())
            Check(Mathf.IsEqualApprox(Find("Recipe").GetGlobalRect().End.X, view.End.X - 22), "right edge stays anchored");
        if (Find("ToolDock").IsVisibleInTree())
            Check(Mathf.Abs(Find("ToolDock").GetGlobalRect().GetCenter().X - view.GetCenter().X) <= .5f, "dock stays centred");
    }

    private bool InsidePanel(Control child)
    {
        for (Node p = child.GetParent(); p != _layer; p = p.GetParent())
            if (p is PanelContainer) return true;
        return false;
    }

    private static bool FitsIcon(Button button)
    {
        var font = button.GetThemeFont("font");
        float text = font.GetStringSize(button.Text, fontSize: button.GetThemeFontSize("font_size")).X;
        float icon = button.GetThemeConstant("icon_max_width") + button.GetThemeConstant("h_separation");
        float padding = button.GetThemeStylebox("normal").GetMinimumSize().X;
        return button.Size.X >= text + icon + padding;
    }

    public override async void _Ready()
    {
        try
        {
            Check(DisplayServer.GetName() == "headless" && OS.GetUserDataDir().Contains("imy-layout-test-") &&
                !FileAccess.FileExists("user://journey.cfg"), "isolated headless profile");
            GetWindow().ContentScaleAspect = Window.ContentScaleAspectEnum.Ignore;
            await Frames(2);
            _stage = GD.Load<PackedScene>("res://Scenes/Main/DioramaStage.tscn").Instantiate<GameBootstrap>();
            AddChild(_stage);
            _layer = _stage.GetNode<CanvasLayer>("CozyHud");
            var clock = _stage.SimClock!;
            await Inspect("first", .13f);
            Check(FitsIcon((Button)Find("ChooseLesson")) && FitsIcon((Button)Find("JournalButton")),
                "navigation text leaves room for both icons");
            Press("StageHint");
            await Inspect("reason", .16f);
            Press("Fold");
            await Inspect("folded", .075f);
            Press("Fold");
            Press("ChooseLesson");
            await Inspect("journey", .42f, 1);
            Press("CloseLessons");
            Press("ReturnToSandbox");
            await Inspect("sandbox", .05f);
            Check(!Find("ContextPage").Visible && !Find("Latitude").IsVisibleInTree() &&
                !Find("Mode").IsVisibleInTree(), "sandbox starts compact");
            Press("PauseSimulation");
            Check(clock.IsPaused, "clock pauses");
            Press("PauseSimulation");
            Press("CycleSpeed");
            Check(clock.CurrentSpeed == SimulationClock.SpeedPreset.Fast, "clock resumes and cycles");
            Press("Environment");
            await Inspect("weather", .16f);
            Press("JournalButton");
            await Inspect("reading", .18f);
            Press("CloseBook");
            Check(Find("EnvironmentDetails").Visible, "book restores environmental readings");
            Press("Details");
            await Inspect("debug", .19f);
            Check(!Find("EnvironmentDetails").Visible && _stage.DebugPanel!.Visible, "debug replaces the environment");
            Press("JournalButton");
            await Inspect("journal", .18f);
            Press("CloseBook");
            Check(_stage.DebugPanel!.Visible && Find("ToolDock").Visible, "closing the book restores the left stack and tools");
            _stage.DebugPanel.Hide();
            Press("SandboxSettings");
            await Inspect("settings", .10f);
            Press("BoxTab");
            await Inspect("box", .10f);
            Press("SpeciesTab");
            await Inspect("species", .13f);
            Check(!Find("BoxTabPage").Visible && !Find("ClimateTabPage").Visible && Find("SpeciesTabPage").Visible,
                "only one sandbox section is expanded");
            Press("ClimateTab");
            Press("Options");
            await Inspect("options", .08f);
            Press("HideInterface");
            Check(!_layer.Visible, "clean view hides all three regions");
            var restore = _stage.GetNode<Button>("ViewCorner/RestoreInterface");
            restore.EmitSignal(Button.SignalName.Pressed);
            Check(_layer.Visible && Find("QuickOptions").IsVisibleInTree(), "clean view restores the previous page");
            Press("Volume");
            await Inspect("sound", .17f);
            Press("Options");
            Check(Find("ContextPage").Visible, "return to the open sandbox page");
            Press("Options");
            Press("GuideButton");
            await Inspect("help", .25f);
            Press("FontLicense");
            await Inspect("font-license", .25f);
            Check(Find("GuideDrawer").FindChildren("*", "Label", true, false).OfType<Label>()
                .Any(label => label.IsVisibleInTree() && label.Text.Contains("Copyright 2014-2021 Adobe") &&
                    label.Text.Contains("SIL OPEN FONT LICENSE Version 1.1")), "the bundled font license is readable in the guide");
            Press("Options");
            Press("SandboxSettings");
            var tools = _stage.ToolController!;
            foreach (var def in tools.Tools.All)
            {
                tools.SelectTool(def.Id);
                await Inspect(def.ShortcutKeyLabel, .064f);
                Check(Find("ToolDock").FindChildren("*", "Button", true, false).OfType<Button>()
                    .Where(button => button.IsVisibleInTree() && button.Icon != null).All(FitsIcon),
                    $"tool names and shortcut keys reserve full icon width for {def.ShortcutKeyLabel}");
                Check(Find("Mode").Visible && Find("Radius").Visible, "brush context visible");
            }
            tools.SelectTool("core:tectonic_shift");
            float radius = tools.RadiusMeters;
            Press("LargerBrush");
            Check(tools.RadiusMeters > radius, "brush increases");
            Press("SmallerBrush");
            Check(tools.RadiusMeters == radius, "brush decreases");
            Press("Mode");
            Check(tools.Reverse, "mode reverses");
            tools.SelectTool(null);
            await Inspect("clear", .05f);
            Check(!Find("Mode").Visible && !Find("Radius").Visible, "no empty brush slots");
            foreach (var extent in new[] { new Vector2I(2560, 1080), new Vector2I(1920, 1440) })
            {
                GetWindow().ContentScaleSize = extent;
                await Inspect("resize-" + extent.X, .05f);
                Check(GetViewport().GetVisibleRect().Size.IsEqualApprox(extent), "resized logical canvas");
            }
            foreach (var player in _stage.Audio.GetChildren().OfType<AudioStreamPlayer>()) player.Stop();
            _stage.QueueFree();
            await Frames(2);
            OS.DelayMsec(180);
            await Frames();
            GD.Print("HUD_LAYOUT_INTEGRATION_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
