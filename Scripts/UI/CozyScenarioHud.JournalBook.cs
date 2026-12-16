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
        private const int CardsPerPage = 4, Spread = CardsPerPage * 2;
        private sealed record CardSlot(Button Button, JournalModel Model, Label Title, Label Status, Label Summary)
        {
            internal string Id = "";
        }

        private ColorRect _shade = null!;
        private PanelContainer _cover = null!;
        private VBoxContainer _catalogue = null!, _detail = null!;
        private Label _count = null!, _name = null!, _state = null!, _origin = null!, _facts = null!, _page = null!;
        private Button _track = null!, _close = null!, _back = null!, _previous = null!, _next = null!;
        private GridContainer _ranges = null!;
        private JournalModel _portrait = null!;
        private readonly Dictionary<JournalSection, Button> _chapters = [];
        private readonly List<CardSlot> _slots = [];
        private readonly Dictionary<JournalSection, int> _pages = [];
        private JournalSection _section;
        private string? _selected;

        private static string Category(JournalSection section) => section switch
        {
            JournalSection.Plants => "植被", JournalSection.Animals => "动物", _ => "外形"
        };

        private static PanelContainer Paper(Node parent, Color color, int padding, int radius = 12)
        {
            var p = Put(parent, new PanelContainer());
            p.AddThemeStyleboxOverride("panel", Box(color, radius, padding, padding));
            return p;
        }

        private Button ActionButton(Node parent, string text, Action? action, Color color)
        {
            var button = _hud.Chip(parent, text, action, color);
            button.FocusMode = FocusModeEnum.All;
            button.AddThemeFontSizeOverride("font_size", 16);
            button.AddThemeColorOverride("font_focus_color", Ink);
            var focus = Box(Colors.Transparent, 12);
            focus.SetBorderWidthAll(2);
            focus.BorderColor = new Color("659583");
            button.AddThemeStyleboxOverride("focus", focus);
            return button;
        }

        private void CycleFocus(bool backwards)
        {
            var choices = _chapters.Values.Concat(_slots.Select(slot => slot.Button))
                .Append(_previous).Append(_next).Append(_back).Append(_track).Append(_close)
                .Where(b => b.IsVisibleInTree() && !b.Disabled).ToArray();
            int index = Array.IndexOf(choices, GetViewport().GuiGetFocusOwner() as Button);
            choices[(index + (backwards ? -1 : 1) + choices.Length) % choices.Length].GrabFocus();
        }

        private void FitBook()
        {
            int rows = Math.Max(1, (_slots.Count(slot => slot.Button.Visible) + 1) / 2);
            var limit = _detail.Visible ? new Vector2(620, 382) : new Vector2(860, 490 - (CardsPerPage - rows) * 85);
            _cover.Size = (_shade.Size - new Vector2(36, 48)).Min(limit);
            _cover.Position = ((_shade.Size - _cover.Size) * 0.5f).Round();
        }

        private void BuildBook()
        {
            _shade = Put(this, new ColorRect
            {
                Name = "JournalBook", Color = new("112f325e"), MouseFilter = MouseFilterEnum.Stop,
                MouseForcePassScrollEvents = false, Visible = false
            });
            _shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            _cover = Paper(_shade, new Color("526f5a"), 6, 20);
            _cover.Name = "JournalCover";
            _cover.SetAnchorsPreset(LayoutPreset.Center);
            var shell = Column(Paper(_cover, new Color("f7f1df"), 13, 15), 9);
            _catalogue = Column(shell, 10);
            _catalogue.Name = "Catalogue";
            _catalogue.SizeFlagsVertical = SizeFlags.ExpandFill;
            var heading = Row(_catalogue);
            heading.AddThemeConstantOverride("separation", 9);
            Text(heading, "自然图鉴", 23, true);
            foreach (var section in Enum.GetValues<JournalSection>())
            {
                var tab = ActionButton(heading, "", () => ShowCatalogue(section), Sage);
                tab.Name = section.ToString();
                _chapters.Add(section, tab);
            }
            var pages = Row(_catalogue);
            pages.AddThemeConstantOverride("separation", 5);
            pages.SizeFlagsVertical = SizeFlags.ExpandFill;
            for (int leaf = 0; leaf < 2; leaf++)
            {
                var paper = Paper(pages, new Color(leaf == 0 ? "eee8d5" : "f0ebd9"), 9);
                paper.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                var list = Column(paper, 7);
                for (int i = 0; i < CardsPerPage; i++) BuildCard(list);
            }

            _detail = Column(shell, 9);
            _detail.Name = "SpeciesDetail";
            _detail.SizeFlagsVertical = SizeFlags.ExpandFill;
            var title = Row(_detail);
            title.AddThemeConstantOverride("separation", 12);
            _back = ActionButton(title, "‹  目录", BackToList, Sage);
            _back.Name = "BackToList";
            _name = Text(title, "", 23, true);
            _state = Text(title, "", 15);
            var body = Row(_detail);
            body.AddThemeConstantOverride("separation", 12);
            body.SizeFlagsVertical = SizeFlags.ExpandFill;
            _portrait = Put(Paper(body, new Color("e3ecd9"), 6),
                new JournalModel { Name = "Portrait", CustomMinimumSize = new(144, 142), Resolution = 256 });
            var conditions = Column(body, 6);
            conditions.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            Text(conditions, "适宜环境", 16);
            _ranges = Put(conditions, new GridContainer { Columns = 2, Name = "Conditions" });
            _ranges.AddThemeConstantOverride("h_separation", 6);
            _ranges.AddThemeConstantOverride("v_separation", 5);
            _facts = Text(_detail, "", 15);
            _facts.Name = "FieldNotes";
            _facts.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _origin = Text(_detail, "", 14);
            _origin.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _detail.Hide();

            var footer = Row(shell);
            footer.AddThemeConstantOverride("separation", 9);
            _count = Text(footer, "", 15, true);
            _previous = ActionButton(footer, "上页", () => TurnPage(-1), Colors.WhiteSmoke);
            _previous.Name = "PreviousSpread";
            _page = Text(footer, "", 15);
            _next = ActionButton(footer, "下页", () => TurnPage(1), Colors.WhiteSmoke);
            _next.Name = "NextSpread";
            _track = ActionButton(footer, "留意", () =>
            {
                _book.Track(_selected!);
                RefreshDetail();
            }, Honey);
            _track.Name = "Track";
            _close = ActionButton(footer, "合书  J", CloseBook, Sage);
            _close.Name = "CloseBook";
            _shade.Resized += FitBook;
            _cover.MinimumSizeChanged += FitBook;
        }

        private void BuildCard(Node parent)
        {
            var button = ActionButton(parent, "", null, new Color("fffaf0"));
            button.CustomMinimumSize = new(0, 78);
            var row = Row(button);
            row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, margin: 8);
            row.MouseFilter = MouseFilterEnum.Ignore;
            row.AddThemeConstantOverride("separation", 10);
            var model = Put(row, new JournalModel { CustomMinimumSize = new(58, 58), Resolution = 112 });
            var text = Column(row, 3);
            text.MouseFilter = MouseFilterEnum.Ignore;
            text.Alignment = BoxContainer.AlignmentMode.Center;
            text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var heading = Row(text);
            heading.MouseFilter = MouseFilterEnum.Ignore;
            var title = Text(heading, "", 18, true);
            var status = Text(heading, "", 13);
            status.Name = "Status";
            var summary = Text(text, "", 15);
            summary.Name = "Summary";
            summary.ClipText = true;
            var slot = new CardSlot(button, model, title, status, summary);
            button.Pressed += () => SelectEntry(slot.Id);
            _slots.Add(slot);
        }

        private static string Summary(JournalEntry e)
        {
            var lines = new List<string>();
            if (e.Host != null) lines.Add("伴生于" + e.Host.DisplayName);
            else if (e.Species.MinElevationMeters > 0) lines.Add($"高程 ≥{Number(e.Species.MinElevationMeters)} m");
            foreach (var r in e.Ranges().OrderBy(r => r.Factor switch
            {
                NicheFactor.Temperature => 0,
                NicheFactor.Slope when r.Limits.Y > 0 => 1,
                NicheFactor.Depth when r.Limits.Z > 0.05f => 2,
                _ => 3
            }))
            {
                lines.Add($"{r.Name} {r.Ideal}");
                if (lines.Count == 2) break;
            }
            return string.Join("   ·   ", lines);
        }

        private string State(JournalEntry e) => _book[e.Id] switch
        {
            { Unread: true } => "已收录 · 新",
            not null => "已收录",
            _ => _book.Target == e.Id ? "留意中" : "未发现"
        };

        private JournalEntry[] SpreadEntries() => _entries.Where(e => e.Section == _section)
            .Skip(_pages.GetValueOrDefault(_section) * Spread).Take(Spread).ToArray();

        private void TurnPage(int step)
        {
            _pages[_section] = _pages.GetValueOrDefault(_section) + step;
            ShowCatalogue(_section);
        }

        private void BackToList() => ShowCatalogue(_section, _selected);

        private void ShowCatalogue(JournalSection section, string? focus = null)
        {
            _section = section;
            _detail.Hide();
            _catalogue.Show();
            _track.Hide();
            int pages = Math.Max(1, (_entries.Count(e => e.Section == section) + Spread - 1) / Spread);
            int current = Math.Clamp(_pages.GetValueOrDefault(section), 0, pages - 1);
            _pages[section] = current;
            _previous.Visible = _next.Visible = _page.Visible = pages > 1;
            _previous.Disabled = current == 0;
            _next.Disabled = current == pages - 1;
            _page.Text = $"{current + 1} / {pages}";
            foreach (var (key, tab) in _chapters)
            {
                var all = _entries.Where(e => e.Section == key).ToArray();
                tab.Text = $"{Category(key)}  {all.Count(e => _book[e.Id] != null)}/{all.Length}";
                tab.AddThemeStyleboxOverride("normal", Box(key == section ? new Color("b1d6b7") : new Color("e8e4d4"), 13, 12));
            }
            _count.Text = section == JournalSection.Forms ? "水下随记   海草、枝状珊瑚和海龟仅供观察" :
                FoundCount == MainCount ? $"主册已集齐  {MainCount}/{MainCount}" : $"主册  {FoundCount}/{MainCount}";
            if (_book.SaveFailed) _count.Text = "图鉴暂时无法保存";
            var entries = SpreadEntries();
            int left = (entries.Length + 1) / 2;
            Button focused = _chapters[section];
            for (int i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                int index = i < CardsPerPage ? i : left + i - CardsPerPage;
                slot.Button.Visible = i < left || (i >= CardsPerPage && index < entries.Length);
                if (!slot.Button.Visible) continue;
                var e = entries[index];
                slot.Id = e.Id;
                slot.Button.Name = e.Id.Replace(':', '_');
                slot.Title.Text = e.Name;
                slot.Status.Text = State(e);
                slot.Status.AddThemeColorOverride("font_color", _book[e.Id] == null ? new Color("817963") : Ink);
                slot.Summary.Text = Summary(e);
                slot.Model.ShowSpecies(e, _book[e.Id] != null);
                slot.Button.AccessibilityName = $"{e.Name}　{slot.Status.Text}　{slot.Summary.Text}";
                if (e.Id == focus) focused = slot.Button;
            }
            FitBook();
            focused.GrabFocus();
        }

        private void SelectEntry(string id)
        {
            var entry = _book.Entries[id];
            _selected = id;
            _section = entry.Section;
            _pages[_section] = _entries.Where(e => e.Section == _section).TakeWhile(e => e.Id != id).Count() / Spread;
            _book.Read(id);
            _catalogue.Hide();
            _detail.Show();
            _previous.Hide();
            _page.Hide();
            _next.Hide();
            _name.Text = entry.Name;
            _portrait.ShowSpecies(entry, _book[id] != null);
            foreach (var child in _ranges.GetChildren())
            {
                _ranges.RemoveChild(child);
                child.QueueFree();
            }
            void Requirement(string label, string value)
            {
                var paper = Paper(_ranges, new Color("fffaf0"), 5, 6);
                paper.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                var line = Row(paper);
                Text(line, label, 14, true);
                Text(line, value, 15);
            }
            var d = entry.Species;
            foreach (var range in entry.Ranges()) Requirement(range.Name, range.Ideal);
            if (entry.Host == null)
            {
                Requirement("高程", $"≥ {Number(d.MinElevationMeters)} m");
                if (d.MinSedimentMeters > 0) Requirement("沉积", $"≥ {Number(d.MinSedimentMeters)} m");
            }
            if (entry.Section == JournalSection.Animals)
            {
                string food = string.Join("、", d.RequiredFloraIds.Select(key => _book.Entries.GetValueOrDefault(key)?.Name ?? key));
                _facts.Text = food.Length == 0 ? "" :
                    $"食源　{food}\n半径 {Number(d.DependencyRadiusMeters)} m 内，植被覆盖 ≥ {Number(d.MinFloraCoverage)}";
                _facts.TooltipText = food.Length == 0 ? "" : "每格取以上植被中最高的生物量，再求区域平均值。";
            }
            else
            {
                string host = entry.Host == null ? "" : $"伴生于{entry.Host.DisplayName}　";
                _facts.Text = $"{host}{(entry.Host == null ? "" : "宿主")}生物量 > {Number((entry.Host ?? d).VisibleThreshold)}";
                if (entry.Host == null && d.DisplayTemperatureC != new Vector4(-100, -100, 100, 100))
                    _facts.Text += $"　外形适温 {new NicheRange(NicheFactor.DisplayTemperature, d.DisplayTemperatureC).Ideal}";
                _facts.TooltipText = "还需有生长位置。靠近时更容易看清。";
            }
            _facts.Visible = _facts.Text.Length > 0;
            _facts.MouseFilter = MouseFilterEnum.Pass;
            _origin.Visible = _book[id] != null;
            if (_book[id] is { } record)
                _origin.Text = $"初见　{record.Scenario} · {record.Region} · 第 {record.Seconds:0.#} 秒";
            RefreshDetail();
            FitBook();
            _back.GrabFocus();
        }

        private void RefreshDetail()
        {
            var e = _book.Entries[_selected!];
            _state.Text = $"{Category(e.Section)}　{State(e)}";
            _track.Visible = _book[e.Id] == null;
            _track.Text = _book.Target == e.Id ? "取消留意" : "留意";
            _count.Text = _book.SaveFailed ? "图鉴暂时无法保存" : $"主册  {FoundCount}/{MainCount}";
            UpdateButton();
        }
    }
}
