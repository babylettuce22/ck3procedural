using Ck3MapGen.Config;
using Ck3MapGen.Core;

namespace Ck3MapGen.MapGen;

/// <summary>
/// Why one title answers to another.
///
/// Recorded rather than inferred because the answer used to be structural: vassalage was *derived*
/// by walking up the de jure tree, so "who is this ruler's liege" and "what is above his title on
/// the de jure map" were the same question and there was nowhere to write a different answer down.
/// Conquest cannot express itself against that, which is the whole reason the simulation needed
/// this field before it needed anything else.
/// </summary>
public enum LiegeOrigin
{
    /// <summary>The nearest realized title above this one on the de jure map.</summary>
    DeJure,

    /// <summary>Azgaar's own relations named this realm a vassal of that one.</summary>
    Export,

    /// <summary>The formation simulation put it there — homage, or the internal structure of a realm.</summary>
    Conquest,

    /// <summary>Sworn to a hegemon crowned at the start date. See <see cref="Realms.ExpandHegemonRealm"/>.</summary>
    Hegemony,

    /// <summary>A prince-bishop carved out of a lord's demesne, sworn to the realm's top liege. See <see cref="PrinceBishops"/>.</summary>
    Church,
}

public sealed class RealmMap
{
    public required Dictionary<Title, Title> HolderCounty { get; init; }
    public required Dictionary<Title, Title> Liege { get; init; }

    /// <summary>
    /// Every seat, greatest first. Settable rather than <c>required init</c> because it is an
    /// ordering derived from the finished map, and the simulated path cannot know it until it has
    /// handed out every title.
    /// </summary>
    public List<Title> Greatest { get; set; } = [];

    /// <summary>
    /// How each entry in <see cref="Liege"/> was decided. Same keys, always — a liege relation with
    /// no provenance is a bug in whoever wrote it, not a legal state.
    /// </summary>
    public Dictionary<Title, LiegeOrigin> Origin { get; init; } = [];

    /// <summary>
    /// The realms as the simulation left them, or null when titles were handed out down the de jure
    /// tree instead. Kept so later work — the chronicle, claims, a de jure snapshot — can read what
    /// actually happened rather than inferring it back out of the finished map.
    /// </summary>
    public FormationHistory? History { get; init; }

    /// <summary>
    /// Which settled counties border which, land and short sea crossings alike, or null when the
    /// map was built without provinces. Kept so passes that run after <see cref="Realms.Build"/>
    /// — the hegemon's homage pass above all — can ask whether two realms touch without
    /// rebuilding the graph from the province bitmap.
    /// </summary>
    public Dictionary<Title, HashSet<Title>>? CountyAdjacency { get; set; }

    /// <summary>
    /// The realms at each additional bookmark, keyed by its year: the formation simulation's map on
    /// that date, titled the same way this one was. Null when there are no additional bookmarks or
    /// realms were not grown — see <see cref="BookmarkEras"/> for the fallback.
    /// </summary>
    public Dictionary<int, RealmMap>? EraMaps { get; set; }

    /// <summary>
    /// On an additional bookmark's map, the wilderness on its date when that differs from the start
    /// date's — an applied history moves the frontier — else null, meaning the start date's.
    /// </summary>
    public WildernessMap? Wilderness { get; set; }

    /// <summary>
    /// Each faith's spiritual Head of Faith's seat county on this map's date, when <see cref="HeadSeats"/>
    /// carved one: the county's holder is given the head title (HistoryWriter). Empty for a world
    /// whose heads stay landless.
    /// </summary>
    public Dictionary<Faith, Title> HeadSeats { get; } = [];

    /// <summary>
    /// Tribute the source states between two countries that CK3 cannot seat as liege and vassal:
    /// a "vassal" of its lord's own rank or higher. Top titles, resolved to their holders when the
    /// game-start effect is written (HistoryWriter), which makes the tributary independent and then
    /// starts the contract the way vanilla's own bookmarks do. Empty unless an export said so.
    /// </summary>
    public List<(Title Tributary, Title Suzerain)> Tributaries { get; } = [];

    /// <summary>
    /// How the source says each pair of countries regards the other, by top title, one entry per
    /// unordered pair: Azgaar's "Ally", "Friendly", "Neutral", "Suspicion", "Rival", "Enemy" or
    /// "Unknown". Vassalage is not here; it is <see cref="Liege"/> or <see cref="Tributaries"/>.
    /// Null when the countries were not stated by a source that has diplomacy, which leaves the
    /// prehistory to invent its relations as before; see Prehistory.ApplyStatedRelations.
    /// </summary>
    public List<(Title A, Title B, string Relation)>? StatedRelations { get; set; }

    /// <summary>
    /// The wars the source says are still being fought on its present day, by top title, with the
    /// war's own name and how many years it has run. Read with <see cref="StatedRelations"/>; see
    /// Prehistory.AddStatedWars.
    /// </summary>
    public List<StatedWar> StatedWars { get; } = [];

    /// <summary>Records that <paramref name="vassal"/> answers to <paramref name="lord"/>.</summary>
    public void SetLiege(Title vassal, Title lord, LiegeOrigin origin)
    {
        Liege[vassal] = lord;
        Origin[vassal] = origin;
    }

    /// <summary>How many liege relations came from each source, for the run log.</summary>
    public string OriginTally()
    {
        var parts = Origin.Values.GroupBy(o => o)
            .OrderBy(g => g.Key)
            .Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}");
        return string.Join(", ", parts);
    }
}

public static class Realms
{
    public static Dictionary<Title, HashSet<Title>> BuildCountyAdjacency(
        List<Title> counties,
        ProvinceMap map,
        int baronyCount,
        int[] order,
        int bridgeDistance)
        => CountyNetwork.ByTitle(counties, baronyCount,
            [Titles.LandAdjacency(map, baronyCount, order), Titles.BuildSeaAdjacency(map, baronyCount, order, bridgeDistance)]);

    private static bool IsReachable(
        Title startCounty,
        Title targetCounty,
        Dictionary<Title, HashSet<Title>> countyAdj)
    {
        if (startCounty == targetCounty) return true;
        if (!countyAdj.TryGetValue(startCounty, out _)) return false;

        var visited = new HashSet<Title> { startCounty };
        var queue = new Queue<Title>();
        queue.Enqueue(startCounty);

        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            if (curr == targetCounty) return true;

            if (!countyAdj.TryGetValue(curr, out var neighbors)) continue;
            foreach (var n in neighbors)
            {
                if (visited.Add(n)) queue.Enqueue(n);
            }
        }

        return false;
    }

    /// <summary>
    /// Titles a realm map that was not grown by this run's own formation — an applied history, see
    /// <see cref="AppliedHistory"/> — exactly as <see cref="Build"/> titles the one it grows: the
    /// same <see cref="FromFormation"/>, over the same county graph and weights.
    /// </summary>
    public static RealmMap FromHistory(FormationHistory history, List<Title> empires,
        Dictionary<Title, int> development, WildernessMap wilderness, MapConfig cfg, Rng rng,
        Dictionary<Title, HashSet<Title>> countyAdj, bool quiet = false)
    {
        var all = Titles.Flatten(empires).ToList();
        var weight = Weigh(empires, development, wilderness);
        var holderCounty = all.Where(t => t.Tier == "c" && !wilderness.Contains(t)).ToDictionary(c => c, c => c);

        var formed = FromFormation(history, all, development, weight, holderCounty, countyAdj, cfg, rng, quiet);
        formed.CountyAdjacency = countyAdj;
        return formed;
    }

    public static RealmMap Build(
        List<Title> empires,
        Dictionary<Title, int> development,
        WildernessMap wilderness,
        MapConfig cfg,
        Rng rng,
        ProvinceMap? provinces = null,
        int[]? order = null,
        int baronyCount = 0,
        AzgaarImport? azgaar = null,
        CultureMap? cultures = null,
        StatedCountries? stated = null,
        Dictionary<Title, int>? creed = null)
    {
        // An Azgaar export's states when it drew any; otherwise whatever countries the caller
        // stated (vanilla's own realms, on a world of vanilla titles); otherwise none, and realms
        // are grown. See StatedCountries.
        stated ??= StatedCountries.FromAzgaar(azgaar);

        var all = Titles.Flatten(empires).ToList();
        var weight = Weigh(empires, development, wilderness);
        var nonWildCounties = all.Where(t => t.Tier == "c" && !wilderness.Contains(t)).ToList();

        int bridge = (int)Math.Round(cfg.Scaled(cfg.SeaBridgePixelsAtVanilla));
        var countyAdj = (provinces != null && order != null && baronyCount > 0)
            ? BuildCountyAdjacency(nonWildCounties, provinces, baronyCount, order, bridge)
            : null;

        var realized = new HashSet<Title>();
        var holderCounty = new Dictionary<Title, Title>();

        if (cfg.ShatteredWorld)
        {
            var shatteredHolders = new Dictionary<Title, Title>();
            var shatteredPrimary = new Dictionary<Title, Title>();

            foreach (var county in nonWildCounties)
            {
                shatteredHolders[county] = county;
                shatteredPrimary[county] = county;
            }

            var shatteredGreatest = shatteredPrimary.Keys
                .OrderByDescending(c => weight.GetValueOrDefault(c))
                .ThenBy(c => c.Index)
                .ToList();

            Console.WriteLine($"  realms: SHATTERED WORLD — {shatteredHolders.Count} independent counts (0 vassals)");

            return new RealmMap
            {
                HolderCounty = shatteredHolders,
                Liege = [],
                Greatest = shatteredGreatest,
                CountyAdjacency = countyAdj,
            };
        }

        // All non-wilderness counties start with their own count holder
        foreach (var county in nonWildCounties)
            holderCounty[county] = county;

        // Read before the simulation branch as well as by Step 0 below, because "did the export
        // draw countries" is what decides which of the two ways of making realms runs at all.
        var stateTitles = stated?.Titles is { Count: > 0 } bound ? bound : null;
        bool fromExport = stateTitles is not null;

        // --- Realms grown rather than allocated ---
        //
        // Everything below this block hands out titles by walking the de jure tree from the top,
        // which is why the political map it produces is the de jure map with some titles left
        // unheld: both are the same geographic clustering, read twice. The simulation is the
        // alternative — it grows realms across the county adjacency graph, which knows nothing
        // about the tree, and then FromFormation looks for titles to describe what it drew.
        //
        // Left off for imports on purpose. Azgaar already states its own countries and which of
        // them are vassals; there is nothing here to discover and a simulation could only disagree
        // with the export.
        // Cultures are optional on this call and their absence quietly takes the de jure path,
        // because the GUI's pre-write estimate has no culture map to give — see PreviewRenderer.
        // The adjacency graph is likewise required rather than worked around: without it the
        // simulation has no notion of which counties border which, and there is nothing to grow.
        if (cfg.SimulateFormation && !fromExport && countyAdj is not null && cultures is not null)
        {
            int deJureKingdoms = all.Count(t => t.Tier == "k" && weight.GetValueOrDefault(t) > 0);

            var history = Formation.Run(nonWildCounties, countyAdj, development, cultures,
                                        cfg, deJureKingdoms, creed);

            var formed = FromFormation(history, all, development, weight, holderCounty, countyAdj, cfg, rng);
            formed.CountyAdjacency = countyAdj;

            // The additional bookmarks' maps, titled from their own snapshots on their own streams,
            // after the start-date map so nothing above draws a different number.
            if (history.Snapshots.Count > 0)
            {
                formed.EraMaps = [];
                foreach (var (year, snapshot) in history.Snapshots.OrderBy(kv => kv.Key))
                {
                    var eraHolders = nonWildCounties.ToDictionary(c => c, c => c);
                    formed.EraMaps[year] = FromFormation(snapshot, all, development, weight, eraHolders,
                        countyAdj, cfg, new Rng(cfg.Seed ^ 0x2E18 ^ year), quiet: true);
                    formed.EraMaps[year].CountyAdjacency = countyAdj;
                }
            }

            return formed;
        }

        // --- Step 0: Countries the export drew ---
        //
        // One realm per Azgaar state, which is what makes the realm map read like the export rather
        // than like our own clustering. When there is one, the generated empire and kingdom
        // selection below is skipped entirely: it would hand independence to titles the export never
        // drew and split the countries it did.

        if (stateTitles is not null)
        {
            var countries = stateTitles.Values.ToHashSet();

            // Ascending by tier: a duchy-sized country claims its capital before the kingdom that
            // contains it goes looking for one, and the kingdom then steps around it. Without this a
            // small country inside a larger neighbour's de jure kingdom shares its ruler, and one of
            // the two stops existing.
            foreach (var (countryId, top) in stateTitles.OrderBy(kv => Rank(kv.Value)).ThenBy(kv => kv.Key))
            {
                if (weight.GetValueOrDefault(top) <= 0) continue;

                var foreign = countries.Where(t => t != top).ToHashSet();
                if (stated!.Seats is { } seats && seats.TryGetValue(countryId, out var seat)
                    && RealizeAt(top, seat, realized, holderCounty, foreign))
                    continue;

                RealizeChain(top, realized, holderCounty, weight, foreign,
                             MainBlock(top, countyAdj, weight, foreign));
            }

            // Internal vassals: most duchies inside a country get their own duke, so a kingdom is a
            // realm with a court rather than one character holding everything. When the source says
            // which titles its vassals held (vanilla's history does), exactly those — kingdoms
            // before duchies — rather than a roll.
            if (stated!.VassalTitles is { } vassalTitles)
            {
                foreach (var title in vassalTitles.Where(t => t.Tier is "k" or "d")
                                                  .OrderByDescending(Rank).ThenBy(t => t.Index))
                {
                    if (weight.GetValueOrDefault(title) <= 0 || realized.Contains(title)) continue;
                    if (countries.Contains(title)) continue;

                    RealizeChain(title, realized, holderCounty, weight,
                                 avoid: null, MainBlock(title, countyAdj, weight));
                }
            }
            else
            foreach (var (_, top) in stateTitles.OrderBy(kv => kv.Key))
            {
                holderCounty.TryGetValue(top, out var capital);

                foreach (var duchy in Titles.Flatten([top]).Where(t => t.Tier == "d"))
                {
                    if (weight.GetValueOrDefault(duchy) <= 0) continue;
                    if (holderCounty.TryGetValue(duchy, out var held) && held == capital) continue;
                    if (!rng.Chance(0.85)) continue;

                    RealizeChain(duchy, realized, holderCounty, weight,
                                 avoid: null, MainBlock(duchy, countyAdj, weight));
                }
            }
        }

        // --- Step 1: Realize Empires ---
        var validEmpires = fromExport
            ? []
            : empires.Where(e => weight.GetValueOrDefault(e) > 0).ToList();
        int targetEmpires = cfg.EmpireTitleShare <= 0 ? 0
            : Math.Max(1, (int)Math.Round(validEmpires.Count * cfg.EmpireTitleShare));

        var chosenEmpires = validEmpires
            .OrderByDescending(e => weight.GetValueOrDefault(e))
            .Take(targetEmpires)
            .ToList();

        foreach (var emp in chosenEmpires)
        {
            RealizeChain(emp, realized, holderCounty, weight,
                         avoid: null, MainBlock(emp, countyAdj, weight));
        }

        // --- Step 2: Realize Kingdoms ---
        var realizedKingdoms = new HashSet<Title>();

        // 2A. Subordinate Kingdoms under Empires (Vassal Kings)
        foreach (var emp in chosenEmpires)
        {
            // Not indexed: RealizeChain declines a title with no seat it may hold, so an empire is
            // no longer guaranteed to be in the map by the time this reads it.
            holderCounty.TryGetValue(emp, out var empCap);

            foreach (var k in emp.Children)
            {
                if (weight.GetValueOrDefault(k) <= 0) continue;

                if (holderCounty.TryGetValue(k, out var kHolder) && kHolder == empCap)
                {
                    realizedKingdoms.Add(k);
                    continue;
                }

                if (rng.Chance(0.75))
                {
                    RealizeChain(k, realized, holderCounty, weight,
                                 avoid: null, MainBlock(k, countyAdj, weight));
                    realizedKingdoms.Add(k);
                }
            }
        }

        // 2B. Independent Kingdoms outside of Empires
        var independentKingdoms = fromExport ? [] : empires
            .Where(e => !chosenEmpires.Contains(e))
            .SelectMany(e => e.Children)
            .Where(k => weight.GetValueOrDefault(k) > 0)
            .ToList();

        int targetIndepKingdoms = cfg.KingdomTitleShare <= 0 ? 0
            : Math.Max(1, (int)Math.Round(independentKingdoms.Count * cfg.KingdomTitleShare));

        var chosenIndepKingdoms = independentKingdoms
            .OrderByDescending(k => weight.GetValueOrDefault(k))
            .Take(targetIndepKingdoms)
            .ToList();

        foreach (var king in chosenIndepKingdoms)
        {
            RealizeChain(king, realized, holderCounty, weight,
                         avoid: null, MainBlock(king, countyAdj, weight));
            realizedKingdoms.Add(king);
        }

        // --- Step 3: Feudal Vassal Consolidation (Duchies) ---
        foreach (var emp in chosenEmpires)
        {
            foreach (var k in emp.Children)
            {
                EnsureKingdomDuchiesRealized(k, realized, holderCounty, weight, rng, isUnderActiveRealm: true, countyAdj);
            }
        }

        foreach (var k in chosenIndepKingdoms)
        {
            EnsureKingdomDuchiesRealized(k, realized, holderCounty, weight, rng, isUnderActiveRealm: true, countyAdj);
        }

        var unruledKingdoms = fromExport ? [] : empires
            .Where(e => !chosenEmpires.Contains(e))
            .SelectMany(e => e.Children)
            .Where(k => !chosenIndepKingdoms.Contains(k))
            .ToList();

        foreach (var k in unruledKingdoms)
        {
            EnsureKingdomDuchiesRealized(k, realized, holderCounty, weight, rng, isUnderActiveRealm: false, countyAdj,
                                         cfg.DuchyTitleShare);
        }

        // --- Step 3b: Personal Demesne ---
        //
        // Every county starts as its own count's, and a higher title only ever redirected ONE county
        // to its holder — so a king's personal domain was a single county, exactly what each of his
        // counts held. Nothing in the generation made a liege the strongest man in his own realm.
        //
        // That is invisible under feudalism (it just reads as an unusually factious map) but the
        // nomad rules score it directly: obedience_value docks a vassal 500 for a larger army and
        // another 500 for a larger herd than his overlord, so a coin-flip on troop counts was
        // deciding whether a khan's vassals obeyed him at all.
        //
        // Kept off the imported path for now — the export decides its own realms and this would
        // quietly redraw them.
        if (!fromExport)
        {
            GrantDemesne(holderCounty, weight, countyAdj);
        }

        // --- Step 4: Resolve Primary Titles and Lieges ---
        var primary = new Dictionary<Title, Title>();
        foreach (var (title, county) in holderCounty)
        {
            if (!primary.TryGetValue(county, out var current) || Rank(title) > Rank(current))
                primary[county] = title;
        }

        // Which country each state title is, for the override below.
        var countryOf = new Dictionary<Title, int>();
        if (stateTitles is not null)
            foreach (var (id, title) in stateTitles)
                if (!countryOf.ContainsKey(title)) countryOf[title] = id;

        var liege = new Dictionary<Title, Title>();
        var origin = new Dictionary<Title, LiegeOrigin>();
        foreach (var (county, top) in primary)
        {
            for (var above = top.Parent; above is not null; above = above.Parent)
            {
                if (!holderCounty.TryGetValue(above, out var lord) || lord == county) continue;

                // The export's own answer about who owns this ground outranks the terrain test.
                //
                // Contiguity below is a heuristic for a world we invented, and it is measured against
                // crossings a medieval realm plausibly spanned — the widest is about a hundred vanilla
                // pixels. Azgaar is under no such rule: it drew Ignisar across an ocean seven times
                // that, and CK3 is perfectly happy with an overseas realm. Refusing the link there
                // did not make the map more plausible, it left nineteen duchies of a country the
                // export had drawn as one with no liege at all.
                //
                // Narrow on purpose. It fires only where the export names *both* ends as the same
                // country, so ground Azgaar left unclaimed is still governed by the terrain test —
                // an empty island is not a province of whoever happens to own it de jure.
                bool sameCountry = stated is not null
                                && countryOf.TryGetValue(above, out int state)
                                && state > 0
                                && stated.CountryOf(county) == state;

                // Ensure realm contiguity: never link across wilderness
                if (!sameCountry && countyAdj != null && !IsReachable(county, lord, countyAdj))
                    continue;

                liege[top] = above;
                origin[top] = LiegeOrigin.DeJure;
                break;
            }
        }

        List<(Title, Title)>? boundTributaries = null;
        List<(Title, Title, string)>? boundRelations = null;
        var boundWars = new List<StatedWar>();

        if (stateTitles is not null)
        {
            // Azgaar's own vassalage, which is the only liege relation the export actually states.
            // Applied after the de jure walk so it overrides it rather than competing with it.
            int vassals = 0;
            var suzerained = new HashSet<Title>();
            var tributaries = new List<(Title Tributary, Title Suzerain)>();

            foreach (var (vassalId, suzerain) in stated!.Vassalage)
            {
                if (!stateTitles.TryGetValue(vassalId, out var vassalTitle)) continue;
                if (!stateTitles.TryGetValue(suzerain, out var suzerainTitle)) continue;
                if (vassalTitle == suzerainTitle) continue;

                if (!holderCounty.TryGetValue(suzerainTitle, out var suzerainSeat)) continue;
                if (!holderCounty.TryGetValue(vassalTitle, out var vassalSeat)) continue;
                if (vassalSeat == suzerainSeat) continue;

                // No contiguity test here, unlike the de jure walk's heuristic above. The export
                // states this homage outright, and an overseas vassal is a thing CK3 seats happily;
                // dropping it for want of a land bridge left the vassal independent for no reason
                // the export would recognise.

                // CK3 will not seat a vassal at his lord's own rank, and the export is perfectly
                // happy to call one kingdom the vassal of another — Ondrerol states six such pairs.
                // Written through unchecked they produce `k_a = { liege = k_b }`, which is not a
                // relation the game can represent.
                //
                // Tribute is: a tributary keeps its own rank and realm and pays its suzerain, which
                // is what a kingdom bowing to a kingdom is. Neither repair of the liege link would
                // be better — promoting the lord needs an empire the export never drew, demoting
                // the vassal contradicts the rank it did. Started at game start, see Tributaries.
                if (Rank(suzerainTitle) <= Rank(vassalTitle))
                {
                    tributaries.Add((vassalTitle, suzerainTitle));
                    continue;
                }

                liege[vassalTitle] = suzerainTitle;
                origin[vassalTitle] = LiegeOrigin.Export;
                suzerained.Add(vassalTitle);
                vassals++;
            }

            // Every other country is independent, whatever the de jure tree says. A small state
            // sitting inside a larger neighbour's de jure kingdom is a country in its own right, and
            // leaving the walk's answer in place is what quietly annexed it.
            int freed = 0;
            foreach (var title in stateTitles.Values)
            {
                if (!liege.ContainsKey(title) || suzerained.Contains(title)) continue;
                liege.Remove(title);
                origin.Remove(title);
                freed++;
            }

            if (freed > 0)
                Console.WriteLine($"  realms: freed {freed} states the de jure tree had made vassals");

            // By distinct holder, not by absent liege: two state titles sharing one character are
            // one realm however the liege table reads, and counting them apart is what made an
            // earlier version report nine independent states on a map that had eight.
            int shared = stateTitles.Values.Count()
                       - stateTitles.Values.Select(t => holderCounty.GetValueOrDefault(t))
                                           .Where(c => c is not null).Distinct().Count();

            int independent = stateTitles.Values.Count(t => !liege.ContainsKey(t)) - shared;

            if (shared > 0)
                Console.WriteLine($"  realms: {shared} states still share a ruler with a neighbour");

            Console.WriteLine($"  realms: bound to {stateTitles.Count} {stated.Source} — " +
                              $"{independent} independent, {vassals} vassal to a suzerain, "
                              + $"{tributaries.Count} tributary (a \"vassal\" of its lord's own rank)");

            boundTributaries = tributaries;
            boundRelations = StatedRelationsByTitle(stated, stateTitles);
            foreach (var (attacker, defender, name, years) in stated.Wars)
                if (stateTitles.TryGetValue(attacker, out var ta) && stateTitles.TryGetValue(defender, out var td) && ta != td)
                    boundWars.Add(new StatedWar(ta, td, name, years));
        }

        var greatest = primary
            .OrderByDescending(kv => Rank(kv.Value))
            .ThenByDescending(kv => weight[kv.Value])
            .ThenBy(kv => kv.Key.Index)
            .Select(kv => kv.Key)
            .ToList();

        Report(primary, liege);

        var map = new RealmMap
        {
            HolderCounty = holderCounty,
            Liege = liege,
            Origin = origin,
            Greatest = greatest,
            CountyAdjacency = countyAdj,
            StatedRelations = boundRelations,
        };

        if (boundTributaries is not null) map.Tributaries.AddRange(boundTributaries);
        map.StatedWars.AddRange(boundWars);
        return map;
    }

    /// <summary>
    /// The source's relations between countries, moved from its country ids onto their top
    /// titles. Null when the source states no relations at all (vanilla realms), so the
    /// prehistory keeps inventing them; an empty list means it stated only indifference.
    /// </summary>
    private static List<(Title, Title, string)>? StatedRelationsByTitle(StatedCountries stated,
        IReadOnlyDictionary<int, Title> stateTitles)
    {
        if (stated.Relations is null) return null;

        var result = new List<(Title, Title, string)>();
        foreach (var (a, b, relation) in stated.Relations)
            if (stateTitles.TryGetValue(a, out var ta) && stateTitles.TryGetValue(b, out var tb) && ta != tb)
                result.Add((ta, tb, relation));
        return result;
    }

    // =================================================================================================
    // Simulated realms
    // =================================================================================================

    /// <summary>
    /// Dresses the realms <see cref="Formation"/> grew in de jure titles.
    ///
    /// The simulation produces blobs of counties and a chain of homage between them, and knows
    /// nothing about the title tree. This is where the two meet: each realm is graded to a tier by
    /// how much of the world it holds, then given the de jure title of that tier it covers most of.
    /// A kingdom that took half of its neighbour's de jure ground still gets one kingdom title and
    /// simply holds the rest directly, which is both how CK3 works and what makes the finished
    /// political map stop agreeing with the de jure one.
    ///
    /// Three CK3 rules constrain everything here and are worth stating because breaking any of them
    /// produces a map that loads and then reads as broken. A vassal may not be the same tier as his
    /// liege. A ruler may not hold more counties directly than his domain limit without paying for
    /// it. And a title may have exactly one holder — hence <c>claimed</c>.
    /// </summary>
    private static RealmMap FromFormation(
        FormationHistory history,
        List<Title> all,
        Dictionary<Title, int> development,
        Dictionary<Title, int> weight,
        Dictionary<Title, Title> holderCounty,
        Dictionary<Title, HashSet<Title>> countyAdj,
        MapConfig cfg,
        Rng rng,
        bool quiet = false)
    {
        var map = new RealmMap { HolderCounty = holderCounty, Liege = [], History = history };

        // Homage across ground the vassal cannot actually cross. The same test the de jure walk
        // applies, for the same reason: a ruler whose lord is unreachable is not a vassal, he is an
        // independent neighbour the map is lying about.
        int unreachable = 0;
        foreach (var p in history.Polities.OrderBy(p => p.Capital.Index))
        {
            if (p.Suzerain is null) continue;
            if (IsReachable(p.Capital, p.Suzerain.Capital, countyAdj)) continue;
            p.Suzerain = null;
            unreachable++;
        }

        // Rebuilt rather than assigned once, because the tier rules below cut homage as they go and
        // everything downstream — the title vote, the claiming order — asks this who is in whose
        // realm. Read stale, a lord went on being titled for ground that had just walked out on him.
        // RealmSize closes over the variable, so reassigning it is what updates both.
        Dictionary<Polity, List<Polity>> vassalsOf = [];

        void IndexVassals() => vassalsOf = history.Polities
            .Where(p => p.Suzerain is not null)
            .GroupBy(p => p.Suzerain!)
            .ToDictionary(g => g.Key, g => g.OrderBy(v => v.Capital.Index).ToList());

        IndexVassals();

        int RealmSize(Polity p) => p.Counties.Count
            + (vassalsOf.TryGetValue(p, out var vs) ? vs.Sum(RealmSize) : 0);

        var rank = FitTiers(history, RealmSize, weight, all, cfg);

        // A vassal must sit strictly below his lord. That is the only rule; the tier it lands on is
        // whatever is left over.
        //
        // Lords before vassals, which is why this walks by depth rather than by capital. Graded in
        // capital order, a king could be demoted by his own emperor *after* his duke had already
        // been graded against the rank he used to have — leaving the duke level with him, which the
        // backstop below then had to fix by cutting the homage entirely. Ordering the walk is what
        // turns those from severed relations into correct ones.
        //
        // A vassal left with no tier to stand on is folded into his lord's realm, not set free.
        // Freeing him was the old rule, and it was the single largest source of fragmentation on
        // the map: eight or nine clients a world walked out of realms they sat in the middle of,
        // which took independent realms from 18 to 26 and left every one of them an enclave inside
        // its former lord. Folded, his ground is carved up by Interior like the lord's own, so the
        // realm stays whole and his seat comes out a count (or a duke, under a king) inside it.
        int folded = 0;
        var gone = new HashSet<Polity>();
        foreach (var p in history.Polities.OrderBy(p => p.Depth).ThenBy(p => p.Capital.Index))
        {
            if (p.Suzerain is null) continue;

            rank[p] = Math.Min(rank[p], rank[p.Suzerain] - 1);

            // A duke may hold counts — CK3 allows it, and an earlier version of this did not, which
            // freed every client of every duke-tier realm on the map and inflated the count of
            // independent realms by a third. What a duke may not hold is a vassal that needs a
            // duchy of its own, and nobody at all may hold a vassal of their own tier.
            bool needsDuchy = p.Counties.Count > 1;
            if (rank[p] >= 1 && !(needsDuchy && rank[p] < 2)) continue;

            // Only a ruler of duke tier or better can take counts as vassals, so climb past any
            // single-county lord. An independent one at the top is promoted instead: holding the
            // folded ground, he has more than one county, which is what FitTiers makes a duke of.
            var into = p.Suzerain;
            while (rank[into] < 2 && into.Suzerain is not null) into = into.Suzerain;
            if (rank[into] < 2) rank[into] = 2;

            Fold(p, into);
            gone.Add(p);
            folded++;
        }

        history.Polities.RemoveAll(gone.Contains);
        IndexVassals();

        // --- Titles ---------------------------------------------------------------------------
        var claimed = new HashSet<Title>();
        var primaryOf = new Dictionary<Polity, Title>();

        // Greatest first, so an emperor takes the de jure empire he covers most of before the kings
        // beneath him go looking for something to be called.
        foreach (var p in history.Polities
                     .OrderByDescending(p => rank[p])
                     .ThenByDescending(RealmSize)
                     .ThenBy(p => p.Capital.Index))
        {
            var title = ClaimTitle(p, rank[p], claimed, vassalsOf);
            primaryOf[p] = title;
            claimed.Add(title);
            holderCounty[title] = p.Capital;
            rank[p] = Rank(title);
        }

        // --- Homage ----------------------------------------------------------------------------
        // Checked again against the titles actually claimed, not against the tiers asked for. A
        // lord who wanted an empire and found every one taken comes out a king, and his king-tier
        // vassal then has nowhere to stand. Folded for the same reason as above; his claimed title
        // is handed back, since a vassal of equal rank cannot keep it inside the lord's realm.
        //
        // Lords before vassals again, so a vassal whose own lord was just folded is judged against
        // the ruler he now answers to.
        gone.Clear();
        foreach (var p in history.Polities.OrderBy(p => p.Depth).ThenBy(p => p.Capital.Index))
        {
            if (p.Suzerain is null || Rank(primaryOf[p]) < Rank(primaryOf[p.Suzerain])) continue;

            var into = p.Suzerain;
            while (Rank(primaryOf[into]) < 2 && into.Suzerain is not null) into = into.Suzerain;

            var title = primaryOf[p];
            claimed.Remove(title);
            holderCounty.Remove(title);
            Fold(p, into);
            gone.Add(p);
            folded++;
        }

        history.Polities.RemoveAll(gone.Contains);

        foreach (var p in history.Polities.OrderBy(p => p.Capital.Index))
            if (p.Suzerain is not null)
                map.SetLiege(primaryOf[p], primaryOf[p.Suzerain], LiegeOrigin.Conquest);

        // --- The inside of each realm ----------------------------------------------------------
        double dukeChance = Math.Clamp(cfg.DuchyTitleShare + 0.35, 0.05, 0.95);
        int dukes = 0, counts = 0;

        foreach (var p in history.Polities.OrderBy(p => p.Capital.Index))
            Interior(p, primaryOf[p], rank[p]);

        // --- Report ----------------------------------------------------------------------------
        var primary = new Dictionary<Title, Title>();
        foreach (var (title, county) in holderCounty)
            if (!primary.TryGetValue(county, out var current) || Rank(title) > Rank(current))
                primary[county] = title;

        map.Greatest = primary
            .OrderByDescending(kv => Rank(kv.Value))
            .ThenByDescending(kv => weight.GetValueOrDefault(kv.Value))
            .ThenBy(kv => kv.Key.Index)
            .Select(kv => kv.Key)
            .ToList();

        // An additional bookmark's map is reported once, by BookmarkEras, rather than as a second
        // copy of this block.
        if (quiet) return map;

        if (unreachable > 0 || folded > 0)
            Console.WriteLine($"  realms: {unreachable} vassals could not reach their lord (set free), " +
                              $"{folded} had no tier to stand on (folded into their lord's realm)");

        Console.WriteLine($"  realms: {history.Polities.Count} simulated realms titled — " +
                          $"{dukes} internal duchies, {counts} vassal counties");

        Report(primary, map.Liege);
        Console.WriteLine($"  realms: vassalage by origin — {map.OriginTally()}");

        return map;

        // -----------------------------------------------------------------------------------------

        // Hands a vassal's counties, and his own vassals, to a ruler above him. The caller removes
        // him from history.Polities; Owner is kept in step so the history still says who holds what.
        void Fold(Polity p, Polity into)
        {
            foreach (var c in p.Counties)
            {
                into.Counties.Add(c);
                history.Owner[c] = into;
            }
            p.Counties.Clear();

            foreach (var v in history.Polities.Where(v => v.Suzerain == p))
                v.Suzerain = into;
            p.Suzerain = null;
        }

        // The de jure title of the given rank that this realm covers most of, dropping a tier at a
        // time until something unclaimed turns up. The capital's own county title is the floor, and
        // is always available because two realms never share a capital.
        Title ClaimTitle(Polity p, int want, HashSet<Title> taken,
                         Dictionary<Polity, List<Polity>> vassals)
        {
            // Voted on by the whole realm, vassals included: an emperor should be named for the
            // ground his realm covers, not for the corner of it he holds in his own hands.
            var realm = new List<Title>();
            void Gather(Polity q)
            {
                realm.AddRange(q.Counties);
                if (vassals.TryGetValue(q, out var vs)) foreach (var v in vs) Gather(v);
            }
            Gather(p);

            for (int r = want; r >= 2; r--)
            {
                var votes = new Dictionary<Title, int>();
                foreach (var c in realm)
                {
                    var a = AncestorAtRank(c, r);
                    if (a is null || taken.Contains(a)) continue;
                    votes[a] = votes.GetValueOrDefault(a) + 1;
                }

                if (votes.Count > 0)
                {
                    return votes.OrderByDescending(kv => kv.Value)
                                .ThenBy(kv => kv.Key.Index)
                                .First().Key;
                }
            }

            return p.Capital;
        }

        // Carves a realm's own counties up between its ruler, his dukes and his counts.
        //
        // Without this a simulated kingdom is one character personally holding forty counties, which
        // CK3 renders as a ruler drowning in domain penalties and a realm with no court in it. The
        // de jure duchies are the seams cut along — they are the only sensible grouping available,
        // and a duke whose duchy is half in his liege's realm and half in somebody else's is exactly
        // the texture the whole exercise is for.
        void Interior(Polity p, Title primaryTitle, int r)
        {
            var byDuchy = new Dictionary<Title, List<Title>>();
            var loose = new List<Title>();

            foreach (var c in p.Counties.OrderBy(c => c.Index))
            {
                var duchy = AncestorAtRank(c, 2);

                // A county with no duchy over it has no group to be cut into. Skipping it silently
                // is what the first version did, and it leaves the county holding itself with no
                // liege at all — an independent count sitting inside somebody's realm, which reads
                // on the map as a hole rather than as a mistake.
                if (duchy is null) { loose.Add(c); continue; }

                if (!byDuchy.TryGetValue(duchy, out var list)) byDuchy[duchy] = list = [];
                list.Add(c);
            }

            var capitalDuchy = AncestorAtRank(p.Capital, 2);

            // The ruler's own duchy, when it is going spare. Costs nothing and stops a king whose
            // primary title is a kingdom from holding no duchy at all.
            if (r >= 3 && capitalDuchy is not null && claimed.Add(capitalDuchy))
                holderCounty[capitalDuchy] = p.Capital;

            var demesne = new HashSet<Title> { p.Capital };
            holderCounty[p.Capital] = p.Capital;

            // Nothing below a count to grant to, so a realm that ended up with only its capital's
            // county title holds the rest in hand. Rare, and only reachable when every de jure
            // duchy it touches was already spoken for.
            if (r < 2)
            {
                foreach (var c in p.Counties) holderCounty[c] = p.Capital;
                return;
            }

            int demesneCap = r >= 3 ? 3 : 2;

            // The ruler's own counties: his capital plus whatever borders what he already holds.
            if (capitalDuchy is not null && byDuchy.TryGetValue(capitalDuchy, out var home))
            {
                foreach (var c in home.Where(c => c != p.Capital)
                                      .OrderByDescending(c => development.GetValueOrDefault(c))
                                      .ThenBy(c => c.Index))
                {
                    if (demesne.Count >= demesneCap) break;
                    if (!countyAdj.TryGetValue(c, out var near) || !near.Any(demesne.Contains)) continue;
                    demesne.Add(c);
                    holderCounty[c] = p.Capital;
                }
            }

            foreach (var (duchy, group) in byDuchy.OrderByDescending(kv => kv.Value.Count)
                                                  .ThenBy(kv => kv.Key.Index))
            {
                var spare = group.Where(c => !demesne.Contains(c)).ToList();
                if (spare.Count == 0) continue;

                // A duke, when the realm is big enough to have one and the duchy is going spare.
                // Never under a duke-tier realm: that would be a vassal of his liege's own rank.
                if (r >= 3 && spare.Count >= 2 && !claimed.Contains(duchy) && rng.Chance(dukeChance))
                {
                    var seat = spare.OrderByDescending(c => development.GetValueOrDefault(c))
                                    .ThenBy(c => c.Index).First();

                    claimed.Add(duchy);
                    holderCounty[duchy] = seat;
                    holderCounty[seat] = seat;
                    map.SetLiege(duchy, primaryTitle, LiegeOrigin.Conquest);
                    dukes++;

                    var his = new HashSet<Title> { seat };
                    foreach (var c in spare.Where(c => c != seat)
                                           .OrderByDescending(c => development.GetValueOrDefault(c))
                                           .ThenBy(c => c.Index))
                    {
                        if (his.Count < 2)
                        {
                            his.Add(c);
                            holderCounty[c] = seat;
                            continue;
                        }

                        holderCounty[c] = c;
                        map.SetLiege(c, duchy, LiegeOrigin.Conquest);
                        counts++;
                    }

                    continue;
                }

                // Otherwise everything left over is a count answering to the realm's ruler — under
                // his own duchy title where he has one, so the chain reads count → duke → king.
                var above = duchy == capitalDuchy && holderCounty.GetValueOrDefault(duchy) == p.Capital
                    ? duchy
                    : primaryTitle;

                foreach (var c in spare)
                {
                    if (c == above) continue;
                    holderCounty[c] = c;
                    map.SetLiege(c, above, LiegeOrigin.Conquest);
                    counts++;
                }
            }

            foreach (var c in loose.Where(c => !demesne.Contains(c)))
            {
                holderCounty[c] = c;
                map.SetLiege(c, primaryTitle, LiegeOrigin.Conquest);
                counts++;
            }
        }
    }

    /// <summary>
    /// The de jure title of <paramref name="rank"/> that <paramref name="county"/> belongs to.
    /// </summary>
    private static Title? AncestorAtRank(Title county, int rank)
    {
        for (var t = county; t is not null; t = t.Parent)
            if (Rank(t) == rank) return t;
        return null;
    }

    /// <summary>
    /// Grades every simulated realm to a tier, and this is where the share knobs finally land.
    ///
    /// They are not quotas any more. A realm qualifies for a tier by absolute size relative to the
    /// map — a kingdom is a realm about the size of a de jure kingdom — and the share only trims the
    /// top when the simulation produced far more of a tier than the world was configured to want.
    /// It never promotes: a run that fragmented into forty duchies gets zero emperors no matter what
    /// <see cref="MapConfig.EmpireTitleShare"/> says, which is the entire difference from the old
    /// allocation and the reason a world can now come out looking like something other than itself.
    /// </summary>
    private static Dictionary<Polity, int> FitTiers(
        FormationHistory history,
        Func<Polity, int> realmSize,
        Dictionary<Title, int> weight,
        List<Title> all,
        MapConfig cfg)
    {
        int counties = history.Owner.Count;
        int deJureDuchies = Math.Max(1, all.Count(t => t.Tier == "d" && weight.GetValueOrDefault(t) > 0));
        int deJureKingdoms = Math.Max(1, all.Count(t => t.Tier == "k" && weight.GetValueOrDefault(t) > 0));
        int deJureEmpires = Math.Max(1, all.Count(t => t.Tier == "e" && weight.GetValueOrDefault(t) > 0));

        double avgKingdom = (double)counties / deJureKingdoms;

        // Both thresholds hang off the kingdom, and the empire deliberately does not hang off the
        // de jure empire count. That count is an artifact of how the clustering happened to cut the
        // map — a world with one de jure empire on it would need a realm holding the entire
        // landmass to qualify, so no run could ever produce an emperor. An empire is a realm worth
        // about two and a bit kingdoms, which is both what CK3 means by one and a figure that means
        // the same thing on any map.
        double kingdomAt = avgKingdom * 0.50;
        double empireAt = avgKingdom * 2.20;

        var rank = new Dictionary<Polity, int>();
        foreach (var p in history.Polities)
        {
            int size = realmSize(p);
            rank[p] = size >= empireAt ? 4
                    : size >= kingdomAt ? 3
                    : p.Counties.Count > 1 ? 2
                    : 1;
        }

        // The trim. A tier that came out far more crowded than the configured share wants has its
        // smallest members demoted; one that came out sparse is left alone.
        void Trim(int tier, double share, int deJureCount)
        {
            int target = share <= 0 ? 0 : Math.Max(1, (int)Math.Round(deJureCount * share));
            int ceiling = Math.Max(target, (int)Math.Round(target * 1.75));

            var held = history.Polities.Where(p => rank[p] == tier)
                .OrderByDescending(realmSize)
                .ThenBy(p => p.Capital.Index)
                .ToList();

            if (held.Count <= ceiling) return;

            foreach (var p in held.Skip(ceiling)) rank[p] = tier - 1;
        }

        Trim(4, cfg.EmpireTitleShare, deJureEmpires);
        Trim(3, cfg.KingdomTitleShare, deJureKingdoms);

        return rank;
    }

    /// <summary>
    /// Folds a few nearby unclaimed counties into each titled ruler's own hands, so that a liege
    /// holds visibly more than any one of his vassals.
    ///
    /// Counties are taken border-first and only from inside the ruler's own de jure empire, which
    /// keeps a demesne a contiguous block around the capital rather than a scatter of enclaves.
    /// Targets are deliberately small — three counties for a king or emperor, two for a duke — to
    /// stay inside CK3's starting domain limits, which nomads sit one below.
    /// </summary>
    private static void GrantDemesne(
        Dictionary<Title, Title> holderCounty,
        Dictionary<Title, int> weight,
        Dictionary<Title, HashSet<Title>>? countyAdj)
    {
        // The highest title each ruler answers for, and every county that already seats one.
        var topTitle = new Dictionary<Title, Title>();
        var spokenFor = new HashSet<Title>();

        foreach (var (title, county) in holderCounty)
        {
            if (title.Tier == "c") continue;

            spokenFor.Add(county);
            if (!topTitle.TryGetValue(county, out var current) || Rank(title) > Rank(current))
                topTitle[county] = title;
        }

        // Free means the county still holds itself and no higher title seats its ruler there — in
        // other words, an independent count with nothing above him. Those are the only ones a liege
        // may absorb; taking a realized duke's capital would delete the duke.
        var free = holderCounty
            .Where(kv => kv.Key.Tier == "c" && kv.Value == kv.Key && !spokenFor.Contains(kv.Key))
            .Select(kv => kv.Key)
            .ToHashSet();

        int granted = 0;

        // Biggest first, so an emperor settles his capital duchy before the dukes beneath him carve
        // the same counties up.
        foreach (var (capital, title) in topTitle.OrderByDescending(kv => Rank(kv.Value))
                                                 .ThenByDescending(kv => weight.GetValueOrDefault(kv.Value))
                                                 .ThenBy(kv => kv.Key.Index))
        {
            int target = title.Tier switch { "e" or "k" => 3, "d" => 2, _ => 1 };
            var held = new HashSet<Title> { capital };

            while (held.Count < target)
            {
                var pick = NextDemesneCounty(capital, held, free, countyAdj, weight);
                if (pick is null) break;

                free.Remove(pick);
                held.Add(pick);
                holderCounty[pick] = capital;
                granted++;
            }
        }

        if (granted > 0)
            Console.WriteLine($"  realms: {granted} counties folded into their liege's personal demesne");
    }

    private static Title? NextDemesneCounty(
        Title capital,
        HashSet<Title> held,
        HashSet<Title> free,
        Dictionary<Title, HashSet<Title>>? countyAdj,
        Dictionary<Title, int> weight)
    {
        IEnumerable<Title> candidates = free;

        if (countyAdj is not null)
        {
            var bordering = new HashSet<Title>();
            foreach (var owned in held)
            {
                if (!countyAdj.TryGetValue(owned, out var neighbors)) continue;
                foreach (var n in neighbors)
                    if (free.Contains(n)) bordering.Add(n);
            }

            if (bordering.Count == 0) return null;
            candidates = bordering;
        }

        return candidates
            .Select(c => (County: c, Kinship: DeJureKinship(capital, c)))
            .Where(x => x.Kinship > 0)
            .OrderByDescending(x => x.Kinship)
            .ThenByDescending(x => weight.GetValueOrDefault(x.County))
            .ThenBy(x => x.County.Index)
            .Select(x => x.County)
            .FirstOrDefault();
    }

    /// <summary>
    /// How close two counties sit in the de jure tree: 3 for the same duchy, 2 for the same
    /// kingdom, 1 for the same empire, 0 for no shared ancestor at all.
    /// </summary>
    private static int DeJureKinship(Title a, Title b)
    {
        var duchyA = a.Parent;
        var duchyB = b.Parent;
        if (duchyA is null || duchyB is null) return 0;
        if (duchyA == duchyB) return 3;

        var kingdomA = duchyA.Parent;
        var kingdomB = duchyB.Parent;
        if (kingdomA is null || kingdomB is null) return 0;
        if (kingdomA == kingdomB) return 2;

        var empireA = kingdomA.Parent;
        var empireB = kingdomB.Parent;
        if (empireA is null || empireB is null) return 0;

        return empireA == empireB ? 1 : 0;
    }

    private static void EnsureKingdomDuchiesRealized(
        Title kingdom,
        HashSet<Title> realized,
        Dictionary<Title, Title> holderCounty,
        Dictionary<Title, int> weight,
        Rng rng,
        bool isUnderActiveRealm,
        Dictionary<Title, HashSet<Title>>? countyAdj = null,
        double independentDuchyShare = 0.5)
    {
        bool kingdomHeld = holderCounty.TryGetValue(kingdom, out var kingCap);

        foreach (var duchy in kingdom.Children)
        {
            if (weight.GetValueOrDefault(duchy) <= 0) continue;

            if (kingdomHeld && holderCounty.TryGetValue(duchy, out var dHolder) && dHolder == kingCap)
                continue;

            double chance = isUnderActiveRealm ? 0.95 : independentDuchyShare;

            if (rng.Chance(chance))
            {
                RealizeChain(duchy, realized, holderCounty, weight,
                             avoid: null, MainBlock(duchy, countyAdj, weight));
            }
        }
    }

    /// <summary>
    /// Seats a holder of <paramref name="title"/>, and every tier between it and his capital, in the
    /// one county the descent lands on.
    ///
    /// Returns false when the descent cannot reach a county it is allowed to hold — every child
    /// belongs to another country, or none of them reach <paramref name="allowed"/>. Nothing is
    /// realized in that case: a title with no seat of its own is better left unheld than seated in
    /// somebody else's capital.
    /// </summary>
    /// <summary>
    /// <see cref="RealizeChain"/> with the seat given rather than found: every title from
    /// <paramref name="title"/> down to <paramref name="seat"/> is held from that county. False —
    /// and nothing changed — when the seat is not under the title, is already someone's, or the
    /// way down passes through another country's title.
    /// </summary>
    private static bool RealizeAt(Title title, Title seat, HashSet<Title> realized,
        Dictionary<Title, Title> holderCounty, HashSet<Title> foreign)
    {
        var path = new List<Title>();
        for (var t = seat.Parent; t is not null; t = t.Parent)
        {
            path.Add(t);
            if (t == title) break;
        }

        if (path.Count == 0 || path[^1] != title) return false;
        if (path.Any(t => t != title && foreign.Contains(t))) return false;
        if (path.Any(t => t != title && realized.Contains(t))) return false;

        foreach (var step in path)
        {
            realized.Add(step);
            holderCounty[step] = seat;
        }

        return true;
    }

    private static bool RealizeChain(
        Title title,
        HashSet<Title> realized,
        Dictionary<Title, Title> holderCounty,
        Dictionary<Title, int> weight,
        HashSet<Title>? avoid = null,
        HashSet<Title>? allowed = null)
    {
        if (Descend(title, weight, avoid, allowed) is not { } path) return false;

        var capital = path[^1];

        foreach (var step in path)
        {
            if (step.Tier == "c") break;
            realized.Add(step);
            holderCounty[step] = capital;
        }

        return true;
    }

    /// <summary>
    /// The chain from <paramref name="title"/> down to the county its holder sits in — its strongest
    /// child, all the way down — or null when no such county is reachable.
    ///
    /// <paramref name="avoid"/> names children the descent must step around. It exists for imported
    /// maps, where a small country can be a duchy inside a larger neighbour's de jure kingdom: left
    /// alone the descent takes the strongest duchy, which *is* that country, and the neighbour's
    /// king comes out holding it — so the two states share one character and one of them stops
    /// existing. Skipping it takes the second-strongest instead, which is the same rule with one
    /// exception rather than a different rule.
    ///
    /// Returns the whole path rather than just its end so that <see cref="RealizeChain"/> seats the
    /// tiers on the way down from the same walk that chose the capital. Walking it twice was fine
    /// only while both walks agreed, which is a property no future filter here is obliged to keep.
    /// </summary>
    private static List<Title>? Descend(Title title, Dictionary<Title, int> weight,
        HashSet<Title>? avoid = null, HashSet<Title>? allowed = null)
    {
        var path = new List<Title> { title };

        while (path[^1].Tier != "c")
        {
            var next = Strongest(path[^1], weight, avoid, allowed);
            if (next is null) return null;
            path.Add(next);
        }

        return path;
    }

    private static Title? Strongest(Title title, Dictionary<Title, int> weight,
        HashSet<Title>? avoid = null, HashSet<Title>? allowed = null)
    {
        var children = title.Children.AsEnumerable();

        // Refused rather than ignored when it leaves nothing to pick.
        //
        // This used to fall back to the full child list "because a shared capital beats none at all",
        // and the case that triggers it is precisely the one that must not be allowed: a title whose
        // every child is another country has no ground of its own. On the Lumbaris export the single
        // child of Ignisar's kingdom tier was Hauls, so the fallback fired, the emperor of Ignisar
        // was seated in Hauls, and the contiguity test then refused to make anyone in Ignisar proper
        // his vassal — 43% of his own empire, split across fourteen realms.
        if (avoid is { Count: > 0 }) children = children.Where(c => !avoid.Contains(c));

        // Only where the title's own main block reaches. Development alone picks the richest county
        // anywhere in the subtree, and on a country with an island exclave that is the island: Zraz's
        // king was seated on a two-county island and held three per cent of his kingdom.
        if (allowed is not null) children = children.Where(c => Reaches(c, allowed));

        return Strongest([.. children], weight);
    }

    /// <summary>Whether any county under <paramref name="title"/> is in <paramref name="allowed"/>.</summary>
    private static bool Reaches(Title title, HashSet<Title> allowed)
        => title.Tier == "c"
            ? allowed.Contains(title)
            : title.Children.Any(c => Reaches(c, allowed));

    /// <summary>
    /// The counties of <paramref name="title"/> that lie in its largest contiguous block, or null
    /// when there is no adjacency graph to measure against.
    ///
    /// A capital outside the main block is not a cosmetic problem. The liege walk in
    /// <see cref="Build"/> refuses to link a vassal to a lord his county cannot reach, so a ruler
    /// seated in an exclave loses every vassal on his mainland at once — which is how a map with
    /// twelve countries on it came out with a hundred and thirty-six independent realms.
    ///
    /// Counties under an avoided child are left out of the measurement as well as out of the descent,
    /// so a country's main block is its own ground rather than its ground plus a neighbour's.
    /// </summary>
    private static HashSet<Title>? MainBlock(Title title,
        Dictionary<Title, HashSet<Title>>? countyAdj,
        Dictionary<Title, int> weight,
        HashSet<Title>? avoid = null)
    {
        if (countyAdj is null) return null;

        var owned = new List<Title>();
        Collect(title);

        if (owned.Count == 0) return null;

        var members = owned.ToHashSet();
        var seen = new HashSet<Title>();
        HashSet<Title>? best = null;

        // Seeded in tree order rather than in hash order, so that two blocks of equal size always
        // resolve the same way and the same export produces the same map twice.
        foreach (var start in owned)
        {
            if (!seen.Add(start)) continue;

            var block = new HashSet<Title> { start };
            var queue = new Queue<Title>();
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                if (!countyAdj.TryGetValue(queue.Dequeue(), out var near)) continue;

                foreach (var next in near)
                {
                    if (!members.Contains(next) || !block.Add(next)) continue;
                    seen.Add(next);
                    queue.Enqueue(next);
                }
            }

            if (best is null || block.Count > best.Count) best = block;
        }

        return best;

        void Collect(Title node)
        {
            if (node.Tier == "c")
            {
                if (weight.GetValueOrDefault(node) > 0) owned.Add(node);
                return;
            }

            foreach (var child in node.Children)
            {
                if (avoid is not null && avoid.Contains(child)) continue;
                Collect(child);
            }
        }
    }

    private static Title? Strongest(IReadOnlyList<Title> children, Dictionary<Title, int> weight)
        => children.Count == 0
            ? null
            : children.OrderByDescending(c => weight.GetValueOrDefault(c))
                            .ThenBy(c => c.Index).First();

    private static Dictionary<Title, int> Weigh(List<Title> empires,
        Dictionary<Title, int> development, WildernessMap wilderness)
    {
        var weight = new Dictionary<Title, int>();
        foreach (var root in empires) Visit(root);
        return weight;

        int Visit(Title title)
        {
            int total = title.Tier == "c" && !wilderness.Contains(title)
                ? development.GetValueOrDefault(title) + 1
                : 0;
            foreach (var child in title.Children) total += Visit(child);

            weight[title] = total;
            return total;
        }
    }

    /// <summary>
    /// The settled counties inside a title's de jure border — the yardstick every hegemony pass
    /// measures against now that the crown covers a region rather than the whole map.
    /// </summary>
    private static HashSet<Title> SettledDeJure(Title title, WildernessMap wilderness)
        => [.. Titles.Flatten([title]).Where(t => t.Tier == "c" && !wilderness.Contains(t))];

    /// <summary>
    /// Hands the hegemony to the greatest realm inside it, for a map asked to start with one worn.
    ///
    /// Called after <see cref="Build"/> has finished rather than from inside it, and that ordering is
    /// the whole safety of the thing. The liege pass walks every county's de jure ancestors looking
    /// for a title somebody holds, and the hegemony is a de jure ancestor of every county there is —
    /// present during Build, it would have made its holder the liege of the entire map in one step.
    /// Granted afterwards it is what CK3 makes it: a claim over ground whose rulers answer to nobody.
    ///
    /// It goes to whoever actually rules the most ground <em>inside the hegemony's own border</em>,
    /// counted here rather than read off <see cref="RealmMap.Greatest"/>. That list sorts by the rank
    /// of a ruler's primary title first and only then by that title's <em>de jure</em> weight, so its
    /// head is whoever wears the grandest crown, not whoever commands the largest realm — and with
    /// imperial titles as sparse as <see cref="MapConfig.EmpireTitleShare"/> makes them, the grandest
    /// crown is routinely worn by someone holding two counties inside a de jure empire that never
    /// formed. Handing such a ruler the world reads exactly as wrong as it is.
    ///
    /// Inside the border, because the hegemony is a region: the greatest realm on the map may sit on
    /// the far side of the world from the ground this crown claims, and crowning them would put the
    /// hegemon outside their own hegemony — with every expansion below then dragged across the map
    /// to reach it. The greatest realm *of the region* is the one the title is about.
    /// </summary>
    /// <returns>The hegemony, when there was one to grant and somebody to grant it to.</returns>
    public static Title? CrownHegemon(RealmMap realms, List<Title> empires, WildernessMap wilderness)
    {
        if (Titles.HegemonyOf(empires) is not { } hegemony) return null;
        if (realms.HolderCounty.ContainsKey(hegemony)) return null;

        var (primaryOf, realmCounties, members) = RealmSizes(realms, empires, wilderness);
        if (realmCounties.Count == 0) return null;

        var inside = SettledDeJure(hegemony, wilderness);
        var held = realmCounties.Keys.ToDictionary(seat => seat, seat => members[seat].Count(inside.Contains));

        // Size inside the hegemony decides it. Holding an empire only breaks a tie, so a great king
        // outranks a titular emperor, and the seat index breaks the rest so the same world always
        // crowns the same ruler.
        var emperorSeats = empires
            .Where(realms.HolderCounty.ContainsKey)
            .Select(e => realms.HolderCounty[e])
            .ToHashSet();

        var chosen = held
            .Where(kv => kv.Value > 0)
            .OrderByDescending(kv => kv.Value)
            .ThenByDescending(kv => emperorSeats.Contains(kv.Key))
            .ThenBy(kv => kv.Key.Index)
            .Select(kv => (Title?)kv.Key)
            .FirstOrDefault();

        // Nobody at all inside the border is possible in principle — a hegemony drawn entirely over
        // wilderness — and there is nothing to crown there.
        if (chosen is null) return null;

        realms.HolderCounty[hegemony] = chosen;

        Console.WriteLine($"  hegemony: {hegemony.Name} is worn from the start by the ruler of "
                        + $"{chosen.Name}, who rules {held[chosen]} of its {inside.Count} settled "
                        + $"counties ({realmCounties[chosen]} in all, of "
                        + $"{realmCounties.Values.Sum()} on the map)");

        return hegemony;
    }

    /// <summary>
    /// The share of its own de jure counties a crowned hegemon has to actually answer for.
    ///
    /// A hegemony worn from the start should be a hegemony that <em>happened</em>: its border and
    /// its realm are very nearly the same shape, the way vanilla's Song hold nearly all of China.
    /// The last tenth is deliberate — a rebel duchy or an unbowed kingdom inside the border is the
    /// first thing worth playing about, and All Under Heaven's Dynastic Cycle measures exactly this
    /// ratio every year (see <c>Emit/Gameplay/DynasticCycleWriter.cs</c>), so starting at nine tenths leaves
    /// the whole of vanilla's warning band below the start position instead of beginning inside it.
    ///
    /// This replaced a share of the *world* (two fifths), which was the only thing a hegemony could
    /// be measured against back when its de jure border was the coastline.
    /// </summary>
    private const double HegemonDeJureHold = 0.90;

    /// <summary>
    /// How much of a realm has to lie inside the hegemony's de jure border before it may swear.
    ///
    /// Half. A realm mostly inside the border is one of its own kingdoms and belongs under the
    /// crown; a realm mostly outside is a neighbour, and swearing it would push the hegemon's realm
    /// out past the border that is supposed to describe it — which is the sprawl this whole rework
    /// exists to stop.
    /// </summary>
    private const double HegemonInsideShare = 0.5;

    /// <summary>
    /// How big a patch of independent ground surrounded by the hegemony may be and still count as
    /// a hole to be closed rather than a neighbour to be left alone — as a share of the hegemony's
    /// own settled de jure counties, with a floor in counties for small maps. A twentieth of it is
    /// a large duchy or a small kingdom: anything bigger enclosed by the hegemony is a real enclave
    /// state, and those are interesting to leave standing. Measured against the hegemony rather
    /// than against the world because "how big is a hole" is a question about the thing around it,
    /// and that thing is no longer the map.
    /// </summary>
    private const double HegemonPocketShare = 0.05;
    private const int HegemonPocketMinCounties = 8;

    /// <summary>
    /// Brings realms under a crowned hegemon until the hegemony's border and the hegemon's realm
    /// are very nearly the same shape, by homage rather than by moving land — and only ever realms
    /// that touch the ground the hegemon already answers for.
    ///
    /// A de jure title whose holder rules a quarter of it reads as a lie the moment a player opens
    /// the realm view — which is exactly what the first version produced. Vassalising independent
    /// neighbours is how CK3 itself states "these kings answer to that throne", and it costs nothing
    /// but <c>liege =</c> lines: no county changes hands, no ruler is invented, and every absorbed
    /// realm keeps its own government, its own vassals and its own internal structure.
    ///
    /// **Contiguity is the whole point of the second version.** The first took the largest
    /// independent realms wherever they happened to be, and on a map of many middling realms it
    /// needed five or six of them to reach its share — so the finished hegemony was one big realm
    /// and a scatter of unrelated islands of the same colour across the whole map. A realm may now
    /// swear only if some county of it borders some county already inside the hegemony (land or a
    /// short sea crossing, the same graph the simulation grew realms across), and the hegemony grows
    /// outward from its core one neighbour at a time.
    ///
    /// **The border is the target of the third.** The de jure hegemony used to be the whole map, so
    /// the only goal available was a share of the world and the only brake on it was dominance over
    /// the next-largest realm anywhere — which is how a hegemon ended up swallowing a third of the
    /// planet and still looking like a lie. Now that the crown covers a region
    /// (<see cref="Titles.Crown"/>) the goal is that region: realms that are mostly inside it swear,
    /// largest first, until <see cref="HegemonDeJureHold"/> of its settled counties answer to the
    /// throne, and the pass stops. The only thing that reaches past the border afterwards is the
    /// guard against being outweighed — a hegemon smaller than some rival realm elsewhere is not a
    /// hegemon, so bordering neighbours keep swearing until that is no longer true, which on most
    /// maps means none at all.
    ///
    /// **Runs after <see cref="Governments"/>, and must.** Governments are assigned one per realm,
    /// grouped by top liege, so doing this first would sweep every absorbed kingdom into the
    /// hegemon's government and paint a third of the world one colour. Afterwards, each of them
    /// keeps the government it was given while answering to the hegemon — which is what a vassal
    /// king is.
    /// </summary>
    /// <returns>How many realms were brought in.</returns>
    public static int ExpandHegemonRealm(RealmMap realms, List<Title> empires, WildernessMap wilderness)
    {
        if (Titles.HegemonyOf(empires) is not { } hegemony) return 0;
        if (!realms.HolderCounty.TryGetValue(hegemony, out var hegemonSeat)) return 0;

        var (primaryOf, size, members) = RealmSizes(realms, empires, wilderness);
        if (!size.TryGetValue(hegemonSeat, out int hegemonSize)) return 0;

        int total = size.Values.Sum();
        var adjacency = realms.CountyAdjacency;

        // The border this pass is trying to fill, and how much of it the hegemon already answers
        // for. Settled only, because the wilderness has no ruler to swear.
        var inside = SettledDeJure(hegemony, wilderness);
        int deJure = inside.Count;
        int insideHeld = members[hegemonSeat].Count(inside.Contains);

        // The ground the hegemon answers for, grown as realms swear. A map built without provinces
        // has no adjacency graph; there, and only there, every realm counts as bordering — the
        // old behaviour, kept because it is better than a hegemony that never grows at all.
        var ground = new HashSet<Title>(members[hegemonSeat]);

        bool Borders(Title seat)
            => adjacency is null
            || members[seat].Any(c => adjacency.TryGetValue(c, out var next) && next.Overlaps(ground));

        int Inside(Title seat) => members[seat].Count(inside.Contains);

        var sworn = new HashSet<Title>();
        int absorbed = 0, reached = 0, nextLargest = 0;
        bool stoppedShort = false;

        // Everyone still independent: not the hegemon, not already sworn, and not somebody's vassal.
        List<KeyValuePair<Title, int>> Independent() => size
            .Where(kv => kv.Key != hegemonSeat && !sworn.Contains(kv.Key))
            .Where(kv =>
            {
                var primary = primaryOf.GetValueOrDefault(kv.Key, kv.Key);
                return primary != hegemony && !realms.Liege.ContainsKey(primary);
            })
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key.Index)
            .ToList();

        void Swear(Title seat, int weight)
        {
            realms.SetLiege(primaryOf.GetValueOrDefault(seat, seat), hegemony, LiegeOrigin.Hegemony);
            sworn.Add(seat);
            ground.UnionWith(members[seat]);
            hegemonSize += weight;
            insideHeld += Inside(seat);
        }

        // --- Filling the border. Realms mostly inside it, largest first, until it is nearly whole.
        //
        // No adjacency test here, and that is deliberate. The de jure border is itself the statement
        // that this ground belongs together, so a king inside it needs no land bridge to the throne
        // to answer for it — CK3 realms cross water all the time. Requiring one was measured wrong
        // on a shipped map (2026-09-07): every empire sat on its own landmass, the crowned hegemon's
        // realm was the small continent, and of the twenty-six independent realms inside the border
        // exactly three touched his ground — so the pass stopped at 28 % of the hegemony and the
        // title claimed three times what its holder ruled, which is the bug this rework was for.
        // Contiguity still governs everything *outside* the border, below, where it is the thing
        // that stops the hegemon sprawling across the map.
        while (insideHeld < HegemonDeJureHold * deJure)
        {
            var candidates = Independent()
                .Where(kv => Inside(kv.Key) >= HegemonInsideShare * members[kv.Key].Count)
                .Where(kv => Inside(kv.Key) > 0)
                .ToList();

            // Bordering realms first all the same, so the hegemony grows outward from its core
            // where the land allows and reaches over water only for what it cannot walk to.
            var next = candidates.FirstOrDefault(kv => Borders(kv.Key));
            if (next.Key is null) next = candidates.FirstOrDefault();
            if (next.Key is null) { stoppedShort = true; break; }

            Swear(next.Key, next.Value);
            absorbed++;
        }

        // --- Not being outweighed. Everything above stays inside the border; this is the one thing
        // that may cross it, and only far enough that no other realm on the map is bigger than the
        // hegemon's. On a map whose hegemony was sized the way Titles.Crown sizes it, it takes
        // nobody at all — but a world of one giant realm outside the border would otherwise crown a
        // hegemon who is visibly not the greatest power in it.
        while (true)
        {
            var candidates = Independent();
            nextLargest = candidates.Count > 0 ? candidates[0].Value : 0;
            if (hegemonSize > nextLargest) break;

            var next = candidates.FirstOrDefault(kv => Borders(kv.Key));
            if (next.Key is null) { stoppedShort = candidates.Count > 0; break; }

            Swear(next.Key, next.Value);
            absorbed++;
            reached++;
        }

        // Pockets. Independent ground that touches the hegemony and nothing else is not a rival,
        // it is a hole — and on the realm map a hegemony riddled with holes reads as no hegemony
        // at all, which was the second half of the original complaint. Measured on connected
        // components of the counties outside the hegemony rather than realm by realm, because
        // the typical hole is two or three small realms leaning on each other, none of which is
        // enclosed on its own. A component is a pocket when it borders the hegemony and is small
        // (HegemonPocketShare); the rest of the world is one huge component and is never one, and
        // an island that touches nothing is skipped by the first test. Taken after the share is
        // met rather than counted toward it, because the share is a floor on how big the hegemony
        // is, not a ceiling; and repeated, because closing one hole can leave the next one small.
        int pockets = 0;
        if (adjacency is not null)
        {
            int pocketMax = Math.Max(HegemonPocketMinCounties, (int)(HegemonPocketShare * deJure));
            var seatOf = new Dictionary<Title, Title>();
            foreach (var (seat, counties) in members)
                foreach (var county in counties) seatOf[county] = seat;

            bool found;
            do
            {
                found = false;
                var seen = new HashSet<Title>();
                foreach (var start in seatOf.Keys.OrderBy(c => c.Index))
                {
                    if (ground.Contains(start) || !seen.Add(start)) continue;

                    // Flood the component this county sits in, staying off the hegemony's ground.
                    var component = new List<Title> { start };
                    var stack = new Stack<Title>([start]);
                    bool touches = false;
                    while (stack.Count > 0)
                    {
                        if (!adjacency.TryGetValue(stack.Pop(), out var next)) continue;
                        foreach (var other in next)
                        {
                            if (ground.Contains(other)) { touches = true; continue; }
                            if (seen.Add(other)) { component.Add(other); stack.Push(other); }
                        }
                    }
                    if (!touches || component.Count > pocketMax) continue;

                    // Every realm wholly inside the pocket swears; one with ground elsewhere is
                    // left alone, since taking it would drag counties outside the hole in too.
                    var hole = new HashSet<Title>(component);
                    foreach (var seat in component.Select(c => seatOf[c]).Distinct().OrderBy(s => s.Index))
                    {
                        if (seat == hegemonSeat || sworn.Contains(seat)) continue;
                        if (!members[seat].All(hole.Contains)) continue;
                        var primary = primaryOf.GetValueOrDefault(seat, seat);
                        if (primary == hegemony || realms.Liege.ContainsKey(primary)) continue;

                        Swear(seat, size[seat]);
                        pockets++;
                        found = true;
                    }
                }
            } while (found);
        }

        Console.WriteLine($"  hegemony: {absorbed} bordering realm(s) and {pockets} enclosed pocket(s) swore to it — "
                        + $"the hegemon answers for {insideHeld} of the hegemony's {deJure} settled "
                        + $"counties ({(double)insideHeld / Math.Max(1, deJure):P0}) and "
                        + $"{hegemonSize} of {total} on the map "
                        + $"({(double)hegemonSize / Math.Max(1, total):P0}), next largest {nextLargest}"
                        + (reached > 0 ? $" — {reached} taken from outside the border to outweigh it" : "")
                        + (stoppedShort ? " — stopped short: nothing eligible borders it any more" : ""));

        return absorbed + pockets;
    }

    /// <summary>
    /// The share of the hegemony's de jure counties — wilderness included — that answers to the
    /// crowned hegemon, or null when nobody wears the crown.
    ///
    /// This is the ratio All Under Heaven's Dynastic Cycle tests every year (see
    /// <c>Emit/Gameplay/DynasticCycleWriter.cs</c>), and it is deliberately neither of the numbers
    /// <see cref="ExpandHegemonRealm"/> grows by. Both ends are restricted to the hegemony's own
    /// de jure ground, exactly as vanilla's <c>title:h_china = { any_de_jure_county = { … } }</c>
    /// counts it: a county the hegemon holds outside the border is not in the numerator, and a
    /// wilderness county inside it *is* in the denominator, because the game has no idea it is
    /// empty.
    /// </summary>
    public static double? HegemonDeJureShare(RealmMap realms, List<Title> empires, WildernessMap wilderness)
    {
        if (Titles.HegemonyOf(empires) is not { } hegemony) return null;
        if (!realms.HolderCounty.TryGetValue(hegemony, out var hegemonSeat)) return null;

        var (_, _, members) = RealmSizes(realms, empires, wilderness);
        var inside = Titles.Flatten([hegemony]).Where(t => t.Tier == "c").ToHashSet();
        if (inside.Count == 0) return null;

        int held = members.TryGetValue(hegemonSeat, out var counties) ? counties.Count(inside.Contains) : 0;
        return (double)held / inside.Count;
    }

    /// <summary>
    /// Every county inside the hegemon's realm — its own and its vassals', walked to the top seat
    /// the same way <see cref="HegemonDeJureShare"/> does so the two cannot disagree. Null when
    /// nobody wears the hegemony.
    ///
    /// Read by the natural-disaster placement in <c>Emit/CompatibilityWriter.cs</c>, which needs
    /// what the crown actually answers for rather than what it claims: a disaster makes every
    /// ruler holding a realm county in its area a participant, and de jure has no part in that.
    /// </summary>
    public static HashSet<Title>? HegemonRealmCounties(RealmMap realms, List<Title> empires,
        WildernessMap wilderness)
    {
        if (Titles.HegemonyOf(empires) is not { } hegemony) return null;
        if (!realms.HolderCounty.TryGetValue(hegemony, out var hegemonSeat)) return null;
        var (_, _, members) = RealmSizes(realms, empires, wilderness);
        return members.TryGetValue(hegemonSeat, out var counties) ? [.. counties] : null;
    }

    /// <summary>
    /// Every ruler's de facto realm — settled counties that ultimately answer to them, keyed by
    /// seat — and the primary title each seat holds, which is what the walk upward follows.
    ///
    /// Shared by the two hegemony passes because they have to agree: one picks the largest realm and
    /// the other measures against it, and two derivations of "how big is this realm" would sooner or
    /// later disagree about which realm that is.
    /// </summary>
    private static (Dictionary<Title, Title> PrimaryOf, Dictionary<Title, int> Size,
                    Dictionary<Title, List<Title>> Members)
        RealmSizes(RealmMap realms, List<Title> empires, WildernessMap wilderness)
    {
        // The highest-ranked title each ruler holds, keyed by their seat — the same derivation the
        // history writer's Primary makes, needed here to walk homage upward.
        var primaryOf = new Dictionary<Title, Title>();
        foreach (var (title, seat) in realms.HolderCounty)
            if (!primaryOf.TryGetValue(seat, out var best) || Rank(title) > Rank(best))
                primaryOf[seat] = title;

        // Size and membership together, from one walk, so they cannot disagree about which realm
        // a county is in. Members is what lets the hegemon's homage pass ask whether realms touch.
        var size = new Dictionary<Title, int>();
        var members = new Dictionary<Title, List<Title>>();
        foreach (var county in Titles.Flatten(empires))
        {
            if (county.Tier != "c" || wilderness.Contains(county)) continue;
            if (TopSeat(county) is not { } top) continue;
            size[top] = size.GetValueOrDefault(top) + 1;
            (members.TryGetValue(top, out var list) ? list : members[top] = []).Add(county);
        }

        return (primaryOf, size, members);

        Title? TopSeat(Title county)
        {
            if (!realms.HolderCounty.TryGetValue(county, out var seat)) return null;

            var visited = new HashSet<Title> { seat };

            while (primaryOf.GetValueOrDefault(seat, seat) is { } primary
                   && realms.Liege.TryGetValue(primary, out var lord)
                   && realms.HolderCounty.TryGetValue(lord, out var lordSeat)
                   && visited.Add(lordSeat))
                seat = lordSeat;

            return seat;
        }
    }

    internal static int Rank(Title title) => title.Tier switch
    {
        "h" => 5,
        "e" => 4,
        "k" => 3,
        "d" => 2,
        "c" => 1,
        _ => 0,
    };

    private static void Report(Dictionary<Title, Title> primary, Dictionary<Title, Title> liege)
    {
        int emperors = primary.Values.Count(t => t.Tier == "e");
        int kings = primary.Values.Count(t => t.Tier == "k");
        int dukes = primary.Values.Count(t => t.Tier == "d");
        int counts = primary.Values.Count(t => t.Tier == "c");

        int indepEmperors = primary.Count(kv => kv.Value.Tier == "e" && !liege.ContainsKey(kv.Value));
        int indepKings = primary.Count(kv => kv.Value.Tier == "k" && !liege.ContainsKey(kv.Value));
        int indepDukes = primary.Count(kv => kv.Value.Tier == "d" && !liege.ContainsKey(kv.Value));
        int indepCounts = primary.Count(kv => kv.Value.Tier == "c" && !liege.ContainsKey(kv.Value));

        int totalIndependent = primary.Values.Count(t => !liege.ContainsKey(t));
        int totalVassals = primary.Count - totalIndependent;

        Console.WriteLine($"  rulers: {emperors} emperors ({indepEmperors} indep), " +
                          $"{kings} kings ({indepKings} indep), " +
                          $"{dukes} dukes ({indepDukes} petty kings), " +
                          $"{counts} counts ({indepCounts} indep) " +
                          $"— {totalIndependent} independent realms, {totalVassals} vassals total");
    }
}
/// <summary>
/// Countries a source states outright, for <see cref="Realms.Build"/> to realise instead of growing
/// its own: an Azgaar export's states, or the independent realms of vanilla's own history on a world
/// of vanilla titles (<see cref="VanillaTitles"/>). One realm per country, its top title the one
/// given here; the source's vassalage between countries is applied over the de jure walk.
/// </summary>
public sealed class StatedCountries
{
    /// <summary>Each country's top title, by the source's own id for the country.</summary>
    public required IReadOnlyDictionary<int, Title> Titles { get; init; }

    /// <summary>Which country a county belongs to, or null for ground the source left unclaimed.</summary>
    public required Func<Title, int?> CountryOf { get; init; }

    /// <summary>(vassal country, suzerain country) pairs, in the source's order.</summary>
    public List<(int Vassal, int Suzerain)> Vassalage { get; init; } = [];

    /// <summary>
    /// How each pair of countries regards the other, one entry per unordered pair (A &lt; B), or
    /// null when the source has no diplomacy. Azgaar's words, unchanged; see RelationPriority for
    /// how a pair the two sides describe differently is settled.
    /// </summary>
    public List<(int A, int B, string Relation)>? Relations { get; init; }

    /// <summary>Wars still running on the source's present day: (attacker, defender, name, years running).</summary>
    public List<(int Attacker, int Defender, string Name, int Years)> Wars { get; init; } = [];

    /// <summary>
    /// When two countries describe each other differently, the stronger word is the one that
    /// shapes the start date: a grudge one side holds is still a grudge. Words not listed (Vassal,
    /// Suzerain, "x") are not diplomacy and are skipped.
    /// </summary>
    private static readonly string[] RelationPriority =
        ["Enemy", "Rival", "Suspicion", "Ally", "Friendly", "Neutral", "Unknown"];

    /// <summary>
    /// Titles the source says were held by someone under a country's ruler — a duke inside a
    /// kingdom. Null when the source does not say, and most duchies are then given a duke by chance.
    /// </summary>
    public HashSet<Title>? VassalTitles { get; init; }

    /// <summary>What the countries are, for the log: "azgaar states", "vanilla realms".</summary>
    public required string Source { get; init; }

    /// <summary>
    /// Where each country's ruler sits, when the source knows — vanilla's capital, or the county
    /// its ruler held in person. The ruler takes that county's people and faith, so this is what
    /// makes the Byzantine emperor Greek. Null: the strongest county down the de jure tree, as
    /// before. A seat outside its country's top title is ignored the same way.
    /// </summary>
    public IReadOnlyDictionary<int, Title>? Seats { get; init; }

    public static StatedCountries? FromAzgaar(AzgaarImport? azgaar)
    {
        if (azgaar is null) return null;

        var vassalage = new List<(int, int)>();
        var said = new Dictionary<(int, int), string>();

        foreach (var state in azgaar.World.RealStates)
        {
            var relations = state.Relations;

            int suzerain = Array.IndexOf(relations, "Vassal");
            if (suzerain > 0) vassalage.Add((state.I, suzerain));

            for (int other = 1; other < relations.Length; other++)
            {
                if (other == state.I) continue;
                int rank = Array.IndexOf(RelationPriority, relations[other]);
                if (rank < 0) continue;

                var key = (Math.Min(state.I, other), Math.Max(state.I, other));
                if (!said.TryGetValue(key, out var had) || rank < Array.IndexOf(RelationPriority, had))
                    said[key] = relations[other];
            }
        }

        // Each war is listed under every state that fought it; once is enough.
        int present = azgaar.World.Settings.Options.Year;
        var wars = azgaar.World.RealStates
            .SelectMany(state => state.Campaigns)
            .Where(c => c.IsOngoing && c.Attacker > 0 && c.Defender > 0 && c.Attacker != c.Defender)
            .GroupBy(c => (c.Attacker, c.Defender, c.Start))
            .Select(g => g.First())
            .OrderBy(c => c.Start).ThenBy(c => c.Attacker)
            .Select(c => (c.Attacker, c.Defender, c.Name, Math.Max(1, present - c.Start)))
            .ToList();

        var stated = said.OrderBy(kv => kv.Key.Item1).ThenBy(kv => kv.Key.Item2)
            .Select(kv => (kv.Key.Item1, kv.Key.Item2, kv.Value)).ToList();

        if (stated.Count > 0)
            Console.WriteLine("  realms: azgaar diplomacy — " + string.Join(", ",
                stated.GroupBy(r => r.Item3).OrderBy(g => Array.IndexOf(RelationPriority, g.Key))
                    .Select(g => $"{g.Count()} {g.Key.ToLowerInvariant()}")));

        return new StatedCountries
        {
            Titles = azgaar.StateTitles,
            CountryOf = county => azgaar.For(county)?.State.Id,
            Vassalage = vassalage,
            Relations = stated,
            Wars = wars,
            Source = "azgaar states",
        };
    }
}

/// <summary>An open war the map's source states: its two leaders' top titles, its name, years running.</summary>
public sealed record StatedWar(Title Attacker, Title Defender, string Name, int Years);
