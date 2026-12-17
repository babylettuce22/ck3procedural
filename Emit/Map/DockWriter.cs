using System.Globalization;
using System.Text;
using Ck3MapGen.Config;
using Ck3MapGen.Io;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

/// <summary>
/// Draws the docks of the harbour towns <see cref="Harbours"/> chose: <c>docks.txt</c>, the file
/// vanilla 1.21 draws its 370 from.
///
/// The harbour was found at province resolution; here each dock is laid against the heightmap the
/// engine renders, so its land end meets the beach it was drawn for. Measured on vanilla:
/// <list type="bullet">
/// <item><b>Orientation.</b> The mesh's local -X points inland (within 14 degrees of the shore's
/// normal at the median), so +X runs out to sea. Under the vertical-axis quaternion
/// (0, sin t/2, 0, cos t/2) local +X lands on world (cos t, -sin t); out to sea along (dx, dy) in
/// image space is (dx, -dy) in the world, so t = atan2(dy, dx).</item>
/// <item><b>Where along the line.</b> The beach is crossed 1.5 units inland of the small jetty's
/// origin at the median, and its deck reaches 2.08 units back at scale 0.9: the land end overlaps
/// the beach by under half a unit. Each dock is put at the same overlap.</item>
/// <item><b>Height.</b> The transform's Y is an offset above the ground under the origin, which
/// is the sea bed. Vanilla's ground plus offset is 2.2 at the median for the jetty and 2.7 for the
/// pier, which stands each deck (top at 1.0 x scale above its origin) a fifth of a unit over the
/// water plane at 3.0. Set per dock here from the ground it stands on, so a deep berth does not
/// drown its deck.</item>
/// <item><b>Scale.</b> The jetty at 0.9 (vanilla 0.83-0.94), the moored-boat piers at 0.55
/// (0.47-0.68).</item>
/// </list>
/// A dock whose footprint finds land under it is turned a little either way; the pier falls back
/// to the jetty; failing those it is not drawn.
/// </summary>
public static class DockWriter
{
    /// <param name="Mesh">pdxmesh name.</param>
    /// <param name="Back">Land end, local -X, in mesh units.</param>
    /// <param name="Out">Sea end, local +X.</param>
    /// <param name="Left">Local -Z extent (a positive number).</param>
    /// <param name="Right">Local +Z extent.</param>
    private sealed record Model(string Mesh, double Back, double Out, double Left, double Right, double Scale);

    private static readonly Model Jetty = new("gdp_docks_01_a_mesh", 2.08, 1.42, 0.63, 0.63, 0.9);
    private static readonly Model[] Piers =
    [
        new("gdp_docks_02_a_mesh", 2.41, 4.22, 5.26, 3.28, 0.55),
        new("gdp_docks_03_a_mesh", 2.32, 4.22, 5.26, 3.28, 0.55),
    ];

    /// <summary>How far the deck's land end lies over the beach, world units.</summary>
    private const double Overlap = 0.45;

    /// <summary>Where each deck's top should stand, world units: a fifth above the water plane.</summary>
    private const double DeckLevel = 3.2;

    /// <summary>The deck's top above its origin, mesh units (measured off all three meshes).</summary>
    private const double DeckTop = 1.0;

    /// <summary>The water plane, world units (<see cref="MapDataWriter.WaterPlane16"/>).</summary>
    private const double Water = MapDataWriter.WaterPlane16 * 50.0 / 65535;

    /// <summary>Share of a footprint's samples that may land on dry ground, for a jagged shore.</summary>
    private const double AllowedLand = 0.08;

    public static int WriteAll(string modDir, MapConfig cfg, ushort[] heightmap, Harbour[] harbours)
    {
        var placed = new Dictionary<Model, List<(double X, double Y, double Z, double Angle)>>();
        foreach (var model in Piers.Prepend(Jetty)) placed[model] = [];
        int wanted = 0, turned = 0, smaller = 0, dropped = 0;
        int height = cfg.ProvinceHeight;

        for (int label = 0; label < harbours.Length; label++)
        {
            var harbour = harbours[label];
            if (!harbour.Exists) continue;
            wanted++;

            var models = harbour.Large ? new[] { Piers[label % Piers.Length], Jetty } : new[] { Jetty };
            bool done = false;
            foreach (var model in models)
            {
                foreach (double turn in (double[])[0, 0.2, -0.2, 0.4, -0.4])
                {
                    double c = Math.Cos(turn), s = Math.Sin(turn);
                    double dx = harbour.DirX * c - harbour.DirY * s, dy = harbour.DirX * s + harbour.DirY * c;
                    if (!Lay(harbour, dx, dy, model, out var x, out var y, out var lift)) continue;
                    var (wx, wz) = WorldSpace.FromImage(x, y, height);
                    placed[model].Add((wx, lift, wz, Math.Atan2(dy, dx)));
                    if (turn != 0) turned++;
                    if (model == Jetty && harbour.Large) smaller++;
                    done = true;
                    break;
                }
                if (done) break;
            }
            if (!done) dropped++;
        }

        Write(Path.Combine(modDir, "gfx", "map", "map_object_data", "docks.txt"), placed);
        int drawn = wanted - dropped;
        Console.WriteLine($"  docks: {drawn} drawn of {wanted} harbours ({drawn - placed[Jetty].Count} piers with boats, " +
                          $"{placed[Jetty].Count} jetties; {turned} turned to fit the shore, {smaller} piers too wide " +
                          $"for their water and drawn as jetties, {dropped} with no room)");
        return drawn;

        // Lays a dock along (dx, dy) from the harbour's shore pixel: where the rendered shoreline
        // actually is on that line, then whether the footprint is water.
        bool Lay(Harbour harbour, double dx, double dy, Model model, out double x, out double y, out double lift)
        {
            x = y = lift = 0;
            double ox = harbour.ShoreX + 0.5, oy = harbour.ShoreY + 0.5;

            // The last dry point walking out to sea, at a tenth of a unit.
            double beach = double.NaN;
            bool wasDry = false;
            for (double t = -3; t <= 4; t += 0.1)
            {
                bool dry = Ground(ox + dx * t, oy + dy * t) >= Water;
                if (wasDry && !dry) { beach = t - 0.05; break; }
                wasDry = dry;
            }
            if (double.IsNaN(beach)) return false;

            double along = beach + model.Back * model.Scale - Overlap;
            x = ox + dx * along;
            y = oy + dy * along;

            // The footprint, past the overlap, must be water.
            int samples = 0, land = 0;
            for (double u = -model.Back * model.Scale + Overlap + 0.4; u <= model.Out * model.Scale; u += 0.4)
                for (double v = -model.Left * model.Scale; v <= model.Right * model.Scale + 1e-9; v += 0.4)
                {
                    // Local +Z is world (sin t, cos t), image (sin t, -cos t) = (dy, -dx) here.
                    double px = x + dx * u + dy * v, py = y + dy * u - dx * v;
                    samples++;
                    if (Ground(px, py) >= Water - 0.05) land++;
                }
            if (samples == 0 || land > samples * AllowedLand) return false;

            double ground = Ground(x, y);
            if (double.IsNaN(ground)) return false;
            lift = DeckLevel - DeckTop * model.Scale - ground;
            return true;
        }

        // The ground the engine draws at a province-space point, world units: bilinear between the
        // texel centres of the heightmap as it will be reconstructed, the grids lined up by
        // Raster.ProvinceBlock's row offset.
        double Ground(double px, double py)
        {
            int scaleX = cfg.Width / cfg.ProvinceWidth, scaleY = cfg.Height / cfg.ProvinceHeight;
            double fx = px * scaleX - 0.5, fy = py * scaleY + Raster.ProvinceRowOffset(scaleY) - 0.5;
            if (fx < 0 || fy < 0 || fx >= cfg.Width - 1 || fy >= cfg.Height - 1) return double.NaN;
            int x0 = (int)fx, y0 = (int)fy;
            double tx = fx - x0, ty = fy - y0;
            long i = (long)y0 * cfg.Width + x0;
            double top = heightmap[i] * (1 - tx) + heightmap[i + 1] * tx;
            double bottom = heightmap[i + cfg.Width] * (1 - tx) + heightmap[i + cfg.Width + 1] * tx;
            return (top * (1 - ty) + bottom * ty) * (50.0 / 65535);
        }
    }

    private static void Write(string path, Dictionary<Model, List<(double X, double Y, double Z, double Angle)>> placed)
    {
        var culture = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(4096);
        // Vanilla defines temp_layer only in test_objects.txt, which the mod's replace_path on
        // map_object_data drops. Without this block the game rejects every dock ("invalid layer")
        // and draws none. Same values as vanilla's.
        sb.Append("layer={\n\tname=\"temp_layer\"\n\tfade_in=0\n\tfade_out=11\n\tcategory=\"\"\n\tmasks=\"\"\n\tvisibility_tags=\"\"\n}\n");
        foreach (var (model, docks) in placed)
        {
            // As vanilla's docks.txt: drawn in the under-water pass, not clamped to the water, on
            // the layer it uses.
            MapObjectBlock.AppendHeader(sb, model.Mesh.Replace("_mesh", ""), "MapUnderWater", clampToWater: false,
                generatedContent: false, "temp_layer", "pdxmesh", model.Mesh, docks.Count);
            sb.Append("\ttransform=\"");
            for (int i = 0; i < docks.Count; i++)
            {
                var (x, y, z, angle) = docks[i];
                if (i > 0) sb.Append('\n');
                sb.Append(x.ToString("F6", culture)).Append(' ')
                  .Append(y.ToString("F6", culture)).Append(' ')
                  .Append(z.ToString("F6", culture)).Append(" 0.000000 ")
                  .Append(Math.Sin(angle / 2).ToString("F6", culture)).Append(" 0.000000 ")
                  .Append(Math.Cos(angle / 2).ToString("F6", culture));
                string s = model.Scale.ToString("F6", culture);
                sb.Append(' ').Append(s).Append(' ').Append(s).Append(' ').Append(s);
            }
            sb.Append("\"}\n");
        }
        ParadoxText.WriteBom(path, sb.ToString());
    }
}
