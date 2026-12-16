using Ck3MapGen.Config;
using Ck3MapGen.Core;

namespace Ck3MapGen.MapGen;

/// <summary>
/// Where a harbour town's dock meets its shore, in province-map pixels, and which way is out to
/// sea. <see cref="Exists"/> is false for a province without one.
/// </summary>
/// <param name="ShoreX">The last dry pixel before the water, along the dock's line.</param>
/// <param name="ShoreY">Its row, image order (top-down).</param>
/// <param name="DirX">Unit vector out to sea, image space.</param>
/// <param name="DirY">Its row part, image order.</param>
/// <param name="Large">A town big enough for the pier with moored boats.</param>
public readonly record struct Harbour(double ShoreX, double ShoreY, double DirX, double DirY, bool Large)
{
    public bool Exists => DirX != 0 || DirY != 0;
}

/// <summary>
/// Picks the coastal towns that get a harbour, moves their holding down to the shore and finds the
/// spot on it for the dock.
///
/// Holdings used to stand deep inside their provinces, which is right inland and wrong on a coast:
/// 1.6% of ours stood within 8 units of water against vanilla's 10.7%, so no dock drawn at a town
/// could reach the sea. Vanilla's 370 docks (measured on 1.21) set the rules followed here:
/// <list type="bullet">
/// <item>The town stands 3 to 18 units in from the shore behind its dock, median 8, and the dock
/// lies on the line from the town out to sea (cosine 0.88 at the median).</item>
/// <item>The dock points straight out: its long axis is within 14 degrees of the shore's normal at
/// the median, its land end overlapping the beach by about half a unit.</item>
/// <item>It fronts open water. Every vanilla dock stands on the one great sea, none on a lake.</item>
/// </list>
/// Which towns: every coastal county capital, and <see cref="MapConfig.HarbourShare"/> of the other
/// coastal baronies, provided the shore has room. The pair searched for is a shore pixel whose water
/// fits the dock and a holding pixel behind it on gentle ground, far enough inside the province for
/// its walls; the best pair wins on slope, distance from the water, and how squarely the town sits
/// behind its dock. A province with no such pair keeps the holding it had.
/// </summary>
public static class Harbours
{
    /// <summary>How far in from the water a harbour town stands, in pixels: the wall ring (3.2-4.1
    /// units at scale 1) has to stay dry at the near end, and the far end keeps the dock in sight.</summary>
    private const int MinInland = 4, MaxInland = 10;

    /// <summary>Where in that band the town stands best; vanilla's docked towns' median is 8 on the
    /// full-resolution shoreline, which reads about a pixel nearer at province resolution.</summary>
    private const double IdealInland = 6.5;

    /// <summary>Town to dock distance kept within, pixels (vanilla p5-p95: 6-28, median 13.6, but its
    /// towns stand further from their docks than ours need to: its holdings are not chosen for
    /// them).</summary>
    private const double MinReach = 5, MaxReach = 16, IdealReach = 9;

    /// <summary>Open water a dock needs straight out from the shore, and to either side of its line,
    /// in pixels. The small jetty reaches 2.8 units out and is 1.1 wide; the moored-boat piers 3.5
    /// out and 4.7 wide at the scale vanilla draws them.</summary>
    private const int SmallReach = 4, LargeReach = 5;
    private const double SmallHalfWidth = 1.0, LargeHalfWidth = 2.6;

    /// <summary>Docks of neighbouring towns keep at least this far apart, pixels.</summary>
    private const double Spacing = 10;

    /// <summary>A water body smaller than this, in pixels, is a pond or a flooded hollow, not a
    /// harbour: vanilla puts no dock on a lake.</summary>
    private const int MinOpenWater = 400;

    /// <summary>Shore pixels tried per province, and holding pixels; past these, evenly thinned.</summary>
    private const int MaxShore = 48, MaxSites = 360;

    private const int Stream = 0x4A7B0;

    /// <summary>
    /// Chooses the harbours and moves each harbour town's holding in <paramref name="anchor"/>.
    /// </summary>
    /// <param name="footprint">Slope over a holding's footprint, as <see cref="ProvinceAnchor"/>
    /// measures it, per pixel.</param>
    /// <param name="line">Steepest footprint slope a harbour town may stand on.</param>
    /// <param name="seats">Province ids of county capitals, which always get one where it fits.</param>
    /// <param name="excluded">Province ids that must keep their holding where it is.</param>
    public static Harbour[] Choose(ProvinceMap map, float[] elevation, float[] footprint, double line,
        (double X, double Y)[] anchor, int[] order, IReadOnlySet<int> seats, IReadOnlySet<int> excluded,
        MapConfig cfg)
    {
        int width = map.Width, height = map.Height, n = width * height;
        float sea = cfg.Limits.SeaLevelUpper;
        var harbours = new Harbour[map.Count];
        if (!cfg.Harbours) return harbours;

        // 1. Open water: rendered water connected to a sea zone, in a body big enough to sail.
        var open = OpenWater(map, elevation, sea);

        // 2. How far every pixel is from that water, and how far every land pixel is from another
        //    land province (the sea does not count as a neighbour: a harbour town is meant to stand
        //    near it).
        var toWater = Chamfer(width, height, i => open[i]);
        var toNeighbour = Chamfer(width, height, i =>
        {
            int label = map.Label[i];
            if (!map.Seeds[label].IsLand) return false;
            int x = i % width, y = i / width;
            if (x == 0 || y == 0 || x == width - 1 || y == height - 1) return true;
            foreach (int j in (ReadOnlySpan<int>)[i - 1, i + 1, i - width, i + width])
            {
                int other = map.Label[j];
                if (other != label && (map.Seeds[other].IsLand || map.Seeds[other].IsMajorRiver)) return true;
            }
            return false;
        });

        // 3. Shore pixels per province: dry, its own, and touching open water.
        var shore = new List<int>[map.Count];
        var sites = new List<int>[map.Count];
        for (int y = 1; y < height - 1; y++)
            for (int x = 1; x < width - 1; x++)
            {
                int i = y * width + x, label = map.Label[i];
                var seed = map.Seeds[label];
                if (!seed.IsLand || seed.IsImpassable || elevation[i] <= sea) continue;
                if (open[i - 1] || open[i + 1] || open[i - width] || open[i + width])
                    (shore[label] ??= []).Add(i);
                float w = toWater[i];
                if (w >= MinInland && w <= MaxInland && toNeighbour[i] >= ProvinceAnchor.WallClearance
                    && footprint[i] < line)
                    (sites[label] ??= []).Add(i);
            }

        // 4. The pairs, province by province in label order so the spacing rule is deterministic.
        var docks = new List<(double X, double Y)>();
        int coastal = 0, chosen = 0, built = 0, large = 0;
        double[] moved = new double[map.Count];
        for (int label = 0; label < map.Count; label++)
        {
            if (shore[label] is null) continue;
            coastal++;
            int id = order[label];
            if (excluded.Contains(id)) continue;
            bool seat = seats.Contains(id);
            if (!seat && Rng.For(cfg.Seed, Stream, label).NextDouble() >= cfg.HarbourShare) continue;
            chosen++;
            if (sites[label] is null) continue;

            var best = Pair(label, seat);
            bool big = seat;
            if (best is null && seat) { best = Pair(label, false); big = false; }
            if (best is not { } pick) continue;

            var (s, h, dx, dy) = pick;
            double hx = h % width, hy = h / width;
            moved[label] = Math.Sqrt((hx - anchor[label].X) * (hx - anchor[label].X) + (hy - anchor[label].Y) * (hy - anchor[label].Y));
            anchor[label] = (hx, hy);
            harbours[label] = new Harbour(s % width, s / width, dx, dy, big);
            docks.Add((s % width, s / width));
            built++;
            if (big) large++;
        }

        var shift = moved.Where(m => m > 0).OrderBy(m => m).ToArray();
        Console.WriteLine($"  harbours: {built} towns moved to the shore with a dock ({large} with the moored-boat pier) " +
                          $"of {chosen} chosen among {coastal} coastal provinces" +
                          (shift.Length > 0 ? $"; holdings moved {shift[shift.Length / 2]:F0} px at the median, {shift[^1]:F0} at most" : ""));
        return harbours;

        (int Shore, int Site, double DirX, double DirY)? Pair(int label, bool big)
        {
            int reach = big ? LargeReach : SmallReach;
            double half = big ? LargeHalfWidth : SmallHalfWidth;
            var shores = Thin(shore[label]!, MaxShore);
            var spots = Thin(sites[label]!, MaxSites);
            double bestScore = double.PositiveInfinity;
            (int, int, double, double)? best = null;

            foreach (int s in shores)
            {
                int sx = s % width, sy = s / width;
                if (docks.Any(d => (d.X - sx) * (d.X - sx) + (d.Y - sy) * (d.Y - sy) < Spacing * Spacing)) continue;
                if (!Normal(sx, sy, out double dx, out double dy)) continue;
                if (!Fits(sx, sy, dx, dy, reach, half)) continue;

                // Sheltered water makes the better harbour: the share of open water around it.
                int wet = 0, all = 0;
                for (int oy = -8; oy <= 8; oy += 2)
                    for (int ox = -8; ox <= 8; ox += 2)
                    {
                        int px = sx + ox, py = sy + oy;
                        if (px < 0 || py < 0 || px >= width || py >= height) continue;
                        all++;
                        if (open[py * width + px]) wet++;
                    }
                double exposure = all > 0 ? (double)wet / all : 1;

                foreach (int h in spots)
                {
                    double hx = h % width - sx, hy = h / width - sy;
                    double reachTo = Math.Sqrt(hx * hx + hy * hy);
                    if (reachTo < MinReach || reachTo > MaxReach) continue;
                    // How squarely the town sits behind its dock: it should be inland along the
                    // dock's own line, not off along the beach.
                    double behind = -(hx * dx + hy * dy) / reachTo;
                    if (behind < 0.45) continue;
                    if (!DryBetween(h, sx, sy)) continue;

                    double score = footprint[h] / Math.Max(1e-6, line) * 2
                                   + 0.35 * Math.Abs(toWater[h] - IdealInland)
                                   + 2.0 * (1 - behind)
                                   + 0.08 * Math.Abs(reachTo - IdealReach)
                                   + 1.0 * exposure;
                    if (score >= bestScore) continue;
                    bestScore = score;
                    best = (s, h, dx, dy);
                }
            }
            return best;
        }

        // The shore's outward normal: the mean direction to the open water within three pixels.
        bool Normal(int sx, int sy, out double dx, out double dy)
        {
            dx = dy = 0;
            int count = 0;
            for (int oy = -3; oy <= 3; oy++)
                for (int ox = -3; ox <= 3; ox++)
                {
                    int px = sx + ox, py = sy + oy;
                    if (px < 0 || py < 0 || px >= width || py >= height || (ox == 0 && oy == 0)) continue;
                    double sign = open[py * width + px] ? 1 : elevation[py * width + px] > sea ? -1 : 0;
                    double r = Math.Sqrt(ox * ox + oy * oy);
                    dx += sign * ox / r;
                    dy += sign * oy / r;
                    count++;
                }
            double length = Math.Sqrt(dx * dx + dy * dy);
            // A spit or a one-pixel inlet has water on several sides and no clear normal.
            if (count == 0 || length < count * 0.25) return false;
            dx /= length;
            dy /= length;
            return true;
        }

        // Open water the whole length of the dock and its width, and dry land behind it.
        bool Fits(int sx, int sy, double dx, double dy, int reach, double half)
        {
            for (double t = 1; t <= reach; t += 0.5)
                for (double o = -half; o <= half + 1e-9; o += half / 2)
                    if (!OpenAt(sx + 0.5 + dx * t - dy * o, sy + 0.5 + dy * t + dx * o)) return false;
            for (double t = 1; t <= 3; t += 1)
            {
                int px = (int)(sx + 0.5 - dx * t), py = (int)(sy + 0.5 - dy * t);
                if (px < 0 || py < 0 || px >= width || py >= height || elevation[py * width + px] <= sea) return false;
            }
            return true;
        }

        bool OpenAt(double x, double y)
        {
            int px = (int)x, py = (int)y;
            return px >= 0 && py >= 0 && px < width && py < height && open[py * width + px];
        }

        // The road from the town to its dock does not have to cross water.
        bool DryBetween(int h, int sx, int sy)
        {
            double hx = h % width, hy = h / width;
            int steps = (int)Math.Ceiling(Math.Max(Math.Abs(sx - hx), Math.Abs(sy - hy)));
            for (int k = 1; k < steps; k++)
            {
                int px = (int)Math.Round(hx + (sx - hx) * k / steps), py = (int)Math.Round(hy + (sy - hy) * k / steps);
                if (elevation[py * width + px] <= sea) return false;
            }
            return true;
        }
    }

    private static List<int> Thin(List<int> cells, int most)
    {
        if (cells.Count <= most) return cells;
        var thinned = new List<int>(most);
        double step = (double)cells.Count / most;
        for (int k = 0; k < most; k++) thinned.Add(cells[(int)(k * step)]);
        return thinned;
    }

    /// <summary>Rendered water in a body that touches a sea zone and is big enough to be a
    /// harbour's.</summary>
    private static bool[] OpenWater(ProvinceMap map, float[] elevation, float sea)
    {
        int width = map.Width, height = map.Height, n = width * height;
        var component = new int[n];
        var open = new bool[n];
        var queue = new Queue<int>();
        var members = new List<int>();
        int next = 0;
        for (int start = 0; start < n; start++)
        {
            if (component[start] != 0 || elevation[start] > sea) continue;
            component[start] = ++next;
            queue.Enqueue(start);
            members.Clear();
            bool seaZone = false;
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                members.Add(i);
                var seed = map.Seeds[map.Label[i]];
                if (!seed.IsLand && !seed.IsMajorRiver) seaZone = true;
                int x = i % width, y = i / width;
                if (x > 0) Visit(i - 1);
                if (x < width - 1) Visit(i + 1);
                if (y > 0) Visit(i - width);
                if (y < height - 1) Visit(i + width);
            }
            if (seaZone && members.Count >= MinOpenWater)
                foreach (int i in members) open[i] = true;
        }
        return open;

        void Visit(int j)
        {
            if (component[j] != 0 || elevation[j] > sea) return;
            component[j] = next;
            queue.Enqueue(j);
        }
    }

    /// <summary>Distance in pixels to the nearest source pixel, by the 3-4 chamfer (within 8% of
    /// Euclidean), two passes.</summary>
    private static float[] Chamfer(int width, int height, Func<int, bool> source)
    {
        const int Inf = int.MaxValue / 4;
        var d = new int[width * height];
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++) d[i] = source(i) ? 0 : Inf;
        });
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x, v = d[i];
                if (v == 0) continue;
                if (x > 0) v = Math.Min(v, d[i - 1] + 3);
                if (y > 0)
                {
                    v = Math.Min(v, d[i - width] + 3);
                    if (x > 0) v = Math.Min(v, d[i - width - 1] + 4);
                    if (x < width - 1) v = Math.Min(v, d[i - width + 1] + 4);
                }
                d[i] = v;
            }
        for (int y = height - 1; y >= 0; y--)
            for (int x = width - 1; x >= 0; x--)
            {
                int i = y * width + x, v = d[i];
                if (v == 0) continue;
                if (x < width - 1) v = Math.Min(v, d[i + 1] + 3);
                if (y < height - 1)
                {
                    v = Math.Min(v, d[i + width] + 3);
                    if (x < width - 1) v = Math.Min(v, d[i + width + 1] + 4);
                    if (x > 0) v = Math.Min(v, d[i + width - 1] + 4);
                }
                d[i] = v;
            }
        var result = new float[width * height];
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++) result[i] = d[i] / 3f;
        });
        return result;
    }
}
