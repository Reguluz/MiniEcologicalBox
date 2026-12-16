using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using InModifiedYear.Data;

namespace InModifiedYear.Journal;

internal enum JournalSection { Plants, Animals, Forms }
internal enum NicheFactor { Temperature, Moisture, Depth, Salinity, Slope, DisplayTemperature }

internal readonly record struct NicheRange(NicheFactor Factor, Vector4 Limits)
{
    internal string Name => Factor switch
    {
        NicheFactor.Temperature => "气温", NicheFactor.Moisture => "土湿", NicheFactor.Depth => "水深",
        NicheFactor.Salinity => "盐度", NicheFactor.Slope => "坡度", _ => "显形气温"
    };
    internal string Unit => Factor switch
    {
        NicheFactor.Temperature or NicheFactor.DisplayTemperature => "°C",
        NicheFactor.Depth => " m", NicheFactor.Slope => "°", _ => ""
    };
    internal static string Number(float value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    internal string Ideal => Limits.Y == Limits.Z ? $"{Number(Limits.Y)}{Unit}" :
        $"{Number(Limits.Y)}～{Number(Limits.Z)}{Unit}";
}

internal sealed class JournalEntry(SpeciesDefinition species, SpeciesDefinition? host = null)
{
    internal SpeciesDefinition Species { get; } = species;
    internal SpeciesDefinition? Host { get; } = host;
    internal string Id => Species.Id;
    internal string Name => Id switch
    {
        "visual:emergent" => "板根巨树",
        "visual:acacia" => "金合欢",
        "visual:palm" => "羽叶棕榈",
        "visual:date_palm" => "椰枣",
        "visual:saguaro" => "柱状仙人掌",
        _ => Species.DisplayName
    };
    internal JournalSection Section => Host != null ? JournalSection.Forms :
        Species.CategoryId == "plant" ? JournalSection.Plants : JournalSection.Animals;

    // Companion DisplayFit always checks exactly these three ranges, regardless
    // of their inherited niche flags. Display temperature is a separate gate.
    internal IEnumerable<NicheRange> Ranges()
    {
        var d = Species;
        if (Host != null || d.UseTemperature) yield return new(NicheFactor.Temperature, d.TemperatureRangeC);
        if (Host != null || d.UseMoisture) yield return new(NicheFactor.Moisture, d.MoistureRange);
        if (Host != null || d.UseWaterDepth) yield return new(NicheFactor.Depth, d.WaterDepthRangeM);
        if (Host != null) yield break;
        if (d.UseSalinity) yield return new(NicheFactor.Salinity, d.SalinityRange);
        if (d.UseSlope) yield return new(NicheFactor.Slope, d.SlopeRangeDeg);
    }
}

internal sealed record Sighting(string Scenario, double Seconds, string Region, bool Unread = true);

internal sealed class SpeciesJournal
{
    private sealed record Progress(int Version, Dictionary<string, Sighting> Found, string? Target);
    private readonly string _path;
    private readonly Dictionary<string, Sighting> _found = new(StringComparer.Ordinal);
    internal Dictionary<string, JournalEntry> Entries { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Missing { get; } = new(StringComparer.Ordinal);
    internal string? Target { get; private set; }
    internal bool SaveFailed { get; private set; }
    internal Sighting? this[string id] => _found.GetValueOrDefault(id);

    internal SpeciesJournal(IEnumerable<SpeciesDefinition> species, string path)
    {
        _path = path;
        foreach (var d in species) Entries.Add(d.Id, new(d));
        foreach (var d in species.Where(s => s.CategoryId == "plant"))
        foreach (var form in d.CompanionForms)
            if (form is { CategoryId: "plant" } && form.Validate(out _))
                Entries.TryAdd(form.Id, new(form, d));

        try
        {
            if (File.Exists(path))
            {
                var data = JsonSerializer.Deserialize<Progress>(File.ReadAllText(path));
                if (data is not { Version: 1, Found: not null }) throw new JsonException("Unexpected journal format");
                // Retain temporarily unavailable mod records without counting them.
                foreach (var (id, record) in data.Found)
                    if (record != null && record.Seconds >= 0) _found[id] = record;
                if (data.Target != null && Entries.ContainsKey(data.Target) && !_found.ContainsKey(data.Target))
                    Target = data.Target;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Cannot load species journal: {e.Message}");
            SaveFailed = true;
        }
        Missing.UnionWith(Entries.Keys.Where(id => !_found.ContainsKey(id)));
    }

    internal bool Discover(string id, Sighting sighting)
    {
        if (!Missing.Remove(id)) return false;
        _found.Add(id, sighting);
        if (Target == id) Target = null;
        return true;
    }

    internal void Read(string id)
    {
        if (this[id] is not { Unread: true } record) return;
        _found[id] = record with { Unread = false };
        Save();
    }

    internal void Track(string id)
    {
        if (!Missing.Contains(id)) return;
        Target = id == Target ? null : id;
        Save();
    }

    internal void Save()
    {
        try
        {
            if (SaveFailed && File.Exists(_path)) File.Copy(_path, _path + ".bak", true);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(new Progress(1, _found, Target)));
            File.Move(_path + ".tmp", _path, true);
            SaveFailed = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Cannot save species journal: {e.Message}");
            SaveFailed = true;
        }
    }

    internal static string Region(Vector2 uv)
    {
        string north = uv.Y < 0.33f ? "北" : uv.Y > 0.67f ? "南" : "";
        string east = uv.X < 0.33f ? "西" : uv.X > 0.67f ? "东" : "";
        return (east + north) switch { "" => "中央", var s => s + "部" };
    }
}
