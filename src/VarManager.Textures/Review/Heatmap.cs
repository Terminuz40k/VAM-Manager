using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Review;

/// <summary>
/// Difference heatmaps for comparison sheets (docs/phase2/SPEC.md section 11): ΔE for diffuse
/// maps, the angle between normals for normal maps, coloured black (no change) through purple,
/// red and orange to pale yellow (at or above the scale's maximum).
/// </summary>
public static class Heatmap
{
    /// <summary>Per-texel CIE76 ΔE between two sRGB images of the same size.</summary>
    public static float[] DeltaE(PlanarImage before, PlanarImage after)
    {
        if (!before.SameSize(after))
            throw new ArgumentException($"The images differ in size: {before.Width}×{before.Height} and {after.Width}×{after.Height}.", nameof(after));
        var a = ColorSpace.SrgbToLab(ToColour(before));
        var b = ColorSpace.SrgbToLab(ToColour(after));
        var result = new float[a.PixelCount];
        int width = a.Width;
        Parallel.For(0, a.Height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                float dl = a[0][i] - b[0][i], da = a[1][i] - b[1][i], db = a[2][i] - b[2][i];
                result[i] = MathF.Sqrt(dl * dl + da * da + db * db);
            }
        });
        return result;
    }

    /// <summary>Per-texel angle in degrees between two slope images (<see cref="NormalSlopes.AngleDegrees(PlanarImage, PlanarImage)"/>).</summary>
    public static float[] AngleDegrees(PlanarImage beforeSlopes, PlanarImage afterSlopes) =>
        NormalSlopes.AngleDegrees(beforeSlopes, afterSlopes);

    /// <summary>Colours a difference plane: 0 is black, <paramref name="max"/> and above pale yellow. Returns 3-plane sRGB.</summary>
    public static PlanarImage Colorize(float[] values, int width, int height, float max)
    {
        if (values.Length != width * height)
            throw new ArgumentException($"The plane holds {values.Length} values; {width}×{height} needs {width * height}.", nameof(values));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        var image = new PlanarImage(width, height, 3);
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                var (r, g, b) = Color(values[i] / max);
                image[0][i] = r;
                image[1][i] = g;
                image[2][i] = b;
            }
        });
        return image;
    }

    /// <summary>A horizontal colour bar from 0 (left) to 1 (right), for a legend.</summary>
    public static PlanarImage LegendBar(int width, int height)
    {
        var values = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                values[y * width + x] = width == 1 ? 1f : x / (float)(width - 1);
        }
        return Colorize(values, width, height, 1f);
    }

    // Colour stops, sRGB: perceptually rising brightness, so a grey print still reads as a scale.
    private static readonly (float At, float R, float G, float B)[] Stops =
    [
        (0f, 0f, 0f, 0f),
        (0.25f, 0.25f, 0.08f, 0.55f),
        (0.5f, 0.8f, 0.15f, 0.3f),
        (0.75f, 1f, 0.6f, 0f),
        (1f, 1f, 1f, 0.8f),
    ];

    /// <summary>The colour for a value scaled to 0..1 (clamped; NaN counts as the maximum).</summary>
    public static (float R, float G, float B) Color(float t)
    {
        t = float.IsNaN(t) ? 1f : Math.Clamp(t, 0f, 1f);
        for (var s = 1; s < Stops.Length; s++)
        {
            if (t <= Stops[s].At)
            {
                var (a, b) = (Stops[s - 1], Stops[s]);
                var f = (t - a.At) / (b.At - a.At);
                return (a.R + (b.R - a.R) * f, a.G + (b.G - a.G) * f, a.B + (b.B - a.B) * f);
            }
        }
        var last = Stops[^1];
        return (last.R, last.G, last.B);
    }

    /// <summary>A grey image as three equal planes, so ΔE also works on grey maps (gloss, specular).</summary>
    private static PlanarImage ToColour(PlanarImage image) =>
        image.Channels >= 3 ? image : PlanarImage.FromPlanes(image.Width, image.Height, image[0], image[0], image[0]);
}
