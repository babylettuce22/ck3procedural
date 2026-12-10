namespace Ck3MapGen.Core;

/// <summary>
/// Generating a written world again from its own record, under the build that is running: the
/// full write the static refresh (<see cref="Emit.StaticRefresh"/>) is not, for everything that is
/// generated per world. The record gives the settings, the seed and the inputs; the edit overlay
/// and <see cref="ModManifest"/> carry the user's own work across; <see cref="WorldIdentity"/>
/// says, before anything is cleared, whether this build still makes the same world from them.
///
/// The record names its inputs by path. A heightmap that came from somewhere a path cannot name —
/// a Forge pipeline, a noise source — is not in it, and neither are a climate paint or the
/// heightmap fitting flags, so those worlds are regenerated from the window instead: the same
/// source loaded, Write mod onto the same folder. Everything that carries over does so there too,
/// because it happens in the write, not here.
/// </summary>
public static class Regeneration
{
    /// <summary>The process exit code for "this build would make a different world", which the window asks about.</summary>
    public const int DifferentWorld = 3;

    /// <summary>The share of generated counties that must already be in the mod, province for province, for it to count as the same world.</summary>
    public const double SameWorldShare = 0.95;

    public sealed record Recorded(string Heightmap, string? Azgaar, bool History, string? ModName, string SettingsJson, string? Version);

    /// <summary>What a mod's record says it was made from. Throws, saying why, when that is not enough to make it again.</summary>
    public static Recorded Read(string modDir)
    {
        if (!Directory.Exists(modDir) || !RunLog.WroteFolder(modDir))
            throw new InvalidOperationException($"{modDir} has no generation record ({RunLog.FileName}), so it is not a world this tool wrote.");
        if (RunLog.RecordedSettings(modDir) is not { } settings)
            throw new InvalidOperationException("This world's record is too old to say which settings it was made with.");

        var header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadLines(Path.Combine(modDir, RunLog.FileName)))
        {
            if (line.StartsWith("====", StringComparison.Ordinal)) break;
            int colon = line.IndexOf(':');
            if (colon > 0 && !header.ContainsKey(line[..colon])) header[line[..colon]] = line[(colon + 1)..].Trim();
        }

        string heightmap = header.GetValueOrDefault("Heightmap", "(none)");
        if (!File.Exists(heightmap))
            throw new InvalidOperationException(
                $"This world's heightmap is recorded as \"{heightmap}\", which is not an image file that is still there. "
                + "Load the same heightmap in the window and use Write mod onto this folder instead: saved edits and "
                + "hand-edited files are kept the same way.");

        string? azgaar = header.GetValueOrDefault("Azgaar", "(none)");
        if (azgaar is "(none)" or "") azgaar = null;
        if (azgaar is not null && !File.Exists(azgaar))
            throw new InvalidOperationException($"This world was made with the Azgaar export \"{azgaar}\", which is no longer there.");

        string? name = header.GetValueOrDefault("Mod name");
        return new Recorded(heightmap, azgaar, header.GetValueOrDefault("History") != "skipped",
            string.IsNullOrWhiteSpace(name) ? null : name, settings, RunLog.RecordedVersion(modDir));
    }

    /// <summary>
    /// The command line that writes <paramref name="modDir"/> again as recorded. The settings go
    /// first, so anything given after <c>--regenerate-world</c> on the real command line — a climate
    /// paint, a fitting flag — still has the last word.
    /// </summary>
    public static string[] Arguments(string modDir, Recorded recorded)
    {
        string settings = Path.Combine(Path.GetTempPath(), $"ck3mapgen-regenerate-{Guid.NewGuid():N}.json");
        File.WriteAllText(settings, recorded.SettingsJson);

        var args = new List<string> { "--settings", settings, "--heightmap", recorded.Heightmap };

        // A world recorded before faith had a say in realms was made without it, and the setting
        // is on by default: left to the default, writing the world again would redraw its realms.
        if (!recorded.SettingsJson.Contains("\"" + nameof(Config.MapConfig.FaithShapesRealms) + "\"", StringComparison.Ordinal))
            args.Add("--no-faith-realms");
        if (recorded.Azgaar is { } azgaar) { args.Add("--azgaar"); args.Add(azgaar); }
        if (!recorded.History) args.Add("--no-history");
        args.Add("--mod");
        args.Add(Path.GetFullPath(modDir));

        string applied = Path.Combine(modDir, MapGen.AppliedHistory.FileName);
        if (File.Exists(applied)) { args.Add("--applied-history"); args.Add(applied); }
        return [.. args];
    }

    /// <summary>
    /// Copies the mod's script, history, localisation and map data — everything but <c>gfx</c>,
    /// which is nearly all of its size and none of its identity — to the backup folder, and
    /// returns where. Taken before a regenerate clears the folder, so the world that was there can
    /// be put back over the same map if the new one's names and people come out differently.
    /// </summary>
    public static string Backup(string modDir)
    {
        string full = Path.GetFullPath(modDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string backup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ck3MapGen",
            "WorldBackups", Path.GetFileName(full), DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-before-regenerate");

        foreach (string file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(full, file);
            if (relative.StartsWith("gfx" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            string copy = Path.Combine(backup, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy, overwrite: true);
        }
        return backup;
    }
}

/// <summary>
/// Who and what a written world holds, by key and name, read off its files: enough to say whether
/// another write of it is the same world. Names matter as much as keys, because culture, faith
/// and ruler keys are plain indices that every world has.
/// </summary>
public sealed record WorldIdentity(
    IReadOnlySet<string> Titles,
    IReadOnlySet<string> Counties,
    IReadOnlyDictionary<string, string> Cultures,
    IReadOnlyDictionary<string, string> Faiths,
    IReadOnlyDictionary<string, string> Rulers)
{
    /// <summary>The identity of the mod in <paramref name="modDir"/>, or null when it cannot be read as a generated world.</summary>
    public static WorldIdentity? Read(string modDir)
    {
        try
        {
            var world = LoadedWorld.Open(modDir);
            Dictionary<string, string> Named(string kind)
                => world.Entries.Where(e => e.Kind == kind).GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First().Name);
            var rulers = world.Holders.Values.Distinct()
                .Where(world.Characters.ContainsKey).ToDictionary(id => id, id => world.Characters[id].Name);
            var counties = world.Baronies.Where(b => b.Value.Parent is not null)
                .GroupBy(b => b.Value.Parent!.Key, b => b.Key).Select(Ground).ToHashSet(StringComparer.Ordinal);
            return new WorldIdentity(world.Titles.Keys.ToHashSet(StringComparer.Ordinal), counties, Named("Culture"), Named("Faith"), rulers);
        }
        catch (Exception)
        {
            // Advisory only: a mod this build cannot open is still one it can write again.
            return null;
        }
    }

    /// <summary>
    /// How many of a freshly generated world's counties this mod already has, province for
    /// province. Asked before the write, when the ground is all there is: titles are only named,
    /// and so keyed, while the mod is being written. It says whether the map and its counties are
    /// the same; whether the names and people came out the same is <see cref="Against"/>'s to say
    /// afterwards.
    /// </summary>
    public (int Same, int Total) Shares(IEnumerable<MapGen.Title> generated)
    {
        int same = 0, total = 0;
        foreach (var county in MapGen.Titles.Flatten(generated).Where(t => t.Tier == "c"))
        {
            total++;
            if (Counties.Contains(Ground(county.Children.Select(b => b.ProvinceId)))) same++;
        }
        return (same, total);
    }

    /// <summary>A county as the provinces it is made of, which no naming or keying changes.</summary>
    private static string Ground(IEnumerable<int> provinces) => string.Join(',', provinces.Order());

    /// <summary>One line on how much of this world is in <paramref name="after"/> under the same key and name.</summary>
    public string Against(WorldIdentity after)
    {
        int titles = Titles.Count(after.Titles.Contains);
        static int Same(IReadOnlyDictionary<string, string> was, IReadOnlyDictionary<string, string> now)
            => was.Count(p => now.TryGetValue(p.Key, out string? name) && name == p.Value);
        int cultures = Same(Cultures, after.Cultures), faiths = Same(Faiths, after.Faiths), rulers = Same(Rulers, after.Rulers);

        bool all = titles == Titles.Count && cultures == Cultures.Count && faiths == Faiths.Count && rulers == Rulers.Count;
        return (all ? "The same world: " : "Not entirely the same world: ")
               + $"{titles:N0} of {Titles.Count:N0} titles, {cultures} of {Cultures.Count} cultures, {faiths} of {Faiths.Count} faiths "
               + $"and {rulers:N0} of {Rulers.Count:N0} rulers are there again under the same key and name"
               + (all ? "." : ". The old world's files are in the backup named above; what this means for saved campaigns is on the save check's lines.");
    }
}
