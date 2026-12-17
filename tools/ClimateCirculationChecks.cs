using Ck3MapGen.Config;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Tools;

/// <summary>
/// Runs <see cref="Circulation"/> on a raw half-degree grid and writes what it worked out, so the port
/// can be compared number for number against the Python prototype it came from.
///
/// The folder holds <c>meta.txt</c> (width, height, then the eight settings in
/// <see cref="Circulation.Settings"/> order, whitespace separated), <c>lat.f32</c> (one per row),
/// <c>land.u8</c> and <c>km.f32</c> (one per cell, row 0 at the top). Outputs go beside them as
/// <c>out_*.f32</c>.
/// </summary>
internal static class ClimateCirculationChecks
{
    public static int Run(string? folder)
    {
        if (folder is null || !Directory.Exists(folder))
        {
            Console.Error.WriteLine("--verify-climate-circulation <folder with meta.txt, lat.f32, land.u8, km.f32>");
            return 2;
        }

        var meta = File.ReadAllText(Path.Combine(folder, "meta.txt"))
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        int w = (int)meta[0], h = (int)meta[1];
        var settings = new Circulation.Settings(meta[2], meta[3], meta[4], meta[5], meta[6], meta[7], meta[8], meta[9]);

        var lat = ReadFloats(Path.Combine(folder, "lat.f32"));
        var land = File.ReadAllBytes(Path.Combine(folder, "land.u8"));
        var km = ReadFloats(Path.Combine(folder, "km.f32"));
        if (lat.Length != h || land.Length != w * h || km.Length != w * h)
        {
            Console.Error.WriteLine($"sizes do not match {w}x{h}");
            return 2;
        }

        var r = Circulation.Run(w, h, lat, land, km, settings);
        Write("cont", r.Continentality);
        Write("anom", r.AnomalyC);
        Write("mean", r.MeanC);
        Write("range", r.RangeC);
        Write("aprsep", r.AprSepMm);
        Write("octmar", r.OctMarMm);
        Write("driest", r.DriestShare);
        Write("driest_summer", r.DriestSummerShare);
        Write("wettest_winter", r.WettestWinterShare);
        Write("sst", r.SeaSurfaceC);
        Console.WriteLine($"circulation {w}x{h}: {r.Milliseconds} ms");
        return 0;

        void Write(string name, float[] data)
        {
            var bytes = new byte[data.Length * 4];
            Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
            File.WriteAllBytes(Path.Combine(folder, $"out_{name}.f32"), bytes);
        }
    }

    /// <summary>
    /// <c>--climate-ab &lt;folder&gt;</c> with the usual heightmap or Forge flags: builds the terrain as a
    /// run would, then the climate stage once per model, and writes each model's Koppen class and
    /// yearly rain on a sampled grid (<c>koppen_bands.u8</c>, <c>annual_circulation.f32</c>…), with
    /// <c>land.u8</c>, <c>lat.f32</c> (per sampled row) and <c>meta.txt</c>. Nothing else of the
    /// world is made, so a map costs seconds rather than a full run.
    /// </summary>
    public static int Compare(Core.GenerationOptions options, string folder)
    {
        var cfg = options.Config;
        var source = options.Heightmap ?? throw new InvalidOperationException("--climate-ab needs --heightmap or --forge.");
        Directory.CreateDirectory(folder);

        var image = source.Produce(cfg, CancellationToken.None, ConsoleProgress.Instance);
        var terra = TerrainData.FromElevation(image.ToElevation(cfg), cfg);
        var landMask = Raster.LandMask(terra.Elevation, cfg);
        int pw = cfg.ProvinceWidth, ph = cfg.ProvinceHeight;

        int step = Math.Max(1, pw / 1152);
        int sw = pw / step, sh = ph / step;
        var land = new byte[sw * sh];
        for (int y = 0; y < sh; y++)
            for (int x = 0; x < sw; x++)
                land[y * sw + x] = landMask[y * step * pw + x * step];
        File.WriteAllBytes(Path.Combine(folder, "land.u8"), land);

        var log = new List<string> { $"{sw} {sh} {pw} {ph} {cfg.EquatorPosition} {cfg.MapLatitudeSpan}" };
        float[]? latitudes = null;
        string? firstHash = null;

        // The circulation's own grid, in the --verify-climate-circulation folder format, so the
        // Python prototype can be run on this very world (grid.txt says where the map's rows are).
        ClimateModel.CirculationInputTap = input =>
        {
            string grid = Path.Combine(folder, "circulation");
            if (Directory.Exists(grid)) return;
            Directory.CreateDirectory(grid);
            var s = input.Settings;
            File.WriteAllText(Path.Combine(grid, "meta.txt"), string.Join(" ",
                new double[] { input.Width, input.Rows, s.EquatorC, s.PoleC, s.SeasonalRangeC, s.ReachCells,
                    s.RainoutPerCell, s.Orographic, s.Convective, s.MedianRainfallMm }
                    .Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            File.WriteAllText(Path.Combine(grid, "grid.txt"), $"{input.PadTop} {input.MapRows}");
            File.WriteAllBytes(Path.Combine(grid, "lat.f32"), Bytes(input.Latitude));
            File.WriteAllBytes(Path.Combine(grid, "land.u8"), input.Land);
            File.WriteAllBytes(Path.Combine(grid, "km.f32"), Bytes(input.Km));
        };

        foreach (var method in new[] { ClimateMethod.Bands, ClimateMethod.Circulation, ClimateMethod.Circulation })
        {
            cfg.ClimateMethod = method;
            var sw0 = System.Diagnostics.Stopwatch.StartNew();
            var field = ClimateModel.Build(cfg, terra.ProvinceElevation, landMask, new Core.Rng(cfg.Seed ^ 0x0C11));
            long ms = sw0.ElapsedMilliseconds;

            // The second circulation run is only there to prove the model gives the same answer twice.
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Bytes(field.AnnualMm).Concat(Bytes(field.MeanC)).ToArray()));
            if (method == ClimateMethod.Circulation && firstHash is not null)
            {
                log.Add($"circulation-repeat {ms} {(hash == firstHash ? "identical" : "DIFFERENT")}");
                continue;
            }
            if (method == ClimateMethod.Circulation) firstHash = hash;

            latitudes ??= Enumerable.Range(0, sh).Select(y => field.LatitudeDeg[y * step]).ToArray();
            var koppen = new byte[sw * sh];
            var annual = new float[sw * sh];
            var dryness = new float[sw * sh];
            Parallel.For(0, sh, y =>
            {
                for (int x = 0; x < sw; x++)
                {
                    int i = y * step * pw + x * step, o = y * sw + x;
                    koppen[o] = (byte)(landMask[i] != 0 ? field.Zone(i) : KoppenClass.Ocean);
                    annual[o] = field.AnnualMm[i];
                    dryness[o] = (float)Math.Min(100, field.Dryness(i));
                }
            });
            string name = method.ToString().ToLowerInvariant();
            File.WriteAllBytes(Path.Combine(folder, $"koppen_{name}.u8"), koppen);
            File.WriteAllBytes(Path.Combine(folder, $"annual_{name}.f32"), Bytes(annual));
            File.WriteAllBytes(Path.Combine(folder, $"dryness_{name}.f32"), Bytes(dryness));
            log.Add($"{name} {ms}");
        }

        File.WriteAllBytes(Path.Combine(folder, "lat.f32"), Bytes(latitudes!));
        ClimateModel.CirculationInputTap = null;
        File.WriteAllLines(Path.Combine(folder, "meta.txt"), log);
        Console.WriteLine(string.Join(Environment.NewLine, log));
        return 0;

        static byte[] Bytes(float[] data)
        {
            var bytes = new byte[data.Length * 4];
            Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
            return bytes;
        }
    }

    private static float[] ReadFloats(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var data = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, data, 0, data.Length * 4);
        return data;
    }
}
