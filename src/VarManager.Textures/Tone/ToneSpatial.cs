using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tone;

/// <summary>
/// Spatial tone match (docs/phase2/SPEC.md 6.2): <c>out = base(O) + detail(N)</c>, with the base a
/// masked Gaussian low-pass in Lab. Because detail(N) = N − base(N), that is <c>N + (base(O) − base(N))</c>:
/// <see cref="BaseShift"/> computes the shift once per tile and <see cref="ToneApply"/> adds it.
/// </summary>
/// <remarks>
/// The low-pass runs per region (UV island): each region is blurred on its own by normalized
/// convolution (<c>blur(I·W) / blur(W)</c> with W = 1 on that region's texels only), so neither the
/// gutter nor a neighbouring island bleeds into a texel's base, however strongly coloured they are.
/// Each region is blurred in its bounding box grown by the kernel radius, which gives exactly the
/// full-image masked blur at a fraction of the cost. Regions run one after another and every blur is
/// deterministic, so the result doesn't depend on thread timing.
/// </remarks>
public static class ToneSpatial
{
    /// <summary>σ_tone at 4096 (SPEC 6.2: 60 px × s).</summary>
    public const float DefaultSigma = 60;

    /// <summary>
    /// The Lab shift <c>base(O) − base(N)</c> per texel (3 planes: L, a, b). <paramref name="regionsO"/>
    /// and <paramref name="regionsN"/> give each texel's region (island) id, or −1 for a texel that
    /// takes no part (gutter, nails, a flat background); the shift is 0 wherever either is −1, and
    /// a region only shifts where both sets have it.
    /// </summary>
    public static float[][] BaseShift(PlanarImage originalSrgb, int[] regionsO, PlanarImage newSrgb, int[] regionsN, float sigma)
    {
        if (!originalSrgb.SameSize(newSrgb))
            throw new ArgumentException($"The spatial tone match needs the original's and the new set's tiles at the same size ({originalSrgb.Width}×{originalSrgb.Height} and {newSrgb.Width}×{newSrgb.Height}).");
        int w = newSrgb.Width, h = newSrgb.Height;
        if (regionsO.Length != w * h || regionsN.Length != w * h)
            throw new ArgumentException("A region map doesn't match the tile size.");
        var baseO = RegionBlur(ColorSpace.SrgbToLab(originalSrgb), regionsO, sigma);
        var baseN = RegionBlur(ColorSpace.SrgbToLab(newSrgb), regionsN, sigma);
        var shift = new float[3][];
        for (var c = 0; c < 3; c++)
        {
            float[] o = baseO[c], n = baseN[c], s = shift[c] = new float[w * h];
            Parallel.For(0, h, y =>
            {
                for (int i = y * w, end = i + w; i < end; i++)
                    s[i] = regionsO[i] >= 0 && regionsO[i] == regionsN[i] ? o[i] - n[i] : 0f;
            });
        }
        return shift;
    }

    /// <summary>
    /// The masked blur of every plane of <paramref name="image"/>, each region (id ≥ 0 in
    /// <paramref name="regions"/>) on its own. Texels with region −1 keep their input value.
    /// </summary>
    public static PlanarImage RegionBlur(PlanarImage image, int[] regions, float sigma)
    {
        int w = image.Width, h = image.Height;
        if (regions.Length != image.PixelCount)
            throw new ArgumentException($"The region map holds {regions.Length} values; the image has {image.PixelCount} texels.", nameof(regions));
        if (!(float.IsFinite(sigma) && sigma > 0))
            throw new ArgumentOutOfRangeException(nameof(sigma), sigma, "sigma must be a positive number.");
        var result = image.Clone();
        var boxes = Boxes(regions, w, h);
        var r = Gaussian.Radius(sigma);
        foreach (var (id, box) in boxes.OrderBy(b => b.Key))
        {
            int x0 = Math.Max(0, box.X0 - r), y0 = Math.Max(0, box.Y0 - r);
            int x1 = Math.Min(w - 1, box.X1 + r), y1 = Math.Min(h - 1, box.Y1 + r);
            int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
            var weight = new float[cw * ch];
            for (var y = 0; y < ch; y++)
            {
                var row = (y + y0) * w + x0;
                for (var x = 0; x < cw; x++)
                    weight[y * cw + x] = regions[row + x] == id ? 1f : 0f;
            }
            var scratch = new float[weight.Length];
            var den = Gaussian.Blur(weight, cw, ch, sigma);
            var num = new float[weight.Length];
            for (var c = 0; c < image.Channels; c++)
            {
                var plane = image[c];
                var dst = result[c];
                for (var y = 0; y < ch; y++)
                {
                    var row = (y + y0) * w + x0;
                    for (var x = 0; x < cw; x++)
                    {
                        var j = y * cw + x;
                        num[j] = weight[j] > 0 ? plane[row + x] : 0f; // NaN or Inf outside the region must not leak
                    }
                }
                Gaussian.Blur(num, num, cw, ch, sigma, scratch);
                for (var y = 0; y < ch; y++)
                {
                    var row = (y + y0) * w + x0;
                    for (var x = 0; x < cw; x++)
                    {
                        var j = y * cw + x;
                        if (weight[j] > 0)
                            dst[row + x] = den[j] > MaskedGaussian.MinWeight ? num[j] / den[j] : plane[row + x];
                    }
                }
            }
        }
        return result;
    }

    private readonly record struct Box(int X0, int Y0, int X1, int Y1);

    private static Dictionary<int, Box> Boxes(int[] regions, int w, int h)
    {
        var boxes = new Dictionary<int, Box>();
        for (var y = 0; y < h; y++)
        {
            for (int x = 0, i = y * w; x < w; x++, i++)
            {
                var id = regions[i];
                if (id < 0)
                    continue;
                boxes[id] = boxes.TryGetValue(id, out var b)
                    ? new Box(Math.Min(b.X0, x), Math.Min(b.Y0, y), Math.Max(b.X1, x), Math.Max(b.Y1, y))
                    : new Box(x, y, x, y);
            }
        }
        return boxes;
    }
}
