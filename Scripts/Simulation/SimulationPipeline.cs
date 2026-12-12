using System;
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
            DepositionCoeff = p.DepositionCoeff, SeepageCoeff = p.SeepageCoeff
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
        private readonly PingPongTexturePair[] _fields = new PingPongTexturePair[4];
        private Rid _ubo, _summaryA, _summaryB;
        private Rid _initShader, _stepShader, _summaryShader;
        private Rid _initPipeline, _stepPipeline, _summaryPipeline;
        private Rid _initSet, _summarySet;
        private readonly Rid[] _stepSets = new Rid[2];

        public bool Failed { get; set; }
        public (Rid Geo, Rid Water, Rid Flux, Rid Climate) DisplayRids =>
            (_fields[0].DisplayRid, _fields[1].DisplayRid, _fields[2].DisplayRid, _fields[3].DisplayRid);

        private void Initialize(in SimUniformBlock block, byte[] bytes)
        {
            _rd = RenderingServer.GetRenderingDevice()
                ?? throw new InvalidOperationException("A RenderingDevice renderer is required.");
            _ubo = Require(_rd.UniformBufferCreate((uint)bytes.Length, bytes), "uniform buffer");
            for (int i = 0; i < _fields.Length; i++)
                _fields[i] = new PingPongTexturePair(_rd, block.GridRes);
            _summaryA = PingPongTexturePair.CreateTexture(_rd, block.DownsampleRes);
            _summaryB = PingPongTexturePair.CreateTexture(_rd, block.DownsampleRes);

            _initShader = LoadShader("sim_init_terrain");
            _stepShader = LoadShader("sim_pingpong_step");
            _summaryShader = LoadShader("sim_downsample_64");
            _initPipeline = Require(_rd.ComputePipelineCreate(_initShader), "terrain pipeline");
            _stepPipeline = Require(_rd.ComputePipelineCreate(_stepShader), "step pipeline");
            _summaryPipeline = Require(_rd.ComputePipelineCreate(_summaryShader), "summary pipeline");

            var (geo, water, flux, climate) = DisplayRids;
            _initSet = CreateSet(_initShader, geo, water, flux, climate);
            _stepSets[0] = CreateSet(_stepShader, geo, water, flux, climate,
                _fields[0].RidB, _fields[1].RidB, _fields[2].RidB, _fields[3].RidB);
            _stepSets[1] = CreateSet(_stepShader, _fields[0].RidB, _fields[1].RidB, _fields[2].RidB,
                _fields[3].RidB, geo, water, flux, climate);
            _summarySet = CreateSet(_summaryShader, geo, water, climate, _summaryA, _summaryB);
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
            return target.Length > 0 && FileAccess.FileExists(target);
        }

        private Rid LoadShader(string name)
        {
            string path = $"res://Shaders/Compute/{name}.glsl";
            var spirv = HasImportedShader(path) ? ResourceLoader.Load<RDShaderFile>(path)?.GetSpirV() : null;
            if (spirv == null)
            {
                string text = FileAccess.GetFileAsString(path);
                if (text.StartsWith("#[compute]", StringComparison.Ordinal))
                    text = text[(text.IndexOf('\n') + 1)..];
                using var source = new RDShaderSource { SourceCompute = text };
                spirv = _rd.ShaderCompileSpirVFromSource(source);
            }
            if (!string.IsNullOrEmpty(spirv.CompileErrorCompute))
                throw new InvalidOperationException($"{path}: {spirv.CompileErrorCompute}");
            return Require(_rd.ShaderCreateFromSpirV(spirv), name);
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
            return Require(_rd.UniformSetCreate(uniforms, shader, 0), "uniform set");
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
                Dispatch(_initPipeline, _initSet, block.GridRes, 16);
                return;
            }

            Dispatch(_stepPipeline, _stepSets[_fields[0].ReadIndex], block.GridRes, 16);
            var size = new Vector3(block.GridRes, block.GridRes, 1);
            foreach (var pair in _fields)
            {
                pair.Swap();
                // A is the persistent display and summary source. Keep B as the next input on odd ticks.
                if (pair.ReadIndex == 1 && _rd.TextureCopy(pair.ReadRid, pair.DisplayRid,
                    Vector3.Zero, Vector3.Zero, size, 0, 0, 0, 0) != Error.Ok)
                    throw new InvalidOperationException("Cannot copy simulation field to display.");
            }
        }

        public SimulationSnapshot ReadSnapshot(int resolution, long tickIndex, double simTime)
        {
            Dispatch(_summaryPipeline, _summarySet, resolution, 8);
            return new SimulationSnapshot(tickIndex, simTime, resolution,
                _rd.TextureGetData(_summaryA, 0), _rd.TextureGetData(_summaryB, 0));
        }

        private void Dispatch(Rid pipeline, Rid set, int resolution, int localSize)
        {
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

            Release(_initSet);
            foreach (Rid set in _stepSets) Release(set);
            Release(_summarySet);
            Release(_initPipeline);
            Release(_stepPipeline);
            Release(_summaryPipeline);
            Release(_initShader);
            Release(_stepShader);
            Release(_summaryShader);
            Release(_ubo);
            Release(_summaryA);
            Release(_summaryB);
            foreach (var pair in _fields) pair?.FreeRids(_rd);
        }
    }
}
