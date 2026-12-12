using Godot;
using InModifiedYear.Modding;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class ContainerStyleDefinition : IdentifiableResource
{
    [Export] public Color WoodAlbedo { get; set; } = new(0.67f, 0.51f, 0.36f, 1.0f);
    [Export] public Color InnerLinerAlbedo { get; set; } = new(0.28f, 0.24f, 0.21f, 1.0f);
    [Export] public float RimWidth { get; set; } = 1.2f;
    [Export] public float RimLipHeight { get; set; } = 1.0f;
    [Export] public float PlinthThickness { get; set; } = 1.6f;
    [Export] public float Roughness { get; set; } = 0.68f;
    [Export] public string DefaultBoundaryPolicyId { get; set; } = "core:open_sea";

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error))
            return false;

        if (!float.IsFinite(RimWidth) || RimWidth < 0)
            error = "RimWidth must be finite and nonnegative.";
        else if (!float.IsFinite(RimLipHeight) || RimLipHeight < 0)
            error = "RimLipHeight must be finite and nonnegative.";
        else if (!float.IsFinite(PlinthThickness) || PlinthThickness <= 0)
            error = "PlinthThickness must be finite and positive.";
        else if (!float.IsFinite(Roughness) || Roughness is < 0 or > 1)
            error = "Roughness must be in [0, 1].";
        else if (string.IsNullOrWhiteSpace(DefaultBoundaryPolicyId))
            error = "DefaultBoundaryPolicyId is required.";

        return error.Length == 0;
    }
}
