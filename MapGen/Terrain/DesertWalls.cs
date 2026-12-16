using Ck3MapGen.Config;
using Ck3MapGen.Core;

namespace Ck3MapGen.MapGen;

/// <summary>
/// The deep-desert half of the impassable auto-cut: the heart of each large desert walled, as
/// vanilla walls the Sahara and the Arabian interior, with the coasts, the rivers and the wetter
/// ground between them left as strips of passable land. See <see cref="MapConfig.DesertWalls"/>.
///
/// Five steps, all on the province raster:
/// <list type="number">
/// <item>Dryness: rainfall over the Koppen arid line for the place's temperature and rain season,
/// the line <see cref="Koppen.Classify"/> draws, so the field is continuous and the walls draw no
/// seam where a class boundary falls. Only hot desert counts, the one class that is bare to
/// its edges: cold desert has a steppe rim, and nomads cross its gravel.</item>
/// <item>Water: the distance to the sea, a lake, a carved river channel or a river big enough to
/// carry a valley (<see cref="ValleyFlowMultiple"/> times the drawn-river floor). Dry ground further
/// than <see cref="MapConfig.DesertWallWaterReach"/> barony widths from water is wall. The reach
/// shrinks to half on rainless ground, so the edge follows the climate; a river's share of it
/// grows with the river (<see cref="ValleyWidth"/>), so a valley starts as a thin wadi at its head
/// and opens out downstream; and a seeded wobble swells, pinches and roughens every edge, so no
/// strip is a fixed offset of the line it follows.</item>
/// <item>Clean, as the mountain cut does: close gaps, open hairlines, fill small enclosed holes,
/// then drop walls under <see cref="MapConfig.DesertWallMinBaronies"/>. Past
/// <see cref="MapConfig.DesertWallMaxShareOfLand"/> the dryness line is lowered, the water reach
/// widened, and all of it run again.</item>
/// <item>Streams: every other drawn river running a real way through a wall has its valley opened too
/// (<see cref="OpenStreams"/>), because it is painted with green banks and green ground nobody may
/// enter reads as a mistake. After the size floor, so a wall is judged before small valleys part
/// it. Shorter stubs stay in the wall and go unpainted (ContentWriter.DryBeds).</item>
/// <item>Corridors: land the mountains had left in one piece must stay in one piece. Where the
/// walls split it, the small pockets (under <see cref="PocketFillBaronies"/>) are filled into the
/// wall and the rest are joined to the largest piece along the cheapest route through the wall:
/// cheapest where it is least dry and down the dry riverbeds too small to keep a valley of their
/// own, with a seeded meander where neither decides. The corridor swells and pinches along its
/// length, flares where it meets open land at either end, and has a rough edge; see
/// <see cref="Carve"/>.</item>
/// </list>
/// </summary>
public static class DesertWalls
{
    /// <summary>How many times the drawn-river flow floor a river needs before its valley is kept
    /// passable. A wadi that only just draws as a river is not a Nile; at the floor itself every
    /// trickle off a desert's rim would cut a strip across it.</summary>
    private const double ValleyFlowMultiple = 4;

    /// <summary>How many times the valley floor a river's flow must reach for its valley to be the
    /// full reach wide. Below it the valley narrows, to <see cref="ValleyHeadWidth"/> at the floor.</summary>
    private const double ValleyFullFlowMultiple = 25;

    /// <summary>A valley's width at the head of its river, as a share of the full reach.</summary>
    private const double ValleyHeadWidth = 0.25;

    /// <summary>The least a smaller stream must run inside a wall, in barony widths, for its valley
    /// to be opened.</summary>
    private const double StreamMinRun = 2;

    /// <summary>What is cleared whatever the ground, in barony widths: enough to hold most of the
    /// green bank (TerrainTextureWriter.StreamFringeReach) and to walk through.</summary>
    private const double StreamCore = 0.24;

    /// <summary>
    /// Wall thinner than this beside an opened valley, in barony widths, is taken away. A valley's
    /// head can stop a pixel or two from open land, or just break through to it by a gap two pixels
    /// wide (seen on a pangaea 2026-12-16): either way a border no one can make out, and one the
    /// road step cannot mend, since it looks for wall to cut and a pinhole is not wall.
    /// </summary>
    private const double StreamThinWall = 0.6;

    /// <summary>A piece of wall the streams cut off smaller than this, in baronies, is given up: an
    /// impassable sliver between two green valleys.</summary>
    private const double StreamPieceBaronies = 3;

    /// <summary>How far a strip's edge swells and pinches, as a share of its reach: slowly, over a
    /// few barony widths, and finely, over a fraction of one.</summary>
    private const double SwellShare = 0.4, RoughShare = 0.08;

    /// <summary>Wavelengths of the swell and the roughness, in barony widths.</summary>
    private const double SwellWavelength = 3, RoughWavelength = 1.0;

    /// <summary>Passable pockets the walls seal off smaller than this, in baronies, are filled
    /// rather than joined: a corridor to a one-barony pocket is a province on a stalk.</summary>
    private const double PocketFillBaronies = 3;

    /// <summary>How many times the dryness line is lowered and the reach widened before giving up
    /// on the share cap.</summary>
    private const int CapTries = 12;

    /// <summary>Noise streams: one for the strips' edges, one for the corridors.</summary>
    private const int EdgeStream = 0x0DE5, CorridorStream = 0x0DE6;

    public sealed record Result(bool[] Mask, long Pixels, double Share, int Walls, int Corridors,
        int PocketsFilled, double Line);

    /// <summary>
    /// The desert walls, or null when there are none. <paramref name="mountains"/> is the mountain
    /// cut's mask, or null; corridors never run through it, and the land it had already split is
    /// not this pass's to join.
    /// </summary>
    public static Result? Build(byte[] landMask, ClimateField climate, Drainage? drainage, bool[]? mountains,
        int width, int height, MapConfig cfg)
    {
        if (!cfg.DesertWalls || cfg.DesertWallDryness <= 0) return null;
        int n = width * height;
        if (climate.Width != width || climate.Height != height || climate.AnnualMm.Length != n) return null;

        var land = new byte[n];
        long landTotal = 0;
        for (int i = 0; i < n; i++)
            if (landMask[i] != 0) { land[i] = 1; landTotal++; }
        if (landTotal == 0) return null;

        if (drainage is not null && drainage.Flow.Length != n) drainage = null;
        float valley = ValleyFlow(drainage, cfg);

        double barony = cfg.BaronyPixels;
        double baronyWidth = Math.Sqrt(barony);
        var dryness = Dryness(climate, land, width, height);
        var cold = ColdEdge(climate, land, dryness, width, height);
        var water = WaterDistance(land, drainage, valley, cold, width, height);
        var wobble = Wobble(dryness, width, height, baronyWidth, cfg.Seed);

        int radius = Math.Max(1, (int)Math.Round(Math.Sqrt(barony / Math.PI)));
        int close = Math.Max(2, (int)Math.Round(cfg.Scaled(4.5)));
        int open = Math.Max(Math.Max(1, close / 2), radius / 4);
        double reach = Math.Max(0, cfg.DesertWallWaterReach) * baronyWidth;
        double cap = Math.Clamp(cfg.DesertWallMaxShareOfLand, 0, 0.9);
        double minWall = Math.Max(1, cfg.DesertWallMinBaronies) * barony;

        double line = Math.Min(cfg.DesertWallDryness, 0.5);
        bool[] mask = [];
        long pixels = 0;
        int walls = 0;
        for (int attempt = 0; attempt < CapTries; attempt++)
        {
            (mask, pixels, walls) = Walls(dryness, water, wobble, land, mountains, width, height, (float)line, reach,
                close, open, barony, minWall);
            if (pixels <= cap * landTotal || attempt == CapTries - 1) break;
            // Both, because either alone can stall: lowering the line does nothing where a whole
            // desert is rainless, and the reach does nothing to a desert far wider than it.
            line *= 0.85;
            reach *= 1.25;
        }
        if (pixels > cap * landTotal)
        {
            Console.WriteLine($"  desert walls: none — even at dryness {line:F2} they took {(double)pixels / landTotal:P1} " +
                              $"of land, over the {cap:P0} cap");
            return null;
        }
        if (pixels == 0)
        {
            var coast = WaterDistance(land, null, valley, null, width, height);
            long desert = 0, dry = 0, far = 0, farCoast = 0;
            for (int i = 0; i < n; i++)
            {
                float d = dryness[i];
                if (!(d < 0.5f)) continue;
                desert++;
                if (!(d < line)) continue;
                dry++;
                double r = Reach(reach, d, (float)line, wobble[i]);
                if (water[i] > r) far++;
                if (coast[i] > r) farCoast++;
            }
            Console.WriteLine($"  desert walls: none (hot desert {(double)desert / landTotal:P1} of land, drier than {line:F2} " +
                              $"{(double)dry / landTotal:P1}, of that away from water {(double)far / landTotal:P1} " +
                              $"(from the coast alone {(double)farCoast / landTotal:P1}); " +
                              $"nothing left as a wall of {cfg.DesertWallMinBaronies:0.#} baronies)");
            return null;
        }

        int streams = OpenStreams(mask, drainage, valley / (float)ValleyFlowMultiple, width, height,
            barony, baronyWidth, cfg.Seed);

        var (corridors, filled) = Corridors(mask, dryness, drainage, valley, land, mountains, width, height,
            (float)line, barony, baronyWidth, cfg.Seed);

        // A corridor can leave slivers of wall either side of it; anything under a barony goes.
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
        Console.WriteLine($"  desert walls: {share:P1} of land in {walls} wall(s) (dry below {line:F2} of the arid line, " +
                          $"over {reach / baronyWidth:0.#} baronies from water); {streams} stream valley(s) opened, {corridors} corridor(s) cut, " +
                          $"{filled} sealed pocket(s) filled");
        return new Result(mask, pixels, share, walls, corridors, filled, line);
    }

    /// <summary>The reach at one pixel: full at the dryness line, half on rainless ground, times the
    /// pixel's wobble.</summary>
    private static double Reach(double reach, float d, float line, float wobble)
        => reach * (0.5 + 0.5 * Math.Min(d, line) / line) * wobble;

    /// <summary>
    /// How far the walls keep from cold ground, as a share of the full reach: half, so a strip of
    /// open sand about a barony wide runs between a wall and the steppe beyond it.
    /// </summary>
    private const float ColdEdgeSpan = 0.5f;

    /// <summary>
    /// Land too cold for hot desert (mean under Koppen's 18 °C): cold desert, steppe, polar
    /// ground. Measured from as if it were water, at <see cref="ColdEdgeSpan"/>, so the walls stop
    /// short of it along a wobbled line. Without it a wall ran right up to the 18 °C isotherm, and
    /// where the climate is set by latitude alone that is a ruler-straight east-west line (seen on
    /// a dry Pangaea 2026-12-11). The wet side needs nothing: the dryness line is ragged already.
    /// </summary>
    private static bool[] ColdEdge(ClimateField c, byte[] land, float[] dryness, int width, int height)
    {
        var cold = new bool[width * height];
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
                cold[i] = land[i] == 1 && !float.IsFinite(dryness[i]) && c.MeanC[i] < 18f;
        });
        return cold;
    }

    /// <summary>The flow a river needs to keep a valley, or +∞ when no river does.</summary>
    private static float ValleyFlow(Drainage? drainage, MapConfig cfg)
    {
        if (drainage is null || !cfg.EnableMinorRivers) return float.PositiveInfinity;
        return (float)(StreamValleys.DrawnFlow(cfg) * ValleyFlowMultiple);
    }

    /// <summary>
    /// A valley's width as a share of the full reach, from its river's flow:
    /// <see cref="ValleyHeadWidth"/> at the valley floor, rising on a log scale to all of it at
    /// <see cref="ValleyFullFlowMultiple"/> times that.
    /// </summary>
    private static float ValleyWidth(float flow, float valley)
    {
        double t = Math.Clamp(Math.Log(flow / valley) / Math.Log(ValleyFullFlowMultiple), 0, 1);
        return (float)(ValleyHeadWidth + (1 - ValleyHeadWidth) * Math.Sqrt(t));
    }

    /// <summary>
    /// Rainfall over the Koppen arid line, per land pixel; +∞ on water and on everything but hot
    /// desert. A wall over grass reads as a mistake (seen on a tectonic world 2026-12-11, when cold
    /// desert was still painted as steppe throughout), and a cold desert still has a steppe rim. The
    /// walls' cold edge therefore follows the same isotherm the sand does. Asked of
    /// <see cref="ClimateField.Zone"/> itself, not restated, so the two cannot drift apart.
    /// </summary>
    private static float[] Dryness(ClimateField c, byte[] land, int width, int height)
    {
        var d = new float[width * height];
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                if (land[i] == 0 || c.Zone(i) != KoppenClass.HotDesert)
                {
                    d[i] = float.PositiveInfinity;
                    continue;
                }
                d[i] = (float)c.Dryness(i, regional: true);
            }
        });
        return d;
    }

    /// <summary>
    /// The multiplier on the reach at each desert pixel: 1 ± <see cref="SwellShare"/> over
    /// <see cref="SwellWavelength"/> barony widths, ± <see cref="RoughShare"/> over
    /// <see cref="RoughWavelength"/>. Seeded by the world, so a seed keeps its shapes. Only
    /// computed where the ground is desert; 1 elsewhere, where it is never read.
    /// </summary>
    private static float[] Wobble(float[] dryness, int width, int height, double baronyWidth, int seed)
    {
        var noise = new SimplexNoise(Rng.For(seed, EdgeStream, 0));
        double swell = 1.0 / (SwellWavelength * baronyWidth), rough = 1.0 / (RoughWavelength * baronyWidth);
        var w = new float[width * height];
        Parallel.For(0, height, y =>
        {
            for (int x = 0, i = y * width; x < width; x++, i++)
            {
                if (!(dryness[i] < 0.5f)) { w[i] = 1f; continue; }
                w[i] = (float)(1 + SwellShare * noise.Noise2D(x * swell, y * swell)
                                 + RoughShare * noise.Noise2D(x * rough + 101.7, y * rough - 57.3));
            }
        });
        return w;
    }

    /// <summary>
    /// Distance to the nearest water, in pixels of full reach: to the sea, a lake or a carved
    /// channel at face value, and to a river big enough to keep a valley divided by its
    /// <see cref="ValleyWidth"/>, so a small river's valley reaches less far than a great one's;
    /// and, given <paramref name="cold"/>, to ground too cold for sand at <see cref="ColdEdgeSpan"/>.
    /// A weighted chamfer (1, √2), each pixel carrying its nearest source's width, run forward and
    /// back twice: the weighted distance is not a plain chamfer's, and the second round settles
    /// where a great river's reach passes over a small one's.
    /// </summary>
    private static float[] WaterDistance(byte[] land, Drainage? drainage, float valley, bool[]? cold,
        int width, int height)
    {
        int n = width * height;
        var dist = new float[n];
        var span = new float[n];
        for (int i = 0; i < n; i++)
        {
            if (land[i] == 0) { span[i] = 1f; continue; }
            if (drainage is not null && drainage.Flow[i] >= valley) { span[i] = ValleyWidth(drainage.Flow[i], valley); continue; }
            if (cold is not null && cold[i]) { span[i] = ColdEdgeSpan; continue; }
            dist[i] = float.PositiveInfinity;
            span[i] = 1f;
        }

        const float D = 1.41421356f;
        for (int round = 0; round < 2; round++)
        {
            for (int y = 0; y < height; y++)
                for (int x = 0, i = y * width; x < width; x++, i++)
                {
                    if (dist[i] == 0f) continue;
                    if (x > 0) Relax(i, i - 1, 1f);
                    if (y > 0)
                    {
                        Relax(i, i - width, 1f);
                        if (x > 0) Relax(i, i - width - 1, D);
                        if (x + 1 < width) Relax(i, i - width + 1, D);
                    }
                }
            for (int y = height - 1; y >= 0; y--)
                for (int x = width - 1, i = y * width + x; x >= 0; x--, i--)
                {
                    if (dist[i] == 0f) continue;
                    if (x + 1 < width) Relax(i, i + 1, 1f);
                    if (y + 1 < height)
                    {
                        Relax(i, i + width, 1f);
                        if (x + 1 < width) Relax(i, i + width + 1, D);
                        if (x > 0) Relax(i, i + width - 1, D);
                    }
                }
        }
        return dist;

        void Relax(int i, int from, float step)
        {
            float v = dist[from] + step / span[from];
            if (v >= dist[i]) return;
            dist[i] = v;
            span[i] = span[from];
        }
    }

    /// <summary>The raw walls at one dryness line, cleaned, with walls under the size floor dropped.</summary>
    private static (bool[] Mask, long Pixels, int Walls) Walls(float[] dryness, float[] water, float[] wobble,
        byte[] land, bool[]? mountains, int width, int height, float line, double reach, int close, int open,
        double barony, double minWall)
    {
        int n = width * height;
        var raw = new bool[n];
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                float d = dryness[i];
                if (!(d < line)) continue;
                if (water[i] > Reach(reach, d, line, wobble[i])) raw[i] = true;
            }
        });

        var mask = ImpassableAutoCut.Erode(ImpassableAutoCut.Dilate(raw, width, height, close), width, height, close);
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
                mask[i] &= land[i] == 1 && float.IsFinite(dryness[i]) && (mountains is null || !mountains[i]);
        });
        mask = ImpassableAutoCut.Dilate(ImpassableAutoCut.Erode(mask, width, height, open), width, height, open);
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
                mask[i] &= land[i] == 1 && float.IsFinite(dryness[i]) && (mountains is null || !mountains[i]);
        });

        // Holes against the mountains count as enclosed: they are, for anyone crossing the desert.
        if (mountains is not null)
        {
            var both = new bool[n];
            for (int i = 0; i < n; i++) both[i] = mask[i] || mountains[i];
            ImpassableAutoCut.FillHoles(both, land, width, height, (int)Math.Ceiling(barony));
            for (int i = 0; i < n; i++) mask[i] = both[i] && !mountains[i];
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
    /// Opens the valley of each drawn stream that runs at least <see cref="StreamMinRun"/> inside the
    /// walls, and returns how many. <paramref name="floor"/> is the flow a river is drawn from.
    /// Water runs downhill to the sea, so an opened valley always leads out of the wall. The valleys'
    /// shape is <see cref="StreamValleys"/>', which the green banks are painted from too, so the two
    /// agree; a narrow core along the stream itself is cleared whatever the ground.
    /// </summary>
    private static int OpenStreams(bool[] mask, Drainage? drainage, float floor, int width, int height,
        double barony, double baronyWidth, int seed)
    {
        if (drainage is null || !float.IsFinite(floor)) return 0;
        int n = mask.Length;
        var valleys = StreamValleys.Trace(drainage, floor, i => mask[i], StreamMinRun * baronyWidth, baronyWidth, seed);
        var courses = valleys.Courses;
        int opened = courses.Count;
        if (opened == 0) return 0;

        var was = (bool[])mask.Clone();
        int thin = Math.Max(2, (int)Math.Round(StreamThinWall * baronyWidth / 2));
        var beside = new bool[n];
        int near = (int)Math.Ceiling(StreamValleys.FurthestReach * baronyWidth) + 2 * thin;
        foreach (int g in courses.SelectMany(c => c.Where((h, k) => k % 8 == 0 && mask[h])))
            for (int y = Math.Max(0, g / width - near); y <= Math.Min(height - 1, g / width + near); y++)
                for (int x = Math.Max(0, g % width - near); x <= Math.Min(width - 1, g % width + near); x++)
                    beside[y * width + x] = true;

        var field = valleys.Spread();
        int core = Math.Max(2, (int)Math.Round(StreamCore * baronyWidth));
        for (int i = 0; i < n; i++) if (field[i] > 0) mask[i] = false;
        foreach (int g in courses.SelectMany(c => c))
            for (int dy = -core; dy <= core; dy++)
                for (int dx = -core; dx <= core; dx++)
                {
                    int x = g % width + dx, y = g / width + dy;
                    if (dx * dx + dy * dy <= core * core && x >= 0 && y >= 0 && x < width && y < height)
                        mask[y * width + x] = false;
                }

        // Opening the wall by half that thickness takes off what is thinner, and rounds back the
        // two tips either side of a pinhole until it is a proper mouth. Grown back half as far
        // again than it was shrunk, so that a headland keeps its point: rounded to the full
        // disc, every spur between two wadis came out a bulb.
        var stout = ImpassableAutoCut.Dilate(ImpassableAutoCut.Erode(mask, width, height, thin), width, height, thin * 3 / 2);
        for (int i = 0; i < n; i++) if (beside[i] && !stout[i]) mask[i] = false;

        // And closing it fills the hairline cracks at the tips of the wadis.
        var sound = ImpassableAutoCut.Erode(ImpassableAutoCut.Dilate(mask, width, height, 5), width, height, 5);
        for (int i = 0; i < n; i++) if (beside[i] && sound[i] && was[i] && field[i] < 0.08f) mask[i] = true;

        var (parts, sizes) = ImpassableAutoCut.Label(mask, width, height);
        for (int i = 0; i < n; i++)
            if (parts[i] != 0 && sizes[parts[i] - 1] < StreamPieceBaronies * barony) mask[i] = false;
        return opened;
    }

    /// <summary>What a corridor needs besides the masks: the fields its route and width read.</summary>
    private sealed record CorridorFields(float[] Dryness, Drainage? Drainage, float Valley, float Line,
        SimplexNoise Noise, double BaronyWidth);

    /// <summary>
    /// Rejoins every piece of land the desert walls split. Within each piece of land the mountains
    /// left (land outside the mountain walls, four-connected), the passable pockets that remain are
    /// joined to the largest by the cheapest route through the desert wall, one at a time, each
    /// joined pocket becoming part of the start for the next; pockets under
    /// <see cref="PocketFillBaronies"/> are filled instead.
    /// </summary>
    private static (int Corridors, int Filled) Corridors(bool[] mask, float[] dryness, Drainage? drainage,
        float valley, byte[] land, bool[]? mountains, int width, int height, float line, double barony,
        double baronyWidth, int seed)
    {
        int n = width * height;
        var before = new bool[n];
        var after = new bool[n];
        for (int i = 0; i < n; i++)
        {
            before[i] = land[i] == 1 && (mountains is null || !mountains[i]);
            after[i] = before[i] && !mask[i];
        }
        var (regions, _) = ImpassableAutoCut.Label(before, width, height);
        var (pockets, pocketSizes) = ImpassableAutoCut.Label(after, width, height);

        // Which region each pocket lies in, and each region's pockets.
        var pocketRegion = new int[pocketSizes.Count];
        for (int i = 0; i < n; i++)
            if (pockets[i] != 0) pocketRegion[pockets[i] - 1] = regions[i];
        var byRegion = new Dictionary<int, List<int>>();
        for (int p = 0; p < pocketSizes.Count; p++)
        {
            if (!byRegion.TryGetValue(pocketRegion[p], out var list)) byRegion[pocketRegion[p]] = list = [];
            list.Add(p + 1);
        }

        var fields = new CorridorFields(dryness, drainage, valley, line,
            new SimplexNoise(Rng.For(seed, CorridorStream, 0)), baronyWidth);
        int corridors = 0;
        var fill = new HashSet<int>();
        foreach (var (region, list) in byRegion.OrderBy(kv => kv.Key))
        {
            if (list.Count < 2) continue;
            list.Sort((a, b) => pocketSizes[b - 1] != pocketSizes[a - 1]
                ? pocketSizes[b - 1].CompareTo(pocketSizes[a - 1]) : a.CompareTo(b));
            var join = new List<int> { list[0] };
            for (int k = 1; k < list.Count; k++)
            {
                if (pocketSizes[list[k] - 1] < PocketFillBaronies * barony) fill.Add(list[k]);
                else join.Add(list[k]);
            }
            if (join.Count > 1)
                corridors += Join(region, join, regions, pockets, mask, fields, width, height);
        }

        if (fill.Count > 0)
            for (int i = 0; i < n; i++)
                if (pockets[i] != 0 && fill.Contains(pockets[i])) mask[i] = true;
        return (corridors, fill.Count);
    }

    /// <summary>
    /// The cost of a step onto one wall pixel. Dry ground costs up to five times wet; a dry
    /// riverbed, by its flow on a log scale up to the valley floor, costs down to 40% of the open
    /// sand beside it, so routes run down wadis; and a seeded field, ±70% over 1.5 barony
    /// widths, bends the route where neither decides, so open ground gets a meander rather than a
    /// straight run.
    /// </summary>
    private static float StepCost(int g, int x, int y, CorridorFields f)
    {
        float d = f.Dryness[g];
        float step = 1f + 4f * (1f - Math.Clamp(float.IsInfinity(d) ? 1f : d / f.Line, 0f, 1f));
        if (f.Drainage is not null && float.IsFinite(f.Valley))
        {
            double wadi = Math.Clamp(Math.Log(1 + f.Drainage.Flow[g]) / Math.Log(1 + f.Valley), 0, 1);
            step *= (float)(1 - 0.6 * wadi * wadi);
        }
        double k = 1.0 / (1.5 * f.BaronyWidth);
        step *= (float)(1 + 0.7 * f.Noise.Noise2D(x * k - 311.3, y * k + 77.1));
        return step;
    }

    /// <summary>
    /// Joins <paramref name="join"/>'s pockets (the first is the root) through the wall pixels of
    /// one region, by a label-correcting Dijkstra over the region's bounding box. Every pocket
    /// reached is carved to (<see cref="Carve"/>), then becomes a source itself, as does the
    /// corridor.
    /// </summary>
    private static int Join(int region, List<int> join, int[] regions, int[] pockets, bool[] mask,
        CorridorFields fields, int width, int height)
    {
        int x0 = width, y0 = height, x1 = -1, y1 = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0, i = y * width; x < width; x++, i++)
            {
                if (regions[i] != region) continue;
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
            }
        if (x1 < 0) return 0;
        int bw = x1 - x0 + 1, bh = y1 - y0 + 1, bn = bw * bh;

        var cost = new float[bn];
        var from = new int[bn];
        Array.Fill(cost, float.PositiveInfinity);
        Array.Fill(from, -1);
        var wanted = new HashSet<int>(join.Skip(1));
        var queue = new PriorityQueue<int, float>();

        int Global(int l) => (y0 + l / bw) * width + x0 + l % bw;
        int Local(int g) => (g / width - y0) * bw + g % width - x0;

        void Source(int g)
        {
            int l = Local(g);
            if (cost[l] <= 0f) return;
            cost[l] = 0f;
            from[l] = -1;
            queue.Enqueue(l, 0f);
        }

        // Sources: a pocket's pixels beside the wall (the rest can never be on a cheapest route).
        void AddPocket(int pocket)
        {
            for (int ly = 0; ly < bh; ly++)
                for (int lx = 0; lx < bw; lx++)
                {
                    int g = (y0 + ly) * width + x0 + lx;
                    if (pockets[g] != pocket) continue;
                    if ((lx > 0 && mask[g - 1]) || (lx + 1 < bw && mask[g + 1])
                        || (ly > 0 && mask[g - width]) || (ly + 1 < bh && mask[g + width]))
                        Source(g);
                }
        }
        AddPocket(join[0]);

        int carved = 0;
        while (wanted.Count > 0 && queue.TryDequeue(out int l, out float c))
        {
            if (c > cost[l]) continue;
            int lx = l % bw, ly = l / bw;
            for (int k = 0; k < 4; k++)
            {
                int nx = lx + (k == 0 ? -1 : k == 1 ? 1 : 0), ny = ly + (k == 2 ? -1 : k == 3 ? 1 : 0);
                if (nx < 0 || ny < 0 || nx >= bw || ny >= bh) continue;
                int nl = ny * bw + nx, g = (y0 + ny) * width + x0 + nx;
                if (regions[g] != region) continue;

                int pocket = pockets[g];
                if (pocket != 0 && !mask[g])
                {
                    if (!wanted.Contains(pocket)) continue;
                    // Reached: carve the route back to a source, then the pocket and the corridor
                    // start routes of their own.
                    wanted.Remove(pocket);
                    var route = new List<int>();
                    for (int at = l; at >= 0; at = from[at]) route.Add(Global(at));
                    Carve(route, mask, regions, region, width, height, fields, Source);
                    AddPocket(pocket);
                    carved++;
                    continue;
                }
                if (!mask[g]) continue;   // passable but not a pocket here: carved already

                float next = c + StepCost(g, x0 + nx, y0 + ny, fields);
                if (next >= cost[nl]) continue;
                cost[nl] = next;
                from[nl] = l;
                queue.Enqueue(nl, next);
            }
        }
        return carved;
    }

    /// <summary>
    /// Clears the corridor around <paramref name="route"/>, inside its region. The half-width at
    /// each point of the route is half a barony width, times: 0.8–1.2 by how wet the ground there
    /// is; 1 ± 0.35 by a slow seeded swell along the way; and up to 1.9 near either end, falling
    /// off over about half a barony width, so the corridor flares where it meets open land rather
    /// than joining it like a pipe. A pixel is cleared when it lies within the half-width of some
    /// route point, the half-width taken ± 12% by fine noise at the pixel itself, so the edge is
    /// rough. The route itself is always cleared, so the corridor always joins.
    /// </summary>
    private static void Carve(List<int> route, bool[] mask, int[] regions, int region, int width, int height,
        CorridorFields f, Action<int> source)
    {
        double half = f.BaronyWidth / 2;
        double swell = 1.0 / (1.5 * f.BaronyWidth), rough = 1.0 / (0.8 * f.BaronyWidth);
        double flareFall = 0.5 * f.BaronyWidth;
        int reach = (int)Math.Ceiling(half * 1.2 * 1.35 * 1.9 * 1.12) + 1;

        // The least distance-over-half-width each pixel gets from any route point.
        var nearest = new Dictionary<int, float>();
        int count = route.Count;
        for (int k = 0; k < count; k++)
        {
            int g = route[k];
            int cx = g % width, cy = g / width;
            float d = f.Dryness[g];
            double wet = 0.8 + 0.4 * Math.Clamp(float.IsInfinity(d) ? 1f : d / f.Line, 0f, 1f);
            double along = 1 + 0.35 * f.Noise.Noise2D(cx * swell + 19.9, cy * swell - 403.1);
            double end = Math.Min(k, count - 1 - k);
            double flare = 1 + 0.9 * Math.Exp(-end / flareFall);
            double r = half * wet * along * flare;
            int ri = Math.Min(reach, (int)Math.Ceiling(r * 1.12) + 1);

            for (int dy = -ri; dy <= ri; dy++)
            {
                int y = cy + dy;
                if (y < 0 || y >= height) continue;
                for (int dx = -ri; dx <= ri; dx++)
                {
                    int x = cx + dx;
                    if (x < 0 || x >= width) continue;
                    int i = y * width + x;
                    if (!mask[i] || regions[i] != region) continue;
                    float ratio = (float)(Math.Sqrt(dx * dx + dy * dy) / r);
                    if (ratio > 1.12f) continue;
                    if (!nearest.TryGetValue(i, out float best) || ratio < best) nearest[i] = ratio;
                }
            }
        }

        foreach (var (i, ratio) in nearest)
        {
            int x = i % width, y = i / width;
            double edge = 1 + 0.12 * f.Noise.Noise2D(x * rough - 55.5, y * rough + 260.4);
            if (ratio > edge && ratio > 0f) continue;
            mask[i] = false;
            source(i);
        }
        foreach (int g in route)
            if (mask[g]) { mask[g] = false; source(g); }
    }
}
