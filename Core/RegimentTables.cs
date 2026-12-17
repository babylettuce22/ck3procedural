using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ck3MapGen.GameGui;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Core;

/// <summary>
/// A men-at-arms regiment's three tables, as the editor shows and checks them: <c>terrain_bonus</c>
/// and <c>winter_bonus</c> (a row per ground or winter, each a few stat changes) and <c>counters</c>
/// (a weight per unit type). The text form is CK3's own, on one line —
/// <c>plains = { damage = 10 toughness = 4 } hills = { damage = -5 }</c>, <c>archers = 1</c> — so it
/// reads the way the file does and a typed value is a script fragment, not a format of ours.
/// </summary>
public static class RegimentTables
{
    public const string Terrain = "terrain_bonus";
    public const string Winter = "winter_bonus";
    public const string Counters = "counters";

    /// <summary>The stats a terrain or winter row may change, in the writer's order.</summary>
    public static readonly string[] Stats = ["damage", "toughness", "pursuit", "screen"];

    public static readonly string[] Winters = ["normal_winter", "harsh_winter"];

    /// <summary>Whether a table is rows of stat changes (terrain, winter) rather than weights (counters).</summary>
    public static bool IsNested(string table) => table != Counters;

    /// <summary>
    /// The keys a table's rows may have: the ground the generator paints (less sea) and every
    /// ground vanilla regiments name; the two winters; the unit types vanilla's roster uses.
    /// Empty when nothing is known, and then any key is taken.
    /// </summary>
    public static IReadOnlyList<string> RowKeys(string table)
    {
        var vocab = VanillaVocabulary.Current;
        IEnumerable<string> keys = table switch
        {
            Winter => Winters,
            Counters => vocab is null ? [] : vocab.MaaArchetypes.Keys.Concat(vocab.MaaArchetypes.Values.SelectMany(a => a.Counters.Keys)),
            _ => Enum.GetValues<TerrainClass>().Select(TerrainClassifier.Name).Where(n => n != "sea")
                .Concat(vocab?.MaaArchetypes.Values.SelectMany(a => a.TerrainPenalty.Keys) ?? []),
        };
        return [.. keys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>Script text on one line, comments out.</summary>
    public static string OneLine(string text)
        => Regex.Replace(Regex.Replace(text, "#[^\\r\\n]*", ""), "\\s+", " ").Trim();

    /// <summary>Rows of stat changes, from a terrain or winter table's text. Throws <see cref="ArgumentException"/> saying what is wrong.</summary>
    public static List<(string Key, List<(string Stat, int Value)> Changes)> ParseRows(string table, string text)
    {
        var rows = new List<(string, List<(string, int)>)>();
        var known = RowKeys(table);
        foreach (var node in Parse(text))
        {
            if (!node.IsBlock) throw new ArgumentException($"Write {node.Key} as {node.Key} = {{ damage = 5 }}.");
            CheckKey(table, node.Key, known);
            if (rows.Any(r => r.Item1 == node.Key)) throw new ArgumentException($"{node.Key} is in the table twice.");
            var changes = new List<(string, int)>();
            foreach (var stat in node.Children)
            {
                if (stat.IsBlock || !Stats.Contains(stat.Key))
                    throw new ArgumentException($"Under {node.Key}, use {string.Join(", ", Stats)}.");
                if (!int.TryParse(stat.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) || value is < -1000 or > 1000)
                    throw new ArgumentException($"{node.Key} {stat.Key} has to be a whole number between -1000 and 1000.");
                if (changes.Any(c => c.Item1 == stat.Key)) throw new ArgumentException($"{node.Key} names {stat.Key} twice.");
                if (value != 0) changes.Add((stat.Key, value));
            }
            if (changes.Count > 0) rows.Add((node.Key, changes));
        }
        return rows;
    }

    /// <summary>Unit types and weights, from a counters table's text.</summary>
    public static List<(string Key, double Weight)> ParseWeights(string text)
    {
        var rows = new List<(string, double)>();
        var known = RowKeys(Counters);
        foreach (var node in Parse(text))
        {
            if (node.IsBlock) throw new ArgumentException($"Write {node.Key} as {node.Key} = 1.");
            CheckKey(Counters, node.Key, known);
            if (!double.TryParse(node.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double weight) || weight is <= 0 or > 10
                || !Regex.IsMatch(node.Value!, "^[0-9]+(\\.[0-9]+)?$"))
                throw new ArgumentException($"{node.Key} needs a weight above 0 and at most 10, with a point for decimals.");
            if (rows.Any(r => r.Item1 == node.Key)) throw new ArgumentException($"{node.Key} is in the table twice.");
            rows.Add((node.Key, weight));
        }
        return rows;
    }

    /// <summary>
    /// A table's text checked and laid out as the block's inside, the way RetinueWriter writes it
    /// (one row a line, two tabs in); empty when the table is.
    /// </summary>
    public static string Format(string table, string text)
    {
        var b = new StringBuilder();
        if (IsNested(table))
            foreach (var (key, changes) in ParseRows(table, text))
                b.Append("\n\t\t").Append(key).Append(" = { ").Append(string.Join(" ", changes.Select(c => $"{c.Stat} = {c.Value.ToString(CultureInfo.InvariantCulture)}"))).Append(" }");
        else
            foreach (var (key, weight) in ParseWeights(text))
                b.Append("\n\t\t").Append(key).Append(" = ").Append(weight.ToString("0.##", CultureInfo.InvariantCulture));
        return b.Length == 0 ? "" : b.Append("\n\t").ToString();
    }

    /// <summary>A terrain or winter table as the generator's model holds it.</summary>
    public static Dictionary<string, Dictionary<string, int>> ToModel(string table, string text)
        => ParseRows(table, text).ToDictionary(r => r.Key, r => r.Changes.ToDictionary(c => c.Stat, c => c.Value, StringComparer.Ordinal), StringComparer.Ordinal);

    private static List<GuiNode> Parse(string text)
    {
        if (text.IndexOfAny(['"', '\\', '@', '$']) >= 0) throw new ArgumentException("Write plain keys and numbers, without quotes or script variables.");
        try { return GuiParser.Parse(text, "table").Roots; }
        catch (Exception e) when (e is not ArgumentException) { throw new ArgumentException("This is not a table: " + e.Message); }
    }

    private static void CheckKey(string table, string key, IReadOnlyList<string> known)
    {
        if (!Regex.IsMatch(key, "^[a-z0-9_]+$")) throw new ArgumentException($"{key} is not a CK3 key.");
        if (known.Count > 0 && !known.Contains(key))
            throw new ArgumentException(table switch
            {
                Winter => "A winter is normal_winter or harsh_winter.",
                Counters => $"{key} is not a unit type the game has.",
                _ => $"{key} is not a kind of ground the game has.",
            });
    }
}
