using VarManager.Textures.Color;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests;

/// <summary>
/// T4-5 measures, written here from scratch (their own CIELAB conversion, box high-pass, slope
/// decode and correlation), never from the layers' own planes.
/// </summary>
internal static class BrowStrandLayerMeasures
{
    /// <summary>CIELAB L* per texel through <see cref="ColorSpace.SrgbToLab(double, double, double)"/>.</summary>
    public static float[] Lightness(PlanarImage srgb)
    {
        var result = new float[srgb.PixelCount];
        var grey = srgb.Channels < 3;
        Parallel.For(0, result.Length, i =>
        {
            var lab = grey ? ColorSpace.SrgbToLab(srgb[0][i], srgb[0][i], srgb[0][i]) : ColorSpace.SrgbToLab(srgb[0][i], srgb[1][i], srgb[2][i]);
            result[i] = (float)lab.L;
        });
        return result;
    }

    /// <summary>Painted darkness detail: the box mean of L* (radius <paramref name="boxRadius"/>) minus L* (positive = darker than round it).</summary>
    public static float[] Darkness(PlanarImage srgb, int boxRadius)
    {
        var l = Lightness(srgb);
        var mean = BrowRemovalMeasures.BoxBlur(l, srgb.Width, srgb.Height, boxRadius);
        for (var i = 0; i < l.Length; i++)
            l[i] = mean[i] - l[i];
        return l;
    }

    /// <summary>
    /// How well the relief <paramref name="after"/> adds over <paramref name="before"/> lines up with
    /// <paramref name="darkness"/>: the normalized inner product of the added slopes (∂h/∂x, ∂h/∂y)
    /// with the darkness gradient over <paramref name="area"/>, Σ s·g / √(Σ|s|² Σ|g|²). 1 means the
    /// added height is the darkness up to scale; 0 means unrelated.
    /// </summary>
    public static double ReliefCorrelation(PlanarImage before, PlanarImage after, float[] darkness, bool[] area)
    {
        int n = before.Width, h = before.Height;
        var (bx, by) = BrowStrandTests.ImageSlopes(before);
        var (ax, ay) = BrowStrandTests.ImageSlopes(after);
        double sg = 0, ss = 0, gg = 0;
        for (var y = 1; y < h - 1; y++)
        {
            for (var x = 1; x < n - 1; x++)
            {
                var i = y * n + x;
                if (!area[i])
                    continue;
                double sx = ax[i] - bx[i], sy = ay[i] - by[i];
                double gx = 0.5 * (darkness[i + 1] - darkness[i - 1]), gy = 0.5 * (darkness[i + n] - darkness[i - n]);
                sg += sx * gx + sy * gy;
                ss += sx * sx + sy * sy;
                gg += gx * gx + gy * gy;
            }
        }
        return ss > 0 && gg > 0 ? sg / Math.Sqrt(ss * gg) : 0;
    }

    /// <summary>Texels whose bytes differ between two images of the same size (any channel), as a mask.</summary>
    public static bool[] Changed(PlanarImage a, PlanarImage b)
    {
        var result = new bool[a.PixelCount];
        for (var c = 0; c < a.Channels; c++)
        {
            for (var i = 0; i < result.Length; i++)
                result[i] |= a[c][i] != b[c][i];
        }
        return result;
    }
}
