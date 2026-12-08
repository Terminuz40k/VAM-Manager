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
    }
}

/// <summary>
/// The one affine Lab transform of the global tone match (SPEC 6.1): <c>x' = μO + M·(x − μN)</c>,
/// blended with the input by the strength. The same transform goes to every texel of every body tile.
/// </summary>
public sealed class ToneTransform
{
    private ToneTransform(double[] matrix, double[] offset, bool[] clamped, double[] rawScales, bool jointFellBack = false)
    {
        JointFellBack = jointFellBack;
        Matrix = matrix;
        Offset = offset;
        Clamped = clamped;
        RawScales = rawScales;
    }

    /// <summary>3 × 3, row-major, acting on (L, a, b): <c>x' = Matrix·x + Offset</c>.</summary>
    public double[] Matrix { get; }

    public double[] Offset { get; }

    /// <summary>
    /// Per channel (separate mode) or per (a, b) eigen-direction (joint mode, entries 1 and 2): whether
    /// the scale hit the clamp.
    /// </summary>
    public bool[] Clamped { get; }

    /// <summary>The scales before clamping: σO/σN per channel, or L and the two eigenvalues of the joint map.</summary>
    public double[] RawScales { get; }

    /// <summary>True when the joint a/b transfer was asked for but a covariance was degenerate, so separate scales were used.</summary>
    public bool JointFellBack { get; }

    /// <summary>The identity: changes nothing.</summary>
    public static ToneTransform Identity { get; } = new([1, 0, 0, 0, 1, 0, 0, 0, 1], [0, 0, 0], [false, false, false], [1, 1, 1]);

    public bool IsIdentity => Matrix.SequenceEqual(Identity.Matrix) && Offset.All(o => o == 0);

    /// <summary>Fits the transform that moves the new set's statistics <paramref name="n"/> onto the original's <paramref name="o"/>.</summary>
    public static ToneTransform Fit(ToneStats o, ToneStats n, ToneTransformOptions? options = null)
    {
        options ??= new ToneTransformOptions();
        options.Validate();
        var m = new double[9];
        var clamped = new bool[3];
        var raw = new double[3];

        (m[0], raw[0], clamped[0]) = Scale(o.Spread[0], n.Spread[0], options);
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
            return new ToneTransform((double[])Identity.Matrix.Clone(), [0, 0, 0], Clamped, RawScales, JointFellBack);
        var m = new double[9];
        for (var i = 0; i < 9; i++)
            m[i] = (i % 4 == 0 ? 1 - strength : 0) + strength * Matrix[i];
        return new ToneTransform(m, Offset.Select(v => strength * v).ToArray(), Clamped, RawScales, JointFellBack);
    }

    public Lab Apply(Lab x)
    {
        var m = Matrix;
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
