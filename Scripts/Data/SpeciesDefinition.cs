using System.Linq;
using Godot;
using InModifiedYear.Modding;

namespace InModifiedYear.Data;

[GlobalClass]
public partial class SpeciesDefinition : IdentifiableResource
{
    [Export] public string CategoryId { get; set; } = "plant";
    [Export] public string ProceduralModelId { get; set; } = "reed";
    [Export] public Mesh? CustomMesh { get; set; }

    [ExportGroup("Niche")]
    [Export] public bool UseTemperature { get; set; } = true;
    [Export] public Vector4 TemperatureRangeC { get; set; } = new(2, 8, 26, 34);
    [Export] public bool UseMoisture { get; set; } = true;
    [Export] public Vector4 MoistureRange { get; set; } = new(0.6f, 0.75f, 1, 1);
    [Export] public bool UseWaterDepth { get; set; } = true;
    [Export] public Vector4 WaterDepthRangeM { get; set; } = new(-0.05f, 0, 0, 0);
    [Export] public bool UseSalinity { get; set; } = true;
    [Export] public Vector4 SalinityRange { get; set; } = new(-0.05f, 0, 0.04f, 0.05f);
    [Export] public bool UseSlope { get; set; } = true;
    [Export] public Vector4 SlopeRangeDeg { get; set; } = new(0, 0, 28, 28);
    [Export] public float MinSedimentMeters { get; set; }

    [ExportGroup("Succession")]
    [Export] public float GrowthRate { get; set; } = 0.28f;
    [Export] public float DecayRate { get; set; } = 0.18f;
    [Export] public float VisibleThreshold { get; set; } = 0.15f;
    [Export] public int InstancesPerCell { get; set; } = 1;

    [ExportGroup("Habitat")]
    [Export] public string[] RequiredFloraIds { get; set; } = [];
    [Export] public float DependencyRadiusMeters { get; set; } = 6;
    [Export] public float MinFloraCoverage { get; set; } = 0.18f;
    [Export] public int MaxAgentCount { get; set; }
    [Export] public float CellsPerAgent { get; set; } = 1;

    [Export] public string LocomotionId { get; set; } = "ground";
    [Export] public Vector2 FlightHeight { get; set; } = new(2, 4);
    [Export] public float SwimDraft { get; set; } // World units below the surface, zero for mid-water.
    [Export] public float MinElevationMeters { get; set; } = -100;

    // Optional visual companions share the host biomass. Never register
    // them as populations or include them in food, goals or monitoring.
    [ExportGroup("Appearance")]
    [Export] public SpeciesDefinition[] CompanionForms { get; set; } = [];
    [Export(PropertyHint.Range, "0,1")] public float Stocking { get; set; } = 1;
    [Export] public Vector4 DisplayTemperatureC { get; set; } = new(-100, -100, 100, 100);
    [Export] public Color PrimaryColor { get; set; } = Colors.White;
    [Export] public Color SecondaryColor { get; set; } = Colors.White;
    [Export] public Color AccentColor { get; set; } = Colors.White;
    [Export] public float BaseScale { get; set; } = 1;
    [Export] public float SwayAmplitude { get; set; } = 0.04f;

    public override bool Validate(out string error)
    {
        if (!base.Validate(out error)) return false;
        static bool ValidRange(Vector4 v) => v.IsFinite() && v.X <= v.Y && v.Y <= v.Z && v.Z <= v.W;
        static bool Positive(float x) => float.IsFinite(x) && x > 0;
        static bool Nonnegative(float x) => float.IsFinite(x) && x >= 0;
        static bool Finite(Color c) => float.IsFinite(c.R) && float.IsFinite(c.G) && float.IsFinite(c.B) && float.IsFinite(c.A);
        static bool InvalidId(string id) => string.IsNullOrWhiteSpace(id) || id.Contains('*') || id.Any(char.IsWhiteSpace);

        if (InvalidId(Id) || string.IsNullOrWhiteSpace(DisplayName) || CategoryId is not ("plant" or "animal"))
            error = "Expected a species ID, display name and plant or animal category.";
        else if (CustomMesh == null && string.IsNullOrWhiteSpace(ProceduralModelId))
            error = "Provide a procedural model ID or a custom mesh.";
        else if (!ValidRange(TemperatureRangeC) || !ValidRange(MoistureRange) || !ValidRange(WaterDepthRangeM)
                 || !ValidRange(SalinityRange) || !ValidRange(SlopeRangeDeg))
            error = "Niche ranges require finite a <= b <= c <= d.";
        else if (!Nonnegative(MinSedimentMeters) || !Positive(GrowthRate) || !Positive(DecayRate)
                 || !(VisibleThreshold >= 0.01f && VisibleThreshold <= 0.9f) || InstancesPerCell is < 1 or > 4)
            error = "Invalid sediment, growth, decay, visibility or instance count.";
        else if (RequiredFloraIds == null || RequiredFloraIds.Any(InvalidId) || !Nonnegative(DependencyRadiusMeters)
                 || !(MinFloraCoverage >= 0 && MinFloraCoverage <= 1) || MaxAgentCount < 0 || !Positive(CellsPerAgent))
            error = "Invalid flora dependency or carrying capacity.";
        else if (InvalidId(LocomotionId) || !FlightHeight.IsFinite() || FlightHeight.X < 0
                 || FlightHeight.Y < FlightHeight.X || !Nonnegative(SwimDraft) || !float.IsFinite(MinElevationMeters))
            error = "Invalid locomotion, elevation, flight height or swim draft.";
        else if (CompanionForms == null || !ValidRange(DisplayTemperatureC) || !(Stocking >= 0 && Stocking <= 1))
            error = "Invalid display temperature or stocking.";
        else if (!Positive(BaseScale) || !Nonnegative(SwayAmplitude) || !Finite(PrimaryColor)
                 || !Finite(SecondaryColor) || !Finite(AccentColor))
            error = "Invalid model scale, movement amplitude or palette.";
        return error.Length == 0;
    }
}
