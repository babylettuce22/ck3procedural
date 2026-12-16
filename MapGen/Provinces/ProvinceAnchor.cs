using Ck3MapGen.Config;

namespace Ck3MapGen.MapGen;

/// <summary>
/// Picks the point in each province where its holding, army and siege models should stand.
///
/// The locators used to sit on the province's Dijkstra seed, which is simply wherever the
/// partitioner happened to drop a point before growing the province around it. Nothing makes that
/// spot representative: it is as likely to be a pixel from the coastline as the middle, so castles
/// ended up half in the sea and armies mustered on cliff faces. The province's centroid is no
/// better on its own, because a province bent around a bay has a centroid in the water.
///
/// So the anchor is chosen in two stages. First a distance-to-edge transform finds how deep inside
/// its own province every pixel is, and only pixels in the deepest fraction of that province stay
/// in the running — which is what keeps a model off the shoreline whatever shape the province is.
/// Among those, the flattest ground wins, with nearness to the centroid breaking ties, so the
/// model stands on level ground near the middle rather than on the side of a mountain. Ground
/// steeper than <see cref="MapConfig.LocatorMaxSlope"/> is only taken when the province has
/// nothing gentler: failing the core, the search widens outward before it settles for a slope.
///
/// A province needs two anchors, not one: the holding stands at <see cref="Anchors.Holding"/> and
/// anything sharing the province with it needs somewhere else to be. See
/// <see cref="Anchors.Special"/>.
/// </summary>
public static class ProvinceAnchor
{
    /// <summary>
    /// The anchor points for one map, per province label, in province-map pixels.
    /// </summary>
    /// <param name="Holding">Where the holding, armies and sieges stand.</param>
    /// <param name="Special">
    /// Where a special building stands. Offset from <paramref name="Holding"/> so the wonder is not
    /// drawn on top of or inside the castle, and constrained to stay on land inside the same
    /// province.
    /// </param>
    /// <param name="Enclosure">
    /// Per label, the outer radius in world units of a special building that stands AROUND the
    /// holding rather than beside it, or zero. Where it is non-zero <paramref name="Special"/> is the
    /// holding point itself. Set by <see cref="EncloseHoldings"/>, read by the city scatter so its
    /// outskirts start outside the ring instead of on top of it.
    /// </param>
    /// <param name="Harbours">
    /// Per label, the dock of a harbour town, whose <see cref="Holding"/> was moved down to the
    /// shore behind it; see <see cref="MapGen.Harbours"/>. <see cref="Harbour.Exists"/> is false
    /// elsewhere.
    /// </param>
    public readonly record struct Anchors(
        (double X, double Y)[] Holding,
        (double X, double Y)[] Special,
        double[] Enclosure,
        Harbour[] Harbours);

    /// <summary>4-neighbour offsets: a pixel is on the edge if it orthogonally touches another
    /// province, since diagonal-only contact is a corner rather than a border.</summary>
    private static readonly (int Dx, int Dy)[] Orthogonal = [(-1, 0), (1, 0), (0, -1), (0, 1)];

    /// <summary>
    /// One holding anchor and one special-building anchor per province label, in province-map
    /// pixels. Both come out of the same pass because the distance-to-edge BFS and the slope field
    /// are the expensive part and the second anchor needs exactly those two.
    /// </summary>
    /// <param name="order">Province id per label. Without it no harbours are chosen.</param>
    /// <param name="seats">Province ids of county capitals: see <see cref="Harbours"/>.</param>
    /// <param name="excluded">Province ids whose holding must not move to a harbour.</param>
    public static Anchors Compute(ProvinceMap map, float[] elevation, MapConfig cfg,
        int[]? order = null, IReadOnlySet<int>? seats = null, IReadOnlySet<int>? excluded = null)
    {
        int width = map.Width, height = map.Height;
        var depth = DistanceFromEdge(map);

        // Slope is normalised against this map's own median before it is weighed against distance
        // from the centroid, so the two terms are dimensionless and comparable. The raw gradient is
        // in whatever units the elevation field happens to use, which differ by map size and by how
        // far the erosion ran — the same reasoning the terrain classifier's percentile thresholds
        // rest on.
        var slope = SlopeField(elevation, width, height);
        double reference = MedianSlope(slope);

        // Per-province maximum depth and centroid, in one pass.
        var deepest = new int[map.Count];
        var sumX = new double[map.Count];
        var sumY = new double[map.Count];
        var area = new int[map.Count];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int cell = y * width + x;
                int label = map.Label[cell];

                if (depth[cell] > deepest[label]) deepest[label] = depth[cell];
                sumX[label] += x;
                sumY[label] += y;
                area[label]++;
            }
        }

        double fraction = Math.Clamp(cfg.LocatorInteriorFraction, 0, 1);
        float sea = cfg.Limits.SeaLevelUpper;

        // Steep ground is kept for when a province has nothing else (MapConfig.LocatorMaxSlope).
        // The single-pixel slope above is fine for ranking, but a one-pixel ledge in a cliff reads
        // flat on it, so steepness here is taken over the holding's footprint. Ground at or over
        // the line is only used when no gentler ground stands far enough in: the core first, as
        // before, then half its depth, then anywhere a holding's walls clear the border. The first
        // ring with gentle ground wins, so a province whose pick was already gentle keeps the very
        // same pixel. On an 8192 scar world 12 holdings moved, 7 of them out of the core; holdings
        // on ground steeper than 99% of vanilla's went from 14 to 3, and none is past its 99.9th
        // percentile. The two passes cost about half a second there.
        double line = Math.Max(0, cfg.LocatorMaxSlope);
        var footprint = line > 0 ? FootprintSlope(elevation, sea, width, height) : null;
        double footprintReference = footprint is not null ? MedianSlope(footprint) : 1.0;

        // Per label, the best pick in each ring: the three rings of gentle ground, then the
        // fallback when there is none, then the pick the core alone would give, which is what the
        // anchor was before any of this and is kept only to say how many moved.
        const int Core = 0, Half = 1, Clear = 2, Fallback = 3, Unrestricted = 4;
        var bestScore = new double[Unrestricted + 1][];
        var best = new (double X, double Y)[Unrestricted + 1][];
        for (int r = 0; r <= Unrestricted; r++)
        {
            bestScore[r] = new double[map.Count];
            best[r] = new (double X, double Y)[map.Count];
            Array.Fill(bestScore[r], double.PositiveInfinity);
        }

        // Two passes: the core, as before, for every province; then the wider rings only for the
        // provinces whose core had no gentle ground, which are a handful. Walking the whole of every
        // province for the rings doubled the stage on an 8192 map.
        Scan(wide: false, null);
        if (footprint is not null)
        {
            var widen = new bool[map.Count];
            bool any = false;
            for (int label = 0; label < map.Count; label++)
                if (map.Seeds[label].IsLand && double.IsPositiveInfinity(bestScore[Core][label]))
                    any = widen[label] = true;
            if (any) Scan(wide: true, widen);
        }

        void Scan(bool wide, bool[]? only)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int cell = y * width + x;
                    int label = map.Label[cell];
                    if (only is not null && !only[label]) continue;

                    int d = depth[cell];
                    bool core = d >= deepest[label] * fraction;
                    if (wide ? d < Math.Min(HoldingClearance, deepest[label]) : !core) continue;

                    // Sea zones keep the rule they always had: the line is about where a holding
                    // stands.
                    bool ruled = footprint is not null && map.Seeds[label].IsLand;

                    double centroidX = sumX[label] / area[label];
                    double centroidY = sumY[label] / area[label];
                    double dx = x - centroidX, dy = y - centroidY;

                    // Distance from the centroid is normalised by the province's own size so the
                    // tiebreak means the same thing in a small province as in a large one.
                    double radius = Math.Sqrt(area[label]) + 1;
                    double pull = cfg.LocatorCentroidPull * Math.Sqrt(dx * dx + dy * dy) / radius;
                    double score = slope[cell] / reference + pull;

                    if (!wide)
                    {
                        Offer(Unrestricted, score);
                        if (!ruled) continue;
                        if (footprint![cell] < line) Offer(Core, score);

                        // When nothing is gentle enough: the least steep ground in the core,
                        // steepness taken over the footprint so a one-pixel ledge does not win.
                        Offer(Fallback, footprint[cell] / footprintReference + pull);
                        continue;
                    }

                    // Outside the core the rings reach down to the shore, where a land province's
                    // own pixels can sit below the waterline; the core never does.
                    if (footprint![cell] >= line || elevation[cell] <= sea) continue;
                    if (d >= deepest[label] * fraction / 2) Offer(Half, score);
                    Offer(Clear, score);

                    void Offer(int ring, double s)
                    {
                        if (s >= bestScore[ring][label]) return;
                        bestScore[ring][label] = s;
                        best[ring][label] = (x, y);
                    }
                }
            }
        }

        var anchor = new (double X, double Y)[map.Count];
        int moved = 0, outward = 0, steep = 0;
        for (int label = 0; label < map.Count; label++)
        {
            bool ruled = footprint is not null && map.Seeds[label].IsLand;
            int ring = ruled ? Core : Unrestricted;
            while (ring < Fallback && double.IsPositiveInfinity(bestScore[ring][label])) ring++;

            // A province the loop never saw cannot happen once labels are compacted, but an anchor
            // of (0,0) would put a castle in the corner of the map rather than fail loudly, so fall
            // back to the seed the partition already has.
            if (double.IsPositiveInfinity(bestScore[ring][label]))
            {
                anchor[label] = (map.Seeds[label].X, map.Seeds[label].Y);
                continue;
            }

            anchor[label] = best[ring][label];
            if (!ruled) continue;
            if (anchor[label] != best[Unrestricted][label]) moved++;
            if (ring is Half or Clear) outward++;
            if (ring == Fallback) steep++;
        }

        Report(map, depth, slope, anchor);
        if (footprint is not null)
            Console.WriteLine($"  locator anchors: {moved} holding(s) moved off ground steeper than {line:F1}/px " +
                              $"({outward} of them out of their province's core); {steep} province(s) have " +
                              "nothing gentler and keep their least steep ground");

        // Harbour towns move down to their shore before the special building is placed beside them.
        var harbours = order is null
            ? new Harbour[map.Count]
            : Harbours.Choose(map, elevation, footprint ?? FootprintSlope(elevation, sea, width, height),
                line > 0 ? line : DefaultHarbourSlope, anchor, order, seats ?? new HashSet<int>(),
                excluded ?? new HashSet<int>(), cfg);

        var special = SpecialAnchors(map, depth, slope, elevation, anchor, harbours, reference, cfg);
        return new Anchors(anchor, special, new double[map.Count], harbours);
    }

    /// <summary>
    /// Puts every wonder whose mesh is a ring — a wall circuit, a walled mound — back on its
    /// holding, so the holding stands inside it.
    ///
    /// The offset <see cref="SpecialAnchors"/> gives every province is right for a cathedral and
    /// wrong for a city wall: nine units out, the Walls of Lugo enclose an empty field and cut
    /// through the castle's flank. Vanilla draws its own two wall circuits within half a unit of the
    /// holding's locator. The rings' hollow middles (3.8-5.3 units) clear a holding at scale 1,
    /// whose own wall ring runs 3.2-4.1.
    ///
    /// The holding point is not moved to suit the ring. It was chosen for flat ground deep in the
    /// province, which is what the ring wants too, and moving it would move the armies and sieges
    /// with it. What is reported instead is how much of the ring's circumference lands on dry
    /// land, so a wall hanging into the sea shows up in the log.
    /// </summary>
    public static void EncloseHoldings(Anchors anchors, WorldCenterMap centers, ProvinceMap map,
        int[] order, float[] elevation, MapConfig cfg)
    {
        float sea = cfg.Limits.SeaLevelUpper;

        foreach (var center in centers.Centers)
        {
            var wonder = center.Wonder;
            if (wonder.Encloses <= 0) continue;

            int label = Array.IndexOf(order, wonder.Barony.ProvinceId);
            if (label < 0) continue;

            var (ax, ay) = anchors.Holding[label];
            anchors.Special[label] = (ax, ay);
            anchors.Enclosure[label] = wonder.Encloses;

            const int samples = 32;
            int onLand = 0;
            for (int i = 0; i < samples; i++)
            {
                double theta = i * Math.PI * 2 / samples;
                int cx = (int)Math.Round(ax + wonder.Encloses * Math.Cos(theta));
                int cy = (int)Math.Round(ay + wonder.Encloses * Math.Sin(theta));
                if (cx < 0 || cy < 0 || cx >= map.Width || cy >= map.Height) continue;

                // Any province's land will do: a wall crossing into the neighbour's fields is still
                // standing on something. Only water is wrong.
                if (elevation[cy * map.Width + cx] > sea) onLand++;
            }

            Console.WriteLine($"  special building anchors: {wonder.Name} encloses its holding " +
                              $"(radius {wonder.Encloses:F1}, {onLand * 100 / samples}% of the ring " +
                              "on dry land)");
        }
    }

    /// <summary>Directions tried around the holding. Sixteen is fine enough that the ring is not
    /// visibly square, and cheap enough to run for every province at three radii.</summary>
    private const int Directions = 16;

    /// <summary>
    /// A companion point <see cref="MapConfig.SpecialBuildingOffset"/> away from the holding, for
    /// the wonder to stand on.
    ///
    /// The constraint that actually matters is that the point stays on dry land inside the same
    /// province. Neither is automatic: a province is a region of the label map, not of the
    /// heightmap, so a land province's own pixels can still sit below sea level near its coast, and
    /// a step of nine pixels out of a small province can easily land in the neighbour. So a
    /// candidate has to be in the same province, above water, and at least two pixels deep into the
    /// province before it is considered at all — and among those the flattest ground wins, on the
    /// same reasoning as the holding anchor.
    ///
    /// The offset shrinks rather than failing. A full-distance ring is tried first, then closer
    /// ones; a province with no valid candidate at any radius — a one-pixel islet, a province that
    /// is all coastline — keeps the holding anchor, which is exactly the behaviour before this
    /// existed, so the worst case is no worse than not offsetting at all.
    /// </summary>
    private static (double X, double Y)[] SpecialAnchors(ProvinceMap map, int[] depth, float[] slope,
        float[] elevation, (double X, double Y)[] anchor, Harbour[] harbours, double reference, MapConfig cfg)
    {
        int width = map.Width, height = map.Height;
        float sea = cfg.Limits.SeaLevelUpper;
        var special = new (double X, double Y)[map.Count];

        // Progressively closer rings. The last is under half the requested gap, which on a small
        // province is the difference between an offset wonder and one back on top of the castle.
        double[] scales = [1.0, 0.72, 0.45];
        int placed = 0, shortened = 0;

        for (int label = 0; label < map.Count; label++)
        {
            special[label] = anchor[label];
            if (!map.Seeds[label].IsLand) continue;

            double ax = anchor[label].X, ay = anchor[label].Y;

            // Rotate each province's ring by its own amount, so wonders across the map are not all
            // sitting due east of their castle in lockstep.
            double phase = (label * 2.399963) % (Math.PI * 2);

            for (int s = 0; s < scales.Length; s++)
            {
                double radius = cfg.SpecialBuildingOffset * scales[s];
                double bestScore = double.PositiveInfinity;
                (double X, double Y) best = default;

                for (int d = 0; d < Directions; d++)
                {
                    double theta = phase + d * (Math.PI * 2 / Directions);
                    int cx = (int)Math.Round(ax + radius * Math.Cos(theta));
                    int cy = (int)Math.Round(ay + radius * Math.Sin(theta));

                    if (cx < 0 || cy < 0 || cx >= width || cy >= height) continue;

                    int cell = cy * width + cx;
                    if (map.Label[cell] != label) continue;   // stayed in its own province
                    if (elevation[cell] <= sea) continue;     // not in the water
                    if (depth[cell] < 2) continue;            // not straddling the border
                    if (OnWaterfront(harbours[label], ax, ay, cx, cy)) continue;

                    double score = slope[cell] / reference;
                    if (score >= bestScore) continue;

                    bestScore = score;
                    best = (cx, cy);
                }

                if (double.IsPositiveInfinity(bestScore)) continue;

                special[label] = best;
                placed++;
                if (s > 0) shortened++;
                break;
            }
        }

        int land = 0;
        for (int label = 0; label < map.Count; label++) if (map.Seeds[label].IsLand) land++;

        Console.WriteLine($"  special building anchors: {placed}/{land} offset " +
                          $"{cfg.SpecialBuildingOffset:F1} world units ({shortened} shortened, " +
                          $"{land - placed} left on the holding)");

        return special;
    }

    /// <summary>
    /// Whether a special building at (x, y) would stand between a harbour town and its dock, or on
    /// the dock's beach: the town's waterfront is kept open.
    /// </summary>
    private static bool OnWaterfront(Harbour harbour, double ax, double ay, double x, double y)
    {
        if (!harbour.Exists) return false;
        double sx = harbour.ShoreX - x, sy = harbour.ShoreY - y;
        if (sx * sx + sy * sy < 6 * 6) return true;
        double tx = harbour.ShoreX - ax, ty = harbour.ShoreY - ay, cx = x - ax, cy = y - ay;
        double toShore = Math.Sqrt(tx * tx + ty * ty), toCandidate = Math.Sqrt(cx * cx + cy * cy);
        return toShore > 0 && toCandidate > 0 && (tx * cx + ty * cy) / (toShore * toCandidate) > 0.6;
    }

    /// <summary>
    /// States what the pass bought, on the two axes it is meant to buy it on: how far the model
    /// stands from the province edge, and how steep the ground under it is. Both are compared
    /// against the seed the locators used to sit on.
    /// </summary>
    private static void Report(ProvinceMap map, int[] depth, float[] slope,
        (double X, double Y)[] anchor)
    {
        var seedDepth = new List<int>(map.Count);
        var anchorDepth = new List<int>(map.Count);
        var seedSlope = new List<float>(map.Count);
        var anchorSlope = new List<float>(map.Count);

        for (int label = 0; label < map.Count; label++)
        {
            if (!map.Seeds[label].IsLand) continue;

            int seedCell = map.Seeds[label].Y * map.Width + map.Seeds[label].X;
            int anchorCell = (int)anchor[label].Y * map.Width + (int)anchor[label].X;
            if (seedCell < 0 || seedCell >= depth.Length) continue;

            seedDepth.Add(depth[seedCell]);
            anchorDepth.Add(depth[anchorCell]);
            seedSlope.Add(slope[seedCell]);
            anchorSlope.Add(slope[anchorCell]);
        }

        if (seedDepth.Count == 0) return;

        seedDepth.Sort();
        anchorDepth.Sort();
        seedSlope.Sort();
        anchorSlope.Sort();
        int mid = seedDepth.Count / 2;

        Console.WriteLine($"  locator anchors: median depth into province {seedDepth[mid]} -> " +
                          $"{anchorDepth[mid]} px, median slope under it " +
                          $"{seedSlope[mid]:F2} -> {anchorSlope[mid]:F2}");
    }

    /// <summary>
    /// How many steps every pixel is from the nearest pixel of another province, by BFS inward
    /// from all borders at once. The map edge counts as a border, so a province running off the
    /// side of the map does not read as infinitely deep.
    /// </summary>
    private static int[] DistanceFromEdge(ProvinceMap map)
    {
        int width = map.Width, height = map.Height;
        var depth = new int[width * height];
        var frontier = new Queue<int>();

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int cell = y * width + x;
                int label = map.Label[cell];
                bool edge = false;

                foreach (var (dx, dy) in Orthogonal)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height) { edge = true; break; }
                    if (map.Label[ny * width + nx] != label) { edge = true; break; }
                }

                if (!edge) continue;

                depth[cell] = 1;
                frontier.Enqueue(cell);
            }
        }

        while (frontier.Count > 0)
        {
            int cell = frontier.Dequeue();
            int x = cell % width, y = cell / width;
            int label = map.Label[cell];

            foreach (var (dx, dy) in Orthogonal)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;

                int next = ny * width + nx;
                if (depth[next] != 0 || map.Label[next] != label) continue;

                depth[next] = depth[cell] + 1;
                frontier.Enqueue(next);
            }
        }

        return depth;
    }

    /// <summary>
    /// Gradient magnitude by central difference, which is what "steep" means here. The ranking
    /// field leaves the two-pixel difference whole; <paramref name="halve"/> divides it by the
    /// span, for a slope per pixel that a line in elevation units per world unit can be held to.
    /// </summary>
    private static float[] SlopeField(float[] elevation, int width, int height, bool halve = false)
    {
        var slope = new float[width * height];

        Parallel.For(0, height, y =>
        {
            int y0 = Math.Max(0, y - 1), y1 = Math.Min(height - 1, y + 1);

            for (int x = 0; x < width; x++)
            {
                int x0 = Math.Max(0, x - 1), x1 = Math.Min(width - 1, x + 1);

                double dx = elevation[y * width + x1] - elevation[y * width + x0];
                double dy = elevation[y1 * width + x] - elevation[y0 * width + x];
                if (halve)
                {
                    dx /= Math.Max(1, x1 - x0);
                    dy /= Math.Max(1, y1 - y0);
                }

                slope[y * width + x] = (float)Math.Sqrt(dx * dx + dy * dy);
            }
        });

        return slope;
    }

    /// <summary>
    /// How far in from its province's border, in pixels, a holding moved out of the core must
    /// still stand. A holding's own wall ring runs 3.2–4.1 world units out at scale 1, and a
    /// province pixel is a world unit, so at five the walls stay inside the province.
    /// </summary>
    private const int HoldingClearance = 5;

    /// <summary><see cref="HoldingClearance"/>, for the harbour towns, which measure it from the
    /// land borders alone.</summary>
    internal const int WallClearance = HoldingClearance;

    /// <summary>The footprint slope a harbour town may stand on when
    /// <see cref="MapConfig.LocatorMaxSlope"/> is off.</summary>
    private const double DefaultHarbourSlope = 5;

    /// <summary>
    /// Slope over a holding's footprint, in elevation units per pixel: the gradient of the terrain
    /// box-blurred at radius 1 three times (about a Gaussian of σ 1.4), with water raised to sea
    /// level first so the drop to the seabed does not make every shore steep. This is the scale
    /// <see cref="MapConfig.LocatorMaxSlope"/> was measured at on vanilla's holdings.
    /// </summary>
    private static float[] FootprintSlope(float[] elevation, float sea, int width, int height)
    {
        var level = new float[elevation.Length];
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++) level[i] = Math.Max(elevation[i], sea);
        });

        var smooth = Field.Blur(level, width, height, 1, 3);
        return SlopeField(smooth, width, height, halve: true);
    }

    /// <summary>Median of the non-flat pixels, sampled — the whole field is millions of values and
    /// the reference only has to be the right order of magnitude.</summary>
    private static double MedianSlope(float[] slope)
    {
        var sample = new List<float>(slope.Length / 97 + 1);
        for (int i = 0; i < slope.Length; i += 97)
            if (slope[i] > 0) sample.Add(slope[i]);

        if (sample.Count == 0) return 1.0;

        sample.Sort();
        double median = sample[sample.Count / 2];
        return median > 0 ? median : 1.0;
    }
}
