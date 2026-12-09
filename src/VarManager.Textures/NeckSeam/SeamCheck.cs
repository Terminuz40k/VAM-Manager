using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.NeckSeam;

/// <summary>The step across one seam, before and after an edit, over the samples looked at.</summary>
/// <param name="Label">The seam's label in the seam table.</param>
/// <param name="Samples">Samples measured (those within reach of the edit).</param>
/// <param name="MeanBefore">Mean step before (ΔE76 for colour maps).</param>
/// <param name="MeanAfter">Mean step after.</param>
/// <param name="MaxAdded">The largest per-sample increase (after − before), 0 when none got worse.</param>
public sealed record SeamStepChange(string Label, int Samples, double MeanBefore, double MeanAfter, double MaxAdded)
{
    /// <summary>Mean after − mean before: positive when the edit made the seam worse.</summary>
    public double MeanAdded => MeanAfter - MeanBefore;
}

/// <summary>
/// Measures colour steps across seams from the texels themselves (docs/phase2/SPEC.md 6.3, 7.4):
/// for each seam sample, the mean of the first <c>depth</c> texels inward from the sample on each
/// side's tile (bilinear, along <see cref="SeamPlacement.InwardX"/>), converted to Lab, and the
/// CIE76 ΔE between the two sides. Independent of how an edit computed its correction, so it can
/// check any edit, and any seam: across tiles or a UV cut inside one tile.
/// </summary>
public static class SeamCheck
{
    /// <summary>
    /// Per sample: ΔE76 between side A on <paramref name="imageA"/> and side B on <paramref name="imageB"/>.
    /// Grey images count as R = G = B.
    /// </summary>
    public static float[] DeltaE(SeamPlacement a, PlanarImage imageA, SeamPlacement b, PlanarImage imageB, int depth)
    {
        if (a.SampleCount != b.SampleCount)
            throw new ArgumentException("The two placements hold different sample lists.", nameof(b));
        var n = a.SampleCount;
        var result = new float[n];
        if (n == 0)
            return result;
        var labA = SideLab(a, imageA, depth);
        var labB = SideLab(b, imageB, depth);
        for (var k = 0; k < n; k++)
            result[k] = (float)ColorSpace.DeltaE76(labA[k], labB[k]);
        return result;
    }

    /// <summary>
    /// Per sample of <paramref name="side"/>: the Lab colour of <paramref name="depth"/> texels inward
    /// on <paramref name="image"/>, after skipping the first <paramref name="skip"/> (their mean in
    /// sRGB, then converted). With no skip, one side of
    /// <see cref="DeltaE(SeamPlacement, PlanarImage, SeamPlacement, PlanarImage, int)"/>, for a caller
    /// that sees the two sides' tiles at different times (one tile in memory at a time). A skip keeps
    /// the bilinear read off the gutter of an image that isn't padded.
    /// </summary>
    public static Lab[] SideLab(SeamPlacement side, PlanarImage image, int depth, int skip = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        var n = side.SampleCount;
        if (n == 0)
            return [];
        var strip = SeamStrip.Extract(image, side, Enumerable.Range(0, n).ToArray(), depth + skip, seamAtBottom: false);
        if (skip > 0)
        {
            var kept = new PlanarImage(n, depth, strip.Channels);
            for (var c = 0; c < strip.Channels; c++)
                Array.Copy(strip[c], skip * n, kept[c], 0, depth * n);
            strip = kept;
        }
        return Lab(strip);
    }

    /// <summary>
    /// Per sample of one seam of <paramref name="table"/>: the step between the images of its two
    /// tiles (the same image twice for a seam inside one tile). <paramref name="images"/> maps a
    /// tile name to (its UV maps, its image).
    /// </summary>
    public static float[] DeltaE(SeamTable table, Seam seam, IReadOnlyList<int> samples, Func<string, (UvTileMaps Maps, PlanarImage Image)> images, int depth)
    {
        var (mapsA, imageA) = images(table.TileNames[seam.TileA]);
        var (mapsB, imageB) = images(table.TileNames[seam.TileB]);
        return DeltaE(SeamPlacement.Build(mapsA, table, samples, sideA: true), imageA,
            SeamPlacement.Build(mapsB, table, samples, sideA: false), imageB, depth);
    }

    /// <summary>The mean of the finite values where <paramref name="include"/> is true (all when null); NaN when none.</summary>
    public static double Mean(float[] values, bool[]? include = null)
    {
        double sum = 0;
        var count = 0;
        for (var k = 0; k < values.Length; k++)
        {
            if ((include is not null && !include[k]) || !float.IsFinite(values[k]))
                continue;
            sum += values[k];
            count++;
        }
        return count == 0 ? double.NaN : sum / count;
    }

    /// <summary>The default measuring depth: 4 texels × s, at least 1.</summary>
    public static int DefaultDepth(int width) => Math.Max(1, (int)MathF.Round(4 * width / 4096f));

    private static Lab[] Lab(PlanarImage strip)
    {
        var n = strip.Width;
        var result = new Lab[n];
        var colour = strip.Channels >= 3;
        for (var k = 0; k < n; k++)
        {
            double r = 0, g = 0, b = 0;
            for (var row = 0; row < strip.Height; row++)
            {
                var i = row * n + k;
                r += strip[0][i];
                g += strip[colour ? 1 : 0][i];
                b += strip[colour ? 2 : 0][i];
            }
            result[k] = ColorSpace.SrgbToLab(r / strip.Height, g / strip.Height, b / strip.Height);
        }
        return result;
    }
}
