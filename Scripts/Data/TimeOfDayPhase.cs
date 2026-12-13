using Godot;
using InModifiedYear.Modding;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class TimeOfDayPhase : IdentifiableResource
{
    [Export(PropertyHint.Range, "0,23.99,0.01")] public float Hour { get; set; }
    [Export] public bool Shortcut { get; set; }
    [Export] public Color Zenith { get; set; }
    [Export] public Color Horizon { get; set; }
    [Export] public Color KeyColor { get; set; }
    [Export] public float Energy { get; set; }
    [Export] public float Elevation { get; set; }
    [Export] public float Azimuth { get; set; }
    [Export] public float Softness { get; set; } = 2;
    [Export] public Color Skylight { get; set; }
    [Export] public float Fill { get; set; }
    [Export] public Color Bounce { get; set; }
    [Export] public Color Mist { get; set; }
    [Export(PropertyHint.Range, "0,1")] public float Moonlight { get; set; }

    public override bool Validate(out string error)
    {
        static bool Valid(Color c) => c.R is >= 0 and <= 1 && c.G is >= 0 and <= 1 && c.B is >= 0 and <= 1;
        if (!base.Validate(out error)) return false;
        if (Hour is not (>= 0 and < 24) || Elevation is not (> 0 and <= 90) ||
            !float.IsFinite(Azimuth) || Energy is not (> 0 and <= 8) || Softness is not (>= 0 and <= 10) ||
            Fill is not (> 0 and <= 3) || Moonlight is not (>= 0 and <= 1) ||
            !Valid(Zenith) || !Valid(Horizon) || !Valid(KeyColor) ||
            !Valid(Skylight) || !Valid(Bounce) || !Valid(Mist))
            error = $"Invalid lighting values for {Id}.";
        return error.Length == 0;
    }
}
