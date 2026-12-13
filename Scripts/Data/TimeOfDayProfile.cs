using Godot;
using InModifiedYear.Modding;
using System.Collections.Generic;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class TimeOfDayProfile : IdentifiableResource
{
    [Export] public TimeOfDayPhase[] Phases { get; set; } = [];
    [Export] public float DaySeconds { get; set; } = 480;
    [Export] public float StartHour { get; set; } = 12;
    [Export] public bool AutoAdvance { get; set; } = true;

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error)) return false;
        if (Phases.Length < 2 || !float.IsFinite(DaySeconds) || DaySeconds < 1 || StartHour is not (>= 0 and < 24))
        {
            error = "A day requires at least two phases, a valid start hour and a positive duration.";
            return false;
        }
        HashSet<string> ids = [];
        float last = -1;
        foreach (var phase in Phases)
        {
            if (phase == null || !ids.Add(phase.Id) || phase.Hour <= last)
            {
                error = "Time of day phases require unique IDs and ascending hours.";
                return false;
            }
            if (!phase.Validate(out error)) return false;
            last = phase.Hour;
        }
        return true;
    }
}
