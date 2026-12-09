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
    /// <param name="apronO">The original's texels from across the seams (T5-4), or null for each region on its own.</param>
    /// <param name="apronN">The new set's, likewise.</param>
    public static float[][] BaseShift(PlanarImage originalSrgb, int[] regionsO, PlanarImage newSrgb, int[] regionsN, float sigma,
        ToneRegionApron? apronO = null, ToneRegionApron? apronN = null)
    {
        if (!originalSrgb.SameSize(newSrgb))
            throw new ArgumentException($"The spatial tone match needs the original's and the new set's tiles at the same size ({originalSrgb.Width}×{originalSrgb.Height} and {newSrgb.Width}×{newSrgb.Height}).");
        int w = newSrgb.Width, h = newSrgb.Height;
        if (regionsO.Length != w * h || regionsN.Length != w * h)
            throw new ArgumentException("A region map doesn't match the tile size.");
        var baseO = RegionBlur(ColorSpace.SrgbToLab(originalSrgb), regionsO, sigma, apronO);
        var baseN = RegionBlur(ColorSpace.SrgbToLab(newSrgb), regionsN, sigma, apronN);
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
    public static PlanarImage RegionBlur(PlanarImage image, int[] regions, float sigma) => RegionBlur(image, regions, sigma, null);

    /// <summary>
    /// As <see cref="RegionBlur(PlanarImage, int[], float)"/>, with each region's blur also counting
    /// the entries of <paramref name="apron"/> for that region (texels outside it, with values from
    /// across a seam, weighted <see cref="ToneRegionApron.Weight"/>). Only the region's own texels
    /// are written.
    /// </summary>
    public static PlanarImage RegionBlur(PlanarImage image, int[] regions, float sigma, ToneRegionApron? apron)
    {
        int w = image.Width, h = image.Height;
        if (regions.Length != image.PixelCount)
            throw new ArgumentException($"The region map holds {regions.Length} values; the image has {image.PixelCount} texels.", nameof(regions));
        if (!(float.IsFinite(sigma) && sigma > 0))
            throw new ArgumentOutOfRangeException(nameof(sigma), sigma, "sigma must be a positive number.");
        var result = image.Clone();
        if (apron is not null && image.Channels != 3)
            throw new ArgumentException($"An apron carries three channels (L, a, b); the image has {image.Channels}.", nameof(apron));
        if (apron is not null && apron.Pixel.Any(p => (uint)p >= (uint)regions.Length))
            throw new ArgumentException("An apron texel lies outside the image.", nameof(apron));
        var boxes = Boxes(regions, w, h);
        var r = Gaussian.Radius(sigma);
        foreach (var (id, box) in boxes.OrderBy(b => b.Key))
        {
            var (from, to) = apron is null ? (0, 0) : ApronRange(apron, id);
            int bx0 = box.X0, by0 = box.Y0, bx1 = box.X1, by1 = box.Y1;
            for (var e = from; e < to; e++)
            {
                int px = apron!.Pixel[e] % w, py = apron.Pixel[e] / w;
                (bx0, by0, bx1, by1) = (Math.Min(bx0, px), Math.Min(by0, py), Math.Max(bx1, px), Math.Max(by1, py));
            }
            int x0 = Math.Max(0, bx0 - r), y0 = Math.Max(0, by0 - r);
            int x1 = Math.Min(w - 1, bx1 + r), y1 = Math.Min(h - 1, by1 + r);
            int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
            var weight = new float[cw * ch];
            for (var y = 0; y < ch; y++)
            {
                var row = (y + y0) * w + x0;
                for (var x = 0; x < cw; x++)
                    weight[y * cw + x] = regions[row + x] == id ? 1f : 0f;
            }
            // Apron entries: texels outside the region (never its own), each with its value per channel.
            var apronAt = new int[to - from];
            for (var e = from; e < to; e++)
            {
                int px = apron!.Pixel[e] % w, py = apron.Pixel[e] / w;
                var j = (py - y0) * cw + (px - x0);
                var valid = regions[apron.Pixel[e]] != id;
                for (var c = 0; c < 3 && valid; c++)
                    valid = float.IsFinite(apron.Values[c][e]);
                apronAt[e - from] = valid ? j : -1;
                if (valid)
                    weight[j] = apron.Weight;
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
                        num[j] = regions[row + x] == id ? plane[row + x] : 0f; // NaN or Inf outside the region must not leak
                    }
                }
                for (var e = from; e < to; e++)
                {
                    if (apronAt[e - from] >= 0)
                        num[apronAt[e - from]] = apron!.Weight * apron.Values[c][e];
                }
                Gaussian.Blur(num, num, cw, ch, sigma, scratch);
                for (var y = 0; y < ch; y++)
                {
                    var row = (y + y0) * w + x0;
                    for (var x = 0; x < cw; x++)
                    {
                        var j = y * cw + x;
                        if (regions[row + x] == id)
                            dst[row + x] = den[j] > MaskedGaussian.MinWeight ? num[j] / den[j] : plane[row + x];
                    }
                }
            }
        }
        return result;
    }

    /// <summary>The entries of <paramref name="apron"/> for region <paramref name="id"/> (they are sorted by region).</summary>
    private static (int From, int To) ApronRange(ToneRegionApron apron, int id)
    {
        // Lower bound of id, then of id + 1.
        int Lower(int key)
        {
            int lo = 0, hi = apron.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (apron.Region[mid] < key)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo;
        }
        return (Lower(id), Lower(id + 1));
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
