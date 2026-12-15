using System.Diagnostics;
using Ck3MapGen.Core;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The launcher pages — the start page, and the Azgaar and Quick pages it leads to — and how they
/// hand over to the Complex generator.
///
/// While one is up, the rest of the window is hidden rather than covered — the workspace bar, the
/// workspaces and the status bar — so nothing behind it can be tabbed into or take a shortcut,
/// and the caption row shows the window's title in place of the menus. Leaving puts everything
/// back exactly as it was; the workspaces are laid out once, in OnLoad, before a launcher page is
/// shown, so their splitters are already where they belong (see <see cref="OnLoad"/>).
///
/// The launcher pages share one compact window. Moving between them swaps the page in place;
/// only arriving from, or leaving for, the generator changes the window's size.
/// </summary>
public sealed partial class MainForm
{
    private readonly StartPage _start = new() { Visible = false };
    private Control? _workspaceHost;
    private Control? _statusBar;

    /// <summary>The launcher page on screen, or null when the generator is.</summary>
    private Control? _launcherPage;

    private bool _onStart => _launcherPage is not null && ReferenceEquals(_launcherPage, _start);
    private bool _onQuick => _launcherPage is not null && ReferenceEquals(_launcherPage, _quick);
    private bool _inLauncher => _launcherPage is not null;

    /// <summary>
    /// Where the generator window was, and whether it was maximised, before a launcher page shrank
    /// the window down. Put back on the way out, and saved in its place if the window is closed
    /// from a launcher page, so the compact size never becomes the generator's.
    /// </summary>
    private Rectangle _generatorBounds;
    private bool _generatorMaximized;
    private Size _generatorMinimum;

    /// <summary>Smallest the launcher may be dragged to; below it the pages drop what they can first.</summary>
    private static readonly Size StartMinimum = new(720, 520);

    /// <summary>
    /// Whether the window opens on the start page. The --edit-world launch turns it off: that
    /// window already knows what it is for, and adopts its world as soon as it is shown.
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool OpensToStartPage { get; set; } = true;

    private StartPage BuildStartPage()
    {
        _start.AzgaarPicked += () => { RememberStart("Azgaar"); ShowAzgaarPage(); };
        _start.QuickPicked += () => { RememberStart("Quick"); ShowQuickPage(); };
        _start.ComplexPicked += () => { RememberStart("Complex"); EnterComplex(); };
        _start.RememberChanged += on =>
        {
            // Saved now rather than on close: it is a choice about the next launch, and a crash
            // between here and closing should not undo it.
            _state.RememberStartChoice = on;
            if (!on) _state.StartWith = null;
            _state.Save();
        };
        _start.DarkModeToggled += () =>
        {
            _state.DarkMode = !_state.DarkMode;
            _state.Save();
            _start.SetDarkMode(_state.DarkMode);
        };
        _start.OpenWorldPicked += () => OpenGeneratedWorldAsync().Forget("open generated world");
        // With worlds flagged, the list that marks them rather than a bare folder dialog.
        _start.UpdateWorldPicked += () => (_start.WorldsFlagged ? OpenGeneratedWorldAsync() : UpdateOldWorldAsync()).Forget("update old world");
        _start.RegenLastPicked += () => RegenLastWorldAsync().Forget("regen last world");
        _start.GuidePicked += ShowWelcomeGuide;
        _start.GameFolderPicked += PickGameFolder;
        return _start;
    }

    private void ShowStartPage()
    {
        if (_busy) return;

        ShowLauncherPage(_start);
        _start.Present(Core.GameLocator.IsGameDir(_options.GameDir), _options.GameDir, _modRoot);
        _start.SetRemember(_state.RememberStartChoice, _state.StartWith);
        _start.SetDarkMode(_state.DarkMode);
        _start.SetRegenLast(LastQuickWorld() is { } last
            ? $"Make \"{last.ModName}\" again: the same Quick choices and seed ({last.Choices.Seed}), "
              + $"written over the same folder.\n{last.ModDir}"
            : null);
        _start.Focus();
        FlagWorldsFromAnotherGameAsync().Forget("check worlds against the game version");
    }

    /// <summary>
    /// Tells the start page which worlds in the mod folder carry windows patched from another
    /// version of CK3 than the one installed. Such a world still loads, with raw text and empty
    /// panels in those windows, so nothing else would point at the cause. Off the UI thread: it
    /// reads every world's record.
    /// </summary>
    private async Task FlagWorldsFromAnotherGameAsync()
    {
        string gameDir = _options.GameDir, modRoot = _modRoot;
        var (now, worlds) = await Task.Run(() =>
        {
            var found = new List<string>();
            if (Core.GameLocator.GameVersion(gameDir) is not { } installed || !Directory.Exists(modRoot)) return ("", found);
            foreach (string dir in Directory.GetDirectories(modRoot))
            {
                try
                {
                    if (RunLog.WroteFolder(dir) && RunLog.GameMismatch(dir, gameDir) is { } game)
                        found.Add($"{Path.GetFileName(dir)} (CK3 {game.Was})");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return (installed, found);
        });
        if (!IsDisposed) _start.SetWorldsToUpdate(now, worlds);
    }

    /// <summary>
    /// The last world written, when it was a Quick world that can be made again exactly: the
    /// choices the Quick page saved at its last Create, and the folder the window last wrote. The
    /// folder's own record has to agree — a Quick world, at that seed — or the two describe
    /// different worlds (a Complex or Azgaar write since, or a Quick run that was cancelled), and
    /// there is nothing to offer. Read from what is already saved, so it survives a restart.
    /// </summary>
    private (QuickChoices Choices, string ModDir, string ModName)? LastQuickWorld()
    {
        if (_state.Quick is not { } choices || _lastModDir is not { } dir || !RunLog.WroteFolder(dir)) return null;
        if (choices.ImportsHeightmap && !File.Exists(choices.HeightmapPath)) return null;

        string? quick = null, seed = null, name = null;
        try
        {
            foreach (string line in File.ReadLines(Path.Combine(dir, RunLog.FileName)))
            {
                if (line.StartsWith("====", StringComparison.Ordinal)) break;
                static string After(string l) => l[(l.IndexOf(':') + 1)..].Trim();
                if (line.StartsWith("Quick:", StringComparison.Ordinal)) quick = After(line);
                else if (line.StartsWith("Seed:", StringComparison.Ordinal)) seed = After(line);
                else if (line.StartsWith("Mod name:", StringComparison.Ordinal)) name = After(line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (quick is null || quick.StartsWith("(not a Quick world)", StringComparison.Ordinal)) return null;
        if (seed != choices.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture)) return null;
        if (string.IsNullOrWhiteSpace(name)) return null;
        return (choices, dir, name);
    }

    /// <summary>
    /// The start page's Regen last: the last Quick world made again through the Quick page's own
    /// Create, with its progress and done screens — the page is only set to the old choices first.
    /// </summary>
    private async Task RegenLastWorldAsync()
    {
        if (_busy || LastQuickWorld() is not { } last) return;
        string modRoot = Path.GetDirectoryName(Path.GetFullPath(last.ModDir)) ?? _modRoot;

        ShowLauncherPage(_quick);
        _quick.Begin(last.Choices, Core.GameLocator.IsGameDir(_options.GameDir), _options.GameDir, modRoot,
            ComplexSettingsNote());
        _quick.Repeat(last.Choices, last.ModName);
        await QuickCreateAsync(last.Choices, last.ModDir, last.ModName, modRoot);
    }

    /// <summary>
    /// Where the window opens: the start page, or — when "Remember my choice" is on and a card
    /// was picked with it — straight into Quick, or straight into the generator as it was left.
    /// </summary>
    private void OpenOnLaunch()
    {
        if (_state.RememberStartChoice && _state.StartWith == "Complex") return;
        if (_state.RememberStartChoice && _state.StartWith == "Quick")
        {
            ShowQuickPage();
            return;
        }
        if (_state.RememberStartChoice && _state.StartWith == "Azgaar")
        {
            ShowAzgaarPage();
            return;
        }
        ShowStartPage();
    }

    /// <summary>Records the card picked, if the start page is remembering choices.</summary>
    private void RememberStart(string mode)
    {
        if (!_state.RememberStartChoice || _state.StartWith == mode) return;
        _state.StartWith = mode;
        _state.Save();
    }

    /// <summary>
    /// Puts a launcher page on screen. From the generator that hides the generator and shrinks the
    /// window; from the other launcher page it is only a swap.
    /// </summary>
    private void ShowLauncherPage(Control page)
    {
        if (ReferenceEquals(_launcherPage, page)) return;
        bool arriving = _launcherPage is null;

        SuspendLayout();
        if (_launcherPage is not null)
        {
            _launcherPage.Visible = false;
        }
        else
        {
            _workspaceBar.Visible = false;
            if (_workspaceHost is not null) _workspaceHost.Visible = false;
            if (_statusBar is not null) _statusBar.Visible = false;
            if (CaptionBar is { } caption) caption.MenuHidden = true;
        }
        _launcherPage = page;
        page.Visible = true;
        ResumeLayout();

        if (arriving) ShrinkToLauncher();
    }

    /// <summary>
    /// The launcher's size: big enough for whichever launcher page wants more, so moving between
    /// them never resizes the window.
    /// </summary>
    private Size LauncherPageSize()
    {
        var start = _start.PreferredPageSize;
        var quick = _quick.PreferredPageSize;
        var azgaar = _azgaarPage.PreferredPageSize;
        return new Size(Math.Max(Math.Max(start.Width, quick.Width), azgaar.Width),
                        Math.Max(Math.Max(start.Height, quick.Height), azgaar.Height));
    }

    /// <summary>
    /// Pulls the window in around the launcher: exactly the page size plus the caption row,
    /// centred where the generator window was, so it stays on the same monitor.
    ///
    /// The frame is measured off the live window rather than asked of ClientSize. ChromeForm hands
    /// the caption strip to the client area, and the ClientSize setter would still add a stock
    /// caption's height on top.
    /// </summary>
    private void ShrinkToLauncher()
    {
        _generatorBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        _generatorMaximized = WindowState == FormWindowState.Maximized;
        _generatorMinimum = MinimumSize;

        WindowState = FormWindowState.Normal;
        MinimumSize = StartMinimum;

        var frame = Size - ClientSize;
        var page = LauncherPageSize();
        int captionH = CaptionBar?.Height ?? 0;
        var size = new Size(page.Width + frame.Width, page.Height + captionH + frame.Height);

        var centre = new Point(_generatorBounds.X + _generatorBounds.Width / 2, _generatorBounds.Y + _generatorBounds.Height / 2);
        var work = Screen.FromPoint(centre).WorkingArea;
        size = new Size(Math.Min(size.Width, work.Width), Math.Min(size.Height, work.Height));
        int x = Math.Clamp(centre.X - size.Width / 2, work.Left, work.Right - size.Width);
        int y = Math.Clamp(centre.Y - size.Height / 2, work.Top, work.Bottom - size.Height);

        Bounds = new Rectangle(new Point(x, y), size);
    }

    /// <summary>Gives the generator its window back: the size, place and maximised state it had.</summary>
    private void RestoreGeneratorWindow()
    {
        if (_generatorBounds.IsEmpty) return;

        WindowState = FormWindowState.Normal;
        MinimumSize = _generatorMinimum;
        Bounds = _generatorBounds;
        if (_generatorMaximized) WindowState = FormWindowState.Maximized;
    }

    /// <summary>
    /// The placement to remember when the window closes. On a launcher page that is the
    /// generator's, held aside, not the launcher's compact size.
    /// </summary>
    private (Rectangle Bounds, bool Maximized) PlacementToSave()
        => _inLauncher && !_generatorBounds.IsEmpty
            ? (_generatorBounds, _generatorMaximized)
            : (WindowState == FormWindowState.Normal ? Bounds : RestoreBounds, WindowState == FormWindowState.Maximized);

    /// <summary>Puts the generator back on screen. Does nothing when no launcher page is up.</summary>
    private void LeaveLauncher()
    {
        if (_launcherPage is not { } page) return;

        SuspendLayout();
        _launcherPage = null;
        page.Visible = false;
        if (_workspaceHost is not null) _workspaceHost.Visible = true;
        if (_statusBar is not null) _statusBar.Visible = true;
        _workspaceBar.Visible = true;
        if (CaptionBar is { } caption) caption.MenuHidden = false;
        ResumeLayout();

        RestoreGeneratorWindow();
    }

    /// <summary>
    /// The Complex card: the generator as it has always been, on whichever workspace was last in
    /// use. The walkthrough that used to greet the very first launch waits for this moment
    /// instead, since it describes this screen and not the start page.
    /// </summary>
    private void EnterComplex()
    {
        SelectWorkspace(_workspace);

        if (_state.WelcomeShown) return;
        _state.WelcomeShown = true;
        ShowWelcomeGuide();
    }

    /// <summary>
    /// The start page's "Update an old world…": this build's hand-kept files and GUI patches
    /// copied into a world an older build wrote, everything generated left alone. See
    /// <see cref="Emit.StaticRefresh"/>.
    /// </summary>
    private Task UpdateOldWorldAsync(string? picked = null) => UpdateOldWorldAsync(picked, opening: false);

    private enum UpdateOutcome { Cancelled, OpenAsIs, Updated, Failed }

    /// <summary>
    /// With <paramref name="opening"/>, the same question asked on the way into the editor: the
    /// dialog gains "Open as it is", and a world that cannot be updated at all is simply opened
    /// rather than explained.
    /// </summary>
    private async Task<UpdateOutcome> UpdateOldWorldAsync(string? picked, bool opening)
    {
        if (_busy) return UpdateOutcome.Cancelled;
        string modDir;
        if (picked is not null) modDir = picked;
        else
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Choose a generated world to update",
                UseDescriptionForTitle = true,
                SelectedPath = ModFolderToOpen() ?? _state.ModRoot ?? "",
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return UpdateOutcome.Cancelled;
            modDir = dialog.SelectedPath;
        }

        // On the way into the editor, a world that cannot be updated is not a problem to report.
        if (opening && (!RunLog.WroteFolder(modDir) || RunLog.RecordedSettings(modDir) is null)) return UpdateOutcome.OpenAsIs;

        if (!RunLog.WroteFolder(modDir))
        {
            MessageBox.Show(this, "That folder has no generation record (proctool.txt), so it is not a world this tool wrote. Nothing was changed.",
                "Not a generated world", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return UpdateOutcome.Failed;
        }
        if (RunLog.RecordedSettings(modDir) is not { } json)
        {
            MessageBox.Show(this, "This world's record is too old to say which settings it was made with, so it can't be updated safely. Nothing was changed.",
                "Can't update this world", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return UpdateOutcome.Failed;
        }
        if (_loadedWorld is not null && string.Equals(Path.GetFullPath(_loadedWorld.World.DirectoryPath).TrimEnd('\\'),
                Path.GetFullPath(modDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "That world is open in the editor. Close it first, then update it.",
                "World is open", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return UpdateOutcome.Failed;
        }

        var cfg = new Config.MapConfig();
        try { Preset.LoadJson(cfg, json); }
        catch (Exception ex)
        {
            if (!opening) MessageBox.Show(this, $"This world's settings could not be read ({ex.Message}). Nothing was changed.",
                "Can't update this world", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return opening ? UpdateOutcome.OpenAsIs : UpdateOutcome.Failed;
        }

        string from = RunLog.RecordedVersion(modDir) ?? "an unknown version";
        if (RunLog.FilesVersion(modDir) is { } refreshed && refreshed != from) from += $", its files updated by {refreshed}";
        string to = RunLog.ToolVersion().Split('+')[0];
        // Whether the record is enough to generate the world again; if not, why not goes in the dialog.
        string? cannotRegenerate = null;
        try { Core.Regeneration.Read(modDir); }
        catch (Exception ex) { cannotRegenerate = ex.Message; }

        // Windows patched from another version of the game are a fault to mend now, not just news missed.
        var otherGame = RunLog.GameMismatch(modDir, _options.GameDir);
        string gameNote = otherGame is not { } game ? ""
            : $"This world's interface was made from CK3 {game.Was}, and CK3 {game.Now} is installed. Until it is updated, some "
              + "windows in the game may show raw text or empty panels. Update its files fixes that.\n\n";

        var files = new TaskDialogButton("Update its files");
        var regenerate = new TaskDialogButton("Regenerate it") { Enabled = cannotRegenerate is null };
        var fresh = new TaskDialogButton("Regenerate fresh") { Enabled = cannotRegenerate is null };
        var asIs = new TaskDialogButton("Open as it is");
        var page = new TaskDialogPage
        {
            Caption = !opening ? "Update an old world"
                : otherGame is not null ? "This world is from another version of CK3" : "This world is from an older version",
            Heading = opening
                ? $"\"{Path.GetFileName(modDir)}\" was written by {from}. Update it to this version ({to}) before editing?"
                : $"Update \"{Path.GetFileName(modDir)}\" (written by {from}) to this version ({to})?",
            Text = gameNote + (opening ? "It opens and edits fine as it is, and your edits survive an update made later; this is asked once.\n\n" : "")
                 + "Update its files copies in this version's fixes and hand-written content: events, decisions, mechanics "
                 + "and interface. The map, realms, people, cultures, faiths and history stay exactly as they are, so "
                 + "features that are generated per world won't appear. Every file it replaces is backed up first.\n\n"
                 + "Regenerate it writes the whole world again from its own record (same heightmap, seed and settings), "
                 + "so it gains everything this version generates. Edits saved in the world editor and files you changed "
                 + "by hand are carried across, and the world as it is now is backed up first. It takes as long as "
                 + "generating it did. If this version would no longer make the same map, it stops and asks.\n\n"
                 + "Regenerate fresh does the same but carries nothing across: the world comes out as the generator "
                 + "makes it, without your editor edits or hand-changed files. They are backed up, not put back.\n\n"
                 + (cannotRegenerate is null
                     ? "Either is best done before starting a new campaign; a save in progress keeps most of its own state."
                     : "This world can't be regenerated from here: " + cannotRegenerate),
            Icon = otherGame is not null ? TaskDialogIcon.Warning : TaskDialogIcon.Information,
            DefaultButton = files,
        };
        page.Buttons.Add(files);
        page.Buttons.Add(regenerate);
        page.Buttons.Add(fresh);
        if (opening) page.Buttons.Add(asIs);
        page.Buttons.Add(TaskDialogButton.Cancel);
        var answer = TaskDialog.ShowDialog(this, page);
        if (answer == regenerate)
        {
            bool done = await RegenerateOldWorldAsync(modDir);
            await FlagWorldsFromAnotherGameAsync();
            return done ? UpdateOutcome.Updated : UpdateOutcome.Failed;
        }
        if (answer == fresh)
        {
            // Said in numbers before anything is dropped; a world with nothing to lose is not asked.
            int edits = 0, byHand = 0;
            try
            {
                edits = EditOverlay.Load(Path.Combine(modDir, EditOverlay.FileName))?.Count ?? 0;
                byHand = Core.ModManifest.Scan(modDir)?.Count ?? 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
            if (edits + byHand > 0 && MessageBox.Show(this,
                    $"\"{Path.GetFileName(modDir)}\" has {edits} saved editor edit{(edits == 1 ? "" : "s")} and {byHand} file{(byHand == 1 ? "" : "s")} changed by hand. "
                    + "A fresh regenerate leaves them out of the new world, along with anything added or removed in the world editor. "
                    + "The world as it is now is backed up first.\n\nRegenerate fresh?",
                    "Regenerate fresh", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                return UpdateOutcome.Cancelled;
            bool remade = await RegenerateOldWorldAsync(modDir, fresh: true);
            await FlagWorldsFromAnotherGameAsync();
            return remade ? UpdateOutcome.Updated : UpdateOutcome.Failed;
        }
        if (answer == asIs) return UpdateOutcome.OpenAsIs;
        if (answer != files) return UpdateOutcome.Cancelled;

        string gameDir = _options.GameDir;
        try
        {
            _busy = true;
            UseWaitCursor = true;
            Emit.StaticRefresh.Result result;
            try { result = await Task.Run(() => Emit.StaticRefresh.Run(modDir, gameDir, cfg)); }
            catch (Core.SaveBreakingException breaking)
            {
                // Nothing was written. The user may have no campaign on this world, so it is theirs to decide.
                UseWaitCursor = false;
                var go = MessageBox.Show(this,
                    breaking.Message + "\n\nIf you have no campaign in progress on this world, updating is fine. Update anyway?",
                    "This update would break saved campaigns", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (go != DialogResult.Yes) { _status.Text = $"{Path.GetFileName(modDir)} was left as it was"; return UpdateOutcome.Cancelled; }
                UseWaitCursor = true;
                result = await Task.Run(() => Emit.StaticRefresh.Run(modDir, gameDir, cfg, force: true));
            }
            UseWaitCursor = false;

            string summary = result.Updated + result.Added == 0
                ? "Its hand-written files were already current."
                : $"{result.Updated} file(s) updated and {result.Added} added.";
            summary += result.Saves switch
            {
                { Safe: false } => "\n\nCampaigns saved on this world before the update will not load correctly.",
                { Losses.Count: > 0 } saves => "\n\nCampaigns saved on this world still load. A few things this version no longer has "
                                               + "will be dropped from them:\n" + string.Join("\n", saves.Losses.Take(8)),
                _ => "\n\nCampaigns saved on this world still fit it.",
            };
            if (!result.GuiRefreshed) summary += "\n\nThe game folder wasn't found, so the interface patches were not refreshed.";
            if (result.BackupDir is { } backup) summary += $"\n\nReplaced files were backed up to:\n{backup}";
            MessageBox.Show(this, $"\"{Path.GetFileName(modDir)}\" is updated. {summary}", "World updated",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            await FlagWorldsFromAnotherGameAsync();
            return UpdateOutcome.Updated;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not update the world", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return UpdateOutcome.Failed;
        }
        finally { UseWaitCursor = false; _busy = false; }
    }

    /// <summary>
    /// The other answer to "Update an old world…": the world written again from its own record by
    /// this build (<see cref="Core.Regeneration"/>). It runs as this program's own command line in
    /// a second process, so it is exactly the write the record describes and nothing the window
    /// has loaded leaks into it; its output is kept beside the backups.
    /// </summary>
    private async Task<bool> RegenerateOldWorldAsync(string modDir, bool fresh = false)
    {
        if (Environment.ProcessPath is not { } exe) return false;
        string name = Path.GetFileName(modDir.TrimEnd('\\', '/'));
        string gameDir = _options.GameDir;

        async Task<(int Code, List<string> Lines)> Run(bool force)
        {
            var info = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            info.ArgumentList.Add("--regenerate-world");
            info.ArgumentList.Add(modDir);
            if (force) info.ArgumentList.Add("--force");
            if (fresh) info.ArgumentList.Add("--fresh");
            if (Core.GameLocator.IsGameDir(gameDir)) { info.ArgumentList.Add("--game"); info.ArgumentList.Add(gameDir); }

            var lines = new List<string>();
            void Take(string? line)
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                lock (lines) lines.Add(line);
                if (IsHandleCreated) BeginInvoke(() => _status.Text = $"Regenerating {name}: {line.Trim()}");
            }

            using var process = new Process { StartInfo = info };
            process.OutputDataReceived += (_, e) => Take(e.Data);
            process.ErrorDataReceived += (_, e) => Take(e.Data);
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync();
            process.WaitForExit();
            return (process.ExitCode, lines);
        }

        try
        {
            _busy = true;
            UseWaitCursor = true;
            var (code, lines) = await Run(force: false);

            if (code == Core.Regeneration.DifferentWorld)
            {
                UseWaitCursor = false;
                string why = lines.LastOrDefault(l => l.StartsWith("Same-world check", StringComparison.Ordinal)) ?? "";
                var go = MessageBox.Show(this,
                    $"This version no longer makes the same map from \"{name}\"'s record, so nothing was changed.\n\n{why}\n\n"
                    + "Regenerating anyway gives a different world in the same folder: "
                    + (fresh ? "" : "saved edits are carried only where the thing they name still exists, and ")
                    + "a campaign saved on the old world won't fit it. The world as "
                    + "it is now is backed up first.\n\nRegenerate anyway?",
                    "Not the same world", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (go != DialogResult.Yes) { _status.Text = $"{name} was left as it was"; return false; }
                UseWaitCursor = true;
                (code, lines) = await Run(force: true);
            }
            UseWaitCursor = false;

            string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ck3MapGen",
                "WorldBackups", name, "last-regenerate.log");
            try { Directory.CreateDirectory(Path.GetDirectoryName(log)!); File.WriteAllLines(log, lines); }
            catch (IOException) { }

            if (code != 0)
            {
                string last = string.Join("\n", lines.TakeLast(6));
                _status.Text = $"{name} could not be regenerated";
                MessageBox.Show(this, $"Regenerating \"{name}\" did not finish (exit code {code}).\n\n{last}\n\nThe full output is in:\n{log}",
                    "Could not regenerate the world", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            // The lines that say what became of the user's own work, and whether it is the same world.
            string[] tell = ["edits:", "not carried:", "hand edits:", "The same world", "Not entirely the same world", "is backed up to",
                Core.SaveVerdict.Prefix];
            var summary = lines.Select(l => l.Trim()).Where(l => tell.Any(t => l.Contains(t, StringComparison.Ordinal))).ToList();

            // The save check can only speak after a regenerate has written; the backup is the way back.
            bool breaks = lines.Any(l => l.StartsWith(Core.SaveVerdict.Prefix, StringComparison.Ordinal) && l.Contains("NOT SAFE", StringComparison.Ordinal));
            _status.Text = $"{name} regenerated with this version";
            MessageBox.Show(this, $"\"{name}\" is regenerated with this version."
                + (breaks ? " Campaigns saved on it before this will not load correctly; the world as it was is in the backup named below." : "")
                + $"\n\n{string.Join("\n\n", summary)}",
                "World regenerated", MessageBoxButtons.OK, breaks ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not regenerate the world", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally { UseWaitCursor = false; _busy = false; }
    }

    private void UpdateStartPageFolders()
    {
        bool found = Core.GameLocator.IsGameDir(_options.GameDir);
        _start.SetGameFolder(found, _options.GameDir, _modRoot);
        _quick.SetGameFolder(found, _options.GameDir);
        _azgaarPage.SetGameFolder(found, _options.GameDir);
    }
}
