using Godot;
using InModifiedYear.Simulation;

namespace InModifiedYear.Rendering;

// One precipitation draw and four terrain-following fog slices. Each quad owns a column on the board, a phase and a
// threshold. Climate changes vary visibility without re-seeding particles.
public partial class WeatherRenderer : Node3D
{
    internal event System.Action<Vector3, bool>? Flash;
    [Export] public SimulationPipeline? Pipeline { get; set; }
    [Export] public TimeOfDay? Lighting { get; set; }
    [Export] public DioramaRenderer? Board { get; set; }
    private readonly ShaderMaterial[] _materials = new ShaderMaterial[2];

    public override void _Ready()
    {
        Visible = false;
        if (Pipeline?.Config is not { } config) return;
        var random = new System.Random(259);
        float size = config.WorldSize;
        for (int i = 0; i < _materials.Length; i++)
        {
            bool mist = i == 1;
            var mesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseCustomData = true,
                Mesh = mist ? new PlaneMesh { Size = new(size, size), SubdivideWidth = 191, SubdivideDepth = 191 } : new QuadMesh(),
                InstanceCount = mist ? 4 : 61440,
                CustomAabb = new(new(-size / 2 - 3, -config.BaseThickness, -size / 2 - 3),
                    new(size + 6, config.BaseThickness + 85 * config.HeightScale + 8, size + 6))
            };
            if (mist)
            {
                for (int j = 0; j < mesh.InstanceCount; j++)
                {
                    mesh.SetInstanceTransform(j, Transform3D.Identity);
                    var axis = Vector2.FromAngle(0.39f + j * 2.3999632f);
                    mesh.SetInstanceCustomData(j, new Color(axis.X, axis.Y, 37.73f * j, -61.21f * j));
                }
            }
            else
            {
                var data = new float[mesh.InstanceCount * 16];
                for (int j = 0; j < data.Length; j += 16)
                {
                    data[j] = data[j + 5] = data[j + 10] = 1;
                    for (int k = 12; k < 16; k++) data[j + k] = random.NextSingle();
                }
                mesh.Buffer = data;
            }
            var shader = GD.Load<Shader>(mist ? "res://Shaders/Spatial/valley_mist.gdshader" : "res://Shaders/Spatial/weather.gdshader");
            var material = _materials[i] = new ShaderMaterial { Shader = shader, RenderPriority = mist ? 1 : 2 };
            material.SetShaderParameter("weather_tex", Pipeline.WeatherTexture);
            Pipeline.BindSurface(material);
            if (!mist)
            {
                material.SetShaderParameter("environment_tex", Pipeline.EnvTexture);
                material.SetShaderParameter("base_thickness", config.BaseThickness);
                material.SetShaderParameter("world_size", size);
            }
            AddChild(new MultiMeshInstance3D
            {
                Name = mist ? "Mist" : "Precipitation",
                Multimesh = mesh,
                MaterialOverride = material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
        CreateSky();
    }

    private readonly MeshInstance3D[] _clouds = new MeshInstance3D[9];
    private readonly Vector4[] _shadows = new Vector4[9];
    private readonly System.Random _random = new(927);
    private MeshInstance3D _bolt = null!;
    private ShaderMaterial _boltMaterial = null!;
    private double _fogX, _fogZ;
    private Vector2 _front, _targetFront, _strike;
    private Vector3 _charge;
    private float _frontCover;
    private float _targetCover, _targetSnow, _targetStorm, _cover, _snow, _storm;
    private float _delay, _age;
    private bool _groundStrike;

    private void CreateSky()
    {
        var density = CloudVolume.Bake();
        var box = new BoxMesh { Size = Vector3.One };
        var shader = GD.Load<Shader>("res://Shaders/Spatial/cloud_volume.gdshader");
        for (int i = 0; i < _clouds.Length; i++)
        {
            var material = new ShaderMaterial { Shader = shader, RenderPriority = 4 };
            material.SetShaderParameter("density_map", density);
            float phase = 2.3999632f * i;
            material.SetShaderParameter("billow", new Vector4(0.38f * Mathf.Cos(phase), 0.31f * Mathf.Sin(phase),
                0.16f * Mathf.Sin(phase * 1.414214f), 0.115f * Mathf.Cos(phase * 1.732051f)));
            AddChild(_clouds[i] = new MeshInstance3D
            {
                Name = $"Cumulus{i}",
                Mesh = box,
                MaterialOverride = material,
                Rotation = new(0, phase, 0),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
        _boltMaterial = new ShaderMaterial
        {
            Shader = GD.Load<Shader>("res://Shaders/Spatial/lightning.gdshader"),
            RenderPriority = 3
        };
        AddChild(_bolt = new MeshInstance3D
        {
            Name = "Lightning",
            Visible = false,
            MaterialOverride = _boltMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            ExtraCullMargin = 1
        });
        Pipeline!.SnapshotUpdated += SampleWeather;
        Pipeline.SimulationReset += ResetSky;
        ResetSky();
    }

    private void ResetSky()
    {
        _fogX = _fogZ = 0;
        _front = _targetFront = _strike = Vector2.Zero;
        _cover = _snow = _storm = _targetCover = _targetSnow = _targetStorm = 0;
        _frontCover = 0;
        _age = 10;
        _delay = 0.6f;
        _bolt.Hide();
        _bolt.Mesh = null;
        _groundStrike = false;
    }

    // Integrate rain cores instead of averaging away a narrow painted front.
    // The simulation has already partitioned precipitation by local freezing point.
    private void SampleWeather(long tick)
    {
        if (Pipeline?.LatestSnapshot is not { } s || Pipeline.Parameters is not { } p) return;
        float rain = 0, snow = 0, core = 0, snowCore = 0;
        Vector2 center = default;
        for (int i = 0; i < s.RainRate.Length; i++)
        {
            float r = s.RainRate[i] * 1000;
            float flurry = s.SnowRate[i] * 1000;
            float weight = Mathf.SmoothStep(2.0f, 4.2f, r);
            core += weight;
            center += new Vector2(i % s.Resolution, i / s.Resolution) * weight;
            snowCore += Mathf.SmoothStep(0.65f, 2.8f, flurry);
            rain += Mathf.Min(5, r);
            snow += Mathf.Min(5, flurry);
        }
        float area = s.RainRate.Length;
        float wind = Mathf.SmoothStep(1.35f, 2.36f, p.WindSpeed);
        _frontCover = Mathf.SmoothStep(0.003f, 0.032f, core / area);
        _targetStorm = _frontCover * wind;
        _targetSnow = Mathf.SmoothStep(0.025f, 0.55f, snow / area + 2 * snowCore / area);
        _targetCover = Mathf.Max(Mathf.SmoothStep(0.65f, 3.6f, (rain + snow) / area),
            Mathf.Max(Mathf.Min(_targetStorm, 3 * core / area), _targetSnow * (0.66f + 0.34f * wind)));
        if (core > 0)
        {
            // A centroid can lie over dry ground between separate rain bands.
            // Anchor the rain cloud in the nearest active core instead.
            center /= core;
            float best = float.PositiveInfinity;
            for (int i = 0; i < s.RainRate.Length; i++)
            {
                float mm = s.RainRate[i] * 1000;
                if (mm <= 2) continue;
                Vector2 cell = new(i % s.Resolution, i / s.Resolution);
                float score = center.DistanceSquaredTo(cell) + 16 * (1 - Mathf.SmoothStep(2, 4.2f, mm));
                if (score >= best) continue;
                best = score;
                _targetFront = ((cell + Vector2.One * 0.5f) / s.Resolution - Vector2.One * 0.5f) * Pipeline.Config!.WorldSize;
            }
        }
    }

    private float Lightning(float dt, Vector3 origin)
    {
        _age += dt;
        if (_storm < 0.55f || _targetStorm < 0.4f)
        {
            _delay = 0.65f;
            _age = 10;
            _bolt.Hide();
            return 0;
        }
        _delay -= dt;
        if (_delay <= 0)
        {
            _age = 0;
            _delay = 3.6f + 3.2f * _random.NextSingle();
            _groundStrike = !_groundStrike;
            _charge = origin;
            float size = Pipeline!.Config!.WorldSize;
            _strike = (_front + new Vector2(_random.NextSingle() - 0.5f, _random.NextSingle() - 0.5f) * 4)
                .Clamp(Vector2.One * (-0.48f * size), Vector2.One * (0.48f * size));
            if (_groundStrike && Pipeline.LatestSnapshot is { } s)
            {
                s.SampleWorld(_strike.X, _strike.Y, size, out float y, out _, out float water, out _, out _, out _, out _, out _);
                // Match the radial relief compression in field_sampling.gdshaderinc.
                float extent = SimulationPipeline.BasinMeters / Pipeline.DomainMeters;
                float factor = Mathf.Min(1, Mathf.Sqrt(extent * extent + 3 * (_strike / size).LengthSquared()));
                float relief = Pipeline.DisplayHeightScale * Mathf.Pow(factor, 0.56f);
                var ground = new Vector3(_strike.X, (y + water) * relief - 0.32f, _strike.Y);
                _bolt.Mesh = LightningBolt.Build(origin, ground, _random);
                Flash?.Invoke(ToGlobal(ground), true);
            }
            else Flash?.Invoke(ToGlobal(origin), false);
        }
        // The in-cloud leader precedes the return stroke and a weaker echo.
        float pulse = Mathf.SmoothStep(0, 0.07f, _age) * Mathf.Exp(-9 * Mathf.Max(0, _age - 0.12f))
            + 0.48f * Mathf.Exp(-Mathf.Abs(_age - 0.31f) * 27);
        _bolt.Visible = _groundStrike && _age >= 0.058f && pulse > 0.05f;
        if (_bolt.Visible) _boltMaterial.SetShaderParameter("pulse", pulse);
        return pulse * (_groundStrike ? 1.4f : 0.79f);
    }

    public override void _Process(double delta)
    {
        if (Pipeline?.Parameters is not { } p || Lighting == null || Board == null) return;
        Visible = Pipeline.IsInitialized;
        if (!Visible) return;
        float dt = (float)delta;
        float blend = 1 - Mathf.Exp(-dt * 1.12f);
        _cover = Mathf.Lerp(_cover, _targetCover, blend);
        _snow = Mathf.Lerp(_snow, _targetSnow, blend);
        _storm = Mathf.Lerp(_storm, _targetStorm, blend);
        Vector2 wind = p.GetNormalizedWindDirection() * p.WindSpeed;
        float size = Pipeline.Config!.WorldSize;
        _front = _front.Lerp(_targetFront, 1 - Mathf.Exp(-dt * 3));
        float blizzard = _snow * Mathf.SmoothStep(0.85f, 2.35f, p.WindSpeed);
        // Independent octave axes have no shared wrap distance.
        _fogX += wind.X * delta * 1.6;
        _fogZ += wind.Y * delta * 1.6;
        _materials[0].SetShaderParameter("wind", wind);
        _materials[1].SetShaderParameter("advection", new Vector2((float)_fogX, (float)_fogZ));
        foreach (var material in _materials) material.SetShaderParameter("blizzard", blizzard);

        var sun = Lighting.SunDirection.Y >= 0 ? Lighting.SunDirection : Lighting.MoonDirection;
        var camera = GetViewport().GetCamera3D();
        Vector3 eye = camera?.GlobalPosition ?? Vector3.Up * 64;
        float overhead = Mathf.SmoothStep(0.52f, 0.95f, camera?.GlobalBasis.Z.Y ?? 0);
        var origin = new Vector3(_front.X, 17, _front.Y);
        float flash = Lightning(dt, origin);
        for (int i = 0; i < _clouds.Length; i++)
        {
            // Eight staggered cumuli wrap outside the tray. A ninth cell builds
            // directly over the front, so the channel always starts inside it.
            var node = _clouds[i];
            float scale = 0.93f + 0.18f * Mathf.Sin(i * 17 + 1);
            // Faster, smaller banks overtake the heavy ones. Wrap each
            // independently in double precision while its edge is invisible.
            double speed = (0.46 / 1.6) / scale;
            var drift = new Vector2((float)(_fogX * speed % size), (float)(_fogZ * speed % size));
            Vector2 pos = new Vector2(i * 0.381966f + 0.18f, i * 0.236068f + 0.27f + 0.064f * Mathf.Sin(i * 3.87f)) * size + drift;
            pos = pos.PosMod(size) - Vector2.One * (size / 2);
            float fade = 1 - Mathf.SmoothStep(0.36f, 0.5f, Mathf.Max(Mathf.Abs(pos.X), Mathf.Abs(pos.Y)) / size);
            node.Position = i == 0 ? origin : new(pos.X, 15.4f + 3.4f * Mathf.Sin(i * 1.732051f), pos.Y);
            node.Scale = new Vector3(20 + 13 * _cover, 8 + 6 * _cover, 13 + 11 * _cover) * (i == 0 ? 1.0f : scale);
            // Keep fair-weather cumuli light. Rain clouds and their shadows
            // are driven by the actual footprint underneath each volume.
            float local = 0, localSnow = 0;
            if (Pipeline.LatestSnapshot is { } snapshot)
            {
                var uv = new Vector2(node.Position.X, node.Position.Z) / size + Vector2.One * 0.5f;
                int n = snapshot.Resolution;
                int cell = snapshot.GetCellIndex((int)(uv.X * n), (int)(uv.Y * n));
                local = Mathf.SmoothStep(0.65f, 3.6f, 1000 * snapshot.RainRate[cell]);
                localSnow = Mathf.SmoothStep(0.2f, 2.8f, 1000 * snapshot.SnowRate[cell]);
            }
            float cloud = Mathf.Max(local, localSnow);
            float opacity = i == 0 ? _frontCover * local : fade * (i > 5 ? cloud : 0.64f + 0.36f * cloud);
            Vector3 relative = eye - node.Position;
            float clear = Mathf.SmoothStep(18, 35, relative.Length());
            float nearSide = camera == null ? 0 : node.Position.Dot(camera.GlobalBasis.Z with { Y = 0 });
            clear *= 1 - 0.91f * Mathf.SmoothStep(3, 20, nearSide);
            clear *= 1 - overhead;
            node.Visible = opacity * clear > 0.004f;
            if (node.Visible)
            {
                var mat = (ShaderMaterial)node.MaterialOverride;
                mat.SetShaderParameter("weather", new Vector4(cloud, localSnow, flash, opacity * clear));
                mat.SetShaderParameter("source_dir", sun);
                mat.SetShaderParameter("charge", _charge);
            }
            Vector3 shadow = node.Position - sun * (node.Position.Y / Mathf.Max(0.48f, sun.Y));
            _shadows[i] = new(shadow.X, shadow.Z, 2.8f / (node.Scale.X * node.Scale.X), opacity);
        }
        Board.SetWeather(_shadows, new(_strike.X, _strike.Y, flash, _cover));
        Lighting.Backdrop.SetShaderParameter("weather", new Vector3(_cover, _snow, flash));
    }

    public override void _ExitTree()
    {
        if (Pipeline == null) return;
        Pipeline.SnapshotUpdated -= SampleWeather;
        Pipeline.SimulationReset -= ResetSky;
    }
}
