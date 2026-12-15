using System.Reflection;
using System.Text;
using System.Text.Json;
using Ck3MapGen.Config;

namespace Ck3MapGen.Core;

/// <summary>
/// Keeps a copy of everything a run prints, and writes it into the mod folder as
/// <c>proctool.txt</c> together with the settings that produced the mod.
///
/// The tool has no log object — every step talks to <see cref="Console"/>, and the GUI only
/// redirects that into a text box. Rather than thread a logger through the pipeline, this tees
/// <see cref="Console.Out"/>: whatever was already installed (stdout, the GUI's text box) keeps
/// receiving everything, and a buffer gets the same text. The front end then asks for the file
/// once the run is over, which is after <see cref="Stage.Report"/> — writing it from inside
/// <see cref="Generator.WriteMod"/> would cut the log off before the timing table.
///
/// The settings block is the same JSON a saved preset holds, so a mod folder documents how to
/// make it again: copy the block into a .json file and load it as a preset.
/// </summary>
public static class RunLog
{
    public const string FileName = "proctool.txt";

    /// <summary>The first line of every record. <see cref="WroteFolder"/> keys on it.</summary>
    private const string Header = "CK3 Procedural Map Tool — generation record";

    /// <summary>
    /// The refusal <see cref="Emit.ModWriter.ClearModDir"/> used to throw. Versions up to 0.87 wrote
    /// a record into the folder they had just refused, and that record then vouched for the folder
    /// on the next run; one carrying this text proves nothing.
    /// </summary>
    private const string LegacyRefusal = "does not look like a folder this tool wrote";

    private static readonly object Gate = new();
    private static readonly StringBuilder Buffer = new();
    private static TextWriter? _installed;
    private static DateTimeOffset _started;
    private static string? _claimed;

    /// <summary>
    /// Starts a fresh capture. Call beside <see cref="Stage.Begin"/>. Safe to call on every run:
    /// the tee is installed once and re-used, and only the buffer is reset.
    /// </summary>
    public static void Begin()
    {
        lock (Gate)
        {
            Buffer.Clear();
            _started = DateTimeOffset.Now;
            _claimed = null;

            // Console.SetOut wraps what it is given in a synchronised writer, so Console.Out is
            // never our instance itself; what it returns afterwards is what to compare against.
            // If something replaced Console.Out since, wrap that instead of stacking tees. The
            // ConsoleFork router in front of the tee is not a replacement — see RoutesTo.
            bool teed = _installed is not null
                        && (ReferenceEquals(Console.Out, _installed) || ConsoleFork.RoutesTo(_installed));

            if (!teed)
            {
                Console.SetOut(new TeeWriter(Console.Out));
                _installed = Console.Out;
            }
        }
    }

    /// <summary>Everything printed since <see cref="Begin"/>.</summary>
    public static string Text
    {
        get { lock (Gate) return Buffer.ToString(); }
    }

    /// <summary>
    /// Writes <c>proctool.txt</c> into <paramref name="modDir"/>: a header about the run, the
    /// settings as preset JSON, then the captured log. <paramref name="outcome"/> is a line such
    /// as "completed" or "cancelled", so a half-written folder says why it is half-written.
    ///
    /// Does nothing when the folder does not exist — a run cancelled before anything was written
    /// should not leave a folder containing only a log — and nothing when the folder is not one
    /// this tool wrote. The record is what <see cref="WroteFolder"/> trusts, so writing one into a
    /// folder the run refused would hand the next run permission to empty it.
    /// </summary>
    public static void Write(string modDir, GenerationOptions options, string outcome)
    {
        if (!Directory.Exists(modDir) || !WroteFolder(modDir)) return;
        WriteRecord(modDir, options, outcome);
    }

    /// <summary>
    /// Marks a folder as this tool's the moment it has been emptied for a write, before any of the
    /// mod exists. Without it a run killed mid-write would leave a folder with no record, and the
    /// next write would refuse to clear it. <see cref="Write"/> overwrites the outcome when the
    /// run ends; one that still reads "in progress" was interrupted.
    /// </summary>
    public static void Claim(string modDir, GenerationOptions options)
    {
        lock (Gate) _claimed = Path.GetFullPath(modDir);
        WriteRecord(modDir, options, "in progress — if this is still the outcome, the run was interrupted");
    }

    /// <summary>
    /// Whether the run since <see cref="Begin"/> got as far as clearing and claiming
    /// <paramref name="modDir"/>. Until it has, the folder still holds the previous mod untouched,
    /// and a run that stops short must leave it — record and all — as it was.
    /// </summary>
    public static bool ClaimedThisRun(string modDir)
    {
        lock (Gate)
            return _claimed is not null
                   && string.Equals(_claimed, Path.GetFullPath(modDir), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether <paramref name="modDir"/> holds a record this tool wrote, which is the only thing
    /// that allows <see cref="Emit.ModWriter.ClearModDir"/> to empty it. A descriptor.mod is not
    /// enough: every CK3 mod has one.
    /// </summary>
    public static bool WroteFolder(string modDir)
    {
        string path = Path.Combine(modDir, FileName);
        if (!File.Exists(path)) return false;

        try
        {
            using var reader = new StreamReader(path);

            // Tolerate a '#' comment block in front of the header, such as the watermark's, so a
            // record that picked one up still counts. The watermark pass itself now skips it.
            string? first;
            while ((first = reader.ReadLine()) is not null && (first.Length == 0 || first[0] == '#')) { }
            if (first?.StartsWith(Header, StringComparison.Ordinal) != true) return false;

            for (string? line; (line = reader.ReadLine()) is not null && line.Length > 0; )
                if (line.StartsWith("Outcome:", StringComparison.Ordinal))
                    return !line.Contains(LegacyRefusal, StringComparison.Ordinal);

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private const string SettingsHeading = "==== Settings (preset JSON; save as .json and load as a preset) ====";
    private const string LogHeading = "==== Generation log ====";

    /// <summary>
    /// The settings JSON a mod's record carries, or null when there is no record or it predates
    /// the settings block.
    /// </summary>
    public static string? RecordedSettings(string modDir)
    {
        string path = Path.Combine(modDir, FileName);
        if (!File.Exists(path)) return null;

        string text = File.ReadAllText(path);
        int start = text.IndexOf(SettingsHeading, StringComparison.Ordinal);
        if (start < 0) return null;
        start += SettingsHeading.Length;
        int end = text.IndexOf(LogHeading, start, StringComparison.Ordinal);
        string json = (end < 0 ? text[start..] : text[start..end]).Trim();
        return json.StartsWith('{') ? json : null;
    }

    /// <summary>
    /// The build that wrote a mod, from its record's <c>Tool version:</c> line, with the commit
    /// suffix dropped; null when the record does not say.
    /// </summary>
    public static string? RecordedVersion(string modDir)
    {
        string path = Path.Combine(modDir, FileName);
        if (!File.Exists(path)) return null;
        foreach (string line in File.ReadLines(path))
        {
            if (line.Length == 0) break;
            if (line.StartsWith("Tool version:", StringComparison.Ordinal))
                return line["Tool version:".Length..].Trim().Split('+')[0];
        }
        return null;
    }

    /// <summary>The heading <see cref="Emit.StaticRefresh"/> appends to the record; <see cref="FilesVersion"/> looks for it.</summary>
    public const string StaticRefreshHeading = "Updated to this build's static files";

    /// <summary>
    /// The build a mod's hand-written files are at: the one that last refreshed them, or failing
    /// that the one that wrote the mod. What generated the world is still <see cref="RecordedVersion"/>.
    /// </summary>
    public static string? FilesVersion(string modDir)
    {
        string? version = RecordedVersion(modDir);
        string path = Path.Combine(modDir, FileName);
        if (!File.Exists(path)) return version;
        string heading = "==== " + StaticRefreshHeading;
        foreach (string line in File.ReadLines(path))
            if (line.StartsWith(heading, StringComparison.Ordinal) && line.LastIndexOf(" by ", StringComparison.Ordinal) is > 0 and var at)
                version = line[(at + 4)..].TrimEnd('=', ' ').Split('+')[0];
        return version;
    }

    /// <summary>Whether <paramref name="version"/> is behind this build. Versions that do not read as numbers are behind when they differ.</summary>
    public static bool IsOlder(string? version)
    {
        string current = ToolVersion().Split('+')[0];
        if (version is null || version == current) return false;
        return !Version.TryParse(version, out var was) || !Version.TryParse(current, out var now) || was < now;
    }

    /// <summary>The heading a <c>--gui-only</c> run appends to the record; <see cref="RecordedGameVersion"/> looks for it.</summary>
    public const string GuiRewriteHeading = "Interface patches rewritten";

    private const string GameVersionLabel = "Game version:";

    /// <summary>The record's line for the installed game's version, "(unknown)" when it cannot be read.</summary>
    public static string GameVersionLine(string? gameDir)
        => $"{GameVersionLabel}  {GameLocator.GameVersion(gameDir) ?? "(unknown)"}";

    /// <summary>
    /// The CK3 version a mod's patched windows were made from: the last rewrite's, or failing that
    /// the one the mod was generated with. The mod ships whole copies of the game's .gui files, so a
    /// game on another version runs windows that call functions and text it may not have. Null when
    /// the record does not say, as in every mod written before it was recorded.
    /// </summary>
    public static string? RecordedGameVersion(string modDir)
    {
        string path = Path.Combine(modDir, FileName);
        if (!File.Exists(path)) return null;

        // Only the header and the sections of a rewrite are looked at; the log between them is free text.
        string? version = null;
        bool reading = true;
        foreach (string line in File.ReadLines(path))
        {
            if (line.StartsWith("====", StringComparison.Ordinal))
                reading = line.StartsWith("==== " + StaticRefreshHeading, StringComparison.Ordinal)
                          || line.StartsWith("==== " + GuiRewriteHeading, StringComparison.Ordinal);
            else if (reading && line.StartsWith(GameVersionLabel, StringComparison.Ordinal))
                version = line[GameVersionLabel.Length..].Trim() is { Length: > 0 } said && said != "(unknown)" ? said : null;
        }
        return version;
    }

    /// <summary>
    /// The CK3 version a mod's windows were made from and the one installed now, when both are known
    /// and differ; null when they agree or either cannot be told.
    /// </summary>
    public static (string Was, string Now)? GameMismatch(string modDir, string? gameDir)
        => GameLocator.GameVersion(gameDir) is { } now && RecordedGameVersion(modDir) is { } was && was != now
            ? (was, now) : null;

    /// <summary>
    /// Adds a dated section to the end of a mod's record, after its generation log, for work done
    /// to the mod since it was written. The header, and so <see cref="WroteFolder"/>, are untouched.
    /// </summary>
    public static void Append(string modDir, string heading, string body)
    {
        string text = $"{Environment.NewLine}==== {heading} — {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} by {ToolVersion()} ===="
                      + Environment.NewLine + body.Replace("\r\n", "\n").Replace("\n", Environment.NewLine) + Environment.NewLine;
        File.AppendAllText(Path.Combine(modDir, FileName), text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void WriteRecord(string modDir, GenerationOptions options, string outcome)
    {
        var cfg = options.Config;
        var text = new StringBuilder();

        text.AppendLine(Header);
        text.AppendLine($"Tool version:  {ToolVersion()}");
        text.AppendLine($"Started:       {_started:yyyy-MM-dd HH:mm:ss zzz}");
        text.AppendLine($"Finished:      {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        text.AppendLine($"Outcome:       {outcome}");
        text.AppendLine($"Mod name:      {options.ModName}");
        text.AppendLine($"Mod folder:    {modDir}");
        text.AppendLine($"Game folder:   {options.GameDir}");
        text.AppendLine(GameVersionLine(options.GameDir));
        text.AppendLine($"Seed:          {cfg.Seed}");
        text.AppendLine($"Heightmap:     {DescribeHeightmap(options)}");
        text.AppendLine($"Quick:         {options.QuickSummary?.Split('\n')[0].Replace("Quick world: ", "") ?? "(not a Quick world)"}");
        text.AppendLine($"Azgaar:        {options.AzgaarJsonPath ?? "(none)"}");
        text.AppendLine($"History:       {(options.WriteHistory ? "written" : "skipped")}");
        text.AppendLine($"Packed map:    {(options.WritePacked ? "written" : "skipped")}");
        text.AppendLine($"Command line:  {Environment.CommandLine}");
        text.AppendLine($"Machine:       {Environment.MachineName}, {Environment.OSVersion}, "
                        + $"{Environment.ProcessorCount} cores, .NET {Environment.Version}");
        text.AppendLine();

        text.AppendLine(SettingsHeading);
        text.AppendLine(SettingsJson(cfg));
        text.AppendLine();

        text.AppendLine(LogHeading);
        text.Append(Text);

        // The header is built with AppendLine and the log with bare '\n'; one convention for the file.
        string body = text.ToString().Replace("\r\n", "\n").Replace("\n", Environment.NewLine);

        string path = Path.Combine(modDir, FileName);
        try
        {
            File.WriteAllText(path, body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            // The mod is already written; a record that could not be saved is not worth failing
            // the run over, but it is worth a line where the user will see it.
            Console.WriteLine($"Could not write {FileName}: {ex.Message}");
        }
    }

    private static string DescribeHeightmap(GenerationOptions options)
    {
        var source = options.Heightmap;
        if (source is null) return "(none)";
        if (options.HeightmapPath is { } file) return file;

        string detail = source.Detail;
        return string.IsNullOrWhiteSpace(detail) ? source.Label : $"{source.Label} — {detail}";
    }

    /// <summary>
    /// The config as the preset writer lays it out: one key per settable property. The view-only
    /// flag that only exists for the PropertyGrid is left out; the image-derived sizes are kept,
    /// because knowing what size the map was built at is the point of a record (the preset loader
    /// skips them anyway, as it always has).
    /// </summary>
    private static string SettingsJson(MapConfig cfg)
    {
        var values = cfg.GetType().GetProperties()
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
            .Where(p => p.Name != nameof(MapConfig.ShowAdvancedSettings))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToDictionary(p => p.Name, p => p.GetValue(cfg));

        return JsonSerializer.Serialize(values, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// The build this mod came out of. Public because the debug panel reports it inside the game,
    /// and a version printed in two places that disagree is worse than one printed in neither.
    /// </summary>
    public static string ToolVersion()
    {
        var assembly = typeof(RunLog).Assembly;
        string? informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return informational ?? assembly.GetName().Version?.ToString() ?? "unknown";
    }

    /// <summary>
    /// Forwards everything to the writer it replaced and keeps a copy. The copy is taken under
    /// <see cref="Gate"/>; the forward is not, because Console.SetOut already serialises callers.
    /// </summary>
    private sealed class TeeWriter(TextWriter inner) : TextWriter
    {
        public override Encoding Encoding => inner.Encoding;

        public override void Write(char value)
        {
            inner.Write(value);
            lock (Gate) Buffer.Append(value);
        }

        public override void Write(string? value)
        {
            inner.Write(value);
            if (value is null) return;
            lock (Gate) Buffer.Append(value);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            inner.Write(buffer, index, count);
            lock (Gate) Buffer.Append(buffer, index, count);
        }

        public override void WriteLine(string? value)
        {
            inner.WriteLine(value);
            lock (Gate) Buffer.Append(value).Append('\n');
        }

        public override void WriteLine()
        {
            inner.WriteLine();
            lock (Gate) Buffer.Append('\n');
        }

        public override void Flush() => inner.Flush();
    }
}
