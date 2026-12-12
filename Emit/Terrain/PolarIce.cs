using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

/// <summary>
/// Where the Arctic class is painted as an ice sheet and where as settled tundra: the ice weight
/// <see cref="TerrainPalette.For"/> takes. 1 is ice, 0 tundra.
///
/// Ice belongs on ground nobody holds: inside an impassable province (the polar walls, and the
/// mountains where they cross polar ground) and on true ice-cap ground, Koppen's EF, where the
/// warmest month stays below freezing. Everywhere else the far north is tundra, as vanilla's is.
/// Both edges are feathered and pushed about by noise: the walls follow province borders and the
/// climate grid is coarse, so a hard cut on either draws straight lines and province outlines
/// across the snow (the 2026-09-30 mock did exactly that).
/// </summary>
internal sealed class PolarIce
{
    /// <summary>Half the width of the feathered edge, in barony widths.</summary>
    private const double Feather = 0.6;

    /// <summary>Where the edge is centred, in barony widths inside the wall: a little in, so the
    /// tundra reaches the wall's foot and the ice starts just past it.</summary>
    private const double Inset = 0.1;

    /// <summary>How far the noise pushes the edge each way, in barony widths: slowly over a few
    /// barony widths, and finely over a fraction of one.</summary>
    private const double SwellReach = 0.45, RoughReach = 0.12;

    /// <summary>Warmest month, °C, at which ice-cap ground is fully ice, and at which it is none.</summary>
    private const double IceFullC = -1.5, IceNoneC = 1.5;

    private readonly float[] _signed;     // barony widths inside (+) or outside (−) a wall, per cell
    private readonly int _gw, _gh, _cell;
    private readonly float[] _warmC;
    private readonly int _pWidth, _pHeight;
    private readonly double _baronyWidth;
    private readonly SimplexNoise _noise;

    private PolarIce(float[] signed, int gw, int gh, int cell, float[] warmC, int pWidth, int pHeight,
        double baronyWidth, SimplexNoise noise)
    {
        _signed = signed;
        _gw = gw;
        _gh = gh;
        _cell = cell;
        _warmC = warmC;
        _pWidth = pWidth;
        _pHeight = pHeight;
        _baronyWidth = baronyWidth;
        _noise = noise;
    }

    /// <summary>
    /// The field, or null when there is no Arctic ground or no impassable mask to read (then the
    /// Arctic class keeps its ice sheet everywhere, as before). <paramref name="impassable"/> is 1 on
    /// impassable land, per province pixel. <paramref name="noise"/> is one of the writer's own
    /// fields, read at offsets of its own: a new field would draw from the writer's rng and move
    /// every field made after it.
    /// </summary>
    public static PolarIce? Create(TerrainClass[] terrain, byte[]? impassable, ClimateField climate,
        int pWidth, int pHeight, MapConfig cfg, SimplexNoise noise)
    {
        int n = pWidth * pHeight;
        if (impassable is null || impassable.Length != n || terrain.Length != n) return null;
        if (climate.Width != pWidth || climate.Height != pHeight || climate.WarmC.Length != n) return null;

        bool any = false;
        for (int i = 0; i < n && !any; i++) any = terrain[i] == TerrainClass.Arctic;
        if (!any) return null;

        double baronyWidth = Math.Sqrt(cfg.BaronyPixels);
        int cell = Math.Max(1, (int)Math.Round(baronyWidth / 8));
        int gw = (pWidth + cell - 1) / cell, gh = (pHeight + cell - 1) / cell;

        // A cell is inside when most of it is impassable.
        var inside = new bool[gw * gh];
        Parallel.For(0, gh, gy =>
        {
            for (int gx = 0; gx < gw; gx++)
            {
                int count = 0, total = 0;
                for (int y = gy * cell, ye = Math.Min(pHeight, y + cell); y < ye; y++)
                    for (int x = gx * cell, xe = Math.Min(pWidth, x + cell); x < xe; x++)
                    {
                        total++;
                        if (impassable[y * pWidth + x] != 0) count++;
                    }
                inside[gy * gw + gx] = count * 2 > total;
            }
        });

        var toOutside = Chamfer(inside, gw, gh, sourceIsInside: false);
        var toInside = Chamfer(inside, gw, gh, sourceIsInside: true);
        var signed = new float[gw * gh];
        float scale = (float)(cell / baronyWidth);
        for (int i = 0; i < signed.Length; i++)
            signed[i] = inside[i] ? toOutside[i] * scale : -toInside[i] * scale;

        return new PolarIce(signed, gw, gh, cell, climate.WarmC, pWidth, pHeight, baronyWidth, noise);
    }

    /// <summary>
    /// The ice weight at a point in province space (<paramref name="px"/>, <paramref name="py"/>,
    /// unrounded; the writer passes its warped point, so the edge is ragged at material scale too).
    /// </summary>
    public double At(double px, double py)
    {
        double bx = px / _baronyWidth, by = py / _baronyWidth;
        double push = SwellReach * _noise.Noise2D(bx / 3 + 517.3, by / 3 - 288.1)
                    + RoughReach * _noise.Noise2D(bx * 1.6 - 91.7, by * 1.6 + 403.9);

        double s = Signed(px, py) + push - Inset;
        double wall = Smooth(Math.Clamp(s / (2 * Feather) + 0.5, 0, 1));
        if (wall >= 1) return 1;

        int ix = Math.Clamp((int)px, 0, _pWidth - 1), iy = Math.Clamp((int)py, 0, _pHeight - 1);
        double warm = _warmC[iy * _pWidth + ix] + 2.2 * push;
        double cold = Smooth(Math.Clamp((IceNoneC - warm) / (IceNoneC - IceFullC), 0, 1));
        return Math.Max(wall, cold);
    }

    /// <summary>The signed distance, bilinear between cell centres.</summary>
    private double Signed(double px, double py)
    {
        double gx = px / _cell - 0.5, gy = py / _cell - 0.5;
        int x0 = Math.Clamp((int)Math.Floor(gx), 0, _gw - 1), y0 = Math.Clamp((int)Math.Floor(gy), 0, _gh - 1);
        int x1 = Math.Min(x0 + 1, _gw - 1), y1 = Math.Min(y0 + 1, _gh - 1);
        double tx = Math.Clamp(gx - x0, 0, 1), ty = Math.Clamp(gy - y0, 0, 1);
        double top = _signed[y0 * _gw + x0] * (1 - tx) + _signed[y0 * _gw + x1] * tx;
        double bottom = _signed[y1 * _gw + x0] * (1 - tx) + _signed[y1 * _gw + x1] * tx;
        return top * (1 - ty) + bottom * ty;
    }

    private static double Smooth(double t) => t * t * (3.0 - 2.0 * t);

    /// <summary>Cell distance to the nearest cell on the other side, by a (1, √2) chamfer. Capped,
    /// since only the first barony width or two either side of an edge is ever read.</summary>
    private static float[] Chamfer(bool[] inside, int w, int h, bool sourceIsInside)
    {
        const float Cap = 64f, D = 1.41421356f;
        var d = new float[w * h];
        for (int i = 0; i < d.Length; i++) d[i] = inside[i] == sourceIsInside ? 0f : Cap;
        for (int y = 0; y < h; y++)
            for (int x = 0, i = y * w; x < w; x++, i++)
            {
                if (d[i] == 0f) continue;
                float v = d[i];
                if (x > 0) v = Math.Min(v, d[i - 1] + 1f);
                if (y > 0)
                {
                    v = Math.Min(v, d[i - w] + 1f);
                    if (x > 0) v = Math.Min(v, d[i - w - 1] + D);
                    if (x + 1 < w) v = Math.Min(v, d[i - w + 1] + D);
                }
                d[i] = v;
            }
        for (int y = h - 1; y >= 0; y--)
            for (int x = w - 1, i = y * w + x; x >= 0; x--, i--)
            {
                if (d[i] == 0f) continue;
                float v = d[i];
                if (x + 1 < w) v = Math.Min(v, d[i + 1] + 1f);
                if (y + 1 < h)
                {
                    v = Math.Min(v, d[i + w] + 1f);
                    if (x + 1 < w) v = Math.Min(v, d[i + w + 1] + D);
                    if (x > 0) v = Math.Min(v, d[i + w - 1] + D);
                }
                d[i] = v;
            }
        return d;
    }
}
