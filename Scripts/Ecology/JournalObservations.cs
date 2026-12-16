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
                    return new(0, SpeciesJournal.Region(uv), "的植被还很稀疏");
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
                                $"还少见{entry.Host.DisplayName}");
                        continue;
                    }
                    if (tracking && entry.Host == null && fit <= 0 && blocker == null && Suitability(d, _sites[i]) > 0)
                    {
                        blocker = new(0, SpeciesJournal.Region(_sample[i] / Pipeline!.DomainMeters + Vector2.One * 0.5f),
                            _sites[i].Temperature < d.DisplayTemperatureC.Y ? "还有些凉" : "还有些热");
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
        string next = zoom ? "的细处值得一看" : entry.Section == JournalSection.Animals ? "适合栖息" : "适合生长";
        float weakest = 1;
        void Check(NicheRange range, float value)
        {
            float factor = Trap(value, range.Limits);
            if (factor >= weakest) return;
            weakest = factor;
            bool low = value < range.Limits.Y;
            next = range.Factor switch
            {
                NicheFactor.Moisture => low ? "的土还偏干" : "的土有些湿",
                NicheFactor.Depth => low ? "的水还浅" : "的水有些深",
                NicheFactor.Salinity => low ? "的水偏淡" : "的盐分偏高",
                NicheFactor.Slope => low ? "的坡缓了些" : "的坡有点陡",
                _ => low ? "还有些凉" : "还有些热"
            };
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
                next = "的沉积层还薄";
            }
        }
        return new(score, SpeciesJournal.Region(uv), next);
    }
}
