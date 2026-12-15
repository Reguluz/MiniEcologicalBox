using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Rendering;
using InModifiedYear.Simulation;

namespace InModifiedYear.Audio;

public partial class Soundscape : Node3D
{
    private sealed class Cue(AudioStreamWav stream, string bus, float gain, float interval, string[] species)
    {
        internal readonly AudioStreamWav Stream = stream;
        internal readonly string Bus = bus;
        internal readonly float Gain = gain, Interval = interval;
        internal readonly string[] Species = species;
        internal float Wait;
        internal Voice? Bed;
    }

    private sealed class Voice(AudioStreamPlayer3D player, string id)
    {
        internal readonly AudioStreamPlayer3D Player = player;
        internal float Level, Target, Pitch = 1;
        internal Vector3 Point;
        internal readonly bool IsWater = id is "shore" or "brook" or "current";
        internal readonly bool Marine = id is "shore" or "current";
        internal readonly bool IsRain = id is "drizzle" or "rain";
        internal readonly bool Breaker = id == "shore";
        internal bool Retiring;
    }

    private readonly Dictionary<string, Cue> _cues = new();
    private readonly Dictionary<string, string> _tools = new();
    private readonly List<Voice> _beds = [], _shots = [];
    private readonly List<AudioStreamPlayer> _ui = [];
    private readonly PriorityQueue<(Vector3 Point, bool Ground), double> _echoes = new();
    private readonly Random _rng = new();
    private readonly AcousticField _field = new();
    private GameBootstrap _game = null!;
    private SimulationPipeline Pipe => _game.Pipeline!;
    private WeatherRenderer _weather = null!;
    private AudioListener3D _ear = null!;
    private Camera3D _camera = null!;
    private float _sampleIn, _scale, _presence;
    private double _elapsed;
    private bool _awaitingWindow;
    internal AudioMix Mix { get; private set; } = null!;

    public override void _Ready()
    {
        _game = GetParent<GameBootstrap>();
        _weather = _game.GetNode<WeatherRenderer>("WeatherRenderer");
        _ear = new AudioListener3D { Name = "Listener" };
        _camera = _game.CameraController!.GetNode<Camera3D>("Camera3D");
        _camera.AddChild(_ear);
        _ear.MakeCurrent();
        Mix = new AudioMix();
        const string path = "res://Resources/Audio/";
        using var registry = new ConfigFile();
        if (registry.Load(path + "foley.cfg") != Error.Ok)
            throw new InvalidOperationException("Missing Foley registry");
        foreach (string id in registry.GetSections())
        {
            var wave = GD.Load<AudioStreamWav>(path + id + ".wav");
            string forms = registry.GetValue(id, "species", "").AsString();
            var cue = new Cue(wave, registry.GetValue(id, "bus").AsString(),
                Mathf.DbToLinear(registry.GetValue(id, "gain_db").AsSingle()),
                registry.GetValue(id, "interval", 0).AsSingle(),
                forms.Length == 0 ? [] : Array.ConvertAll(forms.Split(','), s => "core:" + s));
            // Reject misrouted assets before Godot can fall back to Master.
            string expected = id switch
            {
                "wind" or "ridge" or "drizzle" or "rain" or "snow" or "blizzard" or "crack" or "rumble" => "Weather",
                "shore" or "brook" or "current" => "Water",
                "leaves" or "pine" or "palm" or "grass" or "insects" or "frog" or "bird" or "gull" or "eagle" or "otter" => "Biota",
                _ => "Sfx"
            };
            if (cue.Bus != expected || AudioServer.GetBusIndex(cue.Bus) < 0)
                throw new InvalidOperationException($"Invalid Foley bus {cue.Bus} for {id}");
            _cues.Add(id, cue);
            if (registry.HasSectionKey(id, "tool")) _tools.Add(registry.GetValue(id, "tool").AsString(), id);
            if (!registry.GetValue(id, "loop", false).AsBool()) continue;
            wave.LoopEnd = Mathf.RoundToInt((float)wave.GetLength() * wave.MixRate);
            wave.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
            cue.Bed = MakeVoice(id);
            cue.Bed.Player.Stream = wave;
            cue.Bed.Player.Bus = cue.Bus;
            _beds.Add(cue.Bed);
        }
        for (int i = 0; i < 12; i++) _shots.Add(MakeVoice("Shot" + i));
        for (int i = 0; i < 5; i++)
        {
            var player = new AudioStreamPlayer { Name = "Touch" + i };
            AddChild(player);
            _ui.Add(player);
        }
        _weather.Flash += OnFlash;
        _game.ToolController!.StrokeApplied += Stroke;
        Pipe.SimulationReset += Reset;
        Pipe.DomainChanged += InvalidateWindow;
        Pipe.SnapshotUpdated += OnSnapshot;
        Reset();
    }

    private Voice MakeVoice(string name)
    {
        var player = new AudioStreamPlayer3D
        {
            Name = name, UnitSize = 39, MaxDb = 0, VolumeDb = -90,
            PanningStrength = 1.65f, AttenuationFilterDb = -18, AttenuationFilterCutoffHz = 4700
        };
        var voice = new Voice(player, name);
        if (voice.Marine)
        {
            // A broad source, with less near-field gain and lateral swing
            // as the nearest beach cell changes under the orbit camera.
            player.UnitSize = voice.Breaker ? 34 : 28;
            player.PanningStrength = voice.Breaker ? 1.1f : .8f;
        }
        AddChild(player);
        return voice;
    }

    private void OnSnapshot(long tick)
    {
        _awaitingWindow = false;
        _sampleIn = 0;
    }

    private void InvalidateWindow(float previous)
    {
        _awaitingWindow = true;
        foreach (var bed in _beds)
            if (bed.IsWater) StopWater(bed);
    }

    private static void StopWater(Voice bed)
    {
        bed.Level = bed.Target = 0;
        bed.Player.Stop();
        bed.Player.VolumeDb = -90;
    }

    private void Reset()
    {
        InvalidateWindow(Pipe.DomainMeters);
        _echoes.Clear();
        foreach (var bed in _beds) bed.Target = 0;
        foreach (var shot in _shots) shot.Retiring = true;
        foreach (var cue in _cues.Values)
            cue.Wait = cue.Bus == "Biota" ? .5f + cue.Interval * _rng.NextSingle() * .45f : 0;
        _sampleIn = 0;
    }

    private void OnFlash(Vector3 point, bool ground)
    {
        double meters = point.DistanceTo(_ear.GlobalPosition) * Pipe.DomainMeters / Pipe.Config!.WorldSize;
        // Return stroke follows the leader by 58 ms. At macro scale, a
        // later but closer flash may reach the listener first.
        _echoes.Enqueue((point, ground), _elapsed + meters / 343 + (ground ? .058 : 0));
    }

    private void Stroke(string tool, bool reverse, Vector2 start, Vector2 uv, float dt)
    {
        if (!_tools.TryGetValue(tool, out string? id) || Pipe.LatestSnapshot is not { } s) return;
        var cue = _cues[id];
        if (cue.Wait > 0) return;
        Play(id, AcousticField.Position(Pipe, s, uv), 1, reverse ? .89f : 1);
        cue.Wait = cue.Interval;
    }

    internal void Touch(string id = "tap")
    {
        var p = _ui.Find(v => !v.Playing);
        if (p == null) return;
        var cue = _cues[id];
        p.Bus = cue.Bus;
        p.Stream = cue.Stream;
        p.VolumeDb = Mathf.LinearToDb(cue.Gain);
        p.PitchScale = id == "tap" ? .94f + .12f * _rng.NextSingle() : 1;
        p.Play();
    }

    private void Play(string id, Vector3 point, float level, float pitch = 1)
    {
        var shot = _shots.Find(v => !v.Player.Playing);
        if (shot == null || !point.IsFinite()) return;
        var cue = _cues[id];
        var p = shot.Player;
        shot.Retiring = false;
        shot.Level = shot.Target = level * cue.Gain;
        p.GlobalPosition = point;
        p.Bus = cue.Bus;
        p.Stream = cue.Stream;
        SetSpatialLevel(p, shot.Level);
        p.PitchScale = pitch * (.928f + .144f * _rng.NextSingle());
        p.Play();
    }

    private void Bed(string id, int cell, float level, float pitch = 1)
    {
        if (cell < 0 || !float.IsFinite(level) || level < .003f) return;
        var cue = _cues[id];
        var bed = cue.Bed!;
        bed.Target = Mathf.Min(level, 1) * cue.Gain;
        bed.Point = _field.Point(cell);
        bed.Pitch = pitch;
    }

    private void Call(string id, int cell, float level)
    {
        var cue = _cues[id];
        if (cell < 0 || cue.Wait > 0 || level < .09f || _game.SimClock!.IsPaused) return;
        Play(id, _field.Point(cell), Mathf.Min(level, 1));
        cue.Wait = cue.Interval * (.75f + .85f * _rng.NextSingle()) / Mathf.Max(.5f, level);
    }

    private void Sample(SimulationSnapshot s)
    {
        foreach (var bed in _beds) bed.Target = 0;
        var f = _field;
        f.Scan(_game, s);
        float speed = Pipe.Parameters!.WindSpeed;
        float wind = Mathf.SmoothStep(0, 2.5f, speed);
        // The weather presets top out at 2.5 m/s. Reserve a little
        // headroom for player-driven gusts beyond the preset range.
        float gust = .73f * Mathf.SmoothStep(1.85f, 2.65f, speed) + .27f * Mathf.SmoothStep(2.5f, 4.5f, speed);
        float day = Mathf.SmoothStep(-6, 8, _game.Lighting.SolarAltitude);
        float calm = 1 - Mathf.SmoothStep(1.25f, 3.2f, Mathf.Max(f.Rain, f.Snow));
        Bed("wind", f.Breeze, .054f * wind + .83f * gust, .94f + .14f * gust);
        Bed("ridge", f.Ridge, gust * Mathf.SmoothStep(3, 32, s.MaxElevation), .94f + .17f * gust);
        Bed("drizzle", f.RainCell, f.RainPresence * Mathf.SmoothStep(.025f, .8f, f.Rain)
            * (1 - .65f * Mathf.SmoothStep(1, 3, f.Rain)));
        Bed("rain", f.RainCell, f.RainPresence * Mathf.SmoothStep(.64f, 3.6f, f.Rain), .94f + .13f * wind);
        Bed("snow", f.SnowCell, Mathf.SmoothStep(.03f, .9f, f.Snow));
        Bed("blizzard", f.SnowCell, Mathf.SmoothStep(.4f, 2, f.Snow) * gust, .88f + .24f * wind);
        if (!_awaitingWindow)
        {
            float surf = (.50f + .36f * wind + .14f * gust) * (.68f + .32f * f.Exposure);
            Bed("shore", f.Shore, surf);
            Bed("brook", f.Brook, f.Flow);
            Bed("current", f.Current, f.CurrentLevel * (1 - .30f * surf));
        }
        foreach (var (id, cue) in _cues)
        {
            if (cue.Species.Length == 0) continue;
            if (cue.Bed != null)
            {
                var (cell, cover) = f.Foliage(cue.Species, id);
                Bed(id, cell, cover * (.09f + .45f * wind + .46f * gust) * calm, .91f + .2f * wind);
            }
            else
            {
                var (cell, density) = f.Animals(cue.Species);
                Call(id, cell, density * day * calm);
            }
        }
        Call("bird", f.Forest, f.Canopy * day * calm);
        Bed("insects", f.Meadow, f.Activity * (1 - day) * calm);
        Call("frog", f.Marsh, f.Activity * (1 - day) * calm);
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        Mix.Update(dt);
        _elapsed += delta;
        _ear.Position = Vector3.Up * _camera.VOffset;
        float speed = _game.SimClock!.SpeedMultiplier;
        float blend = 1 - Mathf.Exp(-4 * dt);
        _scale = Mathf.Lerp(_scale, Mathf.Log(Pipe.DomainMeters / SimulationPipeline.BasinMeters) / Mathf.Log(16), blend);
        _presence = Mathf.Lerp(_presence, speed == 0 ? .19f : 1, blend);
        foreach (var cue in _cues.Values) cue.Wait -= dt;
        if ((_sampleIn -= dt) <= 0 && Pipe.LatestSnapshot is { } s)
        {
            Sample(s);
            _sampleIn = .23f;
        }
        while (_echoes.TryPeek(out var e, out double due) && due <= _elapsed)
        {
            _echoes.Dequeue();
            Play(e.Ground ? "crack" : "rumble", e.Point, 1);
        }
        foreach (var bed in _beds)
        {
            var p = bed.Player;
            if (bed.Target == 0 && bed.IsWater)
            {
                if (bed.Level != 0 || p.Playing) StopWater(bed);
                continue;
            }
            if (!p.Playing)
            {
                if (bed.Target <= 0) continue;
                p.GlobalPosition = bed.Point;
                p.MaxDb = p.VolumeDb = -90;
                p.Play(bed.Breaker ? (float)(_game.SurfTime % p.Stream.GetLength())
                               : _rng.NextSingle() * (float)p.Stream.GetLength());
            }
            if (bed.Target > 0) p.GlobalPosition = p.GlobalPosition.Lerp(bed.Point, blend);
            p.PitchScale = bed.Breaker ? 1 : Mathf.Lerp(p.PitchScale, bed.Pitch * (.985f + .015f * speed), blend);
            // Release the previous board's rain quickly without cutting a waveform.
            Fade(bed, bed.IsRain && bed.Target == 0 ? 1 - Mathf.Exp(-18 * dt) : blend);
        }
        foreach (var shot in _shots)
            if (shot.Player.Playing) Fade(shot, 1 - Mathf.Exp(-18 * dt));
    }

    private void Fade(Voice voice, float blend)
    {
        var p = voice.Player;
        float target = voice.Retiring ? 0 : voice.Target;
        if (p.Bus != "Sfx") target *= _presence * (1 - .46f * _scale);
        voice.Level = Mathf.Lerp(voice.Level, target, blend);
        if (target == 0 && voice.Level < .0001f)
        {
            p.Stop();
            voice.Level = 0;
            return;
        }
        float far = Mathf.SmoothStep(18, 115, p.GlobalPosition.DistanceTo(_ear.GlobalPosition));
        float distance = Mathf.Max(far, _scale);
        p.AttenuationFilterCutoffHz = voice.Marine
            ? Mathf.Lerp(voice.Breaker ? 4700 : 2200, voice.Breaker ? 1550 : 850, distance)
            : Mathf.Lerp(7800, 1900, distance);
        SetSpatialLevel(p, voice.Level);
    }

    private static void SetSpatialLevel(AudioStreamPlayer3D player, float level)
    {
        // Cap inverse-distance gain at the former closest orbit. Quiet beds
        // retain their envelope even if the listener passes through a source.
        player.VolumeDb = Mathf.LinearToDb(Mathf.Max(.00003f, level));
        player.MaxDb = Mathf.Min(0, player.VolumeDb + Mathf.LinearToDb(player.UnitSize / 18f));
    }

    public override void _ExitTree()
    {
        Mix.Flush();
        _weather.Flash -= OnFlash;
        _game.ToolController!.StrokeApplied -= Stroke;
        Pipe.SimulationReset -= Reset;
        Pipe.DomainChanged -= InvalidateWindow;
        Pipe.SnapshotUpdated -= OnSnapshot;
        _ear.QueueFree();
    }
}
