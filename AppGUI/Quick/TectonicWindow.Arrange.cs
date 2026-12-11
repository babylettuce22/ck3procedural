using System.Drawing.Drawing2D;
using NoiseTool.Core.Tectonics;
using static Ck3MapGen.AppGUI.LaunchUi;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// Arrange the start: the plates laid out by hand before a run. The map shows the start (step 0)
/// with a handle on every plate seed and an arrow for each plate's heading, and colours every
/// boundary by what it will become once the plates move: red where continents will collide and a
/// range rise, orange where ocean dives under land, yellow island arcs, purple rifts, grey slides.
/// That forecast is the simulation's own (<see cref="PlateSim.Forecast"/>), read off a small run of
/// the real start-up each time something changes, so it is what the run will do, not a sketch.
///
/// Tools: Move (drag a handle), Steer (drag an arrow's tip: direction and speed), Split (draw a line
/// across a plate: it breaks in two and the halves pull apart), Merge (click one plate, then
/// another), Land (paint the first continents; Shift sinks them). The selected plate's speed,
/// heading and hold-still sit under the map.
///
/// The layout is part of the world's story: every change marks the preview as out of date until
/// Run the plates, which runs from it. It is saved with the Quick choices
/// (<see cref="QuickTectonics.Layout"/>), and a run from it keeps the map's seams where they are.
/// </summary>
internal sealed partial class TectonicWindow
{
    private enum Tool { Move, Steer, Split, Merge, Land }

    /// <summary>Map pixels an arrow is long per unit of base speed.</summary>
    private const float ArrowScale = 0.14f;   // of the map's width per unit
    private const int ForecastWidth = 256;

    private bool _arranging;
    private Tool _tool = Tool.Move;
    private PlateStart? _layout;
    private int _selSeed = -1;
    private int? _mergeFrom;
    private bool _showForecast = true;

    // The forecast as last computed, for drawing and the legend.
    private Bitmap? _forecastImage;
    private int[] _forecastCounts = new int[6];
    private bool _forecastDirty, _forecastBusy;
    // Every change to the start bumps the version; the map knows which version it shows.
    private int _layoutVersion, _shownVersion, _forecastsShown;

    // A drag in progress.
    private (string Kind, int Seed, PointF From, PointF To)? _drag;

    private readonly PillButton _arrangeButton = new() { Text = "Arrange the start", Name = "tectonicArrange", Kind = PillKind.Secondary, MinWidth = 130 };
    private readonly PillButton _doneArranging = new() { Text = "Done arranging", Name = "tectonicDoneArranging", Kind = PillKind.Primary, MinWidth = 120 };
    private readonly Dictionary<Tool, Button> _toolButtons = new();
    private FlowLayoutPanel? _toolTrack;
    private readonly CheckBox _forecastCheck = new() { Text = "Show what each boundary will become", Checked = true, AutoSize = true, Font = Small, ForeColor = Theme.TextDim, BackColor = Theme.Background, Name = "tectonicForecast" };
    private readonly Label _toolHint = MakeLabel("", Small, Theme.TextDim, wrap: true);
    private readonly Panel _inspector = new() { BackColor = Theme.Background, Visible = false };
    private readonly Label _selTitle = MakeLabel("", Strong, Theme.Text);
    private readonly Label _selKind = MakeLabel("", Small, Theme.TextDim);
    private readonly Label _speedLabel = MakeLabel("Speed", Body, Theme.Text);
    private readonly Label _speedText = MakeLabel("", Small, Theme.Accent);
    private readonly MixSlider _speed = new() { Minimum = 0, Maximum = 100, AccessibleName = "Plate speed", Name = "tectonicPlateSpeed" };
    private readonly Label _headingLabel = MakeLabel("Heading", Body, Theme.Text);
    private readonly Label _headingText = MakeLabel("", Small, Theme.Accent);
    private readonly MixSlider _heading = new() { Minimum = 0, Maximum = 359, AccessibleName = "Plate heading", Name = "tectonicPlateHeading" };
    private readonly CheckBox _held = new() { Text = "Hold still (an anchored plate)", AutoSize = true, Font = Small, ForeColor = Theme.Text, BackColor = Theme.Background, Name = "tectonicHold" };
    private readonly Button _splitButton = Theme.MakeButton("Split in two", 96);
    private readonly Button _mergeButton = Theme.MakeButton("Merge with…", 96);
    private readonly Button _removeButton = Theme.MakeButton("Remove", 76);
    private readonly Button _undoButton = Theme.MakeButton("Undo", 70);
    private readonly Button _redoButton = Theme.MakeButton("Redo", 70);
    private readonly LegendView _legend = new();

    /// <summary>The boundary kinds, each with its own colour, and how much of each the start sets up.</summary>
    private sealed class LegendView : Control
    {
        public (Color Color, string Text)[] Lines = [];

        public LegendView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Theme.Background;
        }

        public int PreferredHeight => Lines.Length * (Small.Height + Dpi.S(4)) + Dpi.S(4);

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            int y = Dpi.S(2), line = Small.Height + Dpi.S(4);
            foreach (var (color, text) in Lines)
            {
                using var swatch = new SolidBrush(color);
                e.Graphics.FillRectangle(swatch, 0, y + line / 2 - Dpi.S(3), Dpi.S(22), Dpi.S(6));
                TextRenderer.DrawText(e.Graphics, text, Small, new Point(Dpi.S(30), y), Theme.Text);
                y += line;
            }
        }
    }

    private static readonly (byte Kind, Color Color, string Text)[] Kinds =
    [
        (PlateSim.BoundaryCollision, Color.FromArgb(229, 72, 77), "Continents collide: a great range rises"),
        (PlateSim.BoundarySubduction, Color.FromArgb(242, 153, 74), "Ocean dives under land: a coastal range"),
        (PlateSim.BoundaryArc, Color.FromArgb(245, 197, 66), "Ocean meets ocean: an island arc"),
        (PlateSim.BoundaryRift, Color.FromArgb(155, 107, 242), "Pulling apart: a rift, then a new sea"),
        (PlateSim.BoundarySlide, Color.FromArgb(163, 171, 181), "Sliding past: low broken ridges"),
    ];

    private void BuildArrange(Panel left)
    {
        foreach (var (tool, text, tip) in new[]
        {
            (Tool.Move, "Move", "Drag a plate's white handle to move it; drag an arrow tip to steer it."),
            (Tool.Steer, "Steer", "Drag any arrow tip: its direction is where the plate goes, its length how fast."),
            (Tool.Split, "Split", "Draw a line across a plate: it breaks in two along the line and the halves pull apart."),
            (Tool.Merge, "Merge", "Click one plate, then another: they become one plate and move together."),
            (Tool.Land, "Land", "Paint where the first continents sit: drag to raise land, hold Shift to sink it."),
        })
        {
            var b = new Button { Text = text, Font = Small, Name = "tectonicTool" + tool };
            b.Click += (_, _) => { _tool = tool; _mergeFrom = null; SyncArrange(); };
            _tips.SetToolTip(b, tip);
            _toolButtons[tool] = b;
        }
        _toolTrack = Theme.MakeSegmented(_toolButtons.Values);
        _toolTrack.AutoSize = false;
        _toolTrack.Visible = false;

        _arrangeButton.Click += (_, _) => { if (_arranging) StopArranging(); else StartArranging(); };
        _doneArranging.Click += (_, _) => StopArranging();
        _tips.SetToolTip(_arrangeButton, "Lay out the plates by hand: move them, steer them, split and merge them, paint the first continents. "
            + "Each boundary shows what it will become before you run.");
        _forecastCheck.CheckedChanged += (_, _) => { _showForecast = _forecastCheck.Checked; RequestForecast(); };

        // Speed keeps the heading the Heading slider shows, so a plate slowed to a stop and sped up
        // again still goes the way it went.
        _speed.ValueChanged += v => EditGroup(s =>
        {
            float a = _heading.Value * MathF.PI / 180f, sp = v / 100f;
            return s with { Vx = MathF.Sin(a) * sp, Vy = -MathF.Cos(a) * sp };
        }, "speed");
        _heading.ValueChanged += v => EditGroup(s =>
        {
            float sp = MathF.Max(0.05f, MathF.Sqrt(s.Vx * s.Vx + s.Vy * s.Vy)), a = v * MathF.PI / 180f;
            return s with { Vx = MathF.Sin(a) * sp, Vy = -MathF.Cos(a) * sp };
        }, "heading");
        _held.CheckedChanged += (_, _) => { if (!_syncingArrange) { EndGesture(); EditGroup(s => s with { Held = _held.Checked }, "held"); EndGesture(); } };
        _splitButton.Click += (_, _) => SplitSelected();
        _mergeButton.Click += (_, _) => { if (_selSeed >= 0) { _tool = Tool.Merge; _mergeFrom = Group(_selSeed); SyncArrange(); } };
        _removeButton.Click += (_, _) => RemoveSelected();
        _undoButton.Click += (_, _) => UndoLayout();
        _redoButton.Click += (_, _) => RedoLayout();
        _tips.SetToolTip(_undoButton, "Take back the last change to the start (Ctrl+Z).");
        _tips.SetToolTip(_redoButton, "Put back a change taken back (Ctrl+Y).");
        _tips.SetToolTip(_removeButton, "Remove the selected plate; its neighbours take its ground (Delete).");

        _inspector.Controls.AddRange([_selTitle, _selKind, _speedLabel, _speedText, _speed, _headingLabel, _headingText, _heading, _held,
            _splitButton, _mergeButton, _removeButton, _undoButton, _redoButton, _legend, _doneArranging]);
        _inspector.Layout += (_, _) => ArrangeInspector();

        left.Controls.AddRange([_arrangeButton, _toolTrack, _forecastCheck, _toolHint, _inspector]);

        _map.MouseDown += (_, e) => ArrangeMouse("down", e);
        _map.MouseMove += (_, e) => ArrangeMouse("move", e);
        _map.MouseUp += (_, e) => ArrangeMouse("up", e);
        _map.MouseLeave += (_, _) => { if (_hover is null) return; _hover = null; _map.Invalidate(); };
        _map.Decorate = DecorateArrange;
    }

    // ================================================================ for tools/TectonicWindowChecks

    internal bool Arranging => _arranging;
    internal bool ForecastReady => _forecastOwner is not null && !_forecastDirty && !_forecastBusy;
    internal int LayoutSeeds => _layout?.Seeds.Count ?? 0;
    internal int LayoutPlates => _layout?.Groups.Count ?? 0;
    internal int ForecastBoundaries => _forecastCounts.Skip(1).Sum();
    internal int RunStartSeeds => _sim?.StartUsed.Seeds.Count ?? 0;
    internal void StartArrangingNow() => _arrangeButton.PerformClick();
    internal (float X, float Y) SeedAt(int i) => (_layout!.Seeds[i].X, _layout.Seeds[i].Y);
    internal (float X, float Y) TipAt(int i) { var t = Tip(_layout!.Seeds[i]); return (t.X, t.Y); }

    /// <summary>A drag with a tool, through the same handlers the mouse uses (map coordinates 0-1).</summary>
    internal void DragWith(string tool, (float X, float Y) from, (float X, float Y) to)
    {
        _tool = Enum.Parse<Tool>(tool);
        Point P((float X, float Y) m) => new((int)(m.X * _map.Width), (int)(m.Y * _map.Height));
        ArrangeMouse("down", new MouseEventArgs(MouseButtons.Left, 1, P(from).X, P(from).Y, 0));
        for (int k = 1; k <= 4; k++)
        {
            var mid = (from.X + (to.X - from.X) * k / 4f, from.Y + (to.Y - from.Y) * k / 4f);
            ArrangeMouse("move", new MouseEventArgs(MouseButtons.Left, 0, P(mid).X, P(mid).Y, 0));
        }
        ArrangeMouse("up", new MouseEventArgs(MouseButtons.Left, 0, P(to).X, P(to).Y, 0));
    }

    internal void ClickWith(string tool, (float X, float Y) at) => DragWith(tool, at, at);

    /// <summary>One mouse event on the map with a tool (map coordinates 0-1), for strokes paced like a real mouse.</summary>
    internal void MouseOnMap(string what, (float X, float Y) at, string tool)
    {
        _tool = Enum.Parse<Tool>(tool);
        var p = new Point((int)(at.X * _map.Width), (int)(at.Y * _map.Height));
        ArrangeMouse(what, new MouseEventArgs(MouseButtons.Left, what == "move" ? 0 : 1, p.X, p.Y, 0));
    }

    /// <summary>How many forecasts have reached the map.</summary>
    internal int ForecastsShown => _forecastsShown;
    /// <summary>Whether the start on the map is the start as it now stands.</summary>
    internal bool ForecastCurrent => _shownVersion == _layoutVersion;

    // ================================================================ entering and leaving

    private void StartArranging()
    {
        if (_running) return;
        StopReplay();
        // The hand-made start if there is one, otherwise the start the last run scattered. The
        // latter only becomes the world's layout on the first edit: running from a copy of a
        // scattered start draws the random stream differently, so it would not be the same world.
        _layout = PlateStart.Decode(_edit.Layout) ?? _sim?.StartUsed.Clone();
        if (_layout is null) return;
        _arranging = true;
        _view = View.Plates;
        _selSeed = _layout.Seeds.Count > 0 ? 0 : -1;
        _layoutVersion++;
        _dabs.Clear();
        SyncControls();
        RequestForecast();
    }

    private void StopArranging()
    {
        _arranging = false;
        _drag = null;
        _mergeFrom = null;
        _dabs.Clear();
        _hover = null;
        _syncOwed = false;
        SyncControls();
        RedrawCurrent();
    }

    /// <summary>
    /// A layout change: kept in the dials (a story change, so it waits for a run) and redrawn.
    /// While a gesture goes on (a drag on the map, a slider held), only the map and the plate's
    /// own controls follow each move and the rest of the window catches up when it ends: syncing
    /// the whole window on every mouse move repaints all of it, and the stream of repaints kept
    /// the start from being redrawn until the mouse came up.
    /// </summary>
    private void LayoutChanged()
    {
        if (_layout is null) return;
        _edit.Layout = _layout.Encode();
        _edit.StoppedAt = null;
        _layoutVersion++;
        RequestForecast();
        if (_drag is not null || MouseButtons != MouseButtons.None)
        {
            _syncOwed = true;
            if (_drag?.Kind == "land") _map.Invalidate();   // nothing about the plate changes
            else SyncArrange();
            return;
        }
        _syncOwed = false;
        SyncControls();
    }

    // The window's controls still show the start from before the gesture now going on.
    private bool _syncOwed;

    /// <summary>The gesture is over: the rest of the window catches up with the start.</summary>
    private void CatchUpAfterGesture()
    {
        if (!_syncOwed || _drag is not null) return;
        _syncOwed = false;
        SyncControls();
    }

    // ================================================================ undo

    /// <summary>The start as it stood before one change: its layout (null: scattered from the seed) and where the world was taken.</summary>
    private readonly record struct StartState(string? Layout, int? StoppedAt);

    private readonly List<StartState> _undo = [], _redo = [];
    private string? _gesture;
    private DateTime _gestureAt;

    private const int MaxUndo = 60;

    private bool CanUndoLayout => _undo.Count > 0 && !_running;
    private bool CanRedoLayout => _redo.Count > 0 && !_running;

    /// <summary>
    /// Keeps the start as it stands, before a change to it. One gesture (a drag, a slider being
    /// moved) is one step back however many changes it makes: a new gesture, or the same one
    /// after a pause, starts the next.
    /// </summary>
    private void RememberLayout(string gesture)
    {
        var now = DateTime.UtcNow;
        bool same = gesture == _gesture && (now - _gestureAt).TotalSeconds < 1.5;
        _gesture = gesture;
        _gestureAt = now;
        if (same) return;
        var state = new StartState(_edit.Layout, _edit.StoppedAt);
        if (_undo.Count > 0 && _undo[^1] == state) return;
        _undo.Add(state);
        if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// <summary>The gesture is over (mouse up): the next change is a step of its own.</summary>
    private void EndGesture() => _gesture = null;

    /// <summary>Escape during a drag: the drag is undone, as if it never happened.</summary>
    private void CancelDrag()
    {
        if (_drag is null) return;
        bool changed = _gesture is not null && _undo.Count > 0;
        _drag = null;
        if (changed)
        {
            UndoLayout();
            if (_redo.Count > 0) _redo.RemoveAt(_redo.Count - 1);
        }
        _map.Invalidate();
    }

    /// <summary>A change that is a step of its own (a click: split, merge, remove, hold still).</summary>
    private void RememberStep(string what) { _gesture = null; RememberLayout(what); _gesture = null; }

    private void ClearUndo() { _undo.Clear(); _redo.Clear(); _gesture = null; }

    private void UndoLayout() => StepLayout(_undo, _redo);
    private void RedoLayout() => StepLayout(_redo, _undo);

    private void StepLayout(List<StartState> from, List<StartState> to)
    {
        var now = new StartState(_edit.Layout, _edit.StoppedAt);
        // Skip steps that would change nothing (a click that moved nothing still opened a gesture).
        while (from.Count > 0 && from[^1] == now) from.RemoveAt(from.Count - 1);
        if (from.Count == 0 || _running) return;
        var state = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(now);
        _gesture = null;
        _drag = null;
        _mergeFrom = null;
        _edit.Layout = state.Layout;
        _edit.StoppedAt = state.StoppedAt;
        if (_arranging)
        {
            _layout = PlateStart.Decode(state.Layout) ?? _sim?.StartUsed.Clone();
            if (_layout is null) _arranging = false;
            else if (_selSeed >= _layout.Seeds.Count) _selSeed = _layout.Seeds.Count - 1;
            _layoutVersion++;
            _dabs.Clear();
        }
        SyncControls();
        if (_arranging) RequestForecast(); else RedrawCurrent();
    }

    // ================================================================ the plates

    private int Group(int seed) => _layout!.Seeds[seed].Group;

    private void EditGroup(Func<PlateSeed, PlateSeed> change, string gesture)
    {
        if (_layout is null || _selSeed < 0 || _syncingArrange) return;
        RememberLayout(gesture);
        int g = Group(_selSeed);
        for (int i = 0; i < _layout.Seeds.Count; i++)
            if (_layout.Seeds[i].Group == g) _layout.Seeds[i] = change(_layout.Seeds[i]);
        LayoutChanged();
    }

    private void SplitSelected()
    {
        if (_layout is null || _selSeed < 0) return;
        var s = _layout.Seeds[_selSeed];
        SplitAlong(_selSeed, new PointF(s.X - 0.03f, s.Y - 0.09f), new PointF(s.X + 0.03f, s.Y + 0.09f));
    }

    /// <summary>
    /// Breaks the plate the seed belongs to along a line: the seed moves to one side, a new plate's
    /// seed appears on the other, and the two halves head apart across the line (a rift).
    /// </summary>
    private void SplitAlong(int seed, PointF a, PointF b)
    {
        if (_layout is null) return;
        var s = _layout.Seeds[seed];
        float nx = -(b.Y - a.Y), ny = (b.X - a.X) * 2f;   // across the line, in the grid's 2:1 terms
        float l = MathF.Sqrt(nx * nx + ny * ny);
        if (l < 1e-5f) return;
        nx /= l; ny /= l;
        RememberStep("split");
        float mx = (a.X + b.X) / 2f, my = (a.Y + b.Y) / 2f, off = 0.05f;
        int g = s.Group, fresh = _layout.Seeds.Max(p => p.Group) + 1;
        _layout.Seeds[seed] = s with { X = mx - nx * off / 2f, Y = my - ny * off, Vx = s.Vx - nx * 0.25f, Vy = s.Vy - ny * 0.25f, Held = false };
        for (int i = 0; i < _layout.Seeds.Count; i++)
            if (i != seed && _layout.Seeds[i].Group == g)
                _layout.Seeds[i] = _layout.Seeds[i] with { Vx = s.Vx - nx * 0.25f, Vy = s.Vy - ny * 0.25f, Held = false };
        _layout.Seeds.Add(new PlateSeed(mx + nx * off / 2f, my + ny * off, s.Weight, s.Vx + nx * 0.25f, s.Vy + ny * 0.25f, fresh, false));
        _selSeed = _layout.Seeds.Count - 1;
        LayoutChanged();
    }

    private void Merge(int intoGroup, int fromGroup)
    {
        if (_layout is null || intoGroup == fromGroup) return;
        RememberStep("merge");
        var root = _layout.Seeds.First(p => p.Group == intoGroup);
        for (int i = 0; i < _layout.Seeds.Count; i++)
            if (_layout.Seeds[i].Group == fromGroup)
                _layout.Seeds[i] = _layout.Seeds[i] with { Group = intoGroup, Vx = root.Vx, Vy = root.Vy, Held = root.Held };
        _mergeFrom = null;
        LayoutChanged();
    }

    private void RemoveSelected()
    {
        if (_layout is null || _selSeed < 0 || _layout.Groups.Count <= 2) return;
        RememberStep("remove");
        int g = Group(_selSeed);
        _layout.Seeds.RemoveAll(p => p.Group == g);
        _selSeed = _layout.Seeds.Count > 0 ? 0 : -1;
        LayoutChanged();
    }

    // ================================================================ the mouse

    private PointF ToMap(Point p) => new((float)p.X / Math.Max(1, _map.Width), (float)p.Y / Math.Max(1, _map.Height));

    private PointF Tip(PlateSeed s) => new(s.X + s.Vx * ArrowScale, s.Y + s.Vy * ArrowScale * 2f);

    private int SeedNear(PointF m, bool tip)
    {
        if (_layout is null) return -1;
        float best = Dpi.S(14) / (float)Math.Max(1, _map.Width);
        int found = -1;
        for (int i = 0; i < _layout.Seeds.Count; i++)
        {
            var s = _layout.Seeds[i];
            var at = tip ? Tip(s) : new PointF(s.X, s.Y);
            float d = MathF.Sqrt((m.X - at.X) * (m.X - at.X) + (m.Y - at.Y) * (m.Y - at.Y) / 4f);
            if (d < best) { best = d; found = i; }
        }
        return found;
    }

    /// <summary>The seed whose plate holds this point, from the last forecast's grid.</summary>
    private int SeedUnder(PointF m)
    {
        if (_layout is null || _forecastOwner is null) return -1;
        int x = Math.Clamp((int)(m.X * ForecastWidth), 0, ForecastWidth - 1), y = Math.Clamp((int)(m.Y * ForecastWidth / 2), 0, ForecastWidth / 2 - 1);
        int plate = _forecastOwner[y * ForecastWidth + x];
        var groups = _layout.Groups;
        if (plate < 0 || plate >= groups.Count) return -1;
        int g = groups[plate];
        // The seed of that plate nearest the point.
        int found = -1; float best = float.MaxValue;
        for (int i = 0; i < _layout.Seeds.Count; i++)
        {
            if (_layout.Seeds[i].Group != g) continue;
            float d = (m.X - _layout.Seeds[i].X) * (m.X - _layout.Seeds[i].X) + (m.Y - _layout.Seeds[i].Y) * (m.Y - _layout.Seeds[i].Y);
            if (d < best) { best = d; found = i; }
        }
        return found;
    }

    private void ArrangeMouse(string what, MouseEventArgs e)
    {
        if (!_arranging || _layout is null) return;
        var m = ToMap(e.Location);
        bool shift = (ModifierKeys & Keys.Shift) != 0;
        // The Land brush shows where it will paint, and how wide, before and while painting.
        if (what == "move" && _tool == Tool.Land)
        {
            _hover = m;
            if (_drag is null) _map.Invalidate();
        }
        switch (what)
        {
            case "down" when e.Button == MouseButtons.Left:
                EndGesture();
                switch (_tool)
                {
                    case Tool.Split:
                        _drag = ("split", -1, m, m);
                        break;
                    case Tool.Land:
                        _drag = ("land", -1, m, m);
                        EndGesture();
                        RememberLayout("land");
                        PaintLand(m, shift);
                        break;
                    case Tool.Merge:
                    {
                        int under = SeedUnder(m);
                        if (under < 0) break;
                        if (_mergeFrom is { } from && from != Group(under)) { Merge(from, Group(under)); _selSeed = under; _tool = Tool.Move; }
                        else { _mergeFrom = Group(under); _selSeed = under; }
                        SyncArrange();
                        break;
                    }
                    default:
                    {
                        int tip = SeedNear(m, tip: true);
                        if (tip >= 0) { _drag = ("steer", tip, m, m); _selSeed = tip; SyncArrange(); break; }
                        int handle = _tool == Tool.Move ? SeedNear(m, tip: false) : -1;
                        if (handle >= 0) { _drag = ("move", handle, m, m); _selSeed = handle; SyncArrange(); break; }
                        int under = SeedUnder(m);
                        if (under >= 0) { _selSeed = under; SyncArrange(); }
                        break;
                    }
                }
                break;

            case "move" when _drag is { } d:
                _drag = d with { To = m };
                if (d.Kind == "move")
                {
                    RememberLayout("move");
                    _layout.Seeds[d.Seed] = _layout.Seeds[d.Seed] with { X = Math.Clamp(m.X, 0.01f, 0.99f), Y = Math.Clamp(m.Y, 0.01f, 0.99f) };
                    LayoutChanged();
                }
                else if (d.Kind == "steer")
                {
                    var s = _layout.Seeds[d.Seed];
                    float vx = (m.X - s.X) / ArrowScale, vy = (m.Y - s.Y) / ArrowScale / 2f;
                    float sp = MathF.Sqrt(vx * vx + vy * vy);
                    if (sp > 1f) { vx /= sp; vy /= sp; }
                    _selSeed = d.Seed;
                    EditGroup(p => p with { Vx = vx, Vy = vy, Held = false }, "steer");
                }
                else if (d.Kind == "land") PaintLand(m, shift);
                else _map.Invalidate();
                break;

            case "up" when _drag is { } d:
                _drag = null;
                EndGesture();
                if (d.Kind == "split")
                {
                    float len = MathF.Sqrt((d.To.X - d.From.X) * (d.To.X - d.From.X) + (d.To.Y - d.From.Y) * (d.To.Y - d.From.Y));
                    int under = SeedUnder(new PointF((d.From.X + d.To.X) / 2f, (d.From.Y + d.To.Y) / 2f));
                    if (len > 0.03f && under >= 0) SplitAlong(under, d.From, d.To);
                    _tool = Tool.Move;
                    SyncArrange();
                }
                _map.Invalidate();
                break;
        }
        if (what == "up") CatchUpAfterGesture();
    }

    /// <summary>Land brush radius, in map heights (Paint measures it in rows of the paint grid).</summary>
    private const float BrushRadius = 0.05f;

    // Where the Land brush is, and the dabs painted since the start on the map was drawn: shown at
    // once, before the forecast catches up.
    private PointF? _hover;
    private readonly List<(PointF At, bool Sink, int Version)> _dabs = [];

    private void PaintLand(PointF m, bool sink)
    {
        _layout!.Paint(m.X, m.Y, BrushRadius, sink ? -0.15f : 0.15f);
        LayoutChanged();
        _dabs.Add((m, sink, _layoutVersion));
    }

    // ================================================================ drawing

    private byte[]? _forecastOwner;

    /// <summary>
    /// Runs the real start-up of the layout on a small grid and paints it: land and sea, each plate
    /// tinted, the boundaries coloured by <see cref="PlateSim.Forecast"/>, and shaded bands where
    /// ranges will rise. Started as soon as the start changes; a change made while one is drawn
    /// starts the next the moment it lands, so a stroke redraws as fast as the forecast goes. (The
    /// tick is only a backstop: a timer does not fire while mouse moves keep arriving.)
    /// </summary>
    private void RequestForecast()
    {
        _forecastDirty = true;
        ForecastTick();
    }

    private void ForecastTick()
    {
        if (!_arranging || !_forecastDirty || _forecastBusy || _layout is null) return;
        _forecastDirty = false;
        _forecastBusy = true;
        // Everything the worker needs, taken now: the preset is loaded there, not on this thread.
        var story = _edit.Clone();
        int seed = _seed;
        var relief = _relief;
        string start = _layout.Encode();
        int selGroup = _selSeed >= 0 && _selSeed < _layout.Seeds.Count ? _layout.Groups.ToList().IndexOf(Group(_selSeed)) : -1;
        bool forecast = _showForecast;
        int version = _layoutVersion;
        Task.Run<(Bitmap? Image, byte[]? Kinds, byte[]? Owner)>(() =>
        {
            if (SimSettings(story, seed, relief) is not { } settings) return default;
            var sim = new PlateSim(settings with { Width = ForecastWidth, Steps = 0, Start = start });
            var kinds = sim.Forecast();
            return (Image: PaintStart(sim, kinds, selGroup, forecast), Kinds: kinds, Owner: sim.Owner.Select(o => (byte)o).ToArray());
        }).ContinueWith(task =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                _forecastBusy = false;
                if (task.IsFaulted) { _toolHint.Text = "The start could not be drawn: " + task.Exception?.GetBaseException().Message; return; }
                if (task.Result.Image is not { } image) { _toolHint.Text = "The Tectonic preset is missing from the presets folder."; return; }
                _forecastImage?.Dispose();
                _forecastImage = image;
                _forecastOwner = task.Result.Owner;
                _forecastCounts = new int[6];
                foreach (byte k in task.Result.Kinds!) _forecastCounts[k]++;
                if (_arranging)
                {
                    _map.SetImage(new Bitmap(image));
                    _shownVersion = version;
                    _forecastsShown++;
                    _dabs.RemoveAll(d => d.Version <= version);
                }
                // The legend and the plate's controls; during a land stroke only the map moves.
                if (_drag?.Kind == "land") _map.Invalidate(); else SyncArrange();
                // The start moved on while this one was drawn: draw it as it is now.
                ForecastTick();
            });
        }, TaskScheduler.Default);
    }

    private static Bitmap PaintStart(PlateSim sim, byte[] kinds, int selPlate, bool forecast)
    {
        int w = sim.W, h = sim.H, n = w * h;
        // Where ranges will rise: land near a closing boundary, in a band.
        var rise = new float[n];
        if (forecast)
            for (int i = 0; i < n; i++)
            {
                if (kinds[i] != PlateSim.BoundaryCollision && kinds[i] != PlateSim.BoundarySubduction) continue;
                int r = kinds[i] == PlateSim.BoundaryCollision ? 5 : 3, x0 = i % w, y0 = i / w;
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        int x = (x0 + dx + w) % w, y = (y0 + dy + h) % h, j = y * w + x;
                        float f = 1f - MathF.Sqrt(dx * dx + dy * dy) / (r + 1);
                        if (f > rise[j]) rise[j] = f;
                    }
            }
        var pixels = new int[n];
        for (int i = 0; i < n; i++)
        {
            float c = sim.Crust[i];
            float r, g, b;
            // Sea flat: a start's sea floor has a random age per cell, and shading by it is only speckle.
            if (c > 0) { r = 110 + c * 150; g = 150 + c * 40; b = 86; }
            else { r = 30; g = 66; b = 112; }
            if (c > 0 && rise[i] > 0)
            {
                float f = rise[i] * 0.85f;
                r = r * (1 - f) + 150 * f; g = g * (1 - f) + 118 * f; b = b * (1 - f) + 98 * f;
                if (rise[i] > 0.75f) { r = 228; g = 224; b = 220; }
            }
            int o = sim.Owner[i];
            double hue = o * 0.618 % 1.0;
            float a = o == selPlate ? 0.34f : 0.18f;
            r = r * (1 - a) + (float)(120 + 90 * Math.Sin(hue * 6.28)) * a;
            g = g * (1 - a) + (float)(120 + 90 * Math.Sin(hue * 6.28 + 2)) * a;
            b = b * (1 - a) + (float)(120 + 90 * Math.Sin(hue * 6.28 + 4)) * a;
            if (kinds[i] != 0)
            {
                if (forecast) { var col = Kinds.First(k => k.Kind == kinds[i]).Color; r = col.R; g = col.G; b = col.B; }
                else { r = g = b = 30; }
            }
            pixels[i] = unchecked((int)0xFF000000) | ((int)Math.Clamp(r, 0, 255) << 16) | ((int)Math.Clamp(g, 0, 255) << 8) | (int)Math.Clamp(b, 0, 255);
        }
        var bitmap = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, bitmap.PixelFormat);
        for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(pixels, y * w, data.Scan0 + y * data.Stride, w);
        bitmap.UnlockBits(data);
        return bitmap;
    }

    /// <summary>Handles and arrows over the map, and a split line being drawn.</summary>
    private void DecorateArrange(Graphics g, Rectangle box)
    {
        if (!_arranging || _layout is null) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float brush = BrushRadius * box.Height;
        // Land painted since the start on the map was drawn: one even wash per kind, so overlapping
        // dabs do not stack up darker. Replaced by the real start as the forecast catches up.
        foreach (bool sink in new[] { false, true })
        {
            using var path = new GraphicsPath { FillMode = FillMode.Winding };
            foreach (var dab in _dabs)
                if (dab.Sink == sink && dab.Version > _shownVersion)
                    path.AddEllipse(box.X + dab.At.X * box.Width - brush, box.Y + dab.At.Y * box.Height - brush, brush * 2, brush * 2);
            if (path.PointCount == 0) continue;
            using var wash = new SolidBrush(sink ? Color.FromArgb(120, 30, 66, 112) : Color.FromArgb(120, 150, 180, 100));
            g.FillPath(wash, path);
        }
        if (_tool == Tool.Land && _hover is { } at)
        {
            float hx = box.X + at.X * box.Width, hy = box.Y + at.Y * box.Height;
            using var dark = new Pen(Color.FromArgb(150, 10, 10, 10), Dpi.S(3));
            using var light = new Pen(Color.White, Dpi.S(1));
            g.DrawEllipse(dark, hx - brush, hy - brush, brush * 2, brush * 2);
            g.DrawEllipse(light, hx - brush, hy - brush, brush * 2, brush * 2);
        }
        int sel = _selSeed >= 0 && _selSeed < _layout.Seeds.Count ? Group(_selSeed) : -1;
        var drawnArrows = new HashSet<int>();
        for (int i = 0; i < _layout.Seeds.Count; i++)
        {
            var s = _layout.Seeds[i];
            float px = box.X + s.X * box.Width, py = box.Y + s.Y * box.Height;
            bool isSel = s.Group == sel;
            var tip = Tip(s);
            float tx = box.X + tip.X * box.Width, ty = box.Y + tip.Y * box.Height;
            float len = MathF.Sqrt((tx - px) * (tx - px) + (ty - py) * (ty - py));
            if (!s.Held && len > 4 && drawnArrows.Add(i))
            {
                using var pen = new Pen(isSel ? Color.White : Color.FromArgb(200, 255, 255, 255), Dpi.S(isSel ? 3 : 2))
                    { CustomEndCap = new AdjustableArrowCap(4, 4, true) };
                g.DrawLine(pen, px, py, tx, ty);
                if (isSel && i == _selSeed)
                {
                    using var ring = new Pen(Theme.Accent, Dpi.S(2));
                    g.DrawEllipse(ring, tx - Dpi.S(9), ty - Dpi.S(9), Dpi.S(18), Dpi.S(18));
                }
            }
            float rad = Dpi.S(isSel ? 8 : 6);
            using var fill = new SolidBrush(s.Held ? Color.FromArgb(242, 153, 74) : Color.White);
            using var edge = new Pen(Color.FromArgb(17, 17, 17), Dpi.S(2));
            g.FillEllipse(fill, px - rad, py - rad, rad * 2, rad * 2);
            g.DrawEllipse(edge, px - rad, py - rad, rad * 2, rad * 2);
            if (_mergeFrom == s.Group)
            {
                using var ring = new Pen(Color.FromArgb(155, 107, 242), Dpi.S(3));
                g.DrawEllipse(ring, px - rad - 4, py - rad - 4, (rad + 4) * 2, (rad + 4) * 2);
            }
        }
        if (_drag is { Kind: "split" } d)
        {
            using var dash = new Pen(Color.FromArgb(155, 107, 242), Dpi.S(3)) { DashStyle = DashStyle.Dash };
            g.DrawLine(dash, box.X + d.From.X * box.Width, box.Y + d.From.Y * box.Height, box.X + d.To.X * box.Width, box.Y + d.To.Y * box.Height);
        }
    }

    // ================================================================ state → controls

    private bool _syncingArrange;

    private void SyncArrange()
    {
        _syncingArrange = true;
        try
        {
            _arrangeButton.Text = _arranging ? "Stop arranging" : "Arrange the start";
            _arrangeButton.Enabled = !_running && (_sim is not null || _edit.Layout is not null);
            bool on = _arranging;
            if (_toolTrack is { } track) track.Visible = on;
            _forecastCheck.Visible = on;
            _toolHint.Visible = on;
            _inspector.Visible = on;
            foreach (var c in new Control[] { _play, _keep, _scrub, _scrubLabel, _chips, _log, _stats }) c.Visible = !on;
            if (on) _useMoment.Visible = false;
            foreach (var (tool, b) in _toolButtons) Theme.StyleSegment(b, tool == _tool);
            foreach (var b in _toolButtons.Values) b.Font = Small;
            _map.Cursor = !on ? Cursors.Default : _tool == Tool.Split ? Cursors.Cross : _tool == Tool.Land ? Cursors.Hand : Cursors.Default;
            _toolHint.Text = _tool switch
            {
                Tool.Move => "Drag a white handle to move a plate, or an arrow tip to steer it. Click a plate to select it.",
                Tool.Steer => "Drag an arrow tip: its direction is where the plate goes, its length how fast.",
                Tool.Split => "Draw a line across a plate. It breaks in two along the line and the halves pull apart: a rift.",
                Tool.Merge => _mergeFrom is null ? "Click the first plate, then the one to merge it with." : "Now click the plate to merge it with.",
                _ => "Drag to raise the first continents; hold Shift to sink them.",
            } + "   Ctrl+Z undoes; Escape cancels a drag.";

            if (_layout is not null && _selSeed >= 0 && _selSeed < _layout.Seeds.Count)
            {
                var s = _layout.Seeds[_selSeed];
                var groups = _layout.Groups.ToList();
                int seeds = _layout.Seeds.Count(p => p.Group == s.Group);
                _selTitle.Text = $"Plate {groups.IndexOf(s.Group) + 1}" + (seeds > 1 ? " (merged)" : "");
                _selKind.Text = s.Held ? "Held still" : "Moving";
                float sp = MathF.Sqrt(s.Vx * s.Vx + s.Vy * s.Vy);
                _speed.Value = (int)Math.Round(Math.Min(1f, sp) * 100);
                _speedText.Text = s.Held ? "Held still" : sp < 0.01f ? "Not moving" : sp < 0.3f ? "Slow" : sp < 0.55f ? "Steady" : "Fast";
                // A stopped plate has no heading of its own: it keeps the one the slider shows.
                int deg = sp < 0.005f ? _heading.Value : (int)Math.Round((MathF.Atan2(s.Vx, -s.Vy) * 180 / MathF.PI + 360) % 360) % 360;
                _heading.Value = deg;
                _headingText.Text = $"{deg}° ({Compass(deg)})";
                _held.Checked = s.Held;
                _removeButton.Enabled = groups.Count > 2;
            }
            else
            {
                _selTitle.Text = "No plate selected";
                _selKind.Text = "Click a plate on the map";
            }
            _undoButton.Enabled = CanUndoLayout;
            _redoButton.Enabled = CanRedoLayout;

            int total = Math.Max(1, _forecastCounts.Skip(1).Sum());
            _legend.Lines = Kinds.Select(k =>
            {
                int count = _forecastCounts[k.Kind];
                string much = count == 0 ? "none" : count * 1f / total > 0.25f ? "a lot" : count * 1f / total > 0.08f ? "some" : "a little";
                return (k.Color, $"{k.Text}: {much}");
            }).ToArray();
            _legend.Invalidate();
            _inspector.PerformLayout();
        }
        finally { _syncingArrange = false; }
        _arrangeButton.Parent?.PerformLayout();
        _map.Invalidate();
    }

    private static string Compass(int deg) =>
        new[] { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" }[(deg + 22) / 45 % 8];

    private void ArrangeInspector()
    {
        int w = _inspector.ClientSize.Width, x = 0, y = 0;
        int col = Math.Min(Dpi.S(320), w / 2 - Dpi.S(10));
        _selTitle.Location = new Point(x, y);
        _selKind.Location = new Point(x + _selTitle.PreferredWidth + Dpi.S(8), y + Dpi.S(2));
        y += _selTitle.PreferredHeight + Dpi.S(6);
        _speedLabel.Location = new Point(x, y);
        _speedText.Location = new Point(x + col - _speedText.PreferredWidth, y);
        _speed.Bounds = new Rectangle(x, y + _speedLabel.PreferredHeight + Dpi.S(2), col, Dpi.S(20));
        y += _speedLabel.PreferredHeight + Dpi.S(26);
        _headingLabel.Location = new Point(x, y);
        _headingText.Location = new Point(x + col - _headingText.PreferredWidth, y);
        _heading.Bounds = new Rectangle(x, y + _headingLabel.PreferredHeight + Dpi.S(2), col, Dpi.S(20));
        y += _headingLabel.PreferredHeight + Dpi.S(28);
        _held.Location = new Point(x, y);
        y += _held.Height + Dpi.S(8);
        _splitButton.Location = new Point(x, y);
        _mergeButton.Location = new Point(_splitButton.Right + Dpi.S(6), y);
        _removeButton.Location = new Point(_mergeButton.Right + Dpi.S(6), y);

        int lx = col + Dpi.S(24);
        _legend.Bounds = new Rectangle(lx, 0, w - lx, _legend.PreferredHeight);
        _doneArranging.FitWidth();
        _doneArranging.Location = new Point(w - _doneArranging.Width, Math.Max(_legend.Bottom + Dpi.S(10), y));
        // Undo and Redo sit with Done, along the bottom right.
        int by = _doneArranging.Top + (_doneArranging.Height - _redoButton.Height) / 2;
        _redoButton.Location = new Point(_doneArranging.Left - _redoButton.Width - Dpi.S(12), by);
        _undoButton.Location = new Point(_redoButton.Left - _undoButton.Width - Dpi.S(6), by);
    }
}
