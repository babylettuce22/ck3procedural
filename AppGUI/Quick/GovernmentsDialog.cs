using static Ck3MapGen.AppGUI.LaunchUi;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The Politics step's governments: how much of each government the world leans towards, as
/// Off / Rare / Normal / Common per row (<see cref="QuickAmount"/>). Opened from the "Governments"
/// link beside the Politics heading; edits a copy of the page's <see cref="QuickGovernments"/>,
/// which the page takes back on Done.
///
/// Steps rather than sliders, because a government still only goes where it fits. Rows go by CK3's
/// own names, with the generator's in brackets where it differs (Mandala (Sacral)), so a player
/// matches them to what they see in game and in the Complex settings. A row laid over another (a
/// meritocracy is an administrative empire that examines its officials) greys out while the row
/// under it is off, and says why on hover. Feudal is listed for completeness and cannot be turned
/// off: it takes every realm the others leave.
/// </summary>
internal sealed class GovernmentsDialog : QuickDialog
{
    private readonly QuickGovernments _governments;
    private readonly QuickPolitics _politics;

    private readonly Line _feudal;
    private readonly List<(QuickGovernments.Row Row, Line Line)> _rows = [];
    private readonly Label _expansionCaption = MakeLabel("All Under Heaven", Strong, Theme.Text);
    private readonly Label _expansionHint = MakeLabel(
        "Regional varieties laid over a realm already on the government beneath them. Without the expansion they start as that government.",
        Small, Theme.TextDim, wrap: true);
    private readonly Label _note = MakeLabel("", Small, Theme.TextDim, wrap: true);
    private readonly ToolTip _tips = new WrappingToolTip { InitialDelay = 400 };

    /// <summary>The choice as the dialog left it. Read it after Done.</summary>
    public QuickGovernments Governments => _governments;

    public GovernmentsDialog(QuickGovernments governments, QuickPolitics politics)
        : base("Governments", "governments",
            "Which governments the world's realms lean towards. Each one still only goes where it fits, "
            + "so these move the odds rather than set exact counts. Feudal takes whatever the others leave.")
    {
        _governments = governments.Clone();
        _politics = politics;

        _feudal = new Line("Feudal", null, "governmentsFeudal");
        _feudal.AddTo(Sheet);
        _tips.SetToolTip(_feudal.Name, "Takes every realm the other governments leave, so it cannot be turned off.");

        foreach (var row in QuickGovernments.Rows)
        {
            var line = new Line(row.Label, row, "governments-" + row.Key);
            foreach (var (amount, button) in line.Buttons)
            {
                button.Click += (_, _) =>
                {
                    row.Set(_governments, amount);
                    Describe();
                };
                _tips.SetToolTip(button, Tip(row, amount));
            }
            line.AddTo(Sheet);
            _rows.Add((row, line));
        }

        ResetLink.Text = "Reset to the generator's own";
        Sheet.Controls.AddRange([_expansionCaption, _expansionHint, _note]);

        Describe();
    }

    /// <summary>What a step does to a row, in a sentence, for its tooltip.</summary>
    private static string Tip(QuickGovernments.Row row, QuickAmount amount) => (row.Key, amount) switch
    {
        ("theocracy", QuickAmount.Off) => "No prince-bishops, and heads of faith stay landless clerics: poorer, and rarely able to afford councils.",
        (_, QuickAmount.Off) => $"No {row.Name.ToLowerInvariant()} realms at the start.",
        (_, QuickAmount.Normal) => "As the generator decides it.",
        ("clan", QuickAmount.Common) => "Every clan-leaning realm, and clans reach beyond the deserts into the drylands around them.",
        ("tribal", QuickAmount.Common) => "Every tribal-leaning realm, and undeveloped realms stay tribal until 1100, the wild north, jungle and fens until 1250.",
        ("republic", QuickAmount.Common) => "Three times as many port republics in feudal realms, and their rich inland towns can be republics too. Clan realms keep their usual few.",
        ("theocracy", QuickAmount.Rare) => "About a third as many prince-bishops inside the faiths' sees. Heads of faith keep their land.",
        ("theocracy", QuickAmount.Common) => "Two and a half times vanilla's prince-bishops inside the faiths' sees, up to one county per lord. Heads of faith keep their land.",
        ("clan" or "tribal", QuickAmount.Rare) => "About a third of the realms that would be one.",
        (_, QuickAmount.Rare) => "Roughly a third as many.",
        _ => "Roughly twice as many, where the land allows.",
    };

    // ------------------------------------------------------------------ state

    protected override void ResetContent()
    {
        foreach (var (row, _) in _rows) row.Set(_governments, QuickAmount.Normal);
        Describe();
    }

    /// <summary>Every row's buttons, greying and the note, from the choice as it stands.</summary>
    private void Describe()
    {
        foreach (var (row, line) in _rows)
        {
            bool available = _governments.IsAvailable(row);
            var chosen = row.Get(_governments);
            foreach (var (amount, button) in line.Buttons)
            {
                button.Enabled = available;
                Theme.StyleSegment(button, amount == chosen);
            }
            line.Name.ForeColor = available ? Theme.Text : Theme.TextFaint;
            _tips.SetToolTip(line.Name, available ? "" : $"Needs {row.Needs} on: it is only ever laid over a realm already on it.");
        }

        // What the rest of the page already rules out, so a choice here is not a surprise later.
        var notes = new List<string>();
        if (_politics == QuickPolitics.Fragmented && _governments.Administrative != QuickAmount.Off)
            notes.Add("Fragmented politics has no empires, so no administrative realms or the varieties laid over them.");
        if (_governments.Administrative == QuickAmount.Off && _politics == QuickPolitics.Hegemony)
            notes.Add("With Administrative off, the hegemon rules as a feudal realm rather than a celestial one.");
        notes.Add("This is how the world starts: rulers can still change government later in play.");
        _note.Text = string.Join(" ", notes);

        Relayout();
    }

    // ------------------------------------------------------------------ layout

    protected override int ArrangeContent(int x, int y, int w)
    {
        y = _feudal.Arrange(this, x, y, w);
        foreach (var (row, line) in _rows.Where(r => !r.Row.Expansion)) y = line.Arrange(this, x, y, w);

        y += S(14);
        _expansionCaption.Location = new Point(x, y);
        y += _expansionCaption.PreferredHeight + S(2);
        y += StepPanel.Place(_expansionHint, x, y, w) + S(6);
        foreach (var (row, line) in _rows.Where(r => r.Row.Expansion)) y = line.Arrange(this, x, y, w);

        y += S(12);
        return y + StepPanel.Place(_note, x, y, w) + S(16);
    }

    /// <summary>
    /// One government's row: its name and a segmented Off / Rare / Normal / Common track — or, for
    /// Feudal, a plain "Always" in the track's place.
    /// </summary>
    private sealed class Line
    {
        public readonly Label Name;
        public readonly Dictionary<QuickAmount, Theme.SegmentButton> Buttons = [];
        public readonly FlowLayoutPanel? Track;
        private readonly Label? _always;

        public Line(string name, QuickGovernments.Row? row, string id)
        {
            Name = MakeLabel(name, Body, Theme.Text);

            if (row is null)
            {
                _always = MakeLabel("Always", Small, Theme.TextDim);
                _always.TextAlign = ContentAlignment.MiddleCenter;
                return;
            }

            foreach (var amount in Enum.GetValues<QuickAmount>())
                Buttons[amount] = new Theme.SegmentButton
                {
                    Text = amount.ToString(), Name = $"{id}-{amount}",
                    AccessibleName = $"{name}: {amount}",
                };
            Track = Theme.MakeSegmented(Buttons.Values);
            Track.Margin = new Padding(0);
            Track.AutoSize = false;
        }

        public void AddTo(Control host)
        {
            host.Controls.Add(Name);
            if (Track is not null) host.Controls.Add(Track);
            if (_always is not null) host.Controls.Add(_always);
        }

        /// <summary>Lays the row out at <paramref name="y"/> and returns where the next one starts.</summary>
        public int Arrange(Control host, int x, int y, int w)
        {
            int S(int logical) => LaunchUi.S(host, logical);
            int height = S(32), each = S(62), buttonH = S(24);
            int trackW = each * 4 + S(4);
            int mid = y + height / 2;

            Name.Location = new Point(x, mid - Name.PreferredHeight / 2);

            var track = new Rectangle(x + w - trackW, mid - (buttonH + S(4)) / 2, trackW, buttonH + S(4));
            if (Track is not null)
            {
                foreach (var button in Buttons.Values) button.Size = new Size(each, buttonH);
                Track.Bounds = track;
            }
            if (_always is not null)
            {
                _always.AutoSize = false;
                _always.Bounds = track;
            }
            return y + height;
        }
    }
}
