using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ck3MapGen.Core;

/// <summary>
/// What this tool last wrote into a mod folder, file by file, so that a file changed by hand since
/// can be told from one the tool left there — and kept through the next write instead of being
/// cleared with everything else.
///
/// <c>proctool_manifest.json</c> holds a content hash per file. A full write stamps it
/// (<see cref="FinishWrite"/>); anything the tool does to the mod afterwards — an overwrite of
/// edits, a loaded-world save, a static refresh, a history re-emit — runs inside
/// <see cref="Track"/>, which re-records only the files that operation touched. A file whose
/// content no longer matches its entry was therefore changed by something else: a hand edit.
///
/// Text files are hashed without the watermark block, BOM and line-end style, so the stamp's
/// version line does not make every file look different from one build to the next. That matters
/// for the write that follows a hand edit (<see cref="BeginWrite"/>, <see cref="FinishWrite"/>):
/// the edited file is put back only where the new write produced the same file the old one did,
/// because then the edit was made against exactly what is there again. Where the tool now writes
/// that file differently the new file stands, and the edited copy waits in the backup folder for
/// the user to merge.
///
/// A mod written before this existed has no manifest, and nothing in it can be called a hand
/// edit; its first write under this build starts the record.
/// </summary>
public static class ModManifest
{
    public const string FileName = "proctool_manifest.json";

    /// <param name="Hash">Content hash; a text file's is of its text without stamp, BOM or CR.</param>
    /// <param name="Size">Bytes on disk when recorded, with <paramref name="Modified"/> the cheap test for "untouched".</param>
    public sealed record Entry(string Hash, long Size, long Modified);

    private sealed class Data
    {
        public string Tool { get; set; } = "";
        public Dictionary<string, Entry> Files { get; set; } = [];
    }

    /// <summary>Files changed, added or deleted by something other than this tool, as mod-relative paths.</summary>
    public sealed record HandEdits(IReadOnlyList<string> Modified, IReadOnlyList<string> Added, IReadOnlyList<string> Deleted)
    {
        public int Count => Modified.Count + Added.Count + Deleted.Count;
    }

    /// <summary>What <see cref="FinishWrite"/> did with the hand edits <see cref="BeginWrite"/> found.</summary>
    /// <param name="Kept">Put back as they were: edited files, added files, and deletions made again.</param>
    /// <param name="Conflicts">Not put back, each with why; the edited copies are in <paramref name="Backup"/>.</param>
    public sealed record Outcome(int Found, IReadOnlyList<string> Kept, IReadOnlyList<(string File, string Why)> Conflicts, string? Backup);

    private sealed record Pending(HandEdits Edits, Dictionary<string, string> OldHashes, string Backup);

    private static readonly Dictionary<string, Pending> Waiting = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The tool's own records in the mod root: never part of the mod, never a hand edit.</summary>
    private static bool Ignored(string relative)
        => !relative.Contains('/')
           && (relative.Equals(FileName, StringComparison.OrdinalIgnoreCase)
               || relative.Equals(RunLog.FileName, StringComparison.OrdinalIgnoreCase)
               || relative.Equals(AppGUI.EditOverlay.FileName, StringComparison.OrdinalIgnoreCase)
               || relative.Equals(MapGen.AppliedHistory.FileName, StringComparison.OrdinalIgnoreCase)
               || relative.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<(string Relative, FileInfo Info)> Files(string modDir)
    {
        var root = new DirectoryInfo(modDir);
        if (!root.Exists) yield break;
        foreach (var info in root.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(modDir, info.FullName).Replace('\\', '/');
            if (!Ignored(relative)) yield return (relative, info);
        }
    }

    private static string Hash(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (Path.GetExtension(path).ToLowerInvariant() is ".txt" or ".yml" or ".gui")
            bytes = Encoding.UTF8.GetBytes(Emit.StaticRefresh.Normalise(Encoding.UTF8.GetString(bytes)));
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static Entry Record(FileInfo info) => new(Hash(info.FullName), info.Length, info.LastWriteTimeUtc.Ticks);

    private static Data? Load(string modDir)
    {
        string path = Path.Combine(modDir, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path), Json);
            if (data is null) return null;
            data.Files = new Dictionary<string, Entry>(data.Files, StringComparer.OrdinalIgnoreCase);
            return data;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Save(string modDir, Data data)
    {
        data.Tool = RunLog.ToolVersion();
        data.Files = new Dictionary<string, Entry>(data.Files.OrderBy(p => p.Key, StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);
        File.WriteAllText(Path.Combine(modDir, FileName), JsonSerializer.Serialize(data, Json));
    }

    public static bool Exists(string modDir) => File.Exists(Path.Combine(modDir, FileName));

    /// <summary>
    /// What has been changed by hand since the tool last wrote, or null when the mod has no
    /// manifest to compare with. Only files whose size or time moved are read.
    /// </summary>
    public static HandEdits? Scan(string modDir)
    {
        if (Load(modDir) is not { } data) return null;

        var modified = new List<string>();
        var added = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (relative, info) in Files(modDir))
        {
            seen.Add(relative);
            if (!data.Files.TryGetValue(relative, out var entry)) { added.Add(relative); continue; }
            if (entry.Size == info.Length && entry.Modified == info.LastWriteTimeUtc.Ticks) continue;
            if (Hash(info.FullName) != entry.Hash) modified.Add(relative);
        }

        var deleted = data.Files.Keys.Where(k => !seen.Contains(k)).Order(StringComparer.Ordinal).ToList();
        modified.Sort(StringComparer.Ordinal);
        added.Sort(StringComparer.Ordinal);
        return new HandEdits(modified, added, deleted);
    }

    /// <summary>Records every file in the mod as the tool's own. Only for the end of a full write.</summary>
    private static Data Stamp(string modDir)
    {
        var entries = Files(modDir).ToList();
        var records = new Entry[entries.Count];
        Parallel.For(0, entries.Count, i => records[i] = Record(entries[i].Info));

        var data = new Data();
        for (int i = 0; i < entries.Count; i++) data.Files[entries[i].Relative] = records[i];
        Save(modDir, data);
        data.Files = new Dictionary<string, Entry>(data.Files, StringComparer.OrdinalIgnoreCase);
        return data;
    }

    /// <summary>
    /// Wraps something the tool does to a written mod, so the files it changes stay the tool's in
    /// the manifest. Files it does not touch keep their entries, hand edits among them. Does
    /// nothing for a mod with no manifest.
    /// </summary>
    public static IDisposable Track(string modDir) => new Tracker(modDir);

    private sealed class Tracker : IDisposable
    {
        private readonly string _modDir;
        private readonly Dictionary<string, (long Size, long Modified)>? _before;

        public Tracker(string modDir)
        {
            _modDir = modDir;
            if (!Exists(modDir)) return;
            _before = Files(modDir).ToDictionary(f => f.Relative, f => (f.Info.Length, f.Info.LastWriteTimeUtc.Ticks),
                StringComparer.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            if (_before is null || Load(_modDir) is not { } data) return;
            try
            {
                var now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (relative, info) in Files(_modDir))
                {
                    now.Add(relative);
                    if (_before.TryGetValue(relative, out var was) && was == (info.Length, info.LastWriteTimeUtc.Ticks)) continue;
                    data.Files[relative] = Record(info);
                }
                foreach (string gone in _before.Keys.Where(k => !now.Contains(k))) data.Files.Remove(gone);
                Save(_modDir, data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The operation itself succeeded. A manifest left behind only means its files read
                // as hand edits later, which keeps them rather than loses them.
                Console.WriteLine($"  {FileName} could not be updated: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Before a full write clears <paramref name="modDir"/>: finds the hand edits and copies the
    /// edited and added files out to the backup folder, where they stay whatever happens next.
    /// </summary>
    public static void BeginWrite(string modDir)
    {
        string key = Path.GetFullPath(modDir);
        lock (Waiting) Waiting.Remove(key);

        if (!Directory.Exists(modDir) || Load(modDir) is not { } data || Scan(modDir) is not { Count: > 0 } edits) return;

        string backup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ck3MapGen",
            "WorldBackups", Path.GetFileName(key.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-hand-edits");

        foreach (string relative in edits.Modified.Concat(edits.Added))
        {
            string copy = Path.Combine(backup, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(Path.Combine(modDir, relative), copy, overwrite: true);
        }

        var old = edits.Modified.Concat(edits.Deleted).ToDictionary(r => r, r => data.Files[r].Hash, StringComparer.OrdinalIgnoreCase);
        lock (Waiting) Waiting[key] = new Pending(edits, old, backup);

        Console.WriteLine($"  hand edits: {edits.Modified.Count} files changed, {edits.Added.Count} added and {edits.Deleted.Count} deleted since this tool last wrote here"
                          + (edits.Modified.Count + edits.Added.Count > 0 ? $"; copies kept in {backup}" : ""));
    }

    /// <summary>
    /// For a write that is meant to come out as the tool makes it (a fresh regenerate): forgets
    /// the hand edits <see cref="BeginWrite"/> found, so <see cref="FinishWrite"/> puts none back.
    /// Their copies stay in the backup folder. Returns how many there were.
    /// </summary>
    public static int DropHandEdits(string modDir)
    {
        Pending? pending;
        lock (Waiting) Waiting.Remove(Path.GetFullPath(modDir), out pending);
        if (pending is null) return 0;
        Console.WriteLine($"  hand edits: {pending.Edits.Count} not put back, because this is a fresh regenerate"
                          + (pending.Edits.Modified.Count + pending.Edits.Added.Count > 0 ? $"; their copies are in {pending.Backup}" : ""));
        return pending.Edits.Count;
    }

    /// <summary>
    /// After a full write and everything laid over it: records what the tool wrote, then puts the
    /// hand edits <see cref="BeginWrite"/> found back wherever the tool wrote the same file it had
    /// before. The manifest keeps the tool's version of those files, so they are still hand edits
    /// at the next write.
    /// </summary>
    public static Outcome FinishWrite(string modDir)
    {
        string key = Path.GetFullPath(modDir);
        Pending? pending;
        lock (Waiting) Waiting.Remove(key, out pending);

        var data = Stamp(modDir);
        if (pending is null) return new Outcome(0, [], [], null);

        var kept = new List<string>();
        var conflicts = new List<(string, string)>();

        foreach (string relative in pending.Edits.Modified)
        {
            if (!data.Files.TryGetValue(relative, out var now))
                conflicts.Add((relative, "this file is no longer written"));
            else if (now.Hash != pending.OldHashes[relative])
                conflicts.Add((relative, "this version writes the file differently"));
            else
            {
                File.Copy(Path.Combine(pending.Backup, relative), Path.Combine(modDir, relative), overwrite: true);
                kept.Add(relative);
            }
        }

        foreach (string relative in pending.Edits.Added)
        {
            if (data.Files.ContainsKey(relative)) { conflicts.Add((relative, "the tool now writes a file of this name")); continue; }
            string target = Path.Combine(modDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(pending.Backup, relative), target, overwrite: true);
            kept.Add(relative);
        }

        foreach (string relative in pending.Edits.Deleted)
        {
            if (!data.Files.TryGetValue(relative, out var now)) continue;   // gone on its own
            if (now.Hash != pending.OldHashes[relative]) { conflicts.Add((relative, "deleted by hand, but this version writes it differently, so it is back")); continue; }
            File.Delete(Path.Combine(modDir, relative));
            kept.Add(relative);
        }

        Console.WriteLine($"  hand edits: {kept.Count} of {pending.Edits.Count} kept"
                          + (conflicts.Count > 0 ? $"; {conflicts.Count} not put back, their copies are in {pending.Backup}:" : ""));
        foreach (var (file, why) in conflicts) Console.WriteLine($"    {file} — {why}");

        return new Outcome(pending.Edits.Count, kept, conflicts, pending.Backup);
    }
}
