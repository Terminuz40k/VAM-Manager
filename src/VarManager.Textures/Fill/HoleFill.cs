namespace VarManager.Textures.Fill;

/// <summary>
/// A smooth fill of the unknown texels of one plane from the known ones. PatchMatch uses it to seed
/// the hole of the guide at its coarsest level, where any smooth guess will do.
/// </summary>
public interface IHoleFill
{
    /// <summary>
    /// A new plane: known texels copied unchanged, unknown texels filled. Must be deterministic.
    /// When no texel is known the plane comes back unchanged.
    /// </summary>
    float[] Fill(float[] plane, bool[] known, int width, int height);
}

/// <summary>
/// Push-pull fill (Gortler et al. 1996, "The Lumigraph"): average the known texels down a pyramid
/// of 2×2 blocks, then pull the coarse averages back up with bilinear interpolation into the
/// texels that had no (or partial) coverage. O(texels), smooth, no iterations, and it never leaves
/// a texel unfilled. Good enough to seed PatchMatch; the base layer uses the membrane solution of
/// <see cref="HarmonicFill"/> instead.
/// </summary>
public sealed class PushPullFill : IHoleFill
{
    public static readonly PushPullFill Instance = new();

    public float[] Fill(float[] plane, bool[] known, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (plane.Length != width * height || known.Length != width * height)
            throw new ArgumentException($"The plane and mask must hold {width}×{height} values.");

        // Level 0: premultiplied value and coverage.
        var values = new List<float[]>();
        var weights = new List<float[]>();
        var sizes = new List<(int W, int H)>();
        var v0 = new float[plane.Length];
        var w0 = new float[plane.Length];
        var any = false;
        for (var i = 0; i < plane.Length; i++)
        {
            if (known[i])
            {
                v0[i] = plane[i];
                w0[i] = 1f;
                any = true;
            }
        }
        if (!any)
            return (float[])plane.Clone();
        values.Add(v0);
        weights.Add(w0);
        sizes.Add((width, height));

        // Push: each coarse texel is the coverage-weighted mean of its children, with coverage
        // min(1, summed child coverage), so one fully known child is enough to be "known".
        while (sizes[^1].W > 1 || sizes[^1].H > 1)
        {
            var (fw, fh) = sizes[^1];
            int cw = (fw + 1) / 2, ch = (fh + 1) / 2;
            float[] fv = values[^1], fwt = weights[^1];
            var cv = new float[cw * ch];
            var cwt = new float[cw * ch];
            Parallel.For(0, ch, cy =>
            {
                for (var cx = 0; cx < cw; cx++)
                {
                    float sum = 0, wsum = 0;
                    for (var j = 0; j < 2; j++)
                    {
                        var y = 2 * cy + j;
                        if (y >= fh)
                            break;
                        for (var i = 0; i < 2; i++)
                        {
                            var x = 2 * cx + i;
                            if (x >= fw)
                                break;
                            var w = fwt[y * fw + x];
                            sum += w * fv[y * fw + x];
                            wsum += w;
                        }
                    }
                    var c = cy * cw + cx;
                    cv[c] = wsum > 0 ? sum / wsum : 0f;
                    cwt[c] = Math.Min(1f, wsum);
                }
            });
            values.Add(cv);
            weights.Add(cwt);
            sizes.Add((cw, ch));
        }

        // Pull: blend each level's own value with the interpolated coarser one by its coverage.
        for (var level = sizes.Count - 2; level >= 0; level--)
        {
            var (fw, fh) = sizes[level];
            var (cw, ch) = sizes[level + 1];
            float[] fv = values[level], fwt = weights[level], cv = values[level + 1];
            Parallel.For(0, fh, y =>
            {
                for (var x = 0; x < fw; x++)
                {
                    var i = y * fw + x;
                    var w = fwt[i];
                    if (w >= 1f)
                        continue;
                    var up = Bilinear(cv, cw, ch, (x + 0.5f) / 2f - 0.5f, (y + 0.5f) / 2f - 0.5f);
                    fv[i] = w * fv[i] + (1f - w) * up;
                    fwt[i] = 1f;
                }
            });
        }

        var result = (float[])plane.Clone();
        var filled = values[0];
        for (var i = 0; i < result.Length; i++)
        {
            if (!known[i])
                result[i] = filled[i];
        }
        return result;
    }

    private static float Bilinear(float[] plane, int width, int height, float x, float y)
    {
        x = Math.Clamp(x, 0, width - 1);
        y = Math.Clamp(y, 0, height - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
        float fx = x - x0, fy = y - y0;
        var top = plane[y0 * width + x0] * (1 - fx) + plane[y0 * width + x1] * fx;
        var bottom = plane[y1 * width + x0] * (1 - fx) + plane[y1 * width + x1] * fx;
        return top * (1 - fy) + bottom * fy;
    }
}
