using System.Globalization;
using System.Text.RegularExpressions;
using Ck3MapGen.GameGui;
using Ck3MapGen.Io;

namespace Ck3MapGen.Core;

/// <summary>
/// The structural edits to an opened world: things added, duplicated and removed, and the links
/// between them (who holds a title, whose child someone is). Each is worked out as new text for
/// the files it touches, from the world as its pending edits leave it, and handed to
/// <see cref="LoadedWorld.Restructure"/>, which opens the world again over that text. Nothing is
/// written to disk until the new world is saved, and the old one is still there to undo to.
///
/// One instance is one change. Make it, call the operations that belong together, then
/// <see cref="Apply"/>. An operation that cannot be done throws <see cref="ArgumentException"/>
/// saying why, before anything is changed.
///
/// What an operation does not reach is said, not hidden: <see cref="Notes"/> lists files that
/// still mention a removed key, because a generated world names its cultures and faiths in a
/// dozen generated files this editor does not model.
/// </summary>
public sealed partial class WorldSurgery(LoadedWorld world)
{
    public const string TitlesFile = "common/landed_titles/00_landed_titles.txt";
    public const string TitleHistoryFile = "history/titles/00_generated_titles.txt";
    public const string CharactersFile = "history/characters/00_generated_characters.txt";
    public const string ProvincesFile = "history/provinces/00_generated_provinces.txt";
    public const string DynastiesFile = "common/dynasties/00_generated_dynasties.txt";
    public const string HousesFile = "common/dynasty_houses/00_generated_houses.txt";
    public const string CulturesFile = "common/culture/cultures/00_generated_cultures.txt";
    public const string FaithsFile = "common/religion/faith_types/00_generated_faiths.txt";
    public const string RitesFile = "common/religion/rite_types/00_generated_rites.txt";

    /// <summary>The prefix of every key this editor makes, so they can be told from the generator's.</summary>
    public const string Made = "ed";

    private readonly Dictionary<string, string> _texts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Doc> _docs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the change left for the user to know or finish by hand.</summary>
    public List<string> Notes { get; } = [];

    /// <summary>Opens the world again with every operation so far applied, unsaved.</summary>
    public LoadedWorld Apply(string label)
    {
        Flush();
        if (_texts.Count == 0) throw new ArgumentException("Nothing was changed.");
        return world.Restructure(label, _texts);
    }

    // --- Text and splices ------------------------------------------------------------------------

    /// <summary>A file's text parsed, with the splices to make to it; several operations share one.</summary>
    private sealed class Doc(string relative, string text, string path)
    {
        public string Relative { get; } = relative;
        public string Text { get; } = text;
        public EditableWorldFile File { get; } = new(path, true, text);
        public List<(int Start, int Length, string With)> Splices { get; } = [];
        public IEnumerable<GuiNode> Roots => File.Script!.Roots;
        public GuiNode? Root(string key) => Roots.FirstOrDefault(n => n.IsBlock && n.Key == key);

        public void Replace((int Start, int Length) range, string with) => Splices.Add((range.Start, range.Length, with));
        public void Remove(GuiNode node) => Replace(File.CutRange(node), "");
        public void SetValue(GuiNode leaf, string value) => Replace(File.ValueRange(leaf), value);
        public void InsertBefore(GuiNode node, string text) => Splices.Add((File.CutRange(node).Start, 0, text));
        public void Append(GuiNode block, string text) => Splices.Add((File.AppendPoint(block), 0, text));
        public void AppendRoot(string block) => Splices.Add((Text.Length, 0, (Text.EndsWith('\n') ? "\n" : "\n\n") + block.TrimEnd() + "\n"));

        public string Render()
        {
            var text = new System.Text.StringBuilder(Text);
            // Later splices first, so earlier offsets stay good; at one point, in the order made.
            foreach (var (start, length, with) in Splices.Select((s, i) => (s, i)).OrderByDescending(s => s.s.Start).ThenByDescending(s => s.i).Select(s => s.s))
                text.Remove(start, length).Insert(start, with);
            return text.ToString();
        }
    }

    private string Read(string relative)
        => _texts.GetValueOrDefault(relative) ?? world.Text(relative)
           ?? throw new ArgumentException($"This world has no {relative}, which this change needs.");

    private bool Has(string relative) => _texts.ContainsKey(relative) || world.Text(relative) is not null;

    /// <summary>
    /// A file to splice, as the game loads it. One the world does not have yet starts empty: the
    /// base game has no 00_generated_characters.txt, so the first person added to it creates the
    /// file in the mod being saved into. One inherited from a lower layer is copied there whole.
    /// </summary>
    private Doc Open(string relative)
    {
        if (!_docs.TryGetValue(relative, out var doc))
        {
            if (world.Layers.File(relative) is { } source && !ReferenceEquals(source.Layer, world.Layers.Target) && !world.Layers.CopyInherited)
                throw new ArgumentException($"{relative} comes from {source.Layer} and this world is not opened to copy it into the mod.");
            _docs[relative] = doc = new Doc(relative, _texts.GetValueOrDefault(relative) ?? world.Text(relative) ?? "", world.Layers.TargetPath(relative));
        }
        return doc;
    }

    /// <summary>
    /// A file to read from, never to splice: one inherited from a lower layer is fine here even
    /// when the world may not change it.
    /// </summary>
    private Doc Peek(string relative)
        => _docs.TryGetValue(relative, out var doc) ? doc
            : new Doc(relative, Read(relative), world.Layers.TargetPath(relative));

    /// <summary>
    /// The file an existing entry is written in, relative to its layer, or <paramref name="fallback"/>
    /// when there is no such entry. A generated world keeps people and titles in several files
    /// (the sees, the heads of faith, the wilderness); vanilla in hundreds.
    /// </summary>
    private string FileOf(string kind, string key, string fallback)
        => world.Entries.FirstOrDefault(e => e.Kind == kind && e.Key == key) is { } entry
           && world.Layers.RelativeOf(entry.File) is { } relative ? relative : fallback;

    /// <summary>Renders the open documents into the text table, so a later operation reads what an earlier one did.</summary>
    private void Flush()
    {
        foreach (var doc in _docs.Values.Where(d => d.Splices.Count > 0)) _texts[doc.Relative] = doc.Render();
        _docs.Clear();
    }

    private void AppendLine(string relative, string line)
    {
        Flush();
        string text = Read(relative);
        _texts[relative] = text + (text.EndsWith('\n') || text.Length == 0 ? "" : "\n") + line + "\n";
    }

    // --- Localisation ---------------------------------------------------------------------------

    private void AddLoc(string siblingKey, string key, string value)
    {
        string file = world.OwnLocFile(siblingKey) ?? world.OwnLocFiles.FirstOrDefault()
            ?? throw new ArgumentException("This world has no English localisation file to add a name to.");
        AppendLine(file, $" {key}: \"{Clean(value)}\"");
    }

    private void RemoveLoc(Func<string, bool> which)
    {
        Flush();
        foreach (var group in world.LocKeys.Where(k => which(k) && world.OwnLocFile(k) is not null).GroupBy(k => world.OwnLocFile(k)!))
        {
            var keys = group.ToHashSet(StringComparer.Ordinal);
            var lines = Read(group.Key).Split('\n').Where(line =>
                Regex.Match(line, @"^[ \t]*([A-Za-z0-9_.-]+):") is not { Success: true } m || !keys.Contains(m.Groups[1].Value));
            _texts[group.Key] = string.Join('\n', lines);
        }
    }

    /// <summary>Every loc line of <paramref name="source"/> (the key itself and <c>key_…</c>) again under <paramref name="copy"/>.</summary>
    private void CloneLoc(string source, string copy, string name)
    {
        foreach (string key in world.LocKeys.Where(k => k == source || k.StartsWith(source + "_", StringComparison.Ordinal)).ToList())
            AddLoc(key, copy + key[source.Length..], key == source ? name : world.Localized(key));
        if (!world.LocKeys.Contains(source)) AddLoc(source, copy, name);
    }

    private static string Clean(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['"', '\\', '\r', '\n', '\0']) >= 0)
            throw new ArgumentException("Enter a name without quotes, backslashes or line breaks.");
        return name.Trim();
    }

    private static bool IsDate(string key) => Regex.IsMatch(key, @"^\d+\.\d+\.\d+$");

    private static string Date(string date)
    {
        var m = Regex.Match(date.Trim(), @"^(\d{1,6})\.(\d{1,2})\.(\d{1,2})$");
        if (!m.Success || int.Parse(m.Groups[2].Value) is < 1 or > 12 || int.Parse(m.Groups[3].Value) is < 1 or > 31)
            throw new ArgumentException("Write a date as year.month.day, for example 870.3.14.");
        return $"{int.Parse(m.Groups[1].Value)}.{int.Parse(m.Groups[2].Value)}.{int.Parse(m.Groups[3].Value)}";
    }

    private string Fresh(string prefix, Func<string, bool> taken)
    {
        for (int n = 1; ; n++)
            if (!taken($"{prefix}{n}")) return $"{prefix}{n}";
    }

    private WorldEntry Entry(string kind, string key)
        => world.Entries.FirstOrDefault(e => e.Kind == kind && e.Key == key)
           ?? throw new ArgumentException($"There is no {kind.ToLowerInvariant()} {key} in this world.");

    private string StartDate => world.StartDate == LoadedWorld.NoStartDate ? "1.1.1" : world.StartDate;

    // --- Dynasties ------------------------------------------------------------------------------

    /// <summary>A new dynasty with its founding house. Returns the house's key, which is what a character names.</summary>
    public string AddDynasty(string name, string culture)
    {
        name = Clean(name);
        string id = Fresh($"{Made}_", n => world.Dynasties.ContainsKey($"gen_dynasty_{n}") || world.Houses.ContainsKey($"house_{n}")
                                           || world.LocKeys.Contains($"dynn_{n}"));
        Open(DynastiesFile).AppendRoot($"gen_dynasty_{id} = {{\n\tname = \"dynn_{id}\"\n\tculture = \"{culture}\"\n}}");
        Open(HousesFile).AppendRoot($"house_{id} = {{\n\tname = \"dynn_{id}\"\n\tdynasty = gen_dynasty_{id}\n}}");
        AddLoc(world.LocKeys.FirstOrDefault(k => k.StartsWith("dynn_", StringComparison.Ordinal)) ?? "", $"dynn_{id}", name);
        _made.Add($"house_{id}");
        return $"house_{id}";
    }

    /// <summary>Removes a house and, when it was its dynasty's only one, the dynasty. Its members become lowborn.</summary>
    public void DeleteHouse(string house)
    {
        var entry = world.Houses.GetValueOrDefault(house) ?? throw new ArgumentException($"There is no house {house} in this world.");
        string dynasty = entry.Value("dynasty");
        var houses = Open(FileOf("House", house, HousesFile));
        houses.Remove(houses.Root(house)!);
        bool last = !world.Houses.Values.Any(h => h.Key != house && h.Value("dynasty") == dynasty);
        string dynastiesFile = FileOf("Dynasty", dynasty, DynastiesFile);
        if (last && Open(dynastiesFile).Root(dynasty) is { } node) Open(dynastiesFile).Remove(node);

        var characters = Open(CharactersFile);
        int members = 0;
        foreach (var character in characters.Roots.Where(n => n.IsBlock))
            foreach (var line in character.Children.Where(n => !n.IsBlock
                         && (n.Key == "dynasty_house" && n.Value == house || last && n.Key == "dynasty" && n.Value == dynasty)))
            {
                characters.Remove(line);
                members++;
            }
        if (members > 0) Notes.Add($"{members} member(s) of the house are now lowborn.");

        // A dynasty and its founding house share one name line; it goes only with the last of them.
        string name = GuiNode.Unquote(houses.Root(house)!.Field("name") ?? "");
        bool shared = houses.Roots.Any(n => n.IsBlock && n.Key != house && GuiNode.Unquote(n.Field("name") ?? "") == name)
                      || Open(dynastiesFile).Roots.Any(n => n.IsBlock && !(last && n.Key == dynasty) && GuiNode.Unquote(n.Field("name") ?? "") == name);
        if (name.Length > 0 && !shared) RemoveLoc(k => k == name);
        Mentions(house);
        if (last) Mentions(dynasty);
    }

    // --- Characters -----------------------------------------------------------------------------

    public sealed record NewCharacter(string Name, bool Female, string Culture, string Faith, string Birth)
    {
        public string? House { get; init; }
        public string? Father { get; init; }
        public string? Mother { get; init; }
        public string? Death { get; init; }
    }

    /// <summary>A new character in the history file. Returns its id.</summary>
    public string AddCharacter(NewCharacter character)
    {
        string name = Clean(character.Name);
        Entry("Culture", character.Culture, world.InheritedCultures);
        Entry("Faith", character.Faith, world.InheritedFaiths);
        if (character.House is { } house && !world.Houses.ContainsKey(house) && !_made.Contains(house))
            throw new ArgumentException($"There is no house {house} in this world.");
        foreach (string? parent in new[] { character.Father, character.Mother })
        {
            if (parent is not null && !world.Characters.ContainsKey(parent)) throw new ArgumentException($"There is no character {parent} in this world.");
            if (parent is not null) OldEnough(parent, Date(character.Birth), name);
        }

        string id = Fresh($"gen_char_{Made}_", n => world.Characters.ContainsKey(n) || _made.Contains(n));
        _made.Add(id);
        var lines = new List<string> { $"\tname = \"{name}\"" };
        if (character.Female) lines.Add("\tfemale = yes");
        if (character.House is not null) lines.Add($"\tdynasty_house = {character.House}");
        lines.Add($"\treligion = {character.Faith}");
        lines.Add($"\tculture = {character.Culture}");
        if (character.Father is not null) lines.Add($"\tfather = {character.Father}");
        if (character.Mother is not null) lines.Add($"\tmother = {character.Mother}");
        lines.Add($"\t{Date(character.Birth)} = {{ birth = yes }}");
        if (character.Death is not null) lines.Add($"\t{Date(character.Death)} = {{ death = yes }}");
        Open(CharactersFile).AppendRoot($"{id} = {{\n{string.Join('\n', lines)}\n}}");
        return id;
    }

    private readonly HashSet<string> _made = new(StringComparer.Ordinal);

    /// <summary>Titles whose holder this change has set, and to whom (null: nobody).</summary>
    private readonly Dictionary<string, string?> _granted = new(StringComparer.Ordinal);

    /// <summary>Titles whose liege this change has set, and to which title (null: none).</summary>
    private readonly Dictionary<string, string?> _lieged = new(StringComparer.Ordinal);

    /// <summary>Refuses a parent who was not yet born, or was a small child, when their child was.</summary>
    private void OldEnough(string parent, string childBirth, string childName)
    {
        var entry = world.Characters[parent];
        int born = LoadedWorld.DateNumber(entry.Value("Birth date")), child = LoadedWorld.DateNumber(childBirth);
        if (born == 0 || child == 0) return;
        if (born >= child)
            throw new ArgumentException($"{entry.Name} was born on {entry.Value("Birth date")}, after {childName} ({childBirth}), so cannot be their parent. The game rejects that.");
        if ((child - born) / 10000 < 12)
            throw new ArgumentException($"{entry.Name} was only {(child - born) / 10000} when {childName} was born ({childBirth}). Change a birth date first.");
    }

    private void Entry(string kind, string key, IReadOnlySet<string> inherited)
    {
        if (!inherited.Contains(key)) Entry(kind, key);
    }

    /// <summary>
    /// Removes a character, and with them the lines that name them as someone's father, mother or
    /// spouse. Refused for anyone a title's history or a bookmark names: give the title to someone
    /// else first.
    /// </summary>
    public void DeleteCharacter(string id) => DeleteCharacter(id, mentions: true);

    private void DeleteCharacter(string id, bool mentions)
    {
        Entry("Character", id);
        var held = HeldBy(id).Select(t => world.Titles.TryGetValue(t, out var e) ? e.Name : t).ToList();
        if (held.Count > 0)
            throw new ArgumentException($"{world.Characters[id].Name} holds {string.Join(", ", held.Take(4))}{(held.Count > 4 ? $" and {held.Count - 4} more" : "")}. Give those to someone else first.");
        if (NamedInTitleHistory(id))
            throw new ArgumentException($"{world.Characters[id].Name} is a past holder in the title history, which would be left naming no one.");
        if (world.IsBookmarked(id))
            throw new ArgumentException($"{world.Characters[id].Name} is one of the start screen's featured characters.");

        string file = FileOf("Character", id, CharactersFile);
        var characters = Open(file);
        characters.Remove(characters.Root(id) ?? throw new ArgumentException($"{id} is not in {file}."));
        int links = 0;
        foreach (var other in characters.Roots.Where(n => n.IsBlock && n.Key != id))
        {
            foreach (var line in other.Children.Where(n => !n.IsBlock && n.Key is "father" or "mother" && n.Value == id))
            {
                characters.Remove(line);
                links++;
            }
            foreach (var date in other.Children.Where(n => n.IsBlock && IsDate(n.Key)))
            {
                var spouse = date.Children.Where(n => !n.IsBlock && n.Key.Contains("spouse") && n.Value == id).ToList();
                if (spouse.Count == 0) continue;
                links += spouse.Count;
                if (spouse.Count == date.Children.Count) characters.Remove(date);
                else foreach (var line in spouse) characters.Remove(line);
            }
        }
        if (links > 0 && mentions) Notes.Add($"{links} family link(s) to them were removed with them.");
        // Read again, so the statements below are found in the text as the lines above left it.
        Flush();
        int statements = StripLinks(id, file);
        if (statements > 0 && mentions) Notes.Add($"{statements} scripted thing(s) done to or by them at the start (alliances, wars, artifacts) were removed with them.");
        if (mentions) Mentions(id);
    }

    /// <summary>
    /// Takes out what the start-of-game script does with someone who is gone: each statement in an
    /// <c>effect</c> block that names <c>character:&lt;id&gt;</c> — an alliance in another
    /// character's history, a starting war, an artifact handed over in a generated on_action. Left,
    /// each is a "Referencing non-existent character" error in the game's log and does nothing.
    /// Only the world's own files are touched. Returns how many statements went.
    /// </summary>
    private int StripLinks(string id, string characterFile)
    {
        string link = "character:" + id;
        var files = new List<string> { characterFile };
        files.AddRange(world.Layers.Folder("common/on_action").Where(f => ReferenceEquals(f.Layer, world.Layers.Target)).Select(f => f.Relative));
        int count = 0;
        foreach (string relative in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Read(relative) is not { } text || !text.Contains(link, StringComparison.Ordinal)) continue;
            var doc = Open(relative);
            var chosen = new HashSet<GuiNode>(ReferenceEqualityComparer.Instance);
            foreach (var node in doc.Roots.SelectMany(r => r.Descendants().Prepend(r))
                         .Where(n => n.Key == link || n.Value is { } v && GuiNode.Unquote(v) == link))
            {
                var statement = node;
                while (statement.Parent is { } parent && parent.Key != "effect") statement = parent;
                if (statement.Parent is not null) chosen.Add(statement);
            }
            // Outermost only, and a block emptied by the removal goes with it.
            var removals = chosen.Where(n => !Ancestors(n).Any(chosen.Contains)).ToList();
            var gone = new HashSet<GuiNode>(removals, ReferenceEqualityComparer.Instance);
            var tops = new HashSet<GuiNode>(ReferenceEqualityComparer.Instance);
            foreach (var statement in removals)
            {
                var top = statement;
                while (top.Parent is { } parent && (parent.Key == "effect" || IsDate(parent.Key))
                       && parent.Children.All(c => gone.Contains(c) || ReferenceEquals(c, top)))
                {
                    gone.Add(parent);
                    top = parent;
                }
                tops.Add(top);
            }
            // Each removed once, and nothing inside something already removed.
            foreach (var top in tops.Where(t => !Ancestors(t).Any(tops.Contains))) doc.Remove(top);
            count += removals.Count;
            Flush();
        }
        return count;

        static IEnumerable<GuiNode> Ancestors(GuiNode node)
        {
            for (var p = node.Parent; p is not null; p = p.Parent) yield return p;
        }
    }

    /// <summary>The titles someone holds at the start date once this change is made: the world's, less any given away here, plus any given here.</summary>
    private List<string> HeldBy(string id)
        => [.. world.Holders.Where(h => h.Value == id && _granted.GetValueOrDefault(h.Key, id) == id).Select(h => h.Key)
            .Union(_granted.Where(g => g.Value == id).Select(g => g.Key))];

    /// <summary>Whether any title history, as this change leaves it, still names someone as a holder at some date.</summary>
    private bool NamedInTitleHistory(string id)
    {
        Flush();
        var line = new Regex($@"\bholder\s*=\s*{Regex.Escape(id)}\b");
        return world.Layers.Folder("history/titles").Any(f => (_texts.GetValueOrDefault(f.Relative) ?? world.Text(f.Relative)) is { } text && line.IsMatch(text))
               || Has(TitleHistoryFile) && line.IsMatch(Read(TitleHistoryFile));
    }

    /// <summary>
    /// Sets, replaces or (with null) removes one plain line of a character: <c>father</c>,
    /// <c>mother</c>, <c>dynasty_house</c>, <c>female</c>. A new line goes in before the first date.
    /// </summary>
    public void SetCharacterLine(string id, string key, string? value)
    {
        if (key is not ("father" or "mother" or "dynasty_house" or "female" or "dna"))
            throw new ArgumentException($"{key} is not a line this changes.");
        if (key is "father" or "mother" && value is not null)
        {
            if (!world.Characters.ContainsKey(value)) throw new ArgumentException($"There is no character {value} in this world.");
            if (value == id) throw new ArgumentException("Nobody is their own parent.");
            if (Ancestors(value).Contains(id)) throw new ArgumentException($"{world.Characters[value].Name} descends from {world.Characters[id].Name}, so cannot be their parent.");
            bool female = world.Characters[value].Value("female") == "yes";
            if (female != (key == "mother")) throw new ArgumentException(key == "mother" ? "A mother has to be a woman." : "A father has to be a man.");
            if (world.Characters.GetValueOrDefault(id) is { } child) OldEnough(value, child.Value("Birth date"), child.Name);
        }
        if (key == "dynasty_house" && value is not null && !world.Houses.ContainsKey(value) && !_made.Contains(value))
            throw new ArgumentException($"There is no house {value} in this world.");

        var characters = Open(FileOf("Character", id, CharactersFile));
        var node = characters.Root(id) ?? throw new ArgumentException($"There is no character {id} in this world.");
        var lines = node.Children.Where(n => !n.IsBlock && n.Key == key).ToList();
        if (value is null) { foreach (var line in lines) characters.Remove(line); return; }
        if (lines.Count > 0) { characters.SetValue(lines[0], value); return; }
        InsertLine(characters, node, $"{key} = {value}");
        // A house and a bare dynasty are alternatives; the house wins, so the other line goes.
        if (key == "dynasty_house")
            foreach (var line in node.Children.Where(n => !n.IsBlock && n.Key == "dynasty")) characters.Remove(line);
    }

    private static void InsertLine(Doc doc, GuiNode block, string line)
    {
        if (block.Children.FirstOrDefault(n => n.IsBlock && IsDate(n.Key)) is { } firstDate) doc.InsertBefore(firstDate, "\n\t" + line);
        else doc.Append(block, "\n\t" + line);
    }

    private HashSet<string> Ancestors(string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>([id]);
        while (queue.TryDequeue(out string? at))
            foreach (string key in new[] { "father", "mother" })
                if (world.Characters.GetValueOrDefault(at)?.Value(key) is { Length: > 0 } parent && seen.Add(parent)) queue.Enqueue(parent);
        return seen;
    }

    /// <summary>Gives a character a trait, or takes it away.</summary>
    public void SetTrait(string id, string trait, bool has)
    {
        if (!Regex.IsMatch(trait, "^[A-Za-z0-9_]+$")) throw new ArgumentException("A trait is one CK3 key.");
        var characters = Open(FileOf("Character", id, CharactersFile));
        var node = characters.Root(id) ?? throw new ArgumentException($"There is no character {id} in this world.");
        var lines = node.Children.Where(n => !n.IsBlock && n.Key == "trait" && n.Value == trait).ToList();
        if (has && lines.Count == 0)
        {
            if (node.Children.LastOrDefault(n => !n.IsBlock && n.Key == "trait") is { } lastTrait
                && node.Children.SkipWhile(n => n != lastTrait).Skip(1).FirstOrDefault() is { } after)
                characters.InsertBefore(after, $"\n\ttrait = {trait}");
            else InsertLine(characters, node, $"trait = {trait}");
        }
        else if (!has) foreach (var line in lines) characters.Remove(line);
    }

    /// <summary>Moves a character's birth or death, adds a death, or (null) takes the death away.</summary>
    public void SetLifeDate(string id, bool death, string? date)
    {
        var characters = Open(FileOf("Character", id, CharactersFile));
        var node = characters.Root(id) ?? throw new ArgumentException($"There is no character {id} in this world.");
        string mark = death ? "death" : "birth";
        var block = node.Children.FirstOrDefault(n => n.IsBlock && IsDate(n.Key) && n.Children.Any(c => c.Key == mark));
        if (date is null)
        {
            if (!death) throw new ArgumentException("Everyone has a birth date.");
            if (block is not null) characters.Remove(block);
            return;
        }
        date = Date(date);
        if (block is null) { characters.Append(node, $"\n\t{date} = {{ {mark} = yes }}"); return; }
        var range = characters.File.NodeRange(block);
        characters.Replace((range.Start, block.Key.Length), date);
    }

    /// <summary>Marries two characters on a date, as a line in the first one's history.</summary>
    public void Marry(string id, string spouse, string date)
    {
        if (id == spouse) throw new ArgumentException("Nobody marries themselves.");
        if (!world.Characters.ContainsKey(spouse)) throw new ArgumentException($"There is no character {spouse} in this world.");
        if (Spouses(world, id).Contains(spouse)) throw new ArgumentException("They are already married.");
        var characters = Open(FileOf("Character", id, CharactersFile));
        var node = characters.Root(id) ?? throw new ArgumentException($"There is no character {id} in this world.");
        date = Date(date);
        string block = $"\n\t{date} = {{\n\t\tadd_spouse = {spouse}\n\t}}";
        // Dates stay in order: before the first later one, or last.
        if (node.Children.FirstOrDefault(n => n.IsBlock && IsDate(n.Key) && LoadedWorld.DateNumber(n.Key) > LoadedWorld.DateNumber(date)) is { } later)
            characters.InsertBefore(later, block);
        else characters.Append(node, block);
    }

    /// <summary>Removes the marriage between two characters, whichever of them it is written on.</summary>
    public void Unmarry(string id, string spouse)
    {
        int removed = 0;
        foreach (var (a, b) in new[] { (id, spouse), (spouse, id) })
        {
            var characters = Open(FileOf("Character", a, CharactersFile));
            if (characters.Root(a) is not { } node) continue;
            foreach (var date in node.Children.Where(n => n.IsBlock && IsDate(n.Key)))
            {
                var lines = date.Children.Where(n => !n.IsBlock && n.Key.Contains("spouse") && n.Value == b).ToList();
                if (lines.Count == 0) continue;
                removed += lines.Count;
                if (lines.Count == date.Children.Count) characters.Remove(date);
                else foreach (var line in lines) characters.Remove(line);
            }
        }
        if (removed == 0) throw new ArgumentException("They are not married.");
    }

    /// <summary>Everyone a character's history, or theirs, marries them to.</summary>
    public static IReadOnlyList<string> Spouses(LoadedWorld world, string id) => world.SpousesOf(id);

    // --- Titles ---------------------------------------------------------------------------------

    /// <summary>
    /// A new duchy, kingdom or empire: a de jure container to move titles into, or with
    /// <paramref name="landless"/> a titular title. <paramref name="parent"/> is its de jure liege,
    /// or null for a title at the top. Returns its key.
    /// </summary>
    public string AddTitle(char tier, string name, string? parent, string capital, (int R, int G, int B) color, bool landless = false)
    {
        name = Clean(name);
        if (tier is not ('d' or 'k' or 'e')) throw new ArgumentException("A new title is a duchy, a kingdom or an empire. Counties and baronies are the map's.");
        if (!world.Titles.TryGetValue(capital, out var seat) || seat.Key[0] != 'c') throw new ArgumentException("Choose a county for its capital.");
        // Folded by table: the app runs with invariant globalization, where Normalize decomposes nothing.
        const string accented = "àáâãäåāăąçćčďèéêëēėęěìíîïīįłñńňòóôõöøōőřśšșťùúûüūůűýÿźżžðþ", plain = "aaaaaaaaacccdeeeeeeeeiiiiiilnnnoooooooorssstuuuuuuuyyzzzdt";
        string slug = Regex.Replace(string.Concat(name.ToLowerInvariant().Select(c => accented.IndexOf(c) is >= 0 and var at && at < plain.Length ? plain[at] : c)),
            "[^a-z0-9]+", "_").Trim('_');
        if (slug.Length == 0) slug = "title";
        string stem = $"{tier}_{Made}_{slug}";
        string key = world.Titles.ContainsKey(stem) ? Fresh(stem + "_", world.Titles.ContainsKey) : stem;

        // A new title goes in the file its de jure liege is in, or the main titles file.
        string titlesFile = parent is null ? TitlesFile : FileOf("Title", parent, TitlesFile);
        var titles = Open(titlesFile);
        GuiNode? under = null;
        if (parent is not null)
        {
            if (!world.Titles.ContainsKey(parent)) throw new ArgumentException($"There is no title {parent} in this world.");
            if ("bcdkeh".IndexOf(parent[0]) <= "bcdkeh".IndexOf(tier)) throw new ArgumentException("Its de jure liege has to be of a higher tier.");
            under = titles.Roots.SelectMany(r => r.Descendants().Prepend(r)).FirstOrDefault(n => n.IsBlock && n.Key == parent)
                    ?? throw new ArgumentException($"{parent} is not in {titlesFile}.");
        }
        int depth = 0;
        for (var n = under; n is not null; n = n.Parent) depth++;
        string pad = new(' ', depth * 4), inner = pad + "    ";
        string block = $"{pad}{key} = {{\n{inner}color = {{ {color.R} {color.G} {color.B} }}\n{inner}capital = {capital}\n"
                       + (landless ? $"{inner}landless = yes\n" : "") + $"{pad}}}";
        if (under is null) titles.AppendRoot(block);
        else titles.Append(under, "\n" + block);
        AddLoc(world.Titles.Keys.FirstOrDefault(k => world.OwnLocFile(k) is not null) ?? "", key, name);
        _made.Add(key);
        return key;
    }

    /// <summary>
    /// Removes a duchy, kingdom or empire that has nothing under it de jure, with its history.
    /// Whoever held it simply does not; whoever answered to it answers to its liege, or to no one.
    /// </summary>
    public void DeleteTitle(string key)
    {
        if (!world.Titles.TryGetValue(key, out var title)) throw new ArgumentException($"There is no title {key} in this world.");
        if (key[0] is 'c' or 'b') throw new ArgumentException("Counties and baronies are the map's, and stay.");
        var children = world.Titles.Values.Where(t => ReferenceEquals(t.Parent, title)).ToList();
        if (children.Count > 0)
            throw new ArgumentException($"{title.Name} still has {children.Count} title(s) under it de jure ({string.Join(", ", children.Take(3).Select(c => c.Name))}{(children.Count > 3 ? "…" : "")}). Move them to another liege first.");

        var titles = Open(FileOf("Title", key, TitlesFile));
        titles.Remove(titles.Roots.SelectMany(r => r.Descendants().Prepend(r)).First(n => n.IsBlock && n.Key == key));
        // Vassals' liege lines are retargeted in the file that holds this title's history; a
        // vassal whose history is in another file is named by Mentions below.
        string historyFile = HistoryFileOf(key);
        if (Has(historyFile))
        {
            var history = Open(historyFile);
            if (history.Root(key) is { } own) history.Remove(own);
            string above = world.Lieges.GetValueOrDefault(key) ?? "0";
            int vassals = 0;
            foreach (var line in history.Roots.Where(n => n.Key != key).SelectMany(r => r.Descendants())
                         .Where(n => !n.IsBlock && n.Key == "liege" && n.Value == key))
            {
                history.SetValue(line, above);
                vassals++;
            }
            if (vassals > 0) Notes.Add($"{vassals} vassal title(s) now answer to {(above == "0" ? "no one" : world.Titles.GetValueOrDefault(above)?.Name ?? above)}.");
        }
        RemoveLoc(k => k == key || k == key + "_adj" || k.StartsWith($"gen_flav_{key}_", StringComparison.Ordinal));
        Mentions(key);
    }

    /// <summary>
    /// The title-history file that has the last block for <paramref name="title"/> (vanilla has one
    /// per kingdom, a generated world a separate one for its sees), or the generated file when none does.
    /// </summary>
    private string HistoryFileOf(string title)
    {
        var head = new Regex($@"(?m)^{Regex.Escape(title)}[ \t]*=[ \t]*\{{");
        foreach (var file in world.Layers.Folder("history/titles").Reverse())
            if ((_texts.GetValueOrDefault(file.Relative) ?? world.Text(file.Relative)) is { } text && head.IsMatch(text))
                return file.Relative;
        return TitleHistoryFile;
    }

    /// <summary>Who holds a title at the start date; null leaves it with no holder.</summary>
    public void SetHolder(string title, string? character)
    {
        if (!world.Titles.ContainsKey(title) && !_made.Contains(title)) throw new ArgumentException($"There is no title {title} in this world.");
        if (title[0] == 'b') throw new ArgumentException("A barony's holder follows from its county in this editor.");
        if (character is not null && !world.Characters.ContainsKey(character) && !_made.Contains(character))
            throw new ArgumentException($"There is no character {character} in this world.");
        // The game refuses a ruler with no county or barony ("should hold at least one landed
        // title"): they start with the title and nothing else, as a broken realm.
        if (character is not null && title[0] != 'c'
            && !world.Holders.Any(h => h.Value == character && world.IsLand(h.Key) && _granted.GetValueOrDefault(h.Key, character) == character)
            && !_granted.Any(g => g.Value == character && world.IsLand(g.Key)))
        {
            string who = world.Characters.GetValueOrDefault(character)?.Name ?? character;
            throw new ArgumentException($"{who} holds no county, and a ruler needs land of their own. Grant them a county first, then {world.Titles.GetValueOrDefault(title)?.Name ?? title}.");
        }
        _granted[title] = character;
        SetHistory(title, "holder", character ?? "0");
        if (character is not null && character != WildernessHolder && character != RuinsHolder && title[0] == 'c'
            && world.Governments.GetValueOrDefault(title) == LoadedWorld.WildernessGovernment)
            Settle(title, character);
    }

    // --- Wilderness -------------------------------------------------------------------------------
    //
    // A generated world's unsettled land is held by one dummy character on wilderness_government:
    // the county's history names it, the county's first barony is a wilderness_holding and the
    // rest are empty, and its people are the Unsettled culture and faith. The ~30 triggers that
    // guard the wilds read that government, so all of it changes together or none of it does.

    public const string WildernessHolder = "gen_wilderness_holder";
    public const string RuinsHolder = "gen_ruins_holder";
    public const string UnsettledCulture = "gen_culture_unsettled";
    public const string UnsettledFaith = "gen_faith_unsettled";

    /// <summary>Whether this world has a wilderness to turn land into: a generated world written with one.</summary>
    public static bool HasWilderness(LoadedWorld world) => world.Characters.ContainsKey(WildernessHolder);

    /// <summary>
    /// Turns counties into wilderness, as the generator writes it. Whoever held them stops; a ruler
    /// left with no county is named in <see cref="Notes"/>. Returns how many counties changed.
    /// </summary>
    public int MakeWild(IEnumerable<string> counties)
    {
        if (!HasWilderness(world))
            throw new ArgumentException("This world has no wilderness to paint: it was not written with one, so it has no wilderness holder or Unsettled people.");
        string? culture = world.Entries.Any(e => e.Kind == "Culture" && e.Key == UnsettledCulture) ? UnsettledCulture : null;
        string? faith = world.Entries.Any(e => e.Kind == "Faith" && e.Key == UnsettledFaith) ? UnsettledFaith : null;

        int changed = 0;
        var dispossessed = new HashSet<string>(StringComparer.Ordinal);
        foreach (string county in counties.Distinct())
        {
            if (county[0] != 'c' || !world.Titles.ContainsKey(county)) continue;
            if (world.Governments.GetValueOrDefault(county) == LoadedWorld.WildernessGovernment
                && world.Holders.GetValueOrDefault(county) is WildernessHolder or RuinsHolder) continue;
            if (world.Holders.GetValueOrDefault(county) is { } was && was != "0") dispossessed.Add(was);

            _granted[county] = WildernessHolder;
            SetHistory(county, "holder", WildernessHolder);
            SetHistory(county, "government", LoadedWorld.WildernessGovernment);
            if (world.Lieges.ContainsKey(county)) { _lieged[county] = null; SetHistory(county, "liege", "0"); }
            // After the lines above, which may insert beside one of the lines this takes out.
            ClearTitleHistory(county);

            var baronies = Baronies(county);
            for (int i = 0; i < baronies.Count; i++)
            {
                SetProvince(baronies[i], i == 0 ? "wilderness_holding" : "none", culture, faith);
                ClearSettlement(baronies[i]);
            }
            changed++;
        }
        Stranded = [.. dispossessed.Where(r => HeldBy(r).Count == 0)];
        foreach (string featured in Stranded.Where(world.IsBookmarked))
            Notes.Add($"{world.Characters.GetValueOrDefault(featured)?.Name ?? featured} is on the start screen, so stays: give them land, or the start screen offers someone who has none.");

        // Who has nothing left: every county they held is in this stroke or given away before it.
        foreach (string ruler in dispossessed)
            if (!world.Holders.Any(h => h.Value == ruler && world.IsLand(h.Key) && _granted.GetValueOrDefault(h.Key, ruler) == ruler))
            {
                var held = world.Holders.Where(h => h.Value == ruler && !world.IsLand(h.Key) && !world.IsLandless(h.Key)).Select(h => world.Titles.GetValueOrDefault(h.Key)?.Name ?? h.Key).ToList();
                if (held.Count > 0)
                    Notes.Add($"{world.Characters.GetValueOrDefault(ruler)?.Name ?? ruler} is left with {string.Join(", ", held.Take(3))} and no county; grant them a county or take the title, or the game starts them landless.");
            }
        return changed;
    }

    /// <summary>The rulers <see cref="MakeWild"/> left holding nothing at all, or <see cref="Grant"/> left with titles but no county.</summary>
    public IReadOnlyList<string> Stranded { get; private set; } = [];

    /// <summary>
    /// What makes a county settled beyond who holds it, taken out of its title history: its
    /// prosperity (a generated wild county has none), and any holder, government or liege dated
    /// after the start date, which would settle it again on a later bookmark.
    /// </summary>
    private void ClearTitleHistory(string county)
    {
        var history = Open(HistoryFileOf(county));
        if (history.Root(county) is not { } node) return;
        int start = LoadedWorld.DateNumber(StartDate);
        foreach (var date in node.Children.Where(n => n.IsBlock && IsDate(n.Key)))
        {
            bool later = LoadedWorld.DateNumber(date.Key) > start;
            // The effect block beside it carries the prosperity's progress (and nothing a wild county keeps).
            var gone = date.Children.Where(c => c.Key is "change_prosperity_level" or "change_development_level" || c.IsBlock && c.Key == "effect"
                                                || later && !c.IsBlock && c.Key is "holder" or "government" or "liege").ToList();
            if (gone.Count == 0) continue;
            if (later && gone.Count == date.Children.Count) history.Remove(date);
            else foreach (var line in gone) history.Remove(line);
        }
    }

    /// <summary>
    /// What makes a barony a settlement, taken out of its province history: its settlement size and
    /// districts (CK3 1.21 draws a town's buildings from them, wilderness or not), and any holding,
    /// people or faith dated after the start, which a later bookmark would put back. A special
    /// building's own district stays, as it does in a wild county the generator writes.
    /// </summary>
    private void ClearSettlement(int id)
    {
        string key = id.ToString(CultureInfo.InvariantCulture);
        var history = Open(FileOf("Province", key, ProvincesFile));
        if (history.Root(key) is not { } node) return;
        string? special = node.Children.FirstOrDefault(n => !n.IsBlock && n.Key == "special_district_slot")?.Value;
        foreach (var date in node.Children.Where(n => n.IsBlock && IsDate(n.Key)))
        {
            var gone = new List<GuiNode>();
            foreach (var child in date.Children)
            {
                if (!child.IsBlock && child.Key is "province_size" or "holding" or "culture" or "faith" or "religion" or "rite") gone.Add(child);
                else if (child.IsBlock && child.Key == "districts")
                {
                    var keep = child.Children.Where(d => d.IsBlock && special is not null && d.Field("type") == special).ToList();
                    if (keep.Count == 0) gone.Add(child);
                    else foreach (var district in child.Children.Except(keep)) history.Remove(district);
                }
            }
            if (gone.Count == 0) continue;
            if (gone.Count == date.Children.Count) history.Remove(date);
            else foreach (var line in gone) history.Remove(line);
        }
    }

    /// <summary>
    /// The people who live with a ruler and would be left in the wilds with them: the living
    /// spouses and descendants, and their spouses, who hold nothing once this change is made and
    /// are not on the start screen. Blood is followed down, never up or across to siblings, who
    /// have courts of their own to go to.
    /// </summary>
    public IReadOnlyList<string> Household(string ruler)
    {
        int start = LoadedWorld.DateNumber(StartDate);
        bool Living(string id) => world.Characters.TryGetValue(id, out var c)
                                  && LoadedWorld.DateNumber(c.Value("Birth date")) is var born && (born == 0 || born <= start)
                                  && LoadedWorld.DateNumber(c.Value("Death date")) is var died && (died == 0 || died > start);
        bool Free(string id) => Living(id) && HeldBy(id).Count == 0 && !world.IsBookmarked(id);

        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { ruler };
        var blood = new Queue<string>([ruler]);
        if (Free(ruler)) found.Add(ruler);
        while (blood.TryDequeue(out string? at))
        {
            foreach (string spouse in world.SpousesOf(at))
                if (seen.Add(spouse) && Free(spouse)) found.Add(spouse);
            foreach (var child in world.ChildrenOf(at))
                if (seen.Add(child.Key) && Free(child.Key)) { found.Add(child.Key); blood.Enqueue(child.Key); }
        }
        return found;
    }

    /// <summary>
    /// Takes people out of the world at its start: deleted from the history where nothing else
    /// names them, and where a title's past still does, dead the day before the start date, which
    /// keeps that past whole. Returns how many of each.
    /// </summary>
    public (int Removed, int Died) RemovePeople(IEnumerable<string> people)
    {
        int removed = 0, died = 0;
        string dayBefore = DayBefore(StartDate);
        foreach (string id in people.Distinct())
        {
            if (!world.Characters.ContainsKey(id) || world.IsBookmarked(id) || HeldBy(id).Count > 0) continue;
            Flush();
            if (NamedInTitleHistory(id))
            {
                Flush();
                SetLifeDate(id, death: true, dayBefore);
                died++;
            }
            else
            {
                DeleteCharacter(id, mentions: false);
                removed++;
            }
        }
        Flush();
        return (removed, died);

        static string DayBefore(string date)
        {
            var p = date.Split('.').Select(int.Parse).ToArray();
            if (p[2] > 1) return $"{p[0]}.{p[1]}.{p[2] - 1}";
            if (p[1] > 1) return $"{p[0]}.{p[1] - 1}.28";
            return $"{Math.Max(1, p[0] - 1)}.12.31";
        }
    }

    /// <summary>
    /// A wild county given to a real ruler: it takes their government, its capital becomes the
    /// holding that government builds, and its people their culture and faith. Without this the
    /// ruler would land on wilderness_government, which the game's wilderness guards treat as the dummy.
    /// </summary>
    private void Settle(string county, string ruler)
    {
        string government = world.Holders.Where(h => h.Value == ruler && h.Key != county)
                                .Select(h => world.Governments.GetValueOrDefault(h.Key))
                                .FirstOrDefault(g => g is not null && g != LoadedWorld.WildernessGovernment)
                            ?? "feudal_government";
        SetHistory(county, "government", government);
        string holding = government switch
        {
            "tribal_government" => "tribal_holding",
            "republic_government" => "city_holding",
            "theocracy_government" => "church_holding",
            "nomad_government" or "herder_government" => "nomad_holding",
            _ => "castle_holding",
        };
        var person = world.Characters.GetValueOrDefault(ruler);
        string? culture = person?.Value("culture") is { Length: > 0 } c ? c : null;
        string? faith = person?.Value("religion") is { Length: > 0 } f ? f : null;
        var baronies = Baronies(county);
        for (int i = 0; i < baronies.Count; i++)
            SetProvince(baronies[i], i == 0 ? holding : null, culture, faith);
        Notes.Add($"{world.Titles[county].Name} is settled: {government.Replace("_government", "")}, a {holding.Replace("_holding", "")} at its capital, "
                  + $"and {(person is null ? "its holder's" : person.Name + "'s")} culture and faith.");
    }

    /// <summary>A county's baronies' provinces, its capital first, as the landed titles order them.</summary>
    private List<int> Baronies(string county)
    {
        var entry = world.Titles[county];
        return [.. world.Titles.Values.Where(t => ReferenceEquals(t.Parent, entry) && t.Key.StartsWith("b_", StringComparison.Ordinal) && t.ProvinceId > 0)
            .Select(t => t.ProvinceId)];
    }

    /// <summary>Sets a province's holding, culture and faith lines (null leaves one as it is), adding any it lacks.</summary>
    private void SetProvince(int id, string? holding, string? culture, string? faith)
    {
        string key = id.ToString(CultureInfo.InvariantCulture);
        var history = Open(FileOf("Province", key, ProvincesFile));
        if (history.Root(key) is not { } node)
        {
            var lines = new[] { ("culture", culture), ("religion", faith), ("holding", holding) }.Where(l => l.Item2 is not null).Select(l => $"\t{l.Item1} = {l.Item2}");
            history.AppendRoot($"{key} = {{\n{string.Join('\n', lines)}\n}}");
            return;
        }
        void Line(string[] names, string? value)
        {
            if (value is null) return;
            if (node.Children.FirstOrDefault(n => !n.IsBlock && names.Contains(n.Key) && n.Value is not null) is { } line) history.SetValue(line, value);
            else history.Append(node, $"\n\t{names[0]} = {value}");
        }
        Line(["culture"], culture);
        // Faith is written `faith =` since 1.20, `religion =` before. The rite beside it follows a
        // generated faith, whose main rite has its own key; a vanilla faith's rite is not known here.
        Line(["faith", "religion"], faith);
        if (faith is not null && node.Children.FirstOrDefault(n => !n.IsBlock && n.Key == "rite" && n.Value is not null) is { } rite)
        {
            if (faith.StartsWith("gen_faith", StringComparison.Ordinal)) history.SetValue(rite, faith);
            else history.Remove(rite);
        }
        Line(["holding"], holding);
    }

    /// <summary>Which title a title's holder answers to at the start date; null makes them independent.</summary>
    public void SetLiege(string title, string? liege)
    {
        if (!world.Titles.ContainsKey(title) && !_made.Contains(title)) throw new ArgumentException($"There is no title {title} in this world.");
        if (liege is not null)
        {
            if (!world.Titles.ContainsKey(liege)) throw new ArgumentException($"There is no title {liege} in this world.");
            if (liege == title) throw new ArgumentException("A title cannot be its own liege.");
            for (string? up = liege; up is not null; up = world.Lieges.GetValueOrDefault(up))
                if (up == title) throw new ArgumentException("That would make a circle of lieges.");
        }
        _lieged[title] = liege;
        SetHistory(title, "liege", liege ?? "0");
    }

    // --- Moving land between realms ----------------------------------------------------------------

    /// <summary>
    /// Gives counties to <paramref name="ruler"/>, as the realm brush paints them: each held
    /// directly, a wild one settled on the way (<see cref="SetHolder"/>), and the ruler's titles
    /// all answering to one liege afterwards (<see cref="AlignLieges"/>). A county the ruler holds
    /// already is skipped. Rulers left with titles but no county are in <see cref="Stranded"/>,
    /// and rulers left with nothing at all are named in <see cref="Notes"/>. Returns how many counties changed hands.
    /// </summary>
    public int Grant(IEnumerable<string> counties, string ruler)
    {
        if (!world.Characters.ContainsKey(ruler) && !_made.Contains(ruler)) throw new ArgumentException($"There is no character {ruler} in this world.");
        if (ruler is WildernessHolder or RuinsHolder) throw new ArgumentException("Wilderness is painted on the Holdings view.");
        int changed = 0;
        var dispossessed = new HashSet<string>(StringComparer.Ordinal);
        foreach (string county in counties.Distinct())
        {
            if (county[0] != 'c' || !world.Titles.ContainsKey(county) || Holder(county) == ruler) continue;
            if (Holder(county) is { } was && was != "0" && was != WildernessHolder && was != RuinsHolder) dispossessed.Add(was);
            SetHolder(county, ruler);
            changed++;
        }
        if (changed == 0) return 0;
        AlignLieges(ruler);

        Stranded = [.. dispossessed.Where(r => HeldBy(r) is var held && !held.Any(world.IsLand) && !held.All(world.IsLandless))];
        var landless = dispossessed.Where(r => HeldBy(r).Count == 0).Select(Who).ToList();
        if (landless.Count > 0)
            Notes.Add($"{string.Join(", ", landless.Take(4))}{(landless.Count > 4 ? $" and {landless.Count - 4} more" : "")} {(landless.Count == 1 ? "holds" : "hold")} nothing now, and start the game as landless people.");
        return changed;
    }

    /// <summary>
    /// Every title <paramref name="from"/> still holds, given to <paramref name="to"/>: what a ruler
    /// whose last county was painted away leaves behind. Their vassals answer to the new holder,
    /// since the titles they answer to are now theirs. A landless title (their noble family's, a
    /// holy order's) stays with them: it is not part of the realm.
    /// </summary>
    public void HandOver(string from, string to)
    {
        var titles = HeldBy(from).Where(t => !world.IsLandless(t)).OrderByDescending(TierRank).ToList();
        foreach (string title in titles) SetHolder(title, to);
        AlignLieges(to);
        if (titles.Count > 0)
            Notes.Add($"{Who(to)} takes {string.Join(", ", titles.Take(3).Select(t => world.Titles.GetValueOrDefault(t)?.Name ?? t))}{(titles.Count > 3 ? $" and {titles.Count - 3} more" : "")} from {Who(from)}.");
    }

    /// <summary>
    /// Makes every title <paramref name="ruler"/> holds answer to the same liege: the one their
    /// primary (highest) title answers to, which is the only one CK3 reads. A liege they now hold
    /// themselves, or one that does not outrank their primary (a count who took a kingdom from
    /// their duke), gives way to that title's own liege, up the line, so no one ends up their own
    /// vassal. Titles that came with a liege line from their last holder get the new one.
    /// </summary>
    private void AlignLieges(string ruler)
    {
        var held = HeldBy(ruler).Where(t => t[0] != 'b').ToList();
        if (held.Count == 0) return;
        string primary = held.OrderByDescending(TierRank).First();
        string? liege = LiegeOf(primary);
        for (int guard = 0; liege is not null && (Holder(liege) == ruler || TierRank(liege) <= TierRank(primary)) && guard < 64; guard++)
            liege = LiegeOf(liege);
        if (liege is not null && (Holder(liege) == ruler || TierRank(liege) <= TierRank(primary))) liege = null;
        foreach (string title in held)
        {
            if (LiegeOf(title) == liege) continue;
            _lieged[title] = liege;
            SetHistory(title, "liege", liege ?? "0");
        }
    }

    /// <summary>Who holds a title at the start date once this change is made; null when nobody does.</summary>
    private string? Holder(string title)
        => _granted.TryGetValue(title, out string? granted) ? granted : world.Holders.GetValueOrDefault(title) is { } held && held != "0" ? held : null;

    /// <summary>The title a title answers to at the start date once this change is made; null when none.</summary>
    private string? LiegeOf(string title)
        => _lieged.TryGetValue(title, out string? set) ? set : world.Lieges.GetValueOrDefault(title);

    private static int TierRank(string key) => key[0] switch { 'h' => 5, 'e' => 4, 'k' => 3, 'd' => 2, 'c' => 1, _ => 0 };

    private string Who(string character) => world.Characters.GetValueOrDefault(character)?.Name ?? character;

    /// <summary>Sets one line of a title's history as it stands at the start date, adding the block or the date when there is none.</summary>
    private void SetHistory(string title, string key, string value)
    {
        var history = Open(HistoryFileOf(title));
        if (history.Root(title) is not { } node)
        {
            history.AppendRoot($"{title} = {{\n\t{StartDate} = {{\n\t\t{key} = {value}\n\t}}\n}}");
            return;
        }
        var dates = node.Children.Where(n => n.IsBlock && IsDate(n.Key) && LoadedWorld.DateNumber(n.Key) <= LoadedWorld.DateNumber(StartDate))
            .OrderBy(n => LoadedWorld.DateNumber(n.Key)).ToList();
        if (dates.SelectMany(d => d.Children).LastOrDefault(n => !n.IsBlock && n.Key == key) is { } line)
        {
            history.SetValue(line, value);
            return;
        }
        if (dates.Count > 0)
        {
            var last = dates[^1];
            if (last.Children.FirstOrDefault() is { } first) history.InsertBefore(first, $"\n\t\t{key} = {value}");
            else history.Append(last, $"\n\t\t{key} = {value}\n\t");
        }
        else history.Append(node, $"\n\t{StartDate} = {{\n\t\t{key} = {value}\n\t}}");
    }

    // --- Cultures and faiths --------------------------------------------------------------------

    /// <summary>
    /// A new culture made as a copy of one this world has, under a new name. It goes last in the
    /// culture file, which is the only place a campaign already saved on the world can take one
    /// (<see cref="SaveSurface"/>). It shares the original's name list and looks. Returns its key.
    /// </summary>
    public string DuplicateCulture(string source, string name)
    {
        name = Clean(name);
        Entry("Culture", source);
        // The original may be in any culture file, the game's included (a vanilla culture a
        // generated world inherits); the copy always goes into the world's own culture file.
        var from = Peek(FileOf("Culture", source, CulturesFile));
        var node = from.Root(source) ?? throw new ArgumentException($"{source} is not in {from.Relative}.");
        string key = Fresh($"gen_culture_{Made}_", k => world.Entries.Any(e => e.Kind == "Culture" && e.Key == k));
        var range = from.File.NodeRange(node);
        string body = from.Text.Substring(range.Start + source.Length, range.Length - source.Length);
        var cultures = Open(CulturesFile);
        cultures.AppendRoot(key + body);

        string history = $"history/cultures/{source}.txt";
        if (world.Text(history) is { } innovations)
            _texts[$"history/cultures/{key}.txt"] = Regex.Replace(innovations, $@"\b{Regex.Escape(source)}\b", key);
        CloneLoc(source, key, name);
        Notes.Add("The new culture shares the original's name list, clothing and faces. Its own words for realms and rulers are vanilla's until it is regenerated.");
        return key;
    }

    /// <summary>Removes a culture this world defines, giving its counties, people and dynasties to <paramref name="replacement"/>.</summary>
    public void DeleteCulture(string key, string replacement)
    {
        Entry("Culture", key);
        if (replacement == key) throw new ArgumentException("Choose another culture to take its place.");
        Entry("Culture", replacement, world.InheritedCultures);
        string culturesFile = FileOf("Culture", key, CulturesFile);
        var cultures = Open(culturesFile);
        cultures.Remove(cultures.Root(key) ?? throw new ArgumentException($"{key} is not in {culturesFile}."));
        int moved = RetargetAll("history/provinces", "culture", key, replacement) + RetargetAll("history/characters", "culture", key, replacement)
                    + RetargetAll("common/dynasties", "culture", key, replacement);
        if (moved > 0) Notes.Add($"{moved} counties, people and dynasties are now {world.Localized(replacement)}.");
        if (world.Text($"history/cultures/{key}.txt") is not null) _texts[$"history/cultures/{key}.txt"] = "";
        RemoveLoc(k => k == key || k.StartsWith(key + "_", StringComparison.Ordinal));
        Notes.Add("Cultures after it in the file move up one place, which a campaign already saved on this world cannot follow; the save check will say so.");
        Mentions(key);
    }

    /// <summary>A new faith made as a copy of one this world has, in the same religion, with a main rite of its own. Returns its key.</summary>
    public string DuplicateFaith(string source, string name)
    {
        name = Clean(name);
        Entry("Faith", source);
        var from = Peek(FileOf("Faith", source, FaithsFile));
        var node = from.Root(source) ?? throw new ArgumentException($"{source} is not in {from.Relative}: it is written the way CK3 had faiths before 1.20 (inside its religion), which this cannot copy.");
        var faiths = Open(FaithsFile);
        string key = Fresh($"gen_faith_{Made}_", k => world.Entries.Any(e => e.Kind == "Faith" && e.Key == k));
        string Copy(Doc doc, GuiNode from)
        {
            var range = doc.File.NodeRange(from);
            string body = doc.Text.Substring(range.Start + source.Length, range.Length - source.Length);
            // The faith's own key inside its block (main_rite, the rite's faith line); its icon stays the original's art.
            return key + Regex.Replace(body, $@"\b(main_rite|faith)(\s*=\s*){Regex.Escape(source)}\b", $"$1$2{key}");
        }
        faiths.AppendRoot(Copy(from, node));
        if (Has(RitesFile) && Open(RitesFile) is { } rites && rites.Root(source) is { } rite) rites.AppendRoot(Copy(rites, rite));
        CloneLoc(source, key, name);
        Notes.Add("The new faith shares the original's holy sites, icon, tenets and doctrines until you change them.");
        return key;
    }

    /// <summary>Removes a faith this world defines, with its main rite, giving its counties and people to <paramref name="replacement"/>.</summary>
    public void DeleteFaith(string key, string replacement)
    {
        Entry("Faith", key);
        if (replacement == key) throw new ArgumentException("Choose another faith to take its place.");
        Entry("Faith", replacement, world.InheritedFaiths);
        string faithsFile = FileOf("Faith", key, FaithsFile);
        var faiths = Open(faithsFile);
        faiths.Remove(faiths.Root(key) ?? throw new ArgumentException($"{key} is not in {faithsFile}: it is written the way CK3 had faiths before 1.20, which this cannot remove."));
        if (Has(RitesFile) && Open(RitesFile) is { } rites && rites.Root(key) is { } rite) rites.Remove(rite);
        int moved = RetargetAll("history/provinces", "faith", key, replacement) + RetargetAll("history/provinces", "religion", key, replacement)
                    + RetargetAll("history/characters", "religion", key, replacement) + RetargetAll("history/characters", "faith", key, replacement);
        RetargetAll("history/provinces", "rite", key, replacement);
        if (moved > 0) Notes.Add($"{moved} counties and people now follow {world.Localized(replacement)}.");
        RemoveLoc(k => k == key || k.StartsWith(key + "_", StringComparison.Ordinal));
        Mentions(key);
    }

    /// <summary>
    /// <see cref="Retarget"/> over every file the game loads from <paramref name="folder"/> that
    /// this world may change: the mod's own (the sees, heads of faith and wilderness people live
    /// in files of their own), and inherited ones only when it copies those into the mod.
    /// </summary>
    private int RetargetAll(string folder, string key, string was, string now)
    {
        int count = 0;
        foreach (var file in world.Layers.Folder(folder))
        {
            if (!ReferenceEquals(file.Layer, world.Layers.Target) && !world.Layers.CopyInherited) continue;
            string? text = _texts.GetValueOrDefault(file.Relative) ?? world.Text(file.Relative);
            if (text is null || !text.Contains(was, StringComparison.Ordinal)) continue;
            count += Retarget(file.Relative, key, was, now);
        }
        return count;
    }

    /// <summary>Points every <c>key = was</c> line in a file, at any depth, at <paramref name="now"/>. Returns how many.</summary>
    private int Retarget(string relative, string key, string was, string now)
    {
        if (!Has(relative)) return 0;
        var doc = Open(relative);
        int count = 0;
        foreach (var line in doc.Roots.SelectMany(r => r.Descendants().Prepend(r))
                     .Where(n => !n.IsBlock && n.Key == key && n.Value is { } v && GuiNode.Unquote(v) == was))
        {
            doc.SetValue(line, line.Value!.StartsWith('"') ? $"\"{now}\"" : now);
            count++;
        }
        return count;
    }

    // --- What is left ---------------------------------------------------------------------------

    /// <summary>
    /// Notes the files that will still name <paramref name="key"/> once this change is made: text
    /// this editor does not model (generated lore, on_actions, decisions), which the game reports
    /// as errors and plays on past, and which only a hand edit or a regenerate clears.
    /// </summary>
    private void Mentions(string key)
    {
        Flush();
        var word = new Regex($@"(?<![A-Za-z0-9_]){Regex.Escape(key)}(?![A-Za-z0-9_])", RegexOptions.Compiled);
        var found = new List<string>();
        foreach (string folder in new[] { "common", "history", "events", "localization", "gui" })
        {
            string root = Path.Combine(world.DirectoryPath, folder);
            if (!Directory.Exists(root)) continue;
            foreach (string path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                if (Path.GetExtension(path).ToLowerInvariant() is not (".txt" or ".yml" or ".gui")) continue;
                string relative = Path.GetRelativePath(world.DirectoryPath, path).Replace('\\', '/');
                string text = _texts.GetValueOrDefault(relative) ?? world.Text(relative) ?? "";
                int count = word.Matches(text).Count;
                if (count > 0) found.Add($"{relative} ({count})");
            }
        }
        if (found.Count > 0)
            Notes.Add($"{key} is still named in {found.Count} file(s) this editor does not rewrite, which the game will log as errors: "
                      + string.Join(", ", found.Take(8)) + (found.Count > 8 ? $" and {found.Count - 8} more" : "") + ".");
    }
}
