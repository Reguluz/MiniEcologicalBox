using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using InModifiedYear.Journal;
using static InModifiedYear.Journal.NicheRange;

namespace InModifiedYear.UI;

public partial class CozyScenarioHud
{
    private sealed partial class JournalLayer
    {
        private ColorRect _shade = null!;
        private ScrollContainer _index = null!, _details = null!;
        private Label _count = null!, _name = null!, _state = null!, _origin = null!, _instruction = null!, _footer = null!;
        private Button _track = null!, _close = null!;
        private VBoxContainer _ranges = null!;
        private JournalModel _portrait = null!;
        private readonly Dictionary<JournalSection, Button> _chapters = [];
        private readonly Dictionary<string, Button> _rows = [];
        private string? _selected;

        private static string Category(JournalSection section) => section switch
        {
            JournalSection.Plants => "植被", JournalSection.Animals => "动物", _ => "外形"
        };

        private static PanelContainer Paper(Node parent, Color color, int padding, int radius = 16)
        {
            var p = Put(parent, new PanelContainer());
            p.AddThemeStyleboxOverride("panel", Box(color, radius, padding, padding));
            return p;
        }

        private static Label Paragraph(Node parent, string content, int size = 17)
        {
            var label = Text(parent, content, size, true);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.AddThemeConstantOverride("line_spacing", 5);
            return label;
        }

        private static ScrollContainer Scroll(Node parent)
        {
            return Put(parent, new ScrollContainer
            {
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                SizeFlagsVertical = SizeFlags.ExpandFill, FollowFocus = true, MouseForcePassScrollEvents = false
            });
        }

        private Button ActionButton(Node parent, string text, Action action, Color color)
        {
            var button = _hud.Chip(parent, text, action, color);
            button.FocusMode = FocusModeEnum.All;
            button.CustomMinimumSize = new(0, 42);
            button.AddThemeFontSizeOverride("font_size", 17);
            button.AddThemeColorOverride("font_focus_color", Ink);
            var focus = Box(Colors.Transparent, 13);
            focus.SetBorderWidthAll(2);
            focus.BorderColor = Ink;
            button.AddThemeStyleboxOverride("focus", focus);
            return button;
        }

        private void CycleFocus(bool backwards)
        {
            var choices = _chapters.Values.Concat(_rows.Values).Append(_track).Append(_close)
                .Where(b => b.IsVisibleInTree()).ToArray();
            int index = Array.IndexOf(choices, GetViewport().GuiGetFocusOwner() as Button);
            choices[(index + (backwards ? -1 : 1) + choices.Length) % choices.Length].GrabFocus();
        }

        private void BuildBook()
        {
            _shade = Put(this, new ColorRect
            {
                Name = "JournalBook", Color = new("112f32a8"), MouseFilter = MouseFilterEnum.Stop,
                MouseForcePassScrollEvents = false, Visible = false
            });
            _shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            var cover = Paper(_shade, new Color("486a59"), 12, 26);
            cover.SetAnchorsPreset(LayoutPreset.Center);
            void Fit()
            {
                Vector2 size = (_shade.Size - new Vector2(72, 100)).Min(new Vector2(1330, 858));
                cover.Size = size;
                cover.Position = (_shade.Size - size) * 0.5f;
            }
            _shade.Resized += Fit;
            _shade.VisibilityChanged += Fit;
            var pages = Row(cover);
            pages.AddThemeConstantOverride("separation", 6);

            var left = Paper(pages, new Color("f4efdc"), 27);
            left.CustomMinimumSize = new(502, 0);
            var catalogue = Column(left, 14);
            var heading = Row(catalogue);
            Text(heading, "自然图鉴", 33, true);
            _count = Text(heading, "", 18);
            _count.VerticalAlignment = VerticalAlignment.Center;
            Paragraph(catalogue, "在教学或沙盒中，把动植物移到画面中央观察即可收录。宿主外形另记在附页。");
            var tabs = Row(catalogue);
            tabs.AddThemeConstantOverride("separation", 7);
            foreach (var section in Enum.GetValues<JournalSection>())
            {
                var button = ActionButton(tabs, "", () =>
                {
                    if (_entries.FirstOrDefault(e => e.Section == section) is { } first) SelectEntry(first.Id);
                }, Sage);
                button.Name = section.ToString();
                button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                _chapters.Add(section, button);
            }
            _index = Scroll(catalogue);
            var list = Column(_index, 6);
            list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            foreach (var e in _entries)
            {
                var row = ActionButton(list, "", () => SelectEntry(e.Id), Colors.White);
                row.Name = e.Id.Replace(':', '_');
                row.Alignment = HorizontalAlignment.Left;
                row.ClipText = true;
                row.CustomMinimumSize = new(0, 44);
                _rows.Add(e.Id, row);
            }
            Paragraph(catalogue, "水下观察笔记　海草、枝状珊瑚和海龟属于水下景观，可在近景观察，不计入收集。", 15);

            var right = Paper(pages, new Color("fffaf0"), 30);
            right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var sheet = Column(right, 16);
            var title = Row(sheet);
            _name = Text(title, "", 32, true);
            _state = Text(title, "", 18);
            _state.VerticalAlignment = VerticalAlignment.Center;
            _details = Scroll(sheet);
            var body = Column(_details, 15);
            body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var hero = Row(Paper(body, new Color("e5efdc"), 16));
            hero.AddThemeConstantOverride("separation", 24);
            _portrait = Put(hero, new JournalModel { Name = "Portrait", CustomMinimumSize = new(230, 192) });
            var summary = Column(hero, 13);
            summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            summary.Alignment = BoxContainer.AlignmentMode.Center;
            _origin = Paragraph(summary, "", 19);
            _instruction = Paragraph(summary, "", 17);
            Text(body, "关键生态需求  ·  满分区间", 21);
            _ranges = Column(body, 5);
            Paragraph(body, "区间含两端。线索模型随适配程度缩放。追踪后，中键平移、滚轮拉近，把金色标记对准中央观察区。", 16);
            var footer = Row(sheet);
            footer.AddThemeConstantOverride("separation", 12);
            _footer = Paragraph(footer, "", 16);
            _footer.VerticalAlignment = VerticalAlignment.Center;
            _track = ActionButton(footer, "追踪目标", () =>
            {
                _book.Track(_selected!);
                SelectEntry(_selected!);
            }, Honey);
            _track.Name = "Track";
            _close = ActionButton(footer, "合书  Esc", CloseBook, Sage);
            _close.Name = "CloseBook";
        }

        private void SelectEntry(string id)
        {
            bool changed = id != _selected;
            _selected = id;
            _book.Read(id);
            var entry = _book.Entries[id];
            var d = entry.Species;
            var record = _book[id];
            bool tracked = _book.Target == id;
            UpdateButton();
            _count.Text = FoundCount == MainCount ? $"主册已集齐  {MainCount}/{MainCount}" : $"主册  {FoundCount}/{MainCount}";
            foreach (var (section, tab) in _chapters)
            {
                var all = _entries.Where(e => e.Section == section).ToArray();
                tab.Text = $"{Category(section)}  {all.Count(e => _book[e.Id] != null)}/{all.Length}";
                tab.AddThemeStyleboxOverride("normal", Box(section == entry.Section ? new Color("b1d6b7") : new Color("e5e4d6"), 14, 10));
            }
            int n = 0;
            foreach (var item in _entries)
            {
                var row = _rows[item.Id];
                row.Visible = item.Section == entry.Section;
                if (!row.Visible) continue;
                string status = _book[item.Id] switch
                {
                    { Unread: true } => "已收录 · 新",
                    not null => "已收录",
                    _ => _book.Target == item.Id ? "追踪中" : "未发现"
                };
                row.Text = $"{++n:00}　{item.Name}　　{status}";
                row.AddThemeStyleboxOverride("normal", Box(item.Id == id ? new Color("f3d29a") : new Color("fffaf0"), 12, 16));
            }
            Callable.From(() => _index.EnsureControlVisible(_rows[id])).CallDeferred();
            if (changed) _details.ScrollVertical = 0;
            _name.Text = entry.Name;
            _state.Text = $"{Category(entry.Section)}　 /  " + (record != null ? "已收录" : tracked ? "追踪中" : "未发现");
            _portrait.ShowSpecies(entry, record != null);
            _origin.Text = record == null ? "模型预览 · 尚未收录" :
                $"首次发现 · {record.Scenario}\n沙盘{record.Region}　模拟第 {record.Seconds:0.#} 秒";
            if (entry.Section == JournalSection.Animals)
            {
                string food = string.Join("、", d.RequiredFloraIds.Select(key => _book.Entries.GetValueOrDefault(key)?.Name ?? key));
                _instruction.Text = food.Length == 0 ? "环境适宜时，等待个体实际迁入。" :
                    $"半径 {Number(d.DependencyRadiusMeters)} m 内，{food}每格取最高生物量，平均值须 ≥ {Number(d.MinFloraCoverage)}。还要等个体迁入。";
            }
            else
            {
                string host = entry.Host == null ? "" : $"宿主{entry.Host.DisplayName}的";
                _instruction.Text = $"{host}生物量须 > {Number((entry.Host ?? d).VisibleThreshold)}，并有实际布点。拉近镜头观察模型。";
                if (entry.Host != null) _instruction.Text += "宿主本体可不显示，外形独立收录。";
                else if (d.DisplayTemperatureC != new Vector4(-100, -100, 100, 100))
                    _instruction.Text += $"本体显示的满值温度为 {new NicheRange(NicheFactor.DisplayTemperature, d.DisplayTemperatureC).Ideal}。";
            }

            foreach (var child in _ranges.GetChildren())
            {
                _ranges.RemoveChild(child);
                child.QueueFree();
            }
            void Requirement(string label, string value)
            {
                var panel = Paper(_ranges, _ranges.GetChildCount() % 2 == 0 ? new Color("f1efdf") : new Color("faf5e9"), 8, 7);
                var line = Row(panel);
                Text(line, "  " + label, 17, true);
                Text(line, value + "  ", 18);
            }
            foreach (var range in entry.Ranges()) Requirement(range.Name, range.Ideal);
            if (entry.Host == null)
            {
                Requirement("高程", $"≥ {Number(d.MinElevationMeters)} m");
                if (d.MinSedimentMeters > 0) Requirement("沉积厚度", $"≥ {Number(d.MinSedimentMeters)} m");
            }
            _track.Visible = record == null;
            _track.Text = tracked ? "取消追踪" : "追踪目标";
            _footer.Text = _book.SaveFailed ? "暂时无法读写图鉴进度" :
                _book.Target is { } target ? $"追踪中 · {_book.Entries[target].Name}" :
                record == null ? "选定后优先提示这条线索" : "已记入图鉴，换课或重进仍保留";
        }
    }
}
