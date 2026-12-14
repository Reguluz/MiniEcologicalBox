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
    private readonly Dictionary<string, float> _means = new();
    public IReadOnlyDictionary<string, float> Means => _means;
    public float StabilityElapsedSeconds { get; private set; }
    public float Progress { get; private set; }
    public bool Completed { get; private set; }

    public ClimateDefinition? Target { get; private set; }
    public string CurrentClimateId { get; private set; } = "";
    public string CurrentClimateName { get; private set; } = "";
    public float Coverage { get; private set; }
    public int RegionCells { get; private set; }
    private readonly Dictionary<string, int> _counts = new();
    private ModRegistry<ClimateDefinition> _climates = null!;
    // Physical units at the summary resolution. Unknown metrics fail closed.
    public static readonly Dictionary<string, Func<SimulationSnapshot, int, float>> Metrics = new()
    {
        ["core:temperature"] = (s, i) => s.TemperatureC[i],
        ["core:rain_mm"] = (s, i) => s.RainRate[i] * 1000,
        ["core:moisture"] = (s, i) => s.SoilMoisture[i],
        ["core:snow"] = (s, i) => s.SnowHeight[i],
        ["core:elevation"] = (s, i) => s.SurfaceHeight[i],
        ["core:salinity"] = (s, i) => s.Salinity[i],
        ["core:depth"] = (s, i) => s.WaterDepth[i]
    };

    private EcologySimulationSystem _ecology = null!;
    private double _lastTime;
    private bool _met;

    public void Initialize(EcologySimulationSystem ecology, ModRegistry<ClimateDefinition> climates)
    {
        _ecology = ecology;
        _climates = climates;
        ecology.Pipeline!.SnapshotUpdated += Evaluate;
    }

    public override void _ExitTree()
    {
        if (_ecology?.Pipeline != null) _ecology.Pipeline.SnapshotUpdated -= Evaluate;
    }

    public void Begin(ScenarioDefinition scenario)
    {
        Scenario = scenario;
        Conditions.Clear();
        _counts.Clear();
        _means.Clear();
        Target = _climates.GetOrDefault(scenario.TargetClimateId);
        Coverage = RegionCells = 0;
        CurrentClimateName = "观测中";
        CurrentClimateId = "";
        foreach (var c in Target?.Conditions ?? scenario.Conditions)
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

    public bool InRegion(int i, int n) => Scenario!.FocusUv.HasPoint(
        new Vector2((i % n + 0.5f) / n, (i / n + 0.5f) / n));

    public static bool Matches(GoalConditionDefinition rule, SimulationSnapshot s, int i)
    {
        if (!Metrics.TryGetValue(rule.MetricTypeId, out var read)) return false;
        float value = read(s, i);
        return value >= rule.Range.X && value <= rule.Range.Y;
    }

    // Measure the intersection, so rain on one slope and warmth on another
    // cannot add up to a warm wet climate. Score all profiles independently.
    private bool Classify(SimulationSnapshot s)
    {
        RegionCells = 0;
        float heat = 0, soil = 0;
        for (int i = 0; i < s.SurfaceHeight.Length; i++)
        {
            if (!InRegion(i, s.Resolution)) continue;
            RegionCells++;
            heat += s.TemperatureC[i];
            soil += s.SoilMoisture[i];
        }
        int area = Math.Max(1, RegionCells);
        heat /= area;
        soil /= area;
        string thermal = heat < 2 ? "寒冷" : heat < 10 ? "凉冷" : heat < 20 ? "温和" : heat < 25 ? "温暖" : "炎热";
        string moisture = soil < 0.32f ? "干燥" : soil < 0.58f ? "半湿润" : "湿润";
        CurrentClimateName = thermal + " · " + moisture;
        CurrentClimateId = "";
        // A transition has no assigned climate profile yet. Its name still
        // reports the measured thermal and soil moisture bands.
        float best = 0;
        int ruleCount = Target!.Conditions.Length;
        Span<int> counts = ruleCount <= 64 ? stackalloc int[ruleCount] : new int[ruleCount];
        counts.Clear();
        Span<float> sums = ruleCount <= 64 ? stackalloc float[ruleCount] : new float[ruleCount];
        sums.Clear();
        foreach (var profile in _climates.All)
        {
            int joint = 0;
            for (int i = 0; i < s.SurfaceHeight.Length; i++)
            {
                if (!InRegion(i, s.Resolution)) continue;
                bool match = true;
                for (int j = 0; j < profile.Conditions.Length; j++)
                {
                    if (profile == Target && Metrics.TryGetValue(profile.Conditions[j].MetricTypeId, out var read))
                        sums[j] += read(s, i);
                    if (!Matches(profile.Conditions[j], s, i)) match = false;
                    else if (profile == Target) counts[j]++;
                }
                if (match) joint++;
            }
            float coverage = (float)joint / area;
            if (profile == Target) Coverage = coverage;
            if (coverage < profile.RequiredCoverage || coverage <= best) continue;
            best = coverage;
            CurrentClimateId = profile.Id;
            CurrentClimateName = profile.DisplayName;
        }
        for (int j = 0; j < counts.Length; j++)
        {
            _means[Target.Conditions[j].Id] = sums[j] / area;
            UpdateCount(Target.Conditions[j], counts[j]);
        }
        Progress = Math.Min(1, Coverage / Target.RequiredCoverage);
        return CurrentClimateId == Target.Id;
    }

    private void UpdateCount(GoalConditionDefinition c, int value)
    {
        if (_counts[c.Id] == value) return;
        _counts[c.Id] = value;
        EmitSignal(SignalName.ConditionProgressChanged, c.Id, value);
    }

    private void Evaluate(long _)
    {
        if (Scenario is not { HasGoals: true } scenario) return;
        if (_ecology.Pipeline?.LatestSnapshot is not { } snapshot)
        {
            Begin(scenario);
            return;
        }
        bool met = Target != null ? Classify(snapshot) : EvaluateLegacy(snapshot);
        Hold(scenario, snapshot, met);
    }

    private bool EvaluateLegacy(SimulationSnapshot snapshot)
    {
        bool met = Conditions.Count > 0;
        float progress = 0;
        foreach (var c in Conditions.All)
        {
            int value = Measure(c, snapshot);
            met &= value >= c.RequiredThreshold;
            progress += Math.Min(1, value / c.RequiredThreshold);
            UpdateCount(c, value);
        }
        Progress = progress / Math.Max(1, Conditions.Count);
        return met;
    }

    private void Hold(ScenarioDefinition scenario, SimulationSnapshot snapshot, bool met)
    {
        // A newly satisfied sample starts the hold. Paused edits contribute no time.
        float dt = (float)Math.Max(0, snapshot.SimTime - _lastTime);
        _lastTime = snapshot.SimTime;
        if (Completed) return;
        float required = scenario.RequiredStabilitySeconds;
        StabilityElapsedSeconds = met ? Math.Min(required, StabilityElapsedSeconds + (_met ? dt : 0))
            : 0;
        _met = met;
        if (!met || StabilityElapsedSeconds < required) return;
        Completed = true;
        EmitSignal(SignalName.ScenarioCompleted, scenario.Id);
    }
}
