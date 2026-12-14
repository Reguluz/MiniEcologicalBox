using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Ecology;
using Archive = Godot.Collections.Dictionary;

namespace InModifiedYear.PicoBake;

// Only species geometry is baked on the desktop. All terrain, succession
// and habitat placement are generated from the current seed on the headset.
public partial class BakeScenarios : Node
{
    private const string Output = "res://PicoSpatial/Generated";

    public override void _Ready()
    {
        try
        {
            const string source = "res://Resources/Species";
            var models = new Archive();
            foreach (string file in DirAccess.GetFilesAt(source).Order(StringComparer.Ordinal))
            {
                if (!file.EndsWith(".tres", StringComparison.Ordinal)) continue;
                var species = GD.Load<SpeciesDefinition>($"{source}/{file}");
                if (species == null) throw new InvalidOperationException($"Missing species {file}.");
                if (!species.Validate(out var reason)) throw new InvalidOperationException($"{file}: {reason}");
                foreach (var form in species.CompanionForms.Prepend(species))
                {
                    string key = form.ProceduralModelId;
                    if (key == "coastal_fish") continue; // The cutaway's sea surface is opaque.
                    using var full = LowPolyBiotaMeshFactory.Create(form);
                    models.Add(key, Capture(full, form));
                    if (species.CategoryId != "plant") continue;
                    using var distant = LowPolyBiotaMeshFactory.CreateDistantPlant(form, full.GetAabb());
                    models.Add(key + "_small", Capture(distant, form));
                }
            }
            if (models.Count == 0) throw new InvalidOperationException("No PICO species were found.");
            using var resource = new Resource();
            resource.SetMeta("models", models);
            if (DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(Output)) != Error.Ok)
                throw new InvalidOperationException($"Cannot create {Output}.");
            var result = ResourceSaver.Save(resource, Output + "/Biota.res", ResourceSaver.SaverFlags.Compress);
            if (result != Error.Ok) throw new InvalidOperationException($"Cannot bake Biota.res: {result}.");
            GD.Print($"PICO species meshes: {models.Count}");
            GD.Print("PICO bake complete.");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex);
            GetTree().Quit(1);
        }
    }

    // Share only identical vertex attributes. Separate normals at hard edges
    // and different colours on adjoining facets must survive the GLB export.
    private static Archive Capture(Mesh mesh, SpeciesDefinition species)
    {
        using var arrays = mesh.SurfaceGetArrays(0);
        var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        var colors = arrays[(int)Mesh.ArrayType.Color].AsColorArray();
        var indices = arrays[(int)Mesh.ArrayType.Index];
        var order = indices.VariantType == Variant.Type.Nil
            ? Enumerable.Range(0, vertices.Length).ToArray() : indices.AsInt32Array();
        var bounds = mesh.GetAabb();
        bool bird = species.LocomotionId == "fly";
        float unit = bounds.Size[(int)bounds.Size.MaxAxisIndex()];
        var center = bird ? new Vector3(0, 0.09f, 0) : Vector3.Zero;
        var points = new List<Vector3>();
        var directions = new List<Vector3>();
        var paint = new List<Color>();
        var corners = new List<int>();
        var shared = new Dictionary<(Vector3 Point, Vector3 Normal, Color Color), int>();
        foreach (int i in order)
        {
            var point = (vertices[i] - center) / unit;
            var vertex = (point, normals[i], colors[i]);
            if (!shared.TryGetValue(vertex, out int index))
            {
                index = points.Count;
                shared.Add(vertex, index);
                points.Add(point);
                directions.Add(normals[i]);
                paint.Add(colors[i]);
            }
            corners.Add(index);
        }
        return new Archive
        {
            ["points"] = points.ToArray(), ["normals"] = directions.ToArray(), ["indices"] = corners.ToArray(),
            ["colors"] = paint.ToArray(), ["temperature"] = species.TemperatureRangeC,
            ["moisture"] = species.MoistureRange, ["depth"] = species.WaterDepthRangeM
        };
    }
}
