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
    [Export] public string[] Lessons { get; set; } = [];
    [Export] public string[] RecommendedToolIds { get; set; } = [];
    [Export] public int TerrainPresetCode { get; set; }
    [Export] public string DefaultContainerStyleId { get; set; } = "core:wooden_tray";
    [Export] public string DefaultBoundaryPolicyId { get; set; } = "core:open_sea";
    [Export] public float BaseTemperatureC { get; set; } = 18;
    [Export] public Vector2 WindDirection { get; set; } = Vector2.Right;
    [Export] public float WindSpeed { get; set; } = 1;
    [Export] public float BasePrecipitation { get; set; } = 0.00035f;
    [Export] public float SeaSalinity { get; set; } = 1;
    [Export] public float RequiredStabilitySeconds { get; set; } = 10;
    [Export] public GoalConditionDefinition[] Conditions { get; set; } = [];
    [Export(PropertyHint.MultilineText)] public string GuideHint { get; set; } = "";
    public bool IsCreative => ModeId == "core:creative_terrarium";

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error)) return false;
        if (TerrainPresetCode is < 0 or > 6 || string.IsNullOrWhiteSpace(ModeId) ||
            string.IsNullOrWhiteSpace(DefaultContainerStyleId) || string.IsNullOrWhiteSpace(DefaultBoundaryPolicyId))
            error = "Invalid terrain preset, mode, style or boundary.";
        else if (!WindDirection.IsFinite() || WindDirection.IsZeroApprox() ||
                 !(WindSpeed is >= 0.05f and <= 2.5f) || !(BasePrecipitation is >= 0 and <= 2) ||
                 !(SeaSalinity is >= 0 and <= 1) || !(BaseTemperatureC is >= -25 and <= 45))
            error = "Invalid starting climate.";
        else if (!float.IsFinite(RequiredStabilitySeconds) || RequiredStabilitySeconds < 0 ||
                 (!IsCreative && Conditions.Length == 0 && string.IsNullOrWhiteSpace(TargetClimateId)) ||
                 !FocusUv.HasArea() || !new Rect2(0, 0, 1, 1).Encloses(FocusUv))
            error = "Invalid stability duration or missing conditions.";
        if (error.Length > 0) return false;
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
