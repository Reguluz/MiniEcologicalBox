using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using InModifiedYear.Core;
using InModifiedYear.Ecology;
using InModifiedYear.Journal;
using InModifiedYear.Simulation;

namespace InModifiedYear.UI;

public partial class CozyScenarioHud
{
    private JournalLayer? _journal;
    partial void BuildJournal(Node header)
    {
        _journalIsOpen = () => _journal?.Open == true;
        var button = Chip(header, PaperHud.L("图鉴  J", "Journal  J"), () => _journal?.ShowBook(), Sage);
        button.Name = "JournalButton";
        _journal = Put(this, new JournalLayer { Name = "SpeciesJournal", ProcessPriority = 2 });
        _journal.Initialize(this, button);
    }

    private sealed partial class JournalLayer : Control
    {
        private CozyScenarioHud _hud = null!;
        private GameBootstrap Game => _hud._game;
        private SpeciesJournal _book = null!;
        private FloraMultiMeshRenderer _flora = null!;
        private FaunaRoamController _fauna = null!;
        private SimulationSnapshot? _sample;
        private Button _button = null!;
        private SimulationClock.SpeedPreset _speed;
        private Control? _oldFocus;
        private bool _cameraActive, _debugVisible, _environmentVisible, _tutorialVisible;
        internal bool Open => _cover.Visible;
        internal bool HasEntry(string id) => _book.Entries.ContainsKey(id);
        private PanelContainer _notice = null!;
        private Label _message = null!;
        private JournalModel _mini = null!;
        private string? _noticeId, _newId, _targetBeforeReading, _lastHint;
        private int _newCount, _shownCount, _cursor;
        private double _noticeLeft, _cooldown, _scanLeft, _observeLeft;
        private bool _announcement;
        private JournalEntry[] _entries = [];
        private readonly HashSet<string> _suggested = [];
        private readonly Dictionary<string, (Vector3 Point, float Distance)> _nearby = [];
        private Transform3D _cameraSpace;
        private Projection _projection;
        private Vector2 _viewSize;
        private float Radius => _viewSize.Y * 0.115f;
        private int MainCount => _entries.Count(e => e.Host == null);
        private int FoundCount => _entries.Count(e => e.Host == null && _book[e.Id] != null);

        internal void Initialize(CozyScenarioHud hud, Button button)
        {
            _hud = hud;
            _button = button;
            MouseFilter = MouseFilterEnum.Ignore;
            SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            _book = new SpeciesJournal(hud.Ecology.Species.All, ProjectSettings.GlobalizePath("user://species_journal.json"));
            _entries = _book.Entries.Values.ToArray();
            _flora = Game.GetNode<FloraMultiMeshRenderer>("FloraMultiMeshRenderer");
            _fauna = Game.GetNode<FaunaRoamController>("FaunaRoamController");
            _notice = Inset(hud._right, "JournalNotice");
            _notice.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
            _notice.AddThemeStyleboxOverride("panel", Box(new Color("f0e1b8"), 10, 8, 3));
            var row = Row(_notice);
            row.AddThemeConstantOverride("separation", 6);
            _mini = Put(row, new JournalModel { CustomMinimumSize = new(28, 28), Resolution = 72 });
            _message = Text(row, "", 15);
            _message.Name = "JournalMessage";
            _message.VerticalAlignment = VerticalAlignment.Center;
            var open = Put(_notice, new Button
            {
                Name = "ShowEntry", Flat = true, FocusMode = FocusModeEnum.None,
                AccessibilityName = PaperHud.L("查看图鉴", "Open journal"), MouseDefaultCursorShape = CursorShape.PointingHand
            });
            foreach (var state in new[] { "normal", "hover", "pressed" })
                open.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
            open.Pressed += () => ShowBook(_noticeId);
            _notice.Hide();
            BuildBook();
            UpdateButton();
            hud.Ecology.EcologyUpdated += Sample;
            hud.Pipeline.DomainChanged += Invalidate;
            hud.Pipeline.SimulationReset += OnReset;
        }

        public override void _ExitTree()
        {
            if (_hud == null) return;
            _hud.Ecology.EcologyUpdated -= Sample;
            _hud.Pipeline.DomainChanged -= Invalidate;
            _hud.Pipeline.SimulationReset -= OnReset;
        }

        private void Sample() => _sample = _hud.Pipeline.LatestSnapshot;
        private void Invalidate(float previous)
        {
            _sample = null;
            _notice.Hide();
            _noticeLeft = _scanLeft = _observeLeft = 0;
            _nearby.Clear();
            _noticeId = null;
            _announcement = false;
            _newCount = _shownCount = 0;
            _newId = null;
        }

        private void OnReset()
        {
            CloseBook();
            Invalidate(0);
            _suggested.Clear();
            _lastHint = null;
            _cooldown = 0;
        }

        private void UpdateButton()
        {
            string badge = _book.SaveFailed ? " !" : _entries.Any(e => _book[e.Id]?.Unread == true) ? " •" : "";
            _button.Text = $"{PaperHud.L("图鉴", "Journal")} {FoundCount}/{MainCount}{badge}  J";
            _button.TooltipText = _book.SaveFailed ? PaperHud.L("图鉴进度未能读写，请检查存档目录。", "Check the journal save folder.") :
                _book.Target is { } id ? PaperHud.L("留意中 · ", "Watching · ") + JournalCopy.Name(_book.Entries[id]) :
                PaperHud.L("查看物种与栖息环境", "Explore species and habitats");
        }

        public override void _Input(InputEvent e)
        {
            if (_hud == null || _hud._viewing || _hud.LessonPickerOpen) return;
            if (Open && e is InputEventMouseButton { Pressed: true } click &&
                !_cover.GetGlobalRect().HasPoint(click.Position))
            {
                // Consume the dismissing click before re-enabling the terrain brush.
                GetViewport().SetInputAsHandled();
                if (click.ButtonIndex == MouseButton.Left) CloseBook();
                return;
            }
            if (e is not InputEventKey key) return;
            if (key.Keycode == Key.J || (Open && key.Keycode == Key.Escape))
            {
                if (key is { Pressed: true, Echo: false })
                {
                    if (Open && _detail.Visible && key.Keycode == Key.Escape) BackToList();
                    else if (Open) CloseBook();
                    else ShowBook();
                }
                GetViewport().SetInputAsHandled();
            }
            else if (Open)
            {
                if (_catalogue.Visible && key.Keycode is Key.Pageup or Key.Pagedown)
                {
                    if (key.Pressed) TurnPage(key.Keycode == Key.Pageup ? -1 : 1);
                }
                else if (key.Keycode is Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right)
                {
                    if (key.Pressed) CycleFocus(key.ShiftPressed || key.Keycode is Key.Up or Key.Left);
                }
                else if (key.Keycode is Key.Enter or Key.KpEnter) return;
                GetViewport().SetInputAsHandled();
            }
        }

        public override void _UnhandledInput(InputEvent e)
        {
            if (Open) GetViewport().SetInputAsHandled();
        }

        internal void ShowBook(string? id = null)
        {
            if (Open || _hud._viewing || _hud.LessonPickerOpen) return;
            _targetBeforeReading = _book.Target;
            _oldFocus = GetViewport().GuiGetFocusOwner();
            _hud.CloseOptions();
            _speed = Game.SimClock!.CurrentSpeed;
            Game.SimClock.SetSpeed(SimulationClock.SpeedPreset.Paused);
            _cameraActive = Game.CameraController!.IsProcessing();
            Game.CameraController.SetProcess(false);
            Game.ToolController!.SetViewing(true);
            _notice.Hide();
            _noticeLeft = 0;
            _announcement = false;
            _noticeId = null;
            _newCount = _shownCount = 0;
            _environmentVisible = _hud._environment.Visible;
            _hud._environment.Hide();
            _debugVisible = Game.DebugPanel?.Visible == true;
            _tutorialVisible = _hud._tutorial?.Visible == true;
            Game.DebugPanel?.Hide();
            _hud._tutorial?.Hide();
            _cover.Show();
            _hud.RefreshPanels();
            MoveToFront();
            if (id != null) SelectEntry(id);
            else ShowCatalogue(_section, _selected);
        }

        internal void CloseBook()
        {
            if (!Open) return;
            _cover.Hide();
            _hud.RefreshPanels();
            _hud._environment.Visible = _environmentVisible;
            if (_debugVisible) Game.DebugPanel?.Show();
            if (_tutorialVisible) _hud._tutorial?.Show();
            Game.CameraController!.SetProcess(_cameraActive);
            Game.ToolController!.SetViewing(false);
            Game.SimClock!.SetSpeed(_speed);
            if (IsInstanceValid(_oldFocus) && _oldFocus!.IsVisibleInTree()) _oldFocus.GrabFocus();
            if (_book.Target != _targetBeforeReading)
            {
                _lastHint = null;
                _cooldown = _book.Target == null ? 10 : 0;
            }
            _scanLeft = _observeLeft = 0;
        }

        // Project the packed world anchors with the same shifted lens used by
        // the main camera. Cache the matrices once per scan, not per tuft.
        private bool Observe(string id, Vector3 point)
        {
            var local = _cameraSpace * point;
            var clip = _projection * new Vector4(local.X, local.Y, local.Z, 1);
            float distance = clip.W <= 0 || Math.Abs(clip.Z) > clip.W ? float.MaxValue :
                (new Vector2(clip.X, clip.Y) * _viewSize * (0.5f / clip.W)).LengthSquared();
            if (distance > Radius * Radius)
            {
                if (!_nearby.TryGetValue(id, out var prev) || distance < prev.Distance)
                    _nearby[id] = (point, distance);
                return false;
            }
            _nearby.Remove(id);
            var uv = new Vector2(point.X, point.Z) / Game.ActiveConfig!.WorldSize + Vector2.One * 0.5f;
            bool goal = _book.Target == id;
            if (_book.Discover(id, new(_hud.Scenario.DisplayName, _sample!.SimTime, SpeciesJournal.Region(uv))))
            {
                if (_newCount++ == 0 || goal) _newId = id;
            }
            return true;
        }

        private bool Obscured => Open || _hud.LessonPickerOpen || _hud._viewing ||
            _hud._menu.Visible || _hud._guide.Visible || _hud._mixer.Visible || _hud._toast.Visible || _hud._banner.Visible;

        public override void _Process(double delta)
        {
            if (_sample == null) return;
            if (Open || _hud.LessonPickerOpen) { _notice.Hide(); return; }
            if (_book.Missing.Count != 0 && (_observeLeft -= delta) <= 0 && GetViewport().GetCamera3D() is { } camera)
            {
                _observeLeft = 0.2;
                _nearby.Clear();
                _viewSize = Size;
                _cameraSpace = camera.GetCameraTransform().AffineInverse();
                _projection = camera.GetCameraProjection();
                int before = _newCount;
                _flora.ObservePlants(_book.Missing, Observe);
                _fauna.ObserveAnimals(_book.Missing, Observe);
                if (_newCount != before)
                {
                    _book.Save();
                    UpdateButton();
                }
            }
            if (Obscured)
            {
                _notice.Hide();
                return;
            }
            _cooldown -= delta;
            _noticeLeft -= delta;
            if (_newCount > _shownCount)
            {
                // All arrivals during one notification share its original deadline.
                if (!_announcement || _noticeLeft <= 0) _noticeLeft = 3.8;
                _announcement = true;
                _noticeId = _newId;
                var entry = _book.Entries[_newId!];
                string count = _newCount > 1 ? PaperHud.L($" 等 {_newCount} 条", $" +{_newCount - 1}") : "";
                _message.Text = PaperHud.L("新收录 · ", "New · ") + JournalCopy.Name(entry) + count;
                _mini.Show();
                _mini.ShowSpecies(entry, true);
                _notice.Show();
                _shownCount = _newCount;
                _cooldown = Math.Max(12, _cooldown);
                return;
            }
            if (_noticeLeft <= 0)
            {
                _notice.Hide();
                _noticeId = null;
                _announcement = false;
                _newCount = _shownCount = 0;
            }
            else _notice.Show();
            if (_announcement || _entries.Length == 0 || _book.Missing.Count == 0 || (_scanLeft -= delta) > 0) return;
            _scanLeft = 0.65;
            if (_noticeId == null && _cooldown > 0) return;
            string id = _noticeId ?? _book.Target ?? _entries[_cursor++ % _entries.Length].Id;
            if (!_book.Missing.Contains(id) || (_noticeId == null && _book.Target == null && _suggested.Contains(id))) return;
            var candidate = _book.Entries[id];
            JournalClue? clue;
            if (_nearby.TryGetValue(id, out var live))
            {
                var uv = new Vector2(live.Point.X, live.Point.Z) / Game.ActiveConfig!.WorldSize + Vector2.One * 0.5f;
                clue = new JournalClue(1, SpeciesJournal.Region(uv), "隐约可见");
            }
            else clue = _hud.Ecology.FindClue(candidate, _flora, _sample, _book.Target == id);
            if (clue == null)
            {
                _notice.Hide();
                _noticeId = null;
                _noticeLeft = 0;
                return;
            }
            var (fit, region, advice) = clue.Value;
            string line = PaperHud.English ? JournalCopy.Observation(candidate, region, advice) :
                _nearby.ContainsKey(id) ? $"{region}隐约可见{candidate.Name}" :
                $"{candidate.Name} · {region}{advice}";
            if (_noticeId == null)
            {
                if (_book.Target == id && _lastHint == line) return;
                _suggested.Add(id);
                _noticeLeft = 3;
                _cooldown = _book.Target == null ? 50 : 30;
            }
            if (_book.Target == id) _lastHint = line;
            _noticeId = id;
            _message.Text = line;
            _mini.Visible = fit > 0;
            if (fit > 0) _mini.ShowSpecies(candidate, false, fit);
            _notice.Show();
        }
    }
}
