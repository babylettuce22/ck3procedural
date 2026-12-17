using Ck3MapGen.Core;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The window as an editor rather than a generator. An opened world has no heightmap to choose,
/// seed to roll or settings to search, so those leave the toolbar and the left pane instead of
/// sitting there greyed out; what takes their place is what editing needs — undo and redo, and
/// the list of changes they step through.
/// </summary>
public sealed partial class MainForm
{
    private FlowLayoutPanel _buildBar = null!;
    private Control _settingsHeader = null!;
    private Control _presetsBar = null!;

    private readonly Button _undo = Theme.MakeButton("Undo", 62);
    private readonly Button _redo = Theme.MakeButton("Redo", 62);

    private readonly Panel _loadedPane = new() { Dock = DockStyle.Fill, BackColor = Theme.Surface, Visible = false };

    private readonly Label _loadedName = new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        Font = Theme.UiBold,
        ForeColor = Theme.Text,
        Padding = Dpi.Pad(10, 10, 8, 2),
    };

    private readonly Label _loadedFacts = new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        Font = Theme.Ui,
        ForeColor = Theme.TextDim,
        Padding = Dpi.Pad(10, 0, 8, 6),
    };

    private readonly ListBox _changes = new()
    {
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
        IntegralHeight = false,
        DrawMode = DrawMode.OwnerDrawFixed,
        BackColor = Theme.Surface,
        ForeColor = Theme.Text,
        Font = Theme.Ui,
    };

    private bool _changesFilling;

    private Control BuildLoadedPane()
    {
        _undo.Visible = _redo.Visible = false;
        _undo.Click += (_, _) => UndoLoaded();
        _redo.Click += (_, _) => RedoLoaded();
        _tips.SetToolTip(_undo, "Undo the last change (Ctrl+Z)");
        _tips.SetToolTip(_redo, "Redo the change just undone (Ctrl+Y)");

        var check = Theme.MakeButton("Check world", 104);
        check.Click += (_, _) => CheckLoadedWorld();
        _tips.SetToolTip(check, "Look across the world's files for anything the game would refuse or mangle. Also done before every save.");

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = Dpi.Pad(7, 0, 4, 8),
            BackColor = Theme.Surface,
        };
        actions.Controls.Add(check);

        var people = Theme.MakeButton("People…", 76);
        people.Click += (_, _) => ShowPeople();
        _tips.SetToolTip(people, "Everyone in the world's history: family trees, marriages, traits, and who holds which title.");
        actions.Controls.Add(people);

        var regiments = Theme.MakeButton("Regiments ▾", 104);
        regiments.Click += (_, _) => BuildRegimentMenu().Show(regiments, new Point(0, regiments.Height));
        _tips.SetToolTip(regiments, "The world's own men-at-arms: names, stats, costs and pictures, and how each compares with vanilla.");
        actions.Controls.Add(regiments);

        var add = Theme.MakeButton("Add or remove ▾", 126);
        var addMenu = BuildLoadedAddMenu();
        add.Click += (_, _) => addMenu.Show(add, new Point(0, add.Height));
        _tips.SetToolTip(add, "New titles and dynasties, a culture or faith copied to start a new one, and removing them.");
        actions.Controls.Add(add);

        var fresh = Theme.MakeButton("Regenerate fresh…", 132);
        fresh.Click += async (_, _) => await RegenerateLoadedFreshAsync();
        _tips.SetToolTip(fresh, "Write this world again as the generator makes it, leaving out every edit and hand-changed file (all backed up), then reopen it.");
        actions.Controls.Add(fresh);

        var caption = new Label
        {
            Text = "Changes",
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Theme.UiBold,
            ForeColor = Theme.Text,
            Padding = Dpi.Pad(10, 8, 8, 4),
        };
        var hint = new Label
        {
            Text = "Click a step to go back to it",
            Dock = DockStyle.Bottom,
            AutoSize = true,
            Font = Theme.Ui,
            ForeColor = Theme.TextDim,
            Padding = Dpi.Pad(10, 4, 8, 6),
        };

        _changes.ItemHeight = Dpi.S(22);
        _changes.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || _loadedWorld is not { } loaded) return;
            int at = loaded.World.HistoryAt;
            using (var back = new SolidBrush(e.Index == at ? Theme.AccentSoft : Theme.Surface))
                e.Graphics.FillRectangle(back, e.Bounds);

            // What is past the current step is still there to redo, and drawn as such.
            var colour = e.Index > at ? Theme.TextDim : Theme.Text;
            var text = Rectangle.Inflate(e.Bounds, -Dpi.S(10), 0);
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            if (e.Index == loaded.World.SavedAt)
            {
                TextRenderer.DrawText(e.Graphics, "saved", Theme.Ui, text, Theme.TextDim, flags | TextFormatFlags.Right);
                text.Width -= Dpi.S(44);
            }
            TextRenderer.DrawText(e.Graphics, _changes.Items[e.Index] as string, e.Index == at ? Theme.UiBold : Theme.Ui, text, colour, flags);
        };
        _changes.SelectedIndexChanged += (_, _) =>
        {
            if (_changesFilling || _loadedWorld is not { } loaded || _busy) return;
            int to = _changes.SelectedIndex;
            // Posted: the list is rebuilt by what this sets off, which it cannot be from inside its own event.
            Post(() =>
            {
                if (!ReferenceEquals(loaded, _loadedWorld)) return;
                if (loaded.World.GoTo(to)) LoadedEditsChanged();
                else ShowLoadedHistory();
            });
        };

        // The fill first and the bars after, so each bar takes its edge before the list takes the rest.
        _loadedPane.Controls.Add(_changes);
        _loadedPane.Controls.Add(caption);
        _loadedPane.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border });
        _loadedPane.Controls.Add(actions);
        _loadedPane.Controls.Add(_loadedFacts);
        _loadedPane.Controls.Add(_loadedName);
        _loadedPane.Controls.Add(hint);
        return _loadedPane;
    }

    /// <summary>Swaps the generator's controls for the editor's, or back.</summary>
    private void ShowLoadedShell(bool on)
    {
        foreach (Control control in _buildBar.Controls)
            if (control != _writeMod && control != _cancel && control != _undo && control != _redo) control.Visible = !on;
        _undo.Visible = _redo.Visible = on;
        // Save edits is on the toolbar for an opened world; the pending bar keeps the count and Revert all.
        _overwrite.Visible = !on;
        // The Azgaar chip is only on the bar while an export is in use.
        if (!on) ApplyAzgaarChip();

        _settingsHeader.Visible = _sections.Visible = _presetsBar.Visible = _grid.Visible = !on;
        _loadedPane.Visible = on;

        if (on && _loadedWorld is { } loaded)
        {
            var world = loaded.World;
            _loadedName.Text = Path.GetFileName(world.DirectoryPath);
            _loadedFacts.Text = $"Starts {world.StartDate}\n"
                              + $"{world.Titles.Count:N0} titles · {world.Characters.Count:N0} characters\n"
                              + $"{world.Entries.Count(e => e.Kind == "Culture"):N0} cultures · {world.Entries.Count(e => e.Kind == "Faith"):N0} faiths";
            _tips.SetToolTip(_loadedName, world.DirectoryPath);
        }
    }

    /// <summary>The change list and the two buttons, brought up to date with the world's history.</summary>
    private void ShowLoadedHistory()
    {
        if (_loadedWorld is not { } loaded) return;
        var world = loaded.World;
        // A structural change is a step too: undo crosses to the world before it.
        _undo.Enabled = !_busy && (world.CanUndo || world.Earlier is not null);
        _redo.Enabled = !_busy && (world.CanRedo || world.Later is not null);

        _changesFilling = true;
        try
        {
            var history = world.History;
            _changes.BeginUpdate();
            _changes.Items.Clear();
            foreach (string label in history) _changes.Items.Add(label);
            _changes.SelectedIndex = world.HistoryAt;
            _changes.TopIndex = Math.Max(0, world.HistoryAt - Math.Max(1, _changes.ClientSize.Height / _changes.ItemHeight) + 2);
            _changes.EndUpdate();
        }
        finally { _changesFilling = false; }
    }

    private void UndoLoaded() => StepLoaded(redo: false);
    private void RedoLoaded() => StepLoaded(redo: true);

    private void StepLoaded(bool redo)
    {
        if (_loadedWorld is not { } loaded || _busy) return;
        // A value typed into an inspector and not yet entered is an edit too: in, so it is a step.
        foreach (var inspector in _inspectors.Values.Where(i => i.Visible)) inspector.CommitGrid();
        var world = loaded.World;
        if (!(redo ? world.Redo() : world.Undo()))
        {
            if (!StepAcrossWorlds(redo)) _status.Text = redo ? "Nothing to redo" : "Nothing to undo";
            return;
        }
        string label = world.History[redo ? world.HistoryAt : world.HistoryAt + 1];
        LoadedEditsChanged();
        _status.Text = $"{(redo ? "Redid" : "Undid")}: {label}";
    }

    /// <summary>Ctrl+Z and Ctrl+Y for an opened world, from this window or one of its inspectors.</summary>
    internal bool HandleLoadedKey(Keys key)
    {
        if (_loadedWorld is null) return false;
        switch (key)
        {
            case Keys.Control | Keys.Z:
                UndoLoaded();
                return true;
            case Keys.Control | Keys.Y:
            case Keys.Control | Keys.Shift | Keys.Z:
                RedoLoaded();
                return true;
            default:
                return false;
        }
    }

    private void CheckLoadedWorld()
    {
        if (_loadedWorld is not { } loaded || _busy) return;
        List<WorldProblem> found;
        using (new WaitCursorFor(this)) found = WorldChecks.Run(loaded.World);
        int serious = found.Count(p => p.Serious), notes = found.Count - serious;
        Console.WriteLine($"World check: {serious} problem(s), {notes} note(s).");
        foreach (var problem in found.OrderByDescending(p => p.Serious))
            Console.WriteLine($"  {(problem.Serious ? "problem" : "note")}: {problem}");
        _status.Text = found.Count == 0 ? "World check: nothing wrong" : $"World check: {serious} problem(s), {notes} note(s) — see the log";
        if (found.Count > 0) SetLogOpen(true);
    }

    /// <summary>
    /// The world's own regiments, elite and heritage apart, each named with who recruits it.
    /// Built when opened: a restructure swaps the world under the button. Vanilla's roster is
    /// left out; it is the game's, and read-only here.
    /// </summary>
    internal ContextMenuStrip BuildRegimentMenu()
    {
        var menu = Theme.MakeMenu();
        if (_loadedWorld is not { } view) return menu;
        var world = view.World;
        menu.Items.Add("New regiment…", null, (_, _) => NewLoadedRegiment());
        menu.Items.Add("Remove a regiment…", null, (_, _) => RemoveLoadedRegiment());
        menu.Items.Add(new ToolStripSeparator());
        var own = world.Regiments.Values.Where(r => LoadedWorld.IsGeneratedRegiment(r.Key)).ToList();
        if (own.Count == 0)
        {
            menu.Items.Add(new ToolStripMenuItem("This world has no regiments of its own yet") { Enabled = false });
            return menu;
        }
        foreach (bool elite in new[] { true, false })
        {
            var group = new ToolStripMenuItem(elite ? "Elite" : "Heritage");
            foreach (var regiment in own.Where(r => world.IsEliteRegiment(r.Key) == elite).OrderBy(r => r.Name, StringComparer.CurrentCulture))
            {
                var cultures = world.RegimentCultures(regiment.Key)
                    .Select(k => world.Entries.FirstOrDefault(e => e.Kind == "Culture" && e.Key == k)?.Name ?? k).ToList();
                string who = cultures.Count switch { 0 => "", 1 => " — " + cultures[0], _ => $" — {cultures[0]} and {cultures.Count - 1} more" };
                var target = regiment;
                group.DropDownItems.Add(regiment.Name + who, null, (_, _) => Inspect(target));
            }
            if (group.DropDownItems.Count > 0) menu.Items.Add(group);
        }
        return menu;
    }

    /// <summary>
    /// Asks for a new regiment: its name, the regiment it starts as a copy of (any the world
    /// reads, the game's included), and who recruits it. Opens it in the inspector once made.
    /// </summary>
    internal void NewLoadedRegiment(string? from = null)
    {
        if (_loadedWorld is not { } view) return;
        var world = view.World;
        if (world.Regiments.Count == 0)
        {
            MessageBox.Show(this, "This world has no regiments at all to start a new one from.", "World editor", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        // The world's own first, then the game's, each by name.
        var templates = world.Regiments.Values
            .OrderBy(r => LoadedWorld.IsGeneratedRegiment(r.Key) ? 0 : 1).ThenBy(r => r.Name, StringComparer.CurrentCulture)
            .Select(r => (r.Key, LoadedWorld.IsGeneratedRegiment(r.Key) ? $"{r.Name} ({r.Value("Type")})" : $"{r.Name} ({r.Value("Type")}, vanilla)")).ToList();
        var recruit = RegimentRecruiters(world);
        string start = from ?? templates[0].Key;
        string gate = world.RegimentCultures(start) is { Count: > 0 } cultures
            ? world.IsEliteRegiment(start) ? WorldSurgery.ByCulture(cultures[0])
              : world.Entries.FirstOrDefault(e => e.Kind == "Culture" && e.Key == cultures[0])?.Value("heritage") is { Length: > 0 } h ? WorldSurgery.ByHeritage(h) : recruit[0].Key
            : recruit[0].Key;
        var a = AskDialog.Ask(this, "New regiment",
            "A copy of an existing regiment (its stats, terrain, counters, costs and picture), under a new name. Change any of it in the inspector afterwards. One culture's regiment is unlocked by an innovation that culture knows from the start, as the generator's elites are.",
            "Add",
            new AskField("Name:"),
            new AskField("Copy of:", start, templates),
            new AskField("Recruited by:", gate, recruit));
        if (a is null) return;
        string key = "";
        if (RunSurgery($"Add the regiment {a[0]}", s => key = s.DuplicateRegiment(a[1], a[0], a[2]))
            && _loadedWorld?.World.Regiments.GetValueOrDefault(key) is { } made)
            Inspect(made);
    }

    /// <summary>Every heritage of the world's cultures, then each culture on its own, for a new regiment's recruiting.</summary>
    private static List<(string Key, string Label)> RegimentRecruiters(LoadedWorld world)
    {
        var cultures = world.Entries.Where(e => e.Kind == "Culture").OrderBy(c => c.Name, StringComparer.CurrentCulture).ToList();
        string Heritage(string pillar) => world.Localized(pillar + "_name") is var name && name != pillar + "_name" ? name : pillar;
        return [
            .. cultures.Select(c => c.Value("heritage")).Where(h => h.Length > 0).Distinct()
                .Select(h => (WorldSurgery.ByHeritage(h), $"Every {Heritage(h)} culture")).OrderBy(c => c.Item2, StringComparer.CurrentCulture),
            .. cultures.Select(c => (WorldSurgery.ByCulture(c.Key), $"{c.Name} only")),
        ];
    }

    /// <summary>Removes one of the world's own regiments, asking which when none is given.</summary>
    internal void RemoveLoadedRegiment(string? key = null)
    {
        if (_loadedWorld is not { } view) return;
        var world = view.World;
        var own = world.Regiments.Values.Where(r => LoadedWorld.IsGeneratedRegiment(r.Key)).OrderBy(r => r.Name, StringComparer.CurrentCulture).ToList();
        if (own.Count == 0) return;
        if (key is null)
        {
            var a = AskDialog.Ask(this, "Remove a regiment",
                "Its name and any innovation that only unlocked it go too, and rulers who were to start with it start with none.",
                "Remove", new AskField("Regiment:", own[0].Key, [.. own.Select(r => (r.Key, r.Name))]));
            if (a is null) return;
            key = a[0];
        }
        else if (MessageBox.Show(this, $"Remove {world.Regiments.GetValueOrDefault(key)?.Name ?? key}? Its name and any innovation that only unlocked it go too.",
                     "World editor", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        string name = world.Regiments.GetValueOrDefault(key)?.Name ?? key;
        RunSurgery($"Remove the regiment {name}", s => s.DeleteRegiment(key));
    }
}
