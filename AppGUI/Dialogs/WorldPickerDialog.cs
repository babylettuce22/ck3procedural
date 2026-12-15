using Ck3MapGen.Core;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The worlds this tool has written into the mod folder, as a list to pick from: what "Open a
/// generated world…" shows before any folder dialog. A world is something with a name, a version
/// and edits of its own, and a folder browser shows none of that — nor which of the folders in
/// the mod directory are worlds at all.
///
/// Each row is read from the folder's generation record (<see cref="RunLog"/>) and the edits kept
/// beside it (<see cref="EditOverlay"/>); nothing is opened or parsed until one is chosen. Browse
/// is still there for a world kept somewhere else.
///
/// Wears the app's drawn caption (<see cref="ChromeForm"/>), like every other window of the tool.
/// </summary>
internal sealed class WorldPickerDialog : ChromeForm
{
    public enum Choice { None, Open, Update, Browse, BaseGame }

    /// <summary>One written world, as its record describes it.</summary>
    public sealed record World(string Dir, string Name, string Version, DateTime Written, int Edits);

    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        BorderStyle = BorderStyle.FixedSingle,
        BackColor = Theme.Surface,
        ForeColor = Theme.Text,
        Font = Theme.Ui,
    };

    private readonly Label _path = new()
    {
        Dock = DockStyle.Fill,
        AutoSize = false,
        AutoEllipsis = true,
        ForeColor = Theme.TextDim,
        Font = Theme.Mono,
        TextAlign = ContentAlignment.MiddleLeft,
    };

    private readonly Button _open = Theme.MakeButton("Open", 84, primary: true);
    private readonly Button _update = Theme.MakeButton("Update…", 84);
    private readonly Button _browse = Theme.MakeButton("Browse…", 84);
    private readonly Button _baseGame = Theme.MakeButton("Base game…", 100);
    private readonly Button _cancel = Theme.MakeButton("Cancel", 76);

    /// <summary>What was asked for, and of which world (<see cref="Picked"/>; null for Browse).</summary>
    public Choice Chosen { get; private set; }
    public string? Picked { get; private set; }

    /// <summary>
    /// The worlds in <paramref name="modRoot"/>, most recently written first. A folder counts when
    /// it carries this tool's generation record; anything else in the mod directory is someone
    /// else's mod.
    /// </summary>
    public static List<World> Scan(string? modRoot)
    {
        var worlds = new List<World>();
        if (modRoot is null || !Directory.Exists(modRoot)) return worlds;

        foreach (string dir in Directory.GetDirectories(modRoot))
        {
            try
            {
                // A mod of edits to the base game, made by "Base game…", reopens over the game.
                if (GameEditMod.Owns(dir))
                {
                    string marker = Path.Combine(dir, GameEditMod.MarkerFile);
                    worlds.Add(new World(dir, Path.GetFileName(dir) + "  (base game edits)", "base game", File.GetLastWriteTime(marker), 0));
                    continue;
                }
                if (!RunLog.WroteFolder(dir)) continue;
                string record = Path.Combine(dir, RunLog.FileName);

                string name = Path.GetFileName(dir);
                foreach (string line in File.ReadLines(record).Take(40))
                {
                    if (line.StartsWith("====", StringComparison.Ordinal)) break;
                    if (line.StartsWith("Mod name:", StringComparison.Ordinal) && line[9..].Trim() is { Length: > 0 } given) name = given;
                }

                int edits = EditOverlay.Load(Path.Combine(dir, EditOverlay.FileName))?.Count ?? 0;
                worlds.Add(new World(dir, name, RunLog.RecordedVersion(dir) ?? "unknown", File.GetLastWriteTime(record), edits));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be read is not offered; Browse still reaches it.
            }
        }
        return [.. worlds.OrderByDescending(w => w.Written)];
    }

    /// <param name="gameDir">The installed game, to mark worlds whose windows came from another version of it.</param>
    public WorldPickerDialog(IReadOnlyList<World> worlds, string? last, string? gameDir = null)
    {
        Text = "Choose a world to edit";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui;
        ClientSize = Dpi.S(790, 400);
        AcceptButton = _open;
        CancelButton = _cancel;

        _list.Columns.Add("World", Dpi.S(250));
        _list.Columns.Add("Written by", Dpi.S(90));
        _list.Columns.Add("CK3 version", Dpi.S(150));
        _list.Columns.Add("Last written", Dpi.S(150));
        _list.Columns.Add("Saved edits", Dpi.S(100));

        string current = RunLog.ToolVersion().Split('+')[0];
        foreach (var world in worlds)
        {
            var item = new ListViewItem(world.Name) { Tag = world };
            // A world whose files were refreshed by a later build than wrote it says both.
            string? files = RunLog.FilesVersion(world.Dir);
            item.SubItems.Add(world.Version == current ? world.Version
                : files is not null && files != world.Version ? $"{world.Version}, files {files}"
                : RunLog.IsOlder(world.Version) ? world.Version + "  (older)" : world.Version);
            item.SubItems.Add(RunLog.GameMismatch(world.Dir, gameDir) is { } game ? $"{game.Was}  (needs update)"
                : RunLog.RecordedGameVersion(world.Dir) ?? "");
            item.SubItems.Add(world.Written.ToString("d MMM yyyy, HH:mm"));
            item.SubItems.Add(world.Edits == 0 ? "" : world.Edits.ToString());
            _list.Items.Add(item);
            if (last is not null && string.Equals(Path.GetFullPath(world.Dir).TrimEnd('\\'), Path.GetFullPath(last).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
                item.Selected = item.Focused = true;
        }
        if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0) _list.Items[0].Selected = true;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = Dpi.Pad(14, 12, 14, 10),
            BackColor = Theme.Background,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi.S(28)));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Browse sits apart on the left: it is the way out of the list, not something done to a row.
        var buttons = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Background,
        };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.Controls.Add(_browse, 0, 0);
        buttons.Controls.Add(_baseGame, 1, 0);
        buttons.Controls.Add(_update, 3, 0);
        buttons.Controls.Add(_cancel, 4, 0);
        buttons.Controls.Add(_open, 5, 0);

        layout.Controls.Add(_list, 0, 0);
        layout.Controls.Add(_path, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        Controls.Add(layout);

        // Added last so they dock first: the caption row on top, a hairline under it.
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border });
        Controls.Add(CaptionBar = new TitleBar(this));

        new WrappingToolTip { InitialDelay = 400 }.SetToolTip(_baseGame,
            "Open the base game's own world to edit. Nothing in the game folder changes: the files you edit are\n"
            + "copied into a new mod of your naming, which takes their place when it is loaded.");
        new WrappingToolTip { InitialDelay = 400 }.SetToolTip(_update,
            "Bring this world up to date with this version: either its hand-written files only, or the whole world\n"
            + "generated again from its own record with your edits carried across.");

        // The name takes whatever the other columns leave, so the row ends at the list's edge.
        void FitName() => _list.Columns[0].Width = Math.Max(Dpi.S(160),
            _list.ClientSize.Width - _list.Columns.Cast<ColumnHeader>().Skip(1).Sum(c => c.Width));
        _list.ClientSizeChanged += (_, _) => FitName();
        Shown += (_, _) => FitName();

        _list.SelectedIndexChanged += (_, _) => Describe();
        _list.ItemActivate += (_, _) => Finish(Choice.Open);
        _open.Click += (_, _) => Finish(Choice.Open);
        _update.Click += (_, _) => Finish(Choice.Update);
        _browse.Click += (_, _) => { Chosen = Choice.Browse; DialogResult = DialogResult.OK; Close(); };
        _baseGame.Click += (_, _) => { Chosen = Choice.BaseGame; DialogResult = DialogResult.OK; Close(); };
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        Describe();
    }

    private World? Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as World : null;

    private void Describe()
    {
        _path.Text = Selected?.Dir ?? "";
        _open.Enabled = Selected is not null;
        // A mod of base-game edits was never generated: there is nothing to update it from.
        _update.Enabled = Selected is not null && !GameEditMod.Owns(Selected.Dir);
    }

    private void Finish(Choice choice)
    {
        if (Selected is not { } world) return;
        Chosen = choice;
        Picked = world.Dir;
        DialogResult = DialogResult.OK;
        Close();
    }
}
