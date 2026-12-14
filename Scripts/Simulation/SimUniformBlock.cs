using System.Runtime.InteropServices;

namespace InModifiedYear.Simulation;

// Each row corresponds to one 16-byte std140 vector in SimParamsBlock.
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SimUniformBlock
{
    public int GridRes, DownsampleRes, BoundaryMode, TickIndex;
    public float FixedDt, TotalSimTime, WorldSize, SeaLevel;
    public float BaseTempC, LapseRate, WindDirX, WindDirY;
    public float WindSpeed, OrographicCoeff, BasePrecip, SnowMeltCoeff;
    public float Gravity, PipeArea, CellLength, FluxDamping;
    public float SedCapacityCoeff, ErosionCoeff, DepositionCoeff, SeepageCoeff;
    public float TalusAngleSediment = 0.75f, TalusAngleBedrock = 1.60f, EvaporationCoeff = 0.004f, SeaSalinity = 1.0f;

    public float AlpineFrostRate, AlpineRunoffRate, FoehnWarmingC, SnowFreezeTempC;

    public int TerrainPresetCode, TerrainSeed, ReservedB, ReservedC;

    public float LatitudeDegrees, AnomalyLimitC, CurrentDirX, CurrentDirY;
    public float CurrentSourceX, CurrentSourceY, CurrentRadius, CurrentStrength;

    public SimUniformBlock() { }

    public static byte[] ToBytes(in SimUniformBlock block) =>
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in block, 1)).ToArray();
}
