using VarManager.Textures.Color;

namespace VarManager.Textures.Tone;

/// <summary>Settings of the global transfer (docs/phase2/SPEC.md 6.1).</summary>
public sealed class ToneTransformOptions
{
    public const double DefaultMinScale = 0.7, DefaultMaxScale = 1.3;

    /// <summary>Spread ratios σO/σN are clamped to this range, so a flat set isn't stretched into noise.</summary>
    public double MinScale { get; init; } = DefaultMinScale;

    public double MaxScale { get; init; } = DefaultMaxScale;

    /// <summary>
    /// Joint linear (Monge–Kantorovich) transfer on (a, b) instead of one scale per channel: it also
    /// matches how a and b vary together, for better hue. L stays per channel.
    /// </summary>
    public bool JointAb { get; init; }

    /// <summary>
    /// T5-5: the chroma-preserving (polar) transfer on (a, b): every texel's chroma is scaled by
    /// <c>k = mean chroma(O) / mean chroma(N)</c>, and its hue is moved onto the original's around the
    /// circular mean hues, <c>h' = hO + s_h·(h − hN)</c> near the mean (compressed smoothly toward ±180°,
    /// so the hue map is one-to-one), with s_h the ratio of the hue spreads, clamped like the per-channel
    /// spreads. No a/b offset: each texel
    /// keeps its chroma in proportion, so a less saturated part of the skin (palms, knees) never goes
    /// grey or past it. L stays per channel. Not with <see cref="JointAb"/>.
    /// </summary>
    public bool ChromaAb { get; init; }

    /// <summary>The bounds of the chroma ratio k in the chroma transfer (a sanity clamp: skin sets are never this far apart).</summary>
    public const double DefaultMinChromaRatio = 0.25, DefaultMaxChromaRatio = 4, DefaultMaxHueShift = 45;

    public double MinChromaRatio { get; init; } = DefaultMinChromaRatio;

    /// <summary>The seam check's capped fallback sets this to 1, so the chroma can't be raised (SPEC 6.3).</summary>
    public double MaxChromaRatio { get; init; } = DefaultMaxChromaRatio;

    /// <summary>The largest hue turn in degrees, either way.</summary>
    public double MaxHueShift { get; init; } = DefaultMaxHueShift;

    /// <summary>0 keeps the new set as it is, 1 (default) applies the full transform.</summary>
    public double Strength { get; init; } = 1;

    public void Validate()
    {
        if (!(MinScale is >= 0.1 and <= 1))
            throw new ArgumentException($"minScale is 0.1 to 1, not {MinScale}.");
        if (!(MaxScale is >= 1 and <= 10))
            throw new ArgumentException($"maxScale is 1 to 10, not {MaxScale}.");
        if (!(Strength is >= 0 and <= 1))
            throw new ArgumentException($"strength is 0 to 1, not {Strength}.");
        if (JointAb && ChromaAb)
            throw new ArgumentException("abTransfer is one of separate, joint or chroma, not joint and chroma together.");
        if (!(MinChromaRatio is > 0 and <= 1) || !(MaxChromaRatio is >= 1 and <= 100))
            throw new ArgumentException($"the chroma ratio bounds are above 0 to 1 and 1 to 100, not {MinChromaRatio} and {MaxChromaRatio}.");
        if (!(MaxHueShift is >= 0 and <= 180))
            throw new ArgumentException($"the largest hue shift is 0 to 180 degrees, not {MaxHueShift}.");
    }
}

/// <summary>
/// T5-5: the fitted chroma transfer: chroma ratio k and hue turn Δh (degrees), as used and before the
/// clamp, and the two sets' chroma statistics it came from.
/// </summary>
/// <param name="Ratio">k: the ratio of the sets' trimmed mean per-texel chroma, O over N.</param>
/// <param name="HueShift">Δh: the turn of the circular mean hue, degrees.</param>
/// <param name="HueScale">s_h: the scale on hue deviations from the mean hue (the ratio of the hue spreads, clamped like the spreads), applied through <see cref="ScaleDeviation"/>.</param>
/// <param name="HueFrom">The circular mean hue of the set the transform is fitted from, degrees.</param>
public sealed record ToneChromaFit(double Ratio, double RawRatio, bool RatioClamped, double HueShift, double RawHueShift, bool HueClamped,
    double HueScale, double RawHueScale, bool HueScaleClamped, double HueFrom)
{
    /// <summary>(a, b) of one texel under the full chroma transfer.</summary>
    public (double A, double B) Apply(double a, double b)
    {
        var c = Math.Sqrt(a * a + b * b);
        if (c < 1e-9)
            return (0, 0); // grey stays grey
        var chroma = Ratio * c;
        var deviation = ToneSampler.WrapDegrees(Math.Atan2(b, a) * (180 / Math.PI) - HueFrom) * (Math.PI / 180);
        var hue = HueFrom * (Math.PI / 180) + HueShift * (Math.PI / 180) + ScaleDeviation(deviation, HueScale);
        return (chroma * Math.Cos(hue), chroma * Math.Sin(hue));
    }

    /// <summary>
    /// A hue deviation δ (radians, −π..π) scaled by s near the mean hue and compressed smoothly toward
    /// ±π: <c>tan(δ'/2) = s·tan(δ/2)</c>. Slope s at 0, ±π stays ±π, and it is strictly increasing, so the
    /// map is one-to-one on the hue circle: no hue folds past another however far it lies from the mean.
    /// </summary>
    public static double ScaleDeviation(double deviation, double scale) =>
        2 * Math.Atan2(scale * Math.Sin(deviation / 2), Math.Cos(deviation / 2));
}

/// <summary>
/// The one affine Lab transform of the global tone match (SPEC 6.1): <c>x' = μO + M·(x − μN)</c>,
/// blended with the input by the strength. The same transform goes to every texel of every body tile.
/// </summary>
public sealed class ToneTransform
{
    private ToneTransform(double[] matrix, double[] offset, bool[] clamped, double[] rawScales, bool jointFellBack = false, ToneChromaFit? chroma = null,
        double chromaStrength = 1)
    {
        JointFellBack = jointFellBack;
        Chroma = chroma;
        ChromaStrength = chroma is null ? 0 : chromaStrength;
        Matrix = matrix;
        Offset = offset;
        Clamped = clamped;
        RawScales = rawScales;
    }

    /// <summary>3 × 3, row-major, acting on (L, a, b): <c>x' = Matrix·x + Offset</c>.</summary>
    public double[] Matrix { get; }

    public double[] Offset { get; }

    /// <summary>
    /// Per channel (separate mode), per (a, b) eigen-direction (joint mode, entries 1 and 2), or the
    /// chroma ratio and the hue turn (chroma mode, entries 1 and 2): whether the value hit its clamp.
    /// </summary>
    public bool[] Clamped { get; }

    /// <summary>
    /// The scales before clamping: σO/σN per channel, or L and the two eigenvalues of the joint map, or
    /// L, the chroma ratio k and the hue turn Δh in degrees (chroma mode).
    /// </summary>
    public double[] RawScales { get; }

    /// <summary>True when the joint a/b transfer was asked for but a covariance was degenerate, so separate scales were used.</summary>
    public bool JointFellBack { get; }

    /// <summary>
    /// The chroma transfer's fit (T5-5), or null for the separate and joint transfers. With it, (a, b)
    /// come from the fit (blended by <see cref="ChromaStrength"/>), and rows 1 and 2 of
    /// <see cref="Matrix"/> are only its linear part at the mean (k·R(Δh)), for the report.
    /// </summary>
    public ToneChromaFit? Chroma { get; }

    /// <summary>The strength of the chroma transfer on (a, b): <c>x + s·(T(x) − x)</c>; 0 without one.</summary>
    public double ChromaStrength { get; }

    /// <summary>The identity: changes nothing.</summary>
    public static ToneTransform Identity { get; } = new([1, 0, 0, 0, 1, 0, 0, 0, 1], [0, 0, 0], [false, false, false], [1, 1, 1]);

    public bool IsIdentity => Matrix.SequenceEqual(Identity.Matrix) && Offset.All(o => o == 0) && ChromaStrength == 0;

    /// <summary>Fits the transform that moves the new set's statistics <paramref name="n"/> onto the original's <paramref name="o"/>.</summary>
    public static ToneTransform Fit(ToneStats o, ToneStats n, ToneTransformOptions? options = null)
    {
        options ??= new ToneTransformOptions();
        options.Validate();
        var m = new double[9];
        var clamped = new bool[3];
        var raw = new double[3];

        (m[0], raw[0], clamped[0]) = Scale(o.Spread[0], n.Spread[0], options);
        if (options.ChromaAb)
            return FitChroma(o, n, options, m, clamped, raw);
        var joint = options.JointAb ? JointAb(o, n, options) : null;
        var fellBack = options.JointAb && joint is null;
        if (joint is not null)
        {
            var (jm, jraw, jclamped) = joint.Value;
            m[4] = jm[0];
            m[5] = jm[1];
            m[7] = jm[2];
            m[8] = jm[3];
            raw[1] = jraw[0];
            raw[2] = jraw[1];
            clamped[1] = jclamped[0];
            clamped[2] = jclamped[1];
        }
        else
        {
            (m[4], raw[1], clamped[1]) = Scale(o.Spread[1], n.Spread[1], options);
            (m[8], raw[2], clamped[2]) = Scale(o.Spread[2], n.Spread[2], options);
        }

        // x' = μO + M (x − μN) = M x + (μO − M μN)
        var offset = new double[3];
        for (var r = 0; r < 3; r++)
        {
            var sum = 0.0;
            for (var c = 0; c < 3; c++)
                sum += m[3 * r + c] * n.Mean[c];
            offset[r] = o.Mean[r] - sum;
        }
        var full = new ToneTransform(m, offset, clamped, raw, fellBack);
        return full.WithStrength(options.Strength);
    }

    /// <summary>
    /// The blend <c>x + s·(T(x) − x)</c> as one affine transform. Strength 0 is exactly the identity.
    /// </summary>
    public ToneTransform WithStrength(double strength)
    {
        if (!(strength is >= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(strength), strength, "Strength is 0 to 1.");
        if (strength == 1)
            return this;
        if (strength == 0)
            return new ToneTransform((double[])Identity.Matrix.Clone(), [0, 0, 0], Clamped, RawScales, JointFellBack, Chroma, 0);
        var m = new double[9];
        for (var i = 0; i < 9; i++)
            m[i] = (i % 4 == 0 ? 1 - strength : 0) + strength * Matrix[i];
        return new ToneTransform(m, Offset.Select(v => strength * v).ToArray(), Clamped, RawScales, JointFellBack, Chroma, strength * ChromaStrength);
    }

    public Lab Apply(Lab x)
    {
        var m = Matrix;
        if (Chroma is { } fit)
        {
            var l = m[0] * x.L + m[1] * x.A + m[2] * x.B + Offset[0];
            if (ChromaStrength == 0)
                return new Lab(l, x.A, x.B);
            var (a, b) = fit.Apply(x.A, x.B);
            var s = ChromaStrength;
            return new Lab(l, x.A + s * (a - x.A), x.B + s * (b - x.B));
        }
        return new Lab(
            m[0] * x.L + m[1] * x.A + m[2] * x.B + Offset[0],
            m[3] * x.L + m[4] * x.A + m[5] * x.B + Offset[1],
            m[6] * x.L + m[7] * x.A + m[8] * x.B + Offset[2]);
    }

    /// <summary>Applies the transform to a Lab mean or to whole statistics' means (for reports).</summary>
    public double[] Apply(double[] lab)
    {
        var r = Apply(new Lab(lab[0], lab[1], lab[2]));
        return [r.L, r.A, r.B];
    }

    /// <summary>
    /// The chroma transfer (T5-5): L as in the separate mode; (a, b) in polar form, see
    /// <see cref="ToneTransformOptions.ChromaAb"/>. The chroma ratio k is clamped to the chroma ratio
    /// bounds, the hue turn to ±MaxHueShift, and the hue spread ratio s_h to MinScale..MaxScale.
    /// In Clamped and RawScales, entries 1 and 2 are k and Δh (degrees). Rows 1 and 2 of the matrix are
    /// k·R(Δh), the transfer's linear part at the mean, for the report only.
    /// </summary>
    private static ToneTransform FitChroma(ToneStats o, ToneStats n, ToneTransformOptions options, double[] m, bool[] clamped, double[] raw)
    {
        if (double.IsNaN(o.MeanChroma) || double.IsNaN(n.MeanChroma))
            throw new ArgumentException("abTransfer chroma needs statistics measured from texels (mean chroma and hue).");
        // No hue in either set (all grey): nothing to scale or turn.
        var grey = double.IsNaN(o.MeanHue) || double.IsNaN(n.MeanHue);
        var rawRatio = grey || !(n.MeanChroma > 1e-6) ? 1 : o.MeanChroma / n.MeanChroma;
        var ratio = Math.Clamp(rawRatio, options.MinChromaRatio, options.MaxChromaRatio);
        var rawHue = grey ? 0 : ToneSampler.WrapDegrees(o.MeanHue - n.MeanHue);
        var hue = Math.Clamp(rawHue, -options.MaxHueShift, options.MaxHueShift);
        // s_h, the hue spread ratio, is clamped like the per-channel spread ratios. k is a ratio of means,
        // a level change like the offsets, so the spread clamp doesn't apply to it. The chroma spread isn't
        // matched apart from k: matching it lowered the less saturated parts again (T5-5 review).
        var (hueScale, rawHueScale, hueScaleClamped) = grey || double.IsNaN(o.HueSpread) || double.IsNaN(n.HueSpread)
            ? (1.0, 1.0, false)
            : Scale(o.HueSpread, n.HueSpread, options);
        var radians = hue * Math.PI / 180;
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        m[4] = ratio * cos;
        m[5] = -ratio * sin;
        m[7] = ratio * sin;
        m[8] = ratio * cos;
        raw[1] = rawRatio;
        raw[2] = rawHue;
        clamped[1] = ratio != rawRatio;
        clamped[2] = hue != rawHue;
        var offset = new[] { o.Mean[0] - m[0] * n.Mean[0], 0.0, 0.0 };
        var fit = new ToneChromaFit(ratio, rawRatio, clamped[1], hue, rawHue, clamped[2],
            hueScale, rawHueScale, hueScaleClamped, grey ? 0 : n.MeanHue);
        return new ToneTransform(m, offset, clamped, raw, false, grey ? null : fit).WithStrength(options.Strength);
    }

    private static (double Scale, double Raw, bool Clamped) Scale(double sigmaO, double sigmaN, ToneTransformOptions options)
    {
        // A channel with no spread in the new set has nothing to stretch; one with none in the original
        // gets the clamp's floor.
        var raw = sigmaN > 1e-9 ? sigmaO / sigmaN : 1;
        var scale = Math.Clamp(raw, options.MinScale, options.MaxScale);
        return (scale, raw, scale != raw);
    }

    /// <summary>
    /// The Monge–Kantorovich linear map between the two (a, b) covariances,
    /// <c>T = Σn^−½ (Σn^½ Σo Σn^½)^½ Σn^−½</c>, symmetric positive definite, with its eigenvalues
    /// clamped like the per-channel scales. Null when a covariance is degenerate (then the caller uses
    /// separate scales). Covariances are built from the robust spreads and the inlier correlation.
    /// </summary>
    private static (double[] M, double[] Raw, bool[] Clamped)? JointAb(ToneStats o, ToneStats n, ToneTransformOptions options)
    {
        var so = Covariance(o);
        var sn = Covariance(n);
        if (Determinant(so) <= 1e-12 || Determinant(sn) <= 1e-12)
            return null;
        var snHalf = Power(sn, 0.5);
        var snInvHalf = Power(sn, -0.5);
        var middle = Power(Multiply(Multiply(snHalf, so), snHalf), 0.5);
        var t = Multiply(Multiply(snInvHalf, middle), snInvHalf);
        t = Symmetrize(t);

        var (l1, l2, v1x, v1y) = Eigen(t);
        var c1 = Math.Clamp(l1, options.MinScale, options.MaxScale);
        var c2 = Math.Clamp(l2, options.MinScale, options.MaxScale);
        // Rebuild V diag(c) Vᵀ with v2 = (−v1y, v1x).
        double v2x = -v1y, v2y = v1x;
        var m = new[]
        {
            c1 * v1x * v1x + c2 * v2x * v2x, c1 * v1x * v1y + c2 * v2x * v2y,
            c1 * v1y * v1x + c2 * v2y * v2x, c1 * v1y * v1y + c2 * v2y * v2y,
        };
        return (m, [l1, l2], [c1 != l1, c2 != l2]);
    }

    private static double[] Covariance(ToneStats s)
    {
        double sa = s.Spread[1], sb = s.Spread[2], r = s.CorrelationAb;
        return [sa * sa, r * sa * sb, r * sa * sb, sb * sb];
    }

    private static double Determinant(double[] m) => m[0] * m[3] - m[1] * m[2];

    private static double[] Multiply(double[] p, double[] q) =>
    [
        p[0] * q[0] + p[1] * q[2], p[0] * q[1] + p[1] * q[3],
        p[2] * q[0] + p[3] * q[2], p[2] * q[1] + p[3] * q[3],
    ];

    private static double[] Symmetrize(double[] m)
    {
        var off = 0.5 * (m[1] + m[2]);
        return [m[0], off, off, m[3]];
    }

    /// <summary>A symmetric positive definite 2 × 2 matrix to the power <paramref name="p"/>, through its eigenvectors.</summary>
    private static double[] Power(double[] m, double p)
    {
        var (l1, l2, x, y) = Eigen(Symmetrize(m));
        double c1 = Math.Pow(Math.Max(l1, 1e-12), p), c2 = Math.Pow(Math.Max(l2, 1e-12), p);
        double x2 = -y, y2 = x;
        return
        [
            c1 * x * x + c2 * x2 * x2, c1 * x * y + c2 * x2 * y2,
            c1 * y * x + c2 * y2 * x2, c1 * y * y + c2 * y2 * y2,
        ];
    }

    /// <summary>Eigenvalues (larger first) and the unit eigenvector of the larger one, of a symmetric 2 × 2 matrix.</summary>
    private static (double L1, double L2, double X, double Y) Eigen(double[] m)
    {
        double a = m[0], b = m[1], d = m[3];
        var mean = 0.5 * (a + d);
        var radius = Math.Sqrt(0.25 * (a - d) * (a - d) + b * b);
        double l1 = mean + radius, l2 = mean - radius;
        double x, y;
        if (Math.Abs(b) > 1e-15)
        {
            x = l1 - d;
            y = b;
        }
        else if (a >= d)
        {
            x = 1;
            y = 0;
        }
        else
        {
            x = 0;
            y = 1;
        }
        var len = Math.Sqrt(x * x + y * y);
        return (l1, l2, x / len, y / len);
    }
}
