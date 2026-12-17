namespace Ck3MapGen.MapGen;

/// <summary>
/// The derived-circulation climate: winds come out of a pressure field, the pressure out of the
/// latitude belts and the land's own heating and cooling, the ocean currents out of the winds, and
/// the rain out of carrying water along those winds until it settles. Ported from the Python
/// prototype (ck3-climate-prototype, <c>proto_earth.py</c>, <c>proposed_model()</c> with the
/// settings of its <c>apply_fix()</c>), which on real Earth's relief matched the observed Koppen map
/// on 45% of land by class against 31% for <see cref="ClimateModel"/>'s latitude bands.
///
/// Everything here runs on its own grid of half-degree cells, the prototype's, so that every
/// constant below means what it was tuned to mean: a blur of 10 cells is five degrees of latitude
/// on any map. The grid is small (320 x 160 on a default map) and the results are smooth, so they
/// are upsampled onto <see cref="ClimateModel"/>'s grid, where the relief adds its own detail.
///
/// The settings the user sees keep their meaning: the dials measured in vanilla province pixels
/// (continentality, rain-out) are converted at the map's scale as the band model does, and the
/// median rainfall scales the target rainfall curve.
///
/// X wraps, as in the prototype and in the band model. Deterministic: every parallel loop writes
/// its own cells from inputs nobody writes in that pass.
/// </summary>
internal static class Circulation
{
    /// <summary>Degrees of latitude per grid row (and of longitude per column).</summary>
    public const double CellDegrees = 0.5;

    // --- Temperature -------------------------------------------------------------------------
    private const double EquatorialRangeC = 2.0;
    /// <summary>How much milder the year is by the sea, at high latitude. 8 in the band model,
    /// whose maritime reach was isotropic; measured along the wind, 13 matched Earth.</summary>
    private const double MaritimeWarmingC = 13.0;
    /// <summary>The seasonal swing fades in over the tropics, reaching its full sine by here.</summary>
    private const double TropicTaperDeg = 30.0;
    /// <summary>The sea's seasonal range as a share of the far interior's: oceans store the summer.</summary>
    private const double SeaRangeShare = 0.2;
    private const double InlandRangeShare = 1.2;

    // --- Pressure and wind --------------------------------------------------------------------
    private const double ItczShiftDeg = 6.0;
    private const double ThermalPressure = 0.32;
    private const double HeatLowCosPower = 2.0;
    private const double TropicalLow = 2.0;
    private const double TropicalLowWidthDeg = 12.0;
    private const double TropicalLowSwing = 1.5;
    private const double FrictionLand = 0.35;
    private const double FrictionSea = 0.2;
    private const double MaxWind = 1.5;

    // --- Ocean ---------------------------------------------------------------------------------
    private const double StommelFriction = 1.0;
    private const double StommelBeta = 0.22;
    private const int CurrentSteps = 250;
    private const double CurrentDt = 1.6;
    private const double CurrentKeep = 0.985;
    private const double UpwellingC = 9.0;
    private const double MaxSeaAnomalyC = 8.0;
    private const int MaritimeSteps = 300;
    private const double MaritimeDt = 1.5;

    // --- Rain ----------------------------------------------------------------------------------
    private const double SubsidenceDrying = 0.60;
    private const double CondensationRate = 0.35;
    private const double RisingBranchBias = 0.10;
    private const double OceanEvaporation = 0.30;
    private const double LandRecycling = 0.65;
    private const double EddyMixing = 0.22;
    private const int MoistureSteps = 1400;
    /// <summary>Sea anomaly, C, at which a place's sinking is gone altogether (warm) or doubled (cold),
    /// clamped to <see cref="SinkingMin"/>..<see cref="SinkingMax"/> of the belt's own.</summary>
    private const double SinkingSeaC = 0.3;
    private const double SinkingMin = 0.2;
    private const double SinkingMax = 1.5;

    /// <summary>
    /// What <see cref="Config.MapConfig.ConvectiveRainStrength"/> is multiplied by here. Its default
    /// of 5 was tuned for the band model; in this one it pinned the whole subtropical land belt at
    /// the rain multiplier's floor, so neither winds nor seas could make an east coast wet. 2 (the
    /// default times this) took real Earth's dry east coasts from 54% to 43% of that ground
    /// (observed 33%) and Mediterranean from 5.6% to 4.4% of land (observed 2.6), and raised the
    /// Koppen match. Measured with the prototype, 2026-12-16. The Quick dial keeps its proportions.
    /// </summary>
    public const double ConvectiveShare = 0.4;
    private const double SeaRainWeight = 0.02;

    /// <summary>
    /// Land rainfall quantiles, mm a year, ice sheets left out: the remap's target. The model says
    /// where is wetter; this says by how much. An approximation of Earth's, from the prototype.
    /// </summary>
    private static readonly double[] RainQuantile = { 0.0, 0.02, 0.10, 0.25, 0.50, 0.75, 0.90, 0.98, 1.0 };
    private static readonly double[] RainQuantileMm = { 5, 40, 150, 330, 600, 1000, 1700, 2900, 6000 };
    /// <summary>The median of <see cref="RainQuantileMm"/>; the median-rainfall setting scales against it.</summary>
    private const double RainQuantileMedianMm = 600;

    public readonly record struct Settings(
        double EquatorC, double PoleC, double SeasonalRangeC,
        double ReachCells, double RainoutPerCell, double Orographic, double Convective,
        double MedianRainfallMm);

    public sealed class Result
    {
        public required int Width { get; init; }
        public required int Height { get; init; }
        /// <summary>0 at sea, towards 1 far inland measured along the winds.</summary>
        public required float[] Continentality { get; init; }
        /// <summary>The sea's warmth or chill carried inland, in C (0 far from any coast).</summary>
        public required float[] AnomalyC { get; init; }
        public required float[] MeanC { get; init; }
        public required float[] RangeC { get; init; }
        /// <summary>Rain from April to September, mm: the northern summer half, the southern winter.</summary>
        public required float[] AprSepMm { get; init; }
        /// <summary>Rain from October to March, mm.</summary>
        public required float[] OctMarMm { get; init; }
        /// <summary>The driest month, as a share of the year's rain.</summary>
        public required float[] DriestShare { get; init; }
        /// <summary>The driest month of the warm half, as a share of the year's rain.</summary>
        public required float[] DriestSummerShare { get; init; }
        /// <summary>The wettest month of the cold half, as a share of the year's rain.</summary>
        public required float[] WettestWinterShare { get; init; }
        /// <summary>Sea-surface temperature anomaly, C, for the debug pictures.</summary>
        public required float[] SeaSurfaceC { get; init; }
        public required long Milliseconds { get; init; }
    }

    /// <summary>Grid size for a map: half-degree cells, square, from the latitude span.</summary>
    public static (int Width, int Height) GridFor(double latitudeSpan, int mapWidth, int mapHeight)
    {
        int rows = Math.Clamp((int)Math.Round(Math.Clamp(latitudeSpan, 1, 180) / CellDegrees), 16, 512);
        int cols = Math.Clamp((int)Math.Round(rows * (double)mapWidth / Math.Max(1, mapHeight)), 16, 2048);
        return (cols, rows);
    }

    /// <param name="latitude">Latitude of each row's centre, degrees, north positive, row 0 at the top.</param>
    /// <param name="land">1 for land, per cell.</param>
    /// <param name="km">Elevation above the sea, km, per cell.</param>
    public static Result Run(int w, int h, float[] latitude, byte[] land, float[] km, Settings s)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var g = new Grid(w, h, latitude, land, km, s);

        var july = g.PressureWinds(ItczShiftDeg);
        var january = g.PressureWinds(-ItczShiftDeg);

        int n = w * h;
        var ueMean = new double[n];
        var vnMean = new double[n];
        for (int i = 0; i < n; i++)
        {
            ueMean[i] = (july.Ue[i] + january.Ue[i]) / 2;
            vnMean[i] = (july.Vn[i] + january.Vn[i]) / 2;
        }

        var (uc, vc) = g.Stommel(ueMean, vnMean);
        var sst = g.SeaSurfaceAnomaly(uc, vc, ueMean, vnMean);

        var (contJul, anomJul) = g.UpwindMaritime(july.Ue, july.Vn, sst);
        var (contJan, anomJan) = g.UpwindMaritime(january.Ue, january.Vn, sst);
        var cont = new double[n];
        var anomaly = new double[n];
        for (int i = 0; i < n; i++)
        {
            cont[i] = (contJul[i] + contJan[i]) / 2;
            anomaly[i] = (anomJul[i] + anomJan[i]) / 2;
        }

        // The sea is at sea level here, whatever the blurred relief says near a coast: its
        // temperature sets how much water it gives the air.
        var seaLevelKm = new float[n];
        for (int i = 0; i < n; i++) seaLevelKm[i] = land[i] != 0 ? Math.Max(0, km[i]) : 0;
        var (mean, range) = Temperature(s, latitude, w, h, seaLevelKm, cont, anomaly);

        var seaAnomaly = new double[n];
        for (int i = 0; i < n; i++) seaAnomaly[i] = land[i] != 0 ? anomaly[i] : sst[i];

        var equinox = g.PressureWinds(0.0);
        var rainJul = g.Moisture(july, ItczShiftDeg, mean, range, cont, seaAnomaly);
        var rainJan = g.Moisture(january, -ItczShiftDeg, mean, range, cont, seaAnomaly);
        var rainEq = g.Moisture(equinox, 0.0, mean, range, cont, seaAnomaly);

        var result = g.Months(rainJan, rainEq, rainJul, cont, anomaly, mean, range, sst);
        return new Result
        {
            Width = result.Width, Height = result.Height,
            Continentality = result.Continentality, AnomalyC = result.AnomalyC,
            MeanC = result.MeanC, RangeC = result.RangeC,
            AprSepMm = result.AprSepMm, OctMarMm = result.OctMarMm,
            DriestShare = result.DriestShare, DriestSummerShare = result.DriestSummerShare,
            WettestWinterShare = result.WettestWinterShare, SeaSurfaceC = result.SeaSurfaceC,
            Milliseconds = sw.ElapsedMilliseconds,
        };
    }

    /// <summary>
    /// Annual mean and seasonal range from continentality and the sea's carried anomaly. Shared by
    /// the half-degree grid and <see cref="ClimateModel"/>'s finer one, which feeds its own relief.
    /// </summary>
    public static (double[] Mean, double[] Range) Temperature(Settings s, float[] latitude, int w, int h,
        float[] km, double[] cont, double[] anomaly)
    {
        var mean = new double[w * h];
        var range = new double[w * h];
        Parallel.For(0, h, y =>
        {
            double phi = Math.Min(90, Math.Abs(latitude[y]));
            double rad = phi * Math.PI / 180.0;
            double fall = Math.Pow(Math.Sin(rad), 3.5);
            double sealevel = s.EquatorC - (s.EquatorC - s.PoleC) * fall;
            double swing = s.SeasonalRangeC * Math.Sin(rad) * Smooth01(phi / TropicTaperDeg);
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                mean[i] = sealevel + anomaly[i] + MaritimeWarmingC * (1 - cont[i]) * fall
                          - ClimateModel.LapseCPerKm * km[i];
                range[i] = (EquatorialRangeC + swing)
                           * (SeaRangeShare + (InlandRangeShare - SeaRangeShare) * cont[i]);
            }
        });
        return (mean, range);
    }

    private static double Smooth01(double f)
    {
        f = Math.Clamp(f, 0, 1);
        return f * f * (3 - 2 * f);
    }

    private static double Saturation(double celsius)
        => Math.Clamp(Math.Pow(2.0, (celsius - 15.0) / 14.0), 0.05, 6.0);

    private sealed record Winds(double[] Ue, double[] Vn, double[] Pressure);

    private sealed class Grid
    {
        private readonly int w, h, n;
        private readonly float[] lat;
        private readonly bool[] land;
        private readonly double[] km;
        private readonly Settings s;
        private readonly double[] landBlur15, landBlur8, contIso;

        public Grid(int w, int h, float[] latitude, byte[] landMask, float[] kilometres, Settings settings)
        {
            this.w = w; this.h = h; n = w * h;
            lat = latitude; s = settings;
            land = new bool[n];
            km = new double[n];
            var landF = new double[n];
            for (int i = 0; i < n; i++)
            {
                land[i] = landMask[i] != 0;
                km[i] = land[i] ? Math.Max(0, kilometres[i]) : 0.0;
                landF[i] = land[i] ? 1 : 0;
            }
            landBlur15 = Gauss(landF, 15);
            landBlur8 = Gauss(landF, 8);
            contIso = IsotropicContinentality();
        }

        private double Lat(int i) => lat[i / w];

        private double SeasonSign(int y, double shift) => Math.Clamp(lat[y] / ClimateField.SeasonalLatitudeDeg, -1, 1) * Math.Sign(shift);

        /// <summary>The ITCZ swings about three times further over big landmasses than over open sea.</summary>
        private double ItczLocal(int i, double shift)
        {
            double taper = Math.Clamp(1 - (Math.Abs(Lat(i)) - 15) / 20, 0, 1);
            return shift * (1 + 0.6 * landBlur15[i] * taper);
        }

        private double[] IsotropicContinentality()
        {
            var distance = new int[n];
            Array.Fill(distance, int.MaxValue);
            var queue = new int[n];
            int head = 0, tail = 0;
            for (int i = 0; i < n; i++)
                if (!land[i]) { distance[i] = 0; queue[tail++] = i; }

            var result = new double[n];
            if (tail == 0) { Array.Fill(result, 1.0); return result; }

            while (head < tail)
            {
                int cell = queue[head++];
                int x = cell % w, y = cell / w;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= h) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int next = ny * w + ((x + dx) % w + w) % w;
                        if (distance[next] <= distance[cell] + 1) continue;
                        distance[next] = distance[cell] + 1;
                        queue[tail++] = next;
                    }
                }
            }

            for (int i = 0; i < n; i++) result[i] = 1 - Math.Exp(-distance[i] / s.ReachCells);
            return result;
        }

        // ---- 1. Pressure and winds --------------------------------------------------------------

        public Winds PressureWinds(double shift)
        {
            // Land's seasonal departure from the sea at its latitude, against the latitude's average
            // (land and sea both), so winter seas run warm and draw lows of their own.
            var dT = new double[n];
            for (int y = 0; y < h; y++)
            {
                double phi = Math.Min(90, Math.Abs(lat[y]));
                double rad = phi * Math.PI / 180;
                double baseRange = EquatorialRangeC + s.SeasonalRangeC * Math.Sin(rad) * Smooth01(phi / TropicTaperDeg);
                double sign = SeasonSign(y, shift);
                double rowSum = 0;
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    double v = land[i] ? baseRange * (InlandRangeShare - SeaRangeShare) * contIso[i] * 0.5 * sign : 0;
                    dT[i] = v;
                    rowSum += v;
                }
                double rowMean = rowSum / w;
                double cos = Math.Cos(lat[y] * Math.PI / 180);
                double heatLow = Math.Pow(cos, HeatLowCosPower);
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    double v = dT[i] - rowMean;
                    // Summer heat lows are a low-latitude thing; winter highs keep their strength.
                    dT[i] = v > 0 ? v * heatLow : v;
                }
            }

            var thermal = Gauss(dT, 10);
            var p = new double[n];
            for (int i = 0; i < n; i++)
            {
                double l = Lat(i);
                double phi = Math.Clamp(l - ItczLocal(i, shift), -90, 90) * Math.PI / 180;
                thermal[i] *= -ThermalPressure;                     // warm land low, cold land high
                double tropical = TropicalLow * landBlur8[i]
                                  * Math.Exp(-Math.Pow((l - TropicalLowSwing * shift) / TropicalLowWidthDeg, 2));
                p[i] = -Math.Cos(6 * phi) + thermal[i] - tropical;
            }
            p = Gauss(p, 2);

            var negP = new double[n];
            for (int i = 0; i < n; i++) negP[i] = -p[i];
            var (gx, gy) = Gradient(negP);

            // f k x u = -grad p - r u: Coriolis and friction together, smooth across the equator.
            var ue = new double[n];
            var vn = new double[n];
            var speed = new double[n];
            for (int i = 0; i < n; i++)
            {
                double f = Math.Sin(Lat(i) * Math.PI / 180);
                double r = land[i] ? FrictionLand : FrictionSea;
                double den = r * r + f * f;
                ue[i] = (r * gx[i] + f * gy[i]) / den;
                vn[i] = (r * gy[i] - f * gx[i]) / den;
                speed[i] = Math.Sqrt(ue[i] * ue[i] + vn[i] * vn[i]);
            }
            double scale = Percentile(speed, 90);
            if (scale <= 0) scale = 1;
            for (int i = 0; i < n; i++)
            {
                ue[i] /= scale; vn[i] /= scale;
                double sp = Math.Sqrt(ue[i] * ue[i] + vn[i] * vn[i]);
                double cap = Math.Min(1, MaxWind / Math.Max(sp, 1e-9));
                ue[i] *= cap; vn[i] *= cap;
            }

            // The heat lows' rising branch is shallow and dry: leave it out of the pressure that
            // later decides where air rises. Only the lows. The prototype took the whole thermal
            // term out, which also threw away the winter cold highs, so a continental interior
            // rose and rained all winter (Kazakhstan, Iran) and read as Mediterranean. 2026-12-16.
            var heatLows = new double[n];
            for (int i = 0; i < n; i++) heatLows[i] = Math.Min(0, thermal[i]);
            var thermalBlur = Gauss(heatLows, 2);
            var pressure = new double[n];
            for (int i = 0; i < n; i++) pressure[i] = p[i] - thermalBlur[i];
            return new Winds(ue, vn, pressure);
        }

        // ---- 2. Ocean gyres ---------------------------------------------------------------------

        /// <summary>r lap(psi) + beta dpsi/dx = curl(tau), psi = 0 on land and on the top and bottom rows.</summary>
        public (double[] U, double[] V) Stommel(double[] ue, double[] vn)
        {
            var tx = new double[n];
            var ty = new double[n];
            for (int i = 0; i < n; i++)
            {
                tx[i] = land[i] ? 0 : ue[i];
                ty[i] = land[i] ? 0 : vn[i];
            }
            var curl = new double[n];
            var (tyx, _) = Gradient(ty);
            var (_, txy) = Gradient(tx);
            for (int i = 0; i < n; i++) curl[i] = tyx[i] - txy[i];
            curl = Gauss(curl, 1.5);

            var index = new int[n];
            Array.Fill(index, -1);
            var cells = new List<int>();
            for (int y = 1; y < h - 1; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (land[i]) continue;
                    index[i] = cells.Count;
                    cells.Add(i);
                }

            var psi = new double[n];
            int m = cells.Count;
            if (m > 0)
            {
                // Neighbours of each unknown, -1 where the neighbour is held at zero.
                var east = new int[m]; var west = new int[m]; var north = new int[m]; var south = new int[m];
                var b = new double[m];
                for (int k = 0; k < m; k++)
                {
                    int i = cells[k], x = i % w, y = i / w;
                    east[k] = index[y * w + (x + 1) % w];
                    west[k] = index[y * w + (x - 1 + w) % w];
                    south[k] = index[(y + 1) * w + x];
                    north[k] = index[(y - 1) * w + x];
                    b[k] = curl[i];
                }

                double r = StommelFriction, beta = StommelBeta;
                double ce = r + beta / 2, cw = r - beta / 2, diag = -4 * r;
                void Apply(double[] v, double[] result)
                {
                    for (int k = 0; k < m; k++)
                    {
                        double sum = diag * v[k];
                        if (east[k] >= 0) sum += ce * v[east[k]];
                        if (west[k] >= 0) sum += cw * v[west[k]];
                        if (south[k] >= 0) sum += r * v[south[k]];
                        if (north[k] >= 0) sum += r * v[north[k]];
                        result[k] = sum;
                    }
                }

                var solution = BiCgStab(Apply, b, m);
                for (int k = 0; k < m; k++) psi[cells[k]] = solution[k];
            }

            var (px, py) = Gradient(psi);
            var uc = new double[n];
            var vc = new double[n];
            var waterSpeed = new List<double>();
            for (int i = 0; i < n; i++)
            {
                uc[i] = -py[i];
                vc[i] = px[i];
                if (!land[i]) waterSpeed.Add(Math.Sqrt(uc[i] * uc[i] + vc[i] * vc[i]));
            }
            double scale = waterSpeed.Count == 0 ? 0 : Percentile(waterSpeed.ToArray(), 99);
            if (scale > 0)
                for (int i = 0; i < n; i++) { uc[i] /= scale; vc[i] /= scale; }
            return (uc, vc);
        }

        /// <summary>Unpreconditioned BiCGSTAB. Sequential sums, so the answer is the same every run.</summary>
        private static double[] BiCgStab(Action<double[], double[]> apply, double[] b, int m)
        {
            var x = new double[m];
            var r = (double[])b.Clone();
            var rHat = (double[])b.Clone();
            var p = new double[m];
            var v = new double[m];
            var sv = new double[m];
            var t = new double[m];
            double rho = 1, alpha = 1, omega = 1;
            double bNorm = Math.Sqrt(Dot(b, b));
            if (bNorm == 0) return x;
            double tolerance = 1e-10 * bNorm;

            for (int iter = 0; iter < 20000; iter++)
            {
                double rhoNext = Dot(rHat, r);
                if (rhoNext == 0) break;
                double betaK = rhoNext / rho * (alpha / omega);
                rho = rhoNext;
                for (int k = 0; k < m; k++) p[k] = r[k] + betaK * (p[k] - omega * v[k]);
                apply(p, v);
                double denom = Dot(rHat, v);
                if (denom == 0) break;
                alpha = rho / denom;
                for (int k = 0; k < m; k++) sv[k] = r[k] - alpha * v[k];
                if (Math.Sqrt(Dot(sv, sv)) < tolerance)
                {
                    for (int k = 0; k < m; k++) x[k] += alpha * p[k];
                    return x;
                }
                apply(sv, t);
                double tt = Dot(t, t);
                omega = tt == 0 ? 0 : Dot(t, sv) / tt;
                for (int k = 0; k < m; k++)
                {
                    x[k] += alpha * p[k] + omega * sv[k];
                    r[k] = sv[k] - omega * t[k];
                }
                if (Math.Sqrt(Dot(r, r)) < tolerance || omega == 0) break;
            }
            return x;

            static double Dot(double[] a, double[] c)
            {
                double sum = 0;
                for (int k = 0; k < a.Length; k++) sum += a[k] * c[k];
                return sum;
            }
        }

        /// <summary>Carry the zonal sea temperature along the currents; chill where the wind drives
        /// the surface water offshore and cold water wells up (Ekman).</summary>
        public double[] SeaSurfaceAnomaly(double[] uc, double[] vc, double[] ue, double[] vn)
        {
            var sealevel = new double[h];
            for (int y = 0; y < h; y++)
            {
                double rad = Math.Min(90, Math.Abs(lat[y])) * Math.PI / 180;
                sealevel[y] = s.EquatorC - (s.EquatorC - s.PoleC) * Math.Pow(Math.Sin(rad), 3.5);
            }

            var a = new double[n];
            var total = new double[n];
            for (int step = 0; step < CurrentSteps; step++)
            {
                for (int i = 0; i < n; i++) total[i] = a[i] + sealevel[i / w];
                var carried = Advect(total, uc, vc, CurrentDt);
                for (int i = 0; i < n; i++)
                    a[i] = land[i] ? 0 : (carried[i] - sealevel[i / w]) * CurrentKeep;
            }

            var dist = DistanceToLand();
            var (dgx, dgy) = Gradient(Gauss(dist, 1));
            var offshore = new double[n];
            for (int i = 0; i < n; i++)
            {
                double l = Lat(i);
                double hemi = l >= 0 ? 1 : -1;
                if (l == 0) hemi = 1;
                double ex = vn[i] * hemi, ey = -ue[i] * hemi;     // 90 degrees right in the north, left in the south
                offshore[i] = Math.Max(0, ex * dgx[i] + ey * dgy[i]) * Math.Exp(-dist[i] / 4)
                              * Math.Clamp(Math.Abs(l) / 10, 0, 1);
            }
            var upwell = Gauss(offshore, 1.5);
            for (int i = 0; i < n; i++) a[i] -= UpwellingC * upwell[i];
            var smooth = Gauss(a, 1.2);
            for (int i = 0; i < n; i++)
                a[i] = Math.Clamp(land[i] ? 0 : smooth[i], -MaxSeaAnomalyC, MaxSeaAnomalyC);
            return a;
        }

        /// <summary>Continentality measured along the wind: how far air has come from the sea, and the
        /// sea's anomaly it brought with it.</summary>
        public (double[] Cont, double[] Anomaly) UpwindMaritime(double[] ue, double[] vn, double[] sst)
        {
            // Distance along the wind, not time: slow air still came from the coast.
            var u = new double[n];
            var v = new double[n];
            for (int i = 0; i < n; i++)
            {
                double sp = Math.Sqrt(ue[i] * ue[i] + vn[i] * vn[i]);
                double unit = Math.Clamp(sp / 0.05, 0, 1) / Math.Max(sp, 1e-9);
                u[i] = ue[i] * unit;
                v[i] = vn[i] * unit;
            }

            double decay = Math.Exp(-MaritimeDt / s.ReachCells);
            var m = new double[n];
            var a = new double[n];
            for (int i = 0; i < n; i++)
            {
                m[i] = land[i] ? 0 : 1;
                a[i] = land[i] ? 0 : sst[i];
            }
            for (int step = 0; step < MaritimeSteps; step++)
            {
                var mAdv = Advect(m, u, v, MaritimeDt);
                var aAdv = Advect(a, u, v, MaritimeDt);
                for (int i = 0; i < n; i++)
                {
                    m[i] = land[i] ? mAdv[i] * decay : 1;
                    a[i] = land[i] ? aAdv[i] * decay : sst[i];
                }
            }

            var cont = new double[n];
            for (int i = 0; i < n; i++) cont[i] = 0.75 * (1 - m[i]) + 0.25 * contIso[i];
            return (cont, a);
        }

        // ---- 3. Rain ----------------------------------------------------------------------------

        /// <summary>Moisture carried to steady state on one season's winds, in flux form so that it
        /// is conserved and piles up where winds converge. Returns the rain rate per cell.</summary>
        /// <param name="seaAnomaly">The sea's temperature anomaly: its own at sea, carried inland on land.</param>
        public double[] Moisture(Winds winds, double shift, double[] mean, double[] range, double[] cont,
            double[] seaAnomaly)
        {
            var ue = winds.Ue;
            var vn = winds.Vn;
            var p = winds.Pressure;

            // Where air rises: the regional pressure anomaly, half and half with the zonal belts.
            var regional = Gauss(p, 40);
            var pa = new double[n];
            var absPa = new double[n];
            for (int i = 0; i < n; i++) { pa[i] = p[i] - regional[i]; absPa[i] = Math.Abs(pa[i]); }
            double pScale = Percentile(absPa, 95) + 1e-9;

            var cap = new double[n];
            var rising = new double[n];
            for (int i = 0; i < n; i++)
            {
                int y = i / w;
                double anomalyRise = -Math.Clamp(pa[i] / pScale, -1, 1);
                double phi = Math.Clamp(lat[y] - ItczLocal(i, shift), -90, 90) * Math.PI / 180;
                double belt = Math.Clamp(Math.Cos(phi * 6) - RisingBranchBias, -1, 1);
                rising[i] = 0.5 * anomalyRise + 0.5 * belt;

                // A subtropical high is not a uniform belt: it sinks hardest over cold eastern
                // oceans and the west coasts beside them, and barely over warm western oceans,
                // whose east coasts get the summer rain (Florida, Shanghai). The sea's anomaly,
                // carried inland on the wind, says which side of a basin a place is on.
                if (rising[i] < 0)
                {
                    double sea = seaAnomaly[i];
                    double weight = Math.Clamp(1 - sea / SinkingSeaC, SinkingMin, SinkingMax);
                    rising[i] = Math.Clamp(rising[i] * weight, -1, 0);
                }

                double t = mean[i] + range[i] * 0.5 * SeasonSign(y, shift);
                cap[i] = Saturation(t) * (1 + SubsidenceDrying * (0.2 + 0.8 * cont[i]) * Math.Max(0, -rising[i]));
            }

            var (kgx, kgy) = Gradient(km);
            var (uex, _) = Gradient(ue);
            var (_, vny) = Gradient(vn);
            var div = new double[n];
            var absDiv = new double[n];
            for (int i = 0; i < n; i++) { div[i] = uex[i] + vny[i]; absDiv[i] = Math.Abs(div[i]); }
            double divScale = Percentile(absDiv, 95) + 1e-9;

            var rateLand = new double[n];
            var rateSea = new double[n];
            double maxU = 0, maxV = 0;
            for (int i = 0; i < n; i++)
            {
                double spd = Math.Max(Math.Sqrt(ue[i] * ue[i] + vn[i] * vn[i]), 0.8);    // convection needs no wind
                double climb = Math.Max(0, ue[i] * kgx[i] + vn[i] * kgy[i]);
                double conv = Math.Clamp(-div[i] / divScale, -1, 1);
                double up = Math.Clamp(0.6 * rising[i] + 0.6 * conv, -1, 1);
                double uf = Math.Max(0.15, 1 + s.Convective * up * (0.3 + 0.7 * cont[i]));
                rateLand[i] = s.RainoutPerCell * uf * spd + s.Orographic * climb;
                rateSea[i] = OceanEvaporation + Math.Clamp((mean[i] - 10) / 20, 0, 1) * 0.20;
                maxU = Math.Max(maxU, Math.Abs(ue[i]));
                maxV = Math.Max(maxV, Math.Abs(vn[i]));
            }
            double dt = 0.9 / Math.Max(1.0, maxU + maxV);

            return FluxMoisture(ue, vn, cap, rateLand, rateSea, dt);
        }

        private double[] FluxMoisture(double[] ue, double[] vn, double[] cap, double[] rateLand, double[] rateSea, double dt)
        {
            var q = (double[])cap.Clone();
            var nq = new double[n];
            var fell = new double[n];
            for (int step = 0; step < MoistureSteps; step++)
            {
                var cur = q;
                var next = nq;
                Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        int xe = y * w + (x + 1) % w, xw = y * w + (x - 1 + w) % w;
                        double ufE = 0.5 * (ue[i] + ue[xe]);
                        double ufW = 0.5 * (ue[xw] + ue[i]);
                        double fe = ufE * (ufE > 0 ? cur[i] : cur[xe]);
                        double fw = ufW * (ufW > 0 ? cur[xw] : cur[i]);
                        double gn = 0, gs = 0;
                        if (y > 0)
                        {
                            int up = i - w;
                            double vf = 0.5 * (vn[i] + vn[up]);
                            gn = vf * (vf > 0 ? cur[i] : cur[up]);
                        }
                        if (y < h - 1)
                        {
                            int down = i + w;
                            double vf = 0.5 * (vn[down] + vn[i]);
                            gs = vf * (vf > 0 ? cur[down] : cur[i]);
                        }
                        double qn = y > 0 ? cur[i - w] : cur[i];
                        double qs = y < h - 1 ? cur[i + w] : cur[i];
                        double lap = cur[xe] + cur[xw] + qn + qs - 4 * cur[i];
                        double qq = cur[i] - dt * (fe - fw + gn - gs) + dt * EddyMixing * lap;
                        if (qq < 0) qq = 0;
                        double condensed = Math.Max(0, qq - cap[i]) * CondensationRate;
                        double f;
                        if (!land[i])
                        {
                            qq -= condensed;
                            qq += (cap[i] - qq) * rateSea[i] * dt;
                            // What flat land here would get: read only by the coast through the blur.
                            f = condensed + qq * rateLand[i] * dt;
                        }
                        else
                        {
                            double rh = (qq - condensed) / cap[i];
                            double gate = Math.Min(1.0, Math.Max(0.15, (rh - 0.35) / 0.45));   // dry air does not convect
                            f = condensed + (qq - condensed) * Math.Min(1.0, rateLand[i] * gate * dt);
                            qq = qq - f + f * LandRecycling;
                        }
                        next[i] = qq;
                        fell[i] = f / dt;
                    }
                });
                (q, nq) = (nq, q);
            }
            return fell;
        }

        /// <summary>Twelve months from three seasonal runs, the rainfall remap, and the figures Koppen reads.</summary>
        public Result Months(double[] jan, double[] eq, double[] jul, double[] cont, double[] anomaly,
            double[] mean, double[] range, double[] sst)
        {
            var J = BlurOverLand(jan);
            var A = BlurOverLand(eq);
            var Ju = BlurOverLand(jul);

            // Mean + annual + semi-annual harmonic through January, April, July and October. No
            // seasonal lag in the model, so April and October are the same equinox run.
            var months = new double[12][];
            var cosM = new double[12];
            var cos2M = new double[12];
            for (int mo = 0; mo < 12; mo++)
            {
                months[mo] = new double[n];
                cosM[mo] = Math.Cos(mo * 2 * Math.PI / 12);
                cos2M[mo] = Math.Cos(2 * mo * 2 * Math.PI / 12);
            }
            var raw = new double[n];
            for (int i = 0; i < n; i++)
            {
                double c0 = (J[i] + 2 * A[i] + Ju[i]) / 4, c2 = (J[i] + Ju[i] - 2 * A[i]) / 4, c1 = (J[i] - Ju[i]) / 2;
                double sum = 0;
                for (int mo = 0; mo < 12; mo++)
                {
                    double v = Math.Max(c0 + c1 * cosM[mo] + c2 * cos2M[mo], 0.02 * c0);
                    months[mo][i] = v;
                    sum += v;
                }
                raw[i] = sum;
            }

            var scale = Remap(raw);

            var aprSep = new float[n];
            var octMar = new float[n];
            var driest = new float[n];
            var driestSummer = new float[n];
            var wettestWinter = new float[n];
            for (int i = 0; i < n; i++)
            {
                bool north = Lat(i) >= 0;
                double ann = raw[i] * scale[i];
                double warmHalf = 0, minAll = double.MaxValue, minSummer = double.MaxValue, maxWinter = 0;
                for (int mo = 0; mo < 12; mo++)
                {
                    double v = months[mo][i] * scale[i];
                    bool aprToSep = mo >= 3 && mo <= 8;
                    if (aprToSep) warmHalf += v;
                    minAll = Math.Min(minAll, v);
                    if (aprToSep == north) minSummer = Math.Min(minSummer, v);
                    else maxWinter = Math.Max(maxWinter, v);
                }
                aprSep[i] = (float)warmHalf;
                octMar[i] = (float)(ann - warmHalf);
                double inv = ann > 0 ? 1 / ann : 0;
                driest[i] = (float)(minAll * inv);
                driestSummer[i] = (float)(minSummer * inv);
                wettestWinter[i] = (float)(maxWinter * inv);
            }

            return new Result
            {
                Width = w, Height = h,
                Continentality = ToFloat(cont), AnomalyC = ToFloat(anomaly),
                MeanC = ToFloat(mean), RangeC = ToFloat(range),
                AprSepMm = aprSep, OctMarMm = octMar,
                DriestShare = driest, DriestSummerShare = driestSummer, WettestWinterShare = wettestWinter,
                SeaSurfaceC = ToFloat(sst),
                Milliseconds = 0,
            };
        }

        /// <summary>
        /// Rank-preserving: the model says where is wetter, the target curve how much wetter. Returns
        /// the factor per cell. Sea cells keep a proportional value so the coast blur still has
        /// something to read.
        /// </summary>
        private double[] Remap(double[] raw)
        {
            var scale = new double[n];
            var landCells = new List<int>();
            for (int i = 0; i < n; i++) if (land[i]) landCells.Add(i);
            if (landCells.Count == 0)
            {
                double median = Percentile(raw, 50);
                for (int i = 0; i < n; i++) scale[i] = median > 0 ? s.MedianRainfallMm / median : 1;
                return scale;
            }

            var order = landCells.ToArray();
            Array.Sort(order, (a, b) => raw[a] != raw[b] ? raw[a].CompareTo(raw[b]) : a.CompareTo(b));
            double factor = s.MedianRainfallMm / RainQuantileMedianMm;
            var logTarget = new double[RainQuantileMm.Length];
            for (int k = 0; k < logTarget.Length; k++) logTarget[k] = Math.Log(RainQuantileMm[k] * factor);

            var ratios = new double[order.Length];
            for (int r = 0; r < order.Length; r++)
            {
                int i = order[r];
                double rank = (r + 0.5) / order.Length;
                double mm = Math.Exp(Interp(rank, RainQuantile, logTarget));
                double basis = Math.Max(raw[i], 1e-12);
                scale[i] = mm / basis;
                ratios[r] = mm / basis;
            }
            double seaScale = Percentile(ratios, 50);
            for (int i = 0; i < n; i++) if (!land[i]) scale[i] = seaScale;
            return scale;
        }

        private double[] BlurOverLand(double[] rain)
        {
            var weighted = new double[n];
            var weight = new double[n];
            for (int i = 0; i < n; i++)
            {
                weight[i] = land[i] ? 1 : SeaRainWeight;
                weighted[i] = rain[i] * weight[i];
            }
            weighted = Gauss(weighted, 2);
            weight = Gauss(weight, 2);
            for (int i = 0; i < n; i++) weighted[i] /= weight[i];
            return weighted;
        }

        // ---- Grid helpers -----------------------------------------------------------------------

        /// <summary>d/deast, d/dnorth in cell units; x wraps, the top and bottom rows are one-sided.</summary>
        private (double[] Gx, double[] Gy) Gradient(double[] f)
        {
            var gx = new double[n];
            var gy = new double[n];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    gx[i] = (f[y * w + (x + 1) % w] - f[y * w + (x - 1 + w) % w]) / 2;
                    if (h < 2) gy[i] = 0;
                    else if (y == 0) gy[i] = f[i] - f[i + w];
                    else if (y == h - 1) gy[i] = f[i - w] - f[i];
                    else gy[i] = (f[i - w] - f[i + w]) / 2;
                }
            }
            return (gx, gy);
        }

        /// <summary>Gaussian blur, wrapping in x and holding the edge rows in y (scipy's
        /// gaussian_filter with mode ("nearest", "wrap"), truncated at four sigma).</summary>
        private double[] Gauss(double[] f, double sigma)
        {
            int radius = (int)(4 * sigma + 0.5);
            var kernel = new double[2 * radius + 1];
            double total = 0;
            for (int k = -radius; k <= radius; k++)
            {
                kernel[k + radius] = Math.Exp(-0.5 * (k / sigma) * (k / sigma));
                total += kernel[k + radius];
            }
            for (int k = 0; k < kernel.Length; k++) kernel[k] /= total;

            var rows = new double[n];
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    double sum = 0;
                    for (int k = -radius; k <= radius; k++)
                        sum += kernel[k + radius] * f[y * w + ((x + k) % w + w) % w];
                    rows[y * w + x] = sum;
                }
            });
            var result = new double[n];
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    double sum = 0;
                    for (int k = -radius; k <= radius; k++)
                        sum += kernel[k + radius] * rows[Math.Clamp(y + k, 0, h - 1) * w + x];
                    result[y * w + x] = sum;
                }
            });
            return result;
        }

        /// <summary>Semi-Lagrangian step: each cell takes the value from where the flow came from,
        /// bilinear, wrapping in x and clamped in y.</summary>
        private double[] Advect(double[] f, double[] ue, double[] vn, double dt)
        {
            var result = new double[n];
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    double sc = x - ue[i] * dt;
                    double sr = Math.Clamp(y + vn[i] * dt, 0, h - 1);     // north-positive, rows run south
                    int x0 = (int)Math.Floor(sc), y0 = (int)Math.Floor(sr);
                    double fx = sc - x0, fy = sr - y0;
                    int xa = ((x0 % w) + w) % w, xb = (xa + 1) % w;
                    int ya = y0, yb = Math.Min(y0 + 1, h - 1);
                    double top = f[ya * w + xa] * (1 - fx) + f[ya * w + xb] * fx;
                    double bottom = f[yb * w + xa] * (1 - fx) + f[yb * w + xb] * fx;
                    result[i] = top + (bottom - top) * fy;
                }
            });
            return result;
        }

        /// <summary>Exact Euclidean distance from each sea cell to the nearest land cell, in cells
        /// (0 on land). No wrap, as scipy's distance_transform_edt.</summary>
        private double[] DistanceToLand()
        {
            const double inf = 1e20;
            var d2 = new double[n];
            bool any = false;
            for (int i = 0; i < n; i++) { d2[i] = land[i] ? 0 : inf; any |= land[i]; }
            var result = new double[n];
            if (!any) { Array.Fill(result, 1e6); return result; }

            // Felzenszwalb-Huttenlocher: columns, then rows.
            var col = new double[h];
            var outCol = new double[h];
            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++) col[y] = d2[y * w + x];
                Edt1D(col, outCol, h);
                for (int y = 0; y < h; y++) d2[y * w + x] = outCol[y];
            }
            var row = new double[w];
            var outRow = new double[w];
            for (int y = 0; y < h; y++)
            {
                Array.Copy(d2, y * w, row, 0, w);
                Edt1D(row, outRow, w);
                for (int x = 0; x < w; x++) result[y * w + x] = Math.Sqrt(outRow[x]);
            }
            return result;

            // Lower envelope of the parabolas rooted at the finite samples. Infinite samples root
            // none; a line with no finite sample stays infinite.
            static void Edt1D(double[] f, double[] d, int len)
            {
                var v = new int[len];
                var z = new double[len + 1];
                int k = -1;
                for (int q = 0; q < len; q++)
                {
                    if (f[q] >= inf) continue;
                    if (k < 0)
                    {
                        k = 0; v[0] = q;
                        z[0] = double.NegativeInfinity; z[1] = double.PositiveInfinity;
                        continue;
                    }
                    double cross = Intersection(f, v[k], q);
                    while (cross <= z[k])               // z[0] is -inf, so k never drops below 0
                    {
                        k--;
                        cross = Intersection(f, v[k], q);
                    }
                    k++;
                    v[k] = q;
                    z[k] = cross;
                    z[k + 1] = double.PositiveInfinity;
                }
                if (k < 0) { for (int q = 0; q < len; q++) d[q] = inf; return; }
                int j = 0;
                for (int q = 0; q < len; q++)
                {
                    while (z[j + 1] < q) j++;
                    double dq = q - v[j];
                    d[q] = dq * dq + f[v[j]];
                }
            }

            static double Intersection(double[] f, int p, int q)
                => ((f[q] + (double)q * q) - (f[p] + (double)p * p)) / (2.0 * q - 2.0 * p);
        }
    }

    // ---- Shared numerics -------------------------------------------------------------------------

    /// <summary>numpy's default percentile: linear between the closest ranks.</summary>
    private static double Percentile(double[] values, double q)
    {
        if (values.Length == 0) return 0;
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        double pos = q / 100.0 * (sorted.Length - 1);
        int lo = (int)Math.Floor(pos);
        int hi = Math.Min(lo + 1, sorted.Length - 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    private static double Interp(double x, double[] xs, double[] ys)
    {
        if (x <= xs[0]) return ys[0];
        for (int k = 1; k < xs.Length; k++)
            if (x <= xs[k])
                return ys[k - 1] + (ys[k] - ys[k - 1]) * (x - xs[k - 1]) / (xs[k] - xs[k - 1]);
        return ys[^1];
    }

    private static float[] ToFloat(double[] a)
    {
        var f = new float[a.Length];
        for (int i = 0; i < a.Length; i++) f[i] = (float)a[i];
        return f;
    }
}
