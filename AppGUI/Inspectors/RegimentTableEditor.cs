using System.ComponentModel;
using System.Drawing.Design;
using System.Globalization;
using Ck3MapGen.Core;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// A regiment's terrain, winter or counters table as rows to edit, for the "…" button on those
/// rows of the regiment inspector. Each row's key is a dropdown of what the game has (the ground,
/// the two winters, the unit types; see <see cref="RegimentTables.RowKeys"/>), and the numbers
/// are cells. What comes back is the table's one-line text, checked by
/// <see cref="RegimentTables.Format"/> before the dialog closes, so a bad row is said there.
/// </summary>
public sealed class RegimentTableEditor(string table) : UITypeEditor
{
    public override UITypeEditorEditStyle GetEditStyle(ITypeDescriptorContext? context) => UITypeEditorEditStyle.Modal;

    public override object? EditValue(ITypeDescriptorContext? context, IServiceProvider provider, object? value)
    {
        using var dialog = Build(table, value as string ?? "", out var result);
        return dialog.ShowDialog() == DialogResult.OK ? result() : value;
    }

    /// <summary>The dialog, unshown, and how to read its table once it closes with OK. Split out so the verification tool can draw it.</summary>
    internal static Form Build(string table, string value, out Func<string> result)
    {
        bool nested = RegimentTables.IsNested(table);
        bool winter = table == RegimentTables.Winter;
        string noun = table switch { RegimentTables.Winter => "winter", RegimentTables.Counters => "counters", _ => "terrain" };

        var dialog = new Form
        {
            Text = $"Edit {noun}",
            Size = Dpi.S(nested ? 560 : 400, 420),
            MinimumSize = Dpi.S(340, 300),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.Sizable,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            BackColor = Theme.Background,
            ForeColor = Theme.Text,
        };

        var hint = new Label
        {
            Dock = DockStyle.Top,
            Height = Dpi.S(42),
            Padding = Dpi.Pad(8, 4, 8, 4),
            ForeColor = Theme.TextDim,
            Text = table switch
            {
                RegimentTables.Winter => "How each winter changes the regiment's stats. A blank cell is no change.",
                RegimentTables.Counters => "Unit types this one counters, and how hard: vanilla uses 0.5 to 2. Delete a row to drop it.",
                _ => "How each kind of ground changes the regiment's stats. A blank cell is no change; delete a row to drop it.",
            },
        };

        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = !winter,
            AllowUserToDeleteRows = !winter,
            RowHeadersWidth = Dpi.S(28),
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            EditMode = DataGridViewEditMode.EditOnEnter,
            BackgroundColor = Theme.Surface,
            BorderStyle = BorderStyle.FixedSingle,
            GridColor = Theme.Border,
            EnableHeadersVisualStyles = false,
        };
        grid.DefaultCellStyle.BackColor = Theme.Surface;
        grid.DefaultCellStyle.ForeColor = Theme.Text;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Background;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        grid.RowHeadersDefaultCellStyle.BackColor = Theme.Background;

        // The first column is the row's key: a dropdown of what the game knows, with any key the
        // table already has added so an unknown one is shown rather than lost.
        var known = RegimentTables.RowKeys(table).ToList();
        string[] stats = RegimentTables.Stats;
        var rows = new List<(string Key, string[] Cells)>();
        try
        {
            if (nested)
                foreach (var (key, changes) in RegimentTables.ParseRows(table, value))
                    rows.Add((key, [.. stats.Select(s => changes.FirstOrDefault(c => c.Stat == s) is { Stat: not null } c ? c.Value.ToString(CultureInfo.InvariantCulture) : "")]));
            else
                foreach (var (key, weight) in RegimentTables.ParseWeights(value))
                    rows.Add((key, [weight.ToString("0.##", CultureInfo.InvariantCulture)]));
        }
        catch (ArgumentException)
        {
            // A table the checks refuse as it stands (typed by hand outside this editor): shown
            // empty would drop it, so the dialog says so and keeps the rows it could read.
            hint.Text = "This table has something the editor cannot read; fix it in the text box instead.";
        }
        if (winter)
            foreach (string w in RegimentTables.Winters.Where(w => rows.All(r => r.Key != w)))
                rows.Add((w, new string[stats.Length]));
        foreach (var (key, _) in rows) if (!known.Contains(key)) known.Add(key);

        string keyHeader = table switch { RegimentTables.Winter => "Winter", RegimentTables.Counters => "Unit type", _ => "Ground" };
        if (known.Count > 0 && !winter)
        {
            var column = new DataGridViewComboBoxColumn { HeaderText = keyHeader, FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox, FillWeight = 160 };
            column.Items.AddRange([.. known.Cast<object>()]);
            grid.Columns.Add(column);
        }
        else grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = keyHeader, ReadOnly = winter, FillWeight = 160 });
        if (nested)
            foreach (string stat in stats)
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(stat) });
        else grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Weight" });
        foreach (var (key, cells) in rows) grid.Rows.Add([key, .. cells]);

        string Text()
        {
            grid.EndEdit();
            var parts = new List<string>();
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow || row.Cells[0].Value is not string key || key.Trim().Length == 0) continue;
                string Cell(int i) => (row.Cells[i].Value as string ?? row.Cells[i].Value?.ToString() ?? "").Trim();
                if (nested)
                {
                    var changes = stats.Select((s, i) => (s, v: Cell(i + 1))).Where(c => c.v.Length > 0).Select(c => $"{c.s} = {c.v}").ToList();
                    if (changes.Count > 0) parts.Add($"{key.Trim()} = {{ {string.Join(" ", changes)} }}");
                }
                else if (Cell(1).Length > 0) parts.Add($"{key.Trim()} = {Cell(1)}");
            }
            return string.Join(" ", parts);
        }
        result = Text;

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = Dpi.S(40), Padding = Dpi.Pad(4) };
        var ok = Theme.MakeButton("OK", 80);
        var cancel = Theme.MakeButton("Cancel", 80);
        cancel.DialogResult = DialogResult.Cancel;
        // Checked here, so a bad cell is said with the rows still on screen to fix.
        ok.Click += (_, _) =>
        {
            try
            {
                RegimentTables.Format(table, Text());
                dialog.DialogResult = DialogResult.OK;
            }
            catch (ArgumentException problem)
            {
                MessageBox.Show(dialog, problem.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);
        dialog.CancelButton = cancel;
        // A combo cell given a value its list lacks would throw on every repaint; say it once instead.
        grid.DataError += (_, e) => e.ThrowException = false;

        dialog.Controls.Add(grid);
        dialog.Controls.Add(hint);
        dialog.Controls.Add(buttons);
        grid.BringToFront();
        return dialog;
    }
}
