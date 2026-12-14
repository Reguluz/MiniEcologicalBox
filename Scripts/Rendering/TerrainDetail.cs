using System;
using System.Threading.Tasks;
using Godot;
using Rgb = System.Numerics.Vector3;

namespace InModifiedYear.Rendering;

internal static class TerrainDetail
{
    // Each surface owns two consecutive linear RGBA slices (see terrain_surface).
    private enum Surface { Sand, Loam, Turf, Mud, Scree, Rock, Snow }
    private const int Size = 512;
    private const int Area = Size * Size;
    private static int At(int x, int y) => (x & (Size - 1)) + (y & (Size - 1)) * Size;
    private static float Saturate(float x) => Math.Clamp(x, 0f, 1f);
    private static float Bevel(float x)
    {
        x = Saturate(x);
        return x * x * (3 - 2 * x);
    }

    private readonly record struct Finish(Rgb Low, Rgb Mid, Rgb High, float Roughness, float Relief);
    private static readonly Finish[] Finishes =
    [
        new(new(.48f,.30f,.14f), new(.77f,.59f,.34f), new(.98f,.85f,.61f), .82f, 2.3f),
        new(new(.09f,.040f,.023f), new(.265f,.123f,.061f), new(.49f,.28f,.137f), .82f, 1.6f),
        new(new(.055f,.13f,.044f), new(.157f,.37f,.095f), new(.425f,.645f,.165f), .91f, 1.2f),
        new(new(.07f,.088f,.054f), new(.175f,.195f,.098f), new(.39f,.36f,.19f), .53f, 1.7f),
        new(new(.105f,.085f,.072f), new(.32f,.285f,.25f), new(.60f,.54f,.44f), .82f, 1.75f),
        new(new(.105f,.14f,.17f), new(.32f,.383f,.408f), new(.565f,.63f,.63f), .72f, 1.7f),
        new(new(.41f,.57f,.735f), new(.89f,.932f,.968f), new(1f,1f,1f), .79f, 2.2f)
    ];

    public static Texture2DArray Create()
    {
        var pixels = new byte[Finishes.Length * 2][];
        // No Godot objects or shared RNG on worker threads.
        Parallel.For(0, Finishes.Length, i =>
        {
            var tile = new Tile((Surface)i);
            tile.Sculpt();
            tile.Scatter();
            tile.Bake(out pixels[2 * i], out pixels[2 * i + 1]);
        });

        var layers = new Godot.Collections.Array<Image>();
        var texture = new Texture2DArray();
        try
        {
            foreach (var data in pixels)
            {
                var image = Image.CreateFromData(Size, Size, false, Image.Format.Rgba8, data);
                layers.Add(image);
                var mip = image.GenerateMipmaps();
                if (mip != Error.Ok) throw new InvalidOperationException($"Terrain mips: {mip}");
            }
            var result = texture.CreateFromImages(layers);
            if (result != Error.Ok) throw new InvalidOperationException($"Terrain detail array: {result}");
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
        finally
        {
            foreach (var image in layers) image.Dispose();
        }
    }

    private sealed class Tile(Surface surface)
    {
        private readonly Random _random = new(1923 + 137 * (int)surface);
        private readonly float[] _noise = new float[Area];
        private readonly float[] _height = new float[Area];
        private readonly float[] _inlay = new float[Area];

        // All grids, including warped cell centers and stamps, wrap on the same torus.
        private float Noise(int x, int y, int span)
        {
            int u = x & -span, v = y & -span;
            float a = Bevel((float)(x - u) / span), b = Bevel((float)(y - v) / span);
            return float.Lerp(float.Lerp(_noise[At(u, v)], _noise[At(u + span, v)], a),
                float.Lerp(_noise[At(u, v + span)], _noise[At(u + span, v + span)], a), b);
        }

        private (float Radius, float Grade) Cells(float x, float y)
        {
            const int count = 16; // Half-metre tuft and soil spacing.
            x *= count / (float)Size;
            y *= count / (float)Size;
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            float first = 10, grade = 0;
            for (int j = iy - 1; j <= iy + 1; j++)
                for (int i = ix - 1; i <= ix + 1; i++)
                {
                    int k = At(i & (count - 1), j & (count - 1));
                    float dx = x - i - .5f + .84f * _noise[k], dy = y - j - .5f + .84f * _noise[k + 128];
                    float d = dx * dx + dy * dy;
                    if (d < first)
                    {
                        first = d;
                        grade = _noise[k + 256];
                    }
                }
            return (MathF.Sqrt(first), grade);
        }

        public void Sculpt()
        {
            for (int i = 0; i < Area; i++) _noise[i] = _random.NextSingle() - .5f;
            const float turn = MathF.Tau / Size;
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    float broad = Noise(x, y, 128), fold = Noise(x + 71, y + 43, 64);
                    float chip = Noise(x, y, 16), grit = Noise(x + 17, y, 4);
                    float warp = 32 * fold + 6 * chip + 1.8f * grit;
                    float u = x + .55f * warp + 12 * broad, v = y + warp;
                    float h = .5f + .23f * broad + .09f * chip;
                    switch (surface)
                    {
                        case Surface.Sand:
                            float wave = turn * (2 * x + 12 * v) + 4 * broad;
                            h += (.085f + .13f * fold) * (MathF.Sin(wave) - .31f * MathF.Sin(2 * wave))
                               + .082f * grit + .07f * chip;
                            break;
                        case Surface.Snow:
                            float drift = turn * (y * 7 - x) + 4 * broad + 1.8f * fold;
                            float lip = .5f + .5f * MathF.Sin(drift + .74f * MathF.Sin(drift));
                            h += (.14f + .18f * fold) * (lip - .5f) + .09f * Bevel((lip - .76f) * 5) * (.6f + fold)
                               + .08f * fold + .035f * grit;
                            break;
                        case Surface.Rock:
                            // Three inclined beds per 8 m. Broken seams follow
                            // the depositional grain, never closed Voronoi outlines.
                            float bed = turn * (3 * v + x) + 1.2f * fold;
                            float lamina = 5 * bed + .75f * chip;
                            float joint = MathF.Abs(MathF.Sin(turn * (u - y) + 2 * broad + .65f * chip));
                            float vein = 1 - Bevel(8 * joint);
                            float step = MathF.Sin(bed + .65f * MathF.Sin(bed));
                            h += .17f * step + .14f * fold + .11f * chip
                               + .046f * MathF.Sin(lamina) + .024f * MathF.Sin(lamina * 3)
                               - .18f * vein * Bevel(.6f + 2 * fold) + .063f * grit;
                            break;
                        case Surface.Scree:
                            // A friable base with separate embedded stones added in Scatter.
                            h += .15f * fold + .16f * chip + .14f * grit - .08f;
                            break;
                        case Surface.Turf:
                            var tuft = Cells(u, v);
                            h += .28f * (.38f - tuft.Radius) + .10f * tuft.Grade + .10f * grit - .085f;
                            break;
                        default:
                            var clod = Cells(u, v);
                            h += .22f * (.4f - clod.Radius) + .10f * clod.Grade + .15f * fold + .14f * grit;
                            if (surface == Surface.Mud)
                                h = Math.Max(.38f, h + .12f * fold + .08f * chip - .045f);
                            break;
                    }
                    _height[At(x, y)] = h;
                }
        }

        // Tapered blades in fans, twig fragments and rounded pebbles. Keep the
        // material mask of the highest stamp so stones don't inherit soil color.
        public void Scatter()
        {
            int count = surface switch
            {
                Surface.Turf => 840,
                Surface.Loam => 278,
                Surface.Scree => 685,
                Surface.Mud => 90,
                Surface.Sand => 65,
                _ => 0
            };
            float Rand() => _random.NextSingle();
            for (int n = 0; n < count; n++)
            {
                int x = _random.Next(Size), y = _random.Next(Size);
                bool grass = surface == Surface.Turf;
                bool twig = surface == Surface.Loam && Rand() < .11f;
                float angle = grass ? -1.2f + 2.3f * Noise(x, y, 64) + .55f * Rand() : Rand() * MathF.Tau;
                float baseHeight = _height[At(x, y)];
                int blades = grass ? 5 : 1;
                for (int b = 0; b < blades; b++)
                {
                    float a = angle + (b - 2) * .38f + Rand() * .25f;
                    float c = MathF.Cos(a), s = MathF.Sin(a);
                    // 64 texels per metre. Stones use half-lengths, blades start at the root.
                    float length = grass ? 13 + Rand() * 19 : twig ? 16 + Rand() * 19 : 4.8f + Rand() * 9.6f;
                    float width = grass ? 1.6f + 1.55f * Rand() : twig ? 1.55f : length * (.43f + .48f * Rand());
                    float rise = grass ? .10f + .13f * Rand() : twig ? .14f : .13f + .16f * Rand();
                    float top = grass ? Math.Min(.53f, baseHeight) : .40f + .12f * Rand();
                    // Inverse mapping leaves no holes in oblique blades.
                    float bend = grass ? (b - 2) * 1.7f : twig ? 1.25f : 0;
                    float pad = width + MathF.Abs(bend);
                    int rx = (int)(length * MathF.Abs(c) + pad * MathF.Abs(s));
                    int ry = (int)(length * MathF.Abs(s) + pad * MathF.Abs(c));
                    for (int j = -ry; j <= ry; j++)
                        for (int i = -rx; i <= rx; i++)
                        {
                            float t = (i * c + j * s) / length;
                            if (t > 1 || t < (grass || twig ? 0 : -1)) continue;
                            float offset = bend * (twig ? MathF.Sin(t * 6) : t * t);
                            float r = (j * c - i * s - offset) / width;
                            float profile = twig ? 1 - r * r : 1 - r * r - t * t;
                            if (surface == Surface.Scree)
                                profile -= .22f * MathF.Abs(r + .6f * t) + .08f * Noise(x+i, y+j, 4);
                            if (profile <= 0) continue;
                            int k = At(x + i, y + j);
                            float h = top + rise * MathF.Sqrt(profile) + (grass ? .12f * t : 0);
                            if (h <= _height[k]) continue;
                            _height[k] = h;
                            _inlay[k] = grass ? 0 : twig ? -1 : .5f + .5f * profile;
                        }
                }
            }
        }

        private float Neighbors(int x, int y, int r) => .25f * (_height[At(x - r, y)] + _height[At(x + r, y)]
            + _height[At(x, y - r)] + _height[At(x, y + r)]);

        public void Bake(out byte[] shape, out byte[] color)
        {
            var finish = Finishes[(int)surface];
            var eroded = new float[Area];
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    int k = At(x, y);
                    float h = _height[k];
                    float wear = Neighbors(x, y, 1) - h;
                    // Prefer cutting exposed edges over filling narrow fissures.
                    eroded[k] = h + (wear < 0 ? .65f : .39f) * wear + .034f * _noise[k];
                }
            eroded.CopyTo(_height, 0);
            shape = new byte[Area * 4];
            color = new byte[Area * 4];
            static byte Pack(float f) => (byte)(255 * Saturate(f) + .5f);
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    int k = At(x, y);
                    float h = _height[k];
                    float cavity = Saturate(1.25f * (Neighbors(x, y, 2) - h) + 1.12f * (Neighbors(x, y, 6) - h)
                        + .72f * (Neighbors(x, y, 17) - h));
                    float dx = _height[At(x - 1, y)] - _height[At(x + 1, y)];
                    float dy = _height[At(x, y - 1)] - _height[At(x, y + 1)];
                    dx += .46f * (_height[At(x - 3, y)] - _height[At(x + 3, y)])
                        + .16f * (_height[At(x - 8, y)] - _height[At(x + 8, y)]);
                    dy += .46f * (_height[At(x, y - 3)] - _height[At(x, y + 3)])
                        + .16f * (_height[At(x, y - 8)] - _height[At(x, y + 8)]);
                    shape[4 * k] = Pack(.5f + .5f * finish.Relief * dx);
                    shape[4 * k + 1] = Pack(.5f + .5f * finish.Relief * dy);
                    shape[4 * k + 2] = Pack(h);
                    shape[4 * k + 3] = Pack(1 - .75f * cavity);

                    float mineral = Noise(x + 95, y, 8) + .48f * _noise[k];
                    float tone = Saturate(.5f + 1.19f * (h - .5f) + .14f * mineral - .22f * cavity);
                    var rgb = tone < .5f ? Rgb.Lerp(finish.Low, finish.Mid, 2 * tone)
                                         : Rgb.Lerp(finish.Mid, finish.High, 2 * tone - 1);
                    if (_inlay[k] < 0) rgb *= new Rgb(.53f, .42f, .32f);
                    if (_inlay[k] > 0) rgb = Rgb.Lerp(rgb, new Rgb(.41f + .23f * mineral, .37f + .16f * mineral, .325f + .09f * mineral), .58f * _inlay[k]);
                    color[4 * k] = Pack(rgb.X);
                    color[4 * k + 1] = Pack(rgb.Y);
                    color[4 * k + 2] = Pack(rgb.Z);
                    color[4 * k + 3] = Pack(finish.Roughness + .22f * cavity + .18f * mineral
                        + (surface == Surface.Mud ? .9f : -.16f) * (h - .5f));
                }
        }
    }
}
