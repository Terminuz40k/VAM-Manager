using VarManager.Textures.Imaging;

namespace VarManager.Textures.Converter;

/// <summary>
/// Bicubic image sampling for the converter (docs/phase2/SPEC.md 15.7, 15.8): the Keys cubic with
/// a = −0.75 over a 4 × 4 neighbourhood, texel centres at half-integer positions, and mirrored
/// edges (edge texel repeated: <c>cba|abc</c>), as OpenCV's INTER_CUBIC with BORDER_REFLECT that the
/// prototype used. Unlike OpenCV, positions are not rounded to 1/32 texel. Computed in float32/double
/// per texel, so the result is the same on every run.
/// </summary>
public static class Bicubic
{
    /// <summary>The cubic's sharpness parameter (OpenCV's value).</summary>
    public const double A = -0.75;

    /// <summary>
    /// The value of <paramref name="plane"/> (width × height) at texel position (x, y), where
    /// (0, 0) is the centre of the top-left texel.
    /// </summary>
    public static float Sample(float[] plane, int width, int height, double x, double y)
    {
        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        Span<double> wx = stackalloc double[4];
        Span<double> wy = stackalloc double[4];
        Weights(x - ix, wx);
        Weights(y - iy, wy);
        Span<int> cols = stackalloc int[4];
        for (var k = 0; k < 4; k++)
            cols[k] = Reflect(ix - 1 + k, width);
        double sum = 0;
        for (var j = 0; j < 4; j++)
        {
            var row = Reflect(iy - 1 + j, height) * width;
            double line = 0;
            for (var k = 0; k < 4; k++)
                line += plane[row + cols[k]] * wx[k];
            sum += line * wy[j];
        }
        return (float)sum;
    }

    /// <summary>The four tap weights for a fractional offset <paramref name="t"/> in [0, 1).</summary>
    public static void Weights(double t, Span<double> w)
    {
        w[0] = Far(1 + t);
        w[1] = Near(t);
        w[2] = Near(1 - t);
        w[3] = 1 - w[0] - w[1] - w[2]; // = Far(2 - t); exact sum of 1
    }

    private static double Near(double t) => ((A + 2) * t - (A + 3)) * t * t + 1;

    private static double Far(double t) => ((A * t - 5 * A) * t + 8 * A) * t - 4 * A;

    /// <summary>Mirrored index with the edge texel repeated (OpenCV BORDER_REFLECT), clamped for tiny images.</summary>
    internal static int Reflect(int i, int n)
    {
        if (n == 1)
            return 0;
        while ((uint)i >= (uint)n)
            i = i < 0 ? -i - 1 : 2 * n - i - 1;
        return i;
    }

    /// <summary>
    /// Samples every channel of <paramref name="image"/> at the UV point (u, v), where v = 1 is the
    /// top row: texel position x = u·width − 0.5, y = (1 − v)·height − 0.5.
    /// </summary>
    public static void SampleUv(PlanarImage image, double u, double v, Span<float> result)
    {
        var x = u * image.Width - 0.5;
        var y = (1 - v) * image.Height - 0.5;
        for (var c = 0; c < result.Length; c++)
            result[c] = Sample(image[Math.Min(c, image.Channels - 1)], image.Width, image.Height, x, y);
    }
}
