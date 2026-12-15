using System;
using System.Collections.Generic;
using Godot;
using InModifiedYear.Data;
using InModifiedYear.Simulation;

namespace InModifiedYear.Ecology;

public partial class FaunaRoamController : Node3D
{
    [Export] public EcologySimulationSystem? Ecology { get; set; }

    private sealed class Agent(MeshInstance3D node, float phase)
    {
        public readonly MeshInstance3D Node = node;
        public Vector2 Point, Destination;
        public float Size, Wait, TripDistance, WalkBlend;
        public double Seconds = phase;
        public float Phase => (float)Seconds;
        public float Travel;
        public float Orbit, Radius;
        public bool Leaving;
    }

    private sealed class Group(Mesh mesh, ShaderMaterial material)
    {
        public readonly Mesh Mesh = mesh;
        public readonly ShaderMaterial Material = material;
        public readonly List<Agent> Pool = [];
    }

    private readonly Dictionary<string, Group> _groups = new();
    private readonly Random _random = new(674);
    private DioramaConfig _config = null!;
    private bool _distant;
    private float Miniature => SimulationPipeline.BasinMeters / Ecology!.Pipeline!.DomainMeters;
    private static readonly StringName FootLift = "foot_lift";
    private static readonly StringName Pose = "pose";

    public override void _Ready()
    {
        if (Ecology?.Pipeline is not { Config: { } config } pipeline) return;
        _config = config;
        foreach (var (id, habitat) in Ecology.Animals)
        {
            var d = habitat.Species;
            var material = FloraMultiMeshRenderer.SurfaceMaterial(pipeline);
            material.SetShaderParameter("animal", true);
            material.SetShaderParameter("articulated", d.CustomMesh == null);
            material.SetShaderParameter("wading", d.LocomotionId == "wade");
            material.SetShaderParameter("swimming", d.LocomotionId == "swim");
            material.SetShaderParameter("floating", d.SwimDraft > 0);
            material.SetShaderParameter("flying", d.LocomotionId == "fly");
            Vector2 pivot = d.ProceduralModelId switch
            {
                "egret" => new(0.10f, 0.32f),
                "sika_deer" => new(0.154f, 0.325f),
                "blue_sheep" => new(0.148f, 0.28f),
                _ => new(0.154f, 0.225f)
            };
            material.SetShaderParameter("neck_pivot", pivot);
            var mesh = LowPolyBiotaMeshFactory.Create(d);
            var bounds = mesh.GetAabb();
            material.SetShaderParameter("body_height", bounds.Size.Y);
            material.SetShaderParameter("tail_end", bounds.Position.X);
            _groups[id] = new Group(mesh, material);
        }
        Ecology.EcologyUpdated += Reconcile;
        pipeline.DomainChanged += Project;
    }

    private void Project(float previous)
    {
        float ratio = previous / Ecology!.Pipeline!.DomainMeters;
        foreach (var group in _groups.Values)
        foreach (var a in group.Pool)
        {
            a.Point *= ratio;
            a.Destination *= ratio;
            a.Radius *= ratio;
            a.TripDistance *= ratio;
            a.Node.Scale *= ratio;
            a.Node.Position *= new Vector3(ratio, 1, ratio);
        }
    }

    public override void _ExitTree()
    {
        if (Ecology?.Pipeline != null) Ecology.Pipeline.DomainChanged -= Project;
        if (Ecology != null) Ecology.EcologyUpdated -= Reconcile;
    }

    private Vector2 Center(int i, int n) =>
        (new Vector2(i % n, i / n) + Vector2.One * (0.5f - n * 0.5f)) * (_config.WorldSize / n);

    private bool Passable(SpeciesDefinition d, SimulationSnapshot snapshot, Vector2 point, out float ground)
    {
        snapshot.SampleWorld(point.X, point.Y, _config.WorldSize, out float h, out _, out float depth,
            out float slope, out _, out _, out _, out _);
        ground = Math.Max(-_config.BaseThickness + 0.25f, h * Ecology!.Pipeline!.DisplayHeightScale);
        if (d.LocomotionId is "fly" or "swim") ground += depth * Ecology!.Pipeline!.DisplayHeightScale;
        if (Math.Max(Math.Abs(point.X), Math.Abs(point.Y)) > _config.WorldSize/2) return false;
        if (d.LocomotionId == "fly") return true;
        return (!d.UseWaterDepth || EcologySimulationSystem.Trap(depth, d.WaterDepthRangeM) > 0)
            && (!d.UseSlope || EcologySimulationSystem.Trap(slope, d.SlopeRangeDeg) > 0);
    }

    private void Reconcile()
    {
        var snapshot = Ecology!.Pipeline!.LatestSnapshot;
        foreach (var (id, group) in _groups)
        {
            if (snapshot == null)
            {
                foreach (var a in group.Pool)
                {
                    a.Node.Visible = false;
                    a.Size = 0;
                }
                continue;
            }

            var habitat = Ecology.Animals[id];
            int target = Ecology.ActiveFaunaCounts[id];
            int remaining = target;
            foreach (var a in group.Pool)
            {
                if (!a.Node.Visible) continue;
                a.Leaving = remaining == 0 || !Passable(habitat.Species, snapshot, a.Point, out _)
                    || !NearHabitat(habitat, habitat.Species.LocomotionId == "fly" ? a.Destination : a.Point, snapshot.Resolution);
                if (!a.Leaving) remaining--;
            }

            int limit = Ecology.AgentLimit(habitat.Species);
            for (int i = 0; remaining > 0 && i < limit; i++)
            {
                if (i == group.Pool.Count)
                {
                    var node = new MeshInstance3D
                    {
                        Name = $"{id.Replace(':', '_')}_{i}", Mesh = group.Mesh, MaterialOverride = group.Material,
                        ExtraCullMargin = 2, Visible = false, CastShadow = ShadowMode
                    };
                    AddChild(node);
                    group.Pool.Add(new Agent(node, _random.NextSingle() * Mathf.Tau));
                }
                var a = group.Pool[i];
                if (a.Node.Visible) continue;
                // New arrivals often appear one at a time. Sample the whole shoreline and
                // leave space around both the current and intended positions of each animal.
                int start = _random.Next(habitat.Hotspots.Count);
                // Seed small shoals around a leader, then let each fish find
                // its own passable route through the nearby water cells.
                if (habitat.Species.LocomotionId == "swim" && habitat.Species.SwimDraft == 0 && i % 4 != 0)
                {
                    var lead = group.Pool[i - i % 4];
                    if (lead.Node.Visible)
                    {
                        int n = snapshot.Resolution;
                        int x = (int)((lead.Point.X / _config.WorldSize + 0.5f) * n);
                        int z = (int)((lead.Point.Y / _config.WorldSize + 0.5f) * n);
                        int anchor = habitat.Hotspots.BinarySearch(snapshot.GetCellIndex(x, z));
                        if (anchor >= 0) start = anchor;
                    }
                }
                int index = -1;
                for (int j = 0; j < habitat.Hotspots.Count; j++)
                {
                    int candidate = (start + j) % habitat.Hotspots.Count;
                    var point = Center(habitat.Hotspots[candidate], snapshot.Resolution);
                    if (!IsFree(group, point, a)) continue;
                    index = candidate;
                    break;
                }
                if (index < 0) break;
                a.Point = a.Destination = Center(habitat.Hotspots[index], snapshot.Resolution);
                if (habitat.Species.LocomotionId == "fly")
                {
                    a.Orbit = a.Phase % Mathf.Tau;
                    a.Radius = Math.Min(_config.WorldSize * 0.32f, Miniature * (1.8f + _random.NextSingle() * 2.3f));
                    float edge = Math.Max(0, _config.WorldSize * 0.5f - a.Radius - 0.45f);
                    a.Destination = a.Point.Clamp(-Vector2.One * edge, Vector2.One * edge);
                    a.Point = a.Destination + Vector2.FromAngle(a.Orbit) * a.Radius;
                }
                a.Node.Rotation = Vector3.Up * a.Phase;
                a.Size = 0;
                a.Travel = 0;
                a.TripDistance = a.WalkBlend = 0;
                a.Wait = _random.NextSingle();
                a.Leaving = false;
                a.Node.Visible = true;
                remaining--;
            }
        }
    }

    private static bool IsFree(Group group, Vector2 point, Agent self)
    {
        foreach (var other in group.Pool)
        {
            if (other == self || !other.Node.Visible) continue;
            if (point.DistanceSquaredTo(other.Point) < 0.36f || point.DistanceSquaredTo(other.Destination) < 0.36f)
                return false;
        }
        return true;
    }

    private bool NearHabitat(EcologySimulationSystem.Habitat habitat, Vector2 p, int n)
    {
        float step = _config.WorldSize / n;
        int x = (int)(p.X / step + n * 0.5f), z = (int)(p.Y / step + n * 0.5f);
        for (int y = Math.Max(0, z - 1); y <= Math.Min(n - 1, z + 1); y++)
        for (int i = Math.Max(0, x - 1); i <= Math.Min(n - 1, x + 1); i++)
            if (habitat.Hotspots.BinarySearch(y * n + i) >= 0) return true;
        return false;
    }

    private void PickDestination(Agent a, EcologySimulationSystem.Habitat habitat, SimulationSnapshot s)
    {
        int n = s.Resolution;
        float step = _config.WorldSize / n;
        int x = (int)(a.Point.X / step + n * 0.5f), y = (int)(a.Point.Y / step + n * 0.5f);
        int start = _random.Next(49);
        for (int j = 0; j < 49; j++)
        {
            int k = (j + start) % 49;
            int nx = x + k % 7 - 3, ny = y + k / 7 - 3;
            if ((uint)nx >= n || (uint)ny >= n || habitat.Hotspots.BinarySearch(ny * n + nx) < 0) continue;
            var point = Center(ny * n + nx, n);
            if (k == 24) point += Vector2.FromAngle(_random.NextSingle() * Mathf.Tau) * (step * 0.26f);
            if (IsFree(_groups[habitat.Species.Id], point, a) && Passable(habitat.Species, s, point, out _) &&
                Passable(habitat.Species, s, a.Point.Lerp(point, 0.5f), out _))
            {
                a.Destination = point;
                a.TripDistance = a.Point.DistanceTo(point);
                return;
            }
        }
        a.Wait = 0.7f;
    }

    private GeometryInstance3D.ShadowCastingSetting ShadowMode => _distant
        ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.On;

    // In a regional overview the small moving casters occupy about a
    // pixel. Keep the animals themselves, their poses and their audio.
    private void UpdateShadows(float miniature)
    {
        var view = GetViewport();
        var camera = view.GetCamera3D();
        if (camera == null) return;
        float height = camera.Projection == Camera3D.ProjectionType.Orthogonal
            ? camera.Size
            : 2 * camera.Position.Length() * Mathf.Tan(Mathf.DegToRad(camera.Fov) * 0.5f);
        float pixels = view.GetVisibleRect().Size.Y * miniature / Mathf.Max(height, 0.01f);
        bool distant = pixels < (_distant ? 1.25f : 1.0f);
        if (distant == _distant) return;
        _distant = distant;
        foreach (var group in _groups.Values)
        foreach (var agent in group.Pool)
            agent.Node.CastShadow = ShadowMode;
    }

    public override void _Process(double delta)
    {
        if (Ecology?.Pipeline?.LatestSnapshot is not { } s) return;
        float miniature = Miniature;
        UpdateShadows(miniature);
        float dt = Math.Min(0.1f, (float)delta * Ecology.Pipeline.Clock!.SpeedMultiplier);
        foreach (var (id, group) in _groups)
        {
            var habitat = Ecology.Animals[id];
            var d = habitat.Species;
            foreach (var a in group.Pool)
            {
                if (!a.Node.Visible) continue;
                a.Size = Mathf.MoveToward(a.Size, a.Leaving ? 0 : 1, dt * 2.4f);
                if (a.Size == 0 && a.Leaving)
                {
                    a.Node.Visible = false;
                    continue;
                }

                // All pose rates are multiples of 0.01 rad/s.
                a.Seconds = (a.Seconds + dt) % (100 * Math.Tau);
                if (d.LocomotionId == "fly")
                {
                    bool eagle = d.ProceduralModelId == "sky_eagle";
                    float turn = Math.Min(2.5f, miniature * (eagle ? 1.65f : 2.05f) / a.Radius);
                    a.Orbit = (a.Orbit + dt * turn) % Mathf.Tau;
                    a.Point = a.Destination + Vector2.FromAngle(a.Orbit) * a.Radius;
                    a.Node.Rotation = Vector3.Up * (-a.Orbit - Mathf.Pi * 0.5f);
                    Passable(d, s, a.Point, out float surface);
                    float lift = 0.5f + 0.5f * MathF.Sin(a.Phase * (eagle ? 0.73f : 1.15f));
                    float height = miniature * Mathf.Lerp(d.FlightHeight.X, d.FlightHeight.Y, lift);
                    a.Node.Position = new(a.Point.X, surface + height, a.Point.Y);
                    a.Node.Scale = Vector3.One * (d.BaseScale * miniature * Math.Max(0.001f, a.Size));
                    float flap = MathF.Sin(a.Phase * (eagle ? 5.8f : 9.8f)) * (0.18f + 0.46f * lift);
                    float bank = 0.29f + 0.14f * turn + 0.12f * MathF.Sin(a.Orbit * 2);
                    a.Node.SetInstanceShaderParameter(Pose, new Vector4(surface, flap, bank, height));
                    continue;
                }
                a.Wait -= dt;
                if (!a.Leaving && dt > 0 && a.Point == a.Destination && a.Wait <= 0)
                    PickDestination(a, habitat, s);
                var direction = a.Destination - a.Point;
                float speed = d.ProceduralModelId switch
                {
                    "egret" => 0.48f, "sika_deer" => 0.86f, "blue_sheep" => 1.12f,
                    "coastal_fish" => 1.23f, "sea_otter" => 0.76f, _ => 1.42f
                };
                bool moving = !a.Leaving && direction.LengthSquared() > 0;
                if (moving)
                {
                    var next = a.Point.MoveToward(a.Destination, speed * miniature * dt);
                    if (Passable(d, s, next, out _))
                    {
                        a.Travel = (a.Travel + a.Point.DistanceTo(next) / miniature) % Mathf.Tau;
                        a.Point = next;
                        a.Node.Rotation = Vector3.Up * Mathf.LerpAngle(a.Node.Rotation.Y, -direction.Angle(), 1 - MathF.Exp(-dt * 7));
                    }
                    else a.Destination = a.Point;
                    if (a.Point == a.Destination) a.Wait = d.LocomotionId == "swim" ? 0 : 0.16f + _random.NextSingle() * 0.78f;
                }

                Passable(d, s, a.Point, out float ground);
                a.WalkBlend = Mathf.MoveToward(a.WalkBlend, moving ? 1 : 0, dt * 6);
                float gait = MathF.Sin(a.Travel * 15) * a.WalkBlend;
                float neck = d.ProceduralModelId switch
                {
                    "egret" => -1.92f * Mathf.SmoothStep(0.55f, 1, MathF.Sin(a.Phase * 1.75f)),
                    "sika_deer" => -0.42f + 0.64f * MathF.Sin(a.Phase * 1.32f),
                    _ => -0.12f + 0.24f * MathF.Sin(a.Phase * 3)
                };
                float bounce = MathF.Abs(gait) * 0.45f;
                if (d.ProceduralModelId == "blue_sheep")
                {
                    // A short move still starts and ends on the ground.
                    float span = Math.Min(0.55f * miniature, a.TripDistance);
                    float remaining = a.Point.DistanceTo(a.Destination);
                    bounce *= 0.2f;
                    if (moving && remaining < span)
                        bounce = Math.Max(bounce, MathF.Sin(remaining / span * Mathf.Pi) * (span / (0.55f * miniature)));
                }
                a.Node.Position = new(a.Point.X, ground + miniature * d.SwayAmplitude * bounce, a.Point.Y);
                a.Node.Scale = Vector3.One * (d.BaseScale * miniature * Math.Max(0.001f, a.Size));
                if (d.LocomotionId == "swim")
                {
                    s.SampleWorld(a.Point.X, a.Point.Y, _config.WorldSize, out _, out _, out float depth,
                        out _, out _, out _, out _, out _);
                    float wave = a.Phase * 4 + a.Travel * 5;
                    // Mirror the shader's clearance on a draining tidal flat.
                    float draft = d.SwimDraft > 0
                        ? Math.Min(depth * Ecology!.Pipeline!.DisplayHeightScale * 0.94f, miniature * (d.SwimDraft + 0.018f * MathF.Sin(a.Phase * 3)))
                        : depth * Ecology!.Pipeline!.DisplayHeightScale * 0.48f + group.Mesh.GetAabb().Size.Y * a.Node.Scale.Y * 0.5f;
                    a.Node.Position = new(a.Point.X, ground - draft, a.Point.Y);
                    a.Node.SetInstanceShaderParameter(Pose, new Vector4(ground, wave, 0.22f * MathF.Sin(wave), draft));
                }
                else
                {
                    float wag = MathF.Sin(a.Phase * 4.3f + a.Travel * 3) * (0.48f + 0.52f * a.WalkBlend);
                    a.Node.SetInstanceShaderParameter(FootLift, MathF.Cos(a.Travel * 15) * a.WalkBlend);
                    a.Node.SetInstanceShaderParameter(Pose, new Vector4(ground, neck, gait, wag));
                }
            }
        }
    }
}
