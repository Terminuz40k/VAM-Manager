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
        var margin = (int)MathF.Ceiling(Gaussian.RadiusPerSigma * MathF.Max(baseSigma, mucosaSigma)) + 2;
        int x0 = Math.Max(0, bx0 - margin), y0 = Math.Max(0, by0 - margin);
        int x1 = Math.Min(n - 1, bx1 + margin), y1 = Math.Min(n - 1, by1 + margin);
        int w = x1 - x0 + 1, h = y1 - y0 + 1, c = w * h;

        var colour = diffuse.Channels >= 3;
        var rgb = new PlanarImage(w, h, 3);
        var valid = new float[c];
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
                inBound[i] = ok && bound[j] > 0.5f;
            }
        }
        var lab = ColorSpace.SrgbToLab(rgb);
        rgb = null!;
        float[] light = lab[0], red = lab[1];

        // The skin base, in passes that leave the dark texels out.
        var weight = (float[])valid.Clone();
        var skin = light;
        for (var pass = 0; pass < options.BaseIterations; pass++)
        {
            skin = MaskedGaussian.Blur(light, weight, w, h, baseSigma);
            for (var i = 0; i < c; i++)
                weight[i] = valid[i] > 0 && skin[i] - light[i] <= options.BaseKeepDeltaL ? 1f : 0f;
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
