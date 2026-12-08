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
        _viewer.StrokeBegan += p => { _paintFrom = null; _paintLast = null; _painted = 0; PaintTo(p); };
        _viewer.StrokeMoved += PaintTo;
        _viewer.StrokeEnded += () =>
        {
            int painted = _painted;
            _paintFrom = null;
            if (painted == 0 || _loadedWorld is null) return;
            // Everything an edit refreshes: the pending bar, the inspectors, the other views.
            LoadedEditsChanged();
            _status.Text = $"Painted {Places(painted)}";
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
        if (Brush is not null) _viewer.Mode = ImageView.Interaction.Paint;

        var toggle = new CheckBox
        {
            Name = "loadedPaintToggle",
            Text = "Paint",
            Appearance = Appearance.Button,
            FlatStyle = FlatStyle.Flat,
            AutoSize = true,
            Checked = _paintOn,
            Font = Theme.Ui,
            ForeColor = Theme.Text,
            BackColor = _paintOn ? Theme.AccentSoft : Theme.Surface,
            Margin = Dpi.Pad(8, 0, 6, 0),
        };
        var pick = new ComboBox
        {
            Name = "loadedPaintValue",
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Width = Dpi.S(220),
            Font = Theme.Ui,
            ForeColor = Theme.Text,
            BackColor = Theme.Surface,
            Margin = Dpi.Pad(0, 1, 8, 0),
            DisplayMember = nameof(PaintChoice.Label),
        };
        foreach (var (key, label) in choices) pick.Items.Add(new PaintChoice(key, label));
        pick.SelectedIndex = Math.Max(0, choices.ToList().FindIndex(c => c.Key == _paintValue[field]));

        var hint = new Label
        {
            Text = _paintOn
                ? field == "holding"
                    ? "Drag across baronies to put this there · the first barony of a county is its capital · middle button pans"
                    : $"Drag across counties to give them this {(field == "culture" ? "culture" : "faith")} · middle button pans"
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
            if (loaded.PaintTarget(field, pixel) is not { } county || ReferenceEquals(county, _paintLast)) continue;
            _paintLast = county;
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

    /// <summary>A count of what the view on show paints by: baronies for holdings, counties otherwise.</summary>
    private string Places(int n) => LoadedWorldView.PaintField(_view) == "holding"
        ? (n == 1 ? "1 barony" : $"{n} baronies")
        : (n == 1 ? "1 county" : $"{n} counties");
}
