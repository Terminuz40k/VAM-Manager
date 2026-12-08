using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tone;

/// <summary>
/// The masks of the tone match (docs/phase2/SPEC.md 6): which texels the statistics read (the skin
/// mask) and which texels keep the new set's colour (the nails, feathered).
/// </summary>
public static class ToneMasks
{
    /// <summary>The surfaces the tone match leaves unchanged (SPEC 6.1: nails are masked out).</summary>
    public static readonly IReadOnlyList<string> KeptSurfaces = ["Fingernails", "Toenails"];

    /// <summary>The nail feather width for a 4096 tile, in texels: 4 px × s, like the fill engine's mask feather (SPEC 5.3).</summary>
    public const float DefaultFeather = 4;

    /// <summary>The island edge the statistics skip, for a 4096 tile: 2 px × s, so texels mixed with the gutter don't count.</summary>
    public const float StatsErosion = 2;

    /// <summary>A 4096-tile pixel distance at <paramref name="width"/>: <c>pixels × width / 4096</c> (SPEC 3).</summary>
    public static float Scaled(float pixels, int width) => pixels * width / 4096f;

    /// <summary>1 on texels of the kept surfaces (fingernails, toenails), 0 elsewhere.</summary>
    public static float[] KeptSurfaceMask(UvTileMaps maps)
    {
        var ids = new HashSet<int>();
        for (var s = 0; s < maps.SurfaceNames.Length; s++)
        {
            if (KeptSurfaces.Contains(maps.SurfaceNames[s], StringComparer.OrdinalIgnoreCase))
                ids.Add(s);
        }
        var mask = new float[maps.TexelCount];
        if (ids.Count == 0)
            return mask;
        var surface = maps.Surface;
        Parallel.For(0, maps.Resolution, y =>
        {
            for (int i = y * maps.Resolution, end = i + maps.Resolution; i < end; i++)
            {
                if (ids.Contains(surface[i]))
                    mask[i] = 1f;
            }
        });
        return mask;
    }

    /// <summary>
    /// The keep weight from a kept-surface mask: 1 on the surface (left exactly as in the new set),
    /// falling smoothly to 0 at <paramref name="feather"/> texels outside it. Null when nothing is kept.
    /// </summary>
    public static float[]? KeepWeight(float[] kept, int width, int height, float feather)
    {
        if (!kept.Any(v => v > 0.5f))
            return null;
        var weight = new float[kept.Length];
        if (feather <= 0)
        {
            for (var i = 0; i < kept.Length; i++)
                weight[i] = kept[i] > 0.5f ? 1f : 0f;
            return weight;
        }
        var distance = DistanceTransform.Compute(kept, width, height).Distance;
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                var d = distance[i];
                if (d <= 0)
                {
                    weight[i] = 1f;
                }
                else if (d < feather)
                {
                    var t = d / feather;
                    weight[i] = 1f - t * t * (3f - 2f * t);
                }
            }
        });
        return weight;
    }

    /// <summary>
    /// The skin mask for the statistics (SPEC 6): island texels (eroded by <paramref name="erosion"/>
    /// texels) that the keep weight doesn't touch and no exclusion mask (areola, mucosa) covers.
    /// The outlier cut happens later, in <see cref="ToneSampler"/>. Any input may be null: no island
    /// map means every texel is island.
    /// </summary>
    public static float[] StatsMask(int width, int height, int[]? island, float[]? keep, IEnumerable<float[]>? exclusions, float erosion)
    {
        var n = width * height;
        var mask = new float[n];
        if (island is null)
        {
            Array.Fill(mask, 1f);
        }
        else
        {
            for (var i = 0; i < n; i++)
                mask[i] = island[i] >= 0 ? 1f : 0f;
            if (erosion > 0)
                mask = Morphology.Erode(mask, width, height, erosion);
        }
        if (keep is not null)
        {
            for (var i = 0; i < n; i++)
            {
                if (keep[i] > 0)
                    mask[i] = 0;
            }
        }
        foreach (var exclusion in exclusions ?? [])
        {
            if (exclusion.Length != n)
                throw new ArgumentException($"An exclusion mask holds {exclusion.Length} values; the tile has {n} texels.", nameof(exclusions));
            for (var i = 0; i < n; i++)
            {
                if (exclusion[i] > 0)
                    mask[i] = 0;
            }
        }
        return mask;
    }

    /// <summary>A keep weight that is also 1 on every gutter texel (island id below 0).</summary>
    public static float[] WithGutter(float[]? keep, int[] island)
    {
        var result = keep is null ? new float[island.Length] : (float[])keep.Clone();
        for (var i = 0; i < island.Length; i++)
        {
            if (island[i] < 0)
                result[i] = 1f;
        }
        return result;
    }

    /// <summary>How close (per sRGB channel, 0..1) a texel must be to the background colour: 6/255, for JPEG noise in a black gutter.</summary>
    public const float BackgroundTolerance = 6f / 255f;

    /// <summary>The share of border texels that must have the background colour for a tile to count as having one.</summary>
    public const double BackgroundBorderShare = 0.25;

    /// <summary>A background colour must be at least this far (CIE76 ΔE) from the median colour of the rest of the tile.</summary>
    public const double MinBackgroundDeltaE = 10;

    /// <summary>Whether <paramref name="colour"/> is at least <see cref="MinBackgroundDeltaE"/> from the per-channel Lab median of the texels outside <paramref name="background"/>.</summary>
    private static bool FarFromRest(PlanarImage srgb, float[] background, Color.Lab colour)
    {
        int w = srgb.Width, h = srgb.Height;
        var step = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(w * (double)h / 1_000_000)));
        var l = new List<float>();
        var a = new List<float>();
        var b = new List<float>();
        for (var y = 0; y < h; y += step)
        {
            for (var x = 0; x < w; x += step)
            {
                var i = y * w + x;
                if (background[i] > 0)
                    continue;
                var lab = Color.ColorSpace.SrgbToLab(srgb[0][i], srgb[1][i], srgb[2][i]);
                l.Add((float)lab.L);
                a.Add((float)lab.A);
                b.Add((float)lab.B);
            }
        }
        if (l.Count == 0)
            return false;
        static double Median(List<float> values)
        {
            values.Sort();
            return values[values.Count / 2];
        }
        var rest = new Color.Lab(Median(l), Median(a), Median(b));
        return Color.ColorSpace.DeltaE76(colour, rest) >= MinBackgroundDeltaE;
    }

    /// <summary>
    /// For a tile without UV data: its flat background, 1 where it is, or null when there is none. The
    /// background colour is the most common colour on the image border (8-bit, binned by 4 levels per
    /// channel), when at least a quarter of the border has it; the background is every texel within
    /// <see cref="BackgroundTolerance"/> of it that is 4-connected to the border through such texels.
    /// The background colour must also be at least <see cref="MinBackgroundDeltaE"/> from the median
    /// colour of the rest of the tile: a gutter filled with one flat skin colour is not a background
    /// (the fill would spread into the skin), so then nothing is found and every texel is edited.
    /// </summary>
    public static float[]? FlatBackground(PlanarImage srgb, float tolerance = BackgroundTolerance)
    {
        int w = srgb.Width, h = srgb.Height;
        float[] r = srgb[0], g = srgb[1], b = srgb[2];
        var border = new List<int>();
        for (var x = 0; x < w; x++)
        {
            border.Add(x);
            if (h > 1)
                border.Add((h - 1) * w + x);
        }
        for (var y = 1; y < h - 1; y++)
        {
            border.Add(y * w);
            if (w > 1)
                border.Add(y * w + w - 1);
        }
        int Key(int i) => (ImageIO.Quantize8(r[i]) >> 2) << 12 | (ImageIO.Quantize8(g[i]) >> 2) << 6 | ImageIO.Quantize8(b[i]) >> 2;
        var counts = new Dictionary<int, int>();
        foreach (var i in border)
            counts[Key(i)] = counts.GetValueOrDefault(Key(i)) + 1;
        var (mode, count) = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value)).First();
        if (count < BackgroundBorderShare * border.Count)
            return null;
        double cr = 0, cg = 0, cb = 0;
        var n = 0;
        foreach (var i in border.Where(i => Key(i) == mode))
        {
            cr += r[i];
            cg += g[i];
            cb += b[i];
            n++;
        }
        float mr = (float)(cr / n), mg = (float)(cg / n), mb = (float)(cb / n);
        bool Near(int i) => Math.Abs(r[i] - mr) <= tolerance && Math.Abs(g[i] - mg) <= tolerance && Math.Abs(b[i] - mb) <= tolerance;

        var mask = new float[w * h];
        var stack = new Stack<int>();
        foreach (var i in border)
        {
            if (mask[i] == 0 && Near(i))
            {
                mask[i] = 1;
                stack.Push(i);
            }
        }
        while (stack.Count > 0)
        {
            var i = stack.Pop();
            int x = i % w, y = i / w;
            if (x > 0) Visit(i - 1);
            if (x < w - 1) Visit(i + 1);
            if (y > 0) Visit(i - w);
            if (y < h - 1) Visit(i + w);
        }

        // A gutter filled with one flat skin colour is not a background: the fill would spread into
        // the skin. Keep the background only when its colour is far from the rest of the tile.
        if (!FarFromRest(srgb, mask, Color.ColorSpace.SrgbToLab(mr, mg, mb)))
            return null;
        return mask;

        void Visit(int j)
        {
            if (mask[j] == 0 && Near(j))
            {
                mask[j] = 1;
                stack.Push(j);
            }
        }
    }
}
