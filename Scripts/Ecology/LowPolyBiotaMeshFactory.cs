using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Data;

namespace InModifiedYear.Ecology;

public static class LowPolyBiotaMeshFactory
{
    public static Mesh Create(SpeciesDefinition species)
    {
        if (species.CustomMesh != null) return species.CustomMesh;
        var model = new Model(species);
        switch (species.ProceduralModelId)
        {
            case "reed": model.Reed(); break;
            case "mangrove": model.Mangrove(); break;
            case "sea_buckthorn": model.SeaBuckthorn(); break;
            case "beech": model.Broadleaf(false); break;
            case "emergent": model.Umbrella(false); break;
            case "acacia": model.Umbrella(true); break;
            case "palm": model.Palm(false); break;
            case "date_palm": model.Palm(true); break;
            case "saguaro": model.Cactus(); break;
            case "spruce": model.Spruce(); break;
            case "seagull": model.Soar(false); break;
            case "sky_eagle": model.Soar(true); break;
            case "coastal_fish": model.Swimmer(false); break;
            case "sea_otter": model.Swimmer(true); break;
            case "desert_grass":
            case "meadow_grass":
            case "moss":
            case "kobresia":
            case "edelweiss": model.GroundCover(species); break;
            case "saxoul": model.Saxoul(); break;
            case "populus": model.Broadleaf(true); break;
            case "egret": model.Egret(); break;
            case "sika_deer": model.Deer(); break;
            case "blue_sheep": model.Sheep(); break;
            case "corsac_fox": model.Fox(); break;
            default:
                GD.PushWarning($"Unknown model {species.ProceduralModelId} for {species.Id}.");
                if (species.CategoryId == "plant") model.Reed();
                else model.Fox();
                break;
        }
        return model.Build();
    }

    internal static Mesh CreateDistantPlant(SpeciesDefinition species, Aabb bounds, bool far = false)
    {
        var model = new Model(species);
        model.DistantPlant(species, bounds, far);
        return model.Build();
    }

    // Decorative submerged meshes, independent of the monitored populations.
    internal enum ReefKind { Eelgrass, Coral, Turtle }

    internal static Mesh ReefMesh(ReefKind kind)
    {
        var model = new Model();
        switch (kind)
        {
            case ReefKind.Eelgrass: model.Eelgrass(); break;
            case ReefKind.Coral: model.Coral(); break;
            case ReefKind.Turtle: model.Turtle(); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
        return model.Build();
    }

    // Local +X is forward. UV carries the neck and alternating leg weights for the animal poses.
    private sealed class Model(SpeciesDefinition? species = null)
    {
        private readonly Color _main = species?.PrimaryColor.SrgbToLinear() ?? Colors.White;
        private readonly Color _second = species?.SecondaryColor.SrgbToLinear() ?? Colors.White;
        private readonly Color _accent = species?.AccentColor.SrgbToLinear() ?? Colors.White;
        private static readonly Color Ink = new Color("201916").SrgbToLinear();
        private readonly List<Vector3> _points = [];
        private readonly List<Vector3> _normals = [];
        private readonly List<Color> _colors = [];
        private readonly List<Vector2> _motion = [];
        private Vector2 _weights;

        public ArrayMesh Build()
        {
            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = _points.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = _normals.ToArray();
            arrays[(int)Mesh.ArrayType.Color] = _colors.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = _motion.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return mesh;
        }

        private static Vector3 Radial(float angle) => new(MathF.Cos(angle), 0, MathF.Sin(angle));

        private void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 inside, Color color)
        {
            // Godot triangles face clockwise. Duplicate vertices to retain the cut facets.
            var normal = (c - a).Cross(b - a);
            if (normal.LengthSquared() < 1e-18f) return;
            if (normal.Dot(a - inside) < 0)
            {
                (b, c) = (c, b);
                normal = -normal;
            }
            normal = normal.Normalized();
            _points.Add(a);
            _points.Add(b);
            _points.Add(c);
            for (int i = 0; i < 3; i++)
            {
                _normals.Add(normal);
                _colors.Add(color);
                _motion.Add(_weights);
            }
        }

        private void Stem(Vector3 a, Vector3 b, float r, float tip, Color color, int sides = 5)
        {
            var axis = (b - a).Normalized();
            var u = axis.Cross(MathF.Abs(axis.Y) < 0.9f ? Vector3.Up : Vector3.Right).Normalized();
            var v = axis.Cross(u);
            Vector3 Rim(int i) => u * MathF.Cos(i * Mathf.Tau / sides) + v * MathF.Sin(i * Mathf.Tau / sides);
            var center = (a + b) * 0.5f;
            for (int i = 0; i < sides; i++)
            {
                var p = Rim(i);
                var q = Rim(i + 1);
                Face(a + p * r, a + q * r, b + p * tip, center, color);
                Face(a, a + p * r, a + q * r, center, color);
                if (tip == 0) continue;
                Face(b + p * tip, a + q * r, b + q * tip, center, color);
                Face(b, b + p * tip, b + q * tip, center, color);
            }
        }

        // Stagger the two belts so silhouettes and crown facets vary with viewing angle.
        private void Lobe(Vector3 center, Vector3 radii, Color color, int sides = 7, float tilt = 0)
        {
            Vector3 Point(Vector3 v) => center + (v * radii).Rotated(Vector3.Back, tilt);
            Vector3 Belt(int i, int side) => Point(Radial((i + side * 0.2f) * Mathf.Tau / sides) * 0.92f
                + Vector3.Up * (0.42f * side));
            for (int i = 0; i < sides; i++)
            {
                var a = Belt(i, -1);
                var b = Belt(i + 1, -1);
                var c = Belt(i, 1);
                var d = Belt(i + 1, 1);
                Face(a, b, Point(Vector3.Down), center, color);
                Face(a, b, c, center, color);
                Face(b, c, d, center, color);
                Face(c, d, Point(Vector3.Up), center, color);
            }
        }

        private void Blade(Vector3 root, Vector3 direction, float width, Color color)
        {
            var middle = root + direction * 0.46f;
            var edge = direction.Cross(Vector3.Up).Normalized() * width;
            var fold = edge.Cross(direction).Normalized() * (width * 0.44f);
            var tip = root + direction;
            foreach (int side in new[] { -1, 1 })
            {
                var ridge = middle + fold * side;
                Face(root, middle - edge, ridge, middle, color);
                Face(root, ridge, middle + edge, middle, color);
                Face(tip, middle - edge, ridge, middle, color);
                Face(tip, ridge, middle + edge, middle, color);
            }
        }

        // Outer stands need a silhouette and canopy facets at a few pixels
        // wide. Keep the source mesh's height and footprint in physical units.
        public void DistantPlant(SpeciesDefinition species, Aabb bounds, bool far = false)
        {
            float h = bounds.End.Y;
            float radius = (bounds.Size.X + bounds.Size.Z) * 0.22f;
            if (species.InstancesPerCell > 1)
            {
                for (int i = 0; i < 3; i++)
                {
                    var tip = Radial(2.1f * i);
                    var side = tip.Cross(Vector3.Up) * radius * 0.58f;
                    Face(-side, side, tip * radius + Vector3.Up * (h * (1 - 0.14f * i)),
                        Vector3.Down, i == 0 ? _second : _main);
                }
                return;
            }

            string id = species.ProceduralModelId;
            bool spire = id == "spruce";
            bool flat = id is "acacia" or "palm" or "date_palm";
            float waist = h * (spire ? 0.32f : flat ? 0.85f : id == "emergent" ? 0.74f : 0.64f);
            if (!far)
            {
                if (id == "saguaro")
                {
                    Stem(Vector3.Down * 0.06f, Vector3.Up*h, 0.13f, 0.1f, _main, 5);
                    for (int i = 0; i < 3; i++)
                    {
                        var joint = Vector3.Up * (0.35f + 0.17f*i);
                        var arm = joint + Radial(2.65f*i) * (0.31f+0.04f*i) + Vector3.Up*0.12f;
                        Stem(joint, arm, 0.09f, 0.078f, _main, 3);
                        Stem(arm, arm + Vector3.Up*(0.49f-i*0.073f), 0.08f, 0.067f, _main, 3);
                    }
                    return;
                }
                Stem(Vector3.Down * 0.06f, Vector3.Up * waist, radius * 0.14f, 0.026f, _second, 4);
                if (id is "palm" or "date_palm")
                {
                    for (int j = 0; j < 8; j++)
                    {
                        var dir = Radial(j*2.4f);
                        var arch = dir * (radius * 0.48f) + Vector3.Up * (h * (0.92f+j%3*0.04f));
                        var side = dir.Cross(Vector3.Up) * (radius * 0.22f);
                        var bud = Vector3.Up * waist;
                        var tip = dir * radius + Vector3.Up * (h * (0.64f+j%4*0.08f));
                        var color = _main.Lerp(_accent, j*0.075f);
                        foreach (var inside in new[] { Vector3.Zero, Vector3.Up * (h*2) })
                        {
                            Face(bud, arch-side, arch+side, inside, color);
                            Face(tip, arch-side, arch+side, inside, color);
                        }
                    }
                }
                else if (spire)
                {
                    for (int j = 0; j < 3; j++)
                        Stem(Vector3.Up * (h * (0.17f+j*0.26f)), Vector3.Up * (h * (0.61f+j*0.195f)),
                            radius * (1-j*0.26f), 0, _main.Lerp(_accent, j*0.16f), 5);
                }
                else
                {
                    for (int j = 0; j < 3; j++)
                    {
                        var center = Vector3.Up * (waist + (j-1)*0.055f*h) + Radial(j*2.1f)*radius*0.44f;
                        Lobe(center, new(radius*0.69f, h*(flat ? 0.095f : id == "emergent" ? 0.20f : 0.29f), radius*0.68f),
                            _main.Lerp(_accent, j*0.21f), 4);
                    }
                }
                return;
            }
            // At silhouette distance the UV channel carries each crown's
            // own root offset. Never scale an individual tree sideways.
            for (int j = 0; j < 3; j++)
            {
                var offset = j == 0 ? Vector3.Zero : Radial(j*2.45f) * (0.52f + 0.94f*radius);
                _weights = new(offset.X, offset.Z);
                float size = 1 - j * 0.13f;
                var center = Vector3.Up * (waist*size);
                if (flat)
                    Stem(Vector3.Down * 0.05f, center, radius*0.11f, 0, _second, 3);
                for (int i = 0; i < 4; i++)
                {
                    var a = center + radius*size*Radial(i*Mathf.Pi*0.5f);
                    var b = center + radius*size*Radial((i+1)*Mathf.Pi*0.5f);
                    Face(a,b,Vector3.Up*(h*size),center,_main.Lerp(_accent, j*0.16f));
                    Face(a,b,Vector3.Up*(h*size*(flat ? 0.62f : 0.0f)),center,_main.Darkened(0.24f));
                }
            }
        }

        public void Eelgrass()
        {
            var dark = new Color("157450").SrgbToLinear();
            var light = new Color("a2d756").SrgbToLinear();
            for (int i = 0; i < 15; i++)
            {
                var d = Radial(i * 2.4f);
                var root = d * (0.018f * i) + Vector3.Down * 0.045f;
                var tip = d * (0.08f + i * 0.012f) + Vector3.Up * (0.61f - i * 0.025f);
                Blade(root, tip, 0.036f, dark.Lerp(light, (i * 7 % 15) * 0.054f));
            }
        }

        public void Coral()
        {
            var baseColor = new Color("dc4965").SrgbToLinear();
            var tips = new Color("ffbd67").SrgbToLinear();
            for (int i = 0; i < 7; i++)
            {
                var d = Radial(i * 2.4f);
                var fork = d * (0.045f * i) + Vector3.Up * (0.29f - i * 0.018f);
                Stem(Vector3.Down * 0.05f, fork, 0.065f, 0.035f, baseColor, 4);
                foreach (int side in new[] { -1, 1 })
                {
                    var end = fork + Vector3.Up * (0.2f - 0.012f * i + side * 0.023f)
                        + d.Rotated(Vector3.Up, side) * 0.16f;
                    Stem(fork, end, 0.042f, 0.023f, baseColor.Lerp(tips, 0.38f), 4);
                    Stem(end, end + Vector3.Up * 0.075f, 0.024f, 0.013f, tips, 4);
                }
            }
        }

        public void Turtle()
        {
            var skin = new Color("82ae71").SrgbToLinear();
            var shell = new Color("57482c").SrgbToLinear();
            var amber = new Color("ca913c").SrgbToLinear();
            Lobe(Vector3.Zero, new(0.47f, 0.14f, 0.345f), shell, 10);
            Lobe(Vector3.Down * 0.04f, new(0.46f, 0.08f, 0.35f), new Color("ffdb97").SrgbToLinear(), 10);
            Lobe(Vector3.Up * 0.117f, new(0.23f, 0.062f, 0.17f), amber);
            for (int i = 0; i < 8; i++)
                Lobe(Radial(i * Mathf.Pi / 4) * new Vector3(0.295f, 0, 0.205f) + Vector3.Up * 0.079f,
                    new(0.135f, 0.043f, 0.102f), amber.Darkened(0.12f * (i % 3)), 6);
            Lobe(new(0.46f, 0.02f, 0), new(0.18f, 0.102f, 0.12f), skin);
            foreach (int side in new[] { -1, 1 })
            {
                Lobe(new(0.54f, 0.055f, side * 0.084f), Vector3.One * 0.027f, Ink);
                Lobe(new(-0.34f, -0.045f, side * 0.21f), new(0.17f, 0.039f, 0.096f), skin);
                _weights = Vector2.Right;
                Lobe(new(0.205f, -0.042f, side * 0.413f), new(0.12f, 0.044f, 0.305f), skin, 8);
                _weights = Vector2.Zero;
            }
        }

        public void Reed()
        {
            for (int i = 0; i < 3; i++)
            {
                var dir = Radial(i * 2.4f);
                var knee = dir * 0.067f + Vector3.Up * 0.27f;
                var tip = dir * 0.13f + Vector3.Up * (0.43f + i * 0.07f);
                Stem(dir * 0.035f + Vector3.Down * 0.05f, knee, 0.019f, 0.014f, _second, 4);
                Stem(knee, tip, 0.014f, 0.01f, _main, 4);
                Blade(knee * 0.42f, dir * 0.17f + Vector3.Up * 0.24f, 0.04f, _main);
                Lobe(tip + Vector3.Up * 0.054f, new(0.034f, 0.105f, 0.035f), _accent, 5, -dir.X * 0.28f);
            }
        }

        public void Mangrove()
        {
            for (int i = 0; i < 7; i++)
            {
                var dir = Radial(i * 2.4f);
                var knee = dir * 0.22f + Vector3.Up * (0.37f + i % 3 * 0.045f);
                Stem(Vector3.Up * 0.59f, knee, 0.056f, 0.037f, _second);
                Stem(knee, dir * (0.31f + i % 2 * 0.09f) + Vector3.Down * 0.10f, 0.039f, 0.022f, _second);
            }
            Stem(new(0, 0.34f, 0), new(0, 0.95f, 0), 0.085f, 0.064f, _second);
            for (int i = 0; i < 4; i++)
            {
                var p = Radial(i * 1.6f) * 0.26f + Vector3.Up * (0.87f + i * 0.055f);
                Stem(new(0, 0.59f, 0), p, 0.052f, 0.027f, _second);
                Lobe(p, new(0.36f, 0.255f, 0.32f), _main.Lerp(_accent, i * 0.16f));
            }
            Lobe(new(0, 1.1f, 0), new(0.41f, 0.27f, 0.4f), _main.Lerp(_accent, 0.65f));
        }

        public void Umbrella(bool dry)
        {
            var knee = new Vector3(dry ? -0.17f : 0.07f, dry ? 0.46f : 0.88f, 0.04f);
            var fork = new Vector3(0.08f, dry ? 0.86f : 1.81f, -0.06f);
            float girth = dry ? 0.065f : 0.15f;
            Stem(Vector3.Down * 0.11f, knee, girth, girth * 0.78f, _second, 6);
            Stem(knee, fork, girth * 0.83f, girth * 0.49f, _second);
            for (int i = 0; i < 6; i++)
            {
                var axis = Radial(i * 2.4f);
                if (!dry)
                {
                    var foot = axis * (0.43f + 0.06f * (i % 3)) - Vector3.Up * 0.08f;
                    var side = axis.Cross(Vector3.Up) * 0.11f;
                    var center = foot * 0.4f + knee * 0.25f;
                    Face(side, foot, knee, center, _second);
                    Face(-side, foot, knee, center, _second.Darkened(0.19f));
                }
                var elbow = knee.Lerp(fork, 0.78f) + axis * (0.30f + 0.05f * (i % 2));
                var crown = fork + axis * (0.64f + 0.12f * (i % 2))
                    + Vector3.Up * (dry ? 0.42f + 0.026f * i : 0.22f + 0.11f * i);
                Stem(knee.Lerp(fork, 0.42f), elbow, girth * 0.61f, girth * 0.39f, _second, 4);
                Stem(elbow, crown, girth * 0.42f, 0.02f, _second, 4);
                Lobe(crown, dry ? new(0.56f, 0.135f, 0.52f) : new(0.68f, 0.37f, 0.6f),
                    _main.Lerp(_accent, i * 0.085f), 6, 0.085f * (i % 3 - 1));
            }
            Lobe(fork + Vector3.Up * (dry ? 0.57f : 0.87f),
                dry ? new(0.72f, 0.15f, 0.7f) : new(0.89f, 0.48f, 0.79f), _main.Lerp(_accent, 0.33f));
        }

        public void Palm(bool date)
        {
            var knee = new Vector3(0.2f, 0.81f, 0);
            var bud = new Vector3(0.24f, date ? 1.47f : 1.97f, 0.06f);
            Stem(Vector3.Down * 0.08f, knee, 0.1f, 0.062f, _second, 6);
            Stem(knee, bud, 0.065f, 0.082f, _second, 6);
            for (int i = 0; i < 11; i++)
            {
                var d = Radial(i * 2.4f);
                var side = d.Cross(Vector3.Up);
                var arch = bud + d * 0.39f + Vector3.Up * (0.13f + 0.043f * i);
                var end = bud + d * (0.96f - i * 0.024f) + Vector3.Up * (0.105f * i - 0.41f);
                var color = _main.Lerp(_accent, i * 0.067f);
                Blade(bud, arch-bud, 0.075f, color);
                Blade(arch, end-arch, 0.065f, color);
                for (int j = 0; j < 4; j++)
                {
                    var rib = arch.Lerp(end, j * 0.22f);
                    for (int sign = -1; sign <= 1; sign += 2)
                        Blade(rib, (0.19f*d + 0.18f*side*sign - Vector3.Up*0.13f) * (1-j*0.12f),
                            0.048f, color.Darkened(j * 0.055f));
                }
                if (date && i % 3 == 0)
                    Lobe(bud + d * 0.13f - Vector3.Up * 0.1f, new(0.068f,0.14f,0.065f),
                        _second.Lerp(_accent, 0.4f), 4);
            }
        }

        public void Cactus()
        {
            void Column(Vector3 root, float length, float width)
            {
                var tip = root + Vector3.Up * length;
                Stem(root, tip, width, width * 0.93f, _main, 8);
                Lobe(tip, Vector3.One * width, _main, 7);
            }
            Column(Vector3.Down * 0.09f, 1.55f, 0.13f);
            for (int i = 0; i < 3; i++)
            {
                var joint = Vector3.Up * (0.35f + i * 0.17f);
                var elbow = joint + Radial(2.65f*i) * (0.31f+0.04f*i) + Vector3.Up * 0.12f;
                Stem(joint, elbow, 0.09f, 0.085f, _main, 6);
                Column(elbow - Vector3.Up * 0.04f, 0.49f - i*0.073f, 0.082f);
            }
            Lobe(new(0.04f, 1.59f, 0), new(0.07f,0.049f,0.06f), _accent, 5);
        }

        public void Broadleaf(bool poplar)
        {
            float bend = poplar ? 0.16f : 0.052f;
            Vector3 elbow = new(-bend, 0.5f, 0.04f);
            Stem(new(0, -0.09f, 0), elbow, poplar ? 0.135f : 0.09f, 0.071f, _second, 7);
            Stem(elbow, new(bend, 1.26f, 0), 0.084f, 0.047f, _second, 6);
            for (int i = 0; i < 5; i++)
            {
                var dir = Radial(i * 2.4f);
                var fork = elbow + dir * 0.24f + Vector3.Up * (0.21f + i * 0.08f);
                var top = dir * (poplar ? 0.30f : 0.39f) + Vector3.Up * (0.95f + i * 0.095f);
                Stem(elbow, fork, 0.052f, 0.039f, _second);
                Stem(fork, top, 0.042f, 0.021f, _second);
                var color = _main.Lerp(_accent, poplar ? (i == 1 || i == 3 ? 0.9f : 0.04f) : i == 1 ? 0.8f : i * 0.078f);
                Lobe(top, poplar ? new(0.26f, 0.32f, 0.26f) : new(0.39f, 0.38f, 0.36f), color);
            }
            Lobe(new(bend, 1.41f, 0), new(0.35f, 0.38f, 0.36f), _main.Lightened(0.08f), 8);
        }

        public void Spruce()
        {
            Stem(new(0, -0.08f, 0), new(0, 1.63f, 0), 0.085f, 0.026f, _second);
            for (int i = 0; i < 6; i++)
            {
                float y = 0.29f + i * 0.32f;
                float radius = 0.52f - i * 0.068f;
                var top = Vector3.Up * (y + 0.82f - i * 0.035f);
                var hub = Vector3.Up * (y + 0.11f);
                Vector3 Skirt(int j) => Radial(i + j * Mathf.Tau / 12) * radius * (1 - j%2 * 0.33f)
                    + Vector3.Up * (y + j%2 * 0.13f);
                for (int j = 0; j < 12; j++)
                {
                    var green = _main.Lerp(_accent, i * 0.115f + j%2 * 0.11f);
                    Face(Skirt(j), Skirt(j+1), top, hub, green);
                    Face(Skirt(j), Skirt(j+1), Vector3.Up*y, hub, _main.Darkened(0.24f));
                }
            }
        }

        public void GroundCover(SpeciesDefinition species)
        {
            bool cushion = species.ProceduralModelId is "kobresia" or "moss";
            bool daisy = species.ProceduralModelId == "edelweiss";
            bool dry = species.ProceduralModelId == "desert_grass";
            // Scatter low rosettes over an open footprint. The gaps show the
            // actual ground (including snow) instead of a solid polygon skirt.
            int shoots = cushion ? 13 : daisy ? 1 : dry ? 4 : 7;
            for (int i = 0; i < shoots; i++)
            {
                var root = Radial(i * 2.4f) * (MathF.Sqrt(i / (float)shoots) * (dry ? 0.107f : 0.163f));
                root.Y = -0.006f;
                for (int j = 0; j < (daisy ? 10 : 5); j++)
                {
                    var dir = Radial(i * 1.79f + j * 2.4f);
                    float f = (i * 7 + j * 3) % 11 / 10f;
                    float height = cushion ? 0.034f + 0.046f * f : daisy ? 0.05f :
                        dry ? 0.13f + 0.28f * f : 0.07f + 0.09f * f;
                    float span = (cushion ? 0.081f : 0.128f) * (1 - 0.65f * f);
                    var color = daisy ? _second : _second.Lerp(_main, f);
                    if (dry && j == 3) color = _accent;
                    Blade(root, dir * span + Vector3.Up * height, daisy ? 0.021f : dry ? 0.015f : 0.012f, color);
                }
            }
            if (cushion || dry) return;
            for (int i = 0; i < (daisy ? 1 : 3); i++)
            {
                var stem = daisy ? Vector3.Zero : Radial(i * 2.4f) * (0.048f + i * 0.04f);
                var head = stem + Radial(i * 1.7f) * 0.022f + Vector3.Up * (0.144f + 0.023f * i);
                Stem(stem + Vector3.Down * 0.004f, head, 0.004f, 0.002f, _second, 3);
                int petals = daisy ? 8 : 5;
                for (int j = 0; j < petals; j++)
                {
                    float length = daisy ? 0.046f + 0.026f * (j % 2) : 0.035f;
                    Blade(head, Radial(j * Mathf.Tau / petals) * length + Vector3.Up * 0.012f,
                        0.012f, daisy ? _main : _accent);
                }
                Lobe(head + Vector3.Up * 0.008f, new(0.013f, 0.008f, 0.013f),
                    daisy ? _accent : new(1, 0.52f, 0.04f), 4);
            }
        }

        public void SeaBuckthorn()
        {
            for (int i = 0; i < 5; i++)
            {
                var dir = Radial(i * 2.4f);
                var crown = dir * 0.16f + Vector3.Up * (0.29f + i * 0.045f);
                Stem(dir * 0.026f + Vector3.Down * 0.05f, crown, 0.031f, 0.014f, _second, 4);
                Lobe(crown, new(0.21f, 0.19f, 0.21f), _main.Lightened(i * 0.026f), 6);
                var cluster = crown + dir * 0.155f + Vector3.Up * 0.075f;
                for (int j = 0; j < 3; j++)
                {
                    var berry = cluster + Radial(j * Mathf.Tau / 3) * 0.042f + Vector3.Up * (j * 0.027f);
                    Lobe(berry, new(0.038f, 0.046f, 0.038f), _accent, 4);
                }
            }
            Lobe(new(0, 0.48f, 0), new(0.21f, 0.21f, 0.23f), _main.Lightened(0.12f), 6);
        }

        public void Saxoul()
        {
            Vector3 bend = new(0.077f, 0.17f, -0.038f);
            Stem(new(0, -0.05f, 0), bend, 0.058f, 0.041f, _second);
            for (int i = 0; i < 6; i++)
            {
                var dir = Radial(i * 2.4f);
                var elbow = dir * 0.15f + Vector3.Up * (0.21f + i * 0.04f);
                var fork = dir * 0.245f + Vector3.Up * (0.34f + i * 0.039f);
                Stem(bend, elbow, 0.033f, 0.022f, _second, 4);
                Stem(elbow, fork, 0.024f, 0.015f, _second, 4);
                for (int j = 0; j < 4; j++)
                    Stem(fork, fork + Radial(j * 1.66f) * 0.097f + Vector3.Up * (0.11f + j * 0.036f),
                        0.03f, 0, j == 2 ? _accent : _main, 4);
            }
        }

        private void Eyes(Vector3 center, float width, float size)
        {
            foreach (int side in new[] { -1, 1 })
                Lobe(center + Vector3.Back * (width * side), Vector3.One * size, Ink, 5);
        }

        public void Swimmer(bool otter)
        {
            Lobe(new(0, 0.075f, 0), new(0.18f, 0.065f, 0.055f), _main);
            Lobe(new(0.135f, 0.095f, 0), new(0.064f, 0.053f, 0.051f), _second);
            Eyes(new(0.158f, 0.11f, 0), 0.039f, 0.009f);
            if (otter)
                Stem(new(-0.12f, 0.07f, 0), new(-0.33f, 0.03f, 0), 0.04f, 0.009f, _main);
            else
                foreach (int side in new[] { -1, 1 })
                    Stem(new(-0.11f, 0.07f, 0), new(-0.25f, 0.07f + side * 0.07f, 0), 0.035f, 0, _second);
        }

        public void Soar(bool eagle)
        {
            var hood = eagle ? _main.Lerp(_accent, 0.34f) : _main;
            Lobe(new(0, 0.09f, 0), new(0.24f, 0.09f, 0.092f), _main, 8);
            Lobe(new(0.19f, 0.13f, 0), new(0.082f, 0.074f, 0.071f), hood);
            Stem(new(0.24f, 0.135f, 0), new(0.34f, 0.105f, 0), 0.034f, 0.006f, _accent);
            Eyes(new(0.222f, 0.151f, 0), 0.058f, 0.012f);
            for (int i = -2; i <= 2; i++)
                Blade(new(-0.12f, 0.09f, 0), new(-0.27f, 0.018f, 0.056f * i), 0.06f, _main);
            foreach (int side in new[] { -1, 1 })
            {
                // Raised elbow and overlapping, swept primary feathers.
                Vector3 shoulder = new(0, 0.11f, 0.045f * side);
                Vector3 elbow = new(0.06f, 0.19f, 0.37f * side);
                Blade(shoulder, elbow - shoulder, eagle ? 0.21f : 0.16f, _main);
                for (int i = 0; i < 6; i++)
                {
                    float t = i / 5f;
                    Vector3 root = shoulder.Lerp(elbow, t);
                    Vector3 tip = new(-0.24f + 0.25f * t, 0.11f + 0.04f * t,
                        side * (0.33f + (eagle ? 0.42f : 0.51f) * t));
                    Blade(root, tip - root, eagle ? 0.095f : 0.07f, i >= 4 ? _second : _main.Darkened(0.04f * i));
                }
            }
        }

        public void Egret()
        {
            foreach (int side in new[] { -1, 1 })
            {
                _weights.Y = side;
                Vector3 ankle = new(0.033f * side, 0, side * 0.044f);
                Stem(ankle, new(-0.018f, 0.31f, ankle.Z), 0.009f, 0.014f, _second);
                Stem(ankle, ankle + Vector3.Right * 0.086f, 0.012f, 0, _accent);
                _weights.Y = 0;
                Lobe(new(-0.065f, 0.32f, side * 0.066f), new(0.174f, 0.08f, 0.049f), _main.Darkened(0.12f), 7, -0.13f);
            }
            Lobe(new(0, 0.32f, 0), new(0.18f, 0.104f, 0.098f), _main);
            Stem(new(-0.12f, 0.34f, 0), new(-0.28f, 0.32f, 0), 0.065f, 0, _main);
            _weights.X = 1;
            Stem(new(0.1f, 0.32f, 0), new(0.163f, 0.448f, 0), 0.068f, 0.036f, _main);
            Stem(new(0.163f, 0.43f, 0), new(0.094f, 0.538f, 0), 0.04f, 0.032f, _main);
            Stem(new(0.094f, 0.52f, 0), new(0.153f, 0.63f, 0), 0.034f, 0.032f, _main);
            Lobe(new(0.161f, 0.622f, 0), new(0.083f, 0.058f, 0.055f), _main);
            Stem(new(0.209f, 0.617f, 0), new(0.382f, 0.585f, 0), 0.029f, 0, _accent);
            Eyes(new(0.189f, 0.638f, 0), 0.045f, 0.012f);
        }

        private void Legs(float height, float halfLength, float width, float radius)
        {
            for (int end = -1; end <= 1; end += 2)
            for (int side = -1; side <= 1; side += 2)
            {
                _weights.Y = side * end;
                Vector3 foot = new(end * halfLength, 0, side * width);
                var knee = foot + new Vector3(-0.025f, height * 0.52f, 0);
                Stem(foot, knee, 0.017f, 0.023f, _accent);
                Stem(knee, foot + Vector3.Up * height, 0.026f, radius, _main);
                Lobe(foot, new(0.028f, 0.023f, 0.02f), Ink, 5);
            }
            _weights = Vector2.Zero;
        }

        private void Head(Vector3 center, float size, float earHeight)
        {
            _weights.X = 1;
            Lobe(center, new Vector3(1.1f, 1, 0.94f) * size, _main);
            Vector3 muzzle = center + new Vector3(1.13f, -0.33f, 0) * size;
            Lobe(muzzle, new Vector3(0.79f, 0.52f, 0.58f) * size, _second);
            Lobe(muzzle + Vector3.Right * (0.62f * size), Vector3.One * (0.26f * size), Ink, 5);
            Eyes(center + new Vector3(0.55f, 0.21f, 0) * size, size * 0.72f, size * 0.146f);
            foreach (int side in new[] { -1, 1 })
            {
                var basePoint = center + new Vector3(-0.29f, 0.56f, side * 0.5f) * size;
                var tip = basePoint + new Vector3(-0.038f, earHeight, 0.05f * side);
                Stem(basePoint, tip, size * 0.57f, 0, _main, 4);
                Stem(basePoint + Vector3.Right * size * 0.28f, basePoint.Lerp(tip, 0.89f) + Vector3.Right * 0.012f,
                    size * 0.37f, 0, _accent, 4);
            }
        }

        public void Deer()
        {
            Legs(0.31f, 0.154f, 0.071f, 0.059f);
            Lobe(new(0, 0.314f, 0), new(0.26f, 0.115f, 0.117f), _main, 9);
            Stem(new(-0.205f, 0.34f, 0), new(-0.303f, 0.414f, 0), 0.043f, 0.013f, _second);
            foreach (int side in new[] { -1, 1 })
            for (int j = 0; j < 7; j++)
            {
                float x = (j - 3) * 0.049f;
                float z = 0.102f - x * x * 0.86f - (j % 2) * 0.017f;
                Lobe(new(x, 0.347f + (j % 2) * 0.038f, side * z), new(0.019f, 0.015f, 0.016f), _second, 5);
            }
            _weights.X = 1;
            Stem(new(0.154f, 0.325f, 0), new(0.234f, 0.51f, 0), 0.084f, 0.056f, _main);
            Head(new(0.244f, 0.516f, 0), 0.077f, 0.057f);
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 fork = new(0.209f, 0.63f, 0.066f * side);
                Stem(new(0.24f, 0.56f, 0.03f * side), fork, 0.017f, 0.014f, _accent);
                Stem(fork, new(0.145f, 0.697f, side * 0.084f), 0.015f, 0, _accent);
                Stem(fork, new(0.24f, 0.694f, side * 0.093f), 0.012f, 0, _accent);
            }
        }

        public void Sheep()
        {
            Legs(0.25f, 0.15f, 0.085f, 0.073f);
            Lobe(new(0, 0.268f, 0), new(0.269f, 0.161f, 0.149f), _main, 9);
            Lobe(new(-0.045f, 0.193f, 0), new(0.16f, 0.079f, 0.12f), _second);
            _weights.X = 1;
            Stem(new(0.148f, 0.28f, 0), new(0.251f, 0.414f, 0), 0.107f, 0.074f, _main);
            Head(new(0.261f, 0.412f, 0), 0.097f, 0.044f);
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 arc = new(0.264f, 0.475f, side * 0.055f);
                for (int i = 1; i <= 7; i++)
                {
                    float a = 0.57f * i;
                    Vector3 next = new(0.18f + 0.09f * MathF.Cos(a), 0.475f + 0.1f * MathF.Sin(a),
                        side * (0.074f + i * 0.014f));
                    Stem(arc, next, 0.053f - i * 0.006f, 0.046f - i * 0.006f, _accent.Lightened(i * 0.023f), 6);
                    arc = next;
                }
            }
        }

        public void Fox()
        {
            Legs(0.185f, 0.123f, 0.052f, 0.046f);
            Lobe(new(0, 0.203f, 0), new(0.216f, 0.097f, 0.083f), _main, 8);
            Lobe(new(0.154f, 0.225f, 0), new(0.07f, 0.1f, 0.075f), _second);
            Stem(new(-0.148f, 0.22f, 0), new(-0.34f, 0.139f, 0.055f), 0.045f, 0.087f, _main, 7);
            Stem(new(-0.34f, 0.139f, 0.055f), new(-0.449f, 0.173f, 0.087f), 0.087f, 0.061f, _main, 7);
            Stem(new(-0.449f, 0.173f, 0.087f), new(-0.546f, 0.247f, 0.1f), 0.061f, 0, _second, 7);
            Head(new(0.184f, 0.308f, 0), 0.092f, 0.135f);
        }
    }
}
