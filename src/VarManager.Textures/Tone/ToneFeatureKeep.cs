using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tone;

/// <summary>
/// T5-6: what the tone match gives back to features (areolas, the genitals' mucosa, lips with direction
/// face) after the transform, chosen by colour statistics only, never by region masks. A texel x of the
/// set the transform is fitted from, transformed to y:
/// <list type="bullet">
/// <item>Chroma excess: how far x's chroma lies above the skin's, the larger of two measures, each through
/// a soft knee (<see cref="Soft"/>: 0 up to the knee, then smoothly rising, so there is no threshold):
/// above the set's skin chroma at the knee percentile (global: large saturated areas such as the mucosa),
/// and more than one chroma spread above the <em>local</em> ordinary skin level (small features such as
/// the areolas, whose chroma is ordinary for the body as a whole but not for the skin around them). The
/// local level is a masked Gaussian (σ = <c>featureSigma</c>) of the tile's ordinary skin only: texels
/// with chroma at most the set's P75 and L at least its P25. The transform scaled that excess by about
/// <c>k = |y.ab| / |x.ab|</c>; <c>ChromaAmount·(1 − k)·excess</c> is added back to |y.ab|, hue as in y.
/// Only where the transform lowered the chroma (k &lt; 1): it gives back, it never takes away.</item>
/// <item>Dark excess: on L, local only: more than one L spread below the local ordinary level, through the
/// same soft knee (a global dark knee darkened broad shading, such as the darker fill round a genitals
/// tile's graft, into a visible patch on the review sheet); <c>DarkAmount·(1 − sL)·excess</c> is taken
/// from y.L, sL being the transform's scale on L, only when it is below 1.</item>
/// <item>Saturation: every texel's chroma is then multiplied by <c>1 + Saturation</c>.</item>
/// </list>
/// A texel below every knee, with no saturation change, keeps y exactly.
/// </summary>
/// <param name="ChromaKnee">The set's skin chroma at the knee percentile.</param>
/// <param name="ChromaSpread">The set's robust skin chroma spread: the local knee and the knee width's unit.</param>
/// <param name="DarkKnee">The set's skin L at 100 minus the knee percentile (reported only: the darkness keep is local).</param>
/// <param name="LightSpread">The set's robust skin L spread.</param>
/// <param name="OrdinaryChroma">Ordinary skin for the local level: chroma at most this (the set's P75)...</param>
/// <param name="OrdinaryL">...and L at least this (the set's P25).</param>
/// <param name="Softness">The knees' width in spreads.</param>
/// <param name="Sigma">The local level's σ in texels at 4096.</param>
public sealed record ToneFeatureKeep(double ChromaAmount, double DarkAmount, double Saturation,
    double ChromaKnee, double ChromaSpread, double DarkKnee, double LightSpread, double OrdinaryChroma, double OrdinaryL, double Softness, double Sigma)
{
    /// <summary>Below this blurred share of ordinary skin around a texel, it has no local level (only the global knee applies).</summary>
    public const float MinLocalWeight = 0.05f;

    /// <summary>True when the local skin level is needed (feature chroma or darkness on).</summary>
    public bool NeedsLocalLevel => ChromaAmount > 0 || DarkAmount > 0;

    /// <summary>
    /// y with the features' contrast given back. <paramref name="lScale"/> is the transform's L scale as
    /// applied; <paramref name="localL"/> and <paramref name="localC"/> the local ordinary skin level at the
    /// texel (NaN: none, only the global knees apply); <paramref name="fade"/> the edge fade there (0 to 1,
    /// scales the chroma and dark excess).
    /// </summary>
    public Lab Apply(Lab x, Lab y, double lScale, double localL = double.NaN, double localC = double.NaN, double fade = 1)
    {
        var l = y.L;
        if (DarkAmount > 0 && lScale < 1)
        {
            // Local only: a broad area darker than the body (a shading gradient, the darker fill round a
            // genitals tile's graft) is not a feature, and darkening it would make a patch.
            var e = fade * Excess(double.NegativeInfinity, double.IsNaN(localL) ? double.NaN : localL - x.L, LightSpread);
            if (e > 0)
                l -= DarkAmount * (1 - lScale) * e;
        }
        double a = y.A, b = y.B;
        var gain = 1 + Saturation;
        if (ChromaAmount > 0)
        {
            var cx = Math.Sqrt(x.A * x.A + x.B * x.B);
            var e = fade * Excess(cx - ChromaKnee, double.IsNaN(localC) ? double.NaN : cx - localC, ChromaSpread);
            var cy = Math.Sqrt(a * a + b * b);
            if (e > 0 && cy > 1e-9 && cx > 1e-9)
            {
                var k = Math.Min(1, cy / cx);
                gain *= (cy + ChromaAmount * (1 - k) * e) / cy;
            }
        }
        return gain == 1 ? new Lab(l, a, b) : new Lab(l, a * gain, b * gain);
    }

    /// <summary>The larger of the global excess (past its knee) and the local one (past one spread), each through the soft knee.</summary>
    private double Excess(double global, double local, double spread)
    {
        var width = Math.Max(0.25, Softness * spread);
        var e = Soft(global, width);
        if (!double.IsNaN(local))
            e = Math.Max(e, Soft(local - spread, width));
        return e;
    }

    /// <summary>The soft knee: 0 for d ≤ 0, d²/2w for 0 &lt; d &lt; w, d − w/2 beyond; continuous with its slope.</summary>
    public static double Soft(double d, double width)
    {
        if (d <= 0)
            return 0;
        return d < width ? d * d / (2 * width) : d - width / 2;
    }

    /// <summary>
    /// The feature keep for a transform fitted from <paramref name="from"/>, or null when every option is off.
    /// </summary>
    public static ToneFeatureKeep? For(ToneStats from, ToneTransformOptions options)
    {
        if (!options.KeepsFeatures)
            return null;
        if ((options.FeatureChroma > 0 || options.FeatureDarkness > 0) && (from.ChromaPercentiles is null || from.LightnessPercentiles is null || double.IsNaN(from.ChromaSpread)))
            throw new ArgumentException("featureChroma and featureDarkness need statistics measured from texels (chroma and L percentiles).");
        if (from.ChromaPercentiles is not { } c || from.LightnessPercentiles is not { } lp)
            return new ToneFeatureKeep(0, 0, options.Saturation, 0, 1, 0, 1, 0, 0, options.FeatureSoftness, options.FeatureSigma);
        return new ToneFeatureKeep(options.FeatureChroma, options.FeatureDarkness, options.Saturation,
            Percentile(c, options.FeatureKnee), Math.Max(0.25, from.ChromaSpread), Percentile(lp, 100 - options.FeatureKnee), Math.Max(0.25, from.Spread[0]),
            c[75], lp[25], options.FeatureSoftness, options.FeatureSigma);
    }

    /// <summary>
    /// The local ordinary skin level of a tile of the set the transform is fitted from: planes L and
    /// chroma, the masked Gaussian of the texels that are ordinary skin (region ≥ 0, chroma ≤
    /// <see cref="OrdinaryChroma"/>, L ≥ <see cref="OrdinaryL"/>), NaN where too little ordinary skin is near;
    /// and the edge fade, 0 to 1. With <paramref name="fadeEdges"/> (a tile with UV data) the feature keep fades
    /// out toward the island edges, from 1 at <see cref="FadeOuter"/>·σ from the gutter (or a nail) to 0 at
    /// <see cref="FadeInner"/>·σ: a texel at a UV seam is left as the transform made it, so every seam
    /// (the neck's and those between tiles) keeps its T5-5 step, whatever the set's shading along its edges.
    /// Null when no feature option needs it.
    /// </summary>
    public float[][]? LocalLevel(PlanarImage srgb, int[]? regions, bool fadeEdges = false)
    {
        if (!NeedsLocalLevel)
            return null;
        int w = srgb.Width, h = srgb.Height;
        // L and chroma planes: the chroma is written over the a plane (each texel reads its own a and b first),
        // and the b plane is dropped with the Lab image.
        float[] l, chroma;
        {
            var lab = ColorSpace.SrgbToLab(srgb);
            float[] a = lab[1], b = lab[2];
            l = lab[0];
            chroma = a;
            Parallel.For(0, h, y =>
            {
                for (int i = y * w, end = i + w; i < end; i++)
                    a[i] = MathF.Sqrt(a[i] * a[i] + b[i] * b[i]);
            });
        }
        var weight = new float[w * h];
        float maxC = (float)OrdinaryChroma, minL = (float)OrdinaryL;
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
                weight[i] = (regions is null || regions[i] >= 0) && chroma[i] <= maxC && l[i] >= minL ? 1f : 0f;
        });
        var sigma = ToneMasks.Scaled((float)Sigma, w);
        // One blur of the weight serves both planes' denominators and the share of ordinary skin.
        var levels = MaskedGaussian.Blur([l, chroma], weight, w, h, sigma, out var share);
        float[] levelL = levels[0], levelC = levels[1];
        float[]? distance = null;
        if (fadeEdges && regions is not null)
            distance = DistanceTransform.Compute(regions.Select(r => r < 0).ToArray(), w, h).Distance;
        float inner = (float)FadeInner * sigma, outer = (float)FadeOuter * sigma;
        var fade = weight; // the weight is no longer needed: its plane holds the fade
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                if (share[i] < MinLocalWeight)
                    levelL[i] = levelC[i] = float.NaN;
                if (distance is null)
                {
                    fade[i] = 1;
                }
                else
                {
                    var t = Math.Clamp((distance[i] - inner) / (outer - inner), 0f, 1f);
                    fade[i] = t * t * (3 - 2 * t);
                }
            }
        });
        return [levelL, levelC, fade];
    }

    /// <summary>The edge fade's ends, in local level σ from the island edge: 0 inside the inner, 1 beyond the outer.</summary>
    public const double FadeInner = 0.25, FadeOuter = 1;

    private static double Percentile(double[] table, double p)
    {
        var lo = (int)Math.Floor(p);
        var hi = Math.Min(100, lo + 1);
        return table[lo] + (p - lo) * (table[hi] - table[lo]);
    }
}
