using System.Drawing.Drawing2D;
using NoiseTool.Core;
using NoiseTool.Core.Tectonics;
using NoiseTool.Pipeline;
using NoiseTool.Stages;
using static Ck3MapGen.AppGUI.LaunchUi;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The Tectonic map type's window: plain-language dials for the plate simulation, a live preview,
/// and a replay of the world forming. Modeless, beside the main window; what it sets goes to the
/// Quick page as it changes (<see cref="QuickPage.SetTectonics"/>).
///
/// Two kinds of dial. The world's story (plates, land, age, restlessness, how scattered, where the
/// continents start) decides the simulation, which takes a couple of seconds: changing one marks
/// the preview as out of date, and <b>Run the plates</b> runs it, drawing each frame as it comes
/// and replaying the whole run once it is done. The land (mountain height and width, how worn,
/// the coast, volcanoes, the map edges) only dresses a finished run, so those redraw as they move.
/// The Quick page always gets the last run's story with the current land, which is exactly what
/// the preview shows.
///
/// The "Fitted for CK3" chips are measured on the preview each time, after the preset's own Fit to
/// CK3 stage: sea level, shallows at the shore, the height spread, island clean-up, the edges.
/// </summary>
internal sealed partial class TectonicWindow : ChromeForm
{
    private enum View { Relief, Plates, Heightmap }

    private readonly QuickPage _page;
    private readonly string _presetPath = Path.Combine(QuickCatalogue.PresetDirectory, QuickTectonics.MapTypeKey + ".json");

    private QuickTectonics _edit;          // the dials as they stand
    private QuickTectonics _run;           // the story the shown run was made with
    private int _seed;
    private QuickRelief _relief;
    private View _view = View.Relief;

    // The last run, for the plates view, the log and the replay.
    private PlateSim? _sim;
    private (int X, int Y) _roll;
    private readonly List<PlateFrame> _frames = [];
    private PlateFrame? _liveFrame;
    private (int X, int Y) _liveRoll;
    private (int X, int Y)? _shownLiveRoll;   // the seams of the live frame on the map; null when it shows anything else
    private bool _running;
    private int _runningSteps;
    private int _replayAt = -1;

    private CancellationTokenSource? _drawCts;
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 60 };
    private bool _frameDrawing, _finalDrawing;
    // Bumped whenever a newer picture is asked for (a frame, the finished world, a new run): a
    // picture still being drawn from before then is dropped when it lands, so it cannot cover the
    // newer one. Only one frame is drawn at a time; a frame asked for meanwhile waits in _frameNext
    // (the newest wins), so the last thing asked for is always what ends up shown.
    private int _pictureGen;
    private (PlateFrame Frame, (int X, int Y) Roll, bool Live)? _frameNext;
    // What the map shows: the step of a frame, or -1 for the finished world; and in which view.
    private int _shownStep = -2;
    private View _shownView;

    // ---- Controls -------------------------------------------------------------------------------
    private readonly MapView _map = new();
    private readonly Dictionary<View, Button> _viewButtons = new()
    {
        [View.Relief] = new Button { Text = "Relief" },
        [View.Plates] = new Button { Text = "Plates" },
        [View.Heightmap] = new Button { Text = "Heightmap" },
    };
    private readonly Label _status = MakeLabel("", Small, Theme.TextDim);
    private readonly PillButton _play = new() { Text = "Replay", Name = "tectonicReplay", Kind = PillKind.Secondary, MinWidth = 90 };
    private readonly MixSlider _scrub = new() { Minimum = 0, Maximum = 0, Name = "tectonicScrub", AccessibleName = "Replay position" };
    private readonly PillButton _keep = new() { Text = "Keep running", Name = "tectonicKeepRunning", Kind = PillKind.Secondary, MinWidth = 110 };
    private readonly PillButton _useMoment = new() { Text = "Use this moment", Name = "tectonicUseMoment", Kind = PillKind.Primary, MinWidth = 120 };
    private readonly Label _scrubLabel = MakeLabel("Watch it form", Small, Theme.TextDim);
    private readonly FlowLayoutPanel _chips = new() { AutoSize = false, WrapContents = true, BackColor = Theme.Background, Margin = new Padding(0) };
    private readonly Label _log = MakeLabel("", Small, Theme.Text, wrap: true);
    private readonly Label _stats = MakeLabel("", Small, Theme.Text, wrap: true);

    private readonly Panel _side = new() { AutoScroll = true, BackColor = Theme.Surface };
    private readonly PillButton _runButton = new() { Text = "Run the plates", Name = "tectonicRun", Kind = PillKind.Primary, MinWidth = 120 };
    private readonly List<Dial> _storyDials = [];
    private readonly List<Dial> _landDials = [];
    private readonly Dictionary<QuickTectonicStart, Button> _starts = new();
    private readonly Dictionary<QuickVolcanoes, Button> _volcanoes = new();
    private readonly Dictionary<QuickMapEdges, Button> _edges = new();
    private readonly Label _seedLabel = MakeLabel("", Body, Theme.Text);
    private readonly PillButton _reroll = new() { Text = "Reroll", Name = "tectonicReroll", Kind = PillKind.Secondary, MinWidth = 80 };
    private readonly TextLink _rawLink = new() { Text = "Show the raw numbers", Name = "tectonicRaw", LinkFont = Small };
    private readonly Label _raw = MakeLabel("", Small, Theme.TextDim, wrap: true);
    private readonly TextLink _reset = new() { Text = "Back to defaults", Name = "tectonicReset", LinkFont = Small };
    // Under Plates while the start is one arranged by hand: the plate count is the layout's then, and
    // the slider is locked so a stray drag cannot throw the arrangement away.
    private readonly Panel _arrangedRow = new() { BackColor = Theme.Surface, Visible = false };
    private readonly Label _arrangedNote = MakeLabel("Plates arranged by hand", Small, Theme.TextDim);
    private readonly TextLink _arrangedEdit = new() { Text = "Edit", Name = "tectonicArrangedEdit", LinkFont = Small };
    private readonly TextLink _arrangedDiscard = new() { Text = "Discard", Name = "tectonicArrangedDiscard", LinkFont = Small };
    private Dial? _platesDial, _ageDial;
    private readonly ToolTip _tips = new WrappingToolTip { InitialDelay = 400 };

    private readonly List<(Control Control, int Gap)> _sideFlow = [];

    private static Color Warn => Theme.NoticeText;
    private static Color Ok => Theme.Dark ? Color.FromArgb(111, 191, 142) : Color.FromArgb(38, 120, 72);

    public TectonicWindow(QuickPage page)
    {
        _page = page;
        var choices = page.Choices;
        _edit = choices.Tectonics?.Clone() ?? new QuickTectonics();
        _run = _edit.Clone();
        _seed = choices.Seed;
        _relief = choices.Relief;

        Text = "Tectonic world";
        StartPosition = FormStartPosition.Manual;
        Size = Dpi.S(1240, 820);
        MinimumSize = Dpi.S(980, 640);
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui;
        ShowInTaskbar = false;
        ShowIcon = false;
        MinimizeBox = false;
        KeyPreview = true;

        _raw.Visible = false;
        BuildPreview();
        BuildSide();

        var left = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background, Padding = Dpi.Pad(16, 12, 16, 12) };
        left.Controls.AddRange([_map, _status, _play, _keep, _scrub, _scrubLabel, _useMoment, _chips, _log, _stats]);
        foreach (var b in _viewButtons.Values) left.Controls.Add(b);
        BuildArrange(left);
        left.Layout += (_, _) => ArrangeLeft(left);

        // The footer keeps the seed, Reroll and Back to defaults in reach however far the dials scroll.
        var sideHost = new Panel { Dock = DockStyle.Right, Width = Dpi.S(380), BackColor = Theme.Surface };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = Dpi.S(46), BackColor = Theme.Surface };
        footer.Controls.AddRange([_reset, _seedLabel, _reroll]);
        footer.Layout += (_, _) =>
        {
            int mid = footer.ClientSize.Height / 2;
            _reset.Location = new Point(Dpi.S(18), mid - _reset.Height / 2);
            _reroll.FitWidth();
            _reroll.Location = new Point(footer.ClientSize.Width - _reroll.Width - Dpi.S(18), mid - _reroll.Height / 2);
            _seedLabel.Location = new Point(_reroll.Left - _seedLabel.PreferredWidth - Dpi.S(10), mid - _seedLabel.PreferredHeight / 2);
        };
        // Docked in reverse order of adding: the footer and its rule first, then the dials fill what is left.
        _side.Dock = DockStyle.Fill;
        sideHost.Controls.Add(_side);
        sideHost.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Border });
        sideHost.Controls.Add(footer);

        Controls.Add(left);
        Controls.Add(new Panel { Dock = DockStyle.Right, Width = 1, BackColor = Theme.Border });
        Controls.Add(sideHost);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border });
        Controls.Add(CaptionBar = new TitleBar(this));

        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        SyncControls();
    }

    // ================================================================ building

    private void BuildPreview()
    {
        Theme.MakeSegmented(_viewButtons.Values);
        foreach (var (view, button) in _viewButtons)
        {
            button.Size = Dpi.S(84, 26);
            button.Click += (_, _) =>
            {
                _view = view;
                if (_arranging) { StopArranging(); return; }
                SyncControls();
                RedrawCurrent();
            };
        }
        _map.Pending += () => RunPlates();
        _play.Click += (_, _) => ToggleReplay();
        _keep.Click += (_, _) => { if (_running) Pause(); else KeepRunning(); };
        _useMoment.Click += (_, _) =>
        {
            if (_replayAt >= 0 && _replayAt < _frames.Count) UseMoment(_frames[_replayAt].Step);
        };
        _scrub.ValueChanged += v =>
        {
            StopReplay();
            if (_running || _frames.Count == 0) return;
            _replayAt = Math.Clamp(v, 0, _frames.Count - 1);
            RedrawCurrent();
            SyncControls();
        };
        _tips.SetToolTip(_play, "Replay the run from the first continents to the step the world is taken from (Space).");
        _tips.SetToolTip(_keep, "Let the plates keep moving past where they stopped. Pause when the world looks right: it is taken from the step you pause at (Space pauses).");
        _tips.SetToolTip(_useMoment, "Take the world from the step the slider is on instead.");
    }

    private void BuildSide()
    {
        void Heading(string text, string note, Color noteColor, Control? right = null)
        {
            var row = new Panel { Height = Dpi.S(28), BackColor = Theme.Surface };
            var h = MakeLabel(text, GroupTitle, Theme.Text);
            var n = MakeLabel(note, Small, noteColor);
            row.Controls.Add(h);
            if (right is not null) row.Controls.Add(right); else row.Controls.Add(n);
            row.Layout += (_, _) =>
            {
                h.Location = new Point(0, (row.Height - h.PreferredHeight) / 2);
                var r = (Control?)right ?? n;
                if (right is PillButton pill) pill.FitWidth();
                r.Location = new Point(row.ClientSize.Width - r.Width, (row.Height - r.Height) / 2);
            };
            Flow(row, 0);
        }

        void Blurb(string text) => Flow(MakeLabel(text, Small, Theme.TextDim, wrap: true), 4);

        Heading("The world's story", "", Warn, _runButton);
        Blurb("How the continents formed. Set these, then run the plates and watch the world form (about two seconds).");
        _runButton.Click += (_, _) => RunPlates();
        _tips.SetToolTip(_runButton, "Run the plates with the story as set, and watch the world form (F5).");

        _platesDial = StoryDial("Plates", 4, 24, t => t.Plates, (t, v) => { t.Plates = v; t.Layout = null; }, v => $"{v} plates",
            "How many plates the world starts with. Few make large plates and long ranges; many, a busy patchwork.");
        _arrangedRow.Controls.AddRange([_arrangedNote, _arrangedEdit, _arrangedDiscard]);
        _arrangedRow.Layout += (_, _) =>
        {
            int mid = _arrangedRow.ClientSize.Height / 2;
            _arrangedNote.Location = new Point(0, mid - _arrangedNote.PreferredHeight / 2);
            _arrangedDiscard.Location = new Point(_arrangedRow.ClientSize.Width - _arrangedDiscard.Width, mid - _arrangedDiscard.Height / 2);
            _arrangedEdit.Location = new Point(_arrangedDiscard.Left - _arrangedEdit.Width - Dpi.S(10), mid - _arrangedEdit.Height / 2);
        };
        _arrangedRow.Height = Dpi.S(26);
        _arrangedEdit.Click += (_, _) => { if (!_arranging) StartArranging(); };
        _arrangedDiscard.Click += (_, _) => DiscardArrangement();
        _tips.SetToolTip(_arrangedDiscard, "Go back to plates scattered from the seed, with the Plates dial's count. Ctrl+Z in Arrange brings the arrangement back.");
        Flow(_arrangedRow, 0);
        StoryDial("Land", 15, 75, t => t.Land, (t, v) => t.Land = v, v => $"{v}% land", "How much of the map is land.");
        _ageDial = StoryDial("World age", 0, 100, t => t.Age, (t, v) => { t.Age = v; t.StoppedAt = null; },
            v => $"{Words(v, "Young", "Middle-aged", "Old", "Ancient")} · {QuickTectonics.StepsForAge(v)} steps",
            "Where a run stops by itself. Young worlds have scattered continents and few ranges; old ones have collided, welded "
            + "continents and worn ranges. Keep running and Pause take the world from any step instead.");
        StoryDial("Restlessness", 0, 100, t => t.Restlessness, (t, v) => t.Restlessness = v, v => Words(v, "Calm", "Steady", "Restless", "Violent"),
            "How fast the plates move: faster plates collide harder and more often, for more and higher ranges.");
        StoryDial("Continents", 0, 100, t => t.Scatter, (t, v) => t.Scatter = v, v => Words(v, "One supercontinent", "A few great ones", "Several", "Scattered isles"),
            "Gathered into one, or broken up: how large the first continents are and how often they rift apart.");

        Flow(MakeLabel("Start from", Body, Theme.Text), 8);
        Segments(_starts, [(QuickTectonicStart.Free, "Anywhere"), (QuickTectonicStart.OneMass, "One mass"),
            (QuickTectonicStart.TwoMasses, "Two masses"), (QuickTectonicStart.Scattered, "Scattered")], s => _edit.Start = s, story: true);

        Flow(new Panel { Height = 1, BackColor = Theme.Rule }, 14);
        Heading("The land", "instant", Ok);
        Blurb("How the run is dressed. Shows as you drag and goes to the Quick page at once; the plates stay as they are.");
        LandDial("Mountain height", t => t.Height, (t, v) => t.Height = v, v => Words(v, "Low", "Moderate", "High", "Towering"), "How high the ranges stand.");
        LandDial("Mountain width", t => t.Width, (t, v) => t.Width = v, v => Words(v, "Narrow", "Medium", "Broad"), "How wide the belts of mountains are, and how much land they cover.");
        LandDial("Ranges", t => t.Jagged, (t, v) => t.Jagged = v, v => Words(v, "Worn", "Weathered", "Sharp", "Jagged"), "Sharp young crests, or old worn ridges.");
        LandDial("Coastline", t => t.Coast, (t, v) => t.Coast = v, v => Words(v, "Smooth", "Indented", "Ragged"), "Smooth shores, or bays, capes and inlets.");

        Flow(MakeLabel("Volcanoes", Body, Theme.Text), 8);
        Segments(_volcanoes, [(QuickVolcanoes.None, "None"), (QuickVolcanoes.Few, "Few"), (QuickVolcanoes.Some, "Some"), (QuickVolcanoes.Many, "Many")],
            v => _edit.Volcanoes = v, story: false);
        Flow(MakeLabel("Map edges", Body, Theme.Text), 8);
        Segments(_edges, [(QuickMapEdges.SeaAllRound, "Sea all round"), (QuickMapEdges.SeaEastWest, "Sea east–west"), (QuickMapEdges.LandMayTouch, "Land may touch")],
            e => _edit.Edges = e, story: false);

        _reroll.Click += (_, _) => { _seed = _page.RerollFromTectonics(); _edit.Layout = null; _edit.StoppedAt = null; ClearUndo(); SyncControls(); RunPlates(); };
        _tips.SetToolTip(_reroll, "A new seed, the same settings: a different world, run straight away. The Quick page's Previous brings the old one back.");

        Flow(new Panel { Height = 1, BackColor = Theme.Rule }, 14);
        _rawLink.Click += (_, _) =>
        {
            _raw.Visible = !_raw.Visible;
            _rawLink.Text = _raw.Visible ? "Hide the raw numbers" : "Show the raw numbers";
            if (_raw.Visible) _raw.Text = RawNumbers();
            _side.PerformLayout();
        };
        Flow(_rawLink, 8);
        Flow(_raw, 4);

        _reset.Click += (_, _) =>
        {
            RememberStep("reset");
            _edit = new QuickTectonics();
            SyncControls();
            RunPlates();
        };
        _tips.SetToolTip(_reset, "Every dial back where the Tectonic map type ships, and a fresh run. A single dial goes back with a double-click on its name.");

        _side.Layout += (_, _) => ArrangeSide();
    }

    private void Flow(Control control, int gap)
    {
        _sideFlow.Add((control, gap));
        _side.Controls.Add(control);
    }

    private static string Words(int v, params string[] words) => words[Math.Min(words.Length - 1, v * words.Length / 101)];

    private const string ResetTip = "Double-click the name to put this dial back to its default.";

    private Dial StoryDial(string label, int min, int max, Func<QuickTectonics, int> get, Action<QuickTectonics, int> set,
        Func<int, string> readout, string tip)
    {
        var dial = new Dial(label, min, max, get, set, readout);
        void Change(int v) { set(_edit, v); SyncControls(); }
        dial.Slider.ValueChanged += Change;
        dial.ResetRequested += () => { if (dial.Slider.Enabled) Change(get(new QuickTectonics())); };
        _tips.SetToolTip(dial.Slider, tip);
        _tips.SetToolTip(dial.NameLabel, ResetTip);
        _storyDials.Add(dial);
        Flow(dial, 6);
        return dial;
    }

    private void LandDial(string label, Func<QuickTectonics, int> get, Action<QuickTectonics, int> set, Func<int, string> readout, string tip)
    {
        var dial = new Dial(label, 0, 100, get, set, readout);
        void Change(int v) { set(_edit, v); SyncControls(); LandChanged(); }
        dial.Slider.ValueChanged += Change;
        dial.ResetRequested += () => Change(get(new QuickTectonics()));
        _tips.SetToolTip(dial.Slider, tip);
        _tips.SetToolTip(dial.NameLabel, ResetTip);
        _landDials.Add(dial);
        Flow(dial, 6);
    }

    /// <summary>Back to plates scattered from the seed; the arrangement stays in the undo history.</summary>
    private void DiscardArrangement()
    {
        if (_edit.Layout is null && !_arranging) return;
        RememberStep("discard");
        if (_arranging) { _arranging = false; _drag = null; _mergeFrom = null; _view = View.Relief; }
        _layout = null;
        _edit.Layout = null;
        _edit.StoppedAt = null;
        SyncControls();
        RedrawCurrent();
    }

    private void Segments<T>(Dictionary<T, Button> into, (T Value, string Text)[] options, Action<T> pick, bool story) where T : notnull
    {
        foreach (var (value, text) in options)
        {
            var b = new Button { Text = text, Font = Small };
            b.Click += (_, _) =>
            {
                pick(value);
                SyncControls();
                if (!story) LandChanged();
            };
            into[value] = b;
        }
        var track = Theme.MakeSegmented(into.Values);
        track.AutoSize = false;
        track.Height = Dpi.S(30);
        track.Layout += (_, _) =>
        {
            int each = (track.ClientSize.Width - Dpi.S(4)) / Math.Max(1, into.Count);
            foreach (var b in into.Values) b.Size = new Size(each, Dpi.S(26));
        };
        Flow(track, 4);
    }

    // ================================================================ layout

    private void ArrangeLeft(Panel host)
    {
        var area = host.DisplayRectangle;
        int x = area.Left, y = area.Top, w = area.Width;

        int bx = x;
        foreach (var b in _viewButtons.Values) { b.Location = new Point(bx, y); bx += b.Width + Dpi.S(2); }
        _arrangeButton.FitWidth();
        _arrangeButton.Location = new Point(bx + Dpi.S(12), y + (Dpi.S(26) - _arrangeButton.Height) / 2);
        _status.Location = new Point(x + w - _status.PreferredWidth, y + Dpi.S(5));
        y += Dpi.S(34);

        if (_arranging)
        {
            // Arrange mode: the map, then the tools and the hint, then the selected plate and the legend.
            int toolsH = Dpi.S(30), hintH = Dpi.S(20), inspectorH = Dpi.S(170);
            int aMapH = Math.Max(Dpi.S(200), area.Bottom - y - toolsH - hintH - inspectorH - Dpi.S(30));
            int aMapW = Math.Min(w, aMapH * 2);
            aMapH = aMapW / 2;
            _map.Bounds = new Rectangle(x + (w - aMapW) / 2, y, aMapW, aMapH);
            y += aMapH + Dpi.S(10);
            if (_toolTrack is { } track)
            {
                int each = Dpi.S(84);
                foreach (var b in _toolButtons.Values) b.Size = new Size(each, Dpi.S(26));
                track.Bounds = new Rectangle(x, y, each * _toolButtons.Count + Dpi.S(4), toolsH);
            }
            _forecastCheck.Location = new Point(x + w - _forecastCheck.Width, y + Dpi.S(5));
            y += toolsH + Dpi.S(2);
            _toolHint.Bounds = new Rectangle(x, y, w, hintH);
            y += hintH + Dpi.S(8);
            _inspector.Bounds = new Rectangle(x, y, w, Math.Max(Dpi.S(120), area.Bottom - y));
            return;
        }

        int bottomH = Dpi.S(120);
        // As tall as the chips wrap to at this width (two rows on a narrow window).
        int chipsH = Math.Max(Dpi.S(30), _chips.GetPreferredSize(new Size(w, 0)).Height);
        int playH = Dpi.S(40);
        int mapH = Math.Max(Dpi.S(200), area.Bottom - y - bottomH - chipsH - playH - Dpi.S(24));
        int mapW = Math.Min(w, mapH * 2);
        mapH = mapW / 2;
        _map.Bounds = new Rectangle(x + (w - mapW) / 2, y, mapW, mapH);
        y += mapH + Dpi.S(10);

        _play.FitWidth();
        _play.Location = new Point(x, y + (playH - _play.Height) / 2);
        _keep.FitWidth();
        _keep.Location = new Point(_play.Right + Dpi.S(6), y + (playH - _keep.Height) / 2);
        _useMoment.FitWidth();
        _useMoment.Location = new Point(x + w - _useMoment.Width, y + (playH - _useMoment.Height) / 2);
        int sx = _keep.Right + Dpi.S(12);
        int sw = (_useMoment.Visible ? _useMoment.Left - Dpi.S(12) : x + w) - sx;
        _scrubLabel.Location = new Point(sx, y);
        _scrub.Bounds = new Rectangle(sx, y + _scrubLabel.PreferredHeight + Dpi.S(2), Math.Max(Dpi.S(80), sw), Dpi.S(18));
        y += playH + Dpi.S(6);

        _chips.Bounds = new Rectangle(x, y, w, chipsH);
        y += chipsH + Dpi.S(8);

        int statsW = Dpi.S(230);
        _log.Bounds = new Rectangle(x, y, w - statsW - Dpi.S(16), Math.Max(Dpi.S(40), area.Bottom - y));
        _stats.Bounds = new Rectangle(x + w - statsW, y, statsW, Math.Max(Dpi.S(40), area.Bottom - y));
    }

    private void ArrangeSide()
    {
        int x = Dpi.S(18), w = _side.ClientSize.Width - Dpi.S(36);
        int y = Dpi.S(14) + _side.AutoScrollPosition.Y;
        foreach (var (control, gap) in _sideFlow)
        {
            if (!control.Visible) continue;
            y += Dpi.S(gap);
            int h = control switch
            {
                Label { AutoSize: false } l => StepPanel.Wrapped(l, w),
                Label l => l.PreferredHeight,
                Dial d => d.PreferredHeight,
                TextLink t => t.Height,
                _ => control.Height,
            };
            control.Bounds = new Rectangle(x, y, control is TextLink ? control.Width : w, h);
            y += h;
        }
        _side.AutoScrollMinSize = new Size(0, y - _side.AutoScrollPosition.Y + Dpi.S(14));
    }

    // ================================================================ state → controls

    private bool Pending => !_edit.SameStory(_run);

    private void SyncControls()
    {
        foreach (var (view, button) in _viewButtons) Theme.StyleSegment(button, view == _view);
        // A start arranged by hand (or being arranged) has its own plate count: the slider is locked meanwhile.
        bool handStart = _edit.Layout is not null || _arranging;
        foreach (var d in _storyDials)
            d.Show(_edit, d.Get(_edit) != d.Get(_run) ? Warn : Theme.Accent, enabled: !(handStart && d == _platesDial));
        // World age names where a run stops by itself; once the world was taken from another step, say so.
        if (_ageDial is { } age && _edit.StoppedAt is { } at)
            age.SetReadout($"Stopped at step {at}");
        _arrangedRow.Visible = handStart;
        _arrangedNote.Text = _arranging && _edit.Layout is null ? "Arranging: the last run's start, untouched" : "Plates arranged by hand";
        _arrangedEdit.Visible = !_arranging;
        _arrangedDiscard.Visible = _edit.Layout is not null;
        foreach (var d in _landDials) d.Show(_edit, Theme.Accent);
        foreach (var (v, b) in _starts) Theme.StyleSegment(b, v == _edit.Start);
        foreach (var (v, b) in _volcanoes) Theme.StyleSegment(b, v == _edit.Volcanoes);
        foreach (var (v, b) in _edges) Theme.StyleSegment(b, v == _edit.Edges);
        foreach (var b in _starts.Values.Concat(_volcanoes.Values).Concat(_edges.Values)) b.Font = Small;

        bool pending = Pending;
        _runButton.Text = _running ? "Running…" : pending ? "Run the plates" : "Plates up to date";
        _runButton.Kind = pending && !_running ? PillKind.Primary : PillKind.Secondary;
        _runButton.Enabled = !_running;
        // While arranging, the map is the start being laid out, not the last run.
        _map.PendingNote = pending && !_running && !_arranging ? "Showing the last run. Plate settings changed:" : null;
        _status.Text = _running ? _runNote + "…" : pending ? "Plate settings changed" : $"Up to date · world taken from step {_run.Steps}";
        _status.ForeColor = _running || pending ? Warn : Ok;
        _seedLabel.Text = $"Seed  {_seed}";
        ShowStale();
        _play.Text = _replaying ? "Stop replay" : "Replay";
        _play.Enabled = _frames.Count > 1 && !_running;
        _keep.Text = _running && _watching ? "Pause" : "Keep running";
        _keep.Kind = _running && _watching ? PillKind.Primary : PillKind.Secondary;
        _keep.Enabled = _running ? _watching : _sim is not null && !pending && _sim.StepsRun < MaxSteps;
        _scrub.Enabled = _frames.Count > 1 && !_running;
        int scrubStep = _replayAt >= 0 && _replayAt < _frames.Count ? _frames[_replayAt].Step : -1;
        _useMoment.Visible = !_running && !_replaying && !pending && scrubStep >= 0 && _sim is not null && scrubStep != _sim.StepsRun;
        if (_useMoment.Visible) _useMoment.Text = $"Use step {scrubStep}";
        _keep.Parent?.PerformLayout();
        // The raw numbers load the preset, so only while they are shown.
        if (_raw.Visible) _raw.Text = RawNumbers();
        if (_platesDial is { } plates && _arranging && _layout is not null)
            plates.SetReadout($"{_layout.Groups.Count} plates");
        else if (_platesDial is { } p && _edit.Layout is { } arranged)
            p.SetReadout($"{PlateStart.Decode(arranged)?.Groups.Count ?? _edit.Plates} plates");
        SyncArrange();
        _side.PerformLayout();
        _runButton.Parent?.PerformLayout();
        Invalidate(true);
    }

    private string RawNumbers()
    {
        var pipeline = Pipeline(_edit);
        var world = pipeline.Stages.OfType<TectonicWorldStage>().FirstOrDefault();
        if (world is null) return "The Tectonic preset is missing from the presets folder.";
        string[] keys = ["plates", "steps", "continents", "speed", "rifts", "cratonFrequency", "layout", "landShare",
                         "massif", "amplitude", "beltCells", "mountainStart", "sharpness", "coastNoise", "hotspots", "edges"];
        return string.Join("    ", keys.Select(k => $"{k} {Format(world.Params.Get(k))}"));
        static string Format(object v) => v is float f ? f.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : v.ToString() ?? "";
    }

    // ================================================================ running

    /// <summary>The preset with these settings, the page's seed and its relief choice applied.</summary>
    private HeightPipeline Pipeline(QuickTectonics settings) => Pipeline(settings, _seed, _relief);

    /// <summary>As above with the seed and relief given, so it can run off the window's thread.</summary>
    private HeightPipeline Pipeline(QuickTectonics settings, int seed, QuickRelief relief)
    {
        var pipeline = new HeightPipeline();
        if (!File.Exists(_presetPath)) return pipeline;
        PresetIO.Load(pipeline, _presetPath);
        pipeline.SeaLevel = Ck3.SeaLevelNormalised;
        pipeline.MasterSeed = seed;
        QuickTerrain.Apply(pipeline, relief);
        QuickTectonics.Configure(pipeline, settings, relief);
        return pipeline;
    }

    /// <summary>The longest a run may go on.</summary>
    private const int MaxSteps = 6000;

    /// <summary>The most frames kept for the replay; past it every other one is dropped.</summary>
    private const int MaxFrames = 90;

    private int _keepEvery = 8;
    private CancellationTokenSource? _stopCts;
    private bool _watching;
    private string _runNote = "";

    /// <summary>The simulation settings a story comes to, with the page's seed and relief.</summary>
    private PlateSimSettings? SimSettings(QuickTectonics story) => SimSettings(story, _seed, _relief);

    private PlateSimSettings? SimSettings(QuickTectonics story, int seed, QuickRelief relief) =>
        Pipeline(story, seed, relief).Stages.OfType<TectonicWorldStage>().FirstOrDefault()?.SimSettings(seed);

    /// <summary>A fresh run with the dials as they stand, drawn as it goes, stopping where World age says.</summary>
    private void RunPlates()
    {
        // A run is watched on the relief, not on the start being arranged.
        if (_arranging) { _arranging = false; _view = View.Relief; }
        var story = _edit.Clone();
        if (SimSettings(story) is not { } settings) { _status.Text = "The Tectonic preset is missing from the presets folder."; return; }
        lock (_frames) { _frames.Clear(); _keepEvery = 8; }
        Go(() => new PlateSim(settings), story.Steps, story, settings, watch: true, note: "Running the plates");
    }

    /// <summary>Takes the last run on past where it stopped, until Pause (or the limit).</summary>
    private void KeepRunning()
    {
        if (_sim is null || _running || Pending) return;
        var story = _run.Clone();
        if (SimSettings(story) is not { } settings) return;
        var sim = _sim;
        TrimFramesAfter(sim.StepsRun);
        Go(() => sim, MaxSteps, story, settings, watch: true, note: "Running on", keepSeams: true);
    }

    /// <summary>Stops a run that is going; the world is taken from the step it stopped at.</summary>
    private void Pause() => _stopCts?.Cancel();

    /// <summary>
    /// Takes the world from an earlier step of the last run. The run is made again to that step
    /// (a run made straight to a step is the same as one stopped there), so going on from it
    /// afterwards follows the same history.
    /// </summary>
    private void UseMoment(int step)
    {
        if (_sim is null || _running || Pending || step == _sim.StepsRun) return;
        var story = _run.Clone();
        if (SimSettings(story) is not { } settings) return;
        TrimFramesAfter(step);
        Go(() => new PlateSim(settings), step, story, settings, watch: false, note: $"Taking the world from step {step}");
    }

    private void TrimFramesAfter(int step)
    {
        lock (_frames) _frames.RemoveAll(f => f.Step > step);
    }

    /// <summary>
    /// Advances a run to <paramref name="toStep"/> on a worker, drawing frames as they come when
    /// watched, and takes the world from wherever it stops: the end, or a Pause. A newer run
    /// replaces an older one, which then neither draws nor commits.
    /// </summary>
    private void Go(Func<PlateSim> make, int toStep, QuickTectonics story, PlateSimSettings settings, bool watch, string note,
        bool keepSeams = false)
    {
        _stopCts?.Cancel();
        StopReplay();
        var stop = _stopCts = new CancellationTokenSource();
        _running = true;
        SupersedePicture();
        _watching = watch;
        _runNote = note;
        _runningSteps = toStep;
        _liveFrame = null;
        _shownLiveRoll = null;
        // Going on from a run keeps its map seams, so the picture does not jump as it starts.
        // A hand-made start keeps the map's own seams from the first frame.
        _liveRoll = keepSeams ? _roll : settings.Start is not null ? (0, 0) : (-1, -1);
        SyncControls();

        Task.Run(() =>
        {
            var sim = make();
            sim.Advance(toStep, stop.Token, watch ? OnFrame : null, frameEvery: 8);
            return sim;
        }).ContinueWith(task =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                if (_stopCts != stop) return;   // replaced by a newer run
                _running = false;
                if (task.IsFaulted) { _status.Text = "The plates could not be run: " + task.Exception?.GetBaseException().Message; SyncControls(); return; }
                Commit(task.Result, story, settings);
            });
        }, TaskScheduler.Default);
    }

    /// <summary>Frames as a run makes them: always drawn, kept for the replay at a thinning rate.</summary>
    private void OnFrame(PlateFrame frame)
    {
        lock (_frames)
        {
            _liveFrame = frame;
            if (_liveRoll.X < 0) _liveRoll = TectonicWorldStage.ChooseRoll(frame.W, frame.H, frame.Crust);
            if (frame.Step % _keepEvery != 0 || (_frames.Count > 0 && _frames[^1].Step >= frame.Step)) return;
            _frames.Add(frame);
            if (_frames.Count <= MaxFrames) return;
            // A long run: keep every other frame (the first and the newest always), and keep half as many from now on.
            var kept = _frames.Where((f, i) => i % 2 == 0 || i == _frames.Count - 1).ToList();
            _frames.Clear();
            _frames.AddRange(kept);
            _keepEvery *= 2;
        }
    }

    /// <summary>
    /// The world is taken from the step <paramref name="sim"/> stands at: kept for the page and
    /// the generator under settings that name that step, and sent to the page.
    /// </summary>
    private void Commit(PlateSim sim, QuickTectonics story, PlateSimSettings settings)
    {
        int at = sim.StepsRun;
        story.StoppedAt = at == QuickTectonics.StepsForAge(story.Age) ? null : at;
        if (_edit.SameRun(story) && _edit.Age == story.Age) _edit.StoppedAt = story.StoppedAt;
        var fields = TectonicWorldStage.Remember(settings with { Steps = at }, sim);
        lock (_frames)
            if (_frames.Count == 0 || _frames[^1].Step != at) _frames.Add(sim.Snapshot());
        _sim = sim;
        _roll = (fields.RollX, fields.RollY);
        _run = story;
        _scrub.Maximum = Math.Max(0, _frames.Count - 1);
        _scrub.Value = _scrub.Maximum;
        _replayAt = _scrub.Maximum;
        _map.Overlay = null;
        _scrubLabel.Text = $"Step {at}";
        SendToPage();
        SyncControls();
        RedrawFinal();
        ShowLog();
    }

    /// <summary>How far the world moves, in map widths and heights, between two choices of seams. The grid wraps, so the short way round.</summary>
    private static PointF SeamShift((int X, int Y) from, (int X, int Y) to, int w, int h)
    {
        static float Short(int cells, int n) => (((cells % n) + n + n / 2) % n - n / 2) / (float)n;
        return new PointF(Short(from.X - to.X, w), Short(from.Y - to.Y, h));
    }

    /// <summary>The land changed: redraw from the cached run, and tell the page.</summary>
    private void LandChanged()
    {
        SendToPage();
        if (!_running) RedrawFinal();
    }

    private void SendToPage() => _page.SetTectonics(_edit.WithStoryOf(_run));

    /// <summary>
    /// The finished world as the Quick page will build it (preview size, no erosion), with the
    /// CK3 chips measured on it. The simulation comes from the cache, so this is quick.
    /// </summary>
    private void RedrawFinal()
    {
        StopReplay();
        SupersedePicture();
        var cts = _drawCts = new CancellationTokenSource();
        var settings = _edit.WithStoryOf(_run);
        var view = _view;
        _finalDrawing = true;
        Task.Run(() =>
        {
            var pipeline = Pipeline(settings);
            var field = pipeline.Run(1024, 512, isPreview: true, cts.Token).Field;
            var fit = Measure(field, pipeline);
            var image = Render(field, view);
            return (image, fit);
        }, cts.Token).ContinueWith(task =>
        {
            if (IsDisposed) return;
            if (cts.IsCancellationRequested || task.IsFaulted || task.IsCanceled)
            {
                if (task.IsFaulted) BeginInvoke(() =>
                {
                    if (_drawCts == cts) _finalDrawing = false;
                    _status.Text = "The preview could not be drawn: " + task.Exception?.GetBaseException().Message;
                });
                return;
            }
            BeginInvoke(() =>
            {
                if (_drawCts == cts) _finalDrawing = false;
                if (cts.IsCancellationRequested) { task.Result.image.Dispose(); return; }
                if (_arranging) { task.Result.image.Dispose(); return; }   // the start being arranged keeps the map
                // The watched frames keep the seams the run began with, but the finished world is cut
                // where its own land leaves the most sea, usually somewhere else by then. Swapped
                // straight in, the same world jumps sideways and reads as a different one, so the
                // last frame slides across to the new seams as the finished world fades in over it.
                if (_shownLiveRoll is { } from && _sim is not null && _map.Image is { } last)
                {
                    var by = SeamShift(from, _roll, _sim.W, _sim.H);
                    HandedOver?.Invoke(last, task.Result.image, by);
                    _map.SlideTo(task.Result.image, by);
                }
                else _map.SetImage(task.Result.image);
                _shownLiveRoll = null;
                _map.Overlay = null;
                _shownStep = -1;
                _shownView = view;
                ShowChips(task.Result.fit);
                if (view == View.Plates && _sim is not null) DrawPlatesOver(TectonicFields.FromSim(_sim, _roll));
                // The finished world is the world's own step: the slider and its label say so.
                if (_sim is not null && _frames.Count > 0)
                {
                    _replayAt = _scrub.Value = _scrub.Maximum = _frames.Count - 1;
                    _scrubLabel.Text = $"Step {_sim.StepsRun}";
                }
            });
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// Redraws what the map should show now: the frame the slider is on when it is on an earlier
    /// step than the world's (or the replay is going), otherwise the finished world.
    /// </summary>
    private void RedrawCurrent()
    {
        if (_running) return;
        if (_replayAt >= 0 && _replayAt < _frames.Count
            && (_replaying || _sim is null || _frames[_replayAt].Step != _sim.StepsRun))
            DrawFrame(_frames[_replayAt], _roll, live: false);
        else RedrawFinal();
    }

    /// <summary>
    /// A newer picture is wanted: whatever is being drawn, or waiting to be drawn, will not be
    /// shown when it lands.
    /// </summary>
    private void SupersedePicture()
    {
        _drawCts?.Cancel();
        _drawCts = null;
        _finalDrawing = false;
        _frameNext = null;
        _pictureGen++;
    }

    /// <summary>The stages after Tectonic World that a preview runs, on a field it composed.</summary>
    private static HeightField DressPreview(HeightPipeline pipeline, TectonicWorldStage world, HeightField field, int seed)
    {
        foreach (var stage in pipeline.Stages.SkipWhile(s => s != world).Skip(1))
        {
            if (!stage.Enabled || stage.RequiresBake) continue;
            field = stage.Process(field, new StageContext
            {
                Width = field.Width,
                Height = field.Height,
                SeaLevel = pipeline.SeaLevel,
                MasterSeed = seed,
                IsPreview = true,
                PreviewLongEdge = pipeline.PreviewLongEdge,
            });
        }
        return field;
    }

    private Bitmap Render(HeightField field, View view) =>
        HeightRenderer.Render(field, Ck3.SeaLevelNormalised, view == View.Heightmap ? RenderMode.Greyscale : RenderMode.Hypsometric);

    /// <summary>
    /// One frame of a run, dressed with the current land dials and the same preview stages as the
    /// finished world (hills, shore, island clean-up, Fit to CK3; erosion is never in a preview),
    /// at a size that keeps up, so the picture does not change character when the run ends.
    /// </summary>
    private void DrawFrame(PlateFrame frame, (int X, int Y) roll, bool live)
    {
        SupersedePicture();
        // One frame at a time: this one waits for the one being drawn, which will not be shown.
        if (_frameDrawing) { _frameNext = (frame, roll, live); return; }
        int gen = _pictureGen;
        _frameDrawing = true;
        var settings = _edit.WithStoryOf(_run);
        var view = _view;
        int seed = _seed;
        Task.Run(() =>
        {
            var pipeline = Pipeline(settings);
            var world = pipeline.Stages.OfType<TectonicWorldStage>().First();
            var fields = TectonicFields.FromFrame(frame, roll);
            var field = TectonicWorldStage.Compose(fields, world.Params, world.SeedOf(seed), 512, 256, pipeline.SeaLevel, isPreview: true);
            return (Render(DressPreview(pipeline, world, field, seed), view), fields);
        }).ContinueWith(task =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                _frameDrawing = false;
                if (!task.IsFaulted && (gen != _pictureGen || _arranging)) task.Result.Item1.Dispose();
                if (task.IsFaulted || gen != _pictureGen || _arranging)
                {
                    // A frame asked for while this one was drawn is drawn now.
                    if (_frameNext is { } next && !_arranging) { _frameNext = null; DrawFrame(next.Frame, next.Roll, next.Live); }
                    return;
                }
                _map.SetImage(task.Result.Item1);
                _shownLiveRoll = live ? roll : null;
                _shownStep = frame.Step;
                _shownView = view;
                if (view == View.Plates) DrawPlatesOver(task.Result.fields);
                _map.Overlay = live
                    ? $"{_runNote}, live: step {frame.Step}" + (_runningSteps < MaxSteps ? $" of {_runningSteps}" : " (Pause to take the world from here)")
                    : null;
                _scrubLabel.Text = live || _sim is null || frame.Step == _sim.StepsRun
                    ? $"Step {frame.Step}"
                    : $"Step {frame.Step} (the world is taken from step {_sim.StepsRun})";
            });
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// The plates view: each plate a light tint (the same hue as in Arrange) with its edges drawn,
    /// laid over the relief, and an arrow from the middle of each plate for where it is heading and
    /// how fast. Drawn on frames too, so a watched run shows the plates moving.
    /// </summary>
    private void DrawPlatesOver(TectonicFields f)
    {
        if (_map.Image is not { } image) return;
        int w = f.W, h = f.H, plates = f.Velocities.Count;
        // One pixel a cell, then scaled up over the relief.
        var pixels = new int[w * h];
        // Each plate's middle, as a circular mean on the wrapping grid in display coordinates.
        var sums = new double[Math.Max(plates, 256), 5];
        for (int y = 0; y < h; y++)
        {
            int sy = (y + f.RollY) % h;
            for (int x = 0; x < w; x++)
            {
                int sx = (x + f.RollX) % w;
                int o = f.Owner[sy * w + sx];
                int right = f.Owner[sy * w + (sx + 1) % w], down = f.Owner[(sy + 1) % h * w + sx];
                pixels[y * w + x] = right != o || down != o ? unchecked((int)0xB0141414) : PlateTint(o, 70);
                double ax = 2 * Math.PI * x / w, ay = 2 * Math.PI * y / h;
                sums[o, 0] += Math.Sin(ax); sums[o, 1] += Math.Cos(ax);
                sums[o, 2] += Math.Sin(ay); sums[o, 3] += Math.Cos(ay);
                sums[o, 4]++;
            }
        }
        using var cells = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var data = cells.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, cells.PixelFormat);
        for (int y = 0; y < h; y++)
            System.Runtime.InteropServices.Marshal.Copy(pixels, y * w, data.Scan0 + y * data.Stride, w);
        cells.UnlockBits(data);

        using var g = Graphics.FromImage(image);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(cells, new Rectangle(0, 0, image.Width, image.Height));

        // Arrows: two and a half times Arrange's length per unit of speed, because collisions drag
        // the plates down to a fraction of the speed they start with; capped so none crosses the map.
        g.SmoothingMode = SmoothingMode.AntiAlias;
        const float lengthPerUnit = ArrowScale * 2.5f, longest = 0.12f;
        float speed = MathF.Max(0.05f, _run.Speed);
        float scaleX = image.Width / (float)w, scaleY = image.Height / (float)h;
        float pen = MathF.Max(2f, image.Width / 340f);
        using var shadow = new Pen(Color.FromArgb(150, 10, 10, 10), pen + 2.5f) { CustomEndCap = new AdjustableArrowCap(3.2f, 3.2f, true) };
        using var arrow = new Pen(Color.White, pen) { CustomEndCap = new AdjustableArrowCap(3.6f, 3.6f, true) };
        using var dot = new SolidBrush(Color.White);
        for (int k = 0; k < plates; k++)
        {
            if (sums[k, 4] < w * h / 400.0) continue;   // gone, merged, or a sliver
            float cx = (float)((Math.Atan2(sums[k, 0], sums[k, 1]) / (2 * Math.PI) + 1) % 1 * w) * scaleX;
            float cy = (float)((Math.Atan2(sums[k, 2], sums[k, 3]) / (2 * Math.PI) + 1) % 1 * h) * scaleY;
            var (vx, vy) = f.Velocities[k];
            float lx = vx / speed * lengthPerUnit, ly = vy / speed * lengthPerUnit, len = MathF.Sqrt(lx * lx + ly * ly);
            if (len > longest) { lx *= longest / len; ly *= longest / len; }
            float ex = cx + lx * image.Width, ey = cy + ly * image.Width;
            float r = pen * 1.6f;
            g.FillEllipse(dot, cx - r, cy - r, 2 * r, 2 * r);
            if (MathF.Abs(ex - cx) + MathF.Abs(ey - cy) < pen * 3) continue;   // all but still
            g.DrawLine(shadow, cx, cy, ex, ey);
            g.DrawLine(arrow, cx, cy, ex, ey);
        }
        _map.Invalidate();
    }

    /// <summary>A plate's tint, shared by the Plates view and Arrange: golden-ratio hues, so neighbours differ.</summary>
    private static int PlateTint(int plate, int alpha)
    {
        double hue = plate * 0.618 % 1.0;
        int r = (int)(120 + 90 * Math.Sin(hue * 6.28)), g = (int)(120 + 90 * Math.Sin(hue * 6.28 + 2)), b = (int)(120 + 90 * Math.Sin(hue * 6.28 + 4));
        return (alpha << 24) | (r << 16) | (g << 8) | b;
    }

    // ================================================================ replay

    private bool _replaying;

    private void StopReplay()
    {
        if (!_replaying) return;
        _replaying = false;
        SyncControls();
    }

    private void ToggleReplay()
    {
        if (_replaying) { StopReplay(); return; }
        if (_replayAt < 0 || _replayAt >= _frames.Count - 1) _replayAt = 0;
        _replaying = true;
        SyncControls();
    }

    private void Tick()
    {
        ForecastTick();
        if (MouseButtons == MouseButtons.None) CatchUpAfterGesture();
        if (_running)
        {
            if (!_watching || _frameDrawing) return;
            PlateFrame? frame; (int X, int Y) roll; int count;
            lock (_frames) { frame = _liveFrame; roll = _liveRoll; _liveFrame = null; count = _frames.Count; }
            if (frame is null) return;
            DrawFrame(frame, roll, live: true);
            // The slider follows the run, so Pause leaves it at the world's step.
            _scrub.Maximum = Math.Max(0, count - 1);
            _scrub.Value = _scrub.Maximum;
            _replayAt = _scrub.Maximum;
            return;
        }
        if (!_replaying || _frameDrawing || _frames.Count == 0) return;
        _scrub.Maximum = _frames.Count - 1;
        _scrub.Value = Math.Clamp(_replayAt, 0, _frames.Count - 1);
        DrawFrame(_frames[_replayAt], _roll, live: false);
        _replayAt++;
        if (_replayAt >= _frames.Count)
        {
            _replaying = false;
            _replayAt = _frames.Count - 1;
            SyncControls();
            RedrawFinal();
        }
    }

    // ================================================================ log, stats, chips

    private string _logBody = "";

    /// <summary>
    /// While a run goes, the log, the counts and the CK3 chips still describe the last finished
    /// world: they are greyed and say so, and come back when the new world is measured.
    /// </summary>
    private void ShowStale()
    {
        bool stale = _running;
        _log.Text = _logBody.Length == 0 ? "" : (stale ? "What happened in the last run" : "What happened") + "\n" + _logBody;
        _log.ForeColor = _stats.ForeColor = stale ? Theme.TextDim : Theme.Text;
        foreach (Control c in _chips.Controls)
            c.ForeColor = stale ? Theme.TextFaint : c.Tag is Color color ? color : Theme.Text;
    }

    private void ShowLog()
    {
        if (_sim is null) { _logBody = ""; _log.Text = ""; _stats.Text = ""; return; }
        var lines = new List<string>();
        var seen = new Dictionary<string, (int Step, int Count)>();
        foreach (var e in _sim.Events)
            seen[e.Text] = seen.TryGetValue(e.Text, out var had) ? (had.Step, had.Count + 1) : (e.Step, 1);
        foreach (var (text, (step, count)) in seen.OrderBy(kv => kv.Value.Step).Take(7))
            lines.Add($"Step {step,4}   {text}{(count > 1 ? $" ({count} times)" : "")}");
        _logBody = string.Join("\n", lines);
        ShowStale();

        int platesNow = _sim.PlatesToday();
        int collisions = _sim.Events.Count(e => e.Text.StartsWith("Two continents collide", StringComparison.Ordinal));
        int welds = _sim.Events.Count(e => e.Text.StartsWith("Two continents weld", StringComparison.Ordinal));
        int rifts = _sim.Events.Count(e => e.Text.StartsWith("The largest continent rifts", StringComparison.Ordinal));
        _stats.Text = $"{platesNow} plates today\n{collisions} collisions, {welds} welded\n{rifts} rifts\n{_sim.StepsRun} steps of drift";
    }

    private sealed record Fit(float Land, float Peak, int Shallow, float EdgeLand, bool Fitted, bool Cleared);

    private static Fit Measure(HeightField field, HeightPipeline pipeline)
    {
        float sea = Ck3.SeaLevelNormalised, step = 1f / 255f;
        int land = 0, shallow = 0, edge = 0, edgeCount = 0;
        float peak = 0f;
        int w = field.Width, h = field.Height;
        for (int i = 0; i < field.Data.Length; i++)
        {
            float v = field.Data[i];
            if (v > sea) { land++; peak = MathF.Max(peak, v); }
            else if (v > sea - 3 * step) shallow++;
            int x = i % w, y = i / w;
            if (x == 0 || y == 0 || x == w - 1 || y == h - 1) { edgeCount++; if (v > sea) edge++; }
        }
        bool fitted = pipeline.Stages.Any(s => s is Ck3FitStage && s.Enabled);
        bool cleared = pipeline.Stages.Any(s => s is TinyIslandStage && s.Enabled);
        return new Fit((float)land / field.Data.Length, peak * 255f, shallow, (float)edge / Math.Max(1, edgeCount), fitted, cleared);
    }

    private void ShowChips(Fit fit)
    {
        _chips.SuspendLayout();
        foreach (Control c in _chips.Controls) c.Dispose();
        _chips.Controls.Clear();
        _chips.Controls.Add(MakeLabel("Fitted for CK3", Strong, Theme.Text));
        Chip("Sea level 19/255", Ok, "Water sits at CK3's waterline; land starts one step above it.");
        Chip(fit.Shallow == 0 ? "No shallows at the shore" : $"{fit.Shallow} shallow pixels", fit.Shallow == 0 ? Ok : Warn,
            "Nothing sits just under the waterline, where CK3 draws water as wet ground.");
        Chip(fit.Fitted ? "Heights matched to the map types" : "Heights not fitted", fit.Fitted ? Ok : Warn,
            "Land heights are spread like the shipped map types, so terrain, impassables and snow come out as tuned.");
        Chip(fit.Cleared ? "Tiny islands cleared" : "Tiny islands kept", fit.Cleared ? Ok : Warn, "Specks too small for a province are sunk.");
        Chip($"Land {fit.Land * 100:0}%  ·  peaks {fit.Peak:0}/255", Ok, "Measured on this preview.");
        bool touches = fit.EdgeLand > 0.002f;
        Chip(touches ? "Land reaches the map edge" : _edit.Edges == QuickMapEdges.SeaEastWest ? "Sea east and west" : "Sea at every edge",
            touches ? Warn : Ok, touches ? "CK3 shows the map ending in a cliff where land meets the edge." : "The sea closes the map border.");
        ShowStale();
        _chips.ResumeLayout();
        _chips.Parent?.PerformLayout();
    }

    private void Chip(string text, Color color, string tip)
    {
        var chip = MakeLabel(text, Small, color);
        chip.Tag = color;
        chip.Padding = Dpi.Pad(8, 3, 8, 3);
        chip.Margin = Dpi.Pad(6, 2, 0, 2);
        chip.BackColor = Theme.Surface;
        chip.BorderStyle = BorderStyle.FixedSingle;
        _tips.SetToolTip(chip, tip);
        _chips.Controls.Add(chip);
    }

    // ================================================================ for tools/TectonicWindowChecks

    /// <summary>Whether a run, a redraw or the replay is still going.</summary>
    internal bool Busy => _running || _map.Sliding || _finalDrawing || _frameDrawing || _replaying
                          || (_arranging && (_forecastDirty || _forecastBusy));
    /// <summary>The last live frame, the finished world replacing it, and how far the frame was slid (in map widths and heights).</summary>
    internal event Action<Bitmap, Bitmap, PointF>? HandedOver;
    internal int FrameCount => _frames.Count;
    internal bool HasPreview => _map.Image is not null;
    internal bool PendingRun => Pending;

    /// <summary>Moves a dial as a drag would: the dial's own change handler runs.</summary>
    internal void SetDial(string label, int value)
    {
        var dial = _storyDials.Concat(_landDials).First(d => d.Label == label);
        dial.Slider.Value = value;
        dial.Slider.RaiseChanged();
    }

    internal void RunNow() => RunPlates();
    internal void KeepRunningNow() => _keep.PerformClick();
    internal void PauseNow() => _keep.PerformClick();
    internal int WorldStep => _sim?.StepsRun ?? -1;
    internal IReadOnlyList<int> FrameSteps { get { lock (_frames) return _frames.Select(f => f.Step).ToList(); } }

    /// <summary>Scrubs to the frame at a step and presses Use this moment, as a user would.</summary>
    internal void UseStep(int step)
    {
        int index;
        lock (_frames) index = _frames.FindIndex(f => f.Step == step);
        _scrub.Value = index;
        _scrub.RaiseChanged();
        _useMoment.PerformClick();
    }

    /// <summary>Whether the world taken equals a run made straight to its step, which is what a regenerate makes.</summary>
    internal bool MatchesStraightRun()
    {
        if (_sim is null || SimSettings(_run) is not { } settings) return false;
        var straight = new PlateSim(settings with { Steps = _sim.StepsRun });
        straight.Run();
        return straight.Crust.AsSpan().SequenceEqual(_sim.Crust) && straight.Oro.AsSpan().SequenceEqual(_sim.Oro)
               && straight.Owner.AsSpan().SequenceEqual(_sim.Owner);
    }
    internal bool PlatesDialEnabled => _platesDial?.Slider.Enabled ?? false;
    internal string? EditLayout => _edit.Layout;
    internal void UndoNow() => UndoLayout();
    internal void RedoNow() => RedoLayout();
    internal void DiscardNow() => _arrangedDiscard.PerformClick();
    internal void PressKey(Keys key) { var m = new Message(); ProcessCmdKey(ref m, key); }
    internal void SetView(string name) => _viewButtons[Enum.Parse<View>(name)].PerformClick();
    /// <summary>Drags the replay slider to a frame, as a user would.</summary>
    internal void ScrubTo(int index) { _scrub.Value = index; _scrub.RaiseChanged(); }
    /// <summary>What the map shows: a frame's step (-1 for the finished world), and the view it was drawn in.</summary>
    internal (int Step, string View) Showing => (_shownStep, _shownView.ToString());
    internal string ScrubText => _scrubLabel.Text;
    internal void Reroll() => _reroll.PerformClick();
    internal void ResetToDefaults() => _reset.PerformClick();

    // ================================================================ window

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Theme.ApplyTitleBar(this);
        // Opening plays the world forming: the run is cached, but its frames are not.
        RunPlates();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // The page's seed or relief may have moved while this window was in the background.
        var choices = _page.Choices;
        if (choices.Seed != _seed || choices.Relief != _relief)
        {
            _seed = choices.Seed;
            _relief = choices.Relief;
            SyncControls();
            RunPlates();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _stopCts?.Cancel();
        _drawCts?.Cancel();
        _tick.Stop();
        base.OnFormClosing(e);
    }

    /// <summary>
    /// Keys: F5 or Ctrl+Enter runs the plates; Space pauses a run or plays the replay; Ctrl+Z and
    /// Ctrl+Y step through changes to the start; in Arrange, Delete removes the selected plate and
    /// Escape leaves Arrange (elsewhere it closes the window).
    /// </summary>
    protected override bool ProcessCmdKey(ref Message message, Keys key)
    {
        switch (key)
        {
            case Keys.Escape when _drag is not null:
                CancelDrag();
                return true;
            case Keys.Escape when _arranging:
                StopArranging();
                return true;
            case Keys.Escape:
                Close();
                return true;
            case Keys.F5:
            case Keys.Control | Keys.Enter:
                if (!_running) RunPlates();
                return true;
            case Keys.Control | Keys.Z when CanUndoLayout:
                UndoLayout();
                return true;
            case Keys.Control | Keys.Y when CanRedoLayout:
            case Keys.Control | Keys.Shift | Keys.Z when CanRedoLayout:
                RedoLayout();
                return true;
            case Keys.Delete when _arranging:
                RemoveSelected();
                return true;
            // Space on a focused button or box presses it, as usual; anywhere else it drives the run.
            case Keys.Space when ActiveControl is not ButtonBase:
                if (_running) { if (_watching) Pause(); }
                else if (!_arranging && _frames.Count > 1) ToggleReplay();
                return true;
        }
        return base.ProcessCmdKey(ref message, key);
    }

    // ================================================================ parts

    /// <summary>A dial: its name, a plain readout, and the slider.</summary>
    private sealed class Dial : Panel
    {
        public readonly MixSlider Slider;
        public readonly Func<QuickTectonics, int> Get;
        public readonly string Label;
        private readonly Label _name;
        private readonly Label _readout;
        private readonly Func<int, string> _words;

        /// <summary>A double-click on the dial's name: back to its default.</summary>
        public event Action? ResetRequested;
        public Label NameLabel => _name;

        public Dial(string label, int min, int max, Func<QuickTectonics, int> get, Action<QuickTectonics, int> set,
            Func<int, string> readout)
        {
            Get = get;
            Label = label;
            _words = readout;
            BackColor = Theme.Surface;
            _name = MakeLabel(label, Body, Theme.Text);
            _readout = MakeLabel("", Small, Theme.Accent);
            Slider = new MixSlider { Minimum = min, Maximum = max, AccessibleName = label, Name = "tectonic-" + label.Replace(' ', '-').ToLowerInvariant() };
            _name.DoubleClick += (_, _) => ResetRequested?.Invoke();
            Controls.AddRange([_name, _readout, Slider]);
        }

        public int PreferredHeight => _name.PreferredHeight + Dpi.S(24);

        public void SetReadout(string text) { _readout.Text = text; PerformLayout(); }

        public void Show(QuickTectonics t, Color readoutColor, bool enabled = true)
        {
            int v = Get(t);
            if (Slider.Value != v) Slider.Value = v;
            Slider.Enabled = enabled;
            _readout.Text = _words(v);
            _readout.ForeColor = enabled ? readoutColor : Theme.TextDim;
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            _name.Location = new Point(0, 0);
            _readout.Location = new Point(ClientSize.Width - _readout.PreferredWidth, (_name.PreferredHeight - _readout.PreferredHeight) / 2);
            Slider.Bounds = new Rectangle(0, _name.PreferredHeight + Dpi.S(2), ClientSize.Width, Dpi.S(20));
        }
    }

    /// <summary>The preview: the map fitted to the box, with the run's notes over it.</summary>
    private sealed class MapView : Control
    {
        private Bitmap? _image;
        private readonly LinkLabel _run = new() { Text = "run the plates", AutoSize = true, LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent, BackColor = Color.Transparent, Visible = false };

        public event Action? Pending;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string? Overlay { get => _overlay; set { _overlay = value; Invalidate(); } }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string? PendingNote { get => _pending; set { _pending = value; _run.Visible = value is not null; Invalidate(); PerformLayout(); } }
        public Bitmap? Image => _image;

        /// <summary>Drawn over the map after it: Arrange mode's handles and arrows.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Action<Graphics, Rectangle>? Decorate { get; set; }
        private string? _overlay, _pending;

        public MapView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Dark ? Color.FromArgb(16, 21, 28) : Color.FromArgb(220, 227, 234);
            _run.LinkClicked += (_, _) => Pending?.Invoke();
            _run.Font = Small;
            _slide.Tick += (_, _) => SlideTick();
            Controls.Add(_run);
        }

        public void SetImage(Bitmap image)
        {
            var old = _image;
            _image = image;
            old?.Dispose();
            EndSlide();
            Invalidate();
        }

        private const int SlideMs = 1100;
        private readonly System.Windows.Forms.Timer _slide = new() { Interval = 15 };
        private readonly System.Diagnostics.Stopwatch _slideClock = new();
        private Bitmap? _slideFrom;   // the picture being left, while a slide goes
        private PointF _slideBy;

        public bool Sliding => _slideFrom is not null;

        /// <summary>
        /// Replaces the picture with one of the same world moved by <paramref name="by"/> (in map
        /// widths and heights, wrapping round the edges): the two move together, the new one fading
        /// in over the old, so every place can be followed to where it ends up.
        /// </summary>
        public void SlideTo(Bitmap image, PointF by)
        {
            EndSlide();
            if (_image is null || by.IsEmpty) { SetImage(image); return; }
            _slideFrom = _image;
            _image = image;
            _slideBy = by;
            _slideClock.Restart();
            _slide.Start();
            Invalidate();
        }

        private void EndSlide()
        {
            _slide.Stop();
            _slideFrom?.Dispose();
            _slideFrom = null;
        }

        private void SlideTick()
        {
            if (_slideClock.ElapsedMilliseconds >= SlideMs) EndSlide();
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { EndSlide(); _slide.Dispose(); }
            base.Dispose(disposing);
        }

        private void DrawMap(Graphics g, Bitmap image)
        {
            if (_slideFrom is null) { g.DrawImage(image, ClientRectangle); return; }
            float t = Math.Min(1f, _slideClock.ElapsedMilliseconds / (float)SlideMs);
            float eased = t * t * (3 - 2 * t);
            DrawWrapped(g, _slideFrom, _slideBy.X * eased, _slideBy.Y * eased, 1f);
            DrawWrapped(g, image, _slideBy.X * (eased - 1), _slideBy.Y * (eased - 1), eased);
        }

        private void DrawWrapped(Graphics g, Bitmap image, float offsetX, float offsetY, float alpha)
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            if (w < 1 || h < 1) return;
            int dx = (int)MathF.Round(offsetX * w), dy = (int)MathF.Round(offsetY * h);
            // Tiled sampling, so the copies meet without a pale line between them.
            using var wrap = new System.Drawing.Imaging.ImageAttributes();
            wrap.SetWrapMode(WrapMode.Tile);
            wrap.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha });
            for (int y = dy > 0 ? dy - h : dy; y < h; y += h)
                for (int x = dx > 0 ? dx - w : dx; x < w; x += w)
                    g.DrawImage(image, new Rectangle(x, y, w, h), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, wrap);
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            if (_pending is null) return;
            _run.Font = Small;
            int boxH = TextRenderer.MeasureText(_pending, Small).Height + Dpi.S(10);
            _run.Location = new Point(ClientSize.Width - Dpi.S(16) - _run.PreferredWidth, Dpi.S(10) + (boxH - _run.PreferredHeight) / 2);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (_image is not null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                DrawMap(g, _image);
            }
            using var border = new Pen(Theme.Border);
            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            if (Sliding) Note(g, "Moving the map so its edges fall in open sea", left: true, Theme.Border);
            else if (_overlay is not null) Note(g, _overlay, left: true, Theme.Border);
            // Room at the right of the note for the link, which is a control laid over it.
            if (_pending is not null) Note(g, _pending, left: false, Theme.NoticeBorder, room: _run.PreferredWidth + Dpi.S(8));
            Decorate?.Invoke(g, ClientRectangle);
        }

        private void Note(Graphics g, string text, bool left, Color edge, int room = 0)
        {
            var size = TextRenderer.MeasureText(text, Small);
            int boxW = size.Width + Dpi.S(12) + room;
            var box = new Rectangle(left ? Dpi.S(10) : Width - boxW - Dpi.S(10), Dpi.S(10), boxW, size.Height + Dpi.S(10));
            using var fill = new SolidBrush(Color.FromArgb(215, Theme.Surface));
            using var pen = new Pen(edge);
            g.FillRectangle(fill, box);
            g.DrawRectangle(pen, box);
            TextRenderer.DrawText(g, text, Small, new Point(box.X + Dpi.S(6), box.Y + Dpi.S(5)), Theme.Text);
        }
    }
}
