using Ck3MapGen.Core;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The structural side of the world editor in the window: things added and removed, people and
/// who holds what. Each such change reopens the world over new text
/// (<see cref="LoadedWorld.Restructure"/>), so what the window holds is swapped for a new view,
/// and undo steps back across the swap to the view before it.
/// </summary>
public sealed partial class MainForm
{
    /// <summary>The views of the worlds on the current undo chain, so stepping back to one is a swap and not a rebuild.</summary>
    private readonly Dictionary<LoadedWorld, LoadedWorldView> _loadedViews = new(ReferenceEqualityComparer.Instance);

    private PeopleWindow? _people;

    internal ToolTip Tips => _tips;

    internal void InspectLoadedEntry(WorldEntry entry) => Inspect(entry);

    /// <summary>
    /// Makes one structural change to the opened world. <paramref name="change"/> says what, on
    /// the surgery it is handed; a refusal is shown and nothing changes. Returns whether it was made.
    /// </summary>
    internal bool RunSurgery(string label, Action<WorldSurgery> change)
    {
        if (_loadedWorld is not { } loaded || _busy) return false;
        foreach (var inspector in _inspectors.Values.Where(i => i.Visible)) inspector.CommitGrid();
        loaded.World.Checkpoint();

        var surgery = new WorldSurgery(loaded.World);
        LoadedWorldView next;
        try
        {
            using (new WaitCursorFor(this))
            {
                change(surgery);
                next = new LoadedWorldView(surgery.Apply(label), loaded);
            }
        }
        catch (ArgumentException refused)
        {
            MessageBox.Show(ActiveForm ?? this, refused.Message, "World editor", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        catch (Exception failure)
        {
            Console.WriteLine(failure);
            MessageBox.Show(ActiveForm ?? this, "That change could not be made, and nothing was changed:\n\n" + failure.Message, "World editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        _loadedViews[loaded.World] = loaded;
        SwapLoadedWorld(next);
        Console.WriteLine(label + ".");
        foreach (string note in surgery.Notes) Console.WriteLine("  " + note);
        _status.Text = surgery.Notes.Count > 0 ? $"{label} — {surgery.Notes.Count} note(s) in the log" : label;
        return true;
    }

    /// <summary>Puts another view of the same mod on show: after a structural change, or an undo or redo across one.</summary>
    private void SwapLoadedWorld(LoadedWorldView view)
    {
        _loadedViews[view.World] = view;
        _loadedWorld = view;
        _realmFocus.Clear();   // they are shells of the view that was
        _titles.LoadExisting(view.Roots);
        ShowLoadedShell(true);

        _rendered.Remove("CK3 ground", out var ground);
        var stale = _rendered.Values.ToList();
        _rendered.Clear();
        if (ground is not null) _rendered["CK3 ground"] = ground;
        SelectLoadedView(_view);
        foreach (var bitmap in stale) bitmap.Dispose();

        foreach (var inspector in _inspectors.Values) inspector.Retarget(view, () => LoadedEditsChanged());
        _people?.Retarget(view);
        ShowLoadedPending();
        if (_drape.SelectedItem is string drape && drape != "CK3 ground") UpdateDrape();
    }

    /// <summary>Undo or redo across a structural change, when the world itself has no step left that way.</summary>
    private bool StepAcrossWorlds(bool redo)
    {
        if (_loadedWorld is not { } loaded) return false;
        var to = redo ? loaded.World.Later : loaded.World.Earlier;
        if (to is null) return false;
        string label = (redo ? to : loaded.World).RestructureLabel ?? "Change";
        SwapLoadedWorld(_loadedViews.GetValueOrDefault(to) ?? new LoadedWorldView(to, loaded));
        _status.Text = $"{(redo ? "Redid" : "Undid")}: {label}";
        return true;
    }

    /// <summary>
    /// Revert all, when a structural change is pending: the files cannot simply drop their
    /// edits, so the window goes back to the world as it was first opened, with nothing pending.
    /// </summary>
    private void RevertLoadedStructure()
    {
        if (_loadedWorld is not { } loaded) return;
        var root = loaded.World;
        while (root.Earlier is { } earlier) root = earlier;
        root.Revert();
        root.Checkpoint("Revert all to the last save");
        SwapLoadedWorld(_loadedViews.GetValueOrDefault(root) ?? new LoadedWorldView(root, loaded));
        _status.Text = "Reverted to the last save";
    }

    /// <summary>After a save: the worlds either side of this one can no longer be stepped to.</summary>
    private void ForgetOtherLoadedViews()
    {
        if (_loadedWorld is not { } loaded) return;
        _loadedViews.Clear();
        _loadedViews[loaded.World] = loaded;
    }

    /// <summary>
    /// The structural edits driven through the window, for the verification tool: a person added,
    /// the People window and a question form drawn, an inspector carried across the change, undo
    /// and redo across it, and everything reverted. Nothing is saved.
    /// </summary>
    internal void RenderLoadedPeople(string directory, Action<bool, string> check)
    {
        if (_loadedWorld is not { } loaded) return;
        double opacity = Opacity;
        Opacity = 0;
        Show();
        Application.DoEvents();
        try
        {
            var world = loaded.World;
            string top = world.Holders.Where(h => world.Characters.ContainsKey(h.Value)).OrderByDescending(h => "bcdkeh".IndexOf(h.Key[0])).First().Value;
            var ruler = world.Characters[top];
            bool mother = ruler.Value("female") == "yes";
            int people = world.Characters.Count;

            string child = "";
            // Born twenty years after the parent: a fixed date failed WorldSurgery's age rule on any
            // real world whose top ruler was born after 878.
            int parentBorn = LoadedWorld.DateNumber(ruler.Value("Birth date")) / 10000;
            string birth = parentBorn > 0 ? $"{parentBorn + 20}.1.1" : "890.1.1";
            check(RunSurgery("Add Testa", s => child = s.AddCharacter(new("Testa", true, ruler.Value("culture"), ruler.Value("religion"), birth)
                { Father = mother ? null : top, Mother = mother ? top : null, House = ruler.Value("dynasty_house") is { Length: > 0 } house ? house : null })),
                "A structural change runs through the window");
            check(!ReferenceEquals(_loadedWorld, loaded) && _loadedWorld!.World.Characters.Count == people + 1 && _undo.Enabled
                  && _pendingBar.Visible, "The window holds the new world, with something to undo and to save");

            ShowPeople(hidden: true);
            _people!.Show(top);
            Application.DoEvents();
            using (var shot = new Bitmap(_people.Width, _people.Height))
            {
                _people.DrawToBitmap(shot, new Rectangle(0, 0, _people.Width, _people.Height));
                shot.Save(Path.Combine(directory, "editor-people.png"), System.Drawing.Imaging.ImageFormat.Png);
            }

            Inspect(_loadedWorld.World.Characters[child]);
            Application.DoEvents();
            var inspector = _inspectors.Values.First(i => i.Visible);
            check(RunSurgery("Testa: trait brave", s => s.SetTrait(child, "brave", true)) && inspector.Visible && inspector.Text == "Testa",
                "An open inspector follows its character across the change");
            check(RunSurgery("Remove Testa", s => s.DeleteCharacter(child)) && !inspector.Visible, "An inspector closes when its character is removed");

            StepLoaded(redo: false);
            StepLoaded(redo: false);
            StepLoaded(redo: false);
            Application.DoEvents();
            check(ReferenceEquals(_loadedWorld, loaded) && !loaded.World.ChangedFiles.Any() && _redo.Enabled,
                "Undo steps back across each change to the world as opened");
            StepLoaded(redo: true);
            check(_loadedWorld!.World.Characters.ContainsKey(child) && _loadedWorld.World.ChangedFiles.Any(), "Redo crosses forward again");
            RevertAll();
            Application.DoEvents();
            check(ReferenceEquals(_loadedWorld, loaded) && !loaded.World.ChangedFiles.Any() && !_pendingBar.Visible, "Revert all goes back to the world as opened");

            // A wilderness stroke across the middle of the Holdings view: one change, then undone.
            if (WorldSurgery.HasWilderness(world) && loaded.Available("Holdings"))
            {
                int wildBefore = world.Governments.Count(g => g.Key[0] == 'c' && g.Value == LoadedWorld.WildernessGovernment);
                _paintOn = true;
                _paintValue["holding"] = LoadedWorldView.WildBrush;
                SelectLoadedView("Holdings");
                Application.DoEvents();
                check(_legendBar.Controls["loadedPaintValue"] is ComboBox { SelectedItem: var picked } && picked?.ToString()?.Contains("Wilderness") == true,
                    "The Holdings brush offers wilderness");
                if (_rendered.TryGetValue("Holdings", out var shown))
                {
                    int width = shown.Width, height = shown.Height;
                    _paintFrom = null; _paintLast = null; _painted = 0;
                    for (int x = width / 5; x < width * 4 / 5; x += 8) PaintTo(new PointF(x, height * 0.45f));
                    int crossed = loaded.PendingWild.Count;
                    _wildAnswer = true;
                    EndWildStroke();
                    _wildAnswer = null;
                    Application.DoEvents();
                    var after = _loadedWorld!.World;
                    int wildAfter = after.Governments.Count(g => g.Key[0] == 'c' && g.Value == LoadedWorld.WildernessGovernment);
                    check(crossed > 0 && !ReferenceEquals(_loadedWorld, loaded) && wildAfter == wildBefore + crossed && loaded.PendingWild.Count == 0,
                        $"A wilderness stroke turns the {crossed} counties it crossed wild in one change");
                    using (var shot = new Bitmap(Width, Height))
                    {
                        DrawToBitmap(shot, new Rectangle(0, 0, Width, Height));
                        shot.Save(Path.Combine(directory, "editor-paint-wilderness.png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                    StepLoaded(redo: false);
                    check(ReferenceEquals(_loadedWorld, loaded), "One undo takes the whole stroke back");
                }
                _paintOn = false;
                SelectLoadedView("Counties");
            }

            // A realm stroke across the middle of the Realms view for the biggest realm's ruler:
            // one change, every county crossed theirs, nothing new for Check world, then undone.
            if (loaded.Available("Realms") && loaded.PaintChoices(LoadedWorldView.HolderField) is { Count: > 0 } rulers)
            {
                string brushRuler = rulers[0].Key;
                _paintOn = true;
                _paintValue[LoadedWorldView.HolderField] = brushRuler;
                SelectLoadedView("Realms");
                Application.DoEvents();
                check(_legendBar.Controls["loadedPaintValue"] is ComboBox { SelectedItem: PaintChoice { Key: var shownKey } } && shownKey == brushRuler,
                    "The Realms view has a brushRuler brush");
                if (_rendered.TryGetValue("Realms", out var shown))
                {
                    int width = shown.Width, height = shown.Height;
                    _paintFrom = null; _paintLast = null; _painted = 0;
                    loaded.PendingRuler = brushRuler;
                    for (int x = width / 5; x < width * 4 / 5; x += 8) PaintTo(new PointF(x, height * 0.45f));
                    var crossed = loaded.PendingRealm.ToList();
                    _realmAnswer = true;
                    EndRealmStroke();
                    _realmAnswer = null;
                    Application.DoEvents();
                    var after = _loadedWorld!.World;
                    check(crossed.Count > 0 && !ReferenceEquals(_loadedWorld, loaded) && crossed.All(c => after.Holders.GetValueOrDefault(c) == brushRuler) && loaded.PendingRealm.Count == 0,
                        $"A realm stroke gives the {crossed.Count} counties it crossed to {after.Characters.GetValueOrDefault(brushRuler)?.Name ?? brushRuler} in one change");
                    var fresh = WorldChecks.New(loaded.ProblemsAtOpen, WorldChecks.Run(after)).Where(p => p.Serious).ToList();
                    foreach (var problem in fresh.Take(10)) Console.WriteLine($"    new: {problem.Name}: {problem.Message}");
                    check(fresh.Count == 0, $"A realm stroke leaves no new serious problem ({fresh.Count})");
                    using (var shot = new Bitmap(Width, Height))
                    {
                        DrawToBitmap(shot, new Rectangle(0, 0, Width, Height));
                        shot.Save(Path.Combine(directory, "editor-paint-realms.png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                    StepLoaded(redo: false);
                    check(ReferenceEquals(_loadedWorld, loaded), "One undo takes the whole realm stroke back");
                }
                _paintOn = false;
                SelectLoadedView("Counties");
            }

            using var ask = new AskDialog("New title", "A duchy, kingdom or empire. It starts empty.", "Add",
            [
                new AskField("Name:", "Testmark"), new AskField("Rank:", "k", [("d", "Duchy"), ("k", "Kingdom"), ("e", "Empire")]),
                new AskField("Capital:", "", LoadedTitles(k => k[0] == 'c')), new AskField("Titular:", Tick: true),
            ]) { Opacity = 0, StartPosition = FormStartPosition.Manual };
            ask.Show();
            Application.DoEvents();
            using (var shot = new Bitmap(ask.Width, ask.Height))
            {
                ask.DrawToBitmap(shot, new Rectangle(0, 0, ask.Width, ask.Height));
                shot.Save(Path.Combine(directory, "editor-ask.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            ask.Hide();
        }
        finally
        {
            _people?.Hide();
            foreach (var inspector in _inspectors.Values) inspector.Hide();
            Hide();
            Opacity = opacity;
        }
    }

    private void ShowPeople(bool hidden = false)
    {
        if (_loadedWorld is not { } loaded) return;
        if (_people is null || _people.IsDisposed)
        {
            _people = new PeopleWindow(this) { Opacity = hidden ? 0 : 1 };
            var screen = Screen.FromControl(this).WorkingArea;
            _people.Location = new Point(Math.Max(screen.Left, Bounds.Left + Dpi.S(60)), Math.Max(screen.Top, Bounds.Top + Dpi.S(90)));
        }
        _people.Retarget(loaded);
        if (!_people.Visible) _people.Show(this);
        _people.BringToFront();
    }

    /// <summary>
    /// The editor's way back to the world as the generator makes it: the open world written again
    /// from its own record with nothing carried across (<c>--regenerate-world --fresh</c>), then
    /// opened again. Says first what that leaves out, unsaved changes included.
    /// </summary>
    private async Task RegenerateLoadedFreshAsync()
    {
        if (_loadedWorld is not { } loaded || _busy) return;
        foreach (var inspector in _inspectors.Values.Where(i => i.Visible)) inspector.CommitGrid();
        string dir = loaded.World.DirectoryPath, name = Path.GetFileName(dir.TrimEnd('\\', '/'));

        try { Regeneration.Read(dir); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"\"{name}\" can't be regenerated from here: {ex.Message}", "Regenerate fresh", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        int edits = 0, byHand = 0, unsaved = loaded.World.ChangedFiles.Count();
        try
        {
            edits = EditOverlay.Load(Path.Combine(dir, EditOverlay.FileName))?.Count ?? 0;
            byHand = ModManifest.Scan(dir)?.Count ?? 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }

        var go = new TaskDialogButton("Regenerate fresh");
        var page = new TaskDialogPage
        {
            Caption = "Regenerate fresh",
            Heading = $"Write \"{name}\" again as the generator makes it?",
            Text = "The whole world is written again from its own record: the same heightmap, seed and settings, with this version of the tool. "
                 + "Nothing you changed is carried across.\n\n"
                 + $"Left out: {edits} saved editor edit{(edits == 1 ? "" : "s")}, {byHand} file{(byHand == 1 ? "" : "s")} changed by hand, "
                 + "anything added or removed in the editor"
                 + (unsaved > 0 ? $", and the unsaved changes in {unsaved} file{(unsaved == 1 ? "" : "s")} open now" : "") + ".\n\n"
                 + "The world as it is on disk is backed up first (everything but gfx). It takes as long as generating it did, "
                 + "and the world reopens when it is done. If this version would no longer make the same map, it stops and asks.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { go, TaskDialogButton.Cancel },
            DefaultButton = TaskDialogButton.Cancel,
        };
        if (TaskDialog.ShowDialog(this, page) != go) return;

        foreach (var inspector in _inspectors.Values) { inspector.Inspect([]); inspector.Hide(); }
        _people?.Hide();
        if (!await RegenerateOldWorldAsync(dir, fresh: true)) return;   // it has said why; the open world is as it was

        try
        {
            UseWaitCursor = true;
            _busy = true;
            string gameDir = _options.GameDir;
            var view = await Task.Run(() => new LoadedWorldView(LoadedWorld.Open(dir)) { GameDir = GameLocator.IsGameDir(gameDir) ? gameDir : null });
            UseWaitCursor = false;
            AdoptLoadedWorld(view);
            _status.Text = $"{name} regenerated fresh and reopened";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not reopen the world", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { UseWaitCursor = false; _busy = false; }
    }

    // --- Add and remove ---------------------------------------------------------------------------

    private ContextMenuStrip BuildLoadedAddMenu()
    {
        var menu = Theme.MakeMenu();
        menu.Items.Add("New title…", null, (_, _) => AddLoadedTitle());
        menu.Items.Add("New dynasty…", null, (_, _) => AddLoadedDynasty());
        menu.Items.Add("Copy a culture…", null, (_, _) => CopyLoaded("Culture"));
        menu.Items.Add("Copy a faith…", null, (_, _) => CopyLoaded("Faith"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Remove a title…", null, (_, _) => RemoveLoadedTitle());
        menu.Items.Add("Remove a house…", null, (_, _) => RemoveLoadedHouse());
        menu.Items.Add("Remove a culture…", null, (_, _) => RemoveLoaded("Culture"));
        menu.Items.Add("Remove a faith…", null, (_, _) => RemoveLoaded("Faith"));
        return menu;
    }

    private static IReadOnlyList<(string Key, string Label)> LoadedChoices(IEnumerable<WorldEntry> entries)
        => [.. entries.Select(e => (e.Key, $"{e.Name}  [{e.Key}]"))];

    private IReadOnlyList<(string Key, string Label)> LoadedKind(string kind, bool vanilla = false)
    {
        var world = _loadedWorld!.World;
        var inherited = !vanilla ? [] : kind == "Culture" ? world.InheritedCultures : world.InheritedFaiths;
        return [.. LoadedChoices(world.Entries.Where(e => e.Kind == kind)), .. inherited.Select(k => (k, k + " (vanilla)"))];
    }

    private IReadOnlyList<(string Key, string Label)> LoadedTitles(Func<string, bool> which)
        => LoadedChoices(_loadedWorld!.World.Titles.Values.Where(t => which(t.Key)).OrderByDescending(t => "bcdkeh".IndexOf(t.Key[0])).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase));

    /// <summary>The title selected in the tree, when exactly one is.</summary>
    private string? SelectedLoadedTitle => _titles.Selected.Count == 1 ? _titles.Selected[0].Key : null;

    private void AddLoadedTitle()
    {
        if (_loadedWorld is not { } loaded) return;
        string? selected = SelectedLoadedTitle;
        string under = selected is not null && selected[0] is 'k' or 'e' or 'h' ? selected : "";
        var a = AskDialog.Ask(this, "New title",
            "A duchy, kingdom or empire. It starts empty: move counties or duchies into it by setting their de jure liege, and grant it to someone in People. Counties and baronies are the map's and cannot be added here.",
            "Add",
            new AskField("Name:"),
            new AskField("Rank:", under.Length > 0 && under[0] == 'k' ? "d" : "k", [("d", "Duchy"), ("k", "Kingdom"), ("e", "Empire")]),
            new AskField("De jure liege:", under, LoadedTitles(k => k[0] is 'k' or 'e' or 'h'), Optional: true),
            new AskField("Capital:", "", LoadedTitles(k => k[0] == 'c')),
            new AskField("Titular (no land of its own):", Tick: true));
        if (a is null) return;
        var colour = Color.FromArgb(255, Random.Shared.Next(40, 220), Random.Shared.Next(40, 220), Random.Shared.Next(40, 220));
        string key = "";
        if (RunSurgery($"Add {a[0]}", s => key = s.AddTitle(a[1][0], a[0], a[2].Length == 0 ? null : a[2], a[3], (colour.R, colour.G, colour.B), a[4] == "yes"))
            && _loadedWorld!.Titles.GetValueOrDefault(key) is { } shell)
            _titles.Reveal(shell);
    }

    private void AddLoadedDynasty()
    {
        if (_loadedWorld is null) return;
        var a = AskDialog.Ask(this, "New dynasty", "A dynasty and its founding house share the name. Put people in it from People.", "Add",
            new AskField("Name:"), new AskField("Culture:", "", LoadedKind("Culture", vanilla: true)));
        if (a is not null) RunSurgery($"Add the dynasty {a[0]}", s => s.AddDynasty(a[0], a[1]));
    }

    private void CopyLoaded(string kind)
    {
        if (_loadedWorld is null) return;
        var choices = LoadedKind(kind);
        if (choices.Count == 0) { MessageBox.Show(this, $"This world defines no {kind.ToLowerInvariant()} of its own to copy.", "World editor"); return; }
        string noun = kind.ToLowerInvariant();
        var a = AskDialog.Ask(this, $"Copy a {noun}",
            kind == "Culture"
                ? "The new culture starts as a copy — ethos, traditions, names, looks — under its own name, and is added last in the file, which keeps campaigns already saved on this world working. Change it in its inspector, then paint it onto counties."
                : "The new faith starts as a copy in the same religion — tenets, doctrines, holy sites, icon — under its own name. Change it in its inspector, then paint it onto counties.",
            "Copy",
            new AskField("Copy of:", choices[0].Key, choices), new AskField("Name:"));
        if (a is null) return;
        string key = "";
        if (RunSurgery($"Add the {noun} {a[1]}", s => key = kind == "Culture" ? s.DuplicateCulture(a[0], a[1]) : s.DuplicateFaith(a[0], a[1]))
            && _loadedWorld!.World.Entries.FirstOrDefault(e => e.Kind == kind && e.Key == key) is { } entry)
            Inspect(entry);
    }

    private void RemoveLoaded(string kind)
    {
        if (_loadedWorld is null) return;
        var choices = LoadedKind(kind);
        if (choices.Count == 0) { MessageBox.Show(this, $"This world defines no {kind.ToLowerInvariant()} of its own.", "World editor"); return; }
        string noun = kind.ToLowerInvariant();
        var a = AskDialog.Ask(this, $"Remove a {noun}",
            $"Its counties, people{(kind == "Culture" ? " and dynasties" : "")} go to the {noun} you name. Generated text elsewhere in the mod that still names it is listed in the log."
            + (kind == "Culture" ? " Removing any culture but the last shifts the ones after it, which breaks campaigns already saved on this world; the save will warn." : ""),
            "Remove",
            new AskField("Remove:", "", choices), new AskField("Replace with:", "", LoadedKind(kind, vanilla: true)));
        if (a is null) return;
        string name = _loadedWorld.World.Localized(a[0]);
        RunSurgery($"Remove the {noun} {name}", s => { if (kind == "Culture") s.DeleteCulture(a[0], a[1]); else s.DeleteFaith(a[0], a[1]); });
    }

    private void RemoveLoadedTitle()
    {
        if (_loadedWorld is not { } loaded) return;
        string selected = SelectedLoadedTitle is { } key && key[0] is 'd' or 'k' or 'e' ? SelectedLoadedTitle! : "";
        var a = AskDialog.Ask(this, "Remove a title",
            "A duchy, kingdom or empire with nothing left under it de jure. Its holder simply stops holding it, and its vassals answer to its liege.",
            "Remove", new AskField("Title:", selected, LoadedTitles(k => k[0] is 'd' or 'k' or 'e')));
        if (a is not null) RunSurgery($"Remove {loaded.World.Titles[a[0]].Name}", s => s.DeleteTitle(a[0]));
    }

    private void RemoveLoadedHouse()
    {
        if (_loadedWorld is not { } loaded) return;
        var a = AskDialog.Ask(this, "Remove a house", "Its members become lowborn. A dynasty goes with its last house.", "Remove",
            new AskField("House:", "", LoadedChoices(loaded.World.Houses.Values.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase))));
        if (a is not null) RunSurgery($"Remove the house {loaded.World.Houses[a[0]].Name}", s => s.DeleteHouse(a[0]));
    }
}
