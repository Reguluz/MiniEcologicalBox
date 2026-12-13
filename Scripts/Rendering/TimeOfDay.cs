using Godot;
using InModifiedYear.Core;
using InModifiedYear.Data;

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
    private static readonly StringName BodyPosition = "body_position";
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

    // Interpolate the short way around the hue wheel. RGB interpolation between
    // coral and blue would turn the sky grey twice a day.
    private static Vector3 Sky(Color a, Color b, float t, float zenithArc)
    {
        float arc = Mathf.AngleDifference(a.H * Mathf.Tau, b.H * Mathf.Tau) / Mathf.Tau;
        // The two ends of a gradient must travel together through violet.
        // Opposite paths around the wheel would put lime under a magenta sky.
        arc += Mathf.Round(zenithArc - arc);
        var c = Color.FromHsv(Mathf.PosMod(a.H + t * arc, 1), Mathf.Max(0.43f, Mathf.Lerp(a.S, b.S, t)),
            Mathf.Max(0.91f, Mathf.Lerp(a.V, b.V, t))).SrgbToLinear();
        return new(c.R, c.G, c.B);
    }

    private static Vector4 Linear(Color color, float weight)
    {
        var c = color.SrgbToLinear();
        return new(c.R, c.G, c.B, weight);
    }

    private void Apply(double hour)
    {
        Hour = Mathf.PosMod(hour, 24);
        var phases = Profile.Phases;
        int i = 0;
        while (i < phases.Length && phases[i].Hour <= Hour) i++;
        var a = phases[(i + phases.Length - 1) % phases.Length];
        var b = phases[i % phases.Length];
        float span = Mathf.PosMod(b.Hour - a.Hour, 24);
        float t = Mathf.SmoothStep(0, span, (float)Mathf.PosMod(Hour - a.Hour, 24));
        float Blend(float x, float y) => Mathf.Lerp(x, y, t);
        float elevation = Blend(a.Elevation, b.Elevation);
        float azimuth = Mathf.LerpAngle(Mathf.DegToRad(a.Azimuth), Mathf.DegToRad(b.Azimuth), t);
        float moon = Blend(a.Moonlight, b.Moonlight);
        Key.Rotation = new(-Mathf.DegToRad(elevation), azimuth, 0);
        Key.LightColor = a.KeyColor.Lerp(b.KeyColor, t);
        Key.LightEnergy = Blend(a.Energy, b.Energy);
        Key.LightAngularDistance = Blend(a.Softness, b.Softness);
        var env = World.Environment;
        env.AmbientLightColor = a.Skylight.Lerp(b.Skylight, t);
        env.AmbientLightEnergy = Blend(a.Fill, b.Fill);
        env.FogLightColor = a.Mist.Lerp(b.Mist, t);
        float arc = Mathf.AngleDifference(a.Zenith.H * Mathf.Tau, b.Zenith.H * Mathf.Tau) / Mathf.Tau;
        // Keep the decorative disc in the sky margin as the key climbs.
        Backdrop.SetShaderParameter(BodyPosition, new Vector2(0.758f + 0.03f * Mathf.Sin(azimuth),
            0.229f - 0.094f * Mathf.Sin(Mathf.DegToRad(elevation))));
        Backdrop.SetShaderParameter(Top, Sky(a.Zenith, b.Zenith, t, arc));
        Backdrop.SetShaderParameter(Bottom, Sky(a.Horizon, b.Horizon, t, arc));
        RenderingServer.GlobalShaderParameterSet(Bounce, Linear(a.Bounce.Lerp(b.Bounce, t), moon));
        float grazing = (1 - Mathf.SmoothStep(18, 50, elevation)) * (1 - moon);
        RenderingServer.GlobalShaderParameterSet(Rim, Linear(Key.LightColor, grazing));
        RenderingServer.GlobalShaderParameterSet(Mist, Linear(env.FogLightColor, moon));
    }
}
