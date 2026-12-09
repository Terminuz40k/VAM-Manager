using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Cleanup;

/// <summary>Which channel made a blemish candidate: darker (L*), redder (a*) or both.</summary>
public static class BlemishChannel
{
    public const string Dark = "L";
    public const string Red = "a";
    public const string Both = "both";
}

/// <summary>One blemish candidate on a diffuse tile (docs/phase2/SPEC.md 8.2). Positions are in texels: texel (x, y) is at (x, y), row 0 at the top.</summary>
public sealed class BlemishCandidate
{
    /// <summary>1-based, in output order (highest score first).</summary>
    public int Index { get; internal set; }

    /// <summary>The footprint's centroid.</summary>
    public float X { get; init; }

    public float Y { get; init; }

    public int BoxX { get; init; }

    public int BoxY { get; init; }

    public int BoxWidth { get; init; }

    public int BoxHeight { get; init; }

    /// <summary>Footprint area in texels.</summary>
    public int AreaPx { get; init; }

    /// <summary>The radius of a disc with the footprint's area.</summary>
    public float RadiusPx => MathF.Sqrt(AreaPx / MathF.PI);

    /// <summary>4πA/P², 1 for a disc.</summary>
    public float Circularity { get; init; }

    /// <summary>How much darker than the ring around it (L*, positive = darker).</summary>
    public float DeltaL { get; init; }

    /// <summary>How much redder than the ring around it (a*, positive = redder).</summary>
    public float DeltaA { get; init; }

    /// <summary>The stronger of ΔL / threshold and Δa / threshold over the channels that passed: at least 1.</summary>
    public float Score { get; init; }

    /// <summary><see cref="BlemishChannel"/>: L, a or both.</summary>
    public string Channel { get; init; } = BlemishChannel.Dark;

    /// <summary>The DoG inner σ (px at this tile) with the strongest response at the blob's peak.</summary>
    public float ScalePx { get; init; }

    /// <summary>Robust spread (1.4826 × MAD) of L* and a* in the ring: the local skin texture.</summary>
    public float RingSpreadL { get; init; }

    public float RingSpreadA { get; init; }

    /// <summary>The footprint's texel indices (y × width + x), in flood order.</summary>
    public int[] Texels { get; init; } = [];
}

/// <summary>The result of <see cref="BlemishDetector.Detect"/>.</summary>
public sealed class BlemishDetection
{
    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>Highest score first.</summary>
    public required IReadOnlyList<BlemishCandidate> Candidates { get; init; }

    /// <summary>1 on every candidate's footprint, else 0.</summary>
    public required float[] Mask { get; init; }

    /// <summary>1 where texels were left out (gutter, or an exclusion mask at 0.5 or more), else 0.</summary>
    public required float[] Excluded { get; init; }

    /// <summary>Per texel, the scale-normalized DoG response in threshold units (max of L and a).</summary>
    public required float[] Response { get; init; }

    /// <summary>Blobs looked at and turned down, by reason (small, large, open, elongated, faint, texture, edge, overlap, crowded).</summary>
    public required IReadOnlyDictionary<string, int> Rejected { get; init; }

    /// <summary>The inner DoG σ values used, px at this tile.</summary>
    public required float[] Scales { get; init; }
}

/// <summary>
/// Diffuse blemish detection (docs/phase2/SPEC.md 8.2): Difference-of-Gaussians blobs on CIELAB
/// L* (darker) and a* (redder) over √2-spaced scales, then each blob is segmented and measured
/// against the skin around it.
/// <list type="number">
/// <item>Texels outside the islands and inside the exclusion masks get weight 0: every blur is a
/// masked (normalized) Gaussian, so features such as lips or nipples never darken or redden the
/// surround of a texel next to them, and they produce no response of their own.</item>
/// <item>Masked Gaussians at σ, √2σ, 2σ … are built incrementally (Gaussian semigroup). For each
/// pair, DoG = blur(√2σ) − blur(σ) on L (positive for a dark blob) and the opposite on a*. Divided
/// by (k − 1)/(k + 1), the peak a Gaussian blob of matched size gives with ratio k, it estimates
/// the blob's contrast whatever its size. Per texel the strongest response over the scales is kept.</item>
/// <item>Connected regions where the response reaches <see cref="BlemishOptions.SeedFactor"/> × the
/// threshold are blobs to look at, strongest first. Each is segmented at half its own contrast
/// (flood fill from its extreme over texels at least half as dark, or red, as the peak, relative
/// to an annulus around it at 2σ to 3σ; a blob that runs on past 4σ is a line, not a spot), then measured against the ring just outside the
/// footprint: ΔL = median ring L − mean footprint L, Δa likewise.</item>
/// <item>Kept when ΔL &gt; <see cref="BlemishOptions.DeltaL"/> or Δa &gt; <see cref="BlemishOptions.DeltaA"/>
/// (and above the ring's own texture spread when <see cref="BlemishOptions.MinRingContrast"/> is
/// set), with area and circularity in range.</item>
/// </list>
/// Deterministic: the planes are computed per texel in parallel, everything after that runs in a
/// fixed order.
/// </summary>
public static class BlemishDetector
{
    /// <summary>The DoG scale ratio: one √2 step between the blurs.</summary>
    public static readonly float ScaleRatio = MathF.Sqrt(2f);

    /// <summary>
    /// The scale-normalized response of a Gaussian blob of amplitude 1 at its best size:
    /// (k − 1)/(k + 1) for ratio k. Dividing by it turns the DoG into a contrast estimate.
    /// </summary>
    public static readonly float PeakResponse = (ScaleRatio - 1f) / (ScaleRatio + 1f);

    private const float MinWeight = 1e-6f;

    /// <param name="diffuse">The diffuse tile, sRGB (3 or more channels; a grey image is used as L only).</param>
    /// <param name="valid">Island texels: above 0.5 is skin to look at. Null means every texel.</param>
    /// <param name="exclude">Exclusion mask (union of the excluded regions): 0.5 or more is left out. Null means none.</param>
    public static BlemishDetection Detect(PlanarImage diffuse, float[]? valid, float[]? exclude, BlemishOptions? options = null)
    {
        options ??= BlemishOptions.Default;
        options.Validate();
        int w = diffuse.Width, h = diffuse.Height, n = w * h;
        if (valid is not null && valid.Length != n)
            throw new ArgumentException($"The island mask has {valid.Length} values; the diffuse has {n}.", nameof(valid));
        if (exclude is not null && exclude.Length != n)
            throw new ArgumentException($"The exclusion mask has {exclude.Length} values; the diffuse has {n}.", nameof(exclude));

        float[] lPlane, aPlane;
        if (diffuse.Channels >= 3)
        {
            var lab = ColorSpace.SrgbToLab(SafeRgb(diffuse));
            lPlane = lab[0];
            aPlane = lab[1];
        }
        else
        {
            var grey = SafeRgb(PlanarImage.FromPlanes(w, h, diffuse[0], diffuse[0], diffuse[0]));
            lPlane = ColorSpace.SrgbToLab(grey)[0];
            aPlane = new float[n];
        }

        var weight = new float[n];
        var excluded = new float[n];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                var ok = (valid is null || valid[i] > 0.5f) && (exclude is null || !(exclude[i] >= 0.5f));
                weight[i] = ok ? 1f : 0f;
                excluded[i] = ok ? 0f : 1f;
            }
        });

        var scales = options.Scales(w);
        var (responseL, responseA, scaleL, scaleA) = Responses(lPlane, aPlane, weight, w, h, scales);

        var response = new float[n];
        var seeds = new float[n];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                var r = MathF.Max(responseL[i] / options.DeltaL, responseA[i] / options.DeltaA);
                response[i] = r;
                seeds[i] = r >= options.SeedFactor ? 1f : 0f;
            }
        });

        var components = Morphology.Label(seeds, w, h);
        var peaks = new int[components.Count + 1];
        Array.Fill(peaks, -1);
        for (var i = 0; i < n; i++)
        {
            var label = components.Labels[i];
            if (label != 0 && (peaks[label] < 0 || response[i] > response[peaks[label]]))
                peaks[label] = i;
        }
        var order = Enumerable.Range(1, components.Count)
            .OrderByDescending(label => response[peaks[label]])
            .ThenBy(label => peaks[label])
            .ToList();

        var s = w / (float)BlemishOptions.ReferenceResolution;
        var context = new Context(w, h, lPlane, aPlane, weight, options, s);
        var claimed = new bool[n];
        var mask = new float[n];
        var rejected = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var candidates = new List<BlemishCandidate>();
        foreach (var label in order)
        {
            var peak = peaks[label];
            var dark = responseL[peak] / options.DeltaL >= responseA[peak] / options.DeltaA;
            var sigma = scales[dark ? scaleL[peak] : scaleA[peak]];
            var candidate = Measure(context, peak, dark, sigma, claimed, out var reason);
            if (candidate is null)
            {
                rejected[reason] = rejected.GetValueOrDefault(reason) + 1;
                continue;
            }
            foreach (var i in candidate.Texels)
            {
                claimed[i] = true;
                mask[i] = 1f;
            }
            candidates.Add(candidate);
        }

        candidates = Uncrowd(candidates, options, s, rejected);
        Array.Clear(mask);
        foreach (var candidate in candidates)
        {
            foreach (var i in candidate.Texels)
                mask[i] = 1f;
        }

        var sorted = candidates.OrderByDescending(c => c.Score).ThenBy(c => c.BoxY).ThenBy(c => c.BoxX).ToList();
        for (var k = 0; k < sorted.Count; k++)
            sorted[k].Index = k + 1;
        return new BlemishDetection
        {
            Width = w,
            Height = h,
            Candidates = sorted,
            Mask = mask,
            Excluded = excluded,
            Response = response,
            Rejected = rejected,
            Scales = scales,
        };
    }

    /// <summary>
    /// Drops candidates that sit among many like them (<see cref="BlemishOptions.CrowdCount"/> or
    /// more within <see cref="BlemishOptions.CrowdRadiusPx"/>) without standing out from them by
    /// <see cref="BlemishOptions.CrowdRatio"/>. Decided on the list before any is dropped, so the
    /// order doesn't matter.
    /// </summary>
    private static List<BlemishCandidate> Uncrowd(List<BlemishCandidate> candidates, BlemishOptions options, float s, SortedDictionary<string, int> rejected) =>
        Uncrowd(candidates, c => c.X, c => c.Y, c => c.Score, options.CrowdRadiusPx * s, options.CrowdCount, options.CrowdRatio, rejected);

    /// <summary>
    /// The crowding rule for any candidate type (diffuse here, normal in <see cref="NormalBlemishDetector"/>):
    /// an item with <paramref name="count"/> or more others within <paramref name="radius"/> px is
    /// dropped unless its score is <paramref name="ratio"/> × their median. Decided on the list
    /// before any is dropped, so the order doesn't matter; the kept items keep their order.
    /// </summary>
    internal static List<T> Uncrowd<T>(List<T> candidates, Func<T, float> xOf, Func<T, float> yOf, Func<T, float> scoreOf,
        float radius, int count, float ratio, SortedDictionary<string, int> rejected) where T : class
    {
        if (count <= 0 || candidates.Count == 0)
            return candidates;
        var r2 = radius * radius;
        var byX = candidates.OrderBy(xOf).ThenBy(yOf).ToList();
        var xs = byX.Select(xOf).ToArray();
        var keep = new List<T>();
        var scores = new List<float>();
        foreach (var c in candidates)
        {
            scores.Clear();
            float cx = xOf(c), cy = yOf(c);
            var start = Array.BinarySearch(xs, cx - radius);
            if (start < 0)
                start = ~start;
            while (start > 0 && xs[start - 1] >= cx - radius)
                start--;
            for (var k = start; k < byX.Count && xs[k] <= cx + radius; k++)
            {
                var o = byX[k];
                float ox = xs[k], oy = yOf(o);
                if (!ReferenceEquals(o, c) && (ox - cx) * (ox - cx) + (oy - cy) * (oy - cy) <= r2)
                    scores.Add(scoreOf(o));
            }
            if (scores.Count >= count && scoreOf(c) < ratio * Median(scores))
            {
                rejected["crowded"] = rejected.GetValueOrDefault("crowded") + 1;
                continue;
            }
            keep.Add(c);
        }
        return keep;
    }

    /// <summary>NaN and infinity become 0 and every value is clamped to 0..1, so Lab stays finite.</summary>
    private static PlanarImage SafeRgb(PlanarImage image)
    {
        var result = new PlanarImage(image.Width, image.Height, 3);
        for (var c = 0; c < 3; c++)
        {
            float[] source = image[c], target = result[c];
            for (var i = 0; i < source.Length; i++)
                target[i] = float.IsFinite(source[i]) ? Math.Clamp(source[i], 0f, 1f) : 0f;
        }
        return result;
    }

    /// <summary>
    /// The strongest scale-normalized DoG response per texel (dark on L, red on a) and the index of
    /// the scale it came from. Masked Gaussians are built incrementally: blurring a blur at σ1 by
    /// √(σ2² − σ1²) gives the blur at σ2, for the numerator I·W and the weight W alike.
    /// </summary>
    private static (float[] L, float[] A, byte[] ScaleL, byte[] ScaleA) Responses(float[] l, float[] a, float[] weight, int w, int h, float[] scales)
    {
        var n = w * h;
        var sigmas = scales.Append(scales[^1] * ScaleRatio).ToArray();
        var numL = new float[n];
        var numA = new float[n];
        var den = (float[])weight.Clone();
        for (var i = 0; i < n; i++)
        {
            numL[i] = weight[i] > 0 ? l[i] : 0f;
            numA[i] = weight[i] > 0 ? a[i] : 0f;
        }
        var scratch = new float[n];
        var prevL = new float[n];
        var prevA = new float[n];
        var curL = new float[n];
        var curA = new float[n];
        var responseL = new float[n];
        var responseA = new float[n];
        var scaleL = new byte[n];
        var scaleA = new byte[n];
        var norm = 1f / PeakResponse;
        var current = 0f;
        for (var j = 0; j < sigmas.Length; j++)
        {
            var step = MathF.Sqrt(MathF.Max(0f, sigmas[j] * sigmas[j] - current * current));
            Gaussian.Blur(numL, numL, w, h, step, scratch);
            Gaussian.Blur(numA, numA, w, h, step, scratch);
            Gaussian.Blur(den, den, w, h, step, scratch);
            current = sigmas[j];
            var index = (byte)Math.Max(0, j - 1);
            var first = j == 0;
            Parallel.For(0, h, y =>
            {
                for (int i = y * w, end = i + w; i < end; i++)
                {
                    var d = den[i];
                    curL[i] = d > MinWeight ? numL[i] / d : l[i];
                    curA[i] = d > MinWeight ? numA[i] / d : a[i];
                    if (first || weight[i] <= 0)
                        continue;
                    var rl = (curL[i] - prevL[i]) * norm;
                    if (rl > responseL[i])
                    {
                        responseL[i] = rl;
                        scaleL[i] = index;
                    }
                    var ra = (prevA[i] - curA[i]) * norm;
                    if (ra > responseA[i])
                    {
                        responseA[i] = ra;
                        scaleA[i] = index;
                    }
                }
            });
            (prevL, curL) = (curL, prevL);
            (prevA, curA) = (curA, prevA);
        }
        return (responseL, responseA, scaleL, scaleA);
    }

    private sealed record Context(int Width, int Height, float[] L, float[] A, float[] Weight, BlemishOptions Options, float Scale)
    {
        public float MinArea => Options.MinAreaPx * Scale * Scale;

        public float MaxArea => Options.MaxAreaPx * Scale * Scale;
    }

    /// <summary>Segments and measures the blob around <paramref name="peak"/>; null with a reason when it doesn't qualify.</summary>
    private static BlemishCandidate? Measure(Context c, int peak, bool dark, float sigma, bool[] claimed, out string reason)
    {
        int w = c.Width, h = c.Height;
        var plane = dark ? c.L : c.A;
        var sign = dark ? -1f : 1f; // contrast = sign · (value − base): darker or redder is positive
        if (claimed[peak])
        {
            reason = "overlap";
            return null;
        }

        // The blob's extreme near the peak (3×3 mean, so one noisy texel doesn't set it), and the
        // skin level in an annulus at 2σ..3σ around it.
        int px = peak % w, py = peak / w;
        var reach = Math.Max(1, (int)MathF.Ceiling(sigma));
        var best = peak;
        var bestValue = sign * Box3(c, plane, px, py);
        for (var y = Math.Max(0, py - reach); y <= Math.Min(h - 1, py + reach); y++)
        {
            for (var x = Math.Max(0, px - reach); x <= Math.Min(w - 1, px + reach); x++)
            {
                var i = y * w + x;
                if (c.Weight[i] <= 0 || claimed[i] || (x - px) * (x - px) + (y - py) * (y - py) > reach * reach)
                    continue;
                var v = sign * Box3(c, plane, x, y);
                if (v > bestValue)
                {
                    bestValue = v;
                    best = i;
                }
            }
        }
        float inner = 2f * sigma + 1f, outer = 3f * sigma + 2f;
        var annulus = new List<float>();
        int bx = best % w, by = best / w, ro = (int)MathF.Ceiling(outer);
        for (var y = Math.Max(0, by - ro); y <= Math.Min(h - 1, by + ro); y++)
        {
            for (var x = Math.Max(0, bx - ro); x <= Math.Min(w - 1, bx + ro); x++)
            {
                var d2 = (x - bx) * (x - bx) + (y - by) * (y - by);
                var i = y * w + x;
                if (d2 >= inner * inner && d2 <= outer * outer && c.Weight[i] > 0)
                    annulus.Add(plane[i]);
            }
        }
        if (annulus.Count == 0)
        {
            reason = "edge";
            return null;
        }
        var baseValue = Median(annulus);
        var amplitude = bestValue - sign * baseValue;
        if (!(amplitude > 0))
        {
            reason = "faint";
            return null;
        }

        // Footprint: flood fill from the extreme over texels at least half as far from the base.
        var level = sign * baseValue + 0.5f * amplitude;
        var limit = (int)MathF.Ceiling(c.MaxArea);
        var maxReach = 4f * sigma + 4f;
        var texels = new List<int> { best };
        var seen = new HashSet<int> { best };
        for (var k = 0; k < texels.Count; k++)
        {
            int x = texels[k] % w, y = texels[k] / w;
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= w || ny >= h)
                        continue;
                    var j = ny * w + nx;
                    if (c.Weight[j] <= 0 || claimed[j] || !seen.Add(j))
                        continue;
                    if (sign * Box3(c, plane, nx, ny) >= level)
                    {
                        if ((nx - bx) * (nx - bx) + (ny - by) * (ny - by) > maxReach * maxReach)
                        {
                            // The blob runs on past 4σ: a crease or streak, not a spot (cut off
                            // here it would look round).
                            reason = "open";
                            return null;
                        }
                        texels.Add(j);
                        if (texels.Count > limit)
                        {
                            reason = "large";
                            return null;
                        }
                    }
                }
            }
        }

        var area = texels.Count;
        if (area < c.MinArea)
        {
            reason = "small";
            return null;
        }

        // Shape: centroid, box and the perimeter as (π/4) × boundary edges (Cauchy–Crofton with two directions).
        var inside = new HashSet<int>(texels);
        double sx = 0, sy = 0;
        int x0 = w, y0 = h, x1 = -1, y1 = -1, edges = 0;
        foreach (var i in texels)
        {
            int x = i % w, y = i / w;
            sx += x;
            sy += y;
            x0 = Math.Min(x0, x);
            x1 = Math.Max(x1, x);
            y0 = Math.Min(y0, y);
            y1 = Math.Max(y1, y);
            if (x == 0 || !inside.Contains(i - 1)) edges++;
            if (x == w - 1 || !inside.Contains(i + 1)) edges++;
            if (y == 0 || !inside.Contains(i - w)) edges++;
            if (y == h - 1 || !inside.Contains(i + w)) edges++;
        }
        var perimeter = MathF.PI / 4f * edges;
        var circularity = MathF.Min(1f, 4f * MathF.PI * area / (perimeter * perimeter));

        // The ring just outside the footprint: 1 < distance ≤ 1 + max(2, radius).
        var radius = MathF.Sqrt(area / MathF.PI);
        var ringWidth = MathF.Max(2f, radius);
        var margin = (int)MathF.Ceiling(1f + ringWidth) + 1;
        int rx0 = Math.Max(0, x0 - margin), ry0 = Math.Max(0, y0 - margin);
        int rx1 = Math.Min(w - 1, x1 + margin), ry1 = Math.Min(h - 1, y1 + margin);
        int rw = rx1 - rx0 + 1, rh = ry1 - ry0 + 1;
        var sources = new bool[rw * rh];
        foreach (var i in texels)
            sources[(i / w - ry0) * rw + i % w - rx0] = true;
        var field = DistanceTransform.Compute(sources, rw, rh);
        var ringL = new List<float>();
        var ringA = new List<float>();
        var ringTotal = 0;
        for (var y = 0; y < rh; y++)
        {
            for (var x = 0; x < rw; x++)
            {
                var d = field.Distance[y * rw + x];
                if (!(d > 1f && d <= 1f + ringWidth))
                    continue;
                ringTotal++;
                var i = (ry0 + y) * w + rx0 + x;
                if (c.Weight[i] <= 0 || claimed[i])
                    continue;
                ringL.Add(c.L[i]);
                ringA.Add(c.A[i]);
            }
        }
        if (ringTotal == 0 || ringL.Count < c.Options.MinRingCoverage * ringTotal || ringL.Count < 4)
        {
            reason = "edge";
            return null;
        }

        double sumL = 0, sumA = 0;
        foreach (var i in texels)
        {
            sumL += c.L[i];
            sumA += c.A[i];
        }
        var baseL = Median(ringL);
        var baseA = Median(ringA);
        var deltaL = baseL - (float)(sumL / area);
        var deltaA = (float)(sumA / area) - baseA;
        var spreadL = 1.4826f * Mad(ringL, baseL);
        var spreadA = 1.4826f * Mad(ringA, baseA);

        if (area > c.MaxArea)
        {
            reason = "large";
            return null;
        }
        if (circularity <= c.Options.MinCircularity)
        {
            reason = "elongated";
            return null;
        }
        var contrastL = deltaL > c.Options.DeltaL;
        var contrastA = deltaA > c.Options.DeltaA;
        if (!contrastL && !contrastA)
        {
            reason = "faint";
            return null;
        }
        var gate = c.Options.MinRingContrast;
        var passL = contrastL && (gate <= 0 || deltaL > gate * spreadL) && Isolated(ringL, baseL, -deltaL, c.Options.MaxRingShare);
        var passA = contrastA && (gate <= 0 || deltaA > gate * spreadA) && Isolated(ringA, baseA, deltaA, c.Options.MaxRingShare);
        if (!passL && !passA)
        {
            reason = "texture";
            return null;
        }

        reason = "";
        return new BlemishCandidate
        {
            X = (float)(sx / area),
            Y = (float)(sy / area),
            BoxX = x0,
            BoxY = y0,
            BoxWidth = x1 - x0 + 1,
            BoxHeight = y1 - y0 + 1,
            AreaPx = area,
            Circularity = circularity,
            DeltaL = deltaL,
            DeltaA = deltaA,
            Score = MathF.Max(passL ? deltaL / c.Options.DeltaL : 0f, passA ? deltaA / c.Options.DeltaA : 0f),
            Channel = passL && passA ? BlemishChannel.Both : passL ? BlemishChannel.Dark : BlemishChannel.Red,
            ScalePx = sigma,
            RingSpreadL = spreadL,
            RingSpreadA = spreadA,
            Texels = [.. texels],
        };
    }

    /// <summary>The mean of the valid texels in the 3×3 block around (x, y); the texel itself when none of them is valid.</summary>
    private static float Box3(Context c, float[] plane, int x, int y)
    {
        float sum = 0;
        var count = 0;
        for (var yy = Math.Max(0, y - 1); yy <= Math.Min(c.Height - 1, y + 1); yy++)
        {
            for (var xx = Math.Max(0, x - 1); xx <= Math.Min(c.Width - 1, x + 1); xx++)
            {
                var i = yy * c.Width + xx;
                if (c.Weight[i] > 0)
                {
                    sum += plane[i];
                    count++;
                }
            }
        }
        return count > 0 ? sum / count : plane[y * c.Width + x];
    }

    /// <summary>
    /// True when at most <paramref name="maxShare"/> of the ring lies at least halfway from the
    /// base toward the blob's own level (base + <paramref name="contrast"/>, signed).
    /// </summary>
    private static bool Isolated(List<float> ring, float baseValue, float contrast, float maxShare)
    {
        if (maxShare >= 1f)
            return true;
        var half = 0.5f * contrast;
        var count = 0;
        foreach (var v in ring)
        {
            if (half < 0 ? v - baseValue <= half : v - baseValue >= half)
                count++;
        }
        return count <= maxShare * ring.Count;
    }

    internal static float Median(List<float> values)
    {
        values.Sort();
        var m = values.Count / 2;
        return values.Count % 2 == 1 ? values[m] : 0.5f * (values[m - 1] + values[m]);
    }

    internal static float Mad(List<float> values, float median)
    {
        var deviations = values.Select(v => MathF.Abs(v - median)).ToList();
        return Median(deviations);
    }
}
