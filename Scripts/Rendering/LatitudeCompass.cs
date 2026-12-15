using System.Collections.Generic;
using Godot;
using InModifiedYear.Data;

namespace InModifiedYear.Rendering;

public partial class LatitudeCompass : Node3D
{
    public bool Dragging { get; set; }
    public bool Hovering { get; set; }
    public float VisibilityWeight { get; private set; }
    private bool _editable;
    private TimeOfDay _clock = null!;
    private Label3D _reading = null!;
    private Label3D[] _directions = [];
    private readonly List<(int? Tick, MeshInstance3D Plane, Label3D Mark)> _bands = [];
    private float _width, _latitude, _displayLatitude, _remaining;
    private const float FadeSeconds = 0.48f;
    private static readonly StringName Weight = "visibility_weight";
    private static readonly StringName Emphasis = "emphasis";
    private readonly SystemFont _font = new()
    {
        FontNames = ["Microsoft YaHei UI", "PingFang SC", "Noto Sans CJK SC"], FontWeight = 650
    };

    private Label3D Letter(string text, Vector3 position, int size)
    {
        var label = new Label3D
        {
            Text = text, Font = _font, FontSize = size, Position = position,
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, FixedSize = true, PixelSize = 0.00076f,
            NoDepthTest = true, RenderPriority = 5, OutlineRenderPriority = 4,
            Modulate = new Color("15364a"), OutlineModulate = new Color("fff8e8"), OutlineSize = 13,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(label);
        return label;
    }

    public void Initialize(TimeOfDay clock, DioramaConfig config)
    {
        _clock = clock;
        _latitude = clock.Latitude;
        _width = config.WorldSize;
        float radius = _width * 0.63f;
        _directions = [
            Letter("北", Vector3.Forward * radius, 54), Letter("南", Vector3.Back * radius, 54),
            Letter("东", Vector3.Right * radius, 54), Letter("西", Vector3.Left * radius, 54)
        ];
        _directions[0].Modulate = new Color("983f2e");
        _reading = Letter(TimeOfDay.FormatLatitude(_latitude), Vector3.Forward * radius, 46);
        _reading.Offset = new Vector2(0, 60);

        var mesh = new QuadMesh { Size = new(_width * 1.12f, _width * 0.28f) };
        mesh.Material = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/Spatial/latitude_band.gdshader") };
        // One exact reading plus fixed geographic ticks that slide past it.
        void AddBand(int? tick)
        {
            var plane = new MeshInstance3D
            {
                Mesh = mesh, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(plane);
            bool active = tick == null;
            var mark = Letter(tick == null ? "" : TimeOfDay.FormatLatitude(tick.Value),
                Vector3.Zero, active ? 76 : 48);
            if (active)
            {
                mark.Modulate = new Color("fff0ad");
                mark.OutlineModulate = new Color("733c1b");
                mark.OutlineSize = 16;
                mark.RenderPriority = 7;
                mark.OutlineRenderPriority = 6;
            }
            mark.Hide();
            _bands.Add((tick, plane, mark));
        }
        AddBand(null);
        for (int degree = -90; degree <= 90; degree += 10) AddBand(degree);
    }

    public void ResetInteraction(bool editable)
    {
        _editable = editable;
        Hovering = Dragging = false;
        VisibilityWeight = _remaining = 0;
        _displayLatitude = _latitude = _clock.Latitude;
        _reading.Text = TimeOfDay.FormatLatitude(_latitude);
        foreach (var (_, plane, mark) in _bands) plane.Visible = mark.Visible = false;
    }

    private void Advance(float latitude, float dt)
    {
        bool changed = _latitude != latitude;
        _latitude = latitude;
        _remaining = !_editable ? 0 : Hovering || Dragging || changed
            ? FadeSeconds + 0.16f : Mathf.Max(0, _remaining - dt);
        VisibilityWeight = Mathf.SmoothStep(0, FadeSeconds, _remaining);
        _displayLatitude = _remaining == 0 ? latitude :
            Mathf.Lerp(_displayLatitude, latitude, 1 - Mathf.Exp(-16 * dt));
    }

    private static float TickAlpha(float distance)
    {
        // Fade the duplicate under the exact reading, retaining both adjacent ticks.
        return 0.56f * Mathf.SmoothStep(0, 0.38f, distance)
            * Mathf.Exp(-0.63f * Mathf.Max(0, distance - 1))
            * (1 - Mathf.SmoothStep(2.4f, 3.4f, distance));
    }

    public override void _Process(double delta)
    {
        var camera = GetViewport().GetCamera3D();
        if (camera == null) return;
        // Raise far lettering above the ridgeline, lower near lettering below
        // the plinth. Keep all four world XZ anchors fixed through the orbit.
        Vector3 back = camera.GlobalBasis.Z;
        foreach (var label in _directions)
        {
            var anchor = label.Position with { Y = 0 };
            float side = anchor.Normalized().Dot(back);
            label.Position = anchor - Vector3.Up * (_width * 0.15f * side);
        }
        _reading.Position = _directions[0].Position;
        bool changed = _latitude != _clock.Latitude;
        bool visible = VisibilityWeight > 0;
        Advance(_clock.Latitude, (float)delta);
        if (changed) _reading.Text = TimeOfDay.FormatLatitude(_latitude);
        if (!visible && VisibilityWeight == 0) return;
        foreach (var (tick, plane, mark) in _bands)
        {
            bool active = tick == null;
            float offset = active ? 0 : tick.GetValueOrDefault() - _displayLatitude;
            float distance = Mathf.Abs(offset) / 10f;
            float alpha = VisibilityWeight * (active ? 1 : TickAlpha(distance));
            mark.Visible = plane.Visible = alpha > 0;
            if (!plane.Visible) continue;
            float size = 1.16f * Mathf.Exp(-0.29f * distance);
            float z = -offset * _width * 0.022f;
            plane.Position = new Vector3(0, _width * 0.055f, z);
            plane.Scale = Vector3.One * size;
            plane.SetInstanceShaderParameter(Weight, alpha);
            plane.SetInstanceShaderParameter(Emphasis, active ? 1f : 0f);
            if (active) mark.Text = _reading.Text;
            mark.PixelSize = 0.00076f * size;
            mark.Position = new Vector3(_width * 0.433f * size, _width * (0.055f + 0.16f * size), z);
            if (!active && !camera.IsPositionBehind(mark.GlobalPosition) && !camera.IsPositionBehind(_reading.GlobalPosition))
            {
                Vector2 separation = camera.UnprojectPosition(mark.GlobalPosition)
                    - camera.UnprojectPosition(_reading.GlobalPosition);
                alpha *= Mathf.Lerp(0.5f, 1, Mathf.SmoothStep(0.85f, 1.3f, (separation / new Vector2(90, 58)).Length()));
            }
            mark.Modulate = new Color(mark.Modulate, alpha);
            mark.OutlineModulate = new Color(mark.OutlineModulate, alpha);
        }
    }
}
