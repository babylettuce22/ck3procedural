using System.Globalization;
using System.Text.RegularExpressions;
using Ck3MapGen.Core;
using Ck3MapGen.Emit;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// Records what the loaded-world editor changed into the mod's <see cref="EditOverlay"/>, so an
/// edit made to an opened mod survives the next time that mod is generated, the same as one made
/// in the session that wrote it.
///
/// The loaded editor works on files and knows nothing of the generated objects the overlay is
/// replayed onto, so this is a translation by field: a title's <c>color</c> line is
/// <see cref="TitleEdit.Color"/>, a character's <c>martial</c> is a skill in
/// <see cref="RulerEdit.Skills"/>. A field with no place in the overlay is counted and named
/// instead of dropped quietly — a province's culture, a title's adjective — so the save can say
/// what a regenerate will not bring back.
///
/// It compares against the values the world was opened with, which is why it has to be made at
/// open, before anything is edited. The overlay beside the mod at that moment is the base: every
/// save writes that base with the whole session's changes laid over it, so an edit put back
/// before a later save leaves nothing behind.
///
/// The name guard of a new entry is the name the world was opened with. That is the generated
/// name unless the mod was renamed by hand, or by an editor older than this, in which case the
/// replay finds no such name and reports the edit as missed.
/// </summary>
public sealed class LoadedEditCarry
{
    /// <param name="Carried">Changed values now in the overlay.</param>
    /// <param name="Left">Changed values the overlay has no place for, counted by what they are.</param>
    public sealed record Outcome(EditOverlay Overlay, int Carried, IReadOnlyDictionary<string, int> Left)
    {
        public int LeftCount => Left.Values.Sum();

        public string Summary
        {
            get
            {
                string carried = Carried == 0
                    ? "no edit here is one a regenerate can carry over"
                    : $"{Carried} edited value{(Carried == 1 ? "" : "s")} recorded in {EditOverlay.FileName} and will be laid over this mod when it is generated again";
                if (LeftCount == 0) return carried;
                return $"{carried}; {LeftCount} will not carry over ({string.Join(", ", Left.Select(p => $"{p.Value} {p.Key}"))})";
            }
        }
    }

    private static readonly string[] Skills = ["martial", "prowess", "diplomacy", "intrigue", "stewardship", "learning"];

    private readonly LoadedWorld _world;
    private readonly Dictionary<WorldField, string> _opened = new(ReferenceEqualityComparer.Instance);
    private readonly string? _base;

    /// <param name="earlier">
    /// The carry of the world this one was restructured from. The fields are new objects, but a
    /// value edited before the restructure is still an edit: what it was opened with comes from
    /// there, matched by entry and field name, and so does the base overlay.
    /// </param>
    public LoadedEditCarry(LoadedWorld world, LoadedEditCarry? earlier = null)
    {
        _world = world;
        var before = earlier?.OpenedByName();
        foreach (var entry in world.Entries)
            foreach (var field in entry.Fields)
                if (field.Write is not null)
                    _opened[field] = before is not null && before.TryGetValue((entry.Kind, entry.Key, field.Name), out string? was) ? was : field.Read();

        if (earlier is not null) { _base = earlier._base; return; }
        string path = Path.Combine(world.DirectoryPath, EditOverlay.FileName);
        if (File.Exists(path)) _base = File.ReadAllText(path);
    }

    private Dictionary<(string Kind, string Key, string Field), string> OpenedByName()
    {
        var result = new Dictionary<(string, string, string), string>();
        foreach (var entry in _world.Entries)
            foreach (var field in entry.Fields)
                if (_opened.TryGetValue(field, out string? was)) result.TryAdd((entry.Kind, entry.Key, field.Name), was);
        return result;
    }

    /// <summary>
    /// Writes the overlay beside the mod. Null, and nothing written, for a folder this tool has no
    /// generation record in: there is no generate to carry the edits into, and the folder is not
    /// ours to add files to.
    /// </summary>
    public Outcome? Record()
    {
        if (!RunLog.WroteFolder(_world.DirectoryPath)) return null;

        var outcome = Collect();
        if (outcome.Overlay.Count > 0)
            outcome.Overlay.Save(Path.Combine(_world.DirectoryPath, EditOverlay.FileName));
        return outcome;
    }

    /// <summary>The base overlay with everything changed since the world was opened laid over it.</summary>
    public Outcome Collect()
    {
        var overlay = (_base is null ? null : EditOverlay.Parse(_base)) ?? new EditOverlay();
        var left = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var holders = _world.Holders.Values.ToHashSet(StringComparer.Ordinal);
        int carried = 0;

        foreach (var entry in _world.Entries)
        {
            var changed = entry.Fields.Where(f => _opened.TryGetValue(f, out string? was) && f.Read() != was).ToList();
            if (changed.Count == 0) continue;

            string? Text(string name) => entry.Field(name)?.Read();
            void Leave(WorldField field, string? what = null)
            {
                string label = what ?? $"{Kind(entry.Kind)} {Base(field.Name).ToLowerInvariant()}";
                left[label] = left.GetValueOrDefault(label) + 1;
            }

            switch (entry.Kind)
            {
                case "Title":
                {
                    TitleEdit Edit() => overlay.Titles.TryGetValue(entry.Key, out var e) ? e : overlay.Titles[entry.Key] = new TitleEdit();
                    bool words = false;
                    foreach (var field in changed)
                    {
                        string value = field.Read();
                        if (field.Category == LoadedWorld.RealmWordsCategory) words = true;
                        else if (field.Name == "Name") { Edit().Name = value; carried++; }
                        else if (field.Name == "color" && field.ColorScale == 255 && Ints(value) is { } rgb) { Edit().Color = rgb; carried++; }
                        else if (field.Name == "capital") { Edit().Capital = value; carried++; }
                        else if (field.Name == LoadedWorld.DeJureLiege) { Edit().Liege = value; carried++; }
                        else if (field.Name == "Development" && int.TryParse(value, out int level)) { Edit().Development = level; carried++; }
                        else Leave(field);
                    }
                    if (words)
                    {
                        Edit().Words = new TitleWords(Text("Realm word"), Text("Ruler style (male)"), Text("Ruler style (female)"));
                        carried++;
                    }
                    break;
                }

                case "Culture":
                {
                    CultureEdit Edit() => overlay.Cultures.TryGetValue(entry.Key, out var e) ? e
                        : overlay.Cultures[entry.Key] = new CultureEdit { Generated = OpenedName(entry) };
                    var words = new List<WorldField>();
                    foreach (var field in changed)
                    {
                        string value = field.Read();
                        if (field.Category == LoadedWorld.RealmWordsCategory) { words.Add(field); continue; }
                        switch (field.Name)
                        {
                            case "Name": Edit().Name = value; break;
                            case "color" when field.ColorScale == 255 && Ints(value) is { } rgb: Edit().Color = rgb; break;
                            case "ethos": Edit().Ethos = value; break;
                            case "martial_custom": Edit().MartialCustom = value; break;
                            case "head_determination": Edit().HeadDetermination = value; break;
                            case "traditions": Edit().Traditions = Tokens(value); break;
                            case "coa_gfx": Edit().CoaGfx = value; break;
                            case "building_gfx": Edit().BuildingGfx = value; break;
                            case "clothing_gfx": Edit().ClothingGfx = value; break;
                            case "unit_gfx": Edit().UnitGfx = value; break;
                            default: Leave(field); continue;
                        }
                        carried++;
                    }
                    if (words.Count > 0)
                    {
                        if (RealmWords(entry) is { } vocabularies) { Edit().RealmWords = vocabularies; carried += words.Count; }
                        else foreach (var field in words) Leave(field, "culture realm word");
                    }
                    break;
                }

                case "Faith":
                {
                    FaithEdit Edit() => overlay.Faiths.TryGetValue(entry.Key, out var e) ? e
                        : overlay.Faiths[entry.Key] = new FaithEdit { Generated = OpenedName(entry) };
                    foreach (var field in changed)
                    {
                        string value = field.Read();
                        switch (field.Name)
                        {
                            case "Name": Edit().Name = value; break;
                            case "color" when Doubles(value) is { } rgb: Edit().Color = rgb; break;
                            case "icon": Edit().Icon = value; break;
                            case "tenets": Edit().Tenets = Tokens(value); break;
                            default: Leave(field); continue;
                        }
                        carried++;
                    }
                    break;
                }

                case "Religion":
                    foreach (var field in changed)
                    {
                        if (field.Name != "Name") { Leave(field); continue; }
                        var edit = overlay.Religions.TryGetValue(entry.Key, out var e) ? e
                            : overlay.Religions[entry.Key] = new ReligionEdit { Generated = OpenedName(entry) };
                        edit.Name = field.Read();
                        carried++;
                    }
                    break;

                case "HolySite":
                    foreach (var field in changed)
                    {
                        if (field.Name != "county") { Leave(field); continue; }
                        overlay.HolySites[entry.Key] = field.Read();
                        carried++;
                    }
                    break;

                case "Character":
                {
                    // The overlay is replayed onto rulers; a consort or a child is generated under
                    // an id that says nothing about who they are, so there is nothing to match.
                    if (!holders.Contains(entry.Key))
                    {
                        foreach (var field in changed) Leave(field, "value on a character who holds no title");
                        break;
                    }

                    RulerEdit Edit() => overlay.Rulers.TryGetValue(entry.Key, out var e) ? e
                        : overlay.Rulers[entry.Key] = new RulerEdit { Generated = OpenedName(entry) };
                    bool traits = false;
                    foreach (var field in changed)
                    {
                        string value = field.Read();
                        if (Base(field.Name) == "trait") { traits = true; continue; }
                        bool number = int.TryParse(value, out int n);
                        if (field.Name == "Name") Edit().Name = value;
                        else if (field.Name == "Gold" && number) Edit().Gold = n;
                        else if (field.Name == "Prestige" && number) Edit().Prestige = n;
                        else if (field.Name == "Dynasty prestige" && number) Edit().Renown = n;
                        else if (field.Name == "Dread" && number) Edit().Dread = n;
                        else if (field.Name == "Legitimacy") Edit().Legitimacy = value;
                        else if (Skills.Contains(field.Name) && number) (Edit().Skills ??= [])[field.Name] = n;
                        else { Leave(field); continue; }
                        carried++;
                    }
                    if (traits)
                    {
                        var fields = entry.Fields.Where(f => Base(f.Name) == "trait").ToList();
                        var now = fields.Select(f => f.Read()).ToList();
                        var was = fields.Select(f => _opened.GetValueOrDefault(f, f.Read())).ToList();
                        var added = now.Except(was).ToList();
                        var removed = was.Except(now).ToList();

                        // Laid over what the base already says: a trait given in an earlier session
                        // and taken away in this one is neither.
                        var edit = Edit();
                        var give = (edit.TraitsAdded ?? []).Except(removed).Union(added).ToList();
                        var take = (edit.TraitsRemoved ?? []).Except(added).Union(removed).ToList();
                        edit.TraitsAdded = give.Count > 0 ? give : null;
                        edit.TraitsRemoved = take.Count > 0 ? take : null;
                        carried += added.Count + removed.Count;
                    }
                    break;
                }

                case "Dynasty" or "House":
                    foreach (var field in changed)
                    {
                        if (field.Name != "Name") { Leave(field); continue; }
                        var names = entry.Kind == "Dynasty" ? overlay.Dynasties : overlay.Houses;
                        names[entry.Key] = new NameEdit
                        {
                            Generated = names.TryGetValue(entry.Key, out var e) ? e.Generated : OpenedName(entry),
                            Name = field.Read(),
                        };
                        carried++;
                    }
                    break;

                case "Province":
                {
                    if (!int.TryParse(entry.Key, out int id))
                    {
                        foreach (var field in changed) Leave(field);
                        break;
                    }

                    var edit = overlay.Provinces.GetValueOrDefault(id) ?? new ProvinceEdit(null, null);
                    int landed = 0;
                    bool special = false;
                    foreach (var field in changed)
                    {
                        string value = field.Read();
                        switch (field.Name)
                        {
                            case "special_building_slot" or "special_building": special = true; continue;
                            case "culture": edit = edit with { Culture = value, CultureName = GeneratedName(overlay, "Culture", value) }; break;
                            case "religion": edit = edit with { Faith = value, FaithName = GeneratedName(overlay, "Faith", value) }; break;
                            case "holding": edit = edit with { Holding = value }; break;
                            default: Leave(field); continue;
                        }
                        landed++;
                    }
                    if (special)
                    {
                        edit = edit with { SpecialSlot = Text("special_building_slot"), SpecialBuilding = Text("special_building") };
                        landed++;
                    }
                    if (landed > 0)
                    {
                        overlay.Provinces[id] = edit with { Barony = _world.Baronies.GetValueOrDefault(id)?.Key ?? edit.Barony };
                        carried += landed;
                    }
                    break;
                }

                case "CoatOfArms":
                {
                    CoatPartEdit Edit() => overlay.CoatParts.TryGetValue(entry.Key, out var e) ? e : overlay.CoatParts[entry.Key] = new CoatPartEdit();
                    foreach (var field in changed)
                    {
                        string value = field.Read();
                        switch (field.Name)
                        {
                            case "pattern": Edit().Pattern = value; break;
                            case "color1": Edit().Color1 = value; break;
                            case "color2": Edit().Color2 = value; break;
                            case "emblem texture": Edit().Emblem = value; break;
                            case "emblem color1": Edit().EmblemColor = value; break;
                            default: Leave(field); continue;
                        }
                        carried++;
                    }
                    break;
                }

                // One made in the editor is a structural edit, which a regenerate does not bring back.
                case "Regiment" when LoadedWorld.IsMadeRegiment(entry.Key):
                    foreach (var field in changed) Leave(field, "value on a regiment made in the editor");
                    break;

                case "Regiment" when LoadedWorld.IsGeneratedRegiment(entry.Key):
                {
                    RegimentEdit Edit() => overlay.Regiments.TryGetValue(entry.Key, out var e) ? e
                        : overlay.Regiments[entry.Key] = new RegimentEdit { Generated = OpenedName(entry) };
                    foreach (var field in changed)
                    {
                        string value = field.Read().Trim();
                        bool whole = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n);
                        bool number = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d);
                        switch (field.Name)
                        {
                            case "Name": Edit().Name = value; break;
                            case "Flavour": Edit().Flavor = value; break;
                            case "Damage" when whole: Edit().Damage = n; break;
                            case "Toughness" when whole: Edit().Toughness = n; break;
                            case "Pursuit" when whole: Edit().Pursuit = n; break;
                            case "Screen" when whole: Edit().Screen = n; break;
                            case "Siege value" when number: Edit().SiegeValue = d; break;
                            case "Stack" when whole: Edit().Stack = n; break;
                            case "Buy cost" when whole: Edit().BuyCost = n; break;
                            case "Upkeep at peace" when number: Edit().LowMaintenance = d; break;
                            case "Upkeep raised" when number: Edit().HighMaintenance = d; break;
                            case "Provision cost" when whole: Edit().ProvisionCost = n; break;
                            case "Illustration": Edit().Illustration = value; break;
                            case "Icon": Edit().Icon = value; break;
                            case "Terrain": Edit().TerrainBonus = RegimentTables.ToModel(RegimentTables.Terrain, value); break;
                            case "Winter": Edit().WinterBonus = RegimentTables.ToModel(RegimentTables.Winter, value); break;
                            case "Counters": Edit().Counters = RegimentTables.ParseWeights(value).ToDictionary(c => c.Key, c => c.Weight, StringComparer.Ordinal); break;
                            default: Leave(field); continue;
                        }
                        carried++;
                    }
                    break;
                }

                default:
                    foreach (var field in changed) Leave(field);
                    break;
            }
        }

        return new Outcome(overlay, carried, left);
    }

    /// <summary>
    /// A culture's words as the generator holds them: one vocabulary per government, read from
    /// every variant on disk and the governments each covers. Null when a variant names no
    /// government, which is a file this cannot turn back into that shape.
    /// </summary>
    private Dictionary<string, TitleVocabulary>? RealmWords(WorldEntry culture)
    {
        var plain = TitleVocabulary.Plain;
        var result = new Dictionary<string, TitleVocabulary>();

        for (int variant = 0; ; variant++)
        {
            string suffix = variant == 0 ? "" : $" (variant {variant + 1})";
            string?[] words =
            [
                Word("Empire word"), Word("Kingdom word"), Word("Duchy word"),
                Word("Emperor"), Word("Empress"), Word("King"), Word("Queen"), Word("Duke"), Word("Duchess"),
            ];
            if (words.All(w => w is null)) break;

            var governments = _world.FlavorGovernments($"gen_flav_{culture.Key}_{variant}")
                .Where(TitleTierWriter.Governments.Contains).ToList();
            if (governments.Count == 0) return null;

            var vocabulary = new TitleVocabulary(
                words[0] ?? plain.Empire, words[1] ?? plain.Kingdom, words[2] ?? plain.Duchy,
                words[3] ?? plain.Emperor, words[4] ?? plain.Empress,
                words[5] ?? plain.King, words[6] ?? plain.Queen,
                words[7] ?? plain.Duke, words[8] ?? plain.Duchess);
            foreach (string government in governments) result[government] = vocabulary;

            string? Word(string name) => culture.Field(name + suffix)?.Read();
        }

        return result;
    }

    /// <summary>
    /// The name a culture or faith of this world was generated with, as far as the files and the
    /// overlay can say: the overlay's own guard if it has been edited, else the name at open. Null
    /// for one the base game defines, which this world's files do not name.
    /// </summary>
    private string? GeneratedName(EditOverlay overlay, string kind, string key)
    {
        if (kind == "Culture" && overlay.Cultures.TryGetValue(key, out var culture)) return culture.Generated;
        if (kind == "Faith" && overlay.Faiths.TryGetValue(key, out var faith)) return faith.Generated;
        return _world.Entries.FirstOrDefault(e => e.Kind == kind && e.Key == key) is { } entry && entry.Field("Name") is not null
            ? OpenedName(entry) : null;
    }

    private string OpenedName(WorldEntry entry)
        => entry.Field("Name") is { } name && _opened.TryGetValue(name, out string? was) ? was : entry.Name;

    /// <summary>A numbered field's own name: <c>trait 2</c> is a <c>trait</c>.</summary>
    private static string Base(string name) => Regex.Replace(name, " [0-9]+$", "");

    private static string Kind(string kind) => kind switch
    {
        "CoatOfArms" => "coat of arms",
        "HolySite" => "holy site",
        _ => kind.ToLowerInvariant(),
    };

    private static List<string> Tokens(string value)
        => [.. value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];

    private static int[]? Ints(string value)
    {
        var parts = Tokens(value);
        var numbers = new int[parts.Count];
        for (int i = 0; i < parts.Count; i++)
            if (!int.TryParse(parts[i], out numbers[i]) || numbers[i] is < 0 or > 255) return null;
        return numbers.Length == 3 ? numbers : null;
    }

    private static double[]? Doubles(string value)
    {
        var parts = Tokens(value);
        var numbers = new double[parts.Count];
        for (int i = 0; i < parts.Count; i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i])) return null;
        return numbers.Length == 3 ? numbers : null;
    }
}
