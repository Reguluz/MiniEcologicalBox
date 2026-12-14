using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;

namespace InModifiedYear.Tools;

// DragMeters is the displacement from the start of this gesture, in physical XZ.
public readonly record struct ToolStrokeRequest(
    string KernelOpId, Vector2 Uv, float RadiusMeters, float StrengthDt, Vector2 DragMeters,
    bool Reverse = false, bool IsPulse = false, float FalloffExponent = 1.6f, float TargetHardness = 0.85f);

// Four 16-byte rows shared with ToolParamsBlock in sim_apply_tool.glsl.
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct ToolUniformBlock
{
    public int OpCode, GridRes, ReverseFlag, IsPulse;
    public float UvX, UvY, RadiusUv, FalloffExp;
    public float DragDirX, DragDirY, StrengthDt, TargetHardness;
    public float SeaLevel, MinElev, MaxElev, Reserved;

    public static byte[] ToBytes(in ToolUniformBlock block) =>
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in block, 1)).ToArray();
}

public static class ToolStrokeCommand
{
    public const float WindDragMeters = 0.65f;

    // Workshop definitions can share a kernel. Codes are the shader ABI, independent of tool IDs.
    private static readonly Dictionary<string, int> Operations = new()
    {
        ["tectonic"] = 0, ["seismic"] = 1, ["wind"] = 2,
        ["thermal_source"] = 3, ["reclamation"] = 4,
        ["dredge"] = 5, ["front"] = 6, ["subsidence"] = 7, ["terrace"] = 8,
        ["current"] = 9
    };

    public static bool TryPack(in ToolStrokeRequest request, int grid, float cellLength, float sea,
        out ToolUniformBlock block)
    {
        block = default;
        if (string.IsNullOrWhiteSpace(request.KernelOpId) || !Operations.TryGetValue(request.KernelOpId, out int code) ||
            !request.Uv.IsFinite() || request.Uv != request.Uv.Clamp(Vector2.Zero, Vector2.One) ||
            !request.DragMeters.IsFinite() || !float.IsFinite(request.RadiusMeters) || request.RadiusMeters <= 0 ||
            !float.IsFinite(request.StrengthDt) || request.StrengthDt <= 0 ||
            !float.IsFinite(request.FalloffExponent) || request.FalloffExponent <= 0 ||
            !(request.TargetHardness >= 0 && request.TargetHardness <= 1))
            return false;

        Vector2 direction = request.DragMeters.Normalized();
        block = new ToolUniformBlock
        {
            OpCode = code, GridRes = grid, ReverseFlag = request.Reverse ? 1 : 0, IsPulse = request.IsPulse ? 1 : 0,
            UvX = request.Uv.X, UvY = request.Uv.Y, RadiusUv = request.RadiusMeters / (grid * cellLength),
            FalloffExp = request.FalloffExponent, DragDirX = direction.X, DragDirY = direction.Y,
            StrengthDt = request.StrengthDt, TargetHardness = request.TargetHardness,
            SeaLevel = sea, MinElev = -20, MaxElev = 80
        };
        return true;
    }
}
