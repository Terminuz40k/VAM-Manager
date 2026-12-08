using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Fill;

/// <summary>Settings of <see cref="PatchFill"/>. Defaults follow docs/phase2/SPEC.md 5.3.</summary>
public sealed class PatchFillOptions
{
    /// <summary>Weight of the luminance detail in the guide (SPEC 5.3: diffuse L dominates).</summary>
    public const float DefaultLuminanceWeight = 1f;

    /// <summary>Weight of each of the two colour-difference detail planes in the guide.</summary>
    public const float DefaultChromaWeight = 0.3f;

    /// <summary>σ of the base/detail split in texels; 0 means 24 px × s (s = tile width ÷ 4096), at least 1.</summary>
    public float BaseSigma { get; init; }

    public float LuminanceWeight { get; init; } = DefaultLuminanceWeight;

    public float ChromaWeight { get; init; } = DefaultChromaWeight;

    /// <summary>The detail completion's settings, the seed included.</summary>
    public PatchMatchOptions PatchMatch { get; init; } = new();

    /// <summary>The base layer's membrane solve.</summary>
    public HarmonicFillOptions Harmonic { get; init; } = new();

    /// <summary>24 px at 4096, scaled with the tile, at least 1.</summary>
    public static float DefaultBaseSigma(int tileWidth) => Math.Max(1f, 24f * tileWidth / 4096f);

    public void Validate()
    {
        if (!float.IsFinite(BaseSigma) || BaseSigma < 0 || BaseSigma > 1024)
            throw new ArgumentException($"The base σ is 0 (automatic) to 1024 texels, not {BaseSigma}.", nameof(BaseSigma));
        if (!float.IsFinite(LuminanceWeight) || LuminanceWeight <= 0)
            throw new ArgumentException($"The luminance weight is above 0, not {LuminanceWeight}.", nameof(LuminanceWeight));
        if (!float.IsFinite(ChromaWeight) || ChromaWeight < 0)
            throw new ArgumentException($"The chroma weight is 0 or more, not {ChromaWeight}.", nameof(ChromaWeight));
        ArgumentNullException.ThrowIfNull(PatchMatch);
        ArgumentNullException.ThrowIfNull(Harmonic);
        PatchMatch.Validate();
    }
}

/// <summary>What <see cref="PatchFill.Fill"/> produced.</summary>
public sealed class PatchFillResult(PlanarImage image, PatchMatchResult match, HarmonicSolveStats baseStats, bool baseConverged, float baseSigma)
{
    /// <summary>The filled image: targets replaced, every other texel bit-identical to the source.</summary>
    public PlanarImage Image { get; } = image;

    /// <summary>The correspondence, its donor check and the pyramid statistics.</summary>
    public PatchMatchResult Match { get; } = match;

    /// <summary>The worst channel of the base layer's membrane solve.</summary>
    public HarmonicSolveStats BaseStats { get; } = baseStats;

    public bool BaseConverged { get; } = baseConverged;

    public float BaseSigma { get; } = baseSigma;
}

/// <summary>
/// The fill engine of docs/phase2/SPEC.md 5.3 for one map: split into base and detail, fill the base
/// with the harmonic (membrane) fill (policy <c>replace</c>), complete the detail with PatchMatch on a
/// guide made of the map's own detail, and put base and donor detail back together in the hole.
/// </summary>
/// <remarks>
/// The guide stacks the luminance detail (weight <see cref="PatchFillOptions.LuminanceWeight"/>) and,
/// for colour maps, the R − G and B − G detail (each <see cref="PatchFillOptions.ChromaWeight"/>), so
/// luminance dominates the match. Every channel then takes its detail from the same donor. Texels
/// outside the hole are copied bit-identical; texels in the hole whose island has no allowed donor get
/// the base alone. Islands come from <c>constraints.Islands</c> or, if that is null, from the
/// connected components of <c>valid</c>. Feathering, re-padding and the other maps of the tile are
/// in <see cref="MultiMapFill"/> (T3-3).
/// </remarks>
public static class PatchFill
{
    /// <summary>Fills the texels above 0.5 in <paramref name="mask"/> that lie on an island.</summary>
    /// <param name="valid">The island mask (above 0.5 = island); null means the whole image is one island.</param>
    /// <param name="constraints">Donor region, exclusion, radius and frame rules; its <c>Islands</c> may be null.</param>
    public static PatchFillResult Fill(PlanarImage image, float[] mask, float[]? valid = null, DonorConstraints? constraints = null, PatchFillOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(mask);
        options ??= new PatchFillOptions();
        options.Validate();
        constraints ??= new DonorConstraints();
        int w = image.Width, h = image.Height, n = w * h;
        if (mask.Length != n)
            throw new ArgumentException($"The mask holds {mask.Length} values; {w}×{h} needs {n}.", nameof(mask));
        if (valid is not null && valid.Length != n)
            throw new ArgumentException($"The valid plane holds {valid.Length} values; {w}×{h} needs {n}.", nameof(valid));
        for (var c = 0; c < image.Channels; c++)
        {
            if (!DonorRules.AllFinite(image[c]))
                throw new ArgumentException($"Channel {c} of the image holds a value that isn't a finite number (NaN or infinity); nothing was filled.", nameof(image));
        }
        if (!DonorRules.AllFinite(mask))
            throw new ArgumentException("The mask holds a value that isn't a finite number.", nameof(mask));
        if (valid is not null && !DonorRules.AllFinite(valid))
            throw new ArgumentException("The valid plane holds a value that isn't a finite number.", nameof(valid));

        // One threshold for everything: above 0.5.
        var hole = new float[n];
        var validPlane = new float[n];
        for (var i = 0; i < n; i++)
        {
            hole[i] = mask[i] > 0.5f ? 1f : 0f;
            validPlane[i] = valid is null || valid[i] > 0.5f ? 1f : 0f;
        }
        var islands = Islands(constraints.Islands, valid, validPlane, w, h);
        var resolved = new DonorConstraints
        {
            Islands = islands,
            Exclusion = constraints.Exclusion,
            DonorRegion = constraints.DonorRegion,
            DonorRadius = constraints.DonorRadius,
            Frame = constraints.Frame,
            MaxAngleDegrees = constraints.MaxAngleDegrees,
        };
        var rules = new DonorRules(w, h, hole, resolved);

        // Base and detail, the base blurred from known texels only so the blemish doesn't leak into it.
        var known = new float[n];
        var targetPlane = new float[n];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                var target = rules.IsTarget(i);
                targetPlane[i] = target ? 1f : 0f;
                known[i] = target || rules.Island(i) < 0 ? 0f : 1f;
            }
        });
        var sigma = options.BaseSigma > 0 ? options.BaseSigma : PatchFillOptions.DefaultBaseSigma(w);
        var patch = options.PatchMatch.PatchSize > 0 ? options.PatchMatch.PatchSize | 1 : PatchMatchOptions.DefaultPatchSize(w);
        var layers = SplitPerIsland(image, known, rules, sigma, patch);

        var membrane = HarmonicFill.Create(targetPlane, w, h, IslandPlane(rules, n), options.Harmonic);
        var baseFilled = membrane.Fill(layers.Base, out var baseStats);

        var match = PatchMatch.Fill(w, h, Guide(layers.Detail, options), hole, resolved, options.PatchMatch);

        var result = image.Clone();
        var donor = match.Correspondence.Donor;
        for (var c = 0; c < image.Channels; c++)
        {
            float[] output = result[c], filledBase = baseFilled[c], detail = layers.Detail[c];
            for (var i = 0; i < n; i++)
            {
                if (!rules.IsTarget(i))
                    continue;
                var d = donor[i];
                output[i] = d >= 0 ? filledBase[i] + detail[d] : filledBase[i];
            }
        }
        return new PatchFillResult(result, match, baseStats, membrane.Converged(baseStats), sigma);
    }

    /// <summary>
    /// Base and detail with each island blurred on its own, so a neighbouring island (or the light
    /// outline some tiles draw round their islands) never bleeds into the base across a gutter. Only
    /// what the fill reads is split: islands holding a target, inside the region PatchMatch works in
    /// (the hole's bounding box grown by the donor radius and the patch, or covering the donor
    /// region), blurred over that region grown by the Gaussian's reach so the result there is the
    /// same as a whole-tile blur. Elsewhere base and detail stay 0.
    /// </summary>
    internal static FrequencyLayers SplitPerIsland(PlanarImage image, float[] known, DonorRules rules, float sigma, int patch)
    {
        int w = image.Width, h = image.Height;
        var baseLayer = image.CreateLike();
        var detail = image.CreateLike();

        // The region PatchMatch reads (as its engine computes it).
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (var i = 0; i < known.Length; i++)
        {
            if (!rules.IsTarget(i))
                continue;
            int x = i % w, y = i / w;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }
        if (maxX < 0)
            return new FrequencyLayers(baseLayer, detail);
        var r = patch / 2;
        var margin = r + 1 + (rules.HasRegion ? 0 : (int)Math.Ceiling(rules.Radius));
        int rx0 = Math.Max(0, minX - margin), ry0 = Math.Max(0, minY - margin);
        int rx1 = Math.Min(w - 1, maxX + margin), ry1 = Math.Min(h - 1, maxY + margin);
        if (rules.HasRegion)
        {
            for (var i = 0; i < known.Length; i++)
            {
                if (!rules.IsDonorTexel(i))
                    continue;
                int x = i % w, y = i / w;
                rx0 = Math.Min(rx0, Math.Max(0, x - r - 1));
                rx1 = Math.Max(rx1, Math.Min(w - 1, x + r + 1));
                ry0 = Math.Min(ry0, Math.Max(0, y - r - 1));
                ry1 = Math.Max(ry1, Math.Min(h - 1, y + r + 1));
            }
        }
        var reach = Gaussian.Radius(sigma);
        int bx0 = Math.Max(0, rx0 - reach), by0 = Math.Max(0, ry0 - reach);
        int bx1 = Math.Min(w - 1, rx1 + reach), by1 = Math.Min(h - 1, ry1 + reach);

        // Islands holding a target, and each one's bounding box inside the blur region.
        var boxes = new SortedDictionary<int, (int X0, int Y0, int X1, int Y1)>();
        for (var y = ry0; y <= ry1; y++)
        {
            for (var x = rx0; x <= rx1; x++)
            {
                var i = y * w + x;
                if (rules.IsTarget(i))
                    boxes[rules.Island(i)] = (w, h, -1, -1);
            }
        }
        for (var y = by0; y <= by1; y++)
        {
            for (var x = bx0; x <= bx1; x++)
            {
                var island = rules.Island(y * w + x);
                if (island < 0 || !boxes.TryGetValue(island, out var b))
                    continue;
                boxes[island] = (Math.Min(b.X0, x), Math.Min(b.Y0, y), Math.Max(b.X1, x), Math.Max(b.Y1, y));
            }
        }

        foreach (var (island, (ix0, iy0, ix1, iy1)) in boxes)
        {
            // The texels written (the island's box inside the region PatchMatch reads), and round
            // them the blur's reach: the crop must not end at the island's own edge, or the blur's
            // clamped border would repeat island texels where the tile has gutter (weight 0).
            int wx0 = Math.Max(ix0, rx0), wy0 = Math.Max(iy0, ry0), wx1 = Math.Min(ix1, rx1), wy1 = Math.Min(iy1, ry1);
            if (wx0 > wx1 || wy0 > wy1)
                continue;
            int x0 = Math.Max(0, wx0 - reach), y0 = Math.Max(0, wy0 - reach);
            int x1 = Math.Min(w - 1, wx1 + reach), y1 = Math.Min(h - 1, wy1 + reach);
            int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
            var whole = bw == w && bh == h;
            var weight = new float[bw * bh];
            Parallel.For(0, bh, y =>
            {
                for (var x = 0; x < bw; x++)
                {
                    var i = (y0 + y) * w + x0 + x;
                    weight[y * bw + x] = rules.Island(i) == island ? known[i] : 0f;
                }
            });
            var crop = image;
            if (!whole)
            {
                crop = new PlanarImage(bw, bh, image.Channels);
                for (var c = 0; c < image.Channels; c++)
                {
                    float[] from = image[c], to = crop[c];
                    Parallel.For(0, bh, y => Array.Copy(from, (y0 + y) * w + x0, to, y * bw, bw));
                }
            }
            var blurred = MaskedGaussian.Blur(crop, weight, sigma);
            // Write back only inside the region PatchMatch reads; the margin was there for the blur.
            for (var c = 0; c < image.Channels; c++)
            {
                float[] source = image[c], blur = blurred[c], b = baseLayer[c], d = detail[c];
                Parallel.For(wy0, wy1 + 1, y =>
                {
                    for (var x = wx0; x <= wx1; x++)
                    {
                        var i = y * w + x;
                        if (rules.Island(i) != island)
                            continue;
                        var v = blur[(y - y0) * bw + x - x0];
                        b[i] = v;
                        d[i] = source[i] - v;
                    }
                });
            }
        }
        return new FrequencyLayers(baseLayer, detail);
    }

    /// <summary>The weighted guide planes made from a detail layer.</summary>
    public static IReadOnlyList<GuidePlane> Guide(PlanarImage detail, PatchFillOptions options)
    {
        var n = detail.PixelCount;
        if (detail.Channels < 3)
        {
            var planes = new List<GuidePlane> { new(detail[0], options.LuminanceWeight) };
            return planes;
        }
        float[] lum = new float[n], rg = new float[n], bg = new float[n];
        float[] r = detail[0], g = detail[1], b = detail[2];
        for (var i = 0; i < n; i++)
        {
            lum[i] = 0.2126f * r[i] + 0.7152f * g[i] + 0.0722f * b[i];
            rg[i] = r[i] - g[i];
            bg[i] = b[i] - g[i];
        }
        var guide = new List<GuidePlane> { new(lum, options.LuminanceWeight) };
        if (options.ChromaWeight > 0)
        {
            guide.Add(new GuidePlane(rg, options.ChromaWeight));
            guide.Add(new GuidePlane(bg, options.ChromaWeight));
        }
        return guide;
    }

    /// <summary>
    /// Island ids: the given ones (gutter wherever <paramref name="valid"/> says so), the connected
    /// components of the valid plane, or null (one island) when there is neither.
    /// </summary>
    private static int[]? Islands(int[]? given, float[]? valid, float[] validPlane, int w, int h)
    {
        if (given is not null)
        {
            if (given.Length != w * h)
                throw new ArgumentException($"Islands holds {given.Length} values; {w}×{h} needs {w * h}.", nameof(given));
            if (valid is null)
                return given;
            var masked = (int[])given.Clone();
            for (var i = 0; i < masked.Length; i++)
            {
                if (validPlane[i] <= 0.5f)
                    masked[i] = -1;
            }
            return masked;
        }
        if (valid is null)
            return null;
        var labels = Morphology.Label(validPlane, w, h).Labels;
        var islands = new int[labels.Length];
        for (var i = 0; i < islands.Length; i++)
            islands[i] = labels[i] - 1;
        return islands;
    }

    private static float[] IslandPlane(DonorRules rules, int n)
    {
        var plane = new float[n];
        for (var i = 0; i < n; i++)
            plane[i] = rules.Island(i) >= 0 ? 1f : 0f;
        return plane;
    }
}
