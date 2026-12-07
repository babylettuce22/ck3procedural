using static Ck3MapGen.AppGUI.LaunchUi;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The Cultures &amp; faiths step's religions: how many faiths, how they gather into religions, how
/// many are organised or have a head, how many worship one god, and whether there are sees
/// (<see cref="QuickReligion"/>). Opened from the "Religion" link beside the Cultures &amp; faiths
/// heading while the peoples are invented; edits a copy of the page's choice, which the page takes
/// back on Done.
///
/// Laid out like <see cref="GovernmentsDialog"/>, but each row has its own steps (Few / Normal /
/// Many for a count, None to All for a share, Off / On for the sees), and its line of explanation
/// sits under its name rather than only in a tooltip. A row that means nothing given another
/// (heads of faith with every faith unreformed) greys out and says why on hover.
/// </summary>
internal sealed class ReligionDialog : QuickDialog
{
    private readonly QuickReligion _religion;
    private readonly QuickGovernments? _governments;
    private readonly List<(QuickReligion.Row Row, Line Line)> _rows = [];
    private readonly Label _note = MakeLabel("", Small, Theme.TextDim, wrap: true);
    private readonly ToolTip _tips = new WrappingToolTip { InitialDelay = 400 };

    /// <summary>The choice as the dialog left it. Read it after Done.</summary>
    public QuickReligion Religion => _religion;

    public ReligionDialog(QuickReligion religion, QuickGovernments? governments)
        : base("Religion", "religion",
            "The shape of the world's faiths. Each step moves the odds rather than setting exact counts, and "
            + "how many faiths are organised also follows the era: an early world has more tribal land.",
            inner: 640)
    {
        _religion = religion.Clone();
        _governments = governments;

        foreach (var row in QuickReligion.Rows)
        {
            var line = new Line(row);
            foreach (var (step, button) in line.Buttons)
            {
                button.Click += (_, _) =>
                {
                    row.Set(_religion, step.Level);
                    Describe();
                };
                _tips.SetToolTip(button, step.Tip);
            }
            line.AddTo(Sheet);
            _rows.Add((row, line));
        }

        ResetLink.Text = "Reset to the generator's own";
        Sheet.Controls.Add(_note);

        Describe();
    }

    protected override void ResetContent()
    {
        foreach (var (row, _) in _rows) row.Set(_religion, QuickLevel.Normal);
        Describe();
    }

    /// <summary>Every row's buttons, greying and the note, from the choice as it stands.</summary>
    private void Describe()
    {
        foreach (var (row, line) in _rows)
        {
            bool available = _religion.IsAvailable(row);
            var chosen = row.Get(_religion);
            foreach (var (step, button) in line.Buttons)
            {
                button.Enabled = available;
                Theme.StyleSegment(button, step.Level == chosen);
            }
            line.Name.ForeColor = available ? Theme.Text : Theme.TextFaint;
            _tips.SetToolTip(line.Name, available ? "" : $"Needs {row.Needs}: with every faith unreformed there are none.");
        }

        // What this does to the governments step, so a choice here is not a surprise later.
        var notes = new List<string>();
        bool noChurch = _religion.Organised == QuickLevel.None;
        if (noChurch || _religion.Heads == QuickLevel.None)
            notes.Add("Without heads of faith there are no landed heads, so fewer theocracies.");
        if ((noChurch || _religion.Sees == QuickLevel.None) && _governments?.Theocracy == QuickAmount.Common)
            notes.Add("Without sees there are no prince-bishops, so Common theocracy in Governments has little to work with.");
        notes.Add("Faiths can still reform, split and spread in play.");
        _note.Text = string.Join(" ", notes);

        Relayout();
    }

    protected override int ArrangeContent(int x, int y, int w)
    {
        foreach (var (_, line) in _rows) y = line.Arrange(this, x, y, w) + S(6);
        y += S(8);
        return y + StepPanel.Place(_note, x, y, w) + S(16);
    }

    /// <summary>One row: its name with a line of explanation under it, and its steps as a segmented track.</summary>
    private sealed class Line
    {
        public readonly Label Name;
        public readonly Label Hint;
        public readonly List<(QuickReligion.Step Step, Theme.SegmentButton Button)> Buttons = [];
        public readonly FlowLayoutPanel Track;

        public Line(QuickReligion.Row row)
        {
            Name = MakeLabel(row.Name, Body, Theme.Text);
            Hint = MakeLabel(row.Hint, Small, Theme.TextDim, wrap: true);
            foreach (var step in row.Steps)
                Buttons.Add((step, new Theme.SegmentButton
                {
                    Text = step.Text, Name = $"religion-{row.Key}-{step.Level}",
                    AccessibleName = $"{row.Name}: {step.Text}",
                    AccessibleDescription = step.Tip,
                }));
            Track = Theme.MakeSegmented(Buttons.Select(b => b.Button));
            Track.Margin = new Padding(0);
            Track.AutoSize = false;
        }

        public void AddTo(Control host) => host.Controls.AddRange([Name, Hint, Track]);

        /// <summary>Lays the row out at <paramref name="y"/> and returns where the next one starts.</summary>
        public int Arrange(Control host, int x, int y, int w)
        {
            int S(int logical) => LaunchUi.S(host, logical);
            // The text column leaves room for the widest track (five steps) on every row, so it
            // is the same width throughout; each track sits at the right edge.
            int each = S(58), buttonH = S(24);
            int trackW = each * 5 + S(4), trackH = buttonH + S(4);
            int textW = w - trackW - S(16);

            Name.Location = new Point(x, y);
            int textH = Name.PreferredHeight + S(2);
            textH += StepPanel.Place(Hint, x, y + textH, textW);
            int height = Math.Max(textH, trackH);

            int ownW = each * Buttons.Count + S(4);
            foreach (var (_, button) in Buttons) button.Size = new Size(each, buttonH);
            Track.Bounds = new Rectangle(x + w - ownW, y + (height - trackH) / 2, ownW, trackH);
            return y + height;
        }
    }
}
