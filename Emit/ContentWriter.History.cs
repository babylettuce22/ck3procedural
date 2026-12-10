using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

public static partial class ContentWriter
{
    /// <summary>The realm map an applied history lays over the generated world, and what follows from it.</summary>
    internal sealed record AppliedRealms(RealmMap Realms, GovernmentMap Governments, double? HegemonShare,
        IReadOnlyDictionary<Title, AppliedHistory.Lineage> Lineage, List<PastRuler> PastRulers,
        IReadOnlyDictionary<Title, (byte R, byte G, byte B)> Colours, int Drifted, WildsLayer Wilds, SimDiplomacy? Diplomacy,
        IReadOnlyDictionary<Title, PastRuler> SeatParents, RememberedPast Past,
        Dictionary<int, GovernmentMap>? EraGovernments);

    /// <summary>
    /// What the chronicle remembers of an applied history, as events on the world being written, the
    /// year the invented past ends, and the world's headlines among them — see <see cref="ChronicleMap.Build"/>.
    /// </summary>
    internal sealed record RememberedPast(List<ChronicleEvent> Events, int Since, List<ChronicleEvent> Headlines);

    /// <summary>
    /// The wilderness at the applied date and what follows from it: the wilds cut from it, and the
    /// county culture and faith maps with settled land given its settlers' people and fallen land
    /// the unsettled ones. Read by the realm layer only — who holds what, and everything written
    /// about them. Every layer decided before the realms keeps the generated wilderness, cultures
    /// and faiths. The same objects as the generated ones when the history left the frontier alone.
    /// </summary>
    internal sealed record WildsLayer(WildernessMap Wilderness, CultureMap Cultures, FaithMap Faiths,
        FrontierMap Wilds, bool Moved)
    {
        public static WildsLayer Unmoved(WildernessMap wilderness, CultureMap cultures, FaithMap faiths, FrontierMap wilds)
            => new(wilderness, cultures, faiths, wilds, false);

        /// <summary>
        /// When the history assimilated or converted any county, what each of them was before and
        /// when it changed — what an additional bookmark dated inside the history writes. Null
        /// when it changed none.
        /// </summary>
        public PeopleTimeline? Peoples { get; init; }
    }

    /// <summary>
    /// The counties an applied history assimilated or converted, and the people and faith each had
    /// before (the generated world's, with the frontier's settlers laid over it).
    /// </summary>
    internal sealed record PeopleTimeline(CultureMap Before, FaithMap FaithsBefore,
        IReadOnlyDictionary<Title, List<(int Year, Culture? Culture, Faith? Faith)>> Changes)
    {
        /// <summary>
        /// A county's people and faith in <paramref name="year"/>, by key, each only where it differs
        /// from <paramref name="now"/> and <paramref name="faithNow"/>; null when neither does.
        /// </summary>
        public (string? Culture, string? Faith)? Then(Title county, int year, Culture now, Faith faithNow)
        {
            if (!Changes.TryGetValue(county, out var changes)) return null;
            var culture = Before.For(county);
            var faith = FaithsBefore.For(county);
            foreach (var (when, c, f) in changes)
            {
                if (when > year) break;
                culture = c ?? culture;
                faith = f ?? faith;
            }
            string? cultureThen = culture == now ? null : culture.Key;
            string? faithThen = faith == faithNow ? null : faith.Key;
            return cultureThen is null && faithThen is null ? null : (cultureThen, faithThen);
        }
    }

    /// <summary>
    /// The realm layer's peoples with every county the history assimilated or converted given the
    /// culture and faith it last took — copies, as <see cref="SettleWilds"/> makes. The same layer
    /// when the history changed none. A county wild at the applied date keeps the wild's people.
    /// </summary>
    private static WildsLayer ChangePeoples(AppliedHistory applied, WildsLayer layer, List<Title> counties)
    {
        if (!applied.MovesPeoples) return layer;

        var byIndex = counties.Where(c => c.Tier == "c").ToDictionary(c => c.Index);
        var cultureByKey = layer.Cultures.Cultures.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First());
        var faithByKey = layer.Faiths.Faiths.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => g.First());
        var cultureOf = new Dictionary<Title, Culture>(layer.Cultures.ByCounty);
        var faithOf = new Dictionary<Title, Faith>(layer.Faiths.ByCounty);
        var changes = new Dictionary<Title, List<(int, Culture?, Faith?)>>();

        foreach (var change in applied.Peoples.OrderBy(p => p.Year))
        {
            if (!byIndex.TryGetValue(change.County, out var county) || layer.Wilderness.Contains(county)) continue;
            var culture = change.Culture is { } c ? cultureByKey.GetValueOrDefault(c) : null;
            var faith = change.Faith is { } f ? faithByKey.GetValueOrDefault(f) : null;
            if (culture is null && faith is null) continue;

            (changes.TryGetValue(county, out var list) ? list : changes[county] = []).Add((change.Year, culture, faith));
            if (culture is not null) cultureOf[county] = culture;
            if (faith is not null) faithOf[county] = faith;
        }

        int assimilated = changes.Keys.Count(c => cultureOf[c] != layer.Cultures.For(c));
        int converted = changes.Keys.Count(c => faithOf[c] != layer.Faiths.For(c));
        Console.WriteLine($"  applied history: {assimilated} counties took another culture and {converted} another faith");

        return new WildsLayer(layer.Wilderness,
            new CultureMap { Heritages = layer.Cultures.Heritages, Cultures = layer.Cultures.Cultures, ByCounty = cultureOf },
            new FaithMap
            {
                Religions = layer.Faiths.Religions, Faiths = layer.Faiths.Faiths, ByCounty = faithOf,
                ImportedStructure = layer.Faiths.ImportedStructure, Whole = layer.Faiths.Whole,
            },
            layer.Wilds, true)
        {
            Peoples = new PeopleTimeline(layer.Cultures, layer.Faiths, changes),
        };
    }

    /// <summary>
    /// Titles an applied history and decides what follows from who rules what: the hegemony and the
    /// governments. Shared by <see cref="BuildWorld"/>, for a full write, and <see cref="ApplyHistory"/>,
    /// for the re-emit, so the two cannot come to different answers. Throws when the history does
    /// not fit the world; see <see cref="AppliedHistory.Resolve"/>.
    /// </summary>
    internal static AppliedRealms ApplyRealms(AppliedHistory applied, RealmMap generated, MapConfig cfg,
        List<Title> empires, List<Title> counties, ProvinceMap provinces, int[] order, int baronyCount,
        TerrainClass[] provinceTerrain, Dictionary<Title, int> development, CultureMap cultures,
        WorldCenterMap worldCenters, WildernessMap generatedWilderness, AzgaarImport? azgaar,
        Dictionary<int, string>? stateGovernments, FaithMap generatedFaiths, int landCount, FrontierMap generatedWilds)
    {
        // The frontier as the history left it. From here on the realms stand on this ground, not
        // the generated one: settled land is somebody's, fallen land is the ruins dummy's.
        var wilderness = applied.WildernessOver(generatedWilderness, counties);

        // The realms' neighbours on that ground, when it is not the ground the realms being
        // replaced stood on — which a re-emit over an earlier history can differ from even when
        // this one ends where the generated world began.
        var ground = counties.Where(c => !wilderness.Contains(c)).ToList();
        bool groundMoved = generated.History?.Owner is { } before && !before.Keys.ToHashSet().SetEquals(ground);
        Dictionary<Title, HashSet<Title>>? adjacency = applied.MovesWilds || groundMoved
            ? Realms.BuildCountyAdjacency(ground, provinces, baronyCount, order,
                (int)Math.Round(cfg.Scaled(cfg.SeaBridgePixelsAtVanilla)))
            : null;

        var history = applied.Resolve(counties, cultures, generated.History, out string? problem, wilderness, adjacency)
            ?? throw new InvalidOperationException(
                $"The history applied from the History workspace does not fit this world: {problem}. "
                + "Discard it in the History workspace, or go back to the settings it was run with.");

        var wilds = applied.MovesWilds
            ? SettleWilds(applied, history, counties, wilderness, cultures, generatedFaiths, generatedWilderness,
                provinces, order, landCount, provinceTerrain)
            : WildsLayer.Unmoved(generatedWilderness, cultures, generatedFaiths, generatedWilds);

        // And the peoples as the history left them, over the settlers: the counties that took their
        // lords' culture or faith. Before the governments, which read a county's culture.
        wilds = ChangePeoples(applied, wilds, counties);
        var faiths = wilds.Faiths;
        cultures = wilds.Cultures;

        // Before titling, which folds a realm with no tier left into its lord and drops it from the
        // list: its capital is still a lord's seat, and that lord is still the history's man.
        var capitals = history.Polities.ToDictionary(p => p.Id, p => p.Capital);

        // The de jure tree as drift left it, laid down before titling, which names each realm for
        // the de jure title it covers most of. Here, at the swap and not earlier, so every cached
        // layer above was decided on the tree the world was generated with.
        int drifted = applied.ApplyDeJure(empires, development);
        if (drifted > 0)
            Console.WriteLine($"  applied history: {drifted} duchies and kingdoms drifted to a new de jure parent");

        var realms = Core.Stage.Time("applied history", () => Realms.FromHistory(history, empires, development,
            wilderness, cfg, new Rng(cfg.Seed ^ 0x2E17), adjacency ?? generated.CountyAdjacency!));

        if (cfg.StartingHegemony) Realms.CrownHegemon(realms, empires, wilderness);

        var coastal = MapGen.ProvinceSurvey.Take(provinces, order, baronyCount, null).Coastal;
        var governments = MapGen.Governments.Build(empires, counties, realms, provinceTerrain, coastal,
            development, cultures, worldCenters, cfg, new Rng(cfg.Seed ^ 0x6017), azgaar, stateGovernments);

        // A surviving clerical office does not become a hereditary monarchy because the export
        // re-runs the terrain-based government cascade on its changed borders. Keep its own land
        // clerical, provided the current religion supports clergy government; legacy histories
        // without government records continue using the existing cascade.
        var countyByIndex = counties.ToDictionary(c => c.Index);
        foreach (var realm in applied.Realms.Where(r => r.Government is not null && HistorySim.IsTheocracy(r.Government)))
        {
            if (!capitals.TryGetValue(realm.Id, out var seat) || faiths.For(seat).Religion.LayClergy) continue;
            foreach (int index in realm.Counties)
                if (countyByIndex.TryGetValue(index, out var county) && !wilderness.Contains(county))
                    governments.Set(county, GovernmentMap.Theocracy);
            foreach (var primary in realms.HolderCounty.Where(kv => kv.Value == seat).Select(kv => kv.Key))
                governments.MarkRealm(primary, administrative: false, nomad: false);
        }

        // The additional bookmarks, around the applied year: each date's map from whichever run
        // covered it, titled on the frontier it had, and the governments that follow. Before the
        // hegemon's realm is expanded, as BuildWorld orders it for a generated world.
        Dictionary<int, GovernmentMap>? eraGovernments = null;
        if (cfg.UsesAdditionalBookmarks)
        {
            realms.EraMaps = HistoryEras.Maps(applied, history, cfg, empires, counties, cultures, development,
                generatedWilderness, wilderness.RuinsEnabled, provinces, order, baronyCount);
            eraGovernments = EraGovernments(cfg, realms, empires, counties, provinceTerrain, coastal, development,
                cultures, worldCenters, wilderness, azgaar, stateGovernments);
        }

        if (cfg.StartingHegemony) Realms.ExpandHegemonRealm(realms, empires, wilderness);

        // The sees rebuilt on the world the history left, over the ones BuildWorld grew from the
        // generated one: a see's counties follow the conversions above, land that fell to the
        // wilds or went tribal leaves the church's reach, and the de jure drift is the grain it
        // grows on. Same Faith objects, so the writers read the rebuilt sees and rites. After the
        // bookmarks' maps and governments, which each grow sees and carve prince-bishops of their
        // own, and after the hegemon's expansion, as BuildWorld orders it.
        // Stage 0 of the history-sim religion plan; the sim itself does not model sees yet.
        if (VanillaVocabulary.Current is { } vocabulary)
        {
            var seeCounties = counties.Where(c => c.Tier == "c").ToList();
            var seeGraph = MapGen.CountyNetwork.Graph(seeCounties, provinces, order, landCount, provinceTerrain,
                _ => 1.0, 0.0);
            BuildSees(faiths, seeCounties, seeGraph, realms, governments, eraGovernments, development, worldCenters,
                cultures, vocabulary, cfg, wilderness);
        }

        double? hegemonShare = cfg.StartingHegemony ? Realms.HegemonDeJureShare(realms, empires, wilderness) : null;

        var lineage = applied.LineageFor(realms, capitals, wilderness, cfg.Seed);

        // The rulers the history had on the thrones, handed to every per-ruler draw from here on
        // — the character file, the families around them, the chronicle and the artifacts all read
        // the same three draws, so the man on the throne is the one the History workspace showed.
        // On the configuration the world is written with, which is this run's own copy.
        cfg.SeatPeople = applied.PeopleFor(capitals, realms);
        cfg.SeatStanding = applied.StandingFor(capitals);

        int independent = history.Polities.Count(p => p.Suzerain is null);
        var startDynasties = applied.StartDynasties();
        int enduring = history.Polities.Count(p => p.Suzerain is null
            && lineage.TryGetValue(p.Capital, out var line) && startDynasties.Contains(line.DynastyId));
        Console.WriteLine($"  applied history: the realms of {applied.Year} (run on from {applied.FromYear}) "
            + $"replace the generated start — {history.Polities.Count} realms, {independent} independent, "
            + $"{enduring} of them under the house that ruled them in {applied.FromYear}; "
            + $"{lineage.Count} of {realms.HolderCounty.Values.Distinct().Count()} seats keep a house");
        Console.WriteLine("  governments: " + string.Join(", ",
            governments.Tally(counties, wilderness).Select(g => $"{g.Count} {g.Government[..^11]}")));

        // The predecessors, dated against the grant date HistoryWriter seats every holder on.
        var (pastRulers, seatParents) = applied.PastRulersFor(capitals, realms, faiths, Math.Max(1, cfg.StartYear - 5),
            cfg.StartYear, cfg.Seed);
        Console.WriteLine($"  applied history: {pastRulers.Count} past rulers written into "
            + $"{pastRulers.Where(r => r.TitleKey is not null).Select(r => r.TitleKey).Distinct().Count()} "
            + $"titles' histories (of {applied.Reigns.Count} reigns kept; backstop {AppliedHistory.MaxReignsPerRealm} a realm, "
            + $"{AppliedHistory.MaxReigns} in all)");

        return new AppliedRealms(realms, governments, hegemonShare, lineage, pastRulers, applied.ColoursFor(capitals),
            drifted, wilds, applied.DiplomacyFor(capitals, counties), seatParents,
            new RememberedPast(HistoryChronicle.Events(applied.Chronicle, empires, cultures, wilderness, faiths), applied.ChronicleSince,
                HistoryChronicle.Events(applied.HeadlinesOrChronicle, empires, cultures, wilderness, faiths)),
            eraGovernments);
    }

    /// <summary>
    /// The frontier a history moved: the settled counties given their settlers' culture and that
    /// people's faith, the fallen ones the unsettled people, and the wilds cut
    /// again from what is left wild. Copies — the generated maps are the cached layers' and stay
    /// as they are.
    /// </summary>
    private static WildsLayer SettleWilds(AppliedHistory applied, FormationHistory history, List<Title> counties,
        WildernessMap wilderness, CultureMap cultures, FaithMap faiths, WildernessMap generatedWilderness,
        ProvinceMap provinces, int[] order, int landCount, TerrainClass[] provinceTerrain)
    {
        var unsettledCulture = cultures.Cultures.FirstOrDefault(c => c.Key == MapGen.Cultures.UnsettledKey);
        var unsettledFaith = faiths.Faiths.FirstOrDefault(f => f.Key == MapGen.Faiths.UnsettledFaithKey);
        if (unsettledCulture is null || unsettledFaith is null)
            throw new InvalidOperationException("The history moved the edge of the wilderness on a world written "
                + "without any. Discard it in the History workspace, or turn the wilderness back on.");

        var cultureOf = new Dictionary<Title, Culture>(cultures.ByCounty);
        var faithOf = new Dictionary<Title, Faith>(faiths.ByCounty);
        var settlers = applied.SettlerCulturesOver(counties, cultures);

        // The settlers' faith: the one most of their own people keep on the generated map, which is
        // what they carried out into the wild. Then the faith of the settled ground of the realm
        // holding the county, for settlers whose people hold no ground of their own. Never the
        // unsettled faith — a realm made only of settled land has a capital still marked with it.
        static Faith? Commonest(IEnumerable<Faith> seen)
            => seen.GroupBy(f => f).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Key, StringComparer.Ordinal)
                   .Select(g => g.Key).FirstOrDefault();
        var faithOfPeople = cultures.ByCounty
            .Where(kv => !generatedWilderness.Contains(kv.Key))
            .GroupBy(kv => kv.Value)
            .ToDictionary(g => g.Key, g => Commonest(g.Select(kv => faiths.For(kv.Key)))!);
        Faith FaithOf(Culture people, Polity realm)
            => faithOfPeople.GetValueOrDefault(people)
               ?? Commonest(realm.Counties.Where(c => !generatedWilderness.Contains(c)).Select(faiths.For))
               ?? Commonest(faithOfPeople.Values)
               ?? faiths.For(realm.Capital);

        int settled = 0, fallen = 0;
        foreach (var county in counties)
        {
            bool wasWild = generatedWilderness.Contains(county), isWild = wilderness.Contains(county);
            if (wasWild && !isWild && history.Owner.TryGetValue(county, out var realm))
            {
                var people = settlers.GetValueOrDefault(county) ?? realm.Culture;
                cultureOf[county] = people;
                faithOf[county] = FaithOf(people, realm);
                settled++;
            }
            else if (!wasWild && isWild)
            {
                cultureOf[county] = unsettledCulture;
                faithOf[county] = unsettledFaith;
                fallen++;
            }
        }

        var wilds = MapGen.Frontier.Build(counties, provinces, order, landCount, provinceTerrain, wilderness);
        Console.WriteLine($"  applied history: {settled} wilderness counties settled, {fallen} fallen to ruin; "
            + $"{wilderness.Count} wild at the start date ({wilderness.RuinCount} of them ruins)");

        return new WildsLayer(wilderness,
            new CultureMap { Heritages = cultures.Heritages, Cultures = cultures.Cultures, ByCounty = cultureOf },
            new FaithMap
            {
                Religions = faiths.Religions, Faiths = faiths.Faiths, ByCounty = faithOf,
                ImportedStructure = faiths.ImportedStructure, Whole = faiths.Whole,
            },
            wilds, true);
    }

    /// <summary>
    /// Lays a history run on in the History workspace over a mod already written, without
    /// generating the world again: the realms and what follows from them are decided afresh and
    /// only the files that carry them are rewritten. Everything else on disk — map data, terrain,
    /// map objects, titles, cultures, faiths, regiments — is the written world's and stays as it is.
    ///
    /// Two layers are rewritten:
    /// <list type="bullet">
    /// <item><b>Realms</b> — who rules what: title and province history, the characters and their
    /// families, noble families, regiments handed to rulers, artifacts, bookmarks, the chronicle and
    /// its struggles, wars, portraits, the hegemony's disaster regions and Dynastic Cycle entry, and
    /// the nomad naming rule.</item>
    /// <item><b>Calendar</b> — every file carrying a date, since the start date moves: culture
    /// history, the culture era thresholds and the defines.</item>
    /// </list>
    /// A simulation that one day changes cultures or faiths makes those layers too; their writers
    /// are already re-emittable (see <see cref="WorldOverwrite"/>).
    ///
    /// Written by the same code a full write runs — <see cref="ApplyRealms"/> and
    /// <see cref="WriteHistoryLayer"/> — and in the same order, so the files come out as a full
    /// write with the same <see cref="AppliedHistory"/> would make them.
    /// </summary>
    /// <returns>The world as now written: the result under the applied configuration, and the
    /// content with the new realms, governments, people and holdings in it.</returns>
    public static (GenerationResult Result, WrittenContent Written) ApplyHistory(string modDir, string gameDir,
        GenerationResult result, WrittenContent written, AppliedHistory applied)
    {
        if (!Directory.Exists(modDir))
            throw new DirectoryNotFoundException($"The mod folder '{modDir}' is no longer there. Write the mod again.");

        using var tracked = Core.ModManifest.Track(modDir);

        if (written.World is not { } world || written.Realms is not { } current || written.Flatmap is not { } flatmap)
            throw new InvalidOperationException(
                "This world was written without the history it would need to be re-emitted. Write the mod again.");

        var cfg = result.Config.AtStartYear(applied.Year, applied.PeopleSalt);
        var runStarted = DateTime.UtcNow;
        var provinces = result.Provinces;
        var order = result.ProvinceOrder;
        var empires = result.Titles;
        var counties = world.Counties;
        var cultures = world.Cultures;
        var faiths = world.Faiths;
        var wilderness = world.Wilderness;
        var development = world.Development;
        var worldCenters = world.WorldCenters;
        var retinues = written.Retinues;

        var (realms, governments, hegemonShare, lineage, pastRulers, colours, drifted, wilds, diplomacy, seatParents, past, eraGovernments) = ApplyRealms(applied, current,
            cfg, empires, counties, provinces, order, result.BaronyCount, world.ProvinceTerrain, development, cultures,
            worldCenters, wilderness, result.Azgaar, world.StateGovernments, faiths, result.LandCount, world.Frontier);

        // The culture file stays on the generated cultures — it is the calendar layer's, and holds
        // no county. Everything written about who holds what stands on the frontier the history left.
        var generatedCultures = cultures;
        (wilderness, cultures, faiths) = (wilds.Wilderness, wilds.Cultures, wilds.Faiths);

        // --- Realms, in WriteAll's order ---

        // Only ever written, never removed, by the writer itself; a world that no longer has a horde
        // has to lose the rule it wrote when it did, or the re-emit would differ from a full write.
        Core.Stage.Time("government overrides", () =>
        {
            if (!GovernmentWriter.WriteNomadNaming(modDir, gameDir, counties.Any(governments.IsNomad)))
                DeleteIfPresent(modDir, "common", "governments", "zz_generated_nomad_government.txt");
        });

        EraHoldings? eraHoldings = null;
        var (provinceRows, holdings) = Core.Stage.Time("title and province history", () =>
        {
            WriteLandedTitles(modDir, empires, faiths, wilderness, HegemonSeat(empires, realms));
            var built = BuildProvinceHistory(cfg, empires, world.ProvinceTerrain, development, cultures, faiths,
                governments, wilderness, worldCenters, world.SilkRoad, cfg.Seed, result.Azgaar,
                tradeGoods: written.TradeGoods, waterside: written.Waterside);
            eraHoldings = BuildEraHoldings(cfg, empires, wilderness, eraGovernments, built.Holdings, realms,
                world.Cultures, world.Faiths, wilds);
            EmitProvinceHistory(modDir, built.Rows, built.Holdings, eraHoldings);
            return built;
        });

        // --- De jure: only when drift moved a title, or the frontier moved ---
        //
        // Every writer here walks the de jure tree, so a drifted tree changes what they write or the
        // order they write it in; with nothing drifted they would write what is already there. The
        // formation decisions also skip empires with no settled land, and the realm words follow
        // the settlers' culture, so a moved frontier rewrites them too — as do counties that took
        // another culture or faith (WildsLayer.Moved covers both).
        if (drifted > 0 || wilds.Moved)
        {
            Core.Stage.Time("de jure", () =>
            {
                WriteLocalisation(modDir, empires, world.WaterNames, provinces, result.BaronyCount,
                    result.LandCount, result.RiverCount);
                WriteFormationDecisions(modDir, empires, wilderness);
                TitleTierWriter.WriteAll(modDir, cultures, empires, faiths, cfg.NativeRankTooltips);
                HegemonyFlavourWriter.WriteAll(modDir, gameDir, empires);
                CoronationWriter.WriteAll(modDir, gameDir, empires, faiths.Declared());
                CompatibilityWriter.WriteVanillaTitulars(modDir, gameDir, empires,
                    faiths.Faiths.Where(f => f.Head is { Inherited: true }).Select(f => f.Head!.TitleKey));
            });
        }

        // --- Calendar ---

        Core.Stage.Time("culture files", () => CultureWriter.WriteAll(modDir, cfg, generatedCultures.Declared(),
            world.Ethnicities, world.Vocabulary, new Rng(cfg.Seed ^ 0x0C1A), retinues?.Innovations, written.TradeGoods));

        // The sees were rebuilt on the history's world in ApplyRealms; everything declared from them
        // follows, or the title history below names sees and rites the files no longer declare.
        Core.Stage.Time("religion files (sees)", () =>
            ReligionWriter.WriteSeeDependent(modDir, faiths.Declared(), cfg.Seed, cfg.ReligionTooltips));

        Core.Stage.Time("compatibility", () =>
        {
            CompatibilityWriter.WriteDefines(modDir, gameDir, cfg);

            // Written only when the calendar and advancement differ, so a history applied at an
            // offset of zero has to take away the thresholds an earlier one shifted.
            if (cfg.EraOffset == 0) DeleteDirectoryIfPresent(modDir, "common", "culture", "eras");
            CompatibilityWriter.WriteCultureEras(modDir, gameDir, cfg);
            // Same rule for the Black Death's date gate, which moves by the same offset.
            if (cfg.EraOffset == 0) DeleteDirectoryIfPresent(modDir, "common", "epidemics");
            CompatibilityWriter.WriteEpidemicDates(modDir, gameDir, cfg);

            // The disaster regions keep clear of the hegemon's realm, which has just changed.
            var regionMembers = world.Steppe.RegionMembers();
            foreach (var (key, members) in world.SilkRoad.RegionMembers()) regionMembers[key] = members;
            var everyCountyAdjacency = Realms.BuildCountyAdjacency(counties, provinces, result.BaronyCount, order,
                (int)Math.Round(cfg.Scaled(cfg.SeaBridgePixelsAtVanilla)));
            var riverside = MapGen.MajorRivers.RiversideCounties(result.Terra.MajorRiversList, provinces,
                order, result.BaronyCount, counties, Math.Max(2, (int)Math.Round(cfg.Scaled(4))));
            // The entrepôts follow prosperity and the settled land, as at generation.
            var entrepotProvinces = PlaceEntrepots(regionMembers, counties, development, provinces, order,
                result.BaronyCount, wilderness);
            CompatibilityWriter.WriteGeographicalRegions(modDir, gameDir, empires, cultures, regionMembers,
                wilderness, everyCountyAdjacency, world.ProvinceTerrain,
                Realms.HegemonRealmCounties(realms, empires, wilderness), riverside, entrepotProvinces);
        });

        // The Wilds situation, cut from the wilderness as the history left it. Deterministic from the
        // map alone, so rewriting it for an unmoved frontier writes what is already there.
        Core.Stage.Time("the wilds files", () => FrontierWriter.WriteAll(modDir, cfg, wilds.Wilds));

        Core.Stage.Time("dynastic cycle", () =>
        {
            if (cfg.DynasticCycle) DynasticCycleWriter.WriteAll(modDir, empires, hegemonShare);
        });

        // --- The people, and everything written about them ---

        ClearHistoryLayerFiles(modDir);

        var layer = Core.Stage.Detail("history and bookmarks", () => WriteHistoryLayer(modDir, gameDir, cfg,
            provinces, order, result.LandCount, empires, counties, realms, cultures, world.Ethnicities, faiths,
            governments, worldCenters, wilderness, development, world.TitlePlan, eraGovernments,
            retinues, result.Azgaar, written.Calendar, flatmap, wilds.Wilds, cultureAssets: false, lineage,
            pastRulers, diplomacy, seatParents, past, world.ProvinceTerrain));

        Core.Stage.Time("debug panel", () => DebugPanel.Write(modDir, gameDir, DebugFacts(
            modDir, cfg, provinces, empires, counties, cultures, faiths, wilderness, worldCenters,
            retinues, result.LandCount, result.RiverCount, result.BaronyCount, layer.ArtifactCount,
            layer.StruggleCount, writeHistory: true, result.Azgaar, runStarted)));

        // Stamps exactly the files rewritten above: everything else still carries its stamp.
        Core.Stage.Time("watermark", () => Generator.ApplyWatermark(modDir, cfg));

        var appliedWorld = world with
        {
            Realms = realms, Governments = governments, HegemonShare = hegemonShare, Lineage = lineage,
            PastRulers = pastRulers,
            RealmColours = colours,
            AppliedWilds = wilds,
            AppliedDiplomacy = diplomacy,
            SeatParents = seatParents,
            AppliedPast = past,
            EraGovernments = eraGovernments,
        };
        var appliedContent = written with
        {
            World = appliedWorld,
            Wilderness = wilderness,
            Cultures = cultures,
            Faiths = faiths,
            Frontier = wilds.Wilds,
            Realms = realms,
            Governments = governments,
            Rulers = layer.Rulers,
            Adventurers = layer.Adventurers,
            Prehistory = layer.Prehistory,
            Bookmarks = layer.Bookmarks,
            Holdings = holdings,
            ProvinceHistory = provinceRows,
            EraHoldings = eraHoldings,
        };

        return (result.WithConfig(cfg), appliedContent);
    }

    /// <summary>
    /// The files the history layer writes one per person, treasure or struggle, from the last time
    /// it ran. Every other file it writes is rewritten whole and needs no clearing; these are named
    /// after who or what they are for, so a bookmark character, a forged top-band weapon or a
    /// struggle that the new history does not have would otherwise outlive it. Matched by the
    /// prefixes only the history layer uses — nothing static or cultural shares them.
    /// </summary>
    private static void ClearHistoryLayerFiles(string modDir)
    {
        (string[] Dir, string Pattern)[] owned =
        [
            (["common", "bookmark_portraits"], "bm_char_*.txt"),                          // PortraitWriter
            // The generated challenge character and his companions — never vanilla's own, which are
            // named for their bookmark (challenge_character_ashot_armenia) and shipped static.
            (["common", "bookmark_portraits"], "challenge_character_generated*.txt"),
            (["gfx", "models", "artifacts", "gen_weapons"], "gen_hero_*"),                // WeaponForgeStep.FinishTopArtifacts
            (["gfx", "interface", "icons", "artifact"], "gen_hero_*"),                    // the same, icons
            (["gfx", "interface", "illustrations", "struggle_backgrounds"], "gen_struggle_*"), // StruggleArt
        ];

        foreach (var (parts, pattern) in owned)
        {
            string dir = Path.Combine([modDir, .. parts]);
            if (!Directory.Exists(dir)) continue;
            foreach (string file in Directory.EnumerateFiles(dir, pattern)) File.Delete(file);
        }
    }

    /// <summary>The empire-formation decisions, from the de jure tree as it stands. Shared by the full write and the re-emit.</summary>
    internal static (List<DecisionSpec> Decisions, int Written) WriteFormationDecisions(string modDir,
        List<Title> empires, WildernessMap wilderness)
    {
        var decisions = FormationDecisions.Build(empires, wilderness);
        int written = DecisionsWriter.WriteAll(modDir, decisions,
            comment: "Generated decisions. One per de jure empire, plus the hegemony above "
                   + "them, each shown while it has no holder.");
        return (decisions, written);
    }

    private static void DeleteIfPresent(string modDir, params string[] parts)
    {
        string path = Path.Combine([modDir, .. parts]);
        if (File.Exists(path)) File.Delete(path);
    }

    private static void DeleteDirectoryIfPresent(string modDir, params string[] parts)
    {
        string path = Path.Combine([modDir, .. parts]);
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    /// <summary>What the history layer decided, for WrittenContent and the debug panel.</summary>
    internal sealed record HistoryLayer(PrehistoryMap? Prehistory, RulerMap? Rulers, BookmarkCast? Bookmarks,
        int ArtifactCount, int StruggleCount, AdventurerRoster Adventurers);

    /// <summary>
    /// The people of the start date and everything written about them: families and ancestors,
    /// the rulers, their regiments and treasures, the bookmarks, the character and title history,
    /// the chronicle and its struggles, wars and portraits.
    ///
    /// One method, called by both <see cref="WriteAll"/> and <see cref="ApplyHistory"/>, so that
    /// history applied from the History workspace is written by exactly the code a full write uses
    /// — the two cannot drift apart. Moved here verbatim from WriteAll's history block.
    /// </summary>
    internal static HistoryLayer WriteHistoryLayer(string modDir, string gameDir, MapConfig cfg,
        ProvinceMap provinces, int[] order, int landCount, List<Title> empires, List<Title> counties,
        RealmMap realms, CultureMap cultures, EthnicityMap ethnicities, FaithMap faiths,
        GovernmentMap governments, WorldCenterMap worldCenters, WildernessMap wilderness,
        Dictionary<Title, int> development, VanillaTitles.Plan? titlePlan,
        Dictionary<int, GovernmentMap>? eraGovernments, RetinueMap? retinues, AzgaarImport? azgaar,
        WorldCalendar? calendar, Flatmap flatmap, FrontierMap frontier, bool cultureAssets = true,
        IReadOnlyDictionary<Title, AppliedHistory.Lineage>? lineage = null, List<PastRuler>? pastRulers = null,
        SimDiplomacy? diplomacy = null, IReadOnlyDictionary<Title, PastRuler>? seatParents = null,
        RememberedPast? past = null, TerrainClass[]? provinceTerrain = null)
    {
        PrehistoryMap? prehistory = null;
        RulerMap? rulers = null;
        BookmarkCast? bookmarks = null;
        int artifactCount = 0;
        int struggleCount = 0;

        prehistory = Core.Stage.Time("prehistory", () => PrehistoryMap.Build(
            counties, provinces, order, landCount, realms, cultures, faiths,
            governments, worldCenters, wilderness, cfg, new Rng(cfg.Seed ^ 0x4821 ^ cfg.PeopleSalt), lineage,
            diplomacy, seatParents,
            raceOf: cfg.EnableFantasyEthnicities && cfg.RaceMode != MapConfig.FantasyRaceMode.HumanOnly
                ? c => ethnicities.For(c).Archetype
                : null));

        // An applied history's predecessors, beside the ancestors prehistory invents. Before the
        // rulers and everything that writes about them, so the character file and the title
        // history are written from the same list. Nothing for a generated world.
        if (pastRulers is { Count: > 0 }) prehistory!.AddPastRulers(pastRulers);

        // The children who never ruled, for every dead parent either list holds, so the dynasty
        // trees fan out. Last of the people, on a stream of its own: nothing above moves.
        var (kin, livingKin) = prehistory!.AddKin(cultures, cfg);
        Console.WriteLine($"  pre-history: {kin} kin who never ruled ({livingKin} alive at the start)");

        // After prehistory, which it reads the houses and fathers from, and before
        // anything that names a ruler: the bookmarks and the character file both read
        // from this rather than each drawing the man again.
        rulers = Core.Stage.Time("rulers", () => RulerMap.Build(
            counties, cfg, realms, cultures, faiths, governments, wilderness, prehistory));

        // On a world of vanilla titles, the holders are vanilla's own people: whoever held
        // each title in vanilla's history on the start date, with their house and family.
        // Right after the roster and before anything names a ruler. See VanillaCharacters.
        if (titlePlan is not null)
            Core.Stage.Time("vanilla characters", () => VanillaCharacters.Import(titlePlan,
                VanillaCatalog.Read(gameDir), realms, rulers!, prehistory!, cultures, faiths, empires,
                cfg.EraOffset, new Rng(cfg.Seed ^ 0x7A15)));

        // The people of the additional bookmarks, on the maps the formation simulation drew
        // for their dates. Null unless asked for; it redraws nothing above, so the
        // start-date world is unchanged, and it only adds dynasties to prehistory.
        if (cfg.UsesAdditionalBookmarks)
            prehistory!.Eras = Core.Stage.Time("additional bookmarks", () => BookmarkEras.Build(
                cfg, counties, realms, rulers!, prehistory!, cultures, faiths, governments, wilderness,
                eraGovernments));

        var adventurers = Core.Stage.Time("adventurers", () => AdventurerRoster.Build(
            cfg, counties, realms, cultures, faiths, wilderness, prehistory.Eras));
        AdventurerWriter.WriteAll(modDir, cfg, adventurers, ethnicities);
        Console.WriteLine($"  adventurers: {adventurers.All.Count} camp leaders across the bookmarks (outside simulation)");

        // The Restorationist society: a fallen crown, its house and its sworn, read off the world
        // the lines above decided. Its own files only, and nothing it mints is added to prehistory,
        // so every other file is byte-identical with the society on or off. Here rather than at the
        // end so a re-emit of the history layer redoes it with the realms that history left.
        if (cfg.EnableSocieties)
        {
            var restoration = Core.Stage.Time("restoration society", () => Restoration.Build(
                empires, realms, cultures, faiths, wilderness, rulers!, prehistory!, cfg));
            RestorationWriter.WriteAll(modDir, cfg, restoration, cultures, ethnicities);
            Console.WriteLine(restoration is null
                ? "  restoration society: no fallen crown fits this world; the society is switched off"
                : $"  restoration society: {restoration.Crown.Key} ({restoration.CountyCount} counties) fell in "
                  + $"{restoration.FellYear} ({(restoration.CrownHeld ? "usurped" : "broken")}, {restoration.FallKind}, {(restoration.FromHistory ? "recorded" : "invented")}); "
                  + $"pretender {restoration.PretenderId} ({(restoration.PretenderLanded ? "landed" : "in exile")}), "
                  + $"{restoration.Members.Count} sworn, usurper {restoration.UsurperId ?? "none"}");

            // The inversion cult, after the Restorationists: one society per character, so anyone
            // they swore is out of the cult's reach.
            var taken = new HashSet<string>(StringComparer.Ordinal);
            if (restoration is not null)
            {
                taken.Add(restoration.PretenderId);
                foreach (var m in restoration.Members) taken.Add(m.Id);
            }
            var cult = Core.Stage.Time("inversion cult", () => InversionCult.Build(faiths, rulers!, taken, cfg, realms, wilderness));
            CultWriter.WriteAll(modDir, cfg, cult);
            Console.WriteLine(cult is null
                ? "  inversion cult: no faith fits this world; the cult is switched off"
                : $"  inversion cult: inside {cult.Host.Key} ({cult.Host.Counties.Count} counties, "
                  + $"{(cult.Host.Religion.Monotheist ? "monotheist" : "pagan")}), serving {cult.DevilName}; "
                  + $"{cult.Members.Count} sworn, {cult.Inversions.Count} doctrines to invert, "
                  + $"head of faith {(cult.Host.Head is null ? "none" : cult.Host.Head.TitleKey)}");
        }

        // Beside the artifacts rather than beside the roster: both are things the rulers
        // already own on the start date, and both need the rulers to exist first.
        if (retinues is not null)
            Core.Stage.Time("starting retinues",
                () => RetinueWriter.WriteStartingRegiments(modDir, cfg, retinues, rulers));

        // Reads prehistory for the same reason the bookmarks do: an heirloom needs the
        // dead man it was made for and the house it was taken from, and both were decided
        // a few lines up. Without them every artifact ships with an empty history panel.
        // World centres and development are read for placement weighting only, and both are
        // optional there: a map with no wonders scatters its treasure exactly as this did
        // before, rather than needing a branch of its own.
        // Forged before the artifacts that wear them: a generated weapon picks its look
        // from this pool, so the pool has to exist first. One pool per weapon kind that has
        // a parts library; kinds without one fall back to the stock catalogue, which is a
        // supported answer rather than a failure.
        var composed = Core.Stage.Detail("  · weapon forge",
            () => WeaponForgeStep.ComposeWeaponCatalogue(modDir, gameDir, new Rng(cfg.Seed ^ 0x5A0D)));

        var artifacts = Core.Stage.Detail("  · artifacts", () => MapGen.ArtifactMap.Build(
            counties, cultures, faiths, realms, wilderness, prehistory,
            worldCenters, development, cfg, new Rng(cfg.Seed ^ 0x4A1F), composed.Looks));

        // Icons come after the artifacts and not with the catalogue, because which pairings
        // deserve one depends on which the world actually handed out. A thumbnail is the one
        // thing composition does not make cheap — geometry and masks are shared between
        // pairings, a thumbnail belongs to exactly one — so only the upper bands get drawn
        // and everything else keeps its kind's stock art.
        var forgedWeapons = Core.Stage.Detail("  · weapon icons",
            () => WeaponForgeStep.FinishTopArtifacts(modDir, gameDir, composed,
                artifacts.AllArtifacts.Select(a => (a.Visuals, a.Rarity)),
                ArtifactRarity.Famed, ArtifactRarity.Masterwork, new Rng(cfg.Seed ^ 0x4E17)));

        ArtifactWriter.WriteTemplates(modDir);
        Core.Stage.Detail("  · artifact visuals", () => ArtifactWriter.WriteVisuals(modDir, forgedWeapons));

        // The weapon icons exist from here. Read only; nothing when nobody watches. See Showcase.
        Core.Showcase.Publish(() => ShowcaseItems.Treasures(artifacts, forgedWeapons, modDir, gameDir));

        // Dresses weapons the *game* creates - inspirations, tournament prizes, adventurer
        // finds - from the same pool. Without it every player-earned weapon would be vanilla
        // art standing next to forged art in the same inventory. Keyed on culture, so it
        // needs this world's culture list rather than just the weapons.
        ForgedVisualOverrides.Write(modDir, forgedWeapons,
            [.. cultures.Cultures.Select(c => c.Key)]);

        // Armour, which needs no geometry at all: a vanilla war garment already carries the
        // mask and variation hooks a forged weapon does, so a look is a palette and some
        // text. Culture picks the garment, the artifact's type picks the material.
        //
        // These three read nothing about who rules what — only the cultures and the asset
        // libraries — and they patch the mod's own copies of vanilla files, so running them over a
        // mod that already has their patches applies them twice. A re-emit (cultureAssets false)
        // leaves what the write put there, which is exactly what they would produce again.
        if (cultureAssets)
        {
            Core.Stage.Detail("  · armour forge", () => ArmorForgeStep.WriteAll(modDir, gameDir,
                [.. cultures.Cultures.Select(c => c.Key)],
                cultures.Cultures.ToDictionary(c => c.Key, c => c.ClothingGfx, StringComparer.Ordinal)));

            // Hand-modelled pieces from assets/armors, worn from a debug flag. After the forge
            // above, because that is what splices the gene template both of them rely on.
            CustomArmorStep.WriteAll(modDir, gameDir);

            // Rigid pieces hung off portrait bones - pauldrons today, any slot later. After the
            // armour forge because it garnishes what that emits, though it depends on none of it.
            BonePieceStep.WriteAll(modDir, gameDir, [.. cultures.Cultures.Select(c => c.Key)]);
        }
        ArtifactWriter.WriteModifiers(modDir, artifacts);
        ArtifactWriter.WriteLocalisation(modDir, artifacts);
        ArtifactWriter.WriteOnGameStart(modDir, artifacts, cfg);
        artifactCount = artifacts.AllArtifacts.Count;

        if (forgedWeapons.Count > 0)
        {
            Console.WriteLine("  forged weapons: " + string.Join(", ",
                forgedWeapons.GroupBy(a => a.Kind)
                    .Select(g => $"{g.Count()} {g.Key}(s)"))
                + " in the artifact pool");

            // The band split is printed because it is the one part of the forge a config
            // change can quietly move: raise WeaponPoolSizePerKind and it widens, drop it
            // below four and bands start sharing looks. Neither shows in the emitted files
            // without opening them. Counted across every kind rather than per kind, since a
            // library that under-fills its pool gets a shorter ladder than its neighbours.
            Console.WriteLine("    bands: " + string.Join(", ",
                forgedWeapons.Where(a => a.Tier is not null)
                    .GroupBy(a => a.Tier!.Value)
                    .OrderBy(g => g.Key)
                    .Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}")));
        }

        var bookmarkResult = Core.Stage.Detail("  · bookmarks", () => BookmarkWriter.WriteAll(
            modDir, gameDir, cfg, provinces, order, empires,
            realms, development, cultures, governments, wilderness, prehistory,
            rulers, azgaar, calendar, flatmap));

        // Kept for the editor: re-emitting a ruler means re-emitting the bookmark that
        // describes him, and the cast is the record of who that is.
        bookmarks = bookmarkResult.Cast;

        Core.Stage.Detail("  · character history", () => HistoryWriter.WriteAll(
            modDir, cfg, empires, realms, development,
            cultures, ethnicities, faiths, governments, wilderness, prehistory, rulers, calendar));

        // Last of the history block, because it reads everything the rest of it decided.
        // Inside the block rather than beside it: with --no-history there are no houses, no
        // wars and no artifacts, so a chronicle written there could only repeat the map back
        // at the player, and the GUI already treats a missing key as "no button".
        var chronicle = Core.Stage.Time("chronicle", () => ChronicleMap.Build(
            empires, realms, development, cultures, faiths, wilderness, prehistory,
            artifacts, worldCenters, cfg, new Rng(cfg.Seed ^ 0x104E), past?.Since, past?.Events, past?.Headlines));

        // The historical battlefields are the chronicle's wars, so after it. The --no-history
        // branch writes the grand cities alone.
        Core.Stage.Time("points of interest",
            () => PoiWriter.WriteAll(modDir, gameDir, empires, development, wilderness, chronicle, cfg.StartYear,
                provinceTerrain));

        // After the chronicle, which is the thing that decides where a struggle is. Reads
        // the counties for its membership and the chronicle only for its tension, so it
        // cannot invent a quarrel the lore panel does not also report.
        var struggles = Core.Stage.Time("struggles", () => StruggleMap.Build(
            empires, chronicle, cultures, faiths, wilderness, cfg,
            new Rng(cfg.Seed ^ 0x57A6)));

        // Written after the struggles it reads, not after the chronicle it is made of: the
        // lore panel closes with the name of the struggle a title is caught up in, and that
        // name does not exist until the line above has run.
        //
        // Only this is gated, not the build above: the chronicle is also where struggles
        // come from. The lore it writes is read by the Realm Lore panel and nothing else.
        if (cfg.EnableChronicle)
            ChronicleWriter.WriteAll(modDir, chronicle, struggles, empires);

        Core.Stage.Detail("  · struggle art",
            () => StruggleWriter.WriteAll(modDir, gameDir, cfg, struggles, flatmap, provinces, order));
        struggleCount = struggles.Struggles.Count;

        // The half of the chronicle the game writes. After the struggles because it
        // narrates their phase changes by name, and after the frontier for the same reason.
        Core.Stage.Detail("  · chronicle (runtime)",
            () => ChronicleRuntimeWriter.WriteAll(modDir, cfg, struggles, frontier));

        WarWriter.WriteAll(modDir, prehistory, cfg);
        Core.Stage.Detail("  · portraits", () => PortraitWriter.WriteAll(
            modDir, gameDir, bookmarkResult.PortraitRequests, ethnicities,
            RaceMorphWriter.RacesOn(cfg), cfg.Seed));

        return new HistoryLayer(prehistory, rulers, bookmarks, artifactCount, struggleCount, adventurers);
    }
}
