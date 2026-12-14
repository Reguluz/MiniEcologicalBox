using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using InModifiedYear.Ecology;
using InModifiedYear.Simulation;

namespace InModifiedYear.PicoBake;

// Single opaque glTF surface per state. The water replaces the submerged top
// surface so that transparency ordering cannot break the coast or the cutaway.
internal sealed class SpatialTerrain(SimulationSnapshot data, EcologySimulationSystem ecology)
{
    private const float Width = 0.64f;
    private readonly int _n = data.Resolution;
    private readonly List<Vector3> _vertices = [];
    private readonly List<Vector3> _normals = [];
    private readonly List<Color> _colors = [];
    private readonly List<int> _triangles = [];
    private readonly List<(Vector3 Point, float Radius)> _occupied = [];

    public ArrayMesh Build()
    {
        Surface();
        Cutaway();
        Populate();
        if (_vertices.Any(v => !v.IsFinite() || v.Y < 0 || v.Y >= 0.28f || Mathf.Max(Mathf.Abs(v.X), Mathf.Abs(v.Z)) > 0.321f))
            throw new InvalidOperationException("Invalid position in the spatial volume.");
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = _vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = _normals.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = _colors.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = _triangles.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        // glTF COLOR_0 uses linear RGB. Convert the palette once, leaving
        // the project's already-linear biota vertex data unmodified.
        mesh.SurfaceSetMaterial(0, new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true, VertexColorIsSrgb = false, Roughness = 0.82f
        });
        return mesh;
    }

    private static Color Ink(string hex) => new Color(hex).SrgbToLinear();
    private static float Smooth(float low, float high, float value) => Mathf.SmoothStep(low, high, value);
    private static float Level(float height) => Mathf.Clamp(0.048f + height * 0.0057f, 0.009f, 0.202f);

    private Color Tint(int i)
    {
        float depth = data.WaterDepth[i], temp = data.TemperatureC[i], moisture = data.SoilMoisture[i];
        int x = i % _n, z = i / _n;
        float patches = 0.5f + 0.25f * Mathf.Sin(0.31f * x + 0.44f * z) + 0.25f * Mathf.Cos(0.61f * x - 0.29f * z);
        float warmth = Smooth(7, 23, temp);
        var sand = Ink("b99c75").Lerp(Ink("efb967"), warmth);
        var meadow = Ink("7cb69b").Lerp(Ink("c2cf64"), warmth);
        var color = sand.Lerp(meadow, Smooth(0.08f, 0.40f, moisture + patches * 0.06f));
        color = color.Lerp(Ink("398862"), Smooth(0.36f, 0.78f, moisture));
        var rock = Ink("8a8e9b").Lerp(Ink("aa6343"), warmth);
        float stone = Mathf.Max(Smooth(14, 35, data.SlopeDegrees[i]), 1 - Smooth(0, 0.19f, data.SedimentHeight[i]));
        color = color.Lerp(rock, stone * 0.84f);
        color = color.Lerp(Ink("eefaff"), Smooth(0.008f, 0.19f, data.SnowHeight[i]));
        if (depth > 0.035f)
        {
            var shallows = Ink("75deda").Lerp(Ink("4dc6ad"), data.Salinity[i]);
            var sea = shallows.Lerp(Ink("247db2"), Smooth(0.35f, 6.5f, depth));
            color = Ink("cff9e6").Lerp(sea, Smooth(0, 0.34f, depth));
        }
        return color.Darkened(0.12f * patches);
    }

    private void Surface()
    {
        for (int z = 0; z < _n; z++)
        for (int x = 0; x < _n; x++)
        {
            int i = z * _n + x;
            float y = Level(data.SurfaceHeight[i] + data.WaterDepth[i]);
            _vertices.Add(new Vector3((x / (_n - 1f) - 0.5f) * Width, y, (z / (_n - 1f) - 0.5f) * Width));
            _normals.Add(Vector3.Zero);
            _colors.Add(Tint(i));
            if (x == 0 || z == 0) continue;
            int a = i - _n - 1, b = i - _n, d = i - 1;
            if ((x + z) % 2 == 0) { Face(a, b, i); Face(a, i, d); }
            else { Face(a, b, d); Face(b, i, d); }
        }
        for (int i = 0; i < _normals.Count; i++)
            _normals[i] = _normals[i].Normalized();

        void Face(int a, int b, int c)
        {
            var normal = (_vertices[c] - _vertices[a]).Cross(_vertices[b] - _vertices[a]);
            _normals[a] += normal;
            _normals[b] += normal;
            _normals[c] += normal;
            _triangles.AddRange([a, b, c]);
        }
    }

    private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color)
    {
        int index = _vertices.Count;
        var normal = (d - a).Cross(b - a).Normalized();
        if (normal == Vector3.Zero) normal = (c - b).Cross(b - a).Normalized();
        if (normal == Vector3.Zero) return;
        _vertices.AddRange([a, b, c, d]);
        for (int i = 0; i < 4; i++)
        {
            _normals.Add(normal);
            _colors.Add(color);
        }
        if (b != c) _triangles.AddRange([index, index + 1, index + 2]);
        if (d != a) _triangles.AddRange([index, index + 2, index + 3]);
    }

    private void Cutaway()
    {
        int last = _n - 1;
        int[] corners = [0, last, _n * _n - 1, _n * last, 0];
        Color[] strata = [Ink("62433e"), Ink("935942"), Ink("d59361"), Ink("a45d40"), Ink("e1b27b")];
        float[] levels = [0, 0.22f, 0.50f, 0.58f, 0.88f, 1];
        Vector3 Layer(int i, float t)
        {
            var p = _vertices[i];
            float fold = t == 1 ? 0 : 0.15f * Mathf.Sin(32 * p.X + 21 * p.Z) * Mathf.Sin(Mathf.Pi * t);
            p.Y = Level(data.SurfaceHeight[i]) * (t + fold);
            return p;
        }
        for (int side = 0; side < 4; side++)
        {
            int stride = (corners[side + 1] - corners[side]) / last;
            for (int i = corners[side]; i != corners[side + 1]; i += stride)
            {
                int j = i + stride;
                for (int k = 0; k < strata.Length; k++)
                    Quad(Layer(i, levels[k]), Layer(j, levels[k]), Layer(j, levels[k + 1]), Layer(i, levels[k + 1]), strata[k]);
                Quad(Layer(i, 1), Layer(j, 1), _vertices[j], _vertices[i], Ink("318ea5"));
            }
        }
        Quad(Layer(corners[0], 0), Layer(corners[3], 0), Layer(corners[2], 0), Layer(corners[1], 0), strata[0]);
    }

    private void Populate()
    {
        // Use a fixed sample order for each species so successive tutorial
        // frames keep their residents when the habitat still supports them.
        var candidates = Enumerable.Range(0, _n * _n).ToArray();
        int seed = 21;
        foreach (var habitat in ecology.Animals.Values)
        {
            var species = habitat.Species;
            var random = new Random(seed++);
            if (species.ProceduralModelId == "coastal_fish") continue;
            random.Shuffle(candidates);
            var model = LowPolyBiotaMeshFactory.Create(species);
            int count = Math.Min(ecology.ActiveFaunaCounts[species.Id], 2);
            foreach (int i in candidates)
            {
                if (count == 0) break;
                if (habitat.Hotspots.BinarySearch(i) < 0 || !Free(i, 0.024f)) continue;
                float lift = species.LocomotionId == "fly" ? 0.038f + 0.02f * random.NextSingle() : -0.0006f;
                float length = species.LocomotionId == "fly" ? 0.043f : 0.025f;
                Place(model, i, length, lift, random.NextSingle() * Mathf.Tau);
                count--;
            }
        }
        foreach (var stand in ecology.Plants.Values)
        {
            var species = stand.Species;
            var random = new Random(seed++);
            random.Shuffle(candidates);
            bool tree = species.InstancesPerCell == 1;
            var full = LowPolyBiotaMeshFactory.Create(species);
            using var distant = LowPolyBiotaMeshFactory.CreateDistantPlant(species, full.GetAabb());
            int count = 0;
            foreach (int i in candidates)
            {
                if (count >= (tree ? 48 : 90)) break;
                if (stand.Biomass[i] < species.VisibleThreshold || !Free(i, tree ? 0.011f : 0.005f)) continue;
                float length = (tree ? 0.024f : 0.009f) * (0.74f + random.NextSingle() * 0.53f);
                if (species.ProceduralModelId is "sea_buckthorn" or "saxoul") length *= 0.66f;
                var model = tree && count < 3 && _vertices.Count < 44000 ? full : distant;
                Place(model, i, length, -0.0005f, random.NextSingle() * Mathf.Tau);
                count++;
            }
        }
    }

    private bool Free(int i, float radius)
    {
        var p = _vertices[i];
        if (Mathf.Max(Mathf.Abs(p.X), Mathf.Abs(p.Z)) + radius * 1.3f >= Width / 2) return false;
        foreach (var (other, r) in _occupied)
            if (p.DistanceSquaredTo(other) < (r + radius) * (r + radius)) return false;
        _occupied.Add((p, radius));
        return true;
    }

    private void Place(Mesh mesh, int cell, float length, float lift, float yaw)
    {
        var bounds = mesh.GetAabb();
        float scale = length / bounds.Size[(int)bounds.Size.MaxAxisIndex()];
        var rotation = new Basis(Vector3.Up, yaw);
        var origin = _vertices[cell] + Vector3.Up * (lift - bounds.Position.Y * scale);
        using var arrays = mesh.SurfaceGetArrays(0);
        var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        var colors = arrays[(int)Mesh.ArrayType.Color].AsColorArray();
        int offset = _vertices.Count;
        for (int k = 0; k < vertices.Length; k++)
        {
            _vertices.Add(origin + rotation * vertices[k] * scale);
            _normals.Add(rotation * normals[k]);
            _colors.Add(colors[k]);
        }
        var indices = arrays[(int)Mesh.ArrayType.Index];
        if (indices.VariantType == Variant.Type.Nil)
            _triangles.AddRange(Enumerable.Range(offset, vertices.Length));
        else
            foreach (int index in indices.AsInt32Array()) _triangles.Add(offset + index);
        _colors[cell] = _colors[cell].Darkened(0.22f);
    }
}
