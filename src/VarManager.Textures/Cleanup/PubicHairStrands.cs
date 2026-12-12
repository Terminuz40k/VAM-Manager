using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Cleanup;

/// <summary>
/// Settings of <see cref="PubicHairStrands"/> (docs/phase2/SPEC.md 8.6, T7-6). Lengths are px at a
/// 4096 tile and scale with the tile (SPEC 3): lengths by s, areas by s². Every value comes from
/// job.json (the clean job's <c>strand…</c> and <c>mucosa…</c> parameters) and is checked by
/// <see cref="Validate"/>.
/// </summary>
public sealed record PubicStrandOptions
{
    public static readonly PubicStrandOptions Default = new();

    /// <summary>A strand texel is at least this many L* darker than the local skin base.</summary>
    public float DeltaL { get; init; } = 8f;

    /// <summary>
    /// A texel this many L* darker than the base joins a strand when it touches one (hysteresis), so
    /// a strand's soft edge and its faint tip go with it.
    /// </summary>
    public float LowDeltaL { get; init; } = 4f;

    /// <summary>Both levels are at least this many robust spreads of the skin's own darkness (pores, grain).</summary>
    public float NoiseFactor { get; init; } = 3f;

    /// <summary>σ of the masked local skin base, px at 4096 (as pubic detection, SPEC 8.4).</summary>
    public float BaseSigmaPx { get; init; } = 24f;

    /// <summary>Passes of the skin base; each leaves out texels darker than <see cref="BaseKeepDeltaL"/>.</summary>
    public int BaseIterations { get; init; } = 3;

    /// <summary>Texels darker than the base by more than this (L*) are left out of the next base pass.</summary>
    public float BaseKeepDeltaL { get; init; } = 2f;

    /// <summary>Strand groups smaller than this (px² at 4096) are pores, not hair, and are dropped.</summary>
    public float MinAreaPx { get; init; } = 4f;

    /// <summary>The strands are grown by this much (px at 4096) so their soft rim is filled too.</summary>
    public float GrowPx { get; init; } = 1f;

    /// <summary>
    /// Mucosa: a texel whose a* (red) is this much above the skin's a* around it. Pink and red
    /// mucosa never counts as hair and is kept bit-identical (hair is browner than skin, never redder).
    /// 0 turns the colour exclusion off.
    /// </summary>
    public float MucosaDeltaA { get; init; } = 5f;

    /// <summary>σ of the skin's a* the mucosa is measured against, px at 4096.</summary>
    public float MucosaSigmaPx { get; init; } = 48f;

    /// <summary>The mucosa found is grown by this much (px at 4096) before it is kept out.</summary>
    public float MucosaGrowPx { get; init; } = 3f;

    /// <summary>
    /// Mucosa groups smaller than this (px² at 4096) are skin speckle or a reddish knot of hair, not
    /// mucosa (inner labia are thousands of px²; on the review skin knots of 60 to 150 px² inside the
    /// hair read as red and stayed as dots after the clean).
    /// </summary>
    public float MucosaMinAreaPx { get; init; } = 300f;

    /// <summary>
    /// Dense hair (T7-8): a texel this much darker (L*) than the skin over a wide base
    /// (<see cref="DenseSigmaPx"/>) never counts as skin, so a knot of hair as wide as the skin base's
    /// blur doesn't become its own base and stay as a dark blot. 0 turns it off (the torso, as T7-6).
    /// </summary>
    public float DenseDeltaL { get; init; }

    /// <summary>σ of the wide base <see cref="DenseDeltaL"/> is measured against, px at 4096.</summary>
    public float DenseSigmaPx { get; init; } = 72f;

    /// <summary>
    /// Shading (T7-8): where the strands run together into a patch wider than
    /// 2 × <see cref="CoreRadiusPx"/>, the patch must be busy: its fine detail (L* less its 3 px blur) has
    /// at least this spread, or it is smooth shading beside the labia and no hair. Strands that overlap run
    /// together as smoothly, so a patch goes only when it is fainter than <see cref="CoreMaxDeltaL"/> and
    /// either lies against a kept zone or has hardly a strand round it. 0 turns it off (the torso).
    /// </summary>
    public float CoreDetail { get; init; }

    /// <summary>A patch darker than this (mean L* below the skin) is never shading: dense hair.</summary>
    public float CoreMaxDeltaL { get; init; } = 18f;

    /// <summary>Half the width from which strands run together count as a patch, px at 4096.</summary>
    public float CoreRadiusPx { get; init; } = 3f;

    /// <summary>
    /// Whether the kept-out texels still count for the skin base (T7-8). Off (the torso), the skin next
    /// to a kept zone is measured against the skin on its other side only, so shading towards the
    /// labia reads as dark.
    /// </summary>
    public bool KeptInBase { get; init; }

    /// <summary>The settings on the genitals tile (T7-8): dense knots are hair, smooth shading isn't.</summary>
    public static readonly PubicStrandOptions Genitals = new() { DenseDeltaL = 12f, CoreDetail = 1.2f, KeptInBase = true, FollowsDetail = true };

    /// <summary>
    /// On a map below 4096 the strand levels follow <see cref="PubicHairOptions.DetailFade"/> (T7-8): a strand
    /// averaged with the skin beside it is fainter. Off on the torso, which stays as T7-6.
    /// </summary>
    internal bool FollowsDetail { get; init; }

    /// <summary>The levels for a tile at <paramref name="s"/> × 4096.</summary>
    internal PubicStrandOptions At(float s)
    {
        var fade = FollowsDetail ? PubicHairOptions.DetailFade(s) : 1f;
        return fade >= 1f ? this : this with { DeltaL = DeltaL * fade, LowDeltaL = LowDeltaL * fade, BaseKeepDeltaL = BaseKeepDeltaL * fade, CoreDetail = CoreDetail * fade };
    }

    public void Validate()
    {
        static void Check(float value, float min, float max, string name)
        {
            if (!float.IsFinite(value) || value < min || value > max)
                throw new ArgumentException($"{name} is {min} to {max}, not {value}.", name);
        }
        Check(DeltaL, 0.5f, 100f, "strandDeltaL");
        Check(LowDeltaL, 0.5f, 100f, "strandLowDeltaL");
        if (LowDeltaL > DeltaL)
            throw new ArgumentException($"strandLowDeltaL ({LowDeltaL}) is at most strandDeltaL ({DeltaL}).", "strandLowDeltaL");
        Check(NoiseFactor, 0f, 20f, "strandNoiseFactor");
        Check(BaseSigmaPx, 2f, 256f, "strandBaseSigmaPx");
        if (BaseIterations is < 1 or > 8)
            throw new ArgumentException($"The strand base runs 1 to 8 passes, not {BaseIterations}.", nameof(BaseIterations));
        Check(BaseKeepDeltaL, 0.1f, 100f, "strandBaseKeep");
        Check(MinAreaPx, 0f, 10000f, "strandMinAreaPx");
        Check(GrowPx, 0f, 16f, "strandGrowPx");
        Check(MucosaDeltaA, 0f, 100f, "mucosaDeltaA");
        Check(MucosaSigmaPx, 2f, 256f, "mucosaSigmaPx");
        Check(MucosaGrowPx, 0f, 32f, "mucosaGrowPx");
        Check(MucosaMinAreaPx, 0f, 100000f, "mucosaMinAreaPx");
        Check(DenseDeltaL, 0f, 100f, "strandDenseDeltaL");
        Check(DenseSigmaPx, 2f, 512f, "strandDenseSigmaPx");
        Check(CoreDetail, 0f, 100f, "strandCoreDetail");
        Check(CoreRadiusPx, 1f, 64f, "strandCoreRadiusPx");
        Check(CoreMaxDeltaL, 0f, 100f, "strandCoreMaxDeltaL");
    }
}

/// <summary>The strands found by <see cref="PubicHairStrands.Find"/>, over the whole tile.</summary>
public sealed class PubicStrandResult
{
    /// <summary>The strands to fill (0 or 1): found inside the bound and grown (the rim may pass the bound by the growth), never on mucosa or a kept-out texel.</summary>
    public required float[] Strands { get; init; }

    /// <summary>The mucosa kept out (0 or 1), grown; inside the bound's neighbourhood only.</summary>
    public required float[] Mucosa { get; init; }

    /// <summary>Texels at or above the strand level before the hysteresis and growth.</summary>
    public int StrongTexels { get; init; }

    public int StrandTexels { get; init; }

    public int MucosaTexels { get; init; }

    /// <summary>The skin's darkness spread (1.4826 × MAD of base − L* around the bound), L*.</summary>
    public float Spread { get; init; }

    /// <summary>The strand levels used (L*): the larger of the option and the noise factor × spread.</summary>
    public float High { get; init; }

    public float Low { get; init; }
}

/// <summary>
/// The hair strands inside a hair area (docs/phase2/SPEC.md 8.6, T7-6). Pubic hair detection (8.4)
/// finds where the hair is, as closed and hole-filled regions; filling a whole region replaces the
/// skin between the strands and anything else inside it (the vulva drawn on the torso tile). This
/// finds the strands themselves: texels clearly darker (L*) than the masked local skin base, the
/// base taken in passes that leave the dark texels out, joined by hysteresis to their fainter edges,
/// pore-sized groups dropped, grown a texel. Pink or red mucosa (a* above the skin's a* around it)
/// never counts and is reported so the caller can keep it. Deterministic; float32 planes.
/// </summary>
public static class PubicHairStrands
{
    /// <summary>The strands of <paramref name="diffuse"/> inside <paramref name="bound"/>.</summary>
    /// <param name="diffuse">The tile's diffuse, sRGB 0..1, square (3+ channels; 1 or 2 is read as grey: no mucosa test).</param>
    /// <param name="island">Island texels (above 0.5).</param>
    /// <param name="bound">Where strands may be (above 0.5): the hair regions and the user's hair areas.</param>
    /// <param name="keepOut">Texels never strands and never part of the skin base (above 0.5), such as the vulva zone; or null.</param>
    public static PubicStrandResult Find(PlanarImage diffuse, float[] island, float[] bound, float[]? keepOut, PubicStrandOptions? options = null)
    {
        options ??= PubicStrandOptions.Default;
        options.Validate();
        int n = diffuse.Width, count = n * n;
        if (diffuse.Height != n)
            throw new ArgumentException($"The diffuse is {diffuse.Width}x{diffuse.Height}; a tile is square.", nameof(diffuse));
        if (island.Length != count || bound.Length != count || (keepOut is not null && keepOut.Length != count))
            throw new ArgumentException("The masks must be the diffuse's size.");
        var s = n / (float)PubicHairOptions.ReferenceResolution;
        options = options.At(s);
        var strandsFull = new float[count];
        var mucosaFull = new float[count];

        // The crop: the bound's box, grown by the widest filter's reach.
        int bx0 = n, by0 = n, bx1 = -1, by1 = -1;
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                if (!(bound[i] > 0.5f) || !(island[i] > 0.5f))
                    continue;
                bx0 = Math.Min(bx0, x);
                bx1 = Math.Max(bx1, x);
                by0 = Math.Min(by0, y);
                by1 = Math.Max(by1, y);
            }
        }
        if (bx1 < 0)
            return new PubicStrandResult { Strands = strandsFull, Mucosa = mucosaFull };
        float baseSigma = options.BaseSigmaPx * s, mucosaSigma = options.MucosaSigmaPx * s;
        var margin = (int)MathF.Ceiling(Gaussian.RadiusPerSigma * MathF.Max(MathF.Max(baseSigma, mucosaSigma), options.DenseDeltaL > 0 ? options.DenseSigmaPx * s : 0f)) + 2;
        int x0 = Math.Max(0, bx0 - margin), y0 = Math.Max(0, by0 - margin);
        int x1 = Math.Min(n - 1, bx1 + margin), y1 = Math.Min(n - 1, by1 + margin);
        int w = x1 - x0 + 1, h = y1 - y0 + 1, c = w * h;

        var colour = diffuse.Channels >= 3;
        var rgb = new PlanarImage(w, h, 3);
        var valid = new float[c];
        var basis = options.KeptInBase ? new float[c] : valid;
        var inBound = new bool[c];
        for (var row = 0; row < h; row++)
        {
            for (var col = 0; col < w; col++)
            {
                int i = row * w + col, j = (y0 + row) * n + x0 + col;
                for (var k = 0; k < 3; k++)
                {
                    var v = diffuse[colour ? k : 0][j];
                    rgb[k][i] = float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : 0f;
                }
                var ok = island[j] > 0.5f && !(keepOut is not null && keepOut[j] > 0.5f);
                valid[i] = ok ? 1f : 0f;
                if (options.KeptInBase)
                    basis[i] = island[j] > 0.5f ? 1f : 0f;
                inBound[i] = ok && bound[j] > 0.5f;
            }
        }
        var lab = ColorSpace.SrgbToLab(rgb);
        rgb = null!;
        float[] light = lab[0], red = lab[1];

        float[]? dense = null;
        // The skin base, in passes that leave the dark texels out.
        var weight = (float[])basis.Clone();
        if (options.DenseDeltaL > 0)
        {
            // Two passes, so a large knot doesn't hold its own wide base down.
            for (var pass = 0; pass < 2; pass++)
            {
                var wide = MaskedGaussian.Blur(light, weight, w, h, options.DenseSigmaPx * s);
                for (var i = 0; i < c; i++)
                    weight[i] = basis[i] > 0 && wide[i] - light[i] <= options.DenseDeltaL ? 1f : 0f;
            }
            dense = (float[])weight.Clone();
            // The middle of such a knot is smooth to the detection, which finds its rim: take in the rest.
            var grown = new Stack<int>(Enumerable.Range(0, c).Where(i => inBound[i]));
            while (grown.Count > 0)
            {
                var i = grown.Pop();
                int x = i % w, y = i / w;
                foreach (var (nx, ny) in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
                {
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h)
                        continue;
                    var j = ny * w + nx;
                    if (inBound[j] || valid[j] == 0 || dense[j] > 0)
                        continue;
                    inBound[j] = true;
                    grown.Push(j);
                }
            }
        }
        var skin = light;
        for (var pass = 0; pass < options.BaseIterations; pass++)
        {
            skin = MaskedGaussian.Blur(light, weight, w, h, baseSigma);
            for (var i = 0; i < c; i++)
                weight[i] = basis[i] > 0 && skin[i] - light[i] <= options.BaseKeepDeltaL && (dense is null || dense[i] > 0) ? 1f : 0f;
        }
        var dark = new float[c];
        for (var i = 0; i < c; i++)
            dark[i] = valid[i] > 0 ? skin[i] - light[i] : 0f;

        // The skin's own darkness spread, around the bound (all valid texels when there are too few).
        var spread = Spread(dark, valid, inBound);
        var high = MathF.Max(options.DeltaL, options.NoiseFactor * spread);
        var low = MathF.Min(high, MathF.Max(options.LowDeltaL, 0.5f * options.NoiseFactor * spread));

        // Mucosa: redder than the skin around it (the skin's a* from the texels the base kept); a
        // strand-dark texel is never a mucosa seed (reddish-brown hair).
        var mucosa = new float[c];
        if (colour && options.MucosaDeltaA > 0)
        {
            var skinRed = MaskedGaussian.Blur(red, weight, w, h, mucosaSigma);
            for (var i = 0; i < c; i++)
                mucosa[i] = valid[i] > 0 && red[i] - skinRed[i] >= options.MucosaDeltaA && dark[i] < high ? 1f : 0f;
            mucosa = DropSmall(mucosa, w, h, options.MucosaMinAreaPx * s * s, keepAtEdge: true);
            var grow = options.MucosaGrowPx * s;
            if (grow > 0)
                mucosa = Morphology.Dilate(mucosa, w, h, grow);
            // Only where it matters: within the bound's reach.
            var near = Morphology.Dilate(ToPlane(inBound), w, h, MathF.Max(grow, 1f) + 2 * s);
            for (var i = 0; i < c; i++)
                mucosa[i] = mucosa[i] > 0.5f && near[i] > 0.5f && valid[i] > 0 ? 1f : 0f;
        }

        // Strands: strong texels, joined by hysteresis to the weak texels touching them.
        var strong = new bool[c];
        var strand = new float[c];
        var stack = new Stack<int>();
        var strongCount = 0;
        for (var i = 0; i < c; i++)
        {
            if (inBound[i] && mucosa[i] <= 0.5f && dark[i] >= high)
            {
                strong[i] = true;
                strand[i] = 1f;
                strongCount++;
                stack.Push(i);
            }
        }
        while (stack.Count > 0)
        {
            var i = stack.Pop();
            int x = i % w, y = i / w;
            for (var dy = -1; dy <= 1; dy++)
            {
                var ny = y + dy;
                if (ny < 0 || ny >= h)
                    continue;
                for (var dx = -1; dx <= 1; dx++)
                {
                    var nx = x + dx;
                    if (nx < 0 || nx >= w)
                        continue;
                    var j = ny * w + nx;
                    if (strand[j] > 0 || !inBound[j] || mucosa[j] > 0.5f || dark[j] < low)
                        continue;
                    strand[j] = 1f;
                    stack.Push(j);
                }
            }
        }
        strand = DropSmall(strand, w, h, options.MinAreaPx * s * s);
        if (options.CoreDetail > 0)
            DropSmooth(strand, light, dark, valid, w, h, s, options);
        var growStrand = options.GrowPx * s;
        if (growStrand > 0)
            strand = Morphology.Dilate(strand, w, h, growStrand);
        var strandCount = 0;
        var mucosaCount = 0;
        for (var row = 0; row < h; row++)
        {
            for (var col = 0; col < w; col++)
            {
                int i = row * w + col, j = (y0 + row) * n + x0 + col;
                // The grown rim may pass the bound a texel (a strand at its edge), never onto a kept texel or mucosa.
                if (strand[i] > 0.5f && valid[i] > 0 && mucosa[i] <= 0.5f)
                {
                    strandsFull[j] = 1f;
                    strandCount++;
                }
                if (mucosa[i] > 0.5f)
                {
                    mucosaFull[j] = 1f;
                    mucosaCount++;
                }
            }
        }
        return new PubicStrandResult
        {
            Strands = strandsFull,
            Mucosa = mucosaFull,
            StrongTexels = strongCount,
            StrandTexels = strandCount,
            MucosaTexels = mucosaCount,
            Spread = spread,
            High = high,
            Low = low,
        };
    }

    /// <summary>Takes the wide, smooth patches out of <paramref name="strand"/> (shading, not hair; <see cref="PubicStrandOptions.CoreDetail"/>).</summary>
    private static void DropSmooth(float[] strand, float[] light, float[] dark, float[] valid, int w, int h, float s, PubicStrandOptions options)
    {
        var radius = MathF.Max(1f, options.CoreRadiusPx * s);
        var core = Morphology.Dilate(Morphology.Erode(strand, w, h, radius), w, h, radius);
        var cores = Morphology.Label(core, w, h);
        if (cores.Count == 0)
            return;
        var blur = MaskedGaussian.Blur(light, valid, w, h, MathF.Max(0.75f, 3f * s));
        var sum = new double[cores.Count + 1];
        var square = new double[cores.Count + 1];
        var depth = new double[cores.Count + 1];
        for (var i = 0; i < light.Length; i++)
        {
            var label = cores.Labels[i];
            if (label == 0)
                continue;
            double d = light[i] - blur[i];
            sum[label] += d;
            square[label] += d * d;
            depth[label] += dark[i];
        }
        var smooth = new float[strand.Length];
        var any = false;
        var smoothLabels = new bool[cores.Count + 1];
        for (var label = 1; label <= cores.Count; label++)
        {
            var mean = sum[label] / cores.Sizes[label];
            smoothLabels[label] = Math.Sqrt(Math.Max(0, square[label] / cores.Sizes[label] - mean * mean)) < options.CoreDetail;
        }
        // Dense hair: far darker than shading, or with strands round it and away from the kept zones.
        for (var label = 1; label <= cores.Count; label++)
            smoothLabels[label] &= depth[label] / cores.Sizes[label] < options.CoreMaxDeltaL;
        var reach = Math.Max(2, (int)MathF.Round(12 * s));
        var away = new bool[w * h];
        for (var i = 0; i < away.Length; i++)
            away[i] = valid[i] == 0;
        var toKept = DistanceTransform.Compute(away, w, h).Distance;
        var kept = new bool[cores.Count + 1];
        var ring = new int[cores.Count + 1];
        var hairy = new int[cores.Count + 1];
        for (var i = 0; i < light.Length; i++)
        {
            var label = cores.Labels[i];
            if (label == 0 || !smoothLabels[label])
                continue;
            kept[label] |= toKept[i] <= 6 * s;
            int x = i % w, y = i / w;
            foreach (var (dx, dy) in new[] { (-reach, 0), (reach, 0), (0, -reach), (0, reach) })
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= w || ny >= h || cores.Labels[ny * w + nx] == label || valid[ny * w + nx] == 0)
                    continue;
                ring[label]++;
                hairy[label] += strand[ny * w + nx] > 0.5f ? 1 : 0;
            }
        }
        for (var i = 0; i < light.Length; i++)
        {
            var label = cores.Labels[i];
            if (label == 0 || !smoothLabels[label] || !(kept[label] || hairy[label] < 0.15f * ring[label] || ring[label] == 0))
                continue;
            smooth[i] = 1f;
            any = true;
        }
        if (!any)
            return;
        // With the patch go the ragged texels of its own rim.
        smooth = Morphology.Dilate(smooth, w, h, radius);
        for (var i = 0; i < strand.Length; i++)
        {
            if (smooth[i] > 0.5f)
                strand[i] = 0f;
        }
    }

    private static float[] ToPlane(bool[] values)
    {
        var plane = new float[values.Length];
        for (var i = 0; i < plane.Length; i++)
            plane[i] = values[i] ? 1f : 0f;
        return plane;
    }

    /// <summary>
    /// The mask without its connected groups smaller than <paramref name="minArea"/> texels. With
    /// <paramref name="keepAtEdge"/>, a group touching the crop's edge is kept whatever its size
    /// (it may go on outside the crop, so its size here says nothing).
    /// </summary>
    private static float[] DropSmall(float[] mask, int w, int h, float minArea, bool keepAtEdge = false)
    {
        if (minArea <= 1)
            return mask;
        var components = Morphology.Label(mask, w, h);
        var atEdge = new bool[components.Count + 1];
        if (keepAtEdge)
        {
            for (var x = 0; x < w; x++)
            {
                atEdge[components.Labels[x]] = true;
                atEdge[components.Labels[(h - 1) * w + x]] = true;
            }
            for (var y = 0; y < h; y++)
            {
                atEdge[components.Labels[y * w]] = true;
                atEdge[components.Labels[y * w + w - 1]] = true;
            }
        }
        var result = new float[mask.Length];
        for (var i = 0; i < mask.Length; i++)
        {
            var label = components.Labels[i];
            if (label != 0 && (components.Sizes[label] >= minArea || atEdge[label]))
                result[i] = 1f;
        }
        return result;
    }

    /// <summary>1.4826 × the MAD of the darkness over valid texels outside the bound (or all valid ones when fewer than 64).</summary>
    private static float Spread(float[] dark, float[] valid, bool[] inBound)
    {
        var values = new List<float>();
        for (var i = 0; i < dark.Length; i++)
        {
            if (valid[i] > 0 && !inBound[i])
                values.Add(dark[i]);
        }
        if (values.Count < 64)
        {
            values.Clear();
            for (var i = 0; i < dark.Length; i++)
            {
                if (valid[i] > 0)
                    values.Add(dark[i]);
            }
        }
        if (values.Count == 0)
            return 0f;
        values.Sort();
        var median = values[values.Count / 2];
        for (var i = 0; i < values.Count; i++)
            values[i] = MathF.Abs(values[i] - median);
        values.Sort();
        return 1.4826f * values[values.Count / 2];
    }
}
