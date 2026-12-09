using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Cleanup;

/// <summary>Which way a normal-map blemish points: a raised bump (negative curvature) or a pit (positive).</summary>
public static class NormalRelief
{
    public const string Raised = "raised";
    public const string Pit = "pit";
}

/// <summary>One blemish candidate on a normal map (docs/phase2/SPEC.md 8.3). Positions are in texels, row 0 at the top.</summary>
public sealed class NormalBlemishCandidate
{
    /// <summary>1-based, in output order (highest score first).</summary>
    public int Index { get; internal set; }

    public float X { get; init; }

    public float Y { get; init; }

    public int BoxX { get; init; }

    public int BoxY { get; init; }

    public int BoxWidth { get; init; }

    public int BoxHeight { get; init; }

    /// <summary>Footprint area in texels: the core grown by its own radius (see <see cref="CoreAreaPx"/>).</summary>
    public int AreaPx { get; init; }

    /// <summary>The core: the connected texels at half the peak curvature or more. Area and roundness are checked on it.</summary>
    public int CoreAreaPx { get; init; }

    public float RadiusPx => MathF.Sqrt(AreaPx / MathF.PI);

    public float Circularity { get; init; }

    /// <summary><see cref="NormalRelief"/>: raised or pit.</summary>
    public string Relief { get; init; } = NormalRelief.Raised;

    /// <summary>The peak curvature in robust standard deviations of the tile's curvature at that scale (always positive).</summary>
    public float Response { get; init; }

    /// <summary><see cref="Response"/> / threshold: at least 1.</summary>
    public float Score { get; init; }

    /// <summary>The smoothing σ (px at this tile) with the strongest response at the peak.</summary>
    public float ScalePx { get; init; }

    /// <summary>The peak's curvature κ at that scale (1/px), signed: negative raised, positive pit.</summary>
    public float Curvature { get; init; }

    /// <summary>The robust spread of the response in the ring around the footprint (noise units).</summary>
    public float RingSpread { get; init; }

    /// <summary>The footprint's texel indices (y × width + x), in flood order.</summary>
    public int[] Texels { get; init; } = [];
}

/// <summary>The result of <see cref="NormalBlemishDetector.Detect"/>.</summary>
public sealed class NormalBlemishDetection
{
    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>Highest score first.</summary>
    public required IReadOnlyList<NormalBlemishCandidate> Candidates { get; init; }

    /// <summary>1 on every candidate's footprint, else 0.</summary>
    public required float[] Mask { get; init; }

    /// <summary>Per texel, the signed response in noise units (negative raised, positive pit) at the scale where it is strongest.</summary>
    public required float[] Response { get; init; }

    /// <summary>Blobs looked at and turned down, by reason (small, large, open, elongated, faint, texture, edge, overlap, lobe, crowded).</summary>
    public required IReadOnlyDictionary<string, int> Rejected { get; init; }

    /// <summary>The σ values used, px at this tile.</summary>
    public required float[] Scales { get; init; }

    /// <summary>The curvature noise (robust standard deviation, 1/px) per scale, after the floor.</summary>
    public required float[] Noise { get; init; }
}

/// <summary>
/// Normal-map blemish detection (docs/phase2/SPEC.md 8.3): blobs of curvature κ (5.2) at the
/// diffuse detection's scales, measured against the tile's own curvature noise.
/// <list type="number">
/// <item>The normal map is decoded to slopes (p, q). Gutter and excluded texels get weight 0 and
/// every blur is masked, as in 8.2.</item>
/// <item>For each σ (2 to 12 px × s, √2 steps), the slopes are masked-blurred (incrementally) and
/// κ = ∂p/∂u + ∂q/∂v taken by central differences; texels whose stencil touches weight 0 get
/// none. The noise at that scale is the robust spread (1.4826 × MAD) of κ over a fixed sample of
/// valid texels, floored at <see cref="NormalBlemishOptions.MinNoise"/> / σ². The response is
/// κ / noise; per texel the scale with the largest |response| is kept, with its sign.</item>
/// <item>Connected regions where the response reaches <see cref="NormalBlemishOptions.SeedFactor"/>
/// × the threshold (raised and pits labelled apart) are looked at, strongest first. Each is
/// segmented at half its peak (flood fill over texels of the same sign; past 4σ it is a fold, not a
/// spot), then kept when the peak exceeds the threshold, the area and circularity are in range,
/// the peak exceeds the ring's response spread (texture gate) and the ring is isolated, as for 8.2.
/// Crowded candidates are dropped as in 8.2.</item>
/// </list>
/// Deterministic: per-texel work runs in parallel, everything after it in a fixed order.
/// </summary>
public static class NormalBlemishDetector
{
    /// <summary>At most this many texels are sampled per scale for the noise estimate (every k-th valid texel).</summary>
    public const int NoiseSamples = 1 << 20;

    /// <summary>|κ| is capped at this many tile noise units before the local mean, so a strong blob barely raises the local noise around itself.</summary>
    public const float LocalClip = 4f;

    /// <param name="normal">The normal map, values 0..1 (3 or 4 channels), at the tile resolution.</param>
    /// <param name="convention">The green channel's direction.</param>
    /// <param name="valid">Island texels: above 0.5 is skin. Null means every texel.</param>
    /// <param name="exclude">Exclusion mask: 0.5 or more is left out. Null means none.</param>
    public static NormalBlemishDetection Detect(PlanarImage normal, NormalConvention convention, float[]? valid, float[]? exclude, NormalBlemishOptions? options = null)
    {
        var slopes = NormalSlopes.Decode(SafeNormal(normal), convention);
        return DetectSlopes(slopes, valid, exclude, options);
    }

    /// <summary>As <see cref="Detect"/>, on slopes already decoded (2 planes, p and q).</summary>
    public static NormalBlemishDetection DetectSlopes(PlanarImage slopes, float[]? valid, float[]? exclude, NormalBlemishOptions? options = null)
    {
        options ??= NormalBlemishOptions.Default;
        options.Validate();
        if (slopes.Channels != 2)
            throw new ArgumentException($"Slopes have 2 planes; this image has {slopes.Channels}.", nameof(slopes));
        int w = slopes.Width, h = slopes.Height, n = w * h;
        if (valid is not null && valid.Length != n)
            throw new ArgumentException($"The island mask has {valid.Length} values; the normal map has {n}.", nameof(valid));
        if (exclude is not null && exclude.Length != n)
            throw new ArgumentException($"The exclusion mask has {exclude.Length} values; the normal map has {n}.", nameof(exclude));

        var weight = new float[n];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                var ok = (valid is null || valid[i] > 0.5f) && (exclude is null || !(exclude[i] >= 0.5f))
                    && float.IsFinite(slopes[0][i]) && float.IsFinite(slopes[1][i]);
                weight[i] = ok ? 1f : 0f;
            }
        });

        var scales = options.Scales(w);
        var (response, scaleIndex, kappaAtPeak, noise) = Responses(slopes, weight, w, h, scales, options);

        var threshold = options.Threshold;
        var raisedSeeds = new float[n];
        var pitSeeds = new float[n];
        var seedLevel = options.SeedFactor * threshold;
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                raisedSeeds[i] = -response[i] >= seedLevel ? 1f : 0f;
                pitSeeds[i] = response[i] >= seedLevel ? 1f : 0f;
            }
        });
        var blobs = new List<(int Peak, float Strength)>();
        foreach (var seeds in new[] { raisedSeeds, pitSeeds })
        {
            var components = Morphology.Label(seeds, w, h);
            var peaks = new int[components.Count + 1];
            Array.Fill(peaks, -1);
            for (var i = 0; i < n; i++)
            {
                var label = components.Labels[i];
                if (label != 0 && (peaks[label] < 0 || MathF.Abs(response[i]) > MathF.Abs(response[peaks[label]])))
                    peaks[label] = i;
            }
            for (var label = 1; label <= components.Count; label++)
                blobs.Add((peaks[label], MathF.Abs(response[peaks[label]])));
        }
        raisedSeeds = pitSeeds = null!;
        var order = blobs.OrderByDescending(b => b.Strength).ThenBy(b => b.Peak).ToList();

        var s = w / (float)BlemishOptions.ReferenceResolution;
        var context = new Context(w, h, response, weight, options, s);
        var claimed = new bool[n];
        var rejected = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var candidates = new List<NormalBlemishCandidate>();
        foreach (var (peak, _) in order)
        {
            var sigma = scales[scaleIndex[peak]];
            // The curvature of a bump has a ring of the opposite sign around its core (its foot), and
            // a pit has a rim: a weaker opposite blob that peaks within that ring of a candidate is
            // part of it, not a blemish of its own.
            float px = peak % w, py = peak / w;
            var pitPeak = response[peak] > 0;
            if (candidates.Any(c => (c.Relief == NormalRelief.Pit) != pitPeak
                && (c.X - px) * (c.X - px) + (c.Y - py) * (c.Y - py) <= Lobe(c) * Lobe(c)))
            {
                rejected["lobe"] = rejected.GetValueOrDefault("lobe") + 1;
                continue;
            }
            var candidate = Measure(context, peak, sigma, kappaAtPeak[peak], claimed, out var reason);
            if (candidate is null)
            {
                rejected[reason] = rejected.GetValueOrDefault(reason) + 1;
                continue;
            }
            foreach (var i in candidate.Texels)
                claimed[i] = true;
            candidates.Add(candidate);
        }

        candidates = BlemishDetector.Uncrowd(candidates, c => c.X, c => c.Y, c => c.Score,
            options.CrowdRadiusPx * s, options.CrowdCount, options.CrowdRatio, rejected);
        var mask = new float[n];
        foreach (var candidate in candidates)
        {
            foreach (var i in candidate.Texels)
                mask[i] = 1f;
        }
        var sorted = candidates.OrderByDescending(c => c.Score).ThenBy(c => c.BoxY).ThenBy(c => c.BoxX).ToList();
        for (var k = 0; k < sorted.Count; k++)
            sorted[k].Index = k + 1;
        return new NormalBlemishDetection
        {
            Width = w,
            Height = h,
            Candidates = sorted,
            Mask = mask,
            Response = response,
            Rejected = rejected,
            Scales = scales,
            Noise = noise,
        };
    }

    /// <summary>How far from a candidate's centre its opposite-sign ring reaches: its radius plus 3σ of its scale.</summary>
    private static float Lobe(NormalBlemishCandidate c) => c.RadiusPx + 3f * c.ScalePx + 1f;

    /// <summary>NaN and infinity become 0.5 (a flat normal) and every value is clamped to 0..1.</summary>
    private static PlanarImage SafeNormal(PlanarImage image)
    {
        if (image.Channels < 3)
            throw new ArgumentException($"A normal map needs 3 or 4 channels; this one has {image.Channels}.", nameof(image));
        var result = new PlanarImage(image.Width, image.Height, 3);
        for (var c = 0; c < 3; c++)
        {
            float[] source = image[c], target = result[c];
            var flat = c == 2 ? 1f : 0.5f;
            Parallel.For(0, image.Height, y =>
            {
                for (int i = y * image.Width, end = i + image.Width; i < end; i++)
                    target[i] = float.IsFinite(source[i]) ? Math.Clamp(source[i], 0f, 1f) : flat;
            });
        }
        return result;
    }

    /// <summary>
    /// Per texel, the response κ/noise with the largest magnitude over the scales (signed), the
    /// scale it came from and κ there; and the noise per scale. The masked blurs are built
    /// incrementally (blurring a blur at σ1 by √(σ2² − σ1²) gives the blur at σ2).
    /// </summary>
    private static (float[] Response, byte[] Scale, float[] Kappa, float[] Noise) Responses(PlanarImage slopes, float[] weight, int w, int h, float[] scales, NormalBlemishOptions options)
    {
        var n = w * h;
        var numP = new float[n];
        var numQ = new float[n];
        var den = (float[])weight.Clone();
        for (var i = 0; i < n; i++)
        {
            numP[i] = weight[i] > 0 ? slopes[0][i] : 0f;
            numQ[i] = weight[i] > 0 ? slopes[1][i] : 0f;
        }
        // Valid stencil: the texel and its four neighbours carry weight (as NormalSlopes.Curvature).
        var stencil = new bool[n];
        Parallel.For(0, h, y =>
        {
            int up = Math.Max(0, y - 1), down = Math.Min(h - 1, y + 1);
            for (var x = 0; x < w; x++)
            {
                int left = Math.Max(0, x - 1), right = Math.Min(w - 1, x + 1);
                stencil[y * w + x] = weight[y * w + x] > 0 && weight[y * w + left] > 0 && weight[y * w + right] > 0
                    && weight[up * w + x] > 0 && weight[down * w + x] > 0;
            }
        });
        var sampleIndex = SampleIndices(stencil);

        var scratch = new float[n];
        var p = new float[n];
        var q = new float[n];
        var kappa = new float[n];
        var response = new float[n];
        var bestKappa = new float[n];
        var scaleOf = new byte[n];
        var noise = new float[scales.Length];
        var scale = w / (float)BlemishOptions.ReferenceResolution;
        var current = 0f;
        for (var j = 0; j < scales.Length; j++)
        {
            var step = MathF.Sqrt(MathF.Max(0f, scales[j] * scales[j] - current * current));
            Gaussian.Blur(numP, numP, w, h, step, scratch);
            Gaussian.Blur(numQ, numQ, w, h, step, scratch);
            Gaussian.Blur(den, den, w, h, step, scratch);
            current = scales[j];
            Parallel.For(0, h, y =>
            {
                for (int i = y * w, end = i + w; i < end; i++)
                {
                    var d = den[i];
                    p[i] = d > MaskedGaussian.MinWeight ? numP[i] / d : 0f;
                    q[i] = d > MaskedGaussian.MinWeight ? numQ[i] / d : 0f;
                }
            });
            Parallel.For(0, h, y =>
            {
                int up = Math.Max(0, y - 1), down = Math.Min(h - 1, y + 1);
                for (var x = 0; x < w; x++)
                {
                    var i = y * w + x;
                    if (!stencil[i])
                    {
                        kappa[i] = 0f;
                        continue;
                    }
                    int left = Math.Max(0, x - 1), right = Math.Min(w - 1, x + 1);
                    // +v is up the image (−y): ∂q/∂v = −∂q/∂y (SPEC 5.2). Interior texels only (the stencil), so the steps are 2.
                    kappa[i] = 0.5f * (p[y * w + right] - p[y * w + left]) - 0.5f * (q[down * w + x] - q[up * w + x]);
                }
            });

            var sample = new float[sampleIndex.Length];
            for (var k = 0; k < sample.Length; k++)
                sample[k] = kappa[sampleIndex[k]];
            var noiseAt = MathF.Max(RobustSpread(sample), options.MinNoise / (scales[j] * scales[j]));
            noise[j] = noiseAt;

            // Local noise: 1.2533 × the masked mean |κ| over a wide window (for Gaussian noise that is
            // its standard deviation). p and q are free now and hold the numerator and the weight.
            var localSigma = options.LocalNoiseSigmaPx > 0 ? MathF.Max(options.LocalNoiseSigmaPx * scale, 4f * scales[j]) : 0f;
            var clip = LocalClip * noiseAt; // a blob doesn't raise its own local noise: |κ| is capped first
            if (localSigma > 0)
            {
                Parallel.For(0, h, y =>
                {
                    for (int i = y * w, end = i + w; i < end; i++)
                    {
                        p[i] = stencil[i] ? MathF.Min(MathF.Abs(kappa[i]), clip) : 0f;
                        q[i] = stencil[i] ? 1f : 0f;
                    }
                });
                Gaussian.Blur(p, p, w, h, localSigma, scratch);
                Gaussian.Blur(q, q, w, h, localSigma, scratch);
            }
            var index = (byte)j;
            Parallel.For(0, h, y =>
            {
                for (int i = y * w, end = i + w; i < end; i++)
                {
                    if (!stencil[i])
                        continue;
                    var local = localSigma > 0 && q[i] > MaskedGaussian.MinWeight ? 1.2533f * p[i] / q[i] : 0f;
                    var r = kappa[i] / MathF.Max(noiseAt, local);
                    if (MathF.Abs(r) > MathF.Abs(response[i]))
                    {
                        response[i] = r;
                        bestKappa[i] = kappa[i];
                        scaleOf[i] = index;
                    }
                }
            });
        }
        return (response, scaleOf, bestKappa, noise);
    }

    /// <summary>Every k-th texel where the stencil holds, k chosen so at most <see cref="NoiseSamples"/> are taken: fixed, so the result is deterministic.</summary>
    private static int[] SampleIndices(bool[] stencil)
    {
        var count = 0;
        foreach (var ok in stencil)
        {
            if (ok)
                count++;
        }
        var stride = Math.Max(1, (count + NoiseSamples - 1) / NoiseSamples);
        var list = new List<int>(Math.Min(count, NoiseSamples) + 1);
        var seen = 0;
        for (var i = 0; i < stencil.Length; i++)
        {
            if (!stencil[i])
                continue;
            if (seen++ % stride == 0)
                list.Add(i);
        }
        return [.. list];
    }

    /// <summary>1.4826 × the median absolute deviation from the median; 0 for no values.</summary>
    internal static float RobustSpread(float[] values)
    {
        if (values.Length == 0)
            return 0f;
        var sorted = (float[])values.Clone();
        Array.Sort(sorted);
        var median = MedianOfSorted(sorted);
        for (var k = 0; k < sorted.Length; k++)
            sorted[k] = MathF.Abs(sorted[k] - median);
        Array.Sort(sorted);
        return 1.4826f * MedianOfSorted(sorted);
    }

    private static float MedianOfSorted(float[] sorted)
    {
        var m = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[m] : 0.5f * (sorted[m - 1] + sorted[m]);
    }

    private sealed record Context(int Width, int Height, float[] Response, float[] Weight, NormalBlemishOptions Options, float Scale)
    {
        public float MinArea => Options.MinAreaPx * Scale * Scale;

        public float MaxArea => Options.MaxAreaPx * Scale * Scale;
    }

    /// <summary>Segments and measures the blob around <paramref name="peak"/>; null with a reason when it doesn't qualify.</summary>
    private static NormalBlemishCandidate? Measure(Context c, int peak, float sigma, float kappa, bool[] claimed, out string reason)
    {
        int w = c.Width, h = c.Height;
        var plane = c.Response;
        if (claimed[peak])
        {
            reason = "overlap";
            return null;
        }
        var sign = plane[peak] < 0 ? -1f : 1f; // raised bumps are negative; measure as positive
        var peakValue = sign * plane[peak];
        if (!(peakValue > c.Options.Threshold))
        {
            reason = "faint";
            return null;
        }

        // Footprint: flood fill from the peak over texels of the same sign at half the peak or more.
        var level = 0.5f * peakValue;
        var limit = (int)MathF.Ceiling(c.MaxArea);
        var maxReach = 4f * sigma + 4f;
        int bx = peak % w, by = peak / w;
        var texels = new List<int> { peak };
        var seen = new HashSet<int> { peak };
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
                    if (sign * plane[j] >= level)
                    {
                        if ((nx - bx) * (nx - bx) + (ny - by) * (ny - by) > maxReach * maxReach)
                        {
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
        var ring = new List<float>();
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
                ring.Add(MathF.Max(0f, sign * plane[i])); // the opposite-sign rim (a bump's foot) is the blob's own, not texture
            }
        }
        if (ringTotal == 0 || ring.Count < c.Options.MinRingCoverage * ringTotal || ring.Count < 4)
        {
            reason = "edge";
            return null;
        }

        if (circularity <= c.Options.MinCircularity)
        {
            reason = "elongated";
            return null;
        }
        var ringBase = BlemishDetector.Median(ring);
        var spread = 1.4826f * BlemishDetector.Mad(ring, ringBase);
        var gate = c.Options.MinRingContrast;
        var isolated = ring.Count(v => v >= level) <= c.Options.MaxRingShare * ring.Count || c.Options.MaxRingShare >= 1f;
        if ((gate > 0 && !(peakValue - ringBase > gate * spread)) || !isolated)
        {
            reason = "texture";
            return null;
        }

        // The core (half the peak curvature) is the middle of the bump: a dome's curvature halves at
        // half its radius. The footprint is the core grown by its own radius (at least min(2σ, 2 px)), which covers the dome
        // out to its foot, so a fill over the footprint takes the whole bump.
        var grow = MathF.Min(MathF.Max(radius, 2f * sigma), ringWidth); // = the core radius, but at least min(2σ, 2 px): a one-texel core still covers its bump, and the growth stays inside the ring measured above
        var footprint = new List<int>(texels);
        int gx0 = x0, gy0 = y0, gx1 = x1, gy1 = y1;
        for (var y = 0; y < rh; y++)
        {
            for (var x = 0; x < rw; x++)
            {
                var d = field.Distance[y * rw + x];
                if (!(d > 0f && d <= grow))
                    continue;
                int ix = rx0 + x, iy = ry0 + y, i = iy * w + ix;
                if (c.Weight[i] <= 0 || claimed[i])
                    continue;
                footprint.Add(i);
                gx0 = Math.Min(gx0, ix);
                gx1 = Math.Max(gx1, ix);
                gy0 = Math.Min(gy0, iy);
                gy1 = Math.Max(gy1, iy);
            }
        }

        reason = "";
        return new NormalBlemishCandidate
        {
            X = (float)(sx / area),
            Y = (float)(sy / area),
            BoxX = gx0,
            BoxY = gy0,
            BoxWidth = gx1 - gx0 + 1,
            BoxHeight = gy1 - gy0 + 1,
            AreaPx = footprint.Count,
            CoreAreaPx = area,
            Circularity = circularity,
            Relief = sign < 0 ? NormalRelief.Raised : NormalRelief.Pit,
            Response = peakValue,
            Score = peakValue / c.Options.Threshold,
            ScalePx = sigma,
            Curvature = kappa,
            RingSpread = spread,
            Texels = [.. footprint],
        };
    }
}
