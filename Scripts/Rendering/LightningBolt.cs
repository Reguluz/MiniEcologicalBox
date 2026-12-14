using Godot;

namespace InModifiedYear.Rendering;

internal static class LightningBolt
{
    // Emit one continuous ribbon per fork. NORMAL stores its 3D tangent,
    // allowing the shader to face both the core and corona towards the eye.
    public static ArrayMesh Build(Vector3 cloud, Vector3 ground, System.Random random)
    {
        using var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        int vertices = 0;
        float Signed() => random.NextSingle() * 2 - 1;
        void Branch(Vector3 from, Vector3 to, int level, float width)
        {
            int count = 64 >> level;
            var points = new Vector3[count + 1];
            points[0] = from;
            points[count] = to;
            for (int step = count; step > 1; step /= 2)
                for (int i = 0; i < count; i += step)
                {
                    float amplitude = from.DistanceTo(to) * 0.136f * step / count;
                    points[i + step / 2] = (points[i] + points[i + step]) * 0.5f
                        + new Vector3(Signed(), Signed() * 0.42f, Signed()) * amplitude;
                }
            int start = vertices;
            vertices += 2 * (count + 1);
            for (int i = 0; i <= count; i++)
            {
                var tangent = points[Mathf.Min(i + 1, count)] - points[Mathf.Max(0, i - 1)];
                float radius = width * (1 - (level == 0 ? 0.28f : 0.95f) * i / count);
                surface.SetNormal(tangent.Normalized());
                surface.SetUV(new(-1, radius));
                surface.AddVertex(points[i]);
                surface.SetUV(new(1, radius));
                surface.AddVertex(points[i]);
                if (i == 0) continue;
                int a = start + 2 * i - 2;
                surface.AddIndex(a); surface.AddIndex(a + 1); surface.AddIndex(a + 2);
                surface.AddIndex(a + 2); surface.AddIndex(a + 1); surface.AddIndex(a + 3);
            }
            if (level == 2) return;
            int forks = level == 0 ? 6 : 2;
            for (int i = 0; i < forks; i++)
            {
                Vector3 root = points[random.Next(count / 8, count * 3 / 4)];
                float reach = (root.Y - ground.Y) * (0.34f + 0.54f * random.NextSingle());
                var tip = root + new Vector3(Signed(), -0.83f, Signed()) * reach;
                Branch(root, tip, level + 1, width * 0.55f);
            }
        }
        Branch(cloud, ground, 0, 0.83f);
        return surface.Commit();
    }
}
