using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Ecology;
using InModifiedYear.Simulation;

namespace InModifiedYear.Teaching;

// Read exactly the published cells under the marker, never the brush strength
// or the expected outcome of the lesson. Tick zero has no weather solution yet.
internal static class LessonReadings
{
    private sealed record Metric(string Label, string Format, Func<SimulationSnapshot, int, float>? Sample = null);
    private static readonly Dictionary<string, Metric> Metrics = new()
    {
        ["elevation"] = new("地面高程", "0.00 m", (s, i) => s.SurfaceHeight[i]),
        ["temperature"] = new("气温", "0.0 °C", (s, i) => s.TemperatureC[i]),
        ["sediment"] = new("松散土层", "0.00 m", (s, i) => s.SedimentHeight[i]),
        ["depth"] = new("水深", "0.00 m", (s, i) => s.WaterDepth[i]),
        ["moisture"] = new("土湿", "0.0%", (s, i) => s.SoilMoisture[i]),
        ["neighbor"] = new("邻坡土湿", "0.0%", (s, i) => s.SoilMoisture[i]),
        ["wind"] = new("风致温差", "+0.0 °C;-0.0 °C;0 °C", (s, i) => s.ThermalOffsets[i].X),
        ["current"] = new("洋流温差", "+0.0 °C;-0.0 °C;0 °C", (s, i) => s.ThermalOffsets[i].Z),
        ["rain"] = new("雨强", "0.00 mm/s", (s, i) => 1000 * s.RainRate[i]),
        ["snow"] = new("雪强", "0.00 mm/s", (s, i) => 1000 * s.SnowRate[i]),
        ["pack"] = new("积雪厚度", "0.0 cm", (s, i) => 100 * s.SnowHeight[i]),
        ["meadow"] = new("草甸生物量", "0.0%"),
        ["deer"] = new("鹿栖息地", "0 格")
    };

    internal static bool Known(string id) => Metrics.ContainsKey(id);
    internal static string Label(string id) => Metrics[id].Label;
    internal static string Format(string id, float? value, bool english = false)
    {
        if (value == null) return "—";
        if (id == "deer" && english)
            return value == 1 ? "1 cell" : $"{value:0} cells";
        return value.Value.ToString(Metrics[id].Format);
    }

    internal static float? Measure(string id, TutorialStep step, SimulationSnapshot s, EcologySimulationSystem ecology)
    {
        if (s.TickIndex == 0) return null;
        int n = s.Resolution;
        // The terrace control is the same size, 64 m north of the working patch,
        // outside the default 48 m brush on this fixed 256 m board.
        var center = step.StartUv + (id == "neighbor" ? new Vector2(0, -0.25f) : Vector2.Zero);
        bool Inside(int i) => center.DistanceSquaredTo(new Vector2((i % n + .5f) / n, (i / n + .5f) / n))
            <= step.RadiusUv * step.RadiusUv;
        if (id == "deer")
        {
            if (!ecology.Animals.TryGetValue("core:sika_deer", out var habitat)) return null;
            int cells = 0;
            foreach (int i in habitat.Hotspots)
                if (Inside(i)) cells++;
            return cells;
        }

        var sample = Metrics[id].Sample;
        float[]? biomass = null;
        if (id == "meadow")
        {
            if (!ecology.Plants.TryGetValue("core:meadow_grass", out var stand)) return null;
            biomass = stand.Biomass;
        }
        int count = 0;
        double sum = 0;
        for (int i = 0; i < n * n; i++)
        {
            if (!Inside(i)) continue;
            sum += biomass == null ? sample!(s, i) : biomass[ecology.StandAtCell(i)];
            count++;
        }
        return count == 0 ? null : (float)(sum / count);
    }
}
