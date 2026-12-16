using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Ecology;
using InModifiedYear.Journal;
using InModifiedYear.Simulation;
using InModifiedYear.UI;

namespace InModifiedYear.Tests;

// Run only in an isolated user directory with --headless --audio-driver Dummy
// --fixed-fps 30. Synthetic readbacks feed the real ecology, renderers and HUD.
public partial class JournalIntegration : Node
{
    private static int MaxWidth => PaperHud.English ? 450 : 420;
    private const string Reed = "core:reed", Egret = "core:egret";
    private GameBootstrap _stage = null!;
    private CozyScenarioHud _hud = null!;
    private SimulationPipeline Pipe => _stage.Pipeline!;
    private EcologySimulationSystem Eco => _stage.Ecology!;
    private static string Path => ProjectSettings.GlobalizePath("user://species_journal.json");
    private SpeciesJournal LoadBook() => new(Eco.Species.All, Path);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        GD.Print("PASS ", message);
    }

    private async Task Frames(int count)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void Start()
    {
        _stage = GD.Load<PackedScene>("res://Scenes/Main/DioramaStage.tscn").Instantiate<GameBootstrap>();
        AddChild(_stage);
        _hud = _stage.GetNode<CozyScenarioHud>("CozyHud/ScenarioHud");
    }

    private async Task Stop()
    {
        foreach (var player in _stage.Audio.GetChildren().OfType<AudioStreamPlayer>()) player.Stop();
        _stage.QueueFree();
        // --fixed-fps advances frames faster than Dummy drains the mix queue.
        await Frames(2);
        OS.DelayMsec(180);
        await Frames(5);
    }

    private T ControlNamed<T>(string name) where T : Control =>
        (T)(_hud.FindChild(name, true, false) ?? throw new InvalidOperationException($"Missing {name}"));
    private void Press(string name)
    {
        var button = ControlNamed<Button>(name);
        if (!button.IsVisibleInTree() || button.Disabled) throw new InvalidOperationException($"Unavailable {name}");
        button.EmitSignal(Button.SignalName.Pressed);
    }

    private string CardText(string id, string field) =>
        ((Label)ControlNamed<Button>(id).FindChild(field, true, false)).Text;

    private bool AtLeftEdge()
    {
        var view = ControlNamed<Control>("SpeciesJournal").GetGlobalRect();
        var book = ControlNamed<PanelContainer>("JournalBook").GetGlobalRect();
        var status = _stage.GetNode<Control>("CozyHud/Card").GetGlobalRect();
        var tools = _stage.ToolDock!.GetParent<Control>();
        return book.Position.X == status.Position.X && book.End.X <= view.Size.X * 0.25f &&
            book.Position.Y >= status.End.Y + 10 && book.End.Y <= view.End.Y - 10 && !tools.Visible;
    }

    private async Task CheckPages()
    {
        await Frames(3);
        var cover = ControlNamed<PanelContainer>("JournalBook");
        var list = ControlNamed<Control>("Catalogue");
        var detail = ControlNamed<Control>("SpeciesDetail");
        int VisibleCards() => list.FindChildren("*", "TextureRect", true, false)
            .OfType<JournalModel>().Count(c => c.IsVisibleInTree());
        int fitted = 0;
        async Task CheckEntries()
        {
            foreach (var card in list.FindChildren("*", "Button", true, false).OfType<Button>()
                         .Where(b => b.IsVisibleInTree() && b.FindChild("Summary", true, false) != null))
            {
                var label = (Label)card.FindChild("Summary", true, false);
                if (label.GetThemeFont("font").GetStringSize(label.Text, fontSize: label.GetThemeFontSize("font_size")).X > label.Size.X)
                    throw new InvalidOperationException($"Clipped summary for {card.Name}");
                Press(card.Name);
                await Frames(3);
                if (!AtLeftEdge() || cover.Size.X > MaxWidth || cover.Size.Y > 500 ||
                    detail.FindChildren("*", "Label", true, false).OfType<Label>()
                        .Any(l => l.IsVisibleInTree() && !cover.GetGlobalRect().Encloses(l.GetGlobalRect())))
                    throw new InvalidOperationException($"Detail overflow for {card.Name} {cover.GetGlobalRect()}");
                fitted++;
                Press("BackToList");
                await Frames(2);
            }
        }
        var size = cover.Size;
        var anchor = cover.GlobalPosition;
        GD.Print($"Catalogue {cover.GetGlobalRect()}, cards {VisibleCards()}, viewport {GetViewport().GetVisibleRect().Size}");
        Check(list.Visible && !detail.Visible && size.X <= MaxWidth && size.Y <= 650 && VisibleCards() == 6,
            "book opens to a single column of six miniature cards");
        Check(AtLeftEdge() && cover.GetParent<Control>().MouseFilter == Control.MouseFilterEnum.Ignore &&
            !cover.GetParent().GetChildren().OfType<ColorRect>().Any(), "left rail clears the status strip and centre, with tools put away");
        await CheckEntries();
        Press("NextPage");
        await Frames(2);
        await CheckEntries();
        var lastSize = cover.Size;
        Check(VisibleCards() == 5 && ControlNamed<Button>("NextPage").Disabled && lastSize.Y < size.Y &&
            cover.GlobalPosition == anchor, "shorter last page stays anchored");
        Check(CardText("core_reed", "Summary").Contains(PaperHud.L("8～26°C", "8–26°C")) && CardText("core_reed", "Summary").Contains(PaperHud.L("0～0.35 m", "0–0.35 m"))
            && CardText("core_reed", "Status") == PaperHud.L("未发现", "Unseen"), "summary shows only the main habitat values and state");
        Press("core_saxoul");
        await Frames(3);
        GD.Print($"Detail {cover.GetGlobalRect()}");
        Check(detail.Visible && !list.Visible && cover.Size.X == size.X && cover.Size.Y <= 500 &&
            cover.GlobalPosition == anchor && AtLeftEdge() && ControlNamed<Control>("Conditions").GetChildCount() == 7,
            "dedicated detail stays on the left and retains all enabled ranges");
        Press("BackToList");
        await Frames(2);
        Check(GetViewport().GuiGetFocusOwner() == ControlNamed<Button>("core_saxoul") &&
            VisibleCards() == 5 && cover.Size.IsEqualApprox(lastSize), "back restores page and focused card");
        Press("Forms");
        await Frames(2);
        Check(ControlNamed<Button>("Forms").ButtonPressed && !ControlNamed<Button>("Plants").ButtonPressed,
            "the active tab remains selected while browsing");
        await CheckEntries();
        Press("visual_date_palm");
        await Frames(2);
        Check(ControlNamed<Label>("FieldNotes").Text.Contains(PaperHud.L("胡杨", "Desert poplar")) &&
            ControlNamed<Control>("Conditions").GetChildCount() == 3, "form has host and its three appearance ranges");
        Press("BackToList");
        Press("Animals");
        await Frames(2);
        await CheckEntries();
        Press("core_egret");
        await Frames(2);
        Check(ControlNamed<Label>("FieldNotes").Text.Contains(PaperHud.L("芦苇", "Reed")) &&
            ControlNamed<Control>("Conditions").GetChildCount() == 5, "animal page preserves dependencies and skips disabled fields");
        Press("BackToList");
        Press("NextPage");
        await Frames(2);
        await CheckEntries();
        Check(fitted == 24 && VisibleCards() == 2 && AtLeftEdge(), "all summaries and details fit across five pages");
        Press("PreviousPage");
        Press("Plants");
        await Frames(2);
        Check(VisibleCards() == 5 && LoadBook().Missing.Count == 24, "browsing leaves all records untouched");
    }

    private void Readback(SimulationSnapshot? snapshot)
    {
        // Only the GPU publisher can normally set this property. Keep the
        // synthetic input seam confined to this headless test.
        typeof(SimulationPipeline).GetProperty(nameof(Pipe.LatestSnapshot))!.SetValue(Pipe, snapshot);
        if (snapshot == null) Pipe.EmitSignal(SimulationPipeline.SignalName.SimulationReset);
        else Pipe.EmitSignal(SimulationPipeline.SignalName.SnapshotUpdated, snapshot.TickIndex);
    }

    private SimulationSnapshot Wetland(double time, float temperature, float depth = 0.1f, float moisture = 0.9f)
    {
        int n = Pipe.Parameters!.DownsampleResolution;
        byte[] pixels = new byte[n * n * 16];
        var s = new SimulationSnapshot((long)(time * 20), time, n, pixels, pixels);
        Array.Fill(s.SedimentHeight, 0.5f);
        Array.Fill(s.TemperatureC, temperature);
        Array.Fill(s.SoilMoisture, moisture);
        Array.Fill(s.WaterDepth, depth);
        return s;
    }

    public override async void _Ready()
    {
        try
        {
            Check(DisplayServer.GetName() == "headless" && OS.GetUserDataDir().Contains("imy-journal-test-") &&
                !System.IO.File.Exists(Path), "isolated, empty headless profile");
            // The dummy display is square. Exercise the minimum game canvas instead.
            GetWindow().ContentScaleAspect = Window.ContentScaleAspectEnum.Ignore;
            await Frames(2);
            Check(GetViewport().GetVisibleRect().Size == new Vector2(1920, 1080), "widescreen logical canvas");
            Start();
            await Frames(6);
            var flora = _stage.GetNode<FloraMultiMeshRenderer>("FloraMultiMeshRenderer");
            var fauna = _stage.GetNode<FaunaRoamController>("FaunaRoamController");
            var book = LoadBook();
            var reed = book.Entries[Reed];
            var egret = book.Entries[Egret];
            Check(book.Entries.Count == 24 && book.Entries.Values.Count(e => e.Host != null) == 5 &&
                book.Entries.Values.Count(e => e.Section == JournalSection.Animals) == 8, "19 primary / 5 companion cards");
            var r = reed.Species.TemperatureRangeC;
            Check(EcologySimulationSystem.Trap(2, r) == 0 && EcologySimulationSystem.Trap(34, r) == 0 &&
                EcologySimulationSystem.Trap(5, r) == 0.5f && EcologySimulationSystem.Trap(30, r) == 0.5f,
                "both temperature ramps and open outer limits");
            Check(reed.Species.WaterDepthRangeM.X == -0.15f &&
                EcologySimulationSystem.Trap(0, Eco.Plants["core:saxoul"].Species.WaterDepthRangeM) == 1 &&
                EcologySimulationSystem.Trap(0.04f, egret.Species.WaterDepthRangeM) == 1 &&
                EcologySimulationSystem.Trap(0.45f, egret.Species.WaterDepthRangeM) == 1 &&
                egret.Ranges().All(row => row.Name != "土湿"), "negative lower limit, closed sides, disabled moisture");

            _stage.SimClock!.SetSpeed(SimulationClock.SpeedPreset.Fast);
            Press("JournalButton");
            await CheckPages();
            Press("core_reed");
            Press("Track");
            Check(_hud.BlockingWorldInput && _stage.SimClock.IsPaused && !_stage.CameraController!.IsProcessing() &&
                LoadBook().Target == Reed && LoadBook().Missing.Count == 24, "preview and tracking do not collect");
            GetViewport().PushInput(new InputEventMouseButton
            {
                ButtonIndex = MouseButton.Left, Pressed = true, Position = GetViewport().GetVisibleRect().GetCenter()
            }, true);
            Check(!_hud.BlockingWorldInput && _stage.SimClock.CurrentSpeed == SimulationClock.SpeedPreset.Fast &&
                _stage.CameraController!.IsProcessing() && GetViewport().IsInputHandled(),
                "outside click is consumed and restores camera and speed");
            _stage.SimClock.SetSpeed(SimulationClock.SpeedPreset.Normal);
            flora.Hide();
            fauna.Hide();
            var noFood = Wetland(0.1, 18);
            Readback(noFood);
            Check(Eco.FindClue(egret, flora, noFood) == null &&
                Eco.FindClue(egret, flora, noFood, true) is { Fit: 0 }, "missing food gives text only for tracked animals");
            var cold = Wetland(0.5, 5);
            Readback(cold);
            await Frames(22);
            var clue = Eco.FindClue(reed, flora, cold);
            Check(clue is { Fit: 0.5f } && clue.Value.Advice.Contains("凉") &&
                ControlNamed<Control>("JournalNotice").Visible && LoadBook()[Reed] == null, "5 C reed preview at half scale only");
            var notice = ControlNamed<Control>("JournalNotice");
            var note = ControlNamed<Label>("JournalMessage").Text;
            GD.Print($"Hint {notice.Size}: {note}");
            Check(notice.Size.Y <= 40 && notice.Size.X <= 340 && !note.Contains('%') && !note.Contains('→') &&
                !note.Contains("追踪") && !note.Contains('\n'), "quiet single-line ambient observation");
            await Frames(83);
            Check(!notice.Visible, "three-second clue expires before the next reminder");
            _stage.DebugPanel!.Show();
            await Frames(3);
            Press("JournalButton");
            Press("PreviousPage");
            await Frames(4);
            Check(!_stage.DebugPanel.Visible && AtLeftEdge(), "full catalogue fits below weather after folding debug details");
            Press("NextPage");
            Press("CloseBook");
            Check(_stage.DebugPanel.Visible, "closing restores the debug panel");
            _stage.DebugPanel.Hide();
            await Frames(25);
            Check(!notice.Visible, "reopening the book does not immediately repeat a hint");
            var hot = Wetland(0.6, 30);
            Readback(hot);
            Check(Eco.FindClue(reed, flora, hot) is { Fit: 0.5f } &&
                Eco.FindClue(book.Entries["visual:palm"], flora, hot, true) is { Fit: 0 },
                "high ramp uses the same scale, companion needs host biomass");
            var edge = Wetland(0.7, 34);
            Readback(edge);
            Check(Eco.FindClue(reed, flora, edge) == null, "outer edge has no preview");
            var wet = Wetland(2, 18);
            Readback(wet);
            await Frames(12);
            Check(Eco.ActiveFloraCells[Reed] > 0 && Eco.ActiveFaunaCounts[Egret] > 0 &&
                LoadBook().Missing.Count == 24, "hidden world models and target counts never unlock");
            var camera = _stage.GetViewport().GetCamera3D()!;
            _stage.CameraController!.SetProcess(false);
            camera.VOffset = 0;
            camera.LookAtFromPosition(new(0, 18, 10), new(0, 18, 30));
            flora.Show();
            fauna.Show();
            await Frames(16);
            Check(LoadBook().Missing.Count == 24, "off-camera individuals do not unlock");
            camera.LookAtFromPosition(new(0, 20, 16), Vector3.Zero);
            await Frames(18);
            var found = LoadBook();
            Check(found[Reed] != null && found.Target == null && found["visual:palm"] == null,
                "centre observation records the reed, clears tracking, keeps unqualified palm locked");
            Check(ControlNamed<Control>("JournalNotice").Visible &&
                ControlNamed<Control>("JournalNotice").FindChildren("*", "Label", true, false)
                    .OfType<Label>().Any(label => label.Text.Contains(PaperHud.L("新收录 · 芦苇", "New · Reed"))),
                "discovery takes priority over hints and promotes the tracked species");
            Check(ControlNamed<Button>("ShowEntry").Size.X > 0 && notice.Size.Y <= 40,
                "the compact discovery strip remains clickable");
            double first = found[Reed]!.Seconds;
            Press("ShowEntry");
            await Frames(3);
            Check(AtLeftEdge() && ControlNamed<Control>("SpeciesDetail").Visible &&
                ControlNamed<Control>("FirstSeen").IsVisibleInTree() && LoadBook()[Reed] is { Unread: false },
                "new sighting opens the announced reed and marks it read");
            Press("CloseBook");
            Readback(Wetland(4, 18));
            await Frames(18);
            Check(LoadBook()[Reed]!.Seconds == first, "no duplicate discovery");
            bool animal = false;
            fauna.ObserveAnimals([Egret], (_, pos) =>
            {
                animal = true;
                camera.LookAtFromPosition(pos + new Vector3(0, 8, 7), pos);
                return true;
            });
            await Frames(12);
            Check(animal && LoadBook()[Egret] != null, "visible animal after food coverage and migration");
            camera.LookAtFromPosition(new(0, 20, 16), Vector3.Zero);
            Readback(Wetland(6, 28, 0.02f));
            await Frames(18);
            Check(LoadBook()["visual:palm"] != null, "host-dependent palm recorded separately");
            var oasis = Wetland(8, 28, 0.01f, 0.45f);
            Readback(oasis);
            await Frames(18);
            const string poplar = "core:populus_euphratica";
            Check(Eco.ActiveFloraCells[poplar] > 0 && LoadBook()[poplar] == null &&
                Eco.FindClue(book.Entries[poplar], flora, oasis, true) is { Fit: 0 } &&
                LoadBook()["visual:date_palm"] != null, "date palm does not require the host model to display");

            Press("ChooseLesson");
            // A queued action cannot open a second overlay after the button is hidden.
            ControlNamed<Button>("JournalButton").EmitSignal(Button.SignalName.Pressed);
            Check(!ControlNamed<Control>("JournalButton").IsVisibleInTree() &&
                !ControlNamed<Control>("JournalBook").Visible && !_stage.ToolDock!.IsVisibleInTree(),
                "lesson picker replaces the HUD and excludes journal");
            Press("Lesson09");
            Press("EnterLesson");
            Readback(null); // No GPU reset in the dummy renderer.
            await Frames(5);
            _stage.SimClock.SetSpeed(SimulationClock.SpeedPreset.Paused);
            var tool = _stage.ToolController!.ActiveTool;
            Press("JournalButton");
            await Frames(3);
            Check(AtLeftEdge() && !ControlNamed<Control>("JournalBook").GetGlobalRect().Intersects(
                ControlNamed<Control>("Recipe").GetGlobalRect()), "lesson panel and left journal stay apart");
            Press("Forms");
            Check(LoadBook()["visual:palm"] is { Unread: true } && CardText("visual_palm", "Status").Contains(PaperHud.L("新", "New")),
                "catalogue preserves unread records until detail opens");
            Press("Plants");
            Press("core_reed");
            await Frames(3);
            Check(AtLeftEdge() && ControlNamed<Control>("JournalBook").Size.X <= MaxWidth,
                "a collected entry with its origin stays on the left");
            Check(ControlNamed<Control>("FirstSeen").IsVisibleInTree() && !ControlNamed<Button>("Track").Visible &&
                ControlNamed<TextureRect>("JournalLandscape").Texture != null, "collected detail includes provenance and backdrop");
            void Escape() => GetViewport().PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, true);
            Escape();
            await Frames(2);
            Check(GetViewport().GuiGetFocusOwner() == ControlNamed<Button>("core_reed") &&
                ControlNamed<Button>("Plants").ButtonPressed, "Esc restores the originating page, tab and card");
            Escape();
            await Frames(2);
            Check(_stage.Scenario?.IsTeaching == true && _stage.SimClock.IsPaused &&
                _stage.ToolController.ActiveTool == tool && LoadBook()[Reed]!.Seconds == first,
                "lesson, pause, tool and previous discovery survive reading");
            Press("ReturnToSandbox");
            Readback(null);
            Check(_stage.Scenario?.IsCreative == true && LoadBook()[Reed] != null, "return to sandbox");
            await Stop();
            Start();
            await Frames(5);
            Press("JournalButton");
            Press("NextPage");
            Check(CardText("core_reed", "Status") == PaperHud.L("已收录", "Logged") && LoadBook()[Reed] is { Unread: false },
                "fresh stage reloads the collected entry");
            Press("CloseBook");
            await Stop();
            GD.Print("JOURNAL_INTEGRATION_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
