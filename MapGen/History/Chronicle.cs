using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.Emit;

namespace Ck3MapGen.MapGen;

/// <summary>
/// What a title is remembered for.
///
/// The kind is not decoration. It is the half of an event that a *reader other than the lore panel*
/// can act on: <see cref="ChronicleMap.Contested"/> selects on it, and struggle generation — when it
/// exists — will select on it too. Adding prose means adding a template; adding a new KIND means
/// something new can be reasoned about, so keep the list short and keep each entry a real
/// distinction rather than a shade of an existing one.
/// </summary>
public enum ChronicleKind
{
    /// <summary>A people arrived and stayed.</summary>
    Settlement,

    /// <summary>Two peoples want the same ground. The load-bearing one for struggles.</summary>
    Frontier,

    /// <summary>A faith took hold, peacefully or otherwise.</summary>
    Faith,

    /// <summary>A house took a seat and has not let go of it.</summary>
    Seat,

    /// <summary>Two houses fell out, and it stuck.</summary>
    Feud,

    /// <summary>Somebody marched. Drawn from the wars that are live at the bookmark.</summary>
    War,

    /// <summary>An object of significance came to rest here.</summary>
    Relic,

    /// <summary>Something was built that outlived whoever built it.</summary>
    Wonder,

    /// <summary>Ground a faith holds sacred.</summary>
    Sanctity,

    /// <summary>The summary line a duchy or above opens with. Never contested, never dated.</summary>
    Realm,
}

/// <summary>
/// One remembered thing, in two halves.
///
/// <see cref="Text"/> is the half the player reads. Everything else is the half a generator reads:
/// who was involved, on which side, and how badly it went. The structured half is deliberately not
/// derivable from the prose — parsing generated English back into facts is the failure mode this
/// type exists to prevent, and it is why the lore panel and struggle generation must both hang off
/// this record rather than off two independent passes that can quietly disagree with each other.
/// </summary>
public sealed class ChronicleEvent
{
    public required ChronicleKind Kind { get; init; }

    /// <summary>
    /// Absolute year. Frequently earlier than <see cref="MapConfig.StartYear"/> — most of what a
    /// realm is remembered for happened before the bookmark, which is the point.
    /// </summary>
    public required int Year { get; init; }

    /// <summary>One sentence, already in English, already escaped for a .yml value.</summary>
    public required string Text { get; init; }

    /// <summary>The title this is remembered about.</summary>
    public required Title Subject { get; init; }

    /// <summary>The other party, where there was one.</summary>
    public Title? Counterpart { get; init; }

    public Culture? Culture { get; init; }
    public Culture? CounterpartCulture { get; init; }
    public Faith? Faith { get; init; }
    public Faith? CounterpartFaith { get; init; }

    /// <summary>
    /// How much bad blood this left, 0 to 3.
    ///
    /// Struggle generation is a search for concentrations of this: a region whose chronicle carries
    /// sustained tension between two identifiable culture or faith blocs is, definitionally, a
    /// struggle. A single feud is not one, which is why this is a weight and not a flag.
    /// </summary>
    public int Tension { get; init; }
}

/// <summary>
/// The generated history of the world, indexed by who it happened to.
///
/// Built once, late, from everything the pipeline has already decided — it invents dates and prose
/// but never invents a culture, a faith, a house or a war, because a chronicle that disagrees with
/// the map is worse than no chronicle. Two things read it today: nothing, and
/// <see cref="Emit.ChronicleWriter"/>. The second reader is the point of the structured half.
/// </summary>
public sealed class ChronicleMap
{
    /// <summary>Events belonging to a title directly. A duchy's own entry does not contain its
    /// counties' events — <see cref="For"/> does that roll-up at read time, so the same event is
    /// never stored twice and a query over <see cref="All"/> cannot double-count it.</summary>
    public Dictionary<Title, List<ChronicleEvent>> ByTitle { get; } = [];

    public List<ChronicleEvent> All { get; } = [];

    /// <summary>
    /// The world's own past, oldest first: what the world chronicle shows before the bookmark. The
    /// most notable of what an applied history remembered (<see cref="AppliedHistory.Headlines"/>),
    /// after a few of the most notable invented lines about the time before it — or, with no
    /// history, more of those. Each event is also in <see cref="All"/>, or is the history's
    /// headline form of something that is; this list is read by the world window and nothing else.
    /// </summary>
    public List<ChronicleEvent> WorldPast { get; private set; } = [];

    /// <summary>How many invented lines the world's past opens with, with a history after them and without.</summary>
    private const int InventedBeforeHistory = 6, InventedAlone = 16;

    /// <summary>
    /// How much an invented line belongs in the world's past. Only what a reader of the whole
    /// world would care about scores well: wonders, holy ground, feuds, the wars live at the
    /// bookmark. A settlement or a seat is every county's line and scores least, so it is picked
    /// only when there is little else.
    /// </summary>
    private static double Notability(ChronicleEvent e) => e.Kind switch
    {
        ChronicleKind.Wonder => 5,
        ChronicleKind.War => 4,
        ChronicleKind.Feud => e.Tension >= 3 ? 4 : 1.5,
        ChronicleKind.Sanctity => 3,
        ChronicleKind.Frontier or ChronicleKind.Relic => 2,
        ChronicleKind.Faith => e.Tension > 0 ? 2 : 0.5,
        ChronicleKind.Seat => 1,
        ChronicleKind.Settlement => 0.5,
        _ => 0,
    };

    /// <summary>
    /// The <paramref name="max"/> most notable of <paramref name="pool"/>, oldest first, kept from
    /// being one kind of thing over and over: each pick makes the next of the same kind worth 0.6
    /// of what it was, and the next about the same place half. A world whose history is mostly
    /// wars still shows its wars first — just not only its wars. Ties go to the older, then to
    /// <paramref name="key"/> in ordinal order, so the pick never depends on the pool's order.
    /// </summary>
    internal static List<T> PickHeadlines<T>(IEnumerable<T> pool, Func<T, double> score, Func<T, string> kind,
        Func<T, string> subject, Func<T, int> year, Func<T, string> key, int max)
    {
        var left = pool.Select(x => (Item: x, Score: score(x))).Where(x => x.Score > 0)
            .OrderBy(x => year(x.Item)).ThenBy(x => key(x.Item), StringComparer.Ordinal).ToList();
        var kinds = new Dictionary<string, int>();
        var places = new HashSet<string>();
        var picked = new List<T>();

        while (picked.Count < max && left.Count > 0)
        {
            int best = -1;
            double bestScore = 0;
            for (int i = 0; i < left.Count; i++)
            {
                var (item, s) = left[i];
                double v = s * Math.Pow(0.6, kinds.GetValueOrDefault(kind(item)))
                             * (places.Contains(subject(item)) ? 0.5 : 1);
                if (v > bestScore) (best, bestScore) = (i, v);
            }
            if (best < 0) break;

            var chosen = left[best].Item;
            left.RemoveAt(best);
            picked.Add(chosen);
            kinds[kind(chosen)] = kinds.GetValueOrDefault(kind(chosen)) + 1;
            places.Add(subject(chosen));
        }

        return [.. picked.OrderBy(year).ThenBy(key, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Everything remembered about a title, oldest first: its own events, plus those of everything
    /// beneath it that was worth carrying up.
    ///
    /// A county's chronicle is its own. A duchy's is its own summary plus the loudest thing each of
    /// its counties has to say, because a duchy with six counties has thirty events and a panel can
    /// hold about eight. <paramref name="perChild"/> is that budget.
    /// </summary>
    public List<ChronicleEvent> For(Title title, int perChild = 2)
    {
        var gathered = new List<ChronicleEvent>();
        if (ByTitle.TryGetValue(title, out var own)) gathered.AddRange(own);

        if (title.Tier != "c")
        {
            foreach (var child in title.Children)
            {
                var childEvents = For(child, perChild);
                gathered.AddRange(childEvents
                    .OrderByDescending(e => e.Tension)
                    .ThenBy(e => e.Year)
                    .Take(perChild));
            }
        }

        return gathered
            .OrderBy(e => e.Kind == ChronicleKind.Realm ? 0 : 1)
            .ThenBy(e => e.Year)
            .ToList();
    }

    /// <summary>
    /// The cultures and faiths pulling against each other inside a title, and how hard.
    ///
    /// This is the query struggle generation is going to be built on, written now while the shape
    /// of the data is still negotiable. A generated struggle needs exactly three things —
    /// <c>cultures = { }</c>, <c>faiths = { }</c> and <c>regions = { }</c> — and the first two are
    /// what this returns for a candidate region. It is used by nothing yet; it is here so that the
    /// event fields above are chosen against a real consumer rather than against a guess about one.
    /// </summary>
    public (HashSet<Culture> Cultures, HashSet<Faith> Faiths, int Tension) Contested(Title title)
    {
        var cultures = new HashSet<Culture>();
        var faiths = new HashSet<Faith>();
        int tension = 0;

        foreach (var e in For(title, perChild: int.MaxValue).Where(e => e.Tension > 0))
        {
            tension += e.Tension;
            if (e.Culture is not null) cultures.Add(e.Culture);
            if (e.CounterpartCulture is not null) cultures.Add(e.CounterpartCulture);
            if (e.Faith is not null) faiths.Add(e.Faith);
            if (e.CounterpartFaith is not null) faiths.Add(e.CounterpartFaith);
        }

        return (cultures, faiths, tension);
    }

    private void Add(ChronicleEvent e)
    {
        if (!ByTitle.TryGetValue(e.Subject, out var list)) ByTitle[e.Subject] = list = [];
        list.Add(e);
        All.Add(e);
    }

    public static ChronicleMap Build(
        List<Title> empires,
        RealmMap realms,
        Dictionary<Title, int> development,
        CultureMap cultures,
        FaithMap faiths,
        WildernessMap wilderness,
        PrehistoryMap prehistory,
        ArtifactMap artifacts,
        WorldCenterMap worldCenters,
        MapConfig cfg,
        Rng rng,
        int? pastEnd = null,
        IEnumerable<ChronicleEvent>? remembered = null,
        IEnumerable<ChronicleEvent>? headlines = null)
    {
        var map = new ChronicleMap();

        // Under an applied history, the past this invents ends where the history began: the years
        // since are the history's, and remembered rather than made up (see HistoryChronicle). The
        // lines drawn from real people and real wars — seats, feuds, wars — keep their own dates.
        var past = pastEnd is { } since ? cfg.AtStartYear(since) : cfg;

        // Roots, not the empire list: the hegemony sits above every empire it covers, so walking
        // from the empires down never reaches it and it ends up the one title on the map with no
        // opening line at all — a lore button on the hegemony window showing its own raw loc key.
        var all = Titles.Flatten(Titles.Roots(empires)).ToList();

        // Index order, not tree order. The tree is rebuilt from scratch on every run and its
        // iteration order is stable only by accident; the index is assigned once and never moves,
        // so seeding the prose off it keeps a county's history the same when an unrelated part of
        // the map changes.
        var counties = all
            .Where(t => t.Tier == "c" && !wilderness.Contains(t))
            .OrderBy(t => t.Index)
            .ToList();

        if (counties.Count == 0) return map;

        var rulerCounties = realms.HolderCounty.Values.ToHashSet();

        // Reverse of prehistory's county-to-house map, so a house relation can be told which county
        // to hang itself on. Houses are one-per-ruler, so this does not collide.
        var houseSeat = new Dictionary<string, Title>();
        foreach (var (county, house) in prehistory.CharacterHouseMap)
            houseSeat.TryAdd(house, county);

        var holySite = new Dictionary<Title, Faith>();
        foreach (var faith in faiths.Faiths)
            foreach (var (_, county) in faith.HolySites)
                holySite.TryAdd(county, faith);

        var wonderAt = new Dictionary<Title, GeneratedWonder>();
        foreach (var center in worldCenters.Centers)
            wonderAt.TryAdd(center.County, center.Wonder);

        foreach (var county in counties)
        {
            var culture = cultures.For(county);
            var faith = faiths.For(county);
            int dev = development.TryGetValue(county, out int d) ? d : 0;

            Settlement(map, county, culture, dev, past, rng);
            Frontier(map, county, cultures, faiths, wilderness, past, rng);
            FaithTook(map, county, culture, faith, faiths, wilderness, past, rng);

            if (rulerCounties.Contains(county))
            {
                Seat(map, county, prehistory, cfg, rng);
                Feud(map, county, prehistory, houseSeat, cultures, faiths, cfg);
            }

            War(map, county, prehistory, cultures, faiths, cfg);

            if (holySite.TryGetValue(county, out var siteFaith))
                Sanctity(map, county, siteFaith, past, rng);

            if (wonderAt.TryGetValue(county, out var wonder))
                Wonder(map, county, wonder, past, rng);

            // The best piece in the strongbox, not the first one out of it. Rarity now varies
            // within a ruler's holdings, and the one worth a line of history is the good one.
            if (artifacts.ByCounty.TryGetValue(county, out var relics) && relics.Count > 0)
                Relic(map, county, relics.MaxBy(r => r.Rarity)!, rng);
        }

        // Duchies and up get an opening line of their own. Everything else they show is borrowed
        // upward from their counties by ChronicleMap.For.
        //
        // The hegemony comes after the ordered pass rather than inside it. Its Index is a
        // placeholder 0 (Titles.Crown never assigns it one) rather than a position in the index
        // space the tiers below share, so sorting it with them would put it in front of the first
        // empire and reroll the prose of every title after it for no reason.
        foreach (var title in all.Where(t => t.Tier is "d" or "k" or "e").OrderBy(t => t.Index)
                                 .Concat(all.Where(t => t.Tier == "h")))
        {
            if (title.Children.Count == 0) continue;
            if (Titles.Flatten([title]).Where(t => t.Tier == "c").All(wilderness.Contains)) continue;

            Realm(map, title, cultures, faiths, wilderness, cfg, rng);
        }

        // The world's past: the history's headlines, opened by the most notable of what is invented
        // about the time before them. Under a history, the invented feuds and wars are left out —
        // they are the history's own feuds and wars, carried to the start date, and its headlines
        // already tell them, and so do lines dated inside the history. Picked before the remembered
        // events join All, so only invented ones compete.
        // A war or a feud is remembered by both sides, one line each; the world tells it once, from
        // whichever side comes first.
        var told = headlines?.ToList() ?? [];
        var pairs = new HashSet<(ChronicleKind, string, string, int)>();
        var invented = (told.Count > 0
                ? map.All.Where(e => e.Kind is not (ChronicleKind.Feud or ChronicleKind.War) && e.Year < (pastEnd ?? int.MaxValue))
                : map.All)
            .Where(e => e.Kind is not (ChronicleKind.War or ChronicleKind.Feud) || e.Counterpart is not { } other
                        || pairs.Add(string.CompareOrdinal(e.Subject.Key, other.Key) < 0
                            ? (e.Kind, e.Subject.Key, other.Key, e.Year) : (e.Kind, other.Key, e.Subject.Key, e.Year)))
            .ToList();
        map.WorldPast = [.. PickHeadlines(invented, Notability, e => e.Kind.ToString(), e => e.Subject.Key, e => e.Year,
                e => $"{e.Subject.Key}|{e.Text}", told.Count > 0 ? InventedBeforeHistory : InventedAlone)
            .Concat(told).OrderBy(e => e.Year)];

        // What an applied history remembers, beside what is invented about the time before it.
        int fromHistory = 0;
        foreach (var e in remembered ?? [])
        {
            map.Add(e);
            fromHistory++;
        }

        int contested = map.All.Count(e => e.Tension > 0);
        Console.WriteLine($"  chronicle: {map.All.Count} events across {map.ByTitle.Count} titles "
            + $"({contested} contested)" + (fromHistory > 0 ? $", {fromHistory} of them remembered from the applied history" : ""));

        return map;
    }

    // ---------------------------------------------------------------------------------------
    // Event builders. Each one owns its own dates and its own prose bank.
    // ---------------------------------------------------------------------------------------

    private static void Settlement(
        ChronicleMap map, Title county, Culture culture, int dev, MapConfig cfg, Rng rng)
    {
        int year = cfg.StartYear - rng.Int(180, 420);

        string[] bank = dev >= 12 ? SettledRich : dev >= 6 ? SettledPlain : SettledHard;

        map.Add(new ChronicleEvent
        {
            Kind = ChronicleKind.Settlement,
            Year = year,
            Subject = county,
            Culture = culture,
            Text = Fill(rng.Pick(bank), county, CultureLink(culture), year),
        });
    }

    /// <summary>
    /// The contested-ground event, and the one struggle generation is actually waiting for.
    ///
    /// Contest is read off the de jure tree rather than off province adjacency: a county whose
    /// duchy contains another heritage is a frontier county, full stop. That is cheaper than a
    /// neighbour walk and — more to the point — it is at the grain a struggle is written at. A CK3
    /// struggle covers a region and names the peoples inside it, so a contest detected at duchy
    /// level converts to `cultures = { }` with no further work, while a contest detected between two
    /// individual provinces would have to be aggregated back up to this level anyway.
    /// </summary>
    private static void Frontier(
        ChronicleMap map, Title county, CultureMap cultures, FaithMap faiths,
        WildernessMap wilderness, MapConfig cfg, Rng rng)
    {
        var duchy = county.Parent;
        if (duchy is null) return;

        var mine = cultures.For(county);

        // The nearest county in the same duchy that belongs to a different PEOPLE, not merely a
        // different culture. Two cultures of one heritage are neighbours who talk funny; two
        // heritages are the thing wars get written about.
        //
        // Wilderness is excluded rather than treated as a party. Unclaimed land carries a
        // placeholder culture and faith so the engine has something to read, and letting those
        // stand as a counterpart produces a frontier against nobody -- and, worse, would hand
        // struggle generation a bloc made of the placeholder.
        var rival = duchy.Children
            .Where(c => c.Tier == "c" && c != county && !wilderness.Contains(c))
            .Select(c => (County: c, Culture: cultures.For(c)))
            .FirstOrDefault(x => x.Culture.Heritage != mine.Heritage);

        if (rival.County is null) return;

        int year = cfg.StartYear - rng.Int(60, 240);

        map.Add(new ChronicleEvent
        {
            Kind = ChronicleKind.Frontier,
            Year = year,
            Subject = county,
            Counterpart = rival.County,
            Culture = mine,
            CounterpartCulture = rival.Culture,
            Faith = faiths.For(county),
            CounterpartFaith = faiths.For(rival.County),
            Tension = 2,
            Text = Fill(rng.Pick(Frontiers), county, CultureLink(mine), year, CultureLink(rival.Culture)),
        });
    }

    private static void FaithTook(
        ChronicleMap map, Title county, Culture culture, Faith faith, FaithMap faiths,
        WildernessMap wilderness, MapConfig cfg, Rng rng)
    {
        var duchy = county.Parent;
        int year = cfg.StartYear - rng.Int(40, 200);

        // A faith that disagrees with its neighbours about the RELIGION, not merely the faith, is a
        // schism; anything narrower is a local variation and gets the quiet template. Wilderness is
        // skipped for the reason given in Frontier -- its placeholder faith is not a dissenter.
        var dissenter = duchy?.Children
            .Where(c => c.Tier == "c" && c != county && !wilderness.Contains(c))
            .Select(faiths.For)
            .FirstOrDefault(f => f.Religion != faith.Religion);

        bool contested = dissenter is not null;

        map.Add(new ChronicleEvent
        {
            Kind = ChronicleKind.Faith,
            Year = year,
            Subject = county,
            Culture = culture,
            Faith = faith,
            CounterpartFaith = dissenter,
            Tension = contested ? 2 : 0,
            Text = contested
                ? Fill(rng.Pick(FaithsContested), county, FaithLink(faith), year, FaithLink(dissenter!))
                : Fill(rng.Pick(FaithsQuiet), county, FaithLink(faith), year),
        });
    }

    private static void Seat(
        ChronicleMap map, Title county, PrehistoryMap prehistory, MapConfig cfg, Rng rng)
    {
        if (!prehistory.CharacterHouseMap.TryGetValue(county, out var houseKey)) return;
        if (!prehistory.Houses.TryGetValue(houseKey, out var house)) return;

        // Anchored on the ruler's own birth year so the house cannot be said to have taken the seat
        // after the man holding it was born into it.
        int born = HistoryWriter.GetRulerBirthYear(county, cfg);
        int offset = rng.Int(10, 90);

        // A main house is older than the man holding it and the seat came down to him. A cadet is
        // not: the branch was founded by that man, so it can have held nothing before he was grown,
        // and a line reading "has held the seat since" a year before its own founder was born is
        // the kind that makes a reader stop trusting the rest of the page. One draw either way, so
        // which branch is taken cannot shift the stream for everything after it.
        int year = house.IsCadet
            ? Math.Min(cfg.StartYear, born + 16 + offset % 15)
            : born - offset;

        map.Add(new ChronicleEvent
        {
            Kind = ChronicleKind.Seat,
            Year = year,
            Subject = county,
            Text = Fill(rng.Pick(Seats), county, house.LocalizedName, year),
        });
    }

    private static void Feud(
        ChronicleMap map, Title county, PrehistoryMap prehistory,
        Dictionary<string, Title> houseSeat, CultureMap cultures, FaithMap faiths, MapConfig cfg)
    {
        if (!prehistory.CharacterHouseMap.TryGetValue(county, out var mine)) return;

        foreach (var relation in prehistory.HouseRelations)
        {
            if (relation.Level is not ("feud" or "rivalry")) continue;

            string? otherKey =
                relation.HouseA == mine ? relation.HouseB :
                relation.HouseB == mine ? relation.HouseA : null;

            if (otherKey is null) continue;
            if (!prehistory.Houses.TryGetValue(otherKey, out var other)) continue;

            int year = YearOf(relation.StartDate) ?? cfg.StartYear - 20;
            houseSeat.TryGetValue(otherKey, out var otherSeat);

            map.Add(new ChronicleEvent
            {
                Kind = ChronicleKind.Feud,
                Year = year,
                Subject = county,
                Counterpart = otherSeat,
                Culture = cultures.For(county),
                CounterpartCulture = otherSeat is null ? null : cultures.For(otherSeat),
                Faith = faiths.For(county),
                CounterpartFaith = otherSeat is null ? null : faiths.For(otherSeat),
                Tension = relation.Level == "feud" ? 3 : 1,
                Text = Fill(
                    relation.Level == "feud" ? FeudLine : RivalryLine,
                    county, other.LocalizedName, year),
            });
        }
    }

    private static void War(
        ChronicleMap map, Title county, PrehistoryMap prehistory,
        CultureMap cultures, FaithMap faiths, MapConfig cfg)
    {
        foreach (var war in prehistory.ActiveWars)
        {
            bool attacking = war.AttackerCounty == county;
            bool defending = war.DefenderCounty == county;
            if (!attacking && !defending) continue;

            var other = attacking ? war.DefenderCounty : war.AttackerCounty;
            int year = YearOf(war.StartDate) ?? cfg.StartYear;

            map.Add(new ChronicleEvent
            {
                Kind = ChronicleKind.War,
                Year = year,
                Subject = county,
                Counterpart = other,
                Culture = cultures.For(county),
                CounterpartCulture = cultures.For(other),
                Faith = faiths.For(county),
                CounterpartFaith = faiths.For(other),
                Tension = 3,
            Text = Fill(attacking ? WarAttack : WarDefend, county, string.Empty, year, TitleLink(other)),
            });
        }
    }

    private static void Sanctity(
        ChronicleMap map, Title county, Faith faith, MapConfig cfg, Rng rng)
    {
        int year = cfg.StartYear - rng.Int(150, 500);

        map.Add(new ChronicleEvent
        {
            Kind = ChronicleKind.Sanctity,
            Year = year,
            Subject = county,
            Faith = faith,
            Text = Fill(rng.Pick(Sanctities), county, FaithLink(faith), year),
        });
    }

    private static void Wonder(
        ChronicleMap map, Title county, GeneratedWonder wonder, MapConfig cfg, Rng rng)
    {
        int year = cfg.StartYear - rng.Int(80, 350);

        map.Add(new ChronicleEvent
        {
            Kind = ChronicleKind.Wonder,
            Year = year,
            Subject = county,
            Text = Fill(rng.Pick(Wonders), county, string.Empty, year, wonder.Name),
        });
    }

    /// <summary>
    /// The relic line, dated from the artifact rather than from a roll of its own.
    ///
    /// It used to pick its own year, so the lore panel would announce a treasure arriving in a year
    /// the artifact's own history panel knew nothing about. The artifact decides when it was made;
    /// this reports it.
    /// </summary>
    private static void Relic(
        ChronicleMap map, Title county, GeneratedArtifact relic, Rng rng)
    {
        map.Add(new ChronicleEvent
        {
            Kind = ChronicleKind.Relic,
            Year = relic.CreatedYear,
            Subject = county,
            Text = Fill(rng.Pick(Relics), county, string.Empty, relic.CreatedYear, relic.LocalizedName),
        });
    }

    /// <summary>
    /// The opening line of a duchy, kingdom or empire: what it is made of and who lives in it.
    ///
    /// Undated on purpose. A de jure title is not an event — it is a claim about how the ground is
    /// meant to be divided, and giving it a founding year would assert something the generator has
    /// not decided and the map cannot support.
    /// </summary>
    private static void Realm(
        ChronicleMap map, Title title, CultureMap cultures, FaithMap faiths,
        WildernessMap wilderness, MapConfig cfg, Rng rng)
    {
        var held = Titles.Flatten([title])
            .Where(t => t.Tier == "c" && !wilderness.Contains(t))
            .ToList();

        if (held.Count == 0) return;

        var peoples = held.Select(cultures.For).Select(c => c.Heritage).Distinct().Count();
        var religions = held.Select(faiths.For).Select(f => f.Religion).Distinct().Count();

        // A title down to its last settled county is not described by counting it: "1 counties"
        // is wrong, and "one county" is barely better, because the interesting fact about such a
        // title is which county it is rather than how many there are. So the singular bank names
        // it instead, and {OTHER} carries the name rather than the tally.
        //
        // One bank rather than a pair. The two below split on whether more than one people or
        // faith lives in the title, and a single county cannot manage either, so a divided variant
        // would be unreachable.
        bool remnant = held.Count == 1;

        string[] bank = remnant ? RealmRemnant
            : peoples > 1 || religions > 1 ? RealmDivided
            : RealmWhole;

        map.Add(new ChronicleEvent
        {
            Kind = ChronicleKind.Realm,
            Year = cfg.StartYear,
            Subject = title,
            Culture = cultures.For(title),
            Faith = faiths.For(title),
            Text = Fill(rng.Pick(bank), title, cultures.For(title).Name, cfg.StartYear,
                remnant ? held[0].Name : held.Count.ToString()),
        });
    }

    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Pulls the year out of a Paradox <c>Y.M.D</c> date. Null rather than throwing: these strings
    /// come from another generator's output, and a chronicle is not worth failing a run over.
    /// </summary>
    private static int? YearOf(string? date)
        => int.TryParse(date?.Split('.').FirstOrDefault(), out int y) ? y : null;

    /// <summary>
    /// Fills a template and escapes the result once, at the end.
    ///
    /// Escaping here rather than at the call sites is deliberate: every value that reaches a
    /// template is a generated name, and generated names are the only thing in this file that can
    /// contain a quote. One choke point means one place to be wrong.
    /// </summary>
    private static string Fill(string template, Title subject, string who, int year, string? other = null)
        => Io.ParadoxText.Loc(template
            .Replace("{PLACE}", TitleLink(subject))
            .Replace("{WHO}", who)
            .Replace("{OTHER}", other ?? string.Empty)
            .Replace("{YEAR}", year.ToString()));

    internal static string TitleLink(Title title) => $"[GetTitleByKey('{title.Key}').GetNameNoTier|L]";
    internal static string CultureLink(Culture culture) => $"[GetCultureByKey('{culture.Key}').GetName|L]";
    internal static string FaithLink(Faith faith) => $"[GetFaithByKey('{faith.Key}').GetName|L]";

    // ---------------------------------------------------------------------------------------
    // Prose banks. Several per event so a kingdom's worth of counties does not read as one
    // sentence repeated, and none of them naming anything the map has not already decided.
    //
    // Rewritten 2026-12 in vanilla's plain register. The first banks leaned on a wry aside per
    // line ("and met no resistance worth recording", "through better lords and worse", "they came
    // for the soil and found rather more than soil"), and with three or four lines per bank each
    // aside appeared ninety-odd times in one world. The asides are gone and the banks are wider;
    // every line says what happened, and nothing about a valley, a road or a harvest the map has
    // not drawn. A pick is one draw however long the bank, so widening one moves no date.
    // ---------------------------------------------------------------------------------------

    private static readonly string[] SettledRich =
    [
        "The {WHO} settled {PLACE} in {YEAR}. The soil is good, and the county grew rich on it.",
        "{PLACE} has been farmed by the {WHO} since {YEAR}, and is among the better-fed counties of the region.",
        "The {WHO} cleared and plowed {PLACE} from {YEAR} onward. Its harvests have paid for a great deal since.",
        "The {WHO} founded their first villages at {PLACE} in {YEAR}. Markets followed within a generation.",
        "Since {YEAR} {PLACE} has been {WHO} land, and one of the wealthier parts of it.",
        "{PLACE} was settled by the {WHO} in {YEAR}, and its towns are older than most of their neighbors'.",
    ];

    private static readonly string[] SettledPlain =
    [
        "The {WHO} came to {PLACE} in {YEAR} and stayed.",
        "{PLACE} has been {WHO} land since {YEAR}.",
        "The {WHO} settled {PLACE} in {YEAR}, and have farmed it since.",
        "The first {WHO} villages at {PLACE} date to {YEAR}.",
        "{PLACE} was settled by the {WHO} around {YEAR}, a few families at first and more with each generation.",
        "The {WHO} have counted {PLACE} as theirs since {YEAR}.",
    ];

    private static readonly string[] SettledHard =
    [
        "The {WHO} reached {PLACE} in {YEAR}. The land is poor, and the villages have stayed small.",
        "{PLACE} was settled by the {WHO} in {YEAR}, mostly by families with nowhere better to go.",
        "Since {YEAR} the {WHO} have farmed what they can of {PLACE}. Bad years come often there.",
        "The {WHO} have lived at {PLACE} since {YEAR}, and have rarely had an easy harvest from it.",
        "{PLACE} has been {WHO} land since {YEAR}, though few of their lords have wanted it.",
        "The {WHO} settled {PLACE} in {YEAR}. Several of its villages have been abandoned and resettled since.",
    ];

    private static readonly string[] Frontiers =
    [
        "{PLACE} has been a border since {YEAR}, when the {WHO} and the {OTHER} first fought over where it ran.",
        "The {WHO} and the {OTHER} have both claimed {PLACE} since {YEAR}.",
        "In {YEAR} the {OTHER} pushed as far as {PLACE} and were stopped there. The {WHO} still hold a feast on the anniversary.",
        "{PLACE} changed hands between the {WHO} and the {OTHER} several times after {YEAR}.",
        "Since {YEAR} the {WHO} of {PLACE} have kept a watch on the {OTHER} across the border.",
        "The {WHO} built the first walls at {PLACE} in {YEAR}, against raids by the {OTHER}.",
    ];

    private static readonly string[] FaithsQuiet =
    [
        "{PLACE} has kept to {WHO} since {YEAR}.",
        "The {WHO} faith reached {PLACE} in {YEAR}, and the county took it up without much trouble.",
        "Preachers of {WHO} came to {PLACE} in {YEAR}, and within a generation the county had converted.",
        "The first {WHO} house of worship at {PLACE} was built in {YEAR}.",
        "Since {YEAR} the people of {PLACE} have followed {WHO}.",
        "{PLACE} converted to {WHO} in {YEAR}, when its lord did.",
        "{WHO} has been the faith of {PLACE} since {YEAR}.",
        "By {YEAR} most of {PLACE} had turned to {WHO}.",
    ];

    private static readonly string[] FaithsContested =
    [
        "{WHO} took hold in {PLACE} in {YEAR}, and the {OTHER} nearby have never accepted it.",
        "The people of {PLACE} turned to {WHO} in {YEAR}. Their neighbors kept to {OTHER}, and the two have argued since.",
        "Since {YEAR} {PLACE} has held to {WHO}, while {OTHER} is preached a day's ride away.",
        "{PLACE} converted to {WHO} in {YEAR}. Preachers of {OTHER} still cross into the county, and are not welcome there.",
        "In {YEAR} {PLACE} broke with its neighbors and took up {WHO}. The {OTHER} faithful nearby call it apostasy.",
    ];

    private static readonly string[] Seats =
    [
        "House {WHO} has held the seat at {PLACE} since {YEAR}.",
        "The {WHO} took {PLACE} in {YEAR} and have held it since.",
        "{PLACE} has answered to House {WHO} since {YEAR}.",
        "Since {YEAR} the lords of {PLACE} have been of House {WHO}.",
        "The seat at {PLACE} passed to House {WHO} in {YEAR}.",
        "House {WHO} has ruled {PLACE} since {YEAR}.",
    ];

    private const string FeudLine =
        "The feud with House {WHO} began at {PLACE} in {YEAR}, and has not been settled.";

    private const string RivalryLine =
        "{PLACE} and House {WHO} have been on poor terms since {YEAR}, though it has not yet come to blood.";

    private const string WarAttack =
        "In {YEAR} the levies of {PLACE} marched on {OTHER}. They have not come home.";

    private const string WarDefend =
        "{OTHER} marched on {PLACE} in {YEAR}, and the war is not yet over.";

    private static readonly string[] Sanctities =
    [
        "{PLACE} has been holy to {WHO} since {YEAR}, and pilgrims come to it every year.",
        "A holy figure of {WHO} was buried at {PLACE} in {YEAR}, and the grave has been a shrine since.",
        "In {YEAR} the {WHO} clergy declared a spring at {PLACE} holy.",
        "The {WHO} have counted {PLACE} among their holy places since {YEAR}.",
        "A vision was reported at {PLACE} in {YEAR}, and {WHO} has treated the ground as sacred ever since.",
        "A shrine of {WHO} has stood at {PLACE} since {YEAR}.",
    ];

    private static readonly string[] Wonders =
    [
        "{OTHER} was raised at {PLACE} around {YEAR}.",
        "{OTHER} at {PLACE} was finished in {YEAR}, after most of a generation's work.",
        "{PLACE} has been known for {OTHER} since {YEAR}.",
        "{OTHER} was completed at {PLACE} in {YEAR}, and travelers still go out of their way to see it.",
    ];

    // The year is the artifact's own creation date, not the day it arrived; these say only that.
    private static readonly string[] Relics =
    [
        "{OTHER} dates from {YEAR}, and is now kept at {PLACE}.",
        "{OTHER}, made in {YEAR}, is the best-known treasure of {PLACE}.",
        "{PLACE} holds {OTHER}, which dates from {YEAR}.",
        "{OTHER} is kept at {PLACE}. It was made in {YEAR}.",
    ];

    private static readonly string[] RealmWhole =
    [
        "{PLACE} is made up of {OTHER} counties, nearly all of them {WHO}.",
        "{OTHER} counties answer to {PLACE}. They share a language and, for the most part, a faith.",
        "{PLACE} covers {OTHER} counties of largely {WHO} land, which makes it easier to govern than most.",
        "The {OTHER} counties of {PLACE} are {WHO} country, with one tongue between them.",
    ];

    // Divided means more than one people OR more than one religion, so no line here may claim both.
    private static readonly string[] RealmDivided =
    [
        "{PLACE} is made up of {OTHER} counties that differ in faith or tongue, the {WHO} the largest group among them.",
        "{OTHER} counties answer to {PLACE}, and they do not all pray or speak alike.",
        "{PLACE} holds {OTHER} counties. The {WHO} are the largest part of it, but not all of it.",
        "{PLACE} spans {OTHER} counties divided by faith, by tongue, or by both. Its rulers have rarely had an easy time.",
    ];

    /// <summary>
    /// A title with one settled county in it, where <c>{OTHER}</c> is that county's name rather
    /// than a count. Reachable at any tier: the wilderness eats counties, not titles, so a duchy
    /// drawn with six of them can arrive here with one, and so, more rarely, can a kingdom.
    /// </summary>
    private static readonly string[] RealmRemnant =
    [
        "Only {OTHER} answers to {PLACE}. The rest of it is unsettled wilderness.",
        "{PLACE} comes down to {OTHER} and a great deal of empty country, which makes it easy to govern and hard to tax.",
        "Whatever {PLACE} was meant to be, in practice it is {OTHER} and the wilderness around it.",
    ];
}
