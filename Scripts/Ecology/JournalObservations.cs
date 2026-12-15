using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Journal;
using InModifiedYear.Simulation;
using InModifiedYear.Tools;

namespace InModifiedYear.Ecology;

// Only these two world renderers can report sightings. Neither population
// targets nor the mesh previews in the HUD participate in this path.
public partial class FaunaRoamController
{
    internal void ObserveAnimals(HashSet<string> missing, Func<string, Vector3, bool> observe)
    {
        if (Ecology?.Pipeline?.LatestSnapshot is not { } snapshot) return;
        foreach (var (id, group) in _groups)
        {
            if (!missing.Contains(id)) continue;
            foreach (var agent in group.Pool)
            {
                if (agent.Leaving || agent.Size <= 0 || !agent.Node.IsVisibleInTree() ||
                    !Passable(Ecology.Animals[id].Species, snapshot, agent.Point, out _)) continue;
                if (observe(id, agent.Node.GlobalPosition)) break;
            }
        }
    }
}

public partial class FloraMultiMeshRenderer
{
    internal void ObservePlants(HashSet<string> missing, Func<string, Vector3, bool> observe)
    {
        if (Ecology?.Pipeline is not { LatestSnapshot: not null } pipe) return;
        float size = pipe.Config!.WorldSize, scale = SimulationPipeline.BasinMeters / pipe.DomainMeters;
        float floor = -pipe.Config.BaseThickness, relief = pipe.DisplayHeightScale;
        foreach (var (stand, b) in _batches)
        {
            if (b.Level > _lastLevel || b.Visible == 0 || !missing.Contains(b.Form.Id) ||
                !b.Node.IsVisibleInTree() || b.Mesh.VisibleInstanceCount == 0) continue;
            // Distant woody clusters are clipped per root only on the GPU.
            if (b.Lod == 2 && b.Form.InstancesPerCell == 1) continue;
            float t = b.Elapsed, decay = MathF.Exp(-t);
            for (int j = 0; j < b.Visible; j++)
            {
                // Rebuild packs the cell+1 in the high bits of each live slot.
                int i = (b.Slots[j] >> 8) - 1;
                float target = b.Target[i];
                if (target <= 0) continue; // No credit for a fading instance.
                float error = b.Previous[i] - target;
                float growth = target + (error + (b.Velocity[i] + error) * t) * decay;
                if (growth <= 0) continue;
                int site = b.Level * b.Density.Length + i;
                if (stand.Biomass[site] <= stand.Species.VisibleThreshold ||
                    Ecology.DisplayFit(b.Form, site, b.Form != stand.Species) <= 0) continue;
                var p = new Vector3(b.Buffer[j * 20 + 3] * scale, 0, b.Buffer[j * 20 + 11] * scale);
                if (Math.Max(Math.Abs(p.X), Math.Abs(p.Z)) > size * 0.5f) continue;
                p.Y = DioramaRayPicker.SurfaceHeight(pipe.LatestSnapshot, p, size, floor, relief, pipe.DomainMeters, false);
                if (observe(b.Form.Id, p)) break;
            }
        }
    }

    internal IEnumerable<(int Start, int[] Density, bool NeedsZoom)> JournalSites(string id)
    {
        foreach (var (_, b) in _batches)
        {
            if (b.Level > _lastLevel || b.Form.Id != id) continue;
            float pixels = _lastProjection * b.Form.BaseScale;
            bool zoom = b.Form.InstancesPerCell > 1 ? pixels <= MinCoverPixels :
                pixels <= (b.Lod == 2 ? 5 : 4);
            yield return (b.Level * b.Density.Length, b.Density, zoom);
        }
    }
}

internal readonly record struct JournalClue(float Fit, string Region, string Advice);

public partial class EcologySimulationSystem
{
    // Use the actual interpolated stands (including rings), or the animal's
    // habitat grid. Never combine favourable values from different locations.
    internal JournalClue? FindClue(JournalEntry entry, FloraMultiMeshRenderer flora, SimulationSnapshot snapshot,
        bool tracking = false)
    {
        var d = entry.Species;
        Site best = default;
        Vector2 uv = default;
        float score = 0;
        bool zoom = false;
        JournalClue? blocker = null;
        if (entry.Section == JournalSection.Animals)
        {
            var habitat = Animals[d.Id];
            int n = snapshot.Resolution;
            foreach (int i in habitat.Hotspots)
            {
                float fit = Suitability(d, snapshot, i);
                if (fit <= score) continue;
                score = fit;
                uv = (new Vector2(i % n, i / n) + Vector2.One * 0.5f) / n;
                best = new(snapshot.SurfaceHeight[i], snapshot.SedimentHeight[i], snapshot.WaterDepth[i],
                    snapshot.SlopeDegrees[i], snapshot.TemperatureC[i], snapshot.SoilMoisture[i], snapshot.Salinity[i]);
                if (score >= 1) break;
            }
            // An otherwise suitable habitat without food can give a text
            // instruction, but it must never produce a scaled animal preview.
            if (tracking && score == 0 && d.RequiredFloraIds.Length != 0)
            {
                for (int i = 0; i < n * n; i++)
                {
                    if (Suitability(d, snapshot, i) <= 0 || HasFood(habitat, i, n)) continue;
                    uv = (new Vector2(i % n, i / n) + Vector2.One * 0.5f) / n;
                    string plant = habitat.Food.Length == 0 ? "所需植被" : habitat.Food[0].Species.DisplayName;
                    return new(0, SpeciesJournal.Region(uv), $"先增加{plant}等植被的覆盖，满足食源需求");
                }
            }
        }
        else
        {
            var stand = Plants[entry.Host?.Id ?? d.Id];
            foreach (var (start, density, needsZoom) in flora.JournalSites(d.Id))
            {
                for (int i = start; i < start + density.Length; i++)
                {
                    if (density[i - start] == 0 || !_sample[i].IsFinite()) continue;
                    float fit = DisplayFit(d, i, entry.Host != null);
                    if (entry.Host != null && stand.Biomass[i] <= entry.Host.VisibleThreshold)
                    {
                        if (tracking && fit > 0 && blocker == null)
                            blocker = new(0, SpeciesJournal.Region(_sample[i] / Pipeline!.DomainMeters + Vector2.One * 0.5f),
                                $"先让宿主{entry.Host.DisplayName}的生物量超过 {NicheRange.Number(entry.Host.VisibleThreshold)}");
                        continue;
                    }
                    if (tracking && entry.Host == null && fit <= 0 && blocker == null && Suitability(d, _sites[i]) > 0)
                    {
                        var display = new NicheRange(NicheFactor.DisplayTemperature, d.DisplayTemperatureC);
                        blocker = new(0, SpeciesJournal.Region(_sample[i] / Pipeline!.DomainMeters + Vector2.One * 0.5f),
                            $"可以生长，但本体暂不显示。将气温调至 {display.Ideal}");
                    }
                    if (entry.Host == null) fit *= Suitability(d, _sites[i]);
                    if (fit <= score) continue;
                    score = fit;
                    uv = _sample[i] / Pipeline!.DomainMeters + Vector2.One * 0.5f;
                    best = _sites[i];
                    zoom = needsZoom;
                    if (score >= 1) break;
                }
                if (score >= 1) break;
            }
        }
        if (!(score > 0)) return blocker;
        string next = zoom ? "拉近镜头观察" : entry.Section == JournalSection.Animals ? "等待迁入" : "等待长出模型";
        float weakest = 1;
        void Check(NicheRange range, float value)
        {
            float factor = Trap(value, range.Limits);
            if (factor >= weakest) return;
            weakest = factor;
            next = $"{range.Name} {NicheRange.Number(value)}{range.Unit} → {range.Ideal}";
        }
        foreach (var range in entry.Ranges())
            Check(range, range.Factor switch
            {
                NicheFactor.Temperature => best.Temperature, NicheFactor.Moisture => best.Moisture,
                NicheFactor.Depth => best.Depth, NicheFactor.Salinity => best.Salinity,
                NicheFactor.Slope => best.Slope, _ => throw new InvalidOperationException()
            });
        if (entry.Section == JournalSection.Plants)
        {
            Check(new(NicheFactor.DisplayTemperature, d.DisplayTemperatureC), best.Temperature);
            float h = d.MinSedimentMeters;
            if (h > 0 && Mathf.SmoothStep(h * 0.5f, h, best.Sediment) < weakest)
            {
                next = $"沉积 {NicheRange.Number(best.Sediment)} m → ≥{NicheRange.Number(h)} m";
                weakest = Mathf.SmoothStep(h * 0.5f, h, best.Sediment);
            }
        }
        if (zoom && weakest < 1) next += " · 拉近镜头";
        return new(score, SpeciesJournal.Region(uv), next);
    }
}
