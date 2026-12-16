using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

/// <summary>
/// Places the dry-country boulders as outcrops: one big rock, a few medium ones leaning on it and a
/// fringe of small ones, with mostly bare ground in between.
///
/// They used to be rolled one per pixel like a tree, which read as thrown about: evenly spread, all
/// about one size, and only ever on level ground, the one place loose rock does not come from. Here
/// the ground decides. A site is scored on what is around it: a crest standing above its
/// surroundings, or the foot of something higher, where rock breaks out or rolls to. Open flats keep
/// a twentieth of the chance, so an outcrop in the middle of a plain is rare but possible.
///
/// Each outcrop is stretched along the contour, so on a slope it reads as one broken ledge, and its
/// large rocks share a heading. The small ones drift downhill. <c>snap_to_terrain</c> on the meshes
/// (BaseFilesToCopy/Core/gfx/models/mapitems/cliffs) bends every rock to the ground under it, which
/// is what allows sites this sloped.
/// </summary>
internal static class RockOutcrops
{
    /// <summary>Side of the square, in world units, that gets one candidate site.</summary>
    private const int Cell = 4;

    /// <summary>Least distance between two outcrops, in world units.</summary>
    private const double Spacing = 15;

    /// <summary>Bucket for the spacing search: its diagonal is under <see cref="Spacing"/>, so one holds one outcrop.</summary>
    private const double BucketSide = 10;

    /// <summary>
    /// Outcrops aimed for per unit of habitat density, over the whole map. The scores only say where
    /// they go: how high they run depends on how rugged the world's dry country is, and at a fixed
    /// rate a gently rolling one came out with a third of the outcrops of a hilly one.
    /// </summary>
    private const double OutcropShare = 0.26;

    /// <summary>Ceiling on the rate that aim may ask for, so a dead-flat desert stays nearly bare.</summary>
    private const double MaxGain = 8;

    /// <summary>Lone rocks per unit of habitat density, anywhere in the habitat.</summary>
    private const double LonerGain = 0.12;

    /// <summary>How far from the map edge and from its own centre a site is judged, in world units.</summary>
    private const int Reach = 12;

    /// <summary>Most relief under one rock, in world units, over a one-pixel radius.</summary>
    private const float MaxRelief = 2.5f;

    private const int HoldingClearance = 8, RoadClearance = 3;

    // Indices into the generator's mesh list.
    private const int StandingStone = 0, LowBoulder = 1, BroadBoulder = 2;

    /// <param name="density">Instances per province pixel by terrain class, zero off the habitat.</param>
    /// <param name="riverDistance">Distance to major-river water, or null; see TreeWriter.</param>
    /// <returns>One list per mesh, positions in image-space province pixels, and the outcrop count.</returns>
    public static (List<(double X, double Y, float Angle, float Scale)>[] Rocks, int Outcrops) Place(
        MapConfig cfg, TerrainClass[] terrain, float[] elevation, double[] density,
        byte[]? riverDistance, int riverSetback, ProvinceAnchor.Anchors anchors,
        IReadOnlyList<List<(double X, double Y)>> roadLines, Rng rng)
    {
        int width = cfg.ProvinceWidth, height = cfg.ProvinceHeight;
        var rocks = new List<(double X, double Y, float Angle, float Scale)>[] { [], [], [] };

        // Drawn up front and in order, so scoring can run in parallel without touching the stream.
        int cols = width / Cell, rows = height / Cell;
        var sites = new (float X, float Y, float Roll, float LonerRoll)[cols * rows];
        for (int i = 0; i < sites.Length; i++)
            sites[i] = (i % cols * Cell + rng.Float(0, Cell), i / cols * Cell + rng.Float(0, Cell),
                rng.Float(), rng.Float());

        // Habitat density over each site's cell, and that times its score.
        var habitat = new float[sites.Length];
        var weight = new float[sites.Length];
        Parallel.For(0, rows, row =>
        {
            for (int i = row * cols; i < (row + 1) * cols; i++)
            {
                double here = Habitat(sites[i].X, sites[i].Y) * Cell * Cell;
                if (here <= 0) continue;
                habitat[i] = (float)here;
                weight[i] = (float)(here * Score(sites[i].X, sites[i].Y));
            }
        });

        double totalHabitat = 0, totalWeight = 0;
        for (int i = 0; i < sites.Length; i++) { totalHabitat += habitat[i]; totalWeight += weight[i]; }
        double gain = totalWeight > 0 ? Math.Min(MaxGain, OutcropShare * totalHabitat / totalWeight) : 0;

        var order = new List<int>();
        var lone = new HashSet<int>();
        for (int i = 0; i < sites.Length; i++)
        {
            if (sites[i].Roll < weight[i] * gain) order.Add(i);
            else if (sites[i].LonerRoll < habitat[i] * LonerGain) { order.Add(i); lone.Add(i); }
        }
        // Scan order would let the north-western of any two crowded sites win every time.
        rng.Shuffle(order);

        var clear = KeepClear(width, height, anchors, roadLines);
        int bucketCols = (int)(width / BucketSide) + 1;
        var placed = new Dictionary<int, (double X, double Y)>();
        int outcrops = 0;

        foreach (int i in order)
        {
            double x = sites[i].X, y = sites[i].Y;
            if (lone.Contains(i))
            {
                double size = rng.NextDouble();
                Add(x, y, Turn(), 0.3 + 0.4 * size * size, rng.Chance(0.5) ? LowBoulder : BroadBoulder);
            }
            else if (!Crowded(x, y) && Outcrop(x, y))
            {
                placed[Bucket(x, y)] = (x, y);
                outcrops++;
            }
        }

        return (rocks, outcrops);

        bool Outcrop(double x, double y)
        {
            var (gx, gy) = Gradient(x, y);
            double slope = Math.Sqrt(gx * gx + gy * gy);

            // Along the contour, and downhill across it. On the flat there is no contour to follow.
            double along = slope > 0.08 ? Math.Atan2(gx, -gy) : rng.Double(0, Math.PI);
            double ax = Math.Cos(along), ay = Math.Sin(along), dx = -ay, dy = ax;
            if (dx * gx + dy * gy > 0) (dx, dy) = (-dx, -dy);

            double size = Math.Pow(rng.NextDouble(), 1.6); // mostly modest outcrops, a few large
            double main = 1.05 + 0.85 * size;
            double heading = Turn();

            // The standing stone only ever as a centrepiece; alone on a plain it looks like a menhir.
            if (!Add(x, y, heading + Normal() * 0.35, main, rng.Chance(0.15) ? StandingStone : BroadBoulder))
                return false;

            int medium = rng.Int(2, 3) + (int)Math.Round(2 * size);
            for (int n = 0; n < medium; n++)
            {
                double s = rng.Double(0.5, 0.9) * main;
                double reach = (main * 0.95 + s * rng.Double(0.35, 1.0)) * rng.Double(0.75, 1.25)
                               * (rng.Chance(0.5) ? 1 : -1);
                double across = (0.1 + 0.6 * Normal()) * main;
                Add(x + ax * reach + dx * across, y + ay * reach + dy * across,
                    heading + Normal() * 0.35, s, rng.Int(0, 2) == 0 ? LowBoulder : BroadBoulder);
            }

            int small = rng.Int(3, 5) + (int)Math.Round(4 * size);
            for (int n = 0; n < small; n++)
            {
                double t = rng.NextDouble(), s = 0.3 + 0.35 * t * t;
                double reach = Normal() * 2.6 * main, across = (0.8 + 1.3 * Normal()) * main;
                double ox = ax * reach + dx * across, oy = ay * reach + dy * across;

                // Out from under the big one, where it would only be a lump in its side.
                double distance = Math.Sqrt(ox * ox + oy * oy), least = main * 1.35;
                if (distance < least)
                {
                    double push = least * rng.Double(1, 1.3) / Math.Max(distance, 0.01);
                    ox *= push;
                    oy *= push;
                }
                Add(x + ox, y + oy, Turn(), s, rng.Chance(0.5) ? LowBoulder : BroadBoulder);
            }
            return true;
        }

        bool Add(double x, double y, double angle, double scale, int mesh)
        {
            if (x < 1 || y < 1 || x >= width - 1 || y >= height - 1) return false;
            int i = (int)y * width + (int)x;
            if (!Stands(terrain[i]) || clear[i]) return false;
            if (riverDistance is not null && riverDistance[i] <= riverSetback) return false;
            if (!ScatterGround.IsDryLand(elevation, cfg, x, y)) return false;
            if (!ScatterGround.IsFlatEnough(elevation, cfg, x, y, 1, MaxRelief)) return false;
            rocks[mesh].Add((x, y, (float)angle, (float)scale));
            return true;
        }

        // Stony slopes inside dry country are classed as hills or mountains, and are where rock
        // belongs most; Habitat keeps those of other climates out.
        bool Stands(TerrainClass t) => density[(int)t] > 0
            || t is TerrainClass.Hills or TerrainClass.Mountains or TerrainClass.DesertMountains;

        double Habitat(double x, double y)
        {
            if (x < Reach + 2 || y < Reach + 2 || x >= width - Reach - 2 || y >= height - Reach - 2) return 0;
            if (!Stands(terrain[(int)y * width + (int)x])) return 0;
            double sum = 0;
            for (int oy = -6; oy <= 6; oy += 6)
                for (int ox = -6; ox <= 6; ox += 6)
                    sum += density[(int)terrain[((int)y + oy) * width + (int)x + ox]];
            return sum / 9;
        }

        double Score(double x, double y)
        {
            double here = Smoothed(x, y), around = here, highest = here;
            for (int n = 0; n < 8; n++)
            {
                double c = Math.Cos(n * Math.PI / 4), s = Math.Sin(n * Math.PI / 4);
                double near = Height(x + c * 6, y + s * 6), far = Height(x + c * Reach, y + s * Reach);
                around += near + far;
                highest = Math.Max(highest, Math.Max(near, Height(x + c * 8, y + s * 8)));
            }
            around /= 17;

            var (gx, gy) = Gradient(x, y);
            double slope = Math.Sqrt(gx * gx + gy * gy);
            double crest = Ramp(0.5, 1.8, here - around);
            double foot = Ramp(1.2, 4, highest - here) * (1 - Ramp(0.35, 0.8, slope));
            return (0.05 + Math.Max(crest, foot)) * (1 - Ramp(0.9, 1.4, slope));
        }

        // Rendered height, with the sea bed raised to the waterline: a beach is not a crest.
        double Height(double x, double y)
        {
            float h = ScatterGround.SampleHeight(elevation, cfg, x, y);
            return float.IsNaN(h) ? 0 : ScatterGround.WorldHeight(Math.Max(h, cfg.Limits.SeaLevelUpper + 1), cfg);
        }

        double Smoothed(double x, double y)
        {
            double sum = 0;
            for (int oy = -1; oy <= 1; oy++)
                for (int ox = -1; ox <= 1; ox++)
                    sum += Height(x + ox * 1.5, y + oy * 1.5);
            return sum / 9;
        }

        (double X, double Y) Gradient(double x, double y)
            => ((Smoothed(x + 1.5, y) - Smoothed(x - 1.5, y)) / 3, (Smoothed(x, y + 1.5) - Smoothed(x, y - 1.5)) / 3);

        int Bucket(double x, double y) => (int)(y / BucketSide) * bucketCols + (int)(x / BucketSide);

        bool Crowded(double x, double y)
        {
            int b = Bucket(x, y);
            for (int oy = -2; oy <= 2; oy++)
                for (int ox = -2; ox <= 2; ox++)
                    if (placed.TryGetValue(b + oy * bucketCols + ox, out var other)
                        && (other.X - x) * (other.X - x) + (other.Y - y) * (other.Y - y) < Spacing * Spacing)
                        return true;
            return false;
        }

        double Turn() => rng.NextDouble() * Math.Tau;

        double Normal() => Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(rng.NextDouble() * Math.Tau);
    }

    /// <summary>
    /// Ground a rock would be in the way on: holdings, special buildings and drawn roads. A lone
    /// boulder beside a castle was never noticed; a whole outcrop through one would be.
    /// </summary>
    private static bool[] KeepClear(int width, int height, ProvinceAnchor.Anchors anchors,
        IReadOnlyList<List<(double X, double Y)>> roadLines)
    {
        var clear = new bool[width * height];
        foreach (var (x, y) in anchors.Holding) Stamp(x, y, HoldingClearance);
        foreach (var (x, y) in anchors.Special) Stamp(x, y, HoldingClearance);
        foreach (var line in roadLines)
            for (int i = 1; i < line.Count; i++)
            {
                var (x0, y0) = line[i - 1];
                var (x1, y1) = line[i];
                int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0))));
                for (int s = 0; s <= steps; s++)
                    Stamp(x0 + (x1 - x0) * s / steps, y0 + (y1 - y0) * s / steps, RoadClearance);
            }
        return clear;

        void Stamp(double cx, double cy, int radius)
        {
            for (int y = Math.Max(0, (int)cy - radius); y <= Math.Min(height - 1, (int)cy + radius); y++)
                for (int x = Math.Max(0, (int)cx - radius); x <= Math.Min(width - 1, (int)cx + radius); x++)
                    if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius) clear[y * width + x] = true;
        }
    }

    private static double Ramp(double from, double to, double value)
    {
        double t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
