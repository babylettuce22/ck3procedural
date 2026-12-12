using Ck3MapGen.Config;
using Ck3MapGen.Core;

namespace Ck3MapGen.MapGen;

/// <summary>
/// The frozen half of the impassable auto-cut: the depths of each large polar region walled, as
/// terra incognita beyond the last settled tundra, with a band of passable tundra kept along the
/// tree line and along every coast. See <see cref="MapConfig.PolarWalls"/>.
///
/// Why the tundra and not just the ice cap: measured 2026-12-11 on four worlds (h121 and tectonic
/// at the default latitudes, a Northern pangaea and a whole-globe continents map), Koppen ice cap
/// (warmest month under 0 °C) is at most 1.2% of land, one smooth blob, while tundra is 4–19% and
/// is painted as the Arctic class, so as the ice sheet. Walling only the ice cap moved almost
/// nothing.
///
/// Three steps, all on the province raster:
/// <list type="number">
/// <item>Depth: the distance from the tree line (the nearest land that is not polar, the sea not
/// counting as an edge) and the distance from water (the sea or a lake). Polar ground further from
/// the tree line than <see cref="MapConfig.PolarWallTreeLineReach"/> barony widths and further from
/// water than <see cref="MapConfig.PolarWallCoastReach"/> is wall. Both reaches shrink to half on
/// ground whose warmest month is at freezing, so the wall reaches further out where it is
/// coldest, and a seeded wobble swells and roughens every edge: the climate grid is coarse, so the
/// tree line alone is a smooth latitude curve.</item>
/// <item>Clean, as the desert walls do: close gaps, open hairlines, fill small enclosed holes,
/// then drop walls under <see cref="MapConfig.PolarWallMinBaronies"/>. Past
/// <see cref="MapConfig.PolarWallMaxShareOfLand"/> the reaches are widened and all of it run again.</item>
/// <item>Pockets: passable ground the walls seal off from the land the mountains had left joined
/// is filled into the wall when it is under <see cref="PocketFillBaronies"/>. A larger pocket is
/// left and logged: the coast strip keeps every shore passable, so a sealed pocket of any size
/// means the strip pinched shut, which the wobble's floor is there to prevent.</item>
/// </list>
/// </summary>
public static class PolarWalls
{
    /// <summary>How far a wall's edge swells and pinches, as a share of its reach: slowly, over a
    /// few barony widths, and finely, over a fraction of one.</summary>
    private const double SwellShare = 0.4, RoughShare = 0.08;

    /// <summary>Wavelengths of the swell and the roughness, in barony widths.</summary>
    private const double SwellWavelength = 3, RoughWavelength = 1.0;

    /// <summary>Passable pockets the walls seal off smaller than this, in baronies, are filled.</summary>
    private const double PocketFillBaronies = 3;

    /// <summary>The warmest month, °C, at which polar ground ends: Koppen's tree line.</summary>
    private const float TreeLineC = 10f;

    /// <summary>How many times the reaches are widened before giving up on the share cap.</summary>
    private const int CapTries = 12;

    /// <summary>Noise stream for the edges.</summary>
    private const int EdgeStream = 0x0DE7;

    public sealed record Result(bool[] Mask, long Pixels, double Share, int Walls, int PocketsFilled,
        int PocketsLeft);

    /// <summary>
    /// The polar walls, or null when there are none. <paramref name="others"/> is the walls drawn
    /// before this pass (the mountains, the deserts), or null; polar walls never overlap them, and
    /// holes against them count as enclosed.
    /// </summary>
    public static Result? Build(byte[] landMask, ClimateField climate, bool[]? others,
        int width, int height, MapConfig cfg)
    {
        if (!cfg.PolarWalls) return null;
        int n = width * height;
        if (climate.Width != width || climate.Height != height || climate.WarmC.Length != n) return null;

        var land = new byte[n];
        var polar = new bool[n];
        long landTotal = 0, polarTotal = 0;
        for (int i = 0; i < n; i++)
        {
            if (landMask[i] == 0) continue;
            land[i] = 1;
            landTotal++;
            if (IsPolar(climate, i)) { polar[i] = true; polarTotal++; }
        }
        if (landTotal == 0 || polarTotal == 0) return null;

        double barony = cfg.BaronyPixels;
        double baronyWidth = Math.Sqrt(barony);
        var treeLine = Chamfer(land, polar, width, height, fromNonPolarLand: true);
        var coast = Chamfer(land, polar, width, height, fromNonPolarLand: false);
        var wobble = Wobble(polar, width, height, baronyWidth, cfg.Seed);

        int radius = Math.Max(1, (int)Math.Round(Math.Sqrt(barony / Math.PI)));
        int close = Math.Max(2, (int)Math.Round(cfg.Scaled(4.5)));
        int open = Math.Max(Math.Max(1, close / 2), radius / 4);
        double treeReach = Math.Max(0, cfg.PolarWallTreeLineReach) * baronyWidth;
        double coastReach = Math.Max(0, cfg.PolarWallCoastReach) * baronyWidth;
        double cap = Math.Clamp(cfg.PolarWallMaxShareOfLand, 0, 0.9);
        double minWall = Math.Max(1, cfg.PolarWallMinBaronies) * barony;

        bool[] mask = [];
        long pixels = 0;
        int walls = 0;
        for (int attempt = 0; attempt < CapTries; attempt++)
        {
            (mask, pixels, walls) = Walls(climate, polar, treeLine, coast, wobble, land, others, width, height,
                treeReach, coastReach, close, open, barony, minWall);
            if (pixels <= cap * landTotal || attempt == CapTries - 1) break;
            treeReach *= 1.25;
        }
        if (pixels > cap * landTotal)
        {
            Console.WriteLine($"  polar walls: none — even {treeReach / baronyWidth:0.#} baronies from the tree line they " +
                              $"took {(double)pixels / landTotal:P1} of land, over the {cap:P0} cap");
            return null;
        }
        if (pixels == 0)
        {
            long deep = 0;
            for (int i = 0; i < n; i++)
                if (polar[i] && treeLine[i] > treeReach * Shrink(climate, i) && coast[i] > coastReach * Shrink(climate, i))
                    deep++;
            Console.WriteLine($"  polar walls: none (polar {(double)polarTotal / landTotal:P1} of land, of that deep " +
                              $"inland {(double)deep / landTotal:P1}; nothing left as a wall of " +
                              $"{cfg.PolarWallMinBaronies:0.#} baronies)");
            return null;
        }

        var (filled, left) = Pockets(mask, land, others, width, height, barony);

        var (parts, sizes) = ImpassableAutoCut.Label(mask, width, height);
        pixels = 0;
        walls = 0;
        foreach (int size in sizes) if (size >= barony) walls++;
        for (int i = 0; i < n; i++)
        {
            int p = parts[i];
            if (p == 0) continue;
            if (sizes[p - 1] < barony) mask[i] = false;
            else pixels++;
        }
        if (pixels == 0) return null;

        double share = (double)pixels / landTotal;
        Console.WriteLine($"  polar walls: {share:P1} of land in {walls} wall(s) (polar {(double)polarTotal / landTotal:P1}; " +
                          $"over {treeReach / baronyWidth:0.#} baronies from the tree line and " +
                          $"{coastReach / baronyWidth:0.#} from water); {filled} sealed pocket(s) filled" +
                          (left > 0 ? $", {left} sealed pocket(s) left passable" : ""));
        return new Result(mask, pixels, share, walls, filled, left);
    }

    /// <summary>Polar by the Koppen test the terrain classes use: warmest month under 10 °C.</summary>
    private static bool IsPolar(ClimateField c, int i)
        => Koppen.IsPolar(Koppen.Classify(c.WarmC[i], c.ColdC[i], c.MeanC[i], c.AnnualMm[i],
            c.SummerMm[i], c.WinterMm[i]));

    /// <summary>The reaches' multiplier at one pixel: 1 at the tree line, half where the warmest
    /// month is at freezing or colder.</summary>
    private static double Shrink(ClimateField c, int i)
        => 0.5 + 0.5 * Math.Clamp(c.WarmC[i] / TreeLineC, 0f, 1f);

    /// <summary>
    /// Pixel distance, by a (1, √2) chamfer: from the nearest land that is not polar
    /// (<paramref name="fromNonPolarLand"/>, the tree line, measured through anything, sea
    /// included, so an Arctic island across a strait is as deep as the strait is wide), or from the
    /// nearest water.
    /// </summary>
    private static float[] Chamfer(byte[] land, bool[] polar, int width, int height, bool fromNonPolarLand)
    {
        int n = width * height;
        var dist = new float[n];
        for (int i = 0; i < n; i++)
        {
            bool source = fromNonPolarLand ? land[i] == 1 && !polar[i] : land[i] == 0;
            dist[i] = source ? 0f : float.PositiveInfinity;
        }

        const float D = 1.41421356f;
        for (int y = 0; y < height; y++)
            for (int x = 0, i = y * width; x < width; x++, i++)
            {
                if (dist[i] == 0f) continue;
                float v = dist[i];
                if (x > 0) v = Math.Min(v, dist[i - 1] + 1f);
                if (y > 0)
                {
                    v = Math.Min(v, dist[i - width] + 1f);
                    if (x > 0) v = Math.Min(v, dist[i - width - 1] + D);
                    if (x + 1 < width) v = Math.Min(v, dist[i - width + 1] + D);
                }
                dist[i] = v;
            }
        for (int y = height - 1; y >= 0; y--)
            for (int x = width - 1, i = y * width + x; x >= 0; x--, i--)
            {
                if (dist[i] == 0f) continue;
                float v = dist[i];
                if (x + 1 < width) v = Math.Min(v, dist[i + 1] + 1f);
                if (y + 1 < height)
                {
                    v = Math.Min(v, dist[i + width] + 1f);
                    if (x + 1 < width) v = Math.Min(v, dist[i + width + 1] + D);
                    if (x > 0) v = Math.Min(v, dist[i + width - 1] + D);
                }
                dist[i] = v;
            }
        return dist;
    }

    /// <summary>
    /// The multiplier on both reaches at each polar pixel: 1 ± <see cref="SwellShare"/> over
    /// <see cref="SwellWavelength"/> barony widths, ± <see cref="RoughShare"/> over
    /// <see cref="RoughWavelength"/>. Seeded by the world. 1 off polar ground, where it is never read.
    /// </summary>
    private static float[] Wobble(bool[] polar, int width, int height, double baronyWidth, int seed)
    {
        var noise = new SimplexNoise(Rng.For(seed, EdgeStream, 0));
        double swell = 1.0 / (SwellWavelength * baronyWidth), rough = 1.0 / (RoughWavelength * baronyWidth);
        var w = new float[width * height];
        Parallel.For(0, height, y =>
        {
            for (int x = 0, i = y * width; x < width; x++, i++)
            {
                if (!polar[i]) { w[i] = 1f; continue; }
                w[i] = (float)(1 + SwellShare * noise.Noise2D(x * swell, y * swell)
                                 + RoughShare * noise.Noise2D(x * rough + 101.7, y * rough - 57.3));
            }
        });
        return w;
    }

    /// <summary>The raw walls at one pair of reaches, cleaned, with walls under the size floor dropped.</summary>
    private static (bool[] Mask, long Pixels, int Walls) Walls(ClimateField climate, bool[] polar, float[] treeLine,
        float[] coast, float[] wobble, byte[] land, bool[]? others, int width, int height, double treeReach,
        double coastReach, int close, int open, double barony, double minWall)
    {
        int n = width * height;
        var raw = new bool[n];
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                if (!polar[i]) continue;
                double k = Shrink(climate, i) * wobble[i];
                if (treeLine[i] > treeReach * k && coast[i] > coastReach * k) raw[i] = true;
            }
        });

        var mask = ImpassableAutoCut.Erode(ImpassableAutoCut.Dilate(raw, width, height, close), width, height, close);
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
                mask[i] &= land[i] == 1 && polar[i] && (others is null || !others[i]);
        });
        mask = ImpassableAutoCut.Dilate(ImpassableAutoCut.Erode(mask, width, height, open), width, height, open);
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
                mask[i] &= land[i] == 1 && polar[i] && (others is null || !others[i]);
        });

        if (others is not null)
        {
            var both = new bool[n];
            for (int i = 0; i < n; i++) both[i] = mask[i] || others[i];
            ImpassableAutoCut.FillHoles(both, land, width, height, (int)Math.Ceiling(barony));
            for (int i = 0; i < n; i++) mask[i] = both[i] && !others[i];
        }
        else ImpassableAutoCut.FillHoles(mask, land, width, height, (int)Math.Ceiling(barony));

        var (parts, sizes) = ImpassableAutoCut.Label(mask, width, height);
        long pixels = 0;
        int walls = 0;
        foreach (int size in sizes) if (size >= minWall) walls++;
        for (int i = 0; i < n; i++)
        {
            int p = parts[i];
            if (p == 0) continue;
            if (sizes[p - 1] < minWall) mask[i] = false;
            else pixels++;
        }
        return (mask, pixels, walls);
    }

    /// <summary>
    /// Fills the passable pockets the polar walls cut off from the rest of their land (land outside
    /// the earlier walls, four-connected) when they are under <see cref="PocketFillBaronies"/>; the
    /// largest pocket of each piece of land is the mainland and is never filled. Returns how many
    /// were filled and how many larger ones were left.
    /// </summary>
    private static (int Filled, int Left) Pockets(bool[] mask, byte[] land, bool[]? others, int width, int height,
        double barony)
    {
        int n = width * height;
        var before = new bool[n];
        var after = new bool[n];
        for (int i = 0; i < n; i++)
        {
            before[i] = land[i] == 1 && (others is null || !others[i]);
            after[i] = before[i] && !mask[i];
        }
        var (regions, _) = ImpassableAutoCut.Label(before, width, height);
        var (pockets, pocketSizes) = ImpassableAutoCut.Label(after, width, height);

        var pocketRegion = new int[pocketSizes.Count];
        for (int i = 0; i < n; i++)
            if (pockets[i] != 0) pocketRegion[pockets[i] - 1] = regions[i];
        var largest = new Dictionary<int, int>();
        for (int p = 0; p < pocketSizes.Count; p++)
        {
            int r = pocketRegion[p];
            if (!largest.TryGetValue(r, out int best) || pocketSizes[p] > pocketSizes[best - 1]) largest[r] = p + 1;
        }

        var fill = new HashSet<int>();
        int left = 0;
        for (int p = 0; p < pocketSizes.Count; p++)
        {
            if (largest[pocketRegion[p]] == p + 1) continue;
            if (pocketSizes[p] < PocketFillBaronies * barony) fill.Add(p + 1);
            else left++;
        }
        if (fill.Count > 0)
            for (int i = 0; i < n; i++)
                if (pockets[i] != 0 && fill.Contains(pockets[i])) mask[i] = true;
        return (fill.Count, left);
    }
}
