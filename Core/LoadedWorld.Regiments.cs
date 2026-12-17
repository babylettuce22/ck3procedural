using System.Globalization;
using System.Text.RegularExpressions;
using Ck3MapGen.GameGui;
using Ck3MapGen.Io;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Core;

/// <summary>
/// Men-at-arms in an opened mod: the generated roster (MapGen/Titles/Retinues.cs, written by
/// RetinueWriter) and, in a world opened over the game, vanilla's, which is shown read-only.
///
/// What can be edited is what the writer puts in plain leaves: the name and flavour line, the four
/// stats, siege value and stack, the four costs and the unit-card picture. The key never changes,
/// because a save names its regiments by key. Terrain, winter and counters are shown, not edited.
///
/// Every number the generator writes is held to a budget taken from vanilla (see
/// <see cref="Retinues.Power"/>). The editor does not hold an edit to it: it says how far a
/// regiment is from the vanilla average of its type, and Check world warns past the generator's
/// own limits.
/// </summary>
public sealed partial class LoadedWorld
{
    public const string RegimentFolder = "common/men_at_arms_types";

    public Dictionary<string, WorldEntry> Regiments { get; } = [];

    /// <summary>Generated innovation key → the cultures its <c>potential</c> names, and the regiments it unlocks.</summary>
    private readonly Dictionary<string, (List<string> Cultures, List<string> Regiments)> _maaInnovations = new(StringComparer.Ordinal);

    /// <summary>Regiment key → what lets a culture recruit it: a heritage pillar, or an innovation.</summary>
    private readonly Dictionary<string, (string? Heritage, string? Innovation)> _regimentGates = new(StringComparer.Ordinal);

    private void ReadRegiments()
    {
        // A file a structural change created (the first regiment of a world that had none) is
        // only in the pending text, not yet on disk where Layers looks.
        var made = PendingOnly(RegimentFolder);
        if (Layers.Folder(RegimentFolder).Count == 0 && made.Count == 0) return;
        if (Layers.Folder(RegimentFolder).Count > 0) ReadEntries(RegimentFolder, "Regiment");
        foreach (string relative in made)
        {
            var file = Read(relative);
            foreach (var node in file.Script!.Roots.Where(n => n.IsBlock)) AddEntry(file, node, "Regiment");
        }

        // An elite regiment has no can_recruit (CK3 will not take both gates); it is the
        // innovation's unlock_maa that brings it, and the generator's innovation names the
        // cultures it is for in its potential block. Read as this world has them, unsaved
        // changes included.
        const string innovationFolder = "common/culture/innovations";
        foreach (string relative in Layers.Folder(innovationFolder).Select(f => f.Relative).Concat(PendingOnly(innovationFolder)))
        {
            GuiDocument script;
            try { script = GuiParser.Parse(_pending?.GetValueOrDefault(Layers.TargetPath(relative)) ?? Text(relative) ?? "", relative); }
            catch (Exception) { continue; }
            foreach (var node in script.Roots.Where(n => n.IsBlock))
            {
                var unlocks = node.ChildrenNamed("unlock_maa").Where(n => n.Value is not null).Select(n => Unquote(n.Value!)).ToList();
                if (unlocks.Count == 0) continue;
                var cultures = new List<string>();
                foreach (var potential in node.ChildrenNamed("potential"))
                    Collect(potential, cultures);
                _maaInnovations[node.Key] = (cultures, unlocks);
                // A pillar gate read from the regiment itself wins: that is what CK3 checks.
                foreach (string regiment in unlocks)
                    if (!_regimentGates.TryGetValue(regiment, out var gate) || gate.Heritage is null)
                        _regimentGates[regiment] = (null, node.Key);
            }
        }

        static void Collect(GuiNode node, List<string> into)
        {
            foreach (var child in node.Children)
            {
                if (child.IsBlock) Collect(child, into);
                // The generator names the culture twice (itself, and as a parent of a later split).
                else if (child.Value is { } v && Regex.Match(v, "^culture:([A-Za-z0-9_]+)$") is { Success: true } m
                         && !into.Contains(m.Groups[1].Value))
                    into.Add(m.Groups[1].Value);
            }
        }
    }

    /// <summary>Script files of <paramref name="folder"/> that only this world's unsaved text has, relative to the mod.</summary>
    private List<string> PendingOnly(string folder)
    {
        string root = Layers.TargetPath(folder);
        var onDisk = Layers.Folder(folder).Select(f => Layers.TargetPath(f.Relative)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. (_pending?.Keys ?? []).Where(p => p.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                && p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && !onDisk.Contains(p))
            .Select(p => Path.GetRelativePath(DirectoryPath, p).Replace('\\', '/'))];
    }

    private void AddRegiment(WorldEntry entry, EditableWorldFile file, GuiNode node)
    {
        string type = node.Field("type") is { } t ? Unquote(t) : "";
        if (node.ChildrenNamed("can_recruit").FirstOrDefault()?.Children.SelectMany(c => c.Children.Prepend(c))
                .FirstOrDefault(n => n.Key == "has_cultural_pillar" && n.Value is not null) is { } pillar)
            _regimentGates[node.Key] = (Unquote(pillar.Value!), null);

        // An elite's innovation is named and described after its regiment (Retinues.Build), so
        // the culture window would go on saying the old name if they did not follow.
        AddText(entry, node.Key, "Name", "innovation_" + node.Key,
            "The regiment's name. An elite's innovation has the same name and follows it.");
        AddText(entry, node.Key + "_flavor", "Flavour", "innovation_" + node.Key + "_desc",
            "The line under the regiment's name in the recruitment window. An elite's innovation has the same line and follows it.");

        // The grid orders sections alphabetically, so these are named to come out in this order.
        const string identity = "Identity", stats = "In battle", costs = "Price", recruiting = "Recruiting";

        // The writer gives a regiment one or the other, never both: the game drops the icon and
        // logs an error when both are there.
        if (node.ChildrenNamed("illustration").FirstOrDefault(n => n.IsBlock)?.ChildrenNamed("reference").FirstOrDefault(n => n.Value is not null) is { } reference)
            AddLeaf(entry, file, reference, "Illustration", identity, value => LookProblem(value, Illustrations(type)),
                "The unit-card picture, by vanilla reference. Only pictures vanilla regiments of this type use are offered.",
                () => Illustrations(type).Select(k => (k, k)).ToList());
        else if (node.ChildrenNamed("icon").FirstOrDefault(n => !n.IsBlock && n.Value is not null) is { } icon)
            AddLeaf(entry, file, icon, "Icon", identity, value => LookProblem(value, VanillaVocabulary.Current?.MaaIcons),
                "The regiment's icon. Only names the game has as an icon and both unit-card sizes are offered, so the card never shows empty.",
                () => (VanillaVocabulary.Current?.MaaIcons ?? []).Select(k => (k, k)).ToList());

        entry.Fields.Add(new WorldField { Name = "Type", Category = stats, Read = () => type,
            Description = "The CK3 unit type it fights as. Changing it would mean new stats, terrain and counters, so it is fixed here." });
        entry.Fields.Add(new WorldField { Name = "Strength", Category = stats, Read = () => StrengthText(entry),
            Description = "Damage + 1.2 x toughness + 0.35 x (pursuit + screen), against the vanilla average of the type — the generator's own measure. "
                + $"It gives a heritage regiment 100% and an elite {Percent(Retinues.EliteBudget)}, and keeps each stat within {Percent(Retinues.StatCeiling)} of the strongest vanilla regiment of its type." });
        Leaf("damage", "Damage", stats, Range(0, 2000), "Damage per regiment in battle.");
        Leaf("toughness", "Toughness", stats, Range(0, 2000), "How much damage a regiment absorbs.");
        Leaf("pursuit", "Pursuit", stats, Range(0, 2000), "Casualties dealt to a fleeing army.");
        Leaf("screen", "Screen", stats, Range(0, 2000), "Casualties prevented when this army is the one fleeing.");
        Leaf("siege_value", "Siege value", stats, Decimal(0, 10), "Siege progress a regiment adds. Siege weapons carry most of it.");
        Leaf("stack", "Stack", stats, Range(1, 1000), "Soldiers per regiment. Vanilla uses 100 for most and 50 for cavalry and elephants; another number can be typed.",
            () => [("100", "Foot"), ("50", "Horse and elephants")]);
        // Where a missing table goes in, in the writer's order: terrain after the stats, winter
        // before the costs, counters last. Each at its own point, because two inserts at one
        // point would be one edit; a table with no point of its own cannot be added here.
        var used = new HashSet<int>();
        int? Point(int? at) => at is { } p && used.Add(p) ? p : null;
        int? AfterStats = node.Children.LastOrDefault(n => n.Key is "damage" or "toughness" or "pursuit" or "screen" or "siege_value") is { } last ? file.NodeRange(last) is var r ? r.Start + r.Length : null : null;
        int? BeforeCosts = node.ChildrenNamed("buy_cost").FirstOrDefault() is { } buy ? file.CutRange(buy).Start : null;
        AddTable(entry, file, node, RegimentTables.Terrain, "Terrain", stats,
            "Stat changes on each kind of ground, e.g. plains = { damage = 10 }. Use … to edit it as a table.", Point(AfterStats));
        AddTable(entry, file, node, RegimentTables.Winter, "Winter", stats,
            "Stat changes in a normal and a harsh winter. Use … to edit it as a table.", Point(BeforeCosts));
        AddTable(entry, file, node, RegimentTables.Counters, "Counters", stats,
            "The unit types this one counters, and how strongly (vanilla uses 0.5 to 2). Use … to edit it as a table.", Point(file.AppendPoint(node)));

        Gold("buy_cost", "Buy cost", Range(0, 10000), "Gold to raise one regiment.");
        Gold("low_maintenance_cost", "Upkeep at peace", Decimal(0, 1000), "Gold per month per regiment while not raised.");
        Gold("high_maintenance_cost", "Upkeep raised", Decimal(0, 1000), "Gold per month per regiment while raised.");
        Leaf("provision_cost", "Provision cost", costs, Range(0, 1000), "Provisions a regiment uses (CK3 1.18+).");

        entry.Fields.Add(new WorldField { Name = "Recruited by", Category = recruiting, Read = () => RecruitedBy(node.Key),
            Description = "A heritage regiment is open to every culture of its heritage; an elite to the culture whose innovation unlocks it. Use Culture… to go there." });

        void Leaf(string key, string name, string category, Func<string, string?> validate, string description,
            Func<IReadOnlyList<(string Key, string Label)>>? options = null)
        {
            if (node.ChildrenNamed(key).FirstOrDefault(n => !n.IsBlock && n.Value is not null) is { } leaf)
                AddLeaf(entry, file, leaf, name, category, validate, description, options);
        }

        void Gold(string key, string name, Func<string, string?> validate, string description)
        {
            if (node.ChildrenNamed(key).FirstOrDefault(n => n.IsBlock)?.ChildrenNamed("gold").FirstOrDefault(n => !n.IsBlock && n.Value is not null) is { } leaf)
                AddLeaf(entry, file, leaf, name, costs, validate, description);
        }
    }

    /// <summary>
    /// One of a regiment's three tables, read and written whole. The value is the block's inside
    /// on one line, in CK3's own syntax (<see cref="RegimentTables"/>); the inspector's table
    /// editor builds it from rows. A regiment without the block gets one added after its last
    /// line, and emptying a table takes the block out.
    /// </summary>
    private static void AddTable(WorldEntry entry, EditableWorldFile file, GuiNode regiment, string key, string label, string category, string description, int? insertAt)
    {
        var block = regiment.ChildrenNamed(key).FirstOrDefault(n => n.IsBlock);
        if (block is null && insertAt is null)
        {
            entry.Fields.Add(new WorldField { Name = label, Category = category, Read = () => "", Table = key,
                Description = "This regiment has no such table, and nowhere this editor can add one." });
            return;
        }
        var range = block is not null ? file.NodeRange(block) : (insertAt!.Value, 0);
        string lead = block is not null ? "" : "\n\n\t";
        string Read()
        {
            string text = file.Read(range);
            int open = text.IndexOf('{'), close = text.LastIndexOf('}');
            return open < 0 || close < open ? "" : RegimentTables.OneLine(text[(open + 1)..close]);
        }
        entry.Fields.Add(new WorldField
        {
            Name = label, Category = category, Description = description, Table = key, Read = Read,
            Write = value =>
            {
                string body = RegimentTables.Format(key, value);
                if (RegimentTables.OneLine(body) == Read()) return;
                file.Set(range, body.Trim().Length == 0 ? "" : $"{lead}{key} = {{{body}}}");
            },
            Reset = () => file.RevertRange(range),
        });
    }

    /// <summary>A decimal in a closed range, written the way vanilla writes them (0.4, not 0,4).</summary>
    private static Func<string, string?> Decimal(double min, double max)
        => value => double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d >= min && d <= max
            && Regex.IsMatch(value.Trim(), "^[0-9]+(\\.[0-9]+)?$")
            ? null : $"Use a number between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}, with a point for decimals.";

    private static string? LookProblem(string value, IReadOnlyCollection<string>? known)
    {
        if (!Regex.IsMatch(value.Trim(), "^[A-Za-z0-9_]+$")) return "Use a picture name from the list.";
        return known is { Count: > 0 } && !known.Contains(value.Trim()) ? "The game has no picture by that name for a regiment; choose one from the list." : null;
    }

    private static IReadOnlyCollection<string> Illustrations(string type)
    {
        var all = VanillaVocabulary.Current?.MaaIllustrations;
        if (all is null) return [];
        return all.TryGetValue(type, out var own) && own.Count > 0
            ? own.Distinct().Order(StringComparer.Ordinal).ToList()
            : all.Values.SelectMany(v => v).Distinct().Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// A regiment's name or flavour line, shown without the <c>#F … #!</c> flavour wrapper, which
    /// goes back on when it is edited. <paramref name="mirror"/> is a loc line that follows it
    /// while it still says what this one said.
    /// </summary>
    private void AddText(WorldEntry entry, string key, string label, string mirror, string description)
    {
        if (!_loc.TryGetValue(key, out var loc)) return;
        string Raw() => loc.File.Read(loc.Range);
        bool mirrored = _loc.TryGetValue(mirror, out var twin) && !twin.File.ReadOnly && twin.File.Read(twin.Range) == Raw();
        entry.Fields.Add(new WorldField
        {
            Name = label, Category = "Identity", Read = () => StripFlavour(Raw()),
            Write = value =>
            {
                if (value == StripFlavour(Raw())) return;
                ValidateName(value);
                if (loc.File.ReadOnly) throw new ArgumentException("This text is in a file the mod inherits.");
                string was = Raw();
                string text = was.StartsWith("#F ", StringComparison.Ordinal) ? "#F " + value.Trim() + "#!" : value.Trim();
                loc.File.Set(loc.Range, text);
                if (mirrored && twin.File.Read(twin.Range) == was) twin.File.Set(twin.Range, text);
            },
            Reset = () =>
            {
                loc.File.RevertRange(loc.Range);
                if (mirrored) twin.File.RevertRange(twin.Range);
            },
            Description = description,
        });
    }

    /// <summary>Flavour text without the <c>#F … #!</c> markup round it.</summary>
    public static string StripFlavour(string text)
        => text.StartsWith("#F ", StringComparison.Ordinal) && text.EndsWith("#!", StringComparison.Ordinal) ? text[3..^2] : text;

    /// <summary>Whether this regiment is one of this tool's (gen_maa_*), rather than vanilla's or another mod's.</summary>
    public static bool IsGeneratedRegiment(string key) => key.StartsWith("gen_maa_", StringComparison.Ordinal);

    /// <summary>The key prefix of a regiment made in the editor (<see cref="WorldSurgery.DuplicateRegiment"/>).</summary>
    public const string MadeRegimentPrefix = "gen_maa_" + WorldSurgery.Made + "_";

    /// <summary>Whether a regiment was made in the editor rather than by the generator: editable, but not carried through a regenerate.</summary>
    public static bool IsMadeRegiment(string key) => key.StartsWith(MadeRegimentPrefix, StringComparison.Ordinal);

    /// <summary>An elite regiment is unlocked by an innovation; a heritage one by its pillar.</summary>
    public bool IsEliteRegiment(string key) => _regimentGates.TryGetValue(key, out var gate) && gate.Innovation is not null;

    /// <summary>The cultures of this world that can recruit the regiment from the start, by key.</summary>
    public IReadOnlyList<string> RegimentCultures(string key)
    {
        if (!_regimentGates.TryGetValue(key, out var gate)) return [];
        if (gate.Heritage is { } heritage)
            return [.. Entries.Where(e => e.Kind == "Culture" && e.Value("heritage") == heritage).Select(e => e.Key)];
        return gate.Innovation is { } innovation && _maaInnovations.TryGetValue(innovation, out var found) ? found.Cultures : [];
    }

    /// <summary>The regiments a culture can recruit: its elite first, then its heritage's.</summary>
    public IReadOnlyList<WorldEntry> RegimentsOf(string culture)
        => [.. Regiments.Values.Where(r => RegimentCultures(r.Key).Contains(culture))
            .OrderBy(r => IsEliteRegiment(r.Key) ? 0 : 1).ThenBy(r => r.Key, StringComparer.Ordinal)];

    private string RecruitedBy(string key)
    {
        if (!_regimentGates.TryGetValue(key, out var gate)) return "Any culture (no cultural gate)";
        var cultures = RegimentCultures(key).Select(c => Entries.FirstOrDefault(e => e.Kind == "Culture" && e.Key == c)?.Name ?? c).ToList();
        string who = cultures.Count == 0 ? "no culture of this world" : string.Join(", ", cultures);
        return gate.Heritage is { } heritage
            ? $"Heritage regiment ({(LocText(heritage + "_name") ?? LocText(heritage) ?? heritage)}): {who}"
            : $"Elite, unlocked by {Localized(gate.Innovation!)}: {who}";
    }

    /// <summary>How a regiment sits against vanilla, for the Strength line and for Check world.</summary>
    public sealed record RegimentStanding(string Type, double Ratio, double Allowance, IReadOnlyList<string> OverCeiling);

    /// <summary>Null when the regiment's type has no vanilla average (the game folder was not read, or the type is a mod's).</summary>
    public RegimentStanding? Standing(WorldEntry regiment)
    {
        string type = regiment.Value("Type");
        if (VanillaVocabulary.Current?.MaaArchetypes.GetValueOrDefault(type) is not { Power: > 0 } archetype) return null;
        double Stat(string name) => double.TryParse(regiment.Value(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;
        double power = Retinues.Power(Stat("Damage"), Stat("Toughness"), Stat("Pursuit"), Stat("Screen"));
        var over = new List<string>();
        foreach (var (name, max) in new[] { ("Damage", archetype.MaxDamage), ("Toughness", archetype.MaxToughness), ("Pursuit", archetype.MaxPursuit), ("Screen", archetype.MaxScreen) })
            if (max > 0 && Stat(name) > Math.Max(1, max * Retinues.StatCeiling) + 0.5) over.Add($"{name.ToLowerInvariant()} {Stat(name):0} (vanilla's strongest {type}: {max})");
        return new RegimentStanding(type, power / archetype.Power, IsEliteRegiment(regiment.Key) ? Retinues.EliteBudget : 1.0, over);
    }

    private string StrengthText(WorldEntry regiment)
    {
        if (Standing(regiment) is not { } s) return "No vanilla average known for this type";
        string allowance = IsGeneratedRegiment(regiment.Key) ? $" (the generator gives {Percent(s.Allowance)})" : "";
        return $"{Percent(s.Ratio)} of the vanilla average{allowance}";
    }

    /// <summary>A share as a whole percentage, "119%": invariant-culture P0 writes "119 %".</summary>
    public static string Percent(double share) => (share * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
}
