using InModifiedYear.Journal;

namespace InModifiedYear.UI;

// Presentation only. Save files, observation checks and mod IDs keep the source values.
internal static class JournalCopy
{
    internal static string Species(string id, string original) => !PaperHud.English ? original : id switch
    {
        "core:beech" => "Beech", "core:desert_grass" => "Desert grass",
        "core:edelweiss" => "Edelweiss", "core:kobresia" => "Alpine sedge",
        "core:mangrove" => "Mangrove", "core:meadow_grass" => "Wild meadow",
        "core:populus_euphratica" => "Desert poplar", "core:reed" => "Reed",
        "core:saxoul" => "Saxaul", "core:sea_buckthorn" => "Sea buckthorn",
        "core:spruce" => "Spruce", "core:blue_sheep" => "Blue sheep",
        "core:coastal_fish" => "Coastal fish", "core:corsac_fox" => "Corsac fox",
        "core:egret" => "Egret", "core:sea_otter" => "Sea otter",
        "core:seagull" => "Gull", "core:sika_deer" => "Sika deer",
        "core:sky_eagle" => "Goshawk", "visual:emergent" => "Buttress tree",
        "visual:acacia" => "Acacia", "visual:date_palm" => "Date palm",
        "visual:palm" => "Feather palm", "visual:saguaro" => "Saguaro",
        _ => original
    };

    internal static string Name(JournalEntry entry) => Species(entry.Id, entry.Name);

    internal static string Factor(NicheRange range) => !PaperHud.English ? range.Name : range.Factor switch
    {
        NicheFactor.Temperature => "Temp", NicheFactor.Moisture => "Soil moisture",
        NicheFactor.Depth => "Depth", NicheFactor.Salinity => "Salinity",
        NicheFactor.Slope => "Slope", _ => "Visible at"
    };

    internal static string Value(NicheRange range) =>
        PaperHud.English ? range.Ideal.Replace('～', '–') : range.Ideal;

    private static string Region(string region) => region switch
    {
        "中央" => "Center", "北部" => "N", "南部" => "S", "东部" => "E", "西部" => "W",
        "东北部" => "NE", "西北部" => "NW", "东南部" => "SE", "西南部" => "SW",
        _ => region
    };

    internal static string FirstSeen(Sighting record)
    {
        if (!PaperHud.English) return $"初见　{record.Scenario} · {record.Region} · 第 {record.Seconds:0.#} 秒";
        var place = record.Scenario switch
        {
            "沙盒 · 生态盒" or "自由沙盒" => "Sandbox",
            "随机 · 生态盒" => "Random sandbox",
            _ => JourneyCopy.Get(record.Scenario, true)
        };
        return $"First seen · {place} · {Region(record.Region)} · {record.Seconds:0.#} s";
    }

    internal static string Observation(JournalEntry entry, string region, string advice)
    {
        string note = advice switch
        {
            "隐约可见" => "In sight", "的植被还很稀疏" => "Sparse growth",
            "的细处值得一看" => "Look closer", "适合栖息" => "Good habitat",
            "适合生长" => "Good site", "的土还偏干" => "Dry soil", "的土有些湿" => "Wet soil",
            "的水还浅" => "Shallow water", "的水有些深" => "Deep water",
            "的水偏淡" => "Low salinity", "的盐分偏高" => "High salinity",
            "的坡缓了些" => "Gentle slope", "的坡有点陡" => "Steep slope",
            "还有些凉" => "Still cool", "还有些热" => "Still warm",
            "的沉积层还薄" => "Thin sediment",
            _ when advice.StartsWith("还少见") => "Few hosts",
            _ => advice
        };
        return $"{Name(entry)} · {Region(region)} · {note}";
    }
}
