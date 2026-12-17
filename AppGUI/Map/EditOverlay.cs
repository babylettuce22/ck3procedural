using System.Text.Json;
using System.Text.Json.Serialization;
using Ck3MapGen.Emit;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// Every edit made to a world, as values keyed by what they were made to, so they can be laid
/// back over the next world generated — the thing that lets a user tune twenty cultures, nudge a
/// slider, and not start again.
///
/// Only <em>touched</em> fields are recorded. A whole-object snapshot would, on re-application, put
/// back every editable value including the ones the user never looked at, and a regenerate that
/// legitimately changed a culture's traditions would have them silently overwritten with the old
/// ones. Absent means untouched, everywhere here.
///
/// Matching is by key <em>and</em> generated name. Title keys carry the generated name already
/// (<c>k_gen_ryalos_12</c>), but culture, faith and ruler keys are plain indices
/// (<c>gen_culture_3</c>, <c>gen_char_117</c>) that exist in every world, so on a different seed
/// they would land on strangers. Requiring the fresh object to have been generated with the same
/// name makes re-application exact when the world is the same and inert when it is not — and a
/// setting that does not disturb naming still carries everything across.
///
/// Saved as <c>proctool_edits.json</c> in the mod folder, so a mod written again tomorrow under the
/// same name gets its edits back too. The heightmap identity is kept so a file from another world
/// is never applied.
/// </summary>
public sealed class EditOverlay
{
    public const string FileName = "proctool_edits.json";

    /// <summary>Which heightmap the edits were made against — a provider's <c>Detail</c>.</summary>
    public string? Heightmap { get; set; }

    public Dictionary<string, TitleEdit> Titles { get; set; } = [];
    public Dictionary<string, CultureEdit> Cultures { get; set; } = [];
    public Dictionary<string, FaithEdit> Faiths { get; set; } = [];
    public Dictionary<string, ReligionEdit> Religions { get; set; } = [];

    /// <summary>Keyed by the character's history id, which is the seat county's index.</summary>
    public Dictionary<string, RulerEdit> Rulers { get; set; } = [];

    /// <summary>
    /// A realm put on a different government, keyed by the county its ruler is seated in — a title
    /// key, so it carries the generated name and needs no guard of its own.
    ///
    /// The realm rather than the county: replaying it re-resolves who that seat's vassals are in
    /// the new world and applies the government across all of them, the same as making the change
    /// by hand. A seed that reshuffled who holds what therefore lands the edit on the realm that
    /// grew there instead, which is the same bargain every other entry here makes.
    /// </summary>
    public Dictionary<string, string> Governments { get; set; } = [];

    /// <summary>Renamed dynasties and houses, by id and key; the generated name rides along as the guard.</summary>
    public Dictionary<string, NameEdit> Dynasties { get; set; } = [];
    public Dictionary<string, NameEdit> Houses { get; set; } = [];

    /// <summary>A barony's special building slot and building, by province id.</summary>
    public Dictionary<int, ProvinceEdit> Provinces { get; set; } = [];

    /// <summary>Arms changed on a dynasty or house, whole, by its key.</summary>
    public Dictionary<string, CoatOfArmsWriter.Coat> Coats { get; set; } = [];

    // --- Recorded by the loaded-world editor ---------------------------------------------------
    //
    // An opened mod is files, not generated objects, so an edit made there cannot always be put in
    // the shapes above: nothing on disk says which slot of a faith a holy site fills, and a coat's
    // charges are not parsed back. These two say the same things by what the files do know. Once
    // replayed onto a generated world they are ordinary edits, and are saved again in the shapes
    // above (see <see cref="LoadedEditCarry"/>).

    /// <summary>A holy site moved to another county: site key to county key.</summary>
    public Dictionary<string, string> HolySites { get; set; } = [];

    /// <summary>The handles on a dynasty's or house's arms that were changed, by its key.</summary>
    public Dictionary<string, CoatPartEdit> CoatParts { get; set; } = [];

    /// <summary>A generated men-at-arms regiment's touched fields, by its key (gen_maa_h3, gen_maa_c12).</summary>
    public Dictionary<string, RegimentEdit> Regiments { get; set; } = [];

    [JsonIgnore]
    public int Count => Titles.Count + Cultures.Count + Faiths.Count + Religions.Count
                      + Rulers.Count + Governments.Count + Dynasties.Count + Houses.Count
                      + Provinces.Count + Coats.Count + HolySites.Count + CoatParts.Count
                      + Regiments.Count;

    /// <summary>
    /// Adds every entry of <paramref name="other"/> this overlay has nothing under the same key
    /// for. How edits that found no object in the current world stay in the file beside the ones
    /// that did.
    /// </summary>
    public void Fill(EditOverlay other)
    {
        static void Add<TKey, TValue>(Dictionary<TKey, TValue> into, Dictionary<TKey, TValue> from) where TKey : notnull
        {
            foreach (var (key, value) in from) into.TryAdd(key, value);
        }

        Add(Titles, other.Titles);
        Add(Cultures, other.Cultures);
        Add(Faiths, other.Faiths);
        Add(Religions, other.Religions);
        Add(Rulers, other.Rulers);
        Add(Governments, other.Governments);
        Add(Dynasties, other.Dynasties);
        Add(Houses, other.Houses);
        Add(Provinces, other.Provinces);
        Add(Coats, other.Coats);
        Add(HolySites, other.HolySites);
        Add(CoatParts, other.CoatParts);
        Add(Regiments, other.Regiments);
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public void Save(string path) => File.WriteAllText(path, ToJson());

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The overlay <paramref name="json"/> holds, or null if it is not one.</summary>
    public static EditOverlay? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<EditOverlay>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The overlay at <paramref name="path"/>, or null if there is none or it is unreadable.</summary>
    public static EditOverlay? Load(string path)
        => File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
}

/// <summary>A saved edit that found nothing to land on: what kind of thing, its key, what the edit was, and why not.</summary>
public sealed record EditMiss(string Kind, string Key, string What, string Why)
{
    public override string ToString() => $"{Kind} {Key}{(What.Length > 0 ? $" ({What})" : "")}: {Why}";
}

/// <summary>
/// A regiment's touched fields. Its key is a position in the roster (the third heritage, the
/// twelfth culture), so a reshuffled world can put another regiment under it: the generated name
/// rides along as the guard, as a culture's does. Flavour is kept without its <c>#F … #!</c> markup.
/// </summary>
public sealed class RegimentEdit
{
    public required string Generated { get; set; }
    public string? Name { get; set; }
    public string? Flavor { get; set; }
    public int? Damage { get; set; }
    public int? Toughness { get; set; }
    public int? Pursuit { get; set; }
    public int? Screen { get; set; }
    public double? SiegeValue { get; set; }
    public int? Stack { get; set; }
    public int? BuyCost { get; set; }
    public double? LowMaintenance { get; set; }
    public double? HighMaintenance { get; set; }
    public int? ProvisionCost { get; set; }
    public string? Illustration { get; set; }
    public string? Icon { get; set; }
    /// <summary>The whole table when it was touched, an empty one meaning none: terrain → stat → change.</summary>
    public Dictionary<string, Dictionary<string, int>>? TerrainBonus { get; set; }
    /// <summary>normal_winter / harsh_winter → stat → change, whole when touched.</summary>
    public Dictionary<string, Dictionary<string, int>>? WinterBonus { get; set; }
    /// <summary>Unit type → weight, whole when touched.</summary>
    public Dictionary<string, double>? Counters { get; set; }
}

/// <summary>A title's touched fields. The key already names the generated title, so no guard.</summary>
public sealed class TitleEdit
{
    public string? Name { get; set; }
    public int[]? Color { get; set; }

    /// <summary>Present when any of the three was touched; they are edited as one.</summary>
    public TitleWords? Words { get; set; }

    /// <summary>A county's start-date development level.</summary>
    public int? Development { get; set; }

    /// <summary>The county key a duchy or above was given as its de jure capital.</summary>
    public string? Capital { get; set; }

    /// <summary>The title a county, duchy or kingdom was moved under de jure, by key.</summary>
    public string? Liege { get; set; }
}

public sealed record TitleWords(string? Form, string? Holder, string? HolderFemale);

public sealed class NameEdit
{
    public required string Generated { get; set; }
    public required string Name { get; set; }
}

/// <summary>Empty strings clear a line; null leaves it as generated.</summary>
public sealed record ProvinceEdit(string? SpecialSlot, string? SpecialBuilding)
{
    // Who lives in a barony and what stands there, which only the loaded-world editor changes
    // province by province. Null leaves the generated value. A province id says nothing about
    // where it is and a culture key nothing about who, so each rides with a guard: the barony's
    // title key, which carries its generated name, and the generated name of the culture or faith.

    /// <summary>The barony's title key when the edit was made; another barony under this id is a miss.</summary>
    public string? Barony { get; init; }

    public string? Culture { get; init; }
    public string? CultureName { get; init; }
    public string? Faith { get; init; }
    public string? FaithName { get; init; }
    public string? Holding { get; init; }
}

public sealed class CultureEdit
{
    /// <summary>The name the culture was generated with — the guard against a stranger's key.</summary>
    public required string Generated { get; set; }

    public string? Name { get; set; }
    public int[]? Color { get; set; }
    public string? Ethos { get; set; }
    public string? MartialCustom { get; set; }
    public string? HeadDetermination { get; set; }
    public List<string>? Traditions { get; set; }
    public string? CoaGfx { get; set; }
    public string? BuildingGfx { get; set; }
    public string? ClothingGfx { get; set; }
    public string? UnitGfx { get; set; }
    public Dictionary<string, TitleVocabulary>? RealmWords { get; set; }

    /// <summary>
    /// The vanilla ethnicity this culture was moved onto, if it was — the choice, not the genes it
    /// produced. Replaying the choice redraws the hair and eye variants, which is what makes the
    /// edit portable; the genes themselves come off an Rng and could not be replayed.
    /// </summary>
    public string? Ethnicity { get; set; }
}

public sealed class FaithEdit
{
    public required string Generated { get; set; }

    public string? Name { get; set; }
    public double[]? Color { get; set; }
    public string? Icon { get; set; }
    public List<string>? Tenets { get; set; }

    /// <summary>The county key of each holy site, in slot order, when any was moved.</summary>
    public List<string>? HolySites { get; set; }
}

public sealed class ReligionEdit
{
    public required string Generated { get; set; }
    public string? Name { get; set; }
    public List<string>? Virtues { get; set; }
    public List<string>? Sins { get; set; }
}

public sealed class RulerEdit
{
    public required string Generated { get; set; }

    public string? Name { get; set; }
    public bool? Female { get; set; }
    public int? BirthYear { get; set; }

    /// <summary>The whole profile when any of it was touched: the inspector edits it by <c>with</c>.</summary>
    public RulerProfile? Profile { get; set; }

    public int? Gold { get; set; }
    public int? Prestige { get; set; }
    public int? Renown { get; set; }

    // The loaded-world editor's record of a profile edit. It reads single lines of the character
    // file, never a whole RulerProfile, so it records the values that moved and they are laid over
    // whatever profile the ruler is generated with — after Profile, when a file carries both.

    /// <summary>Skills by their history key: martial, prowess, diplomacy, intrigue, stewardship, learning.</summary>
    public Dictionary<string, int>? Skills { get; set; }

    /// <summary>
    /// Traits given and taken away, not the list: the character file's list also holds the trait
    /// that carries the race's look, which is the world's to decide and not part of the profile.
    /// </summary>
    public List<string>? TraitsAdded { get; set; }
    public List<string>? TraitsRemoved { get; set; }

    public int? Dread { get; set; }
    public string? Legitimacy { get; set; }
}

/// <summary>The inspector's handles on a coat of arms; null leaves that part as it was rolled.</summary>
public sealed class CoatPartEdit
{
    public string? Pattern { get; set; }
    public string? Color1 { get; set; }
    public string? Color2 { get; set; }
    public string? Emblem { get; set; }
    public string? EmblemColor { get; set; }
}
