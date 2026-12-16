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
        private const int CardsPerPage = 6;
        private sealed record CardSlot(Button Button, JournalModel Model, Label Title, Label Status, Label Summary)
        {
            internal string Id = "";
        }

        private PanelContainer _cover = null!;
        private Control? _statusCard;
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
            JournalSection.Plants => PaperHud.L("植被", "Plants"),
            JournalSection.Animals => PaperHud.L("动物", "Animals"),
            _ => PaperHud.L("外形", "Forms")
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
            PaperHud.FocusRing(button);
            return button;
        }

        private void CycleFocus(bool backwards)
        {
            var choices = new[] { _back, _previous, _next }.Concat(_chapters.Values)
                .Concat(_slots.Select(slot => slot.Button)).Append(_track).Append(_close)
                .Where(b => b.IsVisibleInTree() && !b.Disabled).ToArray();
            int index = Array.IndexOf(choices, GetViewport().GuiGetFocusOwner() as Button);
            choices[(index + (backwards ? -1 : 1) + choices.Length) % choices.Length].GrabFocus();
        }

        private void FitBook()
        {
            if (!Open) return;
            _cover.ResetSize();
            // Keep the top edge fixed when turning pages or reading a shorter entry.
            float top = _statusCard is { Visible: true } ? _statusCard.GetRect().End.Y + 14 : 22;
            float bottom = Size.Y - 22;
            _cover.Position = new Vector2(22, Mathf.Clamp(top, 22, Mathf.Max(22, bottom - _cover.Size.Y)));
        }

        private void BuildBook()
        {
            _statusCard = _hud._status;
            _cover = Paper(this, new Color("526f5a"), 5, 18);
            _cover.Name = "JournalBook";
            _hud._paper.Frame(_cover, 10, 10);
            _cover.CustomMinimumSize = new(PaperHud.English ? 448 : 416, 0);
            _cover.MouseFilter = MouseFilterEnum.Stop;
            _cover.MouseForcePassScrollEvents = false;
            _cover.Hide();
            var shell = Column(Paper(_cover, Colors.Transparent, 7, 12), 9);
            _catalogue = Column(shell, 8);
            _catalogue.Name = "Catalogue";
            _catalogue.SizeFlagsVertical = SizeFlags.ExpandFill;
            var heading = Row(_catalogue);
            heading.AddThemeConstantOverride("separation", 9);
            Illustration(heading, "BookMark", 32, 32).Texture = _hud._paper.Icon(2);
            PaperHud.Emphasize(Text(heading, PaperHud.L("自然图鉴", "Field journal"), 21, true));
            _previous = ActionButton(heading, PaperHud.L("上页", "Prev"), () => TurnPage(-1), Colors.WhiteSmoke);
            _previous.Name = "PreviousPage";
            _page = Text(heading, "", 15);
            _next = ActionButton(heading, PaperHud.L("下页", "Next"), () => TurnPage(1), Colors.WhiteSmoke);
            _next.Name = "NextPage";
            var tabs = Row(_catalogue);
            tabs.AddThemeConstantOverride("separation", 6);
            foreach (var section in Enum.GetValues<JournalSection>())
            {
                var tab = ActionButton(tabs, "", () => ShowCatalogue(section), Sage);
                tab.ToggleMode = true;
                PaperHud.ButtonStyle(tab);
                tab.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                tab.Name = section.ToString();
                _chapters.Add(section, tab);
            }
            var list = Column(_catalogue, 6);
            for (int i = 0; i < CardsPerPage; i++) BuildCard(list);

            _detail = Column(shell, 9);
            _detail.Name = "SpeciesDetail";
            _detail.SizeFlagsVertical = SizeFlags.ExpandFill;
            var title = Row(_detail);
            title.AddThemeConstantOverride("separation", 12);
            _back = ActionButton(title, PaperHud.L("‹  目录", "‹  List"), BackToList, Sage);
            _back.Name = "BackToList";
            _name = Text(title, "", PaperHud.English ? 21 : 23, true);
            PaperHud.Emphasize(_name);
            _state = Text(title, "", 15);
            var scene = Paper(_detail, new Color("f5e9c6"), 0);
            var field = Illustration(scene, "JournalLandscape", 0, 124);
            field.Texture = _hud._paper.Landscape(5);
            field.SelfModulate = new Color(1, 1, 1, .75f);
            _portrait = Put(scene, new JournalModel { Name = "Portrait", Resolution = 256 });
            var conditions = Column(_detail, 6);
            var headingText = Text(conditions, PaperHud.L("适宜环境", "Ideal conditions"), 16);
            headingText.AddThemeColorOverride("font_color", new Color("496139"));
            PaperHud.Emphasize(headingText, 600);
            _ranges = Put(conditions, new GridContainer { Columns = 2, Name = "Conditions" });
            _ranges.AddThemeConstantOverride("h_separation", 6);
            _ranges.AddThemeConstantOverride("v_separation", 5);
            _facts = Text(_detail, "", 15);
            _facts.Name = "FieldNotes";
            _facts.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _origin = Text(_detail, "", 14);
            _origin.Name = "FirstSeen";
            _origin.AddThemeColorOverride("font_color", new Color("77512f"));
            _origin.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _detail.Hide();

            var footer = Row(shell);
            footer.AddThemeConstantOverride("separation", 9);
            _count = Text(footer, "", 15, true);
            _track = ActionButton(footer, PaperHud.L("留意", "Watch"), () =>
            {
                _book.Track(_selected!);
                RefreshDetail();
            }, Honey);
            _track.Name = "Track";
            PaperHud.ButtonStyle(_track, PaperHud.Green);
            _close = ActionButton(footer, PaperHud.L("合书  J", "Close  J"), CloseBook, Sage);
            _close.Name = "CloseBook";
            Resized += FitBook;
            if (_statusCard != null) _statusCard.Resized += FitBook;
            _cover.MinimumSizeChanged += FitBook;
        }

        private void BuildCard(Node parent)
        {
            var button = ActionButton(parent, "", null, new Color("fffaf0"));
            var card = Box(new Color("fff6dc"), 10, 7, 7);
            card.BorderColor = new Color("cdad75");
            card.BorderWidthBottom = 1;
            button.AddThemeStyleboxOverride("normal", card);
            button.AddThemeStyleboxOverride("hover", Box(new Color("ffdf92"), 10, 7, 7));
            button.CustomMinimumSize = new(0, 72);
            var row = Row(button);
            row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, margin: 7);
            row.MouseFilter = MouseFilterEnum.Ignore;
            row.AddThemeConstantOverride("separation", 10);
            var disk = Paper(row, new Color("e5eac9"), 2, 28);
            disk.MouseFilter = MouseFilterEnum.Ignore;
            var model = Put(disk, new JournalModel { CustomMinimumSize = new(54, 54), Resolution = 112 });
            var text = Column(row, 3);
            text.MouseFilter = MouseFilterEnum.Ignore;
            text.Alignment = BoxContainer.AlignmentMode.Center;
            text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var heading = Row(text);
            heading.MouseFilter = MouseFilterEnum.Ignore;
            var title = Text(heading, "", 18, true);
            PaperHud.Emphasize(title, 600);
            var status = Text(heading, "", 14);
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
            if (e.Host != null) lines.Add(PaperHud.L("伴生于", "With ") + JournalCopy.Species(e.Host.Id, e.Host.DisplayName));
            else if (e.Species.MinElevationMeters > 0) lines.Add($"{PaperHud.L("高程", "Elevation")} ≥{Number(e.Species.MinElevationMeters)} m");
            foreach (var r in e.Ranges().OrderBy(r => r.Factor switch
            {
                NicheFactor.Temperature => 0,
                NicheFactor.Slope when r.Limits.Y > 0 => 1,
                NicheFactor.Depth when r.Limits.Z > 0.05f => 2,
                _ => 3
            }))
            {
                lines.Add($"{JournalCopy.Factor(r)} {JournalCopy.Value(r)}");
                if (lines.Count == 2) break;
            }
            return string.Join(PaperHud.L("   ·   ", "  ·  "), lines);
        }

        private string State(JournalEntry e) => _book[e.Id] switch
        {
            { Unread: true } => PaperHud.L("已收录 · 新", "New"),
            not null => PaperHud.L("已收录", "Logged"),
            _ => _book.Target == e.Id ? PaperHud.L("留意中", "Watching") : PaperHud.L("未发现", "Unseen")
        };

        private string CountLabel => _book.SaveFailed ? PaperHud.L("图鉴暂时无法保存", "Save failed") :
            $"{PaperHud.L("主册", "Species")}  {FoundCount}/{MainCount}";

        private JournalEntry[] PageEntries() => _entries.Where(e => e.Section == _section)
            .Skip(_pages.GetValueOrDefault(_section) * CardsPerPage).Take(CardsPerPage).ToArray();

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
            int pages = Math.Max(1, (_entries.Count(e => e.Section == section) + CardsPerPage - 1) / CardsPerPage);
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
                tab.SetPressedNoSignal(key == section);
            }
            _count.Text = _book.SaveFailed ? CountLabel : section == JournalSection.Forms
                ? PaperHud.L("海草、枝状珊瑚和海龟仅供观察", "Scenery only · Seagrass, coral, turtles")
                : FoundCount == MainCount ? $"{PaperHud.L("主册已集齐", "Complete")}  {MainCount}/{MainCount}" : CountLabel;
            var entries = PageEntries();
            Button focused = _chapters[section];
            for (int i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                slot.Button.Visible = i < entries.Length;
                if (!slot.Button.Visible) continue;
                var e = entries[i];
                slot.Id = e.Id;
                slot.Button.Name = e.Id.Replace(':', '_');
                slot.Title.Text = JournalCopy.Name(e);
                slot.Status.Text = State(e);
                slot.Status.AddThemeColorOverride("font_color", StateColor(e));
                slot.Summary.Text = Summary(e);
                slot.Model.ShowSpecies(e, _book[e.Id] != null);
                slot.Button.AccessibilityName = $"{slot.Title.Text}　{slot.Status.Text}　{slot.Summary.Text}";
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
            _pages[_section] = _entries.Where(e => e.Section == _section).TakeWhile(e => e.Id != id).Count() / CardsPerPage;
            _book.Read(id);
            _catalogue.Hide();
            _detail.Show();
            _name.Text = JournalCopy.Name(entry);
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
            foreach (var range in entry.Ranges()) Requirement(JournalCopy.Factor(range), JournalCopy.Value(range));
            if (entry.Host == null)
            {
                Requirement(PaperHud.L("高程", "Elevation"), $"≥ {Number(d.MinElevationMeters)} m");
                if (d.MinSedimentMeters > 0) Requirement(PaperHud.L("沉积", "Sediment"), $"≥ {Number(d.MinSedimentMeters)} m");
            }
            if (entry.Section == JournalSection.Animals)
            {
                string food = string.Join(PaperHud.L("、", ", "), d.RequiredFloraIds.Select(key =>
                    _book.Entries.TryGetValue(key, out var foodEntry) ? JournalCopy.Name(foodEntry) : key));
                _facts.Text = food.Length == 0 ? "" : PaperHud.L(
                    $"食源　{food}\n半径 {Number(d.DependencyRadiusMeters)} m 内，植被覆盖 ≥ {Number(d.MinFloraCoverage)}",
                    $"Food · {food}\nPlant cover ≥ {Number(d.MinFloraCoverage)} within {Number(d.DependencyRadiusMeters)} m");
                _facts.TooltipText = food.Length == 0 ? "" : PaperHud.L("每格取以上植被中最高的生物量，再求区域平均值。",
                    "Average the highest food plant biomass in each cell across the area.");
            }
            else
            {
                string source = entry.Host is { } host
                    ? PaperHud.L($"伴生于{host.DisplayName}　宿主生物量", $"{JournalCopy.Species(host.Id, host.DisplayName)} · Host biomass")
                    : PaperHud.L("生物量", "Biomass");
                _facts.Text = $"{source} > {Number((entry.Host ?? d).VisibleThreshold)}";
                if (entry.Host == null && d.DisplayTemperatureC != new Vector4(-100, -100, 100, 100))
                    _facts.Text += PaperHud.L("　外形适温 ", " · Visible at ") +
                        JournalCopy.Value(new NicheRange(NicheFactor.DisplayTemperature, d.DisplayTemperatureC));
                _facts.TooltipText = PaperHud.L("还需有生长位置。靠近时更容易看清。", "Needs room to grow. Look closer to spot it.");
            }
            _facts.Visible = _facts.Text.Length > 0;
            _facts.MouseFilter = MouseFilterEnum.Pass;
            _origin.Visible = _book[id] != null;
            if (_book[id] is { } record)
                _origin.Text = JournalCopy.FirstSeen(record);
            RefreshDetail();
            FitBook();
            _back.GrabFocus();
        }

        private Color StateColor(JournalEntry entry) => _book[entry.Id] switch
        {
            { Unread: true } => new Color("984a16"),
            not null => new Color("496139"),
            _ => _book.Target == entry.Id ? new Color("8c541a") : new Color("736b55")
        };

        private void RefreshDetail()
        {
            var e = _book.Entries[_selected!];
            _state.Text = Category(e.Section) + PaperHud.L("　", " · ") + State(e);
            _state.AddThemeColorOverride("font_color", StateColor(e));
            _track.Visible = _book[e.Id] == null;
            _track.Text = _book.Target == e.Id ? PaperHud.L("取消留意", "Stop watching") : PaperHud.L("留意", "Watch");
            _count.Text = CountLabel;
            UpdateButton();
        }
    }
}
