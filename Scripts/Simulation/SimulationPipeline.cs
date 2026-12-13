using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Data;
using InModifiedYear.Tools;
using Texture2DRD = Godot.Texture2Drd;

namespace InModifiedYear.Simulation;

public partial class SimulationPipeline : Node
{
    [Export] public DioramaConfig? Config { get; set; }
    [Export] public SimulationParameters? Parameters { get; set; }
    [Export] public SimulationClock? Clock { get; set; }

    public Texture2DRD GeoTexture { get; } = new();
    public Texture2DRD WaterTexture { get; } = new();
    // A is refreshed by every stroke and every second decay step (at most one tick old).
    public Texture2DRD EnvTexture { get; } = new();
    public Texture2DRD WeatherTexture { get; } = new();
    public Texture2DRD FluxTexture { get; } = new();
    public Texture2DRD ClimateTexture { get; } = new();

    // Access the live pair only inside a render-thread callback.
    public PingPongTexturePair? EnvModPair => IsInitialized ? _state?.EnvMod : null;

    public int TerrainPresetCode { get; set; }
    public bool LimitWindToPresetRange { get; set; }
    public SimulationSnapshot? LatestSnapshot { get; private set; }
    public bool IsInitialized { get; private set; }
    public bool IsInitializing => _state != null && !IsInitialized;

    [Signal] public delegate void SnapshotUpdatedEventHandler(long tickIndex);
    [Signal] public delegate void SimulationResetEventHandler();

    private RenderState? _state;
    private int _gridResolution;
    private int _downsampleResolution;
    private long _resetGeneration;
    private ulong _lastStrokeReadback;
    private bool _pendingStrokeReadback;

    public override void _Ready()
    {
        if (Config == null || Parameters == null || Clock == null)
        {
            GD.PushError("SimulationPipeline requires Config, Parameters and Clock.");
            return;
        }
        if (!Config.Validate(out string error) || !Parameters.Validate(out error))
        {
            GD.PushError(error);
            return;
        }
        if (Parameters.DownsampleResolution >= Config.GridResolution)
        {
            GD.PushError("DownsampleResolution must be smaller than GridResolution.");
            return;
        }

        // Dimensions stay fixed for the lifetime of these textures and uniform sets.
        _gridResolution = Config.GridResolution;
        _downsampleResolution = Parameters.DownsampleResolution;
        _state = new RenderState();
        Clock.SimulationTicked += OnTick;
        ResetSimulation();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey { Keycode: Key.Backspace, Pressed: true, Echo: false })
        {
            ResetSimulation();
            GetViewport().SetInputAsHandled();
        }
    }

    public void ResetSimulation()
    {
        if (Clock == null) return;

        _resetGeneration++;
        _pendingStrokeReadback = false;
        LatestSnapshot = null;
        EmitSignal(SignalName.SimulationReset);
        QueuePass(0, Clock.FixedTickInterval, reset: true, readback: true);
    }

    private void OnTick(long tickIndex, float fixedDt)
    {
        int interval = Parameters!.ReadbackIntervalTicks;
        QueuePass(tickIndex, fixedDt, reset: false, readback: interval > 0 && tickIndex % interval == 0);
    }

    public void EnqueueToolStroke(ToolStrokeRequest request)
    {
        if (_state == null || Clock == null || Parameters == null || Config == null) return;
        if (!ToolStrokeCommand.TryPack(request, _gridResolution, Parameters.CellLength, Config.SeaLevel, out var block))
        {
            GD.PushWarning($"Invalid stroke or unavailable kernel: {request.KernelOpId}");
            return;
        }

        if (request.KernelOpId == "wind")
        {
            if (request.Reverse)
                Parameters.WindSpeed *= Mathf.Exp(-0.55f * request.StrengthDt);
            else
            {
                if (request.DragMeters.Length() < ToolStrokeCommand.WindDragMeters) return;
                float weight = 1 - Mathf.Exp(-2.8f * request.StrengthDt);
                float angle = Mathf.LerpAngle(Parameters.GetNormalizedWindDirection().Angle(), request.DragMeters.Angle(), weight);
                Parameters.WindDirection = Vector2.FromAngle(angle);
                Parameters.WindSpeed = Mathf.Lerp(Parameters.WindSpeed, 4.5f, weight);
            }
            if (LimitWindToPresetRange) Parameters.WindSpeed = Mathf.Clamp(Parameters.WindSpeed, 0.05f, 2.5f);
        }

        ulong now = Time.GetTicksMsec();
        bool readback = Clock.IsPaused || request.IsPulse || now - _lastStrokeReadback >= 80;
        if (readback) _lastStrokeReadback = now;
        _pendingStrokeReadback = !readback;
        QueueRender(Clock.TotalTicks, Clock.TotalSimTime, readback, state => state.ApplyTool(block));
    }

    // Flush the last sub-interval edit without advancing the simulation.
    public void FinishToolStroke()
    {
        if (!_pendingStrokeReadback || Clock == null) return;
        _pendingStrokeReadback = false;
        QueueRender(Clock.TotalTicks, Clock.TotalSimTime, true, null);
    }

    private void QueuePass(long tickIndex, float fixedDt, bool reset, bool readback)
    {
        // Capture values on the main thread. No Node or Resource reads in the render callback.
        double simTime = reset ? 0 : Clock!.TotalSimTime;
        var p = Parameters!;
        Vector2 wind = p.GetNormalizedWindDirection();
        var block = new SimUniformBlock
        {
            GridRes = _gridResolution, DownsampleRes = _downsampleResolution,
            TerrainPresetCode = TerrainPresetCode,
            BoundaryMode = p.GetBoundaryModeInt(), TickIndex = (int)tickIndex,
            FixedDt = fixedDt, TotalSimTime = (float)simTime, WorldSize = Config!.WorldSize, SeaLevel = Config.SeaLevel,
            BaseTempC = p.BaseTemperatureC, LapseRate = p.LapseRatePerMeter, WindDirX = wind.X, WindDirY = wind.Y,
            WindSpeed = p.WindSpeed, OrographicCoeff = p.OrographicRainCoeff,
            BasePrecip = p.BasePrecipitation, SnowMeltCoeff = p.SnowMeltCoeff,
            Gravity = p.Gravity, PipeArea = p.PipeArea, CellLength = p.CellLength, FluxDamping = p.FluxDamping,
            SedCapacityCoeff = p.SedimentCapacityCoeff, ErosionCoeff = p.ErosionCoeff,
            DepositionCoeff = p.DepositionCoeff, SeepageCoeff = p.SeepageCoeff,
            TalusAngleSediment = p.TalusAngleSediment, TalusAngleBedrock = p.TalusAngleBedrock,
            EvaporationCoeff = p.EvaporationCoeff, SeaSalinity = p.SeaSalinity,
            AlpineFrostRate = p.AlpineFrostRate, AlpineRunoffRate = p.AlpineRunoffRate,
            FoehnWarmingC = p.FoehnWarmingC, SnowFreezeTempC = p.SnowFreezeTempC
        };

        QueueRender(tickIndex, simTime, readback, state => state.Run(block, reset));
    }

    private void QueueRender(long tickIndex, double simTime, bool readback, Action<RenderState>? run)
    {
        if (_state is not { } state) return;
        long generation = _resetGeneration;
        int resolution = _downsampleResolution;
        RenderingServer.CallOnRenderThread(Callable.From(() =>
        {
            if (state.Failed) return;
            try
            {
                run?.Invoke(state);
                if (!readback) return;

                var snapshot = state.ReadSnapshot(resolution, tickIndex, simTime);
                var display = state.DisplayRids;
                Callable.From(() =>
                {
                    if (generation == _resetGeneration)
                        Publish(state, display, snapshot);
                }).CallDeferred();
            }
            catch (Exception ex)
            {
                state.Failed = true;
                Callable.From(() =>
                {
                    if (_state != state) return;
                    GD.PushWarning($"GPU simulation unavailable: {ex.Message}");
                    Shutdown();
                }).CallDeferred();
            }
        }));
    }

    private void Publish(RenderState state, (Rid Geo, Rid Water, Rid Flux, Rid Climate, Rid Env, Rid Weather) display,
        SimulationSnapshot snapshot)
    {
        // Ignore queued completions after shutdown, including an exit during initialization.
        if (_state != state) return;
        if (!IsInitialized)
        {
            EnvTexture.TextureRdRid = display.Env;
            WeatherTexture.TextureRdRid = display.Weather;
            GeoTexture.TextureRdRid = display.Geo;
            WaterTexture.TextureRdRid = display.Water;
            FluxTexture.TextureRdRid = display.Flux;
            ClimateTexture.TextureRdRid = display.Climate;
            IsInitialized = true;
        }
        LatestSnapshot = snapshot;
        EmitSignal(SignalName.SnapshotUpdated, snapshot.TickIndex);
    }

    public override void _ExitTree() => Shutdown();

    private void Shutdown()
    {
        if (_state is not { } state) return;
        _state = null;
        if (Clock != null) Clock.SimulationTicked -= OnTick;
        IsInitialized = false;
        LatestSnapshot = null;
        EnvTexture.TextureRdRid = new Rid();
        WeatherTexture.TextureRdRid = new Rid();
        GeoTexture.TextureRdRid = new Rid();
        WaterTexture.TextureRdRid = new Rid();
        FluxTexture.TextureRdRid = new Rid();
        ClimateTexture.TextureRdRid = new Rid();
        RenderingServer.CallOnRenderThread(Callable.From(state.Free));
    }

    // Render-thread ownership includes partial allocations if setup fails.
    private sealed class RenderState
    {
        private RenderingDevice _rd = null!;
        private enum Pass { Init, Climate, Flux, Water, Erosion, Moisture, Summary, Tool }
        private static readonly string[] ShaderNames =
        [
            "sim_init_terrain", "sim_pass1_climate", "sim_pass2a_flux", "sim_pass2b_water",
            "sim_pass3_erosion_talus", "sim_pass4_moisture_salinity", "sim_downsample_64", "sim_apply_tool"
        ];

        private readonly Rid[] _shaders = new Rid[ShaderNames.Length];
        private readonly Rid[] _pipelines = new Rid[ShaderNames.Length];
        private readonly Dictionary<long, Rid> _sets = new();
        private readonly RDShaderSpirV?[] _imports = new RDShaderSpirV?[ShaderNames.Length];
        private Rid _ubo, _toolUbo, _summaryA, _summaryB, _summaryWeather, _forcing;
        private readonly PingPongTexturePair[] _fields = new PingPongTexturePair[7];
        private PingPongTexturePair Geo => _fields[0];
        private PingPongTexturePair Water => _fields[1];
        private PingPongTexturePair Flux => _fields[2];
        private PingPongTexturePair Climate => _fields[3];
        public PingPongTexturePair EnvMod => _fields[4];
        private PingPongTexturePair Weather => _fields[5];
        // R is atmospheric water, G is salt mass (including undissolved residue).
        private PingPongTexturePair Reservoir => _fields[6];

        public bool Failed { get; set; }
        public (Rid Geo, Rid Water, Rid Flux, Rid Climate, Rid Env, Rid Weather) DisplayRids =>
            (Geo.DisplayRid, Water.DisplayRid, Flux.DisplayRid, Climate.DisplayRid, EnvMod.DisplayRid, Weather.DisplayRid);

        public RenderState()
        {
            // Load imported resources on the main thread. The render thread only
            // consumes the bytecode or compiles a source-only checkout.
            for (int i = 0; i < ShaderNames.Length; i++)
            {
                string path = $"res://Shaders/Compute/{ShaderNames[i]}.glsl";
                if (!HasImportedShader(path)) continue;
                using var file = ResourceLoader.Load<RDShaderFile>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
                _imports[i] = file?.GetSpirV();
            }
        }

        private void Initialize(in SimUniformBlock block, byte[] bytes)
        {
            _rd = RenderingServer.GetRenderingDevice()
                ?? throw new InvalidOperationException("A RenderingDevice renderer is required.");
            _ubo = Require(_rd.UniformBufferCreate((uint)bytes.Length, bytes), "uniform buffer");
            _toolUbo = Require(_rd.UniformBufferCreate(64), "tool uniform buffer");
            for (int i = 0; i < _fields.Length; i++)
                _fields[i] = new PingPongTexturePair(_rd, block.GridRes);
            _forcing = PingPongTexturePair.CreateTexture(_rd, block.GridRes);
            _summaryA = PingPongTexturePair.CreateTexture(_rd, block.DownsampleRes);
            _summaryB = PingPongTexturePair.CreateTexture(_rd, block.DownsampleRes);
            _summaryWeather = PingPongTexturePair.CreateTexture(_rd, block.DownsampleRes);

            for (int i = 0; i < ShaderNames.Length; i++)
            {
                var spirv = _imports[i];
                _imports[i] = null;
                _shaders[i] = LoadShader(ShaderNames[i], spirv);
                _pipelines[i] = Require(_rd.ComputePipelineCreate(_shaders[i]), ShaderNames[i]);
            }
        }

        private Rid GetSet(Pass pass)
        {
            int mask = pass is Pass.Init or Pass.Summary ? 0 :
                Geo.ReadIndex | Water.ReadIndex << 1 | Flux.ReadIndex << 2 |
                Climate.ReadIndex << 3;
            if (pass is Pass.Climate or Pass.Erosion or Pass.Tool or Pass.Moisture) mask |= EnvMod.ReadIndex << 4;
            if (pass is Pass.Climate or Pass.Moisture or Pass.Summary) mask |= Weather.ReadIndex << 5;
            if (pass == Pass.Water) mask |= Reservoir.ReadIndex << 6;
            long key = ((long)pass << 7) | (uint)mask;
            if (_sets.TryGetValue(key, out Rid set)) return set;

            Rid shader = _shaders[(int)pass];
            set = pass switch
            {
                Pass.Init => CreateSet(shader, Geo.RidA, Water.RidA, Flux.RidA, Climate.RidA, EnvMod.RidA),
                Pass.Climate => CreateSet(shader, Geo.ReadRid, Water.ReadRid, Climate.ReadRid, EnvMod.ReadRid,
                    Geo.WriteRid, Water.WriteRid, Climate.WriteRid, Weather.ReadRid, Reservoir.RidA, _forcing),
                Pass.Flux => CreateSet(shader, Geo.ReadRid, Water.ReadRid, Flux.ReadRid, Flux.WriteRid),
                Pass.Water => CreateSet(shader, Geo.ReadRid, Water.ReadRid, Flux.ReadRid, Water.WriteRid,
                    Reservoir.ReadRid, Reservoir.WriteRid, Climate.ReadRid),
                Pass.Erosion => CreateSet(shader, Geo.ReadRid, Water.ReadRid, EnvMod.ReadRid,
                    Geo.WriteRid, Water.WriteRid, EnvMod.WriteRid, _forcing),
                Pass.Moisture => CreateSet(shader, Geo.ReadRid, Water.ReadRid, Climate.ReadRid, Climate.WriteRid,
                    Weather.ReadRid, Weather.WriteRid, EnvMod.ReadRid, Reservoir.RidA),
                Pass.Summary => CreateSet(shader, Geo.DisplayRid, Water.DisplayRid, Climate.DisplayRid,
                    _summaryA, _summaryB, Weather.ReadRid, _summaryWeather),
                Pass.Tool => CreateSet(shader, Geo.ReadRid, EnvMod.ReadRid, Water.ReadRid,
                    Geo.WriteRid, EnvMod.WriteRid, _forcing),
                _ => throw new ArgumentOutOfRangeException(nameof(pass))
            };
            _sets.Add(key, set);
            return set;
        }

        private static Rid Require(Rid rid, string name) =>
            rid.IsValid ? rid : throw new InvalidOperationException($"Cannot create {name}.");

        private static bool HasImportedShader(string path)
        {
            if (!ResourceLoader.Exists(path)) return false;
            // A checkout can include .import metadata without the generated .res file.
            if (!FileAccess.FileExists(path + ".import")) return true;
            using var import = new ConfigFile();
            if (import.Load(path + ".import") != Error.Ok) return false;
            string target = import.GetValue("remap", "path", "").AsString();
            return target.Length > 0 && FileAccess.FileExists(target) &&
                   (!FileAccess.FileExists(path) || FileAccess.GetModifiedTime(target) >= FileAccess.GetModifiedTime(path));
        }

        private Rid LoadShader(string name, RDShaderSpirV? spirv)
        {
            string path = $"res://Shaders/Compute/{name}.glsl";
            if (spirv == null)
            {
                string text = FileAccess.GetFileAsString(path);
                if (text.StartsWith("#[compute]", StringComparison.Ordinal))
                    text = text[(text.IndexOf('\n') + 1)..];
                using var source = new RDShaderSource { SourceCompute = text };
                spirv = _rd.ShaderCompileSpirVFromSource(source);
            }
            using (spirv)
            {
                if (!string.IsNullOrEmpty(spirv.CompileErrorCompute))
                    throw new InvalidOperationException($"{path}: {spirv.CompileErrorCompute}");
                return Require(_rd.ShaderCreateFromSpirV(spirv), name);
            }
        }

        private Rid CreateSet(Rid shader, params Rid[] images)
        {
            var uniforms = new Godot.Collections.Array<RDUniform>();
            Rid buffer = shader == _shaders[(int)Pass.Tool] ? _toolUbo : _ubo;
            for (int i = 0; i <= images.Length; i++)
            {
                var uniform = new RDUniform
                {
                    Binding = i,
                    UniformType = i == 0 ? RenderingDevice.UniformType.UniformBuffer : RenderingDevice.UniformType.Image
                };
                uniform.AddId(i == 0 ? buffer : images[i - 1]);
                uniforms.Add(uniform);
            }
            try
            {
                return Require(_rd.UniformSetCreate(uniforms, shader, 0), "uniform set");
            }
            finally
            {
                foreach (var uniform in uniforms) uniform.Dispose();
            }
        }

        public void Run(in SimUniformBlock block, bool reset)
        {
            byte[] bytes = SimUniformBlock.ToBytes(block);
            if (!_ubo.IsValid)
                Initialize(block, bytes);
            else if (_rd.BufferUpdate(_ubo, 0, (uint)bytes.Length, bytes) != Error.Ok)
                throw new InvalidOperationException("Cannot update simulation parameters.");

            if (reset)
            {
                foreach (var pair in _fields) pair.ResetReadIndex();
                Dispatch(Pass.Init, block.GridRes);
                // The forcing image is edited in place, never sampled across texels.
                if (_rd.TextureClear(_forcing, default, 0, 1, 0, 1) != Error.Ok ||
                    _rd.TextureClear(Reservoir.RidA, default, 0, 1, 0, 1) != Error.Ok)
                    throw new InvalidOperationException("Cannot reset weather drivers or terrarium stores.");
                if (_rd.TextureClear(Weather.RidA, default, 0, 1, 0, 1) != Error.Ok ||
                    _rd.TextureClear(Weather.RidB, default, 0, 1, 0, 1) != Error.Ok)
                    throw new InvalidOperationException("Cannot reset the weather and tidal fields.");
                if (_rd.TextureClear(EnvMod.WriteRid, default, 0, 1, 0, 1) != Error.Ok)
                    throw new InvalidOperationException("Cannot reset environment modifiers.");
                return;
            }

            int grid = block.GridRes;
            // After brush edits both Geo copies agree. Start regular ticks on
            // the persistent display RID so their even swap count ends there.
            Geo.ResetReadIndex();
            Dispatch(Pass.Climate, grid);
            Geo.Swap();
            Water.Swap();
            Climate.Swap();

            // Each pipe kernel integrates half the fixed tick. All four display
            // fields now swap an even number of times and finish on their A RID.
            for (int substep = 0; substep < 2; substep++)
            {
                Dispatch(Pass.Flux, grid);
                Flux.Swap();
                Dispatch(Pass.Water, grid);
                Reservoir.Swap();
                Water.Swap();
            }

            Dispatch(Pass.Erosion, grid);
            Geo.Swap();
            Water.Swap();
            EnvMod.Swap();

            Dispatch(Pass.Moisture, grid);
            Weather.Swap();
            Climate.Swap();
        }

        public void ApplyTool(in ToolUniformBlock block)
        {
            byte[] bytes = ToolUniformBlock.ToBytes(block);
            if (_rd.BufferUpdate(_toolUbo, 0, (uint)bytes.Length, bytes) != Error.Ok)
                throw new InvalidOperationException("Cannot update tool parameters.");
            Dispatch(Pass.Tool, block.GridRes);
            Geo.Swap();
            EnvMod.Swap();
            SyncDisplay(Geo, block.GridRes);
            SyncDisplay(EnvMod, block.GridRes);
        }

        private void SyncDisplay(PingPongTexturePair pair, int grid)
        {
            if (pair.ReadRid == pair.DisplayRid) return;
            if (_rd.TextureCopy(pair.ReadRid, pair.DisplayRid, Vector3.Zero, Vector3.Zero,
                new Vector3(grid, grid, 1), 0, 0, 0, 0) != Error.Ok)
                throw new InvalidOperationException("Cannot synchronize edited field.");
        }

        public SimulationSnapshot ReadSnapshot(int resolution, long tickIndex, double simTime)
        {
            Dispatch(Pass.Summary, resolution, 8);
            return new SimulationSnapshot(tickIndex, simTime, resolution,
                _rd.TextureGetData(_summaryA, 0), _rd.TextureGetData(_summaryB, 0),
                _rd.TextureGetData(_summaryWeather, 0));
        }

        private void Dispatch(Pass pass, int resolution, int localSize = 16)
        {
            Rid set = GetSet(pass);
            Rid pipeline = _pipelines[(int)pass];
            uint groups = (uint)((resolution + localSize - 1) / localSize);
            long list = _rd.ComputeListBegin();
            _rd.ComputeListBindComputePipeline(list, pipeline);
            _rd.ComputeListBindUniformSet(list, set, 0);
            _rd.ComputeListDispatch(list, groups, groups, 1);
            _rd.ComputeListEnd();
        }

        public void Free()
        {
            void Release(Rid rid)
            {
                if (rid.IsValid) _rd.FreeRid(rid);
            }

            foreach (Rid set in _sets.Values) Release(set);
            _sets.Clear();
            foreach (Rid pipeline in _pipelines) Release(pipeline);
            foreach (Rid shader in _shaders) Release(shader);
            foreach (var spirv in _imports) spirv?.Dispose();
            Release(_ubo);
            Release(_toolUbo);
            Release(_summaryA);
            Release(_summaryB);
            Release(_summaryWeather);
            Release(_forcing);
            foreach (var pair in _fields) pair?.FreeRids(_rd);
        }
    }
}
