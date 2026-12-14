using Godot;
using InModifiedYear.Core;
using InModifiedYear.Data;
using InModifiedYear.Simulation;

namespace InModifiedYear.Rendering;

// One lighting clock for the stage. It never writes to the simulation fields.
public partial class TimeOfDay : Node
{
    [Export] public TimeOfDayProfile Profile { get; set; } = null!;
    [Export] public SimulationClock Clock { get; set; } = null!;
    [Export] public DirectionalLight3D Key { get; set; } = null!;
    [Export] public WorldEnvironment World { get; set; } = null!;
    [Export] public ShaderMaterial Backdrop { get; set; } = null!;

    public double Hour { get; private set; }
    public bool Automatic { get; set; }
    public bool Initialized { get; private set; }
    private static readonly StringName Bounce = "tod_bounce";
    private static readonly StringName Rim = "tod_rim";
    private static readonly StringName Mist = "tod_mist";
    private SimulationPipeline? _pipeline;
    public float Latitude => _pipeline?.Climate.Degrees ?? 35;
    public float DaylightHours { get; private set; }
    public float SolarAltitude { get; private set; }
    public Vector3 SunDirection { get; private set; }
    // Ideal full moon at opposition. No ephemeris or season clock.
    public Vector3 MoonDirection => -SunDirection;
    private const float Declination = 11 * Mathf.Pi / 180;
    private static readonly StringName Sun = "sun_direction";
    private static readonly StringName Top = "zenith";
    private static readonly StringName Bottom = "horizon";

    public override void _Ready()
    {
        string error = "Missing clock, environment, backdrop, key light or profile.";
        if (Clock == null || World?.Environment == null || Backdrop == null || Key == null ||
            Profile == null || !Profile.Validate(out error))
        {
            GD.PushError(error);
            SetProcess(false);
            return;
        }
        Initialized = true;
        SetHour(Profile.StartHour);
        Automatic = Profile.AutoAdvance;
    }

    public override void _Process(double delta)
    {
        if (Automatic && !Clock.IsPaused)
            Apply(Hour + delta * Clock.SpeedMultiplier * 24 / Profile.DaySeconds);
    }

    public bool LockPhase(string id)
    {
        if (!Initialized) return false;
        foreach (var phase in Profile.Phases)
            if (phase.Id == id)
            {
                SetHour(phase.Hour);
                return true;
            }
        return false;
    }

    public void SetHour(double hour)
    {
        if (!Initialized || !double.IsFinite(hour)) return;
        Automatic = false;
        Apply(hour);
    }

    internal void BindLatitude(SimulationPipeline pipeline)
    {
        _pipeline = pipeline;
        pipeline.LatitudeChanged += RefreshOrbit;
    }

    private void RefreshOrbit()
    {
        if (Initialized) Apply(Hour);
    }

    public override void _ExitTree()
    {
        if (_pipeline != null) _pipeline.LatitudeChanged -= RefreshOrbit;
    }

    public static string FormatLatitude(float degrees) =>
        degrees == 0 ? "0°" : $"{Mathf.Abs(degrees):0.#}°{(degrees > 0 ? "N" : "S")}";

    // Local apparent solar time. World axes are east, up, south.
    private void UpdateOrbit()
    {
        float phi = Mathf.DegToRad(Latitude);
        float h = (float)(Hour - 12) * Mathf.Pi / 12;
        float meridian = Mathf.Cos(Declination) * Mathf.Cos(h);
        SunDirection = new Vector3(-Mathf.Cos(Declination) * Mathf.Sin(h),
            Mathf.Sin(phi) * Mathf.Sin(Declination) + Mathf.Cos(phi) * meridian,
            Mathf.Sin(phi) * meridian - Mathf.Cos(phi) * Mathf.Sin(Declination)).Normalized();
        SolarAltitude = Mathf.RadToDeg(Mathf.Asin(Mathf.Clamp(SunDirection.Y, -1, 1)));
        float sunset = Mathf.Acos(Mathf.Clamp(-Mathf.Tan(phi) * Mathf.Tan(Declination), -1, 1));
        DaylightHours = sunset * 24 / Mathf.Pi;
        Vector3 source = SunDirection.Y >= 0 ? SunDirection : MoonDirection;
        Key.Basis = Basis.LookingAt(-source, Mathf.Abs(source.Y) > 0.9999f ? Vector3.Forward : Vector3.Up);
    }

    // Sample both halves of the artist's day by solar altitude. Crossfade
    // east/west palettes near transit, even when a polar day never reaches noon blue.
    private (TimeOfDayPhase A, TimeOfDayPhase B, float T) Sample(float hour)
    {
        var phases = Profile.Phases;
        int i = 0;
        while (i < phases.Length && phases[i].Hour <= hour) i++;
        var a = phases[(i + phases.Length - 1) % phases.Length];
        var b = phases[i % phases.Length];
        return (a, b, Mathf.SmoothStep(0, Mathf.PosMod(b.Hour - a.Hour, 24), Mathf.PosMod(hour - a.Hour, 24)));
    }

    private static Vector4 Linear(Color color, float weight)
    {
        var c = color.SrgbToLinear();
        return new(c.R, c.G, c.B, weight);
    }

    private void Apply(double hour)
    {
        Hour = Mathf.PosMod(hour, 24);
        UpdateOrbit();
        float e = SolarAltitude;
        float dial = e < -12 ? Mathf.Remap(Mathf.Max(-36, e), -36, -12, 0, 4.5f)
            : e < 5 ? Mathf.Remap(e, -12, 5, 4.5f, 6)
            : e < 32 ? Mathf.Remap(e, 5, 32, 6, 8.5f)
            : Mathf.Remap(Mathf.Min(65, e), 32, 65, 8.5f, 12);
        var (a, b, t) = Sample(dial);
        var (c, d, u) = Sample(24 - dial);
        float west = Mathf.SmoothStep(-0.35f, 0.35f, -SunDirection.X);
        Color Tint(System.Func<TimeOfDayPhase, Color> get) =>
            get(a).Lerp(get(b), t).Lerp(get(c).Lerp(get(d), u), west);
        float Blend(System.Func<TimeOfDayPhase, float> get) =>
            Mathf.Lerp(Mathf.Lerp(get(a), get(b), t), Mathf.Lerp(get(c), get(d), u), west);
        float moon = Blend(p => p.Moonlight);
        Key.LightColor = Tint(p => p.KeyColor);
        // Fade the directional component to zero at the solar/lunar handover.
        Key.LightEnergy = Blend(p => p.Energy) * Mathf.SmoothStep(0, 5, Mathf.Abs(e));
        Key.LightAngularDistance = Blend(p => p.Softness);
        var env = World.Environment;
        env.AmbientLightColor = Tint(p => p.Skylight);
        env.AmbientLightEnergy = Blend(p => p.Fill);
        env.FogLightColor = Tint(p => p.Mist);
        Backdrop.SetShaderParameter(Sun, SunDirection);
        Backdrop.SetShaderParameter(Top, Linear(Tint(p => p.Zenith), 1));
        Backdrop.SetShaderParameter(Bottom, Linear(Tint(p => p.Horizon), 1));
        RenderingServer.GlobalShaderParameterSet(Bounce, Linear(Tint(p => p.Bounce), moon));
        float grazing = (1 - Mathf.SmoothStep(18, 50, Mathf.Abs(e))) * (1 - moon);
        RenderingServer.GlobalShaderParameterSet(Rim, Linear(Key.LightColor, grazing));
        RenderingServer.GlobalShaderParameterSet(Mist, Linear(env.FogLightColor, moon));
    }
}
