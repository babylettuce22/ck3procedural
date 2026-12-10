using Ck3MapGen.Core;

namespace Ck3MapGen.Tools;

/// <summary>
/// The base game opened in the world editor and edited into a mod of its own
/// (<see cref="LoadedWorld.OpenGame"/>): opening writes nothing, every inherited file round-trips
/// byte for byte (Windows-1252 history files included), a save copies only the edited game files
/// into the mod with only the edited lines changed, and the mod reopens with the edits as its own.
/// </summary>
internal static class GameEditChecks
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);

    /// <summary>This process's GDI and USER handle counts (Windows caps each at 10,000 by default).</summary>
    private static string Handles()
    {
        var self = System.Diagnostics.Process.GetCurrentProcess().Handle;
        return $"GDI {GetGuiResources(self, 0)}, USER {GetGuiResources(self, 1)}, {System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 >> 20} MB";
    }

    public static int Run(string gameDir, string target)
    {
        int failures = 0;
        CrashLog.Silent = true;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {label}");
            if (!ok) failures++;
        }

        target = Path.GetFullPath(target);
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            Console.Error.WriteLine($"{target} must be a new or empty folder.");
            return 1;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var world = LoadedWorld.OpenGame(gameDir, target);
        Console.WriteLine($"Opened the game in {sw.Elapsed.TotalSeconds:F1} s: {world.Entries.Count:N0} entries, {world.Titles.Count:N0} titles, "
            + $"{world.Characters.Count:N0} characters, {world.Provinces.Count:N0} province histories, {world.Files.Count:N0} files.");
        Check(!Directory.Exists(target) || !Directory.EnumerateFileSystemEntries(target).Any(), "Opening writes nothing");
        Check(world.Characters.Count > 10_000 && world.Holders.Count > 1_000, "The game's people and holders are read");

        int lossy = 0;
        foreach (var file in world.Files.Where(f => f.Inherited))
            if (!file.Bytes().AsSpan().SequenceEqual(File.ReadAllBytes(file.SourcePath))) lossy++;
        Check(lossy == 0, $"Every inherited file round-trips byte for byte ({lossy} do not)");
        var latin = world.Files.FirstOrDefault(f => f.SourcePath.EndsWith("k_castille.txt", StringComparison.OrdinalIgnoreCase));
        Check(latin is not null, "A Windows-1252 title history (k_castille.txt) is read");

        Check(world.Save() == 0 && !File.Exists(Path.Combine(target, "descriptor.mod")), "A save with no edits writes nothing");

        // Three edits in three kinds of game file: English text, province history, character history.
        var county = world.Titles.Values.First(t => t.Key[0] == 'c' && t.Field("Name")?.Write is not null);
        string oldName = county.Name;
        county.Field("Name")!.Write!("Testerburg");
        var province = world.Provinces.Values.First(p => p.Field("culture")?.Write is not null);
        string oldCulture = province.Value("culture").Trim();
        string newCulture = world.Entries.First(e => e.Kind == "Culture" && e.Key != oldCulture).Key;
        province.Field("culture")!.Write!(newCulture);
        var person = world.Characters.Values.First(c => c.Field("martial")?.Write is not null);
        int martial = int.Parse(person.Value("martial").Trim());
        person.Field("martial")!.Write!((martial == 20 ? 19 : martial + 1).ToString());

        var changed = world.ChangedFiles.Select(f => (f.Path, f.SourcePath)).ToList();
        Check(changed.Count == 3, $"Three edits touch three files ({changed.Count})");
        int saved = world.Save();
        Check(saved == 3, $"The save writes three files ({saved})");

        var written = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(target, p).Replace('\\', '/')).Order().ToList();
        Console.WriteLine("  Written: " + string.Join(", ", written));
        Check(written.Contains("descriptor.mod") && written.Contains(GameEditMod.MarkerFile), "The mod gets a descriptor and its marker");
        Check(written.Count == 5, "Nothing else is written");
        foreach (var (path, source) in changed)
        {
            var a = File.ReadAllLines(source, System.Text.Encoding.Latin1);
            var b = File.ReadAllLines(path, System.Text.Encoding.Latin1);
            int differ = a.Length == b.Length ? a.Zip(b).Count(p => p.First != p.Second) : -1;
            Check(differ == 1, $"{Path.GetFileName(path)}: a copy of the game's file with one line changed ({differ})");
        }
        Check(GameEditMod.Owns(target), "The folder is marked as this tool's");

        var reopened = LoadedWorld.OpenGame(gameDir, target);
        Check(reopened.Titles[county.Key].Name == "Testerburg", $"Reopened: {oldName} is Testerburg");
        Check(reopened.Provinces[province.ProvinceId > 0 ? province.ProvinceId : int.Parse(province.Key)].Value("culture").Trim() == newCulture,
            $"Reopened: province {province.Key} is {newCulture}, was {oldCulture}");
        Check(reopened.Characters[person.Key].Value("martial").Trim() != martial.ToString(), $"Reopened: {person.Name}'s martial changed");
        Check(reopened.Files.Where(f => changed.Any(c => c.Path == f.Path)).All(f => !f.Inherited),
            "Reopened: the edited files are now the mod's own");
        Check(reopened.Titles[county.Key].Field("Name")?.Write is not null, "Reopened: still editable");

        // The editor's own views on the game's 9216x4608 map, drawn offscreen beside the mod
        // (not in it: the folder holds only the mod's files).
        string renders = target.TrimEnd(Path.DirectorySeparatorChar) + "-renders";
        Directory.CreateDirectory(renders);
        sw.Restart();
        var view = new AppGUI.LoadedWorldView(reopened);
        Console.WriteLine($"  View built in {sw.Elapsed.TotalSeconds:F1} s: raster {view.Raster.Width}x{view.Raster.Height}, "
            + $"{view.ProblemsAtOpen.Count(p => p.Serious)} serious problems at open.");
        Check(view.Realm is not null, "The game has a realm graph");
        foreach (string mode in new[] { "Counties", "Realms", "Cultures", "Faiths", "Government", "Holdings" })
        {
            sw.Restart();
            using var bitmap = view.Render(mode);
            Check(bitmap.Width > 0, $"Renders {mode} ({sw.Elapsed.TotalSeconds:F1} s)");
            bitmap.Save(Path.Combine(renders, mode.ToLowerInvariant() + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        Console.WriteLine($"  Renders: {renders}");

        // The editor window around it, and the picker with its "Base game…" button, offscreen.
        var stdout = Console.Out;
        using (var form = new AppGUI.MainForm(new GenerationOptions()) { OpensToStartPage = false })
        {
            sw.Restart();
            form.AdoptLoadedWorld(view);
            stdout.WriteLine($"  window: world adopted ({sw.Elapsed.TotalSeconds:F1} s); {Handles()}");
            // Measuring only: stop before the window is shown.
            if (Environment.GetEnvironmentVariable("CK3_GAME_EDIT_NO_WINDOW") == "1") { Console.SetOut(stdout); return failures == 0 ? 0 : 1; }
            // Windows errors while it is shown are counted, not left to a crash report.
            var errors = new List<string>();
            EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> log = (_, e) =>
            {
                if (e.Exception is System.ComponentModel.Win32Exception) errors.Add(e.Exception.Message);
            };
            AppDomain.CurrentDomain.FirstChanceException += log;
            // Every window that exists before the form is shown must be the UI thread's. The log
            // box's once was a worker's (MainForm.TextBoxWriter appended from a worker while the box
            // had no window), and showing the form then failed with Win32 error 87 after 20 s.
            static IEnumerable<System.Windows.Forms.Control> Every(System.Windows.Forms.Control c)
                => c.Controls.Cast<System.Windows.Forms.Control>().SelectMany(Every).Prepend(c);
            uint ui = GetCurrentThreadId();
            var foreign = Every(form).Where(c => c.IsHandleCreated && GetWindowThreadProcessId(c.Handle, out _) != ui)
                .Select(c => $"{c.GetType().Name} in {c.Parent?.GetType().Name}").ToList();
            Check(foreign.Count == 0, $"Every control's window is the UI thread's{(foreign.Count > 0 ? ": not " + string.Join(", ", foreign) : "")}");
            try { form.RenderLoadedPreview(Path.Combine(renders, "editor-preview.png")); }
            catch (System.ComponentModel.Win32Exception failed) { errors.Add(failed.Message); }
            stdout.WriteLine($"  window: shown ({sw.Elapsed.TotalSeconds:F1} s); {Handles()}");
            form.RenderLoadedStates(renders);
            AppDomain.CurrentDomain.FirstChanceException -= log;
            Console.SetOut(stdout);
            Check(File.Exists(Path.Combine(renders, "editor-preview.png")), $"The editor window shows the game ({sw.Elapsed.TotalSeconds:F1} s)");
            Check(errors.Count == 0, $"No Windows errors while it is shown{(errors.Count > 0 ? ": " + string.Join("; ", errors.Distinct()) : "")}");
        }
        using (var picker = new AppGUI.WorldPickerDialog(AppGUI.WorldPickerDialog.Scan(Path.GetDirectoryName(target)), null)
               { Opacity = 0, ShowInTaskbar = false })
        {
            picker.Show();
            System.Windows.Forms.Application.DoEvents();
            using var shot = new System.Drawing.Bitmap(picker.Width, picker.Height);
            picker.DrawToBitmap(shot, new System.Drawing.Rectangle(0, 0, picker.Width, picker.Height));
            shot.Save(Path.Combine(renders, "world-picker.png"), System.Drawing.Imaging.ImageFormat.Png);
            picker.Hide();
        }
        Check(AppGUI.WorldPickerDialog.Scan(Path.GetDirectoryName(target)).Any(w => w.Dir == target), "The picker lists the game-edit mod");

        Console.WriteLine(failures == 0 ? $"Game edit checks passed. Mod: {target}" : $"{failures} check(s) failed. Mod: {target}");
        return failures == 0 ? 0 : 1;
    }
}
