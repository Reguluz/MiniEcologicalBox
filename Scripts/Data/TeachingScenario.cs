using Godot;

namespace InModifiedYear.Data;

// One suggested gesture per experiment. The step describes the gesture and the
// marker, but its duration is a suggestion, never a completion condition.
[GlobalClass]
public partial class TeachingScenario : ScenarioDefinition
{
    [Export] public string Section { get; set; } = "";
    [Export] public string[] Readings { get; set; } = [];

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error)) return false;
        if (ModeId != "core:observation" || TargetClimateId.Length != 0 || Conditions.Length != 0 ||
            Tutorial.Length != 1 || string.IsNullOrWhiteSpace(Section) ||
            string.IsNullOrWhiteSpace(Description) || string.IsNullOrWhiteSpace(GuideHint) ||
            Readings.Length != 2 || Readings[0] == Readings[1] ||
            !System.Array.TrueForAll(Readings, Teaching.LessonReadings.Known))
        {
            error = "Expected one guided experiment with two distinct observations and no win condition.";
            return false;
        }
        return true;
    }
}
