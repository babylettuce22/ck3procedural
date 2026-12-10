using System.Security.Cryptography;
using System.Text;

namespace Ck3MapGen.MapGen;

/// <summary>
/// An applied history's wars, truces and claims, resolved to the seats of the start date's rulers —
/// what <see cref="PrehistoryMap.Build"/> writes in place of the ones it would invent. See
/// <see cref="AppliedHistory.DiplomacyFor"/>.
/// </summary>
public sealed record SimDiplomacy(
    List<SimDiplomacy.OngoingWar> Wars,
    List<(Title A, Title B, int Days)> Truces,
    List<(Title Claimant, Title Target, int RemainingYears)> Claims,
    List<SimDiplomacy.HouseFeud>? Feuds = null,
    List<SimDiplomacy.Alliance>? Alliances = null,
    bool? WarsSimulated = null)
{
    /// <summary>A war under way on the start date, by the seats of its two sides and the county fought from.</summary>
    public sealed record OngoingWar(Title Attacker, Title Defender, Title Target, int Started, double Score, string Name,
        List<Title>? AttackingAllies = null, List<Title>? DefendingAllies = null);

    public sealed record Alliance(Title A, Title B, int Since, int Until, string Reason);

    /// <summary>A house relation the history left, by the seats of the two houses' heads. See <see cref="AppliedHistory.Feud"/>.</summary>
    public sealed record HouseFeud(Title A, Title B, string Level, int Since, string? Cause, string? CauseTitle, int CauseYear);

    /// <summary>
    /// Whether the history carried wars, truces or claims, which replace the starting wars the
    /// prehistory would invent. A history with feuds and no wars keeps the invented wars, as one
    /// saved before feuds did.
    /// </summary>
    public bool CarriesWars => WarsSimulated == true || Wars.Count > 0 || Truces.Count > 0 || Claims.Count > 0;
}

/// <summary>
/// The realms as the History workspace left them in some year, to be written as the world's start
/// in place of the realms the formation grew.
///
/// Holds no <see cref="Title"/> or <see cref="Culture"/> objects, only indices and keys. A write
/// regenerates the whole world from the settings, so the objects the history was simulated on are
/// not the ones it will be laid on; what carries across is the county's index, which the title
/// hierarchy hands out once and never moves, and the ground under it. <see cref="Ground"/> is that
/// ground's fingerprint, and a world whose counties do not match it refuses the history outright
/// rather than laying it over land it was never simulated on.
///
/// Only the realm map is replaced. Titles, cultures, faiths, development and wilderness are the
/// generated world's own — see <see cref="Emit.ContentWriter.BuildWorld"/> for where the swap
/// happens and why the faiths are decided before it.
/// </summary>
public sealed class AppliedHistory
{
    /// <summary>
    /// Kept beside the mod whenever the mod was written with a history, and only then, so that
    /// writing the same mod again — after a restart, say — writes the same history rather than
    /// quietly going back to the generated realms. Spared by <see cref="Emit.ModWriter.ClearModDir"/>.
    /// </summary>
    public const string FileName = "proctool_history.json";

    private static readonly System.Text.Json.JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>Records this history beside the mod in <paramref name="modDir"/>.</summary>
    public void Save(string modDir)
        => File.WriteAllText(Path.Combine(modDir, FileName), System.Text.Json.JsonSerializer.Serialize(this, Json));

    /// <summary>Forgets any history recorded beside the mod: the mod was written without one.</summary>
    public static void Forget(string modDir)
    {
        string path = Path.Combine(modDir, FileName);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>The history recorded beside the mod, or null when there is none or it cannot be read.</summary>
    public static AppliedHistory? Load(string modDir)
    {
        string path = Path.Combine(modDir, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<AppliedHistory>(File.ReadAllText(path), Json);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or NotSupportedException)
        {
            Console.WriteLine($"  {FileName}: could not be read ({ex.Message}); the generated realms are used");
            return null;
        }
    }

    /// <summary>
    /// Why this history cannot be laid over a world with these titles, or null when the ground
    /// matches. The check that can be made before anything is written — see
    /// <see cref="Core.Generator.WriteMod"/>; <see cref="Resolve"/> makes the rest.
    /// </summary>
    public string? Mismatch(IEnumerable<Title> titles)
        => GroundOf(Titles.Flatten(titles.ToList())) == Ground
            ? null
            : $"the history of {Year} was run on a different county map — a different heightmap, seed or "
              + "county setting. Discard it in the History workspace, or go back to the settings it was run with";

    /// <summary>The year the realms stand at: the start date the world is written with.</summary>
    public required int Year { get; init; }

    /// <summary>The start date the history was run on from.</summary>
    public required int FromYear { get; init; }

    /// <summary>
    /// The year the history was captured at, kept when its dates are moved: every draw of a person
    /// the history did not simulate is salted with it (see <see cref="Config.MapConfig.PeopleSalt"/>), so
    /// a history written as another year keeps its people. Zero in a file saved before it existed,
    /// which means <see cref="Year"/>.
    /// </summary>
    public int Salt { get; init; }

    /// <summary>What the people are drawn with: <see cref="Salt"/>, or the year for an older file.</summary>
    public int PeopleSalt => Salt != 0 ? Salt : Year;

    /// <summary>
    /// The same history written as a different year: every date in it moved by
    /// <paramref name="delta"/> — the start it ran from, the realms' foundings, every ruler's birth,
    /// reign and death, the wars, truces and claims — and nothing else. The people keep their
    /// <see cref="PeopleSalt"/> and the ids they were written under, so the world is the one it was,
    /// relabelled: a world grows the same realms from any start year with the same formation epochs
    /// (see <see cref="YearRange"/>).
    /// </summary>
    public AppliedHistory ShiftedBy(int delta)
    {
        if (delta == 0) return this;
        return new AppliedHistory
        {
            Year = Year + delta,
            FromYear = FromYear + delta,
            Salt = PeopleSalt,
            Ground = Ground,
            NextId = NextId,
            Realms = [.. Realms.Select(r => r with
            {
                Founded = r.Founded + delta,
                RulerBorn = r.RulerBorn > 0 ? r.RulerBorn + delta : 0,
                RulerCrowned = r.RulerCrowned > 0 ? r.RulerCrowned + delta : 0,
            })],
            RealmLineage = RealmLineage,
            SeatLineage = SeatLineage,
            Reigns = [.. Reigns.Select(r => r with { Born = r.Born + delta, Crowned = r.Crowned + delta, Died = r.Died + delta })],
            Colours = Colours,
            DeJure = DeJure,
            Settled = Settled,
            SettlerCultures = SettlerCultures,
            Fallen = Fallen,
            Peoples = [.. Peoples.Select(p => p with { Year = p.Year + delta })],
            Wars = [.. Wars.Select(w => w with { Started = w.Started + delta })],
            WarsSimulated = WarsSimulated,
            NextWarId = NextWarId,
            Alliances = Alliances?.Select(a => a with
            {
                Since = a.Since + delta, Until = a.Until + delta,
                CrownedA = a.CrownedA + delta, CrownedB = a.CrownedB + delta,
            }).ToList(),
            AllianceOffers = [.. AllianceOffers.Select(o => o with { Until = o.Until + delta })],
            Truces = [.. Truces.Select(t => t with { Until = t.Until + delta })],
            Claims = [.. Claims.Select(c => c with { Until = c.Until + delta })],
            DriftClocks = [.. DriftClocks.Select(c => c with { Since = c.Since + delta })],
            Refusals = [.. Refusals.Select(r => r with { Until = r.Until + delta })],
            Holdings = Holdings.ToDictionary(kv => kv.Key, kv => kv.Value with { Since = kv.Value.Since + delta }),
            Feuds = Feuds?.Select(f => f with { Since = f.Since + delta, CauseYear = f.CauseYear != 0 ? f.CauseYear + delta : 0 }).ToList(),
            Standings = Standings,
            Chronicle = [.. Chronicle.Select(r => Shift(r, delta))],
            Headlines = [.. Headlines.Select(r => Shift(r, delta))],
            ChronicleFrom = ChronicleFrom != 0 ? ChronicleFrom + delta : 0,
            Timeline = [.. Timeline.Select(f => new Frame(f.Year + delta,
                [.. f.Realms.Select(r => r with { Founded = r.Founded + delta })]))],
        };
    }

    /// <summary>
    /// The years this history can be written as: any that keeps the world it started from growing
    /// the same realms — the same number of formation epochs before <see cref="FromYear"/>, moved —
    /// and no later than CK3's calendar goes. With the default six centuries of formation, anything
    /// from the formation years plus the span of the history onwards.
    /// </summary>
    public (int Min, int Max) YearRange(Config.MapConfig cfg)
    {
        int span = Year - FromYear;
        int epochs = cfg.FormationEpochs(FromYear);
        int min = FromYear, max = FromYear;
        while (min > 2 && cfg.FormationEpochs(min - 1) == epochs) min--;
        while (max + span < 9999 && cfg.FormationEpochs(max + 1) == epochs) max++;
        return (min + span, max + span);
    }

    /// <summary>Which counties, on which baronies, the history was simulated over.</summary>
    public required string Ground { get; init; }

    public required List<Realm> Realms { get; init; }

    /// <summary>The id the next realm born takes, so a history resumed from this one never reuses one.</summary>
    public required int NextId { get; init; }

    /// <summary>
    /// One realm, by county index. <see cref="Suzerain"/> is another realm's <see cref="Id"/>.
    /// <see cref="Ruler"/>, <see cref="RulerFemale"/> and <see cref="RulerBorn"/> are the person the
    /// History workspace had on its throne, written as the realm's ruler; absent in a file saved
    /// before rulers were simulated, when the seat's ruler is drawn as any other. <see cref="RulerCrowned"/>
    /// is the year that ruler's reign began, so a history run on from this one keeps it; 0 in a file
    /// saved before it was kept.
    /// </summary>
    public sealed record Realm(int Id, int Capital, int? Suzerain, string Culture, int Founded, int Peak, int[] Counties,
        string? Ruler = null, bool RulerFemale = false, int RulerBorn = 0, string? RulerParent = null, int RulerCrowned = 0,
        string? Government = null);

    /// <summary>The realms as the simulation had them in one year, without their rulers.</summary>
    public sealed record Frame(int Year, List<Realm> Realms);

    /// <summary>
    /// The realm map every <see cref="FrameYears"/> years of the history, oldest first — this one's
    /// and those it was run on from — so an additional bookmark dated inside the simulated years can
    /// be drawn as the history had it then. The map at <see cref="Year"/> is <see cref="Realms"/>.
    /// Empty in a file saved before it was kept, when such a bookmark falls back on the start's map.
    /// </summary>
    public List<Frame> Timeline { get; init; } = [];

    /// <summary>
    /// How often the timeline keeps the map. The formation's epochs are twenty-five years and an
    /// additional bookmark reads the last one at or before its date; ten is finer than that for a
    /// file a few hundred kilobytes long.
    /// </summary>
    public const int FrameYears = 10;

    /// <summary>
    /// The latest frame at or before <paramref name="year"/>, or null when the timeline starts after
    /// it or has nothing.
    /// </summary>
    public Frame? FrameAt(int year)
    {
        Frame? best = null;
        foreach (var frame in Timeline)
            if (frame.Year <= year && (best is null || frame.Year > best.Year)) best = frame;
        return best;
    }

    /// <summary>
    /// A frame's realms as a formation history the titling step can dress: the same polities
    /// <see cref="Resolve"/> builds, on whatever ground the realms held that year. Suzerains that the
    /// frame does not have are dropped rather than refused — the frame is a picture, not a world to
    /// lay a history over.
    /// </summary>
    public static FormationHistory FrameHistory(Frame frame, List<Title> counties, CultureMap cultures, int firstYear)
    {
        var byIndex = counties.Where(c => c.Tier == "c").ToDictionary(c => c.Index);
        var cultureByKey = cultures.Cultures.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First());
        var polities = new Dictionary<int, Polity>();
        var owner = new Dictionary<Title, Polity>();

        foreach (var realm in frame.Realms)
        {
            if (!byIndex.TryGetValue(realm.Capital, out var capital)) continue;
            var p = new Polity
            {
                Id = realm.Id, Capital = capital,
                Culture = cultureByKey.GetValueOrDefault(realm.Culture) ?? cultures.For(capital),
                Founded = realm.Founded, Peak = realm.Peak,
            };
            foreach (int index in realm.Counties)
                if (byIndex.TryGetValue(index, out var county) && owner.TryAdd(county, p)) p.Counties.Add(county);
            if (p.Counties.Contains(capital)) polities[realm.Id] = p;
            else foreach (var c in p.Counties) owner.Remove(c);
        }

        foreach (var realm in frame.Realms)
            if (realm.Suzerain is { } lord && polities.TryGetValue(realm.Id, out var vassal)
                && polities.TryGetValue(lord, out var suzerain))
                vassal.Suzerain = suzerain;

        return new FormationHistory
        {
            Polities = [.. polities.Values.OrderBy(p => p.Capital.Index)],
            Owner = owner,
            Events = [],
            FirstYear = firstYear,
        };
    }

    /// <summary>One realm as a frame keeps it: where it is and who it answers to, no ruler.</summary>
    internal static Realm FrameRealm(Polity p)
        => new(p.Id, p.Capital.Index, p.Suzerain?.Id, p.Culture.Key, p.Founded, p.Peak,
            [.. p.Counties.Select(c => c.Index).Order()]);

    /// <summary>
    /// A dynasty and the house of it that rules, carried by value: the history is laid over a world
    /// generated again, whose prehistory knows nothing of the one the history started from.
    /// </summary>
    public sealed record Lineage(string DynastyId, string DynastyNameKey, string DynastyName, string CultureKey,
        string HouseKey, string HouseNameKey, string HouseName, string? Prefix);

    /// <summary>
    /// The de jure tree as drift left it: every duchy's kingdom and every kingdom's empire the
    /// simulation tracked, by title key — all of them, not just the ones that moved, so laying it
    /// over the generated tree and over an already-drifted one come out the same. Empty in a file
    /// saved before drift was simulated.
    /// </summary>
    public Dictionary<string, string> DeJure { get; init; } = [];

    /// <summary>
    /// County indices wild at the history's start and settled by its end — see
    /// <see cref="HistorySim.Settled"/>. Empty in a file saved before the frontier was simulated.
    /// </summary>
    public int[] Settled { get; init; } = [];

    /// <summary>
    /// The culture of the people who settled each of <see cref="Settled"/>, by county index: the
    /// realm that settled it, whoever holds it by the end.
    /// </summary>
    public Dictionary<int, string> SettlerCultures { get; init; } = [];

    /// <summary>
    /// County indices that fell to ruin during the history and are wild at its end — see
    /// <see cref="HistorySim.Fallen"/>. Empty in a file saved before the frontier was simulated.
    /// </summary>
    public int[] Fallen { get; init; } = [];

    /// <summary>
    /// A county taking its lords' culture or faith, by county index and key: the culture and the
    /// faith it took, either null where only the other changed. See <see cref="HistorySim.PeopleChanges"/>.
    /// </summary>
    public sealed record PeopleChange(int County, int Year, string? Culture, string? Faith);

    /// <summary>
    /// Every county's people and faith changed during the history — this one's and those it was
    /// run on from — oldest first, against the generated world's with the frontier's settlers laid
    /// over it. Empty in a file saved before peoples were simulated, or with nothing changed.
    /// </summary>
    public List<PeopleChange> Peoples { get; init; } = [];

    /// <summary>Whether the history changed any county's people or faith.</summary>
    public bool MovesPeoples => Peoples.Count > 0;

    /// <summary>
    /// <paramref name="cultures"/> with every county the history assimilated given the culture it
    /// last took. The same dictionary when nothing was.
    /// </summary>
    private Dictionary<Title, Culture> AssimilatedCultures(Dictionary<Title, Culture> cultures,
        Dictionary<int, Title> byIndex, Dictionary<string, Culture> cultureByKey)
    {
        if (!Peoples.Any(p => p.Culture is not null)) return cultures;
        var result = new Dictionary<Title, Culture>(cultures);
        foreach (var change in Peoples)
            if (change.Culture is { } key && byIndex.TryGetValue(change.County, out var county)
                && cultureByKey.TryGetValue(key, out var culture))
                result[county] = culture;
        return result;
    }

    /// <summary>A war under way on the applied date, by realm id and county index. See <see cref="SimWar"/>.</summary>
    public sealed record War(int Attacker, int Defender, int Target, int[] Goal, int Started, double Score, string Name,
        int[]? AttackingAllies = null, int[]? DefendingAllies = null, int? Beneficiary = null, string? Duchy = null, int Id = 0);

    /// <summary>The wars under way on the applied date. Empty in a file saved before wars were simulated.</summary>
    public List<War> Wars { get; init; } = [];
    public bool? WarsSimulated { get; init; }
    public int NextWarId { get; init; } = 1;

    public sealed record Alliance(int A, int B, int Since, int Until, int CrownedA, int CrownedB,
        string HouseA, string HouseB, string Reason);
    /// <summary>Null is legacy/off; empty explicitly means no surviving simulated agreements.</summary>
    public List<Alliance>? Alliances { get; init; }
    public sealed record AllianceOffer(int A, int B, int Until);
    public List<AllianceOffer> AllianceOffers { get; init; } = [];

    /// <summary>
    /// One thing the chronicle will remember, by title key and seat county index — see
    /// <see cref="SimMemory"/> for the fields and <see cref="HistoryChronicle"/> for the words.
    /// </summary>
    /// <remarks>
    /// <see cref="Started"/>, <see cref="ActorAllies"/> and <see cref="CounterpartAllies"/> are set
    /// only on the end of a war (won, held, whitepeace), as a year and seat county indices. They are
    /// left out of the file when empty, so a file without them reads back as before and one written
    /// for a history with no wars is unchanged.
    /// </remarks>
    public sealed record Remembered(string What, int Year, string Subject, int Actor = -1, string? ActorCulture = null,
        int Counterpart = -1, string? CounterpartCulture = null, string? Person = null, bool Female = false,
        string? Other = null, string? Into = null, int[]? Counties = null, int Scale = 0,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        int Started = 0,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        int[]? ActorAllies = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        int[]? CounterpartAllies = null);

    /// <summary>
    /// Kinds kept in <see cref="Chronicle"/> as facts for later readers (event names, war lengths)
    /// that no chronicle line is written for yet. They are capped on their own in <see cref="Memory"/>,
    /// so they never take a place a told thing would have had.
    /// </summary>
    public static bool RecordOnly(string what) => what is "whitepeace";

    /// <summary>A remembered thing moved <paramref name="delta"/> years; a war's start only when it has one.</summary>
    private static Remembered Shift(Remembered r, int delta)
        => r with { Year = r.Year + delta, Started = r.Started != 0 ? r.Started + delta : 0 };

    /// <summary>
    /// What the chronicle remembers of the history — this one's and those it was run on from —
    /// capped per title and in all. Empty in a file saved before the chronicle read the history.
    /// </summary>
    public List<Remembered> Chronicle { get; init; } = [];

    /// <summary>
    /// The year the first of a chain of histories began, where the invented past ends and the
    /// remembered one takes over. Zero in a file saved before it existed, which means <see cref="FromYear"/>.
    /// </summary>
    public int ChronicleFrom { get; init; }

    /// <summary>Where the invented past ends: <see cref="ChronicleFrom"/>, or the year this history began.</summary>
    public int ChronicleSince => ChronicleFrom != 0 ? ChronicleFrom : FromYear;

    /// <summary>How many things one title is remembered for, and all titles together.</summary>
    public const int MaxRememberedPerTitle = 3, MaxRemembered = 2000;

    /// <summary>
    /// The world's headlines: the most notable things the history — this one and those it was run
    /// on from — remembers, picked before <see cref="Chronicle"/> is cut per title, so a war between
    /// empires is not lost because its duchy had three other things to say. What the world
    /// chronicle's "before the bookmark" section is written from. Empty in a file saved before it
    /// existed, which picks from <see cref="Chronicle"/> instead (see <see cref="HeadlinesOrChronicle"/>).
    /// </summary>
    public List<Remembered> Headlines { get; init; } = [];

    /// <summary>How many headlines a history keeps.</summary>
    public const int MaxHeadlines = 24;

    /// <summary><see cref="Headlines"/>, or the best of <see cref="Chronicle"/> for a file saved without them.</summary>
    public List<Remembered> HeadlinesOrChronicle
        => Headlines.Count > 0 ? Headlines : HistoryChronicle.Headlines(Chronicle, MaxHeadlines);

    /// <summary>
    /// The simulation's memory as the file keeps it: every recorded moment plus the homage,
    /// independence and collapse the event log already holds structured, and everything an earlier
    /// history remembered, cut to <see cref="MaxRememberedPerTitle"/> a title — most bad blood first,
    /// then most recent — and <see cref="MaxRemembered"/> in all.
    /// </summary>
    private static List<Remembered> Memory(List<Remembered> now, AppliedHistory? earlier)
    {
        var all = (earlier?.Chronicle ?? []).Concat(now).ToList();
        List<Remembered> Cut(IEnumerable<Remembered> pool, int max)
            => [.. pool
                .GroupBy(r => r.Subject)
                .SelectMany(g => g.OrderByDescending(HistoryChronicle.TensionOf).ThenByDescending(r => r.Year)
                                  .Take(MaxRememberedPerTitle))
                .OrderByDescending(r => r.Year)
                .Take(max)];

        // The told kinds are cut exactly as before; the record-only ones under their own caps, after.
        // OrderBy is stable, so the told ones keep their order among themselves.
        return [.. Cut(all.Where(r => !RecordOnly(r.What)), MaxRemembered)
            .Concat(Cut(all.Where(r => RecordOnly(r.What)), MaxRecordOnly))
            .OrderBy(r => r.Year).ThenBy(r => r.Subject, StringComparer.Ordinal)];
    }

    /// <summary>How many record-only things (<see cref="RecordOnly"/>) a history keeps in all.</summary>
    public const int MaxRecordOnly = 500;

    /// <summary>
    /// Everything this history's simulation remembered, uncut: its recorded moments, plus the
    /// homage, independence, secession, collapse and fall of realms the event log already holds
    /// structured. A secession is only the overstretched kind — a realm cut in two by a conquest
    /// splitting along the cut is bookkeeping, not news.
    /// </summary>
    private static List<Remembered> Remembrances(HistorySim sim)
    {
        static int Index(Title? t) => t?.Index ?? -1;
        var now = sim.Memory.Select(m => new Remembered(m.What, m.Year, m.Subject.Key, Index(m.Actor), m.ActorCulture?.Key,
            Index(m.Counterpart), m.CounterpartCulture?.Key, m.Person, m.Female, m.Other, m.Into?.Key,
            m.Counties is { } counties ? [.. counties.Select(c => c.Index)] : null, m.Scale,
            m.Started, m.ActorAllies is { } ours ? [.. ours.Select(c => c.Index)] : null,
            m.CounterpartAllies is { } theirs ? [.. theirs.Select(c => c.Index)] : null)).ToList();

        foreach (var e in sim.Events)
        {
            string? what = e.Kind switch
            {
                FormationKind.Vassalized => "swore",
                FormationKind.Freed => "freed",
                FormationKind.Collapsed => "collapsed",
                FormationKind.Fragmented when e.Tension >= 2 => "brokeaway",
                FormationKind.Absorbed => "fell",
                _ => null,
            };
            if (what is null) continue;
            now.Add(new Remembered(what, e.Year, e.Subject.Key, Index(e.Actor ?? e.Subject), e.Culture?.Key,
                Index(e.Counterpart), e.CounterpartCulture?.Key, Scale: e.Scale));
        }
        return now;
    }

    /// <summary>A truce between two realms, by id, and the year it ends.</summary>
    public sealed record Truce(int A, int B, int Until);

    /// <summary>A claim: the county, the claimant realm's id, and the year it lapses.</summary>
    public sealed record Claim(int County, int Claimant, int Until);

    /// <summary>
    /// A quarrel, rivalry or feud between two houses on the applied date, by the realm each is headed
    /// from (see <see cref="HistorySim.RealmOf"/>): its level, the year it began, and the wrong it is
    /// about now — see <see cref="SimGrudge"/>. <see cref="CauseTitle"/> is a county key.
    /// </summary>
    public sealed record Feud(int A, int B, string Level, int Since, string? Cause, string? CauseTitle, int CauseYear);

    /// <summary>
    /// The house relations the history left, strongest first, capped at <see cref="MaxFeudsPerHouse"/>
    /// a house and <see cref="MaxFeuds"/> in all. Null — not empty — in a file saved before houses
    /// kept grudges, or captured with <see cref="RealmRules.Feuds"/> off, when the start date keeps
    /// the ones the prehistory invents.
    /// </summary>
    public List<Feud>? Feuds { get; init; }

    /// <summary>
    /// How many grudges one house carries into the start date, and all houses together. Vanilla keeps
    /// few relations for an AI house (<c>house_relation_is_valid_to_start_trigger</c> refuses any
    /// house under five members), so a house at odds with half the map would read as noise; the
    /// strongest are the ones anyone would remember.
    /// </summary>
    public const int MaxFeudsPerHouse = 3, MaxFeuds = 200;

    /// <summary>What a ruling house's history has earned it, by the realm it is headed from. See <see cref="HistorySim.StandingOf"/>.</summary>
    public sealed record Standing(int Realm, double Glory);

    /// <summary>
    /// Every ruling house's standing on the applied date. Null in a file saved before it was kept, or
    /// captured with <see cref="RealmRules.Standing"/> off, when renown is graded by tier alone.
    /// </summary>
    public List<Standing>? Standings { get; init; }

    /// <summary>
    /// <see cref="Standings"/> by the seat county index each house's head rules from, or null when
    /// the history carried none. Two houses headed from one seat after titling — a realm folded
    /// into its lord's — keep the larger.
    /// </summary>
    public IReadOnlyDictionary<int, double>? StandingFor(IReadOnlyDictionary<int, Title> capitals)
    {
        if (Standings is null) return null;
        var bySeat = new Dictionary<int, double>();
        foreach (var s in Standings)
            if (capitals.TryGetValue(s.Realm, out var seat))
                bySeat[seat.Index] = Math.Max(bySeat.GetValueOrDefault(seat.Index), s.Glory);
        return bySeat;
    }

    private static List<Feud>? FeudsOf(HistorySim sim)
    {
        if (!sim.Rules.HasFlag(RealmRules.Feuds)) return null;

        var perHouse = new Dictionary<SimHouse, int>();
        var feuds = new List<Feud>();
        foreach (var g in sim.Grudges)
        {
            if (feuds.Count >= MaxFeuds) break;
            if (g.Level is not { } level) continue;
            if (perHouse.GetValueOrDefault(g.A) >= MaxFeudsPerHouse || perHouse.GetValueOrDefault(g.B) >= MaxFeudsPerHouse) continue;
            if (sim.RealmOf(g.A) is not { } a || sim.RealmOf(g.B) is not { } b) continue;

            perHouse[g.A] = perHouse.GetValueOrDefault(g.A) + 1;
            perHouse[g.B] = perHouse.GetValueOrDefault(g.B) + 1;
            feuds.Add(g.Cause == "carried"
                ? new Feud(a.Id, b.Id, level, g.Since, g.Carried?.Cause, g.Carried?.CauseTitle, g.Carried?.CauseYear ?? 0)
                : new Feud(a.Id, b.Id, level, g.Since, g.Cause, g.Where?.Key, g.CauseYear));
        }
        return feuds;
    }

    private static List<Standing>? StandingsOf(HistorySim sim)
    {
        if (!sim.Rules.HasFlag(RealmRules.Standing)) return null;
        return [.. sim.Standings
            .Select(s => (Realm: sim.RealmOf(s.House), s.Standing))
            .Where(s => s.Realm is not null)
            .Select(s => new Standing(s.Realm!.Id, Math.Round(s.Standing, 1)))
            .OrderBy(s => s.Realm)];
    }

    /// <summary>
    /// A title partway through drifting on the applied date, by key: the parent it is drifting
    /// toward, how far along, and since when. See <see cref="HistorySim.DriftClocks"/>.
    /// </summary>
    public sealed record DriftClock(string Title, string Toward, double Progress, int Since);

    /// <summary>
    /// The titles partway through drifting, so a history run on from this one carries on rather than
    /// starting every clock again. Empty in a file saved before it was kept.
    /// </summary>
    public List<DriftClock> DriftClocks { get; init; } = [];

    /// <summary>A realm that broke free, by id: the bloc it will not swear to again, by its head's id, and until when.</summary>
    public sealed record Refusal(int Realm, int FromRoot, int Until);

    /// <summary>
    /// The realms still refusing homage to the bloc they broke from on the applied date (see
    /// <see cref="RealmRules.Independence"/>). Empty in a file saved before it was kept.
    /// </summary>
    public List<Refusal> Refusals { get; init; } = [];

    /// <summary>
    /// When each held county last changed hands, by county index, with the realm id that holds it —
    /// what assimilation and conversion measure a county's rooting from. Empty in a file saved before
    /// it was kept, when every holding counts as long held.
    /// </summary>
    public Dictionary<int, HeldSince> Holdings { get; init; } = [];

    public sealed record HeldSince(int Realm, int Since);

    /// <summary>The truces running on the applied date. Records, not tuples: the file's serialiser skips tuple fields.</summary>
    public List<Truce> Truces { get; init; } = [];

    /// <summary>The claims standing on the applied date.</summary>
    public List<Claim> Claims { get; init; } = [];

    /// <summary>
    /// The wars, truces and claims on the applied date, handed to the people of the start date: each
    /// war is fought on from the first day as a claim war — the attacker holds a pressed claim on
    /// the county it went to war from, which any government may press, where the conquest wars a
    /// duchy war would be in CK3 are open only to tribes, clans and nomads — each truce runs out its
    /// remaining days, and each claim is pressed. Realms are found by the seat they are ruled from;
    /// one titling left without a ruler of its own is dropped along with what it was party to.
    /// </summary>
    /// <returns>Null when the history carried none of the three — saved before wars were simulated,
    /// or run with them off — so the start date keeps the starting wars it would invent.</returns>
    public SimDiplomacy? DiplomacyFor(IReadOnlyDictionary<int, Title> capitals, IEnumerable<Title> counties)
    {
        if (Wars.Count == 0 && Truces.Count == 0 && Claims.Count == 0 && Feuds is null
            && Alliances is null && WarsSimulated is null) return null;

        var byIndex = counties.Where(c => c.Tier == "c").ToDictionary(c => c.Index);
        var wars = new List<SimDiplomacy.OngoingWar>();
        foreach (var war in Wars)
        {
            if (!capitals.TryGetValue(war.Attacker, out var attacker) || !capitals.TryGetValue(war.Defender, out var defender)) continue;
            var target = war.Goal.Contains(war.Target) ? war.Target : war.Goal.DefaultIfEmpty(war.Target).Min();
            if (!byIndex.TryGetValue(target, out var county)) continue;
            List<Title> Participants(int[]? ids) => (ids ?? []).Where(capitals.ContainsKey)
                .Select(i => capitals[i]).Where(t => t != attacker && t != defender).Distinct().ToList();
            wars.Add(new SimDiplomacy.OngoingWar(attacker, defender, county, war.Started, war.Score, war.Name,
                Participants(war.AttackingAllies), Participants(war.DefendingAllies)));
        }

        var truces = Truces
            .Where(t => t.Until > Year && capitals.ContainsKey(t.A) && capitals.ContainsKey(t.B))
            .Select(t => (capitals[t.A], capitals[t.B], (t.Until - Year) * 365))
            .ToList();

        var claims = Claims
            .Where(c => c.Until > Year && capitals.ContainsKey(c.Claimant) && byIndex.ContainsKey(c.County))
            .Select(c => (capitals[c.Claimant], byIndex[c.County], c.Until - Year))
            .ToList();

        // A house whose head's realm titling folded away takes its grudges with it, as a war's side does.
        var feuds = Feuds?
            .Where(f => capitals.ContainsKey(f.A) && capitals.ContainsKey(f.B) && capitals[f.A] != capitals[f.B])
            .Select(f => new SimDiplomacy.HouseFeud(capitals[f.A], capitals[f.B], f.Level, f.Since, f.Cause, f.CauseTitle, f.CauseYear))
            .ToList();

        var alliances = Alliances?.Where(a => a.Until > Year && capitals.ContainsKey(a.A) && capitals.ContainsKey(a.B)
                && capitals[a.A] != capitals[a.B])
            .Select(a => new SimDiplomacy.Alliance(capitals[a.A], capitals[a.B], a.Since, a.Until, a.Reason)).ToList();
        return new SimDiplomacy(wars, truces, claims, feuds, alliances, WarsSimulated);
    }

    /// <summary>Whether the history moved the edge of the wild at all.</summary>
    public bool MovesWilds => Settled.Length > 0 || Fallen.Length > 0;

    /// <summary>
    /// The wilderness at the applied date: <paramref name="generated"/> with the settled counties
    /// taken out and the fallen put back in as ruins. The same object when nothing moved, so a
    /// history that never touched the frontier writes exactly what it always did.
    /// </summary>
    public WildernessMap WildernessOver(WildernessMap generated, IEnumerable<Title> counties)
    {
        if (!MovesWilds) return generated;
        var byIndex = counties.Where(c => c.Tier == "c").ToDictionary(c => c.Index);
        return generated.After(
            Settled.Select(i => byIndex[i]).ToHashSet(),
            Fallen.Select(i => byIndex[i]).ToHashSet());
    }

    /// <summary>
    /// Moves the titles <see cref="DeJure"/> says have drifted to their new parents, in the tree
    /// the world is about to be written from. A moved title goes in among its new siblings in index
    /// order — the order the generator made them in — so the tree comes out the same whatever order
    /// the moves happen in. A title that lost the child its capital sat in is re-seated on its most
    /// developed remaining one.
    /// </summary>
    /// <returns>How many titles moved.</returns>
    public int ApplyDeJure(List<Title> empires, Dictionary<Title, int> development)
    {
        if (DeJure.Count == 0) return 0;

        var byKey = Titles.Flatten(empires).GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.First());
        int moved = 0;

        foreach (var (key, parentKey) in DeJure.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!byKey.TryGetValue(key, out var title) || !byKey.TryGetValue(parentKey, out var parent)) continue;
            if (title.Parent == parent || title.Parent is not { } old) continue;

            old.Children.Remove(title);
            int at = parent.Children.FindIndex(c => c.Index > title.Index);
            parent.Children.Insert(at < 0 ? parent.Children.Count : at, title);
            title.Parent = parent;
            moved++;

            if (old.Seat == title)
                old.Seat = old.Children
                    .OrderByDescending(c => Capitals.CapitalCounty(c) is { } seat ? development.GetValueOrDefault(seat) : -1)
                    .ThenBy(c => c.Index)
                    .FirstOrDefault();
        }

        return moved;
    }

    /// <summary>
    /// The colour the History workspace had each realm in when the history was captured, by realm id,
    /// packed 0xRRGGBB. Kept so the World workspace, and the History workspace after it, show the
    /// applied world in the colours the user was watching it in. Presentation only.
    /// </summary>
    public Dictionary<int, int> Colours { get; init; } = [];

    /// <summary><see cref="Colours"/> on the titled world, by the seat each realm is ruled from.</summary>
    public Dictionary<Title, (byte R, byte G, byte B)> ColoursFor(IReadOnlyDictionary<int, Title> capitals)
    {
        var result = new Dictionary<Title, (byte R, byte G, byte B)>();
        foreach (var (id, rgb) in Colours)
            if (capitals.TryGetValue(id, out var seat))
                result[seat] = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return result;
    }

    /// <summary>
    /// A reign that ended in death before the applied date, in a realm still standing then — the
    /// predecessors a title's history in game lists. See <see cref="PastRulersFor"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="Key"/> is the character the ruler is written as, and <see cref="Parent"/> the
    /// key of the ruler they are the child of — the dynasty tree. A reign whose realm is gone by
    /// the applied date (<see cref="RealmId"/> not among <see cref="Realms"/>) is kept only as an
    /// ancestor: a character with no title history. Both null in a file saved before trees.
    /// </remarks>
    public sealed record Reign(int RealmId, string Name, bool Female, int Born, int Crowned, int Died, Lineage House,
        string? Key = null, string? Parent = null);

    /// <summary>
    /// Past reigns, most recent first within a realm, cut by the backstop in <see cref="Capture"/>.
    /// Empty in a file saved before rulers were simulated.
    /// </summary>
    public List<Reign> Reigns { get; init; } = [];

    /// <summary>
    /// The backstop on how many dead rulers an applied history writes. A long history of partitions
    /// runs through thousands of reigns, and every one would be a character in the file and an
    /// entry in a title's history. Twelve is more predecessors than a title's history window shows
    /// comfortably; the total keeps a millennium-long run of a thousand-county map within the size of
    /// the rest of the character file. Larger realms are served first.
    /// </summary>
    public const int MaxReignsPerRealm = 12, MaxReigns = 1500;

    /// <summary>
    /// The house that ruled each realm when the history began, by realm id — only for realms that
    /// were already standing then. A realm that endures keeps it; one born since founds its own.
    /// </summary>
    public Dictionary<int, Lineage> RealmLineage { get; init; } = [];

    /// <summary>
    /// The house of every ruler seated when the history began, by seat county index — for the lords
    /// inside realms, who keep the local family with a chance that falls with the years passed.
    /// </summary>
    public Dictionary<int, Lineage> SeatLineage { get; init; } = [];

    /// <summary>
    /// The history as it stands, lifted off the objects it runs on. <paramref name="rulers"/> and
    /// <paramref name="prehistory"/> are the people of the world the history started from; without
    /// them every realm founds a new house.
    /// </summary>
    public static AppliedHistory Capture(HistorySim sim, IEnumerable<Title> counties,
        RulerMap? rulers = null, PrehistoryMap? prehistory = null,
        IReadOnlyDictionary<int, (byte R, byte G, byte B)>? colours = null, AppliedHistory? earlier = null)
    {
        var seatLineage = new Dictionary<int, Lineage>();
        if (rulers is not null && prehistory is not null)
            foreach (var ruler in rulers.All)
                if (LineageOf(ruler, prehistory) is { } line) seatLineage[ruler.Seat.Index] = line;

        // Each realm's house is its ruler's: carried from the start date when it ruled then, minted
        // when the history founded it. A realm with no ruler — none, once the simulation has run a
        // year — falls back to the house its start-date seat had.
        var realmLineage = new Dictionary<int, Lineage>();
        foreach (var p in sim.Realms)
        {
            if (sim.RulerOf(p) is { } ruler)
                realmLineage[p.Id] = ruler.House.Carried ?? Minted(ruler.House, sim.StartYear);
            else if (sim.StartCapitals.TryGetValue(p.Id, out var seat) && seatLineage.TryGetValue(seat.Index, out var line))
                realmLineage[p.Id] = line;
        }

        var now = Remembrances(sim);

        return new()
        {
            Year = sim.Year,
            Salt = sim.Year,
            FromYear = sim.StartYear,
            Ground = GroundOf(counties),
            NextId = sim.NextId,
            Realms = [.. sim.Realms.OrderBy(p => p.Id).Select(p => sim.RulerOf(p) is { } r
                ? new Realm(p.Id, p.Capital.Index, p.Suzerain?.Id, p.Culture.Key, p.Founded, p.Peak,
                    [.. p.Counties.Select(c => c.Index).Order()], r.Name, r.Female, r.Born,
                    r.Parent is { } parent ? PersonKey(parent, sim.StartYear) : null, r.Crowned, sim.GovernmentOf(p))
                : new Realm(p.Id, p.Capital.Index, p.Suzerain?.Id, p.Culture.Key, p.Founded, p.Peak,
                    [.. p.Counties.Select(c => c.Index).Order()]))],
            RealmLineage = realmLineage,
            SeatLineage = seatLineage,
            Reigns = WithEarlierReigns(PastReigns(sim), sim, earlier),
            DeJure = sim.DeJureMap().ToDictionary(kv => kv.Key.Key, kv => kv.Value.Key),
            Wars = [.. sim.Wars.Select(w => new War(w.Attacker.Id, w.Defender.Id, w.Target.Index,
                [.. w.Goal.Select(c => c.Index).Order()], w.Started, w.Score, w.Name,
                [.. w.AttackingAllies.Select(p => p.Id).Order()], [.. w.DefendingAllies.Select(p => p.Id).Order()],
                w.Beneficiary.Id, w.Duchy?.Key, w.Id))],
            WarsSimulated = sim.Rules.HasFlag(RealmRules.Wars),
            NextWarId = sim.NextWarId,
            Alliances = sim.Rules.HasFlag(RealmRules.Alliances)
                ? [.. sim.Alliances.Select(a => new Alliance(a.A.Id, a.B.Id, a.Since, a.Until,
                    a.CrownedA, a.CrownedB, a.HouseA, a.HouseB, a.Reason))] : null,
            AllianceOffers = [.. sim.AllianceOffers.Select(o => new AllianceOffer(o.A, o.B, o.Until))],
            Truces = [.. sim.Truces.Select(t => new Truce(t.A, t.B, t.Until))],
            Claims = [.. sim.Claims.Select(c => new Claim(c.County.Index, c.Claimant.Id, c.Until))],
            // What is partway done on the day, for a history run on from this one to pick up.
            DriftClocks = [.. sim.DriftClocks.Select(c => new DriftClock(c.Title.Key, c.Toward.Key, c.Progress, c.Since))],
            Refusals = [.. sim.Refusals.Select(r => new Refusal(r.Key, r.Value.FromRoot, r.Value.Until)).OrderBy(r => r.Realm)],
            Holdings = sim.HeldSince.ToDictionary(kv => kv.Key.Index, kv => new HeldSince(kv.Value.Realm, kv.Value.Since)),
            Feuds = FeudsOf(sim),
            Standings = StandingsOf(sim),
            Chronicle = Memory(now, earlier),
            // The earlier history's headlines compete with this one's: a chain keeps the most
            // notable of all of them, not the most recent.
            Headlines = HistoryChronicle.Headlines([.. (earlier?.HeadlinesOrChronicle ?? []), .. now], MaxHeadlines),
            ChronicleFrom = earlier?.ChronicleSince ?? 0,
            Settled = [.. sim.Settled.Select(c => c.Index).Order()],
            SettlerCultures = sim.Settled.Where(c => sim.SettlerCulture(c) is not null)
                .ToDictionary(c => c.Index, c => sim.SettlerCulture(c)!.Key),
            Fallen = [.. sim.Fallen.Select(c => c.Index).Order()],
            // The earlier history's changes, less the counties this one settled or lost to ruin —
            // those were given their people by that — then this one's.
            Peoples = [.. (earlier?.Peoples ?? []).Where(p => !sim.Resettled(p.County)),
                       .. sim.PeopleChanges.Select(p => new PeopleChange(p.County.Index, p.Year, p.Culture?.Key, p.Faith?.Key))],
            Colours = colours?.ToDictionary(kv => kv.Key, kv => kv.Value.R << 16 | kv.Value.G << 8 | kv.Value.B) ?? [],
            // The earlier history's years, then this one's, so a chain of histories is one timeline.
            Timeline = [.. (earlier?.Timeline ?? []).Where(f => f.Year < sim.StartYear), .. sim.Frames],
        };
    }

    /// <summary>
    /// The reigns that ended in death, in realms still standing, under the backstop: larger realms
    /// first, each keeping its <see cref="MaxReignsPerRealm"/> most recent, until
    /// <see cref="MaxReigns"/> are taken. A realm swallowed before the applied date writes no
    /// predecessors — it has no title to have held.
    /// </summary>
    private static List<Reign> PastReigns(HistorySim sim)
    {
        var dead = sim.Reigns
            .Where(r => r.Ruler.Died is not null)
            .GroupBy(r => r.PolityId)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Ruler).OrderByDescending(r => r.Died).ThenByDescending(r => r.Id).ToList());

        // The realm each ruler reigned in, for an ancestor whose realm is gone: kept as a person,
        // not as a title holder. Rulers carried in from an earlier history reigned in none of these.
        var realmOf = new Dictionary<SimRuler, int>();
        foreach (var (polity, ruler) in sim.Reigns) realmOf.TryAdd(ruler, polity);

        var reigns = new List<Reign>();
        var taken = new HashSet<SimRuler>();

        bool Add(SimRuler ruler, int realm)
        {
            if (reigns.Count >= MaxReigns) return false;
            if (!taken.Add(ruler)) return true;
            reigns.Add(new Reign(realm, ruler.Name, ruler.Female, ruler.Born, ruler.Crowned, ruler.Died!.Value,
                ruler.House.Carried ?? Minted(ruler.House, sim.StartYear), PersonKey(ruler, sim.StartYear),
                ruler.Parent is { } parent ? PersonKey(parent, sim.StartYear) : null));
            return true;
        }

        // The line behind someone: parent, grandparent, up to MaxGenerations — whatever realm each
        // of them ruled, so a partition's younger son still has his father when the father's realm
        // is long gone. That is where a tree branches, and where a per-realm list would cut it.
        bool Ancestors(SimRuler? from)
        {
            for (var (a, g) = (from?.Parent, 0); a is not null && g < MaxGenerations; a = a.Parent, g++)
                if (a.Died is not null && !Add(a, realmOf.GetValueOrDefault(a, -1))) return false;
            return true;
        }

        // Larger realms first, as before: its title holders, then the lines behind its ruler and
        // behind each of them. Most of those are the holders already — a line is mostly one throne.
        foreach (var p in sim.Realms.OrderByDescending(p => p.Counties.Count).ThenBy(p => p.Capital.Index))
        {
            var holders = dead.GetValueOrDefault(p.Id)?.Take(MaxReignsPerRealm).ToList() ?? [];
            foreach (var ruler in holders)
                if (!Add(ruler, p.Id)) return reigns;
            if (!Ancestors(sim.RulerOf(p))) return reigns;
            foreach (var ruler in holders)
                if (!Ancestors(ruler)) return reigns;
        }
        return reigns;
    }

    /// <summary>
    /// This history's reigns with the title holders of the one it was run on from, for every realm
    /// that still stands: a realm's title history then runs back through both, not only to where
    /// the second history began. An earlier ruler this history already carried as an ancestor — a
    /// character with no title, since the realm he reigned in was not one of this history's — gets
    /// his realm back; any other goes in after this history's own, most recent first, up to
    /// <see cref="MaxReignsPerRealm"/> title holders a realm and <see cref="MaxReigns"/> in all.
    /// Realms gone by now keep none: they have no title to have held, as in <see cref="PastReigns"/>.
    /// </summary>
    private static List<Reign> WithEarlierReigns(List<Reign> reigns, HistorySim sim, AppliedHistory? earlier)
    {
        if (earlier is null || earlier.Reigns.Count == 0) return reigns;

        var standing = sim.Realms.Select(p => p.Id).ToHashSet();
        var carried = earlier.Reigns.Where(r => standing.Contains(r.RealmId)).ToList();
        if (carried.Count == 0) return reigns;

        var realmOf = carried.Where(r => r.Key is not null).GroupBy(r => r.Key!)
                             .ToDictionary(g => g.Key, g => g.First().RealmId, StringComparer.Ordinal);
        var result = reigns.Select(r => r.RealmId < 0 && r.Key is { } key && realmOf.TryGetValue(key, out int realm)
            ? r with { RealmId = realm } : r).ToList();

        var have = result.Where(r => r.Key is not null).Select(r => r.Key!).ToHashSet(StringComparer.Ordinal);
        var holders = result.Where(r => r.RealmId >= 0).GroupBy(r => r.RealmId).ToDictionary(g => g.Key, g => g.Count());
        foreach (var reign in carried.OrderByDescending(r => r.Died).ThenBy(r => r.RealmId))
        {
            if (result.Count >= MaxReigns) break;
            if (reign.Key is { } key && have.Contains(key)) continue;
            if (holders.GetValueOrDefault(reign.RealmId) >= MaxReignsPerRealm) continue;
            result.Add(reign);
            holders[reign.RealmId] = holders.GetValueOrDefault(reign.RealmId) + 1;
        }
        return result;
    }

    /// <summary>How many generations behind a ruler the tree is kept: about two centuries.</summary>
    public const int MaxGenerations = 8;

    /// <summary>
    /// The character a simulated ruler is written as: the one an earlier history gave it, or a new
    /// id stamped with this history's start year so that no two histories can mint the same one.
    /// </summary>
    internal static string PersonKey(SimRuler ruler, int fromYear) => ruler.Key ?? $"gen_char_hist_r{ruler.Id}_{fromYear}";

    /// <summary>
    /// The past rulers of the titled applied world, dated for its title history: each realm's
    /// predecessors on the primary title its capital's holder has now, the first from the year he
    /// was crowned and each after from the day after the one before him died. Only reigns that began
    /// before <paramref name="grantYear"/> — the date every current holder is granted his titles
    /// on — are written: a later one would sit between the grant and the start and contradict it.
    /// </summary>
    /// <returns>
    /// The past rulers, and for every seat whose ruler is the child of one of them, that parent —
    /// what <see cref="PrehistoryMap.Build"/> takes in place of the parent it would invent.
    /// </returns>
    public (List<PastRuler> PastRulers, Dictionary<Title, PastRuler> SeatParents) PastRulersFor(
        IReadOnlyDictionary<int, Title> capitals, RealmMap realms, FaithMap faiths, int grantYear, int startYear,
        int seed)
    {
        var seats = realms.HolderCounty.Values.ToHashSet();
        var people = new Dictionary<string, Person>(StringComparer.Ordinal);
        var order = new List<string>();

        // The title holders: each realm's predecessors on its primary title, dated end to end.
        foreach (var group in Reigns.GroupBy(r => r.RealmId))
        {
            if (!capitals.TryGetValue(group.Key, out var seat) || !seats.Contains(seat)) continue;
            var title = Emit.HistoryWriter.Primary(seat, realms);
            string faith = faiths.For(seat).Key;

            // The most recent reigns only, which follow one another without a gap. An ancestor who
            // held the same throne further back is kept for the tree below, not dated end to end
            // with a successor he never met — that would stretch his reign over everyone between.
            (int Y, int M, int D)? previousDeath = null;
            int n = 0;
            foreach (var reign in group.OrderByDescending(r => r.Died).ThenByDescending(r => r.Crowned)
                                       .Take(MaxReignsPerRealm).OrderBy(r => r.Crowned).ThenBy(r => r.Died))
            {
                var start = previousDeath is { } before ? NextDay(before) : (reign.Crowned, 1, 1);
                if (start.Item1 >= grantYear) break;

                string id = reign.Key ?? $"gen_char_hist_{reign.RealmId}_{n}_{FromYear}";
                n++;
                var rng = Core.Rng.For(seed, 0, Core.Rng.StableHash(id));
                (int Y, int M, int D) death = (Math.Min(reign.Died, startYear - 1), rng.Int(1, 12), rng.Int(1, 28));
                if (Before(death, NextDay(start))) death = NextDay(start);
                var birth = (Math.Min(reign.Born, start.Item1 - 1), rng.Int(1, 12), rng.Int(1, 28));

                if (people.TryAdd(id, new Person(reign, birth, death, faith, title.Key, Date(start)))) order.Add(id);
                previousDeath = death;
            }
        }

        // Everyone else the tree keeps: ancestors whose realm is gone, and holders of a realm whose
        // throne the applied world no longer has. A character, with no title of its own.
        foreach (var reign in Reigns)
        {
            if (reign.Key is not { } id || people.ContainsKey(id)) continue;
            var rng = Core.Rng.For(seed, 0, Core.Rng.StableHash(id));
            (int Y, int M, int D) death = (Math.Min(reign.Died, startYear - 1), rng.Int(1, 12), rng.Int(1, 28));
            var birth = (Math.Min(reign.Born, death.Y - 1), rng.Int(1, 12), rng.Int(1, 28));
            people[id] = new Person(reign, birth, death, null, null, null);
            order.Add(id);
        }

        // An ancestor with no throne of its own keeps the faith of the line it heads: its child's,
        // youngest generations first so a faith climbs as far as the line goes.
        foreach (var realm in Realms.OrderBy(r => r.Id))
            if (realm.RulerParent is { } key && capitals.TryGetValue(realm.Id, out var seat) && seats.Contains(seat)
                && people.TryGetValue(key, out var parent) && parent.Faith is null)
                parent.Faith = faiths.For(seat).Key;
        foreach (var person in people.Values.OrderByDescending(p => p.Birth.Y))
            if (person.Reign.Parent is { } key && people.TryGetValue(key, out var parent) && parent.Faith is null)
                parent.Faith = person.Faith;
        string fallback = faiths.Faiths.FirstOrDefault(f => !f.Inherited)?.Key ?? faiths.Faiths[0].Key;

        // Eldest first: every parent is then written before its children, so the character file
        // never asks the game to resolve a father it has not read yet.
        var result = new List<PastRuler>();
        int linked = 0, refused = 0;
        foreach (string id in order.OrderBy(id => people[id].Birth).ThenBy(id => id, StringComparer.Ordinal))
        {
            var person = people[id];
            string? parentId = null;
            bool mother = false;
            if (person.Reign.Parent is { } key && people.TryGetValue(key, out var parent))
            {
                if (CouldBeParent(parent.Reign.Female, parent.Birth, parent.Death, person.Birth))
                {
                    (parentId, mother) = (key, parent.Reign.Female);
                    linked++;
                }
                else refused++;
            }

            result.Add(new PastRuler(id, person.Reign.Name, person.Reign.Female, person.Reign.House,
                person.Faith ?? fallback, Date(person.Birth), Date(person.Death), person.TitleKey, person.ReignDate,
                parentId, mother));
        }

        // The living rulers' parents, checked against the birth year the character file will carry
        // (see PeopleFor, which may write a child crowned lately a little older).
        var seatParents = new Dictionary<Title, PastRuler>();
        var byId = result.ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var realm in Realms)
        {
            if (realm.RulerParent is not { } key || realm.RulerBorn <= 0 || !byId.TryGetValue(key, out var parent)) continue;
            if (!capitals.TryGetValue(realm.Id, out var seat) || !seats.Contains(seat)) continue;
            int born = Math.Min(realm.RulerBorn, Year - 6);
            var p = people[key];
            if (CouldBeParent(p.Reign.Female, p.Birth, p.Death, (born, 12, 28))) seatParents[seat] = parent;
            else refused++;
        }

        if (linked + refused > 0)
            Console.WriteLine($"  applied history: dynasty trees — {linked} past rulers and {seatParents.Count} living ones "
                + $"linked to a parent, {refused} links refused on their dates, {result.Count(r => r.TitleKey is null)} "
                + "ancestors kept for the tree alone");
        return (result, seatParents);

        static (int, int, int) NextDay((int Y, int M, int D) d)
            => d.D < 28 ? (d.Y, d.M, d.D + 1) : d.M < 12 ? (d.Y, d.M + 1, 1) : (d.Y + 1, 1, 1);
        static bool Before((int Y, int M, int D) a, (int Y, int M, int D) b)
            => a.Y != b.Y ? a.Y < b.Y : a.M != b.M ? a.M < b.M : a.D < b.D;
        static string Date((int Y, int M, int D) d) => $"{d.Y}.{d.M}.{d.D}";

        // What CK3 will take as a parent: sixteen at the birth, a mother no older than forty-five,
        // and not yet dead. The father's posthumous months are not used — the margin is kept.
        static bool CouldBeParent(bool female, (int Y, int M, int D) birth, (int Y, int M, int D) death,
            (int Y, int M, int D) child)
            => child.Y - birth.Y >= 16 && (!female || child.Y - birth.Y <= 45) && Before(child, death);
    }

    /// <summary>One person the applied history writes, with the dates it will be written with.</summary>
    private sealed class Person(Reign reign, (int Y, int M, int D) birth, (int Y, int M, int D) death,
        string? faith, string? titleKey, string? reignDate)
    {
        public Reign Reign { get; } = reign;
        public (int Y, int M, int D) Birth { get; } = birth;
        public (int Y, int M, int D) Death { get; } = death;
        public string? Faith { get; set; } = faith;
        public string? TitleKey { get; } = titleKey;
        public string? ReignDate { get; } = reignDate;
    }

    /// <summary>
    /// Keys for a house the history founded. The history's own start year is in them, so a second
    /// history run on from an applied one mints keys the first cannot have used, and none of them
    /// can meet a key the generator writes (<c>gen_dynasty_12</c>, <c>gen_dynasty_12_y1150</c>).
    /// </summary>
    private static Lineage Minted(SimHouse house, int fromYear)
    {
        string tag = $"h{house.Id}_{fromYear}";
        return new Lineage($"gen_dynasty_{tag}", $"dynn_gen_{tag}", house.Name, house.Culture.Key,
            $"house_gen_{tag}", $"dynn_gen_{tag}", house.Name, PrehistoryMap.CulturePrefix(house.Culture.Key));
    }

    /// <summary>
    /// The people the History workspace had on the thrones, by the seat county index they rule from
    /// in the titled world — what <see cref="Config.MapConfig.SeatPeople"/> hands the character draws.
    /// </summary>
    /// <param name="capitals">As for <see cref="LineageFor"/>: before titling, so a folded realm's
    /// ruler is still the lord of his capital.</param>
    public Dictionary<int, (string Name, bool Female, int Born)> PeopleFor(IReadOnlyDictionary<int, Title> capitals,
        RealmMap realms)
    {
        var seats = realms.HolderCounty.Values.ToHashSet();
        var people = new Dictionary<int, (string Name, bool Female, int Born)>();
        // Every current holder is granted his titles five years before the start (HistoryWriter's
        // grant date), so a ruler has to be born by then or CK3 hands a title to nobody. The
        // simulation crowns children, and a child crowned in the last few years is written a
        // little older than he is.
        int bornBy = Year - 6;
        foreach (var realm in Realms)
            if (realm.Ruler is { } name && realm.RulerBorn > 0
                && capitals.TryGetValue(realm.Id, out var capital) && seats.Contains(capital))
                people[capital.Index] = (name, realm.RulerFemale, Math.Min(realm.RulerBorn, bornBy));
        return people;
    }

    /// <summary>The dynasties that ruled somewhere when the history began, for telling an enduring house from a new one.</summary>
    public HashSet<string> StartDynasties() => SeatLineage.Values.Select(l => l.DynastyId).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// A ruler's dynasty, by its senior house — the line a cadet branch came off, as the additional
    /// bookmarks carry it: a branch is one ruler's, the dynasty is what outlasts him.
    /// </summary>
    internal static Lineage? LineageOf(Ruler ruler, PrehistoryMap prehistory)
    {
        if (!prehistory.Dynasties.TryGetValue(ruler.DynastyId, out var dynasty)) return null;
        if (!prehistory.Houses.TryGetValue(dynasty.MainHouseKey, out var house)) return null;
        return new Lineage(dynasty.Id, dynasty.NameKey, dynasty.LocalizedName, dynasty.CultureKey,
            house.Key, house.NameKey, house.LocalizedName, house.Prefix);
    }

    /// <summary>
    /// Which ruling seats of the titled applied world carry a house from the start, and which. A
    /// realm's own seat carries its realm's; any other seat — a lord inside a realm — keeps the house
    /// that held it then with a chance of 1 - years/280 (0.1 to 0.9), the additional bookmarks' rule:
    /// most count houses last a century, few last three.
    /// </summary>
    /// <param name="capitals">Every realm's capital by id, taken before titling folds any: a realm
    /// folded into its lord — a younger brother with no tier left to stand on — still sits in its
    /// capital as a lord inside the realm, and is still of its house.</param>
    public Dictionary<Title, Lineage> LineageFor(RealmMap realms, IReadOnlyDictionary<int, Title> capitals,
        WildernessMap wilderness, int seed)
    {
        var polityAt = capitals.ToDictionary(kv => kv.Value, kv => kv.Key);
        double endures = Math.Clamp(1.0 - (Year - FromYear) / 280.0, 0.1, 0.9);
        var result = new Dictionary<Title, Lineage>();

        foreach (var seat in realms.HolderCounty.Values.Distinct().Where(c => !wilderness.Contains(c)))
        {
            if (polityAt.TryGetValue(seat, out int id) && RealmLineage.TryGetValue(id, out var realm))
                result[seat] = realm;
            else if (SeatLineage.TryGetValue(seat.Index, out var local)
                     && Core.Rng.For(seed, 0x51D1, seat.Index, PeopleSalt).NextDouble() < endures)
                result[seat] = local;
        }

        return result;
    }

    /// <summary>
    /// The formation's county cultures with every county settled in the history given its
    /// settlers' culture — see <see cref="SettlerCultures"/> — or, in a file without them, the
    /// culture of the realm holding it now.
    /// </summary>
    private Dictionary<Title, Culture> SettledCultures(Dictionary<Title, Culture> generated, Dictionary<Title, Polity> owner)
    {
        var byKey = generated.Values.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First());
        var cultures = new Dictionary<Title, Culture>(generated);
        foreach (var (county, realm) in owner)
            if (!cultures.ContainsKey(county))
                cultures[county] = SettlerCultures.TryGetValue(county.Index, out string? key)
                                   && byKey.TryGetValue(key, out var settlers) ? settlers : realm.Culture;
        return cultures;
    }

    /// <summary>
    /// The culture each settled county was settled by, keyed by the county, resolved against the
    /// world's cultures; a county whose settlers' culture this world lacks is left out.
    /// </summary>
    public Dictionary<Title, Culture> SettlerCulturesOver(IEnumerable<Title> counties, CultureMap cultures)
    {
        var byIndex = counties.Where(c => c.Tier == "c").ToDictionary(c => c.Index);
        var byKey = cultures.Cultures.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First());
        var settlers = new Dictionary<Title, Culture>();
        foreach (var (index, key) in SettlerCultures)
            if (byIndex.TryGetValue(index, out var county) && byKey.TryGetValue(key, out var culture))
                settlers[county] = culture;
        return settlers;
    }

    /// <summary>
    /// A fingerprint of the county map: every county's index and the provinces of its baronies. Two
    /// worlds agree on it exactly when a county index means the same ground in both.
    /// </summary>
    public static string GroundOf(IEnumerable<Title> counties)
    {
        var text = new StringBuilder();
        foreach (var county in counties.Where(c => c.Tier == "c").OrderBy(c => c.Index))
        {
            text.Append(county.Index).Append(':');
            foreach (int id in county.Children.Select(b => b.ProvinceId).Order()) text.Append(id).Append(',');
            text.Append(';');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..24];
    }

    /// <summary>
    /// The history laid onto a freshly generated world, as a formation history the titling step can
    /// dress — or null, with <paramref name="problem"/> saying why, when it does not fit that world.
    /// </summary>
    /// <param name="generated">The formation this world grew on its own. Its rules are kept, so
    /// the History workspace can run on again from the applied date; its realms are what this
    /// replaces, and the ground they cover is the ground the applied realms must cover too.</param>
    /// <param name="wilderness">The wilderness at the applied date (see <see cref="WildernessOver"/>):
    /// the realms must cover everything else. Null to take the generated realms' ground.</param>
    /// <param name="adjacent">The settled counties' neighbours on that ground, when it is not the
    /// ground <paramref name="generated"/> stood on — the next history run on from this one walks
    /// them. Null to keep <paramref name="generated"/>'s.</param>
    public FormationHistory? Resolve(List<Title> counties, CultureMap cultures, FormationHistory? generated,
        out string? problem, WildernessMap? wilderness = null, Dictionary<Title, HashSet<Title>>? adjacent = null)
    {
        problem = null;

        if (generated?.Rules is not { } rules)
        {
            problem = "this world's realms were not grown by the formation, so there is nothing to lay a history over";
            return null;
        }

        if (GroundOf(counties) != Ground)
        {
            problem = "the county map has changed since the history was run — a different heightmap, seed or "
                    + "county setting";
            return null;
        }

        var byIndex = counties.Where(c => c.Tier == "c").ToDictionary(c => c.Index);
        var cultureByKey = cultures.Cultures.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First());

        var polities = new Dictionary<int, Polity>();
        var owner = new Dictionary<Title, Polity>();

        foreach (var realm in Realms)
        {
            if (!byIndex.TryGetValue(realm.Capital, out var capital))
            {
                problem = $"realm {realm.Id} is seated in county {realm.Capital}, which this world does not have";
                return null;
            }

            var p = new Polity
            {
                Id = realm.Id,
                Capital = capital,
                Culture = cultureByKey.GetValueOrDefault(realm.Culture)
                          ?? rules.CountyCulture.GetValueOrDefault(capital)
                          ?? cultures.For(capital),
                Founded = realm.Founded,
                Peak = realm.Peak,
            };

            foreach (int index in realm.Counties)
            {
                if (!byIndex.TryGetValue(index, out var county))
                {
                    problem = $"realm {realm.Id} holds county {index}, which this world does not have";
                    return null;
                }
                if (!owner.TryAdd(county, p))
                {
                    problem = $"county {county.Name} is held by two realms";
                    return null;
                }
                p.Counties.Add(county);
            }

            if (!p.Counties.Contains(capital))
            {
                problem = $"realm {realm.Id}'s capital {capital.Name} is outside its own ground";
                return null;
            }

            polities[realm.Id] = p;
        }

        // The same ground the generated realms cover — every settled county, and no wilderness —
        // or, when the history moved the frontier, every county outside the wilderness it left
        // (see WildernessOver). A county the history never held, or one this world made wild,
        // would leave the titling step with a county nobody rules or a ruler of empty land.
        var expected = wilderness is null
            ? generated.Owner.Keys.ToHashSet()
            : byIndex.Values.Where(c => !wilderness.Contains(c)).ToHashSet();
        if (!expected.SetEquals(owner.Keys))
        {
            int missing = expected.Count(c => !owner.ContainsKey(c));
            int extra = owner.Keys.Count(c => !expected.Contains(c));
            problem = $"the history covers different ground from this world's settled counties "
                    + $"({missing} unheld, {extra} not settled here) — the wilderness settings have changed";
            return null;
        }

        foreach (var realm in Realms)
        {
            if (realm.Suzerain is not { } lord) continue;
            if (!polities.TryGetValue(lord, out var suzerain))
            {
                problem = $"realm {realm.Id} answers to realm {lord}, which the history does not have";
                return null;
            }
            polities[realm.Id].Suzerain = suzerain;
        }

        foreach (var p in polities.Values)
        {
            int depth = 0;
            for (var q = p.Suzerain; q is not null; q = q.Suzerain)
                if (++depth > Polity.MaxDepth)
                {
                    problem = $"realm {p.Id}'s chain of homage is deeper than {Polity.MaxDepth}, or loops";
                    return null;
                }
        }

        return new FormationHistory
        {
            Polities = [.. polities.Values.OrderBy(p => p.Capital.Index)],
            Owner = owner,
            Events = [],
            FirstYear = generated.FirstYear,
            // The formation's own years, for an additional bookmark before the history began.
            Frames = generated.Frames,
            EndYear = generated.EndYear,
            Rules = new FormationRules
            {
                Adjacent = adjacent ?? rules.Adjacent,
                Development = rules.Development,
                // As the history left them: settlers on settled land, and whatever the held land
                // was assimilated to — which a history run on from this one goes on from.
                CountyCulture = AssimilatedCultures(MovesWilds ? SettledCultures(rules.CountyCulture, owner) : rules.CountyCulture,
                    byIndex, cultureByKey),
                AvgKingdom = rules.AvgKingdom,
                Reach = rules.Reach,
                Aggression = rules.Aggression,
                Turbulence = rules.Turbulence,
                Seed = rules.Seed,
                NextId = Math.Max(rules.NextId, NextId),
            },
        };
    }
}
