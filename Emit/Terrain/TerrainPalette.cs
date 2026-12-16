using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

/// <summary>
/// Turns a <see cref="TerrainClass"/> and the climate under it into the up-to-four weighted
/// materials CK3 blends per pixel.
///
/// Material values index <c>gfx/map/terrain/materials.settings</c> in file order — vanilla
/// annotates that list "reliant on material index, so don't change the order of these". The
/// indices below were read out of that file, not guessed. Ten <c>mountain_02*</c> entries in the
/// middle of it are commented out and so consume no index, which is why the numbers here run ten
/// behind a naive count of the <c>name =</c> lines.
///
/// The <c>gen_*</c> family (indices 55-104, masks in <c>masks_gen/</c>) is a ready-made
/// **climate x landform matrix**: seven climate families, each with a base, three or four lowland
/// variants, hills, mountain and mountain_transition. Both axes are used here — the climate picks
/// the family and the terrain class picks the row — because using only one of them is what made
/// the map look flat. Measured against vanilla's own detail_index, painting every non-arid
/// landform out of the Central family put <c>gen_central_base</c> on 44% of all pixels and left
/// 70 of 105 materials untouched, where vanilla's heaviest single material is 10.7% and it uses
/// 101. Deserts and the far north suffered worst: four materials each, repeating.
///
/// Every pixel gets a dominant material plus two or three siblings, and the interchangeable
/// lowland variants are *rotated by noise* rather than fixed — vanilla runs its northern lowlands
/// at 9.1/8.2/7.3%, a genuine three-way mix, and that rotation is what reads as ground rather than
/// as tiling.
/// </summary>
public static class TerrainPalette
{
    /// <summary>An unused layer: material 255, weight 0.</summary>
    public const byte Unused = 255;

    /// <summary>
    /// What a pixel is painted from, packed into one byte: the terrain class in the low five bits
    /// and the climate family in the high three.
    ///
    /// The two are packed together because the transition band has to be drawn around *either*
    /// changing. Once the climate picks the material family, two stretches of the same terrain
    /// class in different climates are as different on the ground as two terrain classes are — a
    /// plain running from mediterranean into central scrub swaps its whole palette — and a band
    /// that only knew about terrain classes would leave that edge as a hard seam.
    ///
    /// Five bits, not four: <see cref="TerrainClass"/> reached seventeen members when
    /// <see cref="TerrainClass.Oasis"/> was added, and a nibble tops out at sixteen. Seven climate
    /// families fit the remaining three bits with one to spare.
    /// </summary>
    public static byte Label(TerrainClass terrain, KoppenClass zone)
        => (byte)((int)terrain | ((int)ClimateOf(zone) << 5));

    public static TerrainClass TerrainOf(byte label) => (TerrainClass)(label & 0x1F);

    public static Climate ClimateFromLabel(byte label) => (Climate)(label >> 5);

    // --- Classic materials, used where a feature is sharper than a climate family, and as the
    // --- per-climate accents that keep a biome from being only its four gen_ textures.
    private const byte Beach = 6;
    private const byte BeachMediterranean = 7;
    private const byte BeachPebbles = 8;

    // The only two materials in the file that are about a *landform* rather than a climate, and
    // both were unreachable: the constant list used to run 8 -> 11 and nothing else named them, so
    // UsedMaterials never saw them and TerrainMaskWriter emitted both masks fully black. Vanilla
    // paints them on 1.4% and 2.0% of its map respectively. coastline_cliff_grey carries
    // tile_factor = 500, which is what makes it read as rock on a face steep enough to stretch the
    // UVs rather than as a smear.
    private const byte CoastlineCliffDesert = 9;
    private const byte CoastlineCliffGrey = 10;

    private const byte DesertFlat = 14;
    private const byte DesertRocky = 15;
    private const byte DesertWavy = 16;
    private const byte DesertWavyLarger = 17;
    private const byte Desert01 = 11;
    private const byte Desert02 = 12;
    private const byte DesertCracked = 13;
    private const byte Drylands01 = 18;
    private const byte DrylandsCracked = 19;
    private const byte DrylandsGrassy = 20;
    private const byte DrylandsLowlands = 85;     // gen_drylands_lowlands (tan)
    private const byte DrylandsLowlands02 = 86;   // olive
    private const byte DrylandsLowlands03 = 87;   // dark olive
    private const byte FarmPaddy = 21;
    private const byte Farmland = 22;
    private const byte Floodplains = 23;
    private const byte ForestJungle = 24;
    private const byte ForestLeaf = 25;
    private const byte ForestPine = 26;
    private const byte ForestFloor = 27;
    private const byte Hills01 = 28;
    private const byte HillsRocks = 29;
    private const byte HillsRocksMedi = 30;
    private const byte HillsRocksSmall = 31;
    private const byte IndiaFarmlands = 32;
    private const byte MediDryMud = 33;
    private const byte MediFarmlands = 34;
    private const byte MediGrass = 35;
    private const byte MediLumpyGrass = 36;
    private const byte MediNoisyGrass = 37;
    private const byte MudWet = 38;          // seafloor
    private const byte NorthernPlains = 39;
    private const byte Plains01 = 41;
    private const byte PlainsDry = 42;
    private const byte PlainsDryMud = 43;
    private const byte PlainsNoisy = 44;
    private const byte PlainsRough = 45;
    private const byte Snow = 46;
    private const byte SteppeBushes = 47;
    private const byte SteppeGrass = 48;
    private const byte SteppeRocks = 49;
    private const byte Wetlands = 50;
    private const byte WetlandsMud = 51;
    private const byte CentralMountain = 52;
    private const byte CentralLowlands02 = 53;
    private const byte CentralLowlands03 = 54;
    private const byte Oasis = 40;

    /// <summary>
    /// Which climate family a pixel's ground belongs to: the seven <c>gen_*</c> sets, and cold desert. This is the
    /// axis that used to be collapsed onto Central for everything that was not sand.
    /// </summary>
    public enum Climate : byte
    {
        Tropical, Central, Steppe, Desert, Drylands, Northern, Mediterranean,

        /// <summary>The desert set laid out as gravel plain rather than sand. The last value the
        /// three climate bits of a <see cref="Label"/> can hold.</summary>
        ColdDesert,
    }

    /// <summary>
    /// One climate family of the gen_* matrix. <see cref="Lowlands"/> holds the base plus every
    /// lowland variant; they are interchangeable by design and get rotated by noise.
    /// </summary>
    private readonly record struct Family(byte[] Lowlands, byte Hills, byte Mountain, byte Transition);

    // Index ranges read directly from materials.settings, ordered to match Climate.
    private static readonly Family[] Families =
    [
        new([55, 56, 57, 58], 59, 60, 61),        // Tropical
        new([62, 63, 64, 65], 66, 67, 68),        // Central
        new([69, 70, 71, 72], 73, 74, 75),        // Steppe
        new([76, 77, 78, 79, 80], 81, 82, 83),    // Desert
        new([84, 85, 86, 87], 88, 89, 90),        // Drylands
        new([91, 92, 93, 94], 95, 96, 97),        // Northern
        new([98, 99, 100, 101], 102, 103, 104),   // Mediterranean
        new([76, 77, 78, 79, 80], 81, 82, 83),    // ColdDesert: the desert's own textures
    ];

    /// <summary>
    /// The older hand-made ground textures that suit each climate. Mixed in under the gen_ set as a
    /// fourth layer: they are what vanilla still leans on for its plains, its dunes and its dry
    /// grass, and none of them were reachable while every landform resolved to one family.
    /// </summary>
    private static readonly byte[][] Accents =
    [
        [ForestJungle, ForestFloor, ForestLeaf],                        // Tropical
        [Plains01, PlainsNoisy, PlainsRough, ForestFloor,
         CentralLowlands02, CentralLowlands03],                         // Central
        [SteppeGrass, SteppeBushes, SteppeRocks],                       // Steppe
        [DesertWavy, DesertWavyLarger, DesertFlat, DesertRocky,
         Desert01, Desert02],                                           // Desert
        [Drylands01, DrylandsGrassy, DrylandsCracked, MediDryMud],      // Drylands
        [NorthernPlains, ForestPine, PlainsRough],                      // Northern
        [MediGrass, MediLumpyGrass, MediNoisyGrass, PlainsDry],         // Mediterranean
        [DesertRocky, Drylands01, DesertFlat, SteppeRocks],             // ColdDesert
    ];

    /// <summary>
    /// The climate family a Koppen zone paints in.
    ///
    /// Koppen is already a vegetation classification and the gen_ families are already vegetation
    /// textures, so this is close to a rename. The two judgement calls: hot semi-arid takes the
    /// drylands set rather than the steppe set (BSh is Sahel scrub, not Eurasian grass), and humid
    /// continental takes the northern set rather than the central one, because vanilla paints
    /// Poland and Russia out of gen_northern.
    /// </summary>
    public static Climate ClimateOf(KoppenClass zone) => zone switch
    {
        KoppenClass.TropicalRainforest or KoppenClass.TropicalMonsoon
            or KoppenClass.TropicalSavanna => Climate.Tropical,

        KoppenClass.HotDesert => Climate.Desert,
        KoppenClass.ColdDesert => Climate.ColdDesert,
        KoppenClass.HotSteppe => Climate.Drylands,
        KoppenClass.ColdSteppe => Climate.Steppe,

        KoppenClass.Mediterranean => Climate.Mediterranean,
        KoppenClass.HumidSubtropical or KoppenClass.Oceanic => Climate.Central,

        KoppenClass.HumidContinental or KoppenClass.Subarctic
            or KoppenClass.Tundra or KoppenClass.IceCap => Climate.Northern,

        _ => Climate.Central,
    };

    /// <summary>Four material slots and their blend weights, as CK3 stores them.</summary>
    public struct Blend
    {
        public byte M0, M1, M2, M3;
        public byte W0, W1, W2, W3;
    }

    /// <summary>
    /// Two *different* lowland variants from a family, chosen by noise.
    ///
    /// Guaranteed distinct: the second is an offset from the first rather than an independent draw,
    /// so a pixel never spends two of its four slots on the same texture and the pair still walks
    /// the whole set as the noise moves. Picking both independently collapses them together often
    /// enough to leave visible patches of single-texture ground.
    /// </summary>
    private static (byte First, byte Second, double ConfA, double ConfB)
        LowlandPair(in Family family, double nA, double nB)
    {
        var set = family.Lowlands;
        int count = set.Length;
        int a = (int)(Math.Clamp(nA, 0, 0.999999) * count);
        int b = (a + 1 + (int)(Math.Clamp(nB, 0, 0.999999) * (count - 1))) % count;
        return (set[a], set[b], BucketConfidence(nA, count), BucketConfidence(nB, count - 1));
    }

    /// <summary>
    /// A palette selector spread through its own distribution to roughly uniform 0..1 (a logistic
    /// stand-in for the normal CDF). Weights laid on the raw value barely move: the selectors are
    /// fBm and cluster around 0.5.
    /// </summary>
    private static double Spread(double n) => 1.0 / (1.0 + Math.Exp(-1.702 * (n - 0.5) / SelectorSpread));

    /// <summary><see cref="Spread"/> for the regional axes, which cluster tighter about 0.5.</summary>
    private static double ZoneSpread(double n) => 1.0 / (1.0 + Math.Exp(-1.702 * (n - 0.5) / ZoneSigma));

    /// <summary>Spread of a <see cref="ZoneField"/> axis about 0.5.</summary>
    private const double ZoneSigma = 0.12;

    /// <summary>How far the local selectors push a regional axis about, so a patch of steppe or
    /// drylands has a ragged edge instead of an airbrushed one.</summary>
    private const double ZoneFrayA = 0.55, ZoneFrayB = 0.3;

    /// <summary>Spread of the jittered nA/nB selectors about 0.5 (mosaic-noise measure, plus jitter).</summary>
    private const double SelectorSpread = 0.15;

    /// <summary>
    /// A family's lowland ground: three fixed materials and the share of the lowland weight each
    /// carries here. <see cref="FA"/> + <see cref="FB"/> + <see cref="FC"/> = 1.
    /// </summary>
    private readonly record struct Ground(byte A, byte B, byte C, double FA, double FB, double FC);

    /// <summary>
    /// The three lowlands each family paints with, heaviest in vanilla first (shares measured over
    /// ground each family leads, 2026-12-11). The fourth is left out in every family: in all but
    /// Mediterranean it is the base or a variant vanilla gives 1-6%, and a fourth lowland only
    /// pushes the case's own accents out of the four slots.
    /// </summary>
    private static readonly byte[][] GroundSets =
    [
        [57, 58, 56],     // Tropical: lowlands_02 56%, _03 20%, lowlands 18% (base 6%)
        [63, 64, 65],     // Central: 36 / 32 / 26 (base 6%)
        [71, 69, 70],     // Steppe: 40 / 22 / 20 (lowlands_03 18%)
        [76, 78, 79],     // Desert: base 48 / 30 / 11
        [85, 86, 87],     // Drylands: 35 / 35 / 29 (base 1%)
        [92, 94, 93],     // Northern: 36 / 32 / 31 (base 1%)
        [99, 101, 98],    // Mediterranean: 32 / 27 / 23 (lowlands_02 18%)
        [76, 85, 78],     // ColdDesert: vanilla's Gobi, base 22 / drylands tan 14 / 11
    ];

    /// <summary>Floor and swing of each of the three lowlands' raw weight, per family.</summary>
    private static readonly (double Floor, double Swing)[][] GroundWeights =
    [
        [(55, 90), (25, 80), (25, 80)],     // Tropical: one variant carries over half the ground
        [(35, 80), (35, 90), (30, 90)],     // Central
        [(70, 90), (30, 80), (25, 80)],     // Steppe
        [(90, 90), (40, 80), (10, 50)],     // Desert: the base leads
        [(50, 90), (30, 100), (20, 90)],    // Drylands: the Drylands case's own weights
        [(40, 85), (40, 85), (40, 85)],     // Northern: even, or the darkest (92, L* 29) leads
        [(45, 90), (35, 90), (25, 90)],     // Mediterranean
        [(80, 80), (40, 80), (30, 70)],     // ColdDesert
    ];

    /// <summary>
    /// The family's lowland ground as fixed materials with moving weights, the way the Drylands case
    /// paints it, in place of <see cref="LowlandPair"/>'s bucket pick.
    ///
    /// A bucket pick fades its material to nothing on both sides of every bucket edge, so each edge
    /// showed whatever sat underneath as a rim, and the patches followed the selector's contours as
    /// winding bands. Rendered against vanilla, its hand-painted masks have neither: the variants
    /// overlap and fade through each other. Here each lowland rides a selector at its own scale —
    /// the lead on nA (~100 px), the second on nB (~40 px), the third on the fine nC — so the mix
    /// changes in proportion everywhere and never swaps identity along a contour.
    /// </summary>
    private static Ground LowlandGround(Climate climate, double nA, double nB, double nC)
    {
        var set = GroundSets[(int)climate];
        var wt = GroundWeights[(int)climate];
        double a = wt[0].Floor + wt[0].Swing * Spread(nA);
        double b = wt[1].Floor + wt[1].Swing * Spread(nB);
        double c = wt[2].Floor + wt[2].Swing * Spread(nC);
        double sum = a + b + c;
        return new Ground(set[0], set[1], set[2], a / sum, b / sum, c / sum);
    }

    /// <summary>
    /// steppe_bushes as vanilla scatters it through open northern ground: about a quarter of the
    /// weight wherever no pine stands near, present on half those pixels, in specks a few units
    /// across, and essentially none under the trees (measured 2026-12-11). It is the lightest
    /// texture there (L* 49 against the northern lowlands' 29-39); without it our northern ground
    /// came out 5 L* darker than vanilla's and the step to the steppe next door was twice vanilla's.
    ///
    /// Thresholded on the speck selector so it lands as specks, not patches — the same layer on nC
    /// drew tan blobs tens of units wide — and swung by nB so some stretches read bushier than
    /// others, as vanilla's do.
    /// </summary>
    private static byte NorthernBushes(double speck, double nB)
        => (byte)(BushWeight * Ramp(speck, BushCut, BushBand) * (0.4 + 0.6 * Spread(nB)));

    private const double BushWeight = 140, BushCut = 0.5, BushBand = 0.08;

    /// <summary><paramref name="weight"/> times a share, as a Mix weight.</summary>
    private static byte Part(double weight, double share) => (byte)Math.Clamp(weight * share, 0, 255);

    /// <summary>
    /// The accent lists with every forest texture taken out, for Plains. Vanilla's plains are open
    /// ground — plains_* and lowland variants — with forest as separate islands, not mixed through.
    /// </summary>
    private static readonly byte[][] PlainsAccents =
    [
        [Plains01, PlainsRough, PlainsDry],                             // Tropical
        [Plains01, PlainsNoisy, PlainsRough,
         CentralLowlands02, CentralLowlands03],                         // Central
        [SteppeGrass, SteppeBushes, SteppeRocks],                       // Steppe
        [DesertWavy, DesertWavyLarger, DesertFlat, DesertRocky,
         Desert01, Desert02],                                           // Desert
        [Drylands01, DrylandsGrassy, DrylandsCracked, MediDryMud],      // Drylands
        [NorthernPlains, PlainsRough, Plains01],                        // Northern
        [MediGrass, MediLumpyGrass, MediNoisyGrass, PlainsDry],         // Mediterranean
        [DesertRocky, Drylands01, DesertFlat, SteppeRocks],             // ColdDesert
    ];

    private static byte PlainsAccent(Climate climate, double n)
    {
        var set = PlainsAccents[(int)climate];
        return set[(int)(Math.Clamp(n, 0, 0.999999) * set.Length)];
    }

    private static double PlainsAccentConfidence(Climate climate, double n)
        => BucketConfidence(n, PlainsAccents[(int)climate].Length);

    private static byte Accent(Climate climate, double n)
    {
        var set = Accents[(int)climate];
        return set[(int)(Math.Clamp(n, 0, 0.999999) * set.Length)];
    }

    private static double AccentConfidence(Climate climate, double n)
        => BucketConfidence(n, Accents[(int)climate].Length);

    private static double HillRockConfidence(Climate climate, double n) => climate switch
    {
        Climate.Mediterranean => CutConfidence(n, 0.55),
        Climate.Desert or Climate.ColdDesert or Climate.Drylands => CutConfidence(n, 0.5),
        _ => CutConfidence(n, 0.25, 0.75),
    };

    /// <summary>
    /// How sure a bucket pick is, 1 in the middle of a bucket falling to 0 at either edge.
    ///
    /// This exists because of how CK3's terrain shader combines neighbouring texels. It samples
    /// detail_index with a point sampler at the four corners of a 2x2, and accumulates each
    /// neighbour's mask into the centre's slots *only where the material index matches* — a
    /// neighbour carrying a material the centre does not have contributes nothing at all, and the
    /// centre's accumulated mask comes up short. Anything under 0.1 is then zeroed outright by a
    /// smoothstep, so the layer vanishes and the texel visibly pops away from its neighbours.
    ///
    /// Measured against a detail_index Clausewitz recompiled from our own masks, its accumulated
    /// mask totals 0.988 of a possible 1.0 with not one texel under 0.75; ours managed 0.903 with
    /// 11.8% of texels under 0.75. The difference is not that its material sets never change — it
    /// is that when they change, the departing material was carrying nothing. A bucket pick does
    /// the opposite: it swaps a material at full weight the instant the selector crosses an edge,
    /// so two adjacent pixels either side of that edge disagree about a layer that matters.
    ///
    /// Fading the weight to nothing across the edge restores the property. The freed weight is not
    /// lost: <see cref="Normalized"/> rescales what remains back to 255, so the pixel simply reads
    /// as more of the ground it is already standing on for the few pixels the selector spends near
    /// a boundary.
    /// </summary>
    private static double BucketConfidence(double n, int count)
    {
        if (count <= 1) return 1.0;

        double p = Math.Clamp(n, 0, 0.999999) * count;
        double f = p - (int)p;
        double edge = Math.Min(f, 1.0 - f) / BucketFadeBand;
        return Math.Clamp(edge, 0, 1);
    }

    /// <summary>
    /// A triangular bump: 1 at <paramref name="centre"/>, falling to 0 at <paramref name="halfWidth"/>
    /// either side. Used to carve regimes out of a selector without thresholding it — a regime that
    /// switches on at a threshold puts its whole palette in at once along a contour, which is the
    /// hard material swap the rest of this file exists to avoid.
    /// </summary>
    private static double Bump(double n, double centre, double halfWidth)
        => Math.Clamp(1.0 - Math.Abs(n - centre) / halfWidth, 0, 1);

    /// <summary>Smoothly 0 below <paramref name="cut"/> and 1 above, over a band either side.</summary>
    private static double Ramp(double n, double cut, double band)
    {
        double t = Math.Clamp((n - cut) / (2 * band) + 0.5, 0, 1);
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>The same, for a pick made on a bare threshold rather than an even set of buckets.</summary>
    private static double CutConfidence(double n, double cut)
        => Math.Clamp(Math.Abs(n - cut) / CutFadeBand, 0, 1);

    /// <summary>
    /// The weakest of several threshold confidences — for a pick chained across a run of cuts,
    /// where the selector only has to be near *one* of them for the choice to be uncertain.
    /// </summary>
    private static double CutConfidence(double n, params ReadOnlySpan<double> cuts)
    {
        double worst = 1.0;
        foreach (double cut in cuts) worst = Math.Min(worst, CutConfidence(n, cut));
        return worst;
    }

    /// <summary>
    /// Fade width for a bare threshold, on the selector's own 0-1 scale — unlike
    /// <see cref="BucketFadeBand"/>, which is a fraction of a bucket. The selectors move about 0.02
    /// per pixel, so 0.15 spreads the crossfade over roughly seven texels.
    /// </summary>
    private const double CutFadeBand = 0.15;

    /// <summary>
    /// How far either side of a bucket edge the fade runs, as a fraction of the bucket's own width.
    ///
    /// 0.5 makes it a triangle across the whole bucket: zero at both edges, full only at the centre.
    /// That is deliberate, and the previous 0.06 was the bug it replaces. A bucket is 1/count of the
    /// selector's range — a quarter of it for four lowland variants — so 6% of a bucket is 0.015 of
    /// the selector, and the selectors move about 0.02 per pixel. The fade therefore resolved in
    /// under a single texel: a hard edge with a fade painted on it, which is exactly how it looked.
    /// Simulated side by side against a Clausewitz recompile of the same map, ours drew the same
    /// materials in the same regions with stair-stepped boundaries where its were smooth curves.
    ///
    /// At 0.5 the pick never changes abruptly anywhere: its weight rises and falls continuously as
    /// the selector crosses, so the boundary between two variants is a gradient several texels wide
    /// rather than a step. The material is rarely at full strength, but <see cref="Normalized"/>
    /// rescales what remains, so the pixel simply leans harder on the layers it already has.
    /// </summary>
    private const double BucketFadeBand = 0.5;

    /// <summary>
    /// Build the blend for one pixel.
    /// </summary>
    /// <param name="terrain">What the ground is — which row of the matrix.</param>
    /// <param name="climate">What the weather is — which family.</param>
    /// <param name="relief">0 at sea level, 1 at the mountain line — drives hills/mountain mixing.</param>
    /// <param name="nA">Noise selecting which lowland variant dominates, 0..1.</param>
    /// <param name="nB">Noise selecting the second variant, 0..1.</param>
    /// <param name="nC">Noise selecting the accent and setting how strongly it shows through, 0..1.</param>
    /// <param name="rugged">
    /// How broken the ground actually is under this pixel, 0 flat to 1 as broken as this map gets,
    /// measured from the heightmap gradient rather than from elevation. Separate from
    /// <paramref name="relief"/> on purpose: relief is height, and a terrain class is picked on an
    /// elevation percentile, so height cannot tell a tableland from a ridge. Defaults to 0.5 —
    /// middling ground — so a caller that has no heightmap to measure gets the old behaviour
    /// roughly split rather than either extreme.
    /// </param>
    /// <param name="slope">
    /// The same measure over a wider stencil, for <see cref="SlopeStone"/> only. Measured across one
    /// texel, slope follows every rill, and stone painted from it drew a web of lines; the hill
    /// classes still want that fine detail, so they keep <paramref name="rugged"/>. Negative means
    /// the caller has none, and <paramref name="rugged"/> stands in.
    /// </param>
    /// <param name="peak">Snow ramp: local summer coldness in Auto, height percentile in Manual.</param>
    /// <param name="ridge">How much of a crest the pixel sits on, for <see cref="RidgeSnow"/>.</param>
    /// <param name="snowAmount">Permanent mountain snow strength; 0 removes it, 1 preserves the default.</param>
    /// <param name="snowStrength">Auto's moisture multiplier, or -1 for Manual's climate-family weighting.</param>
    /// <param name="speck">The finest selector, 0..1, a few units across — for materials scattered as specks.</param>
    public static Blend For(TerrainClass terrain, Climate climate, double relief,
        double nA, double nB, double nC,
        double canopyDensity = 0.5, double zoneA = 0.5, double zoneB = 0.5,
        double rugged = 0.5, double slope = -1, double peak = 0, double ridge = 0,
        double snowAmount = 1, double snowStrength = -1, double speck = 0.5, double ice = 1)
    {
        var blend = Biome(terrain, climate, relief, nA, nB, nC, canopyDensity, zoneA, zoneB, rugged, speck, ice);

        // Normalised before the merge, and only for that reason: every case above authors its
        // four layers as *relative* strengths, so their totals range from well under 255 to well
        // over it, and Merge splits by weight. Handed an un-normalised blend the same 0.16 landed
        // anywhere from 4% of a steppe pixel to 30% of a desert one — the share would have meant
        // something different in every biome. Contrast is untouched here (the default is 1.0, a
        // pure rescale), so the writer still applies it exactly once afterwards.
        if (slope < 0) slope = rugged;
        double stone = SlopeStoneShare(terrain, slope);
        if (stone > 0)
            blend = Merge(Normalized(blend),
                Normalized(SlopeStone(PaintedFamily(terrain, climate), slope, nA, nC)), stone);

        if (terrain is TerrainClass.Mountains or TerrainClass.DesertMountains)
        {
            var snowClimate = terrain is TerrainClass.DesertMountains ? Climate.Desert : climate;
            double snow = Math.Clamp(RidgeSnow(snowClimate, peak, ridge, slope, nC, snowStrength) * snowAmount, 0, 0.97);
            if (snow > 0.01) blend = Merge(Normalized(blend), Single(Snow), snow);
        }

        return blend;
    }

    /// <summary>
    /// The family a terrain case actually paints from. Most cases use the climate's, but several
    /// are their own family whatever the Koppen call says — steppe is steppe ground under a desert
    /// climate too. Slope stone has to come from the same family as the ground it sits in: taken
    /// from the climate, a Steppe slope under a Desert climate drew dark desert hill rock across
    /// green steppe, in a lattice along every rill (rendered 2026-09-29).
    /// </summary>
    /// <summary>The family a label's ground is actually painted from — see <see cref="PaintedFamily"/>.</summary>
    public static Climate PaintedFamilyOf(byte label) => TerrainOf(label) == TerrainClass.DesertMountains
        ? Climate.Desert
        : PaintedFamily(TerrainOf(label), ClimateFromLabel(label));

    /// <summary>
    /// The class to paint this ground as when it is shown in another climate's family. The
    /// fixed-family classes ignore the climate they are given, so they stand in as the open or
    /// wooded ground that does follow it.
    /// </summary>
    public static TerrainClass EcotoneGround(TerrainClass terrain) => terrain switch
    {
        TerrainClass.Steppe or TerrainClass.Drylands or TerrainClass.Desert => TerrainClass.Plains,
        TerrainClass.Jungle or TerrainClass.Taiga => TerrainClass.Forest,
        TerrainClass.DesertMountains => TerrainClass.Mountains,
        _ => terrain,
    };

    private static Climate PaintedFamily(TerrainClass terrain, Climate climate) => terrain switch
    {
        TerrainClass.Steppe => Climate.Steppe,
        TerrainClass.Taiga or TerrainClass.Arctic => Climate.Northern,
        TerrainClass.Jungle => Climate.Tropical,
        TerrainClass.Drylands => Climate.Drylands,
        TerrainClass.Desert => climate is Climate.ColdDesert ? Climate.ColdDesert : Climate.Desert,
        _ => climate,
    };

    /// <summary>
    /// What a steep lowland slope is made of: the climate family's hill ground and its shoulder into
    /// mountain rock, bare rock on the steepest faces, and — in the dry and open families only — the
    /// soil the slope sheds.
    ///
    /// This is the slope response the terrain classes cannot give. Hills and Mountains are picked on
    /// elevation, so every flank below the hill line keeps its lowland class however steep it is.
    /// Measured on a Forge world against vanilla (2026-09-29), the steepest 15% of land carried 21%
    /// stony texture where vanilla's carries 61%, and 58% of it had almost none — a rim of forest
    /// floor and canopy round every hill mass. Done here in the paint rather than in the classifier
    /// because the class is also the province's gameplay terrain.
    /// </summary>
    private static Blend SlopeStone(Climate climate, double rugged, double nA, double nC)
    {
        ref readonly var family = ref Families[(int)climate];
        return Mix(
            family.Hills, (byte)(90 + 40 * nA),
            family.Transition, (byte)(35 + 60 * rugged),
            HillRock(climate, nC), (byte)(40 * rugged * HillRockConfidence(climate, nC)),
            SlopeSoils[(int)climate], (byte)(10 + 40 * (1.0 - rugged))
        );
    }

    /// <summary>
    /// The ground a slope shows through whatever is growing on it, per climate family.
    ///
    /// Measured over a real emitted heightmap, steep ground is mostly *not* in the classes that
    /// respond to steepness: 16.7% of land comes out rugged above a half, and only 14.5% of that
    /// sits in Hills or Mountains. Lowland-classed ground is 16.7% steep against the hill class's
    /// 7.0% — more than twice as likely to be steep — because a terrain class is picked on an
    /// elevation percentile and elevation rank runs *against* gradient rank on this terrain
    /// (-0.40). The coastal cliff path covers almost none of it: confined to a shore band and
    /// firing only above the 98th percentile of that band's own gradient, it paints 1.6% of the
    /// map's steep ground, leaving 84% of it with no slope response at all.
    ///
    /// Soil rather than stone, and deliberately not the family's <c>mountain_transition</c>: that
    /// is the shoulder-into-rock texture, and reaching for it here would put back one level down
    /// exactly the rockfield-on-flat-ground problem <see cref="HillTexture"/> exists to remove. A
    /// steep forest slope is scoured earth and leaf litter, not scree.
    ///
    /// Arid slopes are the one place stone is the honest answer — <c>desert_rocky</c> is what a
    /// wadi wall is made of — so those two families keep it.
    ///
    /// The three forest families have none. Their soil was forestfloor, which is 0.7% of vanilla's
    /// land at every slope; rendered against vanilla, ours carpeted steep forest with it, so the
    /// slope showed litter where vanilla shows its hill ground and rock.
    /// </summary>
    private static readonly byte[] SlopeSoils =
    [
        Unused,           // Tropical
        Unused,           // Central
        PlainsDryMud,     // Steppe
        DesertRocky,      // Desert
        DrylandsCracked,  // Drylands
        Unused,           // Northern
        MediDryMud,       // Mediterranean
        DesertRocky,      // ColdDesert
    ];

    /// <summary>
    /// How much of the pixel a lowland biome gives up to <see cref="SlopeStone"/> on a slope.
    ///
    /// Aimed at vanilla's own curve, measured by slope percentile of land: stony texture is 17% of
    /// its moderate ground (p50-85), 61% of its steep (p85-97) and 73% of its steepest. rugged runs
    /// 0 at this map's p60 gradient to 1 at its p92, so the ramp starts just above ordinary
    /// rolling country and is near full on the steepest faces. What the pixel was keeps the rest —
    /// on steep forest that thins the canopy toward rock, as vanilla's does.
    ///
    /// Excluded: the classes that already answer to slope (hills, both mountains), the ones where
    /// slope is meaningless or already handled (sea, beach — the shore is the cliff path's), and
    /// oasis, which is a small hand-placed pocket rather than a landform.
    /// </summary>
    private static double SlopeStoneShare(TerrainClass terrain, double rugged) => terrain switch
    {
        TerrainClass.Sea or TerrainClass.Beach or TerrainClass.Oasis
            or TerrainClass.Hills or TerrainClass.Mountains or TerrainClass.DesertMountains => 0.0,
        _ => SlopeStoneMax * Ramp(rugged, 0.42, 0.42),
    };

    private const double SlopeStoneMax = 0.66;

    private static Blend Biome(TerrainClass terrain, Climate climate, double relief,
        double nA, double nB, double nC,
        double canopyDensity, double zoneA, double zoneB, double rugged, double speck, double ice = 1)
    {
        double hillTex = HillTexture(rugged);
        ref readonly var family = ref Families[(int)climate];

        switch (terrain)
        {
            case TerrainClass.Sea:
                {
                    double shallow = Math.Clamp(1.0 + relief * 3.0, 0, 1);
                    if (shallow <= 0.02) return Single(MudWet);

                    return Mix(
                        MudWet, (byte)(255 - shallow * 110),
                        Beach, (byte)(shallow * 90),
                        WetlandsMud, (byte)(shallow * 45 * nC),
                        Unused, 0
                    );
                }

            case TerrainClass.Beach:
                {
                    // Sand is not the same colour the world over, and vanilla has three shores.
                    byte sand = climate switch
                    {
                        Climate.Mediterranean or Climate.Drylands => BeachMediterranean,
                        Climate.Northern => BeachPebbles,
                        _ => Beach,
                    };
                    var g = LowlandGround(climate, nA, nB, nC);
                    double low = 60 + 20 * nA + 15 * nB;

                    // 110, down from 160: at 160 the sand buried the ground under it, and the
                    // shore read as a strip of bare dirt rather than as land meeting water.
                    return Mix(
                        sand, 110,
                        g.A, Part(low, g.FA),
                        g.B, Part(low, g.FB),
                        g.C, Part(low, g.FC),
                        Accent(climate, nC), (byte)((15 + nC * 20) * AccentConfidence(climate, nC))
                    );
                }

            case TerrainClass.Floodplains:
                {
                    var g = LowlandGround(climate, nA, nB, nC);
                    double low = 35 + (1.0 - nA) * 25;
                    return Mix(
                        Floodplains, (byte)(110 + nA * 40),
                        WetlandsMud, (byte)(50 + nB * 30),
                        g.A, Part(low, g.FA + g.FC),
                        g.B, Part(low, g.FB),
                        PlainsDryMud, (byte)(20 + nC * 20)
                    );
                }

            case TerrainClass.Wetlands:
                {
                    var g = LowlandGround(climate, nA, nB, nC);
                    double low = 35 + (1.0 - nA) * 20;
                    return Mix(
                        Wetlands, (byte)(120 + nA * 40),
                        WetlandsMud, (byte)(70 + nB * 30),
                        g.A, Part(low, g.FA + g.FC),
                        g.B, Part(low, g.FB),
                        ForestFloor, (byte)(15 + nC * 15)
                    );
                }

            case TerrainClass.Farmlands:
                {
                    // Fields are built, not grown, so they follow the people farming them.
                    byte fields = climate switch
                    {
                        Climate.Tropical => nC < 0.5 ? FarmPaddy : IndiaFarmlands,
                        Climate.Mediterranean or Climate.Drylands => MediFarmlands,
                        _ => Farmland,
                    };
                    var g = LowlandGround(climate, nA, nB, nC);
                    double low = 85 + 30 * (1.0 - nA);

                    // Parcels, not a carpet. Cultivation stamps a whole barony Farmlands, and led
                    // by fields at full weight every pixel of it was field — one solid block the
                    // size of a province, where vanilla scatters small parcels through grass
                    // (1,063 field patches, median 3 u², 16% of farmed country field-dominated;
                    // ours was 146 patches, the largest a whole barony at 23,927 u²). The medium
                    // selector lays out the parcels and the fine one breaks their edges. No floor:
                    // vanilla's fields are strong where they are (69% of the pixel) and absent
                    // between, so a faint field layer everywhere reads as carpet, not parcels.
                    // Leading with the fine selector instead was tried and merged the parcels into
                    // fewer, larger sheets (p90 1,458 u² against 115).
                    double parcel = Ramp(0.7 * Spread(nB) + 0.3 * Spread(nC), 0.58, 0.12);

                    return Mix(
                        fields, (byte)(190 * parcel),
                        g.A, Part(low, g.FA),
                        g.B, Part(low, g.FB),
                        g.C, Part(low, g.FC),
                        Accent(climate, nC), (byte)((20 + nC * 20) * AccentConfidence(climate, nC))
                    );
                }

            case TerrainClass.Oasis:
                {
                    // Scrub, not the oasis material. Vanilla's oasis texture is a flat teal (mean
                    // 54,84,79) that reads as standing water at any size; these four are the
                    // olive-to-green end of the arid set. The pocket is small and the band around
                    // it is the normal biome band, so the sand comes in from the edge rather than
                    // from these slots. Three of the four are fixed picks on purpose, so the patch
                    // has no bucket edges of its own.
                    var (scrub, _, confA, _) = LowlandPair(Families[(int)Climate.Drylands], nA, nB);

                    return Mix(
                        DrylandsGrassy, (byte)(90 + nA * 40),
                        MediGrass, (byte)(60 + nB * 30),
                        scrub, (byte)((50 + (1.0 - nA) * 30) * confA),
                        Floodplains, (byte)(25 + nC * 25)
                    );
                }

            case TerrainClass.Forest:
                {
                    // Needleleaf in the cold, broadleaf in the warm, and the litter under both.
                    bool mixedCanopy = climate is not (Climate.Northern or Climate.Tropical);
                    byte canopy = climate is Climate.Northern ? ForestPine
                                : climate is Climate.Tropical ? ForestJungle
                                : nC < 0.45 ? ForestPine : ForestLeaf;

                    // The heaviest threshold pick on the map, and the one the residual
                    // stair-stepping concentrated on: pine and leaf between them accounted for 17%
                    // of every place a neighbour lost 64 of 255 or more to an unmatched material.
                    // It carries too much weight to fade away, so both candidates are drawn and
                    // crossfaded — an even split at the threshold, one of them alone away from it.
                    byte canopyAlt = mixedCanopy ? (nC < 0.45 ? ForestLeaf : ForestPine) : canopy;
                    double canopyConf = mixedCanopy ? CutConfidence(nC, 0.45) : 1.0;

                    // Canopy density comes from the map-wide field rather than from nA, so the trees
                    // painted here thin out over the same ground the tree *instances* thin out over.
                    // Sharing one field is the whole point: two independent noises average back into
                    // an even carpet, which is what made forest read as uniform.
                    //
                    // The canopy leads and the family's lowland shows through where it thins.
                    // Forest floor led here once (70-145, above the canopy): measured against
                    // vanilla it was 23% of forested ground where vanilla's is 3%, and rendered as
                    // pale, speckled woodland where vanilla's forest is solid dark canopy. It is an
                    // accent now, strongest in the open patches.
                    double canopyWeight = 110 + 70 * canopyDensity;

                    // Two of the three lowlands: the case already hands Mix six candidates' worth.
                    var g = LowlandGround(climate, nA, nB, nC);
                    double low = 40 + nB * 30 + 40 * (1.0 - canopyDensity);

                    return Mix(
                        ForestFloor, (byte)Math.Clamp(10 + 25 * (1.0 - canopyDensity) * nC, 0, 255),
                        canopy, (byte)(canopyWeight * (0.5 + 0.5 * canopyConf)),
                        g.A, Part(low, g.FA + g.FC),
                        family.Hills, (byte)((20 + nC * 20) * hillTex),
                        canopyAlt, (byte)(canopyWeight * 0.5 * (1.0 - canopyConf)),
                        g.B, Part(low, g.FB)
                    );
                }

            case TerrainClass.Jungle:
                {
                    var g = LowlandGround(Climate.Tropical, nA, nB, nC);
                    double low = 105 + (1.0 - nA) * 30 + nB * 20;
                    return Mix(
                        ForestJungle, (byte)Math.Clamp(60 + 95 * canopyDensity + nA * 20, 0, 255),
                        g.A, Part(low, g.FA),
                        g.B, Part(low, g.FB),
                        g.C, Part(low, g.FC),
                        nC < 0.5 ? ForestFloor : Families[(int)Climate.Tropical].Hills,
                            (byte)((20 + nC * 20) * (nC < 0.5 ? 1.0 : hillTex))
                    );
                }

            case TerrainClass.Taiga:
                {
                    // Always the northern set regardless of the Koppen call — taiga *is* the
                    // northern family's own biome, and a warm-side subarctic pixel painted out of
                    // Central was one of the seams in the far north.
                    ref readonly var north = ref Families[(int)Climate.Northern];
                    var g = LowlandGround(Climate.Northern, nA, nB, nC);
                    double low = 95 + 35 * (1.0 - canopyDensity) + 15 * nB;
                    byte underTreeMaterial = nC < 0.45 ? ForestFloor : nC < 0.75 ? PlainsDry : PlainsDryMud;
                    byte underTree = (byte)Math.Clamp((30 + nC * 25)
                        * Math.Min(CutConfidence(nC, 0.45), CutConfidence(nC, 0.75)), 0, 255);
                    byte bushes = (byte)(NorthernBushes(speck, nB) * Ramp(1.0 - canopyDensity, 0.5, 0.2));

                    // Pine leads. Measured over every taiga province, forest_pine_01 is 38.8% of
                    // the painted weight — the heaviest single material in the biome — against
                    // 12.9 / 7.9 / 6.8% for the three northern lowlands, which led here instead.
                    // It also varies a long way: the dense provinces run pine at 53% and the open
                    // ones at 28%, so the canopy rides the coarse selector and the ground shows
                    // through where it thins.
                    //
                    // Snow is gone. It was drawn on the third of taiga pixels with nC < 0.35 at a
                    // weight of 25-55; vanilla paints snow on 0.08% of taiga, which is to say
                    // nowhere. What is under the trees instead is forestfloor (4.5%) and the dry
                    // plains pair (3.6% / 1.4%), none of which this case could previously reach.
                    return Mix(
                        ForestPine, (byte)Math.Clamp(11 + 50 * canopyDensity, 0, 255),
                        g.A, Part(low, g.FA),
                        g.B, Part(low, g.FB),
                        g.C, Part(low, g.FC),
                        // Where the canopy thins, taiga is open northern ground and takes its bush
                        // specks; under dense pine vanilla has none. They share the under-tree
                        // accent's slot, whichever is heavier here: a seventh candidate would have
                        // to fold a lowland away, and folding the third into the first made the
                        // darkest northern lowland half the ground.
                        bushes > underTree ? SteppeBushes : underTreeMaterial,
                            Math.Max(bushes, underTree),
                        north.Hills, (byte)Math.Clamp(18 * (1.0 - nA) * hillTex, 0, 255)
                    );
                }

            case TerrainClass.Arctic:
                {
                    ref readonly var north = ref Families[(int)Climate.Northern];
                    var g = LowlandGround(Climate.Northern, nA, nB, nC);
                    double low = 75 + nA * 25 + nB * 20;

                    // Heavy snow over northern ground, exposing what the wind scours bare: the ice
                    // sheet, painted in full only where the writer's ice weight says so — inside
                    // the walls and on true ice-cap ground (see TerrainTextureWriter.IceField).
                    var sheet = Mix(
                        Snow, (byte)(120 + (1.0 - nC) * 80),
                        g.A, Part(low, g.FA),
                        g.B, Part(low, g.FB),
                        g.C, Part(low, g.FC),
                        nC < 0.5 ? north.Hills : north.Mountain,
                            (byte)((20 + nC * 30) * CutConfidence(nC, 0.5) * (nC < 0.5 ? hillTex : 1.0))
                    );
                    if (ice >= 0.999) return sheet;

                    // Settled tundra. Vanilla's far north has no ice at all: it is dark northern
                    // ground, with the seasonal snow mask doing the whitening in winter. Measured
                    // 2026-09-30 on s4242, the Arctic class was 15.8% of land, 70% snow, and two
                    // thirds of it was in playable provinces, so players held counties on an ice
                    // sheet. The ground is the northern plains' (the three northern lowlands, the
                    // open plains accent and bush specks), led harder by the darkest lowland, with
                    // the family's hill texture where the ground breaks and lingering snow in
                    // ragged patches on about a fifth of it, so it still reads colder than the
                    // taiga. The patches ride the coarse selector with the dithered one only
                    // roughening their edge: led by nC they rendered as white confetti.
                    double lingering = Ramp(0.22 - nA + 0.12 * (nC - 0.5), 0.0, 0.10);
                    var tundra = Mix(
                        g.A, Part(low + 30, g.FA),
                        g.B, Part(low + 30, g.FB),
                        g.C, Part(low + 30, g.FC),
                        PlainsAccent(Climate.Northern, nB), (byte)((45 + nB * 35) * PlainsAccentConfidence(Climate.Northern, nB)),
                        north.Hills, (byte)((25 + 35 * (1.0 - nA)) * hillTex),
                        Snow, (byte)(75 * lingering)
                    );
                    tundra = Merge(Normalized(tundra), Single(SteppeBushes), NorthernBushes(speck, nB) / 255.0 * 0.35);
                    if (ice <= 0.001) return tundra;
                    return Merge(Normalized(tundra), Normalized(sheet), ice);
                }

            case TerrainClass.Steppe:
                {
                    ref readonly var steppe = ref Families[(int)Climate.Steppe];
                    byte steppeBase = steppe.Lowlands[0];
                    byte low1 = steppe.Lowlands[1];
                    byte low2 = steppe.Lowlands[2];
                    byte low3 = steppe.Lowlands[3];

                    // Vanilla's steppe is one terrain but not one ground: its paint turns from green
                    // to straw to ochre to rust every few counties. Two regional axes lay those four
                    // looks out. All are weights that slide, never picks, so no look arrives along
                    // one contour; the local selectors mixed into the axes fray the patch edges.
                    // Vanilla's shares of its steppe: lowlands_02 23%, bushes 16%, base 14%,
                    // lowlands 11%, lowlands_03 10%, drylands grass and lowlands 11% together.
                    double u = ZoneSpread(zoneA + ZoneFrayA * (nA - 0.5) + ZoneFrayB * (nB - 0.5));
                    double v = ZoneSpread(zoneB + ZoneFrayA * (nB - 0.5) + ZoneFrayB * (nC - 0.5));
                    double rust = Ramp(0.5 * Spread(nA) + 0.2 * Spread(nB) + 0.3 * (1 - u), 0.60, 0.20);

                    return Mix(
                        low2, (byte)Math.Clamp(16 + 130 * v * (1 - 0.5 * u) + 30 * nB, 0, 255),
                        SteppeBushes, (byte)Math.Clamp(6 + 115 * u * (1 - 0.5 * v) + 20 * nA, 0, 255),
                        low1, (byte)Math.Clamp(8 + 112 * (1 - u) * (1 - v) + 20 * nC, 0, 255),
                        steppeBase, (byte)Math.Clamp(34 + 35 * (1.0 - nC) + 25 * v, 0, 255),
                        low3, (byte)Math.Clamp(14 + 125 * rust + 20 * (1 - nB), 0, 255),
                        DrylandsGrassy, (byte)Math.Clamp(85 * Ramp(u, 0.6, 0.25) * Ramp(Spread(nB), 0.5, 0.3), 0, 255)
                    );
                }

            case TerrainClass.Drylands:
                {
                    ref readonly var dry = ref Families[(int)Climate.Drylands];

                    // Fixed materials, moving weights — like Steppe above, and unlike LowlandPair.
                    // A bucket pick fades to nothing on both sides of every edge, so each edge
                    // showed whatever sat underneath as a rim, and the patches followed the
                    // selector's contours as winding bands: the "splotchy" drylands the user saw.
                    // Rendered against vanilla (ck3devtools/TerrainRender), vanilla's hand-painted
                    // masks have neither — its variants overlap and fade through each other.
                    //
                    // Which of them leads is regional: olive grass, tan, dark brown or orange soil,
                    // turning over every few counties as vanilla's Sahel does. Fixed shares
                    // everywhere made it one brown carpet however the fine selectors mottled it.
                    // Those still mottle inside each patch and fray its edges. Vanilla's shares of
                    // its drylands: grassy 25%, lowlands 14%, _02 13%, _03 11%, drylands_01 9%.
                    //
                    // gen_drylands_base is left out: the darkest of the family and 1% of vanilla's
                    // drylands lowland weight.
                    double u = ZoneSpread(zoneA + ZoneFrayA * (nA - 0.5) + ZoneFrayB * (nB - 0.5));
                    double v = ZoneSpread(zoneB + ZoneFrayA * (nB - 0.5) + ZoneFrayB * (nC - 0.5));
                    double uA = Spread(nA), uB = Spread(nB);

                    // drylands_01_grassy carries a bright tuft that repeats every tile, so a patch of
                    // it alone shows as a dot grid from the air. It thins into tan
                    // lowland through its own patch, which breaks the rows up. Tan because the two
                    // are equally bright: swapped with the darker olive lowland it read as camo.
                    double olive = u * (1 - 0.35 * v), tuft = Ramp(0.5 * uB + 0.5 * Spread(nC), 0.42, 0.45);

                    return Mix(
                        DrylandsGrassy, (byte)(14 + 125 * olive * (0.35 + 0.65 * tuft) + 28 * uB),
                        DrylandsLowlands, (byte)(30 + 40 * v + 50 * olive * (1 - tuft) + 36 * uA),
                        DrylandsLowlands02, (byte)(18 + 55 * (1 - v) * (1 - 0.3 * u) + 34 * uB),
                        DrylandsLowlands03, (byte)(14 + 65 * (1 - u) * (1 - 0.4 * v) + 36 * Spread(nC)),
                        Drylands01, (byte)(150 * Ramp(v * (1 - u), 0.32, 0.28) * (0.4 + 0.6 * uA)),
                        // The sun-baked flats between the scrub, and stone where the ground breaks.
                        nC < 0.5 ? MediDryMud : dry.Hills,
                        (byte)((20 + nC * 25) * CutConfidence(nC, 0.5) * (nC < 0.5 ? 1.0 : hillTex))
                    );
                }

            case TerrainClass.Desert when climate is Climate.ColdDesert:
                return ColdDesertGround(nA, nB, nC, zoneA, zoneB, speck);

            case TerrainClass.Desert:
                {
                    ref readonly var desert = ref Families[(int)Climate.Desert];

                    // gen_desert_base is 25.9% of every desert pixel vanilla paints — more than
                    // twice the next material — and LowlandPair treated it as one of five
                    // interchangeable variants, so it drew a fifth of the rotation. Here the base
                    // leads outright and the four variants rotate underneath it.
                    byte desertBase = desert.Lowlands[0];
                    int variantCount = desert.Lowlands.Length - 1;
                    byte variant = desert.Lowlands[1 + (int)(Math.Clamp(nA, 0, 0.999999) * variantCount)];
                    double variantConf = BucketConfidence(nA, variantCount);

                    // Dunes are the thing a desert is missing without them. desert_wavy is one of
                    // vanilla's twenty heaviest materials and we shipped none of it.
                    byte dune = nB < 0.55 ? DesertWavy : DesertWavyLarger;
                    byte duneAlt = nB < 0.55 ? DesertWavyLarger : DesertWavy;
                    double duneConf = CutConfidence(nB, 0.55);
                    double duneWeight = 22 + nB * 24;

                    // desert_01 and desert_02 are vanilla's plain sand — 0.35% of its painted
                    // weight between them — and were unreachable while the fourth slot only ever
                    // offered cracked/flat/rocky/hills.
                    // drylands_01 joins the rotation: it is 6.1% of vanilla's desert — ahead of
                    // desert_rocky, desert_cracked and every gen_desert variant except
                    // lowlands_02 — and nothing in this case could reach it.
                    byte grain = nC < 0.22 ? DesertCracked
                               : nC < 0.37 ? Desert02
                               : nC < 0.50 ? DesertFlat
                               : nC < 0.62 ? Desert01
                               : nC < 0.78 ? DesertRocky
                               : nC < 0.90 ? Drylands01
                               : desert.Hills;

                    return Mix(
                        desertBase, (byte)Math.Clamp(28 + nB * 16, 0, 255),
                        variant, (byte)Math.Clamp((85 + (1.0 - nB) * 40) * variantConf, 0, 255),
                        dune, (byte)(duneWeight * (0.5 + 0.5 * duneConf)),
                        // 45..90 rather than 25..50. Measured against the map editor's own
                        // recompile, its desert holds a fourth layer at 12-13% of the pixel where
                        // ours managed 5.3% — present on 92% of desert texels but too faint to
                        // read, and faint layers are also the ones the shader's 0.1 cutoff drops.
                        // Vanilla's fourth slot averages 6% across all land, so this is a desert
                        // correction rather than a global one.
                        grain, (byte)((45 + nC * 45)
                            * CutConfidence(nC, 0.22, 0.37, 0.50, 0.62, 0.78, 0.90)
                            * (nC < 0.90 ? 1.0 : hillTex)),
                        duneAlt, (byte)(duneWeight * 0.5 * (1.0 - duneConf))
                    );
                }

            case TerrainClass.Plains:
                {
                    var g = LowlandGround(climate, nA, nB, nC);
                    double low = 135 + 20 * nA;

                    // The tail slot used to spend 60% of its range on the family's *hill* texture.
                    // That is hill ground painted across land the classifier called flat, on more
                    // pixels than not, and it is the second source of the stony look — the first
                    // being the hills palette itself leaking outward through the warp and the
                    // transition band. Cut to the low third of the range, and scaled by how broken
                    // the ground is on top, so a plain that genuinely rolls still picks up some
                    // hill texture and one that does not picks up almost none.
                    //
                    // The range the hills gave up goes to the accent set rather than being
                    // dropped: 1 - nC now walks 0..0.65 instead of 0..0.4, so more of each
                    // climate's hand-made ground is reachable here than before.
                    bool hilly = nC < 0.35;
                    double tail = (30 + nC * 20) * CutConfidence(nC, 0.35);
                    if (hilly) tail *= hillTex;

                    // Open ground only. The shared accent lists hold forest textures for the
                    // cases that want them (Tropical's are all forest), and drawn here they made
                    // plains 17% forest floor against vanilla's 1% — plains read as thin woodland.
                    // plains_* is 19% of vanilla's plains and was 6% of ours, so the accent is
                    // weighted up to carry it.
                    return Mix(
                        g.A, Part(low, g.FA),
                        g.B, Part(low, g.FB),
                        g.C, Part(low, g.FC),
                        PlainsAccent(climate, nB), (byte)((70 + nB * 40) * PlainsAccentConfidence(climate, nB)),
                        hilly ? family.Hills : PlainsAccent(climate, 1.0 - nC), (byte)tail,
                        SteppeBushes, climate is Climate.Northern ? NorthernBushes(speck, nB) : (byte)0
                    );
                }

            case TerrainClass.Hills:
                return HillBlend(family, climate, relief, rugged, nA, nB, nC);

            case TerrainClass.Mountains:
                return MountainBlend(family, climate, relief, nA, nB, nC);

            case TerrainClass.DesertMountains:
                return MountainBlend(Families[(int)Climate.Desert], Climate.Desert, relief, nA, nB, nC);

            default:
                {
                    var g = LowlandGround(climate, nA, nB, nC);
                    double low = 150 + 20 * nA;
                    return Mix(
                        g.A, Part(low, g.FA),
                        g.B, Part(low, g.FB),
                        g.C, Part(low, g.FC),
                        family.Hills, (byte)((50 + nB * 30) * hillTex),
                        Accent(climate, nC), (byte)((25 + nC * 20) * AccentConfidence(climate, nC))
                    );
                }
        }
    }

    /// <summary>
    /// A cold desert's floor: gravel plain, not a sand sea.
    ///
    /// Vanilla paints its own two differently (measured 2026-12-15). The Gobi's desert provinces are
    /// desert base 22%, tan drylands ground 24%, dunes 10% and steppe bushes 8%; Khotan's, under the
    /// Kunlun, are desert base 26%, desert hills 21% and desert_rocky 18%. One regional axis slides
    /// between those two looks and the other gathers the dunes into a few fields, so both turn up
    /// on one map. Weights that slide, never picks, for the reason the Steppe case gives.
    /// </summary>
    private static Blend ColdDesertGround(double nA, double nB, double nC,
        double zoneA, double zoneB, double speck)
    {
        double stony = ZoneSpread(zoneA + ZoneFrayA * (nA - 0.5) + ZoneFrayB * (nB - 0.5));
        double v = ZoneSpread(zoneB + ZoneFrayA * (nB - 0.5) + ZoneFrayB * (nC - 0.5));
        double dunes = Ramp(v, 0.74, 0.16);

        // Stone lies in scattered patches, more of them where the region is stony, never as its
        // floor. Led by the region alone it ran in sheets forty times vanilla's largest, and the
        // texture's repeat showed from the air as diagonal stripes (rendered 2026-12-15).
        double patch = Ramp(0.6 * Spread(nB) + 0.4 * Spread(nC), 0.80 - 0.18 * stony, 0.10);

        // Scrub on the tan plains, bare dry earth in the stony country. They share a slot, and each
        // is down to nothing where the other takes over.
        double bushes = 95 * Ramp(speck, BushCut, BushBand) * Ramp(1 - stony, 0.65, 0.15);
        double earth = 75 * Ramp(stony, 0.65, 0.15) * (0.35 + 0.65 * Spread(nA));

        return Mix(
            Families[(int)Climate.ColdDesert].Lowlands[0], (byte)(62 + 34 * Spread(nB)),
            DrylandsLowlands, (byte)((24 + 62 * (1 - stony) + 20 * Spread(nA)) * (1 - 0.6 * dunes)),
            Families[(int)Climate.ColdDesert].Lowlands[2], (byte)(22 + 30 * Spread(nC) + 22 * dunes),
            DesertRocky, (byte)((70 + 50 * stony) * patch * (1 - 0.7 * dunes)),
            DesertWavy, (byte)(120 * dunes),
            bushes > earth ? SteppeBushes : Drylands01, (byte)(Math.Max(bushes, earth) * (1 - dunes))
        );
    }

    /// <summary>
    /// The green along a stream through dry country. In vanilla's drylands and desert the few pixels
    /// beside a rivers.png line take meadow, plains and dark lowland grass, about a quarter of the
    /// paint there on average and next to none of it 8 px away (measured 2026-12-14).
    /// </summary>
    public static Blend StreamBank(double nB, double nC) => Mix(
        PlainsNoisy, (byte)(70 + 40 * nC),
        MediGrass, (byte)(55 + 50 * nB),
        Families[(int)Climate.Tropical].Lowlands[2], (byte)(50 + 30 * (1 - nC)),
        DrylandsGrassy, 25);

    /// <summary>The olive grass that fades a <see cref="StreamBank"/> into the ground behind it.</summary>
    public static Blend StreamFringe() => Single(DrylandsGrassy);

    /// <summary>
    /// A sea cliff: bare rock, the climate's own hill stone under it, and the family's mountain
    /// face to keep it from being one flat texture at every scale.
    ///
    /// Merged over whatever biome the pixel resolved to rather than replacing it, so the foot of
    /// the cliff keeps the sand or scrub it stands in and only the face itself goes to rock. That
    /// is also why this is not a <see cref="TerrainClass"/>: a cliff is a slope, and slope is
    /// measurable at heightmap resolution but averaged away at province resolution, which is where
    /// the terrain classes are decided.
    /// </summary>
    public static Blend CliffFace(Climate climate, double nA, double nC)
    {
        ref readonly var family = ref Families[(int)climate];

        // Sandstone in the dry world, grey stratified rock everywhere else — the same split
        // vanilla draws between its two cliff textures.
        byte face = climate is Climate.Desert or Climate.ColdDesert or Climate.Drylands
            ? CoastlineCliffDesert
            : CoastlineCliffGrey;

        return Mix(
            face, (byte)(170 + nA * 50),
            HillRock(climate, nC), (byte)((45 + nC * 30) * HillRockConfidence(climate, nC)),
            family.Mountain, (byte)(35 + (1.0 - nA) * 30),
            family.Transition, (byte)(20 + nC * 20)
        );
    }

    /// <summary>
    /// How much the four layers are pushed apart before they leave <see cref="Mix"/>.
    ///
    /// Every blend in this file comes out flatter than vanilla's, and for a structural reason
    /// rather than a per-biome one: <see cref="BucketConfidence"/> fades a rotated pick to nothing
    /// at its bucket edges, so averaged over the selector a rotated layer carries about half its
    /// nominal weight while an unfaded lead carries all of it. The weights that survive are
    /// therefore bunched together. Swept across the whole selector space the four layers came out
    /// at 40/27/19/14 of the pixel for steppe where vanilla measures 49/27/17/7 — the fourth layer
    /// twice as strong as it should be, the first well short.
    ///
    /// Raising each layer's share to this power and renormalising restores the measured profile
    /// without touching any of the pick logic, and it applies to every terrain at once because
    /// vanilla's profile is near-constant across them (roughly 50/27/16/6 everywhere, flattest in
    /// steppe and desert, sharpest in jungle).
    /// </summary>
    private const double LayerContrast = 1.6;

    /// <summary>
    /// Push the four surviving weights apart by <see cref="LayerContrast"/>, preserving their sum
    /// so the pixel's overall intensity is unchanged.
    /// </summary>
    private static void Contrast(Span<byte> w)
    {
        double sum = w[0] + w[1] + w[2] + w[3];
        if (sum <= 0) return;

        Span<double> curved = stackalloc double[4];
        double curvedSum = 0;
        for (int i = 0; i < 4; i++)
        {
            curved[i] = w[i] == 0 ? 0 : Math.Pow(w[i] / sum, LayerContrast);
            curvedSum += curved[i];
        }
        if (curvedSum <= 0) return;

        for (int i = 0; i < 4; i++)
            w[i] = w[i] == 0 ? (byte)0 : (byte)Math.Clamp(curved[i] / curvedSum * sum, 1, 255);
    }

    /// <summary>
    /// The ground a family's hills break out into where the slope shows through.
    ///
    /// Soil first, stone second. The temperate line used to run bare rock across the low 75% of
    /// the selector and reach <c>hills_01</c> — the grassy, soiled hill texture, and the only one
    /// of the four that is not stone — only in its top quarter. Away from an actual scarp that is
    /// backwards: a hill in Kent or Picardy is turf with rock breaking out of it, not a rockfield.
    /// The cuts are re-ordered so <c>hills_01</c> takes the middle half of the selector and the two
    /// rock textures split the tails — stone and soil an even share each, instead of three to one.
    ///
    /// Mediterranean no longer draws stone unconditionally. It was the one family with no soil
    /// branch at all — every mediterranean hill pixel got <c>hills_rocks_medi</c> at full
    /// confidence — which made the whole Aegean and Iberian upland read as scree.
    ///
    /// Arid hills are left alone: in desert and drylands the stone is the ground, and both
    /// branches there are already the dry family's own rock rather than grey alpine scree.
    /// </summary>
    private static byte HillRock(Climate climate, double n) => climate switch
    {
        Climate.Mediterranean => n < 0.55 ? Hills01 : HillsRocksMedi,
        Climate.Desert or Climate.ColdDesert or Climate.Drylands => n < 0.5 ? HillsRocks : DesertRocky,
        _ => n < 0.25 ? HillsRocksSmall : n < 0.75 ? Hills01 : HillsRocks,
    };

    /// <summary>
    /// How much bare stone a hill shows, from how broken the ground under it actually is.
    ///
    /// This used to key off <c>relief</c>, which is height, and height cannot answer the question:
    /// a terrain class is picked on an elevation percentile, so a flat tableland is classed Hills
    /// exactly like a broken ridge and reads identically high. <paramref name="rugged"/> is a real
    /// heightmap gradient and separates the two.
    ///
    /// Floored rather than taken to zero, so ground that is only *fairly* smooth keeps a trace of
    /// stone instead of losing it on a threshold. On genuinely flat ground the trace is small
    /// enough that <see cref="Mix"/> spends the slot on the second lowland variant instead, which
    /// is the right answer there — a tableland has no rock to show.
    /// </summary>
    private static double RockExposure(double rugged) => 0.12 + 0.88 * Math.Clamp(rugged, 0, 1);

    /// <summary>
    /// The share of its nominal weight a <c>gen_*_hills</c> texture keeps on this ground.
    ///
    /// All seven of them are roughly two thirds bare rock in their own diffuse — they are hillside
    /// textures, not hill-coloured ground — so wherever one is painted on flat land it reads as a
    /// rockfield regardless of how little of the accent rock sits beside it. That is why this is a
    /// separate knob from <see cref="RockExposure"/> and why it is applied at *every* site that
    /// names a family's hills, not only in <see cref="HillBlend"/>: the drylands tail drew
    /// <c>gen_drylands_hills</c> across a third of its selector and the desert tail drew
    /// <c>gen_desert_hills</c> at up to 90 weight, both on ground classified flat.
    ///
    /// It keeps a larger floor than the rock does because on genuine hill ground this is the
    /// dominant layer and dropping it outright would leave the biome with no landform texture at
    /// all — smooth high ground should read as upland pasture, which is this texture underweighted,
    /// not as lowland plain.
    /// </summary>
    private static double HillTexture(double rugged) => 0.20 + 0.80 * Math.Clamp(rugged, 0, 1);

    /// <summary>
    /// Hill ground, mixed by how broken it is rather than only by how high it stands.
    ///
    /// The class covers everything between the hill and mountain lines, and those are elevation
    /// percentiles — so this one case has to paint both a broken ridge and a flat tableland, and
    /// until <paramref name="rugged"/> existed it painted them identically. All three of the stony
    /// layers here (the family's hills, its mountain transition, and the bare rock accent) now
    /// scale with it, and the lowlands take back what they give up.
    ///
    /// A fifth and sixth layer appear only on smooth ground. On a ridge the rock and the transition
    /// carry the pixel and <see cref="Mix"/> drops the surplus lowland anyway; on a tableland those
    /// two are faint and the pixel would otherwise be a single lowland variant repeated, which
    /// tiles. The second variant is what keeps smooth upland reading as pasture rather than as one
    /// stretched texture.
    /// </summary>
    private static Blend HillBlend(in Family family, Climate climate, double relief, double rugged,
        double nA, double nB, double nC)
    {
        byte toMountain = (byte)(30 + Math.Clamp(relief, 0, 1) * 70);
        double broken = Math.Clamp(rugged, 0, 1);
        double hillTex = HillTexture(broken);
        double exposed = RockExposure(broken);
        var g = LowlandGround(climate, nA, nB, nC);

        // Kept at its old strength on broken ground and cut hard on smooth, where the freed weight
        // goes back to the lowlands through Normalized rather than being lost.
        double rock = (30 + nB * 25) * exposed * HillRockConfidence(climate, nC);
        double soil = 60 - toMountain / 3.0 + (1.0 - nA) * 15 + 90 * (1.0 - broken);

        return Mix(
            family.Hills, (byte)((100 + nA * 30) * hillTex),
            g.A, Part(soil, g.FA),
            // The shoulder into mountain rock is a slope by definition, so it has no business on
            // flat ground at all and gets the smallest floor of the three.
            family.Transition, (byte)(toMountain * (0.15 + 0.85 * broken)),
            HillRock(climate, nC), (byte)rock,
            g.B, Part(soil, g.FB),
            g.C, Part(soil, g.FC)
        );
    }

    /// <summary>
    /// A mountain is three bands stacked by height, not one mix.
    ///
    /// Sampled straight up a single Alpine face in the map editor, vanilla runs hills 47 /
    /// mountain 27 / lowland 25 at the foot, mountain 65 / lowland 33 at mid height, and snow 73 /
    /// mountain 25 at the summit; the Norwegian and Anatolian faces trace the same shape. The
    /// per-province averages hide this completely — pooled over a whole province the mountain
    /// material is only 8-24% and the *lowlands* are 25-38%, because a mountain province is mostly
    /// the valley it stands in. Painting that pooled average at every elevation is what made a
    /// mountain read as one flat stony field from foot to summit.
    ///
    /// <paramref name="relief"/> is 0 at sea level and 1 at the mountain line, so the bands are
    /// cut on it directly. Snow is not painted here any more — see <see cref="RidgeSnow"/>, which
    /// <see cref="For"/> merges over this band by ridge shape rather than as a cap by height.
    ///
    /// <c>central_mountain</c> is gone from here. It held a fixed 60 — about a fifth of every
    /// mountain pixel — while vanilla uses it outside the central family as a 2-5% contaminant,
    /// and the slot it was occupying is worth more to the lowlands that actually carry the foot.
    /// </summary>
    private static Blend MountainBlend(in Family family, Climate climate, double relief,
        double nA, double nB, double nC)
    {
        double r = Math.Clamp(relief, 0, 1.8);

        // Smooth bands rather than thresholds, for the reason the rest of this file gives: a
        // palette that switches on a contour puts its whole set in along that contour.
        double foot = 1.0 - Ramp(r, 0.60, 0.30);
        double face = Ramp(r, 0.45, 0.30);

        var g = LowlandGround(climate, nA, nB, nC);
        double low = (95 + 30 * nA) * foot;

        return Mix(
            family.Mountain, (byte)Math.Clamp(55 + 165 * face, 0, 255),
            // The transition is the shoulder between valley and rock, so it peaks partway up
            // rather than at either end. Pooled, it is the single heaviest material in northern
            // and mediterranean mountains — ahead of the mountain material itself.
            family.Transition, (byte)Math.Clamp(25 + 130 * Bump(r, 0.55, 0.60), 0, 255),
            family.Hills, (byte)Math.Clamp(110 * foot, 0, 255),
            g.A, Part(20 + low, g.FA + g.FC),
            g.B, Part(low, g.FB)
        );
    }

    /// <summary>
    /// How much of a mountain pixel is snow: on the crests and upper faces, not as a sheet.
    ///
    /// The old cap ramped in by height from just above the mountain line, so every mountain carried
    /// one white sheet — 64% snow on the top 2% of land against vanilla's 4.5%, heaviest in the high
    /// valleys and lightest on the ridges. Vanilla's is the inverse: 16% on ridge crests, none in
    /// high valleys, and several times more on steep faces than on gentle ones, in thousands of
    /// small streaks. This follows that shape, a little more generously than vanilla on purpose
    /// (the user found vanilla's amount sparse): mocked offline on a Forge world it came to 1.5% of
    /// land against vanilla's 0.5% and the old cap's 3.2%, largest patch ~4,100 u² against one of
    /// ~50,000 (2026-09-30).
    ///
    /// Only mountain ground asks for it — the class is the gate. Taken off a land-height percentile
    /// alone it freckled snow over forested hill country wherever a map has few real ranges.
    /// </summary>
    /// <param name="peak">0 at the snow ramp's start, 1 at full strength: height in Manual,
    /// summer coldness in Auto. At full strength flat ground can carry snow too.</param>
    /// <param name="ridge">0 in a hollow or on a flat, 1 on a crest as sharp as this map's high ground gets.</param>
    /// <param name="steep">The slope measure, 0..1.</param>
    /// <param name="nC">The fine selector, used as the breakup that turns a band into streaks.</param>
    /// <param name="strengthOverride">Auto's moisture multiplier, or -1 for climate-family weighting.</param>
    private static double RidgeSnow(Climate climate, double peak, double ridge, double steep, double nC,
        double strengthOverride = -1)
    {
        double strength = strengthOverride >= 0 ? strengthOverride : climate switch
        {
            // Tropical mountains carry no snow line — the sampled Sumatran face reads
            // gen_tropical_mountain from base to summit.
            Climate.Tropical => 0.0,
            // Only a touch less: vanilla's desert mountains are ~2% snow against 1-3% for the rest.
            // Their 10% here was the old sheet, not a sign they want thinning.
            Climate.Desert or Climate.ColdDesert or Climate.Drylands => 0.8,
            _ => 1.0,
        };
        if (strength <= 0 || peak <= 0) return 0;

        // The ridge carries almost all of it: with a larger flat share (0.25, as the offline mock
        // had), lowering the threshold enough for the mock's amount snowed the high ground over
        // regardless of shape and the sheet came back (64,551 u², valleys as white as crests).
        // A steeper gain than the mock's makes up for the writer's contrast curve, which pushes a
        // minority layer back down.
        double s = peak * (0.1 + 0.9 * ridge) * (0.5 + 0.5 * steep);
        s = Math.Clamp((s + 0.8 * (nC - 0.5) - 0.07) / 0.22, 0, 1);

        // The summit line: the very top of the land is snow whatever its shape. A flattened top has
        // no ridge to speak of, so by shape alone it drew bare rock with noise-driven blobs of
        // snow across the highest ground on the map (seen in game 2026-09-30). The fine selector
        // raggeds the line so it does not trace a clean height contour.
        double summit = Ramp(peak + 0.3 * (nC - 0.5), 0.93, 0.06);

        return strength * Math.Min(0.97, Math.Max(1.1 * s, 0.95 * summit));
    }

    /// <summary>
    /// Combine two blends, giving <paramref name="b"/> a share of <paramref name="t"/>.
    ///
    /// This is what makes one biome fade into the next. Inside a biome every pixel resolves to the
    /// same palette and the four layers only vary by noise, which looks right; at a *boundary* the
    /// palette switched wholesale from one pixel to the next, so desert met steppe on a clean line
    /// no amount of within-biome blending could soften. Mixing the two neighbouring palettes gives
    /// a real transition, in which materials from both are simultaneously on the ground.
    ///
    /// Duplicate materials are summed rather than given two slots, and only the four heaviest
    /// survive — CK3 blends exactly four layers per pixel (materials_limit in detail_data.settings).
    ///
    /// That truncation is the reason a transition band used to look mottled rather than graded.
    /// Eight candidate materials compete for four slots, and as the mix strength walks across the
    /// band the fourth and fifth swap places — one texture vanishing and another appearing, both at
    /// whatever weight the cut happened to fall on. The swap traces a closed contour, so the band
    /// filled with hard-edged patches. The fix is to fade the fourth slot out as it approaches the
    /// fifth: at the moment they swap it carries no weight, so which of the two won stops mattering
    /// and the seam has nothing to draw. The weight it gives up goes to the three slots above it,
    /// which keeps the pixel's total intensity where the unmerged blends put it.
    /// </summary>
    public static Blend Merge(Blend a, Blend b, double t)
    {
        t = Math.Clamp(t, 0, 1);

        Span<byte> materials = stackalloc byte[8];
        Span<double> weights = stackalloc double[8];

        materials[0] = a.M0; weights[0] = a.W0 * (1 - t);
        materials[1] = a.M1; weights[1] = a.W1 * (1 - t);
        materials[2] = a.M2; weights[2] = a.W2 * (1 - t);
        materials[3] = a.M3; weights[3] = a.W3 * (1 - t);
        materials[4] = b.M0; weights[4] = b.W0 * t;
        materials[5] = b.M1; weights[5] = b.W1 * t;
        materials[6] = b.M2; weights[6] = b.W2 * t;
        materials[7] = b.M3; weights[7] = b.W3 * t;

        // Fold duplicates down onto their first occurrence.
        for (int i = 0; i < 8; i++)
        {
            if (weights[i] <= 0 || materials[i] == Unused) { weights[i] = 0; continue; }
            for (int j = 0; j < i; j++)
                if (weights[j] > 0 && materials[j] == materials[i])
                {
                    weights[j] += weights[i];
                    weights[i] = 0;
                    break;
                }
        }

        // Selection sort for the top five — four to keep, and the fifth only to know how close the
        // fourth came to losing its slot. Cheaper than sorting all eight.
        var result = new Blend { M0 = Unused, M1 = Unused, M2 = Unused, M3 = Unused };
        Span<byte> outM = stackalloc byte[4];
        Span<byte> outW = stackalloc byte[4];
        Span<double> kept = stackalloc double[4];
        outM[0] = outM[1] = outM[2] = outM[3] = Unused;
        outW[0] = outW[1] = outW[2] = outW[3] = 0;
        kept[0] = kept[1] = kept[2] = kept[3] = 0;

        double runnerUp = 0;
        for (int slot = 0; slot < 5; slot++)
        {
            int best = -1;
            double bestWeight = 0;
            for (int i = 0; i < 8; i++)
                if (weights[i] > bestWeight) { bestWeight = weights[i]; best = i; }

            if (best < 0) break;
            if (slot == 4) { runnerUp = bestWeight; break; }

            outM[slot] = materials[best];
            kept[slot] = bestWeight;
            weights[best] = 0;
        }

        // Fade the fourth slot out as the fifth catches up, and hand what it gives up to the slots
        // above so the pixel keeps the same total intensity.
        if (outM[3] != Unused && runnerUp > 0)
        {
            double surrendered = Math.Min(runnerUp, kept[3]);
            double above = kept[0] + kept[1] + kept[2];
            kept[3] -= surrendered;

            if (above > 0)
            {
                double scale = 1.0 + surrendered / above;
                kept[0] *= scale; kept[1] *= scale; kept[2] *= scale;
            }

            // Nothing left to draw with: drop the slot rather than write a floor weight of 1, which
            // would put a texture on the ground at exactly the strength this is trying to remove.
            if (kept[3] <= 0.5) outM[3] = Unused;
        }

        for (int slot = 0; slot < 4; slot++)
            if (outM[slot] != Unused)
                outW[slot] = (byte)Math.Clamp((int)Math.Round(kept[slot]), 1, 255);

        // Each slot's weight is gated on its *material* being real. Testing outW[0] against Unused
        // here compared a weight against 255 and so silently zeroed the dominant layer of any pixel
        // whose top weight saturated — which is reachable, the merge path being where weights are
        // summed.
        result.M0 = outM[0]; result.M1 = outM[1]; result.M2 = outM[2]; result.M3 = outM[3];
        result.W0 = outM[0] == Unused ? (byte)0 : outW[0];
        result.W1 = outM[1] == Unused ? (byte)0 : outW[1];
        result.W2 = outM[2] == Unused ? (byte)0 : outW[2];
        result.W3 = outM[3] == Unused ? (byte)0 : outW[3];
        return result;
    }

    /// <summary>
    /// The four weights rescaled to sum to exactly 255, which is the only total CK3 accepts.
    ///
    /// Vanilla's detail_intensity.tga sums to 255 on every one of its 42 million pixels; the
    /// terrain shader takes the four weights as a partition of the pixel and does not normalise
    /// them itself. Everything above authors weights as *relative* strengths — this much hill rock
    /// against this much lowland — and nothing was making them add up, so a cliff pixel shipped a
    /// total near 470 and a wet-mud pixel one near 175. Both are wrong in the same way: the blend
    /// is driven at whatever gain the numbers happened to land on.
    ///
    /// Largest-remainder rather than four independent roundings, which miss 255 as often as not.
    ///
    /// <paramref name="contrast"/> above 1 sharpens the blend before it is scaled, raising each
    /// weight to that power. Measured on land, vanilla runs a clear primary at 133 of 255 falling
    /// away to 68, 39 and 15, while ours ran four near-equal textures at 100, 80, 56 and 19 — a
    /// mush, in which no material is really the ground and every pixel looks like every other
    /// pixel's average. Raising the exponent restores the falloff. It is scale-invariant, so it can
    /// be applied to the raw authored weights whatever they happen to total, but it must be applied
    /// exactly once: normalising twice with it would square it.
    /// </summary>
    public static Blend Normalized(Blend b, double contrast = 1.0)
    {
        Span<byte> materials = [b.M0, b.M1, b.M2, b.M3];
        Span<int> weights = [b.W0, b.W1, b.W2, b.W3];

        for (int i = 0; i < 4; i++)
            if (materials[i] == Unused) weights[i] = 0;

        Span<double> curved = stackalloc double[4];
        double total = 0;

        for (int i = 0; i < 4; i++)
        {
            curved[i] = weights[i] <= 0 ? 0
                      : contrast == 1.0 ? weights[i]
                      : Math.Pow(weights[i], contrast);
            total += curved[i];
        }

        if (total <= 0) return b;

        Span<int> scaled = stackalloc int[4];
        Span<double> remainder = stackalloc double[4];
        int assigned = 0;

        for (int i = 0; i < 4; i++)
        {
            double exact = curved[i] * 255.0 / total;
            scaled[i] = (int)exact;
            remainder[i] = exact - scaled[i];
            assigned += scaled[i];
        }

        // Truncation always undershoots, so hand the shortfall to the slots that lost the most.
        for (int give = 255 - assigned; give > 0; give--)
        {
            int best = -1;
            for (int i = 0; i < 4; i++)
                if (weights[i] > 0 && (best < 0 || remainder[i] > remainder[best])) best = i;

            if (best < 0) break;
            scaled[best]++;
            remainder[best] = double.NegativeInfinity;
        }

        // A slot the blend chose must not be rounded out of existence — it was picked over the
        // materials that lost, and dropping it here would put bare ground where a texture belongs.
        // Its one unit comes off the dominant slot, which keeps the total on 255.
        for (int i = 0; i < 4; i++)
        {
            if (weights[i] <= 0 || scaled[i] > 0) continue;

            int fattest = 0;
            for (int j = 1; j < 4; j++) if (scaled[j] > scaled[fattest]) fattest = j;
            if (scaled[fattest] <= 1) continue;

            scaled[fattest]--;
            scaled[i] = 1;
        }

        b.W0 = (byte)scaled[0];
        b.W1 = (byte)scaled[1];
        b.W2 = (byte)scaled[2];
        b.W3 = (byte)scaled[3];
        return b;
    }

    /// <summary>
    /// Drop blend slots carrying less than <paramref name="floor"/> of 255, so a pixel spends its
    /// four slots on materials it can actually be seen to be made of.
    ///
    /// Expects an already-normalised blend, since the floor is stated on the 255 scale; renormalise
    /// afterwards to give the dropped weight back to the layers that survived. Never empties a
    /// pixel: the dominant slot is kept whatever it weighs, because something has to be drawn.
    /// </summary>
    public static Blend Pruned(Blend b, int floor)
    {
        Span<byte> materials = [b.M0, b.M1, b.M2, b.M3];
        Span<int> weights = [b.W0, b.W1, b.W2, b.W3];

        int dominant = 0;
        for (int i = 1; i < 4; i++)
            if (materials[i] != Unused && weights[i] > weights[dominant]) dominant = i;

        for (int i = 0; i < 4; i++)
        {
            if (i == dominant || materials[i] == Unused || weights[i] >= floor) continue;
            materials[i] = Unused;
            weights[i] = 0;
        }

        b.M0 = materials[0]; b.M1 = materials[1]; b.M2 = materials[2]; b.M3 = materials[3];
        b.W0 = (byte)weights[0]; b.W1 = (byte)weights[1];
        b.W2 = (byte)weights[2]; b.W3 = (byte)weights[3];
        return b;
    }

    /// <summary>
    /// Scatter the four weights per pixel without touching which materials they are.
    ///
    /// The two halves of a blend are not alike to the shader. Weights from neighbouring texels are
    /// simply summed, so they may disagree as violently as we like at no cost; the material *set*
    /// has to agree or the neighbour's contribution is discarded. Dithering the set — which is what
    /// perturbing the selectors does — breaks the accumulation and isolates every texel. Dithering
    /// the weights breaks up flat ground and costs nothing.
    ///
    /// That distinction is the whole difference between our detail_index and one Clausewitz
    /// recompiles from the same masks. Simulating the shader over both, ours resolves into broad
    /// fields of constant blend divided by stair-stepped boundaries — a hard edge between two flat
    /// colours at texel resolution, which is precisely the artefact. Its blend is stippled
    /// everywhere and never settles long enough for an edge to form, at a *higher* per-pixel
    /// discontinuity than ours (0.211 against 0.129) that reads as ground texture rather than as a
    /// seam.
    ///
    /// Applied after pruning on purpose: pruning decides set membership, so it has to run on the
    /// smooth weights where neighbouring pixels agree about which layers are worth a slot.
    /// </summary>
    public static Blend WeightJitter(Blend b, double j0, double j1, double j2, double j3, double amount)
    {
        Span<double> j = [j0, j1, j2, j3];
        Span<byte> materials = [b.M0, b.M1, b.M2, b.M3];
        Span<int> weights = [b.W0, b.W1, b.W2, b.W3];

        for (int i = 0; i < 4; i++)
        {
            if (materials[i] == Unused || weights[i] <= 0) continue;
            double scaled = weights[i] * (1.0 + (j[i] - 0.5) * amount);

            // Never to zero: a layer that survived the floor is part of this pixel's set, and
            // dropping it here would be a set change dressed up as a weight change.
            weights[i] = Math.Max(1, (int)Math.Round(scaled));
        }

        b.W0 = (byte)Math.Min(255, weights[0]); b.W1 = (byte)Math.Min(255, weights[1]);
        b.W2 = (byte)Math.Min(255, weights[2]); b.W3 = (byte)Math.Min(255, weights[3]);
        return b;
    }

    private static Blend Single(byte material) => new()
    {
        M0 = material,
        M1 = Unused,
        M2 = Unused,
        M3 = Unused,
        W0 = 255,
        W1 = 0,
        W2 = 0,
        W3 = 0,
    };

    /// <summary>
    /// Assemble a blend, dropping zero-weight layers and collapsing duplicate materials so a
    /// pixel never spends two of its four slots on the same texture.
    /// </summary>
    /// <summary>
    /// Six candidates in, the four heaviest out. The extra pair exists so a threshold pick can
    /// hand in *both* of its candidates crossfaded rather than swapping one for the other at full
    /// weight — see the canopy and dune picks. Away from a threshold the alternate weighs nothing
    /// and drops out, so the ordinary case is unchanged.
    /// </summary>
    private static Blend Mix(byte m0, byte w0, byte m1, byte w1, byte m2, byte w2, byte m3, byte w3,
        byte m4 = Unused, byte w4 = 0, byte m5 = Unused, byte w5 = 0)
    {
        Span<byte> materials = [m0, m1, m2, m3, m4, m5];
        Span<int> weights = [w0, w1, w2, w3, w4, w5];

        for (int i = 0; i < 6; i++)
        {
            if (weights[i] <= 0 || materials[i] == Unused) { weights[i] = 0; continue; }
            for (int j = 0; j < i; j++)
                if (weights[j] > 0 && materials[j] == materials[i])
                {
                    weights[j] += weights[i];
                    weights[i] = 0;
                    break;
                }
        }

        var blend = new Blend { M0 = Unused, M1 = Unused, M2 = Unused, M3 = Unused };
        Span<byte> outM = [Unused, Unused, Unused, Unused];
        Span<byte> outW = [0, 0, 0, 0];

        for (int slot = 0; slot < 4; slot++)
        {
            int best = -1, bestWeight = 0;
            for (int i = 0; i < 6; i++)
                if (weights[i] > bestWeight) { bestWeight = weights[i]; best = i; }

            if (best < 0) break;
            outM[slot] = materials[best];
            outW[slot] = (byte)Math.Clamp(weights[best], 1, 255);
            weights[best] = 0;
        }

        Contrast(outW);

        blend.M0 = outM[0]; blend.M1 = outM[1]; blend.M2 = outM[2]; blend.M3 = outM[3];
        blend.W0 = outW[0]; blend.W1 = outW[1]; blend.W2 = outW[2]; blend.W3 = outW[3];
        return blend;
    }
}
