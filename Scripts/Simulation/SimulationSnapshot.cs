using System;
using System.Runtime.InteropServices;
using Godot;

namespace InModifiedYear.Simulation;

// Each snapshot owns its arrays. Consumers should treat published data as read-only.
public sealed class SimulationSnapshot
{
    public long TickIndex { get; }
    public double SimTime { get; }
    public int Resolution { get; }

    public float[] SurfaceHeight { get; }
    public float[] SedimentHeight { get; }
    public float[] WaterDepth { get; }
    public float[] StreamSpeed { get; }
    public float[] SlopeDegrees { get; }
    public float[] TemperatureC { get; }
    public float[] SoilMoisture { get; }
    public float[] Salinity { get; }
    public float[] RainRate { get; }
    public float[] SnowRate { get; }
    public float[] FogDensity { get; }
    public float[] SnowHeight { get; }

    public float MinElevation { get; } = float.PositiveInfinity;
    public float MaxElevation { get; } = float.NegativeInfinity;
    public float MeanTemperatureC { get; }
    // Wind, relief, water current and weather/geothermal contributions in °C.
    public Vector4[] ThermalOffsets { get; }
    public Vector2 DominantCurrent { get; }
    public float[] SurfacePeaks { get; }
    public int WetCellCount { get; }
    public int SnowCellCount { get; }

    public SimulationSnapshot(long tickIndex, double simTime, int resolution,
        ReadOnlySpan<byte> summaryPhysA, ReadOnlySpan<byte> summaryPhysB, ReadOnlySpan<byte> weather = default,
        ReadOnlySpan<byte> offsets = default, ReadOnlySpan<byte> extrema = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(resolution);
        int count = checked(resolution * resolution);
        if (summaryPhysA.Length != checked(count * 4 * sizeof(float)) || summaryPhysB.Length != summaryPhysA.Length ||
            (!weather.IsEmpty && weather.Length != summaryPhysA.Length) || (!offsets.IsEmpty && offsets.Length != summaryPhysA.Length) ||
            (!extrema.IsEmpty && extrema.Length != summaryPhysA.Length))
            throw new ArgumentException("Expected complete RGBA32F summary textures.");

        TickIndex = tickIndex;
        SimTime = simTime;
        Resolution = resolution;
        SurfaceHeight = new float[count];
        SedimentHeight = new float[count];
        WaterDepth = new float[count];
        StreamSpeed = new float[count];
        SlopeDegrees = new float[count];
        TemperatureC = new float[count];
        SoilMoisture = new float[count];
        Salinity = new float[count];
        SnowHeight = new float[count];
        RainRate = new float[count];
        SnowRate = new float[count];
        FogDensity = new float[count];
        ThermalOffsets = offsets.IsEmpty ? new Vector4[count] : MemoryMarshal.Cast<byte, Vector4>(offsets).ToArray();
        var conditions = MemoryMarshal.Cast<byte, float>(weather);
        var maxima = MemoryMarshal.Cast<byte, Vector4>(extrema);
        SurfacePeaks = maxima.IsEmpty ? [] : new float[count];
        float strongest = 0.001f;

        var a = MemoryMarshal.Cast<byte, float>(summaryPhysA);
        var b = MemoryMarshal.Cast<byte, float>(summaryPhysB);
        double temperatureSum = 0;
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            SurfaceHeight[i] = a[offset];
            SedimentHeight[i] = a[offset + 1];
            WaterDepth[i] = a[offset + 2];
            SlopeDegrees[i] = a[offset + 3];
            if (!maxima.IsEmpty)
            {
                var m = maxima[i];
                SurfacePeaks[i] = float.IsFinite(m.W) ? m.W : SurfaceHeight[i] + WaterDepth[i];
                var direction = new Vector2(m.X, m.Y);
                if (m.Z > strongest && float.IsFinite(m.Z) && direction.LengthSquared() is > 0.5f and < 1.5f)
                {
                    strongest = m.Z;
                    DominantCurrent = direction.Normalized();
                }
            }
            TemperatureC[i] = b[offset];
            SoilMoisture[i] = b[offset + 1];
            Salinity[i] = b[offset + 2];
            SnowHeight[i] = b[offset + 3];
            if (!conditions.IsEmpty)
            {
                StreamSpeed[i] = conditions[offset];
                FogDensity[i] = conditions[offset + 1];
                RainRate[i] = conditions[offset + 2];
                SnowRate[i] = conditions[offset + 3];
            }

            MinElevation = MathF.Min(MinElevation, SurfaceHeight[i]);
            MaxElevation = MathF.Max(MaxElevation, SurfaceHeight[i]);
            temperatureSum += TemperatureC[i];
            if (WaterDepth[i] > 0.02f) WetCellCount++;
            if (SnowHeight[i] > 0.02f) SnowCellCount++;
        }
        MeanTemperatureC = (float)(temperatureSum / count);
    }

    public int GetCellIndex(int cx, int cy) =>
        Math.Clamp(cy, 0, Resolution - 1) * Resolution + Math.Clamp(cx, 0, Resolution - 1);

    public void SampleWorld(float worldX, float worldZ, float worldSize,
        out float surfaceHeight, out float sedimentHeight, out float waterDepth, out float slopeDegrees,
        out float temperatureC, out float soilMoisture, out float salinity, out float snowHeight)
    {
        if (!float.IsFinite(worldSize) || worldSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(worldSize));

        // A block average represents its center, half a texel inside the world bounds.
        float GridPosition(float value) =>
            Math.Clamp((value / worldSize + 0.5f) * Resolution - 0.5f, 0, Resolution - 1);
        float x = GridPosition(worldX);
        float y = GridPosition(worldZ);
        int x0 = (int)x, y0 = (int)y;
        int tl = GetCellIndex(x0, y0), tr = GetCellIndex(x0 + 1, y0);
        int bl = GetCellIndex(x0, y0 + 1), br = GetCellIndex(x0 + 1, y0 + 1);
        float Sample(float[] field) => Mathf.Lerp(
            Mathf.Lerp(field[tl], field[tr], x - x0),
            Mathf.Lerp(field[bl], field[br], x - x0), y - y0);

        surfaceHeight = Sample(SurfaceHeight);
        sedimentHeight = Sample(SedimentHeight);
        waterDepth = Sample(WaterDepth);
        slopeDegrees = Sample(SlopeDegrees);
        temperatureC = Sample(TemperatureC);
        soilMoisture = Sample(SoilMoisture);
        salinity = Sample(Salinity);
        snowHeight = Sample(SnowHeight);
    }
}
