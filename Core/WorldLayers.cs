namespace Ck3MapGen.Core;

/// <summary>One folder the game reads a world from: the install's <c>game</c> folder, or a mod.</summary>
/// <param name="Name">What to call it in notes and the window: "the game", or the mod's name.</param>
/// <param name="Root">The folder <c>common/</c>, <c>history/</c> and the rest sit in.</param>
/// <param name="ReplacePaths">
/// The descriptor's <c>replace_path</c> lines: folders (or single files) whose lower-layer
/// contents this layer removes before adding its own. A folder is replaced without its
/// subfolders, which is why <see cref="Emit.ModWriter"/> lists <c>history/characters/han</c>
/// on its own line.
/// </param>
public sealed record WorldLayer(string Name, string Root, IReadOnlyList<string> ReplacePaths, bool IsGame)
{
    public override string ToString() => Name;
}

/// <summary>A file as the game would load it: where it is, and which layer it won from.</summary>
public sealed record LayeredFile(string Relative, string Path, WorldLayer Layer);

/// <summary>
/// What CK3 actually loads for a world: the game folder, then each mod over it.
///
/// A generated world is not a self-contained set of files. Its descriptor replaces whole vanilla
/// folders (<c>history/characters</c>, <c>common/landed_titles</c>), its blank same-named files
/// silence others (<c>common/dynasties/00_dynasties.txt</c>), and everything else it does not
/// touch — vanilla's cultures, faiths, coats of arms and English text — is still loaded under it.
/// Reading the world the way the game does is what lets the editor see all of it, and the same
/// model opens the base game itself, with an empty mod as the layer edits are saved into.
///
/// Within a folder the order is the one measured from <c>database_conflicts.log</c>: a directory's
/// files asciibetically, then its subfolders, recursively (depth beats a <c>zz_</c> prefix).
/// A higher layer's file of the same relative path takes the lower one's place.
/// </summary>
public sealed class WorldLayers
{
    /// <summary>Bottom first: the game, then mods in load order.</summary>
    public IReadOnlyList<WorldLayer> Layers { get; }

    /// <summary>The layer saves are written into. Never the game folder.</summary>
    public WorldLayer Target { get; }

    /// <summary>
    /// Whether editing a file from a lower layer is allowed, by copying it whole into the target
    /// on save. On for the base game opened into a mod of its own; off for a generated world,
    /// whose inherited vanilla files are shown but left as the game has them.
    /// </summary>
    public bool CopyInherited { get; private init; }

    private WorldLayers(IReadOnlyList<WorldLayer> layers, WorldLayer target)
    {
        if (target.IsGame) throw new ArgumentException("The game folder is never written to.");
        Layers = layers;
        Target = target;
    }

    /// <summary>Only the mod: how worlds were read before layers, and the fallback with no game install.</summary>
    public static WorldLayers ModOnly(string modDir)
    {
        var mod = ModLayer(modDir);
        return new([mod], mod);
    }

    /// <summary>A mod over the game, the mod being where saves go: how a generated world loads.</summary>
    public static WorldLayers ModOverGame(string modDir, string? gameDir)
    {
        var mod = ModLayer(modDir);
        return GameLocator.IsGameDir(gameDir) ? new([GameLayer(gameDir!), mod], mod) : new([mod], mod);
    }

    /// <summary>
    /// The base game with an empty or existing mod over it as the place edits go. A file edited
    /// from the game is copied whole into <paramref name="targetDir"/> under the same path, where
    /// it takes the game file's place.
    /// </summary>
    public static WorldLayers GameWithTarget(string gameDir, string targetDir)
    {
        if (!GameLocator.IsGameDir(gameDir)) throw new ArgumentException($"Not a CK3 game folder: {gameDir}");
        var game = GameLayer(gameDir);
        string full = Path.GetFullPath(targetDir);
        string gameRoot = Path.GetFullPath(gameDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if ((full.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase)
            || gameRoot.StartsWith(full.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The mod edits are saved into cannot be inside, or contain, the game folder.");
        var target = Directory.Exists(full) ? ModLayer(full) : new WorldLayer(Path.GetFileName(full), full, [], false);
        return new([game, target], target) { CopyInherited = true };
    }

    private static WorldLayer GameLayer(string gameDir) => new("the game", Path.GetFullPath(gameDir), [], true);

    private static WorldLayer ModLayer(string modDir)
    {
        string root = Path.GetFullPath(modDir);
        string descriptor = Path.Combine(root, "descriptor.mod");
        var entry = System.IO.File.Exists(descriptor) ? ModLibrary.Read(descriptor) : null;
        return new(entry?.Name is { Length: > 0 } name ? name : Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)), root,
            [.. (entry?.ReplacePaths ?? []).Select(Normal)], false);
    }

    /// <summary>Whether the game folder is one of the layers.</summary>
    public bool HasGame => Layers.Any(l => l.IsGame);

    /// <summary>
    /// Every file the game loads from <paramref name="folder"/> and its subfolders, in load order,
    /// each from the layer that wins it.
    /// </summary>
    public IReadOnlyList<LayeredFile> Folder(string folder, string pattern = "*.txt")
    {
        folder = Normal(folder);
        var winners = new Dictionary<string, LayeredFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in Layers)
        {
            foreach (string replaced in layer.ReplacePaths)
                foreach (string key in winners.Keys.Where(k => k.Equals(replaced, StringComparison.OrdinalIgnoreCase)
                             || Parent(k).Equals(replaced, StringComparison.OrdinalIgnoreCase)).ToList())
                    winners.Remove(key);
            string root = Path.Combine(layer.Root, folder);
            if (!Directory.Exists(root)) continue;
            foreach (string path in Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories))
            {
                string relative = Normal(Path.GetRelativePath(layer.Root, path));
                winners[relative] = new(relative, path, layer);
            }
        }
        return [.. winners.Values.OrderBy(f => f.Relative, LoadOrder.Instance)];
    }

    /// <summary>The file the game loads at <paramref name="relative"/>, or null when no layer has it (or a higher one removed it).</summary>
    public LayeredFile? File(string relative)
    {
        relative = Normal(relative);
        LayeredFile? winner = null;
        foreach (var layer in Layers)
        {
            if (layer.ReplacePaths.Any(r => r.Equals(relative, StringComparison.OrdinalIgnoreCase)
                    || r.Equals(Parent(relative), StringComparison.OrdinalIgnoreCase)))
                winner = null;
            string path = Path.Combine(layer.Root, relative);
            if (System.IO.File.Exists(path)) winner = new(relative, Path.GetFullPath(path), layer);
        }
        return winner;
    }

    /// <summary>Where a file at <paramref name="relative"/> lives in the layer saves go to.</summary>
    public string TargetPath(string relative) => Path.GetFullPath(Path.Combine(Target.Root, Normal(relative)));

    /// <summary>The layer a full path is in, or null; the deepest root wins, so a mod under the game folder is not the game.</summary>
    public WorldLayer? LayerOf(string path)
    {
        string full = Path.GetFullPath(path);
        return Layers.Where(l => full.StartsWith(l.Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(l => l.Root.Length).FirstOrDefault();
    }

    /// <summary>A full path as a path relative to its layer, forward slashes; null for a path in no layer.</summary>
    public string? RelativeOf(string path)
        => LayerOf(path) is { } layer ? Normal(Path.GetRelativePath(layer.Root, Path.GetFullPath(path))) : null;

    public static string Normal(string relative) => relative.Replace('\\', '/').Trim('/');

    private static string Parent(string relative)
    {
        int slash = relative.LastIndexOf('/');
        return slash < 0 ? "" : relative[..slash];
    }

    /// <summary>
    /// CK3's order within a folder: at the first segment two paths differ in, a file sorts before
    /// a folder, and otherwise names sort asciibetically.
    /// </summary>
    public sealed class LoadOrder : IComparer<string>
    {
        public static readonly LoadOrder Instance = new();

        public int Compare(string? x, string? y)
        {
            var a = (x ?? "").Split('/');
            var b = (y ?? "").Split('/');
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                if (string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) continue;
                bool aFile = i == a.Length - 1, bFile = i == b.Length - 1;
                if (aFile != bFile) return aFile ? -1 : 1;
                return string.CompareOrdinal(a[i].ToLowerInvariant(), b[i].ToLowerInvariant());
            }
            return a.Length.CompareTo(b.Length);
        }
    }
}
