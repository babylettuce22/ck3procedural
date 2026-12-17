using Ck3MapGen.MapGen;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// Painting on an opened world's map: on the Cultures and Faiths views a brush loaded with one
/// culture or faith, dragged across counties. Each county touched is an ordinary edit to its
/// provinces' fields (<see cref="LoadedWorldView.Paint"/>), so a stroke is saved, reverted, checked
/// and carried over like any other, and the map redraws as it goes.
///
/// The brush lives in the legend bar, which those views otherwise leave empty. With Paint on, the
/// left button paints and the middle button pans (<see cref="ImageView.Interaction.Paint"/>); with
/// it off the view is the click-to-inspect it always was.
/// </summary>
public sealed partial class MainForm
{
    private bool _paintOn;

    /// <summary>The value each field's brush was last loaded with, so switching views keeps both.</summary>
    private readonly Dictionary<string, string> _paintValue = [];

    private PointF? _paintFrom;
    private Title? _paintLast;
    private int _painted;

    private void WireLoadedPaint()
    {
        _viewer.StrokeBegan += p =>
        {
            _paintFrom = null; _paintLast = null; _painted = 0;
            if (_loadedWorld is { } world) world.PendingRuler = Brush is (LoadedWorldView.HolderField, var ruler) ? ruler : null;
            PaintTo(p);
        };
        _viewer.StrokeMoved += PaintTo;
        _viewer.StrokeEnded += () =>
        {
            int painted = _painted;
            _paintFrom = null;
            if (painted == 0 || _loadedWorld is null) return;
            if (_loadedWorld.PendingWild.Count > 0) { EndWildStroke(); return; }
            if (_loadedWorld.PendingRealm.Count > 0) { EndRealmStroke(); return; }
            // Everything an edit refreshes: the pending bar, the inspectors, the other views.
            string what = (_legendBar.Controls["loadedPaintValue"] as ComboBox)?.SelectedItem is PaintChoice choice ? choice.Label : "";
            if (what.IndexOf("  [", StringComparison.Ordinal) is > 0 and var cut) what = what[..cut];
            LoadedEditsChanged(what.Length > 0 ? $"Painted {what} over {Places(painted)}" : $"Painted {Places(painted)}");
            _status.Text = $"Painted {Places(painted)}";
        };

        // The right button loads the brush with whatever is under it, so matching a neighbour is
        // one click on the neighbour rather than a hunt through the list for its name.
        _viewer.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || _busy || _loadedWorld is not { } loaded) return;
            if (LoadedWorldView.PaintField(_view) is not { } field) return;
            var at = _viewer.ToImagePoint(e.Location);
            if (loaded.PaintedAt(field, OnLoadedGrid(new Point((int)at.X, (int)at.Y))) is not { } value) return;
            if (value == "wilderness_holding") value = LoadedWorldView.WildBrush;
            if (_legendBar.Controls["loadedPaintValue"] is not ComboBox pick) return;
            var choice = pick.Items.OfType<PaintChoice>().FirstOrDefault(c => c.Key == value);
            if (choice is null) return;
            pick.SelectedItem = choice;
            _status.Text = $"Brush: {choice.Label}";
        };
    }

    /// <summary>The brush for the view on show, or null when it is not a painted view, Paint is off, or nothing is loaded in it.</summary>
    private (string Field, string Value)? Brush
    {
        get
        {
            if (_loadedWorld is null || !_paintOn) return null;
            string? painted = LoadedWorldView.PaintField(_view);
            return painted is not null && _paintValue.TryGetValue(painted, out string? value) ? (painted, value) : null;
        }
    }

    /// <summary>
    /// Puts the brush controls in the legend bar for a painted view and sets the viewer to match.
    /// Called whenever a loaded view is shown, after the legend is rebuilt.
    /// </summary>
    private void ShowLoadedPaint()
    {
        string? field = _loadedWorld is null ? null : LoadedWorldView.PaintField(_view);
        _viewer.Mode = ImageView.Interaction.Pan;
        if (field is null || _loadedWorld is not { } loaded) return;

        var choices = loaded.PaintChoices(field);
        if (choices.Count == 0) return;
        if (!_paintValue.TryGetValue(field, out string? kept) || choices.All(c => c.Key != kept)) _paintValue[field] = choices[0].Key;
        if (Brush is not null)
        {
            _viewer.Mode = ImageView.Interaction.Paint;
            _viewer.Cursor = Cursors.Cross;
        }

        var toggle = new CheckBox
        {
            Name = "loadedPaintToggle",
            Text = "Paint",
            Appearance = Appearance.Button,
            FlatStyle = FlatStyle.Flat,
            AutoSize = true,
            Checked = _paintOn,
            Font = Theme.Ui,
            ForeColor = _paintOn ? Theme.AccentText : Theme.Text,
            BackColor = Theme.Surface,
            Margin = Dpi.Pad(8, 0, 6, 0),
        };
        // A flat button-style check box paints its checked state from here, not from BackColor.
        toggle.FlatAppearance.CheckedBackColor = Theme.Accent;
        toggle.FlatAppearance.BorderColor = _paintOn ? Theme.Accent : Theme.Border;
        var pick = new ComboBox
        {
            Name = "loadedPaintValue",
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Width = Dpi.S(220),
            Font = Theme.Ui,
            ForeColor = Theme.Text,
            // A shade off the bar it sits on: a flat list has no border to mark it out otherwise.
            BackColor = Theme.Background,
            Margin = Dpi.Pad(0, 1, 8, 0),
            DisplayMember = nameof(PaintChoice.Label),
        };
        foreach (var (key, label) in choices) pick.Items.Add(new PaintChoice(key, label));
        pick.SelectedIndex = Math.Max(0, choices.ToList().FindIndex(c => c.Key == _paintValue[field]));

        var hint = new Label
        {
            Text = field == LoadedWorldView.HolderField
                ? _paintOn
                    ? "Drag across counties to give them to this ruler · right-click picks up a county's holder · middle button pans"
                    : "Turn on to paint counties into a ruler's realm"
                : _paintOn
                ? field == "holding"
                    ? "Drag across baronies · right-click picks one up · a county's first barony is its capital · Wilderness takes whole counties · middle button pans"
                    : $"Drag across counties to give them this {(field == "culture" ? "culture" : "faith")} · right-click picks one up · middle button pans"
                : field == "holding" ? "Turn on to paint holdings, barony by barony"
                : $"Turn on to paint a {(field == "culture" ? "culture" : "faith")} across counties",
            AutoSize = true,
            Font = Theme.Ui,
            ForeColor = Theme.TextDim,
            Margin = Dpi.Pad(0, 4, 0, 0),
        };

        toggle.CheckedChanged += (_, _) =>
        {
            _paintOn = toggle.Checked;
            // Rebuilt rather than patched: the hint, the button's shade and the viewer's mode all follow.
            Post(() => { if (_loadedWorld is not null) SelectLoadedView(_view); });
        };
        pick.SelectedIndexChanged += (_, _) =>
        {
            if (pick.SelectedItem is PaintChoice choice) _paintValue[field] = choice.Key;
        };

        // Under a legend the brush gets a line of its own, rather than trailing off the key's last row.
        if (_legendBar.Controls.Count > 0) _legendBar.SetFlowBreak(_legendBar.Controls[^1], true);
        _legendBar.Controls.Add(toggle);
        _legendBar.Controls.Add(pick);
        _legendBar.Controls.Add(hint);
        _legendBar.Visible = true;
    }

    private sealed record PaintChoice(string Key, string Label);

    /// <summary>
    /// Carries the stroke on to <paramref name="point"/> (a pixel of the view on show), painting
    /// every county the line from the last point crosses, so a fast drag skips none.
    /// </summary>
    private void PaintTo(PointF point)
    {
        if (_loadedWorld is not { } loaded || Brush is not var (field, value) || _busy) return;

        var from = _paintFrom ?? point;
        _paintFrom = point;
        int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(point.X - from.X), Math.Abs(point.Y - from.Y))));
        bool changed = false;
        for (int i = 0; i <= steps; i++)
        {
            float t = (float)i / steps;
            var pixel = OnLoadedGrid(new Point((int)(from.X + (point.X - from.X) * t), (int)(from.Y + (point.Y - from.Y) * t)));
            bool wild = value == LoadedWorldView.WildBrush;
            if ((wild ? loaded.CountyAt(pixel) : loaded.PaintTarget(field, pixel)) is not { } county || ReferenceEquals(county, _paintLast)) continue;
            _paintLast = county;
            if (field == LoadedWorldView.HolderField)
            {
                // Gathered like wilderness: the stroke is one change when it ends (EndRealmStroke).
                if (loaded.World.Holders.GetValueOrDefault(county.Key) == value || !loaded.PendingRealm.Add(county.Key)) continue;
                _painted++;
                changed = true;
                continue;
            }
            if (wild)
            {
                // Gathered, not written: the stroke becomes one change when it ends (EndWildStroke).
                if (loaded.IsWild(county) || !loaded.PendingWild.Add(county.Key)) continue;
                _painted++;
                changed = true;
                continue;
            }
            try
            {
                if (!loaded.Paint(county, field, value)) continue;
            }
            catch (ArgumentException ex)
            {
                _status.Text = ex.Message;
                continue;
            }
            _painted++;
            changed = true;
        }
        if (!changed) return;

        // The view on show only, straight away; the rest waits for the stroke to end.
        if (_rendered.Remove(_view, out var old))
        {
            var fresh = loaded.Render(_view);
            _rendered[_view] = fresh;
            _viewer.SetImage(fresh);
            old.Dispose();
        }
        _status.Text = $"Painting · {Places(_painted)}";
    }

    /// <summary>
    /// The end of a wilderness stroke: every county it crossed turned wild in one structural
    /// change (holder, government, holdings, people), which is one undo step.
    /// </summary>
    /// <summary>The verification tool's answer to whether stranded people go, in place of asking.</summary>
    private bool? _wildAnswer;

    private void EndWildStroke()
    {
        if (_loadedWorld is not { } loaded) return;
        var counties = loaded.PendingWild.ToList();
        loaded.PendingWild.Clear();
        string label = $"Wilderness over {(counties.Count == 1 ? loaded.Titles.GetValueOrDefault(counties[0])?.Name ?? "1 county" : $"{counties.Count} counties")}";

        // Rulers the stroke leaves with nothing, and the families who live with them: kept, the
        // game leaves them standing about in the wilds as landless people, so they are offered
        // to be written out of the start.
        var people = new List<string>();
        var stranded = new List<string>();
        try
        {
            var probe = new Core.WorldSurgery(loaded.World);
            probe.MakeWild(counties);
            stranded = [.. probe.Stranded];
            people = [.. stranded.SelectMany(probe.Household).Distinct()];
        }
        catch (ArgumentException) { }   // the real run below says why
        bool remove = false;
        if (people.Count > 0)
        {
            var world = loaded.World;
            string names = string.Join(", ", stranded.Take(4).Select(r => world.Characters.GetValueOrDefault(r)?.Name ?? r)) + (stranded.Count > 4 ? $" and {stranded.Count - 4} more" : "");
            var take = new TaskDialogButton("Remove them");
            var leave = new TaskDialogButton("Leave them");
            var page = new TaskDialogPage
            {
                Caption = "Wilderness",
                Heading = stranded.Count == 1 ? $"{names} loses all their land" : $"{stranded.Count} rulers lose all their land",
                Text = (stranded.Count == 1 ? "" : names + ".\n\n")
                       + $"Left as they are, they and the {people.Count - stranded.Count} people who live with them (spouses, children and their families) "
                       + "start the game as landless people in the wilds. Remove them, and nobody lives there, as in wilderness the generator makes.\n\n"
                       + "Someone a title's past still names dies the day before the start instead of vanishing, so that past stays whole. Undo brings everyone back.",
                Icon = TaskDialogIcon.Information,
                Buttons = { take, leave },
                DefaultButton = take,
            };
            remove = _wildAnswer ?? TaskDialog.ShowDialog(this, page) == take;
        }

        if (!RunSurgery(label, s =>
            {
                s.MakeWild(counties);
                if (!remove) return;
                var (removed, died) = s.RemovePeople(people);
                s.Notes.Add($"{removed} people removed from the history and {died} dead the day before the start, so nobody is left living in the new wilds.");
            }))
        {
            // Refused: the stroke's grey is taken off again.
            _rendered.Remove(_view, out var old);
            old?.Dispose();
            SelectLoadedView(_view);
        }
    }

    /// <summary>The verification tool's answer to whether a ruler painted out of their last county hands their titles over, in place of asking.</summary>
    private bool? _realmAnswer;

    /// <summary>
    /// The end of a realm stroke: every county it crossed given to the brush's ruler in one
    /// structural change (holders, lieges, a wild county settled), which is one undo step.
    /// </summary>
    private void EndRealmStroke()
    {
        if (_loadedWorld is not { } loaded || loaded.PendingRuler is not { } ruler) return;
        var counties = loaded.PendingRealm.ToList();
        loaded.PendingRealm.Clear();
        loaded.PendingRuler = null;
        var world = loaded.World;
        string who = world.Characters.GetValueOrDefault(ruler)?.Name ?? ruler;
        string label = $"Gave {(counties.Count == 1 ? world.Titles.GetValueOrDefault(counties[0])?.Name ?? "1 county" : $"{counties.Count} counties")} to {who}";

        // Rulers the stroke leaves with a duchy or a kingdom and no county: the game will not start
        // them like that ("should hold at least one landed title"), so their titles are offered to
        // the brush's ruler, as a conquest would take them.
        var stranded = new List<string>();
        try
        {
            var probe = new Core.WorldSurgery(world);
            probe.Grant(counties, ruler);
            stranded = [.. probe.Stranded];
        }
        catch (ArgumentException) { }   // the real run below says why
        bool handOver = false;
        if (stranded.Count > 0)
        {
            string names = string.Join(", ", stranded.Take(4).Select(r => world.Characters.GetValueOrDefault(r)?.Name ?? r)) + (stranded.Count > 4 ? $" and {stranded.Count - 4} more" : "");
            var give = new TaskDialogButton($"Give their titles to {who}");
            var keep = new TaskDialogButton("Leave them");
            var page = new TaskDialogPage
            {
                Caption = "Realms",
                Heading = stranded.Count == 1 ? $"{names} loses their last county" : $"{stranded.Count} rulers lose their last county",
                Text = (stranded.Count == 1 ? "" : names + ".\n\n")
                       + $"Their higher titles have no land under them now, and CK3 won't start a ruler who holds no county or barony. "
                       + $"Give those titles to {who}, and their vassals come too. Leave them, and Check world will flag it until they get land again.\n\nUndo brings everything back.",
                Icon = TaskDialogIcon.Information,
                Buttons = { give, keep },
                DefaultButton = give,
            };
            handOver = _realmAnswer ?? TaskDialog.ShowDialog(this, page) == give;
        }

        if (!RunSurgery(label, s =>
            {
                s.Grant(counties, ruler);
                if (handOver) foreach (string lost in stranded) s.HandOver(lost, ruler);
            }))
        {
            // Refused: the stroke's colour is taken off again.
            _rendered.Remove(_view, out var old);
            old?.Dispose();
            SelectLoadedView(_view);
        }
    }

    /// <summary>A count of what the view on show paints by: baronies for holdings, counties otherwise.</summary>
    private string Places(int n) => (LoadedWorldView.PaintField(_view) == "holding" && Brush?.Value != LoadedWorldView.WildBrush)
        ? (n == 1 ? "1 barony" : $"{n} baronies")
        : (n == 1 ? "1 county" : $"{n} counties");
}
