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
        var button = Chip(header, "图鉴  J", () => _journal?.ShowBook(), Sage);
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
        private bool _cameraActive;
        internal bool Open => _shade.Visible;
        private PanelContainer _notice = null!;
        private Label _message = null!;
        private JournalModel _mini = null!;
        private string? _noticeId, _newId;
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
            _notice = hud.Card("JournalNotice", 0.5f, 0, 105);
            var row = Row(_notice);
            row.AddThemeConstantOverride("separation", 12);
            _mini = Put(row, new JournalModel { CustomMinimumSize = new(64, 64) });
            _message = Text(row, "", 17);
            _message.CustomMinimumSize = new(444, 0);
            _message.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _message.VerticalAlignment = VerticalAlignment.Center;
            hud.Chip(row, "查看", () => ShowBook(_noticeId), Honey).Name = "ShowEntry";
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
            QueueRedraw();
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
            _cooldown = 0;
        }

        private void UpdateButton()
        {
            string badge = _book.SaveFailed ? " !" : _entries.Any(e => _book[e.Id]?.Unread == true) ? " •" : "";
            _button.Text = $"图鉴 {FoundCount}/{MainCount}{badge}  J";
            _button.TooltipText = _book.SaveFailed ? "图鉴进度未能读写，请检查存档目录。" :
                _book.Target is { } id ? "正在追踪 · " + _book.Entries[id].Name : "查看已收录的物种，选择下一次观察目标";
        }

        public override void _Input(InputEvent e)
        {
            if (_hud == null || e is not InputEventKey key || _hud._viewing || _hud.LessonPickerOpen) return;
            if (key.Keycode == Key.J || (Open && key.Keycode == Key.Escape))
            {
                if (key is { Pressed: true, Echo: false })
                {
                    if (Open) CloseBook();
                    else ShowBook();
                }
                GetViewport().SetInputAsHandled();
            }
            else if (Open)
            {
                if (key.Keycode is Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right)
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
            _oldFocus = GetViewport().GuiGetFocusOwner();
            if (_hud._guide.Visible) _hud.ShowGuide(false);
            _hud._mixer.Hide();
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
            QueueRedraw();
            _shade.Show();
            MoveToFront();
            id ??= _book.Target ?? _entries.FirstOrDefault(e => _book[e.Id]?.Unread == true)?.Id ?? _selected;
            if (id == null && _entries.Length != 0) id = _entries[0].Id;
            if (id != null) SelectEntry(id);
            if (id != null) _rows[id].GrabFocus();
            else _close.GrabFocus();
        }

        internal void CloseBook()
        {
            if (!Open) return;
            _shade.Hide();
            Game.CameraController!.SetProcess(_cameraActive);
            Game.ToolController!.SetViewing(false);
            Game.SimClock!.SetSpeed(_speed);
            if (IsInstanceValid(_oldFocus) && _oldFocus!.IsVisibleInTree()) _oldFocus.GrabFocus();
            _cooldown = _book.Target != null ? 0 : 6;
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
            _hud._guide.Visible || _hud._mixer.Visible || _hud._toast.Visible || _hud._banner.Visible;

        public override void _Draw()
        {
            if (_sample == null || Obscured || _book.Target is not { } target) return;
            var center = Size * 0.5f;
            var parchment = new Color("fffae8");
            for (int i = 0; i < 4; i++)
            {
                float angle = (i + 0.5f) * Mathf.Pi / 2;
                DrawArc(center, Radius, angle - 0.16f, angle + 0.16f, 12, new Color("27453780"), 4, true);
                DrawArc(center, Radius, angle - 0.16f, angle + 0.16f, 12, parchment, 2, true);
            }
            if (!_nearby.TryGetValue(target, out var subject) || GetViewport().GetCamera3D() is not { } camera) return;
            var delta = camera.UnprojectPosition(subject.Point) - center;
            if (camera.IsPositionBehind(subject.Point)) delta = -delta;
            var point = center + delta.LimitLength(Size.Y * 0.31f);
            DrawCircle(point, 11, Ink);
            DrawCircle(point, 9, Honey);
            if (delta.Length() > Size.Y * 0.31f)
            {
                var tip = point + delta.Normalized() * 19;
                DrawLine(point, tip, Ink, 5, true);
                DrawLine(point, tip, Honey, 3, true);
            }
            else DrawCircle(point, 4, Ink);
        }

        public override void _Process(double delta)
        {
            if (_sample == null) return;
            if (_book.Target != null) QueueRedraw();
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
                if (!_announcement || _noticeLeft <= 0) _noticeLeft = 5;
                _announcement = true;
                _noticeId = _newId;
                var entry = _book.Entries[_newId!];
                string count = _newCount > 1 ? $" 等 {_newCount} 条" : "";
                _message.Text = $"新收录 · {entry.Name}{count}　　 主册 {FoundCount}/{MainCount}";
                _mini.Show();
                _mini.ShowSpecies(entry, true);
                _notice.Show();
                _shownCount = _newCount;
                _cooldown = 9;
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
                clue = new JournalClue(1, SpeciesJournal.Region(uv),
                    _book.Target == id ? "中键平移，将金色标记移到画面中央" : "移至画面中央观察，或打开名片追踪");
            }
            else clue = _hud.Ecology.FindClue(candidate, _flora, _sample, _book.Target == id);
            if (clue == null)
            {
                _notice.Hide();
                _noticeId = null;
                _noticeLeft = 0;
                return;
            }
            if (_noticeId == null)
            {
                _suggested.Add(id);
                _noticeLeft = 5;
                _cooldown = _book.Target == null ? 22 : 13;
            }
            var (fit, region, advice) = clue.Value;
            _noticeId = id;
            string status = fit <= 0 ? "尚未满足" : _nearby.ContainsKey(id) ? "待观察" :
                $"预览 {Math.Max(1, Mathf.RoundToInt(fit * 100))}%";
            _message.Text = $"{candidate.Name} · {region}线索　{status}\n{advice}";
            _mini.Visible = fit > 0;
            if (fit > 0) _mini.ShowSpecies(candidate, false, fit);
            _notice.Show();
        }
    }
}
