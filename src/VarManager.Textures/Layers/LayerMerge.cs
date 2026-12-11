using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Layers;

/// <summary>
/// T11-16: several RGBA layers on the face layout (a lip detail map, a make-up detail map, a decal…)
/// composited into one layer, so VaM gets one face Detail map instead of a stack.
/// </summary>
/// <remarks>
/// <para><b>Formula.</b> Straight (not premultiplied) alpha, the layers taken bottom first. Each layer
/// <c>(c, a)</c> goes over what is below it, <c>(C, A)</c>, with Porter-Duff "over":</para>
/// <code>
/// A' = a + A·(1 − a)
/// C' = (a·c + A·(1 − a)·C) / A'      (when A' &gt; 0)
/// </code>
/// <para>starting from <c>A = 0</c>. The result is straight alpha again, so the merged layer over any
/// image gives what stacking the layers over it one by one gives: <c>A'·C' + (1 − A')·B</c> equals
/// <c>a·c + (1 − a)·(A·C + (1 − A)·B)</c>. A layer with alpha 0 leaves the texel as it was, one with
/// alpha 1 replaces it, bit for bit (both are taken as exact cases, not through the division).</para>
/// <para><b>No halo.</b> Where the merged alpha is 0 the colour carries no weight, but VaM's bilinear
/// filter and mipmaps still mix it into the texels next to the edge. So it is not left black: it is
/// filled from the texels around it that have alpha (push-pull), like the make-up detail map (T11-14).
/// The alpha needs no padding of its own: each input's alpha is already carried into the gutter by the
/// tool that made it (texture rule 4), and "over" keeps that, since the merged alpha is at least each
/// input's alpha.</para>
/// <para>Every step is a fixed per-texel formula or the deterministic push-pull, in float32.</para>
/// </remarks>
public static class LayerMerge
{
    /// <summary>
    /// <paramref name="image"/> as a 4-plane RGBA layer: RGBA as it is, RGB with alpha 1, grey as RGB
    /// with alpha 1. Other channel counts are refused.
    /// </summary>
    public static PlanarImage ToRgba(PlanarImage image)
    {
        int w = image.Width, h = image.Height, n = image.PixelCount;
        switch (image.Channels)
        {
            case 4:
                return image;
            case 3:
            {
                var alpha = new float[n];
                Array.Fill(alpha, 1f);
                return PlanarImage.FromPlanes(w, h, image[0], image[1], image[2], alpha);
            }
            case 1:
            {
                var alpha = new float[n];
                Array.Fill(alpha, 1f);
                return PlanarImage.FromPlanes(w, h, image[0], (float[])image[0].Clone(), (float[])image[0].Clone(), alpha);
            }
            default:
                throw new ArgumentException($"A layer has 1, 3 or 4 channels, not {image.Channels}.", nameof(image));
        }
    }

    /// <summary>
    /// The layers (RGBA, straight alpha, the same size), bottom first, composited into one RGBA layer
    /// (see the remarks for the formula). Colour under merged alpha 0 is filled from around it; when
    /// no texel has alpha, it is the top layer's colour.
    /// </summary>
    public static PlanarImage Composite(IReadOnlyList<PlanarImage> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        if (layers.Count == 0)
            throw new ArgumentException("There is no layer to merge.", nameof(layers));
        var first = layers[0];
        foreach (var layer in layers)
        {
            if (layer.Channels != 4)
                throw new ArgumentException("Every layer needs 4 channels (RGBA); convert with ToRgba first.", nameof(layers));
            if (!layer.SameSize(first))
                throw new ArgumentException("The layers differ in size; resample them to one size first.", nameof(layers));
        }

        int w = first.Width, h = first.Height, n = first.PixelCount;
        var result = new PlanarImage(w, h, 4);
        float[] r = result[0], g = result[1], b = result[2], alpha = result[3];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                float accR = 0f, accG = 0f, accB = 0f, accA = 0f;
                foreach (var layer in layers)
                {
                    var a = Math.Clamp(layer[3][i], 0f, 1f);
                    if (!(a > 0f))
                        continue; // transparent: the texel stays as it was
                    if (a >= 1f || !(accA > 0f))
                    {
                        // Opaque, or nothing below yet: the layer's own colour, exactly.
                        accR = layer[0][i];
                        accG = layer[1][i];
                        accB = layer[2][i];
                        accA = a >= 1f ? 1f : a;
                        continue;
                    }
                    var below = accA * (1f - a);
                    var outA = a + below;
                    accR = (a * layer[0][i] + below * accR) / outA;
                    accG = (a * layer[1][i] + below * accG) / outA;
                    accB = (a * layer[2][i] + below * accB) / outA;
                    accA = outA;
                }
                r[i] = accR;
                g[i] = accG;
                b[i] = accB;
                alpha[i] = accA;
            }
        });

        var known = new bool[n];
        var any = false;
        for (var i = 0; i < n; i++)
        {
            known[i] = alpha[i] > 0f;
            any |= known[i];
        }
        var colour = PlanarImage.FromPlanes(w, h, r, g, b);
        if (any)
        {
            PushPull.Fill(colour, known);
        }
        else
        {
            var top = layers[^1];
            for (var c = 0; c < 3; c++)
                Array.Copy(top[c], colour[c], n);
        }
        return result;
    }

    /// <summary>
    /// <paramref name="layer"/> (RGBA, straight alpha) resampled to <paramref name="width"/> × <paramref name="height"/>:
    /// area average when shrinking, bilinear when enlarging, on premultiplied colour so transparent
    /// texels bring no colour into the visible ones. Where the resampled alpha is 0, the colour is the
    /// straight colour resampled (the input's own padding carried along).
    /// </summary>
    public static PlanarImage Resample(PlanarImage layer, int width, int height)
    {
        if (layer.Channels != 4)
            throw new ArgumentException("The layer needs 4 channels (RGBA).", nameof(layer));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        int sw = layer.Width, sh = layer.Height;
        if (sw == width && sh == height)
            return layer;
        var shrink = width <= sw && height <= sh;
        float[] Resize(float[] plane) => shrink
            ? PushPull.AreaResize(plane, sw, sh, width, height)
            : PushPull.BilinearResize(plane, sw, sh, width, height);

        var a = layer[3];
        var alpha = Resize(a);
        var planes = new float[4][];
        for (var c = 0; c < 3; c++)
        {
            var src = layer[c];
            var premultiplied = new float[src.Length];
            for (var i = 0; i < src.Length; i++)
                premultiplied[i] = src[i] * a[i];
            var p = Resize(premultiplied);
            var straight = Resize(src);
            var dst = new float[width * height];
            for (var i = 0; i < dst.Length; i++)
                dst[i] = alpha[i] > 1e-6f ? Math.Clamp(p[i] / alpha[i], 0f, 1f) : straight[i];
            planes[c] = dst;
        }
        for (var i = 0; i < alpha.Length; i++)
            alpha[i] = Math.Clamp(alpha[i], 0f, 1f);
        planes[3] = alpha;
        return PlanarImage.FromPlanes(width, height, planes);
    }

    /// <summary>
    /// <paramref name="layer"/> (RGBA, straight alpha) over <paramref name="under"/> (RGB):
    /// <c>a·rgb + (1 − a)·under</c> per channel, as a 3-channel image.
    /// </summary>
    public static PlanarImage Over(PlanarImage layer, PlanarImage under) => MakeupDetail.Composite(layer, under);
}
