namespace Ck3MapGen.Core;

/// <summary>One thing wrong with an opened world: what it is about, and what is wrong in a sentence.</summary>
public sealed record WorldProblem(bool Serious, string Kind, string Key, string Name, string Message)
{
    public override string ToString() => $"{Kind} {(Name.Length > 0 && Name != Key ? $"{Name} [{Key}]" : Key)}: {Message}";
}

/// <summary>
/// Whether an opened world still hangs together: every reference one of its files makes to
/// another lands on something, and nothing is in a state the game refuses or quietly mangles at
/// load. The editor changes one value at a time and each is checked as it is typed, but only for
/// its own shape; this is the check across files, run before a save and on request
/// (<c>--check-world</c>).
///
/// It reads what <see cref="LoadedWorld"/> reads and nothing else, so it speaks for the start date
/// only. A serious problem is one the game will not survive cleanly; the rest are worth a look.
/// Only what is certainly wrong is reported: a check that fires on a freshly generated world is a
/// check nobody reads.
/// </summary>
public static class WorldChecks
{
    private const string Ranks = "bcdkeh";

    /// <summary>How far past its strength allowance a generated regiment may be before Check world says so.</summary>
    private const double RegimentHeadroom = 1.15;

    public static List<WorldProblem> Run(LoadedWorld world)
    {
        var problems = new List<WorldProblem>();
        void Serious(WorldEntry entry, string message) => problems.Add(new(true, entry.Kind, entry.Key, entry.Name, message));
        void Note(WorldEntry entry, string message) => problems.Add(new(false, entry.Kind, entry.Key, entry.Name, message));

        var cultures = Keys(world, "Culture");
        cultures.UnionWith(world.InheritedCultures);
        var faiths = Keys(world, "Faith");
        faiths.UnionWith(world.InheritedFaiths);
        int start = Date(world.StartDate);
        var parents = world.Titles.Values.Where(t => t.Parent is not null).Select(t => t.Parent!).ToHashSet();
        // Each holder's highest title; an unheld title counts as its own.
        var primary = world.Holders.Where(h => h.Value != "0").GroupBy(h => h.Value)
            .ToDictionary(g => g.Key, g => g.Select(h => h.Key).MaxBy(Rank)!);
        bool IsPrimary(string title) => !world.Holders.TryGetValue(title, out string? holder) || holder == "0"
                                        || primary.GetValueOrDefault(holder) is not { } top || Rank(top) == Rank(title);

        // The editor opens the generated rulers' file; the mod's other character files hold the
        // wilderness and ruins holders, heads of faith and the like, who are just as real.
        // Since the editor reads every file the game loads (LoadedWorld.Layers) these are normally
        // in Characters already; the scan stays for a character whose block the parser skipped.
        var elsewhere = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in world.Layers.Folder("history/characters"))
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                         File.ReadAllText(file.Path), @"(?m)^([A-Za-z0-9_.-]+)[ \t]*=[ \t]*\{"))
                elsewhere.Add(m.Groups[1].Value);

        // --- People: land under every ruler, and parents older than their children --------------

        // The game refuses a ruler with no county or barony ("should hold at least one landed
        // title") and starts them with the bare title: a king of nothing.
        foreach (var held in world.Holders.Where(h => h.Value != "0").GroupBy(h => h.Value))
            // Landless titles (holy orders, mercenaries, noble families, merchants) are meant to be held without land.
            if (world.Characters.TryGetValue(held.Key, out var ruler) && !held.Any(h => h.Key[0] is 'c' or 'b')
                && !held.All(h => world.IsLandless(h.Key)))
                Serious(ruler, $"holds {string.Join(", ", held.Select(h => world.Titles.GetValueOrDefault(h.Key)?.Name ?? h.Key).Take(3))} but no county, and a ruler needs land of their own");

        foreach (var child in world.Characters.Values)
            foreach (string role in new[] { "father", "mother" })
                if (world.Characters.GetValueOrDefault(child.Value(role)) is { } parent
                    && Date(parent.Value("Birth date")) is > 0 and var parentBorn && Date(child.Value("Birth date")) is > 0 and var childBorn
                    && parentBorn >= childBorn)
                    Serious(child, $"was born on {child.Value("Birth date")}, before their {role} {parent.Name} ({parent.Value("Birth date")})");

        // --- Titles: holders, lieges, capitals, and counties made of something ------------------

        foreach (var title in world.Titles.Values)
        {
            if (string.IsNullOrWhiteSpace(title.Name)) Serious(title, "has an empty name");

            if (world.Holders.TryGetValue(title.Key, out string? holder) && holder != "0")
            {
                if (!world.Characters.TryGetValue(holder, out var character))
                {
                    if (!elsewhere.Contains(holder))
                        Serious(title, $"is held by character {holder}, who is not in the character history");
                }
                else if (Date(character.Value("Death date")) is > 0 and var died && died <= start)
                    Serious(title, $"is held by {character.Name}, who died on {character.Value("Death date")}, before the start date");
                else if (Date(character.Value("Birth date")) is > 0 and var born && born > start)
                    Serious(title, $"is held by {character.Name}, who is not born until {character.Value("Birth date")}");
            }

            // CK3 takes a ruler's liege from their primary (highest) title only, and vanilla leaves
            // stale liege lines on lower ones (c_middlesex under an unheld k_england in 867). A
            // liege line anywhere else changes nothing in game, so it is not judged.
            if (world.Lieges.TryGetValue(title.Key, out string? liege) && IsPrimary(title.Key))
            {
                if (!world.Titles.ContainsKey(liege))
                    Serious(title, $"has the liege {liege}, which is not a title in this world");
                else if (Rank(liege) <= Rank(title.Key))
                    Serious(title, $"has the liege {liege}, which does not outrank it");
                else if (!world.Holders.TryGetValue(liege, out string? over) || over == "0")
                    Serious(title, $"has the liege {liege}, which nobody holds");
            }

            if (title.Field("capital") is { } field && field.Read().Trim() is { Length: > 0 } capital)
            {
                if (!world.Titles.TryGetValue(capital, out var county) || capital[0] != 'c')
                    Serious(title, $"has the capital {capital}, which is not a county in this world");
                // A title with no de jure land of its own (a head of faith's seat, a minister's
                // office, the wilderness) sits wherever it was put.
                else if (parents.Contains(title) && !Within(county, title))
                    Note(title, $"has its capital, {county.Name}, outside its own de jure land");
            }

            if (title.Key[0] == 'c' && !parents.Contains(title) && !world.IsLandless(title.Key))
                Serious(title, "is a county with no baronies");
        }

        // --- Provinces: who lives there and what stands there ----------------------------------

        foreach (var province in world.Entries.Where(e => e.Kind == "Province"))
        {
            Reference(province, "culture", cultures, "culture");
            Reference(province, "religion", faiths, "faith");
            Reference(province, "faith", faiths, "faith");
            if (province.Field("holding")?.Read().Trim() is { Length: > 0 } holding && !LoadedWorld.Holdings.Contains(holding)
                && !holding.EndsWith("_holding", StringComparison.Ordinal))
                Serious(province, $"has the holding \"{holding}\", which is not a holding type");
        }

        // A held county's capital is its first barony, and a ruler seated in an empty one has
        // nowhere to hold court: the game gives the county away or leaves it broken.
        var firstBarony = new Dictionary<WorldEntry, WorldEntry>();
        foreach (var barony in world.Titles.Values.Where(t => t.Key[0] == 'b' && t.Parent is not null))
            firstBarony.TryAdd(barony.Parent!, barony);
        foreach (var county in world.Titles.Values.Where(t => t.Key[0] == 'c' && world.Holders.GetValueOrDefault(t.Key, "0") != "0"))
        {
            if (firstBarony.TryGetValue(county, out var capital) && world.Provinces.GetValueOrDefault(capital.ProvinceId)?.Field("holding")?.Read().Trim() == "none")
                Serious(county, $"is held, but its capital barony {capital.Name} has no holding");
        }

        // --- People -----------------------------------------------------------------------------

        foreach (var character in world.Characters.Values)
        {
            if (string.IsNullOrWhiteSpace(character.Name)) Serious(character, "has an empty name");
            Reference(character, "culture", cultures, "culture");
            Reference(character, "religion", faiths, "faith");

            // A dynasty or house the mod does not define may be vanilla's, which a world settled
            // with the base game's own peoples uses; worth a look, not certainly wrong.
            if (character.Field("dynasty")?.Read().Trim() is { Length: > 0 } dynasty && !world.Dynasties.ContainsKey(dynasty))
                Note(character, $"belongs to dynasty {dynasty}, which this mod does not define");
            if (character.Field("dynasty_house")?.Read().Trim() is { Length: > 0 } house && !world.Houses.ContainsKey(house))
                Note(character, $"belongs to house {house}, which this mod does not define");

            if (Date(character.Value("Birth date")) is > 0 and var born
                && Date(character.Value("Death date")) is > 0 and var died && died < born)
                Serious(character, "dies before being born");
        }

        // --- Holy sites -------------------------------------------------------------------------

        foreach (var site in world.HolySites.Values)
        {
            string county = site.Value("county").Trim();
            if (county.Length == 0) continue;
            if (!world.Titles.ContainsKey(county) || county[0] != 'c')
                Serious(site, $"stands in {county}, which is not a county in this world");
        }

        // --- Regiments: within the generator's own limits, and a picture the game has -----------
        //
        // Notes, not problems: a regiment stronger than vanilla loads fine, it only unbalances
        // the game. The generator's own output can sit a little past the strength allowance (an
        // elite has to beat its heritage regiment, and rounding), so that line has headroom.

        var vocabulary = MapGen.VanillaVocabulary.Current;
        foreach (var regiment in world.Regiments.Values.Where(r => LoadedWorld.IsGeneratedRegiment(r.Key)))
        {
            if (string.IsNullOrWhiteSpace(regiment.Name)) Serious(regiment, "has an empty name");
            if (world.Standing(regiment) is { } standing)
            {
                foreach (string stat in standing.OverCeiling)
                    Note(regiment, $"has {stat}; the generator stops at {LoadedWorld.Percent(MapGen.Retinues.StatCeiling)} of that");
                if (standing.Ratio > standing.Allowance * RegimentHeadroom)
                    Note(regiment, $"is {LoadedWorld.Percent(standing.Ratio)} as strong as the vanilla {standing.Type} average; the generator gives a regiment like it {LoadedWorld.Percent(standing.Allowance)}");
            }
            if (vocabulary is not null)
            {
                string picture = regiment.Value("Illustration").Trim();
                if (picture.Length > 0 && !vocabulary.MaaIllustrations.Values.Any(v => v.Contains(picture)))
                    Serious(regiment, $"has the picture {picture}, which no vanilla regiment uses; its unit card would show empty");
                string icon = regiment.Value("Icon").Trim();
                if (icon.Length > 0 && vocabulary.MaaIcons.Count > 0 && !vocabulary.MaaIcons.Contains(icon))
                    Serious(regiment, $"has the icon {icon}, which the game lacks in one of its icon folders; its unit card would show empty");
            }
        }

        return problems;

        void Reference(WorldEntry entry, string field, HashSet<string> known, string what)
        {
            if (entry.Field(field)?.Read().Trim() is { Length: > 0 } value && !known.Contains(value))
                Serious(entry, $"has the {what} {value}, which neither this mod nor the game defines here");
        }
    }

    /// <summary>
    /// The problems in <paramref name="now"/> that were not already there in <paramref name="before"/>:
    /// what a session of edits introduced, as opposed to what the world came with.
    /// </summary>
    public static List<WorldProblem> New(IEnumerable<WorldProblem> before, IEnumerable<WorldProblem> now)
    {
        var had = before.Select(p => p.ToString()).ToHashSet(StringComparer.Ordinal);
        return [.. now.Where(p => !had.Contains(p.ToString()))];
    }

    private static HashSet<string> Keys(LoadedWorld world, string kind)
        => world.Entries.Where(e => e.Kind == kind).Select(e => e.Key).ToHashSet(StringComparer.Ordinal);

    private static int Rank(string title) => Ranks.IndexOf(title[0]);

    private static bool Within(WorldEntry county, WorldEntry title)
    {
        for (var up = county.Parent; up is not null; up = up.Parent)
            if (ReferenceEquals(up, title)) return true;
        return false;
    }

    /// <summary>A history date as a comparable number, or 0 when it is not one.</summary>
    private static int Date(string date)
    {
        var parts = date.Trim().Split('.');
        return parts.Length == 3 && int.TryParse(parts[0], out int y) && int.TryParse(parts[1], out int m)
               && int.TryParse(parts[2], out int d) && y > 0 && y < 200000 ? y * 10000 + m * 100 + d : 0;
    }
}
