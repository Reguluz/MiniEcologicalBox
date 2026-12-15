using Godot;

namespace InModifiedYear.Audio;

internal sealed class AudioMix
{
    internal const string Path = "user://audio_settings.cfg";
    internal static readonly string[] Buses = ["Master", "Weather", "Water", "Biota", "Sfx"];
    private readonly ConfigFile _settings = new();
    private readonly float[] _levels = [.86f, .82f, .78f, .88f, .8f];
    private readonly bool[] _muted = new bool[Buses.Length];
    private readonly float[] _current = new float[Buses.Length];
    private float _saveIn;

    internal AudioMix()
    {
        if (FileAccess.FileExists(Path)) _settings.Load(Path);
        for (int i = 0; i < Buses.Length; ++i)
        {
            float value = _settings.GetValue(Buses[i], "level", _levels[i]).AsSingle();
            if (float.IsFinite(value)) _levels[i] = Mathf.Clamp(value, 0, 1);
            _muted[i] = _settings.GetValue(Buses[i], "mute", false).AsBool();
        }
        // A legacy mix had water under Weather. Preserve an intentional mute
        // (or reduced volume) on upgrade, then allow both controls to diverge.
        if (_settings.HasSection("Weather") && !_settings.HasSection("Water"))
            Set(2, _levels[1], _muted[1]);
        System.Array.Fill(_current, -1);
        Update(1);
    }

    internal float Level(int i) => _levels[i];
    internal bool Muted(int i) => _muted[i];

    internal void Set(int i, float value, bool muted)
    {
        _levels[i] = Mathf.Clamp(value, 0, 1);
        _muted[i] = muted;
        _saveIn = .22f;
    }

    internal void Update(float dt)
    {
        // Ramp in amplitude space, toggling hardware mute only at silence.
        for (int i = 0; i < Buses.Length; ++i)
        {
            float target = _muted[i] ? 0 : _levels[i] * _levels[i];
            if (_current[i] == target) continue;
            _current[i] = Mathf.MoveToward(_current[i], target, dt * 12);
            int bus = AudioServer.GetBusIndex(Buses[i]);
            AudioServer.SetBusVolumeDb(bus, Mathf.LinearToDb(Mathf.Max(.00001f, _current[i])));
            AudioServer.SetBusMute(bus, _current[i] == 0);
        }
        if (_saveIn > 0)
        {
            if (_saveIn <= dt) Flush();
            else _saveIn -= dt;
        }
    }

    internal void Flush()
    {
        if (_saveIn <= 0) return;
        // Always persist untouched buses too. Otherwise a first edit to
        // Weather alone would look like a legacy file on the next launch.
        for (int i = 0; i < Buses.Length; ++i)
        {
            _settings.SetValue(Buses[i], "level", _levels[i]);
            _settings.SetValue(Buses[i], "mute", _muted[i]);
        }
        if (_settings.Save(Path) != Error.Ok) GD.PushWarning("无法保存声音设置");
        _saveIn = 0;
    }
}
