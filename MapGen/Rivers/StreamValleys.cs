using Ck3MapGen.Config;
using Ck3MapGen.Core;

namespace Ck3MapGen.MapGen;

/// <summary>
/// The shape of the valleys of the drawn streams (the minor rivers of rivers.png) in dry country.
/// Two things are cut from it and have to agree: the ground <see cref="DesertWalls"/> leaves
/// passable, and the green the texture writer lays along the water.
///
/// Every stream pixel spreads outward until its allowance is spent, each pixel going to whichever
/// source has most left there, so the edge is where the ground stopped it and not a fixed distance
/// from the line. (It was once a disc stamped along the course, and looked it.)
/// <list type="bullet">
/// <item>the allowance grows with the stream's flow, is small at its head, and swells where two
/// streams meet;</item>
/// <item>it reaches further toward the inside of a bend than the outside;</item>
/// <item>rising ground costs more, and a seeded field makes some ground easier than other, so the
/// two banks differ;</item>
/// <item>undrawn channels running into the stream are sources too, with an allowance that tapers
/// away upstream, which gives the edge its notches.</item>
/// </list>
/// </summary>
public sealed class StreamValleys
{
    /// <summary>
    /// How far a stream's valley spreads either side on level ground, in barony widths: where the
    /// stream is first drawn, and at <see cref="LargeFlow"/> times that flow. See
    /// <see cref="Spread"/> for what bends it.
    /// </summary>
    private const double StreamReachSmall = 0.38, StreamReachLarge = 0.58;

    /// <summary>A valley's reach at the head of its stream, as a share of the full one, and how far
    /// down the stream it takes to open out, in barony widths.</summary>
    private const double HeadShare = 0.6, HeadRun = 1.5;

    /// <summary>How much further a valley reaches where two opened streams meet, and over what
    /// length of stream, in barony widths.</summary>
    private const double JoinSwell = 0.45, JoinRun = 0.6;

    /// <summary>How much further it reaches toward the inside of a full bend, and how much less
    /// toward the outside: a river lays its plain down on the inside and cuts into the other bank.</summary>
    private const double BendLean = 0.45;

    /// <summary>Every this many elevation units a pixel stands above the stream, spreading over it
    /// costs its length again.</summary>
    private const double ValleyRise = 7;

    /// <summary>
    /// Side wadis: channels too small to draw, down to this share of the drawn flow, let the valley
    /// up them as a tapering notch. The reach is in barony widths, for the smallest counted and for
    /// one about to be drawn; the mouth is the notch's half-width where it meets the valley.
    /// </summary>
    private const double WadiFlowShare = 0.03, WadiReachSmall = 0.7, WadiReachLarge = 2.3, WadiMouth = 0.25;

    /// <summary>How many times the flow a stream is drawn from it needs for the full reach.</summary>
    private const double LargeFlow = 4;

    private const int NoiseStream = 0x0DE8;

    /// <summary>The furthest a valley or a wadi can clear from its stream, in barony widths.</summary>
    public const double FurthestReach = StreamReachLarge * 2 + WadiReachLarge;

    private readonly record struct Source(int At, double Allow, double LeanX, double LeanY);

    private readonly Drainage _drainage;
    private readonly float _floor;
    private readonly Func<int, bool> _counts;
    private readonly double _baronyWidth;
    private readonly int _seed, _width, _height;

    /// <summary>The system each stream pixel belongs to, from 1; 0 where no stream was kept.</summary>
    private readonly int[] _system;
    private readonly List<(int[] Course, int System)> _courses = [];

    /// <summary>The streams kept, each from its head to the water or the stream it joins.</summary>
    public IReadOnlyList<int[]> Courses { get; private set; } = [];

    private StreamValleys(Drainage drainage, float floor, Func<int, bool> counts, double baronyWidth, int seed)
    {
        (_drainage, _floor, _counts, _baronyWidth, _seed) = (drainage, floor, counts, baronyWidth, seed);
        (_width, _height) = (drainage.Width, drainage.Height);
        _system = new int[_width * _height];
    }

    /// <summary>The flow a stream is drawn in rivers.png from. See <see cref="RiverMap.Generate"/>.</summary>
    public static double DrawnFlow(MapConfig cfg)
        => Math.Max(350.0, cfg.Scaled(800.0) / Math.Max(0.1, cfg.RiverDensity));

    /// <summary>
    /// Finds the streams of flow <paramref name="floor"/> and up that run at least
    /// <paramref name="minRun"/> pixels over ground that <paramref name="counts"/>. They are taken
    /// longest first and each followed down its receivers to one already taken, so a branch is
    /// measured on its own length, not the trunk's.
    /// </summary>
    public static StreamValleys Trace(Drainage drainage, float floor, Func<int, bool> counts, double minRun,
        double baronyWidth, int seed)
    {
        var result = new StreamValleys(drainage, floor, counts, baronyWidth, seed);
        int n = result._system.Length;
        var flow = drainage.Flow;
        var receiver = drainage.Receiver;

        // Heads: drawn river with none running into it.
        var fed = new bool[n];
        var river = new List<int>();
        for (int i = 0; i < n; i++)
        {
            if (flow[i] < floor || !drainage.IsLand(i)) continue;
            river.Add(i);
            if (receiver[i] >= 0 && receiver[i] != i) fed[receiver[i]] = true;
        }

        var heads = new List<(double Run, int Head)>();
        foreach (int head in river)
        {
            if (fed[head]) continue;
            double run = 0;
            for (int at = head, steps = n; steps > 0 && drainage.IsLand(at); steps--)
            {
                int next = receiver[at];
                if (next < 0 || next == at) break;
                if (counts(at)) run += result.Step(at, next);
                at = next;
            }
            if (run >= minRun) heads.Add((run, head));
        }
        heads.Sort((a, b) => a.Run != b.Run ? b.Run.CompareTo(a.Run) : a.Head.CompareTo(b.Head));

        int systems = 0;
        foreach (var (_, head) in heads)
        {
            var course = new List<int>();
            double run = 0;
            int at = head;
            while (drainage.IsLand(at))
            {
                course.Add(at);
                if (result._system[at] != 0) break;   // kept: where it joins the stream already taken
                int next = receiver[at];
                if (next < 0 || next == at) break;
                if (counts(at)) run += result.Step(at, next);
                at = next;
            }
            if (run < minRun) continue;

            // One system with what it joins only where the joining shows: streams meeting in a
            // major river, or under ground that does not count, have nothing to do with each other.
            int joined = result._system[course[^1]];
            int system = joined != 0 && counts(course[^1]) ? joined : ++systems;
            foreach (int g in course) if (result._system[g] == 0) result._system[g] = system;
            result._courses.Add(([.. course], system));
        }
        result.Courses = result._courses.Select(c => c.Course).ToList();
        return result;
    }

    private double Step(int a, int b) => a % _width != b % _width && a / _width != b / _width ? 1.41421356 : 1;

    /// <summary>
    /// The valleys: what the spread had left at each pixel, in barony widths, and 0 outside them.
    /// Highest on the stream, more in a broad place than a narrow one, falling to nothing at the
    /// valley's edge and up its wadis.
    /// </summary>
    public float[] Spread()
    {
        var field = new float[_system.Length];
        var noise = new SimplexNoise(Rng.For(_seed, NoiseStream, 0));
        var gate = new object();
        Parallel.ForEach(_courses.GroupBy(c => c.System), system =>
        {
            var courses = system.Select(c => c.Course).ToList();
            var sources = StreamSources(courses);
            if (sources.Count == 0) return;

            int pad = (int)Math.Ceiling(FurthestReach * _baronyWidth) + 2;
            int x0 = _width, y0 = _height, x1 = 0, y1 = 0;
            foreach (var source in sources)
            {
                int x = source.At % _width, y = source.At / _width;
                x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
            }
            x0 = Math.Max(0, x0 - pad); y0 = Math.Max(0, y0 - pad);
            x1 = Math.Min(_width - 1, x1 + pad); y1 = Math.Min(_height - 1, y1 + pad);

            AddWadis(sources, system.Key, x0, y0, x1, y1);
            var left = Grow(sources, noise, x0, y0, x1, y1);
            int ww = x1 - x0 + 1;
            lock (gate)
                for (int l = 0; l < left.Length; l++)
                {
                    if (left[l] <= 0) continue;
                    ref float f = ref field[(y0 + l / ww) * _width + x0 + l % ww];
                    f = Math.Max(f, (float)(left[l] / _baronyWidth));
                }
        });
        return field;
    }

    /// <summary>Every counted pixel of the streams, with its allowance in pixels and its lean.</summary>
    private List<Source> StreamSources(List<int[]> courses)
    {
        var sources = new List<Source>();
        int bend = Math.Max(3, (int)(0.5 * _baronyWidth));
        var joins = courses.Select(c => c[^1]).Where(g => courses.Count(c => c.Contains(g)) > 1).ToHashSet();
        foreach (var course in courses)
        {
            // How far along the course each pixel is from the nearest join.
            var toJoin = new double[course.Length];
            for (int k = 0; k < course.Length; k++)
                toJoin[k] = joins.Contains(course[k]) ? 0 : k > 0 ? toJoin[k - 1] + 1 : double.PositiveInfinity;
            for (int k = course.Length - 2; k >= 0; k--) toJoin[k] = Math.Min(toJoin[k], toJoin[k + 1] + 1);

            for (int k = 0; k < course.Length; k++)
            {
                int g = course[k];
                if (!_counts(g)) continue;
                double size = Math.Clamp(Math.Log(_drainage.Flow[g] / _floor) / Math.Log(LargeFlow), 0, 1);
                double open = Math.Min(1, k / (HeadRun * _baronyWidth));
                double join = toJoin[k] / (JoinRun * _baronyWidth);
                double allow = _baronyWidth * (StreamReachSmall + (StreamReachLarge - StreamReachSmall) * size)
                             * (HeadShare + (1 - HeadShare) * open * open * (3 - 2 * open))
                             * (1 + JoinSwell * Math.Exp(-join * join));

                // Toward the middle of the chord across the bend is its inside.
                int a = course[Math.Max(0, k - bend)], b = course[Math.Min(course.Length - 1, k + bend)];
                double lx = ((a % _width + b % _width) / 2.0 - g % _width) / (0.3 * bend);
                double ly = ((a / _width + b / _width) / 2.0 - g / _width) / (0.3 * bend);
                double l = Math.Sqrt(lx * lx + ly * ly);
                if (l > 1) { lx /= l; ly /= l; }
                sources.Add(new Source(g, allow, lx, ly));
            }
        }
        return sources;
    }

    /// <summary>Adds the small channels whose water reaches a stream of this system soon enough.</summary>
    private void AddWadis(List<Source> sources, int system, int x0, int y0, int x1, int y1)
    {
        var flow = _drainage.Flow;
        var receiver = _drainage.Receiver;
        double least = _floor * WadiFlowShare, most = WadiReachLarge * _baronyWidth;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                int g = y * _width + x;
                if (flow[g] < least || _system[g] != 0 || !_drainage.IsLand(g)) continue;
                double far = 0;
                int at = g;
                float mouth = flow[g];
                while (far <= most && _system[at] == 0)
                {
                    int next = receiver[at];
                    if (next < 0 || next == at) { far = double.PositiveInfinity; break; }
                    far += Step(at, next);
                    mouth = flow[at];
                    at = next;
                }
                if (far > most || _system[at] != system || !_counts(at)) continue;
                double size = Math.Clamp(Math.Log(mouth / least) / Math.Log(1 / WadiFlowShare), 0, 1);
                double reach = _baronyWidth * (WadiReachSmall + (WadiReachLarge - WadiReachSmall) * size);
                if (far >= reach) continue;
                double allow = _baronyWidth * WadiMouth * (0.6 + 0.4 * size) * Math.Pow(1 - far / reach, 0.7);
                sources.Add(new Source(g, allow, 0, 0));
            }
    }

    /// <summary>Grows every source at once over the window, the one with most left at a pixel being
    /// the one that carries on from it; returns what was left at each, in pixels.</summary>
    private float[] Grow(List<Source> sources, SimplexNoise noise, int x0, int y0, int x1, int y1)
    {
        int ww = x1 - x0 + 1, wh = y1 - y0 + 1;
        var ground = _drainage.Source;
        double broad = 1 / (1.3 * _baronyWidth), fine = 1 / (0.45 * _baronyWidth);
        var left = new float[ww * wh];
        var owner = new int[ww * wh];
        var queue = new PriorityQueue<(int At, float Left), float>();
        for (int m = 0; m < sources.Count; m++)
        {
            int l = (sources[m].At / _width - y0) * ww + sources[m].At % _width - x0;
            float has = (float)sources[m].Allow;
            if (has <= left[l]) continue;
            left[l] = has;
            owner[l] = m;
            queue.Enqueue((l, has), -has);
        }
        while (queue.TryDequeue(out var top, out _))
        {
            var (l, has) = top;
            if (has < left[l]) continue;
            int lx = l % ww, ly = l / ww;
            var from = sources[owner[l]];
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = lx + dx, ny = ly + dy;
                    if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= ww || ny >= wh) continue;
                    int x = x0 + nx, y = y0 + ny, g = y * _width + x;
                    if (!_drainage.IsLand(g)) continue;

                    double cost = dx != 0 && dy != 0 ? 1.41421356 : 1;
                    cost *= 1 + Math.Max(0, ground[g] - ground[from.At]) / ValleyRise;
                    cost /= Math.Clamp(1 + 0.75 * noise.Noise2D(x * broad, y * broad)
                                         + 0.3 * noise.Noise2D(x * fine + 71.3, y * fine - 18.9), 0.35, 2.1);
                    double ox = x - from.At % _width, oy = y - from.At / _width, o = Math.Sqrt(ox * ox + oy * oy);
                    if (o > 0) cost /= 1 + BendLean * (ox * from.LeanX + oy * from.LeanY) / o;

                    float then = (float)(has - cost);
                    int k = ny * ww + nx;
                    if (then <= left[k]) continue;
                    left[k] = then;
                    owner[k] = owner[l];
                    queue.Enqueue((k, then), -then);
                }
        }
        return left;
    }
}
