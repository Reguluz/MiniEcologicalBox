using System.Collections.Generic;
using Godot;
using InModifiedYear.Modding;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class ScenarioDefinition : IdentifiableResource
{
    [Export] public string ModeId { get; set; } = "core:puzzle_goal";
    [Export] public string TargetClimateId { get; set; } = "";
    [Export] public Rect2 FocusUv { get; set; } = new(0, 0, 1, 1);
    [Export] public TutorialStep[] Tutorial { get; set; } = [];
    [Export] public string[] Lessons { get; set; } = [];
    [Export] public string[] RecommendedToolIds { get; set; } = [];
    [Export] public int TerrainPresetCode { get; set; }
    [Export] public string DefaultContainerStyleId { get; set; } = "core:wooden_tray";
    [Export] public string DefaultBoundaryPolicyId { get; set; } = "core:open_sea";
    [Export(PropertyHint.Range, "-80,80,0.1")] public float LatitudeDegrees { get; set; } = 35;
    [Export] public Vector2 CurrentDirection { get; set; } = Vector2.Left;
    [Export(PropertyHint.Range, "-1,1,0.01")] public float CurrentStrength { get; set; }
    [Export] public WeatherPresetDefinition[] WeatherPresets { get; set; } = [];
    [Export] public Vector2 WindDirection { get; set; } = Vector2.Right;
    [Export] public float WindSpeed { get; set; } = 1;
    [Export] public float BasePrecipitation { get; set; } = 0.00035f;
    [Export] public float SeaSalinity { get; set; } = 1;
    [Export] public float RequiredStabilitySeconds { get; set; } = 10;
    [Export] public GoalConditionDefinition[] Conditions { get; set; } = [];
    [Export(PropertyHint.MultilineText)] public string GuideHint { get; set; } = "";
    public const string SandboxId = "core:creative_terrarium";
    public const string LegacyRandomId = "core:random_ecobox";
    public bool IsCreative => ModeId is SandboxId or LegacyRandomId;
    public bool IsTeaching => this is TeachingScenario;
    public bool HasGoals => !IsCreative && !IsTeaching;

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error)) return false;
        if (TerrainPresetCode is < 0 or > 7 || string.IsNullOrWhiteSpace(ModeId) ||
            string.IsNullOrWhiteSpace(DefaultContainerStyleId) || string.IsNullOrWhiteSpace(DefaultBoundaryPolicyId))
            error = "Invalid terrain preset, mode, style or boundary.";
        else if (!WindDirection.IsFinite() || WindDirection.IsZeroApprox() ||
                 !(WindSpeed is >= 0.05f and <= 2.5f) || !(BasePrecipitation is >= 0 and <= 2) ||
                 !(SeaSalinity is >= 0 and <= 1) || !(LatitudeDegrees is >= -80 and <= 80) ||
                 !(CurrentStrength is >= -1 and <= 1) || !CurrentDirection.IsFinite() || CurrentDirection.IsZeroApprox())
            error = "Invalid starting climate.";
        else if (!float.IsFinite(RequiredStabilitySeconds) || RequiredStabilitySeconds < 0 ||
                 (HasGoals && Conditions.Length == 0 && string.IsNullOrWhiteSpace(TargetClimateId)) ||
                 !FocusUv.HasArea() || !new Rect2(0, 0, 1, 1).Encloses(FocusUv))
            error = "Invalid stability duration or missing conditions.";
        if (error.Length > 0) return false;
        foreach (var step in Tutorial)
        {
            if (step != null && step.IsValidStep()) continue;
            error = "Missing or invalid tutorial step.";
            return false;
        }
        foreach (var preset in WeatherPresets)
        {
            if (preset == null)
            {
                error = "Missing weather preset.";
                return false;
            }
            if (!preset.Validate(out error)) return false;
        }
        HashSet<string> ids = [];
        foreach (var condition in Conditions)
        {
            if (condition == null || !ids.Add(condition.Id))
            {
                error = "Missing or duplicate scenario condition.";
                return false;
            }
            if (!condition.Validate(out error)) return false;
        }
        return true;
    }
}
