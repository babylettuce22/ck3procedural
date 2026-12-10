using System.Globalization;
using System.Text.RegularExpressions;
using Ck3MapGen.GameGui;
using Ck3MapGen.Io;

namespace Ck3MapGen.Core;

public sealed class WorldField
{
    public required string Name { get; init; }
    public required string Category { get; init; }
    public required Func<string> Read { get; init; }
    public Action<string>? Write { get; init; }
    public Action? Reset { get; init; }
    public string Description { get; init; } = "";
    /// <summary>For a colour field: the top of its component range, 255 for RGB and 1 for HSV or faith colours.</summary>
    public double? ColorScale { get; init; }
    /// <summary>Whether the value is a whitespace-separated list rather than one token.</summary>
    public bool IsList { get; init; }
    /// <summary>Choices for a reference field, key and display name, or null for free text.</summary>
    public Func<IReadOnlyList<(string Key, string Label)>>? Options { get; init; }
}

public sealed class WorldEntry
{
    public required string Key { get; init; }
    public required string Kind { get; init; }
    public required string File { get; init; }
    public List<WorldField> Fields { get; } = [];
    /// <summary>For a title, its de jure liege; <see cref="LoadedWorld.MoveTitle"/> is what changes it.</summary>
    public WorldEntry? Parent { get; internal set; }
    public int ProvinceId { get; init; }
    public string Name => Fields.FirstOrDefault(f => f.Name == "Name")?.Read() ?? Key;
    public string Value(string key) => Fields.FirstOrDefault(f => f.Name == key)?.Read() ?? "";
    public WorldField? Field(string name) => Fields.FirstOrDefault(f => f.Name == name);
    public override string ToString() => $"{Name}  [{Key}]";
}

/// <summary>
/// Opens the mod as it exists, including worlds made by older builds. This never calls Generate,
/// WriteMod, a content writer, or the edit-overlay replay path. Unknown script stays on disk.
/// </summary>
public sealed class LoadedWorld
{
    private readonly Dictionary<string, EditableWorldFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (EditableWorldFile File, (int Start, int Length) Range)> _loc = [];
    private readonly Dictionary<string, List<string>> _bookmarkNames = [];
    private readonly Dictionary<string, List<(EditableWorldFile File, GuiNode Node)>> _bookmarkCharacters = [];
    public string DirectoryPath { get; }
    public List<WorldEntry> Entries { get; } = [];
    public Dictionary<string, WorldEntry> Titles { get; } = [];
    public Dictionary<int, WorldEntry> Baronies { get; } = [];
    public Dictionary<int, WorldEntry> Provinces { get; } = [];
    public Dictionary<int, int> ProvinceByRgb { get; } = [];
    public Dictionary<string, WorldEntry> Characters { get; } = [];
    public Dictionary<string, string> Holders { get; } = [];
    public Dictionary<string, string> Lieges { get; } = [];
    /// <summary>The government each title's history gives it at the start date.</summary>
    public Dictionary<string, string> Governments { get; } = [];
    public Dictionary<string, WorldEntry> Dynasties { get; } = [];
    public Dictionary<string, WorldEntry> Houses { get; } = [];
    public Dictionary<string, WorldEntry> HolySites { get; } = [];
    /// <summary>Generated arms by their owner's key — a dynasty id or a house key.</summary>
    public Dictionary<string, WorldEntry> Coats { get; } = [];
    private readonly Dictionary<string, (List<string> Male, List<string> Female)> _nameLists = [];
    public const string WildernessGovernment = "wilderness_government";
    /// <summary>
    /// The holding types a barony in an opened mod may be set to, and the ones its dropdown offers.
    ///
    /// The last two are the seats of governments no vanilla province history writes but this tool
    /// does: a horde's capital is a nomad holding and a mandala realm's is a temple citadel. They
    /// were missing here, so opening a generated mod that contained either and letting the grid
    /// round-trip that barony was rejected as an invalid holding — the value the file already held
    /// was not one the editor would accept back.
    /// </summary>
    public static readonly string[] Holdings =
    [
        "none", "castle_holding", "city_holding", "church_holding", "tribal_holding",
        "nomad_holding", "temple_citadel_holding",
    ];
    /// <summary>The start date when no bookmark names one: later than any date <see cref="DateNumber"/> accepts.</summary>
    public const string NoStartDate = "199999.12.31";
    public string StartDate { get; private set; } = NoStartDate;
    public List<string> Notes { get; } = [];
    public string? LastBackup { get; private set; }
    public IReadOnlyCollection<EditableWorldFile> Files => _files.Values;
    public IEnumerable<EditableWorldFile> ChangedFiles => Files.Where(f => f.Changed);
    public string ProvinceMapPath => Path.Combine(DirectoryPath, "map_data", "provinces.png");

    private LoadedWorld(string path) => DirectoryPath = Path.GetFullPath(path);

    /// <summary>Text some files are opened with in place of what is on disk, by full path; see <see cref="Restructure"/>.</summary>
    private IReadOnlyDictionary<string, string>? _pending;

    public static LoadedWorld Open(string path) => Open(path, null);

    private static LoadedWorld Open(string path, IReadOnlyDictionary<string, string>? pending)
    {
        if (File.Exists(path) && Path.GetFileName(path).Equals("descriptor.mod", StringComparison.OrdinalIgnoreCase))
            path = Path.GetDirectoryName(path)!;
        var world = new LoadedWorld(path) { _pending = pending };
        if (!File.Exists(Path.Combine(path, "descriptor.mod"))
            || !File.Exists(world.ProvinceMapPath)
            || !File.Exists(Path.Combine(path, "common", "landed_titles", "00_landed_titles.txt")))
            throw new IOException("Choose a generated mod folder containing descriptor.mod, map_data/provinces.png and common/landed_titles/00_landed_titles.txt.");

        world.ReadLocalisation();
        world.ReadFlavorization();
        world.ReadBookmarks();
        var titles = world.Read("common/landed_titles/00_landed_titles.txt");
        foreach (var root in titles.Script!.Roots) world.AddTitle(titles, root, null);
        world.ReadEntries("common/culture/cultures/00_generated_cultures.txt", "Culture");
        world.ReadEntries("common/religion/religion_types/00_generated_religions.txt", "Religion");
        // CK3 1.20 moved faiths out of the religion file. A world written before that still nests
        // them, which ReadEntries picks up from the religion; one written after has both files.
        if (File.Exists(Path.Combine(path, FaithTypesFile)))
        {
            world.ReadEntries(FaithTypesFile, "Faith");
            world.MirrorMainRites();
        }
        world.ReadEntries("history/characters/00_generated_characters.txt", "Character");
        world.ReadEntries("history/provinces/00_generated_provinces.txt", "Province");
        world.ReadEntries("common/dynasties/00_generated_dynasties.txt", "Dynasty");
        world.ReadEntries("common/dynasty_houses/00_generated_houses.txt", "House");
        world.ReadEntries("common/religion/holy_site_types/01_generated_holy_sites.txt", "HolySite");
        world.ReadEntries("common/coat_of_arms/coat_of_arms/00_generated_coas.txt", "CoatOfArms");
        world.ReadInheritedIdentities();
        world.ReadNameLists();
        world.ReadTitleHistory();
        world.ReadDefinition();
        // Pending files nothing above reads (a new culture's history file) are still this
        // world's to save.
        foreach (string extra in pending?.Keys ?? [])
            if (!world._files.ContainsKey(extra)) world.Read(extra, false);
        world.Notes.Add("This edits the mod's starting world, not a CK3 save. Saved edits to names, colours, culture and faith properties, rulers, arms and holy sites are recorded beside the mod and laid over it when it is generated again; the log names any edit that is not.");
        world.Notes.Add("Names embedded in historical prose and portrait DNA remain as written. Structural changes, government conversion and terrain regeneration use the normal generator workflow.");
        world.StartHistory();
        return world;
    }

    private EditableWorldFile Read(string relative, bool script = true)
    {
        string path = Path.GetFullPath(Path.Combine(DirectoryPath, relative));
        if (!_files.TryGetValue(path, out var file)) _files.Add(path, file = new(path, script, _pending?.GetValueOrDefault(path)));
        return file;
    }

    // --- Structural changes ----------------------------------------------------------------------
    //
    // Every field above is bound, when the world is opened, to a range of a file as it then was.
    // Adding or removing an entry does not fit that: there is no range for what is not there yet.
    // So a structural change is made to the files' text (Core.WorldSurgery) and the world is
    // opened again over that text, unsaved. The new world is a new object; the one it came from
    // stays as it was, and the two are linked so undo can step back across the change.

    /// <summary>The world this one was restructured from, for undo; cut loose by a save.</summary>
    public LoadedWorld? Earlier { get; private set; }

    /// <summary>The world a restructure of this one made, for redo, while this one is still as it was then.</summary>
    public LoadedWorld? Later { get; private set; }

    /// <summary>What the restructure that made this world did, or null for a world opened from disk.</summary>
    public string? RestructureLabel { get; private set; }

    /// <summary>The whole text of one of the world's files as the pending edits leave it, or null when the mod has no such file.</summary>
    public string? Text(string relative)
    {
        string path = Path.GetFullPath(Path.Combine(DirectoryPath, relative));
        if (_files.TryGetValue(path, out var file)) return file.Render();
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>
    /// This world with some files' text replaced (<paramref name="changed"/>, by path relative to
    /// the mod), opened afresh and not saved. Pending edits come along. Throws, leaving this world
    /// as it was, when the new text does not open as a world.
    /// </summary>
    public LoadedWorld Restructure(string label, IReadOnlyDictionary<string, string> changed)
    {
        Checkpoint();
        var pending = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in ChangedFiles) pending[file.Path] = file.Render();
        foreach (var (relative, text) in changed) pending[Path.GetFullPath(Path.Combine(DirectoryPath, relative))] = text;

        var next = Open(DirectoryPath, pending);
        next.RestructureLabel = label;
        next._steps[0] = next._steps[0] with { Label = label };
        next.Earlier = this;
        next.SavedAt = -1;
        Later = next;
        return next;
    }

    // --- What the structural edits ask of the model ----------------------------------------------

    private readonly List<(string Character, string Spouse, string Date)> _marriages = [];

    /// <summary>Every marriage the character history writes, on whichever partner it is written.</summary>
    public IReadOnlyList<(string Character, string Spouse, string Date)> Marriages => _marriages;

    /// <summary>Everyone a character is married to, with the date, whichever of the two the line is on.</summary>
    public IReadOnlyList<(string Spouse, string Date)> MarriagesOf(string id)
        => [.. _marriages.Where(m => m.Character == id).Select(m => (m.Spouse, m.Date)),
            .. _marriages.Where(m => m.Spouse == id).Select(m => (m.Character, m.Date))];

    public IReadOnlyList<string> SpousesOf(string id) => [.. MarriagesOf(id).Select(m => m.Spouse).Distinct()];

    /// <summary>The children the character history gives someone, oldest first.</summary>
    public IReadOnlyList<WorldEntry> ChildrenOf(string id)
        => [.. Characters.Values.Where(c => c.Value("father") == id || c.Value("mother") == id)
            .OrderBy(c => DateNumber(c.Value("Birth date")))];

    public bool IsBookmarked(string character) => _bookmarkCharacters.ContainsKey(character);

    public IReadOnlyCollection<string> LocKeys => _loc.Keys;

    /// <summary>The English localisation files of the mod, by path relative to it.</summary>
    public IReadOnlyList<string> LocFiles => [.. _loc.Values.Select(l => Relative(l.File)).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The file a loc key is in, relative to the mod, or null when the mod has no such key.</summary>
    public string? LocFile(string key) => _loc.TryGetValue(key, out var loc) ? Relative(loc.File) : null;

    private string Relative(EditableWorldFile file) => Path.GetRelativePath(DirectoryPath, file.Path).Replace('\\', '/');

    /// <summary>Whether putting the world back to its last save takes reopening it: a restructure has not been saved.</summary>
    public bool RevertNeedsReopen => Files.Any(f => f.Restructured);

    private void ReadLocalisation()
    {
        // Load ordinary English files first, then explicit replacement localizations. Duplicate
        // keys at the same precedence are ambiguous, so do not silently edit one of them.
        var seen = new Dictionary<string, bool>();
        foreach (string directory in new[] { "localization/english", "localization/english/replace", "localization/replace/english" })
        {
            string root = Path.Combine(DirectoryPath, directory);
            if (!Directory.Exists(root)) continue;
            bool replacement = directory.Contains("replace");
            foreach (string path in Directory.GetFiles(root, "*_l_english.yml").Order(StringComparer.Ordinal))
            {
                var file = Read(path, false);
                foreach (Match m in Regex.Matches(file.Original,
                             "(?m)^[ \\t]*([A-Za-z0-9_.-]+):[0-9]*[ \\t]+\"((?:\\\\.|[^\"\\\\\\r\\n])*)\""))
                {
                    string key = m.Groups[1].Value;
                    if (seen.TryGetValue(key, out bool wasReplacement) && wasReplacement == replacement)
                    {
                        _loc.Remove(key);
                        Notes.Add($"Duplicate English localization is read-only: {key}");
                        continue;
                    }
                    seen[key] = replacement;
                    _loc[key] = (file, (m.Groups[2].Index, m.Groups[2].Length));
                }
            }
        }
    }

    private void ReadBookmarks()
    {
        foreach (string directory in new[] { "common/bookmarks/bookmarks", "common/bookmarks/challenge_characters" })
        {
            string root = Path.Combine(DirectoryPath, directory);
            if (!Directory.Exists(root)) continue;
            foreach (string path in Directory.GetFiles(root, "*.txt"))
            {
                var file = Read(path);
                if (file.Script!.Roots.Select(n => n.Field("start_date")).FirstOrDefault(d => d is not null) is { } date
                    && DateNumber(date) < DateNumber(StartDate)) StartDate = date;
                foreach (var node in file.Script!.Roots.SelectMany(r => r.Descendants().Prepend(r)))
                {
                    string? id = node.Field("history_id");
                    if (id is null) continue;
                    if (!_bookmarkCharacters.TryGetValue(id, out var chars)) _bookmarkCharacters[id] = chars = [];
                    chars.Add((file, node));
                    if (node.Field("name") is not { } name) continue;
                    if (!_bookmarkNames.TryGetValue(id, out var names)) _bookmarkNames[id] = names = [];
                    names.Add(Unquote(name));
                }
            }
        }
    }

    private void AddTitle(EditableWorldFile file, GuiNode node, WorldEntry? parent)
    {
        if (!node.IsBlock || !Regex.IsMatch(node.Key, "^[bcdkeh]_")) return;
        int.TryParse(node.Field("province"), out int province);
        var entry = new WorldEntry { Key = node.Key, Kind = "Title", File = file.Path, Parent = parent, ProvinceId = province };
        if (!Titles.TryAdd(entry.Key, entry)) throw new FormatException($"Duplicate title: {entry.Key}");
        if (province > 0 && !Baronies.TryAdd(province, entry)) throw new FormatException($"Duplicate province: {province}");
        Entries.Add(entry);
        AddName(entry, node.Key);
        AddLocalisation(entry, node.Key + "_adj", "Adjective");
        AddFields(entry, file, node, "color");
        if (node.Key[0] is 'e' or 'k' or 'd' or 'h') AddFields(entry, file, node, "capital");
        if (node.Key[0] is 'e' or 'k' or 'd')
        {
            string tier = node.Key[0] switch { 'e' => "empire", 'k' => "kingdom", _ => "duchy" };
            const string applies = "This title's own word, outranking its holder's culture. Only present where the generator wrote one — an imported country that named itself.";
            AddLocalisation(entry, $"gen_flav_{node.Key}_{tier}", "Realm word", RealmWordsCategory, applies);
            AddLocalisation(entry, $"gen_flav_{node.Key}_{tier}_male", "Ruler style (male)", RealmWordsCategory, applies);
            AddLocalisation(entry, $"gen_flav_{node.Key}_{tier}_female", "Ruler style (female)", RealmWordsCategory, applies);
        }
        _titleNodes[entry] = (file, node);
        if (parent is not null && node.Key[0] is 'c' or 'd' or 'k')
        {
            _fileParent[entry] = parent;
            entry.Fields.Add(new WorldField
            {
                Name = DeJureLiege, Category = "Hierarchy",
                Description = "The title this one belongs to de jure. Changing it moves the title, with everything under it, "
                              + "to the end of the chosen title in landed_titles. Who holds what, and who answers to whom, is not changed.",
                Options = () => Titles.Values.Where(t => Rank(t.Key) == Rank(entry.Key) + 1 && _titleNodes.ContainsKey(t))
                    .Select(t => (t.Key, t.Name)).OrderBy(t => t.Name, StringComparer.CurrentCulture).ToList(),
                Read = () => entry.Parent?.Key ?? "",
                Write = value => MoveTitle(entry, value.Trim()),
                Reset = () => MoveTitle(entry, (_savedParent.GetValueOrDefault(entry) ?? _fileParent[entry]).Key),
            });
        }
        foreach (var child in node.Children) AddTitle(file, child, entry);
    }

    // --- De jure moves -------------------------------------------------------------------------

    public const string DeJureLiege = "De jure liege";

    private readonly Dictionary<WorldEntry, (EditableWorldFile File, GuiNode Node)> _titleNodes = [];

    /// <summary>Each movable title's de jure liege as the file had it when opened, and as last saved where that differs.</summary>
    private readonly Dictionary<WorldEntry, WorldEntry> _fileParent = [];
    private readonly Dictionary<WorldEntry, WorldEntry> _savedParent = [];

    private static int Rank(string title) => "bcdkeh".IndexOf(title[0]);

    /// <summary>
    /// Puts a county, duchy or kingdom under another de jure liege of the tier above. In the file
    /// the title's whole block, baronies and all, is lifted out and set down as the last child of
    /// the new liege (<see cref="EditableWorldFile.Move"/>); nothing else is rewritten. It is the
    /// de jure map only: title history, and so every realm, is left as it is.
    /// </summary>
    public void MoveTitle(WorldEntry title, string liegeKey)
    {
        if (!_fileParent.ContainsKey(title)) throw new ArgumentException($"{title.Name} cannot be moved.");
        if (title.Parent?.Key == liegeKey) return;
        if (!Titles.TryGetValue(liegeKey, out var liege) || !_titleNodes.TryGetValue(liege, out var target))
            throw new ArgumentException($"{liegeKey} is not a title in this world.");
        if (Rank(liege.Key) != Rank(title.Key) + 1)
            throw new ArgumentException(title.Key[0] switch
            {
                'c' => "A county belongs under a duchy.",
                'd' => "A duchy belongs under a kingdom.",
                _ => "A kingdom belongs under an empire.",
            });

        var (file, node) = _titleNodes[title];
        if (!ReferenceEquals(file, target.File)) throw new ArgumentException("Those titles are in different files.");
        file.Move(file.CutRange(node), ReferenceEquals(liege, _fileParent[title]) ? null : file.AppendPoint(target.Node));
        title.Parent = liege;
    }

    /// <summary>Whether <paramref name="title"/> sits under another de jure liege than the file had it under when opened.</summary>
    public bool IsMoved(WorldEntry title) => _fileParent.TryGetValue(title, out var was) && !ReferenceEquals(was, title.Parent);

    /// <summary>
    /// Vanilla cultures and faiths this world's history names without declaring — a world settled
    /// by the base game's own peoples (MapConfig.ContentSource). Offered in the culture and religion
    /// dropdowns and accepted when chosen, but never opened as entries: the game defines them, and
    /// this mod has no file of theirs to edit.
    /// </summary>
    public SortedSet<string> InheritedCultures { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> InheritedFaiths { get; } = new(StringComparer.Ordinal);

    private void ReadInheritedIdentities()
    {
        var cultures = Entries.Where(e => e.Kind == "Culture").Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        var faiths = Entries.Where(e => e.Kind == "Faith").Select(e => e.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var entry in Entries.Where(e => e.Kind is "Province" or "Character"))
        {
            if (entry.Value("culture") is { Length: > 0 } c && !cultures.Contains(c)) InheritedCultures.Add(c);
            if (entry.Value("religion") is { Length: > 0 } f && !faiths.Contains(f)) InheritedFaiths.Add(f);
        }

        if (InheritedCultures.Count + InheritedFaiths.Count > 0)
            Notes.Add($"This world is settled by {InheritedCultures.Count} vanilla cultures and {InheritedFaiths.Count} vanilla faiths. " +
                      "They can be assigned to provinces and characters, but their definitions are the base game's and are not edited here.");
    }

    private const string FaithTypesFile = "common/religion/faith_types/00_generated_faiths.txt";
    private const string RiteTypesFile = "common/religion/rite_types/00_generated_rites.txt";

    /// <summary>
    /// Keeps each generated faith's main rite in step with the faith as it is edited.
    ///
    /// ReligionWriter gives every faith one rite of the same key carrying a copy of its colour,
    /// tenets and doctrines, and in game the rite's copy is the one that counts: a rite's tenets and
    /// doctrines override its faith's, and a rite's colour is what the map draws. So an edit to the
    /// faith's field is written to the rite's too, and a reset reverts both.
    /// </summary>
    private void MirrorMainRites()
    {
        if (!File.Exists(Path.Combine(DirectoryPath, RiteTypesFile))) return;
        var file = Read(RiteTypesFile);

        foreach (var rite in file.Script!.Roots.Where(n => n.IsBlock))
        {
            if (Entries.FirstOrDefault(e => e.Kind == "Faith" && e.Key == rite.Key) is not { } faith) continue;

            // New generated faiths keep their core tenets on the main rite, with ownership
            // selection pairs. Expose the intended tenets and re-emit the whole selection on edit.
            // Old worlds with mirrored plain lists retain their existing range bindings below.
            bool riteOwnsTenets = faith.Fields.All(f => f.Name != "tenets");
            if (riteOwnsTenets) AddRiteTenets(faith, file, rite);

            foreach (string key in new[] { "color", "tenets", "doctrines" })
            {
                if (key == "tenets" && riteOwnsTenets) continue;
                int at = faith.Fields.FindIndex(f => f.Name == key);
                if (at < 0 || rite.ChildrenNamed(key).FirstOrDefault(n => n.IsBlock) is not { } mirror) continue;

                var field = faith.Fields[at];
                var range = file.ValueRange(mirror);
                faith.Fields[at] = new WorldField
                {
                    Name = field.Name, Category = field.Category, Read = field.Read,
                    Description = field.Description, ColorScale = field.ColorScale, IsList = field.IsList,
                    Options = field.Options,
                    Write = field.Write is null ? null : value =>
                    {
                        field.Write(value);
                        file.Set(range, " " + field.Read().Trim() + " ");
                    },
                    Reset = () =>
                    {
                        field.Reset?.Invoke();
                        file.RevertRange(range);
                    },
                };
            }
        }
    }

    private void AddRiteTenets(WorldEntry faith, EditableWorldFile file, GuiNode rite)
    {
        var nodes = rite.Children.Where(n => n.Key is "tenets" or "tenet_selection_pair").ToList();
        if (nodes.Count == 0) return;
        var first = file.NodeRange(nodes[0]);
        var last = file.NodeRange(nodes[^1]);
        var range = (Start: first.Start, Length: last.Start + last.Length - first.Start);
        var anchor = nodes[0];
        string ReadTenets()
        {
            var parsed = GuiParser.Parse(file.Read(range));
            return string.Join(' ', parsed.Roots.SelectMany(n => n.Key == "tenets"
                ? n.Children.SelectMany(c => c.Head)
                : new[] { n.Field("tenet")! }));
        }
        string? religionKey = Read(FaithTypesFile).Script!.Roots.FirstOrDefault(n => n.Key == faith.Key)?
            .ChildrenNamed("faith_details").FirstOrDefault()?.Field("religion");
        faith.Fields.Add(new WorldField
        {
            Name = "tenets", Category = "Properties", IsList = true,
            Options = OptionsFor(faith, "tenets", anchor), Read = ReadTenets,
            Description = "Core tenets; DLC requirements and compatible fallbacks are preserved on edit.",
            Write = value =>
            {
                if (value == ReadTenets()) return;
                if (nodes.Any(n => n.Key == "tenet_selection_pair") && MapGen.VanillaVocabulary.Current is null)
                    throw new InvalidOperationException("Load the installed CK3 vocabulary before editing DLC tenets.");
                ValidateValue(faith, "tenets", value, anchor);
                var doctrines = rite.ChildrenNamed("doctrines").Where(n => n.IsBlock)
                    .SelectMany(n => file.Read(file.ValueRange(n))
                        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    .Concat(Entries.Where(e => e.Kind == "Religion" && e.Key == religionKey)
                        .SelectMany(e => e.Fields.Where(f => f.Name == "doctrine" || f.Name.StartsWith("doctrine "))
                            .Select(f => f.Read())));
                var b = new JominiBuilder(startDepth: 1);
                Emit.TenetWriter.WriteTenets(b, faith.Key,
                    value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), doctrines);
                file.Set(range, b.ToString().Trim());
            },
            Reset = () => file.RevertRange(range),
        });
    }

    private void ReadEntries(string relative, string kind)
    {
        if (!File.Exists(Path.Combine(DirectoryPath, relative)))
        {
            Notes.Add($"Not present in this world: {relative}");
            return;
        }
        var file = Read(relative);
        foreach (var node in file.Script!.Roots.Where(n => n.IsBlock))
        {
            var entry = AddEntry(file, node, kind);
            if (kind == "Religion")
            {
                foreach (var faith in node.ChildrenNamed("faiths").SelectMany(n => n.Children).Where(n => n.IsBlock))
                    AddEntry(file, faith, "Faith");
            }
            if (kind == "Province" && int.TryParse(node.Key, out int id)) Provinces.Add(id, entry);
        }
    }

    private WorldEntry AddEntry(EditableWorldFile file, GuiNode node, string kind)
    {
        var entry = new WorldEntry { Key = node.Key, Kind = kind, File = file.Path };
        Entries.Add(entry);
        if (kind == "Character")
        {
            Characters.Add(node.Key, entry);
            if (node.Children.FirstOrDefault(n => n.Key == "name" && n.Value is not null) is { } name)
            {
                var range = file.ValueRange(name);
                entry.Fields.Add(new WorldField
                {
                    // History names a character by a loc key (cul_x, or a vanilla name key), so both
                    // the shown name and the bookmark text a rename must match are its localisation.
                    // An edit writes the plain name, which the game shows as-is.
                    Name = "Name", Category = "Identity", Read = () => Localized(Unquote(file.Read(range))),
                    Write = value =>
                    {
                        ValidateName(value);
                        string old = Localized(Unquote(file.Read(range)));
                        file.Set(range, Quote(value));
                        foreach (string key in _bookmarkNames.GetValueOrDefault(node.Key) ?? [])
                            if (_loc.TryGetValue(key, out var loc))
                            {
                                string text = loc.File.Read(loc.Range);
                                if (text == old || text.StartsWith(old + " ", StringComparison.Ordinal))
                                    loc.File.Set(loc.Range, value + text[old.Length..]);
                            }
                    },
                    Description = "Character and matching bookmark display names. Historical prose and portrait DNA are preserved."
                    ,Reset = () =>
                    {
                        file.RevertRange(range);
                        foreach (string key in _bookmarkNames.GetValueOrDefault(node.Key) ?? [])
                            if (_loc.TryGetValue(key, out var loc)) loc.File.RevertRange(loc.Range);
                    }
                });
            }
            AddFields(entry, file, node, "martial", "prowess", "diplomacy", "intrigue", "stewardship", "learning", "trait");
            // Religion and culture can also appear on bookmark companions; update those exact
            // references when a character is edited, without rebuilding the cast or its portraits.
            AddFields(entry, file, node, "culture", "religion");
            foreach (var date in node.Children.Where(n => n.IsBlock && DateNumber(n.Key) > 0))
                foreach (var spouse in date.Children.Where(n => !n.IsBlock && n.Value is not null && n.Key.Contains("spouse") && !n.Key.StartsWith("remove")))
                    _marriages.Add((node.Key, spouse.Value!, date.Key));
            foreach (var date in node.Children.Where(n => n.IsBlock && (n.Field("birth") == "yes" || n.Field("death") == "yes")))
                entry.Fields.Add(new WorldField { Name = date.Field("birth") == "yes" ? "Birth date" : "Death date", Category = "History", Read = () => date.Key });
            AddStanding(entry, file, node);
        }
        else if (kind == "Province") AddFields(entry, file, node, "culture", "religion", "faith", "holding", "special_district_slot", "special_building_slot", "special_building");
        else if (kind is "Dynasty" or "House")
        {
            (kind == "Dynasty" ? Dynasties : Houses).Add(node.Key, entry);
            AddLocalisation(entry, Unquote(node.Field("name") ?? ""), "Name", description:
                "The family name shown in game — one English localization line, which a dynasty and its main house share.");
        }
        else if (kind == "HolySite")
        {
            HolySites.Add(node.Key, entry);
            AddFields(entry, file, node, "county");
        }
        else if (kind == "CoatOfArms")
        {
            Coats.Add(node.Key, entry);
            AddFields(entry, file, node, "pattern", "color1", "color2");
            var emblems = node.ChildrenNamed("colored_emblem").Where(n => n.IsBlock).ToList();
            for (int i = 0; i < emblems.Count; i++)
                AddPrefixedFields(entry, file, emblems[i], i == 0 ? "emblem " : $"emblem {i + 1} ", "texture", "color1");
        }
        else
        {
            AddName(entry, node.Key);
            AddLocalisation(entry, node.Key + "_adj", "Adjective");
            AddLocalisation(entry, node.Key + "_desc", "Description");
            AddFields(entry, file, node, "color", "ethos", "martial_custom", "head_determination", "traditions",
                "clothing_gfx", "unit_gfx", "building_gfx", "coa_gfx", "doctrine", "icon", "holy_site");

            // A 1.20 faith: its colour and icon sit under faith_details, its tenets, doctrines and
            // holy sites in lists of their own.
            if (node.ChildrenNamed("faith_details").FirstOrDefault(n => n.IsBlock) is { } details)
            {
                AddFields(entry, file, details, "color", "icon");
                AddFields(entry, file, node, "tenets", "doctrines", "eminent_holy_sites", "holy_sites");
            }
            if (kind == "Culture") AddCultureWords(entry);
        }
        // Read-only information keeps historical relations and identities inspectable without
        // pretending that changing one foreign key is a safe structural edit.
        foreach (var child in node.Children.Where(n => !n.IsBlock && n.Value is not null))
        {
            if (entry.Fields.Any(f => f.Name == child.Key || f.Name.StartsWith(child.Key + " ")) || child.Key == "name") continue;
            entry.Fields.Add(new WorldField { Name = child.Key, Category = "References", Read = () => Unquote(child.Value!) });
        }
        return entry;
    }

    private void ReadTitleHistory()
    {
        const string relative = "history/titles/00_generated_titles.txt";
        if (!File.Exists(Path.Combine(DirectoryPath, relative))) return;
        var file = Read(relative);
        foreach (var node in file.Script!.Roots)
        {
            if (!Titles.TryGetValue(node.Key, out var entry)) continue;
            var dates = node.Children.Where(n => n.IsBlock && DateNumber(n.Key) is > 0
                && DateNumber(n.Key) <= DateNumber(StartDate)).OrderBy(n => DateNumber(n.Key)).ToList();
            string? holder = dates.Select(n => n.Field("holder")).LastOrDefault(v => v is not null);
            if (holder is not null && holder != "0")
            {
                Holders[node.Key] = holder;
                entry.Fields.Add(new WorldField { Name = "Holder", Category = "References",
                    Read = () => Characters.TryGetValue(holder, out var character) ? character.ToString() : holder });
            }
            string? government = dates.Select(n => n.Field("government")).LastOrDefault(v => v is not null);
            if (government is not null)
            {
                Governments[node.Key] = government;
                entry.Fields.Add(new WorldField { Name = "Government", Category = "References", Read = () => government });
            }
            string? liege = dates.Select(n => n.Field("liege")).LastOrDefault(v => v is not null);
            if (liege is not null && liege != "0") Lieges[node.Key] = liege;
            // CK3 1.21 renamed development to prosperity, same scale; a world written before it
            // still carries the old line. The field keeps its "Development" name for the editor.
            if (dates.SelectMany(d => d.ChildrenNamed("change_prosperity_level").Concat(d.ChildrenNamed("change_development_level")))
                    .LastOrDefault(n => !n.IsBlock && n.Value is not null) is { } level)
                AddLeaf(entry, file, level, "Development", "Development", Range(0, 100),
                    "The county's prosperity (development before CK3 1.21) at the start date — the change_prosperity_level line in its title history.");
        }
    }

    // --- Leaves inside date and effect blocks ------------------------------------------------------

    /// <summary>A validator for a whole number in a closed range; null means the value is fine.</summary>
    private static Func<string, string?> Range(int min, int max)
        => value => int.TryParse(value.Trim(), out int n) && n >= min && n <= max ? null : $"Use a whole number between {min} and {max}.";

    /// <summary>One editable leaf anywhere in a block, by exact source range, the way the flat fields are.</summary>
    private static void AddLeaf(WorldEntry entry, EditableWorldFile file, GuiNode leaf, string name, string category,
        Func<string, string?> validate, string description)
    {
        var range = file.ValueRange(leaf);
        entry.Fields.Add(new WorldField
        {
            Name = name, Category = category, Description = description,
            Read = () => file.Read(range),
            Write = value =>
            {
                if (validate(value) is { } problem) throw new ArgumentException(problem);
                file.Set(range, value.Trim());
            },
            Reset = () => file.RevertRange(range),
        });
    }

    /// <summary>
    /// The purse and standing the generator grants at the start date: ordinary leaves inside the
    /// dated <c>effect</c> block of the character — gold, prestige, dread, legitimacy, lifestyle
    /// perk points, and dynasty prestige one block further in. Edited in place like a skill.
    /// </summary>
    private static void AddStanding(WorldEntry entry, EditableWorldFile file, GuiNode character)
    {
        const string category = "Standing";
        foreach (var date in character.Children.Where(n => n.IsBlock && DateNumber(n.Key) > 0))
            foreach (var effect in date.ChildrenNamed("effect").Where(n => n.IsBlock))
            {
                foreach (var leaf in effect.Children.Where(n => !n.IsBlock && n.Value is not null))
                {
                    if (entry.Fields.Any(f => f.Category == category && f.Name == Label(leaf.Key))) continue;
                    switch (leaf.Key)
                    {
                        case "add_gold": AddLeaf(entry, file, leaf, "Gold", category, Range(0, 100000), "Starting gold, granted on the start date."); break;
                        case "add_prestige": AddLeaf(entry, file, leaf, "Prestige", category, Range(0, 1000000), "Starting prestige. Vanilla's levels sit at 1000, 2000, 5000, 10000, 25000."); break;
                        case "add_piety": AddLeaf(entry, file, leaf, "Piety", category, Range(0, 1000000), "Starting piety."); break;
                        case "add_dread": AddLeaf(entry, file, leaf, "Dread", category, Range(0, 100), "Starting dread."); break;
                        case "add_legitimacy":
                            AddLeaf(entry, file, leaf, "Legitimacy", category,
                                v => Regex.IsMatch(v.Trim(), "^legitimacy_level_[0-9]+$") ? null : "Use a legitimacy_level_N script value.",
                                "A legitimacy script value granted at the start date."); break;
                        default:
                            if (Regex.Match(leaf.Key, "^add_([a-z]+)_lifestyle_perk_points$") is { Success: true } m)
                                AddLeaf(entry, file, leaf, Label(leaf.Key), category, Range(0, 12),
                                    $"Lifestyle perk points granted at game start in the {m.Groups[1].Value} tree, on top of what vanilla auto-assigns for age.");
                            break;
                    }
                }
                foreach (var dynasty in effect.ChildrenNamed("dynasty").Where(n => n.IsBlock))
                    foreach (var leaf in dynasty.ChildrenNamed("add_dynasty_prestige").Where(n => !n.IsBlock && n.Value is not null))
                        if (!entry.Fields.Any(f => f.Name == "Dynasty prestige"))
                            AddLeaf(entry, file, leaf, "Dynasty prestige", category, Range(0, 1000000), "Starting dynasty prestige (renown). Only paid out to an independent ruler.");
            }

        static string Label(string key) => Regex.Match(key, "^add_([a-z]+)_lifestyle_perk_points$") is { Success: true } m
            ? $"Perk points ({m.Groups[1].Value})" : key;
    }

    // --- Name lists ---------------------------------------------------------------------------------

    private void ReadNameLists()
    {
        const string relative = "common/culture/name_lists/00_generated_name_lists.txt";
        if (!File.Exists(Path.Combine(DirectoryPath, relative))) return;
        var file = Read(relative);
        foreach (var node in file.Script!.Roots.Where(n => n.IsBlock))
            _nameLists[node.Key] = (Tokens(node, "male_names"), Tokens(node, "female_names"));

        List<string> Tokens(GuiNode list, string key)
            => list.ChildrenNamed(key).Where(n => n.IsBlock)
                .SelectMany(n => Regex.Replace(file.Read(file.ValueRange(n)), "#[^\\r\\n]*", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .Select(Unquote).ToList();
    }

    /// <summary>The given names a culture draws from, localized, for one sex; empty when the mod carries no list for it.</summary>
    public IReadOnlyList<string> Names(string culture, bool female)
    {
        var entry = Entries.FirstOrDefault(e => e.Kind == "Culture" && e.Key == culture);
        if (entry is null || !_nameLists.TryGetValue(entry.Value("name_list"), out var lists)) return [];
        var keys = female ? lists.Female : lists.Male;
        return keys.Select(k => Localized(k)).Where(n => !n.StartsWith("cul_") && n.Length > 0).ToList();
    }

    internal static int DateNumber(string date)
    {
        var parts = date.Split('.');
        return parts.Length == 3 && int.TryParse(parts[0], out int y) && int.TryParse(parts[1], out int m)
            // Generated worlds can start well past year 9999 (Ondrerol opens in 15532); the cap
            // only keeps y * 10000 inside an int.
            && int.TryParse(parts[2], out int d) && y > 0 && y < 200000 && m is >= 1 and <= 12 && d is >= 1 and <= 31
                ? y * 10000 + m * 100 + d : 0;
    }

    private void AddName(WorldEntry entry, string key) => AddLocalisation(entry, key, "Name");
    private void AddLocalisation(WorldEntry entry, string key, string label, string category = "Identity",
        string description = "English localization. Other text is preserved, including names embedded in historical prose.")
    {
        if (!_loc.TryGetValue(key, out var loc)) return;
        entry.Fields.Add(new WorldField
        {
            Name = label, Category = category, Read = () => loc.File.Read(loc.Range),
            Write = value => { ValidateName(value); loc.File.Set(loc.Range, value); },
            Reset = () => loc.File.RevertRange(loc.Range),
            Description = description,
        });
    }

    // --- Realm words ----------------------------------------------------------------------------
    //
    // TitleTierWriter gives a culture its own word for each rank of realm and for the holders, per
    // government, and an imported country its own word for its title. Both are flavorization
    // entries whose keys are localisation keys: gen_flav_<culture>_<variant>_<tier>[_male|_female]
    // and gen_flav_<title>_<tier>[_male|_female]. The words themselves are ordinary English loc,
    // so they edit like a name; the flavorization file is read only to say which governments a
    // variant applies to, and to resolve what a title renders as.

    private static readonly (string Tier, string Realm, string Male, string Female)[] Ranks =
    [
        ("empire", "Empire word", "Emperor", "Empress"),
        ("kingdom", "Kingdom word", "King", "Queen"),
        ("duchy", "Duchy word", "Duke", "Duchess"),
    ];
    private readonly Dictionary<string, List<string>> _flavorGovernments = [];
    public const string RealmWordsCategory = "Realm titles";

    private void ReadFlavorization()
    {
        const string relative = "common/flavorization/zz_generated_flavorization.txt";
        if (!File.Exists(Path.Combine(DirectoryPath, relative))) return;
        var file = Read(relative);
        foreach (var node in file.Script!.Roots.Where(n => n.IsBlock && n.Key.StartsWith("gen_flav_")))
        {
            string prefix = Regex.Replace(node.Key, "_(?:empire|kingdom|duchy)(?:_male|_female)?$", "");
            if (node.ChildrenNamed("governments").FirstOrDefault(g => g.IsBlock) is not { } governments) continue;
            _flavorGovernments[prefix] = Regex.Replace(file.Read(file.ValueRange(governments)), "#[^\\r\\n]*", "")
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(g => g.Replace("_government", "")).ToList();
        }
    }

    /// <summary>
    /// The governments one flavorization variant covers (<c>gen_flav_&lt;culture&gt;_&lt;n&gt;</c>), without
    /// their <c>_government</c> suffix; empty when the file names none for it.
    /// </summary>
    public IReadOnlyList<string> FlavorGovernments(string prefix)
        => _flavorGovernments.GetValueOrDefault(prefix) ?? [];

    private void AddRealmWords(WorldEntry entry, string prefix, string? suffix, string applies)
    {
        foreach (var (tier, realm, male, female) in Ranks)
        {
            AddLocalisation(entry, $"{prefix}_{tier}", realm + suffix, RealmWordsCategory,
                $"This {tier}'s word for itself — Tsardom, League, Prelacy — in place of vanilla's. {applies}");
            AddLocalisation(entry, $"{prefix}_{tier}_male", male + suffix, RealmWordsCategory,
                $"What a man holding a {tier} is called. {applies}");
            AddLocalisation(entry, $"{prefix}_{tier}_female", female + suffix, RealmWordsCategory,
                $"What a woman holding a {tier} is called. {applies}");
        }
    }

    /// <summary>A culture's vocabularies, one per variant the writer emitted, with the governments each covers.</summary>
    private void AddCultureWords(WorldEntry culture)
    {
        for (int variant = 0; ; variant++)
        {
            string prefix = $"gen_flav_{culture.Key}_{variant}";
            if (!Ranks.Any(r => _loc.ContainsKey($"{prefix}_{r.Tier}") || _loc.ContainsKey($"{prefix}_{r.Tier}_male"))) break;
            var governments = _flavorGovernments.GetValueOrDefault(prefix);
            string applies = governments is { Count: > 0 }
                ? $"Applies to this culture's {string.Join(", ", governments)} realms, by the top liege's culture."
                : "Applies to this culture's realms, by the top liege's culture.";
            AddRealmWords(culture, prefix, variant == 0 ? null : $" (variant {variant + 1})", applies);
        }
    }

    /// <summary>The words a culture uses for realms of this government, or null for vanilla's own.</summary>
    public (string Realm, string Male, string Female)? CultureWords(string culture, string government, string tier)
    {
        string rank = tier switch { "e" => "empire", "k" => "kingdom", "d" => "duchy", _ => "" };
        if (rank.Length == 0) return null;
        for (int variant = 0; variant < 16; variant++)
        {
            string prefix = $"gen_flav_{culture}_{variant}";
            if (!_loc.ContainsKey($"{prefix}_{rank}") && !_loc.ContainsKey($"{prefix}_{rank}_male")) continue;
            if (_flavorGovernments.GetValueOrDefault(prefix) is { Count: > 0 } governments
                && !governments.Contains(government.Replace("_government", ""))) continue;
            return (Word($"{prefix}_{rank}"), Word($"{prefix}_{rank}_male"), Word($"{prefix}_{rank}_female"));
        }
        return null;
        string Word(string key) => _loc.TryGetValue(key, out var loc) ? loc.File.Read(loc.Range) : "";
    }

    /// <summary>A title's own word for itself, written for imported countries, or null when it takes its culture's.</summary>
    public (string Realm, string Male, string Female)? TitleWords(string title, string tier)
    {
        string rank = tier switch { "e" => "empire", "k" => "kingdom", "d" => "duchy", _ => "" };
        string prefix = $"gen_flav_{title}";
        if (rank.Length == 0 || !_loc.ContainsKey($"{prefix}_{rank}")) return null;
        return (Localized($"{prefix}_{rank}"), Word($"{prefix}_{rank}_male"), Word($"{prefix}_{rank}_female"));
        string Word(string key) => _loc.TryGetValue(key, out var loc) ? loc.File.Read(loc.Range) : "";
    }

    private void AddFields(WorldEntry entry, EditableWorldFile file, GuiNode parent, params string[] keys)
        => AddPrefixedFields(entry, file, parent, "", keys);

    // A distinct name on purpose: with the same name, a one-key call such as AddFields(…, "color")
    // bound to this overload with "color" as the prefix and no keys, and every such field vanished.
    private void AddPrefixedFields(WorldEntry entry, EditableWorldFile file, GuiNode parent, string prefix, params string[] keys)
    {
        foreach (string key in keys)
        {
            var nodes = parent.ChildrenNamed(key).ToList();
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (!node.IsBlock && node.Value is null) continue;
                var range = file.ValueRange(node);
                bool quoted = !node.IsBlock && node.Value is { Length: >= 2 } v && v[0] == '"' && v[^1] == '"';
                string ReadValue() => node.IsBlock
                    ? string.Join(" ", Regex.Replace(file.Read(range), "#[^\\r\\n]*", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    : Unquote(file.Read(range));
                // A province's faith is written `faith =` since CK3 1.20 and `religion =` before it;
                // either way the world knows the field as "religion", which is what every view and
                // inspector asks for.
                string role = key == "faith" ? "religion" : key;
                entry.Fields.Add(new WorldField
                {
                    Name = prefix + (nodes.Count == 1 ? role : $"{role} {i + 1}"), Category = "Properties",
                    ColorScale = key == "color" ? (entry.Kind == "Faith" || node.Head.Contains("hsv") ? 1 : 255) : null,
                    IsList = node.IsBlock,
                    Options = OptionsFor(entry, role, node),
                    Read = ReadValue,
                    Write = value =>
                    {
                        if (value == ReadValue()) return;
                        ValidateValue(entry, role, value, node);
                        file.Set(range, node.IsBlock ? " " + value.Trim() + " " : quoted ? Quote(value.Trim()) : value.Trim());
                        // A province seated in a rite follows the rite, not the faith line, so the
                        // rite moves with it: to the new faith's main rite, which a generated faith
                        // keys the same as itself. A vanilla faith's rite is not known here.
                        if (ProvinceRite(entry, key, parent) is { } rite && Entries.Any(e => e.Kind == "Faith" && e.Key == value.Trim()))
                            file.Set(file.ValueRange(rite), value.Trim());
                        if (entry.Kind == "Character" && key is "culture" or "religion")
                            foreach (var bookmark in _bookmarkCharacters.GetValueOrDefault(entry.Key) ?? [])
                                if (bookmark.Node.Children.FirstOrDefault(n => n.Key == key && n.Value is not null) is { } field)
                                    bookmark.File.Set(bookmark.File.ValueRange(field), value.Trim());
                    },
                    Description = key == "color" ? "Three color components in the file's original RGB or HSV scale."
                        : "Existing CK3 keys; whitespace separates a list. Only this field is changed.",
                    Reset = () =>
                    {
                        file.RevertRange(range);
                        if (ProvinceRite(entry, key, parent) is { } rite) file.RevertRange(file.ValueRange(rite));
                        if (entry.Kind == "Character" && key is "culture" or "religion")
                            foreach (var bookmark in _bookmarkCharacters.GetValueOrDefault(entry.Key) ?? [])
                                if (bookmark.Node.Children.FirstOrDefault(n => n.Key == key && n.Value is not null) is { } field)
                                    bookmark.File.RevertRange(bookmark.File.ValueRange(field));
                    }
                });
            }
        }
    }

    /// <summary>The <c>rite</c> line beside a province's <c>faith</c> line, when this is that field and there is one.</summary>
    private static GuiNode? ProvinceRite(WorldEntry entry, string key, GuiNode parent)
        => entry.Kind == "Province" && key == "faith"
            ? parent.ChildrenNamed("rite").FirstOrDefault(n => !n.IsBlock && n.Value is not null)
            : null;

    /// <summary>
    /// The dropdown a field offers: this world's own keys for references into it, the generator's
    /// verified heraldry for arms, and the vanilla vocabulary — harvested from the game folder when
    /// the mod was opened — for the pillars, looks, doctrines and icons a culture or faith carries.
    /// Read at dropdown time, so a vocabulary harvested after the open still counts.
    /// </summary>
    private Func<IReadOnlyList<(string Key, string Label)>>? OptionsFor(WorldEntry entry, string key, GuiNode node)
    {
        static List<(string, string)> Plain(IEnumerable<string> keys) => keys.Select(k => (k, k)).ToList();
        List<(string, string)> Kind(string kind) => Entries.Where(e => e.Kind == kind).Select(e => (e.Key, e.Name)).ToList();
        List<(string, string)> Counties(WorldEntry? under) => Titles.Values
            .Where(t => t.Key.StartsWith("c_") && (under is null || IsUnder(t, under))).Select(t => (t.Key, t.Name)).ToList();
        var vocabulary = () => MapGen.VanillaVocabulary.Current;
        return key switch
        {
            "culture" => () => [.. Kind("Culture"), .. InheritedCultures.Select(k => (k, k + " (vanilla)"))],
            "religion" => () => [.. Kind("Faith"), .. InheritedFaiths.Select(k => (k, k + " (vanilla)"))],
            "holding" => () => Plain(Holdings),
            "county" => () => Counties(null),
            "capital" => () => Counties(entry),
            "holy_site" => () => Kind("HolySite"),
            "pattern" => () => Plain(Emit.CoatOfArmsWriter.Patterns),
            "texture" => () => Plain(Emit.CoatOfArmsWriter.Emblems),
            "color1" or "color2" when entry.Kind == "CoatOfArms" => () => Plain(Emit.CoatOfArmsWriter.Colors),
            "ethos" => () => Plain(vocabulary()?.Ethos ?? []),
            "martial_custom" => () => Plain(vocabulary()?.MartialCustoms ?? []),
            "head_determination" => () => Plain(vocabulary()?.HeadDeterminations ?? []),
            "clothing_gfx" => () => Plain(Looks(l => l.ClothingGfx)),
            "unit_gfx" => () => Plain(Looks(l => l.UnitGfx)),
            "building_gfx" => () => Plain(Looks(l => l.BuildingGfx)),
            "coa_gfx" => () => Plain(Looks(l => l.CoaGfx)),
            "icon" => () => Plain(vocabulary()?.FaithIcons ?? []),
            "tenets" => () => Plain(vocabulary()?.Tenets ?? []),
            "doctrines" => () => Plain(vocabulary()?.DoctrineGroups.Values.SelectMany(d => d) ?? []),
            "holy_sites" or "eminent_holy_sites" => () => Kind("HolySite"),
            "doctrine" => () => Plain(Unquote(node.Value ?? "").StartsWith("tenet_")
                ? vocabulary()?.Tenets ?? []
                : vocabulary()?.DoctrineGroups.Values.SelectMany(d => d) ?? []),
            _ => null,
        };
        IEnumerable<string> Looks(Func<MapGen.VanillaVocabulary.Look, string> pick)
            => (vocabulary()?.Looks ?? []).Select(pick).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().Order(StringComparer.Ordinal);
    }

    private static bool IsUnder(WorldEntry title, WorldEntry ancestor)
    {
        for (var p = title.Parent; p is not null; p = p.Parent) if (ReferenceEquals(p, ancestor)) return true;
        return false;
    }

    private void ValidateValue(WorldEntry entry, string key, string value, GuiNode node)
    {
        string kind = entry.Kind;
        if (key == "color")
        {
            var pieces = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            double max = kind == "Faith" || node.Head.Contains("hsv") ? 1 : 255;
            if (pieces.Length != 3 || pieces.Any(p => !double.TryParse(p, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d) || d < 0 || d > max))
                throw new ArgumentException($"Use three numbers between 0 and {max}.");
        }
        else if (key is "martial" or "prowess" or "diplomacy" or "intrigue" or "stewardship" or "learning")
        {
            if (!int.TryParse(value, out int skill) || skill < 0 || skill > 100)
                throw new ArgumentException("Use a skill between 0 and 100.");
        }
        else
        {
            if (!Regex.IsMatch(value.Trim(), node.IsBlock ? "^[A-Za-z0-9_.-]+(?:\\s+[A-Za-z0-9_.-]+)*$" : "^[A-Za-z0-9_.-]+$"))
                throw new ArgumentException("Use CK3 identifiers, without quotes or script punctuation.");
            if (key is "culture" or "religion")
            {
                string referencedKind = key == "culture" ? "Culture" : "Faith";
                var inherited = key == "culture" ? InheritedCultures : InheritedFaiths;
                if (!Entries.Any(e => e.Kind == referencedKind && e.Key == value.Trim()) && !inherited.Contains(value.Trim())
                    && value.Trim() != Unquote(node.Value ?? ""))
                    throw new ArgumentException($"Choose a {referencedKind.ToLowerInvariant()} defined in this world.");
            }
            if (key == "holding" && !Holdings.Contains(value.Trim()))
                throw new ArgumentException(
                    $"Use one of: {string.Join(", ", Holdings)}. A holding has to match the "
                    + "government its county's ruler holds, which the generator converts as a set.");
            if (key is "county" or "capital")
            {
                if (!Titles.TryGetValue(value.Trim(), out var county) || !county.Key.StartsWith("c_"))
                    throw new ArgumentException("Choose a county defined in this world.");
                if (key == "capital" && !IsUnder(county, entry))
                    throw new ArgumentException($"The capital has to be a county inside {entry.Name}.");
            }
            if (key == "holy_site" && !HolySites.ContainsKey(value.Trim()))
                throw new ArgumentException("Choose a holy site defined in this world.");
            if (key is "pattern" or "texture" && !value.Trim().EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use a .dds texture name from gfx/coat_of_arms.");
        }
    }

    private void ReadDefinition()
    {
        string path = Path.Combine(DirectoryPath, "map_data", "definition.csv");
        foreach (string line in File.ReadLines(path))
        {
            var p = line.TrimStart('\uFEFF').Split(';');
            if (p.Length < 4 || !int.TryParse(p[0], out int id) || id < 1
                || !byte.TryParse(p[1], out byte r) || !byte.TryParse(p[2], out byte g) || !byte.TryParse(p[3], out byte b)) continue;
            if (!ProvinceByRgb.TryAdd((r << 16) | (g << 8) | b, id))
                throw new FormatException($"Duplicate province color in definition.csv at province {id}.");
        }
    }

    public string Localized(string key) => _loc.TryGetValue(key, out var loc) ? loc.File.Read(loc.Range) : key;
    public void Revert()
    {
        foreach (var file in Files) file.Revert();
        // The files are back at their last save, and so is the de jure tree.
        foreach (var (title, parent) in _fileParent) title.Parent = _savedParent.GetValueOrDefault(title) ?? parent;
    }

    /// <summary>
    /// What saving the pending edits would do to campaigns already saved on this world
    /// (<see cref="SaveSurface"/>): the files on disk against the files as they would be written.
    /// </summary>
    public SaveVerdict SaveCheck()
    {
        var pending = ChangedFiles.ToDictionary(f => Path.GetRelativePath(DirectoryPath, f.Path), f => f.Render(), StringComparer.OrdinalIgnoreCase);
        return SaveSurface.Read(DirectoryPath).Against(SaveSurface.Read(DirectoryPath, pending));
    }

    /// <summary>
    /// Whether the pending edits include any that a campaign in progress never sees, because its
    /// save holds its own copy: a de jure move, or anything in the history files (a county's
    /// culture, faith and holdings, who holds what). Names and colours do reach a running campaign.
    /// </summary>
    public bool PendingNewGamesOnly
        => _fileParent.Any(p => !ReferenceEquals(p.Key.Parent, _savedParent.GetValueOrDefault(p.Key) ?? p.Value))
           || ChangedFiles.Any(f => Path.GetRelativePath(DirectoryPath, f.Path).Replace('\\', '/')
               .StartsWith("history/", StringComparison.OrdinalIgnoreCase));

    /// <summary>All preflight checks precede writes. Backups live outside the mod. Each replacement
    /// is atomic; failure rolls already committed files back and leaves edits pending.</summary>
    public int Save(string? backupRoot = null)
    {
        var changes = ChangedFiles.Select(f => (File: f, Bytes: f.Bytes())).ToList();
        if (changes.Count == 0) return 0;
        foreach (var file in Files)
        {
            if (file.IsNew)
            {
                if (File.Exists(file.Path)) throw new IOException($"Created outside the editor: {file.Path}. Reopen the world to load the current files; nothing was saved.");
                continue;
            }
            if (!File.Exists(file.Path) || !File.ReadAllBytes(file.Path).AsSpan().SequenceEqual(file.SavedBytes))
                throw new IOException($"Changed outside the editor: {file.Path}. Reopen the world to load the current files; nothing was saved.");
        }
        foreach (var change in changes.Where(c => c.File.Script is not null))
            _ = GuiParser.Parse(System.Text.Encoding.UTF8.GetString(change.Bytes), change.File.Path);

        string backup = Path.Combine(backupRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ck3MapGen", "WorldBackups"),
            Path.GetFileName(DirectoryPath.TrimEnd(Path.DirectorySeparatorChar)), DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
        using var tracked = ModManifest.Track(DirectoryPath);
        var staged = new List<(EditableWorldFile File, byte[] Bytes, string Temp)>();
        var committed = new List<EditableWorldFile>();
        try
        {
            foreach (var change in changes)
            {
                if (!change.File.IsNew)
                {
                    string copy = Path.Combine(backup, Path.GetRelativePath(DirectoryPath, change.File.Path));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.WriteAllBytes(copy, change.File.SavedBytes);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(change.File.Path)!);
                string temp = change.File.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                staged.Add((change.File, change.Bytes, temp));
                File.WriteAllBytes(temp, change.Bytes);
            }
            foreach (var change in staged)
            {
                if (change.File.IsNew)
                {
                    File.Move(change.Temp, change.File.Path);
                    committed.Add(change.File);
                    continue;
                }
                // Recheck immediately before replacement as well as during preflight.
                if (!File.ReadAllBytes(change.File.Path).AsSpan().SequenceEqual(change.File.SavedBytes))
                    throw new IOException($"Changed while saving: {change.File.Path}");
                File.Replace(change.Temp, change.File.Path, null);
                committed.Add(change.File);
            }
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            foreach (var file in committed)
                try
                {
                    if (file.IsNew) File.Delete(file.Path);
                    else File.WriteAllBytes(file.Path, file.SavedBytes);
                }
                catch (Exception rollback) { errors.Add(rollback); }
            if (errors.Count > 1) throw new AggregateException($"Save failed; restore originals from {backup}", errors);
            throw;
        }
        finally
        {
            foreach (var change in staged)
                if (File.Exists(change.Temp)) File.Delete(change.Temp);
        }
        foreach (var change in changes) change.File.Accept(change.Bytes);
        foreach (var (title, parent) in _fileParent)
            if (ReferenceEquals(title.Parent, parent)) _savedParent.Remove(title);
            else _savedParent[title] = title.Parent!;
        LastBackup = backup;
        Checkpoint();
        SavedAt = HistoryAt;
        // The worlds on either side of a restructure still hold the files as they were on disk
        // before this save, so they can no longer be saved from: undo stops here.
        if (Earlier is not null) Earlier.Later = null;
        Earlier = null;
        Later = null;
        return changes.Count;
    }

    // --- Undo and redo ---------------------------------------------------------------------------
    //
    // A step is the whole state of the edits after one thing the user did: every file's edit table
    // and the de jure parents that moves changed. Edits are small against the files they are made
    // to, so keeping the lot per step costs little and makes undo a restore rather than an inverse
    // of each kind of edit. Nothing inside the model knows when "one thing" ends (a brush stroke
    // is hundreds of writes), so whoever drives it calls Checkpoint when it has.

    private sealed record Step(string Label, Dictionary<EditableWorldFile, EditableWorldFile.State> Files, Dictionary<WorldEntry, WorldEntry> Parents);

    private const int MostSteps = 300;
    private readonly List<Step> _steps = [];
    private (WorldEntry Entry, WorldField Field)[] _watched = [];
    private string[] _values = [];

    /// <summary>What each step did, oldest first; the first is the world as opened.</summary>
    public IReadOnlyList<string> History => [.. _steps.Select(s => s.Label)];

    /// <summary>The step the world is at. Steps after it are what Redo would bring back.</summary>
    public int HistoryAt { get; private set; }

    /// <summary>The step the files on disk are at, or -1 when that step has been lost off the end of the list.</summary>
    public int SavedAt { get; private set; }

    public bool CanUndo => HistoryAt > 0;
    public bool CanRedo => HistoryAt < _steps.Count - 1;

    private void StartHistory()
    {
        _watched = [.. Entries.SelectMany(e => e.Fields.Select(f => (e, f)))];
        _values = ReadWatched();
        _steps.Add(Capture("Opened"));
    }

    private string[] ReadWatched()
    {
        var values = new string[_watched.Length];
        for (int i = 0; i < values.Length; i++)
        {
            // A field that cannot be read just now (a reference an edit left dangling) is one
            // the description does without.
            try { values[i] = _watched[i].Field.Read(); }
            catch { values[i] = ""; }
        }
        return values;
    }

    private Step Capture(string label) => new(label,
        Files.Select(f => (File: f, State: f.Capture())).Where(f => !ReferenceEquals(f.State, EditableWorldFile.State.None))
            .ToDictionary(f => f.File, f => f.State),
        _fileParent.Where(p => !ReferenceEquals(p.Key.Parent, p.Value)).ToDictionary(p => p.Key, p => p.Key.Parent!));

    private bool At(Step step) => Files.All(f => f.Is(step.Files.GetValueOrDefault(f, EditableWorldFile.State.None)));

    /// <summary>
    /// Ends a step: if anything has changed since the last one, records the world as it now is,
    /// under <paramref name="label"/> or a description worked out from what changed, and forgets
    /// whatever had been undone. Returns whether there was anything to record.
    /// </summary>
    public bool Checkpoint(string? label = null)
    {
        if (At(_steps[HistoryAt])) return false;
        string[] now = ReadWatched();
        label ??= Describe(now);
        _values = now;
        _steps.RemoveRange(HistoryAt + 1, _steps.Count - HistoryAt - 1);
        Later = null;   // a new edit here is another future than the restructure that was undone
        if (SavedAt > HistoryAt) SavedAt = -1;
        _steps.Add(Capture(label));
        HistoryAt++;
        if (_steps.Count > MostSteps)
        {
            _steps.RemoveAt(0);
            HistoryAt--;
            SavedAt = Math.Max(-1, SavedAt - 1);
        }
        return true;
    }

    // Anything not yet checkpointed becomes a step first, so undoing lands on the state before
    // it and it can still be come back to.
    public bool Undo() { Checkpoint(); return GoTo(HistoryAt - 1); }
    public bool Redo() => !Checkpoint() && GoTo(HistoryAt + 1);

    /// <summary>Puts the world at a step of <see cref="History"/>.</summary>
    public bool GoTo(int step)
    {
        if (step < 0 || step >= _steps.Count || step == HistoryAt) return false;
        var to = _steps[step];
        foreach (var file in Files) file.Restore(to.Files.GetValueOrDefault(file, EditableWorldFile.State.None));
        foreach (var (title, parent) in _fileParent) title.Parent = to.Parents.GetValueOrDefault(title, parent);
        HistoryAt = step;
        _values = ReadWatched();
        return true;
    }

    /// <summary>What changed between the last step and now, in a line.</summary>
    private string Describe(string[] now)
    {
        var changed = new List<int>();
        for (int i = 0; i < now.Length; i++)
            if (now[i] != _values[i]) changed.Add(i);
        if (changed.Count == 0) return "Edit";
        if (changed.Count == 1)
        {
            var (entry, field) = _watched[changed[0]];
            string value = now[changed[0]].ReplaceLineEndings(" ");
            if (value.Length > 28) value = value[..27] + "…";
            return $"{Clip(entry.Name)}: {field.Name} → {(value.Length == 0 ? "(none)" : value)}";
        }
        var entries = changed.Select(i => _watched[i].Entry).Distinct().ToList();
        var fields = changed.Select(i => _watched[i].Field.Name).Distinct().ToList();
        string what = fields.Count == 1 ? char.ToUpperInvariant(fields[0][0]) + fields[0][1..] : $"{changed.Count} values";
        if (entries.Count == 1) return $"{Clip(entries[0].Name)}: {what}";
        string kind = entries.Select(e => e.Kind).Distinct().Count() == 1 ? entries[0].Kind.ToLowerInvariant() : "thing";
        return $"{what} on {entries.Count} {(kind.EndsWith('y') ? kind[..^1] + "ies" : kind + "s")}";

        static string Clip(string name) => name.Length > 24 ? name[..23] + "…" : name;
    }

    private static string Unquote(string value) => value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
    private static string Quote(string value) => "\"" + value + "\"";
    private static void ValidateName(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(['"', '\\', '\r', '\n', '\0']) >= 0)
            throw new ArgumentException("Enter text without quotes, backslashes or line breaks.");
    }
}
