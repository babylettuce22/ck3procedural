using Ck3MapGen.Config;
using Ck3MapGen.Core;

namespace Ck3MapGen.MapGen;

public sealed class ClimateField
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required float[] MeanC { get; init; }
    public required float[] WarmC { get; init; }
    public required float[] ColdC { get; init; }
    public required float[] AnnualMm { get; init; }
    public required float[] SummerMm { get; init; }
    public required float[] WinterMm { get; init; }
    public required float[] LatitudeDeg { get; init; }

    /// <summary>Where the user painted the climate, or null when none was. See <see cref="ClimatePaintInfluence"/>.</summary>
    public ClimatePaintInfluence? Painted { get; init; }

    /// <summary>
    /// The elevation, in km, that the temperatures above were computed for: the heightmap blurred
    /// over <c>ReliefBlurPixels</c>. Null when the field was not built by the model (test fixtures).
    ///
    /// The blur is right for climate — a lone peak does not make its province alpine — but it
    /// averages a summit down with its valleys, so a 4 km top reads as 1-1.5 km and stays 15 C
    /// too warm. Anything that cares about a single summit (permanent mountain snow) has to cool
    /// the temperature back down by the gap. See <see cref="SummitWarmC"/>.
    /// </summary>
    public float[]? ReliefKm { get; init; }

    /// <summary>Heightmap value to altitude, the scale <see cref="ReliefKm"/> was measured on.</summary>
    public AltitudeScale Altitude { get; init; }

    /// <summary>Local departures from the smooth field, read only by <see cref="Zone"/>. Null leaves
    /// the zones on the field's own contours.</summary>
    public ClimateTexture? Texture { get; init; }

    /// <summary>
    /// The Koppen class at one pixel: the one place the field is turned into a class, so the painted
    /// ground, the walls and the previews all draw the same borders.
    ///
    /// The field is smooth on purpose, and a smooth field cut at a fixed threshold gives a border like
    /// a ruled line: the hot/cold line ran along a parallel for a thousand pixels. The small local
    /// departures here are what soil and slope do to a real biome edge. They stay out of the arrays
    /// because everything else reading those wants the regional climate, and the terrain painter
    /// measures how fast it changes to decide how wide to blend.
    /// </summary>
    public KoppenClass Zone(int index)
    {
        var (warmer, wetter) = LocalDeparture(index);
        return Koppen.Classify(WarmC[index] + warmer, ColdC[index] + warmer, MeanC[index] + warmer,
            AnnualMm[index] * wetter, SummerMm[index] * wetter, WinterMm[index] * wetter, Seasonality(index),
            MonthsAt(index, wetter));
    }

    /// <summary>
    /// Where the model worked out twelve months (<see cref="Circulation"/>), the driest and wettest
    /// single months at one pixel: the month's share of the year at this place, times the pixel's
    /// own year. Painted ground keeps the half-year estimate in proportion to the paint, since the
    /// brush states only the halves.
    /// </summary>
    private MonthlyRain? MonthsAt(int index, float wetter)
    {
        if (Months is not { } months) return null;

        int x = index % Width, y = index / Width;
        float gx = (x + 0.5f) * months.Width / Width - 0.5f;
        float gy = (y + 0.5f) * months.Height / Height - 0.5f;
        double annual = AnnualMm[index] * wetter;
        double driest = Math.Max(0, Field.Sample(months.DriestShare, months.Width, months.Height, gx, gy)) * annual;
        double driestSummer = Math.Max(0, Field.Sample(months.DriestSummerShare, months.Width, months.Height, gx, gy)) * annual;
        double wettestWinter = Math.Max(0, Field.Sample(months.WettestWinterShare, months.Width, months.Height, gx, gy)) * annual;

        if (Painted is not null)
        {
            double paint = Math.Clamp(Painted.At(x, y, Width, Height), 0f, 1f);
            if (paint > 0)
            {
                double summer = SummerMm[index] * wetter, winter = WinterMm[index] * wetter;
                driest += (Math.Min(summer, winter) / 6 - driest) * paint;
                driestSummer += (summer / 6 - driestSummer) * paint;
                wettestWinter += (winter / 6 - wettestWinter) * paint;
            }
        }
        return new MonthlyRain(driest, driestSummer, wettestWinter);
    }

    /// <summary>The single months Koppen reads, as shares of the year, on the climate's coarse grid.
    /// Null for the band model, which has only half-years.</summary>
    public ClimateMonths? Months { get; init; }

    /// <summary>
    /// Rainfall over the Koppen arid line at one pixel: under 0.5 is desert, under 1 steppe. Carries
    /// the same local departures as <see cref="Zone"/>, so the two never disagree about a place;
    /// <paramref name="regional"/> leaves them out, for a reader that wants the smooth field.
    /// </summary>
    public double Dryness(int index, bool regional = false)
    {
        var (warmer, wetter) = regional ? (0f, 1f) : LocalDeparture(index);
        double annual = AnnualMm[index] * wetter;
        double line = Koppen.AridLine(MeanC[index] + warmer, annual,
            Koppen.WarmHalf(SummerMm[index] * wetter, WinterMm[index] * wetter, Seasonality(index)));
        return line <= 0 ? double.PositiveInfinity : Math.Max(0, annual) / line;
    }

    /// <summary>
    /// True where the climate reads as continental grassland: among the most seasonal of this
    /// map's temperate land, a mild year, and only modest rain. Vanilla paints its steppe there
    /// whatever Koppen calls it: under its steppe provinces the circulation model, run on Earth,
    /// gives Dfa/b 41%, cold desert 24%, Mediterranean 17% and BSk only 14%, so BSk alone paints a
    /// third of vanilla's steppe in the wrong places.
    ///
    /// The seasonal swing is ranked within the map (<paramref name="rangeLine"/>, from
    /// <see cref="SteppeRangeLine"/>) rather than held to Earth's degrees: generated continents
    /// are far smaller than Eurasia, and on h121 no pixel at all had Earth's steppe winters and
    /// summers together. Fitted on vanilla's flat provinces: F1 0.36 against 0.15 for BSk alone,
    /// 7.9% of them steppe against vanilla's 5.7%. <paramref name="fray"/> (0..1, the forest
    /// mosaic noise) moves the rain edge so the grass breaks into forest-steppe instead of
    /// following a contour. Only for the circulation model: band-model worlds keep their terrain.
    /// </summary>
    public bool IsSteppeClimate(int index, double fray, double rangeLine)
    {
        if (Months is null) return false;
        var (warmer, _) = LocalDeparture(index);
        double mean = MeanC[index] + warmer;
        if (mean <= SteppeMeanLowC || mean >= SteppeMeanHighC) return false;
        if (WarmC[index] - ColdC[index] <= rangeLine) return false;
        return Dryness(index) < SteppeDryness + (0.5 - fray) * SteppeDrynessFray;
    }

    /// <summary>
    /// The seasonal swing (warmest minus coldest month) that only the most continental
    /// <see cref="SteppeRangeShare"/> of this map's temperate land exceeds: land neither polar
    /// (warmest month 10 C or more) nor tropical (coldest under 18 C), with a mean of 0-20 C.
    /// Infinite for the band model, so nothing qualifies.
    /// </summary>
    public double SteppeRangeLine(byte[] landMask)
    {
        if (Months is null) return double.PositiveInfinity;
        var swings = new List<float>();
        for (int i = 0; i < landMask.Length; i += 7)
        {
            if (landMask[i] == 0 || WarmC[i] < 10 || ColdC[i] >= 18 || MeanC[i] <= 0 || MeanC[i] >= 20) continue;
            swings.Add(WarmC[i] - ColdC[i]);
        }
        if (swings.Count == 0) return double.PositiveInfinity;
        swings.Sort();
        return swings[(int)Math.Min(swings.Count - 1, swings.Count * (1 - SteppeRangeShare))];
    }

    private const double SteppeRangeShare = 0.2, SteppeMeanLowC = 2, SteppeMeanHighC = 15;
    private const double SteppeDryness = 2.0, SteppeDrynessFray = 0.5;

    /// <summary>Degrees from the equator at which the year has a full warm and cold half.</summary>
    public const double SeasonalLatitudeDeg = 10.0;

    /// <summary>
    /// How far one pixel's year splits into a warm and a cold half: 0 at the equator, 1 from
    /// <see cref="SeasonalLatitudeDeg"/> out. Painted ground keeps the season its brush states.
    /// </summary>
    public double Seasonality(int index)
    {
        int y = index / Width;
        double seasonal = Math.Min(1.0, Math.Abs(LatitudeDeg[y]) / SeasonalLatitudeDeg);
        if (seasonal >= 1 || Painted is null) return seasonal;
        double painted = Math.Clamp(Painted.At(index % Width, y, Width, Height), 0f, 1f);
        return seasonal + (1 - seasonal) * painted;
    }

    private (float Warmer, float Wetter) LocalDeparture(int index)
    {
        if (Texture is not { } texture) return (0f, 1f);

        int x = index % Width, y = index / Width;
        float gx = (x + 0.5f) * texture.Width / Width - 0.5f;
        float gy = (y + 0.5f) * texture.Height / Height - 0.5f;
        // Painted ground is the user's statement and keeps the edge the brush gave it.
        float share = Painted is null ? 1f : 1f - Math.Clamp(Painted.At(x, y, Width, Height), 0f, 1f);
        return (Field.Sample(texture.DeltaC, texture.Width, texture.Height, gx, gy) * share,
            MathF.Exp(Field.Sample(texture.LogRain, texture.Width, texture.Height, gx, gy) * share));
    }

    /// <summary>
    /// Warmest-month temperature at a point whose own (unblurred) heightmap value is
    /// <paramref name="elevation"/>, sampled at field coordinates (<paramref name="x"/>, <paramref name="y"/>).
    /// Applies the model's lapse rate to the gap between that height and the blurred relief the
    /// field was computed for. Falls back to the plain sample when the field carries no relief.
    /// </summary>
    public double SummitWarmC(float x, float y, float elevation)
    {
        double warm = Field.Sample(WarmC, Width, Height, x, y);
        if (ReliefKm is null || Altitude.MetresPerUnit <= 0) return warm;
        double actualKm = Altitude.Km(elevation);
        double reliefKm = Field.Sample(ReliefKm, Width, Height, x, y);
        return warm - ClimateModel.LapseCPerKm * (actualKm - reliefKm);
    }
}

/// <summary>
/// How heightmap values read as altitude, for the climate only: the terrain itself is not moved.
///
/// The highest land is <see cref="MapConfig.PeakElevationMetres"/>. Scaled straight from there down,
/// a heightmap that keeps most of its land high in its range comes out as one enormous plateau: an
/// imported map (2026-12-15) averaged over 1,200 m with a quarter of its land above 2,200, and lost
/// its hot deserts to the cold. Real land is not laid out like that; it is mostly low, with a little
/// very high ground. So when the land would average above <see cref="MapConfig.AverageElevationMetres"/>
/// the scale is bent, by an exponent, until it does not. Sea level and the peak stay where they were.
/// A map whose land is already low enough keeps the straight scale.
/// </summary>
/// <param name="Sea">Heightmap value of the sea surface.</param>
/// <param name="Peak">Heightmap value of the highest land.</param>
/// <param name="MetresPerUnit">Metres per unit along the straight scale.</param>
/// <param name="Exponent">1 for the straight scale; above it, low ground is lowered further.</param>
public readonly record struct AltitudeScale(float Sea, float Peak, double MetresPerUnit, double Exponent = 1)
{
    public static AltitudeScale Fit(MapConfig cfg, float[] elevation, byte[] landMask, float sea, float peak)
    {
        double range = Math.Max(1.0, peak - sea);
        var straight = new AltitudeScale(sea, peak, cfg.PeakElevationMetres / range);

        double target = cfg.AverageElevationMetres;
        if (target <= 0 || target >= cfg.PeakElevationMetres || peak <= sea) return straight;

        // The average, not the median: it is what sets how much the land is cooled overall, and a map
        // of flat coast below a huge upland has an ordinary median (the imported map above did).
        const int bins = 1024;
        var share = new long[bins + 1];
        long land = 0;
        for (int i = 0; i < elevation.Length; i++)
        {
            if (landMask[i] == 0) continue;
            share[(int)Math.Round(Math.Clamp((elevation[i] - sea) / range, 0, 1) * bins)]++;
            land++;
        }
        if (land == 0) return straight;

        double Average(double exponent)
        {
            double sum = 0;
            for (int b = 1; b <= bins; b++) sum += share[b] * Math.Pow(b / (double)bins, exponent);
            return sum / land * cfg.PeakElevationMetres;
        }

        double before = Average(1);
        if (before <= target) return straight;

        double low = 1, high = MaxExponent;
        for (int step = 0; step < 40; step++)
        {
            double mid = (low + high) * 0.5;
            if (Average(mid) > target) low = mid; else high = mid;
        }

        Console.WriteLine($"    altitude: land would average {before:F0} m, a plateau; " +
                          $"read as {Average(high):F0} m for the climate (curve {high:F2})");
        return straight with { Exponent = high };
    }

    /// <summary>Past this even high shoulders read as lowland. A map that needs more is a table top.</summary>
    private const double MaxExponent = 4.0;

    /// <summary>The heightmap value that stands at this one's altitude on the straight scale.</summary>
    public float Settle(float elevation)
    {
        if (elevation <= Sea) return Sea;
        if (Exponent == 1) return elevation;
        double range = Math.Max(1.0, Peak - Sea);
        return (float)(Sea + range * Math.Pow((elevation - Sea) / range, Exponent));
    }

    /// <summary>Altitude in km at a heightmap value.</summary>
    public double Km(float elevation) => (Settle(elevation) - Sea) * MetresPerUnit / 1000.0;
}

/// <summary>Local temperature and log-rainfall departures on the climate's coarse grid.</summary>
public sealed record ClimateTexture(float[] DeltaC, float[] LogRain, int Width, int Height);

/// <summary>Single months as shares of the year's rain: the driest, the driest of the warm half and
/// the wettest of the cold half. See <see cref="ClimateField.Months"/>.</summary>
public sealed record ClimateMonths(float[] DriestShare, float[] DriestSummerShare, float[] WettestWinterShare,
    int Width, int Height);

public static class ClimateModel
{
    // Zone-border texture. The noise peaks near these and is mostly within a third of them, which
    // moves a border by tens of pixels without seeding islands of one climate deep inside another.
    private const double TextureC = 2.5;
    private const double TextureLogRain = 0.22;
    /// <summary>Cycles across a reference-width map for the broadest octave.</summary>
    private const double TextureFrequency = 24.0;

    private const int GridWidth = 1024;
    private const int Sweeps = 6;
    public const double LapseCPerKm = 6.5;
    private const double ItczShiftDeg = 6.0;

    // Subsidence drying is now modulated by continentality so coasts stay humid
    private const double SubsidenceDrying = 0.60;
    private const double CondensationRate = 0.35;
    private const double RisingBranchBias = 0.10;

    private const double EquatorialSeasonalRangeC = 2.0;
    private const double ContinentalAmplification = 0.4;
    private const double MaritimeWarmingC = 8.0;
    private const double MeridionalWindShare = 0.35;
    private const double WindWanderStrength = 0.05;
    private const double OceanEvaporation = 0.30;
    private const double LandRecycling = 0.48;
    private const double ReliefBlurPixels = 140;

    /// <summary>
    /// Everything the model works out before the user's paint is heard from: the coarse-grid
    /// temperatures and the two seasonal rainfall sweeps, plus the relief they are finished
    /// against. Kept as a value so the Climate tab can run <see cref="Prepare"/> once for a
    /// heightmap and <see cref="Finish"/> per stroke — the sweeps and the relief blur are the cost
    /// of this stage and none of it depends on the paint.
    /// </summary>
    public sealed class Base
    {
        public required MapConfig Config { get; init; }
        public required float[] PixelKm { get; init; }
        public required AltitudeScale Altitude { get; init; }
        public required float[] CoarseKm { get; init; }
        public required byte[] LandMask { get; init; }
        public required byte[] CoarseWater { get; init; }
        public required float[] July { get; init; }
        public required float[] January { get; init; }
        public required float[] AnnualC { get; init; }
        public required float[] SeasonalRange { get; init; }
        /// <summary>Set by the circulation model, whose <see cref="July"/> and <see cref="January"/>
        /// are then April-September and October-March totals already in mm. Null for the band model.</summary>
        public required ClimateMonths? Months { get; init; }
        public required int CoarseWidth { get; init; }
        public required int CoarseHeight { get; init; }
        public required int Width { get; init; }
        public required int Height { get; init; }
        public required bool Imported { get; init; }
        public required ClimateTexture? Texture { get; init; }
        public required AzgaarClimate.Framing? Framing { get; init; }
        public required long PrepareMs { get; init; }
    }

    public static ClimateField Build(MapConfig cfg, float[] provinceElevation, byte[] landMask, Rng rng,
        AzgaarImport? azgaar = null, ClimatePaint? paint = null)
        => Finish(Prepare(cfg, provinceElevation, landMask, rng, azgaar), paint);

    /// <summary>
    /// Lays the paint over a prepared model and assembles the finished field. With no paint this
    /// is exactly what <see cref="Build"/> always did.
    /// </summary>
    /// <param name="report">Print the climate summary. Off for the Climate tab's per-stroke
    /// previews, which would otherwise fill the log with the same three lines.</param>
    public static ClimateField Finish(Base b, ClimatePaint? paint, bool report = true)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var targets = paint is null || paint.IsEmpty ? null : paint.Targets(b.CoarseWidth, b.CoarseHeight);

        var field = Assemble(b.Config, b.PixelKm, b.CoarseKm, b.LandMask, b.CoarseWater, b.July, b.January, b.AnnualC,
            b.SeasonalRange, b.CoarseWidth, b.CoarseHeight, b.Width, b.Height, b.Imported, b.Framing, b.Texture,
            targets, b.Altitude, b.Months);

        if (!report) return field;

        Report(field, b.LandMask, b.Config, b.PrepareMs + sw.ElapsedMilliseconds, b.Framing);

        if (targets is not null)
        {
            long land = 0, painted = 0;
            for (int i = 0; i < targets.Weight.Length; i++)
            {
                if (b.CoarseWater[i] == 0) continue;
                land++;
                if (targets.Weight[i] > 0.02f) painted++;
            }

            Console.WriteLine($"    climate paint: {(land == 0 ? 0 : 100.0 * painted / land):F0}% of land " +
                              "painted — the paint sets temperature and rainfall there, relief adds the rest");
        }

        return field;
    }

    /// <summary>The model up to, but not including, the user's paint. See <see cref="Base"/>.</summary>
    public static Base Prepare(MapConfig cfg, float[] provinceElevation, byte[] landMask, Rng rng,
        AzgaarImport? azgaar = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        int pw = cfg.ProvinceWidth, ph = cfg.ProvinceHeight;
        int cw = Math.Min(GridWidth, pw);
        int ch = Math.Max(2, (int)((long)cw * ph / pw));

        float sea = cfg.Limits.SeaLevelUpper;

        float peak = sea;
        for (int i = 0; i < provinceElevation.Length; i++)
            if (landMask[i] != 0 && provinceElevation[i] > peak) peak = provinceElevation[i];
        var altitude = AltitudeScale.Fit(cfg, provinceElevation, landMask, sea, peak);
        double metresPerUnit = altitude.MetresPerUnit;

        int blur = (int)Math.Round(cfg.Scaled(ReliefBlurPixels));
        var relief = provinceElevation;
        var settled = provinceElevation;

        if (blur >= 1 || altitude.Exponent != 1)
        {
            var flattened = new float[provinceElevation.Length];
            Parallel.For(0, ph, y =>
            {
                for (int i = y * pw, end = i + pw; i < end; i++) flattened[i] = altitude.Settle(provinceElevation[i]);
            });
            relief = settled = flattened;
            // Running sum: at this radius the exact-order Blur was 80% of the whole climate stage.
            if (blur >= 1) relief = Field.BlurRunning(flattened, pw, ph, blur, 2);
        }

        var pixelKm = new float[relief.Length];
        for (int i = 0; i < pixelKm.Length; i++)
            pixelKm[i] = (float)(Math.Max(0, relief[i] - sea) * metresPerUnit / 1000.0);

        var kilometres = Resample(pixelKm, pw, ph, cw, ch);
        var water = ResampleMask(landMask, pw, ph, cw, ch);

        // Read before the samples: the framing is what makes the imported temperatures mean
        // anything, so it is taken whenever the export carries one, and the latitude field every
        // seasonal term below is derived from follows it rather than the configured framing.
        var framing = azgaar is null ? null : AzgaarClimate.ReadFraming(azgaar);

        var latitude = Latitudes(cfg, ch, framing);
        var imported = azgaar is null || !cfg.AzgaarUseClimate ? null : AzgaarClimate.Sample(azgaar, cw, ch);

        float[] annualC, seasonalRange, july, january;
        ClimateMonths? months = null;

        // An export's own climate is anchored on the band model's seasons, which is what
        // AzgaarClimate was written against; the circulation runs everywhere else.
        if (cfg.ClimateMethod == ClimateMethod.Circulation && imported is null)
        {
            (annualC, seasonalRange, july, january, months) = RunCirculation(cfg, settled, sea, metresPerUnit,
                landMask, pw, ph, kilometres, latitude, cw, ch, framing);
        }
        else
        {
            var continentality = Continentality(water, cw, ch, cfg);
            var drift = TemperatureDrift(cw, ch, cfg, rng);

            (annualC, seasonalRange) = Temperature(cfg, latitude, kilometres, continentality, drift, cw, ch);

            // The export's climate, where there is one. Temperature is taken before the rainfall sweeps
            // rather than after, so the circulation runs on Azgaar's temperatures and the seasonal split
            // it produces belongs to the same world the totals will come from.
            if (imported is not null) AzgaarClimate.ApplyTemperature(annualC, imported);

            july = Precipitation(cfg, latitude, kilometres, water, continentality, annualC, seasonalRange,
                cw, ch, ItczShiftDeg, rng);
            january = Precipitation(cfg, latitude, kilometres, water, continentality, annualC, seasonalRange,
                cw, ch, -ItczShiftDeg, rng);
        }

        if (imported is not null)
        {
            AzgaarClimate.ApplyPrecipitation(july, january, imported);
            Console.WriteLine("    climate reanchored on the azgaar export: its temperature and " +
                              "rainfall pattern, our seasons and relief detail");
        }
        else if (azgaar is not null && !cfg.AzgaarUseClimate)
        {
            Console.WriteLine("    climate generated by our model, not the export's (Azgaar: Use Its Climate off); " +
                              "its latitudes kept");
        }
        else if (azgaar is not null)
        {
            Console.WriteLine("    ! the export carries no background grid (a \"Minimal\" save) — " +
                              "climate is generated, not imported");
        }

        return new Base
        {
            Config = cfg,
            PixelKm = pixelKm,
            Altitude = altitude,
            CoarseKm = kilometres,
            LandMask = landMask,
            CoarseWater = water,
            July = july,
            January = january,
            AnnualC = annualC,
            SeasonalRange = seasonalRange,
            Months = months,
            CoarseWidth = cw,
            CoarseHeight = ch,
            Width = pw,
            Height = ph,
            Imported = imported is not null,
            // Last, so its draws move nothing above. An imported climate has the export's own
            // borders to agree with and is left on them.
            Texture = imported is null ? BuildTexture(cw, ch, pw, rng) : null,
            Framing = framing,
            PrepareMs = sw.ElapsedMilliseconds,
        };
    }

    /// <summary>
    /// The circulation model on its half-degree grid, brought onto this one. Temperature is worked
    /// out again here from the circulation's continentality and sea anomaly, so the finer relief
    /// still cools what it should; rain arrives as two half-year totals in mm plus the single months
    /// Koppen reads, all smooth at this scale already.
    /// </summary>
    /// <param name="settled">Heightmap values on the climate's altitude scale, before the relief blur:
    /// the circulation's cells average their own relief, as the prototype's did.</param>
    private static (float[] Mean, float[] Range, float[] AprSep, float[] OctMar, ClimateMonths Months) RunCirculation(
        MapConfig cfg, float[] settled, float sea, double metresPerUnit, byte[] landMask, int pw, int ph,
        float[] coarseKm, float[] coarseLatitude, int cw, int ch, AzgaarClimate.Framing? framing)
    {
        var (gw, gh) = Circulation.GridFor(framing?.Span ?? cfg.MapLatitudeSpan, pw, ph);

        var mapKm = Resample(settled, pw, ph, gw, gh, v => (float)(Math.Max(0, v - sea) * metresPerUnit / 1000.0));
        var mapLand = ResampleMask(landMask, pw, ph, gw, gh);
        var mapLatitude = Latitudes(cfg, gh, framing);

        // The whole globe, pole to pole, with open sea wherever the map does not reach. The model's
        // top and bottom rows are walls (no air or current crosses them, blurs hold the edge row),
        // which is harmless near a pole and wrong anywhere else: framed on 70-28N, real Earth kept
        // its class on only 56% of the window's land and its Mediterranean went from 6% to 16%.
        // Padded with sea to the poles, 85% kept it, and the rest is real (no Africa south of it).
        // So a place's climate depends on the land around it, not on where the map was cut.
        double step = (mapLatitude[0] - mapLatitude[^1]) / Math.Max(1, gh - 1);
        if (gh < 2) step = Circulation.CellDegrees;
        int padTop = Math.Max(0, (int)Math.Floor((90 - (mapLatitude[0] + step / 2)) / step));
        int padBottom = Math.Max(0, (int)Math.Floor(((mapLatitude[^1] - step / 2) + 90) / step));
        int fullRows = padTop + gh + padBottom;

        var latitude = new float[fullRows];
        for (int y = 0; y < fullRows; y++)
            latitude[y] = (float)Math.Clamp(mapLatitude[0] - (y - padTop) * step, -90, 90);
        var land = new byte[gw * fullRows];
        var km = new float[gw * fullRows];
        Array.Copy(mapLand, 0, land, padTop * gw, mapLand.Length);
        Array.Copy(mapKm, 0, km, padTop * gw, mapKm.Length);

        var settings = new Circulation.Settings(
            cfg.EquatorTemperatureC, cfg.PoleTemperatureC, cfg.SeasonalRangeC,
            ReachCells: Math.Max(1, cfg.ContinentalityPixels) / VanillaPixelsPerCell(gw),
            RainoutPerCell: RainoutPerCell(cfg, gw),
            Orographic: cfg.OrographicRainStrength,
            Convective: cfg.ConvectiveRainStrength * Circulation.ConvectiveShare,
            MedianRainfallMm: cfg.MedianRainfallMm);
        CirculationInputTap?.Invoke(new CirculationInput(gw, fullRows, padTop, gh, latitude, land, km, settings));
        var r = Circulation.Run(gw, fullRows, latitude, land, km, settings);

        // Back to the map's own rows, then onto the finer grid.
        float[] Up(float[] f, float min, float max)
        {
            var band = new float[gw * gh];
            Array.Copy(f, padTop * gw, band, 0, band.Length);
            var up = Field.Upsample(band, gw, gh, cw, ch);
            for (int i = 0; i < up.Length; i++) up[i] = Math.Clamp(up[i], min, max);
            return up;
        }

        var cont = Up(r.Continentality, 0, 1);
        var anomaly = Up(r.AnomalyC, float.MinValue, float.MaxValue);
        var (mean, range) = Circulation.Temperature(settings, coarseLatitude, cw, ch, coarseKm,
            Array.ConvertAll(cont, v => (double)v), Array.ConvertAll(anomaly, v => (double)v));

        var months = new ClimateMonths(Up(r.DriestShare, 0, 1), Up(r.DriestSummerShare, 0, 1),
            Up(r.WettestWinterShare, 0, 1), cw, ch);

        Console.WriteLine($"    climate: circulation model on a {gw}x{fullRows} half-degree globe, the map's {gh} rows " +
                          $"in it ({r.Milliseconds} ms)");
        return (Array.ConvertAll(mean, v => (float)v), Array.ConvertAll(range, v => (float)v),
            Up(r.AprSepMm, 0, float.MaxValue), Up(r.OctMarMm, 0, float.MaxValue), months);
    }

    /// <summary>The circulation's own grid, pole to pole, as <see cref="Circulation.Run"/> receives it:
    /// the map's rows are <c>PadTop</c> to <c>PadTop + MapRows</c>.</summary>
    internal sealed record CirculationInput(int Width, int Rows, int PadTop, int MapRows, float[] Latitude,
        byte[] Land, float[] Km, Circulation.Settings Settings);

    /// <summary>
    /// Developer tools only: handed each circulation input before it runs, read-only. Lets
    /// <c>--climate-ab</c> write the grid out so the Python prototype can run on a generated world.
    /// Null in every normal run.
    /// </summary>
    internal static Action<CirculationInput>? CirculationInputTap;

    private static ClimateTexture BuildTexture(int width, int height, int fieldWidth, Rng rng)
    {
        var warmth = new SimplexNoise(rng);
        var wetness = new SimplexNoise(rng);
        var deltaC = new float[width * height];
        var logRain = new float[width * height];
        // A fixed size in province pixels, like the terrain classifier's patches.
        double frequency = TextureFrequency / MapConfig.ReferenceProvinceWidth * fieldWidth / width;

        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                deltaC[i] = (float)(TextureC * Field.Fbm(warmth, x * frequency, y * frequency, 5, gain: 0.5));
                logRain[i] = (float)(TextureLogRain * Field.Fbm(wetness, x * frequency, y * frequency, 5, gain: 0.5));
            }
        });

        return new ClimateTexture(deltaC, logRain, width, height);
    }

    /// <summary>
    /// Latitude per row, from the export's framing when there is one and the configuration's
    /// otherwise. See <see cref="AzgaarClimate.ReadFraming"/> for why an import must bring its own.
    /// </summary>
    private static float[] Latitudes(MapConfig cfg, int rows, AzgaarClimate.Framing? framing = null)
    {
        var latitude = new float[rows];
        double span = Math.Clamp(framing?.Span ?? cfg.MapLatitudeSpan, 1, 180);
        double equatorRow = (framing?.EquatorFraction ?? cfg.EquatorPosition) * rows;

        for (int y = 0; y < rows; y++)
            latitude[y] = (float)((equatorRow - (y + 0.5)) / rows * span);

        return latitude;
    }

    private static float[] Continentality(byte[] water, int width, int height, MapConfig cfg)
    {
        var distance = new int[width * height];
        Array.Fill(distance, int.MaxValue);
        var frontier = new Queue<int>();

        for (int i = 0; i < water.Length; i++)
            if (water[i] == 0) { distance[i] = 0; frontier.Enqueue(i); }

        if (frontier.Count == 0)
        {
            var solid = new float[width * height];
            Array.Fill(solid, 1f);
            return solid;
        }

        while (frontier.Count > 0)
        {
            int cell = frontier.Dequeue();
            int x = cell % width, y = cell / width;

            for (int dy = -1; dy <= 1; dy++)
            {
                int ny = y + dy;
                if (ny < 0 || ny >= height) continue;

                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = ((x + dx) % width + width) % width;
                    int next = ny * width + nx;
                    if (distance[next] != int.MaxValue) continue;

                    distance[next] = distance[cell] + 1;
                    frontier.Enqueue(next);
                }
            }
        }

        double reach = Math.Max(1, cfg.ContinentalityPixels) / VanillaPixelsPerCell(width);
        var result = new float[width * height];
        for (int i = 0; i < result.Length; i++)
            result[i] = (float)(1.0 - Math.Exp(-distance[i] / reach));

        return result;
    }

    private static double VanillaPixelsPerCell(int width)
        => (double)MapConfig.ReferenceProvinceWidth / width;

    private static float[] TemperatureDrift(int width, int height, MapConfig cfg, Rng rng)
    {
        var field = new float[width * height];
        double amplitude = cfg.TemperatureDriftC;
        if (amplitude <= 0) return field;

        var noise = new SimplexNoise(rng);
        var warp = new SimplexNoise(rng);
        double frequency = 1.5 / width;
        double warpAmplitude = width * 0.04;

        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                double qx = warp.Noise2D(x * frequency, y * frequency) * warpAmplitude;
                double qy = warp.Noise2D(x * frequency + 5.1, y * frequency - 8.3) * warpAmplitude;
                field[y * width + x] = (float)(amplitude *
                    Field.Fbm(noise, (x + qx) * frequency, (y + qy) * frequency, 3));
            }
        });

        return field;
    }

    private static (float[] Mean, float[] Range) Temperature(MapConfig cfg, float[] latitude,
        float[] kilometres, float[] continentality, float[] drift, int width, int height)
    {
        var mean = new float[width * height];
        var range = new float[width * height];

        double equatorC = cfg.EquatorTemperatureC;
        double poleC = cfg.PoleTemperatureC;

        Parallel.For(0, height, y =>
        {
            double phi = Math.Min(90, Math.Abs(latitude[y]));
            double radians = phi * Math.PI / 180.0;
            double fall = Math.Pow(Math.Sin(radians), 3.5);
            double sealevel = equatorC - (equatorC - poleC) * fall;
            double swing = cfg.SeasonalRangeC * Math.Sin(radians);

            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                mean[i] = (float)(sealevel + drift[i]
                                  + MaritimeWarmingC * (1.0 - continentality[i]) * fall
                                  - LapseCPerKm * kilometres[i]);
                range[i] = (float)((EquatorialSeasonalRangeC + swing)
                                   * (1.0 - ContinentalAmplification
                                      + ContinentalAmplification * 2.0 * continentality[i]));
            }
        });

        return (mean, range);
    }

    private static float[] Precipitation(MapConfig cfg, float[] latitude, float[] kilometres,
        byte[] water, float[] continentality, float[] annualC, float[] seasonalRange, int width, int height,
        double itczShift, Rng rng)
    {
        int n = width * height;
        var u = new float[n];
        var v = new float[n];
        var capacity = new float[n];
        var rain = new float[n];
        var moisture = new float[n];

        var noise = new SimplexNoise(rng);
        double frequency = 2.0 / width;
        double wobble = WindWanderStrength;

        Parallel.For(0, height, y =>
        {
            double phi = Math.Clamp(latitude[y] - itczShift, -90, 90);
            double abs = Math.Abs(phi);
            double hemisphere = phi >= 0 ? 1 : -1;

            double zonal = -Math.Cos(Math.PI * (abs - 15.0) / 30.0);
            double poleward = -Math.Sin(Math.PI * abs / 30.0);
            double uplift = Math.Clamp(Math.Cos(Math.PI * abs / 30.0) - RisingBranchBias, -1, 1);

            double seasonSign = Math.Clamp(latitude[y] / ClimateField.SeasonalLatitudeDeg, -1, 1) * Math.Sign(itczShift);

            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;

                double du = noise.Noise2D(x * frequency, y * frequency) * wobble;
                double dv = noise.Noise2D(x * frequency + 11.3, y * frequency + 4.7) * wobble;

                double ux = zonal + du;
                if (Math.Abs(ux) < 0.15) ux = ux >= 0 ? 0.15 : -0.15;

                u[i] = (float)ux;
                v[i] = (float)(MeridionalWindShare * (poleward * hemisphere + dv));

                float temperature = (float)(annualC[i] + seasonalRange[i] * 0.5 * seasonSign);

                // Subsidence drying scales with continentality:
                // Coastal maritime areas resist subsidence; deep interiors become arid deserts
                float cont = continentality[i];
                double effectiveSubsidence = SubsidenceDrying * (0.2 + 0.8 * cont);

                capacity[i] = (float)(Saturation(temperature)
                                      * (1.0 + effectiveSubsidence * Math.Max(0, -uplift)));

                moisture[i] = capacity[i];
                rain[i] = (float)uplift;
            }
        });

        var uplifts = rain;
        rain = new float[n];

        double perCell = RainoutPerCell(cfg, width);
        double orographic = cfg.OrographicRainStrength;
        double convective = cfg.ConvectiveRainStrength;

        for (int sweep = 0; sweep < Sweeps; sweep++)
        {
            Advect(+1);
            Advect(-1);
        }

        return rain;

        /// <summary>
        /// One upwind sweep. Sequential over rows on purpose — do not restore the Parallel.For.
        ///
        /// The march along x has to be in-place: cell x is fed by the moisture the parcel carried
        /// out of x - direction, which this same sweep has already updated. That part would be fine
        /// in parallel, since rows do not share it. What is not fine is that the wind is not purely
        /// zonal — <c>sy</c> follows the meridional component, so the sample reaches up to two rows
        /// away and reads moisture that neighbouring rows are writing at the same moment. Across
        /// threads that is a plain data race, and it was the map's largest source of run-to-run
        /// drift on a fixed seed: rainfall moved, which moved drainage, which moved the rivers, the
        /// province sizes and every border downstream of them.
        ///
        /// Sequential rows fix it for a few milliseconds — the grid is capped at
        /// <see cref="GridWidth"/> across, so this is a small part of a stage whose cost is in the
        /// full-resolution passes.
        /// </summary>
        void Advect(int direction)
        {
            for (int y = 0; y < height; y++)
            {
                for (int step = 0; step < width; step++)
                {
                    int x = direction > 0 ? step : width - 1 - step;
                    int i = y * width + x;
                    if (Math.Sign(u[i]) != direction) continue;

                    double slope = Math.Clamp(v[i] / Math.Abs(u[i]), -2.0, 2.0);
                    double sx = x - direction;
                    double sy = y - slope * direction;

                    float carried = Sample(moisture, width, height, sx, sy);
                    float upwindKm = Sample(kilometres, width, height, sx, sy);

                    float limit = capacity[i];
                    double condensed = Math.Max(0, carried - limit) * CondensationRate;
                    double remaining = carried - condensed;

                    if (water[i] == 0)
                    {
                        // Warm tropical and subtropical waters evaporate more rapidly
                        float temp = annualC[i];
                        double warmWaterBonus = Math.Clamp((temp - 10.0) / 20.0, 0.0, 1.0) * 0.20;
                        double oceanRecharge = OceanEvaporation + warmWaterBonus;

                        moisture[i] = (float)(remaining + (limit - remaining) * oceanRecharge);

                        // Not what falls on the sea (next to nothing) but what would fall were this
                        // cell flat land. Nobody reads rain over open water; what does read it is the
                        // shoreline, through the blur and upsample in Assemble, and an islet too small
                        // to be land on this grid. Writing the sea's own figure here dried every coast.
                        double onshore = Math.Clamp(perCell
                            * Math.Max(0.15, 1.0 + convective * uplifts[i] * (0.3 + 0.7 * continentality[i])), 0, 1);
                        rain[i] = (float)(condensed + remaining * onshore);
                        continue;
                    }

                    double climb = Math.Max(0, kilometres[i] - upwindKm);
                    float cont = continentality[i];

                    // Maritime onshore air retains convective lift even under mild subtropical subsidence
                    double upliftFactor = Math.Max(0.15, 1.0 + convective * uplifts[i] * (0.3 + 0.7 * cont));
                    double fraction = Math.Clamp(perCell * upliftFactor + orographic * climb, 0, 1);

                    double fell = condensed + remaining * fraction;
                    double left = remaining - remaining * fraction;

                    moisture[i] = (float)Math.Min(limit, left + fell * LandRecycling);
                    rain[i] = (float)fell;
                }
            }
        }
    }

    private static double RainoutPerCell(MapConfig cfg, int width)
    {
        double perHundred = Math.Clamp(cfg.RainoutPer100Pixels, 0, 0.9);
        double cells = 100.0 / VanillaPixelsPerCell(width);
        return 1.0 - Math.Pow(1.0 - perHundred, 1.0 / Math.Max(1e-6, cells));
    }

    private static double Saturation(double celsius)
        => Math.Clamp(Math.Pow(2.0, (celsius - 15.0) / 14.0), 0.05, 6.0);

    /// <summary>
    /// How much a sea cell counts in the rainfall blur against a land cell's 1. Small enough that a
    /// coast takes its rain from the land behind it, not zero so that a cell with no land in reach
    /// still has a value.
    /// </summary>
    private const float SeaRainWeight = 0.02f;

    /// <summary>
    /// Blurs rainfall along the land rather than across the shoreline. A plain blur averages the sea
    /// into every coast, some 50 province pixels deep at vanilla size; with the sea near zero that
    /// cut coastal rain by a third and rimmed forests with steppe and desert.
    /// </summary>
    private static float[] BlurOverLand(float[] rain, byte[] land, int width, int height, int radius)
    {
        var weighted = new float[rain.Length];
        var weight = new float[rain.Length];
        for (int i = 0; i < rain.Length; i++)
        {
            weight[i] = land[i] != 0 ? 1f : SeaRainWeight;
            weighted[i] = rain[i] * weight[i];
        }

        weighted = Field.Blur(weighted, width, height, radius, 3);
        weight = Field.Blur(weight, width, height, radius, 3);
        for (int i = 0; i < weighted.Length; i++) weighted[i] /= weight[i];
        return weighted;
    }

    private static ClimateField Assemble(MapConfig cfg, float[] pixelKm, float[] coarseKm,
        byte[] landMask, byte[] coarseWater, float[] julyRain, float[] januaryRain, float[] annualC,
        float[] seasonalRange, int cw, int ch, int pw, int ph, bool imported,
        AzgaarClimate.Framing? framing, ClimateTexture? texture, ClimatePaintTargets? paint = null,
        AltitudeScale altitude = default, ClimateMonths? months = null)
    {
        // The blur is there to take the grain off our own advection sweeps, which resolve rainfall
        // cell by cell and come out noisy. An imported field has no such grain — it arrives off a
        // lattice several times coarser than this grid and is already smooth by the time it is
        // interpolated onto it — so the same blur only flattens the extremes it was never meant to
        // touch, dragging deserts wetter and rainforests drier than the export says. A light pass
        // still hides the interpolation seams. The circulation model's rain is the same: smoothed on
        // its own coarser grid, as the prototype it was tuned in did, before it arrives here.
        bool circulation = months is not null;
        int rainBlur = imported || circulation ? 1 : 4;
        int tempBlur = imported ? 1 : 3;

        var meanUp = Field.Upsample(Field.Blur(annualC, cw, ch, tempBlur, 3), cw, ch, pw, ph);
        var rangeUp = Field.Upsample(Field.Blur(seasonalRange, cw, ch, 3, 3), cw, ch, pw, ph);
        var julyUp = Field.Upsample(BlurOverLand(julyRain, coarseWater, cw, ch, rainBlur), cw, ch, pw, ph);
        var januaryUp = Field.Upsample(BlurOverLand(januaryRain, coarseWater, cw, ch, rainBlur), cw, ch, pw, ph);

        var coarseKmUp = Field.Upsample(coarseKm, cw, ch, pw, ph);
        var latitude = Latitudes(cfg, ph, framing);

        var mean = new float[pw * ph];
        var warm = new float[pw * ph];
        var cold = new float[pw * ph];
        var summer = new float[pw * ph];
        var winter = new float[pw * ph];
        var annual = new float[pw * ph];

        Parallel.For(0, ph, y =>
        {
            bool northern = latitude[y] >= 0;

            for (int x = 0; x < pw; x++)
            {
                int i = y * pw + x;

                double correction = LapseCPerKm * (pixelKm[i] - coarseKmUp[i]);

                float m = (float)(meanUp[i] - correction);
                float half = Math.Max(0f, rangeUp[i]) * 0.5f;

                // The user's paint, blended in by its weight. The brush states a sea-level
                // temperature and the pixel's own relief cools it at the same lapse rate the model
                // uses everywhere else — so paint decides the climate and elevation still decides
                // the local variation, and a rainforest brush over a range gives tropical lowland
                // with cooler highland rather than jungle on the summits.
                if (paint is not null)
                {
                    var p = paint.Sample(x, y, pw, ph);
                    if (p.Weight > 0f)
                    {
                        float target = (float)(p.SeaLevelC - LapseCPerKm * pixelKm[i]);
                        m += (target - m) * p.Weight;
                        half += (p.RangeC * 0.5f - half) * p.Weight;
                    }
                }

                mean[i] = m;
                warm[i] = m + half;
                cold[i] = m - half;

                summer[i] = Math.Max(0f, northern ? julyUp[i] : januaryUp[i]);
                winter[i] = Math.Max(0f, northern ? januaryUp[i] : julyUp[i]);
                annual[i] = summer[i] + winter[i];
            }
        });

        // The circulation's rain is in mm already, remapped onto the target spread there.
        var sample = new List<float>();
        if (!circulation)
            for (int i = 0; i < annual.Length; i += 7)
                if (landMask[i] != 0) sample.Add(annual[i]);

        if (sample.Count > 0)
        {
            sample.Sort();
            float median = sample[sample.Count / 2];

            if (median > 0)
            {
                float scale = (float)(cfg.MedianRainfallMm / median);
                for (int i = 0; i < annual.Length; i++)
                {
                    summer[i] *= scale;
                    winter[i] *= scale;
                    annual[i] *= scale;
                }
            }
        }

        // Rain is painted after the rescale, not before: the brush speaks in millimetres and the
        // field only acquires them at the line above. The blend is of the yearly total and of the
        // summer share separately, so a monsoon brush makes a place both wetter and more seasonal.
        // Blended locally, it leaves the map's median where the setting put it — the paint is a
        // statement about the painted ground, not about the world's rainfall.
        if (paint is not null)
        {
            Parallel.For(0, ph, y =>
            {
                for (int x = 0; x < pw; x++)
                {
                    var p = paint.Sample(x, y, pw, ph);
                    if (p.Weight <= 0f) continue;

                    int i = y * pw + x;
                    float total = annual[i];
                    float share = total > 0f ? summer[i] / total : 0.5f;

                    total += (p.AnnualMm - total) * p.Weight;
                    share += (p.SummerShare - share) * p.Weight;

                    summer[i] = total * share;
                    winter[i] = total * (1f - share);
                    annual[i] = total;
                }
            });
        }

        return new ClimateField
        {
            Painted = paint is null ? null : new ClimatePaintInfluence(paint.Width, paint.Height, paint.Weight),
            Texture = texture,
            Months = months,
            Width = pw,
            Height = ph,
            MeanC = mean,
            WarmC = warm,
            ColdC = cold,
            AnnualMm = annual,
            SummerMm = summer,
            WinterMm = winter,
            LatitudeDeg = latitude,
            ReliefKm = pixelKm,
            Altitude = altitude,
        };
    }

    private static void Report(ClimateField field, byte[] landMask, MapConfig cfg, long elapsedMs,
        AzgaarClimate.Framing? framing)
    {
        var temperatures = new List<float>();
        var rainfall = new List<float>();

        for (int i = 0; i < landMask.Length; i += 7)
        {
            if (landMask[i] == 0) continue;
            temperatures.Add(field.MeanC[i]);
            rainfall.Add(field.AnnualMm[i]);
        }

        if (temperatures.Count == 0) return;

        temperatures.Sort();
        rainfall.Sort();

        double north = field.LatitudeDeg[0];
        double south = field.LatitudeDeg[^1];

        double span = framing?.Span ?? cfg.MapLatitudeSpan;
        double equator = framing?.EquatorFraction ?? cfg.EquatorPosition;

        Console.WriteLine($"  climate: map spans {north:F0}° to {south:F0}° latitude " +
                          $"({span:F0}° tall, " +
                          (equator > 1 ? "equator below the map)" : equator < 0 ? "equator above the map)"
                              : $"equator at {equator * 100:F0}% down)") +
                          (framing is null ? "" : " — from the export, not the configuration"));
        Console.WriteLine($"    land temperature p10 {Percentile(temperatures, 0.1):F0}°C / " +
                          $"median {Percentile(temperatures, 0.5):F0}°C / " +
                          $"p90 {Percentile(temperatures, 0.9):F0}°C");
        Console.WriteLine($"    land rainfall p10 {Percentile(rainfall, 0.1):F0} / " +
                          $"median {Percentile(rainfall, 0.5):F0} / " +
                          $"p90 {Percentile(rainfall, 0.9):F0} mm ({elapsedMs} ms)");

        static float Percentile(List<float> sorted, double q)
            => sorted[Math.Clamp((int)(sorted.Count * q), 0, sorted.Count - 1)];
    }

    private static float[] Resample(float[] source, int sw, int sh, int dw, int dh, Func<float, float> map)
    {
        var result = new float[dw * dh];

        Parallel.For(0, dh, y =>
        {
            int y0 = (int)((long)y * sh / dh), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * sh / dh));

            for (int x = 0; x < dw; x++)
            {
                int x0 = (int)((long)x * sw / dw), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * sw / dw));

                double sum = 0;
                int n = 0;
                for (int j = y0; j < y1 && j < sh; j++)
                    for (int i = x0; i < x1 && i < sw; i++) { sum += map(source[j * sw + i]); n++; }

                result[y * dw + x] = n == 0 ? 0 : (float)(sum / n);
            }
        });

        return result;
    }

    private static float[] Resample(float[] source, int sw, int sh, int dw, int dh)
    {
        var result = new float[dw * dh];

        Parallel.For(0, dh, y =>
        {
            int y0 = (int)((long)y * sh / dh), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * sh / dh));

            for (int x = 0; x < dw; x++)
            {
                int x0 = (int)((long)x * sw / dw), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * sw / dw));

                double sum = 0;
                int n = 0;
                for (int j = y0; j < y1 && j < sh; j++)
                    for (int i = x0; i < x1 && i < sw; i++) { sum += source[j * sw + i]; n++; }

                result[y * dw + x] = n == 0 ? 0 : (float)(sum / n);
            }
        });

        return result;
    }

    private static byte[] ResampleMask(byte[] source, int sw, int sh, int dw, int dh)
    {
        var result = new byte[dw * dh];

        Parallel.For(0, dh, y =>
        {
            int y0 = (int)((long)y * sh / dh), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * sh / dh));

            for (int x = 0; x < dw; x++)
            {
                int x0 = (int)((long)x * sw / dw), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * sw / dw));

                int land = 0, total = 0;
                for (int j = y0; j < y1 && j < sh; j++)
                    for (int i = x0; i < x1 && i < sw; i++) { land += source[j * sw + i]; total++; }

                result[y * dw + x] = total > 0 && land * 2 >= total ? (byte)1 : (byte)0;
            }
        });

        return result;
    }

    private static float Sample(float[] field, int width, int height, double x, double y)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        double fx = x - x0, fy = y - y0;

        int xa = ((x0 % width) + width) % width, xb = (((x0 + 1) % width) + width) % width;
        int ya = Math.Clamp(y0, 0, height - 1), yb = Math.Clamp(y0 + 1, 0, height - 1);

        double top = field[ya * width + xa] * (1 - fx) + field[ya * width + xb] * fx;
        double bottom = field[yb * width + xa] * (1 - fx) + field[yb * width + xb] * fx;
        return (float)(top + (bottom - top) * fy);
    }
}