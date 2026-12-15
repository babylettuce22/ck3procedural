using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.World;

namespace Ck3MapGen.MapGen;

/// <summary>
/// Places <see cref="TerrainClass.Floodplains"/>: green banks on some reaches of the major rivers
/// that cross desert and drylands.
///
/// Calibrated on vanilla (measured 2026-12-14). 208 of its 11,493 baronies are floodplains, 1.8%.
/// Of the 1,069 that touch a major river only 96 are, next to 89 still desert or drylands, so about
/// half of a dry river's banks carry it and the wet rivers carry next to none. The ground is
/// painted as an uneven strip against the water, swelling and stopping along its length, with
/// greener scrub between it and the sand. It is never a whole barony.
///
/// The first version of this stamped every river from end to end at one width, which read as a
/// coloured seam tracing each course, and was removed. Dry country only, half the reaches and a
/// wandering edge are what keep it from coming back.
/// </summary>
public static class FloodPlains
{
    /// <summary>Mean width of the floodplain strip on each bank, in vanilla province pixels.</summary>
    private const double StripReach = 11;

    /// <summary>How much further the scrub outside the strip goes, as a multiple of the strip.</summary>
    private const double FringeReach = 2.2;

    /// <summary>
    /// How far from the middle of its course river water still counts as the channel. A river
    /// province can open into a wide estuary, and measured from all of it the strip ran on along
    /// the sea coast beside the mouth.
    /// </summary>
    private const double ChannelReach = 20;

    /// <summary>Length over which a reach fades in and out at its ends, in vanilla pixels.</summary>
    private const double EndFade = 30;

    /// <summary>The shortest run of river worth greening, in vanilla pixels.</summary>
    private const double MinRun = 60;

    /// <summary>One cycle of the noise that picks which reaches flood, in vanilla pixels.</summary>
    private const double ReachScale = 420;

    /// <summary>
    /// How much the lower course is preferred, against the 0..1 reach noise. Silt settles where a
    /// river slows: the Nile's delta and lower Mesopotamia rather than their headwaters.
    /// </summary>
    private const double DownstreamBonus = 0.45;

    /// <summary>Bank pixels a barony needs on a flooded reach, in vanilla pixels.</summary>
    private const double MinFrontage = 10;

    /// <summary>
    /// Rewrites <paramref name="provinceTerrain"/> for the baronies on the chosen reaches, and the
    /// pixel raster along their banks unless <paramref name="paint"/> is off.
    ///
    /// Runs before development, governments and cultures, unlike <see cref="Cultivation"/>: the
    /// valley is why people settled there, not something they made.
    /// </summary>
    /// <returns>The floodplain baronies' province ids.</returns>
    public static HashSet<int> Apply(MapConfig cfg, ProvinceMap provinces, int[] order,
        int baronyCount, int landCount, int riverCount, List<MajorRiverPath> rivers,
        TerrainClass[] terrain, TerrainClass[] provinceTerrain, bool paint = true)
    {
        var chosen = new HashSet<int>();
        double share = Math.Clamp(cfg.FloodplainShare, 0, 1);
        if (share <= 0 || rivers.Count == 0 || riverCount <= 0) return chosen;

        int width = cfg.ProvinceWidth, height = cfg.ProvinceHeight;

        var impassable = new bool[provinces.Count + 1];
        for (int s = 0; s < provinces.Count; s++)
            if (provinces.Seeds[s].IsImpassable) impassable[order[s]] = true;

        var rng = new Rng(cfg.Seed ^ 0xF100D);
        var reachNoise = new SimplexNoise(rng);
        var edgeNoise = new SimplexNoise(rng);

        int Id(int x, int y) => order[provinces.Label[y * width + x]];
        bool IsRiver(int id) => id > landCount && id <= landCount + riverCount;

        // --- Which stretches of river run through dry country -----------------------------------
        var reaches = new List<(float X, float Y, double Score, bool Dry, double Wet)[]>();
        double bankSearch = Math.Max(6, cfg.Scaled(45));
        double reachFrequency = 1.0 / Math.Max(1, cfg.Scaled(ReachScale));
        foreach (var river in rivers)
        {
            var points = Resample(river.Points, Math.Max(1.5, cfg.Scaled(3)));
            var reach = new (float, float, double, bool, double)[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                var (x, y) = points[i];
                double score = reachNoise.Unit(x * reachFrequency, y * reachFrequency)
                             + DownstreamBonus * i / Math.Max(1, points.Count - 1);
                reach[i] = (x, y, score, DryBanks(x, y), 0);
            }
            reaches.Add(reach);
        }

        var scores = reaches.SelectMany(r => r).Where(p => p.Dry).Select(p => p.Score).ToList();
        if (scores.Count == 0)
        {
            if (paint) Console.WriteLine("  floodplains: no major river crosses dry country");
            return chosen;
        }
        scores.Sort();
        double cut = share >= 1 ? double.NegativeInfinity
            : scores[Math.Min(scores.Count - 1, (int)(scores.Count * (1 - share)))];

        // --- Distance to river water, then how far the flood reaches at each pixel --------------
        var channel = new bool[width * height];
        int channelReach = Math.Max(3, (int)Math.Ceiling(cfg.Scaled(ChannelReach)));
        foreach (var reach in reaches)
            foreach (var point in reach)
                Around(point.X, point.Y, channelReach, i => channel[i] = IsRiver(order[provinces.Label[i]]));
        var distance = RiverDistance();
        var flood = new float[width * height];
        double spacing = Math.Max(1.5, cfg.Scaled(3));
        int minRun = Math.Max(2, (int)(cfg.Scaled(MinRun) / spacing));
        int fade = Math.Max(1, (int)(cfg.Scaled(EndFade) / spacing));
        double strip = Math.Max(2.0, cfg.Scaled(StripReach));
        int stamp = (int)Math.Ceiling(strip * 1.7 * FringeReach + channelReach);

        foreach (var reach in reaches)
        {
            int n = reach.Length;
            var on = new double[n];
            for (int i = 0; i < n;)
            {
                int j = i;
                while (j < n && reach[j].Dry && reach[j].Score >= cut) j++;
                if (j - i >= minRun) for (int k = i; k < j; k++) on[k] = 1;
                i = Math.Max(j, i + 1);
            }

            for (int i = 0; i < n; i++)
            {
                // Windows are clipped at the mouth rather than padded with zeros, so a delta that
                // floods does so right down to the sea.
                double sum = 0; int count = 0;
                for (int k = Math.Max(0, i - fade); k <= Math.Min(n - 1, i + fade); k++) { sum += on[k]; count++; }
                double wet = sum / count;
                if (on[i] == 0 || wet <= 0) continue;
                wet = Math.Clamp((wet - 0.45) / 0.5, 0.05, 1);

                Around(reach[i].X, reach[i].Y, stamp, p => flood[p] = Math.Max(flood[p], (float)wet));
            }
        }

        // --- The baronies with real frontage on a flooded reach ---------------------------------
        var frontage = new int[provinces.Count + 1];
        for (int i = 0; i < flood.Length; i++)
            if (flood[i] > 0.4f && distance[i] is > 0 and <= 4) frontage[order[provinces.Label[i]]]++;

        int needed = Math.Max(3, (int)Math.Round(cfg.Scaled(MinFrontage)));
        for (int id = 1; id <= baronyCount; id++)
            if (frontage[id] >= needed && !impassable[id] && IsDry(provinceTerrain[id])) chosen.Add(id);
        foreach (int id in chosen) provinceTerrain[id] = TerrainClass.Floodplains;

        if (!paint) return chosen;

        // --- The banks themselves ----------------------------------------------------------------
        double coarse = 1.0 / Math.Max(1, cfg.Scaled(70)), fine = 1.0 / Math.Max(1, cfg.Scaled(13));
        long painted = 0;
        Parallel.For(0, height, () => 0L, (y, _, mine) =>
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (flood[i] <= 0 || distance[i] == 0) continue;
                if (terrain[i] is not (TerrainClass.Desert or TerrainClass.Drylands
                    or TerrainClass.Steppe or TerrainClass.Plains)) continue;
                int id = Id(x, y);
                if (id < 1 || id > landCount || impassable[id]) continue;

                // Broad swells decide where the plain is wide and where it pinches out; the fine
                // octave only frays the edge.
                double swell = edgeNoise.Unit(x * coarse, y * coarse);
                double fray = edgeNoise.Unit(x * fine + 311.7, y * fine - 97.1);
                double reach = strip * flood[i] * (2.1 * swell - 0.15 + 0.5 * (fray - 0.5));
                double d = distance[i] / 3.0;

                if (d <= reach) { terrain[i] = TerrainClass.Floodplains; mine++; }
                else if (d <= Math.Max(reach, strip * 0.35 * flood[i]) * FringeReach)
                    terrain[i] = TerrainClass.Oasis;
            }
            return mine;
        }, mine => Interlocked.Add(ref painted, mine));

        Console.WriteLine($"  floodplains: {chosen.Count} baronies ({100.0 * chosen.Count / Math.Max(1, baronyCount):F2}% " +
                          $"of baronies, vanilla 1.8%) on {share:P0} of {scores.Count * spacing:F0} px of dry river, " +
                          $"{painted} px painted");
        return chosen;

        static bool IsDry(TerrainClass t) => t is TerrainClass.Desert or TerrainClass.Drylands;

        void Around(float px, float py, int radius, Action<int> visit)
        {
            int cx = (int)px, cy = (int)py;
            for (int y = Math.Max(0, cy - radius); y <= Math.Min(height - 1, cy + radius); y++)
                for (int x = Math.Max(0, cx - radius); x <= Math.Min(width - 1, cx + radius); x++)
                    if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius) visit(y * width + x);
        }

        // Walks out from the channel to the first land on eight bearings. Dry when most of what it
        // meets is.
        bool DryBanks(float px, float py)
        {
            int dry = 0, other = 0;
            for (int k = 0; k < 8; k++)
            {
                double a = k * Math.PI / 4, ux = Math.Cos(a), uy = Math.Sin(a);
                for (double r = 1; r <= bankSearch; r++)
                {
                    int x = (int)(px + ux * r), y = (int)(py + uy * r);
                    if (x < 0 || y < 0 || x >= width || y >= height) break;
                    int id = Id(x, y);
                    if (IsRiver(id)) continue;
                    if (id >= 1 && id <= landCount)
                    {
                        if (IsDry(provinceTerrain[id])) dry++; else other++;
                    }
                    break;
                }
            }
            return dry > 0 && dry >= other;
        }

        // Chamfer distance to the channel in thirds of a pixel, capped where nothing reads it.
        ushort[] RiverDistance()
        {
            const ushort far = 30000;
            var d = new ushort[width * height];
            Parallel.For(0, d.Length, i => d[i] = channel[i] ? (ushort)0 : far);

            void Relax(int i, int x, int y, int step)
            {
                if (x < 0 || x >= width || y < 0 || y >= height) return;
                int v = d[y * width + x] + step;
                if (v < d[i]) d[i] = (ushort)v;
            }
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x;
                    if (d[i] == 0) continue;
                    Relax(i, x - 1, y, 3); Relax(i, x, y - 1, 3);
                    Relax(i, x - 1, y - 1, 4); Relax(i, x + 1, y - 1, 4);
                }
            for (int y = height - 1; y >= 0; y--)
                for (int x = width - 1; x >= 0; x--)
                {
                    int i = y * width + x;
                    if (d[i] == 0) continue;
                    Relax(i, x + 1, y, 3); Relax(i, x, y + 1, 3);
                    Relax(i, x + 1, y + 1, 4); Relax(i, x - 1, y + 1, 4);
                }
            return d;
        }
    }

    /// <summary>The course at an even spacing, so counts of points are lengths of river.</summary>
    private static List<(float X, float Y)> Resample(List<(float X, float Y)> course, double spacing)
    {
        var points = new List<(float X, float Y)>();
        if (course.Count == 0) return points;
        points.Add(course[0]);
        double owed = spacing;
        for (int i = 1; i < course.Count; i++)
        {
            var (ax, ay) = course[i - 1];
            var (bx, by) = course[i];
            double length = Math.Sqrt((bx - ax) * (double)(bx - ax) + (by - ay) * (double)(by - ay));
            for (; owed <= length; owed += spacing)
            {
                float t = (float)(owed / length);
                points.Add((ax + (bx - ax) * t, ay + (by - ay) * t));
            }
            owed -= length;
        }
        return points;
    }
}
