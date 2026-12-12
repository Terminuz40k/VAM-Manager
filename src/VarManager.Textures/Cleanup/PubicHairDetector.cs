using VarManager.Textures.Brows;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Cleanup;

/// <summary>One tile of a pubic hair search: its maps and masks, all at the tile's size.</summary>
public sealed class PubicHairTile
{
    /// <summary>The tile's name (torso, genitals), for the outputs.</summary>
    public required string Name { get; init; }

    /// <summary>The diffuse, sRGB 0..1, square (3+ channels; 1 or 2 is read as grey).</summary>
    public required PlanarImage Diffuse { get; init; }

    /// <summary>The normal map as slopes (2 planes, <see cref="Normals.NormalSlopes.Decode"/>) at the diffuse's size, or null.</summary>
    public PlanarImage? NormalSlopes { get; init; }

    /// <summary>Island texels (above 0.5) of the UV layout; gutter is never measured or masked.</summary>
    public required float[] Island { get; init; }

    /// <summary>The search area, <c>pubic_search</c> on this tile (0..1; above 0 counts).</summary>
    public required float[] Search { get; init; }

    /// <summary>Texels never measured or masked (above 0.5), or null.</summary>
    public float[]? Exclude { get; init; }
}

/// <summary>
/// One point of a seam between two tiles of the search (or two islands of one tile), as texel
/// coordinates on each side: texel (x, y) covers [x, x + 1) × [y, y + 1), row 0 at the top. The
/// same surface point is at (XA, YA) on tile TileA and at (XB, YB) on tile TileB (indices into
/// the tile list). Built from the UV set's seam table (<see cref="PubicHairDetector.LinksFromSeamTable"/>).
/// </summary>
public readonly record struct PubicHairSeamLink(int TileA, float XA, float YA, int TileB, float XB, float YB);

/// <summary>One tile's result: full-tile score and mask, and the feature planes over the measured crop.</summary>
public sealed class PubicHairTileResult
{
    public required string Name { get; init; }

    public required int Resolution { get; init; }

    /// <summary>The score (0..1) over the tile; 0 outside the search area, the gutter and exclusions.</summary>
    public required float[] Score { get; init; }

    /// <summary>The hair mask (0 or 1) over the tile, after seam hysteresis, closing, dilation and the area cut.</summary>
    public required float[] Mask { get; init; }

    /// <summary>The measured crop (search area grown by the filter reach): x, y, width, height in texels.</summary>
    public required (int X, int Y, int Width, int Height) Crop { get; init; }

    /// <summary>Darkness feature (0..1) over the crop.</summary>
    public required float[] Darkness { get; init; }

    /// <summary>High-frequency energy feature (0..1) over the crop.</summary>
    public required float[] Energy { get; init; }

    /// <summary>Coherence feature (0..1) over the crop.</summary>
    public required float[] Coherence { get; init; }

    /// <summary>The strand share gate (0..1) over the crop: 0 where the darkness is a smooth patch, 1 where it is strands.</summary>
    public required float[] StrandShare { get; init; }

    /// <summary>Normal-map score (0..1) over the crop, or null without a normal map.</summary>
    public float[]? NormalScore { get; init; }

    /// <summary>The skin's detail spread (1.4826 × MAD of blur − L over the skin around the search area), L*.</summary>
    public float DetailSpread { get; init; }

    /// <summary>The skin's median slope-detail energy (normal map), or 0.</summary>
    public float NormalEnergyReference { get; init; }

    /// <summary>Texels at or above the threshold.</summary>
    public int StrongTexels { get; init; }

    /// <summary>Texels the seam hysteresis added (below the threshold, reached across a seam).</summary>
    public int SeamTexels { get; init; }

    /// <summary>Texels in the final mask.</summary>
    public int MaskTexels { get; init; }

    /// <summary>
    /// The region (<see cref="PubicHairRegion.Id"/>) each texel of <see cref="Mask"/> belongs to, over
    /// the tile; 0 outside the mask. Lets a caller switch one region off by its id (T7-4).
    /// </summary>
    public int[] RegionIds { get; init; } = [];
}

/// <summary>A connected hair region: one or more components joined across seams.</summary>
public sealed class PubicHairRegion
{
    public required int Id { get; init; }

    /// <summary>Per tile index: texel count of the region there (0 where it doesn't reach).</summary>
    public required int[] Texels { get; init; }

    /// <summary>Per tile index: bounding box (x, y, width, height), or null.</summary>
    public required (int X, int Y, int Width, int Height)?[] Boxes { get; init; }

    /// <summary>Seam links that join two parts of the region (across tiles or islands).</summary>
    public required int SeamLinks { get; init; }

    /// <summary>The tiles the region covers.</summary>
    public int TileCount => Texels.Count(t => t > 0);

    /// <summary>Whether the region crosses a seam (spans two tiles, or two islands joined at a seam).</summary>
    public bool CrossesSeam => SeamLinks > 0;

    /// <summary>The region's area in px² at 4096 (texels / s²), summed over its tiles.</summary>
    public required float AreaPx { get; init; }
}

/// <summary>The detection over every tile of the search.</summary>
public sealed class PubicHairDetection
{
    public required IReadOnlyList<PubicHairTileResult> Tiles { get; init; }

    /// <summary>The kept regions, largest first.</summary>
    public required IReadOnlyList<PubicHairRegion> Regions { get; init; }

    /// <summary>Regions dropped by the area cut.</summary>
    public required int DroppedRegions { get; init; }

    /// <summary>Seam links given, and how many landed on island texels on both sides.</summary>
    public required int Links { get; init; }

    public required int LinksUsed { get; init; }
}

/// <summary>
/// Pubic hair detection (docs/phase2/SPEC.md 8.4). Within the search area of each tile (torso and,
/// once its UV data exists, genitals), three diffuse features are measured over a window:
/// <list type="bullet">
/// <item><b>darkness</b>: L* below a masked local skin base (σ 24 px × s, in passes that leave out
/// the dark texels the previous pass found, so dense hair doesn't become its own base);</item>
/// <item><b>high-frequency energy</b>: the RMS of fine dark detail (a 3 px base minus L) beyond the
/// skin's own detail noise (4 robust spreads): strands are tens of L* darker than the skin next to
/// them, pores and skin lines only a few;</item>
/// <item><b>orientation coherence</b>: the structure tensor's coherence at the strand scale over that
/// dark detail, averaged over the window weighted by the detail's energy: strands are lines, pores
/// are dots (and the skin's own lines, below the noise floor, don't count).</item>
/// </list>
/// The score is their weighted geometric mean, so every feature must agree (a field of pale pores or
/// an oriented skin texture alone scores low), times a strand share gate: the fine dark detail's
/// RMS against the broad darkness, so a smooth dark patch (genitals painted on the torso, a shadow,
/// a birthmark) isn't hair however dark it is. With a normal map, the
/// slope detail's energy and coherence can raise the score where the diffuse is dark (never lower
/// it). The score is thresholded (the slider), continued across seams with hysteresis, closed and
/// dilated (3 px × s), holes filled, clipped to the search area, and regions smaller than an area
/// cut (summed over the tiles they span) are dropped. Deterministic; all planes float32.
/// </summary>
public static class PubicHairDetector
{
    /// <summary>Feature floor in the geometric mean (log of 0 is undefined).</summary>
    private const float Floor = 1e-3f;

    /// <summary>Below this window mean of squared strand detail (L*²) there are no strands to orient: coherence 0.</summary>
    private const float MinStrandEnergy = 1e-4f;

    /// <summary>The detection over <paramref name="tiles"/>, joined across <paramref name="links"/>.</summary>
    public static PubicHairDetection Detect(IReadOnlyList<PubicHairTile> tiles, IReadOnlyList<PubicHairSeamLink>? links = null, PubicHairOptions? options = null)
    {
        options ??= PubicHairOptions.Default;
        options.Validate();
        links ??= [];
        if (tiles.Count == 0)
            throw new ArgumentException("No tiles to search.", nameof(tiles));
        foreach (var tile in tiles)
            CheckTile(tile);
        foreach (var link in links)
        {
            if ((uint)link.TileA >= (uint)tiles.Count || (uint)link.TileB >= (uint)tiles.Count)
                throw new ArgumentException("A seam link names a tile outside the list.", nameof(links));
        }

        var work = tiles.Select(t => Measure(t, options)).ToArray();

        // Threshold, then hysteresis across seams.
        var snapped = Snap(work, links);
        var seamAdded = SeamHysteresis(work, snapped, options);

        // Close, dilate, fill holes, clip; then label and join across seams.
        foreach (var w in work)
            w.Shape(options);
        var (regions, dropped) = Regions(work, snapped, options);

        var results = new PubicHairTileResult[work.Length];
        for (var t = 0; t < work.Length; t++)
        {
            var w = work[t];
            results[t] = new PubicHairTileResult
            {
                Name = w.Tile.Name,
                Resolution = w.N,
                Score = w.FullPlane(w.Score),
                Mask = w.FullPlane(w.Final),
                Crop = (w.X0, w.Y0, w.W, w.H),
                Darkness = w.Dark,
                Energy = w.Energy,
                Coherence = w.Coherence,
                StrandShare = w.StrandShare,
                NormalScore = w.NormalScore,
                DetailSpread = w.Spread,
                NormalEnergyReference = w.NormalReference,
                StrongTexels = w.StrongCount,
                SeamTexels = seamAdded[t],
                MaskTexels = w.Final.Count(v => v > 0),
                RegionIds = w.FullIds(),
            };
        }
        return new PubicHairDetection
        {
            Tiles = results,
            Regions = regions,
            DroppedRegions = dropped,
            Links = links.Count,
            LinksUsed = snapped.Count,
        };
    }

    /// <summary>
    /// Seam links from a seam table: every sample whose two tiles are both in
    /// <paramref name="tileNames"/> (case-insensitive), across tiles or inside one, in texel
    /// coordinates of each tile's <paramref name="resolutions"/>.
    /// </summary>
    public static List<PubicHairSeamLink> LinksFromSeamTable(Uv.SeamTable table, IReadOnlyList<string> tileNames, IReadOnlyList<int> resolutions)
    {
        if (tileNames.Count != resolutions.Count)
            throw new ArgumentException("One resolution per tile.", nameof(resolutions));
        var index = table.TileNames.Select(n => tileNames.ToList().FindIndex(t => string.Equals(t, n, StringComparison.OrdinalIgnoreCase))).ToArray();
        var links = new List<PubicHairSeamLink>();
        for (var i = 0; i < table.SampleCount; i++)
        {
            int a = index[table.TileA[i]], b = index[table.TileB[i]];
            if (a < 0 || b < 0)
                continue;
            int na = resolutions[a], nb = resolutions[b];
            links.Add(new PubicHairSeamLink(
                a, table.UvA[2 * i] * na, (1f - table.UvA[2 * i + 1]) * na,
                b, table.UvB[2 * i] * nb, (1f - table.UvB[2 * i + 1]) * nb));
        }
        return links;
    }

    private static void CheckTile(PubicHairTile tile)
    {
        var d = tile.Diffuse;
        if (d.Width != d.Height)
            throw new ArgumentException($"The {tile.Name} diffuse is {d.Width}x{d.Height}; a tile is square.");
        var count = d.Width * d.Height;
        if (tile.Island.Length != count || tile.Search.Length != count || (tile.Exclude is not null && tile.Exclude.Length != count))
            throw new ArgumentException($"The {tile.Name} masks must be the diffuse's size.");
        if (tile.NormalSlopes is { } s && (s.Width != d.Width || s.Height != d.Height || s.Channels < 2))
            throw new ArgumentException($"The {tile.Name} normal slopes must be 2 planes at the diffuse's size.");
    }

    // Measurement -------------------------------------------------------------------------------

    /// <summary>The working state of one tile: everything over its crop.</summary>
    private sealed class TileWork
    {
        public required PubicHairTile Tile;
        public int N, X0, Y0, W, H;
        public float Scale;
        public required float[] Valid, InSearch, Score, Dark, Energy, Coherence, StrandShare;
        public float[]? NormalScore;
        public float Spread, NormalReference;
        public bool[] Strong = [], Weak = [], Added = [];
        public int StrongCount;
        public float[] Final = [];
        public int[] Labels = [];
        public int LabelCount;
        public int[] RegionIds = [];

        public bool Inside(int x, int y) => x >= X0 && y >= Y0 && x < X0 + W && y < Y0 + H;

        public float[] FullPlane(float[] crop)
        {
            var full = new float[N * N];
            for (var row = 0; row < H; row++)
                Array.Copy(crop, row * W, full, (Y0 + row) * N + X0, W);
            return full;
        }

        public int[] FullIds()
        {
            var full = new int[N * N];
            if (RegionIds.Length == W * H)
            {
                for (var row = 0; row < H; row++)
                    Array.Copy(RegionIds, row * W, full, (Y0 + row) * N + X0, W);
            }
            return full;
        }

        /// <summary>Close, dilate, fill holes, clip to the search area: <see cref="Final"/>.</summary>
        public void Shape(PubicHairOptions options)
        {
            var mask = new float[W * H];
            for (var i = 0; i < mask.Length; i++)
                mask[i] = Strong[i] || Added[i] ? 1f : 0f;
            var close = options.CloseRadiusPx * Scale;
            var dilate = options.DilateRadiusPx * Scale;
            if (close > 0)
                mask = Morphology.Close(mask, W, H, close);
            if (dilate > 0)
                mask = Morphology.Dilate(mask, W, H, dilate);
            mask = Morphology.FillHoles(mask, W, H);
            for (var i = 0; i < mask.Length; i++)
                mask[i] = mask[i] > 0.5f && InSearch[i] > 0 ? 1f : 0f;
            Final = mask;
        }
    }

    private static TileWork Measure(PubicHairTile tile, PubicHairOptions options)
    {
        var n = tile.Diffuse.Width;
        var s = n / (float)PubicHairOptions.ReferenceResolution;
        float baseSigma = options.BaseSigmaPx * s, window = options.WindowSigmaPx * s, detail = options.DetailSigmaPx * s;
        float gradient = options.GradientSigmaPx * s;

        // Crop: the search area's box, grown by the reach of the widest filter and the shaping.
        int bx0 = n, by0 = n, bx1 = -1, by1 = -1;
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                if (!(Clean(tile.Search[i]) > 0) || !(tile.Island[i] > 0.5f))
                    continue;
                bx0 = Math.Min(bx0, x);
                bx1 = Math.Max(bx1, x);
                by0 = Math.Min(by0, y);
                by1 = Math.Max(by1, y);
            }
        }
        if (bx1 < 0)
            throw new InvalidOperationException($"The search area is empty on the {tile.Name} tile (no island texel inside pubic_search).");
        var margin = (int)MathF.Ceiling(Gaussian.RadiusPerSigma * MathF.Max(baseSigma, window + detail)
            + (options.CloseRadiusPx + options.DilateRadiusPx) * s) + 2;
        int x0 = Math.Max(0, bx0 - margin), y0 = Math.Max(0, by0 - margin);
        int x1 = Math.Min(n - 1, bx1 + margin), y1 = Math.Min(n - 1, by1 + margin);
        int w = x1 - x0 + 1, h = y1 - y0 + 1, count = w * h;

        var light = new float[count];
        var valid = new float[count];
        var inSearch = new float[count];
        var diffuse = tile.Diffuse;
        var grey = diffuse.Channels < 3;
        Parallel.For(0, h, row =>
        {
            for (var col = 0; col < w; col++)
            {
                int i = row * w + col, j = (y0 + row) * n + x0 + col;
                light[i] = grey
                    ? BrowDetector.Lightness(diffuse[0][j], diffuse[0][j], diffuse[0][j])
                    : BrowDetector.Lightness(diffuse[0][j], diffuse[1][j], diffuse[2][j]);
                var ok = tile.Island[j] > 0.5f && !(tile.Exclude is not null && tile.Exclude[j] > 0.5f);
                valid[i] = ok ? 1f : 0f;
                inSearch[i] = ok ? Math.Clamp(Clean(tile.Search[j]), 0f, 1f) : 0f;
            }
        });

        // Darkness: raw = clamp((L_base − L) / ΔL_ref, 0, 1), the base in passes that leave the dark texels out.
        var weight = (float[])valid.Clone();
        var raw = new float[count];
        var skinBase = light;
        for (var pass = 0; pass < options.BaseIterations; pass++)
        {
            skinBase = BrowDetector.SkinBase(light, weight, w, h, baseSigma);
            Parallel.For(0, h, row =>
            {
                for (int i = row * w, end = i + w; i < end; i++)
                {
                    raw[i] = valid[i] > 0 ? Math.Clamp((skinBase[i] - light[i]) / options.DeltaLRef, 0f, 1f) : 0f;
                    weight[i] = valid[i] > 0 && raw[i] <= options.BaseKeep ? 1f : 0f;
                }
            });
        }
        var dark = MaskedGaussian.Blur(raw, valid, w, h, window);
        Ramp(dark, valid, 0f, options.DarkRef);
        var broad = new float[count];
        for (var i = 0; i < count; i++)
            broad[i] = valid[i] > 0 ? MathF.Max(skinBase[i] - light[i], 0f) : 0f;
        broad = MaskedGaussian.Blur(broad, valid, w, h, window);

        // High-frequency energy: fine dark detail beyond the skin's own detail noise.
        var fine = MaskedGaussian.Blur(light, valid, w, h, detail);
        var detailPlane = new float[count];
        for (var i = 0; i < count; i++)
            detailPlane[i] = valid[i] > 0 ? fine[i] - light[i] : 0f;
        var fade = options.OnGenitals ? PubicHairOptions.DetailFade(s) : 1f;
        var spread = MathF.Max(options.OnGenitals && NoSkinAround(valid, inSearch) ? CalmSpread(detailPlane, valid, w, h, s) : RobustSpread(detailPlane, valid, inSearch), 0.25f * fade);
        if (Environment.GetEnvironmentVariable("VM_DBG") is not null) Console.Error.WriteLine($"DBG {tile.Name} {n} spread {spread} all {RobustSpread(detailPlane, valid, new float[count])} search {RobustSpread(detailPlane, inSearch, new float[count])}");
        var floor = options.NoiseFactor * spread;
        var strands = new float[count];
        var energySquared = new float[count];
        for (var i = 0; i < count; i++)
        {
            var e = MathF.Max(detailPlane[i] - floor, 0f);
            strands[i] = e;
            energySquared[i] = e * e;
        }
        var energy = MaskedGaussian.Blur(energySquared, valid, w, h, window);
        for (var i = 0; i < count; i++)
            energy[i] = valid[i] > 0 ? Math.Clamp(MathF.Sqrt(MathF.Max(energy[i], 0f)) / (options.EnergyRef * fade), 0f, 1f) : 0f;

        // Strand share: how much of the darkness is strands (fine dark detail) rather than a smooth dark patch.
        var share = new float[count];
        for (var i = 0; i < count; i++)
        {
            var e = MathF.Max(detailPlane[i], 0f);
            share[i] = e * e;
        }
        share = MaskedGaussian.Blur(share, valid, w, h, window);
        var gateOn = options.StrandShareHigh > 0;
        for (var i = 0; i < count; i++)
        {
            if (!(valid[i] > 0))
            {
                share[i] = 0f;
                continue;
            }
            var ratio = MathF.Sqrt(MathF.Max(share[i], 0f)) / (fade * (broad[i] + 1f));
            share[i] = gateOn ? Math.Clamp((ratio - options.StrandShareLow) / (options.StrandShareHigh - options.StrandShareLow), 0f, 1f) : 1f;
        }
        broad = null!;

        // Orientation coherence of the strands (the dark detail beyond the noise floor): the
        // structure tensor at the strand's own scale says whether each dark structure is a line (a
        // strand) or a dot (a pore); the window then averages it weighted by the strand energy. So
        // curly or crossing hair counts as oriented, and the skin's own lines (below the floor) don't count.
        var lineness = StructureTensor.Compute(strands, w, h, gradient, detail, valid).Coherence;
        strands = null!;
        var weighted = new float[count];
        for (var i = 0; i < count; i++)
            weighted[i] = lineness[i] * energySquared[i];
        lineness = null!;
        var coherence = MaskedGaussian.Blur(weighted, valid, w, h, window);
        weighted = null!;
        var energyWindow = MaskedGaussian.Blur(energySquared, valid, w, h, window);
        for (var i = 0; i < count; i++)
            coherence[i] = energyWindow[i] > MinStrandEnergy ? coherence[i] / energyWindow[i] : 0f;
        energyWindow = null!;
        Ramp(coherence, valid, options.CoherenceLow, options.CoherenceHigh);

        var score = new float[count];
        float wd = options.DarkWeight, we = options.EnergyWeight, wc = options.CoherenceWeight, sum = wd + we + wc;
        Parallel.For(0, h, row =>
        {
            for (int i = row * w, end = i + w; i < end; i++)
            {
                if (!(inSearch[i] > 0))
                    continue;
                var log = wd * MathF.Log(MathF.Max(dark[i], Floor)) + we * MathF.Log(MathF.Max(energy[i], Floor)) + wc * MathF.Log(MathF.Max(coherence[i], Floor));
                score[i] = Math.Clamp(MathF.Exp(log / sum), 0f, 1f);
            }
        });

        // The normal map raises the score where its slope detail is busy and oriented and the diffuse is dark.
        float[]? normalScore = null;
        var normalReference = 0f;
        if (tile.NormalSlopes is { } slopes)
        {
            (normalScore, normalReference) = NormalFeature(slopes, n, x0, y0, w, h, valid, inSearch, detail, gradient, window, options);
            var k = options.NormalWeight;
            for (var i = 0; i < count; i++)
            {
                if (!(inSearch[i] > 0))
                    continue;
                var supported = MathF.Sqrt(normalScore[i] * dark[i]);
                score[i] = MathF.Max(score[i], (1 - k) * score[i] + k * supported);
            }
        }
        for (var i = 0; i < count; i++)
            score[i] *= share[i];

        return new TileWork
        {
            Tile = tile,
            N = n,
            X0 = x0,
            Y0 = y0,
            W = w,
            H = h,
            Scale = s,
            Valid = valid,
            InSearch = inSearch,
            Score = score,
            Dark = dark,
            Energy = energy,
            Coherence = coherence,
            StrandShare = share,
            NormalScore = normalScore,
            Spread = spread,
            NormalReference = normalReference,
        };
    }

    /// <summary>
    /// The normal-map score over the crop: slope detail (slopes minus their masked blur) energy,
    /// relative to the skin's median, and the coherence of the two-channel structure tensor,
    /// combined like the diffuse (energy weight 2, coherence 1).
    /// </summary>
    private static (float[] Score, float Reference) NormalFeature(PlanarImage slopes, int n, int x0, int y0, int w, int h, float[] valid, float[] inSearch,
        float detail, float gradient, float window, PubicHairOptions options)
    {
        var count = w * h;
        var planes = new float[2][];
        for (var c = 0; c < 2; c++)
        {
            var crop = new float[count];
            var source = slopes[c];
            for (var row = 0; row < h; row++)
            {
                for (var col = 0; col < w; col++)
                {
                    var v = source[(y0 + row) * n + x0 + col];
                    crop[row * w + col] = float.IsFinite(v) ? v : 0f;
                }
            }
            var blur = MaskedGaussian.Blur(crop, valid, w, h, detail);
            for (var i = 0; i < count; i++)
                crop[i] = valid[i] > 0 ? crop[i] - blur[i] : 0f;
            planes[c] = crop;
        }
        var squared = new float[count];
        for (var i = 0; i < count; i++)
            squared[i] = planes[0][i] * planes[0][i] + planes[1][i] * planes[1][i];
        var energy = MaskedGaussian.Blur(squared, valid, w, h, window);
        for (var i = 0; i < count; i++)
            energy[i] = valid[i] > 0 ? MathF.Sqrt(MathF.Max(energy[i], 0f)) : 0f;
        var reference = MathF.Max(SkinMedian(energy, valid, inSearch), 1e-6f);
        for (var i = 0; i < count; i++)
            energy[i] = valid[i] > 0 ? Math.Clamp((energy[i] / reference - 1f) / options.NormalEnergyRange, 0f, 1f) : 0f;

        var coherence = TensorCoherence(planes, valid, w, h, gradient, window);
        Ramp(coherence, valid, options.CoherenceLow, options.CoherenceHigh);
        var score = new float[count];
        for (var i = 0; i < count; i++)
        {
            if (!(inSearch[i] > 0))
                continue;
            var log = 2 * MathF.Log(MathF.Max(energy[i], Floor)) + MathF.Log(MathF.Max(coherence[i], Floor));
            score[i] = Math.Clamp(MathF.Exp(log / 3), 0f, 1f);
        }
        return (score, reference);
    }

    /// <summary>Coherence of the structure tensor summed over several planes (masked smoothing).</summary>
    private static float[] TensorCoherence(float[][] planes, float[] valid, int w, int h, float gradient, float window)
    {
        var count = w * h;
        var jxx = new float[count];
        var jxy = new float[count];
        var jyy = new float[count];
        foreach (var plane in planes)
        {
            var smooth = MaskedGaussian.Blur(plane, valid, w, h, gradient);
            Parallel.For(0, h, y =>
            {
                var up = Math.Max(0, y - 1) * w;
                var down = Math.Min(h - 1, y + 1) * w;
                var row = y * w;
                for (var x = 0; x < w; x++)
                {
                    var gx = 0.5f * (smooth[row + Math.Min(w - 1, x + 1)] - smooth[row + Math.Max(0, x - 1)]);
                    var gy = 0.5f * (smooth[down + x] - smooth[up + x]);
                    jxx[row + x] += gx * gx;
                    jxy[row + x] += gx * gy;
                    jyy[row + x] += gy * gy;
                }
            });
        }
        jxx = MaskedGaussian.Blur(jxx, valid, w, h, window);
        jxy = MaskedGaussian.Blur(jxy, valid, w, h, window);
        jyy = MaskedGaussian.Blur(jyy, valid, w, h, window);
        var coherence = new float[count];
        for (var i = 0; i < count; i++)
        {
            double a = jxx[i], b = jxy[i], c = jyy[i], trace = a + c;
            coherence[i] = trace > StructureTensor.MinEnergy ? (float)Math.Min(1.0, Math.Sqrt((a - c) * (a - c) + 4 * b * b) / trace) : 0f;
        }
        return coherence;
    }

    /// <summary>Maps <paramref name="plane"/> to clamp((v − low) / (high − low), 0, 1) on valid texels, 0 elsewhere.</summary>
    private static void Ramp(float[] plane, float[] valid, float low, float high)
    {
        var range = high - low;
        for (var i = 0; i < plane.Length; i++)
            plane[i] = valid[i] > 0 && float.IsFinite(plane[i]) ? Math.Clamp((plane[i] - low) / range, 0f, 1f) : 0f;
    }

    /// <summary>The skin around the search: valid texels outside it; all valid texels if there are none.</summary>
    private static List<float> SkinSample(float[] plane, float[] valid, float[] inSearch)
    {
        var values = new List<float>();
        // A fixed stride keeps at most about 2^20 samples.
        var total = valid.Count(v => v > 0);
        var stride = Math.Max(1, total / (1 << 20));
        for (int i = 0, k = 0; i < plane.Length; i++)
        {
            if (valid[i] > 0 && !(inSearch[i] > 0) && k++ % stride == 0)
                values.Add(plane[i]);
        }
        if (values.Count < 16)
        {
            values.Clear();
            for (var i = 0; i < plane.Length; i++)
            {
                if (valid[i] > 0)
                    values.Add(plane[i]);
            }
        }
        values.Sort();
        return values;
    }

    private static float SkinMedian(float[] plane, float[] valid, float[] inSearch)
    {
        var values = SkinSample(plane, valid, inSearch);
        return values.Count == 0 ? 0f : values[values.Count / 2];
    }

    /// <summary>1.4826 × the median absolute deviation over the skin around the search.</summary>
    private static float RobustSpread(float[] plane, float[] valid, float[] inSearch)
    {
        var values = SkinSample(plane, valid, inSearch);
        if (values.Count == 0)
            return 0f;
        var median = values[values.Count / 2];
        var deviations = values.Select(v => MathF.Abs(v - median)).ToList();
        deviations.Sort();
        return 1.4826f * deviations[deviations.Count / 2];
    }

    /// <summary>Whether the search covers all but a twentieth of the skin in view.</summary>
    private static bool NoSkinAround(float[] valid, float[] inSearch)
    {
        int skin = 0, around = 0;
        for (var i = 0; i < valid.Length; i++)
        {
            if (!(valid[i] > 0))
                continue;
            skin++;
            if (!(inSearch[i] > 0))
                around++;
        }
        return around < skin / 20;
    }

    /// <summary>
    /// The skin's own detail spread where there is no hair-free surround to measure (the genitals tile):
    /// the spread of every 64 px × s block, and of those the lower quartile, so hair on part of the
    /// search doesn't raise the noise it is measured against.
    /// </summary>
    private static float CalmSpread(float[] plane, float[] valid, int w, int h, float s)
    {
        var size = Math.Max(16, (int)MathF.Round(64 * s));
        var spreads = new List<float>();
        var values = new List<float>(size * size);
        for (var y0 = 0; y0 < h; y0 += size)
        {
            for (var x0 = 0; x0 < w; x0 += size)
            {
                values.Clear();
                for (var y = y0; y < Math.Min(h, y0 + size); y++)
                {
                    for (var x = x0; x < Math.Min(w, x0 + size); x++)
                    {
                        if (valid[y * w + x] > 0)
                            values.Add(plane[y * w + x]);
                    }
                }
                if (values.Count < size * size / 2)
                    continue;
                values.Sort();
                var median = values[values.Count / 2];
                for (var i = 0; i < values.Count; i++)
                    values[i] = MathF.Abs(values[i] - median);
                values.Sort();
                spreads.Add(1.4826f * values[values.Count / 2]);
            }
        }
        if (spreads.Count < 4)
            return RobustSpread(plane, valid, valid);
        spreads.Sort();
        return spreads[spreads.Count / 4];
    }

    private static float Clean(float value) => float.IsFinite(value) ? value : 0f;

    // Seams -------------------------------------------------------------------------------------

    /// <summary>A link whose two ends landed on valid texels: crop indices on each side.</summary>
    private readonly record struct Snapped(int TileA, int A, int TileB, int B);

    private static List<Snapped> Snap(TileWork[] work, IReadOnlyList<PubicHairSeamLink> links)
    {
        var result = new List<Snapped>();
        foreach (var link in links)
        {
            var a = SnapTexel(work[link.TileA], link.XA, link.YA);
            var b = SnapTexel(work[link.TileB], link.XB, link.YB);
            if (a >= 0 && b >= 0 && !(link.TileA == link.TileB && a == b))
                result.Add(new Snapped(link.TileA, a, link.TileB, b));
        }
        return result;
    }

    /// <summary>The valid texel nearest (x, y) within 1.5 texels, as a crop index, or −1.</summary>
    private static int SnapTexel(TileWork w, float x, float y)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y))
            return -1;
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        var best = -1;
        var bestDistance = float.MaxValue;
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                int tx = cx + dx, ty = cy + dy;
                if (!w.Inside(tx, ty))
                    continue;
                var i = (ty - w.Y0) * w.W + tx - w.X0;
                if (!(w.Valid[i] > 0))
                    continue;
                float ex = tx + 0.5f - x, ey = ty + 0.5f - y;
                var d = ex * ex + ey * ey;
                if (d <= 2.25f + 1e-4f && d < bestDistance)
                {
                    bestDistance = d;
                    best = i;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// Threshold every tile, then continue the hair across seams: where one side of a link has hair
    /// within reach and the other side reaches <see cref="PubicHairOptions.SeamFactor"/> × the
    /// threshold, the other side's connected texels above that level join (flood fill), repeated
    /// until nothing changes. Returns the texels added per tile.
    /// </summary>
    private static int[] SeamHysteresis(TileWork[] work, List<Snapped> links, PubicHairOptions options)
    {
        var low = options.SeamFactor * options.Threshold;
        foreach (var w in work)
        {
            var count = w.W * w.H;
            w.Strong = new bool[count];
            w.Weak = new bool[count];
            w.Added = new bool[count];
            for (var i = 0; i < count; i++)
            {
                w.Strong[i] = w.InSearch[i] > 0 && w.Score[i] >= options.Threshold;
                w.Weak[i] = w.InSearch[i] > 0 && w.Score[i] >= low;
            }
            w.StrongCount = w.Strong.Count(v => v);
        }
        var added = new int[work.Length];
        if (links.Count == 0)
            return added;

        for (var round = 0; round < 16; round++)
        {
            var changed = false;
            foreach (var link in links)
            {
                changed |= Cross(work[link.TileA], link.A, work[link.TileB], link.B, options, ref added[link.TileB]);
                changed |= Cross(work[link.TileB], link.B, work[link.TileA], link.A, options, ref added[link.TileA]);
            }
            if (!changed)
                break;
        }
        return added;
    }

    private static bool Cross(TileWork from, int a, TileWork to, int b, PubicHairOptions options, ref int added)
    {
        if (to.Strong[b] || to.Added[b] || !to.Weak[b])
            return false;
        if (!HasHair(from, a, Reach(from, options)))
            return false;
        // Flood fill on the other side through texels above the low level.
        var stack = new Stack<int>();
        stack.Push(b);
        to.Added[b] = true;
        added++;
        while (stack.Count > 0)
        {
            var i = stack.Pop();
            int x = i % to.W, y = i / to.W;
            for (var dy = -1; dy <= 1; dy++)
            {
                var ny = y + dy;
                if (ny < 0 || ny >= to.H)
                    continue;
                for (var dx = -1; dx <= 1; dx++)
                {
                    var nx = x + dx;
                    if (nx < 0 || nx >= to.W || (dx == 0 && dy == 0))
                        continue;
                    var j = ny * to.W + nx;
                    if (to.Strong[j] || to.Added[j] || !to.Weak[j])
                        continue;
                    to.Added[j] = true;
                    added++;
                    stack.Push(j);
                }
            }
        }
        return true;
    }

    /// <summary>Whether any hair texel (strong or added) lies within <paramref name="reach"/> texels (square) of crop index <paramref name="i"/>.</summary>
    private static bool HasHair(TileWork w, int i, int reach)
    {
        int cx = i % w.W, cy = i / w.W;
        for (int y = Math.Max(0, cy - reach), yEnd = Math.Min(w.H - 1, cy + reach); y <= yEnd; y++)
        {
            for (int x = Math.Max(0, cx - reach), xEnd = Math.Min(w.W - 1, cx + reach); x <= xEnd; x++)
            {
                var j = y * w.W + x;
                if (w.Strong[j] || w.Added[j])
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Labels each tile's mask, joins components that meet at a seam link (union-find), drops
    /// joined regions under the area cut and numbers the rest, largest first.
    /// </summary>
    private static (List<PubicHairRegion> Regions, int Dropped) Regions(TileWork[] work, List<Snapped> links, PubicHairOptions options)
    {
        var offsets = new int[work.Length + 1];
        for (var t = 0; t < work.Length; t++)
        {
            var w = work[t];
            var components = Morphology.Label(w.Final, w.W, w.H);
            w.Labels = components.Labels;
            w.LabelCount = components.Count;
            offsets[t + 1] = offsets[t] + components.Count;
        }
        var parent = Enumerable.Range(0, offsets[^1]).ToArray();
        int Find(int k)
        {
            while (parent[k] != k)
                k = parent[k] = parent[parent[k]];
            return k;
        }
        var joins = new List<(int A, int B)>();
        foreach (var link in links)
        {
            int la = LabelNear(work[link.TileA], link.A, options), lb = LabelNear(work[link.TileB], link.B, options);
            if (la == 0 || lb == 0)
                continue;
            int ga = offsets[link.TileA] + la - 1, gb = offsets[link.TileB] + lb - 1;
            joins.Add((ga, gb));
            int ra = Find(ga), rb = Find(gb);
            if (ra != rb)
                parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
        }

        // Per root: texels and boxes per tile, seam links inside it.
        var roots = new SortedDictionary<int, (int[] Texels, int[] Box, int Links)>();
        for (var t = 0; t < work.Length; t++)
        {
            var w = work[t];
            for (var i = 0; i < w.Labels.Length; i++)
            {
                var label = w.Labels[i];
                if (label == 0)
                    continue;
                var root = Find(offsets[t] + label - 1);
                if (!roots.TryGetValue(root, out var r))
                {
                    var box = new int[4 * work.Length];
                    for (var k = 0; k < work.Length; k++)
                    {
                        box[4 * k] = box[4 * k + 1] = int.MaxValue;
                        box[4 * k + 2] = box[4 * k + 3] = int.MinValue;
                    }
                    r = (new int[work.Length], box, 0);
                    roots[root] = r;
                }
                r.Texels[t]++;
                int x = w.X0 + i % w.W, y = w.Y0 + i / w.W;
                r.Box[4 * t] = Math.Min(r.Box[4 * t], x);
                r.Box[4 * t + 1] = Math.Min(r.Box[4 * t + 1], y);
                r.Box[4 * t + 2] = Math.Max(r.Box[4 * t + 2], x);
                r.Box[4 * t + 3] = Math.Max(r.Box[4 * t + 3], y);
            }
        }
        var linkCount = new Dictionary<int, int>();
        foreach (var (a, b) in joins)
        {
            if (a == b)
                continue;
            var root = Find(a);
            linkCount[root] = linkCount.GetValueOrDefault(root) + 1;
        }

        var kept = new List<(int Root, float Area)>();
        var droppedRoots = new HashSet<int>();
        foreach (var (root, r) in roots)
        {
            var area = 0f;
            for (var t = 0; t < work.Length; t++)
                area += r.Texels[t] / (work[t].Scale * work[t].Scale);
            if (area < options.MinAreaPx)
                droppedRoots.Add(root);
            else
                kept.Add((root, area));
        }
        if (droppedRoots.Count > 0)
        {
            for (var t = 0; t < work.Length; t++)
            {
                var w = work[t];
                for (var i = 0; i < w.Labels.Length; i++)
                {
                    if (w.Labels[i] != 0 && droppedRoots.Contains(Find(offsets[t] + w.Labels[i] - 1)))
                        w.Final[i] = 0f;
                }
            }
        }
        var dropped = droppedRoots.Count;

        var regions = new List<PubicHairRegion>();
        var id = 1;
        var idOfRoot = new Dictionary<int, int>();
        foreach (var (root, area) in kept.OrderByDescending(k => k.Area).ThenBy(k => k.Root))
        {
            idOfRoot[root] = id;
            var r = roots[root];
            var boxes = new (int, int, int, int)?[work.Length];
            for (var t = 0; t < work.Length; t++)
            {
                if (r.Texels[t] > 0)
                    boxes[t] = (r.Box[4 * t], r.Box[4 * t + 1], r.Box[4 * t + 2] - r.Box[4 * t] + 1, r.Box[4 * t + 3] - r.Box[4 * t + 1] + 1);
            }
            regions.Add(new PubicHairRegion
            {
                Id = id++,
                Texels = r.Texels,
                Boxes = boxes,
                SeamLinks = linkCount.GetValueOrDefault(root),
                AreaPx = area,
            });
        }
        for (var t = 0; t < work.Length; t++)
        {
            var w = work[t];
            var ids = new int[w.Labels.Length];
            for (var i = 0; i < ids.Length; i++)
            {
                if (w.Labels[i] != 0 && w.Final[i] > 0 && idOfRoot.TryGetValue(Find(offsets[t] + w.Labels[i] - 1), out var regionId))
                    ids[i] = regionId;
            }
            w.RegionIds = ids;
        }
        return (regions, dropped);
    }

    /// <summary>
    /// The component label nearest crop index <paramref name="i"/> within the seam reach (the mask is
    /// clipped to the search area, whose edge texels can stop a texel or two short of the seam), or 0.
    /// Ties go to the first in scan order.
    /// </summary>
    private static int LabelNear(TileWork w, int i, PubicHairOptions options)
    {
        if (w.Labels[i] != 0)
            return w.Labels[i];
        var reach = Reach(w, options);
        int cx = i % w.W, cy = i / w.W;
        var best = 0;
        var bestDistance = int.MaxValue;
        for (int y = Math.Max(0, cy - reach), yEnd = Math.Min(w.H - 1, cy + reach); y <= yEnd; y++)
        {
            for (int x = Math.Max(0, cx - reach), xEnd = Math.Min(w.W - 1, cx + reach); x <= xEnd; x++)
            {
                var label = w.Labels[y * w.W + x];
                var d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                if (label != 0 && d < bestDistance)
                {
                    best = label;
                    bestDistance = d;
                }
            }
        }
        return best;
    }

    /// <summary>How far from a seam link hair counts as reaching it: the shaping radii plus a texel.</summary>
    private static int Reach(TileWork w, PubicHairOptions options) =>
        (int)MathF.Ceiling((options.CloseRadiusPx + options.DilateRadiusPx) * w.Scale) + 1;
}
