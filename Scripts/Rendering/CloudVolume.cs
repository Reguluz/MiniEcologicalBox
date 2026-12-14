using Godot;

namespace InModifiedYear.Rendering;

// One reusable, filterable density field. The larger lobes determine the
// silhouette while a fixed noise lattice erodes their shared boundary.
internal static class CloudVolume
{
    public static ImageTexture3D Bake()
    {
        const int width = 96, height = 48, depth = 64;
        Vector4[] lobes = [
            new(-0.61f,-0.16f,0.08f,0.30f), new(-0.37f,0.01f,-0.12f,0.41f),
            new(-0.06f,0.20f,0.02f,0.49f), new(0.28f,0.01f,-0.13f,0.39f),
            new(0.52f,-0.12f,0.14f,0.32f), new(0.73f,-0.19f,-0.05f,0.19f),
            new(0.13f,-0.10f,0.26f,0.33f), new(-0.25f,-0.12f,0.23f,0.34f)
        ];
        using var noise = new FastNoiseLite
        {
            Seed = 438,
            Frequency = 0.088f,
            FractalOctaves = 4,
            NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth
        };
        var slices = new Godot.Collections.Array<Image>();
        var pixels = new byte[width * height];
        for (int z = 0; z < depth; z++)
        {
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var p = new Vector3((x + 0.5f) / width - 0.5f, (y + 0.5f) / height - 0.5f, (z + 0.5f) / depth - 0.5f);
                    p *= new Vector3(2, 1.55f, 1.5f);
                    float density = -1;
                    foreach (var lobe in lobes)
                        density = Mathf.Max(density, lobe.W - p.DistanceTo(new(lobe.X, lobe.Y, lobe.Z)));
                    float detail = noise.GetNoise3D(x, y, z);
                    density = Mathf.Min(density, p.Y + 0.36f) + 0.24f * detail;
                    pixels[y * width + x] = (byte)(255 * Mathf.SmoothStep(-0.095f, 0.16f, density));
                }
            slices.Add(Image.CreateFromData(width, height, false, Image.Format.R8, pixels));
        }
        var texture = new ImageTexture3D();
        var result = texture.Create(Image.Format.R8, width, height, depth, false, slices);
        foreach (var slice in slices) slice.Dispose();
        if (result != Error.Ok) GD.PushError($"Cloud volume creation failed: {result}");
        return texture;
    }
}
