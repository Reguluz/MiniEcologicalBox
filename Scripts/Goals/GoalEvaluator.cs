using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Ecology;
using InModifiedYear.Modding;
using InModifiedYear.Simulation;

namespace InModifiedYear.Goals;

public partial class GoalEvaluator : Node
{
    [Signal] public delegate void ConditionProgressChangedEventHandler(string conditionId, int value);
    [Signal] public delegate void ScenarioCompletedEventHandler(string scenarioId);

    public ScenarioDefinition? Scenario { get; private set; }
    public ModRegistry<GoalConditionDefinition> Conditions { get; } = new();
    public IReadOnlyDictionary<string, int> Counts => _counts;
    public float StabilityElapsedSeconds { get; private set; }
    public float Progress { get; private set; }
    public bool Completed { get; private set; }

    private readonly Dictionary<string, int> _counts = new();
    private EcologySimulationSystem _ecology = null!;
    private double _lastTime;
    private bool _met;

    public void Initialize(EcologySimulationSystem ecology)
    {
        _ecology = ecology;
        ecology.EcologyUpdated += Evaluate;
    }

    public override void _ExitTree()
    {
        if (_ecology != null) _ecology.EcologyUpdated -= Evaluate;
    }

    public void Begin(ScenarioDefinition scenario)
    {
        Scenario = scenario;
        Conditions.Clear();
        _counts.Clear();
        foreach (var c in scenario.Conditions)
        {
            Conditions.Register(c, out _);
            _counts[c.Id] = 0;
        }
        _lastTime = StabilityElapsedSeconds = Progress = 0;
        Completed = _met = false;
    }

    private static int Sum(string[] ids, IReadOnlyDictionary<string, int> populations)
    {
        int total = 0;
        foreach (string id in ids) total += populations.GetValueOrDefault(id);
        return total;
    }

    private int Measure(GoalConditionDefinition c, SimulationSnapshot snapshot) => c.MetricTypeId switch
    {
        "flora_cells" or "flora_group_cells" => Sum(c.TargetIds, _ecology.ActiveFloraCells),
        "fauna_count" => Sum(c.TargetIds, _ecology.ActiveFaunaCounts),
        "snow_cells" => snapshot.SnowCellCount,
        "wet_cells" => snapshot.WetCellCount,
        _ => 0
    };

    private void Evaluate()
    {
        if (Scenario is not { IsCreative: false } scenario) return;
        if (_ecology.Pipeline?.LatestSnapshot is not { } snapshot)
        {
            Begin(scenario);
            return;
        }
        bool met = Conditions.Count > 0;
        float progress = 0;
        foreach (var c in Conditions.All)
        {
            int value = Measure(c, snapshot);
            met &= value >= c.RequiredThreshold;
            progress += Math.Min(1, value / c.RequiredThreshold);
            if (_counts[c.Id] == value) continue;
            _counts[c.Id] = value;
            EmitSignal(SignalName.ConditionProgressChanged, c.Id, value);
        }
        Progress = progress / Math.Max(1, Conditions.Count);
        // A newly satisfied sample starts the hold. Paused edits contribute no time.
        float dt = (float)Math.Max(0, snapshot.SimTime - _lastTime);
        _lastTime = snapshot.SimTime;
        if (Completed) return;
        float required = scenario.RequiredStabilitySeconds;
        StabilityElapsedSeconds = met ? Math.Min(required, StabilityElapsedSeconds + (_met ? dt : 0))
            : Math.Max(0, StabilityElapsedSeconds - 2 * dt);
        _met = met;
        if (!met || StabilityElapsedSeconds < required) return;
        Completed = true;
        EmitSignal(SignalName.ScenarioCompleted, scenario.Id);
    }
}
