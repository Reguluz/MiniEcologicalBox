using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Data;
using Texture2DRD = Godot.Texture2Drd;

namespace InModifiedYear.Simulation;

public partial class SimulationPipeline : Node
{
    [Export] public DioramaConfig? Config { get; set; }
    [Export] public SimulationParameters? Parameters { get; set; }
    [Export] public SimulationClock? Clock { get; set; }

    public Texture2DRD GeoTexture { get; } = new();
    public Texture2DRD WaterTexture { get; } = new();
    public Texture2DRD FluxTexture { get; } = new();
    public Texture2DRD ClimateTexture { get; } = new();

    // Access the live pair only inside a render-thread callback.
    public PingPongTexturePair? EnvModPair => IsInitialized ? _state?.EnvMod : null;

    public SimulationSnapshot? LatestSnapshot { get; private set; }
    public bool IsInitialized { get; private set; }
    public bool IsInitializing => _state != null && !IsInitialized;

    [Signal] public delegate void SnapshotUpdatedEventHandler(long tickIndex);
    [Signal] public delegate void SimulationResetEventHandler();

    private RenderState? _state;
    private int _gridResolution;
    private int _downsampleResolution;
    private long _resetGeneration;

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
        LatestSnapshot = null;
        EmitSignal(SignalName.SimulationReset);
        QueuePass(0, Clock.FixedTickInterval, reset: true, readback: true);
    }

    private void OnTick(long tickIndex, float fixedDt)
    {
        int interval = Parameters!.ReadbackIntervalTicks;
        QueuePass(tickIndex, fixedDt, reset: false, readback: interval > 0 && tickIndex % interval == 0);
    }

    private void QueuePass(long tickIndex, float fixedDt, bool reset, bool readback)
    {
        if (_state is not { } state)
            return;

        // Capture values on the main thread. No Node or Resource reads in the render callback.
        long generation = _resetGeneration;
        double simTime = reset ? 0 : Clock!.TotalSimTime;
        var p = Parameters!;
        Vector2 wind = p.GetNormalizedWindDirection();
        var block = new SimUniformBlock
        {
            GridRes = _gridResolution, DownsampleRes = _downsampleResolution,
            BoundaryMode = p.GetBoundaryModeInt(), TickIndex = (int)tickIndex,
            FixedDt = fixedDt, TotalSimTime = (float)simTime, WorldSize = Config!.WorldSize, SeaLevel = Config.SeaLevel,
            BaseTempC = p.BaseTemperatureC, LapseRate = p.LapseRatePerMeter, WindDirX = wind.X, WindDirY = wind.Y,
            WindSpeed = p.WindSpeed, OrographicCoeff = p.OrographicRainCoeff,
            BasePrecip = p.BasePrecipitation, SnowMeltCoeff = p.SnowMeltCoeff,
            Gravity = p.Gravity, PipeArea = p.PipeArea, CellLength = p.CellLength, FluxDamping = p.FluxDamping,
            SedCapacityCoeff = p.SedimentCapacityCoeff, ErosionCoeff = p.ErosionCoeff,
            DepositionCoeff = p.DepositionCoeff, SeepageCoeff = p.SeepageCoeff,
            TalusAngleSediment = p.TalusAngleSediment, TalusAngleBedrock = p.TalusAngleBedrock,
            EvaporationCoeff = p.EvaporationCoeff, SeaSalinity = p.SeaSalinity
        };

        RenderingServer.CallOnRenderThread(Callable.From(() =>
        {
            if (state.Failed) return;
            try
            {
                state.Run(block, reset);
                if (!readback) return;

                var snapshot = state.ReadSnapshot(block.DownsampleRes, tickIndex, simTime);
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

    private void Publish(RenderState state, (Rid Geo, Rid Water, Rid Flux, Rid Climate) display,
        SimulationSnapshot snapshot)
    {
        // Ignore queued completions after shutdown, including an exit during initialization.
        if (_state != state) return;
        if (!IsInitialized)
        {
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
        private enum Pass { Init, Climate, Flux, Water, Erosion, Moisture, Summary }
        private static readonly string[] ShaderNames =
        [
            "sim_init_terrain", "sim_pass1_climate", "sim_pass2a_flux", "sim_pass2b_water",
            "sim_pass3_erosion_talus", "sim_pass4_moisture_salinity", "sim_downsample_64"
        ];

        private readonly Rid[] _shaders = new Rid[ShaderNames.Length];
        private readonly Rid[] _pipelines = new Rid[ShaderNames.Length];
        private readonly Dictionary<long, Rid> _sets = new();
        private readonly RDShaderSpirV?[] _imports = new RDShaderSpirV?[ShaderNames.Length];
        private Rid _ubo, _summaryA, _summaryB;
        private readonly PingPongTexturePair[] _fields = new PingPongTexturePair[5];
        private PingPongTexturePair Geo => _fields[0];
        private PingPongTexturePair Water => _fields[1];
        private PingPongTexturePair Flux => _fields[2];
        private PingPongTexturePair Climate => _fields[3];
        public PingPongTexturePair EnvMod => _fields[4];

        public bool Failed { get; set; }
        public (Rid Geo, Rid Water, Rid Flux, Rid Climate) DisplayRids =>
            (Geo.DisplayRid, Water.DisplayRid, Flux.DisplayRid, Climate.DisplayRid);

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
            for (int i = 0; i < _fields.Length; i++)
                _fields[i] = new PingPongTexturePair(_rd, block.GridRes);
            _summaryA = PingPongTexturePair.CreateTexture(_rd, block.DownsampleRes);
            _summaryB = PingPongTexturePair.CreateTexture(_rd, block.DownsampleRes);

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
            // Init and summary always bind A. The five simulation passes alternate
            // between two masks each, including across any number of resets.
            int mask = pass is Pass.Init or Pass.Summary ? 0 :
                Geo.ReadIndex | Water.ReadIndex << 1 | Flux.ReadIndex << 2 |
                Climate.ReadIndex << 3 | EnvMod.ReadIndex << 4;
            long key = ((long)pass << 5) | (uint)mask;
            if (_sets.TryGetValue(key, out Rid set)) return set;

            Rid shader = _shaders[(int)pass];
            set = pass switch
            {
                Pass.Init => CreateSet(shader, Geo.RidA, Water.RidA, Flux.RidA, Climate.RidA, EnvMod.RidA),
                Pass.Climate => CreateSet(shader, Geo.ReadRid, Water.ReadRid, Climate.ReadRid, EnvMod.ReadRid,
                    Geo.WriteRid, Water.WriteRid, Climate.WriteRid),
                Pass.Flux => CreateSet(shader, Geo.ReadRid, Water.ReadRid, Flux.ReadRid, Flux.WriteRid),
                Pass.Water => CreateSet(shader, Geo.ReadRid, Water.ReadRid, Flux.ReadRid, Water.WriteRid),
                Pass.Erosion => CreateSet(shader, Geo.ReadRid, Water.ReadRid, EnvMod.ReadRid,
                    Geo.WriteRid, Water.WriteRid, EnvMod.WriteRid),
                Pass.Moisture => CreateSet(shader, Geo.ReadRid, Water.ReadRid, Climate.ReadRid, Climate.WriteRid),
                Pass.Summary => CreateSet(shader, Geo.DisplayRid, Water.DisplayRid, Climate.DisplayRid,
                    _summaryA, _summaryB),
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
            for (int i = 0; i <= images.Length; i++)
            {
                var uniform = new RDUniform
                {
                    Binding = i,
                    UniformType = i == 0 ? RenderingDevice.UniformType.UniformBuffer : RenderingDevice.UniformType.Image
                };
                uniform.AddId(i == 0 ? _ubo : images[i - 1]);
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
                if (_rd.TextureClear(EnvMod.WriteRid, default, 0, 1, 0, 1) != Error.Ok)
                    throw new InvalidOperationException("Cannot reset environment modifiers.");
                return;
            }

            int grid = block.GridRes;
            Dispatch(Pass.Climate, grid);
            Geo.Swap();
            Water.Swap();
            Climate.Swap();

            Dispatch(Pass.Flux, grid);
            Flux.Swap();

            Dispatch(Pass.Water, grid);
            Water.Swap();

            Dispatch(Pass.Erosion, grid);
            Geo.Swap();
            Water.Swap();
            EnvMod.Swap();

            Dispatch(Pass.Moisture, grid);
            Climate.Swap();

            // EnvMod has no display consumer. Preserve the active read index on copy.
            var size = new Vector3(grid, grid, 1);
            for (int i = 0; i < 4; i++)
            {
                var pair = _fields[i];
                if (pair.ReadRid != pair.DisplayRid && _rd.TextureCopy(pair.ReadRid, pair.DisplayRid,
                    Vector3.Zero, Vector3.Zero, size, 0, 0, 0, 0) != Error.Ok)
                    throw new InvalidOperationException("Cannot copy simulation field to display.");
            }
        }

        public SimulationSnapshot ReadSnapshot(int resolution, long tickIndex, double simTime)
        {
            Dispatch(Pass.Summary, resolution, 8);
            return new SimulationSnapshot(tickIndex, simTime, resolution,
                _rd.TextureGetData(_summaryA, 0), _rd.TextureGetData(_summaryB, 0));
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
            Release(_summaryA);
            Release(_summaryB);
            foreach (var pair in _fields) pair?.FreeRids(_rd);
        }
    }
}
