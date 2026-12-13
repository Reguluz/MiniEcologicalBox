using System.Collections.Generic;
using Godot;
using InModifiedYear.Modding;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class ClimateDefinition : IdentifiableResource
{
    [Export] public GoalConditionDefinition[] Conditions { get; set; } = [];
    [Export] public float RequiredCoverage { get; set; } = 0.5f;

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error)) return false;
        if (!(RequiredCoverage > 0 && RequiredCoverage <= 1) || Conditions.Length == 0)
        {
            error = "Climate needs conditions and a coverage fraction in (0,1].";
            return false;
        }
        HashSet<string> ids = [];
        foreach (var condition in Conditions)
        {
            if (condition == null || !ids.Add(condition.Id))
            {
                error = "Missing or duplicate climate rule.";
                return false;
            }
            if (!condition.Validate(out error)) return false;
        }
        return true;
    }
}
