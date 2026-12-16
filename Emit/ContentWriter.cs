using System.Text;
using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.Io;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

/// <summary>
/// Writes the script half of the mod: landed titles, province history, terrain and
/// localisation, plus the overrides that neutralise vanilla data keyed to the old province ids.
/// All of these are script files, so they are written UTF-8 **with** BOM.
/// </summary>
public static partial class ContentWriter
{
    /// <returns>
    /// The handful of things a later edit needs — see <see cref="WrittenContent"/>. Ignored by the
    /// command line, which writes once and exits.
    /// </returns>
    /// <param name="shippedHeightmap">The heightmap <see cref="MapDataWriter.WriteAll"/> wrote.
    /// The scatter passes need it, and it is required rather than optional on purpose: the bug it
    /// fixes was a scatter quietly reading a surface the game never renders, and a default would
    /// let that back in with no compile error to catch it.
    ///
    /// Asked for rather than handed over, because map_data may still be writing it on another
    /// thread when this method starts. It is read at exactly one place — the rendered heightmap,
    /// which comes after the terrain textures and masks — so by the time this is called the work
    /// behind it has had eleven seconds to finish, and the caller decides whether that is a join
    /// or just a field read.</param>
    public static WrittenContent WriteAll(string modDir, string gameDir, MapConfig cfg,
            ProvinceMap provinces, int[] order, int baronyCount, int landCount, int riverCount,
            List<Title> empires, TerrainData terra, TerrainClassifier.Result classified, Rng rng,
            Func<ushort[]> shippedHeightmap,
            bool writeHistory = true, MapGen.Drainage? drainage = null,
            MapGen.AzgaarImport? azgaar = null,
            AppliedHistory? applied = null)
    {
        var terrain = classified.Terrain;
        var provinceElevation = terra.ProvinceElevation;
        var runStarted = DateTime.UtcNow;

        Core.Stage.Time("blank vanilla data", () => BlankVanillaData(modDir, gameDir));

        // Every decision up to the water names, taken before any of it is written. The four files
        // that used to be written between those stages follow straight after, in the order they
        // always went out in. See WorldModel.
        var world = BuildWorld(gameDir, cfg, provinces, order, baronyCount, landCount, riverCount,
            empires, terra, classified, drainage, azgaar, applied);

        var provinceTerrain = world.ProvinceTerrain;
        var vocabulary = world.Vocabulary;
        var counties = world.Counties;
        var development = world.Development;
        var titlePlan = world.TitlePlan;
        var ethnicities = world.Ethnicities;
        var worldCenters = world.WorldCenters;
        var realms = world.Realms;
        var governments = world.Governments;
        var eraGovernments = world.EraGovernments;
        var hegemonShare = world.HegemonShare;
        var steppe = world.Steppe;

        // Two views of the wild and its peoples. The realm layer — who holds what and everything
        // written about them — stands on the frontier an applied history left; every layer the
        // re-emit keeps (culture and religion files, holy sites, map objects) on the generated one.
        // The same objects on a generated world. See ApplyHistory, which writes the same split.
        var (wilderness, cultures, faiths, frontier, _) = world.RealmLayer;
        var (generatedCultures, generatedFaiths, generatedWilderness) = (world.Cultures, world.Faiths, world.Wilderness);
        var crossings = world.Crossings;
        var routes = world.Routes;
        var silkRoad = world.SilkRoad;
        var waterNames = world.WaterNames;

        // The raster and scatter half of the run, started here rather than where its output
        // appears in the log: the terrain textures and their masks are eleven seconds on sixteen
        // cores, the content section between here and the flatmap is ten on one, and neither
        // reads a thing the other writes. It writes gfx/map/terrain and gfx/map/map_object_data;
        // everything below writes common, history, localization, gui and gfx/interface, and
        // FlatmapWriter keeps to gfx/map/terrain/flat_maps.
        //
        // NOT ANY EARLIER. BuildWorld's cultivation stage rewrites the pixel terrain raster — the
        // farmland and the oases — and the textures paint from that raster, so they cannot start
        // until it has returned. Nothing after it writes to the raster, the climate or the
        // elevation again.
        //
        // It owns the shared Rng — terrain textures draws from it first and the four scatter
        // writers after, in this order — and nothing else in this method touches that instance:
        // every other writer seeds its own stream from cfg.Seed. So the stream's order is what it
        // was when this ran after the flatmap.
        //
        // Its second half needs two things the main thread has not made yet: the heightmap as
        // map_data shipped it, and the drawn roads and holding anchors. It waits for them on rasterInputs, which is set
        // at the fork below. Its console output is collected and replayed at the join in the
        // place it always printed; see ConsoleFork for why the log order is worth the trouble.
        //
        // Background rather than Time for the first two: they overlap the phases below, and Stage
        // sums the un-nested spans against the wall clock.
        var rasterInputs = new TaskCompletionSource<(ushort[] Shipped, IReadOnlyList<List<(double X, double Y)>> RoadLines,
            MapGen.ProvinceAnchor.Anchors Anchors)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        long forkReachedAt = 0, rasterDoneAt = 0;

        var rasterBranch = Core.ConsoleFork.Start(() =>
        {
        // Full-resolution heightmap elevation passed to detail texture generator
        Core.Stage.Background("terrain textures", () =>
        {
            byte[]? streams = drainage is null ? null
                : DryBeds(MapDataWriter.RiverIndices(cfg, provinces, drainage, quiet: true), provinces);
            TerrainTextureWriter.WriteAll(modDir, cfg, terrain,
                classified.Climate, terra.Elevation, classified.Field, rng, classified.RiverWater,
                ImpassableRaster(provinces), streams, StreamGreen(streams, drainage, terrain, cfg));
        });

        Core.Stage.Background("terrain masks", () => TerrainMaskWriter.WriteAll(modDir, gameDir, cfg));

        // Whatever of those two ran on past the fork is wall time no phase is holding: the history
        // half is a Detail and the spans below have not started.
        long reached = Volatile.Read(ref forkReachedAt);
        if (reached != 0)
            Core.Stage.Account("terrain textures and masks (past the fork)",
                (long)System.Diagnostics.Stopwatch.GetElapsedTime(reached).TotalMilliseconds);

        var inputs = rasterInputs.Task.GetAwaiter().GetResult();

        // The scatters are placed against the heightmap *as the engine will reconstruct it*, not
        // against the one we computed. Two passes move that surface and both have to be in it.
        //
        // First the coastline work MapDataWriter does before writing heightmap.png — forcing
        // the shore to agree with provinces.png, then plunging the shelf and smoothing the land
        // side. That is precisely what moves the shoreline, so this takes the array that writer
        // shipped rather than converting terra.Elevation a second time and missing it.
        //
        // Then the packer, which quantises the terrain into a tile atlas and reassembles it, near
        // a shore by enough to leave trunks standing in water. Reconstruct shares its LOD
        // assignment with Pack, so feeding it the shipped array is also what makes the surface the
        // scatter reads agree with the packed one tile for tile.
        // Kept in 16-bit as well for the docks, which stand on the sea bed: the simulation scale
        // does not keep the depths under the water.
        ushort[] rendered16 = [];
        var renderedElevation = Core.Stage.Time("rendered heightmap", () =>
            HeightmapSource.ToSimulationScale(
                rendered16 = HeightmapPacker.Reconstruct(
                    inputs.Shipped, cfg.Width, cfg.Height, cfg.HeightmapSagBudget,
                    HeightmapPacker.TileStepFor(cfg), cfg.BalanceNeighbourLods), cfg));

        // renderedElevation for all three, not terra.Elevation: every one of them seeds from
        // province-resolution terrain and then jitters to a sub-pixel position, and has to ask the
        // heightmap the engine renders whether that spot is dry. See ScatterGround.
        Core.Stage.Time("trees", () => TreeWriter.WriteAll(modDir, cfg, terrain, classified.Climate, renderedElevation, rng,
            classified.RiverWater, inputs.Anchors, inputs.RoadLines));
        Core.Stage.Time("animals", () => AnimalWriter.WriteAll(modDir, cfg, terrain, renderedElevation, rng));
        Core.Stage.Time("env effects", () => EnvEffectWriter.WriteAll(modDir, cfg, terrain, renderedElevation, rng));
        // A bridge wherever a drawn road crosses a river, as vanilla 1.21 does. Its rivers.png is
        // rebuilt (quietly, ~0.1 s) rather than passed down from the map data writer.
        Core.Stage.Time("bridges", () => BridgeWriter.WriteAll(modDir, cfg, provinces, inputs.RoadLines,
            MapDataWriter.RiverIndices(cfg, provinces, drainage, quiet: true), classified.Climate));
        // The harbour towns' docks, laid against the same rendered heightmap. See Harbours.
        Core.Stage.Time("docks", () => DockWriter.WriteAll(modDir, cfg, rendered16, inputs.Anchors.Harbours));
        // City scatter (suburbs around developed holdings) was retired with CK3 1.21, whose
        // districts draw a city's outskirts in game. The mod folder is not wiped between runs, so
        // clear the file older builds left behind.
        string retiredCityScatter = Path.Combine(modDir, "gfx", "map", "map_object_data", "city_scatter.txt");
        if (File.Exists(retiredCityScatter)) File.Delete(retiredCityScatter);
        Core.Stage.Time("map table", () => MapTableWriter.WriteAll(modDir, cfg, gameDir));
        Core.Stage.Time("holding models", () => HoldingModelWriter.WriteAll(modDir, gameDir, cfg));
        Volatile.Write(ref rasterDoneAt, System.Diagnostics.Stopwatch.GetTimestamp());
        });

        // For a run that dies between here and the fork: the branch is a live thread writing into
        // the mod folder and it is about to block on inputs that will now never arrive. Cancelling
        // them lets it end, and it is joined before the exception leaves — quietly, since that
        // exception is the one that matters. Past the fork the inputs are already set, this does
        // nothing, and the join there has its own finally.
        using var rasterUnwind = new Unwind(() =>
        {
            if (!rasterInputs.TrySetCanceled()) return;
            try { rasterBranch.JoinAndReplay(); }
            catch { /* already failing */ }
        });

        // The race head features — elves' ears, orcs' tusks, horns — built from the installed game's
        // head so they always match it. FIRST, because whether the horn gene shipped decides whether
        // the ethnicity files (and later the portrait DNA) may name it.
        Core.Stage.Time("race head shapes", () => RaceHeadWriter.WriteAll(modDir, gameDir, cfg));

        Core.Stage.Time("ethnicity files", () => EthnicityWriter.WriteAll(modDir, ethnicities));

        // The render-time enforcement of those ethnicities' races — same table, other end.
        Core.Stage.Time("race morph modifiers", () => RaceMorphWriter.WriteAll(modDir, cfg, ethnicities));

        Core.Stage.Time("government overrides",
            () => GovernmentWriter.WriteNomadNaming(modDir, gameDir, counties.Any(governments.IsNomad)));

        // Beside province_terrain's 00 file rather than inside the stage below, because it is
        // climate, not titles: every province's winter, and the climate.txt that would otherwise
        // load vanilla's ids onto this map. See WinterWriter.
        double[] winterBias = [];
        Core.Stage.Time("winter", () =>
        {
            winterBias = WinterWriter.Severity(classified.Field, provinces, order, landCount);
            WinterWriter.WriteAll(modDir, winterBias, baronyCount, landCount);
        });

        // After winter, because a good's odds read the same winter bias the game will, and before
        // province history, whose county capitals start with a resource district for one of them.
        Dictionary<Title, List<string>> tradeGoods = [];
        HashSet<int> waterside = [];
        Core.Stage.Time("trade goods", () =>
        {
            var survey = MapGen.ProvinceSurvey.Take(provinces, order, baronyCount, null);
            for (int id = 1; id < survey.Coastal.Length; id++)
                if (survey.Coastal[id] || survey.Riverside[id]) waterside.Add(id);
            TradeGoodsWriter.Write(modDir, tradeGoods = MapGen.TradeGoods.Assign(
                cfg.Seed, counties, provinceTerrain, winterBias, survey, provinces.Width, provinces.Height));
        });

        // Assigned inside the stage below and kept for WrittenContent — the holdings come off one
        // Rng walked across the whole world, so this is the only chance to see them.
        Dictionary<int, string> holdings = [];
        List<ProvinceRow> provinceRows = [];
        EraHoldings? eraHoldings = null;

        Core.Stage.Time("titles, history and localisation", () =>
        {
            WriteLandedTitles(modDir, empires, faiths, wilderness, HegemonSeat(empires, realms));
            WriteProvinceTerrain(modDir, provinceTerrain, landCount);
            (provinceRows, holdings) = BuildProvinceHistory(cfg, empires, provinceTerrain, development, cultures, faiths, governments, wilderness, worldCenters, silkRoad, cfg.Seed, azgaar, tradeGoods: tradeGoods, waterside: waterside);
            eraHoldings = BuildEraHoldings(cfg, empires, wilderness, eraGovernments, holdings, realms,
                generatedCultures, generatedFaiths, world.RealmLayer);
            EmitProvinceHistory(modDir, provinceRows, holdings, eraHoldings);
            WriteLocalisation(modDir, empires, waterNames, provinces, baronyCount, landCount, riverCount);
        });

        Core.Stage.Time("wonders", () => WonderWriter.WriteAll(modDir, gameDir, worldCenters, cfg.EnableWilderness));
        Core.Stage.Time("wonder index", () => WonderIndex.Write(modDir, worldCenters));

        Core.Stage.Time("title tiers", () => TitleTierWriter.WriteAll(modDir, cultures, empires, faiths,
            cfg.NativeRankTooltips));

        // After the de jure tree and the wilderness pass, because the formation decisions read
        // both, and before nothing in particular: no other writer reads what this one produces.
        Core.Stage.Time("decisions", () =>
        {
            var (decisions, written) = WriteFormationDecisions(modDir, empires, wilderness);

            // Whether an empire is held is a runtime question and the decision asks it at runtime,
            // so every empire gets one. The start-date count is reported anyway because it is the
            // only number that says how many a player could take on day one.
            int openAtStart = empires.Count(e => FormationDecisions.HasFormation(decisions, e)
                                              && !realms.HolderCounty.ContainsKey(e));

            bool crowned = Titles.HegemonyOf(empires) is { } crown
                        && FormationDecisions.HasFormation(decisions, crown);

            Console.WriteLine(written == 0
                ? "  decisions: none (no empire with enough settled land to be worth forming)"
                : $"  decisions: {written - (crowned ? 1 : 0)} empire formations of "
                + $"{empires.Count} empires, {openAtStart} unformed at the start date"
                + (crowned ? ", and the hegemony above them" : ""));
        });

        // The world's way of war. Runs here because it is the last social layer and reads all of
        // the others — the ground a people holds *after* cultivation has moved the farmland, the
        // government most of them live under, the temperament their ethos gave them — and because
        // the culture files below have to carry the innovations it invents. Nothing downstream of
        // it changes a culture, so this is the earliest point at which its inputs are all final.
        //
        // The generated governments, not an applied history's: a culture's regiments are part of
        // the world that applying a history keeps as it was written. See WorldModel.GeneratedGovernments.
        var retinues = cfg.EnableGeneratedRetinues
            ? Core.Stage.Time("retinues", () => MapGen.Retinues.Build(generatedCultures.Declared(), world.GeneratedGovernments,
                provinceTerrain, vocabulary, cfg, new Rng(cfg.Seed ^ 0x3AA7),
                // Only when races are on: every culture is Human otherwise, and passing that would
                // tilt every human world's regiments toward the Human-tagged profiles.
                cfg.EnableFantasyEthnicities && cfg.RaceMode != MapConfig.FantasyRaceMode.HumanOnly
                    ? c => ethnicities.For(c).Archetype
                    : null))
            : null;
        if (retinues is not null) Core.Showcase.Publish(() => ShowcaseItems.Regiments(retinues, gameDir));

        Core.Stage.Time("culture files",
            () => CultureWriter.WriteAll(modDir, cfg, generatedCultures.Declared(), ethnicities, vocabulary,
                new Rng(cfg.Seed ^ 0x0C1A), retinues?.Innovations, tradeGoods));

        // The high elves' Great Work names, in their own tongues. Only where the Fantasy set ships
        // (the same condition as StaticFileWriter.Fantasy), on an Rng of its own.
        if (cfg.EnableFantasyEthnicities && cfg.RaceMode != MapConfig.FantasyRaceMode.HumanOnly)
        {
            int named = GreatWorkNameWriter.WriteAll(modDir, generatedCultures.Declared().Cultures, ethnicities,
                new Rng(cfg.Seed ^ 0x6EA7));
            Console.WriteLine($"  great works: {named} high-elf culture(s) given {GreatWorkNameWriter.NamesPerCulture} names each");
        }

        if (retinues is not null)
        {
            Core.Stage.Time("men-at-arms", () => RetinueWriter.WriteAll(modDir, retinues));
            Core.Stage.Time("generated innovations",
                () => InnovationWriter.WriteAll(modDir, retinues.Innovations));
        }

        // After naming, so the calendar speaks the language the world's peoples ended up with.
        var calendar = WorldCalendar.Build(cfg, azgaar, generatedCultures);
        Core.Showcase.Publish(() => ShowcaseItems.Calendar(calendar));

        Core.Stage.Time("compatibility", () =>
        {
            CompatibilityWriter.WriteDefines(modDir, gameDir, cfg);
            CompatibilityWriter.WriteCultureEras(modDir, gameDir, cfg);
            CompatibilityWriter.WriteEpidemicDates(modDir, gameDir, cfg);
            CompatibilityWriter.WriteCalendarLocalisation(modDir, calendar);
            var regionMembers = steppe.RegionMembers();
            foreach (var (key, members) in silkRoad.RegionMembers()) regionMembers[key] = members;
            // The natural-disaster regions need terrain to sit on, neighbours to spread over, and
            // the hegemon's realm to stay mostly clear of; see WriteGeographicalRegions. Not
            // realms.CountyAdjacency — that one is built over the non-wilderness counties only
            // (Realms.Build), so a wilderness county has no entry in it and cannot be tested
            // against. Built once more here over every county, at the bridge distance Realms uses.
            var everyCountyAdjacency = Realms.BuildCountyAdjacency(counties, provinces, baronyCount, order,
                (int)Math.Round(cfg.Scaled(cfg.SeaBridgePixelsAtVanilla)));
            // Flood regions want actual riverbank rather than a terrain proxy; a few pixels either
            // side of the traced course is the land a river takes. See PlaceDisasterRegions.
            var riverside = MapGen.MajorRivers.RiversideCounties(terra.MajorRiversList, provinces,
                order, baronyCount, counties, Math.Max(2, (int)Math.Round(cfg.Scaled(4))));
            var entrepotProvinces = PlaceEntrepots(regionMembers, counties, development, provinces, order,
                baronyCount, wilderness);
            CompatibilityWriter.WriteGeographicalRegions(modDir, gameDir, empires, cultures, regionMembers,
                wilderness, everyCountyAdjacency, provinceTerrain,
                Realms.HegemonRealmCounties(realms, empires, wilderness), riverside, entrepotProvinces);
            CompatibilityWriter.WriteHolySites(modDir, gameDir, empires, generatedFaiths);
            CompatibilityWriter.WriteDecisionBlocks(modDir, gameDir);
            CompatibilityWriter.WriteHistoricalSetupStubs(modDir, gameDir, cfg);
            CompatibilityWriter.WriteHolyOrderTypeBlanks(modDir, gameDir, cfg);
        });

        // After the regions it points at, and nothing reads what it writes.
        Core.Stage.Time("great steppe files", () => SteppeWriter.WriteAll(modDir, gameDir, steppe));
        Core.Stage.Time("vanilla identity guard", () => VanillaIdentityWriter.WriteAll(modDir, gameDir, cfg));
        Core.Stage.Time("the wilds files", () => FrontierWriter.WriteAll(modDir, cfg, frontier));
        Core.Stage.Time("silk road files", () => SilkRoadWriter.WriteAll(modDir, gameDir, cfg, silkRoad));
        // The situation is started from one history entry and nothing else (see the writer), so
        // MapConfig.DynasticCycle off is simply that entry not being written; the guarded
        // on_actions and the Silk Road link handle its absence at runtime.
        Core.Stage.Time("dynastic cycle", () =>
        {
            if (cfg.DynasticCycle) DynasticCycleWriter.WriteAll(modDir, empires, hegemonShare);
            else Console.WriteLine("  dynastic cycle: not started (MapConfig.DynasticCycle is off)");
        });
        // Independent of the situation above: the hegemony wears China's arms, robes and throne
        // room whether or not the Dynastic Cycle is running, because all of it keys off the title
        // rather than off the situation. Not gated on MapConfig.DynasticCycle for that reason.
        Core.Stage.Time("hegemony flavour",
            () => HegemonyFlavourWriter.WriteAll(modDir, gameDir, empires));
        // Mood music pools are gated on vanilla heritages a generated culture never has, plus a
        // Dynastic Cycle branch that every independent satisfies. MusicWriter keys them on dress.
        Core.Stage.Time("music pools", () => MusicWriter.WriteAll(modDir, gameDir));
        Core.Stage.Time("institutional faith mechanics", () => InstitutionalFaithWriter.WriteAll(modDir, gameDir, faiths));
        Core.Stage.Time("patron saints", () => StartingSaintWriter.WritePatronSaints(modDir, gameDir, faiths));

        Core.Stage.Time("route files", () => RouteWriter.WriteAll(modDir, routes, crossings, silkRoad,
            provinces, order, baronyCount, provinceTerrain));

        Core.Stage.Time("mountain passes",
            () => PassWriter.WriteAll(modDir, MapGen.MountainPasses.ProvinceIds(provinces, order, baronyCount)
                .Where(p => p.Pass.Kind == MapGen.PassKind.Mountain).ToList()));
        Core.Stage.Time("landmarks", () => PassWriter.WriteLandmarks(modDir, world.Landmarks, provinceTerrain));

        Core.Stage.Time("religion files", () => ReligionWriter.WriteAll(modDir, generatedFaiths.Declared(), cfg.Seed, cfg.ReligionTooltips));
        // Ecclesiastical government without Christianity: the generated half of the Procedural set.
        Core.Stage.Time("hierarchical clergy", () => HierarchyFlavourWriter.WriteAll(modDir, gameDir, cfg));
        Core.Stage.Time("chaplain titles", () => ChaplainTitleWriter.WriteAll(modDir, gameDir, generatedFaiths.Declared()));

        // After the religion files rather than with the faiths: a generated faith's icon is drawn
        // by the writer above, and this is the first moment it exists to be shown. Their map
        // first, so the pins land on it. See Showcase.
        Core.Showcase.Picture("Faiths", () => ShowcaseItems.FaithPicture(generatedFaiths, provinces, order,
            baronyCount, landCount, empires, generatedWilderness));
        Core.Showcase.Publish(() => ShowcaseItems.Faiths(generatedFaiths, modDir, gameDir, new(provinces, order),
            generatedWilderness));
        if (generatedFaiths.Faiths.Any(f => f.Sees.Count > 0))
        {
            Core.Showcase.Picture("Sees", () => ShowcaseItems.SeePicture(generatedFaiths, provinces, order,
                baronyCount, landCount, empires, generatedWilderness));
            Core.Showcase.Publish(() => ShowcaseItems.Sees(generatedFaiths, new(provinces, order), generatedWilderness));
        }

        // After the religions, whose crown-or-regalia answer it writes into CK3's triggers, and
        // after the titles it reads seats off. It writes nothing anything else reads.
        Core.Stage.Time("coronation files",
            () => CoronationWriter.WriteAll(modDir, gameDir, empires, faiths.Declared()));

        // Vanilla heads of faith a vanilla faith kept are declared in landed_titles above, as real
        // titles with a seat and a holder; shimming them too would declare each one twice.
        Core.Stage.Time("vanilla titulars",
            () => CompatibilityWriter.WriteVanillaTitulars(modDir, gameDir, empires,
                faiths.Faiths.Where(f => f.Head is { Inherited: true }).Select(f => f.Head!.TitleKey)));

        // Once, for both the locators and the city scatter: a slope field and a distance transform
        // over the whole province raster, which each of them used to run for itself off the same
        // two inputs. Hoisted here rather than memoised inside ProvinceAnchor so the sharing is
        // visible at the call site and the two writers cannot drift apart.
        var anchors = Core.Stage.Time("province anchors", () =>
        {
            // Harbour towns: every coastal county capital, unless its land is wild or ruined or its
            // wonder is a wall the holding has to stand inside. See Harbours.
            var seats = new HashSet<int>();
            var keep = new HashSet<int>();
            foreach (var county in counties)
            {
                bool wild = generatedWilderness?.Contains(county) == true;
                if (!wild && county.Children.Count > 0) seats.Add(county.Children[0].ProvinceId);
                if (wild) foreach (var barony in county.Children) keep.Add(barony.ProvinceId);
            }
            foreach (var center in worldCenters.Centers)
                if (center.Wonder.Encloses > 0) keep.Add(center.Wonder.Barony.ProvinceId);

            var computed = MapGen.ProvinceAnchor.Compute(provinces, provinceElevation, cfg, order, seats, keep);

            // Before either writer reads them: a wall-circuit wonder stands on its holding, not
            // beside it, and the city scatter has to know the ring is there.
            MapGen.ProvinceAnchor.EncloseHoldings(computed, worldCenters, provinces, order,
                provinceElevation, cfg);
            return computed;
        });

        Core.Stage.Time("locators", () => LocatorWriter.WriteAll(modDir, gameDir, provinces, order, landCount, anchors, cfg));
        // The road file and its spline network, after the locators: the network's hubs stand on the
        // holdings' anchors, so a drawn road starts at the castle. Its land lines carry the bridges.
        var roadLines = Core.Stage.Time("roads", () => RoadWriter.WriteAll(modDir, routes, baronyCount, provinces, order, anchors));
        Core.Stage.Time("casus belli", () => CasusBelliWriter.WriteAll(modDir, gameDir, cfg));
        Core.Stage.Time("council tasks", () => CouncilTaskWriter.WriteAll(modDir, gameDir, cfg));
        Core.Stage.Time("faction rules", () => FactionWriter.WriteAll(modDir, gameDir, cfg));
        Core.Stage.Time("frontend", () => FrontendWriter.WriteFrontend(modDir, gameDir, cfg.MenuPortraits));
        Core.Stage.Time("GUI changes",
            () => GuiWriter.WriteAll(modDir, gameDir, cfg.EnableSocieties || cfg.EnableSocietyPrototype, cfg.EnableWilderness,
                cfg.EnableChronicle));

        if (cfg.EnableFantasyEthnicities && cfg.RaceMode != MapConfig.FantasyRaceMode.HumanOnly)
        {
            Core.Stage.Time("character interactions",
                () => InteractionWriter.PatchMarriageInteractions(modDir, gameDir));
        }

        if (cfg.EnableWilderness)
            Core.Stage.Time("poetry interactions",
                () => InteractionWriter.PatchPoetryInteractions(modDir, gameDir));

        if (cfg.EnableWilderness)
            Core.Stage.Time("scheme interactions",
                () => InteractionWriter.PatchSchemeInteractions(modDir, gameDir));

        if (cfg.EnableWilderness)
            Core.Stage.Time("dummy deaths",
                () => DummyDeathWriter.WriteAll(modDir, gameDir));

        if (cfg.EnableWilderness)
            Core.Stage.Time("culture divergence",
                () => CultureEmergenceWriter.PatchDivergence(modDir, gameDir));

        // These two come before the split below rather than in either half of it, because both
        // halves need them: the history branch reads `flatmap` for the struggle art and reads
        // flatmap.dds back off disk for the bookmark background, and neither can be racing the
        // writer that produces them. Neither takes the shared Rng, so hoisting them past the
        // terrain textures leaves that stream's order untouched.
        Core.Stage.Time("map graphics", () => MapGraphicsWriter.WriteAll(modDir, gameDir, cfg, provinces, order, landCount,
            classified.Field));

        // Kept rather than dropped: StruggleArt cuts each struggle's window background out of this
        // same buffer further down, and re-rendering or re-reading it there would be the same
        // parchment twice.
        var flatmap = Core.Stage.Time("flatmap", () => FlatmapWriter.WriteAll(
            modDir, cfg, provinces, order, landCount, provinceElevation, routes, generatedWilderness,
            world.Landmarks, gameDir));

        // The launcher and Workshop picture, cut from the same buffer while it is still in memory.
        //
        // In the background, because it is three seconds on one core and nothing waits on it: it
        // reads the flatmap buffer (which nobody writes to again), descriptor.mod and the game's
        // fonts, and writes thumbnail.png, which nothing reads back. Everything the main thread
        // prints from here is held behind its one log line until the join; see ConsoleFork.Aside.
        // Joined before the static files, like the branches, and on the way out of a failed run.
        using var thumbnail = Core.ConsoleFork.StartAside(
            () => Core.Stage.Background("thumbnail", () => ThumbnailWriter.Write(modDir, gameDir, flatmap)));

        // The raster and scatter branch started above has been at the terrain textures and masks
        // since BuildWorld returned. What follows is the other half of the split, the history,
        // which shares nothing with it and runs here on the main thread.
        //
        // Asked for here rather than where it is used, and this is the join with map_data when the
        // caller runs that concurrently. Here because it is the last point on the main thread
        // before the two branches start: joining inside the raster branch would work, but it would
        // bury map_data's console block — the river audit, the coastline report, the packing
        // figures — in the middle of that branch's output. This puts it between the content
        // section and the branches, where it reads as its own phase.
        //
        // It costs about nothing: map_data and the content section above are within milliseconds
        // of each other in length, so by the time this runs the branch has essentially finished.
        var shipped = shippedHeightmap();


        // Where an army can march across water: straits and major-river crossings, written into
        // map_data/adjacencies.csv over the stub the map writer left. See MapGen/Provinces/Crossings.cs.
        //
        // After the join, not straight after BuildWorld where the crossings are ready: map_data
        // writes that stub on its own thread, after the heightmap, so written any earlier this
        // file lands first only by timing, and a slow heightmap would put the stub back over it.
        // Past the join the map_data branch has finished, which also keeps this truncating write
        // clear of AssertMapDataComplete's scan for zero-byte files. Nothing reads it back before
        // here.
        Core.Stage.Time("adjacencies", () => MapDataWriter.WriteAdjacencies(modDir, crossings,
            provinces.Height, id => world.CrossingNames.GetValueOrDefault(id, id.ToString())));

        // The Wilderness set's building strip effect, whose body is the game's building list. It
        // reads the game folder and the shipped static sources and nothing this run writes, so it
        // is computed beside the two halves and only its log line waits for its old place.
        Task<int>? buildingStrip = cfg.EnableWilderness
            ? Task.Run(() => Core.Stage.Background("building strip", () => BuildingStripWriter.Write(modDir, gameDir)))
            : null;

        // The fork. The raster branch gets the two things it has been waiting for (or will be,
        // once the masks are done), and from here it holds the wall clock for this stretch.
        Volatile.Write(ref forkReachedAt, System.Diagnostics.Stopwatch.GetTimestamp());
        rasterInputs.SetResult((shipped, roadLines, anchors));

        // Null with --no-history, like Realms: rulers only exist once the history phase decides them,
        // and prehistory is kept beside them because re-emitting a ruler means re-emitting the
        // family and relations written around him.
        RulerMap? rulers = null;
        PrehistoryMap? prehistory = null;
        BookmarkCast? bookmarks = null;
        AdventurerRoster? adventurers = null;

        // Hoisted out of the block below for the debug panel, which reports them, and for the same
        // reason the three above are: nothing outside the history phase can see what it decided.
        // Counts rather than the maps themselves — the panel wants a number, and keeping a whole
        // ArtifactMap alive past the block that used it to say "312" would be the wrong trade.
        int artifactCount = 0;
        int struggleCount = 0;

        // The other half of the split. Runs on this thread while the raster branch runs on its
        // own; its output is collected the same way and replayed second, which is the order these
        // two printed in when they were sequential.
        //
        // Detail rather than Time on the span itself: Stage sums the un-nested spans against the
        // wall clock to say what is unaccounted for, and a span overlapping another one would be
        // counted twice and drive that remainder negative — the exact failure the nesting
        // distinction exists to prevent. The raster branch holds the wall time for this stretch;
        // this one is reported beside it rather than added to it.
        var historyLog = new StringWriter();
        try
        {
        Core.ConsoleFork.CaptureInto(historyLog, () =>
        {
        if (writeHistory)
        {
            Core.Stage.Detail("history and bookmarks", () =>
            {
                var layer = WriteHistoryLayer(modDir, gameDir, cfg, provinces, order, landCount, empires,
                    counties, realms, cultures, ethnicities, faiths, governments, worldCenters, wilderness,
                    development, titlePlan, eraGovernments, retinues, azgaar, calendar, flatmap, frontier,
                    lineage: world.Lineage, pastRulers: world.PastRulers, diplomacy: world.AppliedDiplomacy, seatParents: world.SeatParents, past: world.AppliedPast,
                    provinceTerrain: provinceTerrain);

                prehistory = layer.Prehistory;
                rulers = layer.Rulers;
                adventurers = layer.Adventurers;
                bookmarks = layer.Bookmarks;
                artifactCount = layer.ArtifactCount;
                struggleCount = layer.StruggleCount;
            });
        }
        else
        {
            Console.WriteLine("  history: SKIPPED (--no-history)");

            // Still written: the Ruins and Wilderness sets call its effects, and the title panel
            // and world window read its custom loc, whether or not there is a prehistory. Without
            // struggles it narrates ruin and the frontier only.
            Core.Stage.Time("chronicle (runtime)",
                () => ChronicleRuntimeWriter.WriteAll(modDir, cfg, null, frontier));

            // No chronicle, so no historical battlefields; the grand cities need only the map.
            Core.Stage.Time("points of interest",
                () => PoiWriter.WriteAll(modDir, gameDir, empires, development, wilderness, null, cfg.StartYear));
        }
        });

        // The mirror of the raster branch's own note: started early, it now usually finishes
        // first, and from then until here the history — a Detail — was the only thing running.
        long rasterDone = Volatile.Read(ref rasterDoneAt);
        if (rasterDone != 0)
            Core.Stage.Account("history and bookmarks (past the raster branch)",
                (long)System.Diagnostics.Stopwatch.GetElapsedTime(rasterDone).TotalMilliseconds);
        }
        finally
        {
            // In a finally because the raster branch is a live thread writing into the mod folder:
            // if the history half throws, letting the exception past this point would leave that
            // thread still running while the caller reports a failed run and, in the GUI, while the
            // user starts another one into the same directory. Joined even on the way out.
            //
            // Before the static files on purpose: StaticFileWriter skips any target written during
            // this run, which is a question about files both branches are still creating until
            // this line. And the log goes out in phase order rather than in whatever order the two
            // threads happened to reach it.
            //
            // The building strip first, and quietly: it is a third thread writing into the folder,
            // and on the normal path its result (or its fault) is collected below.
            try { buildingStrip?.Wait(); }
            catch { /* rethrown where its result is read */ }

            rasterBranch.JoinAndReplay();
            Console.Write(historyLog.ToString());
        }

        // The thumbnail, for the same reason as the branches above: thumbnail.png is a file this
        // run is still creating until here. Its log line goes out now, and behind it everything
        // held since it started — map_data's block, the raster branch, the history.
        thumbnail.Join();

        var sets = StaticFileWriter.SetsFor(cfg);
        if (buildingStrip is not null)
        {
            // abandon_county_effect in the set calls gen_strip_buildings_effect by name, and the
            // effect's body is the game's building list, so it is emitted beside the set every time
            // the set ships. See BuildingStripWriter for why it cannot be a static file. Written
            // back at the fork; this is only where its line has always been printed.
            Console.WriteLine(
                $"  buildings: strip effect covers {buildingStrip.GetAwaiter().GetResult()} keys");
        }
        Core.Stage.Time("static files", () => StaticFileWriter.WriteAll(modDir, sets, runStarted));

        // DEAD LAST, and both halves of that matter.
        //
        // It is last among the writers that read the world because it reports what every one of
        // them decided, and a number gathered before a phase that could still change it would be a
        // debug panel that lies.
        //
        // It is also after StaticFileWriter, which is newer and easier to undo by accident: the
        // panel's Events tab is built by SCANNING the mod's own events/ folder, and most of the
        // events live in BaseFilesToCopy and arrive on the line above. Moved back before it, the
        // scan finds only the generated handful and the tab quietly loses fifty buttons — no error,
        // no warning, just a shorter list than there should be. See Emit/GuiWindows/ShippedEvents.cs.
        Core.Stage.Time("debug panel", () => DebugPanel.Write(modDir, gameDir, DebugFacts(
            modDir, cfg, provinces, empires, counties, cultures, faiths, wilderness, worldCenters,
            retinues, landCount, riverCount, baronyCount, artifactCount, struggleCount,
            writeHistory, azgaar, runStarted)));

        // After the write rather than during it: cultures and faiths both gain their unsettled
        // entries above, and a capture taken where each was built would not have them.
        return new WrittenContent
        {
            Cultures = cultures,
            Ethnicities = ethnicities,
            Faiths = faiths,
            WaterNames = waterNames,
            Wilderness = wilderness,
            Development = development,
            Holdings = holdings,
            ModDir = modDir,
            GameDir = gameDir,
            EraHoldings = eraHoldings,
            ProvinceHistory = provinceRows,
            TradeGoods = tradeGoods,
            Waterside = waterside,
            WorldCenters = worldCenters,
            Realms = realms,
            Rulers = rulers,
            Adventurers = adventurers,
            Prehistory = prehistory,
            Governments = governments,
            Steppe = steppe,
            Frontier = frontier,
            Bookmarks = bookmarks,
            Calendar = calendar,
            World = world,
            Retinues = retinues,
            Flatmap = flatmap,
            BaronyCount = baronyCount,
            LandCount = landCount,
            RiverCount = riverCount,
        };
    }

    public static WrittenContent WriteAll(string modDir, string gameDir, MapConfig cfg,
        ProvinceMap provinces, int[] order, int baronyCount, int landCount, List<Title> empires,
        TerrainData terra, TerrainClassifier.Result classified, Rng rng,
        ushort[] shippedHeightmap, bool writeHistory = true)
    {
        int riverCount = landCount;
        for (int i = 0; i < provinces.Count; i++)
            if (!provinces.Seeds[i].IsLand && provinces.Seeds[i].IsMajorRiver) riverCount++;

        // Still takes the array: this overload is for callers that already hold one — the editor
        // harness re-emitting part of a world — and have no branch to wait on.
        return WriteAll(modDir, gameDir, cfg, provinces, order, baronyCount, landCount, riverCount,
            empires, terra, classified, rng, () => shippedHeightmap, writeHistory);
    }

    /// <summary>1 on every pixel of an impassable land province, per province pixel: where the
    /// terrain writer paints the Arctic as ice rather than tundra.</summary>
    private static byte[] ImpassableRaster(ProvinceMap provinces)
    {
        var raster = new byte[provinces.Label.Length];
        Parallel.For(0, raster.Length, i =>
        {
            int label = provinces.Label[i];
            if (label >= 0 && label < provinces.Count && provinces.Seeds[label].IsImpassable
                && provinces.Seeds[label].IsLand)
                raster[i] = 1;
        });
        return raster;
    }

    /// <summary>
    /// The valleys the green banks of dry country fill, from the same spread the desert walls are
    /// opened with. Read off the drainage, which knows the undrawn wadis, but only where
    /// <paramref name="streams"/> has water within two pixels: a few courses are never drawn, and
    /// the beds <see cref="DryBeds"/> took out stay bare.
    /// </summary>
    private static float[]? StreamGreen(byte[]? streams, MapGen.Drainage? drainage, MapGen.TerrainClass[] terrain,
        MapConfig cfg)
    {
        if (streams is null || drainage is null || !cfg.EnableMinorRivers) return null;
        int width = drainage.Width, height = drainage.Height;
        var wet = new bool[streams.Length];
        for (int i = 0; i < streams.Length; i++)
        {
            if (streams[i] > MapGen.RiverMap.PaletteWide) continue;
            for (int y = Math.Max(0, i / width - 2); y <= Math.Min(height - 1, i / width + 2); y++)
                for (int x = Math.Max(0, i % width - 2); x <= Math.Min(width - 1, i % width + 2); x++)
                    wet[y * width + x] = streams[y * width + x] != MapGen.RiverMap.PaletteWater;
        }
        double baronyWidth = Math.Sqrt(cfg.BaronyPixels);
        return MapGen.StreamValleys.Trace(drainage, (float)MapGen.StreamValleys.DrawnFlow(cfg),
            i => wet[i] && terrain[i] is (MapGen.TerrainClass.Drylands or MapGen.TerrainClass.Desert),
            baronyWidth / 4, baronyWidth, cfg.Seed).Spread();
    }

    /// <summary>
    /// Takes the streams inside desert walls out of <paramref name="streams"/>, so the texture writer
    /// gives them no green banks: the walls opened every valley worth entering
    /// (<see cref="MapGen.DesertWalls"/>), and what is left in them is a dry wadi.
    /// </summary>
    private static byte[] DryBeds(byte[] streams, ProvinceMap provinces)
    {
        for (int i = 0; i < streams.Length; i++)
        {
            if (streams[i] > MapGen.RiverMap.PaletteWide) continue;
            int label = provinces.Label[i];
            if (label >= 0 && label < provinces.Count
                && provinces.Seeds[label] is { IsImpassable: true, ImpassableCause: MapGen.ImpassableCause.Desert })
                streams[i] = MapGen.RiverMap.PaletteLand;
        }
        return streams;
    }

    /// <summary>
    /// Not private: every title's colour lives in this file, so recolouring one after the mod is
    /// written re-runs exactly this. See <see cref="WorldOverwrite"/>.
    /// </summary>
    /// <summary>The county the crowned hegemon rules from, or null when nobody wears the hegemony.</summary>
    internal static Title? HegemonSeat(List<Title> empires, RealmMap realms)
        => Titles.HegemonyOf(empires) is { } crown ? realms.HolderCounty.GetValueOrDefault(crown) : null;

    /// <param name="hegemonSeat">
    /// The county a hegemon crowned at the start rules from, when there is one. It becomes the
    /// hegemony's <c>capital</c> instead of the de jure default, because vanilla script reads
    /// <c>title:h_china.title_capital_county</c> as "where the Son of Heaven sits" — a Mandate claim
    /// moves the claimant's realm capital there — and the de jure default is whatever county the
    /// first empire happens to be seated in, nomad camp included.
    /// </param>
    /// <summary>Where a county sits on the map: the mean of its baronies' province seeds, in pixels.
    /// Null for a county with no land province.</summary>
    private static Func<Title, (double X, double Y)?> CountyPosition(ProvinceMap provinces, int[] order, int landCount)
    {
        var seedOf = new int[landCount + 1];
        for (int label = 0; label < order.Length; label++)
            if (order[label] is >= 1 and var id && id <= landCount) seedOf[id] = label;

        return county =>
        {
            double x = 0, y = 0;
            int n = 0;
            foreach (var barony in county.Children)
            {
                int id = barony.ProvinceId;
                if (id < 1 || id > landCount) continue;
                var seed = provinces.Seeds[seedOf[id]];
                x += seed.X;
                y += seed.Y;
                n++;
            }
            return n == 0 ? null : (x / n, y / n);
        };
    }

    internal static void WriteLandedTitles(string modDir, List<Title> empires, FaithMap faiths,
        WildernessMap wilderness, Title? hegemonSeat = null)
    {
        string dir = Path.Combine(modDir, "common", "landed_titles");
        Directory.CreateDirectory(dir);

        // Four spaces, not tabs. That is how this file has always been written and it is the one
        // place in the mod that differs, which is why JominiStyle exists as a parameter at all.
        var jb = new JominiBuilder(JominiStyle.Spaced);

        jb.Comment("Generated de jure hierarchy.");
        jb.Blank();

        // The hegemony first when there is one, then every empire it does not cover — the crown is a
        // region rather than the map, so writing it alone would drop the empires outside it. Nesting
        // is the whole declaration of the tier: `tier` is documented as not for use in database
        // definitions and appears nowhere in vanilla's own data.
        foreach (var root in Titles.Roots(empires)) Write(root);

        jb.Comment("Head of faith landless titles.");
        jb.Blank();

        foreach (var faith in faiths.Faiths)
        {
            if (faith.Head is null) continue;
            var (r, g, bl) = faith.Color;

            using (jb.Block(faith.Head.TitleKey))
            {
                // A vanilla head keeps vanilla's own declaration — its colour, its regnal names, its
                // succession fields — and only the capital is ours. See HeadOfFaith.InheritedFields.
                if (faith.Head.Inherited)
                {
                    jb.Field("capital", faith.Head.Seat.Key);
                    foreach (string field in faith.Head.InheritedFields) jb.Token(field);
                }
                else
                {
                    jb.Inline("color", F(r), F(g), F(bl));
                    // The county a landed head holds, so the title's capital is their own seat; but a
                    // faith with sees keeps the primate see's seat (Head.PrimateSeat, the held county
                    // when there is one, so the two agree), because the Synod's
                    // on_action releases any see whose capital differs from the head title's at the
                    // first succession (zz_gen_see_electors_on_actions.txt).
                    // The primate see's own seat, not Head.Seat: Sees.Build promotes a great see elsewhere
                    // to primate when the head's seat has none (peer audit, 2026-10-02).
                    var primate = faith.Sees.FirstOrDefault(s => s.Rank == SeeRank.Primate);
                    jb.Field("capital", (primate?.Seat ?? faith.Head.LandedSeat ?? faith.Head.Seat).Key);
                    // Not for a landed head (HeadSeats): their primary title is this one, and a landed
                    // theocrat whose primary title is landless is turned into a landless adventurer
                    // within the first year unless the government is landless_playable, which plain
                    // theocracy is not and a religion without sees will not give them ecclesiastical
                    // instead (seed 303, 2026-10-02). A plain titular duchy has no such pull.
                    if (!faith.Head.LandedOnSomeDate) jb.Field("landless", "yes");
                    // Vanilla's head-of-faith shape (d_coptic_papacy, k_papal_state). Without it the
                    // title carried a domicile and the engine computed no heir for it, so a Synod
                    // faith's theocratic_elective never formed an election and the College buttons
                    // (Faith.GetCollegeElectionTitle.HasElectionType) stayed hidden (qw 2026-09-30).
                    jb.Field("allow_domicile", "no");
                    jb.Field("no_automatic_claims", "yes");
                    jb.Field("always_follows_primary_heir", "yes");
                    jb.Field("destroy_if_invalid_heir", "yes");
                    if (!faith.Head.Temporal)
                        using (jb.Block("ai_primary_priority")) jb.Field("add", "1000");
                }
            }

            jb.Blank();
        }

        // Written whenever the system ships, not only when a county starts wild: an Azgaar export that
        // claims every county starts with none, and the Wilderness and Ruins sets still hand every
        // abandoned or fallen county to this title's holder first (abandon_county_effect). With no
        // wild county to point at, the capital is the first county of the de jure tree — a landless
        // titular title's capital is a pointer and nobody's seat, as with k_gen_ruins below.
        var wildCapital = wilderness.Unsettled.FirstOrDefault()
            ?? (wilderness.Ships ? Titles.Flatten(empires).FirstOrDefault(t => t.Tier == "c") : null);
        if (wildCapital is not null)
        {
            jb.Comment("The wilderness realm. Titular: it exists so unsettled land has a name.");
            jb.Blank();

            using (jb.Block(WildernessMap.TitleKey))
            {
                jb.Inline("color", "108", "104", "96");
                jb.Field("capital", wildCapital.Key);
                jb.Field("landless", "yes");
                jb.Field("definite_form", "yes");
                jb.Field("ruler_uses_title_name", "no");
            }

            jb.Blank();
        }

        // Written on the SYSTEM being on, not on any county being ruined at the start date. The
        // usual setting seeds none: the world begins whole and counties fall during play, and the
        // one thing script cannot do at runtime is mint a landed title — so it has to be here on
        // day one, holder and all, waiting.
        //
        // Its capital is whichever county comes to hand, ruined or wild. A landless titular title's
        // capital is a de jure pointer and nothing else; it is never anybody's seat, and vanilla
        // does exactly this with head-of-faith titles like k_orthodox.
        var ruinCapital = wilderness.Ruins.FirstOrDefault() ?? wildCapital;
        if (wilderness.RuinsEnabled && ruinCapital is not null)
        {
            jb.Comment("The ruins. A second titular realm so fallen ground is not labelled wilderness.");
            jb.Blank();

            using (jb.Block(WildernessMap.RuinsTitleKey))
            {
                // Darker and browner than the wilderness grey: on a realm-coloured map mode the two
                // read as the same kind of absence, which they are, without being the same realm.
                jb.Inline("color", "82", "72", "62");
                jb.Field("capital", ruinCapital.Key);
                jb.Field("landless", "yes");
                jb.Field("definite_form", "yes");
                jb.Field("ruler_uses_title_name", "no");
            }

            jb.Blank();
        }

        ParadoxText.WriteBom(Path.Combine(dir, "00_landed_titles.txt"), jb.ToString());
        return;

        static string F(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        // A renamed vanilla title drops its cultural names: they would show in place of the new one.
        void WriteInherited(Title title)
        {
            foreach (string field in title.InheritedFields)
                if (!title.Renamed || !field.StartsWith("cultural_names", StringComparison.Ordinal)) jb.Token(field);
        }

        // The depth argument is gone: the builder tracks it, so the de jure tree is walked without
        // the recursion also having to carry its own indentation.
        void Write(Title title)
        {
            using (jb.Block(title.Key))
            {
                jb.Inline("color", $"{title.Color.R}", $"{title.Color.G}", $"{title.Color.B}");

                if (title.Tier == "b")
                {
                    // `province` is the only barony key here. Wonders are placed by province history
                    // (see WriteProvinceHistory) — landed_titles has no special_building key.
                    jb.Field("province", title.ProvinceId);
                    WriteInherited(title);
                }
                else
                {
                    // A vanilla county says what it says about itself; vanilla's default is no.
                    if (title.Tier == "c" && !title.Inherited) jb.Field("definite_form", "no");

                    // Stated as vanilla states it on its own duchies and above, though the engine
                    // would take the first county anyway: the two agree because MapGen/Titles/Capitals
                    // put the capital first, and saying so keeps a hand edit of the order from
                    // silently moving the seat.
                    if (title.Tier == "h" && hegemonSeat is not null)
                        jb.Field("capital", hegemonSeat.Key);
                    else if (title.Tier is "d" or "k" or "e" or "h"
                        && MapGen.Capitals.CapitalCounty(title) is { } seat)
                        jb.Field("capital", seat.Key);

                    if (title.Tier == "h")
                    {
                        // Vanilla's own shape for a hegemony: it is "the <name>", and it is never
                        // renamed after whoever holds it. This title stands for the world rather
                        // than for a house.
                        jb.Field("definite_form", "yes");
                        jb.Field("can_be_named_after_dynasty", "no");
                        jb.Field("disable_regnal_numbers", "yes");

                        // Creation runs through the generated decision and nowhere else. Left open,
                        // the title-creation UI would sell the world for 2400 gold to anyone
                        // holding two empires — CREATE_TITLE_OR_TIER_HEGEMONY asks for no more than
                        // that. Closing it here costs the decision nothing, because
                        // create_title_and_vassal_change does not consult can_create.
                        jb.Inline("can_create", "always = no");
                        jb.Inline("can_create_on_partition", "always = no");
                    }

                    // A vanilla title's own declaration — cultural names, succession flags, its
                    // creation trigger — ahead of the children this map gives it. Empty for a
                    // generated title. See VanillaTitles.
                    WriteInherited(title);

                    // The capital first: for a county that is the whole declaration of its seat,
                    // since baronies carry no capital field. Write-time order only.
                    foreach (var child in title.SeatFirst()) Write(child);

                    // The nine seats of the celestial ministry, as vanilla declares them inside
                    // h_china (02_china.txt:8603): landless de jure children, granted by script to
                    // whoever the hegemon appoints. Inside this block because vanilla's own script
                    // tests `de_jure_liege = title:h_china` on them; after the empires because a
                    // Title child's position is load-bearing and these are not Title children.
                    // Fields match the no-hegemony shim in CompatibilityWriter, which owns the list.
                    if (title.Tier == "h"
                        && (hegemonSeat ?? MapGen.Capitals.CapitalCounty(title)) is { } ministrySeat)
                    {
                        int i = 0;
                        foreach (string minister in CompatibilityWriter.MinistryTitles)
                        {
                            var (r, g, bl) = MapDataWriter.ProvinceColor(1000 + i++);
                            using (jb.Block(minister))
                            {
                                jb.Inline("color", $"{r}", $"{g}", $"{bl}");
                                jb.Field("landless", "yes");
                                jb.Field("capital", ministrySeat.Key);
                                jb.Inline("can_create", "always = no");
                                jb.Inline("can_create_on_partition", "always = no");
                                jb.Field("no_automatic_claims", "yes");
                                jb.Inline("ai_primary_priority", "add = -1000");
                                jb.Field("allow_domicile", "no");
                                jb.Field("destroy_if_invalid_heir", "yes");
                                jb.Field("de_jure_drift_disabled", "yes");
                                jb.Field("can_use_nomadic_naming", "no");
                                jb.Field("can_be_named_after_dynasty", "no");
                                jb.Field("definite_form", "yes");
                                jb.Field("ruler_uses_title_name", "no");
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// The landless family titles, in a file of their own.
    ///
    /// Separate from 00_landed_titles.txt for a scheduling reason rather than a stylistic one: that
    /// file is written in the titles stage, and the houses these are named for do not exist until
    /// the history stage several steps later. A second file in the same directory is how vanilla
    /// carries its own additions (02_china.txt, 02_japan.txt) and the engine loads the directory
    /// whole, so the `capital` pointers into 00_landed_titles.txt resolve either way.
    ///
    /// Every field is vanilla's, from the sixty-one d_nf_ blocks at 00_landed_titles.txt:76374.
    /// The two that would be easy to leave off are the two that matter most: `landless` is what
    /// keeps the title off the map, and `noble_family` is the whole point — without it the engine
    /// sees a titular duchy and none of the administrative machinery looks at it.
    /// </summary>
    internal static void WriteNobleFamilyTitles(string modDir, MapGen.PrehistoryMap prehistory)
    {
        string dir = Path.Combine(modDir, "common", "landed_titles");
        Directory.CreateDirectory(dir);

        var jb = new JominiBuilder(JominiStyle.Spaced);

        jb.Comment("Generated noble families. One landless title per house head under a government");
        jb.Comment("that appoints from houses; see MapGen/Prehistory.RebuildNobleFamilies.");
        jb.Blank();

        foreach (var family in prehistory.NobleFamilies)
        {
            using (jb.Block(family.TitleKey))
            {
                // Vanilla's flat grey for every one of them. The colour of a landless title is only
                // ever seen in a list beside its name, and a family is not a place.
                jb.Inline("color", "100", "100", "100");

                // A de jure pointer and nothing else — the holder's own seat rather than the realm
                // capital vanilla uses, so a family reads as being FROM somewhere.
                jb.Field("capital", family.HolderCounty.Key);

                jb.Field("definite_form", "yes");
                jb.Field("landless", "yes");
                jb.Field("noble_family", "yes");

                // The family follows the heir who takes the land, rather than being partitioned off
                // to a second son as an inheritance in its own right.
                jb.Field("always_follows_primary_heir", "yes");
                jb.Field("no_automatic_claims", "yes");
                jb.Field("destroy_if_invalid_heir", "yes");

                // He is styled for his land, not for his family: a duke who also holds one of these
                // is still called duke.
                jb.Field("ruler_uses_title_name", "no");
                jb.Inline("ai_primary_priority", "add = -1000");
            }

            jb.Blank();
        }

        ParadoxText.WriteBom(Path.Combine(dir, "01_generated_noble_families.txt"), jb.ToString());
    }

    /// <summary>
    /// Everything the debug panel bakes into the mod: what this run decided, gathered in one place
    /// so the window can report it back from inside the game.
    ///
    /// Deliberately a plain projection of things already computed above — it counts, it does not
    /// decide. A number here that disagreed with what was written would be worse than no panel at
    /// all, because the panel's whole use is as the thing you trust when the game disagrees with
    /// the log.
    /// </summary>
    private static DebugPanel.Facts DebugFacts(string modDir, MapConfig cfg, ProvinceMap provinces,
        List<Title> empires, List<Title> counties, MapGen.CultureMap cultures,
        MapGen.FaithMap faiths, MapGen.WildernessMap wilderness, WorldCenterMap worldCenters,
        MapGen.RetinueMap? retinues, int landCount, int riverCount, int baronyCount,
        int artifactCount, int struggleCount, bool writeHistory, MapGen.AzgaarImport? azgaar,
        DateTime runStarted)
    {
        var all = Titles.Flatten(empires);

        // By tier prefix: a generated head is always a duchy, but a vanilla one kept by a world of
        // vanilla faiths can be a kingdom (k_papal_state, k_orthodox).
        var headKeys = faiths.Faiths
            .Where(f => f.Head is not null)
            .Select(f => f.Head!.TitleKey)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        int faithHeads = headKeys.Count(k => k.StartsWith("d_", StringComparison.Ordinal));
        int faithHeadKingdoms = headKeys.Count(k => k.StartsWith("k_", StringComparison.Ordinal));

        return new DebugPanel.Facts
        {
            // The folder, not the mod's display name: this method never sees GenerationOptions, and
            // the folder is what a person looking for the files on disk would actually type.
            ModName = Path.GetFileName(modDir.TrimEnd(Path.DirectorySeparatorChar,
                                                      Path.AltDirectorySeparatorChar)),
            // The informational version carries the whole commit SHA, which is forty characters of
            // a row that has two hundred and forty pixels. Seven is what every git UI shows and is
            // enough to find the commit.
            ToolVersion = ShortVersion(Core.RunLog.ToolVersion()),
            Generated = runStarted.ToString("yyyy-MM-dd HH:mm") + " UTC",
            Seed = cfg.Seed,
            StartYear = cfg.StartYear,

            Width = cfg.Width,
            Height = cfg.Height,
            LandProvinces = landCount,
            // The three ranges default.map is written from, read the same way MapDataWriter reads
            // them, so the panel and default.map cannot disagree about where the sea starts.
            Rivers = riverCount - landCount,
            WaterProvinces = provinces.Count - riverCount,
            Baronies = baronyCount,

            // The de jure hierarchy is not everything WriteLandedTitles emits, and the panel has to
            // count what SHIPPED or its two columns are measuring different things. Two additions,
            // both landless and both invisible to Titles.Flatten:
            //
            //   * one duchy-tier title per faith with a head of faith;
            //   * one kingdom-tier title, k_gen_wilderness, when there is any unsettled land;
            //   * a second, k_gen_ruins, whenever the ruins system ships — including on a world
            //     that starts with no ruined county at all, which is the default.
            //
            // Distinct rather than a plain count, because two faiths may name the same head and the
            // database keeps one title either way.
            Empires = all.Count(t => t.Tier == "e"),
            Kingdoms = all.Count(t => t.Tier == "k")
                     + faithHeadKingdoms
                     + (wilderness.Unsettled.Any() || wilderness.Ships ? 1 : 0)
                     + (wilderness.RuinsEnabled && (wilderness.Counties.Any() || wilderness.Ships) ? 1 : 0),
            Duchies = all.Count(t => t.Tier == "d") + faithHeads,
            LandlessDuchies = faithHeads,
            Counties = counties.Count,
            // Any county will do; see Facts.AnchorCounty.
            AnchorCounty = counties.Count > 0 ? counties[0].Key : "",

            Cultures = cultures.Cultures.Count,
            Heritages = cultures.Heritages.Count,
            Faiths = faiths.Faiths.Count,
            Religions = faiths.Religions.Count,

            Wonders = worldCenters.Centers.Count,
            WildernessCounties = wilderness.Count,
            Artifacts = artifactCount,
            Struggles = struggleCount,
            MenAtArms = retinues?.Regiments.Count ?? 0,

            Source = azgaar is null ? "procedural" : "Azgaar import",
            Races = cfg.EnableFantasyEthnicities
                ? cfg.RaceMode + (cfg.CustomRaceMix ? " (custom mix)" : "")
                : "human only",
            // The same condition the Fantasy file set ships on, further up in this file.
            FantasyRaces = cfg.EnableFantasyEthnicities
                && cfg.RaceMode != MapConfig.FantasyRaceMode.HumanOnly,
            Wilderness = cfg.EnableWilderness,
            Magic = cfg.EnableMagic,
            Retinues = retinues is not null,
            History = writeHistory,

            // The same condition WonderIndex.Write returns early on. Said twice rather than shared,
            // because what this asks is "was that file written" and what that asks is "is there
            // anything to put in it" — they agree today and are not the same question.
            HasWonderIndex = worldCenters.Centers.Count > 0,
        };
    }

    /// <summary>
    /// <c>1.2.3+abcdef0123…</c> cut down to <c>1.2.3+abcdef0</c>. Anything without a <c>+</c> is
    /// already short and passes through.
    /// </summary>
    private static string ShortVersion(string version)
    {
        int plus = version.IndexOf('+');
        if (plus < 0 || version.Length - plus <= 8) return version;

        return version[..(plus + 8)];
    }

    private static void ReportTerrain(TerrainClass[] terrain)
    {
        var counts = new long[Enum.GetValues<TerrainClass>().Length];
        foreach (var t in terrain) counts[(int)t]++;

        long land = 0;
        for (int c = 0; c < counts.Length; c++)
            if ((TerrainClass)c != TerrainClass.Sea) land += counts[c];
        if (land == 0) return;

        var parts = Enumerable.Range(0, counts.Length)
            .Where(c => (TerrainClass)c != TerrainClass.Sea && counts[c] > 0)
            .OrderByDescending(c => counts[c])
            .Select(c => $"{(TerrainClass)c} {100.0 * counts[c] / land:F1}%");

        Console.WriteLine($"  terrain classes (share of land): {string.Join(", ", parts)}");
    }

    /// <summary>
    /// The terrain each province is written as, from the pixels inside it.
    ///
    /// A plurality of those pixels for vegetation, which is the right answer there — a province
    /// that is mostly jungle is a jungle province — and the wrong one for the two relief tiers. A
    /// range is a linear feature, and the hill band ringing it is three times its size by
    /// construction: <see cref="TerrainClassifier"/> gives mountains the top 3.3% of land by
    /// elevation and hills the 9.4% below. So in any province a ridge crosses, the hills outnumber
    /// the peaks and take the vote, and the taller the ground the more reliably they do it.
    ///
    /// Measured before this, on a 5,400-barony run: <c>mountains</c> won 0.00% of baronies and
    /// <c>hills</c> 5.48%, against vanilla's 12.15% and 19.20%. All 35 mountain provinces the vote
    /// produced were inside the impassable range — that is, the pass that takes provinces out of
    /// play had already claimed every one of them, so no county on the map sat on mountains at all.
    /// Even among the 128 steepest provinces there, the vote still returned hills for 64 and
    /// mountains for 24.
    ///
    /// The fix is not a bigger pixel budget. Those pixels are what the ground is *painted* from,
    /// and widening the band paints mountain rock over ground the heightmap renders flat — the
    /// regression recorded on <see cref="TerrainClassifier"/>'s MountainShareOfLand, which is why
    /// that constant is 3.3% and should stay there. The two consumers want different things:
    /// terrain in common/province_terrain is a claim about a province's *character*, which is what
    /// the movement and combat rules read and what a hand-authored map states, while the texture
    /// underneath stays free to show the valley floor that is really there. Vanilla is exactly this
    /// — an Alpine province is named for its range whatever share of it is pasture.
    ///
    /// So the pixels keep the relief and the province is promoted on rank instead: the baronies
    /// carrying the most mountain-band ground are named for the range they hold. Nothing repaints
    /// the raster to match, deliberately — that would reintroduce the rock-on-flat-ground
    /// regression, and is the one way this differs from <see cref="MapGen.Cultivation"/>, which
    /// does repaint because a farmland province genuinely has to look like fields.
    ///
    /// Ranked over baronies alone and then applied to every land province, so the impassable ones —
    /// which sit at the top of the relief distribution and are not counties — cannot eat a target
    /// share that is meant to describe playable ground.
    /// </summary>
    public static TerrainClass[] ProvinceTerrain(MapConfig cfg, ProvinceMap provinces,
        int[] order, TerrainClass[] terrain, float[] provinceElevation, int landCount,
        int baronyCount, bool report = false)
    {
        int width = cfg.ProvinceWidth, height = cfg.ProvinceHeight;
        int classes = Enum.GetValues<TerrainClass>().Length;

        var votes = new int[(provinces.Count + 1) * classes];
        var counted = new int[provinces.Count + 1];

        // Land pixels, counted separately from votable ones because beach is land that must dilute a
        // coastal province's relief share while still being kept out of the plurality below.
        var land = new int[provinces.Count + 1];
        var landMask = new byte[width * height];

        // The relief lines are drawn over barony ground only, never over all land. The impassable
        // provinces are the highest ground on the map by the very score that selected them, and
        // they are not counties — measured against a line that counts them, the top
        // MountainProvinceShare of *land* is a far smaller share of the ground baronies actually
        // hold, and the tier cannot fill however the rank is set. Against a line that does not,
        // the setting means what it says: a share of playable ground.
        var baronyMask = new byte[width * height];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                int id = order[provinces.Label[i]];
                if (id > landCount) continue;

                landMask[i] = 1;
                if (id <= baronyCount) baronyMask[i] = 1;
                land[id]++;

                var t = terrain[i];
                if (t is TerrainClass.Sea or TerrainClass.Beach) continue;
                votes[id * classes + (int)t]++;
                counted[id]++;
            }
        }

        int Pixels(int id, TerrainClass t) => votes[id * classes + (int)t];

        // Relief is read off the elevation, not off the painted class, and that is the whole point
        // of this pass rather than an implementation detail.
        //
        // The painted mountain class is the top 3.3% of land by height and has to stay there — it
        // is what the ground is *textured* from, and widening it paints rock over ground the
        // heightmap renders flat (the regression recorded on TerrainClassifier.MountainShareOfLand).
        // Measured, that band reaches almost nothing: on a 4,169-barony run only 0.9% of baronies
        // held a single mountain pixel and 6.5% a single hill pixel, because the impassable pass
        // takes the steepest provinces first and fuses them, and because Arctic relabels high
        // ground in polar latitudes before Hills ever sees it. A rank over that band can only
        // promote what survives it, which is why ranking the painted class moved 0.3% to mountains
        // and left the tier as broken as it found it.
        //
        // Elevation has none of those holes. Every land pixel has a height, whatever was painted on
        // top of it, so a polar range and a range the impassable pass declined both still read as
        // high ground here.
        //
        // The lines are drawn at the same shares as the tiers they feed, which makes the two
        // settings one idea rather than two: a province is mountains when it holds more than its
        // even share of the highest MountainProvinceShare of land. Uniform relief would give every
        // province exactly that share and the ranking would mean nothing — which is what
        // ReliefPromotionFloor is there to catch — but relief is never uniform, and the ranking is
        // the whole signal on any world with ranges in it.
        double mountainTarget = Math.Clamp(cfg.MountainProvinceShare, 0, 1);
        double hillTarget = Math.Clamp(cfg.HillProvinceShare, 0, 1);
        double reliefTarget = Math.Clamp(mountainTarget + hillTarget, 0, 1);

        float mountainLine = mountainTarget <= 0 ? float.MaxValue
            : TerrainClassifier.LandPercentile(provinceElevation, baronyMask, 1.0 - mountainTarget);
        float hillLine = reliefTarget <= 0 ? float.MaxValue
            : TerrainClassifier.LandPercentile(provinceElevation, baronyMask, 1.0 - reliefTarget);

        var above = new int[provinces.Count + 1];   // pixels over the mountain line
        var high = new int[provinces.Count + 1];    // pixels over the hill line, mountains included

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (landMask[i] == 0) continue;

                int id = order[provinces.Label[i]];
                float e = provinceElevation[i];
                if (e >= mountainLine) above[id]++;
                if (e >= hillLine) high[id]++;
            }
        }

        // Nested by construction — the mountain line is above the hill line — so a province can
        // never rank above the mountain cut and below the hill one, and the tiers stay ordered
        // however the two cuts happen to fall.
        double MountainBand(int id) => land[id] == 0 ? 0 : above[id] / (double)land[id];
        double HillBand(int id) => land[id] == 0 ? 0 : high[id] / (double)land[id];

        // Which kind of range, for a province promoted on height alone: it may hold no painted
        // mountain pixel at all, so the question is what the ground around it is, not what the peak
        // was painted as.
        bool Arid(int id) => counted[id] > 0 &&
            Pixels(id, TerrainClass.Desert) + Pixels(id, TerrainClass.Drylands)
            + Pixels(id, TerrainClass.DesertMountains) + Pixels(id, TerrainClass.Oasis)
            > counted[id] / 2;

        double floor = Math.Clamp(cfg.ReliefPromotionFloor, 0, 1);
        int baronies = Math.Clamp(baronyCount, 0, landCount);

        // The band share at the target rank, floored. Returns infinity — promoting nothing — when
        // the tier is switched off or there is nothing to rank, which leaves the plain vote below.
        double ReliefCut(Func<int, double> band, double target)
        {
            if (target <= 0 || baronies <= 0) return double.PositiveInfinity;

            var ranked = new List<double>(baronies);
            for (int id = 1; id <= baronies; id++)
                if (land[id] > 0) ranked.Add(band(id));
            if (ranked.Count == 0) return double.PositiveInfinity;

            ranked.Sort(static (a, b) => b.CompareTo(a));

            int want = (int)Math.Round(ranked.Count * Math.Clamp(target, 0, 1));
            if (want <= 0) return double.PositiveInfinity;

            return Math.Max(ranked[Math.Min(want, ranked.Count) - 1], floor);
        }

        double mountainCut = ReliefCut(MountainBand, mountainTarget);

        // Cut on the combined band at the combined share, so this names the provinces left once the
        // mountains above have taken theirs rather than competing with them for the same rank.
        double hillCut = ReliefCut(HillBand, reliefTarget);

        var result = new TerrainClass[provinces.Count + 1];
        for (int id = 1; id <= provinces.Count; id++)
        {
            if (id > landCount) { result[id] = TerrainClass.Sea; continue; }

            // The `> 0` is load-bearing, not belt and braces: a floor of 0 on a world whose ranked
            // cut is also 0 would otherwise promote every province, mountain pixels or not.
            double mountain = MountainBand(id);
            if (mountain > 0 && mountain >= mountainCut)
            {
                result[id] = Arid(id) ? TerrainClass.DesertMountains : TerrainClass.Mountains;
                continue;
            }

            double hill = HillBand(id);
            if (hill > 0 && hill >= hillCut) { result[id] = TerrainClass.Hills; continue; }

            int best = -1, bestCount = 0;
            for (int c = 0; c < classes; c++)
            {
                int n = votes[id * classes + c];
                if (n > bestCount) { bestCount = n; best = c; }
            }

            result[id] = best < 0 ? TerrainClass.Plains : (TerrainClass)best;
        }

        if (report)
        {
            ReportBand("mountain", MountainBand);
            ReportBand("hill", HillBand);
            ReportProvinceTerrain(result, baronies, mountainCut, hillCut);
        }

        return result;

        // How much relief the baronies actually hold, which is the only thing that decides whether
        // the ranks above can be met at all. Worth printing rather than inferring from the outcome:
        // a cut sitting on its floor means either the world is flat or something upstream took the
        // ground before the vote saw it, and the percentiles tell those two apart at a glance.
        void ReportBand(string name, Func<int, double> band)
        {
            var ranked = new List<double>(baronies);
            for (int id = 1; id <= baronies; id++)
                if (land[id] > 0) ranked.Add(band(id));
            if (ranked.Count == 0) return;

            ranked.Sort();
            string At(double q) => $"{ranked[Math.Clamp((int)(ranked.Count * q), 0, ranked.Count - 1)]:P1}";
            int any = ranked.Count(v => v > 0);

            Console.WriteLine($"    {name} band over baronies: p50 {At(0.50)}, p75 {At(0.75)}, " +
                              $"p90 {At(0.90)}, p99 {At(0.99)}, max {ranked[^1]:P1}; " +
                              $"{any} of {ranked.Count} hold any ({100.0 * any / ranked.Count:F1}%) — " +
                              "a tier cannot fill past that last figure");
        }
    }

    /// <summary>
    /// What the vote came out with, over baronies only — the impassable provinces sit at the top of
    /// the relief distribution and are not counties, so counting them would flatter exactly the two
    /// tiers worth watching. Vanilla's own shares are quoted beside it because these are calibrated
    /// against them and a drift is otherwise invisible without opening its files.
    /// </summary>
    private static void ReportProvinceTerrain(TerrainClass[] provinceTerrain, int baronyCount,
        double mountainCut, double hillCut)
    {
        if (baronyCount <= 0) return;

        static string Cut(double c) => double.IsPositiveInfinity(c) ? "off" : $"{c:P1}";
        Console.WriteLine($"  relief promotion: mountains from {Cut(mountainCut)} of a province " +
                          $"above the mountain line, hills from {Cut(hillCut)} above the hill line");

        var counts = new Dictionary<string, int>();
        for (int id = 1; id <= baronyCount && id < provinceTerrain.Length; id++)
        {
            string name = TerrainClassifier.Name(provinceTerrain[id]);
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }

        var parts = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key} {100.0 * kv.Value / baronyCount:F1}%");

        Console.WriteLine($"  province terrain (share of {baronyCount} baronies): {string.Join(", ", parts)}");
        Console.WriteLine("    vanilla for comparison: plains 19.6%, hills 19.2%, mountains 12.2%, " +
                          "drylands 9.5%, forest 8.0%, desert 6.8%, jungle 5.3%, taiga 5.2%, " +
                          "steppe 3.2%, wetlands 2.8%, desert_mountains 2.5%, farmlands 2.2%, " +
                          "floodplains 2.2%, oasis 0.5%");
    }

    private static void WriteProvinceTerrain(string modDir, TerrainClass[] terrain, int landCount)
    {
        string dir = Path.Combine(modDir, "common", "province_terrain");
        Directory.CreateDirectory(dir);

        // Compact style: province_terrain is written id=terrain with no spaces, as vanilla's is.
        var b = new JominiBuilder(JominiStyle.Compact);
        b.Field("default_land", "plains");
        b.Field("default_sea", "sea");
        b.Field("default_coastal_sea", "coastal_sea");

        for (int id = 1; id <= landCount; id++)
            b.Field($"{id}", TerrainClassifier.Name(terrain[id]));

        ParadoxText.WriteBom(Path.Combine(dir, "00_province_terrain.txt"), b.ToString());
    }

    private static void ReportDevelopment(Dictionary<Title, int> development)
    {
        if (development.Count == 0) return;
        var levels = development.Values.OrderBy(v => v).ToList();
        Console.WriteLine($"  development: min {levels[0]}, median {levels[levels.Count / 2]}, " +
                          $"p90 {levels[(int)(levels.Count * 0.9)]}, max {levels[^1]} " +
                          $"(vanilla 867 counties that set one: median 6, p90 12, ordinary top 20, peak 30)");
    }

    /// <summary>
    /// How much of a wonder already stands on the start date: 0 for an empty slot, up to
    /// <see cref="GeneratedWonder.Tiers"/> for one finished long ago.
    ///
    /// A monument is a claim about how long a place has been important and how much surplus it had
    /// to spend on something that is not a wall or a granary. Three things argue about that, and
    /// none of them is decisive on its own:
    ///
    /// The era. A world that starts a century into its own history has had time to finish things a
    /// world starting at its dawn has not. Read from <see cref="MapConfig.EraYear"/> rather than
    /// StartYear, because a fictional calendar can put the same era at any number.
    ///
    /// The wealth around it. Development is the generator's own measure of how much a place could
    /// afford, and every centre is already placed at the top of the world by
    /// <see cref="MapGen.Development.ForCounties"/>, so this asks whether the county is rich even
    /// by the standard of the other centres.
    ///
    /// And who holds it. A tribal or nomadic realm builds differently — not worse, but a permanent
    /// monument in stone is a settled people's answer, and a horde's capital having a finished
    /// palace on day one reads wrong in a way the other two do not.
    ///
    /// Deliberately a weighting rather than a table: every combination stays possible, so a rich
    /// late-era feudal centre is usually well along and occasionally has nothing but foundations,
    /// which is the more interesting world to be handed.
    /// </summary>
    private static int StartingWonderTier(
        GeneratedWonder wonder, Dictionary<Title, int> development, int ordinaryTopDevelopment,
        GovernmentMap governments, MapConfig cfg, Rng rng)
    {
        int score = 0;

        // Era. The anchor is 1000 because that is roughly where vanilla's own start dates put a
        // settled, building world; earlier is a younger age, later a more finished one.
        int era = cfg.EraYear;
        if (era >= 1200) score += 3;
        else if (era >= 1000) score += 2;
        else if (era >= 850) score += 1;

        // Wealth RELATIVE to the world, which is the only way this term says anything. Absolute
        // thresholds were tried first and were worthless: every centre is rich by construction, so
        // any fixed number scores all of them identically. What varies — and what a monument
        // actually reflects — is how far above its neighbours a place stands.
        //
        // Measured against the best ORDINARY county rather than the world median, because the
        // median moves with the era and the centre band moves with it, so the ratio to the median
        // drifts down as the world gets richer and the bands would have to be retuned per era. The
        // top of the ordinary curve moves in step with the centres instead, which keeps this
        // stable: a centre runs about 1.1x to 1.35x the best ordinary county at any era.
        double ratio = development.GetValueOrDefault(wonder.County)
                     / (double)Math.Max(1, ordinaryTopDevelopment);

        // Bands chosen from that measured spread rather than from what "rich" sounds like. With
        // Development.ForCounties placing centres between ordinaryTop + 2 and WorldCenterDevPeak,
        // the default five land at roughly 1.09, 1.14, 1.23, 1.27 and 1.36 — so these thirds split
        // the population instead of scoring it all the same. The question being asked is
        // "exceptional among world centres", which is the only one with an answer that varies.
        if (ratio >= 1.30) score += 3;
        else if (ratio >= 1.20) score += 2;
        else if (ratio >= 1.10) score += 1;

        switch (GovernmentMap.Family(governments.For(wonder.County)))
        {
            case GovernmentMap.Administrative: score += 2; break;
            case GovernmentMap.Feudal:
            case GovernmentMap.Republic:
            case GovernmentMap.Theocracy: score += 1; break;

            // Tribal and clan build, but not in this idiom. Nomads least of all.
            case GovernmentMap.Nomad: score -= 2; break;
            case GovernmentMap.Tribal: score -= 1; break;
        }

        // The roll. Score shifts the odds; it never picks the answer.
        //
        // Bands set so a middling centre — score around four — is usually a tier or two along and
        // occasionally bare ground: roughly 10% nothing, 50% tier one, 30% tier two, 10% finished.
        // A primitive one (early era, tribal, barely above its neighbours) scores zero and cannot
        // reach tier two at all; a rich late administrative capital scores eight and finishes half
        // the time.
        int roll = rng.Int(0, 9) + score;

        return roll switch
        {
            >= 13 => 3,
            >= 10 => 2,
            >= 5 => 1,
            _ => 0,
        };
    }

    /// <summary>
    /// One barony's line in the province history, minus its holding.
    ///
    /// Everything here was decided by a draw or by a generator that cannot be run again on its own
    /// — the wonder tier comes off the world centres and the era, the market off the Silk Road
    /// route — so it is captured rather than replayed, and a later re-emit writes back exactly what
    /// the first write did. The holding is the one thing an edit can move, and it lives in
    /// <see cref="WrittenContent.Holdings"/> so that there is a single place to move it.
    /// </summary>
    public sealed record ProvinceRow(
        int ProvinceId, string Culture, string Faith, string? SpecialSlot, string? SpecialBuilding,
        string? Rite = null, int Size = 1, DistrictRoll? Districts = null);

    /// <summary>
    /// What a barony's starting districts are drawn from, kept on the row instead of the districts
    /// themselves because the holding can still be edited after the write (see
    /// <see cref="WrittenContent.Holdings"/>) and a hall's districts follow the hall.
    /// </summary>
    /// <param name="Seat">Whether this is the county capital.</param>
    /// <param name="Goods">The county's potential trade goods.</param>
    /// <param name="Waterside">On the sea or a major river, where a port can stand.</param>
    public sealed record DistrictRoll(int Seed, bool Seat, IReadOnlyList<string>? Goods, bool Waterside = false);

    /// <summary>
    /// CK3 1.21's settlement size on the start date (<c>province_size</c>, 1 Hamlet to 10). History
    /// that omits it starts the holding at 1 (<c>DEFAULT_PROVINCE_SIZE</c>), and size then drifts
    /// toward a baseline at 0.2 a month, about a level in 40 years, so without this every generated
    /// town was a Hamlet for generations.
    ///
    /// Calibrated on vanilla's 1066 history (measured 2026-11-24): it sizes only ~10% of holdings,
    /// nearly all county capitals, and how often grows with the county's prosperity: ~10% of
    /// capitals below prosperity 9, ~50% at 12-14, ~75% from 15. A sized capital is mostly 3-5, more
    /// in the richest counties; other baronies are sized 2-4% of the time. Vanilla's prosperity
    /// scale is lower than the generator's, so the curve below is shifted (see its comment). Tribal, nomad and herder
    /// seats run about a level smaller (vanilla tribal 2.7 against castles' 3.8). Empty and
    /// unsettled baronies have no settlement to size.
    ///
    /// <paramref name="floor"/> is where the great seats start whatever the roll says: size moves
    /// about a level a century at best (a 100-year observed run, 2026-12-07, took the largest town
    /// from 598 to 637), so a world's great cities have to begin as ones, as vanilla's do (1066:
    /// 14 Major Cities, 11 Great Cities, 5 Metropolises and a World City). See
    /// <see cref="GreatSeatFloors"/>.
    /// </summary>
    internal static int StartingSettlementSize(string holding, bool seat, int prosperity, Rng rng, int floor = 1)
    {
        if (holding is "none" or "wilderness_holding" or "settlement_holding") return 1;

        int rolled = RolledSettlementSize(holding, seat, prosperity, rng);
        if (!seat || floor <= 1 || holding is "nomad_holding" or "herder_holding") return rolled;

        // A level of spread above the floor, and a hall of timber only goes so far: a tribe has no
        // urban housing, walls or market to feed a city with.
        int great = floor + rng.Int(0, 1);
        if (holding == "tribal_holding") great = Math.Min(great - 1, 4);
        return Math.Max(rolled, great);
    }

    /// <summary>
    /// The size each great seat starts at or above, by county: a kingdom's de jure capital a City
    /// (5), an empire's a Major City (6), a world centre a Great City (7) and the first of them a
    /// Metropolis (8). <see cref="StartingSettlementSize"/> adds up to a level on top.
    /// </summary>
    internal static Dictionary<Title, int> GreatSeatFloors(List<Title> empires, WorldCenterMap worldCenters)
    {
        var floors = new Dictionary<Title, int>();
        void Raise(Title? county, int floor)
        {
            if (county is { Tier: "c" } && floors.GetValueOrDefault(county) < floor) floors[county] = floor;
        }

        foreach (var title in Titles.Flatten(empires))
        {
            int floor = title.Tier switch { "k" => 5, "e" or "h" => 6, _ => 0 };
            if (floor == 0) continue;

            var seat = title.Capital;
            while (seat is not null && Title.TierRank(seat.Tier) > Title.TierRank("c")) seat = seat.Capital;
            Raise(seat, floor);
        }

        foreach (var centre in worldCenters.Centers)
            Raise(centre.County, worldCenters.RankOf(centre.County) == 0 ? 8 : 7);

        return floors;
    }

    private static int RolledSettlementSize(string holding, bool seat, int prosperity, Rng rng)
    {

        // Generated prosperity runs higher than vanilla's (counties to 30 and past, where vanilla's
        // rarely pass 16), so the curve sits further up the scale: 4% at 12 or below, half at 22,
        // 60% from 24. That sizes ~10% of a world's holdings, as vanilla does (measured on the
        // h121 verify world: 163 counties).
        double chance = seat ? Math.Clamp((prosperity - 12) / 20.0, 0.04, 0.6) : 0.03;
        if (!rng.Chance(chance)) return 1;

        // About 3 at prosperity 12, 4 at 20, 6 at 30: vanilla's sized capitals are mostly 3-5.
        int size = seat ? 1 + prosperity / 6 + rng.Int(-1, 1) : rng.Int(2, 4);
        if (holding is "tribal_holding" or "nomad_holding" or "herder_holding") size--;
        return Math.Clamp(size, 2, 8);
    }

    /// <summary>
    /// What a province is on an additional bookmark where that differs from the start date: its
    /// holding, and — for a county wild on one date and held on the other — its people and faith.
    /// A null culture or faith is the start date's.
    /// </summary>
    public sealed record ProvinceThen(string Holding, string? Culture = null, string? Faith = null);

    /// <summary>
    /// The provinces the additional bookmarks need changed, oldest date first, by province id and
    /// only where they differ from the start date's; and the date the start date's are restored on
    /// after an earlier one, which is the day its holders take their titles.
    /// </summary>
    public sealed record EraHoldings(List<(int Year, string Date, Dictionary<int, ProvinceThen> Provinces)> Dates,
        int MainYear, string RevertDate);

    /// <summary>
    /// Which seats an additional bookmark sits in under a different kind of holding than today: a
    /// county its ruler governs as a tribe needs a tribal hall, one he governs as a lord a castle.
    /// The seat only — a county's other holdings are ones any government may keep — and never a
    /// holding no government seats in, such as a wonder's or the wilderness's.
    ///
    /// Under an applied history the frontier moves, and a date's map carries its own wilderness
    /// (<see cref="RealmMap.Wilderness"/>). A county settled since then is wild on that date — the
    /// wilderness holding on its seat, nothing elsewhere, the unsettled people — and one fallen
    /// since is held: its ruler's seat holding, and the people and faith the generated world gave it.
    /// A county held on both dates that the history assimilated or converted in between keeps, on
    /// the earlier date, the people and faith it had then (<see cref="WildsLayer.Peoples"/>).
    /// </summary>
    private static EraHoldings? BuildEraHoldings(MapConfig cfg, List<Title> empires, WildernessMap wilderness,
        Dictionary<int, GovernmentMap>? eraGovernments, IReadOnlyDictionary<int, string> holdings,
        RealmMap? realms = null, CultureMap? generatedCultures = null, FaithMap? generatedFaiths = null,
        WildsLayer? layer = null)
    {
        if (eraGovernments is null) return null;

        string[] seatHoldings = ["castle_holding", "tribal_holding", "city_holding", "church_holding",
            "nomad_holding", "temple_citadel_holding"];
        var counties = Titles.Flatten(empires).Where(t => t.Tier == "c").ToList();

        var dates = new List<(int, string, Dictionary<int, ProvinceThen>)>();
        foreach (var (year, governments) in eraGovernments.OrderBy(kv => kv.Key))
        {
            var provinces = new Dictionary<int, ProvinceThen>();
            var wildThen = realms?.EraMaps?.GetValueOrDefault(year)?.Wilderness;
            int settledSince = 0, fallenSince = 0, changedSince = 0;

            foreach (var county in counties)
            {
                bool wildNow = wilderness.Contains(county);
                bool wasWild = wildThen?.Contains(county) ?? wildNow;
                if (county.Capital is not { ProvinceId: > 0 } seat) continue;

                if (!wildNow && !wasWild)
                {
                    string? seatThen = null;
                    if (holdings.TryGetValue(seat.ProvinceId, out var today) && seatHoldings.Contains(today))
                    {
                        string then = GovernmentMap.CapitalHolding(BookmarkEras.EraGovernment(governments.For(county)));
                        if (then != today) seatThen = then;
                    }

                    // Its people and faith then, where the history has since changed either.
                    if (layer?.Peoples?.Then(county, year, layer.Cultures.For(county), layer.Faiths.For(county)) is { } people)
                    {
                        changedSince++;
                        foreach (var barony in county.SeatFirst().Where(b => b.ProvinceId > 0))
                            provinces[barony.ProvinceId] = new ProvinceThen(
                                barony == seat && seatThen is not null ? seatThen : holdings.GetValueOrDefault(barony.ProvinceId, "none"),
                                people.Culture, people.Faith);
                    }
                    else if (seatThen is not null) provinces[seat.ProvinceId] = new ProvinceThen(seatThen);
                }
                else if (!wildNow && wasWild)
                {
                    settledSince++;
                    foreach (var barony in county.SeatFirst().Where(b => b.ProvinceId > 0))
                        provinces[barony.ProvinceId] = new ProvinceThen(barony == seat ? "wilderness_holding" : "none",
                            MapGen.Cultures.UnsettledKey, MapGen.Faiths.UnsettledFaithKey);
                }
                else if (wildNow && !wasWild && generatedCultures is not null && generatedFaiths is not null)
                {
                    fallenSince++;
                    string people = generatedCultures.For(county).Key, faith = generatedFaiths.For(county).Key;
                    foreach (var barony in county.SeatFirst().Where(b => b.ProvinceId > 0))
                        provinces[barony.ProvinceId] = new ProvinceThen(barony == seat
                                ? GovernmentMap.CapitalHolding(BookmarkEras.EraGovernment(governments.For(county)))
                                : "none",
                            people, faith);
                }
            }

            dates.Add((year, $"{year - 1}.1.1", provinces));
            var seats = provinces.Values.Where(p => p.Culture is null && p.Faith is null).ToList();
            Console.WriteLine($"  additional bookmark {year}: {seats.Count} seats held as "
                + string.Join(", ", seats.GroupBy(p => p.Holding).OrderByDescending(g => g.Count())
                    .Select(g => $"{g.Count()} {g.Key.Replace("_holding", "")}"))
                + (wildThen is null ? "" : $"; {settledSince} counties wild then and settled since, {fallenSince} held then and fallen since")
                + (changedSince == 0 ? "" : $"; {changedSince} of another culture or faith then"));
        }

        return new EraHoldings(dates, cfg.StartYear, $"{Math.Max(1, cfg.StartYear - 5)}.1.1");
    }

    /// <summary>
    /// Writes the province history from rows already decided.
    ///
    /// Split from <see cref="BuildProvinceHistory"/> so that changing a realm's government after
    /// the mod is written can re-emit this file without re-rolling anything: the holdings come off
    /// a single <see cref="Rng"/> walked across every barony in the world in one pass, and a county
    /// whose government had changed would desync the rest of that stream. One serialiser either
    /// way — the generator calls Build then this, an overwrite calls this alone.
    /// </summary>
    /// <summary>The special district that hosts a special building (CK3 1.21): its key plus
    /// <c>_district</c>, which is how vanilla names every one of them.</summary>
    public static string SpecialDistrictKey(string building) => building + "_district";

    /// <summary>
    /// The district level that stands <paramref name="building"/> on a slot whose first rung is
    /// <paramref name="slot"/>: level N is the Nth building of the primary chain, so a wonder's
    /// <c>x_03</c> on an <c>x_01</c> slot is level 3. Anything else — a market that is its own
    /// slot, a building off another chain — is the district as founded, level 1.
    /// </summary>
    public static int SpecialDistrictLevel(string slot, string building)
    {
        if (building == slot) return 1;
        int cut = slot.LastIndexOf('_');
        if (cut < 0 || slot[(cut + 1)..] != "01" || !building.StartsWith(slot[..(cut + 1)], StringComparison.Ordinal))
            return 1;
        return int.TryParse(building[(cut + 1)..], out int level) && level > 0 ? level : 1;
    }

    internal static void EmitProvinceHistory(string modDir, IReadOnlyList<ProvinceRow> rows,
        IReadOnlyDictionary<int, string> holdings, EraHoldings? eras = null)
    {
        string dir = Path.Combine(modDir, "history", "provinces");
        Directory.CreateDirectory(dir);

        // Four spaces again, matching landed_titles above.
        var b = new JominiBuilder(JominiStyle.Spaced);

        foreach (var row in rows)
        {
            using (b.Block(row.ProvinceId))
            {
                string holding = holdings.GetValueOrDefault(row.ProvinceId, "none");
                b.Field("culture", row.Culture);
                // `faith`, which CK3 1.20's province history documents (vanilla's own now names
                // the rite). The engine seats the county in the faith's main rite.
                b.Field("faith", row.Faith);
                // Both, as _provinces.info advises: the rite wins, and the faith is the fallback.
                if (row.Rite is { } rite) b.Field("rite", rite);
                b.Field("holding", holding);

                // CK3 1.21 hosts every special building in a special district, named after its
                // primary building (vanilla: hagios_demetrios -> hagios_demetrios_district), and
                // dropped special_building_slot/special_building from province history. The rows
                // keep building keys, which is what the editor and the wonder ladder speak; this
                // is the one place they turn into districts.
                // The settlement's own districts: its hall, villages or town quarters, and a county
                // capital's resource. Drawn here, from the holding as it now stands, so that a
                // holding edited after the write gets the districts of what it became.
                var districts = row.Districts is { } roll
                    ? MapGen.StartingDistricts.For(roll.Seed, row.ProvinceId, holding, roll.Seat, row.Size, roll.Goods, roll.Waterside)
                    : [];
                int size = row.Districts is { } capped
                    ? Math.Min(row.Size, MapGen.StartingDistricts.MaxSize(holding, capped.Seat))
                    : row.Size;

                if (row.SpecialSlot is { } slot)
                {
                    string district = SpecialDistrictKey(slot);
                    b.Field("special_district_slot", district);
                    if (row.SpecialBuilding is { } building)
                    {
                        // A dated districts block replaces the list before it (vanilla repeats the
                        // whole list on every date), so a settlement's special district goes in
                        // with the rest of them below.
                        if (districts.Count > 0)
                            districts.Add(new(district, SpecialDistrictLevel(slot, building)));
                        else
                            using (b.Block("districts"))
                            using (b.Block("district"))
                            {
                                b.Field("type", district);
                                b.Field("level", SpecialDistrictLevel(slot, building));
                            }
                    }
                }

                // Dated at 1.1.1, as vanilla only ever writes size and districts inside a dated
                // block, so they stand on every bookmark; after the undated fields and before any
                // later date, in date order. See StartingSettlementSize and StartingDistricts.
                if (size > 1 || districts.Count > 0)
                    using (b.Block("1.1.1"))
                    {
                        if (size > 1) b.Field("province_size", size);
                        if (districts.Count > 0)
                            using (b.Block("districts"))
                                foreach (var d in districts)
                                    using (b.Block("district"))
                                    {
                                        b.Field("type", d.Type);
                                        b.Field("level", d.Level);
                                        if (d.Buildings.Length > 0)
                                            using (b.Block("buildings"))
                                                foreach (string building in d.Buildings) b.Token(building);
                                    }
                    }

                // A seat an additional bookmark's ruler sits in under another government: that
                // government's holding from its date, and the start date's back when its holder
                // takes it — the way vanilla's tribal halls become castles between its bookmarks.
                if (eras is null) continue;

                // What the province is on the start date, and what the file last said it was.
                var today = (Holding: holding, Culture: row.Culture, Faith: row.Faith);
                var state = today;

                // Only what changed, culture and faith before the holding, as vanilla writes them.
                void Write(string date, (string Holding, string Culture, string Faith) then)
                {
                    if (then == state) return;
                    using (b.Block(date))
                    {
                        if (then.Culture != state.Culture) b.Field("culture", then.Culture);
                        if (then.Faith != state.Faith)
                        {
                            b.Field("faith", then.Faith);
                            // The start date's regional rite wins over any `faith` a later block sets,
                            // so a bookmark where the county keeps another faith names that faith's
                            // main rite (keyed like the faith), and the start date's rite comes back
                            // with the start date's faith.
                            if (row.Rite is { } regional) b.Field("rite", then.Faith == row.Faith ? regional : then.Faith);
                        }
                        if (then.Holding != state.Holding) b.Field("holding", then.Holding);
                    }
                    state = then;
                }

                void Apply(IEnumerable<(int Year, string Date, Dictionary<int, ProvinceThen> Provinces)> which)
                {
                    foreach (var (_, date, provinces) in which)
                        Write(date, provinces.TryGetValue(row.ProvinceId, out var then)
                            ? (then.Holding, then.Culture ?? today.Culture, then.Faith ?? today.Faith)
                            : today);
                }

                Apply(eras.Dates.Where(d => d.Year < eras.MainYear));
                Write(eras.RevertDate, today);
                Apply(eras.Dates.Where(d => d.Year > eras.MainYear));
            }
        }

        ParadoxText.WriteBom(Path.Combine(dir, "00_generated_provinces.txt"), b.ToString());
    }

    /// <returns>
    /// Every barony's line, in the order it is written, and the holding written for each of them by
    /// province id — see <see cref="WrittenContent.Holdings"/> for why the second is kept rather
    /// than replayed.
    /// </returns>
    /// <param name="counties">The counties to walk, in the order their holdings are rolled; the de
    /// jure tree's order when null. The generated world's holdings are rolled in the order the
    /// world was generated in, which drift moves the tree away from — see the city scatter.</param>
    private static (List<ProvinceRow> Rows, Dictionary<int, string> Holdings) BuildProvinceHistory(
        MapConfig cfg,
        List<Title> empires,
        TerrainClass[] provinceTerrain, Dictionary<Title, int> development, CultureMap cultures,
        FaithMap faiths, GovernmentMap governments, WildernessMap wilderness,
        WorldCenterMap worldCenters, SilkRoadMap silkRoad, int cfgSeed, AzgaarImport? azgaar,
        IReadOnlyList<Title>? counties = null, IReadOnlyDictionary<Title, List<string>>? tradeGoods = null,
        IReadOnlySet<int>? waterside = null)
    {
        var rng = new Rng(cfgSeed ^ 0x8A12);
        var counts = new Dictionary<string, int>();
        var importedHoldings = new Dictionary<string, int>();
        var holdings = new Dictionary<int, string>();
        var rows = new List<ProvinceRow>();

        // The richest county that is NOT a world centre, for the wonder roll below to measure its
        // centres against. The counties being judged are excluded on purpose: the yardstick has to
        // be the world they stand above, and every centre is placed above the ordinary curve by
        // construction, so leaving them in would measure them partly against themselves.
        //
        // The world median was the yardstick before and drifts with the era — see
        // StartingWonderTier — whereas this moves in step with the centres and keeps the bands
        // meaningful at any start date.
        int ordinaryTopDevelopment = development
            .Where(kv => !worldCenters.IsCenter(kv.Key))
            .Select(kv => kv.Value)
            .DefaultIfEmpty(1)
            .Max();

        var greatSeats = GreatSeatFloors(empires, worldCenters);

        var wondersByBarony = worldCenters.Centers
            .ToDictionary(wc => wc.CapitalBarony, wc => wc.Wonder);

        // Counties that keep a regional rite rather than their faith's main one (MapGen/Peoples/Sees.cs).
        // Sees and rites are built from the generated faith map, and an applied history's conversions
        // are overlaid later (ChangePeoples) on the same Faith objects, so a rite's county list can name a
        // county that has since converted. Province history lets the rite win over the faith, so writing
        // it there would quietly undo the conversion: only a rite of the county's current faith is kept.
        var riteOf = faiths.Faiths.SelectMany(f => f.Rites)
            .SelectMany(r => r.Counties.Select(c => (County: c, Rite: r)))
            .ToDictionary(p => p.County, p => p.Rite);

        foreach (var county in counties ?? [.. Titles.Flatten(empires).Where(t => t.Tier == "c")])
        {
            int level = development.GetValueOrDefault(county);
            string cultureKey = cultures.For(county).Key;
            string faith = faiths.For(county).Key;
            string? rite = riteOf.TryGetValue(county, out var regional) && regional.Faith.Key == faith
                ? regional.Key : null;
            string government = governments.For(county);
            bool wild = wilderness.Contains(county);

            // Seat first: index zero is the capital holding, and the seat is the capital. The
            // list itself is not reordered — see Title.Seat.
            var baronies = county.SeatFirst().ToList();

            // The town an export drew on each barony, where it drew one big enough to be a holding
            // in its own right. The seat is skipped: its holding is whatever its ruler's government
            // seats him in, so a burg there says nothing new and must not count toward whether the
            // export has already settled a second barony of this county.
            var settlements = new AzgaarBurg?[baronies.Count];
            bool settledByExport = false;

            // A horde's county is its camp and nothing else whatever was drawn on it, so a burg
            // there settles nothing — and counting one would make the log claim holdings the world
            // does not have.
            if (azgaar is not null && !wild && government != GovernmentMap.Nomad)
            {
                for (int i = 1; i < baronies.Count; i++)
                {
                    var burg = azgaar.For(baronies[i])?.Burgs
                        .FirstOrDefault(b => AzgaarSettlement.IsHolding(b, azgaar.MedianBurgPopulation));
                    if (burg is null) continue;

                    settlements[i] = burg;
                    settledByExport = true;

                    string kind = AzgaarSettlement.Describe(burg);
                    importedHoldings[kind] = importedHoldings.GetValueOrDefault(kind) + 1;
                }
            }

            for (int i = 0; i < baronies.Count; i++)
            {
                var barony = baronies[i];
                var terrain = barony.ProvinceId >= 0 && barony.ProvinceId < provinceTerrain.Length
                    ? provinceTerrain[barony.ProvinceId]
                    : TerrainClass.Plains;

                string holding = wild
                    ? (i == 0 ? "wilderness_holding" : "none")
                    : MapGen.Development.Holding(i, terrain, level, government, rng,
                                                 settlements[i], settledByExport);

                // A Silk Road bazaar displaced from the seat by a wonder lands on whatever barony
                // is next, which the roll above usually leaves empty. A market is a town, so it
                // gets one; the roll is still made, so nothing else on the map moves.
                if (holding == "none" && silkRoad.MarketAt(barony) is not null) holding = "city_holding";

                counts[holding] = counts.GetValueOrDefault(holding) + 1;
                holdings[barony.ProvinceId] = holding;

                string? slot = null, building = null;

                if (wondersByBarony.TryGetValue(barony, out var wonder))
                {
                    // How far up its own ladder this wonder already is on the start date.
                    int built = StartingWonderTier(
                        wonder, development, ordinaryTopDevelopment, governments, cfg,
                        Rng.For(cfgSeed, 0x5C0E, barony.ProvinceId));

                    // The slot is declared either way. Without it a world that rolled "not yet
                    // built" would have nowhere to build it, and the wonder would be a
                    // building nobody could ever construct.
                    slot = wonder.TierKey(1);

                    if (built > 0) building = wonder.TierKey(built);
                }
                else if (silkRoad.MarketAt(barony) is { } market)
                {
                    // A Silk Road bazaar: vanilla's market building, standing from the start,
                    // since the visit-a-market decision requires one to be there. Never on a
                    // wonder's barony — a province has one slot — which SilkRoad.Build
                    // guarantees by moving the market a barony over.
                    slot = market;
                    building = market;
                }

                rows.Add(new ProvinceRow(barony.ProvinceId, cultureKey, faith, slot, building, rite,
                    StartingSettlementSize(holding, i == 0, level, Rng.For(cfgSeed, 0x512E, barony.ProvinceId),
                        greatSeats.GetValueOrDefault(county, 1)),
                    new DistrictRoll(cfgSeed, i == 0, tradeGoods?.GetValueOrDefault(county),
                        waterside?.Contains(barony.ProvinceId) ?? false)));
            }
        }

        Console.WriteLine("  holdings: " + string.Join(", ",
            counts.OrderByDescending(k => k.Value).Select(k => $"{k.Value} {k.Key}")));

        if (importedHoldings.Count > 0)
            Console.WriteLine($"  azgaar: {importedHoldings.Values.Sum()} of those are burgs the " +
                              "export drew — " + string.Join(", ", importedHoldings
                                  .OrderByDescending(k => k.Value).Select(k => $"{k.Value} {k.Key}")));

        return (rows, holdings);
    }

    /// <summary>
    /// Every generated name the game displays, in one file.
    ///
    /// Not private, because renaming a title after the mod is written re-runs exactly this — see
    /// <see cref="WorldOverwrite"/>. It is written whole rather than patched, so re-emitting cannot
    /// leave an entry behind pointing at a name that no longer exists.
    ///
    /// The three id ranges are disjoint and the order they are written in does not matter:
    /// 1..<paramref name="baronyCount"/> are the baronies and take their name from the title,
    /// <paramref name="baronyCount"/>+1..<paramref name="landCount"/> are the impassable land that
    /// has no title at all, and everything above is water.
    /// </summary>
    internal static void WriteLocalisation(
            string modDir,
            List<Title> empires,
            Dictionary<int, string> waterNames,
            ProvinceMap provinces,
            int baronyCount,
            int landCount,
            int riverCount)
    {
        string dir = Path.Combine(modDir, "localization", "english");
        Directory.CreateDirectory(dir);

        var loc = new LocFile();

        // Every entry carries the :0 version marker. Paradox treats a missing one as version 0 in
        // most files and as a parse error in some, and the launcher's own validator flags it, so it
        // is written rather than relied upon.
        //
        // The PROV<id> keys are deliberately absent. They are the *vanilla* province name keys, and
        // vanilla declares all 8,000-odd of them; re-declaring one per generated province put a
        // duplicate in the dictionary for every id the base game also uses, and CK3 resolves those
        // by load order rather than by mod. prov_<id> is the key the map actually reads.
        // The hegemony stands above the empires, so flattening from them alone would leave the one
        // title that names the whole world showing its raw key in game.
        var named = Titles.Flatten(empires).ToList();
        if (Titles.HegemonyOf(empires) is { } crown) named.Add(crown);

        // The hegemony's key is vanilla's (Titles.HegemonyKey), and vanilla already localises it —
        // "China", with an adjective "Chinese" that a hundred datafunctions read. A mod's copy of a
        // vanilla key in an ordinary loc file is logged as "Duplicate localization key" on every
        // launch; localization/replace/ is the sanctioned place for one, so the hegemony's two keys
        // go there, in a file of their own. Every other generated title falls back on its name for
        // lack of an adjective; this one has to say so, or it stays "Chinese".
        var crownLoc = new LocFile();

        // The Silk Road's bazaar counties take vanilla county keys (SilkRoad.ReservedCountyKeys) but
        // keep their generated names — the same situation as the hegemony. In gen_titles they were
        // logged as duplicates (c_khiva "Tiki" against vanilla's "Khiva") and whichever loaded last
        // won; and vanilla's adjective (c_khiva_adj "Khivan") went on describing the renamed county.
        // Both keys go to localization/replace/, where the mod's text wins.
        var reservedLoc = new LocFile();

        foreach (var title in named)
        {
            string name = ParadoxText.Loc(title.Name);

            if (title.Tier == "h")
            {
                crownLoc.AddBuilt(title.Key, name);
                crownLoc.AddBuilt($"{title.Key}_adj", name);
                continue;
            }

            // A vanilla title renamed in the editor is the same case: vanilla's key, our name.
            if (title.Renamed || !title.Inherited && SilkRoad.ReservedCountyKeys.Contains(title.Key))
            {
                reservedLoc.AddBuilt(title.Key, name);
                reservedLoc.AddBuilt($"{title.Key}_adj", name);
                if (title.Tier == "b" && title.ProvinceId > 0)
                    loc.AddBuilt($"prov_{title.ProvinceId}", name);
                continue;
            }

            // A vanilla title's name and adjective are vanilla's own localisation, which this mod does
            // not replace; a copy here would log as a duplicate key on every launch.
            if (!title.Inherited) loc.AddBuilt(title.Key, name);

            if (title.Tier == "b" && title.ProvinceId > 0)
                loc.AddBuilt($"prov_{title.ProvinceId}", name);
        }

        // From baronyCount + 1, not from 1. Starting at 1 covered every barony as well, so each one
        // got a second, later entry reading "Wasteland" — the impassable provinces are the ones
        // above the last barony, and they are the only ones without a title to be named after.
        for (int id = baronyCount + 1; id <= landCount; id++)
            loc.AddBuilt($"prov_{id}", "Wasteland");

        for (int id = landCount + 1; id <= provinces.Count; id++)
        {
            string name = ParadoxText.Loc(
                waterNames.GetValueOrDefault(id, id <= riverCount ? $"River {id}" : $"Sea of {id}"));

            // One key or the other, never both: a province is a river or a sea, and writing both
            // left every river also declared as a sea of the same name.
            if (id <= riverCount) loc.AddBuilt($"river_{id}", name);
            else loc.AddBuilt($"sea_{id}", name);
        }

        loc.Write(Path.Combine(dir, "gen_titles_l_english.yml"));

        if (Titles.HegemonyOf(empires) is not null)
            crownLoc.Write(Path.Combine(modDir, "localization", "replace", "english", "gen_hegemony_l_english.yml"));

        string reservedPath = Path.Combine(modDir, "localization", "replace", "english", ReservedTitleLocFile);
        if (named.Any(t => t.Tier != "h" && (t.Renamed || !t.Inherited && SilkRoad.ReservedCountyKeys.Contains(t.Key))))
            reservedLoc.Write(reservedPath);
        // Left behind once the only renames in it were reverted, it would go on renaming.
        else if (File.Exists(reservedPath)) File.Delete(reservedPath);
    }

    /// <summary>Names and adjectives this mod gives to vanilla keys, in localization/replace/english:
    /// the Silk Road's bazaar counties, and vanilla titles renamed in the editor (which
    /// <see cref="Core.LoadedWorld"/> writes here too).</summary>
    internal const string ReservedTitleLocFile = "gen_reserved_titles_l_english.yml";

    /// <summary>
    /// Fills vanilla's two entrepôt regions (see <see cref="MapGen.Entrepots"/>): the counties
    /// into <paramref name="regionMembers"/>, their capital provinces returned as the province
    /// list for <see cref="CompatibilityWriter.WriteGeographicalRegions"/>.
    /// </summary>
    private static Dictionary<string, List<int>> PlaceEntrepots(Dictionary<string, List<Title>> regionMembers,
        List<Title> counties, Dictionary<Title, int> development, ProvinceMap provinces, int[] order,
        int baronyCount, MapGen.WildernessMap wilderness)
    {
        var hubs = MapGen.Entrepots.Pick(counties, development,
            MapGen.ProvinceSurvey.Take(provinces, order, baronyCount, null), wilderness, provinces.Width, provinces.Height);
        if (hubs.Count == 0) return [];

        regionMembers["entrepot_counties_region"] = hubs.Select(h => h.County).ToList();
        Console.WriteLine($"  entrepots: {hubs.Count} ({string.Join(", ", hubs.Select(h => $"{h.County.Key} dev {development.GetValueOrDefault(h.County)}"))})");
        return new() { ["entrepot_provinces_region"] = hubs.Select(h => h.Barony.ProvinceId).ToList() };
    }

    private static void BlankVanillaData(string modDir, string gameDir)
    {
        string[] targets =
        [
            Path.Combine("common", "landed_titles"),
            Path.Combine("common", "province_terrain"),
            Path.Combine("map_data", "geographical_regions"),
            Path.Combine("history", "provinces"),
            Path.Combine("history", "titles"),

            // 1.20's Church title history, in a folder of its own so the line above never reached
            // it: each target is blanked at its top level only, as replace_path only replaces the
            // top level. What it did to a generated map is at its entry in ModWriter.ReplacePaths.
            Path.Combine("history", "titles", "ce3"),

            Path.Combine("history", "characters"),
            Path.Combine("history", "struggles"),
            Path.Combine("history", "situations"),
            Path.Combine("history", "wars"),
            Path.Combine("common", "bookmarks", "bookmarks"),
            Path.Combine("common", "dynasty_houses"),
            Path.Combine("common", "dynasties"),
            Path.Combine("common", "bookmarks", "challenge_characters"),
            Path.Combine("common", "bookmark_portraits"),

            // Vanilla's 361 DNA records describe bookmark characters that `history/characters` and
            // `bookmark_portraits` above have already deleted, so they were dead weight even before
            // this. They have to go now rather than merely being ignorable, because a DNA record is
            // validated against the full gene list and the mod adds one: `gen_race_skin`, from
            // BaseFilesToCopy/Core/common/genes. Records written before that gene existed do not
            // mention it, and the engine complains once per record on load. Elder Kings solves the
            // same problem the same way, blanking every stock DNA file down to a comment.
            Path.Combine("common", "dna_data"),
            Path.Combine("common", "coat_of_arms", "dynamic_definitions"),
        ];

        int blanked = 0;
        foreach (string target in targets)
        {
            string source = Path.Combine(gameDir, target);
            if (!Directory.Exists(source)) continue;

            string destination = Path.Combine(modDir, target);
            Directory.CreateDirectory(destination);

            foreach (string file in Directory.GetFiles(source, "*.txt"))
            {
                ParadoxText.WriteBom(Path.Combine(destination, Path.GetFileName(file)), "\n");
                blanked++;
            }
        }

        Console.WriteLine($"  blanked {blanked} vanilla files bound to the old map");
    }

    /// <summary>Runs <paramref name="onExit"/> when the declaring scope is left, by return or by
    /// exception. For joining a background branch on the way out of a failed write.</summary>
    private sealed class Unwind(Action onExit) : IDisposable
    {
        public void Dispose() => onExit();
    }
}
