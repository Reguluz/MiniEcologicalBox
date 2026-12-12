using System.Runtime.InteropServices;

namespace InModifiedYear.Simulation;

// Each row corresponds to one 16-byte std140 vector in SimParamsBlock.
[StructLayout(LayoutKind.Sequential)]
public struct SimUniformBlock
{
    public int GridRes, DownsampleRes, BoundaryMode, TickIndex;
    public float FixedDt, TotalSimTime, WorldSize, SeaLevel;
    public float BaseTempC, LapseRate, WindDirX, WindDirY;
    public float WindSpeed, OrographicCoeff, BasePrecip, SnowMeltCoeff;
    public float Gravity, PipeArea, CellLength, FluxDamping;
    public float SedCapacityCoeff, ErosionCoeff, DepositionCoeff, SeepageCoeff;

    public static byte[] ToBytes(in SimUniformBlock block) =>
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in block, 1)).ToArray();
}
