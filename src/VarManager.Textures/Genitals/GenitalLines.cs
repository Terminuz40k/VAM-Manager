using VarManager.Textures.Brows;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Genitals;

/// <summary>
/// Labia drawn higher or larger than the template (T7-8, docs/phase2/SPEC.md 8.6): the dark lines of the
/// labia and the hood that start in the kept vulva zone and run out of it, and the skin between a left and
/// a right one. The clean job keeps them like the zone itself.
/// </summary>
/// <remarks>
/// A line is dark at a scale where strands of hair have melted into the skin (a blur of 2.5 px at 4096),
/// narrow (a knot of hair is wide), upright, long for its width, and one smooth stroke. Hair that
/// touches the zone fails one of these.
/// </remarks>
public static class GenitalLines
{
    /// <summary>How far outside the zone a line is followed, px at 4096.</summary>
    public const float ReachPx = 200f;

    /// <summary>How much darker (L*) than the skin round it a line is, after the blur.</summary>
    public const float DeltaL = 8f;

    /// <summary>A dark patch wider than this is hair, not a line, px at 4096.</summary>
    public const float MaxWidthPx = 26f;

    /// <summary>How far a line may start from the zone, or from a line already kept, px at 4096.</summary>
    public const float GapPx = 24f;

    /// <summary>The texels to keep outside <paramref name="kept"/> (0 or 1), or null when no line leaves it.</summary>
    /// <param name="diffuse">The genitals diffuse, sRGB 0..1.</param>
    /// <param name="kept">The kept zones (above 0.5).</param>
    public static float[]? Find(PlanarImage diffuse, GenitalCleanLayout layout, float[] kept)
    {
        int n = layout.Resolution;
        var s = n / (float)GenitalMaskBuilder.ReferenceResolution;
        var vulva = layout.Region(GenitalCleanLayout.Vulva);
        int vx0 = n, vy0 = n, vx1 = -1, vy1 = -1;
        for (var i = 0; i < vulva.Length; i++)
        {
            if (!(vulva[i] > 0.5f))
                continue;
            vx0 = Math.Min(vx0, i % n);
            vx1 = Math.Max(vx1, i % n);
            vy0 = Math.Min(vy0, i / n);
            vy1 = Math.Max(vy1, i / n);
        }
        if (vx1 < 0)
            return null;
        const float baseSigma = 48f;
        var margin = (int)MathF.Ceiling((ReachPx + 2 * baseSigma) * s);
        int x0 = Math.Max(0, vx0 - margin), y0 = Math.Max(0, vy0 - margin), x1 = Math.Min(n - 1, vx1 + margin), y1 = Math.Min(n - 1, vy1 + margin);
        int w = x1 - x0 + 1, h = y1 - y0 + 1, count = w * h;
        var search = layout.Region(GenitalCleanLayout.Search);
        var light = new float[count];
        var skin = new float[count];
        var zone = new bool[count];
        var open = new bool[count];
        var grey = diffuse.Channels < 3;
        for (var i = 0; i < count; i++)
        {
            var j = (y0 + i / w) * n + x0 + i % w;
            light[i] = BrowDetector.Lightness(diffuse[0][j], diffuse[grey ? 0 : 1][j], diffuse[grey ? 0 : 2][j]);
            if (!float.IsFinite(light[i]))
                light[i] = 0f;
            zone[i] = vulva[j] > 0.5f;
            open[i] = search[j] > 0.5f && !(kept[j] > 0.5f);
            // The ring only: the inner islands are drawn elsewhere on the tile.
            skin[i] = search[j] > 0.5f || zone[i] || layout.Region(GenitalCleanLayout.Anus)[j] > 0.5f ? 1f : 0f;
        }

        var weight = (float[])skin.Clone();
        var ground = light;
        foreach (var keep in new[] { 6f, 4f, 4f })
        {
            ground = MaskedGaussian.Blur(light, weight, w, h, baseSigma * s);
            for (var i = 0; i < count; i++)
                weight[i] = skin[i] > 0 && ground[i] - light[i] <= keep ? 1f : 0f;
        }
        var soft = MaskedGaussian.Blur(light, skin, w, h, MathF.Max(0.6f, 2.5f * s));
        var sharp = MaskedGaussian.Blur(light, skin, w, h, MathF.Max(0.3f, 0.8f * s));
        var dark = new float[count];
        for (var i = 0; i < count; i++)
            dark[i] = skin[i] > 0 && ground[i] - soft[i] >= DeltaL ? 1f : 0f;
        // Without its wide parts, a line that ends at a knot of hair comes loose from it.
        var wide = MathF.Max(1.5f, MaxWidthPx * s / 2);
        var knots = Morphology.Dilate(Morphology.Erode(dark, w, h, wide), w, h, wide + MathF.Max(1f, 2 * s));
        for (var i = 0; i < count; i++)
        {
            if (knots[i] > 0.5f || !open[i])
                dark[i] = 0f;
        }

        var middle = (vx0 + vx1) / 2 - x0;
        var toZone = DistanceTransform.Compute(zone, w, h).Distance;
        var pieces = Morphology.Label(dark, w, h);
        var members = new List<int>?[pieces.Count + 1];
        for (var i = 0; i < count; i++)
        {
            if (pieces.Labels[i] is > 0 and var label)
                (members[label] ??= []).Add(i);
        }
        // Outwards from the zone, over small gaps: a line may be broken where it crosses a lighter edge.
        var lines = new float[count];
        var any = false;
        var reached = toZone;
        for (var more = true; more;)
        {
            more = false;
            for (var label = 1; label <= pieces.Count; label++)
            {
                if (members[label] is not { } piece || !piece.Any(i => reached[i] <= MathF.Max(1.5f, GapPx * s)))
                    continue;
                members[label] = null;
                // The left and the right line can meet (at the hood, or over the clitoris): each side on its own.
                foreach (var side in new[] { piece.Where(i => i % w < middle), piece.Where(i => i % w >= middle) })
                {
                    foreach (var i in Stroke(side.ToList(), w, s, i => (ground[i] - soft[i], ground[i] - sharp[i])))
                    {
                        if (toZone[i] <= ReachPx * s)
                        {
                            lines[i] = 1f;
                            more = true;
                        }
                    }
                }
            }
            any |= more;
            if (more)
                reached = DistanceTransform.Compute(Array.ConvertAll(lines, v => v > 0.5f), w, h).Distance;
        }
        if (!any)
            return null;
        lines = Morphology.Dilate(lines, w, h, MathF.Max(1f, 5 * s));

        // Between a left and a right line lie the labia themselves.
        var result = new float[n * n];
        for (var y = 0; y < h; y++)
        {
            int left = -1, right = -1;
            for (var x = 0; x < w; x++)
            {
                if (lines[y * w + x] <= 0.5f)
                    continue;
                if (x < middle)
                    left = left < 0 ? x : left;
                else
                    right = x;
            }
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (open[i] && (lines[i] > 0.5f || (left >= 0 && right >= 0 && x > left && x < right)))
                    result[(y0 + y) * n + x0 + x] = 1f;
            }
        }
        return result;
    }

    /// <summary>
    /// The one smooth stroke <paramref name="texels"/> are, or none: upright, long for its width, close to
    /// a gentle curve, and as dark in the blur as without it. Up to a third of them may branch off (they are left out).
    /// </summary>
    private static List<int> Stroke(List<int> texels, int w, float s, Func<int, (float Soft, float Sharp)> depth)
    {
        var least = Math.Max(8, Math.Max(40 * s * s, 0.65 * texels.Count));
        while (texels.Count >= least)
        {
            var (line, near) = Fit(texels, w, s, depth);
            if (line)
                return texels;
            if (near.Count == texels.Count)
                break;
            texels = near;
        }
        return [];
    }

    /// <summary>Whether the texels are one stroke, and those of them near its centre line.</summary>
    private static (bool Line, List<int> Near) Fit(List<int> texels, int w, float s, Func<int, (float Soft, float Sharp)> depth)
    {
        double mx = texels.Average(i => i % w), my = texels.Average(i => i / w), xx = 0, xy = 0, yy = 0;
        foreach (var i in texels)
        {
            double dx = i % w - mx, dy = i / w - my;
            xx += dx * dx;
            xy += dx * dy;
            yy += dy * dy;
        }
        var angle = 0.5 * Math.Atan2(2 * xy, xx - yy);
        double ux = Math.Cos(angle), uy = Math.Sin(angle);
        // Along the stroke (t) and across it (v): v = a + b t + c t², least squares.
        var points = texels.Select(i => (T: (i % w - mx) * ux + (i / w - my) * uy, V: -(i % w - mx) * uy + (i / w - my) * ux)).ToArray();
        double low = points.Min(p => p.T), high = points.Max(p => p.T), length = high - low + 1, k = 2 / length, centre = (low + high) / 2;
        double s0 = 0, s1 = 0, s2 = 0, s3 = 0, s4 = 0, v0 = 0, v1 = 0, v2 = 0;
        foreach (var p in points)
        {
            double t = (p.T - centre) * k, t2 = t * t;
            s0++;
            s1 += t;
            s2 += t2;
            s3 += t2 * t;
            s4 += t2 * t2;
            v0 += p.V;
            v1 += p.V * t;
            v2 += p.V * t2;
        }
        var det = s0 * (s2 * s4 - s3 * s3) - s1 * (s1 * s4 - s2 * s3) + s2 * (s1 * s3 - s2 * s2);
        if (Math.Abs(det) < 1e-9)
            return (false, texels);
        var a = (v0 * (s2 * s4 - s3 * s3) - s1 * (v1 * s4 - v2 * s3) + s2 * (v1 * s3 - v2 * s2)) / det;
        var b = (s0 * (v1 * s4 - v2 * s3) - v0 * (s1 * s4 - s2 * s3) + s2 * (s1 * v2 - s2 * v1)) / det;
        var c = (s0 * (s2 * v2 - s3 * v1) - s1 * (s1 * v2 - s2 * v1) + v0 * (s1 * s3 - s2 * s2)) / det;
        var away = new double[points.Length];
        double off = 0, soft = 0, sharp = 0;
        for (var j = 0; j < points.Length; j++)
        {
            var t = (points[j].T - centre) * k;
            var d = points[j].V - a - b * t - c * t * t;
            off += d * d;
            away[j] = Math.Abs(d);
            var (so, sh) = depth(texels[j]);
            soft += so;
            sharp += Math.Max(sh, 0);
        }
        // A solid stroke of width W leaves W / sqrt(12) off its own centre line.
        var width = points.Length / length;
        var spread = Math.Sqrt(off / points.Length) * Math.Sqrt(12);
        // The labia run up and down the tile; a stroke that lies across them is a strand.
        var line = Math.Abs(uy) >= 0.5 && length >= 2 * width && spread <= 1.5 * width + 2 * s && soft >= 0.7 * sharp;
        // The twentieth farthest from the centre line go, and it is fitted again.
        var cut = away.Order().ElementAt((int)(0.95 * (away.Length - 1)));
        return (line, texels.Where((_, j) => away[j] <= cut).ToList());
    }
}
