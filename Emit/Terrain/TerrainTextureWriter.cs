using System.Globalization;
using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.Io;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

public static class TerrainTextureWriter
{
    public static bool[] UsedMaterials { get; private set; } = new bool[256];

    /// <summary>
    /// Vanilla's colormap over land, measured with the land taken from its own heightmap: luminance
    /// mean 127.8, standard deviation 10.67, mean saturation 0.075. These are the three numbers
    /// <see cref="ToVanillaEnvelope"/> aims at.
    ///
    /// Raising the spread and the saturation together keeps more biome colour in the colormap at
    /// the cost of looking less like vanilla — doubling both is a reasonable middle if the fully
    /// neutral version reads as washed out. Everything the colormap gives up is picked up by the
    /// detail materials, which already carry climate-appropriate colour of their own.
    /// </summary>
    private const double ColormapTargetLuma = 127.8;
    private const double ColormapTargetSpread = 10.67;
    private const double ColormapTargetSaturation = 0.075;

    /// <summary>
    /// Frequency of the fine material-selection jitter, as cycles across a reference-width map.
    /// Works out to 4608/K province pixels per cycle at any map size, so 520 puts one cycle every
    /// ~9 px — the scale vanilla's material mottling actually runs at. Lower it for broader, more
    /// deliberate ground; raise it and the ground starts to fizz.
    /// </summary>
    private const double MaterialJitterFrequency = 520.0;

    /// <summary>
    /// How much finer the speck selector runs than <see cref="MaterialJitterFrequency"/>: ~3.5
    /// province pixels a cycle. Vanilla's steppe_bushes specks in open northern ground have a
    /// median size of one 4-unit sample (measured 2026-12-11).
    /// </summary>
    private const double SpeckScale = 3.5;

    /// <summary>
    /// How far the fine jitter may push a selector, on the selectors' own 0-1 scale. Enough to
    /// cross the palette's variant thresholds regularly; not so much that the biome-scale trend
    /// underneath stops deciding anything.
    ///
    /// Was 0 until 2026-09-29, which left the selectors as pure warped fBm: every palette bucket
    /// edge became a clean contour line, drawn as winding bands. Turned on after rendering drylands
    /// against vanilla (ck3devtools/TerrainRender) broke the bands into mottling; central and steppe
    /// renders came out unchanged. It does cost set agreement between neighbours, which
    /// <see cref="Reconcile"/> has to be strong enough to win back — see <see cref="ReconcileCentre"/>.
    /// </summary>
    private const double MaterialJitter = 0.15;

    /// <summary>
    /// How hard the tail selector is dithered per pixel, on the selectors' own 0-1 scale.
    ///
    /// Separate from <see cref="MaterialJitter"/> and much stronger, because the two are aimed at
    /// opposite ends of the blend. Measured on land against Clausewitz's own recompile: it changes
    /// its dominant material across 11.3% of adjacent pixel pairs and its fourth across 41.5%,
    /// where we managed 16.0% and 14.4% — a primary noisier than it should be over a tail three
    /// times too uniform. Lowering the jitter settles the primary; this dithers the tail.
    /// </summary>
    private const double TailDither = 0.0;

    /// <summary>
    /// Per-pixel dither on the two selectors that pick the lowland pair — slots 1 and 2. Weaker
    /// than <see cref="TailDither"/> because these slots carry real weight and because nA also
    /// decides the weight ordering that determines which material ends up dominant, and the
    /// dominant is currently sitting where it should. Calibrate against slot 1 at 23.1% and slot 2
    /// at 35.0% of adjacent land pairs, with slot 0 held near 11.3%.
    ///
    /// Off again (was 0.10 for part of 2026-09-29). White noise makes neighbouring texels pick
    /// their sets independently, which is the one thing the shader cannot blend: it alone added a
    /// quarter of a point of hard swaps. The smooth <see cref="MaterialJitter"/> gives the mottling
    /// on its own; rendered side by side the drylands were indistinguishable without this.
    /// </summary>
    private const double MidDither = 0.0;

    /// <summary>
    /// How far a pixel's weights may be scattered about themselves, as a fraction. Only the
    /// weights — see <see cref="TerrainPalette.WeightJitter"/> for why that distinction is the
    /// entire problem. Calibrate against a per-pixel blend discontinuity of about 0.21, which is
    /// what Clausewitz's own recompile produces; ours sat at 0.129 with the ground in flat fields.
    /// </summary>
    private const double WeightDither = 0.30;

    /// <summary>
    /// White noise in [0,1) from a pixel's own coordinates — deliberately uncorrelated between
    /// neighbours, which is the whole point of a dither and the one thing a noise field cannot do.
    /// </summary>
    private static double Dither(int x, int y, int salt = 0)
    {
        uint h = (uint)(x * 73856093) ^ (uint)(y * 19349663) ^ (uint)(salt * 83492791);
        h ^= h >> 13; h *= 0x85EBCA6B; h ^= h >> 16;
        return h / 4294967296.0;
    }

    /// <summary>
    /// Weight below which a blend slot is dropped rather than drawn, out of 255.
    ///
    /// Measured on land, vanilla leaves the fourth slot empty on 37% of its ground and fills all
    /// four on 56%; ours filled all four on 98%, because every palette entry hands Mix four
    /// non-zero weights. A permanently saturated pixel has no room: blending in a neighbouring
    /// biome or a cliff face has to *evict* a material, and an eviction is a hard swap on whatever
    /// contour it happens along. Dropping the layers too faint to see gives the transition band
    /// somewhere to go. With the contrast curve above, 10 lands on 42%/57% against vanilla's
    /// 37%/56%.
    /// </summary>
    private const int MaterialFloor = 10;

    /// <summary>
    /// Exponent sharpening the blend toward a clear primary material — see
    /// <see cref="TerrainPalette.Normalized"/>. 1.4 was picked by sweeping it against vanilla's
    /// measured land profile: it is the point past which the dominant weight keeps improving but
    /// the fourth layer collapses and the slot distribution walks away from vanilla's.
    /// </summary>
    private const double MaterialContrast = 1.4;

    /// <summary>
    /// Colormap blur radius, in pixels of a reference-width map, scaled to whatever this one is.
    /// Wide enough that a class boundary reads as a gradient at the zoom the seam showed up at,
    /// narrow enough that a small biome is still its own colour rather than its neighbours' average.
    /// </summary>
    private const double ColormapSoftening = 18.0;

    /// <summary>
    /// Width of the transition around cultivated ground, in pixels of a reference-width map,
    /// against <see cref="MapConfig.TerrainBlendReach"/>'s 44 for everything else.
    /// </summary>
    private const double FieldBlendReach = 4.0;

    /// <summary>
    /// Width of the transition at a shore — anything against <see cref="TerrainClass.Sea"/> or
    /// <see cref="TerrainClass.Beach"/> — in pixels of a reference-width map. Vanilla's sand sits
    /// within a unit or two of the water.
    /// </summary>
    private const double ShoreBlendReach = 4.0;

    private static bool IsShore(byte label) => TerrainPalette.TerrainOf(label) is TerrainClass.Sea or TerrainClass.Beach;

    /// <summary>How far the green core along the water itself reaches, in vanilla province pixels.</summary>
    private const double StreamCoreReach = 6.5;

    /// <summary>
    /// Where in a stream's valley (<see cref="MapGen.StreamValleys.Spread"/>, barony widths left) the
    /// olive fringe starts and is full, and where the green core does. The core's range is above what a small
    /// stream has even at the water, so only broad places fill with it: the insides of bends, the
    /// meetings of streams, the reaches of a larger one.
    /// </summary>
    private const double FringeFrom = 0.02, FringeFull = 0.42, BasinFrom = 0.34, BasinFull = 0.60;

    /// <summary>
    /// How strongly each pixel is a stream's green bank, as a core share and a wider fringe share.
    /// Drylands and desert only: vanilla's steppe streams have gravel beside them and no green.
    /// Null when there is nothing to paint.
    ///
    /// The fringe takes the shape of the stream's valley, the same shape a desert wall leaves open,
    /// so it runs thin through a narrow place, fills a broad one and creeps up the wadis. At one
    /// width all along, it looked drawn on with a brush. The strength wanders along each course and
    /// drops to nothing on some stretches. At one strength everywhere the banks read as an outline
    /// drawn round every river.
    /// </summary>
    private static (float[]? Core, float[]? Fringe) StreamBanks(byte[]? streams, float[]? valleys,
        TerrainClass[] terrain, int width, int height, MapConfig cfg, SimplexNoise noise)
    {
        if (streams is null || valleys is null) return (null, null);

        // Not scaled all the way down with a small map: the stream itself is a pixel wide on all.
        double scale = Math.Clamp(cfg.MapScale, 0.65, 1.0);
        double coreReach = StreamCoreReach * scale, narrower = 0.35 * (1 - scale);
        int radius = (int)Math.Ceiling(coreReach * 1.35);
        double along = 1.0 / Math.Max(1, cfg.Scaled(130)), fray = 1.0 / (9 * scale),
            stands = 1.0 / (17 * scale);

        static bool Dry(TerrainClass t) => t is TerrainClass.Drylands or TerrainClass.Desert;
        double Lush(int x, int y) => Math.Clamp((noise.Unit(x * along + 61.7, y * along - 23.9) - 0.22) / 0.3, 0, 1);
        static double Ease(double v, double from, double full)
        {
            double t = Math.Clamp((v - from) / (full - from), 0, 1);
            return t * t * (3 - 2 * t);
        }

        var core = new float[streams.Length];
        var fringe = new float[streams.Length];
        int painted = 0;
        Parallel.For(0, height, y =>
        {
            bool any = false;
            for (int x = 0, p = y * width; x < width; x++, p++)
            {
                if (valleys[p] <= 0 || !Dry(terrain[p])) continue;
                double lush = Lush(x, y);
                if (lush <= 0) continue;
                // Where the strength gives out the strip narrows as well, so a green reach tapers to
                // its end; and it is broken into stands with sand between, sparse at the edges and
                // up the wadis, since one even tone across a broad valley is a slab.
                double v = (valleys[p] - narrower - 0.12 * (1 - lush)) * (0.6 + 0.8 * noise.Unit(x * fray, y * fray));
                if (v <= FringeFrom) continue;
                double stand = noise.Unit(x * stands - 31.1, y * stands + 12.7);
                double cover = Ease(v, FringeFrom, FringeFull);
                double patch = Math.Clamp((cover * 0.8 + stand * 1.4 - 0.92) / 0.3, 0, 1);
                fringe[p] = (float)(0.45 * Math.Sqrt(lush) * patch * (0.7 + 0.3 * cover));
                core[p] = (float)(0.42 * lush * Ease(v, BasinFrom, BasinFull) * Math.Clamp((stand - 0.3) / 0.35, 0, 1));
                any |= fringe[p] > 0;
            }
            if (any) Interlocked.Increment(ref painted);
        });
        if (painted == 0) return (null, null);

        // And green at the water's edge on every reach, however narrow its valley.
        for (int i = 0; i < streams.Length; i++)
        {
            if (streams[i] > MapGen.RiverMap.PaletteWide || !Dry(terrain[i])) continue;
            int cx = i % width, cy = i / width;
            double size = Math.Clamp((streams[i] - MapGen.RiverMap.PaletteNarrow) / 5.0, 0, 1);
            double lush = Lush(cx, cy) * (0.72 + 0.28 * size);
            if (lush <= 0) continue;

            for (int y = Math.Max(0, cy - radius); y <= Math.Min(height - 1, cy + radius); y++)
                for (int x = Math.Max(0, cx - radius); x <= Math.Min(width - 1, cx + radius); x++)
                {
                    int p = y * width + x;
                    if (!Dry(terrain[p])) continue;
                    double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy))
                             / (0.65 + 0.7 * noise.Unit(x * fray, y * fray));
                    float g = (float)(0.58 * lush * Falloff((float)d, (float)coreReach));
                    if (g > core[p]) core[p] = g;
                }
        }
        return (core, fringe);
    }

    /// <summary>The furthest the domain warp moves a sample, in heightmap pixels: its two octaves.</summary>
    private const double WarpReach = 46;

    /// <summary>Province pixels to a cell of <see cref="BankCalm"/>'s grid.</summary>
    private const int CalmCell = 4;

    /// <summary>
    /// Distance to the nearest <see cref="TerrainClass.Floodplains"/> pixel on a coarse grid, as a
    /// share of <paramref name="reach"/> province pixels. Null when the map has none.
    /// </summary>
    private static (float[]? Field, int Width, int Height) BankCalm(
        TerrainClass[] terrain, int pWidth, int pHeight, double reach)
    {
        int w = (pWidth + CalmCell - 1) / CalmCell, h = (pHeight + CalmCell - 1) / CalmCell;
        var away = new byte[w * h];
        Array.Fill(away, (byte)1);
        bool any = false;
        for (int i = 0; i < terrain.Length; i++)
            if (terrain[i] == TerrainClass.Floodplains)
            {
                away[i / pWidth / CalmCell * w + i % pWidth / CalmCell] = 0;
                any = true;
            }
        if (!any) return (null, 0, 0);

        int cells = Math.Clamp((int)Math.Ceiling(reach / CalmCell), 1, 250);
        var distance = TerrainClassifier.DistanceToWater(away, w, h, cells);
        var field = new float[w * h];
        for (int i = 0; i < field.Length; i++) field[i] = Math.Min(1f, distance[i] / (float)cells);
        return (field, w, h);
    }

    /// <summary>
    /// Width of the transition where forest meets open ground, in pixels of a reference-width map.
    /// Vanilla's forest stands have crisp edges; at the biome band's 44 px the canopy washed over
    /// neighbouring plains, and 65% of our plains lay within 22 px of a forest.
    /// </summary>
    private const double ForestBlendReach = 10.0;

    private static bool IsForest(byte label) =>
        TerrainPalette.TerrainOf(label) is TerrainClass.Forest or TerrainClass.Jungle or TerrainClass.Taiga;

    /// <summary>
    /// How much of one Koppen step an ecotone spans. A step is ~8 C of warm- or cold-month
    /// temperature, or a halving of annual rain (the steppe/desert threshold is half the
    /// steppe one), so the band is as wide as the ground the climate takes to move that far:
    /// broad where a plain warms slowly over a thousand pixels, tight behind a rain shadow.
    ///
    /// 0.7 measured against vanilla (2026-10-05, 10%-90% family share across the boundary,
    /// length-weighted): vanilla 69 world units, our fixed band 35, this 67. 0.25 left most land
    /// clamped at the band and moved nothing.
    /// </summary>
    private const double EcotoneStep = 0.7;

    /// <summary>Ceiling on an ecotone, as a multiple of the biome band.</summary>
    private const double EcotoneMaxFactor = 4.0;

    /// <summary>
    /// Ecotone reach per cell of a coarse grid over the province map, in province pixels: the
    /// distance over which the climate moves <see cref="EcotoneStep"/> of a Koppen step, clamped
    /// between the biome band and <see cref="EcotoneMaxFactor"/> times it.
    /// </summary>
    private static (float[] Reach, int Width, int Height) EcotoneReach(ClimateField c,
        int pWidth, int pHeight, float blendReach)
    {
        const int cell = 16;
        int w = Math.Max(2, pWidth / cell), h = Math.Max(2, pHeight / cell);
        var reach = new float[w * h];
        float sx = (float)c.Width / w, sy = (float)c.Height / h;
        // Province pixels per field unit, for turning a per-field-pixel gradient into per-pixel.
        double perPx = (double)c.Width / pWidth;
        double step = EcotoneStep, max = blendReach * EcotoneMaxFactor;

        float At(float[] f, float x, float y) => Field.Sample(f, c.Width, c.Height,
            Math.Clamp(x, 0, c.Width - 1), Math.Clamp(y, 0, c.Height - 1));
        float LnP(float x, float y) => MathF.Log(1f + At(c.AnnualMm, x, y));

        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                float fx = (x + 0.5f) * sx, fy = (y + 0.5f) * sy;
                double Grad(Func<float, float, float> f)
                {
                    double gx = (f(fx + sx, fy) - f(fx - sx, fy)) / (2 * sx);
                    double gy = (f(fx, fy + sy) - f(fx, fy - sy)) / (2 * sy);
                    return Math.Sqrt(gx * gx + gy * gy) * perPx;
                }

                double g = Math.Max(Math.Max(
                        Grad((a, b) => At(c.WarmC, a, b)) / 8.0,
                        Grad((a, b) => At(c.ColdC, a, b)) / 8.0),
                    Grad(LnP) / 0.69);
                reach[y * w + x] = (float)Math.Clamp(step / Math.Max(g, 1e-9), blendReach, max);
            }
        });
        return (reach, w, h);
    }

    /// <summary>Orthogonal step cost in the chamfer distance transform; diagonal is 4.</summary>
    private const int ChamferOrthogonal = 3;
    private const int ChamferDiagonal = 4;

    /// <summary>
    /// For every pixel: the distance to the ground of the nearest *different* label, measured
    /// without leaving its own, and which label that is — and then the same again for the nearest
    /// label that is different from *that* one.
    ///
    /// A two-pass chamfer transform, so it is linear in the pixel count rather than one dilation
    /// pass per unit of reach — at a hundred-pixel reach over a 42-million-pixel province map,
    /// dilation would be some ten billion neighbour tests.
    ///
    /// Propagation is restricted to same-label neighbours on purpose. Letting it cross a boundary
    /// would carry a label from the far side back into the region it came from, and a pixel would
    /// end up blending toward its own class.
    ///
    /// The runner-up is the whole reason this carries two labels rather than one. Keeping only the
    /// nearest makes the *identity* of the neighbour a nearest-site Voronoi partition of the band,
    /// and under a chamfer metric a Voronoi cell boundary is a dead-straight 45-degree line. The
    /// distance either side of that line is continuous, so the mix strength is too — but the
    /// material being mixed in switches from one biome's palette to another's across a single
    /// pixel, at whatever strength the band happened to be carrying. That is a hard seam running
    /// arrow-straight through the middle of otherwise uniform ground, and it aliases into a
    /// staircase because nothing anti-aliases it. Blending toward both labels, weighted by their
    /// two distances, makes the switch continuous: on the line itself the two are equidistant and
    /// contribute equally, so there is nothing left to draw.
    /// </summary>
    private static (ushort[] Distance, byte[] Other, ushort[] Distance2, byte[] Other2)
        BoundaryField(byte[] label, int width, int height)
    {
        int n = width * height;
        var distance = new ushort[n];
        var other = new byte[n];
        var distance2 = new ushort[n];
        var other2 = new byte[n];
        const ushort Far = ushort.MaxValue;

        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                byte self = label[i];
                distance[i] = Far;
                distance2[i] = Far;
                other[i] = self;
                other2[i] = self;

                // Seed *every* distinct label this pixel touches, not the first one found. A pixel
                // sitting where three regions meet is exactly the case the runner-up exists for,
                // and it is also the case that starts the straight line.
                for (int dy = -1; dy <= 1; dy++)
                {
                    int yy = y + dy;
                    if (yy < 0 || yy >= height) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int xx = x + dx;
                        if (xx < 0 || xx >= width || (dx == 0 && dy == 0)) continue;

                        byte neighbour = label[yy * width + xx];
                        if (neighbour == self) continue;

                        Offer(i, 0, neighbour);
                    }
                }
            }
        });

        // Forward scan, then backward. Sequential by nature — each pass depends on the one before.
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                Relax(i, x - 1, y, ChamferOrthogonal);
                Relax(i, x - 1, y - 1, ChamferDiagonal);
                Relax(i, x, y - 1, ChamferOrthogonal);
                Relax(i, x + 1, y - 1, ChamferDiagonal);
            }

        for (int y = height - 1; y >= 0; y--)
            for (int x = width - 1; x >= 0; x--)
            {
                int i = y * width + x;
                Relax(i, x + 1, y, ChamferOrthogonal);
                Relax(i, x + 1, y + 1, ChamferDiagonal);
                Relax(i, x, y + 1, ChamferOrthogonal);
                Relax(i, x - 1, y + 1, ChamferDiagonal);
            }

        return (distance, other, distance2, other2);

        // Fold one (distance, label) candidate into a pixel's best two, keeping the two labels
        // distinct. A repeat of a label already held only ever lowers that label's distance — it
        // must never be allowed to take both slots, or the runner-up is lost and the seam is back.
        void Offer(int i, int candidate, byte lab)
        {
            if (candidate >= distance2[i] && lab != other[i]) return;

            if (lab == other[i])
            {
                if (candidate < distance[i]) distance[i] = (ushort)candidate;
                return;
            }

            if (candidate < distance[i])
            {
                // The old winner is still the best *other* label, so it slides into the runner-up.
                distance2[i] = distance[i];
                other2[i] = other[i];
                distance[i] = (ushort)candidate;
                other[i] = lab;
                return;
            }

            if (candidate < distance2[i])
            {
                distance2[i] = (ushort)candidate;
                other2[i] = lab;
            }
        }

        void Relax(int target, int x, int y, int cost)
        {
            if (x < 0 || y < 0 || x >= width || y >= height) return;

            int from = y * width + x;
            if (label[from] != label[target]) return;

            if (distance[from] != Far) Offer(target, distance[from] + cost, other[from]);
            if (distance2[from] != Far) Offer(target, distance2[from] + cost, other2[from]);
        }
    }


    /// <summary>
    /// Centre tap weight in <see cref="Reconcile"/>, relative to each of the eight neighbours.
    ///
    /// Was 4, which let a texel keep its own set. That held while the palette's input was smooth;
    /// once the selector jitter and slope stone made neighbouring texels' raw sets disagree more,
    /// the unmatched weight the shader drops (mean/p95 over land, seed 4242) climbed from 2.58/15
    /// to 5.32/30 and the blocky stair-step borders came back in game (2026-09-29). An even vote
    /// over two passes brings it to 3.41/21 and hard swaps from 1.15% to 0.37% of land pairs
    /// (0.32% before the jitter), with the drylands mottling unchanged in the render.
    /// </summary>
    private const float ReconcileCentre = 1.0f;

    /// <summary>How many times <see cref="Reconcile"/> runs; each pass spreads agreement one
    /// texel further. About 0.17 s a pass at 4096x2048.</summary>
    private const int ReconcilePasses = 2;

    /// <summary>
    /// Re-pick every texel's four materials from a vote over its 3x3 neighbourhood, so that
    /// neighbouring texels almost always agree about which materials are present.
    ///
    /// This is aimed squarely at the one quantity CK3's terrain shader is unforgiving about.
    /// CalculateDetails point-samples detail_index across a 2x2 and folds each neighbour's mask
    /// into the centre's slots *only where the material index matches*; weight held in a material
    /// the centre does not carry is discarded outright, and a slot left under 0.1 is then zeroed
    /// by a smoothstep, so the layer disappears and the texel pops away from its neighbours.
    ///
    /// Measured against a Clausewitz recompile of the same map, the editor loses a mean of 2.28 of
    /// 255 to unmatched neighbours and 13 at the 95th percentile. Ours lost 10.35 and 70 — five
    /// times the mean, sixteen times the tail — and that is what the stair-stepping is. It is not a
    /// weight problem: the jump in weight between neighbours that *do* share a material is
    /// comparable between us and the editor (9.25 against 6.79). It is purely set membership.
    ///
    /// Voting fixes it structurally rather than case by case. The palette picks materials by
    /// thresholding noise selectors, and any threshold swaps a material at whatever weight it
    /// happened to be carrying; there are a dozen such picks and fading each one individually kept
    /// missing some. A neighbourhood vote makes the set a function of a smoothed field instead, so
    /// it turns over one member at a time and the departing member is always the faintest. On the
    /// test crop this took unmatched weight from 10.35/70 to 3.52/20, and the hard rectangular
    /// edges in the simulated render became smooth curves.
    /// </summary>
    /// <summary>
    /// Jitters the four material weights of every texel while keeping their sum exactly as it was.
    ///
    /// The blend weights come out of a handful of smooth noise fields, so neighbouring texels that
    /// picked the same four materials also get near-identical weights, and a large stretch of one
    /// biome reads as a flat wash of a single blended colour. Perturbing each weight by a dithered
    /// fraction breaks that up at texel scale — the materials and their proportions are unchanged at
    /// any distance, but the surface stops looking painted by a single brush.
    ///
    /// The sum is preserved exactly, not approximately. CK3 normalises the four weights per texel,
    /// so a drifting total quietly rescales the blend and shows up as banding along the boundaries
    /// where the drift changes. Weights are scaled to the original total, floored, and then the
    /// remainder is handed out one unit at a time to whichever slot lost the most in the rounding —
    /// which is the standard largest-remainder apportionment, and the reason for the second span.
    ///
    /// Slots holding the empty material (index 255) or already at zero are left alone: they carry no
    /// colour, and giving them weight would introduce a material the texel never selected.
    /// </summary>
    private static void ScatterWeights(byte[] index, byte[] intensity, int width, int height,
        double amount)
    {
        if (amount <= 0) return;

        Parallel.For(0, height, y =>
        {
            Span<double> jittered = stackalloc double[4];
            Span<double> remainder = stackalloc double[4];

            for (int x = 0; x < width; x++)
            {
                long at = ((long)y * width + x) * 4;

                int total = 0;
                for (int k = 0; k < 4; k++) total += intensity[at + k];
                if (total == 0) continue;

                double sum = 0;
                for (int k = 0; k < 4; k++)
                {
                    byte weight = intensity[at + k];

                    if (weight == 0 || index[at + k] == byte.MaxValue)
                    {
                        jittered[k] = 0;
                        continue;
                    }

                    double d = Dither(x, y, 5 + k);
                    jittered[k] = weight * (1.0 + (d - 0.5) * 2.0 * amount);
                    sum += jittered[k];
                }

                if (sum <= 0) continue;

                double scale = total / sum;
                int assigned = 0;

                for (int k = 0; k < 4; k++)
                {
                    if (jittered[k] <= 0)
                    {
                        intensity[at + k] = 0;
                        remainder[k] = -1;
                        continue;
                    }

                    double exact = jittered[k] * scale;
                    int floored = Math.Clamp((int)exact, 1, 255);

                    intensity[at + k] = (byte)floored;
                    remainder[k] = exact - floored;
                    assigned += floored;
                }

                // Largest remainder first, so the units the flooring dropped go back where they were
                // most nearly earned.
                for (int left = total - assigned; left > 0; left--)
                {
                    int best = -1;
                    for (int k = 0; k < 4; k++)
                    {
                        if (!(remainder[k] >= 0) || intensity[at + k] >= byte.MaxValue) continue;
                        if (best < 0 || remainder[k] > remainder[best]) best = k;
                    }

                    if (best < 0) break;

                    intensity[at + best]++;
                    remainder[best]--;
                }
            }
        });
    }

    private static void Reconcile(byte[] index, byte[] intensity, int width, int height)
    {
        var srcIndex = (byte[])index.Clone();
        var srcWeight = (byte[])intensity.Clone();

        Parallel.For(0, height, y =>
        {
            // All five allocated once per row, not once per pixel. A stackalloc inside the x loop
            // grows the frame by another sixteen bytes on every one of the width iterations without
            // ever releasing them — the stack is only unwound when the lambda returns — so a wide
            // map overflows it. Every one of these is fully rewritten for indices below `kept`
            // before it is read, so nothing carries between pixels.
            Span<byte> mats = stackalloc byte[36];
            Span<float> wts = stackalloc float[36];
            Span<int> pick = stackalloc int[4];
            Span<int> scaled = stackalloc int[4];
            Span<float> remainder = stackalloc float[4];

            for (int x = 0; x < width; x++)
            {
                int n = 0;

                for (int dy = -1; dy <= 1; dy++)
                {
                    int yy = y + dy;
                    if (yy < 0 || yy >= height) continue;

                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int xx = x + dx;
                        if (xx < 0 || xx >= width) continue;

                        float k = dx == 0 && dy == 0 ? ReconcileCentre : 1f;
                        long o = ((long)yy * width + xx) * 4;

                        for (int slot = 0; slot < 4; slot++)
                        {
                            byte m = srcIndex[o + slot];
                            byte w = srcWeight[o + slot];
                            if (m == TerrainPalette.Unused || w == 0) continue;

                            int at = -1;
                            for (int i = 0; i < n; i++)
                                if (mats[i] == m) { at = i; break; }

                            if (at >= 0) wts[at] += w * k;
                            else if (n < mats.Length) { mats[n] = m; wts[n] = w * k; n++; }
                        }
                    }
                }

                long dst = ((long)y * width + x) * 4;

                if (n == 0)
                {
                    for (int slot = 0; slot < 4; slot++)
                    {
                        index[dst + slot] = TerrainPalette.Unused;
                        intensity[dst + slot] = 0;
                    }
                    continue;
                }

                // Four heaviest, by selection — n is small and this avoids sorting the whole set.
                int kept = 0;
                for (int slot = 0; slot < 4 && slot < n; slot++)
                {
                    int best = -1;
                    float bestWeight = 0;
                    for (int i = 0; i < n; i++)
                    {
                        bool taken = false;
                        for (int j = 0; j < kept; j++) if (pick[j] == i) { taken = true; break; }
                        if (taken || wts[i] <= bestWeight) continue;
                        bestWeight = wts[i];
                        best = i;
                    }
                    if (best < 0) break;
                    pick[kept++] = best;
                }

                float total = 0;
                for (int i = 0; i < kept; i++) total += wts[pick[i]];

                // Largest remainder, so the four still sum to exactly 255 as vanilla's always do.
                int assigned = 0;

                for (int i = 0; i < kept; i++)
                {
                    float exact = wts[pick[i]] * 255f / MathF.Max(total, 1e-6f);
                    scaled[i] = (int)exact;
                    remainder[i] = exact - scaled[i];
                    assigned += scaled[i];
                }

                for (int give = 255 - assigned; give > 0; give--)
                {
                    int best = 0;
                    for (int i = 1; i < kept; i++)
                        if (remainder[i] > remainder[best]) best = i;
                    scaled[best]++;
                    remainder[best] = -1;
                }

                for (int slot = 0; slot < 4; slot++)
                {
                    bool live = slot < kept && scaled[slot] > 0;
                    index[dst + slot] = live ? mats[pick[slot]] : TerrainPalette.Unused;
                    intensity[dst + slot] = live ? (byte)Math.Clamp(scaled[slot], 0, 255) : (byte)0;
                }
            }
        });
    }

    /// <summary>A forward neighbour holding a material at or above this (of 255) obliges this
    /// texel to carry it too — see <see cref="LeadIn"/>. Just under the shader's cut-in: it
    /// multiplies every layer by smoothstep(0, 0.1, mask), so an entry below ~0.05 is mostly
    /// hidden and one above it is a visible step.</summary>
    private const int LeadInTrigger = 12;

    /// <summary>The weight a led-in material is given. Low enough that its own entry, one texel
    /// further back, falls under the same smoothstep.</summary>
    private const int LeadInWeight = 8;

    /// <summary>
    /// Give every texel a faint share of any material its forward neighbours carry, so nothing
    /// enters the shader's blend at full weight.
    ///
    /// CalculateDetails draws only the four materials of the texel a pixel falls in, and folds in
    /// the texels at +u, +v and +u+v only where they hold the same index. That is one-sided. A
    /// material this texel holds and the next lacks fades to nothing across the texel, which is
    /// smooth. A material this texel lacks and the next holds is not drawn here at all, and then
    /// appears at the next texel's full weight on the texel edge — a hard step on the west and
    /// north side of every patch, on the grid. The height blend then lets a layer at a third of
    /// the mask take the whole pixel, so a modest entry draws as a solid block. Measured on a
    /// shipped map (2026-12-09), 44% of texels carrying coastal cliff rock had such an entry at a
    /// visible weight, against vanilla's 13-28%: the blocky shore.
    ///
    /// <see cref="Reconcile"/> cannot fix this: its vote hands a material held by one neighbour
    /// about a ninth of that weight, which loses the four-slot cut wherever the ground is busy.
    /// So this runs last and is directional. A texel missing such a material takes it at
    /// <see cref="LeadInWeight"/>, in a dead slot if it has one, otherwise in place of the
    /// faintest material that none of its own forward neighbours hold visibly — dropping that
    /// one is itself the smooth direction, so the trade never makes a new step. Where every slot
    /// is needed forward the texel is left alone. The sum stays 255.
    ///
    /// The buffers are bottom-up (WriteTga's origin), so +v is the row below: y - 1.
    /// </summary>
    private static (long Needed, long Placed, long Capped) LeadIn(byte[] index, byte[] intensity, int width, int height)
    {
        var srcIndex = (byte[])index.Clone();
        var srcWeight = (byte[])intensity.Clone();
        long needed = 0, placed = 0;

        Parallel.For(0, height, () => (Needed: 0L, Placed: 0L), (y, _, local) =>
        {
            // Allocated once per row — see Reconcile.
            Span<byte> fm = stackalloc byte[12];
            Span<int> fw = stackalloc int[12];
            Span<byte> tm = stackalloc byte[4];
            Span<int> tw = stackalloc int[4];
            Span<int> tf = stackalloc int[4];

            for (int x = 0; x < width; x++)
            {
                long at = ((long)y * width + x) * 4;

                int total = 0;
                for (int k = 0; k < 4; k++)
                {
                    tm[k] = srcIndex[at + k];
                    tw[k] = tm[k] == TerrainPalette.Unused ? 0 : srcWeight[at + k];
                    tf[k] = 0;
                    total += tw[k];
                }
                if (total == 0) continue;

                // What the three forward texels hold, heaviest weight per material.
                int n = 0;
                for (int f = 0; f < 3; f++)
                {
                    int xx = f == 1 ? x : x + 1;
                    int yy = f == 0 ? y : y - 1;
                    if (xx >= width || yy < 0) continue;

                    long o = ((long)yy * width + xx) * 4;
                    for (int slot = 0; slot < 4; slot++)
                    {
                        byte m = srcIndex[o + slot];
                        int w = srcWeight[o + slot];
                        if (m == TerrainPalette.Unused || w == 0) continue;

                        int found = -1;
                        for (int i = 0; i < n; i++) if (fm[i] == m) { found = i; break; }
                        if (found < 0) { fm[n] = m; fw[n] = w; n++; }
                        else if (w > fw[found]) fw[found] = w;
                    }
                }

                // Match them against this texel's own slots; what is left over is missing here.
                for (int i = 0; i < n; i++)
                    for (int k = 0; k < 4; k++)
                        if (tw[k] > 0 && tm[k] == fm[i]) { tf[k] = fw[i]; fw[i] = 0; break; }

                bool changed = false;
                while (true)
                {
                    int want = -1;
                    for (int i = 0; i < n; i++)
                        if (fw[i] >= LeadInTrigger && (want < 0 || fw[i] > fw[want])) want = i;
                    if (want < 0) break;
                    local.Needed++;

                    int heaviest = 0;
                    for (int k = 1; k < 4; k++) if (tw[k] > tw[heaviest]) heaviest = k;

                    // A dead slot first; otherwise the faintest one nothing ahead still needs.
                    int slot = -1;
                    for (int k = 0; k < 4; k++)
                    {
                        if (k == heaviest) continue;
                        if (tw[k] == 0) { slot = k; break; }
                        if (tf[k] >= LeadInTrigger) continue;
                        if (slot < 0 || tw[k] < tw[slot]) slot = k;
                    }

                    int give = tw[heaviest] + (slot < 0 ? 0 : tw[slot]) - LeadInWeight;
                    if (slot >= 0 && give >= 1 && give <= 255)
                    {
                        tw[heaviest] = give;
                        tm[slot] = fm[want];
                        tw[slot] = LeadInWeight;
                        tf[slot] = fw[want];
                        changed = true;
                        local.Placed++;
                    }
                    fw[want] = 0;
                }

                if (!changed) continue;
                for (int k = 0; k < 4; k++)
                {
                    index[at + k] = tw[k] > 0 ? tm[k] : TerrainPalette.Unused;
                    intensity[at + k] = (byte)tw[k];
                }
            }
            return local;
        }, local =>
        {
            Interlocked.Add(ref needed, local.Needed);
            Interlocked.Add(ref placed, local.Placed);
        });

        // Where the texel behind had no slot to spare, the entering texel becomes the lead-in
        // itself: its share of the material drops to the lead-in weight and the rest goes to its
        // heaviest other layer. The patch gives up its outermost west or north texel, and the
        // texel after it now has a holder behind it. Only weights change here and only set
        // membership is read from the neighbours, so this is safe in place.
        long capped = 0;
        Parallel.For(0, height, () => 0L, (y, _, local) =>
        {
            for (int x = 0; x < width; x++)
            {
                long at = ((long)y * width + x) * 4;

                for (int k = 0; k < 4; k++)
                {
                    byte m = index[at + k];
                    if (m == TerrainPalette.Unused || intensity[at + k] < LeadInTrigger) continue;

                    bool held = true;
                    for (int b = 0; b < 3 && held; b++)
                    {
                        int xx = b == 1 ? x : x - 1;
                        int yy = b == 0 ? y : y + 1;
                        if (xx < 0 || yy >= height) continue;

                        long o = ((long)yy * width + xx) * 4;
                        held = index[o] == m || index[o + 1] == m || index[o + 2] == m || index[o + 3] == m;
                    }
                    if (held) continue;

                    int other = -1;
                    for (int j = 0; j < 4; j++)
                        if (j != k && index[at + j] != TerrainPalette.Unused &&
                            (other < 0 || intensity[at + j] > intensity[at + other])) other = j;

                    int moved = intensity[at + k] - LeadInWeight;
                    if (other < 0 || intensity[at + other] == 0 || intensity[at + other] + moved > 255) continue;

                    intensity[at + other] = (byte)(intensity[at + other] + moved);
                    intensity[at + k] = LeadInWeight;
                    local++;
                }
            }
            return local;
        }, local => Interlocked.Add(ref capped, local));

        return (needed, placed, capped);
    }

    /// <summary>
    /// settings.terrain, sized for this map instead of inherited from vanilla's.
    ///
    /// Two of vanilla's seven values are statements about vanilla's own pixel dimensions, and its
    /// own comments say so: detail_tile_factor was raised from 300 to 337.5 "when map was expanded
    /// by 12.5% for Asia, to keep tiling at same size", and detail_tile_offset_y is -512 purely to
    /// keep the pre-expansion tiling where it was. Shipping no settings.terrain at all inherits
    /// both, so a map half vanilla's width drew the ground texture at half its intended physical
    /// size — twice as many repeats across the same stretch of ground — and slid the whole tiling
    /// by a quarter of the map's height rather than an eighth. The rest are physical constants of
    /// the renderer and carry over as they are.
    /// </summary>
    private static void WriteTerrainSettings(string dir, MapConfig cfg)
    {
        double tileFactor = 337.5 * cfg.ProvinceWidth / MapConfig.ReferenceProvinceWidth;

        ParadoxText.WriteNoBom(Path.Combine(dir, "settings.terrain"),
            $"""
             detail_blend_range = 0.25
             detail_tile_factor = {tileFactor.ToString("0.###", CultureInfo.InvariantCulture)}
             detail_tile_offset_x = 0
             detail_tile_offset_y = 0
             normal_height_scale = 0.8
             skirt_height_factor = 0.1
             normal_step_size = 1.6

             """);
    }

    /// <summary>
    /// Soften the colormap into the continuous tint CK3 expects, by blurring it across land.
    ///
    /// The colormap is sampled from terrain[], which is a *class index* — piecewise constant, one
    /// flat colour per class. Straight out of the lookup it is a poster: measured against vanilla,
    /// 833 distinct colours over the whole map where vanilla has 15,272, a third of all adjacent
    /// pixels exactly equal, and nearly five times as many hard luminance steps. Every terrain
    /// class boundary arrives as a full-strength tonal cliff with nothing anti-aliasing it, which
    /// is what reads in game as a stair-stepped seam running through otherwise uniform ground —
    /// the detail textures either side of it are the same, only the tint jumps.
    ///
    /// Blurred over land only. Letting sea bleed inland would put a halo along every shore, and
    /// the sea's own colormap sits under the water plane where nothing can see it anyway.
    /// </summary>
    private static void SmoothColormap(byte[] colormap, bool[] land, int width, int height, int radius)
    {
        int n = width * height;

        // Separable Gaussian, normalised. Radius is in this map's own pixels, so the softening is
        // the same fraction of a continent whatever size the map was generated at.
        int taps = radius * 2 + 1;
        var kernel = new float[taps];
        double sigma = Math.Max(0.5, radius / 2.0);
        double sum = 0;

        for (int i = 0; i < taps; i++)
        {
            double d = i - radius;
            kernel[i] = (float)Math.Exp(-(d * d) / (2 * sigma * sigma));
            sum += kernel[i];
        }
        for (int i = 0; i < taps; i++) kernel[i] /= (float)sum;

        var weight = new float[n];
        for (int i = 0; i < n; i++) weight[i] = land[i] ? 1f : 0f;

        var blurredWeight = (float[])weight.Clone();
        Blur(blurredWeight, width, height, kernel, radius);

        var channel = new float[n];

        // One channel at a time: three of these plus the weights live at once either way, and
        // holding all of them as separate blur targets is a quarter of a gigabyte on a large map.
        for (int c = 0; c < 3; c++)
        {
            for (int i = 0; i < n; i++) channel[i] = colormap[(long)i * 4 + c] * weight[i];
            Blur(channel, width, height, kernel, radius);

            for (int i = 0; i < n; i++)
            {
                if (!land[i] || blurredWeight[i] <= 1e-6f) continue;
                colormap[(long)i * 4 + c] =
                    (byte)Math.Clamp((int)Math.Round(channel[i] / blurredWeight[i]), 0, 255);
            }
        }
    }

    /// <summary>
    /// Pull the colormap down onto vanilla's tonal envelope: near-neutral, and barely varying.
    ///
    /// This is the difference that dwarfed every other one. Vanilla's colormap over land has a
    /// luminance mean of 128.5 with a standard deviation of 7.97 and a mean saturation of 0.045 —
    /// it is a faint grey wash that *tints* detail textures which already carry the colour. Ours
    /// was mean 100.3, deviation 40.7, saturation 0.370: five times the tonal range and eight times
    /// the saturation, painting the map's colour outright. At that amplitude every structure in the
    /// layer is loud, which is why boundaries in it stayed visible however smooth they were made.
    /// Vanilla could have hard edges here and they would be hard to see.
    ///
    /// Measured off the map being generated rather than hard-coded, so a map with a different
    /// biome mix lands on the same envelope instead of on whatever these constants suited once.
    /// </summary>
    private static void ToVanillaEnvelope(byte[] colormap, bool[] land, int width, int height)
    {
        int n = width * height;

        double sumL = 0, sumLL = 0, sumSat = 0;
        long count = 0;

        for (int i = 0; i < n; i++)
        {
            if (!land[i]) continue;
            long o = (long)i * 4;
            double b = colormap[o], g = colormap[o + 1], r = colormap[o + 2];

            double lum = (r + g + b) / 3.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));

            sumL += lum;
            sumLL += lum * lum;
            sumSat += max > 0 ? (max - min) / max : 0;
            count++;
        }

        if (count == 0) return;

        double mean = sumL / count;
        double spread = Math.Sqrt(Math.Max(0, sumLL / count - mean * mean));
        double saturation = sumSat / count;

        // Only ever compress. A map that already sits inside vanilla's envelope is left alone
        // rather than being stretched out to fill it.
        double kSat = saturation > 1e-6 ? Math.Min(1.0, ColormapTargetSaturation / saturation) : 1.0;
        double kLum = spread > 1e-6 ? Math.Min(1.0, ColormapTargetSpread / spread) : 1.0;

        for (int i = 0; i < n; i++)
        {
            if (!land[i]) continue;
            long o = (long)i * 4;
            double b = colormap[o], g = colormap[o + 1], r = colormap[o + 2];

            double lum = (r + g + b) / 3.0;

            // Toward grey first, then the surviving spread compressed and recentred.
            r = lum + (r - lum) * kSat;
            g = lum + (g - lum) * kSat;
            b = lum + (b - lum) * kSat;

            double target = ColormapTargetLuma + (lum - mean) * kLum;
            double shift = target - lum;

            colormap[o] = (byte)Math.Clamp((int)Math.Round(b + shift), 0, 255);
            colormap[o + 1] = (byte)Math.Clamp((int)Math.Round(g + shift), 0, 255);
            colormap[o + 2] = (byte)Math.Clamp((int)Math.Round(r + shift), 0, 255);
        }
    }

    /// <summary>Separable convolution with an odd, pre-normalised kernel. Edges clamp.</summary>
    private static void Blur(float[] data, int width, int height, float[] kernel, int radius)
    {
        var temp = new float[data.Length];

        Parallel.For(0, height, y =>
        {
            long row = (long)y * width;
            for (int x = 0; x < width; x++)
            {
                float acc = 0;
                for (int k = -radius; k <= radius; k++)
                    acc += data[row + Math.Clamp(x + k, 0, width - 1)] * kernel[k + radius];
                temp[row + x] = acc;
            }
        });

        Parallel.For(0, height, y =>
        {
            long row = (long)y * width;
            for (int x = 0; x < width; x++)
            {
                float acc = 0;
                for (int k = -radius; k <= radius; k++)
                    acc += temp[(long)Math.Clamp(y + k, 0, height - 1) * width + x] * kernel[k + radius];
                data[row + x] = acc;
            }
        });
    }

    /// <summary>
    /// Smoothstepped band falloff: 1 hard against the boundary, 0 at <paramref name="reach"/> and
    /// beyond. Clamped at both ends so a runner-up that is nowhere near simply contributes nothing.
    /// </summary>
    private static double Falloff(float edge, float reach)
    {
        double t = 1.0 - Math.Max(0f, edge) / reach;
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>Smoothstep on an already-clamped 0..1, so a fade has no corner at either end.</summary>
    private static double Smooth(double t) => t * t * (3.0 - 2.0 * t);

    /// <summary>
    /// Central-difference gradient magnitude at one heightmap pixel, in elevation units per pixel.
    ///
    /// <paramref name="span"/> is the half-width of the difference. At 1 this is the tightest
    /// stencil the grid allows, which is what a cliff wants — a sea cliff is a few pixels wide and
    /// a wider stencil averages it back into the shore. Ruggedness wants the opposite: it asks
    /// whether the ground under *one output texel* is broken, and an output texel covers several
    /// heightmap pixels, so measuring across one pixel there reports the heightmap's own noise
    /// rather than the landform. The result is divided by the span so both callers get the same
    /// units — elevation per pixel — and their percentile thresholds stay comparable.
    /// </summary>
    /// <summary>
    /// <see cref="Gradient"/> at a fractional heightmap position, interpolated between the four
    /// surrounding pixels. At a whole-pixel position it is exactly <see cref="Gradient"/>, so a map
    /// written at <see cref="DetailScale"/> 1 is unchanged; at 2 the rock and slope stone follow the
    /// ground between heightmap pixels instead of stepping once per pixel.
    /// </summary>
    private static double GradientAt(float[] elevation, int width, int height, double x, double y, int span)
    {
        int x0 = Math.Clamp((int)Math.Floor(x), 0, width - 1), y0 = Math.Clamp((int)Math.Floor(y), 0, height - 1);
        double fx = Math.Clamp(x - x0, 0, 1), fy = Math.Clamp(y - y0, 0, 1);
        float g00 = Gradient(elevation, width, height, x0, y0, span);
        if (fx == 0 && fy == 0) return g00;
        int x1 = Math.Min(width - 1, x0 + 1), y1 = Math.Min(height - 1, y0 + 1);
        double top = g00 + (Gradient(elevation, width, height, x1, y0, span) - g00) * fx;
        double g01 = Gradient(elevation, width, height, x0, y1, span);
        double bottom = g01 + (Gradient(elevation, width, height, x1, y1, span) - g01) * fx;
        return top + (bottom - top) * fy;
    }

    /// <summary>Elevation at a fractional heightmap position, bilinear; exact at whole pixels.</summary>
    private static double ElevationAt(float[] elevation, int width, int height, double x, double y)
    {
        int x0 = Math.Clamp((int)Math.Floor(x), 0, width - 1), y0 = Math.Clamp((int)Math.Floor(y), 0, height - 1);
        double fx = Math.Clamp(x - x0, 0, 1), fy = Math.Clamp(y - y0, 0, 1);
        float e00 = elevation[(long)y0 * width + x0];
        if (fx == 0 && fy == 0) return e00;
        int x1 = Math.Min(width - 1, x0 + 1), y1 = Math.Min(height - 1, y0 + 1);
        double top = e00 + (elevation[(long)y0 * width + x1] - e00) * fx;
        double e01 = elevation[(long)y1 * width + x0];
        double bottom = e01 + (elevation[(long)y1 * width + x1] - e01) * fx;
        return top + (bottom - top) * fy;
    }

    /// <summary>
    /// A boundary distance at a fractional province position, bilinear. Only used above
    /// <see cref="DetailScale"/> 1: there several output texels fall in one province pixel, and a
    /// nearest read would give the blend band the province grid's steps back.
    /// </summary>
    private static float DistanceAt(ushort[] field, int width, int height, double x, double y)
    {
        int x0 = Math.Clamp((int)Math.Floor(x), 0, width - 1), y0 = Math.Clamp((int)Math.Floor(y), 0, height - 1);
        int x1 = Math.Min(width - 1, x0 + 1), y1 = Math.Min(height - 1, y0 + 1);
        float fx = (float)Math.Clamp(x - x0, 0, 1), fy = (float)Math.Clamp(y - y0, 0, 1);
        float top = field[y0 * width + x0] + (field[y0 * width + x1] - field[y0 * width + x0]) * fx;
        float bottom = field[y1 * width + x0] + (field[y1 * width + x1] - field[y1 * width + x0]) * fx;
        return top + (bottom - top) * fy;
    }

    /// <summary>
    /// Detail texels per province pixel. The detail maps are what CK3 draws the ground's materials
    /// from, point-sampled, so every texel edge a material enters or leaves at is drawn as a step.
    /// On a small map the zoom ladder is scaled in (closest 40 units against vanilla's 70) and a
    /// texel of a 1:1 detail map shows ~1.75x the size of vanilla's — jungle-to-drylands edges, rock
    /// patches and snow read as blocks up close (user, 2026-09-29). Doubling halves the texel.
    /// Capped by width: a 9216 map doubled would be 18432, past D3D11's 16384 a side.
    /// </summary>
    public static int DetailScale(MapConfig cfg) => cfg.ProvinceWidth <= DetailDoubleMaxWidth ? 2 : 1;

    /// <summary>Widest province map that still gets double-resolution detail maps.</summary>
    private const int DetailDoubleMaxWidth = 4608;

    private static float Gradient(float[] elevation, int width, int height, int x, int y, int span = 1)
    {
        int xm = Math.Max(0, x - span), xp = Math.Min(width - 1, x + span);
        int ym = Math.Max(0, y - span), yp = Math.Min(height - 1, y + span);

        float dx = (elevation[(long)y * width + xp] - elevation[(long)y * width + xm]) / Math.Max(1, xp - xm);
        float dy = (elevation[(long)yp * width + x] - elevation[(long)ym * width + x]) / Math.Max(1, yp - ym);
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// Two gradient magnitudes off this map's own ground, at the given percentiles of whatever
    /// pixels <paramref name="sampled"/> admits.
    ///
    /// Percentiles rather than an absolute rise-over-run, for the reason the hill and mountain
    /// lines are percentiles: the raw elevation scale depends on how far the tectonic sim ran, so
    /// a fixed gradient marks a different fraction of every map.
    ///
    /// Sampled on a stride. A heightmap is 170 million pixels at vanilla size and a percentile does
    /// not need all of them, only an unbiased sample. One pass to find the range, one to bin it,
    /// both on the same stride so they see the same sample.
    /// </summary>
    private static (float Lo, float Hi) GradientPercentiles(float[] elevation, int width, int height,
        int span, Func<int, int, bool> sampled, double lo, double hi)
    {
        const int Stride = 4;
        const int Bins = 2048;

        int rows = (height + Stride - 1) / Stride;

        float max = 0;
        object gate = new();
        Parallel.For(0, rows, () => 0f, (row, _, localMax) =>
        {
            int y = row * Stride;
            for (int x = 0; x < width; x += Stride)
            {
                if (!sampled(x, y)) continue;
                float g = Gradient(elevation, width, height, x, y, span);
                if (g > localMax) localMax = g;
            }
            return localMax;
        }, localMax => { lock (gate) if (localMax > max) max = localMax; });

        if (max <= 0) return (float.MaxValue, float.MaxValue);

        var histogram = new long[Bins];
        double scale = (Bins - 1) / max;

        Parallel.For(0, rows, () => new long[Bins], (row, _, local) =>
        {
            int y = row * Stride;
            for (int x = 0; x < width; x += Stride)
            {
                if (!sampled(x, y)) continue;
                local[Math.Clamp((int)(Gradient(elevation, width, height, x, y, span) * scale), 0, Bins - 1)]++;
            }
            return local;
        }, local => { lock (gate) for (int b = 0; b < Bins; b++) histogram[b] += local[b]; });

        long total = 0;
        foreach (long n in histogram) total += n;
        if (total == 0) return (float.MaxValue, float.MaxValue);

        float Percentile(double fraction)
        {
            long target = (long)(total * Math.Clamp(fraction, 0, 1));
            long running = 0;
            for (int b = 0; b < Bins; b++)
            {
                running += histogram[b];
                if (running >= target) return (float)(b / scale);
            }
            return max;
        }

        return (Percentile(lo), Percentile(hi));
    }

    /// <summary>
    /// Where this map's land stops being smooth and where it is as broken as it gets: the two
    /// gradients the hill textures fade between.
    ///
    /// Over *all* land, unlike <see cref="CliffLines"/>, because this is applied everywhere rather
    /// than in a coastal band. The lower line sits above the median on purpose — half of any map's
    /// land is flat by construction and none of it should carry rock — and the upper one stops
    /// short of the very steepest so that ordinary hill country, not just mountain faces,
    /// saturates.
    /// </summary>
    private const double RuggedLoPercentile = 0.60;
    private const double RuggedHiPercentile = 0.92;

    /// <summary>Stencil of the slope measure behind lowland slope stone, in multiples of the
    /// rugged stencil. 3 matches a sigma-1.5 blur of the heightmap without storing one.</summary>
    private const int SlopeStoneSpan = 3;

    /// <summary>
    /// Height against the mean of two rings of eight neighbours, at <paramref name="inner"/> and
    /// <paramref name="outer"/> pixels: positive on a crest, negative in a hollow. A difference of
    /// two blurs, taken per pixel so no blurred copy of the heightmap is stored.
    /// </summary>
    private static float Ridge(float[] elevation, int width, int height, int x, int y, int inner, int outer)
    {
        float sum = 0;
        int n = 0;
        foreach (int r in (ReadOnlySpan<int>)[inner, outer])
        {
            int d = Math.Max(1, (int)Math.Round(r * 0.7071));
            ReadOnlySpan<(int, int)> ring = [(r, 0), (-r, 0), (0, r), (0, -r), (d, d), (d, -d), (-d, d), (-d, -d)];
            foreach (var (dx, dy) in ring)
            {
                int sx = Math.Clamp(x + dx, 0, width - 1), sy = Math.Clamp(y + dy, 0, height - 1);
                sum += elevation[(long)sy * width + sx];
                n++;
            }
        }
        return elevation[(long)y * width + x] - sum / n;
    }

    /// <summary>
    /// The ridge value a crest reaches on this map's high ground — the 85th percentile of the
    /// positive ones where <paramref name="sampled"/> admits — so ridge reads 0..1 on any relief.
    /// </summary>
    private static float RidgeFull(float[] elevation, int width, int height,
        Func<int, int, bool> sampled, int inner, int outer)
    {
        const int Stride = 4;
        var values = new List<float>();
        for (int y = 0; y < height; y += Stride)
            for (int x = 0; x < width; x += Stride)
            {
                if (!sampled(x, y)) continue;
                float r = Ridge(elevation, width, height, x, y, inner, outer);
                if (r > 0) values.Add(r);
            }
        if (values.Count == 0) return 0;
        values.Sort();
        return values[(int)(values.Count * 0.85)];
    }

    /// <summary>Two height percentiles of this map's land, sampled on a stride.</summary>
    private static (float Lo, float Hi) LandHeightPercentiles(float[] elevation, int width, int height,
        Func<int, int, bool> land, double lo, double hi)
    {
        const int Stride = 4;
        var values = new List<float>();
        for (int y = 0; y < height; y += Stride)
            for (int x = 0; x < width; x += Stride)
                if (land(x, y)) values.Add(elevation[(long)y * width + x]);
        if (values.Count == 0) return (float.MaxValue, float.MaxValue);
        values.Sort();
        return (values[(int)((values.Count - 1) * lo)], values[(int)((values.Count - 1) * hi)]);
    }

    /// <summary>
    /// Two gradient thresholds off this map's own coast: where cliff rock starts showing, and where
    /// it has taken the face over completely.
    ///
    /// Measured over the *coastal band only*, not over all land, because that band is the only
    /// place the result is applied. Taken over all land the share would be diluted by every inland
    /// mountain face — which is the steep ground on most maps — and the fraction actually landing
    /// on a shore would swing with how mountainous the interior happened to come out. Over the band
    /// itself the knob means what it says: this share of coastal ground reads as cliff.
    ///
    /// The tightest stencil the grid allows, because a sea cliff is a few pixels wide and a wider
    /// one averages it back into the shore.
    /// </summary>
    private static (float Start, float Full) CliffLines(float[] elevation, int width, int height,
        int sea, double share, byte[] coastDistance, int pWidth, int pHeight, int reach)
    {
        double toProvinceX = (double)pWidth / width;
        double toProvinceY = (double)pHeight / height;

        // Land, and inside the band the cliff can actually be drawn in. Both tests are needed:
        // coastDistance is province resolution, so its cell can read land while this particular
        // heightmap pixel inside it is under water.
        bool Sampled(int x, int y)
        {
            if (elevation[(long)y * width + x] <= sea) return false;

            int px = Math.Clamp((int)(x * toProvinceX), 0, pWidth - 1);
            int py = Math.Clamp((int)(y * toProvinceY), 0, pHeight - 1);
            byte d = coastDistance[(long)py * pWidth + px];
            return d >= 1 && d <= reach;
        }

        // The band the cliff fades in over. A single threshold would put a hard iso-gradient line
        // around every cliff, which is the same failure the biome band was built to avoid.
        return GradientPercentiles(elevation, width, height, 1, Sampled, 1.0 - share, 1.0 - share * 0.25);
    }

    /// <param name="riverWater">
    /// 1 on major-river water at province resolution, or null. Those pixels are
    /// <see cref="TerrainClass.Sea"/> like the sea, but a riverbank is not a sea cliff.
    /// </param>
    /// <param name="impassable">
    /// 1 on impassable land at province resolution, or null. Read only for the Arctic class, which
    /// is ice inside the walls and tundra outside them; see <see cref="PolarIce"/>. Null keeps the
    /// ice sheet everywhere.
    /// </param>
    /// <param name="streams">
    /// rivers.png's palette indices at province resolution, or null. Read for the green banks of
    /// streams through dry country.
    /// </param>
    /// <param name="valleys">The shape those banks take: <see cref="MapGen.StreamValleys.Spread"/>.</param>
    public static void WriteAll(string modDir, MapConfig cfg, TerrainClass[] terrain,
        KoppenClass[] climate, float[] elevation, ClimateField climateField, Rng rng, byte[]? riverWater = null,
        byte[]? impassable = null, byte[]? streams = null, float[]? valleys = null)
    {
        string dir = Path.Combine(modDir, "gfx", "map", "terrain");
        Directory.CreateDirectory(dir);

        WriteTerrainSettings(dir, cfg);

        // Output resolution — province-sized, which is what vanilla ships. This is not a quality
        // preference, it is a hard ceiling: D3D11 caps a Texture2D at 16384 px a side (the same
        // limit HeightmapPacker.MaxTextureSide already respects). At vanilla's 18432x9216
        // heightmap, emitting these at heightmap resolution makes CreateTexture2D fail with
        // E_INVALIDARG, CK3 keeps the null pixel buffer, and the loading screen dies on an access
        // violation. Half of 18432 is 9216, which clears it; the full size never will.
        // Small maps get more than province size — see DetailScale.
        int detailScale = DetailScale(cfg);
        int width = cfg.ProvinceWidth * detailScale, height = cfg.ProvinceHeight * detailScale;

        // The lattice terrain[] and climate[] are indexed on.
        int pWidth = cfg.ProvinceWidth, pHeight = cfg.ProvinceHeight;

        // The lattice elevation[] is indexed on. The painting below is authored in *heightmap*
        // pixels — the noise frequencies, the warp amplitudes and the blend radius are all tuned
        // against that grid — so each output pixel maps up into heightmap space rather than the
        // whole algorithm being retuned for a second coordinate space. Output resolution and
        // sampling resolution are now independent, which is the property that was missing.
        int hWidth = cfg.Width, hHeight = cfg.Height;
        double toHeightX = (double)hWidth / width;
        double toHeightY = (double)hHeight / height;

        int sea = cfg.Limits.SeaLevelUpper;
        int mountains = cfg.Limits.Mountains.Lower;

        // The same two fields the tree scatter and the steppe regimes read, so painted canopy and
        // planted canopy thin out together and a steppe regime covers the same ground in both.
        var canopyField = CanopyField.Create(cfg);
        var zoneField = ZoneField.Create(cfg);

        var nAField = new SimplexNoise(rng);
        var nBField = new SimplexNoise(rng);
        var nCField = new SimplexNoise(rng);
        var warpField = new SimplexNoise(rng);
        var broadWarp = new SimplexNoise(rng);
        var bandField = new SimplexNoise(rng);
        var interlockField = new SimplexNoise(rng);
        var shareField = new SimplexNoise(rng);
        var fineField = new SimplexNoise(rng);

        const int reference = MapConfig.ReferenceProvinceWidth;
        double fA = 45.0 / reference, fB = 110.0 / reference, fC = 260.0 / reference;

        // These constants are cycles-per-map-width expressed against a reference-width map, and
        // because the heightmap is always twice the province raster they work out to a fixed
        // 4608/K province pixels per cycle whatever size the map is: 102 px for fA, 42 for fB,
        // 18 for fC. Measured against vanilla, that is three to eight times too coarse. Vanilla's
        // dominant material changes between 8.7% of adjacent pixel pairs and a 32x32 window holds
        // four different ones; ours changed across 2.6% and held a median of *one*, which is to say
        // the ground was painted in large flat fields. Two flat fields meeting still read as a seam
        // however well the boundary between them is blended — a soft band between two flat colours
        // is still a band. Vanilla has no seams to soften because it has no flat fields.
        double fFine = MaterialJitterFrequency / reference;
        double fSpeck = fFine * SpeckScale;
        double fWarp = 20.0 / reference;
        double fBroad = 6.0 / reference;

        // Heightmap space -> province space, applied to the warped coordinates below.
        double scaleX = (double)pWidth / hWidth;
        double scaleY = (double)pHeight / hHeight;

        // How far a biome's materials bleed across its boundary, in *province* pixels, which is the
        // space the boundary field below is measured in. Scaled so the band is the same fraction of
        // a continent at every map size.
        float blendReach = (float)Math.Max(1.0, cfg.Scaled(cfg.TerrainBlendReach));

        // How wide a farmland edge is allowed to be. Narrow enough to read as a surveyed line,
        // but not zero: a one-texel step would alias into the same staircase every other fix in
        // this file exists to remove, because CK3 point-samples detail_index and cannot smooth a
        // hard index change. Two pixels of weight ramp keeps both materials present across the
        // seam, so the edge is crisp without being jagged.
        float fieldReach = (float)Math.Max(1.0, cfg.Scaled(FieldBlendReach));
        float shoreReach = (float)Math.Max(1.0, cfg.Scaled(ShoreBlendReach));
        float forestReach = (float)Math.Max(1.0, cfg.Scaled(ForestBlendReach));

        // How wide each climate family fades into the next, from how fast the climate changes.
        var (ecoReach, ecoW, ecoH) = EcotoneReach(climateField, pWidth, pHeight, blendReach);
        {
            // Over the whole grid, sea included, so a read rather than a calibration.
            var sorted = (float[])ecoReach.Clone();
            Array.Sort(sorted);
            Console.WriteLine($"  terrain: ecotone reach p10/p50/p90 {sorted[sorted.Length / 10]:F0}/" +
                $"{sorted[sorted.Length / 2]:F0}/{sorted[sorted.Length * 9 / 10]:F0} px (band {blendReach:F0})");
        }

        // The scale the band's own edge wanders at, and the scale it is dithered at. Deliberately
        // far apart: the first decides where one biome fingers into the next, which happens over
        // kilometres; the second is fine enough to break up the last few pixels so the outer edge
        // of the band is not itself a drawable contour.
        double bandFrequency = 170.0 / reference;
        double interlockFrequency = fA * 4;

        // Terrain and climate packed together, because the band has to be drawn wherever either
        // changes — see TerrainPalette.Label.
        var label = new byte[terrain.Length];
        Parallel.For(0, terrain.Length, i => label[i] = TerrainPalette.Label(terrain[i], climate[i]));

        var (boundaryDistance, boundaryOther, boundaryDistance2, boundaryOther2) =
            BoundaryField(label, pWidth, pHeight);

        // Within reach of a shore's blend band (sea, beach or major river), with room for the
        // band's own displacement. See where the warp is turned off for it, below.
        float shoreBandUnits = shoreReach * 1.5f * ChamferOrthogonal;
        bool InShoreBand(int p) =>
            (IsShore(boundaryOther[p]) && boundaryDistance[p] < shoreBandUnits)
            || (IsShore(boundaryOther2[p]) && boundaryDistance2[p] < shoreBandUnits);

        // Distance to open sea, rivers counted as land. A dry pixel whose shore band comes from a
        // major river and not from the sea draws no Sea palette at all: the river's water now runs
        // to its province border, and the shallow-water mud the band painted on the bank read as
        // a dark line following every river (user, 2026-12-10). Vanilla has next to no wet mud
        // above its waterline. Sea coasts keep their beach band.
        int riverBankReach = (int)Math.Ceiling(shoreReach * 1.5f) + 1;
        byte[]? seaDistance = null;
        if (riverWater is not null)
        {
            var notSea = new byte[terrain.Length];
            Parallel.For(0, terrain.Length,
                i => notSea[i] = terrain[i] != TerrainClass.Sea || riverWater[i] == 1 ? (byte)1 : (byte)0);
            seaDistance = TerrainClassifier.DistanceToWater(notSea, pWidth, pHeight, riverBankReach);
        }
        bool RiverBankOnly(int p) => seaDistance is not null && seaDistance[p] > riverBankReach;

        // Coastal cliffs, the one thing on this map that is a property of the *slope* rather than
        // of the height. Everything above resolves from a scalar elevation against a percentile,
        // which cannot tell a sea cliff from the beach at its foot — both sit at the shore and both
        // are below the hill line, so a shore that climbs two hundred metres in five pixels was
        // getting beach_02 at weight 160 painted straight up its face.
        double cliffShare = Math.Clamp(cfg.CliffSlopeShare, 0, 1);
        int cliffReach = Math.Max(1, (int)Math.Round(cfg.Scaled(cfg.CliffCoastReach)));

        // Distance to open water at province resolution, so the sea-cliff texture stays at the sea.
        // Built first because the gradient thresholds below are percentiles *of this band*.
        byte[]? coastDistance = null;
        float cliffStart = float.MaxValue, cliffFull = float.MaxValue;

        if (cliffShare > 0)
        {
            var shoreMask = new byte[terrain.Length];
            Parallel.For(0, terrain.Length,
                i => shoreMask[i] = terrain[i] != TerrainClass.Sea || riverWater?[i] == 1
                    ? (byte)1 : (byte)0);
            coastDistance = TerrainClassifier.DistanceToWater(shoreMask, pWidth, pHeight, cliffReach);

            (cliffStart, cliffFull) = CliffLines(elevation, hWidth, hHeight, sea, cliffShare,
                coastDistance, pWidth, pHeight, cliffReach);

            // No coastline steep enough to measure — an all-flat or all-water map.
            if (cliffStart >= float.MaxValue) coastDistance = null;
        }

        // How broken the ground is, as a gradient measured across the footprint of one output
        // texel. This is the signal the hill textures were missing: a terrain class is picked on an
        // elevation percentile, so a high tableland is classed Hills exactly like a broken ridge
        // is, and every gen_*_hills texture is roughly two thirds bare rock. Painted from elevation
        // alone that put a rockfield on ground the heightmap renders dead flat.
        //
        // Measured here rather than carried as a field: it is one extra Gradient call per output
        // texel against a full byte per heightmap pixel — 170 MB at vanilla size — and the cliff
        // path above already reads the heightmap this way in the same loop.
        int ruggedSpan = Math.Max(1, (int)Math.Round(Math.Min(toHeightX, toHeightY)));

        bool IsLand(int x, int y) => elevation[(long)y * hWidth + x] > sea;
        var (ruggedLo, ruggedHi) = GradientPercentiles(elevation, hWidth, hHeight, ruggedSpan,
            IsLand, RuggedLoPercentile, RuggedHiPercentile);

        float ruggedRange = Math.Max(1e-4f, ruggedHi - ruggedLo);
        bool hasRelief = ruggedLo < float.MaxValue;

        // The same measure across a wider stencil, for the slope stone lowland ground takes on.
        // Across one texel the gradient follows every rill the erosion cut, and stone painted from
        // it drew a web of lines on hillsides; a three-texel difference reads the valley walls and
        // ridges instead (checked against a sigma-1.5 blur of the heightmap: mean share error 0.030
        // against 0.066). One Gradient call either way, so no field is stored. Percentiles of its
        // own, since a wider stencil reads lower.
        int slopeSpan = ruggedSpan * SlopeStoneSpan;
        var (slopeLo, slopeHi) = hasRelief
            ? GradientPercentiles(elevation, hWidth, hHeight, slopeSpan,
                IsLand, RuggedLoPercentile, RuggedHiPercentile)
            : (float.MaxValue, float.MaxValue);
        float slopeRange = Math.Max(1e-4f, slopeHi - slopeLo);

        // Manual snow uses a height ramp; Auto uses the local summer temperature below. Both
        // keep the ridge shape — see TerrainPalette.RidgeSnow. It is height against two rings
        // of neighbours, a difference of two blurs taken without storing either, at roughly the
        // scale of the offline mock's sigma-2 minus sigma-8 (rings at ~3 and ~12 texels).
        int ridgeInner = Math.Max(1, (int)Math.Round(3 * toHeightX));
        int ridgeOuter = Math.Max(2, (int)Math.Round(12 * toHeightX));
        var snow = MountainSnow.FromConfig(cfg);
        double snowAmount = snow.Amount;
        var (peakLo, peakHi) = LandHeightPercentiles(elevation, hWidth, hHeight, IsLand,
            snow.Automatic ? 0.95 : snow.StartPercentile, snow.Automatic ? 0.993 : snow.FullPercentile);
        float peakRange = Math.Max(1e-4f, peakHi - peakLo);
        Console.WriteLine(snow.Automatic
            ? $"  mountain snow: Auto, amount {snowAmount:0.##}, summer {snow.SummerStartC:F1} to " +
              $"{snow.SummerFullC:F1} C, precipitation influence {snow.PrecipitationInfluence:P0}"
            : $"  mountain snow: Manual, amount {snowAmount:0.##}, land height percentiles " +
              $"{snow.StartPercentile:P1}–{snow.FullPercentile:P1} (elevation {peakLo:F1}–{peakHi:F1})");
        float ridgeFull = RidgeFull(elevation, hWidth, hHeight,
            (x, y) => elevation[(long)y * hWidth + x] >= peakLo, ridgeInner, ridgeOuter);

        Console.WriteLine(hasRelief
            ? $"  terrain: hill rock from gradient {ruggedLo:F2} (full at {ruggedHi:F2}), " +
              $"measured over {ruggedSpan} px"
            : "  terrain: no measurable relief; hill rock left at its smooth-ground weight");

        // Ice on the walled and ice-cap Arctic, tundra on the rest. Read off the interlock field at
        // offsets of its own: a new field would draw from rng.
        var polarIce = PolarIce.Create(terrain, impassable, climateField, pWidth, pHeight, cfg, interlockField);

        // Nearness to the floodplain strips, 0 on them and 1 past the warp's reach; null without any.
        var (bankCalm, calmW, calmH) = BankCalm(terrain, pWidth, pHeight, WarpReach * 2 * scaleX);

        var (bankCore, bankFringe) = StreamBanks(streams, valleys, terrain, pWidth, pHeight, cfg, interlockField);

        var used = new bool[256];
        object gate = new();

        {
            var index = new byte[(long)width * height * 4];
            var intensity = new byte[(long)width * height * 4];

            Parallel.For(0, height, () => new bool[256], (y, _, localUsed) =>
            {
                int srcY = height - 1 - y;
                long row = (long)y * width * 4;

                double hy = srcY * toHeightY;
                long elevRow = (long)Math.Clamp((int)hy, 0, hHeight - 1) * hWidth;

                for (int x = 0; x < width; x++)
                {
                    double hx = x * toHeightX;
                    double relief = ((detailScale > 1
                                        ? ElevationAt(elevation, hWidth, hHeight, hx, hy)
                                        : elevation[elevRow + Math.Clamp((int)hx, 0, hWidth - 1)]) - sea)
                                    / (double)Math.Max(1, mountains - sea);

                    // Multi-scale domain warping
                    double qx = warpField.Noise2D(hx * fWarp, hy * fWarp) * 14.0
                              + broadWarp.Noise2D(hx * fBroad, hy * fBroad) * 32.0;
                    double qy = warpField.Noise2D(hx * fWarp + 17.1, hy * fWarp - 11.3) * 14.0
                              + broadWarp.Noise2D(hx * fBroad + 23.4, hy * fBroad - 41.8) * 32.0;

                    // The warp would copy a riverbank strip onto ground tens of pixels behind it, a
                    // second strip running beside the first. Faded rather than switched off: an
                    // edge between warped and unwarped ground draws a seam of its own.
                    if (bankCalm is not null)
                    {
                        double calm = Smooth(Math.Clamp(Field.Sample(bankCalm, calmW, calmH,
                            Math.Clamp((float)(hx * scaleX / CalmCell - 0.5), 0, calmW - 1),
                            Math.Clamp((float)(hy * scaleY / CalmCell - 0.5), 0, calmH - 1)), 0, 1));
                        qx *= calm;
                        qy *= calm;
                    }

                    double wx = hx + qx;
                    double wy = hy + qy;

                    // srcY, not y: the image runs top-down and the map runs bottom-up, and these
                    // two fields are shared with the tree scatter, which works in map space. Sampling
                    // at the image row would mirror the canopy against the trees standing in it.
                    // Both fields are province-sized; divided back down when the detail maps are larger.
                    int fieldX = x / detailScale, fieldY = srcY / detailScale;
                    double canopyDensity = CanopyField.At(canopyField, fieldX, fieldY);
                    double zoneA = ZoneField.Primary(zoneField, fieldX, fieldY);
                    double zoneB = ZoneField.Secondary(zoneField, fieldX, fieldY);

                    double nA = Math.Clamp(Field.Fbm(nAField, wx * fA, wy * fA, 3) * 0.5 + 0.5, 0, 1);
                    double nB = Math.Clamp(Field.Fbm(nBField, wx * fB + 31.7, wy * fB - 19.3, 3) * 0.5 + 0.5, 0, 1);
                    double nC = Math.Clamp(Field.Fbm(nCField, wx * fC - 11.2, wy * fC + 43.1, 2) * 0.5 + 0.5, 0, 1);

                    // Added rather than mixed in, so the biome-scale trend these three carry is
                    // untouched and only wobbles about itself at texture scale. The wobble is what
                    // walks the selectors back and forth across the thresholds inside the palette,
                    // so which lowland pair, which accent and which hill rock a pixel draws changes
                    // every few pixels instead of every hundred. It reaches the *weights* as well
                    // as the choices, which is wanted: vanilla's ground is dithered at this scale
                    // too, and that dither is most of why its biome edges have nothing to draw.
                    // Both a smooth wobble and a per-pixel dither. The wobble keeps the biome-scale
                    // trend; the dither is what actually stipples slots 1 and 2, which come from
                    // LowlandPair(nA, nB). Lowering MaterialJitter alone settled the primary but
                    // starved those two — measured against Clausewitz's recompile, slot 1 fell to
                    // 16.8% against its 23.1% and slot 2 to 24.9% against its 35.0%, and the count
                    // of distinct index triples per 4x4 of land dropped with them. The smooth term
                    // cannot supply this: neighbouring pixels share a noise value almost exactly,
                    // and it is precisely the *disagreement* between neighbours that the shader's
                    // index-matching accumulation needs.
                    nA = Math.Clamp(nA + Field.Fbm(fineField, wx * fFine + 5.5, wy * fFine - 3.1, 2) * MaterialJitter
                                       + (Dither(x, srcY, 1) - 0.5) * MidDither, 0, 1);
                    nB = Math.Clamp(nB + Field.Fbm(fineField, wx * fFine - 61.7, wy * fFine + 44.9, 2) * MaterialJitter
                                       + (Dither(x, srcY, 2) - 0.5) * MidDither, 0, 1);

                    // nC is the *tail* selector — it picks the accent and the hill rock, which land
                    // in slots 2 and 3 — and it is dithered per pixel rather than over a noise field
                    // like the two above. Measured against a detail_index Clausewitz recompiled from
                    // our own masks, its fourth slot changes across 41.5% of adjacent land pixel
                    // pairs where ours changed across 14.4%: it lays a stable primary under a
                    // heavily stippled tail. That stipple is not decoration. The terrain shader
                    // reads detail_index with a point sampler and accumulates each neighbouring
                    // texel's mask weight only into slots whose *material index matches*, so
                    // neighbours that share no tail index contribute nothing to each other and the
                    // transition between them is a hard switch at texel resolution — which is the
                    // staircase. A tail that changes every pixel keeps enough indices shared
                    // between neighbours for the accumulation to average out instead.
                    nC = Math.Clamp(nC + (Dither(x, srcY, 3) - 0.5) * TailDither, 0, 1);

                    // The speck selector: the finest scale the palette sees, a few units across,
                    // for materials vanilla scatters as specks rather than patches (steppe_bushes
                    // through open northern ground). Read off the jitter field at its own offset
                    // and frequency rather than from a new field, because a new SimplexNoise would
                    // draw from rng and move every field created after it on every map.
                    double speck = Math.Clamp(
                        Field.Fbm(fineField, wx * fSpeck + 113.9, wy * fSpeck - 71.3, 2) * 0.5 + 0.5, 0, 1);

                    // The warped coordinate decides which ground this pixel is standing on, so the
                    // class boundary itself is ragged at material scale before the band is drawn.
                    int sx = Math.Clamp((int)Math.Round(wx * scaleX), 0, pWidth - 1);
                    int sy = Math.Clamp((int)Math.Round(wy * scaleY), 0, pHeight - 1);
                    int pSrc = sy * pWidth + sx;

                    // Except at the shore. The warp reaches ~45 px, so it was carrying the Sea label
                    // (shallow-water mud) that far onto dry land and scattering a two-pixel beach
                    // into blobs. The old full-width band hid that as a half-strength smear; the
                    // short shore band would draw it as solid mud. Water and sand are decided where
                    // the pixel actually is, and the warp only moves boundaries between land kinds.
                    int pHere = Math.Clamp((int)Math.Round(hy * scaleY), 0, pHeight - 1) * pWidth
                              + Math.Clamp((int)Math.Round(hx * scaleX), 0, pWidth - 1);

                    // Where pSrc sits in province space, unrounded, for the band distance.
                    double srcPx = wx * scaleX, srcPy = wy * scaleY;
                    // Nor may the warp carry the shore *band*. A dry pixel whose warped point lands
                    // a pixel or two from a river took that point's distance to the water, and drew
                    // the full shallow-water mud of the bank there: the river's rim, copied onto dry
                    // ground tens of pixels away along the same contour (user screenshot 2026-12-10,
                    // test2). The margin covers the band's own ragged displacement.
                    if (IsShore(label[pSrc]) || IsShore(label[pHere])
                        || InShoreBand(pSrc) || InShoreBand(pHere))
                    {
                        pSrc = pHere;
                        srcPx = hx * scaleX;
                        srcPy = hy * scaleY;
                    }

                    // Sampled at the pixel's own coordinate, not the warped one: the warp decides
                    // which ground this pixel is standing on, but how broken that ground is has to
                    // be read where the pixel actually is or the rock lands beside the slope
                    // instead of on it — the same reason the cliff test below is unwarped.
                    double rugged = hasRelief
                        ? Smooth(Math.Clamp(((detailScale > 1
                            ? GradientAt(elevation, hWidth, hHeight, hx, hy, ruggedSpan)
                            : Gradient(elevation, hWidth, hHeight,
                                Math.Clamp((int)hx, 0, hWidth - 1),
                                Math.Clamp((int)hy, 0, hHeight - 1), ruggedSpan)) - ruggedLo)
                            / ruggedRange, 0, 1))
                        : 0.0;

                    double slope = slopeLo < float.MaxValue
                        ? Smooth(Math.Clamp(((detailScale > 1
                            ? GradientAt(elevation, hWidth, hHeight, hx, hy, slopeSpan)
                            : Gradient(elevation, hWidth, hHeight,
                                Math.Clamp((int)hx, 0, hWidth - 1),
                                Math.Clamp((int)hy, 0, hHeight - 1), slopeSpan)) - slopeLo)
                            / slopeRange, 0, 1))
                        : 0.0;

                    int ex = Math.Clamp((int)hx, 0, hWidth - 1), ey = Math.Clamp((int)hy, 0, hHeight - 1);
                    float here = elevation[(long)ey * hWidth + ex];
                    double peak = Math.Clamp((here - peakLo) / peakRange, 0, 1);
                    // Sample the physical field at the unwarped position, like elevation. The
                    // reconciled biome family still chooses rock, but cannot veto a cold summit.
                    double snowStrength = -1;
                    if (snow.Automatic)
                    {
                        float cx = (float)(hx * climateField.Width / hWidth);
                        float cy = (float)(hy * climateField.Height / hHeight);
                        // This pixel's own height, not the blurred relief the climate was run on:
                        // otherwise every summit is averaged with its valleys and no temperate
                        // range is ever cold enough to hold snow.
                        //
                        // Temperature alone still left temperate ranges with flecks (the tallest
                        // summit is only PeakElevationMetres, ~4 km, so their tops sit just above
                        // freezing), so the height ramp stays and summer warmth only fades it out:
                        // full on a summit whose warm month is cool, gone where it is hot.
                        double summitWarm = climateField.SummitWarmC(cx, cy, here);
                        peak = Math.Max(snow.TemperaturePeak(summitWarm), peak * snow.HeightGate(summitWarm));
                        snowStrength = snow.MoistureStrength(Field.Sample(climateField.AnnualMm,
                            climateField.Width, climateField.Height, cx, cy));
                    }
                    double ridge = peak > 0 && ridgeFull > 0
                        ? Math.Clamp(Ridge(elevation, hWidth, hHeight, ex, ey, ridgeInner, ridgeOuter)
                            / ridgeFull, 0, 1)
                        : 0.0;

                    byte self = label[pSrc];

                    // Dry ground the province map calls sea — the sliver where a province coast and
                    // the heightmap's disagree, and a river province's banks — takes the nearest
                    // land's ground. The Sea palette is shallow-water mud; vanilla has none of it
                    // above the waterline, and ours was a dark rim on 11% of the first two units.
                    if (relief > 0 && TerrainPalette.TerrainOf(self) == TerrainClass.Sea &&
                        TerrainPalette.TerrainOf(boundaryOther[pSrc]) != TerrainClass.Sea)
                        self = boundaryOther[pSrc];

                    double ice = polarIce?.At(srcPx, srcPy) ?? 1.0;

                    var blend = TerrainPalette.For(TerrainPalette.TerrainOf(self),
                        TerrainPalette.ClimateFromLabel(self), relief, nA, nB, nC,
                        canopyDensity, zoneA, zoneB, rugged, slope, peak, ridge, snowAmount, snowStrength, speck, ice);

                    // Distance from here to the nearest ground of a different class, measured
                    // inside its own region. A smooth function of a real distance is what makes a
                    // transition read as a gradient.
                    //
                    // This replaces a stencil that sampled four fixed cardinal probes at one reach
                    // and averaged them. Five probes yield a handful of possible mix strengths, so
                    // every transition was a staircase, the probes all flipped along the same
                    // contour, and with no runner-up fade below the fourth material swapped for the
                    // fifth on a clean line — which is what made biome edges read as hard seams and
                    // made a cultivated province look like a decal.
                    // Fields are surveyed, not grown. Every other boundary on the map is a
                    // gradual thing and is drawn as one, but a farmland edge is a property line —
                    // it should sit on the county boundary and read as a straight break in the
                    // ground, the way it does from the air. So it gets a band a couple of pixels
                    // wide instead of the biome band, and skips the noise that deliberately makes
                    // every other boundary wander off its true line.
                    bool fieldEdge =
                        TerrainPalette.TerrainOf(self) == TerrainClass.Farmlands ||
                        TerrainPalette.TerrainOf(boundaryOther[pSrc]) == TerrainClass.Farmlands;

                    // The shore gets a short band too. Sea's palette is shallow-water mud and sand,
                    // and at the biome band's full width it was being spread up to half strength
                    // over ~40 px of dry land from every coast and every major river, which read
                    // as a dirt ribbon. Per neighbour, because a pixel near both a coast and a
                    // biome edge should still get the biome's full band.
                    bool shoreSelf = IsShore(self);
                    bool forestSelf = IsForest(self);
                    float eco = Field.Sample(ecoReach, ecoW, ecoH,
                        Math.Clamp((float)(srcPx * ecoW / pWidth - 0.5), 0, ecoW - 1),
                        Math.Clamp((float)(srcPy * ecoH / pHeight - 0.5), 0, ecoH - 1));
                    float reach = fieldEdge ? fieldReach
                        : shoreSelf || IsShore(boundaryOther[pSrc]) ? shoreReach
                        : forestSelf != IsForest(boundaryOther[pSrc]) ? forestReach : blendReach;
                    float reach2 = fieldEdge ? fieldReach
                        : shoreSelf || IsShore(boundaryOther2[pSrc]) ? shoreReach
                        : forestSelf != IsForest(boundaryOther2[pSrc]) ? forestReach : blendReach;

                    // No river mud on a dry bank; see RiverBankOnly.
                    if (!shoreSelf && RiverBankOnly(pSrc))
                    {
                        if (TerrainPalette.TerrainOf(boundaryOther[pSrc]) == TerrainClass.Sea) reach = 0;
                        if (TerrainPalette.TerrainOf(boundaryOther2[pSrc]) == TerrainClass.Sea) reach2 = 0;
                    }

                    // Ecotone: the climate fades across the *ground*, whatever class edge it happens
                    // to change on. This pixel's own class, painted in the neighbour's family, is
                    // mixed in over a band as wide as the climate is slow — so a forest running into
                    // a steppe keeps its crisp edge, but its floor and its hills have already been
                    // drying toward steppe for a hundred pixels.
                    //
                    // A smooth share, not interfingered patches: patches were tried (2026-10-05) and
                    // read as leopard spots, or as camo over broken hills.
                    //
                    // Decided here, merged after the biome band below: the two share the band's
                    // ceiling of a half — see ecoTake there.
                    TerrainPalette.Blend ecoShifted = default;
                    double ecoTake = 0;
                    if (!fieldEdge && !shoreSelf)
                    {
                        // The nearest label of another *family*: the nearest label outright may be
                        // the same climate's hills, with the steppe a few pixels behind it.
                        var selfFamily = TerrainPalette.PaintedFamilyOf(self);
                        byte other = boundaryOther[pSrc];
                        var dist = boundaryDistance;
                        if (TerrainPalette.PaintedFamilyOf(other) == selfFamily || IsShore(other))
                        {
                            other = boundaryOther2[pSrc];
                            dist = boundaryDistance2;
                        }
                        var otherFamily = TerrainPalette.PaintedFamilyOf(other);
                        float ecoEdge = (detailScale > 1
                            ? DistanceAt(dist, pWidth, pHeight, srcPx, srcPy)
                            : dist[pSrc]) * (1f / ChamferOrthogonal);
                        if (selfFamily != otherFamily && !IsShore(other) && ecoEdge < eco * 1.4f)
                        {
                            double ragged = Field.Fbm(bandField, sx * bandFrequency, sy * bandFrequency, 4);
                            ecoEdge += (float)(ragged * 0.35) * eco;
                            double te = Falloff(ecoEdge, eco);
                            if (te > 0)
                            {
                                var ground = TerrainPalette.EcotoneGround(TerrainPalette.TerrainOf(self));
                                ecoShifted = TerrainPalette.For(ground, otherFamily, relief, nA, nB, nC,
                                    canopyDensity, zoneA, zoneB, rugged, slope, peak, ridge, snowAmount, snowStrength, speck, ice);
                                ecoTake = Math.Min(0.5, 0.5 * te *
                                    (0.78 + 0.44 * shareField.Unit(sx * fB + 41.3, sy * fB - 9.9)));
                            }
                        }
                    }

                    double bandShare = 0;
                    float edge = (detailScale > 1
                        ? DistanceAt(boundaryDistance, pWidth, pHeight, srcPx, srcPy)
                        : boundaryDistance[pSrc]) * (1f / ChamferOrthogonal);
                    if (edge < Math.Max(reach, reach2))
                    {
                        // Push the band in and out along its length so it is not a uniform ribbon.
                        // Several octaves rather than one: a single frequency displaces the edge in
                        // smooth lobes a few hundred pixels across, which the eye reads as a blotch.
                        // Stacked octaves give it fingers at every scale.
                        float displace = 0f;
                        if (!fieldEdge)
                        {
                            double ragged = Field.Fbm(bandField, sx * bandFrequency, sy * bandFrequency, 4);
                            displace += (float)(ragged * 0.35);

                        // And a fine dither on top, at texture scale, so the outer edge of the band
                        // is not itself a clean iso-line along which every material switches on at
                        // once.
                            double interlock = Field.Fbm(interlockField,
                                sx * interlockFrequency, sy * interlockFrequency, 2);
                            displace += (float)(interlock * 0.14);
                        }

                        // The displacement is a share of each band's own reach, so a short shore
                        // band wanders in proportion rather than by the biome band's 15 px.
                        edge += displace * reach;

                        // The runner-up rides the same displacement as the winner. Displacing
                        // them independently would put a step back in: the two would cross at a
                        // different place than their true distances say, and the crossing is
                        // the whole thing being smoothed here.
                        float edge2 = (detailScale > 1
                            ? DistanceAt(boundaryDistance2, pWidth, pHeight, srcPx, srcPy)
                            : boundaryDistance2[pSrc]) * (1f / ChamferOrthogonal)
                                    + displace * reach2;

                        if (edge < reach || edge2 < reach2)
                        {
                            double t1 = reach > 0 ? Falloff(edge, reach) : 0;
                            double t2 = reach2 > 0 ? Falloff(edge2, reach2) : 0;
                            double sum = t1 + t2;

                            if (sum > 0)
                            {
                                // Band strength is still the nearest label's alone, so the band is
                                // exactly as wide and as strong as it was. Only the split between
                                // the two neighbours is new.
                                double t = Math.Max(t1, t2);

                                // Half at the boundary itself, falling to nothing at the far edge of
                                // the band. Half is the ceiling on purpose: at an even split the two
                                // sides are symmetric, so the seam disappears rather than reversing
                                // across one pixel.
                                // Clamped, because the jitter below could push it past the half it
                                // is capped at. Unit returns 0..1, so the multiplier ran 0.78 to
                                // 1.22 and the share reached 0.61 — and above a half the
                                // neighbour's palette outweighs this pixel's own, so the dominant
                                // material reverses on *both* sides of the line and back again.
                                // That is the seam the ceiling exists to prevent, and it had been
                                // firing wherever this noise field happened to run high.
                                double share = Math.Min(0.5, 0.5 * t * (0.78 + 0.44 *
                                    shareField.Unit(sx * fB - 88.2, sy * fB + 5.6)));
                                bandShare = share;

                                // Merge is a two-way lerp, so folding in two neighbours in sequence
                                // needs the first one's share pre-divided by what the second will
                                // take off it. Solving Merge(Merge(self, n1, a), n2, b) for the
                                // intended (1-share)*self + share*(f1*n1 + f2*n2) gives these.
                                double f2 = t2 / sum;
                                double b = share * f2;
                                double a = share * (t1 / sum) / Math.Max(1e-6, 1.0 - b);

                                byte winner = boundaryOther[pSrc];
                                var neighbour = TerrainPalette.For(TerrainPalette.TerrainOf(winner),
                                    TerrainPalette.ClimateFromLabel(winner), relief, nA, nB, nC,
                                    canopyDensity, zoneA, zoneB, rugged, slope, peak, ridge, snowAmount, snowStrength, speck, ice);

                                blend = TerrainPalette.Merge(blend, neighbour, a);

                                if (b > 0.002)
                                {
                                    byte second = boundaryOther2[pSrc];
                                    var runnerUp = TerrainPalette.For(
                                        TerrainPalette.TerrainOf(second),
                                        TerrainPalette.ClimateFromLabel(second), relief, nA, nB, nC,
                                        canopyDensity, zoneA, zoneB, rugged, slope, peak, ridge, snowAmount, snowStrength, speck, ice);

                                    blend = TerrainPalette.Merge(blend, runnerUp, b);
                                }
                            }
                        }
                    }

                    // The ecotone takes only what the band leaves of the half. Stacked at full
                    // strength, the two gave the neighbour up to three quarters of a pixel near the
                    // edge, and the 4-slot cut then kept whichever neighbour materials happened to
                    // be concentrated: a test2 desert (2026-12-11) drew its sand as a thin ghost line
                    // 12-16 px outside its own edge, with steppe-coloured ground between, all the
                    // way round — and the same at every family edge. Keeping self at half or more
                    // is the rule the band's own ceiling exists for.
                    if (ecoTake > 0)
                    {
                        double room = 1.0 - 0.5 / Math.Max(1e-6, 1.0 - bandShare);
                        double take = Math.Min(ecoTake, Math.Max(0, room));
                        if (take > 0.002) blend = TerrainPalette.Merge(blend, ecoShifted, take);
                    }

                    // Green banks on the streams of dry country. Read where the pixel is, not where
                    // the warp puts it: the water is drawn on the map's own course.
                    if (bankFringe is not null && bankFringe[pHere] > 0)
                    {
                        float bx = Math.Clamp((float)(hx * scaleX), 0, pWidth - 1);
                        float by = Math.Clamp((float)(hy * scaleY), 0, pHeight - 1);
                        double fringe = Field.Sample(bankFringe, pWidth, pHeight, bx, by);
                        double core = Field.Sample(bankCore!, pWidth, pHeight, bx, by);
                        if (fringe > 0.02) blend = TerrainPalette.Merge(blend, TerrainPalette.StreamFringe(), fringe);
                        if (core > 0.02) blend = TerrainPalette.Merge(blend, TerrainPalette.StreamBank(nB, nC), core);
                    }

                    // The gradient is read at the *unwarped* position on purpose. Everything else
                    // in this loop samples through the warp, which is what makes a class boundary
                    // ragged at material scale — but a cliff has to be painted where the ground
                    // actually falls away, not where the warp says it does, or the rock sits beside
                    // the face instead of on it. The warp still shows: which climate's cliff gets
                    // drawn comes from the warped label below.
                    if (coastDistance is not null)
                    {
                        byte coast = coastDistance[pSrc];
                        if (coast >= 1 && coast <= cliffReach)
                        {
                            float g = detailScale > 1
                                ? (float)GradientAt(elevation, hWidth, hHeight, hx, hy, 1)
                                : Gradient(elevation, hWidth, hHeight,
                                    Math.Clamp((int)hx, 0, hWidth - 1),
                                    Math.Clamp((int)hy, 0, hHeight - 1));

                            if (g > cliffStart)
                            {
                                double steep = Math.Clamp(
                                    (g - cliffStart) / Math.Max(1e-4f, cliffFull - cliffStart), 0, 1);
                                steep = steep * steep * (3.0 - 2.0 * steep);

                                // Fades out with distance from the water, so the cliff top runs
                                // back into ordinary hill rock rather than ending on a ring.
                                double inland = 1.0 - (coast - 1.0) / Math.Max(1, cliffReach - 1);

                                // Never the whole pixel: the face keeps a little of the biome it
                                // cuts through, which is what stops a cliff line reading as a decal
                                // laid over the coast.
                                double share = steep * inland * 0.92;
                                if (share > 0.02)
                                {
                                    var rock = TerrainPalette.CliffFace(
                                        TerrainPalette.ClimateFromLabel(self), nA, nC);
                                    blend = TerrainPalette.Merge(blend, rock, share);
                                }
                            }
                        }
                    }

                    long o = row + x * 4;

                    // CK3 does not renormalise what it is given. Vanilla's detail_intensity.tga
                    // sums to exactly 255 on every pixel of the map without a single exception —
                    // the shader reads the four weights as a partition of the pixel, so a total
                    // that is not 255 over- or under-drives the whole blend, the summed normal
                    // included. The palette entries are authored as relative strengths and nothing
                    // was making them add up.
                    // Sharpen and normalise in one step — the contrast curve must be applied once
                    // and only once — then drop the layers too faint to be worth a slot and
                    // normalise again, so what they were carrying goes back to the ones that stayed.
                    blend = TerrainPalette.Normalized(blend, MaterialContrast);
                    blend = TerrainPalette.Pruned(blend, MaterialFloor);

                    // Unused slots keep the 255 sentinel, which is what vanilla writes: measured on
                    // its own detail_index, a zero-weight slot carries 255 on 60-87% of pixels and
                    // a slot carrying any weight carries 255 on none of them, out of 102 material
                    // indices spanning 3 to 104. An earlier revision of this filled unused slots
                    // with the dominant material on the belief that 255 was undefined; it is not,
                    // it is the sentinel, and a real index in a dead slot is at best a texture
                    // fetch the shader had been told it could skip.
                    index[o + 2] = blend.M0;
                    index[o + 1] = blend.M1;
                    index[o + 0] = blend.M2;
                    index[o + 3] = blend.M3;

                    intensity[o + 2] = blend.W0;
                    intensity[o + 1] = blend.W1;
                    intensity[o + 0] = blend.W2;
                    intensity[o + 3] = blend.W3;

                    if (blend.W0 > 0) localUsed[blend.M0] = true;
                    if (blend.W1 > 0) localUsed[blend.M1] = true;
                    if (blend.W2 > 0) localUsed[blend.M2] = true;
                    if (blend.W3 > 0) localUsed[blend.M3] = true;
                }
                return localUsed;
            }, localUsed => { lock (gate) for (int i = 0; i < 256; i++) if (localUsed[i]) used[i] = true; });

            Core.Stage.Detail("  · reconcile + scatter", () =>
            {
                for (int pass = 0; pass < ReconcilePasses; pass++)
                    Reconcile(index, intensity, width, height);
                ScatterWeights(index, intensity, width, height, 0.3);

                // Last, so nothing after it can take a lead-in back out.
                var (needed, placed, capped) = LeadIn(index, intensity, width, height);
                Console.WriteLine($"  terrain: lead-in placed {placed:N0} of {needed:N0} missing forward materials, " +
                    $"{capped:N0} entering texels capped instead");
            });

            Core.Stage.Detail("  · detail tga encode", () =>
            {
                WriteTga(Path.Combine(dir, "detail_index.tga"), width, height, index);
                WriteTga(Path.Combine(dir, "detail_intensity.tga"), width, height, intensity);
            });
        }

        used[TerrainPalette.Unused] = false;
        UsedMaterials = used;

        int distinct = used.Count(u => u);
        Console.WriteLine($"  terrain: detail_index + detail_intensity {width}x{height}, " +
                          $"{distinct} materials blended, band {blendReach:F0} px");

        Console.WriteLine(coastDistance is null
            ? "  terrain: coastal cliffs off"
            : $"  terrain: coastal cliffs from gradient {cliffStart:F1} (full at {cliffFull:F1}), " +
              $"within {cliffReach} px of water");

        // colormap.dds — always province-sized: CK3 samples it bilinearly, so it has no texel
        // steps to hide, and GroundColor reads the province-sized terrain raster per pixel.
        {
            int cw = pWidth, ch = pHeight;
            double cToHeightX = (double)hWidth / cw, cToHeightY = (double)hHeight / ch;
            var colormap = new byte[(long)cw * ch * 4];
            var colormapLand = new bool[(long)cw * ch];

            Parallel.For(0, ch, y =>
            {
                long row = (long)y * cw * 4;

                double hy = y * cToHeightY;
                long elevRow = (long)Math.Clamp((int)hy, 0, hHeight - 1) * hWidth;

                for (int x = 0; x < cw; x++)
                {
                    double hx = x * cToHeightX;

                    // Sampled straight, not bilinearly. The bilinear this replaces could never do
                    // anything: gx worked out to hx * (pWidth / hWidth) with hx = x * (hWidth /
                    // width) and pWidth == width, so gx == x exactly, fx == 0, and all four corner
                    // samples collapsed onto c00 on every pixel of every map. The smoothing it was
                    // meant to provide happens in SmoothColormap below, where it can span more
                    // than the one pixel a bilinear tap reaches anyway.
                    float elev = elevation[elevRow + Math.Clamp((int)hx, 0, hWidth - 1)];
                    double relief = (elev - sea) / (double)Math.Max(1, mountains - sea);
                    double nC = Selector(nCField, hx * fC - 7.3, hy * fC + 29.4);

                    var c = GroundColor(terrain[y * pWidth + x], relief, nC);

                    long o = row + x * 4;
                    colormap[o] = c.B;
                    colormap[o + 1] = c.G;
                    colormap[o + 2] = c.R;
                    colormap[o + 3] = 255;

                    colormapLand[(long)y * cw + x] = elev > sea;
                }
            });

            int softening = Math.Max(1, (int)Math.Round(cfg.Scaled(ColormapSoftening)));
            Core.Stage.Detail("  · colormap smooth",
                () => SmoothColormap(colormap, colormapLand, cw, ch, softening));
            ToVanillaEnvelope(colormap, colormapLand, cw, ch);

            Core.Stage.Detail("  · colormap encode",
                () => DdsWriter.WriteCompressed(Path.Combine(dir, "colormap.dds"), cw, ch, colormap,
                    alpha: true, mips: true));
        }

        // No flat map here. This used to render a flat parchment — sea one shade, land another —
        // into gfx/map/terrain/flat_maps, and FlatmapWriter overwrote both files with the
        // illuminated version a few phases later, every run. Eighty megabytes written to be
        // discarded, and worse than wasted: BookmarkWriter reads flatmap.dds back off disk for the
        // bookmark background, so the two writers racing over one path is a correctness hazard the
        // moment anything here stops being strictly sequential. FlatmapWriter owns the file.

        Console.WriteLine($"  terrain: colormap {pWidth}x{pHeight}");
    }

    private static double Selector(SimplexNoise field, double x, double y)
        => Math.Clamp(Field.Fbm(field, x, y, 3) * 0.75 + 0.5, 0, 1);

    private static (byte R, byte G, byte B) GroundColor(TerrainClass t, double relief, double n)
    {
        var (r, g, b) = t switch
        {
            TerrainClass.Sea => (58, 74, 82),
            TerrainClass.Beach => (198, 186, 148),
            TerrainClass.Plains => (94, 112, 62),
            TerrainClass.Farmlands => (110, 118, 58),
            TerrainClass.Steppe => (146, 140, 86),
            TerrainClass.Drylands => (168, 146, 96),
            TerrainClass.Desert => (198, 176, 128),
            TerrainClass.Jungle => (62, 96, 46),
            TerrainClass.Forest => (68, 90, 50),
            TerrainClass.Taiga => (78, 94, 68),
            TerrainClass.Wetlands => (92, 110, 84),
            TerrainClass.Floodplains => (120, 128, 74),
            TerrainClass.Hills => (108, 112, 74),
            TerrainClass.Mountains => (122, 114, 104),
            TerrainClass.DesertMountains => (156, 132, 100),
            TerrainClass.Oasis => (86, 122, 70),
            TerrainClass.Arctic => (232, 236, 240),
            _ => (94, 112, 62),
        };

        double shade = 1.0 - Math.Clamp(relief, 0, 1) * 0.12 + (n - 0.5) * 0.08;
        return ((byte)Math.Clamp(r * shade, 0, 255),
                (byte)Math.Clamp(g * shade, 0, 255),
                (byte)Math.Clamp(b * shade, 0, 255));
    }

    private static void WriteTga(string path, int width, int height, byte[] bgra)
    {
        var header = new byte[18];
        header[2] = 2;
        header[12] = (byte)(width & 0xFF);
        header[13] = (byte)(width >> 8);
        header[14] = (byte)(height & 0xFF);
        header[15] = (byte)(height >> 8);
        header[16] = 32;
        header[17] = 0x08;

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        stream.Write(header);
        stream.Write(bgra);
    }
}
