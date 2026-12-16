using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

/// <summary>
/// Places every tree as part of a stand: solid woods with real clearings, copses on open ground,
/// and bare land between them.
///
/// Trees used to be rolled per pixel, one species at a time. No species knew where the others
/// stood, so canopies piled up in one spot and left a gap in the next, and no ground was ever quite
/// empty: in forest, 1% of 16-unit squares had no tree against vanilla's 37%, on dry ground 29%
/// against 73%. Vanilla paints masses with edges, and spaces the trees evenly inside them.
///
/// So the question is asked the other way round. The density table still says how many trees a
/// place should carry; divided by how many a closed stand holds, that is the share of the ground
/// under trees, and a noise field decides which ground. Inside a stand the trees keep a minimum
/// distance, wider at the edge. The field is <see cref="CanopyField"/> at heart, the one the
/// terrain painter lays its forest floor from, so the woods stand on their own ground.
/// </summary>
internal static class TreeStands
{
    /// <summary>The sort of tree a stand is made of. Variants of one sort mix freely within it.</summary>
    internal enum Family { None = -1, Broadleaf, Conifer, Cypress, Palm, Jungle }

    /// <param name="Density">Trees per province pixel by terrain class, before climate.</param>
    /// <param name="Climate">Multiplier on that by Koppen class.</param>
    internal sealed record Species(Family Family, double[] Density, double[] Climate, int Meshes,
        double MinScale, double MaxScale, int Footprint, float MaxRelief);

    /// <param name="Trees">For each species one list per mesh, positions in image-space province pixels.</param>
    /// <param name="Steep">Trees refused for the ground under them.</param>
    internal sealed record Result(List<(double X, double Y, float Angle, float Scale)>[][] Trees, long Steep);

    /// <summary>
    /// How closely each family stands, in world units. Distance is the least a tree keeps from its
    /// neighbours in the heart of a stand, Spread what is randomly added to it: measured over
    /// vanilla, broadleaf sits about 1.9 apart, pine 2.9 and jungle 2.7. Packed is the trees per
    /// province pixel those distances come to, and Most the share of the ground they may cover.
    /// Jungle is nearly unbroken in vanilla, where every other wood is about a third clearings.
    /// </summary>
    private static readonly (double Distance, double Spread, double Packed, double Most)[] Packing =
    [
        (1.45, 0.9, 0.165, 0.70), // Broadleaf
        (2.10, 0.9, 0.095, 0.72), // Conifer
        (1.60, 0.9, 0.150, 0.70), // Cypress
        (1.40, 0.9, 0.170, 0.80), // Palm
        (2.20, 0.9, 0.085, 0.86), // Jungle
    ];

    private const int Families = 5;

    /// <summary>Side of the square, in world units, the density and the stand field are worked out on.</summary>
    private const int Cell = 4;

    /// <summary>Cells the density is averaged over each way, so a wood's edge is not a terrain pixel's.</summary>
    private const int Soften = 2;

    /// <summary>
    /// Side of the block one worker fills, in world units. Blocks are filled in four passes, no two
    /// in a pass touching, so each can read its neighbours' trees without the result depending on
    /// which thread ran first. Has to exceed <see cref="LoneDistance"/> and divide by <see cref="Cell"/>.
    /// </summary>
    private const int Block = 64;

    /// <summary>Tries per cell. More would fill a stand no further at these distances.</summary>
    private const int Tries = 30;

    /// <summary>Lone trees on open ground, as a share of its density, and how far apart they keep.</summary>
    private const double LoneShare = 0.06, LoneDistance = 6;

    private const int HoldingClearance = 5, RoadClearance = 2;

    /// <summary>Decorrelates these draws from anything else seeded from the same map seed.</summary>
    private const int Stream = 0x57A2D;

    /// <param name="riverDistance">Distance to major-river water, or null; see TreeWriter.</param>
    public static Result Place(MapConfig cfg, Species[] species, TerrainClass[] terrain, KoppenClass[] climate,
        float[] elevation, byte[]? riverDistance, int riverSetback, ProvinceAnchor.Anchors anchors,
        IReadOnlyList<List<(double X, double Y)>> roadLines)
    {
        int width = cfg.ProvinceWidth, height = cfg.ProvinceHeight;
        int cols = (width + Cell - 1) / Cell, rows = (height + Cell - 1) / Cell;

        // 1. What each cell should carry, by family.
        int terrains = Enum.GetValues<TerrainClass>().Length, climates = Enum.GetValues<KoppenClass>().Length;
        var table = new float[terrains * climates * Families];
        foreach (var s in species)
            for (int t = 0; t < terrains; t++)
                for (int k = 0; k < climates; k++)
                    table[(t * climates + k) * Families + (int)s.Family] += (float)(s.Density[t] * s.Climate[k]);

        var ground = new float[cols * rows]; // world height
        var dry = new bool[cols * rows];
        var density = new float[Families][];
        for (int f = 0; f < Families; f++) density[f] = new float[cols * rows];
        Parallel.For(0, rows, row =>
        {
            for (int col = 0; col < cols; col++)
            {
                int c = row * cols + col;
                int x1 = Math.Min(width, (col + 1) * Cell), y1 = Math.Min(height, (row + 1) * Cell);
                ground[c] = HeightAt(Math.Min(width - 1, col * Cell + Cell / 2), Math.Min(height - 1, row * Cell + Cell / 2));
                float treeLine = (float)TreeLine(ground[c]);
                for (int y = row * Cell; y < y1; y++)
                    for (int x = col * Cell; x < x1; x++)
                    {
                        int i = y * width + x;
                        var t = terrain[i];
                        if (t != TerrainClass.Sea) dry[c] = true;
                        float share = (t == TerrainClass.Mountains ? treeLine : 1f) / (Cell * Cell);
                        int at = ((int)t * climates + (int)climate[i]) * Families;
                        for (int f = 0; f < Families; f++) density[f][c] += table[at + f] * share;
                    }
            }
        });
        for (int f = 0; f < Families; f++) density[f] = Blur(density[f], Soften);

        // 2. Where the stands are: a field with zero mean and unit spread, cut where it leaves the
        // wanted share above the line. Woods are cut from broad shapes and copses from small ones.
        var canopy = CanopyField.Create(cfg);
        var detail = new SimplexNoise(Rng.For(cfg.Seed, Stream, 1));
        var mixture = new SimplexNoise(Rng.For(cfg.Seed, Stream, 2));
        var around = Blur(ground, 4);
        float[] broad = new float[cols * rows], small = new float[cols * rows];
        Parallel.For(0, rows, row =>
        {
            for (int col = 0; col < cols; col++)
            {
                int c = row * cols + col;
                if (!dry[c]) continue;
                double x = (col + 0.5) * Cell, y = (row + 0.5) * Cell;
                broad[c] = (float)CanopyField.At(canopy, x, y);
                small[c] = (float)Field.Fbm(detail, x / 30, y / 30, 2);
            }
        });
        Standardise(broad);
        Standardise(small);
        Parallel.For(0, rows, row =>
        {
            for (int c = row * cols; c < (row + 1) * cols; c++)
            {
                if (!dry[c]) continue;
                // Trees gather in the folds of the land and leave its brows bare.
                double hollow = Math.Clamp((around[c] - ground[c]) / 1.2, -1, 1), b = broad[c], s = small[c];
                broad[c] = (float)(b + 0.35 * s + 0.25 * hollow);
                small[c] = (float)(0.95 * s + 0.45 * b + 0.35 * hollow);
            }
        });
        Standardise(broad);
        Standardise(small);

        // Above zero is inside a stand, and higher is deeper in. Closeness is the factor on
        // distances where the table asks for more trees than closed stands can hold.
        const float Barren = -9;
        float[] depth = new float[cols * rows], closeness = new float[cols * rows], wooded = new float[cols * rows];
        Parallel.For(0, rows, row =>
        {
            for (int c = row * cols; c < (row + 1) * cols; c++)
            {
                depth[c] = Barren;
                closeness[c] = 1;
                if (!dry[c]) continue;
                double wanted = 0, most = 0;
                for (int f = 0; f < Families; f++)
                {
                    double part = density[f][c] / Packing[f].Packed;
                    wanted += part;
                    most += part * Packing[f].Most;
                }
                if (wanted <= 0) continue;
                most /= wanted;
                double wood = Ramp(0.15, 0.40, wanted);
                double field = wood * broad[c] + Math.Sqrt(1 - wood * wood) * small[c];
                depth[c] = (float)(field - Quantile(1 - Math.Min(wanted, most)));
                closeness[c] = (float)(1 / Math.Sqrt(Math.Clamp(wanted / most, 1, 1.8)));
                wooded[c] = (float)wood;
            }
        });

        // 3. Fill them.
        var clear = ScatterGround.KeepClear(width, height, anchors, roadLines, HoldingClearance, RoadClearance);
        var taken = new ushort[width * height]; // where in its pixel a tree stands, 8 bits each way; 0 is none
        int blockCols = (width + Block - 1) / Block, blockRows = (height + Block - 1) / Block;
        var blocks = new List<(int Species, int Mesh, double X, double Y, float Angle, float Scale)>[blockCols * blockRows];
        long steep = 0;
        for (int pass = 0; pass < 4; pass++)
        {
            int oddCol = pass & 1, oddRow = pass >> 1;
            Parallel.For(0, blocks.Length, b =>
            {
                if (b % blockCols % 2 == oddCol && b / blockCols % 2 == oddRow) blocks[b] = Fill(b);
            });
        }

        var trees = Array.ConvertAll(species, s =>
        {
            var meshes = new List<(double X, double Y, float Angle, float Scale)>[s.Meshes];
            for (int m = 0; m < meshes.Length; m++) meshes[m] = [];
            return meshes;
        });
        foreach (var block in blocks)
            foreach (var (s, m, x, y, angle, scale) in block) trees[s][m].Add((x, y, angle, scale));
        return new Result(trees, steep);

        List<(int, int, double, double, float, float)> Fill(int b)
        {
            var found = new List<(int, int, double, double, float, float)>();
            int left = b % blockCols * Block / Cell, top = b / blockCols * Block / Cell;
            int right = Math.Min(cols, left + Block / Cell), bottom = Math.Min(rows, top + Block / Cell);

            var open = new List<int>();
            for (int row = top; row < bottom; row++)
                for (int col = left; col < right; col++)
                    if (depth[row * cols + col] > Barren) open.Add(row * cols + col);
            if (open.Count == 0) return found;

            var rng = Rng.For(cfg.Seed, Stream, 16 + b);
            rng.Shuffle(open); // in scan order a cell's far side always meets its neighbour first
            var weight = new double[Families];
            var chance = new double[species.Length];
            long rejected = 0;

            // Round by round: filling each cell before starting the next would show the grid.
            for (int round = 0; round < Tries; round++)
                foreach (int c in open)
                {
                    double x = (c % cols + rng.NextDouble()) * Cell, y = (c / cols + rng.NextDouble()) * Cell;
                    double roll = rng.NextDouble(), loneRoll = rng.NextDouble();
                    if (x < 1 || y < 1 || x >= width - 1 || y >= height - 1) continue;

                    // Steep ground thins a wood out before it stops it.
                    double inside = Between(depth, x, y);
                    if (inside > 0) inside -= Math.Max(0, (Slope(x, y) - 0.6) / 0.35);
                    bool lone = inside <= 0;
                    if (lone)
                    {
                        if (round > 0) continue;
                        double here = 0;
                        for (int f = 0; f < Families; f++) here += density[f][c];
                        if (loneRoll >= here * LoneShare * Cell * Cell * (1 - wooded[c])) continue;
                    }

                    int i = (int)y * width + (int)x;
                    if (clear[i] || terrain[i] == TerrainClass.Sea || taken[i] != 0) continue;
                    if (riverDistance is not null && riverDistance[i] <= riverSetback) continue;

                    int family = Choose(x, y, rng, weight);
                    if (family < 0) continue;
                    var pack = Packing[family];
                    double distance = lone ? LoneDistance
                        : (pack.Distance + pack.Spread * roll) * Between(closeness, x, y)
                          + (0.5 + 0.3 * wooded[c]) * Math.Exp(-4 * inside);
                    if (Crowded(x, y, distance)) continue;

                    if (!ScatterGround.IsDryLand(elevation, cfg, x, y)) continue;

                    int s = Variant(family, x, y, rng, chance);
                    if (s < 0) continue;
                    var tree = species[s];
                    if (!ScatterGround.IsFlatEnough(elevation, cfg, x, y, tree.Footprint, tree.MaxRelief))
                    {
                        rejected++;
                        continue;
                    }

                    int spot = (int)((y - (int)y) * 256) << 8 | (int)((x - (int)x) * 256);
                    taken[i] = (ushort)Math.Max(1, spot);
                    found.Add((s, rng.Int(0, tree.Meshes - 1), x, y, (float)(rng.NextDouble() * Math.Tau),
                        (float)rng.Double(tree.MinScale, tree.MaxScale)));
                }
            Interlocked.Add(ref steep, rejected);
            return found;
        }

        // One main family to a stand, with the odd stranger in it.
        int Choose(double x, double y, Rng rng, double[] weight)
        {
            double all = 0;
            for (int f = 0; f < Families; f++) all += weight[f] = Between(density[f], x, y);
            if (all <= 0) return -1;

            int family = -1;
            if (rng.Chance(0.93))
            {
                double best = 0;
                for (int f = 0; f < Families; f++)
                {
                    if (weight[f] <= 0) continue;
                    double score = weight[f] * Math.Exp(3.2 * Field.Fbm(mixture, x / 70 + f * 211.3, y / 70 - f * 97.7, 2));
                    if (score > best) (best, family) = (score, f);
                }
                return family;
            }

            double pick = rng.NextDouble() * all;
            for (int f = 0; f < Families && pick >= 0; f++)
                if (weight[f] > 0) { family = f; pick -= weight[f]; }
            return family;
        }

        // Which variant of the family, from what grows on the ground nearby. A stand's edge runs a
        // little past its terrain, so the pixel itself may grow none.
        int Variant(int family, double x, double y, Rng rng, double[] chance)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                int reach = attempt * 2;
                int ax = Math.Clamp((int)x + rng.Int(-reach, reach), 0, width - 1);
                int ay = Math.Clamp((int)y + rng.Int(-reach, reach), 0, height - 1);
                int i = ay * width + ax;
                double sum = 0;
                for (int s = 0; s < species.Length; s++)
                {
                    chance[s] = (int)species[s].Family == family
                        ? species[s].Density[(int)terrain[i]] * species[s].Climate[(int)climate[i]] : 0;
                    sum += chance[s];
                }
                if (sum <= 0) continue;

                double pick = rng.NextDouble() * sum;
                int last = -1;
                for (int s = 0; s < species.Length && pick >= 0; s++)
                    if (chance[s] > 0) { last = s; pick -= chance[s]; }
                return last;
            }
            return -1;
        }

        bool Crowded(double x, double y, double distance)
        {
            int reach = (int)Math.Ceiling(distance), cx = (int)x, cy = (int)y;
            double limit = distance * distance;
            for (int oy = Math.Max(0, cy - reach); oy <= Math.Min(height - 1, cy + reach); oy++)
                for (int ox = Math.Max(0, cx - reach); ox <= Math.Min(width - 1, cx + reach); ox++)
                {
                    int spot = taken[oy * width + ox];
                    if (spot == 0) continue;
                    double dx = ox + (spot & 255) / 256.0 - x, dy = oy + (spot >> 8) / 256.0 - y;
                    if (dx * dx + dy * dy < limit) return true;
                }
            return false;
        }

        // Rendered height, with the sea bed raised to the waterline: a beach is not a brow.
        float HeightAt(double x, double y)
        {
            float h = ScatterGround.SampleHeight(elevation, cfg, x, y);
            return float.IsNaN(h) ? 0 : ScatterGround.WorldHeight(Math.Max(h, cfg.Limits.SeaLevelUpper + 1), cfg);
        }

        double Slope(double x, double y)
        {
            double gx = HeightAt(x + 2, y) - HeightAt(x - 2, y), gy = HeightAt(x, y + 2) - HeightAt(x, y - 2);
            return Math.Sqrt(gx * gx + gy * gy) / 4;
        }

        double Between(float[] grid, double x, double y)
        {
            double u = Math.Clamp(x / Cell - 0.5, 0, cols - 1.001), v = Math.Clamp(y / Cell - 0.5, 0, rows - 1.001);
            int c = (int)u, r = (int)v, i = r * cols + c;
            u -= c;
            v -= r;
            return (grid[i] * (1 - u) + grid[i + 1] * u) * (1 - v) + (grid[i + cols] * (1 - u) + grid[i + cols + 1] * u) * v;
        }

        float[] Blur(float[] from, int radius)
        {
            float[] across = new float[from.Length], to = new float[from.Length];
            Parallel.For(0, rows, r =>
            {
                for (int c = 0; c < cols; c++)
                {
                    float sum = 0;
                    for (int o = -radius; o <= radius; o++) sum += from[r * cols + Math.Clamp(c + o, 0, cols - 1)];
                    across[r * cols + c] = sum / (2 * radius + 1);
                }
            });
            Parallel.For(0, rows, r =>
            {
                for (int c = 0; c < cols; c++)
                {
                    float sum = 0;
                    for (int o = -radius; o <= radius; o++) sum += across[Math.Clamp(r + o, 0, rows - 1) * cols + c];
                    to[r * cols + c] = sum / (2 * radius + 1);
                }
            });
            return to;
        }

        // Over land only: the sea is most of the map and would set the scale.
        void Standardise(float[] values)
        {
            double sum = 0, squares = 0;
            long n = 0;
            for (int c = 0; c < values.Length; c++)
                if (dry[c]) { sum += values[c]; squares += (double)values[c] * values[c]; n++; }
            if (n == 0) return;
            double mean = sum / n, spread = Math.Sqrt(Math.Max(1e-12, squares / n - mean * mean));
            for (int c = 0; c < values.Length; c++) values[c] = (float)((values[c] - mean) / spread);
        }
    }

    /// <summary>
    /// Share of a mountain's trees left at a height in world units. Higher than in vanilla, whose
    /// trees give out between 16 and 28: its mountains stand at about 12, where a generated range
    /// is mostly above 34 and only its summits should be bare.
    /// </summary>
    private static double TreeLine(double height) => 1 - Ramp(26, 40, height);

    /// <summary>The value a standard normal draw falls below with the given probability (Tukey's lambda fit).</summary>
    private static double Quantile(double p)
    {
        p = Math.Clamp(p, 0.0005, 0.9995);
        return (Math.Pow(p, 0.1349) - Math.Pow(1 - p, 0.1349)) / 0.1975;
    }

    private static double Ramp(double from, double to, double value)
    {
        double t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
