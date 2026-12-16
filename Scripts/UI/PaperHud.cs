using System.Collections.Generic;
using Godot;

namespace InModifiedYear.UI;

// The selected paper/wood artwork uses one nine-slice and a transparent 4 × 4 sheet.
// Keep texture ownership scoped to the stage, including when returning to the title.
internal sealed class PaperHud
{
    // Opt in for layout review only. Existing saves and the default language stay Chinese.
    internal static bool English { get; } = System.Array.Exists(OS.GetCmdlineUserArgs(), arg => arg == "--ui-en");
    internal static string L(string zh, string en) => English ? en : zh;
    internal static string Copy(string value) => JourneyCopy.Get(value, English);
    internal static void Emphasize(Control control, int weight = 650) =>
        control.AddThemeFontOverride("font", GD.Load<Font>(weight >= 700
            ? "res://Resources/Fonts/Title.tres" : "res://Resources/Fonts/Strong.tres"));

    internal static readonly Color Ink = new("503520"), Cream = new("fff0c9"),
        Gold = new("ffd276"), Green = new("547630"), Leaf = new("e5e9bf");
    private readonly Texture2D _sheet = GD.Load<Texture2D>("res://Resources/Interface/FieldIcons.png");
    private readonly Texture2D _landscapes = GD.Load<Texture2D>("res://Resources/Interface/Journey.png");
    private readonly Dictionary<int, AtlasTexture> _vistas = new();
    private readonly Dictionary<int, AtlasTexture> _icons = new();
    private readonly Texture2D? _frame;

    private static readonly Vector2[] Centres = [
        new(174,177), new(469,185), new(781,195), new(1092,179),
        new(165,492), new(470,480), new(781,485), new(1088,481),
        new(165,774), new(460,776), new(773,776), new(1080,775),
        new(160,1093), new(449,1089), new(762,1078), new(1077,1082)
    ];

    internal PaperHud()
    {
        // Scale the frame once, independently of the size of the writing area.
        using var source = GD.Load<Texture2D>("res://Resources/Interface/Paper.png").GetImage();
        if (source == null || source.IsEmpty()) return; // Dummy rendering driver.
        using var image = source.GetRegion(new Rect2I(14, 55, 1508, 948));
        image.Convert(Image.Format.Rgba8);
        image.Resize(288, 181, Image.Interpolation.Lanczos);
        for (int i = 0; i < 11; i++)
        for (int j = 0; j < 11; j++)
        {
            float alpha = Mathf.Clamp(11.5f - new Vector2(10.5f-i, 10.5f-j).Length(), 0, 1);
            foreach (int x in new[] { i, image.GetWidth()-1-i })
            foreach (int y in new[] { j, image.GetHeight()-1-j })
                image.SetPixel(x, y, new Color(image.GetPixel(x, y), alpha));
        }
        _frame = ImageTexture.CreateFromImage(image);
    }

    internal void Frame(PanelContainer panel, int x = 15, int y = 12)
    {
        StyleBox style;
        if (_frame != null)
        {
            var texture = new StyleBoxTexture { Texture = _frame };
            foreach (var side in new[] { Side.Left, Side.Top, Side.Right, Side.Bottom })
                texture.SetTextureMargin(side, 17);
            style = texture;
        }
        else style = Face(Cream);
        style.ContentMarginLeft = style.ContentMarginRight = x;
        style.ContentMarginBottom = style.ContentMarginTop = y;
        panel.AddThemeStyleboxOverride("panel", style);
    }

    internal AtlasTexture Icon(int i)
    {
        if (!_icons.TryGetValue(i, out var icon))
        {
            icon = new AtlasTexture
            {
                Atlas = _sheet, FilterClip = true,
                Region = new Rect2(Centres[i] - new Vector2(150, 150), new Vector2(300, 300))
            };
            _icons.Add(i, icon);
        }
        return icon;
    }

    internal void Mark(Button button, int i, int size = 21)
    {
        button.Icon = Icon(i);
        button.ExpandIcon = true;
        button.AddThemeConstantOverride("icon_max_width", size);
        button.AddThemeConstantOverride("h_separation", 5);
    }

    // Each row of the atlas holds two landscape studies. The last is a quiet
    // backdrop for the actual specimen, never a substitute for its 3D model.
    internal AtlasTexture Landscape(int index)
    {
        if (!_vistas.TryGetValue(index, out var texture))
        {
            int top = index switch { 0 => 48, 1 => 32, 2 => 28, 3 => 37, 4 => 20, _ => 80 };
            texture = new AtlasTexture
            {
                Atlas = _landscapes, FilterClip = true,
                Region = new Rect2(627 * (index % 2) + 5, 418 * (index / 2) + top, 617, index == 5 ? 210 : 300)
            };
            _vistas.Add(index, texture);
        }
        return texture;
    }

    internal static int ToolIcon(string operation) => operation switch
    {
        "seismic" => 9, "thermal_source" => 10, "wind" => 5, "front" => 6,
        "subsidence" => 0, "current" or "dredge" => 12, "reclamation" => 11,
        "terrace" => 1, _ => 8
    };

    internal static void FocusRing(Button button)
    {
        var focus = new StyleBoxFlat { DrawCenter = false, BorderColor = new Color("587341") };
        focus.SetCornerRadiusAll(9);
        focus.SetBorderWidthAll(2);
        button.AddThemeStyleboxOverride("focus", focus);
    }

    private static StyleBoxFlat Face(Color fill, bool raised = true, bool quiet = false)
    {
        var edge = fill == Green ? new Color("3f5027") : new Color("9f602d");
        var face = new StyleBoxFlat
        {
            BgColor = quiet ? Colors.Transparent : fill,
            BorderColor = quiet ? Colors.Transparent : edge,
            ContentMarginLeft = 9, ContentMarginRight = 9,
            ContentMarginTop = raised ? 3 : 5, ContentMarginBottom = raised ? 5 : 3
        };
        face.SetCornerRadiusAll(9);
        face.SetBorderWidthAll(1);
        face.BorderWidthBottom = raised ? 3 : 1;
        return face;
    }

    internal static void ButtonStyle(Button button, Color? color = null, bool quiet = false)
    {
        var fill = color ?? Cream;
        var selected = button.ToggleMode ? Gold : fill;
        button.AddThemeStyleboxOverride("normal", Face(fill, quiet: quiet));
        button.AddThemeStyleboxOverride("hover", Face(fill.Lightened(.1f)));
        button.AddThemeStyleboxOverride("pressed", Face(selected, button.ToggleMode));
        button.AddThemeStyleboxOverride("hover_pressed", Face(selected.Lightened(.045f), button.ToggleMode));
        button.AddThemeStyleboxOverride("disabled", Face(new Color("eadbbe"), false, quiet));
        foreach (string state in new[] { "", "_hover", "_pressed", "_hover_pressed", "_focus" })
            button.AddThemeColorOverride("font" + state + "_color", fill == Green ? new Color("fffbed") : Ink);
        button.AddThemeColorOverride("font_disabled_color", new Color("806449"));
    }
}
