using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.Emit;

namespace Ck3MapGen;

public static class Program
{
    // WinForms requires a single-threaded apartment, which cannot be expressed with top-level
    // statements — hence the explicit entry point.
    [STAThread]
    public static int Main(string[] args)
    {
        // Before anything else: the exception mode must be set before the first control exists,
        // and the console must be attached before RunLog tees Console.Out.
        CrashLog.Install();
        if (args.Length > 0 && !args.Contains("--gui") && !args.Contains("--edit-world") && !args.Contains("--edit-game"))
            CrashLog.AttachParentConsole();

        // --regenerate-world <mod> [--force]: write a world again from its own record. It becomes the
        // ordinary flags that record describes, in place, so anything given after it still applies
        // and the run below is the same run any other write is. See Core.Regeneration.
        // With --fresh the world comes out as this build makes it: edits saved in the world editor
        // and files changed by hand are not carried across (both are in the backup).
        bool regenerate = false, force = false, fresh = args.Contains("--fresh");
        string? recordedModName = null;
        if (fresh && Array.IndexOf(args, "--regenerate-world") < 0)
        {
            Console.Error.WriteLine("--fresh goes with --regenerate-world <mod>.");
            return 1;
        }
        if (Array.IndexOf(args, "--regenerate-world") is >= 0 and var regenerateAt && regenerateAt + 1 < args.Length)
        {
            try
            {
                string dir = args[regenerateAt + 1];
                var recorded = Regeneration.Read(dir);
                args = [.. args[..regenerateAt], .. Regeneration.Arguments(dir, recorded), .. args[(regenerateAt + 2)..]];
                recordedModName = recorded.ModName;
                regenerate = true;
                Console.WriteLine($"Regenerating {dir} (written by {recorded.Version ?? "an unknown version"}) with {RunLog.ToolVersion().Split('+')[0]}");
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        var options = new GenerationOptions();
        var cfg = options.Config;

        string outDir = Path.Combine(AppContext.BaseDirectory, "out");
        int scale = 2;
        string? modDir = null;
        List<int> historyYears = [];
        MapGen.RealmRules historyRules = MapGen.RealmRules.All;
        double historyNomads = 1.0;
        string? appliedHistoryPath = null;
        bool gui = args.Length == 0;
        bool staticOnly = false;
        bool guiOnly = false;
        bool preview3d = false;
        string? previewTarget = null;
        string previewOut = Path.Combine(AppContext.BaseDirectory, "gui-preview.html");
        int previewRows = 1;
        var previewLoc = new List<string>();
        bool fitHeightmap = false;
        bool allowUnverifiedSize = false;
        bool azgaarWeathered = false;

        // Tri-state on purpose. The debug PNGs cost about a tenth of a full run — six seconds on a
        // 9216x4608 map — and a run that is writing a mod almost never wants them, but a run with
        // no --mod has nothing else to show for itself, so the default has to depend on that.
        // null means "nobody said"; --debug-images / --no-debug-images say it, and so does --out,
        // which in this path exists for no other purpose.
        bool? debugImages = null;
        string? climateAb = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--gui":
                    gui = true;
                    break;

                // Reads a world's mod alone, not over the game install, the way the editor did
                // before it read worlds in layers. Put it before the command it applies to.
                case "--mod-only":
                    LoadedWorld.ReadGameLayer = false;
                    break;

                // Read by StartDateArg wherever it appears; skipped here when it comes first.
                case "--start-date" when i + 1 < args.Length:
                    i++;
                    break;

                // --edit-game <folder> [--start-date 1066.9.15]: the base game in the world editor,
                // edits saved into <folder> as a mod of copied game files.
                case "--edit-game" when i + 1 < args.Length:
                {
                    try
                    {
                        var world = LoadedWorld.OpenGame(options.GameDir, args[++i], StartDateArg(args));
                        if (GameLocator.IsGameDir(options.GameDir)) MapGen.VanillaVocabulary.Read(options.GameDir);
                        ApplicationConfiguration.Initialize();
                        AppGUI.Theme.ApplyColorMode();
                        var form = new AppGUI.MainForm(options) { OpensToStartPage = false };
                        var view = new AppGUI.LoadedWorldView(world) { GameDir = options.GameDir };
                        form.Shown += (_, _) => form.AdoptLoadedWorld(view);
                        System.Windows.Forms.Application.Run(form);
                        return 0;
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
                }

                // --check-game <folder> [--start-date d]: --check-world for the base game, read into <folder>.
                case "--check-game" when i + 1 < args.Length:
                {
                    try
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var world = LoadedWorld.OpenGame(options.GameDir, args[i + 1], StartDateArg(args));
                        Console.WriteLine($"Opened the game in {sw.Elapsed.TotalSeconds:F1} s: {world.Entries.Count:N0} entries, {world.Titles.Count:N0} titles, "
                            + $"{world.Characters.Count:N0} characters, {world.Holders.Count:N0} held titles; start {world.StartDate} of {string.Join(", ", world.StartDates)}.");
                        foreach (string note in world.Notes) Console.WriteLine("  " + note);
                        var problems = WorldChecks.Run(world);
                        foreach (var problem in problems.OrderByDescending(p => p.Serious))
                            Console.WriteLine($"{(problem.Serious ? "PROBLEM" : "note   ")} {problem}");
                        int serious = problems.Count(p => p.Serious);
                        Console.WriteLine($"{serious} problem(s), {problems.Count - serious} note(s).");
                        return serious > 0 ? 1 : 0;
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
                }

                // --verify-game-edit <folder>: opens the game into a new <folder>, edits a few
                // values, saves, and checks that only copies of the edited game files were written.
                case "--verify-game-edit" when i + 1 < args.Length:
                    return Tools.GameEditChecks.Run(options.GameDir, args[i + 1]);

                case "--edit-world" when i + 1 < args.Length:
                {
                    try
                    {
                        var world = LoadedWorld.Open(args[++i]);
                        if (GameLocator.IsGameDir(options.GameDir)) MapGen.VanillaVocabulary.Read(options.GameDir);
                        ApplicationConfiguration.Initialize();
                        AppGUI.Theme.ApplyColorMode();
                        var form = new AppGUI.MainForm(options) { OpensToStartPage = false };
                        var view = new AppGUI.LoadedWorldView(world);
                        form.Shown += (_, _) => form.AdoptLoadedWorld(view);
                        System.Windows.Forms.Application.Run(form);
                        return 0;
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
                }

                // The start page's "Update an old world…": this build's static files and GUI patches
                // into a world an older build wrote, by its recorded settings. Put --game first.
                case "--update-world" when i + 1 < args.Length:
                {
                    try
                    {
                        string dir = args[++i];
                        var recorded = new MapConfig();
                        AppGUI.Preset.LoadJson(recorded, RunLog.RecordedSettings(dir)
                            ?? throw new InvalidOperationException($"{dir} has no recorded settings to update by."));
                        // Refuses, with nothing written, when campaigns saved on the world would
                        // break (Core.SaveSurface); --force, given anywhere, writes it anyway.
                        var result = Emit.StaticRefresh.Run(dir, options.GameDir, recorded, args.Contains("--force"));
                        Console.WriteLine($"Updated {dir}: sets {string.Join(", ", result.Sets)}; {result.Updated} updated, "
                                          + $"{result.Added} added, {result.Unchanged} current; GUI {(result.GuiRefreshed ? "rewritten" : "skipped")}; "
                                          + $"backup {result.BackupDir ?? "(none)"}");
                        return 0;
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
                }

                // --save-check <world as it was> <world as it is>: what the difference between two
                // copies of a world does to campaigns saved on the first (Core.SaveSurface). Exit
                // code 1 when a save would break. Also how a release is checked: the same seed
                // written by the last release and by this build.
                case "--save-check" when i + 2 < args.Length:
                {
                    try
                    {
                        var verdict = SaveSurface.Read(args[i + 1]).Against(SaveSurface.Read(args[i + 2]));
                        foreach (string line in verdict.Lines()) Console.WriteLine(line);
                        return verdict.Safe ? 0 : 1;
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
                }

                // --check-world <mod>: whether a written world still hangs together across its files.
                case "--check-world" when i + 1 < args.Length:
                {
                    try
                    {
                        // As the window does on open: the regiment checks measure against it.
                        if (GameLocator.IsGameDir(options.GameDir)) MapGen.VanillaVocabulary.Read(options.GameDir);
                        var problems = WorldChecks.Run(LoadedWorld.Open(args[i + 1], startDate: StartDateArg(args)));
                        foreach (var problem in problems.OrderByDescending(p => p.Serious))
                            Console.WriteLine($"{(problem.Serious ? "PROBLEM" : "note   ")} {problem}");
                        int serious = problems.Count(p => p.Serious);
                        Console.WriteLine($"{serious} problem(s), {problems.Count - serious} note(s).");
                        return serious > 0 ? 1 : 0;
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
                }

                // --verify-world-surgery <mod> [--keep <folder>]: adds, links and removes things in a
                // throwaway copy of a written world; --keep lays the edited files over a folder.
                case "--verify-world-surgery" when i + 1 < args.Length:
                {
                    int keep = Array.IndexOf(args, "--keep");
                    return Tools.WorldSurgeryChecks.Run(args[i + 1], keep >= 0 && keep + 1 < args.Length ? args[keep + 1] : null);
                }

                // --make-wild <mod> <county>... [--keep-people]: turns counties into wilderness and
                // saves, as the editor's wilderness brush does; rulers left with nothing go with
                // their households unless --keep-people.
                case "--make-wild" when i + 2 < args.Length:
                {
                    try
                    {
                        var world = LoadedWorld.Open(args[i + 1]);
                        var counties = args.Skip(i + 2).TakeWhile(a => !a.StartsWith("--")).ToList();
                        var surgery = new WorldSurgery(world);
                        int made = surgery.MakeWild(counties);
                        var people = surgery.Stranded.SelectMany(surgery.Household).Distinct().ToList();
                        if (!args.Contains("--keep-people"))
                        {
                            var (removed, died) = surgery.RemovePeople(people);
                            Console.WriteLine($"{surgery.Stranded.Count} ruler(s) left with nothing; {removed} people removed, {died} dead the day before the start: {string.Join(" ", people)}");
                        }
                        var after = surgery.Apply("Wilderness");
                        foreach (string note in surgery.Notes) Console.WriteLine("  " + note);
                        Console.WriteLine($"{made} counties made wild; saved {after.Save()} files.");
                        return 0;
                    }
                    catch (Exception ex) when (ex is ArgumentException or IOException) { Console.Error.WriteLine(ex.Message); return 1; }
                }

                case "--verify-world-editor":
                    return Tools.WorldEditorChecks.Run(i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null);

                case "--verify-gpu-renderer":
                    return Tools.GpuRendererChecks.Run(i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null);

                case "--verify-adventurers":
                    return Tools.AdventurerChecks.Run();

                case "--verify-mountain-snow":
                    return Tools.MountainSnowChecks.Run();

                case "--verify-climate-circulation":
                    return Tools.ClimateCirculationChecks.Run(i + 1 < args.Length ? args[i + 1] : null);

                case "--verify-inspiration":
                    return Tools.InspirationChecks.Run();

                // --verify-tectonic-window [capture.png]: drives the Tectonic window off-screen.
                case "--verify-tectonic-window":
                    return Tools.TectonicWindowChecks.Run(i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null);

                case "--verify-save-surface":
                    return Tools.SaveSurfaceChecks.Run(i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null);

                case "--verify-tenets":
                    return Tools.TenetChecks.Run(options.GameDir);

                case "--verify-cathedral-flavour":
                    return Tools.CathedralChecks.Run(options.GameDir,
                        i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null);

                case "--verify-history-alliances":
                    return MapGen.HistorySim.VerifyAlliances(i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null);

                // Reads the installed game's cultures, faiths, holy sites and heads of faith the
                // way --content vanilla will, prints what it found, and exits. Needs no heightmap.
                // Pass a culture or faith key to see that one entry in full.
                case "--vanilla-catalog":
                {
                    string? probe = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null;
                    if (!GameLocator.IsGameDir(options.GameDir))
                    {
                        Console.Error.WriteLine($"No CK3 install at '{options.GameDir}'; pass --game <path> first.");
                        return 1;
                    }
                    return MapGen.VanillaCatalog.Probe(options.GameDir, probe) ? 0 : 1;
                }

                // Draw a .gui widget to an HTML page instead of generating anything. Takes a widget
                // name from the indexed files, or the path to a .gui file.
                case "--preview" when i + 1 < args.Length:
                    previewTarget = args[++i];
                    gui = false;
                    break;

                case "--preview-out" when i + 1 < args.Length:
                    previewOut = args[++i];
                    break;

                // How many entries to draw for a datamodel list. A list previewed at one row hides
                // every question worth asking about it.
                case "--preview-rows" when i + 1 < args.Length:
                    previewRows = int.Parse(args[++i]);
                    break;

                // A further localisation root, read after the mod so its keys win; repeatable. For
                // a set whose loc is not in a generated mod yet, or a placeholder folder standing
                // in for generated nouns (with an optional samples.txt for datafunction values).
                case "--preview-loc" when i + 1 < args.Length:
                    previewLoc.Add(args[++i]);
                    break;

                // Diagnostic, not a generation mode: checks that attach-composed weapons land where
                // the merged ones do and exits. Generates nothing and needs no heightmap, so it can
                // run on its own in a second rather than behind a full map.
                case "--verify-compose":
                    return MapGen.WeaponComposeCheck.Run() ? 0 : 1;

                // Prints sample names from the language generator and exits: every flavour, or one
                // named flavour ("--languages Norse"), optionally with a seed and "family" to show a
                // sister language and a dialect beside it. Needs no heightmap; runs in a second.
                case "--languages":
                {
                    string? flavour = null;
                    int probeSeed = 4242;
                    bool family = false;
                    while (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                    {
                        string arg = args[++i];
                        if (int.TryParse(arg, out int parsed)) probeSeed = parsed;
                        else if (arg.Equals("family", StringComparison.OrdinalIgnoreCase)) family = true;
                        else flavour = arg;
                    }
                    return MapGen.LanguageProbe.Run(flavour, probeSeed, family) ? 0 : 1;
                }

                // Reads CK3's debug.log and reports why counties ruined: cause mix at the fall, the
                // same mix for streaks that recovered instead, and how close those got. Generates
                // nothing and needs no heightmap. The lines it reads are written only under
                // -debug_mode; see MapGen/History/RuinLogReport.cs and the Ruins mod's telemetry section.
                case "--ruinlog":
                {
                    if (i + 1 >= args.Length || args[i + 1].StartsWith("--"))
                    {
                        Console.Error.WriteLine("--ruinlog needs a path to CK3's debug.log.");
                        return 1;
                    }
                    return MapGen.RuinLogReport.Run(args[++i]) ? 0 : 1;
                }

                // Redraws thumbnail.png for a mod already written, from its flatmap and the name in
                // its descriptor.mod, and exits. Takes a path or a name in the mod folder, as --mod
                // does. A full generation writes the thumbnail itself; this is for mods made before
                // it did, or renamed since.
                case "--thumbnail":
                {
                    if (i + 1 >= args.Length || args[i + 1].StartsWith("--"))
                    {
                        Console.Error.WriteLine("--thumbnail needs a mod folder or mod name.");
                        return 1;
                    }
                    return Emit.ThumbnailWriter.WriteFromDisk(ModDir(args[++i]), options.GameDir) ? 0 : 1;
                }

                // The Quick page's last step without the page: after the write, the world's history
                // is run on this many years and accepted there, as the player would. Comma separated
                // to accept, continue and accept again ("--history-years 150,60"). See QuickHistory.
                case "--history-years" when i + 1 < args.Length:
                    historyYears = [.. args[++i].Split(',').Select(int.Parse)];
                    break;

                // Which of the History workspace's rules the --history-years run keeps, as the
                // RealmRules number (all of them when left out) — for proving a rule's off switch
                // leaves the history as it was before the rule existed.
                case "--history-rules" when i + 1 < args.Length:
                    historyRules = (MapGen.RealmRules)int.Parse(args[++i]);
                    break;

                // The Nomad fragility dial for the --history-years run (1 when left out).
                case "--history-nomads" when i + 1 < args.Length:
                    historyNomads = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Write the world with the history saved in this proctool_history.json, as a full
                // write — for proving a re-emit comes out the same.
                case "--applied-history" when i + 1 < args.Length:
                    appliedHistoryPath = args[++i];
                    break;

                case "--static-only":
                    staticOnly = true;
                    break;

                // With --regenerate-world: write even when this build makes a different world.
                case "--force":
                    force = true;
                    break;

                // With --regenerate-world: read at the top, where the regenerate is set up.
                case "--fresh":
                    break;

                case "--gui-only": 
                    guiOnly = true;
                    break;

                // A settings preset, as the GUI's Load preset… reads it — or the JSON block out of
                // a mod's proctool.txt. Applied where it appears, so flags after it override it.
                case "--settings" when i + 1 < args.Length:
                    AppGUI.Preset.Load(cfg, args[++i]);
                    break;

                // Developer A/B: the climate stage under each model, nothing else. See
                // Tools.ClimateCirculationChecks.Compare.
                case "--climate-ab" when i + 1 < args.Length:
                    climateAb = args[++i];
                    break;

                case "--seed" when i + 1 < args.Length:
                    cfg.Seed = int.Parse(args[++i]);
                    break;

                case "--out" when i + 1 < args.Length:
                    outDir = args[++i];
                    debugImages ??= true;
                    break;

                // The debug PNGs — elevation, terrain, provinces, climate, drainage, rivers. Off
                // by default on a run that writes a mod, because nothing downstream reads them and
                // they are the fourth-largest phase in the run.
                case "--debug-images":
                    debugImages = true;
                    break;

                case "--no-debug-images":
                    debugImages = false;
                    break;

                // Emit the mod itself. Defaults to the launcher's mod folder when given no value,
                // and takes a bare name as a folder inside it — `--mod "Second Map"` is by far the
                // commoner intent than a path, now that the mod folder is searched for rather than
                // assumed and so is not necessarily somewhere the caller can spell.
                case "--mod":
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                    {
                        modDir = ModDir(args[++i]);

                        // A named mod calls itself that in the launcher too. Left alone when no name
                        // was given, so the default folder still ships as "Procedural Map" rather
                        // than as "proceduralmap".
                        options.ModName = Path.GetFileName(modDir.TrimEnd(
                            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    }
                    else
                    {
                        modDir = GenerationOptions.DefaultModDir;
                    }
                    break;

                // Which install to read vanilla data from. Only needed when the search guesses
                // wrong, or picks the wrong one of two installs.
                case "--game" when i + 1 < args.Length:
                    options.GameDir = Core.GameLocator.Normalize(args[++i]) ?? args[i];
                    break;

                case "--scale" when i + 1 < args.Length:
                    scale = int.Parse(args[++i]);
                    break;

                // The heightmap the whole mod is built around. Required outside the GUI, unless
                // --forge produces one instead.
                case "--heightmap" when i + 1 < args.Length:
                    if (options.Heightmap is not null)
                    {
                        Console.Error.WriteLine("--heightmap and --forge are alternatives; give one of them.");
                        return 1;
                    }
                    options.HeightmapPath = args[++i];
                    break;

                // A Forge pipeline preset instead of a PNG: the heightmap is produced in memory at
                // the preset's base resolution, exactly as the GUI's Heightmap tab does it. The
                // preset is the one CK3 Heightmap Forge saves, so a map tuned there can be built
                // from a terminal without exporting it first.
                case "--forge" when i + 1 < args.Length:
                {
                    if (options.Heightmap is not null)
                    {
                        Console.Error.WriteLine("--heightmap and --forge are alternatives; give one of them.");
                        return 1;
                    }

                    string presetPath = args[++i];
                    var pipeline = new NoiseTool.Pipeline.HeightPipeline();
                    var loaded = NoiseTool.Pipeline.PresetIO.Load(pipeline, presetPath);
                    foreach (string warning in loaded.Warnings)
                        Console.Error.WriteLine($"  {Path.GetFileName(presetPath)}: {warning}");

                    options.Heightmap = new MapGen.ForgeHeightmapProvider(
                        pipeline, Path.GetFileNameWithoutExtension(presetPath));
                    break;
                }

                // Optional. An Azgaar "Full" JSON export to borrow from, alongside — never instead
                // of — the heightmap. Without it every name and border is generated as before.
                case "--azgaar" when i + 1 < args.Length:
                    options.AzgaarJsonPath = args[++i];
                    cfg.AzgaarJsonPath = options.AzgaarJsonPath;
                    break;

                // How an Azgaar world's terrain is finished: "drawn" (the default here) builds the
                // --heightmap PNG as it stands; "weathered" keeps its coastline and reads the ranges
                // and uplands from the --azgaar export's grid, then adds the Forge's hills, ridges
                // and erosion — the Azgaar page's default. See MapGen.AzgaarRelief.
                case "--azgaar-terrain" when i + 1 < args.Length:
                    azgaarWeathered = args[++i].ToLowerInvariant() switch
                    {
                        "weathered" => true,
                        "drawn" => false,
                        var other => throw new ArgumentException($"--azgaar-terrain {other}: expected weathered or drawn"),
                    };
                    break;

                // Optional. A climate paint file saved by the GUI's Climate tab (the PNG beside a
                // preset, or one exported from the tab). Where it is painted it sets the climate;
                // everywhere else the model's own stands, as it does without the flag.
                case "--climate-paint" when i + 1 < args.Length:
                {
                    string paintPath = args[++i];
                    if (!File.Exists(paintPath))
                    {
                        Console.Error.WriteLine($"--climate-paint: no such file '{paintPath}'.");
                        return 1;
                    }
                    options.ClimatePaint = MapGen.ClimatePaint.Load(paintPath);
                    break;
                }

                // Optional. A black-and-white PNG painted over provinces.png saying where the
                // impassable mountains go, for the ranges a relief score will not find on its own.
                case "--impassable-mask" when i + 1 < args.Length:
                    cfg.ImpassableMaskPath = args[++i];
                    break;

                // Whether the paint cuts the province partition or merely picks provinces out of
                // it; see ImpassableMaskMode. Snap is the default.
                case "--impassable-mask-mode" when i + 1 < args.Length:
                    cfg.ImpassableMaskMode = Enum.Parse<ImpassableMaskMode>(args[++i], ignoreCase: true);
                    break;

                // What the mask's transparent pixels mean; see ImpassablePaintMode. Manual (passable)
                // is the default; ManualPlusAuto lets the auto-cut decide them.
                case "--impassable-paint-mode" when i + 1 < args.Length:
                    cfg.ImpassablePaintMode = Enum.Parse<ImpassablePaintMode>(args[++i], ignoreCase: true);
                    break;

                // How big a barony is relative to vanilla's. 2 makes each one twice as wide and a
                // quarter as numerous; the rest of the title hierarchy follows.
                case "--county-scale" when i + 1 < args.Length:
                    cfg.CountyScale = double.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Heightmap pixels per world unit. See MapConfig.ProvinceDownscale; 2 is vanilla's
                // ratio and what this generator used to hardcode, 1 is what every total conversion
                // ships. On the command line because it changes world size, barony count, terrain
                // detail and camera framing at once, and the only way to judge that trade is to
                // generate the same heightmap both ways.
                case "--province-downscale" when i + 1 < args.Length:
                    cfg.ProvinceDownscale = double.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Exposed on the command line as well as in the GUI because it is the one weapon
                // setting worth sweeping: it trades disk against variety, and comparing two sizes
                // means two runs.
                case "--weapon-pool" when i + 1 < args.Length:
                    cfg.WeaponPoolSizePerKind = int.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // The two halves of the calendar. Separate flags because they answer separate
                // questions — what year the world says it is, and how advanced it is — and the
                // whole point of splitting them is that one can move without the other.
                case "--start-year" when i + 1 < args.Length:
                    cfg.StartYear = int.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                case "--era-anchor" when i + 1 < args.Length:
                    cfg.EraAnchorYear = int.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // --earlier-bookmarks is the setting's first name, kept so old command lines still work.
                case "--additional-bookmarks":
                case "--earlier-bookmarks":
                    cfg.AdditionalBookmarks = true;
                    break;

                // Which way the world's faiths, cultures and rulers lean on inheritance and
                // knighthood; see GenderPreference. Historical is the default.
                case "--gender" when i + 1 < args.Length:
                    cfg.Gender = Enum.Parse<GenderPreference>(args[++i], ignoreCase: true);
                    break;

                // Whether settled monotheist religions take vanilla's Abrahamic shape (shaped, the
                // default) or every religion is written pagan as the generator always did
                // (paganonly). See MapConfig.FaithShape.
                case "--faith-shape" when i + 1 < args.Length:
                    cfg.FaithShaping = Enum.Parse<MapConfig.FaithShape>(
                        args[++i].Replace("-", "").Replace("_", ""), ignoreCase: true);
                    break;

                // CK3's months and AD rather than the world's own. See MapGen/History/WorldCalendar.cs.
                case "--no-calendar":
                    cfg.CalendarEnabled = false;
                    break;

                // Pen work on the parchment flat map, on by default (the feather excepted). See Emit/Map/FlatmapInk.cs.
                case "--flatmap-roads":
                    cfg.FlatmapRoads = true;
                    break;
                case "--flatmap-flourishes":
                    cfg.FlatmapFlourishes = true;
                    break;
                case "--no-flatmap-roads":
                    cfg.FlatmapRoads = false;
                    break;
                case "--no-flatmap-flourishes":
                    cfg.FlatmapFlourishes = false;
                    break;
                case "--flatmap-feather":
                    cfg.FlatmapFeather = true;
                    break;
                case "--flatmap-hachures":
                    cfg.FlatmapHachures = true;
                    break;
                case "--no-flatmap-hachures":
                    cfg.FlatmapHachures = false;
                    break;
                case "--flatmap-coast-ink":
                    cfg.FlatmapCoastInk = true;
                    break;
                case "--no-flatmap-coast-ink":
                    cfg.FlatmapCoastInk = false;
                    break;

                // Vanilla's surround shader, unpatched. See MapGraphicsWriter.WriteSurroundShader.
                case "--no-surround-depth":
                    cfg.SurroundDepthTest = false;
                    break;

                // Tucks table props under the paper map, on by default. See Emit/Map/TablePropTucker.cs.
                case "--table-props-off-map":
                    cfg.MapTablePropsOffMap = true;
                    break;
                case "--no-table-props-off-map":
                    cfg.MapTablePropsOffMap = false;
                    break;

                // The Calendar tab's fields: "Talvek Reckoning" or "Talvek Reckoning,TR", and up
                // to twelve comma-separated months, January first. An empty slot is generated.
                case "--calendar-era" when i + 1 < args.Length:
                {
                    string[] parts = args[++i].Split(',', 2);
                    cfg.CalendarEraName = parts[0].Trim();
                    cfg.CalendarEraShort = parts.Length > 1 ? parts[1].Trim() : "";
                    break;
                }
                case "--calendar-months" when i + 1 < args.Length:
                {
                    string[] names = args[++i].Split(',');
                    cfg.CalendarMonths = [.. Enumerable.Range(0, 12).Select(m => m < names.Length ? names[m].Trim() : "")];
                    break;
                }

                // Where the world's peoples and faiths come from: generated (procedural, the
                // default) or CK3's own settled onto the generated map (vanilla). See
                // MapConfig.ContentSourceMode and MapGen/Vanilla/VanillaIdentities.cs.
                case "--content" when i + 1 < args.Length:
                {
                    string value = args[++i].Replace("-", "").Replace("_", "");
                    cfg.ContentSource = value.Equals("vanilla", StringComparison.OrdinalIgnoreCase)
                        ? MapConfig.ContentSourceMode.VanillaWorld
                        : Enum.Parse<MapConfig.ContentSourceMode>(value, ignoreCase: true);
                    break;
                }

                // Which of vanilla's geographical regions a vanilla world is laid onto, comma
                // separated; see MapConfig.VanillaRegion.
                case "--vanilla-region" when i + 1 < args.Length:
                    cfg.VanillaRegion = args[++i];
                    break;

                // Which real-world looks the world's humans are drawn from; see HumanLook.
                // Fantasy races are unaffected either way. Varied is the default.
                case "--dominant-look" when i + 1 < args.Length:
                    cfg.DominantLook = Enum.Parse<MapConfig.HumanLook>(args[++i], ignoreCase: true);
                    break;

                // Which region's vanilla looks the cultures' dress, buildings, units and heraldry
                // come from, and which language styles their names are coined in; see
                // CultureLookTheme. With --dominant-look this is a Quick world's inspiration.
                case "--culture-theme" when i + 1 < args.Length:
                    cfg.CultureAestheticsTheme = Enum.Parse<MapConfig.CultureLookTheme>(args[++i], ignoreCase: true);
                    break;

                // Several of each, comma-separated: the inspiration dialog's multi-select. See
                // MapConfig.FaceRegions and MapConfig.CultureThemes.
                case "--face-regions" when i + 1 < args.Length:
                    cfg.FaceRegions = [.. args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(r => Enum.Parse<MapConfig.FaceRegion>(r, ignoreCase: true))];
                    break;

                case "--culture-themes" when i + 1 < args.Length:
                {
                    List<MapConfig.CultureLookTheme> themes = [.. args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(t => Enum.Parse<MapConfig.CultureLookTheme>(t, ignoreCase: true))];
                    // The single theme first: setting it drops any list, so the list goes on after.
                    if (themes.Count > 0) cfg.CultureAestheticsTheme = themes[0];
                    cfg.CultureThemes = themes;
                    break;
                }

                case "--no-history":
                    options.WriteHistory = false;
                    break;

                // Starts the world's hegemony already worn rather than waiting to be won. Here as
                // well as on the config object because it is the one setting whose whole effect is
                // a single line of title history, and diffing two runs is the fastest way to see it.
                case "--starting-hegemony":
                    cfg.StartingHegemony = true;
                    break;

                // Leaves the Dynastic Cycle unstarted. Its whole effect is one history entry not
                // being written (Emit/Gameplay/DynasticCycleWriter.cs), so it pairs with the flag above for
                // the same reason: a diff of two runs shows exactly what the situation costs.
                case "--no-dynastic-cycle":
                    cfg.DynasticCycle = false;
                    break;

                // Hands out titles down the de jure tree instead of simulating centuries of
                // conquest first. Here as well as on the config object because the two produce
                // visibly different worlds from one heightmap, and comparing them from a terminal
                // is the only cheap way to see what the simulation actually changed.
                case "--no-formation":
                    cfg.SimulateFormation = false;
                    break;

                // Realms grown on culture alone and vassals left in the faith their seat was drawn
                // with: the world as it was made before faith had a say. For the same comparison.
                case "--no-faith-realms":
                    cfg.FaithShapesRealms = false;
                    break;

                // The two dials on that simulation. Exposed for the same reason: the only way to
                // tell whether a world is fragmented because of the terrain or because of the
                // settings is to hold one fixed and move the other.
                case "--formation-years" when i + 1 < args.Length:
                    cfg.FormationYears = int.Parse(args[++i]);
                    break;

                case "--formation-turbulence" when i + 1 < args.Length:
                    cfg.FormationTurbulence = double.Parse(
                        args[++i], System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Explicitly enables the generated Restorationists and inversion cult (off by
                // default). See BaseFilesToCopy/Societies/README.txt.
                case "--societies":
                    cfg.EnableSocieties = true;
                    break;

                case "--adventurers":
                    cfg.EnableAdventurers = true;
                    break;

                case "--no-adventurers":
                    cfg.EnableAdventurers = false;
                    break;

                // The only way to turn them off while the setting is hidden from the generator.
                case "--no-societies":
                    cfg.EnableSocieties = false;
                    break;

                // The hand-written prototype the society system grew out of, kept as a reference
                // (BaseFilesToCopy/SocietyPrototype). It ships only when the generated set does not,
                // so asking for it turns the generated set off -- otherwise, with societies on by
                // default, this flag could never do anything.
                case "--society-prototype":
                    cfg.EnableSocietyPrototype = true;
                    cfg.EnableSocieties = false;
                    break;

                // Native rank titles and realm names (MapGen/Titles/NativeTitles.cs), both off by default.
                case "--native-titles":
                    cfg.NativeRankTitles = true;
                    break;

                case "--native-realms":
                    cfg.NativeRealmNames = true;
                    break;

                // Generated clerical regions and regional rites (MapGen/Peoples/Sees.cs), on by default.
                case "--no-sees":
                    cfg.GeneratedSees = false;
                    break;

                // Keep the main-menu 3D portraits (FrontendWriter), on trial; off by default.
                case "--menu-portraits":
                    cfg.MenuPortraits = true;
                    break;

                case "--no-rank-tooltips":
                    cfg.NativeRankTooltips = false;
                    break;

                case "--no-religion-tooltips":
                    cfg.ReligionTooltips = false;
                    break;

                // The Chronicle's off switch, so the stubbed build can be run through tiger.
                case "--no-chronicle":
                    cfg.EnableChronicle = false;
                    break;

                // Ruination, off by default because it can take a county away from a player. The
                // headless loop is the only way to see the collapse path without a GUI run.
                case "--ruins":
                    cfg.EnableRuins = true;
                    break;

                // Share of counties that start already ruined. Separate from --ruins on purpose:
                // the usual setting is the system on and this at zero, so the world starts whole.
                // Nomadic hordes on the steppe. Off by default, as in the GUI; here so a headless
                // run can exercise the nomad paths — the Great Steppe situation above all.
                case "--nomads":
                    cfg.EnableNomadHordes = true;
                    break;

                case "--ruins-share" when i + 1 < args.Length:
                    if (double.TryParse(args[++i],
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double ruinsShare))
                    {
                        cfg.EnableRuins = true;
                        cfg.RuinsShare = Math.Clamp(ruinsShare, 0.0, 1.0);
                    }
                    break;

                // Ship only heightmap.png and let -mapeditor's repack build the packed/indirection
                // pair, which is what both the wiki and ck2rpg's tutorial prescribe.
                case "--no-packed":
                    options.WritePacked = false;
                    break;

                // Ships the source heightmap's relief as authored instead of scaling it to the
                // map's size. See MapConfig.ScaleReliefWithMapSize; here so the two can be
                // compared headlessly on one binary, which is the only way to tell the pass apart
                // from everything else that moves when a map is regenerated.
                case "--no-relief-scale":
                    cfg.ScaleReliefWithMapSize = false;
                    break;

                // Extra zoom steps of 3D terrain before the map goes flat to the paper map. See
                // MapConfig.FlatMapHandoffBias; 0 is vanilla's own handoff.
                case "--flat-map-bias" when i + 1 < args.Length:
                    cfg.FlatMapHandoffBias = int.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Extra zoom steps before trees and map objects fade and the realm colours fill in.
                // See MapConfig.DetailFadeBias; 0 is vanilla's own distance.
                case "--detail-fade-bias" when i + 1 < args.Length:
                    cfg.DetailFadeBias = int.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Pulls the flat-map handoff in on maps below vanilla's size by the terrain LOD
                // octaves they cannot supply. See MapConfig.ScaleHandoffToDetail. Off by default
                // because it shows *less* of a small map as terrain; it is here so the trade can be
                // compared headlessly on one binary against --flat-map-bias, which is the lever for
                // the opposite preference.
                case "--detail-handoff":
                    cfg.ScaleHandoffToDetail = true;
                    break;

                // The packer's tile step, in heightmap pixels: 32, 64 or 128, or 0 to choose by map
                // width. Here because the three are worth measuring against each other on a real
                // map, and the packer reports its atlas size and worst error on every build.
                case "--tile-step" when i + 1 < args.Length:
                    cfg.HeightmapTileStep = int.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Refine tiles so no two neighbours differ by more than one detail level. Off by
                // default because vanilla does not do it; see MapConfig.BalanceNeighbourLods.
                case "--balance-lods":
                    cfg.BalanceNeighbourLods = true;
                    break;

                // The scale, in heightmap pixels, that separates mountains from detail when relief
                // is scaled with map size. 0 goes back to compressing all relief uniformly.
                case "--relief-detail" when i + 1 < args.Length:
                    cfg.ReliefDetailRadius = int.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Imported heightmaps: turn islands of up to this many pixels of a 4096x2048 map
                // into sea (MapConfig.RemoveTinyIslands, on by default at 64). 0 turns it off.
                case "--remove-tiny-islands" when i + 1 < args.Length:
                    cfg.TinyIslandMaxArea = double.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    cfg.RemoveTinyIslands = cfg.TinyIslandMaxArea > 0;
                    break;

                // Diagnostic: ship vanilla's camera ladder instead of this map's, to rule the
                // camera overrides out while looking at a rendering artefact.
                case "--vanilla-camera":
                    cfg.VanillaCamera = true;
                    break;

                // Resample --heightmap onto a size the packer can tile, rather than refusing it.
                // A mode rather than a size, because the size to fit to is not known until the
                // file's own dimensions have been read, which happens below.
                case "--fit-heightmap":
                    fitHeightmap = true;
                    break;

                // Build at the heightmap's own size even though it is not one CK3 is known to
                // render, to find out whether it does. The GUI offers the same answer; see
                // MapGen.TileFit for what "known" means and how the list grows.
                case "--allow-unverified-size":
                    allowUnverifiedSize = true;
                    break;

                // Rescale a heightmap drawn on somebody else's height scale onto CK3's. The value
                // is where the source puts its own sea level on the 0-255 scale — 51 for an Azgaar
                // export. It is advisory now that the land floor is detected rather than taken as a
                // minimum: it decides which pixels count as water, not what the land is anchored on.
                case "--normalize-heightmap":
                    cfg.Normalization = Config.HeightmapNormalization.Stretch;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                        cfg.SourceSeaLevel = double.Parse(args[++i],
                            System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Move land down onto the water plane without rescaling it. For a source whose
                // relief is already correct and only sits too high; see HeightmapNormalization.
                case "--shift-heightmap":
                    cfg.Normalization = Config.HeightmapNormalization.Shift;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                        cfg.SourceSeaLevel = double.Parse(args[++i],
                            System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // What the highest land pixel becomes, on the 0-255 scale. Vanilla's own is 191.
                case "--land-top" when i + 1 < args.Length:
                    cfg.LandTop = double.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Which percentile of land the top anchor is taken at. 100 anchors on the true
                // maximum and clips nothing.
                case "--land-top-percentile" when i + 1 < args.Length:
                    cfg.LandTopPercentile = double.Parse(args[++i],
                        System.Globalization.CultureInfo.InvariantCulture);
                    break;

                // Fantasy races. The GUI's checkbox and dropdown, reachable from a terminal —
                // "low", "high" or "exotic" turn ethnicities on at that intensity, "off" is the
                // default human-only palette.
                case "--races" when i + 1 < args.Length:
                    string races = args[++i].ToLowerInvariant();
                    cfg.EnableFantasyEthnicities = races != "off";
                    cfg.RaceMode = races switch
                    {
                        "off" => Config.MapConfig.FantasyRaceMode.HumanOnly,
                        "low" => Config.MapConfig.FantasyRaceMode.LowFantasy,
                        "high" => Config.MapConfig.FantasyRaceMode.HighFantasy,
                        "exotic" => Config.MapConfig.FantasyRaceMode.ExoticSurreal,
                        _ => throw new ArgumentException($"--races {races}: expected off, low, high or exotic"),
                    };
                    break;

                // A custom race mix, as the grid's Custom Race Mix rows: "human=40,dwarf=80,gnome=0".
                // Races not named keep their default weight; human is a percentage of the land, the
                // rest are weights. Needs --races to turn races on.
                case "--race-mix" when i + 1 < args.Length:
                    cfg.CustomRaceMix = true;
                    foreach (string pair in args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var kv = pair.Split('=', 2, StringSplitOptions.TrimEntries);
                        if (kv.Length != 2 || !int.TryParse(kv[1], out int value))
                            throw new ArgumentException($"--race-mix: '{pair}' is not race=number");
                        switch (kv[0].ToLowerInvariant())
                        {
                            case "human": cfg.RaceMixHumanShare = value; break;
                            case "dwarf": cfg.RaceMixDwarves = value; break;
                            case "highelf": cfg.RaceMixHighElves = value; break;
                            case "woodelf": cfg.RaceMixWoodElves = value; break;
                            case "orc": cfg.RaceMixOrcs = value; break;
                            case "gnome": cfg.RaceMixGnomes = value; break;
                            case "giantkin": cfg.RaceMixGiantkin = value; break;
                            case "duskelf":
                            case "deepkin": cfg.RaceMixDuskElves = value; break;
                            case "hornkin": cfg.RaceMixHornkin = value; break;
                            default:
                                throw new ArgumentException($"--race-mix: unknown race '{kv[0]}' (human, dwarf, highelf, woodelf, orc, gnome, giantkin, duskelf, hornkin)");
                        }
                    }
                    break;

                // Render the heightmap in 3D and write the frames out, without generating
                // anything. The same renderer the GUI's Source view drives, reachable headlessly
                // so a heightmap can be judged from a terminal or a script.
                case "--preview3d":
                    preview3d = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                        outDir = args[++i];
                    break;

                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    return 1;
            }
        }

        if (fitHeightmap && allowUnverifiedSize)
        {
            Console.Error.WriteLine(
                "--fit-heightmap and --allow-unverified-size are alternatives; give one of them.");
            return 1;
        }

        if (fitHeightmap)
        {
            if (options.Heightmap is not MapGen.FileHeightmapProvider file)
            {
                Console.Error.WriteLine(
                    "--fit-heightmap applies to --heightmap. A Forge preset already chooses its "
                    + $"own output size, so set that to {MapGen.TileFit.KnownList} instead.");
                return 1;
            }

            if (!File.Exists(file.Path))
            {
                Console.Error.WriteLine($"No heightmap at {file.Path}");
                return 1;
            }

            var (fileWidth, fileHeight) = MapGen.TileFit.Measure(file.Path);
            var target = MapGen.TileFit.Nearest(fileWidth, fileHeight);

            if (MapGen.TileFit.Fits(fileWidth, fileHeight))
                Console.WriteLine($"--fit-heightmap: {fileWidth}x{fileHeight} is a size CK3 renders; "
                                  + "nothing to resample.");
            else
            {
                options.Heightmap = new MapGen.FileHeightmapProvider(file.Path, target);
                Console.WriteLine($"--fit-heightmap: {fileWidth}x{fileHeight} -> "
                                  + $"{target.Width}x{target.Height}");
            }
        }

        if (allowUnverifiedSize)
        {
            // The provider was built during parsing, before the flag could be known; rebuild it
            // with the flag rather than threading a mutable setting through both providers.
            options.Heightmap = options.Heightmap switch
            {
                MapGen.FileHeightmapProvider file
                    => new MapGen.FileHeightmapProvider(file.Path, null, allowUnverifiedSize: true),
                MapGen.ForgeHeightmapProvider forge
                    => new MapGen.ForgeHeightmapProvider(forge.Pipeline, forge.Name, allowUnverifiedSize: true),
                var other => other,
            };
        }

        if (azgaarWeathered)
        {
            // Last, so the fit and the size waiver are already on the file it starts from.
            if (options.Heightmap is not MapGen.FileHeightmapProvider file || string.IsNullOrWhiteSpace(options.AzgaarJsonPath))
            {
                Console.Error.WriteLine("--azgaar-terrain weathered needs --heightmap <png> and --azgaar <export.json>.");
                return 1;
            }

            options.Heightmap = new MapGen.AzgaarReliefProvider(file.Path, options.AzgaarJsonPath, cfg.Seed,
                file.FitTo, file.AllowUnverifiedSize);
        }

        if (preview3d)
        {
            if (options.Heightmap is null)
            {
                Console.Error.WriteLine("--preview3d needs --heightmap <path> or --forge <preset.json>.");
                return 1;
            }

            return Preview3d(options.Heightmap, cfg, outDir);
        }

        // Handle static-only copy before checking GUI or Heightmap constraints
        if (staticOnly)
        {
            modDir ??= GenerationOptions.DefaultModDir;

            Console.WriteLine($"Running in static-only mode. Destination: {modDir}");
            using var tracked = Core.ModManifest.Track(modDir);

            var sets = Ck3MapGen.Emit.StaticFileWriter.SetsFor(cfg);
            if (cfg.EnableWilderness)
            {
                // The set calls a generated effect by name; a static-only ship into a fresh
                // folder would otherwise leave that reference dangling. Needs the game folder,
                // which a static-only run does not otherwise touch.
                if (Core.GameLocator.IsGameDir(options.GameDir))
                    Ck3MapGen.Emit.BuildingStripWriter.Write(modDir, options.GameDir);
                else
                    Console.WriteLine("  buildings: game folder not found, gen_strip_buildings_effect not refreshed");
            }

            // Using UtcNow as runStarted ensures all previously existing files in the target
            // folder are considered older than this run and will be overwritten/refreshed — all
            // but the few a full write generates over their static copies, which hold the world.
            Ck3MapGen.Emit.StaticFileWriter.WriteAll(modDir, sets, DateTime.UtcNow,
                (_, relative) => Ck3MapGen.Emit.StaticFileWriter.WrittenPerWorld(relative));
            return 0;
        }

        // Draw a widget and stop. Nothing is generated and nothing is written to the mod, so this
        // is safe to run against a live mod folder while the game is open.
        if (previewTarget is not null)
        {
            if (string.IsNullOrWhiteSpace(options.GameDir) || !Core.GameLocator.IsGameDir(options.GameDir))
            {
                Console.Error.WriteLine("Error: Crusader Kings III game directory not found. Please specify with --game <path>.");
                return 1;
            }

            return Core.GuiPreviewCommand.Run(previewTarget, options.GameDir, modDir, previewOut,
                previewRows, previewLoc);
        }

        if (guiOnly)
        {
            modDir ??= GenerationOptions.DefaultModDir;

            if (string.IsNullOrWhiteSpace(options.GameDir) || !Core.GameLocator.IsGameDir(options.GameDir))
            {
                Console.Error.WriteLine("Error: Crusader Kings III game directory not found. Please specify with --game <path>.");
                return 1;
            }

            using var tracked = Core.ModManifest.Track(modDir);
            Console.WriteLine($"Running in GUI-only mode.");
            Console.WriteLine($"  Game folder: {options.GameDir}");
            Console.WriteLine($"  Mod folder:  {modDir}");

            // 1. Write/patch frontend_main.gui (disabling cold-boot portrait crash & injecting watermark)
            // The main-menu portrait trial as the world was written with it (its proctool.txt keeps the
            // settings), or as asked here: a GUI-only rewrite must not quietly undo the world's choice.
            string record = Path.Combine(modDir, Core.RunLog.FileName);
            bool keepPortraits = cfg.MenuPortraits
                || (File.Exists(record) && File.ReadAllText(record).Contains("\"MenuPortraits\": true", StringComparison.Ordinal));
            FrontendWriter.WriteFrontend(modDir, options.GameDir, keepPortraits);

            // 2. Write/patch in-game views (county view, character view, title view)
            //
            // --societies here as well as on a full run: the HUD tab is a .gui edit, so it is one
            // of the things --gui-only exists to iterate on without regenerating a world.
            GuiWriter.WriteAll(modDir, options.GameDir, cfg.EnableSocieties || cfg.EnableSocietyPrototype, cfg.EnableWilderness,
                cfg.EnableChronicle);

            // 3. The debug panel's Events tab. The panel itself needs world facts and is not
            //    rewritten here, but the tab is its own .gui type and loc, so it can be. Skipped on a
            //    mod with no panel, which has nothing to put the tab in.
            if (File.Exists(Path.Combine(modDir, "gui", "gen_debug_panel.gui")))
                DebugPanel.WriteEventsTab(modDir, options.GameDir);

            if (Core.RunLog.WroteFolder(modDir))
                Core.RunLog.Append(modDir, Core.RunLog.GuiRewriteHeading, Core.RunLog.GameVersionLine(options.GameDir));

            return 0;
        }

        if (gui)
        {
            ApplicationConfiguration.Initialize();
            AppGUI.Theme.ApplyColorMode();
            System.Windows.Forms.Application.Run(new AppGUI.MainForm(options));
            return 0;
        }

        if (options.Heightmap is null)
        {
            Console.Error.WriteLine(
                "Usage: Ck3MapGen --heightmap <file.png> | --forge <preset.json>");
            Console.Error.WriteLine(
                "       [--mod [name|dir]] [--game dir]");
            Console.Error.WriteLine(
                "       [--seed n] [--out dir]");
            Console.Error.WriteLine(
                "       [--debug-images | --no-debug-images]  debug PNGs; default is on only when no --mod is written");
            Console.Error.WriteLine(
                "       [--normalize-heightmap | --shift-heightmap [source sea level 0-255]]");
            Console.Error.WriteLine(
                $"       [--fit-heightmap]  resamples the PNG to the nearest of {MapGen.TileFit.KnownList}");
            Console.Error.WriteLine(
                "       [--allow-unverified-size]  builds at the heightmap's own size, to test whether CK3 renders it");
            Console.Error.WriteLine(
                "       [--land-top 0-255] [--land-top-percentile 0-100]");
            Console.Error.WriteLine(
                "       [--azgaar <export.json>]  optional; borrows names from an Azgaar map");
            Console.Error.WriteLine(
                "       [--azgaar-terrain drawn|weathered]  drawn (default) builds the PNG as it stands; weathered adds hills, ridges and erosion");
            Console.Error.WriteLine(
                "       [--impassable-mask <mask.png>]  optional; white = impassable, black = passable, transparent = automatic, painted over provinces.png");
            Console.Error.WriteLine(
                "       [--impassable-mask-mode snap|touch]  snap (default) cuts provinces to the paint; touch turns whole provinces");
            Console.Error.WriteLine(
                "       [--impassable-paint-mode manual|manualplusauto]  manual (default): transparent is passable; manualplusauto: the auto-cut fills it in");
            Console.Error.WriteLine(
                "       [--gender historical|mixed|femaledominated]  which way the world's laws and rulers lean; historical is the default");
            Console.Error.WriteLine(
                "       [--nomads]  nomadic hordes on the steppe, as the GUI's Enable Nomad Hordes; off by default");
            Console.Error.WriteLine(
                "       [--no-calendar]  keep CK3's month names and AD instead of the world's own calendar");
            Console.Error.WriteLine(
                "       [--calendar-era \"Name[,SHORT]\"] [--calendar-months \"Jan,Feb,...\"]  typed calendar names; blanks are generated");
            Console.Error.WriteLine(
                "This tool builds a CK3 mod around a heightmap: one you supply as a 16-bit PNG, or "
                + "one produced from a CK3 Heightmap Forge preset.");
            return 1;
        }

        // --mod named the mod after its folder; a regenerated world keeps the name it was given.
        if (recordedModName is not null) options.ModName = recordedModName;

        if (climateAb is not null) return Tools.ClimateCirculationChecks.Compare(options, climateAb);

        Console.WriteLine($"Game folder: {options.GameDir}");

        Core.Stage.Begin();
        Core.RunLog.Begin();

        // After RunLog, so the router sits outside its tee: a branch's collected output is replayed
        // through Console at the join and therefore reaches proctool.txt in replay order, not in
        // the order two threads produced it.
        Core.ConsoleFork.Install();
        try
        {
            var result = Generator.Generate(options);

            // A history saved beside a mod, written as a full write the way the GUI's Write mod does
            // with one restored — moved to its year after the world is built. What a re-emit of the
            // same history has to reproduce, file for file.
            if (appliedHistoryPath is not null)
            {
                var saved = MapGen.AppliedHistory.Load(Path.GetDirectoryName(Path.GetFullPath(appliedHistoryPath))!)
                    ?? throw new InvalidOperationException($"No readable history at {appliedHistoryPath}.");
                options.AppliedHistory = saved;
                result = result.WithConfig(result.Config.AtStartYear(saved.Year, saved.PeopleSalt));
                Console.WriteLine($"Applied history: written as {result.Config.StartYear}");
            }

            if (modDir is not null)
            {
                // A regenerate is meant to give the same world back. Checked here, with the new
                // world built and the old one still on disk untouched, because past this point the
                // folder is cleared.
                WorldIdentity? before = null;
                SaveSurface? savesBefore = null;
                if (regenerate)
                {
                    // What saved campaigns hold on to, read while the old files are still there.
                    try { savesBefore = SaveSurface.Read(modDir); }
                    catch (IOException) { }
                    before = WorldIdentity.Read(modDir);
                    if (before is null)
                        Console.WriteLine("Same-world check skipped: the mod on disk could not be read as a generated world.");
                    else
                    {
                        var (same, total) = before.Shares(result.Titles);
                        Console.WriteLine($"Same-world check: {same:N0} of the {total:N0} counties this build generates are in the mod now, province for province.");
                        if (same < total * Regeneration.SameWorldShare && !force)
                        {
                            Console.Error.WriteLine(
                                "Nothing was written. This build makes a different world from this record: its draws have moved "
                                + "since the mod was written, or the mod was made with an input the record does not hold (a climate "
                                + "paint, a heightmap fitting flag). Writing it would replace the world, break saves made on it, and "
                                + "leave most saved edits with nothing to land on. Pass --force to write it anyway.");
                            return Regeneration.DifferentWorld;
                        }
                    }

                    // The ground is the same, but names and people are only decided in the write.
                    // Everything except gfx is small, so the old world is kept whatever comes out.
                    Console.WriteLine($"The world as it was (all but gfx) is backed up to {Regeneration.Backup(modDir)}");
                }

                var written = Generator.WriteMod(result, options, modDir);
                if (fresh)
                {
                    // The backup above holds the edits file; left in the mod it would be replayed
                    // by the next ordinary write, which is what fresh is asked to be rid of.
                    string overlayPath = Path.Combine(modDir, AppGUI.EditOverlay.FileName);
                    int dropped = AppGUI.EditOverlay.Load(overlayPath)?.Count ?? 0;
                    if (File.Exists(overlayPath)) File.Delete(overlayPath);
                    Console.WriteLine($"  edits: {dropped} saved in the world editor were not carried over, because this is a fresh regenerate; "
                                      + $"{AppGUI.EditOverlay.FileName} is in the backup");
                    ModManifest.DropHandEdits(modDir);
                }
                else ReplayEdits(result, written, modDir, options);
                if (historyYears.Count > 0) AcceptHistory(result, written, modDir, options.GameDir, historyYears, historyRules, historyNomads);

                // Last: records what was written, and puts back files changed by hand before it.
                ModManifest.FinishWrite(modDir);
                if (before is not null && WorldIdentity.Read(modDir) is { } after) Console.WriteLine(before.Against(after));

                // The write decides the keys, so this can only be said afterwards; the backup
                // taken above is the way back when it comes out badly.
                if (savesBefore is not null)
                    foreach (string line in savesBefore.Against(SaveSurface.Read(modDir)).Lines()) Console.WriteLine(line);
            }
            if (debugImages ?? modDir is null)
                Core.Stage.Time("debug images", () => Generator.WriteDebugImages(result, outDir, scale));
            Core.Stage.Report();
        }
        catch (Exception ex) when (modDir is not null)
        {
            // The record goes into whatever was written before the failure, so a half-written
            // folder says why. Printed once, to stdout, and the exit code carries the rest.
            Console.WriteLine(ex);
            Core.RunLog.Write(modDir, options, $"failed: {ex.Message}");
            return 1;
        }

        if (modDir is not null) Core.RunLog.Write(modDir, options, "completed");
        return 0;
    }

    /// <summary>
    /// Lays the edits kept beside the mod (<see cref="AppGUI.EditOverlay"/>, which the write's
    /// clear leaves in place) over the world just written, the way the window's Write mod does.
    /// Without it a mod regenerated from the command line kept the file and lost the edits.
    ///
    /// The file itself is left as it was. Replaying it is repeatable, and an edit that found
    /// nothing to land on under these settings may land again under the next.
    /// </summary>
    private static void ReplayEdits(GenerationResult result, Emit.WrittenContent written, string modDir,
        GenerationOptions options)
    {
        if (AppGUI.EditOverlay.Load(Path.Combine(modDir, AppGUI.EditOverlay.FileName)) is not { Count: > 0 } overlay) return;

        if (overlay.Heightmap is not null && overlay.Heightmap != options.Heightmap?.Detail)
        {
            Console.WriteLine($"  edits: {overlay.Count} saved beside the mod belong to another heightmap ({overlay.Heightmap}) and were left alone");
            return;
        }

        var edits = new AppGUI.WorldEdits();
        edits.Attach(result, written, modDir);
        var (applied, missed) = edits.Import(overlay);
        if (applied > 0) Emit.WorldOverwrite.Apply(modDir, result, written, edits.Pending, options.GameDir);

        string dropped = missed > 0 ? $"; {missed} had nothing to land on in this world" : "";
        Console.WriteLine(applied > 0
            ? $"  edits: {applied} carried over from {AppGUI.EditOverlay.FileName} and written into the mod{dropped}"
            : $"  edits: none carried over{dropped}");
        foreach (string line in edits.UnmatchedReport()) Console.WriteLine(line);
    }

    /// <summary>
    /// Runs the written world's history on and accepts it, once per entry in
    /// <paramref name="years"/>, each carrying on from the last — what the Quick page does when the
    /// player watches the history and accepts, continues and accepts again.
    /// </summary>
    private static void AcceptHistory(GenerationResult result, Emit.WrittenContent written, string modDir,
        string gameDir, List<int> years, MapGen.RealmRules rules, double nomads = 1.0)
    {
        MapGen.AppliedHistory? applied = null;
        foreach (int span in years)
        {
            var history = AppGUI.QuickHistory.PrepareAsync(result, written, applied).GetAwaiter().GetResult()
                ?? throw new InvalidOperationException("This world has no grown realms to run a history on.");
            if (rules != MapGen.RealmRules.All) history.Rules = rules;
            if (nomads != 1.0) history.Settings = history.Settings with { Nomads = nomads };
            for (int y = 0; y < span; y++) history.Tick();

            applied = history.Capture();
            Console.WriteLine($"History: run on {span} years, accepted in {applied.Year}{history.PeoplesSummary()}{history.NomadSummary()}");
            (result, written) = Core.Stage.Time("apply history",
                () => Emit.ContentWriter.ApplyHistory(modDir, gameDir, result, written, applied));
            applied.Save(modDir);
        }
    }

    /// <summary>
    /// Renders the heightmap in 3D from four sides, plus one frame of what CK3 will actually draw
    /// after the packer has decimated it, and writes them as PNGs.
    /// </summary>
    private static int Preview3d(MapGen.HeightmapProvider source, MapConfig cfg, string outDir)
    {
        if (source is MapGen.FileHeightmapProvider onDisk && !File.Exists(onDisk.Path))
        {
            Console.Error.WriteLine($"No heightmap at {onDisk.Path}");
            return 1;
        }

        Directory.CreateDirectory(outDir);

        var loaded = source.Produce(cfg, CancellationToken.None, MapGen.ConsoleProgress.Instance);
        MapGen.HeightmapSource.Diagnose(loaded, cfg);

        // What the game will be handed, not what was drawn — the normaliser is the whole reason a
        // heightmap that looks fine in an image editor can ship as a plateau.
        var normalized = loaded.Levels(cfg);

        const int Width = 1600, Height = 900;
        var field = AppGUI.Heightfield.Downsample(normalized, loaded.Width, loaded.Height, AppGUI.Heightfield.PreviewCols);

        Console.WriteLine($"  field {field.Cols}x{field.Rows}, " +
                          $"{100 * field.LandShare:F1}% land, highest {field.LandMax}/65535");

        var view = AppGUI.HeightfieldView.Default;

        foreach (var (name, yaw) in ((string, double)[])
                 [("ne", 0.7), ("se", 2.4), ("sw", 3.9), ("nw", 5.5)])
        {
            var frame = AppGUI.HeightfieldRenderer.Render(
                field, view with { Yaw = yaw }, Width, Height);

            string file = Path.Combine(outDir, $"preview3d_{name}.png");
            Io.PngWriter.WriteRgb8(file, frame.Width, frame.Height, frame.Rgb);
            Console.WriteLine($"  wrote {file}");
        }

        // The same angle again, through the packer, so the two can be flipped between.
        var packed = Emit.HeightmapPacker.Reconstruct(
            normalized, loaded.Width, loaded.Height, cfg.HeightmapSagBudget,
            Emit.HeightmapPacker.TileStepFor(cfg), cfg.BalanceNeighbourLods);

        long changed = 0, sum = 0;
        int worst = 0;
        for (long i = 0; i < packed.LongLength; i++)
        {
            int d = Math.Abs(packed[i] - normalized[i]);
            if (d == 0) continue;
            changed++;
            sum += d;
            if (d > worst) worst = d;
        }

        Console.WriteLine($"  packing moves {100.0 * changed / packed.LongLength:F1}% of pixels, " +
                          $"mean {(changed == 0 ? 0 : (double)sum / changed) / MapDataWriter.Step255:F2}/255, " +
                          $"worst {(double)worst / MapDataWriter.Step255:F2}/255");

        var packedField = AppGUI.Heightfield.Downsample(packed, loaded.Width, loaded.Height, AppGUI.Heightfield.PreviewCols);
        var packedFrame = AppGUI.HeightfieldRenderer.Render(packedField, view, Width, Height);

        string packedPath = Path.Combine(outDir, "preview3d_as_ck3_renders_it.png");
        Io.PngWriter.WriteRgb8(packedPath, packedFrame.Width, packedFrame.Height, packedFrame.Rgb);
        Console.WriteLine($"  wrote {packedPath}");

        var plain = AppGUI.HeightfieldRenderer.Render(field, view, Width, Height);
        string plainPath = Path.Combine(outDir, "preview3d_source.png");
        Io.PngWriter.WriteRgb8(plainPath, plain.Width, plain.Height, plain.Rgb);
        Console.WriteLine($"  wrote {plainPath}");

        // A straight vertical pan, three frames. The map must slide along one axis and hold its
        // shape; if the two pan components carry different units it skews instead, which is what
        // the vertical drag used to do on any map that was not square.
        var panned = view.Zoomed(0.45);
        for (int s = -1; s <= 1; s++)
        {
            var step = panned.Panned(0, s * 0.22);
            var frame = AppGUI.HeightfieldRenderer.Render(field, step, Width, Height);
            string file = Path.Combine(outDir, $"preview3d_pan{s + 1}.png");
            Io.PngWriter.WriteRgb8(file, frame.Width, frame.Height, frame.Rgb);
            Console.WriteLine($"  wrote {file}");
        }

        // A pitch sweep. The map must stay the same size through it — tilting is an orbit, not a
        // zoom, and re-fitting the distance per frame is what made it behave like one.
        foreach (double pitch in (double[])[0.25, 0.55, 1.05])
        {
            var tilted = view with { Pitch = pitch };
            var frame = AppGUI.HeightfieldRenderer.Render(field, tilted, Width, Height);
            string file = Path.Combine(outDir, $"preview3d_tilt{pitch:F2}.png");
            Io.PngWriter.WriteRgb8(file, frame.Width, frame.Height, frame.Rgb);
            Console.WriteLine($"  wrote {file}");
        }

        // And the same pair zoomed in, which is the only scale the packer's decimation is visible
        // at — across a whole map a 64-pixel tile is smaller than a screen pixel.
        var close = view.Zoomed(0.18) with { PanX = 0.10, PanY = -0.14 };

        foreach (var (name, from) in ((string, AppGUI.Heightfield)[])
                 [("close_source", field), ("close_as_ck3_renders_it", packedField)])
        {
            var frame = AppGUI.HeightfieldRenderer.Render(from, close, Width, Height);
            string file = Path.Combine(outDir, $"preview3d_{name}.png");
            Io.PngWriter.WriteRgb8(file, frame.Width, frame.Height, frame.Rgb);
            Console.WriteLine($"  wrote {file}");
        }

        return 0;
    }

    /// <summary>
    /// A <c>--mod</c> value as a directory: a path is taken as written, a bare name is a folder of
    /// that name inside the launcher's mod folder.
    /// </summary>
    private static string ModDir(string value)
        => Path.IsPathRooted(value) || value.Contains(Path.DirectorySeparatorChar)
           || value.Contains(Path.AltDirectorySeparatorChar)
            ? value
            : Path.Combine(GenerationOptions.ModRoot, value);

    /// <summary>The <c>--start-date</c> value, a bookmark date to open a world at; null for the earliest.</summary>
    private static string? StartDateArg(string[] args)
        => Array.IndexOf(args, "--start-date") is var at && at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
}
