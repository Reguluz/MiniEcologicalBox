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
    private void Press(string name) => ControlNamed<Button>(name).EmitSignal(Button.SignalName.Pressed);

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
            Press("core_reed");
            Press("Track");
            Check(_hud.BlockingWorldInput && _stage.SimClock.IsPaused && !_stage.CameraController!.IsProcessing() &&
                LoadBook().Target == Reed && LoadBook().Missing.Count == 24, "preview and tracking do not collect");
            Press("CloseBook");
            Check(!_hud.BlockingWorldInput && _stage.SimClock.CurrentSpeed == SimulationClock.SpeedPreset.Fast &&
                _stage.CameraController!.IsProcessing(), "book restores camera and speed");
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
            Check(clue is { Fit: 0.5f } && clue.Value.Advice.Contains("8～26") &&
                ControlNamed<Control>("JournalNotice").Visible && LoadBook()[Reed] == null, "5 C reed preview at half scale only");
            await Frames(145);
            Check(!ControlNamed<Control>("JournalNotice").Visible, "five-second clue expires before the next reminder");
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
                    .OfType<Label>().Any(label => label.Text.Contains("新收录 · 芦苇")),
                "discovery takes priority over hints and promotes the tracked species");
            double first = found[Reed]!.Seconds;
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
            Press("JournalButton");
            Check(!ControlNamed<Control>("JournalBook").Visible, "lesson picker excludes journal");
            Press("Lesson09");
            Press("EnterLesson");
            Readback(null); // No GPU reset in the dummy renderer.
            await Frames(5);
            _stage.SimClock.SetSpeed(SimulationClock.SpeedPreset.Paused);
            var tool = _stage.ToolController!.ActiveTool;
            Press("JournalButton");
            Press("core_reed");
            Press("CloseBook");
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
            Press("core_reed");
            Check(ControlNamed<Button>("core_reed").Text.Contains("已收录") && LoadBook()[Reed] is { Unread: false },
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
