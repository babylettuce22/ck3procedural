using System.Globalization;
using System.Text;
using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.Io;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

/// <summary>
/// Writes gfx/map/map_object_data/generated — the foliage instances CK3 scatters across the map.
///
/// These are per-map data addressed in world coordinates, and replace_path="gfx/map/map_object_data"
/// drops vanilla's, so shipping nothing means a world with no trees at all anywhere. ck2rpg writes
/// all 18 files with <c>count=0</c>, which is exactly that; there was nothing to port, so this is
/// built from vanilla's format instead.
///
/// Format, measured from vanilla's own files:
/// <code>
/// object={
///     name="tree_palm_generator_1_0"
///     render_pass=Map
///     clamp_to_water_level=no
///     generated_content=yes
///     layer="tree_high_layer"
///     pdxmesh="tree_palm_01_a_mesh"
///     count=12739
///     transform="X Y Z  qx qy qz qw  sx sy sz
/// ...one line per instance...
/// "}
/// </code>
/// UTF-8 with BOM, tab-indented, and every instance is one line inside a single quoted string.
///
/// Coordinates are **provinces-space**, the same frame as the locators: measured across vanilla's
/// 138,645-instance leaf generator, x spans 81..8707 and z spans 106..4454 against
/// WORLD_EXTENTS_X 9215 and WORLD_EXTENTS_Z 4607. Y is always exactly 0 — the engine drops each
/// instance onto the terrain. Z runs bottom-up while image rows run top-down, hence the flip.
///
/// The rotation is always about the vertical axis, so the quaternion is (0, sin(t/2), 0, cos(t/2)),
/// and the scale is uniform — vanilla's mean is 0.80.
///
/// <b>On layers, and why steppe used to look bare.</b> The layer is not just a fade curve, it is a
/// graphics-settings gate. <c>grass_layer</c> is <c>fade_out=6 masks="high"</c>, so anything on it
/// is drawn only on High foliage and only when the camera is almost on the ground; the tree layers
/// are <c>fade_out=9 masks="low|medium|high"</c>. Vanilla puts its one steppe prop on
/// <c>grass_layer</c> and gets away with it because vanilla's steppe is a corner of the map. On a
/// generated world where steppe can be a third of the land, it means the biome renders as bare
/// terrain texture at every zoom anyone plays at.
///
/// The answer is not to move that bush up a layer, which was tried and looked far worse than bare
/// ground did — the mesh is a flat 26x28-unit ground patch and reads as debris strewn over the map
/// at any distance a player looks from. What steppe needs at that range is an upright silhouette,
/// so the scrub habitats hang off the lone-tree generators instead, sparse enough to stay steppe.
///
/// Generators are still grouped by file rather than owning one each, because several vanilla files
/// legitimately hold more than one <c>object={}</c> block.
///
/// <b>On climate.</b> Habitat used to be terrain alone, and terrain is too coarse a thing to
/// choose a species from: <c>Forest</c> is every wood on the map, so a boreal one was scattered
/// with the same oaks as a temperate one and pine was confined to the narrow <c>Taiga</c> strip the
/// classifier paints inside the subarctic. Each generator now also declares what kind of plant it
/// draws — see <see cref=Flora/> — and the Koppen class the terrain was derived from scales its
/// density per pixel. The species boundaries that result are gradients rather than lines, because
/// the two curves overlap through the continental belt instead of handing off at one value.
/// </summary>
public static class TreeWriter
{
    /// <param name="Footprint">Half the mesh footprint in province pixels, the radius
    /// <see cref="ScatterGround.IsFlatEnough"/> scans. 0 means no flatness test.</param>
    /// <param name="MaxRelief">Most relief, in world units (<c>WORLD_EXTENTS_Y</c> = 50), the
    /// ground across that footprint may have before the site is refused. The numbers in the
    /// table are where vanilla's own foliage stops: measured over each vanilla generator's
    /// instances against vanilla's heightmap, they are the 95th percentile of relief at the
    /// same footprint — ~1.1 for the common trees, 1.6 for cypress, 0.6 for steppe scrub, 0.7
    /// for reeds, 2.0 for the impassable pine over its five-pixel radius.</param>
    /// <param name="Outcrops">Placed by <see cref="RockOutcrops"/> instead of the per-pixel scatter,
    /// which takes only the habitat from this row; its meshes are indexed there.</param>
    /// <param name="Family">Which stands it grows in, where <see cref="Flora"/> does not settle it.
    /// Rows with a family are placed together by <see cref="TreeStands"/>, not by the scatter.</param>
    private sealed record Generator(
        string File,
        string Prefix,
        string Layer,
        string[] Meshes,
        (TerrainClass Terrain, double Density)[] Habitat,
        double MinScale,
        double MaxScale,
        Flora Plant = Flora.Insensitive,
        int Footprint = 0,
        float MaxRelief = 0f,
        bool Outcrops = false,
        TreeStands.Family Family = TreeStands.Family.None)
    {
        /// <summary>The stand family: the one given, or the only one its plant has.</summary>
        public TreeStands.Family Stand => Family != TreeStands.Family.None ? Family : Plant switch
        {
            Flora.Broadleaf => TreeStands.Family.Broadleaf,
            Flora.Conifer => TreeStands.Family.Conifer,
            _ => TreeStands.Family.None,
        };
    }

    /// <summary>
    /// Most relief a tree stands on, over a one-pixel radius. It was vanilla's 95th percentile, 1.1,
    /// which as a hard stop emptied every mountainside; vanilla still has half its usual density at
    /// a slope this allows. <see cref="TreeStands"/> thins a wood out well before it.
    /// </summary>
    private const float TreeRelief = 2.4f;

    /// <summary>
    /// What kind of plant a generator draws, which is the only thing needed to decide how the
    /// climate at a pixel scales its density.
    ///
    /// Terrain alone cannot make this call. <see cref="TerrainClass.Forest"/> is one class covering
    /// everything from a Norwegian valley to a Galician oak wood, and the terrain painter only
    /// splits off <see cref="TerrainClass.Taiga"/> inside the subarctic — so a boreal forest and a
    /// temperate one arrive here indistinguishable, and every one of them was getting the same
    /// broadleaf scatter. The Koppen class the terrain was derived from still knows the difference.
    /// </summary>
    private enum Flora
    {
        /// <summary>Ground cover that follows its terrain and ignores climate — reeds, scrub.</summary>
        Insensitive,
        /// <summary>Pines and firs: the further north and colder, the more of them.</summary>
        Conifer,
        /// <summary>Deciduous broadleaf: temperate, and all but absent from the boreal north.</summary>
        Broadleaf,
        /// <summary>Palms, jungle and cypress — frost-intolerant, and absent from cold coasts.</summary>
        Warm,
    }

    /// <summary>
    /// The density multiplier for one kind of plant in one climate.
    ///
    /// This is what puts pine in the north rather than everywhere: conifer and broadleaf are given
    /// overlapping curves rather than a hard boundary, so the treeline reads as a mixed belt across
    /// the humid continental band — pine dominant above it, oak dominant below — instead of a line
    /// that snaps from one mesh to the other along the terrain edge.
    ///
    /// Broadleaf keeps a token presence in the subarctic (birch and aspen do grow there) and
    /// conifer keeps one in the Mediterranean and the tropics (there are pines on both), because
    /// zero anywhere makes the transition visible as an edge.
    /// </summary>
    private static double ClimateFactor(Flora flora, KoppenClass climate) => flora switch
    {
        Flora.Conifer => climate switch
        {
            KoppenClass.Subarctic => 1.00,
            KoppenClass.Tundra or KoppenClass.IceCap => 1.00,
            KoppenClass.HumidContinental => 0.85,
            KoppenClass.ColdDesert or KoppenClass.ColdSteppe => 0.55,
            KoppenClass.Oceanic => 0.35,
            KoppenClass.Mediterranean => 0.15,
            KoppenClass.HumidSubtropical => 0.08,
            _ => 0.0,
        },

        Flora.Broadleaf => climate switch
        {
            KoppenClass.Oceanic or KoppenClass.HumidSubtropical => 1.00,
            KoppenClass.Mediterranean => 0.80,
            KoppenClass.HumidContinental => 0.55,
            KoppenClass.TropicalMonsoon or KoppenClass.TropicalSavanna => 0.70,
            KoppenClass.TropicalRainforest => 0.50,
            KoppenClass.HotSteppe => 0.50,
            KoppenClass.ColdSteppe => 0.30,
            KoppenClass.Subarctic => 0.08,
            _ => 0.0,
        },

        Flora.Warm => climate switch
        {
            KoppenClass.TropicalRainforest or KoppenClass.TropicalMonsoon
                or KoppenClass.TropicalSavanna => 1.00,
            KoppenClass.HotDesert or KoppenClass.HotSteppe => 1.00,
            KoppenClass.Mediterranean or KoppenClass.HumidSubtropical => 1.00,
            KoppenClass.Oceanic => 0.35,
            // Not ColdDesert: it is painted as open desert, and its winters kill a palm.
            KoppenClass.ColdSteppe => 0.25,
            _ => 0.0,
        },

        // Insensitive: ground cover follows its terrain and nothing else.
        _ => 1.0,
    };

    /// <summary>
    /// Every field here was read off vanilla's own generator files rather than chosen.
    ///
    /// <b>Meshes</b> — several generators are not one object but two or three, named
    /// <c>_0</c>, <c>_1</c>, <c>_2</c> within the same file, each drawing a different mesh variant
    /// of the same plant and holding roughly a third of the instances. That is where vanilla's
    /// silhouette variety comes from, so instances are split across the variants the same way.
    /// ck2rpg's table lists only the <c>_0</c> mesh of each, which would have lost it.
    ///
    /// <b>Scale</b> — measured per generator, and it matters: several are *fixed*, not random.
    /// tree_pine_01_b is always 0.40 and tree_cypress always 1.00, so scattering them over a
    /// generic 0.65-1.35 range would have drawn those meshes at two to three times their intended
    /// size. Ranges below are centred on vanilla's measured mean, tightened at the extremes where
    /// vanilla has a few degenerate near-zero instances.
    ///
    /// <b>Density</b> is instances per 1000 province pixels of that terrain class, tuned so that
    /// at <c>TreeDensity</c> 1.0 the map carries about what vanilla does per land pixel — vanilla's
    /// 549,099 generated instances over its land come to 23 per 1000 pixels. Per pixel, not per
    /// map: a province pixel is the same world unit on every map size, so the same density is the
    /// same canopy, and a smaller map simply has fewer trees because it has less land.
    /// </summary>
    private static readonly Generator[] Generators =
    [
        // Ground cover. Reeds mean 1.00 across three mesh variants.
        new("reeds_01_generator_1.txt", "reeds_01_generator_1", "grass_layer",
            ["reeds_06_grass_mesh", "reeds_07_grass_mesh", "reeds_01_tall_grass_mesh"],
            [(TerrainClass.Wetlands, 55), (TerrainClass.Floodplains, 36)], 0.55, 1.45,
            Footprint: 1, MaxRelief: 0.7f),

        // Steppe scrub, exactly as vanilla draws it: close-up ground cover on grass_layer, at
        // vanilla's own measured scale.
        new("steppe_bush_01_generator.txt", "steppe_bush_01_generator", "grass_layer",
            ["steppe_bush_01_mesh"],
            [(TerrainClass.Steppe, 18), (TerrainClass.Drylands, 9)], 0.25, 0.75,
            Footprint: 2, MaxRelief: 1.1f),

        // There used to be a second pass here that put the same bush on tree_high_layer, to give
        // steppe something visible at play zoom — see the class remarks on why grass_layer alone
        // leaves it bare. It has been removed, because the mesh cannot do that job: measured off
        // the geometry, steppe_bush_01 is 26 x 28 units in plan and 4.1 units tall across 96
        // vertices — a couple of crossed quads laid on the ground, four times wider than a pine is
        // and barely taller than the grass. It is a ground *patch*, authored to be looked down on
        // from a metre away, and vanilla accordingly only ever draws it on the close-up layer.
        //
        // On the tree layer, at map zoom, those crossed quads read edge-on as flat tan slabs lying
        // in the grass — the map looked strewn with fallen logs, most visibly across the cold
        // steppe of the north where the pass was densest. Shrinking it would only have made the
        // slabs smaller. The horizon silhouette comes from the upright scatter below instead.

        // Mediterranean / subtropical uplands. Vanilla fixes cypress scale at exactly 1.00. An accent
        // on drylands, not their main tree: vanilla's are nine tenths broadleaf and palm, and cypress
        // as the default dotted a third of the land with lone dark spikes.
        new("tree_cypress_01_generator_1.txt", "tree_cypress_01_generator_1", "tree_high_layer",
            ["tree_cypress_01_a_mesh", "tree_cypress_01_b_mesh", "tree_cypress_01_c_mesh"],
            [(TerrainClass.Drylands, 0.8), (TerrainClass.Hills, 2)], 1.0, 1.0, Flora.Warm, 1, TreeRelief,
            Family: TreeStands.Family.Cypress),

        // Jungle. Vanilla runs the c and d variants at 1,227 against 38,113 — c is the occasional
        // accent, not a co-equal variant — so the densities keep that ~1:31 ratio.
        new("tree_jungle_01_c_generator_1.txt", "tree_jungle_01_c_generator_1", "tree_high_layer",
            ["tree_jungle_01_c_mesh"],
            [(TerrainClass.Jungle, 1.4)], 0.70, 1.10, Flora.Warm, 1, TreeRelief, Family: TreeStands.Family.Jungle),
        new("tree_jungle_01_d_generator_1.txt", "tree_jungle_01_d_generator_1", "tree_high_layer",
            ["tree_jungle_01_d_mesh"],
            [(TerrainClass.Jungle, 42)], 0.50, 1.00, Flora.Warm, 1, TreeRelief, Family: TreeStands.Family.Jungle),

        // Scattered broadleaf on open ground. The steppe entry is what replaces the bush patch
        // that used to stand in for a horizon: a lone tree is a real upright silhouette, and
        // tree_leaf_01_single is the one broadleaf mesh vanilla authored to stand by itself.
        new("tree_leaf_01_single_generator_1.txt", "tree_leaf_01_single_generator_1",
            "tree_high_layer", ["tree_leaf_01_single_a_mesh"],
            [(TerrainClass.Plains, 2.4), (TerrainClass.Farmlands, 1.6), (TerrainClass.Steppe, 2.0),
             (TerrainClass.Drylands, 0.6)], 0.50, 0.90, Flora.Broadleaf, 1, TreeRelief),

        // Temperate broadleaf forest — vanilla's densest group by a wide margin, and the group that
        // used to cover the boreal north as well, because nothing here could tell the two apart.
        // The Broadleaf tag is what now keeps them out of the subarctic; their densities relative
        // to each other are vanilla's still, carrying the global increase.
        new("tree_leaf_2_high_generator_1.txt", "tree_leaf_2_high_generator_1", "tree_high_layer",
            ["tree_leaf_01_a_mesh", "tree_leaf_01_b_mesh"],
            [(TerrainClass.Forest, 12), (TerrainClass.Hills, 3), (TerrainClass.Mountains, 5)], 0.40, 0.80, Flora.Broadleaf, 1, TreeRelief),
        new("tree_leaf_high_generator_1.txt", "tree_leaf_high_generator_1", "tree_high_layer",
            ["tree_leaf_01_a_mesh"],
            [(TerrainClass.Forest, 36), (TerrainClass.Hills, 6), (TerrainClass.Mountains, 13),
             (TerrainClass.Plains, 2), (TerrainClass.Drylands, 2.4)], 0.60, 1.00, Flora.Broadleaf, 1, TreeRelief),
        new("tree_leaf_high_generator_2.txt", "tree_leaf_high_generator_2", "tree_high_layer",
            ["tree_leaf_01_b_mesh"],
            [(TerrainClass.Forest, 17), (TerrainClass.Farmlands, 2), (TerrainClass.Plains, 0.8),
             (TerrainClass.Drylands, 1)], 0.21, 0.60, Flora.Broadleaf, 1, TreeRelief),
        new("tree_leaf_high_generator_3.txt", "tree_leaf_high_generator_3", "tree_high_layer",
            ["tree_leaf_01_c_mesh"],
            [(TerrainClass.Forest, 22), (TerrainClass.Plains, 1.8), (TerrainClass.Mountains, 7),
             (TerrainClass.Drylands, 2)], 0.56, 1.04, Flora.Broadleaf, 1, TreeRelief),

        // Palms: tropical shore, a token scatter on open desert, and the oasis itself — which is
        // the one place they should actually stand thick, now that oases are a terrain class
        // rather than a figure of speech. Tagged Warm, which also stops palms standing on the
        // beach of an arctic fjord: Beach is one terrain class from the equator to the pole.
        new("tree_palm_generator_1.txt", "tree_palm_generator_1", "tree_high_layer",
            ["tree_palm_01_a_mesh"],
            [(TerrainClass.Beach, 4), (TerrainClass.Desert, 0.3), (TerrainClass.Drylands, 1),
             (TerrainClass.Oasis, 26)],
            0.50, 0.90, Flora.Warm, 1, TreeRelief, Family: TreeStands.Family.Palm),

        // Conifers, and the reason for the climate table above. These used to be effectively a
        // Taiga-only group, and Taiga is painted only inside the subarctic and only where the
        // forest patch noise clears 0.25 — so every boreal wood that came out as plain Forest was
        // scattered with oaks. They now carry Forest, Hills and Plains habitats as heavy as the
        // broadleaf ones, and the Conifer factor decides which of the two wins at each pixel: pine
        // north of the humid-continental belt, oak south of it, both through the middle.
        //
        // Vanilla fixes both pine_01_a (1.00) and pine_01_b (0.40); those are not free to retune.
        new("tree_pine_01_a_generator_1.txt", "tree_pine_01_a_generator_1", "tree_high_layer",
            ["tree_pine_single_01_a_mesh", "tree_pine_single_01_b_mesh", "tree_pine_single_01_c_mesh"],
            [(TerrainClass.Taiga, 14), (TerrainClass.Forest, 12), (TerrainClass.Hills, 2),
             (TerrainClass.Plains, 1.2), (TerrainClass.Steppe, 2.5), (TerrainClass.Mountains, 5)], 1.0, 1.0, Flora.Conifer, 1, TreeRelief),
        new("tree_pine_01_b_generator_1.txt", "tree_pine_01_b_generator_1", "tree_high_layer",
            ["tree_pine_01_b_mesh"],
            [(TerrainClass.Taiga, 46), (TerrainClass.Forest, 30), (TerrainClass.Hills, 4),
             (TerrainClass.Plains, 1.5), (TerrainClass.Mountains, 22)], 0.40, 0.40, Flora.Conifer, 1, TreeRelief),
        // The impassable mesh is not a tree. It is a piece of forest scenery — a standing pine
        // with a fallen log beside it, 23 x 21 units in plan, which is nine province pixels across
        // even at vanilla's fixed 0.40. Vanilla gets away with it because it packs them: measured
        // over its own file, 30,406 instances sit in 493 cells of 64 pixels, about 62 to a cell,
        // dense enough that the logs read as forest floor. Scattered thinly, each one is instead a
        // single log lying by itself in open country, which is exactly how it looked.
        //
        // So it is kept, at a third of the density it had on the two terrains it keeps, and only
        // where the ground under the whole footprint is level — a log half-buried in a hillside or
        // cantilevered off a ridge is the other half of why these read as debris. Measured against
        // a generated heightmap, two world units of relief over this footprint accepts about two
        // thirds of all land, so the two together leave roughly a fifth of what was there.
        //
        // Mountains are dropped outright rather than left to the flatness test: there is no ground
        // that level up there, so it would only ever be paying for the scan to reject them.
        new("tree_pine_impassable_01_a_generator_1.txt", "tree_pine_impassable_01_a_generator_1",
            "tree_high_layer", ["tree_pine_impassable_01_a_mesh"],
            [(TerrainClass.Taiga, 2.5), (TerrainClass.Forest, 1.5)],
            0.40, 0.40, Flora.Conifer, Footprint: 5, MaxRelief: 2.0f),

        // Rock. Vanilla ships eight rock meshes in gfx/models/mapitems/cliffs and places none of
        // them — cliffs_rock.txt defines every one with count=0 — so these are unused assets, not
        // something a player will recognise from the Vistula. Measured off the geometry (world
        // units, 1 = one province pixel): cliff_rock_01 is a 1.6 x 2.1 standing stone 3.0 tall,
        // 02 and 03 are low rounded boulders ~2–2.6 across. Every base sits 1.1 units *below* the
        // origin, a sunk skirt that hides the seam on a slope the way a trunk does.
        //
        // The other five — cliff_big_01/02, cliff_small_01, cliff_end_01/02 — were tried as buttes
        // at 2–3x and taken out again. They are cliff-edge pieces: a rock body open at the bottom
        // with a plains-textured cap on top, authored so the cap blends into vanilla's grass at the
        // lip of a drop. Stood on open drylands the olive cap reads as a slab lying on the ground,
        // and on any slope the uphill side buries to the cap and it looks tipped over. cliff_big_02
        // is a curved face with 3.6 of its 5.4 units below the origin, so it barely shows at all.
        //
        // The rock texture is the grey mountain_01_vertical, not sandstone, and it reads fine on
        // dry ground. Placed as outcrops rather than one by one, which is RockOutcrops's job: it
        // takes the habitat and its densities from here and picks the sites, sizes and shapes.
        // BaseFilesToCopy/Core/gfx/models/mapitems/cliffs overrides the three .asset files to swap the
        // shader: vanilla's "standard" has no depth bias in its map-object shadow pass, so the rocks
        // threw hard black shadows. "snap_to_terrain", which buildings use, has the bias.
        // Insensitive: rock follows terrain, not climate, and is not canopy. tree_high_layer
        // rather than vanilla's temp_layer so it is gated and faded exactly as the trees are.
        new("rock_boulder_generator.txt", "rock_boulder_generator", "tree_high_layer",
            ["cliff_rock_01_mesh", "cliff_rock_02_mesh", "cliff_rock_03_mesh"],
            [(TerrainClass.Drylands, 0.9), (TerrainClass.Desert, 0.45)],
            0.30, 1.90, Flora.Insensitive, Outcrops: true),

        // Sakura is region flavour with no generated equivalent, but the files still have to exist
        // so vanilla's copies — which are placed over Japan — are displaced rather than loaded.
        new("tree_sakura_01_generator.txt", "tree_sakura_01_generator", "tree_high_layer",
            ["tree_sakura_01_mesh"], [], 1.0, 1.0),
        new("tree_sakura_02_generator.txt", "tree_sakura_02_generator", "tree_high_layer",
            ["tree_sakura_02_mesh"], [], 1.0, 1.0),
        new("tree_sakura_03_generator.txt", "tree_sakura_03_generator", "tree_high_layer",
            ["tree_sakura_03_mesh"], [], 1.0, 1.0),
        new("tree_sakura_forest_generator.txt", "tree_sakura_forest_generator", "tree_high_layer",
            ["tree_sakura_01_mesh", "tree_sakura_02_mesh", "tree_sakura_03_mesh"], [], 1.0, 1.0),
    ];

    /// <summary>
    /// How far a tree stands back from a major river's carved channel, in province pixels (world
    /// units). The channel is a ~3u trench narrower than the vertex spacing of the terrain mesh
    /// CK3 draws at mid zoom, so there the drawn banks sag and the water spreads wider than
    /// heightmap.png says. Props snap to the full-resolution height, so a tree on the bank came
    /// out hanging over the dip or standing in the water. Vanilla's rivers are not trenched and
    /// never show it. Grass-layer scatter (reeds) is exempt: it belongs at the water.
    /// </summary>
    private const int RiverTreeSetback = 3;

    /// <param name="riverWater">
    /// 1 on major-river water at province resolution, or null — see <see cref="RiverTreeSetback"/>.
    /// </param>
    /// <param name="anchors">Where holdings stand, for the rock outcrops to keep off.</param>
    /// <param name="roadLines">The drawn roads, likewise.</param>
    public static void WriteAll(string modDir, MapConfig cfg, TerrainClass[] terrain,
        KoppenClass[] climate, float[] elevation, Rng rng, byte[]? riverWater,
        ProvinceAnchor.Anchors anchors, IReadOnlyList<List<(double X, double Y)>> roadLines)
    {
        string dir = Path.Combine(modDir, "gfx", "map", "map_object_data", "generated");
        Directory.CreateDirectory(dir);

        // The directory is ours outright — replace_path drops vanilla's copy — and the engine
        // loads every file in it, so a generator removed from the table has to have its file
        // removed too, or the last run's scatter stays on the map under the new one.
        foreach (var stale in Directory.EnumerateFiles(dir, "*.txt"))
        {
            string name = Path.GetFileName(stale);
            if (!Array.Exists(Generators, g => g.File == name)) File.Delete(stale);
        }

        int width = cfg.ProvinceWidth, height = cfg.ProvinceHeight;
        long total = 0, drowned = 0, steep = 0;

        // Distance to major-river water only, capped just past the setback.
        byte[]? riverDistance = null;
        if (riverWater is not null)
        {
            var notRiver = new byte[riverWater.Length];
            Parallel.For(0, notRiver.Length, i => notRiver[i] = riverWater[i] == 0 ? (byte)1 : (byte)0);
            riverDistance = TerrainClassifier.DistanceToWater(notRiver, width, height, RiverTreeSetback);
        }

        // A file holds one object block per generator that names it, in table order.
        var byFile = new Dictionary<string,
            List<(Generator Generator, List<(float X, float Z, float Angle, float Scale)>[] Buckets)>>();

        // The trees go in together, so that each knows where the others stand. Their own stream, as
        // the rocks have, so tuning them moves nothing placed afterwards.
        var standing = Array.FindAll(Generators, g => g.Stand != TreeStands.Family.None);
        var stands = cfg.TreeDensity > 0
            ? TreeStands.Place(cfg, Array.ConvertAll(standing, g => new TreeStands.Species(g.Stand, Chances(g, cfg),
                    Climates(g), g.Meshes.Length, g.MinScale, g.MaxScale, g.Footprint, g.MaxRelief)),
                terrain, climate, elevation, riverDistance, RiverTreeSetback, anchors, roadLines)
            : null;
        steep += stands?.Steep ?? 0;

        foreach (var generator in Generators)
        {
            // One bucket per mesh variant; each becomes its own object block, as vanilla does.
            var buckets = new List<(float X, float Z, float Angle, float Scale)>[generator.Meshes.Length];
            for (int i = 0; i < buckets.Length; i++) buckets[i] = [];

            int stand = Array.IndexOf(standing, generator);
            if (stand >= 0)
            {
                for (int b = 0; stands is not null && b < buckets.Length; b++)
                    foreach (var (x, y, angle, scale) in stands.Trees[stand][b])
                    {
                        var (wx, wz) = WorldSpace.FromImage(x, y, height);
                        buckets[b].Add(((float)wx, (float)wz, angle, scale));
                    }
            }
            else if (generator.Habitat.Length > 0 && cfg.TreeDensity > 0)
            {
                // Probability per pixel, indexed by terrain class for a cheap inner loop.
                var chance = Chances(generator, cfg);

                if (generator.Outcrops)
                {
                    // Its own stream: tuning the rocks must not move every animal after them.
                    var (rocks, outcrops) = RockOutcrops.Place(cfg, terrain, elevation, chance, riverDistance,
                        RiverTreeSetback, anchors, roadLines, Rng.For(cfg.Seed, 0x40CC, 0));
                    for (int b = 0; b < buckets.Length; b++)
                        foreach (var (x, y, angle, scale) in rocks[b])
                        {
                            var (wx, wz) = WorldSpace.FromImage(x, y, height);
                            buckets[b].Add(((float)wx, (float)wz, angle, scale));
                        }
                    Console.WriteLine($"  rocks: {buckets.Sum(b => b.Count):N0} in {outcrops:N0} outcrops and as lone boulders");
                }

                for (int y = 0; y < height && !generator.Outcrops; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int i = y * width + x;
                        double p = chance[(int)terrain[i]];
                        if (p <= 0) continue;
                        if (rng.NextDouble() >= p) continue;

                        // Jitter inside the pixel so instances do not sit on a lattice.
                        double jx = x + rng.NextDouble(), jy = y + rng.NextDouble();

                        // The terrain class is a property of the whole province pixel and a coastal
                        // one is called land on a half-or-better vote, so the jitter can land on a
                        // heightmap pixel that is genuinely under water. See ScatterGround.
                        if (!ScatterGround.IsDryLand(elevation, cfg, jx, jy)) { drowned++; continue; }

                        // Every mesh needs the ground level under its base, and a wide one under
                        // all of itself. Tested at the jittered position, where it will stand.
                        if (generator.Footprint > 0 && !ScatterGround.IsFlatEnough(
                                elevation, cfg, jx, jy, generator.Footprint, generator.MaxRelief))
                        {
                            steep++;
                            continue;
                        }

                        // Image rows run top-down; the map's Z axis runs bottom-up. The jitter
                        // stays in the frame ScatterGround tested it in — see WorldSpace.
                        var (wx, wz) = WorldSpace.FromImage(jx, jy, height);
                        float px = (float)wx, pz = (float)wz;

                        // Vanilla size, on every map. This used to be multiplied by MapScale, on the
                        // argument that the meshes are authored against vanilla's world size and an
                        // unscaled tree on a larger map is a shrub beside its own province. That is
                        // the wrong frame: WORLD_EXTENTS_Y is 50 and a province pixel is one world
                        // unit on every map (see CompatibilityWriter), so a smaller map is a smaller
                        // region at the same scale, not the same world shrunk — a tree is the same
                        // size on it, exactly as the holdings are, which LocatorWriter writes at
                        // scale 1 and HoldingScale keeps at vanilla size on principle. Shrinking
                        // trees to a fifth of vanilla's beside full-size castles was also what made
                        // them read as floating: every placement error is the same absolute size,
                        // and against a tiny mesh it is a large share of the tree. Density is where
                        // the map size belongs, and TreeDensity is per province pixel already.
                        float scale = (float)(generator.MinScale +
                            rng.NextDouble() * (generator.MaxScale - generator.MinScale));

                        buckets[rng.Int(0, buckets.Length - 1)]
                            .Add((px, pz, (float)(rng.NextDouble() * Math.Tau), scale));
                    }
                }
            }

            if (!byFile.TryGetValue(generator.File, out var blocks))
                byFile[generator.File] = blocks = [];
            blocks.Add((generator, buckets));

            foreach (var bucket in buckets) total += bucket.Count;
        }

        foreach (var (file, blocks) in byFile) Write(Path.Combine(dir, file), blocks);

        Console.WriteLine($"  trees: {total:N0} instances across {Generators.Length} generators " +
                          $"in {byFile.Count} files ({drowned:N0} rejected below the waterline, " +
                          $"{steep:N0} on ground too steep for their footprint)");
    }

    /// <summary>Instances per province pixel, by terrain class.</summary>
    private static double[] Chances(Generator generator, MapConfig cfg)
    {
        var chance = new double[Enum.GetValues<TerrainClass>().Length];
        foreach (var (t, density) in generator.Habitat) chance[(int)t] = density * cfg.TreeDensity / 1000.0;
        return chance;
    }

    /// <summary>What each climate leaves of them.</summary>
    private static double[] Climates(Generator generator)
        => Array.ConvertAll(Enum.GetValues<KoppenClass>(), k => ClimateFactor(generator.Plant, k));

    private static void Write(string path,
        List<(Generator Generator, List<(float X, float Z, float Angle, float Scale)>[] Buckets)> blocks)
    {
        int capacity = 256 * blocks.Count;
        foreach (var (_, buckets) in blocks)
            foreach (var bucket in buckets) capacity += bucket.Count * 96;

        var sb = new StringBuilder(capacity);

        foreach (var (generator, buckets) in blocks)
        for (int b = 0; b < buckets.Length; b++)
        {
            var instances = buckets[b];

            MapObjectBlock.AppendHeader(sb, $"{generator.Prefix}_{b}", "Map", clampToWater: false,
                generatedContent: true, generator.Layer, "pdxmesh", generator.Meshes[b], instances.Count);
            sb.Append("\ttransform=\"");
            MapObjectBlock.AppendTransforms(sb, instances);
            sb.Append("\"}\n");
        }

        ParadoxText.WriteBom(path, sb.ToString());
    }
}
