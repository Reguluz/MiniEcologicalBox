using Godot;
using InModifiedYear.Modding;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class ToolDefinition : IdentifiableResource
{
    [Export] public string CategoryId { get; set; } = "core:geology";
    [Export] public string KernelOpId { get; set; } = "tectonic";
    [Export] public float DefaultRadiusMeters { get; set; } = 18.0f;
    [Export] public float MinRadiusMeters { get; set; } = 6.0f;
    [Export] public float MaxRadiusMeters { get; set; } = 48.0f;
    [Export] public float StrengthPerSecond { get; set; } = 14.0f;
    [Export] public float FalloffExponent { get; set; } = 1.6f;
    [Export] public float TargetHardness { get; set; } = 0.85f;
    [Export] public bool SupportsReverseMode { get; set; } = true;
    [Export] public string PrimaryModeLabel { get; set; } = "主模式";
    [Export] public string SecondaryModeLabel { get; set; } = "反向模式";
    [Export] public bool RequiresDragVector { get; set; }
    [Export] public bool IsSinglePulse { get; set; }
    [Export] public Color AccentColor { get; set; } = new(0.84f, 0.56f, 0.36f, 1.0f);
    [Export] public string ShortcutKeyLabel { get; set; } = "Z";

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error)) return false;
        if (string.IsNullOrWhiteSpace(CategoryId) || string.IsNullOrWhiteSpace(KernelOpId))
            error = "CategoryId and KernelOpId must be nonempty.";
        else if (!(0 < MinRadiusMeters && MinRadiusMeters <= DefaultRadiusMeters &&
                   DefaultRadiusMeters <= MaxRadiusMeters && float.IsFinite(MaxRadiusMeters)))
            error = "Expected finite radii with 0 < min <= default <= max.";
        else if (!float.IsFinite(StrengthPerSecond) || StrengthPerSecond <= 0)
            error = "StrengthPerSecond must be finite and positive.";
        else if (!float.IsFinite(FalloffExponent) || FalloffExponent <= 0)
            error = "FalloffExponent must be finite and positive.";
        else if (!(TargetHardness >= 0 && TargetHardness <= 1))
            error = "TargetHardness must be in [0, 1].";
        return error.Length == 0;
    }
}
