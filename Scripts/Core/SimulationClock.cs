using System;
using Godot;

namespace InModifiedYear.Core;

public partial class SimulationClock : Node
{
    public enum SpeedPreset { Paused = 0, Normal = 1, Fast = 2, Ultra = 4 }

    [Signal] public delegate void SimulationTickedEventHandler(long tickIndex, float fixedDt);
    [Signal] public delegate void SpeedChangedEventHandler(int speedPreset);

    [Export(PropertyHint.Range, "0.001,1,0.001,or_greater")]
    public float FixedTickInterval { get; set; } = 0.05f;
    [Export] public SpeedPreset InitialSpeed { get; set; } = SpeedPreset.Normal;

    public SpeedPreset CurrentSpeed { get; private set; }
    public float SpeedMultiplier => (float)CurrentSpeed;
    public double TotalSimTime { get; private set; }
    public long TotalTicks { get; private set; }
    public bool IsPaused => CurrentSpeed == SpeedPreset.Paused;
    public SpeedPreset PlaybackSpeed => IsPaused ? _resumeSpeed : CurrentSpeed;

    private const int MaxTicksPerFrame = 8;
    private SpeedPreset _resumeSpeed = SpeedPreset.Normal;
    private double _accumulator;

    public override void _Ready() => SetSpeed(InitialSpeed);

    public void Reset()
    {
        TotalTicks = 0;
        TotalSimTime = 0;
        _accumulator = 0;
    }

    public void SetSpeed(SpeedPreset speed)
    {
        if (speed == CurrentSpeed)
            return;

        CurrentSpeed = speed;
        if (!IsPaused)
            _resumeSpeed = speed;

        EmitSignal(SignalName.SpeedChanged, (int)speed);
    }

    public void TogglePause() => SetSpeed(IsPaused ? _resumeSpeed : SpeedPreset.Paused);

    public override void _Process(double delta)
    {
        float step = FixedTickInterval;
        if (IsPaused || !float.IsFinite(step) || step <= 0)
            return;

        _accumulator += delta * SpeedMultiplier;
        // Account for float rounding at tick boundaries. Keep only the fractional
        // remainder, so a stall cannot build up a backlog beyond the frame budget.
        double due = Math.Floor(_accumulator / step + 1e-6);
        _accumulator = Math.Max(0, _accumulator - due * step);
        int ticks = (int)Math.Min(due, MaxTicksPerFrame);
        for (int i = 0; i < ticks && !IsPaused; i++)
        {
            TotalSimTime += step;
            TotalTicks++;
            EmitSignal(SignalName.SimulationTicked, TotalTicks, step);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key)
            return;

        switch (key.Keycode)
        {
            case Key.Space: TogglePause(); break;
            case Key.Key1: SetSpeed(SpeedPreset.Normal); break;
            case Key.Key2: SetSpeed(SpeedPreset.Fast); break;
            case Key.Key3: SetSpeed(SpeedPreset.Ultra); break;
            default: return;
        }

        GetViewport().SetInputAsHandled();
    }
}
