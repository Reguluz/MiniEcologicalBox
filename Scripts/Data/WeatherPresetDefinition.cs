using Godot;
using InModifiedYear.Modding;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class WeatherPresetDefinition : IdentifiableResource
{
    [Export] public float LatitudeDegrees { get; set; }
    [Export] public Vector2 WindDirection { get; set; } = Vector2.Right;
    [Export] public float WindSpeed { get; set; }
    [Export] public float Precipitation { get; set; }
    [Export] public Vector2 CurrentDirection { get; set; } = Vector2.Left;
    [Export] public float CurrentStrength { get; set; }

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error)) return false;
        if (!(LatitudeDegrees is >= -80 and <= 80) || !(WindSpeed is >= 0.05f and <= 2.5f) ||
            !(Precipitation is >= 0 and <= 0.005f) || !(CurrentStrength is >= -1 and <= 1) ||
            !WindDirection.IsFinite() || WindDirection.IsZeroApprox() ||
            !CurrentDirection.IsFinite() || CurrentDirection.IsZeroApprox())
            error = "Invalid weather preset.";
        return error.Length == 0;
    }
}
