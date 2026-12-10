namespace Ck3MapGen.Core;

/// <summary>
/// What a campaign saved on a world holds on to in that world's files: the part of a mod that
/// cannot change under a save without the save going wrong. Read off the mod's <c>common</c>
/// folder, and compared before and after anything that rewrites a world (an update, a
/// regenerate, an editor save), so a change that would break campaigns in progress is stopped or
/// at least named.
///
/// The rules are measured, not assumed: one campaign loaded against the same world with one thing
/// changed at a time, in CK3 1.21.1.
///
/// <list type="bullet">
/// <item>Cultures are matched to a save by their place in the culture database, not by key. One
/// added ahead of the others, or one removed, moves every later culture's people and every
/// <c>culture:key</c> in script one place along, with no error. Appending is safe.</item>
/// <item>Titles and counties are matched by key. A key that is gone takes that title's saved
/// state with it; a barony on another province moves that province to another county.</item>
/// <item>A struggle that is under way in a save and gone from the mod crashes the game on the
/// first day.</item>
/// <item>Anything else that is removed (a trait, building, modifier, law, …) is dropped from the
/// campaign with an error line, and the game plays on.</item>
/// </list>
///
/// What a save ignores is not here at all: history files, which only a new game reads, and
/// localisation, which a save picks up as it is.
/// </summary>
public sealed record SaveSurface(
    IReadOnlyList<string> Cultures,
    IReadOnlyDictionary<string, int> Titles,
    IReadOnlySet<string> Struggles,
    IReadOnlyDictionary<string, IReadOnlySet<string>> Others)
{
    /// <summary>The province a title sits on, for a barony; this for every other title.</summary>
    public const int NoProvince = -1;

    private const string CultureFolder = "culture/cultures";
    private const string TitleFolder = "landed_titles";
    private const string StruggleFolder = "struggle/struggles";

    /// <summary>
    /// Folders of <c>common</c> whose contents a save does not name: script that is looked up
    /// when it runs, and data only the start of a game or the interface reads.
    /// </summary>
    private static readonly string[] NotHeld =
    [
        "on_action", "scripted_effects", "scripted_triggers", "script_values", "scripted_guis", "scripted_rules",
        "scripted_lists", "scripted_modifiers", "scripted_character_templates", "defines", "customizable_localization",
        "game_concepts", "coat_of_arms", "bookmarks", "bookmark_portraits", "dna_data", "genes", "flavorization",
        "modifier_definition_formats", "named_colors", "province_terrain", "connection_arrows", "decision_group_types",
        "effect_localization", "trigger_localization", "messages", "message_filter_types", "important_actions",
        "suggestions", "tutorial_lessons", "tutorial_lesson_chains", "achievements", "playable_difficulty_infos",
        "event_backgrounds", "event_themes", "event_transitions", "event_2d_effects", "portrait_types", "ai_war_stances",
    ];

    /// <summary>The surface of the mod in <paramref name="modDir"/> as it is on disk.</summary>
    public static SaveSurface Read(string modDir) => Read(modDir, null);

    /// <summary>
    /// The surface the mod would have with some of its files replaced or added:
    /// <paramref name="replaced"/> maps a path relative to the mod folder to the text that file
    /// would hold. Nothing is written.
    /// </summary>
    public static SaveSurface Read(string modDir, IReadOnlyDictionary<string, string>? replaced)
    {
        string common = Path.Combine(modDir, "common");
        var texts = new SortedDictionary<string, Func<string>>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(common))
            foreach (string file in Directory.EnumerateFiles(common, "*.txt", SearchOption.AllDirectories))
                texts[Path.GetRelativePath(common, file).Replace('\\', '/')] = () => File.ReadAllText(file);
        foreach (var (relative, text) in replaced ?? new Dictionary<string, string>())
        {
            string path = relative.Replace('\\', '/');
            if (path.StartsWith("common/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                texts[path["common/".Length..]] = () => text;
        }

        var cultures = new List<string>();
        var titles = new Dictionary<string, int>(StringComparer.Ordinal);
        var struggles = new HashSet<string>(StringComparer.Ordinal);
        var others = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        // The game loads a database's files in name order, and a file's entries top to bottom.
        foreach (var (path, read) in texts.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
        {
            int slash = path.LastIndexOf('/');
            if (slash < 0) continue;
            string folder = path[..slash];
            if (NotHeld.Any(skip => folder.Equals(skip, StringComparison.OrdinalIgnoreCase)
                                    || folder.StartsWith(skip + "/", StringComparison.OrdinalIgnoreCase))) continue;

            string text = read();
            if (folder.Equals(TitleFolder, StringComparison.OrdinalIgnoreCase)) ReadTitles(text, titles);
            else if (folder.Equals(CultureFolder, StringComparison.OrdinalIgnoreCase))
                cultures.AddRange(TopLevelKeys(text).Select(key => Path.GetFileName(path) + "|" + key));
            else if (folder.Equals(StruggleFolder, StringComparison.OrdinalIgnoreCase)) struggles.UnionWith(TopLevelKeys(text));
            else
            {
                if (!others.TryGetValue(folder, out var keys)) others[folder] = keys = new(StringComparer.Ordinal);
                keys.UnionWith(TopLevelKeys(text));
            }
        }

        return new SaveSurface(cultures, titles, struggles,
            others.ToDictionary(o => o.Key, o => (IReadOnlySet<string>)o.Value, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>What becomes of a campaign saved on this world if the world turns into <paramref name="after"/>.</summary>
    public SaveVerdict Against(SaveSurface after)
    {
        var breaking = new List<string>();
        var losses = new List<string>();

        // Cultures: what was there must still be there, in the same files and the same order,
        // ahead of anything new.
        int kept = 0;
        while (kept < Cultures.Count && kept < after.Cultures.Count && Cultures[kept] == after.Cultures[kept]) kept++;
        if (kept < Cultures.Count)
        {
            string was = Key(Cultures[kept]);
            string now = kept < after.Cultures.Count ? Key(after.Cultures[kept]) : "nothing";
            var afterKeys = after.Cultures.Select(Key).ToHashSet(StringComparer.Ordinal);
            int gone = Cultures.Count(c => !afterKeys.Contains(Key(c)));
            string what = gone > 0
                ? $"{Count(gone, "culture")} removed"
                : afterKeys.Count > Cultures.Count ? "a culture was added ahead of existing ones" : "the cultures are in a different order or file";
            breaking.Add($"Cultures no longer line up ({what}): from place {kept + 1} on, where the save expects {was} it would find {now}. "
                         + $"Every culture from there on ({Cultures.Count - kept} of {Cultures.Count}) would swap its people and counties with another.");
        }

        var goneTitles = Titles.Keys.Where(t => !after.Titles.ContainsKey(t)).ToList();
        if (goneTitles.Count > 0)
            breaking.Add($"{Count(goneTitles.Count, "title")} would be gone, and with each its holder's claim to it and its saved state: {Some(goneTitles)}.");

        var moved = Titles.Where(t => t.Value != NoProvince && after.Titles.TryGetValue(t.Key, out int now) && now != t.Value)
            .Select(t => t.Key).ToList();
        if (moved.Count > 0)
            breaking.Add($"{Count(moved.Count, "barony", "baronies")} would sit on a different province, which moves land between counties: {Some(moved)}.");

        var goneStruggles = Struggles.Where(s => !after.Struggles.Contains(s)).ToList();
        if (goneStruggles.Count > 0)
            breaking.Add($"{Count(goneStruggles.Count, "struggle")} would be gone; a campaign in which one is under way crashes on its first day: {Some(goneStruggles)}.");

        foreach (var (folder, keys) in Others.OrderBy(o => o.Key, StringComparer.OrdinalIgnoreCase))
        {
            var now = after.Others.GetValueOrDefault(folder);
            var gone = keys.Where(k => now is null || !now.Contains(k)).ToList();
            if (gone.Count > 0) losses.Add($"{folder}: {Some(gone)}");
        }

        return new SaveVerdict(breaking, losses);
    }

    private static string Key(string culture) => culture[(culture.IndexOf('|') + 1)..];

    private static string Count(int n, string one, string? many = null) => n == 1 ? $"1 {one}" : $"{n:N0} {many ?? one + "s"}";

    private static string Some(List<string> keys)
    {
        const int shown = 6;
        keys.Sort(StringComparer.Ordinal);
        return string.Join(", ", keys.Take(shown)) + (keys.Count > shown ? $" and {keys.Count - shown:N0} more" : "");
    }

    /// <summary>Every <c>key = {</c> outside all braces, in file order.</summary>
    internal static List<string> TopLevelKeys(string text)
    {
        var keys = new List<string>();
        foreach (var (key, depth, _) in Blocks(text))
            if (depth == 0) keys.Add(key);
        return keys;
    }

    /// <summary>Every title at any depth, with the province a barony names.</summary>
    private static void ReadTitles(string text, Dictionary<string, int> titles)
    {
        foreach (var (key, _, body) in Blocks(text))
        {
            if (key.Length < 3 || key[1] != '_' || "ehkdcb".IndexOf(key[0]) < 0) continue;
            int province = NoProvince;
            if (key[0] == 'b')
            {
                var match = System.Text.RegularExpressions.Regex.Match(text[body.Start..body.End], @"\bprovince\s*=\s*(\d+)");
                if (match.Success) province = int.Parse(match.Groups[1].Value);
            }
            titles[key] = province;
        }
    }

    /// <summary>
    /// Each <c>key = { … }</c> in script, with how many braces enclose it and where its body lies.
    /// Comments and quoted strings are stepped over; a brace that never closes ends at the text's end.
    /// </summary>
    private static IEnumerable<(string Key, int Depth, (int Start, int End) Body)> Blocks(string text)
    {
        var open = new Stack<(string? Key, int Start)>();
        var found = new List<(string Key, int Depth, (int Start, int End) Body)>();
        string? word = null, pending = null;
        int i = 0, n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (c == '#') { while (i < n && text[i] != '\n') i++; continue; }
            if (c == '"')
            {
                i++;
                while (i < n && text[i] != '"') i++;
                i++; word = null; pending = null;
                continue;
            }
            if (c == '{')
            {
                open.Push((pending, i + 1));
                word = null; pending = null; i++;
                continue;
            }
            if (c == '}')
            {
                if (open.Count > 0)
                {
                    var (key, start) = open.Pop();
                    if (key is not null) found.Add((key, open.Count, (start, i)));
                }
                word = null; pending = null; i++;
                continue;
            }
            if (c == '=') { pending = word; word = null; i++; continue; }
            if (char.IsWhiteSpace(c) || c == '﻿') { i++; continue; }
            if (c is '<' or '>' or '!' or '?') { word = null; pending = null; i++; continue; }

            int from = i;
            while (i < n && !char.IsWhiteSpace(text[i]) && "={}#\"<>!?".IndexOf(text[i]) < 0) i++;
            word = text[from..i];
            pending = null;
        }
        while (open.Count > 0)
        {
            var (key, start) = open.Pop();
            if (key is not null) found.Add((key, open.Count, (start, n)));
        }
        // Closing order is inside out; file order is what the database order rests on.
        found.Sort((a, b) => a.Body.Start.CompareTo(b.Body.Start));
        return found;
    }
}

/// <summary>
/// What a change to a world does to campaigns saved on it. <see cref="Breaking"/> is what makes
/// a save load wrongly or crash; <see cref="Losses"/> is what a save would merely lose, by
/// <c>common</c> folder, with the game playing on.
/// </summary>
public sealed record SaveVerdict(IReadOnlyList<string> Breaking, IReadOnlyList<string> Losses)
{
    public bool Safe => Breaking.Count == 0;

    /// <summary>The first words of every line <see cref="Lines"/> gives, so a caller reading output can find them.</summary>
    public const string Prefix = "Save check";

    /// <summary>The verdict as lines for a log or a console, each starting with <see cref="Prefix"/>.</summary>
    public IEnumerable<string> Lines()
    {
        if (Safe && Losses.Count == 0)
        {
            yield return $"{Prefix}: campaigns saved on this world still fit it.";
            yield break;
        }
        yield return Safe
            ? $"{Prefix}: campaigns saved on this world still load. Some things they use are gone and will be dropped from them:"
            : $"{Prefix}: NOT SAFE for campaigns saved on this world.";
        foreach (string line in Breaking) yield return $"{Prefix}, breaks saves: {line}";
        foreach (string line in Losses) yield return $"{Prefix}, dropped from saves: {line}";
    }
}

/// <summary>Thrown, with nothing written, when a change would break campaigns saved on a world and was not forced.</summary>
public sealed class SaveBreakingException(SaveVerdict verdict)
    : InvalidOperationException("Nothing was changed, because campaigns saved on this world would no longer load correctly:\n\n"
                                + string.Join("\n", verdict.Breaking.Select(b => "• " + b)))
{
    public SaveVerdict Verdict { get; } = verdict;
}
