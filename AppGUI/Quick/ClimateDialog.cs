using static Ck3MapGen.AppGUI.LaunchUi;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The world step's climate details: four rows of three steps each (<see cref="QuickClimateLean"/>),
/// laid over the latitudes the climate cards choose. Opened from the link beside the Climate
/// heading; edits a copy, which the page takes back on Done. Laid out like the governments dialog.
/// </summary>
internal sealed class ClimateDialog : QuickDialog
{
    private readonly QuickClimateLean _lean;
    private readonly List<(QuickClimateLean.Row Row, Line Line)> _rows = [];
    private readonly ToolTip _tips = new WrappingToolTip { InitialDelay = 400 };

    /// <summary>The choice as the dialog left it. Read it after Done.</summary>
    public QuickClimateLean Lean => _lean;

    public ClimateDialog(QuickClimateLean lean)
        : base("Climate details", "climate",
            "How the climate leans, on top of the latitudes the map spans. Normal is Earth's. "
            + "Mountains, coasts and distance from the sea still decide what each place gets.")
    {
        _lean = lean.Clone();

        foreach (var row in QuickClimateLean.Rows)
        {
            var line = new Line(row);
            foreach (var (step, button) in line.Buttons)
            {
                button.Click += (_, _) =>
                {
                    row.Set(_lean, step);
                    Describe();
                };
                _tips.SetToolTip(button, row.Tip(step));
            }
            Sheet.Controls.AddRange([line.Name, line.Hint, line.Track]);
            _rows.Add((row, line));
        }

        ResetLink.Text = "Reset to normal";
        Describe();
    }

    protected override void ResetContent()
    {
        foreach (var (row, _) in _rows) row.Set(_lean, QuickLean.Normal);
        Describe();
    }

    private void Describe()
    {
        foreach (var (row, line) in _rows)
            foreach (var (step, button) in line.Buttons)
                Theme.StyleSegment(button, step == row.Get(_lean));
        Relayout();
    }

    protected override int ArrangeContent(int x, int y, int w)
    {
        foreach (var (_, line) in _rows) y = line.Arrange(this, x, y, w) + S(12);
        return y + S(4);
    }

    /// <summary>One row: its name and what it decides on the left, the three steps on the right.</summary>
    private sealed class Line
    {
        public readonly Label Name;
        public readonly Label Hint;
        public readonly Dictionary<QuickLean, Theme.SegmentButton> Buttons = [];
        public readonly FlowLayoutPanel Track;

        public Line(QuickClimateLean.Row row)
        {
            Name = MakeLabel(row.Name, Body, Theme.Text);
            Hint = MakeLabel(row.Hint, Small, Theme.TextDim, wrap: true);
            foreach (var step in Enum.GetValues<QuickLean>())
                Buttons[step] = new Theme.SegmentButton
                {
                    Text = row.Label(step), Name = $"climate-{row.Key}-{step}",
                    AccessibleName = $"{row.Name}: {row.Label(step)}",
                };
            Track = Theme.MakeSegmented(Buttons.Values);
            Track.Margin = new Padding(0);
            Track.AutoSize = false;
        }

        /// <summary>Lays the row out at <paramref name="y"/> and returns where it ends.</summary>
        public int Arrange(Control host, int x, int y, int w)
        {
            int S(int logical) => LaunchUi.S(host, logical);
            int each = S(66), buttonH = S(24);
            int trackW = each * Buttons.Count + S(4), trackH = buttonH + S(4);
            int textW = w - trackW - S(16);

            Name.Location = new Point(x, y);
            int hintY = y + Name.PreferredHeight + S(1);
            int bottom = hintY + StepPanel.Place(Hint, x, hintY, textW);

            foreach (var button in Buttons.Values) button.Size = new Size(each, buttonH);
            Track.Bounds = new Rectangle(x + w - trackW, y + (bottom - y - trackH) / 2, trackW, trackH);
            return bottom;
        }
    }
}
