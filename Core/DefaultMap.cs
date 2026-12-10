using System.Text.RegularExpressions;

namespace Ck3MapGen.Core;

/// <summary>
/// The province kinds <c>map_data/default.map</c> declares: which ids are water (seas, lakes,
/// major rivers, impassable seas) and which are impassable land. A generated world numbers its
/// provinces baronies-then-impassable-then-water, so the id alone says which is which; the base
/// game and hand-made maps interleave them, and only this file does.
/// </summary>
public sealed class DefaultMap
{
    public HashSet<int> Water { get; } = [];
    public HashSet<int> Impassable { get; } = [];

    private static readonly Regex List = new(@"(?m)^[ \t]*([a-z_]+)[ \t]*=[ \t]*(RANGE|LIST)[ \t]*\{([^}]*)\}", RegexOptions.Compiled);

    /// <summary>The file at <paramref name="path"/>, or null when there is none.</summary>
    public static DefaultMap? Read(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        var map = new DefaultMap();
        string text = Regex.Replace(File.ReadAllText(path), "#[^\r\n]*", "");
        foreach (Match m in List.Matches(text))
        {
            var into = m.Groups[1].Value switch
            {
                "sea_zones" or "lakes" or "river_provinces" or "impassable_seas" => map.Water,
                "impassable_mountains" => map.Impassable,
                _ => null,
            };
            if (into is null) continue;
            var ids = m.Groups[3].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
            if (m.Groups[2].Value == "RANGE" && ids.Count == 2)
                for (int id = ids[0]; id <= ids[1]; id++) into.Add(id);
            else
                into.UnionWith(ids);
        }
        return map;
    }
}
