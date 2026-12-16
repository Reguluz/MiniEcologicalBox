using Godot;
using InModifiedYear.Ecology;
using InModifiedYear.Journal;

namespace InModifiedYear.UI;

// A still life in an isolated world. Render only on selection or scale changes.
internal partial class JournalModel : TextureRect
{
    internal int Resolution { get; init; } = 112;
    private readonly SubViewport _view = new()
    {
        OwnWorld3D = true, TransparentBg = true,
        Msaa3D = Viewport.Msaa.Msaa4X, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled
    };
    private readonly MeshInstance3D _model = new();
    private readonly StandardMaterial3D _paint = new()
    {
        CullMode = BaseMaterial3D.CullModeEnum.Disabled, VertexColorIsSrgb = true, Roughness = 1
    };
    private string? _id;
    private bool _collected;
    private float _scale;
    private Vector3 _center;
    private float _extent;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        ExpandMode = ExpandModeEnum.IgnoreSize;
        StretchMode = StretchModeEnum.KeepAspectCentered;
        _view.Size = new(Resolution, Resolution);
        AddChild(_view);
        _view.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = Colors.White, AmbientLightEnergy = 0.55f
            }
        });
        var camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = 2.1f, Current = true };
        _view.AddChild(camera);
        camera.LookAtFromPosition(new(2.6f, 1.65f, 4.2f), Vector3.Zero);
        _view.AddChild(new DirectionalLight3D { RotationDegrees = new(-48, 34, 0), LightEnergy = 1.4f });
        _model.MaterialOverride = _paint;
        _view.AddChild(_model);
        Texture = _view.GetTexture();
    }

    internal void ShowSpecies(JournalEntry entry, bool collected, float scale = 1)
    {
        if (_id == entry.Id && _collected == collected && Mathf.IsEqualApprox(_scale, scale)) return;
        _collected = collected;
        _scale = scale;
        if (_id != entry.Id)
        {
            _id = entry.Id;
            _model.Mesh = LowPolyBiotaMeshFactory.Create(entry.Species);
            Aabb bounds = _model.Mesh.GetAabb();
            _center = bounds.GetCenter();
            _extent = Mathf.Max(0.001f, bounds.Size[(int)bounds.Size.MaxAxisIndex()]);
        }
        _paint.VertexColorUseAsAlbedo = collected;
        _paint.AlbedoColor = collected ? Colors.White : new Color("659383");
        float size = 1.7f * Mathf.Clamp(scale, 0.001f, 1) / _extent;
        _model.Scale = Vector3.One * size;
        _model.Position = -_center * size;
        _view.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }
}
