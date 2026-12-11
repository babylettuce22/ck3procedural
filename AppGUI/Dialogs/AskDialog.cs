namespace Ck3MapGen.AppGUI;

/// <summary>
/// One thing a small form asks for: free text, a pick from a list (typed into, with completion,
/// because the lists here are a world's three thousand characters), or a tick box.
/// </summary>
/// <param name="Choices">For a pick: each choice's key and what is shown for it. Null for free text.</param>
/// <param name="Optional">Whether the answer may be left empty.</param>
/// <param name="Tick">A tick box; the answer is "yes" or empty.</param>
/// <param name="Open">For a pick: a key typed that is not in the list is taken as it is (a trait from another mod).</param>
internal sealed record AskField(string Label, string Value = "", IReadOnlyList<(string Key, string Label)>? Choices = null,
    bool Optional = false, bool Tick = false, bool Open = false);

/// <summary>
/// The small forms the world editor's structural actions ask their questions with — a name and a
/// culture for a new dynasty, who to marry and when. One generic form, so a new action is a list
/// of fields and no layout code.
/// </summary>
internal sealed class AskDialog : ChromeForm
{
    private readonly List<(AskField Field, Control Control)> _rows = [];
    private readonly Button _ok;

    /// <summary>The answers in field order — a pick's key, not its label — once accepted.</summary>
    public string[] Answers { get; private set; } = [];

    public AskDialog(string title, string? note, string okText, IReadOnlyList<AskField> fields)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Padding = Dpi.Pad(14, 12, 14, 6),
            BackColor = Theme.Background,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(330)));

        if (note is not null)
        {
            var text = new Label { Text = note, AutoSize = true, MaximumSize = Dpi.S(440, 0), ForeColor = Theme.TextDim, Margin = Dpi.Pad(0, 0, 0, 10) };
            layout.Controls.Add(text, 0, layout.RowCount++);
            layout.SetColumnSpan(text, 2);
        }

        foreach (var field in fields)
        {
            Control control;
            if (field.Tick)
                control = new CheckBox { Checked = field.Value == "yes", AutoSize = true, ForeColor = Theme.Text, Margin = Dpi.Pad(3, 5, 3, 3) };
            else if (field.Choices is { } choices)
            {
                var box = new ComboBox
                {
                    Width = Dpi.S(324), DropDownStyle = ComboBoxStyle.DropDown, FlatStyle = FlatStyle.Flat,
                    BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Ui, MaxDropDownItems = 18,
                    AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems,
                };
                box.Items.AddRange([.. choices.Select(c => (object)c.Label)]);
                if (choices.FirstOrDefault(c => c.Key == field.Value) is { Label: not null } chosen) box.Text = chosen.Label;
                control = box;
            }
            else
                control = new TextBox { Width = Dpi.S(324), Text = field.Value, BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Ui };

            int row = layout.RowCount++;
            layout.Controls.Add(new Label { Text = field.Label, AutoSize = true, ForeColor = Theme.TextDim, Margin = Dpi.Pad(0, 7, 10, 0) }, 0, row);
            layout.Controls.Add(control, 1, row);
            _rows.Add((field, control));
        }

        _ok = Theme.MakeButton(okText, Math.Max(84, 20 + okText.Length * 7), primary: true);
        var cancel = Theme.MakeButton("Cancel", 76);
        cancel.DialogResult = DialogResult.Cancel;
        _ok.Click += (_, _) => Accept();
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            Padding = Dpi.Pad(10, 4, 10, 10), BackColor = Theme.Background,
        };
        buttons.Controls.Add(_ok);
        buttons.Controls.Add(cancel);
        AcceptButton = _ok;
        CancelButton = cancel;

        // Docked top, so added in reverse: the caption, its hairline, the fields, the buttons.
        Controls.Add(buttons);
        Controls.Add(layout);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border });
        Controls.Add(CaptionBar = new TitleBar(this));

        // Sized by hand: a form that sizes itself around top-docked rows collapses to their minimum.
        int width = Dpi.S(520);
        ClientSize = new Size(width, CaptionBar.Height + 1 + layout.GetPreferredSize(new Size(width, 0)).Height + buttons.GetPreferredSize(new Size(width, 0)).Height);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Theme.ApplyTitleBar(this);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _rows.FirstOrDefault().Control?.Focus();
    }

    private void Accept()
    {
        var answers = new string[_rows.Count];
        for (int i = 0; i < _rows.Count; i++)
        {
            var (field, control) = _rows[i];
            string text = control is CheckBox tick ? (tick.Checked ? "yes" : "") : control.Text.Trim();
            if (field.Choices is { } choices && text.Length > 0)
            {
                // What was picked or completed, else a key typed outright, else the one choice the text narrows to.
                var match = choices.Where(c => c.Label.Equals(text, StringComparison.OrdinalIgnoreCase) || c.Key.Equals(text, StringComparison.OrdinalIgnoreCase)).ToList();
                if (match.Count == 0) match = [.. choices.Where(c => c.Label.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(2)];
                if (match.Count == 0 && field.Open && System.Text.RegularExpressions.Regex.IsMatch(text, "^[A-Za-z0-9_]+$")) match = [(text, text)];
                if (match.Count != 1)
                {
                    Refuse(control, match.Count == 0 ? $"\"{text}\" is not in the list for {field.Label.TrimEnd(':').ToLowerInvariant()}." : $"\"{text}\" matches more than one. Pick one from the list.");
                    return;
                }
                text = match[0].Key;
            }
            if (text.Length == 0 && !field.Optional && !field.Tick)
            {
                Refuse(control, $"Fill in {field.Label.TrimEnd(':').ToLowerInvariant()}.");
                return;
            }
            answers[i] = text;
        }
        Answers = answers;
        DialogResult = DialogResult.OK;
    }

    private void Refuse(Control control, string why)
    {
        MessageBox.Show(this, why, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        control.Focus();
    }

    /// <summary>Asks, and returns the answers in field order, or null when the form was cancelled.</summary>
    public static string[]? Ask(IWin32Window owner, string title, string? note, string okText, params AskField[] fields)
    {
        using var dialog = new AskDialog(title, note, okText, fields);
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.Answers : null;
    }
}
