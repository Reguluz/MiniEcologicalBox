using Godot;
using InModifiedYear.Modding;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class SimulationParameters : IdentifiableResource
{
    [ExportGroup("Climate")]
    [Export] public float BaseTemperatureC { get; set; } = 18.0f;
    [Export] public float LapseRatePerMeter { get; set; } = 0.65f;
    [Export] public Vector2 WindDirection { get; set; } = new(-1.0f, 0.22f);
    [Export] public float WindSpeed { get; set; } = 1.25f;
    [Export] public float OrographicRainCoeff { get; set; } = 0.065f;
    [Export] public float BasePrecipitation { get; set; } = 0.002f;
    [Export] public float SnowFreezeTempC { get; set; } = 1.5f;
    [Export] public float SnowMeltTempC { get; set; } = 2.0f;
    [Export] public float SnowMeltCoeff { get; set; } = 0.075f;

    [Export] public float AlpineFrostRate { get; set; } = 0.105f;
    [Export] public float AlpineRunoffRate { get; set; } = 0.00045f;
    [Export] public float FoehnWarmingC { get; set; } = 7;

    // Climate reference points: mean ?C, simulated precipitation mm/s,
    // and soil saturation. Names and profiles are editable by a scenario.
    [Export] public Godot.Collections.Dictionary<string, Vector3> ClimateProfiles { get; set; } = new();

    [ExportGroup("Water")]
    [Export] public float Gravity { get; set; } = 9.81f;
    [Export] public float PipeArea { get; set; } = 0.30f;
    [Export] public float CellLength { get; set; } = 0.5f;
    [Export] public float FluxDamping { get; set; } = 0.25f;
    [Export] public string BoundaryPolicyId { get; set; } = "core:open_sea";

    [ExportGroup("Erosion")]
    [Export] public float SedimentCapacityCoeff { get; set; } = 0.85f;
    [Export] public float ErosionCoeff { get; set; } = 0.42f;
    [Export] public float DepositionCoeff { get; set; } = 0.38f;
    [Export] public float TalusAngleSediment { get; set; } = 0.75f;
    [Export] public float TalusAngleBedrock { get; set; } = 1.60f;

    [ExportGroup("Soil")]
    [Export] public float SeepageCoeff { get; set; } = 0.12f;
    [Export] public float EvaporationCoeff { get; set; } = 0.004f;
    [Export] public float SeaSalinity { get; set; } = 1.0f;

    [ExportGroup("Readback")]
    [Export] public int ReadbackIntervalTicks { get; set; } = 10;
    [Export] public int DownsampleResolution { get; set; } = 64;

    public int GetBoundaryModeInt() => BoundaryPolicyId == "core:closed_terrarium" ? 1 : 0;

    public Vector2 GetNormalizedWindDirection() =>
        WindDirection == Vector2.Zero ? Vector2.Right : WindDirection.Normalized();

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error))
            return false;

        static bool Nonnegative(float value) => float.IsFinite(value) && value >= 0;

        if (DownsampleResolution <= 0)
            error = "DownsampleResolution must be positive.";
        else if (ReadbackIntervalTicks <= 0)
            error = "ReadbackIntervalTicks must be positive.";
        else if (!float.IsFinite(CellLength) || CellLength <= 0)
            error = "CellLength must be finite and positive.";
        else if (!float.IsFinite(PipeArea) || PipeArea <= 0)
            error = "PipeArea must be finite and positive.";
        else if (!float.IsFinite(Gravity) || Gravity <= 0)
            error = "Gravity must be finite and positive.";
        else if (!WindDirection.IsFinite() || !float.IsFinite(BaseTemperatureC) || !Nonnegative(LapseRatePerMeter) ||
                 !Nonnegative(WindSpeed) || !Nonnegative(OrographicRainCoeff) || !Nonnegative(BasePrecipitation) ||
                 !Nonnegative(SnowMeltCoeff) || !Nonnegative(AlpineFrostRate) || !Nonnegative(AlpineRunoffRate)
                 || !Nonnegative(FoehnWarmingC) || !float.IsFinite(SnowFreezeTempC))
            error = "Climate inputs must be finite and rates must be nonnegative.";
        else if (!Nonnegative(FluxDamping) || !Nonnegative(SedimentCapacityCoeff) || !Nonnegative(ErosionCoeff) ||
                 !Nonnegative(DepositionCoeff) || !Nonnegative(TalusAngleSediment) || !Nonnegative(TalusAngleBedrock) ||
                 !Nonnegative(SeepageCoeff) || !Nonnegative(EvaporationCoeff))
            error = "Water and soil coefficients must be finite and nonnegative.";
        else if (!Nonnegative(SeaSalinity) || SeaSalinity > 1)
            error = "SeaSalinity must be in [0, 1].";
        else if (string.IsNullOrWhiteSpace(BoundaryPolicyId))
            error = "BoundaryPolicyId must be nonempty.";

        return error.Length == 0;
    }
}
