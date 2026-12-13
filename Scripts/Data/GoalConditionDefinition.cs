using System.Linq;
using Godot;
using InModifiedYear.Modding;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class GoalConditionDefinition : IdentifiableResource
{
    [Export] public string MetricTypeId { get; set; } = "flora_cells";
    [Export] public string[] TargetIds { get; set; } = [];
    [Export] public float RequiredThreshold { get; set; } = 1;
    // Inclusive physical range for cell-level metrics. Population goals use RequiredThreshold.
    [Export] public Vector2 Range { get; set; } = new(0, 1);
    [Export] public string DeficitLabel { get; set; } = "";
    [Export] public string ConditionLabel { get; set; } = "";

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error)) return false;
        if (!Range.IsFinite() || Range.X > Range.Y)
            error = "Invalid metric range.";
        else if (!float.IsFinite(RequiredThreshold) || RequiredThreshold <= 0)
            error = "Goal threshold must be finite and positive.";
        else if (string.IsNullOrWhiteSpace(MetricTypeId) || string.IsNullOrWhiteSpace(ConditionLabel))
            error = "Metric and condition label are required.";
        else if (TargetIds.Any(string.IsNullOrWhiteSpace) || TargetIds.Distinct().Count() != TargetIds.Length ||
                 (MetricTypeId is "flora_cells" or "flora_group_cells" or "fauna_count" && TargetIds.Length == 0))
            error = "Supply distinct species IDs for population metrics.";
        return error.Length == 0;
    }
}
