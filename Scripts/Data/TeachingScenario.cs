using Godot;

namespace InModifiedYear.Data;

// A second action can build on the first without reloading the terrain.
// Both use the same sampling patch, even when the player goes back and forth.
[GlobalClass]
public partial class TeachingScenario : ScenarioDefinition
{
    [Export] public string Section { get; set; } = "";
    [Export] public string[] Readings { get; set; } = [];

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error)) return false;
        if (ModeId != "core:observation" || TargetClimateId.Length != 0 || Conditions.Length != 0 ||
            Tutorial.Length is < 1 or > 2 || string.IsNullOrWhiteSpace(Section) ||
            string.IsNullOrWhiteSpace(Description) || string.IsNullOrWhiteSpace(GuideHint) ||
            Readings.Length is < 2 or > 3 || new System.Collections.Generic.HashSet<string>(Readings).Count != Readings.Length ||
            !System.Array.TrueForAll(Readings, Teaching.LessonReadings.Known))
        {
            error = "Expected a stage with one or two actions, distinct readings and no win condition.";
            return false;
        }
        foreach (var step in Tutorial)
        {
            if (!string.IsNullOrWhiteSpace(step.ActionLabel) && System.Array.IndexOf(Readings, step.Watch) >= 0 &&
                float.IsFinite(step.HighlightDelta) && step.HighlightDelta != 0 &&
                step.StartUv == Tutorial[0].StartUv && step.RadiusUv == Tutorial[0].RadiusUv) continue;
            error = "Each action needs a measurable change in the same observation area.";
            return false;
        }
        return true;
    }
}
