using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Data;

namespace InModifiedYear.Rendering;

public static class DioramaMeshBuilder
{
    // 1024 segments, with shared 32-bit indices and identical edge vertices on each skirt.
    public const int SurfaceSamples = 1025;
    private static readonly Aabb DisplacedBounds = new(new(-36, -12, -36), new(72, 48, 72));

    public static ArrayMesh BuildTerrainSurfaceMesh(int gridRes, float worldSize) =>
        BuildField(gridRes, worldSize, top: true, walls: false);

    public static ArrayMesh BuildStrataSkirtMesh(int gridRes, float worldSize, float baseThickness) =>
        BuildField(gridRes, worldSize, top: false, walls: true, baseThickness);

    public static ArrayMesh BuildWaterVolumeMesh(int gridRes, float worldSize) =>
        BuildField(gridRes, worldSize, top: true, walls: true);

    private static ArrayMesh BuildField(int n, float size, bool top, bool walls, float thickness = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(n, 2);
        int last = n - 1;
        float half = size * 0.5f;
        bool water = top && walls;
        var surface = new Surface();

        // Every field, including the duplicated corners, spans the physical domain, independently of solver resolution.
        void Point(int x, int z, Vector3 normal, Vector2 uv2, bool isTop = false)
        {
            var p = new Vector3(-half + x / (float)last * size, uv2.Y == 0 ? -thickness : 0,
                -half + z / (float)last * size);
            surface.Add(p, normal, new(x / (float)last, z / (float)last));
            if (walls) surface.Uv2.Add(uv2);
            if (water) surface.Colors.Add(isTop ? Godot.Colors.Red : Godot.Colors.Black);
        }

        if (top)
        {
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
                Point(x, z, Vector3.Up, new(x / (float)last, 1), true);

            // Keep neighbouring rows in the vertex cache while displacing
            // the grid. Only index order changes, including at partial tiles.
            const int tile = 8;
            for (int row = 0; row < last; row += tile)
            for (int col = 0; col < last; col += tile)
            for (int z = row; z < Math.Min(last, row + tile); z++)
            for (int x = col; x < Math.Min(last, col + tile); x++)
            {
                int i = z * n + x;
                surface.Quad(i, i + 1, i + n + 1, i + n);
            }
        }

        if (walls)
        {
            void Wall(int x, int z, int dx, int dz, Vector3 normal)
            {
                for (int col = 0; col < n; col++, x += dx, z += dz)
                {
                    int i = surface.Count;
                    float u = col / (float)last;
                    Point(x, z, normal, new(u, 0));
                    Point(x, z, normal, new(u, 1));
                    if (col < last)
                        surface.Quad(i, i + 2, i + 3, i + 1);
                }
            }

            Wall(0, 0, 1, 0, Vector3.Forward);
            Wall(last, 0, 0, 1, Vector3.Right);
            Wall(last, last, -1, 0, Vector3.Back);
            Wall(0, last, 0, -1, Vector3.Left);
            if (!water)
            {
                int i = surface.Count;
                Point(0, 0, Vector3.Down, Vector2.Zero);
                Point(0, last, Vector3.Down, Vector2.Zero);
                Point(last, last, Vector3.Down, Vector2.Zero);
                Point(last, 0, Vector3.Down, Vector2.Zero);
                surface.Quad(i, i + 1, i + 2, i + 3);
            }
        }

        var mesh = new ArrayMesh { CustomAabb = DisplacedBounds };
        surface.AppendTo(mesh);
        return mesh;
    }

    public static ArrayMesh BuildWoodenTrayMesh(DioramaConfig config, ContainerStyleDefinition style)
    {
        float inner = config.WorldSize * 0.5f;
        float outer = inner + style.RimWidth;
        float seat = -config.BaseThickness;
        float bottom = seat - style.PlinthThickness;
        float lip = style.RimWidth > 0 ? style.RimLipHeight : 0;
        float bevel = Mathf.Min(0.19f, Mathf.Min(style.RimWidth, style.PlinthThickness) * 0.32f);
        float insideBevel = Mathf.Min(bevel, lip * 0.5f);
        var wood = new Surface();
        var liner = new Surface();

        // Sweep a bevelled cross section around the tray, sharing the mitres at each corner.
        Vector3[] corners = [new(-1, 0, -1), new(1, 0, -1), new(1, 0, 1), new(-1, 0, 1)];
        void Band(float radiusA, float yA, float radiusB, float yB)
        {
            if (radiusA == radiusB && yA == yB) return;
            for (int i = 0; i < 4; i++)
            {
                Vector3 a = corners[i], b = corners[(i + 1) % 4];
                wood.Face(a * radiusA + Vector3.Up * yA, b * radiusA + Vector3.Up * yA,
                    b * radiusB + Vector3.Up * yB, a * radiusB + Vector3.Up * yB);
            }
        }

        float rim = seat + lip;
        Band(outer - bevel, bottom, outer, bottom + bevel);
        Band(outer, bottom + bevel, outer, rim - bevel);
        Band(outer, rim - bevel, outer - bevel, rim);
        Band(outer - bevel, rim, inner + insideBevel, rim);
        Band(inner + insideBevel, rim, inner, rim - insideBevel);
        Band(inner, rim - insideBevel, inner, seat);
        Vector3 Foot(int i) => corners[i] * (outer - bevel) + Vector3.Up * bottom;
        Vector3 Seat(int i) => corners[i] * inner + Vector3.Up * seat;
        wood.Face(Foot(3), Foot(2), Foot(1), Foot(0));
        liner.Face(Seat(0), Seat(1), Seat(2), Seat(3));

        var mesh = new ArrayMesh();
        wood.AppendTo(mesh);
        liner.AppendTo(mesh);
        var finish = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/Spatial/beechwood.gdshader") };
        finish.SetShaderParameter("wood", style.WoodAlbedo);
        finish.SetShaderParameter("polish", style.Roughness);
        mesh.SurfaceSetMaterial(0, finish);
        mesh.SurfaceSetMaterial(1, new StandardMaterial3D
        {
            AlbedoColor = style.InnerLinerAlbedo, Roughness = style.Roughness
        });
        return mesh;
    }

    private sealed class Surface
    {
        private readonly List<Vector3> _positions = new();
        private readonly List<Vector3> _normals = new();
        private readonly List<Vector2> _uv = new();
        private readonly List<int> _indices = new();
        public readonly List<Vector2> Uv2 = new();
        public readonly List<Color> Colors = new();
        public int Count => _positions.Count;

        public void Add(Vector3 point, Vector3 normal, Vector2 uv)
        {
            _positions.Add(point);
            _normals.Add(normal);
            _uv.Add(uv);
        }

        public void Quad(int a, int b, int c, int d)
        {
            _indices.Add(a); _indices.Add(b); _indices.Add(c);
            _indices.Add(a); _indices.Add(c); _indices.Add(d);
        }

        public void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int i = Count;
            Vector3 normal = (d - a).Cross(b - a).Normalized();
            float u = a.DistanceTo(b) * 0.018f, v = a.DistanceTo(d) * 0.4f;
            Add(a, normal, Vector2.Zero);
            Add(b, normal, new(u, 0));
            Add(c, normal, new(u, v));
            Add(d, normal, new(0, v));
            Quad(i, i + 1, i + 2, i + 3);
        }

        public void AppendTo(ArrayMesh mesh)
        {
            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = _positions.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = _normals.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = _uv.ToArray();
            if (Uv2.Count > 0) arrays[(int)Mesh.ArrayType.TexUV2] = Uv2.ToArray();
            if (Colors.Count > 0) arrays[(int)Mesh.ArrayType.Color] = Colors.ToArray();
            arrays[(int)Mesh.ArrayType.Index] = _indices.ToArray();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        }
    }
}
