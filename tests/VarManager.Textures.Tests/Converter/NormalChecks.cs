using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Tests.Converter;

/// <summary>Measurements for the T11-6 checks on converted normal maps (shared by the synthetic and real-file tests).</summary>
internal static class NormalChecks
{
    /// <summary>A normal map (0..1, VaM's convention unless given) of slopes p = k·∂h/∂u, q = k·∂h/∂v of a height function over the map's UV.</summary>
    public static PlanarImage FromHeight(int size, Func<double, double, double> height, double k, NormalConvention convention = NormalDefaults.VaM)
    {
        var slopes = new PlanarImage(size, size, 2);
        const double e = 1e-4;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                double u = (x + 0.5) / size, v = 1 - (y + 0.5) / size;
                slopes[0][y * size + x] = (float)(k * (height(u + e, v) - height(u - e, v)) / (2 * e));
                slopes[1][y * size + x] = (float)(k * (height(u, v + e) - height(u, v - e)) / (2 * e));
            }
        }
        return NormalSlopes.Encode(slopes, convention);
    }

    /// <summary>A grey image of a height function over the map's UV.</summary>
    public static PlanarImage Grey(int size, Func<double, double, double> height)
    {
        var image = new PlanarImage(size, size, 1);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
                image[0][y * size + x] = (float)height((x + 0.5) / size, 1 - (y + 0.5) / size);
        }
        return image;
    }

    /// <summary>
    /// The angle in degrees between the in-plane directions of two slope fields at texel i (the way
    /// the surface tilts), or NaN where either barely tilts (less than <paramref name="minSlope"/>).
    /// </summary>
    public static double DirectionError(PlanarImage a, PlanarImage b, int i, double minSlope = 1e-3)
    {
        double ap = a[0][i], aq = a[1][i], bp = b[0][i], bq = b[1][i];
        double la = Math.Sqrt(ap * ap + aq * aq), lb = Math.Sqrt(bp * bp + bq * bq);
        if (la < minSlope || lb < minSlope)
            return double.NaN;
        var cos = Math.Clamp((ap * bp + aq * bq) / (la * lb), -1, 1);
        return Math.Acos(cos) * 180 / Math.PI;
    }

    /// <summary>The 5-point Laplacian of a plane (0 at the border).</summary>
    public static float[] Laplacian(float[] plane, int n)
    {
        var result = new float[plane.Length];
        for (var y = 1; y < n - 1; y++)
        {
            for (var x = 1; x < n - 1; x++)
            {
                var i = y * n + x;
                result[i] = plane[i - 1] + plane[i + 1] + plane[i - n] + plane[i + n] - 4 * plane[i];
            }
        }
        return result;
    }

    /// <summary>
    /// The offset (dx, dy) within ±<paramref name="radius"/> at which <paramref name="b"/> shifted
    /// correlates best with <paramref name="a"/> (normalised cross-correlation over the texels
    /// <paramref name="mask"/> keeps, both shifted positions inside it), and that correlation.
    /// Taken by absolute value, so a feature that is dark in one and raised in the other still counts.
    /// </summary>
    public static (int Dx, int Dy, double Correlation, double AtZero) PeakOffset(float[] a, float[] b, int n, Func<int, bool> mask, int radius = 3)
    {
        var best = (Dx: 0, Dy: 0, Correlation: double.NegativeInfinity);
        double atZero = 0;
        for (var dy = -radius; dy <= radius; dy++)
        {
            for (var dx = -radius; dx <= radius; dx++)
            {
                double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
                long count = 0;
                for (var y = radius; y < n - radius; y++)
                {
                    for (var x = radius; x < n - radius; x++)
                    {
                        var i = y * n + x;
                        var j = (y + dy) * n + x + dx;
                        if (!mask(i) || !mask(j))
                            continue;
                        double va = a[i], vb = b[j];
                        sa += va;
                        sb += vb;
                        saa += va * va;
                        sbb += vb * vb;
                        sab += va * vb;
                        count++;
                    }
                }
                if (count < 16)
                    continue;
                var cov = sab / count - sa / count * (sb / count);
                var den = Math.Sqrt(Math.Max(1e-30, (saa / count - Math.Pow(sa / count, 2)) * (sbb / count - Math.Pow(sb / count, 2))));
                var corr = Math.Abs(cov / den);
                if (dx == 0 && dy == 0)
                    atZero = corr;
                if (corr > best.Correlation)
                    best = (dx, dy, corr);
            }
        }
        return (best.Dx, best.Dy, best.Correlation, atZero);
    }
}
