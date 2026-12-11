using VarManager.Textures.Color;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tone;

/// <summary>Settings of the robust skin statistics (docs/phase2/SPEC.md 6 and 6.1).</summary>
public sealed class ToneStatisticsOptions
{
    /// <summary>The fraction cut from each end before the mean is taken: 5% (SPEC 6.1).</summary>
    public const double DefaultTrim = 0.05;

    /// <summary>Texels farther than this many robust standard deviations from the median in L or chroma are outliers (SPEC 6).</summary>
    public const double DefaultOutlierSigma = 2.5;

    /// <summary>The most texels one tile adds to the statistics; larger tiles are sampled on a regular grid.</summary>
    public const int DefaultMaxSamplesPerTile = 2_000_000;

    /// <summary>Fewer skin samples than this (after outliers) can't describe a tone.</summary>
    public const int MinSamples = 64;

    public double Trim { get; init; } = DefaultTrim;

    public double OutlierSigma { get; init; } = DefaultOutlierSigma;

    public int MaxSamplesPerTile { get; init; } = DefaultMaxSamplesPerTile;

    public void Validate()
    {
        if (!(Trim is >= 0 and < 0.5))
            throw new ArgumentException($"trim is at least 0 and below 0.5, not {Trim}.");
        if (!(OutlierSigma is > 0 and <= 100))
            throw new ArgumentException($"outlierSigma is above 0 and at most 100, not {OutlierSigma}.");
        if (MaxSamplesPerTile < MinSamples)
            throw new ArgumentException($"maxSamplesPerTile is at least {MinSamples}, not {MaxSamplesPerTile}.");
    }
}

/// <summary>
/// Robust statistics of one set's skin in CIELAB: per channel (L, a, b) the trimmed mean, the median
/// and a MAD-based spread (1.4826 × MAD, a standard deviation for normal data), plus the robust
/// correlation of a and b for the joint transfer.
/// </summary>
/// <param name="Mean">Trimmed mean per channel (L, a, b).</param>
/// <param name="Median">Median per channel.</param>
/// <param name="Spread">1.4826 × median absolute deviation per channel.</param>
/// <param name="CorrelationAb">Pearson correlation of a and b over the inliers, −1 to 1.</param>
/// <param name="Samples">Skin texels sampled.</param>
/// <param name="Inliers">Samples left after the outlier cut.</param>
public sealed record ToneStats(double[] Mean, double[] Median, double[] Spread, double CorrelationAb, int Samples, int Inliers)
{
    /// <summary>The trimmed mean as a Lab colour.</summary>
    public Lab MeanLab => new(Mean[0], Mean[1], Mean[2]);

    /// <summary>
    /// T5-5: the trimmed mean of the inliers' own chroma <c>√(a² + b²)</c> (not the chroma of the mean
    /// a/b, which is lower wherever hues differ). NaN when the statistics weren't measured from texels.
    /// </summary>
    public double MeanChroma { get; init; } = double.NaN;

    /// <summary>T5-5: 1.4826 × MAD of the inliers' chroma. NaN when not measured.</summary>
    public double ChromaSpread { get; init; } = double.NaN;

    /// <summary>
    /// T5-5: the circular mean hue of the inliers, in degrees (−180 to 180), from the mean of their unit
    /// (a, b) directions; texels with chroma below <see cref="ToneSampler.MinHueChroma"/> have no
    /// meaningful hue and are left out. NaN when not measured or when no texel has a hue.
    /// </summary>
    public double MeanHue { get; init; } = double.NaN;

    /// <summary>
    /// T5-5: 1.4826 × MAD of the hues' deviation from <see cref="MeanHue"/>, in degrees, over the inliers
    /// with at least half the mean chroma (a near-grey texel's hue is mostly noise). NaN when not measured.
    /// </summary>
    public double HueSpread { get; init; } = double.NaN;

    /// <summary>
    /// T5-6: the inliers' chroma at each whole percentile, 0 to 100 (101 values), or null when not
    /// measured from texels. The feature keep's knee is read here.
    /// </summary>
    public double[]? ChromaPercentiles { get; init; }

    /// <summary>T5-6: the inliers' L at each whole percentile, 0 to 100 (101 values), or null when not measured.</summary>
    public double[]? LightnessPercentiles { get; init; }

    /// <summary>Skin's mean lightness lies inside this range; a mean outside it is a gutter or background.</summary>
    public const double MinMeanL = 10, MaxMeanL = 97;

    /// <summary>The largest robust spread (per channel) one skin tone has; more means unrelated colours were mixed in.</summary>
    public const double MaxSpread = 20;

    /// <summary>The smallest share of samples the outlier cut may keep.</summary>
    public const double MinInlierShare = 0.7;

    /// <summary>Skin always varies in lightness; a robust L spread below this means the samples are mostly one flat colour.</summary>
    public const double MinSpreadL = 0.25;

    /// <summary>
    /// Why these statistics can't be one skin's (mean too dark or too light, spread too wide, too many
    /// outliers, no lightness variation), or an empty list. A sanity check for tiles measured without an island map.
    /// </summary>
    public IReadOnlyList<string> Implausibilities()
    {
        var problems = new List<string>();
        if (Mean[0] < MinMeanL || Mean[0] > MaxMeanL)
            problems.Add($"mean L {Mean[0]:0.0} is outside {MinMeanL}..{MaxMeanL}");
        string[] names = ["L", "a", "b"];
        for (var c = 0; c < 3; c++)
        {
            if (Spread[c] > MaxSpread)
                problems.Add($"the spread of {names[c]} is {Spread[c]:0.0}, above {MaxSpread}");
        }
        if (Spread[0] < MinSpreadL)
            problems.Add($"the spread of L is {Spread[0]:0.00}, below {MinSpreadL}: mostly one flat colour");
        if (Inliers < MinInlierShare * Samples)
            problems.Add($"only {Inliers} of {Samples} samples survived the outlier cut");
        return problems;
    }
}

/// <summary>
/// Collects Lab samples of skin texels from one or more tiles (SPEC 6: all three body tiles go into
/// one set of statistics) and computes <see cref="ToneStats"/>.
/// </summary>
/// <remarks>
/// A tile larger than <see cref="ToneStatisticsOptions.MaxSamplesPerTile"/> is sampled on a regular
/// grid (every k-th texel in x and y), so the result is the same on every run and memory stays small
/// at 8K. Samples are kept in tile order, then sorted for medians, so the statistics don't depend on
/// thread order.
/// </remarks>
public sealed class ToneSampler
{
    private readonly ToneStatisticsOptions _options;
    private readonly List<float[]> _l = [], _a = [], _b = [];

    public ToneSampler(ToneStatisticsOptions? options = null)
    {
        _options = options ?? new ToneStatisticsOptions();
        _options.Validate();
    }

    /// <summary>Samples added so far.</summary>
    public int Count => _l.Sum(p => p.Length);

    /// <summary>The grid step for a tile of <paramref name="pixels"/> texels: 1 up to the per-tile limit.</summary>
    public int StepFor(long pixels) =>
        Math.Max(1, (int)Math.Ceiling(Math.Sqrt(pixels / (double)_options.MaxSamplesPerTile)));

    /// <summary>
    /// Adds the texels of an sRGB image (first three planes) where <paramref name="mask"/> is above 0.5,
    /// or every texel when the mask is null.
    /// </summary>
    public void Add(PlanarImage srgb, float[]? mask)
    {
        if (srgb.Channels < 3)
            throw new ArgumentException($"Tone statistics need a colour image; this one has {srgb.Channels} channel(s).", nameof(srgb));
        if (mask is not null && mask.Length != srgb.PixelCount)
            throw new ArgumentException($"The mask holds {mask.Length} values; the image has {srgb.PixelCount} texels.", nameof(mask));
        int w = srgb.Width, h = srgb.Height;
        var step = StepFor((long)w * h);
        var rows = (h + step - 1) / step;
        var perRow = new (float[] L, float[] A, float[] B)[rows];
        float[] r = srgb[0], g = srgb[1], bl = srgb[2];
        Parallel.For(0, rows, row =>
        {
            var y = row * step;
            var ls = new List<float>();
            var @as = new List<float>();
            var bs = new List<float>();
            for (var x = 0; x < w; x += step)
            {
                var i = y * w + x;
                if (mask is not null && !(mask[i] > 0.5f))
                    continue;
                var lab = ColorSpace.SrgbToLab(r[i], g[i], bl[i]);
                ls.Add((float)lab.L);
                @as.Add((float)lab.A);
                bs.Add((float)lab.B);
            }
            perRow[row] = (ls.ToArray(), @as.ToArray(), bs.ToArray());
        });
        foreach (var (l, a, b) in perRow)
        {
            if (l.Length == 0)
                continue;
            _l.Add(l);
            _a.Add(a);
            _b.Add(b);
        }
    }

    /// <summary>The statistics of everything added. Throws when there are too few skin samples.</summary>
    public ToneStats Compute()
    {
        var l = _l.SelectMany(p => p).ToArray();
        var a = _a.SelectMany(p => p).ToArray();
        var b = _b.SelectMany(p => p).ToArray();
        return Compute(l, a, b, _options);
    }

    /// <summary>
    /// Statistics of Lab samples: outliers (more than <see cref="ToneStatisticsOptions.OutlierSigma"/>
    /// robust standard deviations from the median in L or in chroma) are dropped, then each channel
    /// gets its trimmed mean, median and MAD spread.
    /// </summary>
    public static ToneStats Compute(float[] l, float[] a, float[] b, ToneStatisticsOptions? options = null)
    {
        options ??= new ToneStatisticsOptions();
        options.Validate();
        if (l.Length != a.Length || l.Length != b.Length)
            throw new ArgumentException("L, a and b hold different numbers of samples.");
        var n = l.Length;
        if (n < ToneStatisticsOptions.MinSamples)
            throw new InvalidOperationException($"Only {n} skin texels to measure; at least {ToneStatisticsOptions.MinSamples} are needed. Check the masks and the tiles.");

        var chroma = new float[n];
        for (var i = 0; i < n; i++)
            chroma[i] = MathF.Sqrt(a[i] * a[i] + b[i] * b[i]);
        var (medL, sdL) = MedianAndSpread(l);
        var (medC, sdC) = MedianAndSpread(chroma);
        double limitL = options.OutlierSigma * sdL, limitC = options.OutlierSigma * sdC;

        var inL = new List<float>(n);
        var inA = new List<float>(n);
        var inB = new List<float>(n);
        var inC = new List<float>(n);
        var hues = new List<float>(n);
        var hueChroma = new List<float>(n);
        double hueX = 0, hueY = 0;
        for (var i = 0; i < n; i++)
        {
            if (Math.Abs(l[i] - medL) > limitL || Math.Abs(chroma[i] - medC) > limitC)
                continue;
            inL.Add(l[i]);
            inA.Add(a[i]);
            inB.Add(b[i]);
            inC.Add(chroma[i]);
            if (chroma[i] >= MinHueChroma)
            {
                hueX += a[i] / chroma[i];
                hueY += b[i] / chroma[i];
                hues.Add(MathF.Atan2(b[i], a[i]) * (180f / MathF.PI));
                hueChroma.Add(chroma[i]);
            }
        }
        if (inL.Count < ToneStatisticsOptions.MinSamples)
            throw new InvalidOperationException($"Only {inL.Count} skin texels are left after the outlier cut; at least {ToneStatisticsOptions.MinSamples} are needed.");

        var channels = new[] { inL.ToArray(), inA.ToArray(), inB.ToArray() };
        var mean = new double[3];
        var median = new double[3];
        var spread = new double[3];
        float[] sortedL = [];
        for (var c = 0; c < 3; c++)
        {
            var sorted = (float[])channels[c].Clone();
            Array.Sort(sorted);
            if (c == 0)
                sortedL = sorted; // kept for the L percentiles (T5-6)
            mean[c] = TrimmedMean(sorted, options.Trim);
            (median[c], spread[c]) = MedianAndSpreadSorted(sorted);
        }
        var sortedC = inC.ToArray();
        Array.Sort(sortedC);
        var (_, spreadC) = MedianAndSpreadSorted(sortedC);
        var meanHue = hueX * hueX + hueY * hueY > 1e-18 && hues.Count > 0 ? Math.Atan2(hueY, hueX) * 180 / Math.PI : double.NaN;
        var meanChroma = TrimmedMean(sortedC, options.Trim);
        var spreadHue = double.NaN;
        if (!double.IsNaN(meanHue))
        {
            var deviations = new List<float>(hues.Count);
            for (var i = 0; i < hues.Count; i++)
            {
                if (hueChroma[i] >= MinHueSpreadShare * meanChroma)
                    deviations.Add((float)WrapDegrees(hues[i] - meanHue));
            }
            if (deviations.Count > 0)
            {
                var sortedDeviations = deviations.ToArray();
                Array.Sort(sortedDeviations);
                (_, spreadHue) = MedianAndSpreadSorted(sortedDeviations);
            }
        }
        return new ToneStats(mean, median, spread, Correlation(channels[1], channels[2]), n, inL.Count)
        {
            ChromaPercentiles = Percentiles(sortedC),
            LightnessPercentiles = Percentiles(sortedL),
            MeanChroma = meanChroma,
            ChromaSpread = spreadC,
            MeanHue = meanHue,
            HueSpread = spreadHue,
        };
    }

    /// <summary>An angle difference in degrees wrapped to −180..180.</summary>
    public static double WrapDegrees(double d)
    {
        d %= 360;
        return d > 180 ? d - 360 : d <= -180 ? d + 360 : d;
    }

    /// <summary>Texels below this chroma have no meaningful hue; the circular mean hue leaves them out.</summary>
    public const float MinHueChroma = 0.5f;

    /// <summary>The hue spread counts only texels with at least this share of the mean chroma.</summary>
    public const double MinHueSpreadShare = 0.5;

    /// <summary>The mean of a sorted array with <paramref name="trim"/> of the values cut from each end.</summary>
    public static double TrimmedMean(float[] sorted, double trim)
    {
        var cut = (int)Math.Floor(trim * sorted.Length);
        var count = sorted.Length - 2 * cut;
        if (count <= 0)
            return Median(sorted);
        var sum = 0.0;
        for (var i = cut; i < sorted.Length - cut; i++)
            sum += sorted[i];
        return sum / count;
    }

    /// <summary>A sorted array's values at each whole percentile 0..100 (nearest rank on (n − 1)·p/100).</summary>
    public static double[] Percentiles(float[] sorted)
    {
        var result = new double[101];
        for (var p = 0; p <= 100; p++)
            result[p] = sorted[(int)Math.Round((sorted.Length - 1) * p / 100.0)];
        return result;
    }

    /// <summary>1.4826: MAD × this is the standard deviation of normally distributed data.</summary>
    public const double MadToSigma = 1.4826;

    private static (double Median, double Spread) MedianAndSpread(float[] values)
    {
        var sorted = (float[])values.Clone();
        Array.Sort(sorted);
        return MedianAndSpreadSorted(sorted);
    }

    private static (double Median, double Spread) MedianAndSpreadSorted(float[] sorted)
    {
        var median = Median(sorted);
        var deviations = new float[sorted.Length];
        for (var i = 0; i < sorted.Length; i++)
            deviations[i] = (float)Math.Abs(sorted[i] - median);
        Array.Sort(deviations);
        return (median, MadToSigma * Median(deviations));
    }

    private static double Median(float[] sorted)
    {
        var n = sorted.Length;
        return n % 2 == 1 ? sorted[n / 2] : 0.5 * ((double)sorted[n / 2 - 1] + sorted[n / 2]);
    }

    private static double Correlation(float[] x, float[] y)
    {
        double mx = 0, my = 0;
        for (var i = 0; i < x.Length; i++)
        {
            mx += x[i];
            my += y[i];
        }
        mx /= x.Length;
        my /= y.Length;
        double sxy = 0, sxx = 0, syy = 0;
        for (var i = 0; i < x.Length; i++)
        {
            double dx = x[i] - mx, dy = y[i] - my;
            sxy += dx * dy;
            sxx += dx * dx;
            syy += dy * dy;
        }
        return sxx > 0 && syy > 0 ? Math.Clamp(sxy / Math.Sqrt(sxx * syy), -1, 1) : 0;
    }
}
