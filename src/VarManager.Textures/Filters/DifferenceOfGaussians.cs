namespace VarManager.Textures.Filters;

/// <summary>
/// Difference of Gaussians: blur(I, σ1) − blur(I, σ2), a band-pass for blob detection
/// (docs/phase2/SPEC.md 8.2). With σ1 &lt; σ2 a dark blob on light skin gives a negative response
/// at its centre. With a weight plane both blurs are masked (<see cref="MaskedGaussian"/>).
/// </summary>
public static class DifferenceOfGaussians
{
    public static float[] Compute(float[] plane, int width, int height, float sigma1, float sigma2, float[]? weight = null)
    {
        Gaussian.CheckPlane(plane, width, height, nameof(plane));
        var a = weight is null ? Gaussian.Blur(plane, width, height, sigma1) : MaskedGaussian.Blur(plane, weight, width, height, sigma1);
        var b = weight is null ? Gaussian.Blur(plane, width, height, sigma2) : MaskedGaussian.Blur(plane, weight, width, height, sigma2);
        return FrequencySeparation.Subtract(a, b, width, height);
    }
}
