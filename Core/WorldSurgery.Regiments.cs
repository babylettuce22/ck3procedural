using System.Text;
using System.Text.RegularExpressions;
using Ck3MapGen.GameGui;

namespace Ck3MapGen.Core;

/// <summary>
/// Men-at-arms made and removed in an opened world. A new regiment is a copy of one the world
/// already has (its stats, tables, costs and picture), under a new name, recruited either by
/// every culture of a heritage or by one culture. The second is the generator's elite: CK3 will
/// not take a pillar gate and an innovation together, so it is an innovation of its own, known by
/// that culture from its earliest history date. Like every structural edit, neither survives a
/// regenerate.
/// </summary>
public sealed partial class WorldSurgery
{
    public const string RegimentsFile = "common/men_at_arms_types/00_generated_maa_types.txt";
    public const string InnovationsFile = "common/culture/innovations/00_generated_innovations.txt";

    /// <summary>Keys made earlier in this change, which the world does not know of yet.</summary>
    private readonly HashSet<string> _madeRegiments = new(StringComparer.Ordinal);

    /// <summary>A heritage's recruiting choice for <see cref="DuplicateRegiment"/>: <c>heritage:&lt;pillar&gt;</c>.</summary>
    public static string ByHeritage(string pillar) => "heritage:" + pillar;

    /// <summary>One culture's recruiting choice for <see cref="DuplicateRegiment"/>: <c>culture:&lt;key&gt;</c>.</summary>
    public static string ByCulture(string culture) => "culture:" + culture;

    /// <summary>
    /// A new regiment copied from <paramref name="source"/>, which may be the game's own. Its
    /// recruiting gate is replaced by <paramref name="recruitedBy"/> (<see cref="ByHeritage"/> or
    /// <see cref="ByCulture"/>); a copy of a one-off reward unit loses its limit and is raised like
    /// any other. Returns its key.
    /// </summary>
    public string DuplicateRegiment(string source, string name, string recruitedBy)
    {
        name = Clean(name);
        Entry("Regiment", source);
        var from = Peek(FileOf("Regiment", source, RegimentsFile));
        var node = from.Root(source) ?? throw new ArgumentException($"{source} is not in {from.Relative}.");
        string key = Fresh(LoadedWorld.MadeRegimentPrefix, k => world.Regiments.ContainsKey(k) || world.LocKeys.Contains(k) || _madeRegiments.Contains(k));
        _madeRegiments.Add(key);

        string? pillar = null, culture = null;
        if (recruitedBy.StartsWith("heritage:", StringComparison.Ordinal))
        {
            pillar = recruitedBy["heritage:".Length..];
            if (!world.Entries.Any(e => e.Kind == "Culture" && e.Value("heritage") == pillar))
                throw new ArgumentException("Choose a heritage one of this world's cultures has.");
        }
        else if (recruitedBy.StartsWith("culture:", StringComparison.Ordinal))
        {
            culture = recruitedBy["culture:".Length..];
            Entry("Culture", culture);
        }
        else throw new ArgumentException("Choose who recruits it: a heritage, or one culture.");

        // The block's inside, less the gate and any limit, with the source file's @values put in.
        var range = from.File.NodeRange(node);
        var text = new StringBuilder(from.Text.Substring(range.Start, range.Length));
        foreach (var cut in node.Children.Where(c => c.Key is "can_recruit" or "special_recruit_only" or "max_regiments")
                     .Select(c => from.File.CutRange(c)).OrderByDescending(c => c.Start))
            text.Remove(cut.Start - range.Start, cut.Length);
        string body = text.ToString()[source.Length..];
        var defines = from.Roots.Where(n => !n.IsBlock && n.Key.StartsWith('@') && n.Value is not null)
            .GroupBy(n => n.Key).ToDictionary(g => g.Key, g => g.Last().Value!);
        body = Regex.Replace(body, "@[A-Za-z0-9_]+", m => defines.GetValueOrDefault(m.Value, m.Value));
        if (body.Contains('@'))
            throw new ArgumentException($"{world.Localized(source)} is priced by a script expression this editor cannot copy; start from another regiment.");
        int close = body.LastIndexOf('}');
        string gate = pillar is null ? "" : $"\n\n\tcan_recruit = {{\n\t\tculture = {{\n\t\t\thas_cultural_pillar = {pillar}\n\t\t}}\n\t}}";
        Open(RegimentsFile).AppendRoot($"# {name} — made in the world editor\n{key}{body[..close].TrimEnd()}{gate}\n}}");

        // Name and flavour beside the generated regiments' own. A flavour line the game writes
        // with markup this file cannot hold falls back to the name.
        string flavor;
        try { flavor = Clean(world.LocText(source + "_flavor") ?? ""); }
        catch (ArgumentException) { flavor = $"#F {name}.#!"; }
        string sibling = world.Regiments.Keys.FirstOrDefault(k => LoadedWorld.IsGeneratedRegiment(k) && world.OwnLocFile(k) is not null) ?? "";
        AddLoc(sibling, key, name);
        AddLoc(sibling, key + "_flavor", flavor);

        if (culture is not null) AddEliteInnovation(source, key, name, flavor, culture);
        Notes.Add(culture is not null
            ? $"{name} is {world.Localized(culture)}'s alone, through an innovation that culture knows from its earliest history date."
            : $"{name} is open to every culture of the {world.LocText(pillar + "_name") ?? pillar} heritage.");
        Notes.Add("A regiment made here is a structural change: a regenerate of the world leaves it out.");
        return key;
    }

    /// <summary>The innovation that gives one culture its own regiment, as the generator writes an elite's.</summary>
    private void AddEliteInnovation(string source, string key, string name, string flavor, string culture)
    {
        string innovation = "innovation_" + key;
        // The source's own innovation icon when it is an elite, else any generated one's; without
        // one the culture window shows an empty frame, so none is better than a made-up path.
        string icon = "";
        if (Has(InnovationsFile))
        {
            var innovations = Peek(InnovationsFile);
            var model = innovations.Roots.FirstOrDefault(n => n.IsBlock && n.ChildrenNamed("unlock_maa").Any(u => u.Value == source))
                        ?? innovations.Roots.FirstOrDefault(n => n.IsBlock && n.Field("icon") is not null);
            if (model?.Field("icon") is { } path) icon = $"\n\ticon = {path}";
        }
        Open(InnovationsFile).AppendRoot(
            $"{innovation} = {{\n\tculture_era = culture_era_tribal\n\tgroup = culture_group_military\n\tskill = martial{icon}\n\n"
            + $"\tpotential = {{\n\t\tOR = {{\n\t\t\tthis = culture:{culture}\n\t\t\tany_parent_culture_or_above = {{ this = culture:{culture} }}\n\t\t}}\n\t}}\n\n"
            + $"\tunlock_maa = {key}\n}}");

        string sibling = world.LocKeys.FirstOrDefault(k => k.StartsWith("innovation_gen_maa_", StringComparison.Ordinal) && world.OwnLocFile(k) is not null)
                         ?? world.Regiments.Keys.FirstOrDefault(k => world.OwnLocFile(k) is not null) ?? "";
        AddLoc(sibling, innovation, name);
        AddLoc(sibling, innovation + "_desc", flavor);

        // Known from the first dated block, so every bookmark starts with it. A tribal-era
        // innovation is open to a culture of any era.
        string history = $"history/cultures/{culture}.txt";
        string line = $"discover_innovation = {innovation}";
        if (Has(history) && Open(history) is var doc && doc.Roots.FirstOrDefault(n => n.IsBlock && IsDate(n.Key)) is { } first)
            doc.Append(first, $"\n\t{line}");
        else Open(history).AppendRoot($"{world.StartDates.FirstOrDefault() ?? StartDate} = {{\n\t{line}\n}}");
    }

    /// <summary>
    /// Removes one of this world's own regiments, with its name, an innovation that unlocked only
    /// it (and every culture's knowledge of that innovation), and the starting regiments of that
    /// type the world hands its rulers.
    /// </summary>
    public void DeleteRegiment(string key)
    {
        Entry("Regiment", key);
        if (!LoadedWorld.IsGeneratedRegiment(key))
            throw new ArgumentException("Only this world's own regiments can be removed; the game's stay as it has them.");
        string file = FileOf("Regiment", key, RegimentsFile);
        var regiments = Open(file);
        regiments.Remove(regiments.Root(key) ?? throw new ArgumentException($"{key} is not in {file}."));

        var gone = new List<string>();
        foreach (var source in Own("common/culture/innovations").Where(f => Read(f).Contains(key, StringComparison.Ordinal)))
        {
            var doc = Open(source);
            foreach (var innovation in doc.Roots.Where(n => n.IsBlock))
            {
                var unlocks = innovation.ChildrenNamed("unlock_maa").Where(u => u.Value is { } v && GuiNode.Unquote(v) == key).ToList();
                if (unlocks.Count == 0) continue;
                if (innovation.Children.Count(c => c.Key is "unlock_maa" or "unlock_building" or "unlock_decision") == unlocks.Count)
                {
                    doc.Remove(innovation);
                    gone.Add(innovation.Key);
                }
                else foreach (var unlock in unlocks) doc.Remove(unlock);
            }
        }

        int unarmed = 0;
        foreach (var source in Own("common/on_action").Where(f => Read(f).Contains(key, StringComparison.Ordinal)))
        {
            var doc = Open(source);
            var removed = new HashSet<GuiNode>(ReferenceEqualityComparer.Instance);
            foreach (var grant in doc.Roots.SelectMany(r => r.Descendants())
                         .Where(n => n.Key == "create_maa_regiment" && n.Field("type") is { } t && GuiNode.Unquote(t) == key))
            {
                // The ruler's block goes with it when this was all it held.
                var statement = grant.Parent is { } holder && holder.Key != "effect" && holder.Children.Count == 1 ? holder : grant;
                if (removed.Add(statement)) { doc.Remove(statement); unarmed++; }
            }
        }

        Flush();
        foreach (string innovation in gone)
            foreach (var source in Own("history/cultures").Where(f => Read(f).Contains(innovation, StringComparison.Ordinal)))
            {
                var doc = Open(source);
                foreach (var known in doc.Roots.SelectMany(r => r.Descendants().Prepend(r))
                             .Where(n => n.Key == "discover_innovation" && n.Value is { } v && GuiNode.Unquote(v) == innovation).ToList())
                    doc.Remove(known);
            }
        RemoveLoc(k => k == key || k == key + "_flavor" || gone.Any(i => k == i || k == i + "_desc"));

        if (unarmed > 0) Notes.Add($"{unarmed} ruler(s) were to start with this regiment and now start with none.");
        Notes.Add("A campaign already saved on this world loses any of these regiments it had raised.");
        Mentions(key);
    }

    /// <summary>The files of a folder this world's own mod has, relative to it; inherited ones are the game's.</summary>
    private IEnumerable<string> Own(string folder)
        => world.Layers.Folder(folder).Where(f => ReferenceEquals(f.Layer, world.Layers.Target)).Select(f => f.Relative).ToList();
}
