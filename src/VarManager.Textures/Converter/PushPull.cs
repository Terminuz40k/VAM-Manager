using VarManager.Textures.Imaging;

namespace VarManager.Textures.Converter;

/// <summary>
/// Push-pull fill (docs/phase2/SPEC.md 15.8): every texel outside a known mask gets a smooth
/// continuation of the known texels around it, however far away they are. A port of the
/// prototype's <c>pushpull</c>: a pyramid of known-weighted averages is built by area
/// downsampling, then pulled back up with bilinear upsampling, each level blending its own known
/// average (weight clamped at 4 × coverage) over the coarser fill. Known texels are never written.
/// </summary>
/// <remarks>
/// Every step is a fixed per-texel formula over the level below or above, so the result is the
/// same whatever the thread timing. Used to pad source maps inside their islands before sampling
/// (gutter colour must not bleed in at source seams) and to finish the output gutter.
/// </remarks>
public static class PushPull
{
    /// <summary>Fills the texels of <paramref name="image"/> where <paramref name="known"/> is false, in every channel.</summary>
    public static void Fill(PlanarImage image, bool[] known)
    {
        if (known.Length != image.PixelCount)
            throw new ArgumentException($"The mask holds {known.Length} values; the image has {image.PixelCount}.", nameof(known));
        var any = false;
        var all = true;
        foreach (var k in known)
        {
            any |= k;
            all &= k;
        }
        if (all || !any)
            return;

        int w = image.Width, h = image.Height;
        var weight = new float[known.Length];
        for (var i = 0; i < weight.Length; i++)
            weight[i] = known[i] ? 1f : 0f;
        foreach (var plane in image.Planes)
        {
            // Level 0: colour premultiplied by the weight.
            var colour = new float[plane.Length];
            for (var i = 0; i < colour.Length; i++)
                colour[i] = known[i] ? plane[i] : 0f;
            var fill = FillPlane(colour, weight, w, h);
            Parallel.For(0, h, y =>
            {
                for (int i = y * w, end = i + w; i < end; i++)
                {
                    if (!known[i])
                        plane[i] = fill[i];
                }
            });
        }
    }

    private static float[] FillPlane(float[] colour, float[] weight, int w, int h)
    {
        var levels = new List<(float[] C, float[] W, int Width, int Height)> { (colour, weight, w, h) };
        // Down to 1 x 1 (the prototype stopped when one side reached 1, so a top texel with no
        // known texel under it filled with 0); the top is then the mean of every known texel.
        while (levels[^1].Width > 1 || levels[^1].Height > 1)
        {
            var (c, ww, lw, lh) = levels[^1];
            int nw = Math.Max(1, lw / 2), nh = Math.Max(1, lh / 2);
            levels.Add((AreaResize(c, lw, lh, nw, nh), AreaResize(ww, lw, lh, nw, nh), nw, nh));
        }

        var top = levels[^1];
        var fill = new float[top.C.Length];
        for (var i = 0; i < fill.Length; i++)
            fill[i] = top.C[i] / Math.Max(top.W[i], 1e-6f);
        int fw = top.Width, fh = top.Height;
        for (var l = levels.Count - 2; l >= 0; l--)
        {
            var (c, ww, lw, lh) = levels[l];
            var up = BilinearResize(fill, fw, fh, lw, lh);
            Parallel.For(0, lh, y =>
            {
                for (int i = y * lw, end = i + lw; i < end; i++)
                {
                    var known = c[i] / Math.Max(ww[i], 1e-6f);
                    var a = Math.Clamp(ww[i] * 4f, 0f, 1f);
                    up[i] = known * a + up[i] * (1f - a);
                }
            });
            fill = up;
            fw = lw;
            fh = lh;
        }
        return fill;
    }

    /// <summary>Area-average resize to a smaller size (each target texel averages the source area it covers).</summary>
    internal static float[] AreaResize(float[] src, int sw, int sh, int dw, int dh)
    {
        var wx = AreaWeights(sw, dw);
        var wy = AreaWeights(sh, dh);
        var rows = new float[dw * sh];
        Parallel.For(0, sh, y =>
        {
            for (var x = 0; x < dw; x++)
            {
                double sum = 0;
                foreach (var (i, wt) in wx[x])
                    sum += src[y * sw + i] * wt;
                rows[y * dw + x] = (float)sum;
            }
        });
        var dst = new float[dw * dh];
        Parallel.For(0, dh, y =>
        {
            for (var x = 0; x < dw; x++)
            {
                double sum = 0;
                foreach (var (i, wt) in wy[y])
                    sum += rows[i * dw + x] * wt;
                dst[y * dw + x] = (float)sum;
            }
        });
        return dst;
    }

    private static (int Index, double Weight)[][] AreaWeights(int src, int dst)
    {
        var scale = (double)src / dst;
        var result = new (int, double)[dst][];
        for (var d = 0; d < dst; d++)
        {
            double start = d * scale, end = (d + 1) * scale;
            var list = new List<(int, double)>();
            for (var s = (int)Math.Floor(start); s < Math.Min(src, (int)Math.Ceiling(end)); s++)
            {
                var overlap = Math.Min(end, s + 1) - Math.Max(start, s);
                if (overlap > 1e-12)
                    list.Add((s, overlap / scale));
            }
            result[d] = list.ToArray();
        }
        return result;
    }

    /// <summary>Bilinear resize with half-texel centres and clamped edges (as OpenCV's INTER_LINEAR).</summary>
    internal static float[] BilinearResize(float[] src, int sw, int sh, int dw, int dh)
    {
        var (x0, x1, fx) = LinearTaps(sw, dw);
        var (y0, y1, fy) = LinearTaps(sh, dh);
        var dst = new float[dw * dh];
        Parallel.For(0, dh, y =>
        {
            int r0 = y0[y] * sw, r1 = y1[y] * sw;
            var ty = fy[y];
            for (var x = 0; x < dw; x++)
            {
                var tx = fx[x];
                var top = src[r0 + x0[x]] * (1 - tx) + src[r0 + x1[x]] * tx;
                var bottom = src[r1 + x0[x]] * (1 - tx) + src[r1 + x1[x]] * tx;
                dst[y * dw + x] = top * (1 - ty) + bottom * ty;
            }
        });
        return dst;
    }

    private static (int[] I0, int[] I1, float[] F) LinearTaps(int src, int dst)
    {
        var i0 = new int[dst];
        var i1 = new int[dst];
        var f = new float[dst];
        var scale = (double)src / dst;
        for (var d = 0; d < dst; d++)
        {
            var s = (d + 0.5) * scale - 0.5;
            var i = (int)Math.Floor(s);
            var t = s - i;
            if (i < 0)
            {
                i = 0;
                t = 0;
            }
            if (i >= src - 1)
            {
                i = src - 1;
                t = 0;
            }
            i0[d] = i;
            i1[d] = Math.Min(src - 1, i + 1);
            f[d] = (float)t;
        }
        return (i0, i1, f);
    }
}
