using VarManager.Textures.Imaging;

namespace VarManager.Textures.Filters;

/// <summary>A base (low-frequency) and detail (high-frequency) split of an image; base + detail gives it back.</summary>
public sealed class FrequencyLayers(PlanarImage baseLayer, PlanarImage detail)
{
    public PlanarImage Base { get; } = baseLayer;

    public PlanarImage Detail { get; } = detail;
}

/// <summary>
/// Frequency separation (docs/phase2/SPEC.md 5.1): base = maskedBlur(I, σ), detail = I − base.
/// Edits work on one layer (tone on the base, texture on the detail) and then recombine. Which
/// space the channels are in (Lab, linear grey, normal slopes) is the caller's choice.
/// Split then recombine gives the image back only to about 1e-6, not bit-identically: callers copy
/// texels outside the edit mask from the source (texture rule 3), never from a recombined layer.
/// </summary>
public static class FrequencySeparation
{
    /// <summary>Splits one plane. With no <paramref name="weight"/> every texel is valid (a plain Gaussian).</summary>
    public static (float[] Base, float[] Detail) Split(float[] plane, float[]? weight, int width, int height, float sigma)
    {
        var baseLayer = weight is null
            ? Gaussian.Blur(plane, width, height, sigma)
            : MaskedGaussian.Blur(plane, weight, width, height, sigma);
        return (baseLayer, Subtract(plane, baseLayer, width, height));
    }

    /// <summary>Splits every channel of <paramref name="image"/>.</summary>
    public static FrequencyLayers Split(PlanarImage image, float[]? weight, float sigma)
    {
        PlanarImage baseLayer;
        if (weight is null)
        {
            baseLayer = image.CreateLike();
            var scratch = new float[image.PixelCount];
            for (var c = 0; c < image.Channels; c++)
                Gaussian.Blur(image[c], baseLayer[c], image.Width, image.Height, sigma, scratch);
        }
        else
        {
            baseLayer = MaskedGaussian.Blur(image, weight, sigma);
        }
        var detail = image.CreateLike();
        for (var c = 0; c < image.Channels; c++)
            Subtract(image[c], baseLayer[c], detail[c], image.Width, image.Height);
        return new FrequencyLayers(baseLayer, detail);
    }

    /// <summary>base + detail, per texel.</summary>
    public static float[] Recombine(float[] baseLayer, float[] detail, int width, int height)
    {
        Gaussian.CheckPlane(baseLayer, width, height, nameof(baseLayer));
        Gaussian.CheckPlane(detail, width, height, nameof(detail));
        var result = new float[baseLayer.Length];
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
                result[i] = baseLayer[i] + detail[i];
        });
        return result;
    }

    /// <summary>base + detail for every channel.</summary>
    public static PlanarImage Recombine(FrequencyLayers layers)
    {
        var (b, d) = (layers.Base, layers.Detail);
        if (!b.SameSize(d) || b.Channels != d.Channels)
            throw new ArgumentException("Base and detail differ in size or channel count.", nameof(layers));
        var planes = new float[b.Channels][];
        for (var c = 0; c < b.Channels; c++)
            planes[c] = Recombine(b[c], d[c], b.Width, b.Height);
        return PlanarImage.FromPlanes(b.Width, b.Height, planes);
    }

    internal static float[] Subtract(float[] a, float[] b, int width, int height)
    {
        var result = new float[a.Length];
        Subtract(a, b, result, width, height);
        return result;
    }

    private static void Subtract(float[] a, float[] b, float[] result, int width, int height) =>
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
                result[i] = a[i] - b[i];
        });
}
