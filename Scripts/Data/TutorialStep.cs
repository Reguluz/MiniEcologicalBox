using Godot;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class TutorialStep : Resource
{
    [Export] public string ToolId { get; set; } = "";
    [Export] public string Instruction { get; set; } = "";
    [Export] public string Explanation { get; set; } = "";
    [Export] public Vector2 StartUv { get; set; }
    [Export] public Vector2 EndUv { get; set; }
    [Export] public float RadiusUv { get; set; } = 0.06f;
    [Export] public float Seconds { get; set; } = 1;
    [Export] public bool Reverse { get; set; }
    // In observation stages these describe a visible change, never an unlock.
    [Export] public string ActionLabel { get; set; } = "";
    [Export] public string Watch { get; set; } = "";
    [Export] public float HighlightDelta { get; set; }
    public bool Drag => StartUv != EndUv;

    public bool IsValidStep() => !string.IsNullOrWhiteSpace(ToolId) && Instruction.Length > 0 &&
        Explanation.Length > 0 && Seconds is >= 0 and <= 60 && RadiusUv is > 0 and < 0.5f &&
        StartUv.IsFinite() && EndUv.IsFinite() && StartUv.Clamp(Vector2.Zero, Vector2.One) == StartUv &&
        EndUv.Clamp(Vector2.Zero, Vector2.One) == EndUv;
}
