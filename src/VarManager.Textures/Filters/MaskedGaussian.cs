using VarManager.Textures.Imaging;

namespace VarManager.Textures.Filters;

/// <summary>
/// Masked Gaussian by normalized convolution (docs/phase2/SPEC.md 5.1): out = blur(I·W) / blur(W),
/// with W the valid-texel weight in 0..1 (inside the island and not excluded). A texel with W = 0
/// contributes nothing to any output, so blurs never mix values across islands or pull in gutter
/// or excluded texels.
/// <para>
/// Outputs are defined everywhere: a texel with W = 0 that has valid texels within the kernel
/// radius gets their weighted mean (a smooth extension, harmless because callers composite only
/// valid texels); a texel with no valid texel within reach (blur(W) ≤ <see cref="MinWeight"/>)
/// keeps its input value.
/// </para>
/// </summary>
public static class MaskedGaussian
{
    /// <summary>Below this summed weight a texel is treated as having no valid neighbours.</summary>
    public const float MinWeight = 1e-6f;

    /// <summary>The masked blur of one plane.</summary>
    public static float[] Blur(float[] source, float[] weight, int width, int height, float sigma)
    {
        Gaussian.CheckPlane(source, width, height, nameof(source));
        Gaussian.CheckPlane(weight, width, height, nameof(weight));
        var scratch = new float[source.Length];
        var den = Gaussian.Blur(weight, width, height, sigma);
        var result = new float[source.Length];
        BlurWithDenominator(source, weight, den, result, width, height, sigma, scratch);
        return result;
    }

    /// <summary>The masked blur of every channel, sharing one blurred weight plane.</summary>
    public static PlanarImage Blur(PlanarImage image, float[] weight, float sigma)
    {
        Gaussian.CheckPlane(weight, image.Width, image.Height, nameof(weight));
        var scratch = new float[image.PixelCount];
        var den = Gaussian.Blur(weight, image.Width, image.Height, sigma);
        var result = image.CreateLike();
        for (var c = 0; c < image.Channels; c++)
            BlurWithDenominator(image[c], weight, den, result[c], image.Width, image.Height, sigma, scratch);
        return result;
    }

    /// <summary>
    /// The masked blur of several planes sharing one weight: the weight is blurred once, and that blurred
    /// weight is handed back as <paramref name="denominator"/> (the share of valid texels round each texel).
    /// Each result is exactly what <see cref="Blur(float[], float[], int, int, float)"/> gives for that plane.
    /// </summary>
    public static float[][] Blur(IReadOnlyList<float[]> sources, float[] weight, int width, int height, float sigma, out float[] denominator)
    {
        Gaussian.CheckPlane(weight, width, height, nameof(weight));
        foreach (var source in sources)
            Gaussian.CheckPlane(source, width, height, nameof(sources));
        var scratch = new float[weight.Length];
        denominator = Gaussian.Blur(weight, width, height, sigma);
        var results = new float[sources.Count][];
        for (var k = 0; k < sources.Count; k++)
        {
            results[k] = new float[weight.Length];
            BlurWithDenominator(sources[k], weight, denominator, results[k], width, height, sigma, scratch);
        }
        return results;
    }

    private static void BlurWithDenominator(float[] source, float[] weight, float[] den, float[] result, int width, int height, float sigma, float[] scratch)
    {
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
                result[i] = weight[i] > 0 ? source[i] * weight[i] : 0f; // NaN or Inf under W = 0 must not leak (NaN·0 = NaN)
        });
        Gaussian.Blur(result, result, width, height, sigma, scratch);
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
                result[i] = den[i] > MinWeight ? result[i] / den[i] : source[i];
        });
    }
}
