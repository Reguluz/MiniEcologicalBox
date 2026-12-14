using System;

namespace InModifiedYear.Simulation;

// Equinox irradiance proxy. The coefficients and the sea-level anomaly
// envelope are calibrated for the miniature, not a local weather forecast.
public readonly record struct LatitudeClimate
{
    public const float Limit = 80;
    public float Degrees { get; }
    public float SeaLevelC { get; }
    public float RangeC { get; }
    public string Zone => MathF.Abs(Degrees) switch
    {
        < 23.5f => "热带", < 35 => "副热带", < 55 => "温带", < 66.5f => "亚寒带", _ => "极地"
    };

    public LatitudeClimate(float degrees)
    {
        if (!float.IsFinite(degrees)) throw new ArgumentOutOfRangeException(nameof(degrees));
        Degrees = Math.Clamp(degrees, -Limit, Limit);
        float radiation = MathF.Cos(Degrees * MathF.PI / 180);
        SeaLevelC = 29 - 52 * (1 - radiation);
        RangeC = 8 + 3 * (1 - radiation);
    }
}
