using Godot;
using InModifiedYear.Modding;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class DioramaConfig : IdentifiableResource
{
    [Export] public int GridResolution { get; set; } = 512;
    [Export] public float WorldSize { get; set; } = 64.0f;
    [Export] public float HeightScale { get; set; } = 0.25f;
    [Export] public float BaseThickness { get; set; } = 6.0f;
    [Export] public float SeaLevel { get; set; } = 0.0f;
    [Export] public string ContainerStyleId { get; set; } = "core:wooden_tray";

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error))
            return false;

        if (GridResolution <= 0)
            error = "GridResolution must be positive.";
        else if (!float.IsFinite(WorldSize) || WorldSize <= 0)
            error = "WorldSize must be finite and positive.";
        else if (!float.IsFinite(BaseThickness) || BaseThickness < 0)
            error = "BaseThickness must be finite and nonnegative.";

        return error.Length == 0;
    }
}
