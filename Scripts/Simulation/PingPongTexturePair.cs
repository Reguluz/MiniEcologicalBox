using System;
using Godot;

namespace InModifiedYear.Simulation;

public sealed class PingPongTexturePair
{
    public Rid RidA { get; private set; }
    public Rid RidB { get; private set; }
    public Rid DisplayRid => RidA;
    public int ReadIndex { get; private set; }
    public int WriteIndex => 1 - ReadIndex;
    public Rid ReadRid => ReadIndex == 0 ? RidA : RidB;
    public Rid WriteRid => ReadIndex == 0 ? RidB : RidA;

    public PingPongTexturePair(RenderingDevice rd, int resolution = 256)
    {
        if (rd != RenderingServer.GetRenderingDevice())
            throw new ArgumentException("Display textures require the main rendering device.", nameof(rd));

        RidA = CreateTexture(rd, resolution);
        try
        {
            RidB = CreateTexture(rd, resolution);
        }
        catch
        {
            FreeRids(rd);
            throw;
        }
    }

    internal static Rid CreateTexture(RenderingDevice rd, int resolution, int height = 0,
        RenderingDevice.DataFormat formatType = RenderingDevice.DataFormat.R32G32B32A32Sfloat)
    {
        using var format = new RDTextureFormat
        {
            TextureType = RenderingDevice.TextureType.Type2D,
            Width = (uint)resolution,
            Height = (uint)(height == 0 ? resolution : height),
            Format = formatType,
            UsageBits = RenderingDevice.TextureUsageBits.StorageBit | RenderingDevice.TextureUsageBits.SamplingBit |
                        RenderingDevice.TextureUsageBits.CanCopyFromBit | RenderingDevice.TextureUsageBits.CanCopyToBit
        };
        using var view = new RDTextureView();
        Rid texture = rd.TextureCreate(format, view);
        return texture.IsValid ? texture : throw new InvalidOperationException($"Cannot create {resolution} × {format.Height} {formatType} texture.");
    }

    public void Swap() => ReadIndex = WriteIndex;
    public void ResetReadIndex() => ReadIndex = 0;

    public void FreeRids(RenderingDevice rd)
    {
        if (RidA.IsValid) rd.FreeRid(RidA);
        if (RidB.IsValid) rd.FreeRid(RidB);
        RidA = RidB = default;
        ResetReadIndex();
    }
}
