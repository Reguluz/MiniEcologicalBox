using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Data;
using InModifiedYear.Simulation;
using InModifiedYear.Tools;

namespace InModifiedYear.PicoBake;

// Run as a separate scene with the desktop .NET editor and a Vulkan device.
// Only the resulting self-contained ArrayMeshes are used by the spatial host.
public partial class BakeScenarios : Node
{
    private const string Output = "res://PicoSpatial/Generated";
    private const int Seed = 12467;

    public override async void _Ready()
    {
        try
        {
            if (RenderingServer.GetRenderingDevice() == null)
                throw new InvalidOperationException("The terrain baker requires Vulkan.");
            GetViewport().Disable3D = true;
            var stage = GD.Load<PackedScene>("res://Scenes/Main/DioramaStage.tscn").Instantiate<GameBootstrap>();
            AddChild(stage);
            var clock = stage.SimClock!;
            clock.SetProcess(false);
            var pipeline = stage.Pipeline!;
            var scenarios = stage.Scenarios.All.ToArray();
            if (scenarios.Length != 7) throw new InvalidOperationException($"Expected seven scenarios, got {scenarios.Length}.");
            if (DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(Output)) != Error.Ok)
                throw new InvalidOperationException($"Cannot create {Output}.");
            ToolDefinition Tool(TutorialStep step) => stage.ToolController!.Tools.GetOrDefault(step.ToolId)
                ?? throw new InvalidOperationException($"Unknown tool {step.ToolId}.");
            var index = scenarios.Select(board => new
            {
                name = board.DisplayName,
                steps = board.Tutorial.Select(step => new
                {
                    instruction = step.Instruction,
                    explanation = step.Explanation,
                    tool = step.ToolId,
                    tool_name = Tool(step).DisplayName,
                    start = new[] { step.StartUv.X, step.StartUv.Y },
                    end = new[] { step.EndUv.X, step.EndUv.Y },
                    seconds = step.Seconds, reverse = step.Reverse, radius = step.RadiusUv
                })
            });
            for (int i = 0; i < scenarios.Length; i++)
            {
                var board = scenarios[i];
                if (i > 0 && !stage.SwitchScenario(board.Id, Seed))
                    throw new InvalidOperationException($"Cannot select {board.Id}.");
                string name = $"Scenario{i + 1:00}";
                await Advance(pipeline, 4);
                Save(stage, name);
                for (int j = 0; j < board.Tutorial.Length; j++)
                {
                    var step = board.Tutorial[j];
                    await Advance(pipeline, board.RequiredStabilitySeconds, step, Tool(step));
                    Save(stage, $"{name}_Step{j + 1:00}");
                }
            }
            var options = new JsonSerializerOptions
            {
                WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            System.IO.File.WriteAllText(ProjectSettings.GlobalizePath(Output + "/scenarios.json"), JsonSerializer.Serialize(index, options));
            GD.Print("PICO bake complete.");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex);
            GetTree().Quit(1);
        }
    }

    private async Task Advance(SimulationPipeline pipeline, float settleSeconds, TutorialStep? step = null, ToolDefinition? tool = null)
    {
        var clock = pipeline.Clock!;
        float dt = clock.FixedTickInterval;
        int interval = pipeline.Parameters!.ReadbackIntervalTicks;
        // Match a complete directional gesture for a zero-duration wind or current.
        int strokes = step == null ? 0 : Math.Max(1, Mathf.RoundToInt(step.Seconds / dt));
        long first = clock.TotalTicks;
        long end = first + strokes + Mathf.RoundToInt(settleSeconds / dt);
        end = (end + interval - 1) / interval * interval;
        ulong start = Time.GetTicksMsec();
        while (pipeline.LatestSnapshot is not { } snapshot || snapshot.TickIndex < end)
        {
            if (Time.GetTicksMsec() - start > 60000 || (!pipeline.IsInitializing && !pipeline.IsInitialized))
                throw new InvalidOperationException("Timed out waiting for a GPU snapshot.");
            if (pipeline.LatestSnapshot != null)
            {
                for (int i = 0; i < 8 && clock.TotalTicks < end; i++)
                {
                    long tick = clock.TotalTicks - first;
                    if (tick < strokes && step != null && tool != null)
                    {
                        float t = strokes == 1 ? 1 : tick / (strokes - 1f);
                        var uv = step.StartUv.Lerp(step.EndUv, t);
                        float strengthDt = tool.KernelOpId == "current" || tool.IsSinglePulse ? 1 :
                            tool.KernelOpId == "wind" ? dt + 0.20f : dt;
                        pipeline.EnqueueToolStroke(new ToolStrokeRequest(tool.KernelOpId, uv,
                            tool.DefaultRadiusMeters, tool.StrengthPerSecond * strengthDt,
                            (uv - step.StartUv) * pipeline.DomainMeters, step.Reverse, tool.IsSinglePulse,
                            tool.FalloffExponent, tool.TargetHardness));
                        if (tick + 1 == strokes) pipeline.FinishToolStroke();
                    }
                    clock._Process(dt);
                }
            }
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private static void Save(GameBootstrap stage, string name)
    {
        var data = stage.Pipeline!.LatestSnapshot!;
        var ecology = stage.Ecology!;
        using var mesh = new SpatialTerrain(data, ecology).Build();
        string path = $"{Output}/{name}.res";
        var result = ResourceSaver.Save(mesh, path, ResourceSaver.SaverFlags.Compress);
        if (result != Error.Ok) throw new InvalidOperationException($"Cannot save {path}: {result}.");
        GD.Print($"{name} {stage.Scenario!.DisplayName} at {data.SimTime:F1}s H={data.MinElevation:F2}..{data.MaxElevation:F2} T={data.MeanTemperatureC:F1} " +
            $"water={data.WetCellCount} snow={data.SnowCellCount} vertices={mesh.SurfaceGetArrayLen(0)} bounds={mesh.GetAabb().Size}");
    }
}
