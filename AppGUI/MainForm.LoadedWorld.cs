using Ck3MapGen.Core;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.AppGUI;

public sealed partial class MainForm
{
    private LoadedWorldView? _loadedWorld;

    internal void AdoptLoadedWorld(LoadedWorldView loaded)
    {
        _sourceCts?.Cancel();
        _sourceGeneration++;
        foreach (var inspector in _inspectors.Values) { inspector.Inspect([]); inspector.Hide(); }
        _titles.UnloadExisting();
        _edits.Detach();
        _result = null;
        _written = null;
        _history.Attach(null, null);
        _calendar.ShowGenerated(null);
        _realmGraph = null;
        _realmGraphBuilt = false;
        _realmFocus.Clear();
        ClearLoadedFrames();
        _loadedViews.Clear();
        _loadedWorld = loaded;
        if (_people is { Visible: true }) _people.Retarget(loaded);
        _loadedFieldShown = null;
        _sourceShown = false;   // nothing reloads the generator's source over the mod's heightmap
        _solid.SetField(null, null, "Nothing to show.");
        // Cleared first so a drape chosen for the last world is not rendered for this one on open.
        _drape.Items.Clear();
        RefreshDrapeChoices();
        _lastModDir = loaded.World.DirectoryPath;
        _titles.LoadExisting(loaded.Roots);

        // The grid carries the loaded world's summary, so it has to be the thing on show.
        if (_calendar.Visible) _sections.SelectedIndex = 0;
        _grid.SelectedObject = new
        {
            World = Path.GetFileName(loaded.World.DirectoryPath),
            Folder = loaded.World.DirectoryPath,
            StartDate = loaded.World.StartDate,
            Titles = loaded.World.Titles.Count,
            Characters = loaded.World.Characters.Count,
            Mode = "Editing existing files. Generation settings are inactive.",
        };
        // Terrain and Climate make inputs to generation, which an opened mod does not have. They
        // leave the bar rather than sitting there refusing clicks.
        _workspaceBar.SetSingle(true);
        SelectWorkspace(Workspace.World);
        SelectWorldView(WorldView.Map);
        Text = $"CK3 Procedural Map Tool — editing {Path.GetFileName(loaded.World.DirectoryPath)}";
        SelectLoadedView("Counties");
        ConfigureLoadedControls(true);
        ShowLoadedShell(true);
        ShowLoadedPending();
        Console.WriteLine($"Opened existing world: {loaded.World.DirectoryPath}");
        Console.WriteLine($"  {loaded.World.Entries.Count:N0} entries; original files are unchanged.");
        foreach (string note in loaded.World.Notes.Distinct()) Console.WriteLine("  " + note);
        if (loaded.ProblemsAtOpen.Count > 0)
        {
            Console.WriteLine($"  World check: {loaded.ProblemsAtOpen.Count(p => p.Serious)} problem(s) and "
                              + $"{loaded.ProblemsAtOpen.Count(p => !p.Serious)} note(s) in the world as opened:");
            foreach (var problem in loaded.ProblemsAtOpen.OrderByDescending(p => p.Serious).Take(40))
                Console.WriteLine($"    {(problem.Serious ? "problem" : "note")}: {problem}");
        }
    }

    private void ConfigureLoadedControls(bool enabled)
    {
        _grid.Enabled = true; // The loaded-world summary itself has read-only properties.
        _sections.Enabled = _settingsSearch.Enabled = _advanced.Enabled = false;
        _seed.Enabled = _roll.Enabled = _browse.Enabled = _recent.Enabled = _azgaar.Enabled = false;
        _savePreset.Enabled = _loadPreset.Enabled = _preview.Enabled = false;
        _forge.Enabled = false;

        // The 3D view shows the mod's own heightmap.png (ShowLoadedHeightmapAsync), wearing any view
        // the loaded world can draw.
        _drape.Enabled = enabled;
        _writeMod.Text = "Save edits";
        _writeMod.Enabled = enabled;
        _browse.Text = "Existing world";
        _tips.SetToolTip(_browse, "File → Return to generator to create a different world.");
        _tips.SetToolTip(_preview, "Existing world: generation is disabled to preserve the original output.");
        _titles.Enabled = enabled;
        _openMod.Enabled = enabled;
    }

    private void SelectLoadedView(string name)
    {
        if (_loadedWorld is null) return;
        if (!_loadedWorld.Available(name))
        {
            _status.Text = "That simulation layer was not saved in this mod. Available maps show the original exported world.";
            return;
        }
        var mode = MapModes.Find(name)!;
        bool switched = _view != mode.Name;
        _view = mode.Name;
        _category = mode.Category;
        _lastInCategory[_category] = _view;
        RestyleStrip();
        ShowLegend(mode);
        ShowLoadedPaint();
        _viewer.ViewName = mode.Name;
        _viewer.Cursor = Brush is not null ? Cursors.Cross : mode.Clickable ? Cursors.Hand : Cursors.Default;

        if (switched)
        {
            _status.Text = Brush is not null ? "Paint is on · the left button paints, the middle button pans" : mode.Pick?.Kind switch
            {
                MapPick.Culture => "Click a county to inspect and edit its culture",
                MapPick.Faith => "Click a county to inspect and edit its faith",
                MapPick.Realm => "Click a realm to focus it · hold Ctrl to see counties, Ctrl+click to jump to one · Esc steps back",
                MapPick.Title => $"Click a {TierWord(mode.Pick.Value.Tier)} to inspect and edit it",
                _ => $"Loaded world · {name}",
            };
        }

        // Focused realm frames bypass the cache, the same way the generator's do.
        var oldFocus = _focusFrame;
        _focusFrame = null;
        Bitmap? bitmap;
        // Painting draws the plain realms view: a stroke redraws it county by county, unfocused.
        if (mode.Name == "Realms" && _realmFocus.Count > 0 && Realm is not null && Brush is null)
        {
            using (new WaitCursorFor(this)) bitmap = _loadedWorld.RenderRealmsFocused(_realmFocus[^1]);
            _focusFrame = bitmap;
        }
        else if (!_rendered.TryGetValue(name, out bitmap))
        {
            using (new WaitCursorFor(this)) bitmap = _loadedWorld.Render(name);
            _rendered[name] = bitmap;
        }
        _viewer.SetImage(PeekFrame(bitmap));
        oldFocus?.Dispose();
        ShowReadout(_viewer.Zoom, null);
    }

    /// <summary>The loaded world whose heightmap the 3D view holds or is reading, so it is read once per world.</summary>
    private LoadedWorldView? _loadedFieldShown;

    /// <summary>
    /// The 3D view for an opened mod: its own map_data/heightmap.png, the heightmap the game draws.
    /// Read when the 3D view is first opened, as the generator's source is, and not at open time —
    /// a full-size heightmap is seconds to decode and pack, for a view nobody may ask for.
    /// </summary>
    private async Task ShowLoadedHeightmapAsync(LoadedWorldView loaded)
    {
        if (ReferenceEquals(_loadedFieldShown, loaded)) return;
        _loadedFieldShown = loaded;

        int generation = ++_sourceGeneration;
        _sourceCts?.Cancel();
        _solid.SetField(null, null, "Reading the mod's heightmap…");
        try
        {
            var (source, packed) = await Task.Run(loaded.ReadHeightfields);
            if (generation != _sourceGeneration || !ReferenceEquals(loaded, _loadedWorld)) return;

            const string label = "Heightmap as shipped";
            if (!label.Equals(_sourceMode.Items[0])) _sourceMode.Items[0] = label;
            _solid.SetField(source, packed, "Nothing to show.");
        }
        catch (Exception error)
        {
            if (generation != _sourceGeneration) return;
            _solid.SetField(null, null, $"Could not read the mod's heightmap: {error.Message}");
        }
    }

    /// <summary>
    /// A pixel of the view on show, moved onto the grid the loaded world's probes read. Every
    /// political view is drawn on that grid already; the CK3 ground is drawn at its own, finer one.
    /// </summary>
    private Point OnLoadedGrid(Point pixel)
    {
        if (_loadedWorld is not { } loaded || !_rendered.TryGetValue(_view, out var shown)) return pixel;
        int cols = Math.Max(1, loaded.Raster.Width / loaded.Step), rows = Math.Max(1, loaded.Raster.Height / loaded.Step);
        if (shown.Width == cols) return pixel;
        return new Point(pixel.X * cols / Math.Max(1, shown.Width), pixel.Y * rows / Math.Max(1, shown.Height));
    }

    private void LoadedEditsChanged() => LoadedEditsChanged(null);

    /// <summary>
    /// Everything that follows a change to the opened world, whoever made it: the change becomes
    /// an undo step (under <paramref name="label"/>, or described from what changed), and the
    /// tree, the pending bar, the map and the inspectors catch up. Also what follows an undo,
    /// which is a change like any other except that it records no step.
    /// </summary>
    private void LoadedEditsChanged(string? label)
    {
        if (_loadedWorld is null) return;
        _loadedWorld.World.Checkpoint(label);
        int structure = _loadedWorld.Restructured;
        _loadedWorld.RefreshShells();
        // A de jure move changes the tree's shape, not only its labels.
        if (_loadedWorld.Restructured != structure) _titles.LoadExisting(_loadedWorld.Roots);
        else _titles.RefreshExisting();
        ShowLoadedPending();
        // Wait until PropertyGrid's commit returns before refreshing inspectors and the map.
        Post(() =>
        {
            if (_loadedWorld is null) return;
            // The ground is drawn from the terrain files, which no edit here touches: kept rather
            // than redrawn, which is seconds on a full-size map.
            // The stale frames are dropped only once the fresh one is on show: handing the viewer
            // nothing in between would make it refit, and an edit made zoomed in (a brush stroke
            // above all) would throw the view back out to the whole map.
            _rendered.Remove("CK3 ground", out var ground);
            var stale = _rendered.Values.ToList();
            _rendered.Clear();
            if (ground is not null) _rendered["CK3 ground"] = ground;
            SelectLoadedView(_view);
            foreach (var bitmap in stale) bitmap.Dispose();
            foreach (var inspector in _inspectors.Values) inspector.RefreshLoaded();
            if (_people is { Visible: true }) _people.RefreshValues();
            // The 3D view's drape too; not the ground, which no edit here changes and is seconds to redraw.
            if (_drape.SelectedItem is string drape && drape != "CK3 ground") UpdateDrape();
        });
    }

    private void ShowLoadedPending()
    {
        if (_loadedWorld is null) return;
        int count = _loadedWorld.World.ChangedFiles.Count();
        _pendingBar.Visible = count > 0;
        _pendingText.Text = $"{count} changed {(count == 1 ? "file" : "files")} in the loaded world — only edited values will be saved";
        _overwrite.Text = "Save edits";
        _overwrite.Enabled = !_busy;
        _revertAll.Enabled = !_busy && count > 0;
        ShowLoadedHistory();
    }

    private bool SaveLoadedWorld()
    {
        if (_loadedWorld is null || _busy) return false;
        foreach (var inspector in _inspectors.Values.Where(i => i.Visible)) inspector.CommitGrid();
        if (!ConfirmLoadedProblems() || !ConfirmLoadedSaves()) return false;
        try
        {
            int count;
            bool newGamesOnly = _loadedWorld.World.PendingNewGamesOnly;
            bool structural = _loadedWorld.World.RevertNeedsReopen;
            using (new WaitCursorFor(this)) count = _loadedWorld.World.Save();
            ForgetOtherLoadedViews();
            ShowLoadedPending();
            if (structural)
                Console.WriteLine("Things added and removed, holders, lieges and family links are saved in the mod's files but are not "
                                  + "recorded for a regenerate: generating this mod again writes the generator's own people and titles.");
            _status.Text = count == 0 ? "No changes to save"
                : $"Saved {count} files in the loaded world"
                  + (newGamesOnly ? ". De jure moves and county culture, faith and holdings apply to new games; a campaign in progress keeps its own" : "");
            if (count > 0)
            {
                if (newGamesOnly)
                    Console.WriteLine("Names and colours reach a campaign already in progress. De jure moves and anything in the history "
                                      + "files (a county's culture, faith and holdings) are only read when a new game starts.");
                Console.WriteLine($"Saved {count} files. Original files backed up to: {_loadedWorld.World.LastBackup}");
                RecordLoadedEdits();
            }
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex);
            MessageBox.Show(this, ex.Message, "Could not save world", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>
    /// Asks before a save that would break campaigns already saved on this world
    /// (<see cref="SaveSurface"/>): a title key gone, a barony on another province, cultures out
    /// of step. Nothing the editor offers today does that, so this is a guard for what it grows
    /// into; what a save would merely drop goes to the log. Returns false when the user went back.
    /// </summary>
    private bool ConfirmLoadedSaves()
    {
        if (_loadedWorld is null || !_loadedWorld.World.ChangedFiles.Any()) return true;

        SaveVerdict verdict;
        try { using (new WaitCursorFor(this)) verdict = _loadedWorld.World.SaveCheck(); }
        catch (IOException ex) { Console.WriteLine($"Save check skipped: {ex.Message}"); return true; }
        if (!verdict.Safe || verdict.Losses.Count > 0)
            foreach (string line in verdict.Lines()) Console.WriteLine(line);
        if (verdict.Safe) return true;

        var back = new TaskDialogButton("Go back");
        var save = new TaskDialogButton("Save anyway");
        var page = new TaskDialogPage
        {
            Caption = "Saved campaigns",
            Heading = "These edits would break campaigns saved on this world",
            Text = string.Join("\n", verdict.Breaking.Select(b => "• " + b))
                 + "\n\nA new game is unaffected. If you have no campaign in progress on this world, saving is fine.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { back, save },
            DefaultButton = back,
        };
        if (TaskDialog.ShowDialog(this, page) == save) return true;
        _status.Text = "Not saved: the edits would break saved campaigns (see the log)";
        return false;
    }

    /// <summary>
    /// Checks the edited world across its files before it is saved (<see cref="WorldChecks"/>) and
    /// asks about anything serious this session's edits introduced. What the world already had
    /// wrong when it was opened is logged at open and not asked about again; notes go to the log.
    /// Returns false when the user chose to go back and fix it.
    /// </summary>
    private bool ConfirmLoadedProblems()
    {
        if (_loadedWorld is null || !_loadedWorld.World.ChangedFiles.Any()) return true;

        List<WorldProblem> found;
        using (new WaitCursorFor(this))
            found = WorldChecks.New(_loadedWorld.ProblemsAtOpen, WorldChecks.Run(_loadedWorld.World));
        if (found.Count == 0) return true;

        Console.WriteLine("World check before saving:");
        foreach (var problem in found.OrderByDescending(p => p.Serious))
            Console.WriteLine($"  {(problem.Serious ? "problem" : "note")}: {problem}");

        var serious = found.Where(p => p.Serious).ToList();
        if (serious.Count == 0) return true;

        const int shown = 12;
        var back = new TaskDialogButton("Go back");
        var save = new TaskDialogButton("Save anyway");
        var page = new TaskDialogPage
        {
            Caption = "World check",
            Heading = serious.Count == 1 ? "This edit leaves a problem in the world" : $"These edits leave {serious.Count} problems in the world",
            Text = string.Join("\n", serious.Take(shown).Select(p => "• " + p))
                 + (serious.Count > shown ? $"\n…and {serious.Count - shown} more, listed in the log." : "")
                 + "\n\nThe game may refuse the mod or load it wrongly until these are fixed.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { back, save },
            DefaultButton = back,
        };
        if (TaskDialog.ShowDialog(this, page) == save) return true;
        _status.Text = $"Not saved: {serious.Count} problem(s) to fix first (see the log)";
        return false;
    }

    /// <summary>
    /// Puts what was just saved into the overlay beside the mod, so generating the mod again lays
    /// these edits back over it. The save has already succeeded and stands whatever happens here:
    /// a record that cannot be written costs the carry-over, not the edits.
    /// </summary>
    private void RecordLoadedEdits()
    {
        if (_loadedWorld is null) return;
        try
        {
            if (_loadedWorld.Carry.Record() is { } carry)
            {
                Console.WriteLine("  " + char.ToUpperInvariant(carry.Summary[0]) + carry.Summary[1..] + ".");
                if (carry.LeftCount > 0)
                    _status.Text += $" — {carry.LeftCount} edited values will not survive a regenerate (see the log)";
            }
            else
            {
                Console.WriteLine("  This folder has no generation record, so the edits were not recorded for a regenerate.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"  The edits are saved, but could not be recorded for a regenerate: {ex.Message}");
        }
    }

    private bool ConfirmLoadedEdits()
    {
        foreach (var inspector in _inspectors.Values.Where(i => i.Visible)) inspector.CommitGrid();
        if (_loadedWorld?.World.ChangedFiles.Any() != true) return true;
        var choice = MessageBox.Show(this, "Save the loaded world's edits before leaving it?", "Unsaved edits", MessageBoxButtons.YesNoCancel);
        return choice == DialogResult.No || choice == DialogResult.Yes && SaveLoadedWorld();
    }

    private void CloseLoadedWorld()
    {
        if (_loadedWorld is null || !ConfirmLoadedEdits()) return;
        foreach (var inspector in _inspectors.Values) { inspector.Inspect([]); inspector.Hide(); }
        _people?.Hide();
        _people?.Retarget(null);
        _loadedViews.Clear();
        _loadedWorld = null;
        _realmFocus.Clear();
        _paintOn = false;
        _paintValue.Clear();
        _viewer.Mode = ImageView.Interaction.Pan;

        // The 3D view goes back to the generator's heightmap source the next time it is opened.
        _loadedFieldShown = null;
        _sourceGeneration++;
        _sourceShown = false;
        _solid.SetField(null, null, "Nothing to show.");
        RefreshDrapeChoices();
        Text = "CK3 Procedural Map Tool";
        ClearLoadedFrames();
        _titles.UnloadExisting();
        _writeMod.Text = "Write mod";
        _overwrite.Text = "Overwrite mod";
        _tips.SetToolTip(_preview, "Generate and preview without writing anything (F5)");
        _pendingBar.Visible = false;
        ShowLoadedShell(false);
        RefreshSettings();
        // ApplySource restores the heightmap button's label and tooltip and re-enables every
        // control the loaded mode switched off, through SetEnabled.
        ApplySource();
        _workspaceBar.SetSingle(false);
        SelectWorldView(WorldView.Map);
        SelectView("Relief");
        _status.Text = "Generator ready — choose a heightmap or build a preview";
    }

    private void ClearLoadedFrames()
    {
        _viewer.SetImage(null);
        foreach (var bitmap in _rendered.Values) bitmap.Dispose();
        _rendered.Clear();
        _focusFrame?.Dispose();
        _focusFrame = null;
    }

    /// <summary>
    /// The window as the verification tool sees it. Shown, because a form that has never been
    /// shown has no laid-out children to draw — but at zero opacity, and hidden again rather
    /// than closed, so nothing flashes and the closing handler never saves window state.
    /// </summary>
    internal void RenderLoadedPreview(string path)
    {
        double opacity = Opacity;
        Opacity = 0;
        Show();
        Application.DoEvents();
        try
        {
            using var bitmap = new Bitmap(Width, Height);
            DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        finally
        {
            Hide();
            Opacity = opacity;
        }
    }

    /// <summary>
    /// The editor's working states, one picture each, for the verification tool: every painted
    /// view with its brush on and a stroke made across the middle of the map, and the inspector
    /// of a county. Changes the opened world in memory and reverts it; nothing is saved.
    /// </summary>
    internal void RenderLoadedStates(string directory)
    {
        if (_loadedWorld is not { } loaded) return;
        double opacity = Opacity;
        Opacity = 0;
        Show();
        Application.DoEvents();
        try
        {
            foreach (string view in new[] { "Cultures", "Faiths", "Holdings" })
            {
                if (!loaded.Available(view)) continue;
                string field = LoadedWorldView.PaintField(view)!;
                var choices = loaded.PaintChoices(field);
                if (choices.Count == 0) continue;
                _paintOn = true;
                _paintValue[field] = choices[Math.Min(1, choices.Count - 1)].Key;
                SelectLoadedView(view);
                Application.DoEvents();
                if (_rendered.TryGetValue(view, out var shown))
                {
                    _paintFrom = null; _paintLast = null; _painted = 0;
                    // Sizes first: each change swaps the frame on show for a fresh one.
                    int width = shown.Width, height = shown.Height;
                    for (int x = width / 5; x < width * 4 / 5; x += 8) PaintTo(new PointF(x, height * 0.45f));
                    _paintFrom = null;
                    LoadedEditsChanged();
                    Application.DoEvents();
                }
                Shot("editor-paint-" + view.ToLowerInvariant());
            }
            _paintOn = false;
            SelectLoadedView("Counties");
            if (loaded.Titles.Values.FirstOrDefault(t => t.Tier == "c") is { } county)
            {
                _titles.Reveal(county);
                Application.DoEvents();
                Shot("editor-county");
                if (_inspectors.Values.FirstOrDefault(i => i.Visible) is { } inspector)
                {
                    using var bitmap = new Bitmap(inspector.Width, inspector.Height);
                    inspector.DrawToBitmap(bitmap, new Rectangle(0, 0, inspector.Width, inspector.Height));
                    bitmap.Save(Path.Combine(directory, "editor-county-inspector.png"), System.Drawing.Imaging.ImageFormat.Png);
                    inspector.Hide();
                }
            }

            // A regiment, and the culture window it is reached from (its Regiments… button).
            var world = loaded.World;
            if (world.Regiments.Values.OrderBy(r => world.IsEliteRegiment(r.Key) ? 0 : 1)
                    .FirstOrDefault(r => LoadedWorld.IsGeneratedRegiment(r.Key)) is { } regiment)
            {
                Inspect(regiment);
                InspectorShot("editor-regiment-inspector");
                foreach (var (label, name) in new[] { ("Terrain", "editor-regiment-terrain"), ("Counters", "editor-regiment-counters") })
                    if (regiment.Field(label) is { Table: { } table } field)
                    {
                        using var dialog = RegimentTableEditor.Build(table, field.Read(), out _);
                        dialog.Opacity = 0;
                        dialog.StartPosition = FormStartPosition.Manual;
                        dialog.Show(this);
                        Application.DoEvents();
                        using var bitmap = new Bitmap(dialog.Width, dialog.Height);
                        dialog.DrawToBitmap(bitmap, new Rectangle(0, 0, dialog.Width, dialog.Height));
                        bitmap.Save(Path.Combine(directory, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                        dialog.Hide();
                    }
                if (world.RegimentCultures(regiment.Key).FirstOrDefault() is { } key
                    && world.Entries.FirstOrDefault(e => e.Kind == "Culture" && e.Key == key) is { } culture)
                {
                    Inspect(culture);
                    InspectorShot("editor-culture-inspector");
                }
            }
        }
        finally
        {
            loaded.World.Revert();
            LoadedEditsChanged();
            Application.DoEvents();
            Hide();
            Opacity = opacity;
        }

        void Shot(string name)
        {
            using var bitmap = new Bitmap(Width, Height);
            DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
            bitmap.Save(Path.Combine(directory, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }

        void InspectorShot(string name)
        {
            Application.DoEvents();
            if (_inspectors.Values.FirstOrDefault(i => i.Visible) is not { } inspector) return;
            using var bitmap = new Bitmap(inspector.Width, inspector.Height);
            inspector.DrawToBitmap(bitmap, new Rectangle(0, 0, inspector.Width, inspector.Height));
            bitmap.Save(Path.Combine(directory, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            inspector.Hide();
        }
    }
}
