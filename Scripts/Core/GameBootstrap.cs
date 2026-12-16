using System.Linq;
using Godot;
using InModifiedYear.Audio;
using InModifiedYear.Ecology;
using InModifiedYear.Goals;
using InModifiedYear.UI;
using InModifiedYear.Camera;
using InModifiedYear.Data;
using InModifiedYear.Modding;
using InModifiedYear.Rendering;
using InModifiedYear.Simulation;
using InModifiedYear.Tools;

namespace InModifiedYear.Core;

public partial class GameBootstrap : Node3D
{
    [Export] public DioramaConfig? ActiveConfig { get; set; }
    [Export] public SimulationClock? SimClock { get; set; }
    [Export] public SimulationPipeline? Pipeline { get; set; }
    [Export] public EcologySimulationSystem? Ecology { get; set; }
    [Export] public DioramaCameraController? CameraController { get; set; }
    [Export] public Label? StatusLabel { get; set; }
    [Export] public Control? DebugPanel { get; set; }
    [Export] public TextureRect? GeoPreview { get; set; }
    [Export] public TextureRect? WaterPreview { get; set; }
    [Export] public DioramaRenderer? Renderer { get; set; }
    [Export] public DioramaToolController? ToolController { get; set; }
    [Export] public HBoxContainer? ToolDock { get; set; }

    public ModRegistry<ClimateDefinition> Climates { get; } = new();
    public ModRegistry<ScenarioDefinition> Scenarios { get; } = new();
    public ScenarioDefinition? Scenario { get; private set; }
    private ScenarioDefinition? _randomTemplate;
    private CozyScenarioHud? _hud;
    private int _sandboxSeed;
    private SimulationClock.SpeedPreset _sandboxSpeed = SimulationClock.SpeedPreset.Normal;
    public GoalEvaluator Goals { get; private set; } = null!;
    public LatitudeCompass Compass { get; private set; } = null!;
    public TimeOfDay Lighting { get; private set; } = null!;
    internal Soundscape Audio { get; private set; } = null!;
    public ModRegistry<DioramaConfig> Configs { get; } = new();
    public ModRegistry<SimulationParameters> SimulationConfigs { get; } = new();

    private static readonly string[] WindDirections = ["东", "东南", "南", "西南", "西", "西北", "北", "东北"];
    internal static string Bearing(Vector2 direction) =>
        WindDirections[(Mathf.RoundToInt(direction.Angle() * 4 / Mathf.Pi) + 8) % 8];

    private string _gpuStats = "GPU 初始化中";
    private string _weather = "";
    internal string Sky { get; private set; } = "";
    internal string Conditions => _weather;
    internal string LifeSummary => _lifeSummary;
    private Label? _weatherDetails;
    private string _lifeSummary = "";
    private string _lifeDetails = "";
    private double _resetFeedback;
    private Camera3D? _lens;
    private CameraAttributesPractical? _focus;
    internal float FocusDistance { get; private set; }
    internal float FocusWidth { get; set; }
    private float _focusWidth;
    private double _seconds;
    // Five four-second breakers in shore.wav, independent of simulation speed.
    internal const double SurfPeriod = 4;
    internal double SurfTime => _seconds;

    // Fold each oscillator separately before conversion to GPU floats. A single
    // modulo on seconds would reset waves with incommensurate frequencies.
    private void Animate(double delta)
    {
        _seconds += delta;
        float Angle(double rate) => (float)((_seconds * rate) % System.Math.Tau);
        float Cycle(double rate) => (float)((_seconds * rate) % 1);
        RenderingServer.GlobalShaderParameterSet("swell_phase", new Vector4(Angle(.92), Angle(1.16), Angle(System.Math.Tau / SurfPeriod), Angle(.53)));
        RenderingServer.GlobalShaderParameterSet("wave_phase", new Vector4(Angle(1.81), Angle(2.13), Angle(3.8), Angle(4.9)));
        RenderingServer.GlobalShaderParameterSet("shore_phase", new Vector4(Angle(.29), Angle(.32), Angle(.44), Cycle(.34)));
        RenderingServer.GlobalShaderParameterSet("air_phase", new Vector4(Angle(1.7), Angle(1.75), Angle(1.225), Cycle(.01)));
        RenderingServer.GlobalShaderParameterSet("light_phase", new Vector4(Angle(.65), Angle(.72), Angle(.09), Angle(.22)));
        RenderingServer.GlobalShaderParameterSet("guide_phase", new Vector4(Angle(3.6), Cycle(1.3), Cycle(.58), 0));
    }

    private void TrackFocus(double delta)
    {
        if (_lens == null || _focus == null || CameraController == null ||
            Pipeline is not { Config: { } config } pipe) return;
        var center = _lens.GetViewport().GetVisibleRect().GetCenter();
        // The overview lens is vertically shifted. Use the actual optical ray
        // and the same water/bed and relief reconstruction as the brush.
        float target = _lens.GlobalPosition.DistanceTo(CameraController.GlobalPosition);
        if (pipe.LatestSnapshot is { } snapshot &&
            DioramaRayPicker.TryPick(_lens, center, config, snapshot, true, out var hit, out _,
                pipe.DisplayHeightScale, pipe.DomainMeters))
            target = _lens.ProjectRayOrigin(center).DistanceTo(hit);
        target = Mathf.Max(2 * _lens.Near, target);
        float macro = 1 - Mathf.SmoothStep(4, 18, target);
        float smooth = FocusDistance == 0 ? target :
            Mathf.Lerp(FocusDistance, target, 1 - Mathf.Exp(-(10 + 10 * macro) * (float)delta));
        // Keep the centre inside the sharp band even during a fast approach to a ridge.
        float tolerance = Mathf.Max(0.2f, target * 0.1f);
        FocusDistance = Mathf.Clamp(smooth, target - tolerance, target + tolerance);
        float edit = ToolController?.ActiveTool != null ? 1 : 0;
        float band = Mathf.Max(Mathf.Lerp(2.4f, 0.55f, macro), FocusDistance * Mathf.Lerp(0.115f, 0.32f, edit));
        // Keep fine control at the miniature end. At full width the entire
        // frustum is sharp, even with the focus point on the nearest wave.
        _focusWidth = Mathf.Lerp(_focusWidth, FocusWidth, 1 - Mathf.Exp(-14 * (float)delta));
        float width = _focusWidth;
        float near = Mathf.Max(_lens.Near, FocusDistance - band);
        float far = FocusDistance + band;
        _focus.DofBlurNearDistance = _lens.Near + (near - _lens.Near) * (1 - Mathf.SmoothStep(0, 1, width));
        _focus.DofBlurFarDistance = far * Mathf.Pow(Mathf.Max(1, _lens.Far / far), width * width);
        _focus.DofBlurNearTransition = Mathf.Max(Mathf.Lerp(3, 0.85f, macro), FocusDistance * 0.29f);
        _focus.DofBlurFarTransition = Mathf.Max(Mathf.Lerp(4, 1.2f, macro), FocusDistance * 0.32f);
        float strength = Mathf.Lerp(0.032f, 0.009f, edit) * (1 - 0.45f * macro);
        _focus.DofBlurAmount = Mathf.Lerp(_focus.DofBlurAmount, strength * (1 - Mathf.SmoothStep(0.64f, 1, width)),
            1 - Mathf.Exp(-12 * (float)delta));
    }

    public override void _EnterTree()
    {
        // Wind and precipitation edits belong to this board, not the cached resource.
        if (Pipeline?.Parameters is { } parameters)
            Pipeline.Parameters = (SimulationParameters)parameters.Duplicate();

        const string climateFolder = "res://Resources/Climates/";
        foreach (var file in ResourceLoader.ListDirectory(climateFolder).Order(System.StringComparer.Ordinal))
        {
            if (!file.EndsWith(".tres")) continue;
            var climate = GD.Load<ClimateDefinition>(climateFolder + file);
            if (climate != null && !Climates.Register(climate, out string error))
                GD.PushWarning($"Skipping {file}: {error}");
        }
        const string folder = "res://Resources/Scenarios/";
        foreach (var file in ResourceLoader.ListDirectory(folder).Order(System.StringComparer.Ordinal))
        {
            if (!file.EndsWith(".tres")) continue;
            var scenario = GD.Load<ScenarioDefinition>(folder + file);
            // Random generation shares the sandbox's controls and entry point.
            if (scenario?.Id == ScenarioDefinition.LegacyRandomId)
            {
                _randomTemplate = scenario;
                continue;
            }
            if (scenario != null && scenario.TargetClimateId.Length > 0 && !Climates.TryGet(scenario.TargetClimateId, out _))
            {
                GD.PushWarning($"Skipping {file}: unknown climate {scenario.TargetClimateId}");
                continue;
            }
            if (scenario != null && !Scenarios.Register(scenario, out string error))
                GD.PushWarning($"Skipping {file}: {error}");
        }
        Lighting = GetNode<TimeOfDay>("TimeOfDay");
        Lighting.BindLatitude(Pipeline!);
        Scenario = StartingBoard();
        ApplyClimate();
    }

    // Remember where to play, never claim that an edited board was saved.
    private const string JourneyPath = "user://journey.cfg";
    private ScenarioDefinition? StartingBoard()
    {
        using var file = new ConfigFile();
        if (file.Load(JourneyPath) == Error.Ok &&
            file.GetValue("journey", "board", "").AsString() is { Length: > 0 } id &&
            Scenarios.TryGet(id, out var board) && (board.IsTeaching || board.IsCreative))
            return board;
        return Scenarios.All.OfType<TeachingScenario>().FirstOrDefault()
            ?? Scenarios.GetOrDefault(ScenarioDefinition.SandboxId) ?? Scenarios.All.FirstOrDefault();
    }

    private static void RememberBoard(string id)
    {
        using var file = new ConfigFile();
        file.SetValue("journey", "board", id);
        if (file.Save(JourneyPath) != Error.Ok) GD.PushWarning("Could not remember the last board.");
    }

    public bool TrySetLatitude(float degrees) =>
        Scenario?.IsCreative == true && Pipeline?.TrySetLatitude(degrees) == true;

    private void ApplyClimate()
    {
        if (Scenario == null || Pipeline?.Parameters is not { } p) return;
        Pipeline.TerrainPresetCode = Scenario.TerrainPresetCode;
        Pipeline.BeginClimate(Scenario);
        p.BasePrecipitation = Scenario.BasePrecipitation;
        p.WindDirection = Scenario.WindDirection.Normalized();
        p.WindSpeed = Scenario.WindSpeed;
        p.SeaSalinity = Scenario.SeaSalinity;
        p.BoundaryPolicyId = Scenario.DefaultBoundaryPolicyId;
    }

    // Keep the registered resource immutable. Climate and GPU topography
    // are regenerated from the same seed, independent of simulation time.
    private static ScenarioDefinition Roll(ScenarioDefinition template, ScenarioDefinition random, int seed)
    {
        var rng = new System.Random(seed);
        float Range(float low, float high) => Mathf.Lerp(low, high, rng.NextSingle());
        var scenario = (ScenarioDefinition)template.Duplicate();
        scenario.TerrainPresetCode = random.TerrainPresetCode;
        scenario.DefaultContainerStyleId = random.DefaultContainerStyleId;
        scenario.DefaultBoundaryPolicyId = random.DefaultBoundaryPolicyId;
        scenario.LatitudeDegrees = rng.Next(-80, 81);
        scenario.CurrentDirection = Vector2.FromAngle(Range(0, Mathf.Tau));
        scenario.CurrentStrength = Range(0.35f, 1) * (rng.Next(2) == 0 ? -1 : 1);
        scenario.WindDirection = Vector2.FromAngle(Range(0, Mathf.Tau));
        scenario.WindSpeed = Range(0.15f, 2.4f);
        scenario.BasePrecipitation = 0.00006f + 0.0018f * Mathf.Pow(rng.NextSingle(), 2);
        scenario.SeaSalinity = Range(0.24f, 1);
        return scenario;
    }

    public bool SwitchScenario(string id, int seed = 0) => SelectScenario(id, seed, false);

    internal void RestoreSandbox() => SelectScenario(ScenarioDefinition.SandboxId, 0, true);

    internal void RandomizeSandbox() => SwitchScenario(ScenarioDefinition.LegacyRandomId);

    internal void ReturnToSandbox()
    {
        if (Scenario?.IsCreative == true) return;
        if (SwitchScenario(ScenarioDefinition.SandboxId, _sandboxSeed))
            SimClock?.SetSpeed(_sandboxSpeed);
    }

    private bool SelectScenario(string id, int seed, bool restoreScale)
    {
        bool legacy = id == ScenarioDefinition.LegacyRandomId;
        if (legacy) id = ScenarioDefinition.SandboxId;
        if (Pipeline == null || !Scenarios.TryGet(id, out var scenario)) return false;
        if (id == ScenarioDefinition.SandboxId && (legacy || seed > 0))
        {
            if (_randomTemplate == null) return false;
            if (seed <= 0)
            {
                do seed = System.Random.Shared.Next(1, 1000000000);
                while (seed == Pipeline.TerrainSeed);
            }
            scenario = Roll(scenario, _randomTemplate, seed);
        }
        else seed = 0;
        if (Renderer?.ContainerStyles.GetOrDefault(scenario.DefaultContainerStyleId) == null) return false;
        if (Scenario?.IsCreative == true && !scenario.IsCreative)
        {
            _sandboxSeed = Pipeline.TerrainSeed;
            _sandboxSpeed = SimClock!.CurrentSpeed;
        }
        if (scenario.IsCreative && Scenario?.IsTeaching == true) CameraController?.ResetView();
        if ((scenario.IsCreative || scenario.IsTeaching) && Scenario?.Id != scenario.Id)
            RememberBoard(scenario.Id);
        ToolController?.SelectTool(null);
        Pipeline.TerrainSeed = seed;
        Scenario = scenario;
        if (restoreScale) Pipeline.RememberEcoboxScale(SimulationPipeline.BasinMeters);
        // SimulationReset synchronously clears ecology, then applies this
        // scenario in OnSimulationReset before the pipeline queues GPU init.
        Pipeline.ResetSimulation();
        return true;
    }

    public override void _Ready()
    {
        ActiveConfig ??= GD.Load<DioramaConfig>("res://Resources/Configs/DefaultDioramaConfig.tres")
            ?? new DioramaConfig { Id = "core:default_diorama", HeightScale = 0.25f };
        if (!Configs.Register(ActiveConfig, out string error))
        {
            GD.PushWarning($"Invalid diorama config: {error}");
            ActiveConfig = new DioramaConfig { Id = "core:default_diorama", HeightScale = 0.25f };
            Configs.Register(ActiveConfig, out _);
        }

        if (CameraController != null)
        {
            CameraController.Config = ActiveConfig;
            CameraController.Pipeline = Pipeline;
        }

        if (Pipeline != null)
        {
            if (Pipeline.Parameters != null && !SimulationConfigs.Register(Pipeline.Parameters, out error))
                GD.PushWarning($"Invalid simulation parameters: {error}");
            Pipeline.SnapshotUpdated += OnSnapshotUpdated;
            if (Renderer != null && ToolDock != null)
                ToolController?.Initialize(Pipeline, Renderer, ToolDock);
            Pipeline.SimulationReset += OnSimulationReset;
        }

        _weatherDetails = DebugPanel?.GetNodeOrNull<Label>("Readout/Grid/Weather");
        _lens = CameraController?.GetNodeOrNull<Camera3D>("Camera3D");
        _focus = _lens?.Attributes as CameraAttributesPractical;
        ProcessPriority = 1; // Update the HUD after the clock and camera.
        if (Ecology != null)
        {
            Compass = new LatitudeCompass { Name = "LatitudeCompass" };
            AddChild(Compass);
            Compass.Initialize(Lighting, ActiveConfig);
            Goals = GetNode<GoalEvaluator>("GoalEvaluator");
            Goals.Initialize(Ecology, Climates);
            if (Scenario != null)
            {
                BeginScenario(Scenario);
                if (Renderer?.ContainerStyle?.Id != Scenario.DefaultContainerStyleId)
                    Renderer?.ApplyContainerStyle(Scenario.DefaultContainerStyleId);
            }
            Audio = new Soundscape { Name = "Soundscape" };
            AddChild(Audio);
            if (Scenario != null)
            {
                _hud = GetNode<CozyScenarioHud>("CozyHud/ScenarioHud");
                _hud.Initialize(this);
            }
            if (ToolDock?.GetParent() is Control dock)
                foreach (Button button in dock.FindChildren("*", "Button", true, false))
                    button.Pressed += () => Audio.Touch();
            Ecology.EcologyUpdated += UpdateSpecies;
            UpdateSpecies();
        }
        UpdateHud();
    }

    public override void _Process(double delta)
    {
        if (_resetFeedback > 0) _resetFeedback -= delta;
        Animate(delta);
        TrackFocus(delta);
        UpdateHud();
    }

    public override void _ExitTree()
    {
        if (Ecology != null) Ecology.EcologyUpdated -= UpdateSpecies;
        if (Pipeline == null) return;
        Pipeline.SnapshotUpdated -= OnSnapshotUpdated;
        Pipeline.SimulationReset -= OnSimulationReset;
    }

    private void BeginScenario(ScenarioDefinition scenario)
    {
        Goals.Begin(scenario);
        // The stage marker follows the selected action. Only legacy objectives
        // have a persistent list of recommended tools across the whole board.
        ToolController?.Recommend(scenario.HasGoals ? scenario.RecommendedToolIds : []);
    }

    private void OnSimulationReset()
    {
        SimClock?.Reset();
        ApplyClimate();
        if (Scenario != null)
        {
            if (Renderer?.ContainerStyle?.Id != Scenario.DefaultContainerStyleId)
                Renderer?.ApplyContainerStyle(Scenario.DefaultContainerStyleId);
            BeginScenario(Scenario);
        }
        UpdateSpecies();
        _gpuStats = "GPU 重置中";
        _weather = Sky = "";
        if (_weatherDetails != null) _weatherDetails.Text = "";
        _resetFeedback = 1.5;
        UpdateHud();
    }

    public override void _Input(InputEvent @event)
    {
        if (_hud?.BlockingWorldInput == true) return;
        // Stop-filtered HUD controls must not interrupt an orbit or pan crossing them.
        if (@event is InputEventMouseMotion motion &&
            (motion.ButtonMask & (MouseButtonMask.Right | MouseButtonMask.Middle)) != 0 &&
            GetViewport().GuiGetHoveredControl() != null)
            CameraController?._UnhandledInput(motion);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (DebugPanel != null && @event is InputEventKey { Keycode: Key.F2, Pressed: true, Echo: false })
        {
            DebugPanel.Visible = !DebugPanel.Visible;
            GetViewport().SetInputAsHandled();
        }
    }

    private void OnSnapshotUpdated(long tickIndex)
    {
        if (Pipeline?.LatestSnapshot is not { } snapshot) return;
        // Bind only after the persistent display textures have received their initial RIDs.
        if (GeoPreview is { Texture: null }) GeoPreview.Texture = Pipeline.GeoTexture;
        if (WaterPreview is { Texture: null }) WaterPreview.Texture = Pipeline.WaterTexture;
        UpdateWeather(snapshot, Pipeline.Parameters!);
        _gpuStats =
            $"GPU 就绪    ·    快照 {tickIndex}\n" +
            $"海拔 {snapshot.MinElevation:F1} ~ {snapshot.MaxElevation:F1} m    ·    均温 {snapshot.MeanTemperatureC:F1} °C\n" +
            $"湿润 {snapshot.WetCellCount} 格    ·    积雪 {snapshot.SnowCellCount} 格";
        UpdateHud();
    }

    private void UpdateWeather(SimulationSnapshot snapshot, SimulationParameters parameters)
    {
        float rain = snapshot.RainRate.Average() * 1000;
        float snow = snapshot.SnowRate.Average() * 1000;
        float moisture = snapshot.SoilMoisture.Average();
        var state = new Vector3(snapshot.MeanTemperatureC, rain + snow, moisture);
        // Keep an equivalent weight for a thermal band, a rain regime and
        // a moisture band. Clip extreme storm rates for climate matching only.
        state.Y = Mathf.Min(state.Y, 2.4f);
        var scale = new Vector3(6, 0.85f, 0.32f);
        string zone = parameters.ClimateProfiles.Count == 0 ? "未分类" :
            parameters.ClimateProfiles.MinBy(p => ((state - p.Value) / scale).LengthSquared()).Key;
        int showers = snapshot.RainRate.Count(r => r >= 0.0012f);
        int flurries = snapshot.SnowRate.Count(r => r > 0.00012f);
        int fog = snapshot.FogDensity.Count(f => f > 0.5f);
        int area = snapshot.RainRate.Length;
        var events = new System.Collections.Generic.List<string>();
        if (showers > area / 100) events.Add(rain >= 2 ? "大雨" : "局地阵雨");
        else if (rain >= 0.45f) events.Add("小雨");
        if (flurries > area / 100) events.Add(snow > 1.5f ? "大雪" : "飘雪");
        if (fog > area / 50) events.Add(fog > area / 3 ? "浓雾" : "薄雾");
        string sky = events.Count == 0 ? "晴朗" : string.Join(" · ", events);
        Sky = sky;
        _weather = $"全盘  {zone}    {state.X:F1} °C\n全盘天气  {sky}\n";
        if (_weatherDetails != null)
            _weatherDetails.Text = $"全盘平均（水当量）\n雨 {rain:F2} mm/s\n雪 {snow:F2} mm/s\n土湿 {moisture:P0}  ·  雾区 {(float)fog / area:P0}";
    }

    private void UpdateSpecies()
    {
        var flora = Ecology!.ActiveFloraCells;
        var fauna = Ecology.ActiveFaunaCounts;
        _lifeSummary = $"植物 {flora.Count(p => p.Value > 0)} 种  ·  动物 {fauna.Values.Sum()} 只\n";
        string NameOf(string id) => Ecology.Species.GetOrDefault(id)?.DisplayName ?? id;
        var entries = flora.Select(p => $"{NameOf(p.Key)} {p.Value} 格")
            .Concat(fauna.Select(p => $"{NameOf(p.Key)} {p.Value} 只"));
        _lifeDetails = string.Join("\n", entries.Chunk(2).Select(row => string.Join("    ·    ", row)));
    }

    private void UpdateHud()
    {
        if (DebugPanel?.Visible != true || StatusLabel == null || SimClock == null || CameraController == null)
            return;

        string speed = SimClock.IsPaused ? "暂停" : $"{SimClock.SpeedMultiplier}×";
        string gpu = Pipeline?.IsInitialized == true ? _gpuStats :
            Pipeline?.IsInitializing == true ? "GPU 初始化中" : "GPU 不可用";
        string feedback = _resetFeedback > 0 ? "  · 已重置地形" : string.Empty;
        string view = Renderer?.CurrentOverlayName ?? "纯净视图";
        var climate = Pipeline?.Parameters;
        string wind = "";
        if (climate != null)
        {
            wind = $"风吹向{Bearing(climate.GetNormalizedWindDirection())}    ·    {climate.WindSpeed:F1} m/s\n";
        }
        StatusLabel.Text =
            $"{speed}  ·  Tick {SimClock.TotalTicks}  ·  {SimClock.TotalSimTime:F2} s{feedback}\n" +
            $"[Tab/F3] 视图: {view}\n" +
            _weather + wind + _lifeSummary +
            "空格 暂停    1–3 变速    R 复位\n" +
            "右键 旋转    中键 平移    滚轮 缩放\n" +
            (Scenario?.IsCreative == true ? "F2 详情    Backspace 重置当前盒\n保留种子与尺度" : "F2 详情    Backspace 重置地形与气候");
        StatusLabel.Text += $"\n距离 {CameraController.Distance:F1} m  ·  俯角 {CameraController.PitchDeg:F1}°\n{gpu}\n{_lifeDetails}";
    }
}
