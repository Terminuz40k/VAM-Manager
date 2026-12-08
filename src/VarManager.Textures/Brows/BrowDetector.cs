using System.Numerics;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Brows;

/// <summary>One brow: its mask and spine, or not found.</summary>
public sealed class BrowResult
{
    internal BrowResult(int side, float[] mask, int areaTexels, float areaMm2, BrowSpine? spine, string? notFound)
    {
        Side = side;
        Mask = mask;
        AreaTexels = areaTexels;
        AreaMm2 = areaMm2;
        Spine = spine;
        NotFound = notFound;
    }

    /// <summary>+1 for the figure's left brow (+x on the mesh, <c>_L</c>), −1 for the right (<c>_R</c>).</summary>
    public int Side { get; }

    public string SideName => Side > 0 ? "L" : "R";

    /// <summary>The brow mask over the whole tile: 1 in the brow, 0 elsewhere (all 0 when not found).</summary>
    public float[] Mask { get; }

    public int AreaTexels { get; }

    /// <summary>Brow area on the mesh (mm², texel sizes from the frame map).</summary>
    public float AreaMm2 { get; }

    /// <summary>The spine, or null when no brow was found.</summary>
    public BrowSpine? Spine { get; }

    public bool Found => Spine is not null;

    /// <summary>Why no brow was found, or null.</summary>
    public string? NotFound { get; }
}

/// <summary>The result of <see cref="BrowDetector.Detect"/>: the density map and both brows.</summary>
public sealed class BrowDetection
{
    internal BrowDetection(int resolution, float[] density, float[] search, BrowResult left, BrowResult right, float texelMm,
        (int X, int Y, int Width, int Height) region)
    {
        Resolution = resolution;
        Density = density;
        Search = search;
        Left = left;
        Right = right;
        TexelMm = texelMm;
        Region = region;
    }

    public int Resolution { get; }

    /// <summary>D (SPEC 9.1): brow darkness 0 .. 1 per texel, inside the brow search masks, 0 elsewhere.</summary>
    public float[] Density { get; }

    /// <summary>The union of both search masks as used (0 .. 1).</summary>
    public float[] Search { get; }

    public BrowResult Left { get; }

    public BrowResult Right { get; }

    public IEnumerable<BrowResult> Brows => [Left, Right];

    /// <summary>Median texel size (mm) over the search area: converts the mm parameters to texels.</summary>
    public float TexelMm { get; }

    /// <summary>The rectangle worked on: the search areas plus the reach of the filters.</summary>
    public (int X, int Y, int Width, int Height) Region { get; }
}

/// <summary>
/// Brow detection on a face diffuse (docs/phase2/SPEC.md 9.1). Inside the brow search masks
/// (region masks <c>brow_search_L</c>/<c>_R</c>, SPEC 4.3), measures how much darker each texel is
/// than the local skin, finds the brow as the largest dark region per side and fits its spine. The
/// medial end of the spine is the one nearer the body's midline in 3D (position map), so it is right
/// on any UV layout, mirrored or not.
/// </summary>
/// <remarks>
/// Pure and deterministic: every per-texel value depends only on the inputs, and sums run in a fixed
/// order. The work is confined to the search areas' bounding box plus the reach of the filters.
/// </remarks>
public static class BrowDetector
{
    /// <summary>Spine fitting needs at least this many brow texels.</summary>
    public const int MinTexels = 16;

    /// <param name="diffuse">The face tile diffuse, sRGB, square, at the UV maps' resolution (3+ channels; 1 or 2 is read as grey).</param>
    /// <param name="maps">The face tile's UV maps (position and frame maps).</param>
    /// <param name="searchLeft">brow_search_L over the tile (0 .. 1).</param>
    /// <param name="searchRight">brow_search_R over the tile (0 .. 1).</param>
    /// <param name="exclude">Texels never counted as brow (above 0.5), for example the eye surroundings from <see cref="EyeExclusion"/>; null for none.</param>
    public static BrowDetection Detect(PlanarImage diffuse, UvTileMaps maps, float[] searchLeft, float[] searchRight, BrowDetectionOptions? options = null,
        float[]? exclude = null)
    {
        options ??= BrowDetectionOptions.Default;
        options.Validate();
        var n = maps.Resolution;
        if (diffuse.Width != n || diffuse.Height != n)
            throw new ArgumentException($"The diffuse is {diffuse.Width}x{diffuse.Height}; the UV maps are {n}x{n}.", nameof(diffuse));
        if (searchLeft.Length != maps.TexelCount || searchRight.Length != maps.TexelCount)
            throw new ArgumentException("The search masks must be the UV maps' size.");
        if (exclude is not null && exclude.Length != maps.TexelCount)
            throw new ArgumentException("The exclusion mask must be the UV maps' size.", nameof(exclude));
        var scale = n / (float)BrowDetectionOptions.ReferenceResolution;

        var search = new float[maps.TexelCount];
        for (var i = 0; i < search.Length; i++)
            search[i] = maps.Triangle[i] >= 0 ? Math.Clamp(Math.Max(Clean(searchLeft[i]), Clean(searchRight[i])), 0f, 1f) : 0f;
        if (!Bounds(search, n, out var x0, out var y0, out var x1, out var y1))
            throw new InvalidOperationException("The brow search masks are empty on this tile: is this the face tile, and does the UV set map the face?");

        var texelMm = MedianTexelMm(maps, search);
        var baseSigma = options.BaseSigmaMm / texelMm;
        var smoothSigma = options.SmoothPx * scale;
        var closeRadius = options.CloseRadiusPx * scale;
        var margin = (int)MathF.Ceiling(Gaussian.RadiusPerSigma * baseSigma + Gaussian.RadiusPerSigma * smoothSigma + closeRadius) + 2;
        int rx0 = Math.Max(0, x0 - margin), ry0 = Math.Max(0, y0 - margin);
        int rx1 = Math.Min(n - 1, x1 + margin), ry1 = Math.Min(n - 1, y1 + margin);
        int w = rx1 - rx0 + 1, h = ry1 - ry0 + 1;

        // Crop: lightness, island weight and the search masks.
        var light = new float[w * h];
        var island = new float[w * h];
        var searchCrop = new float[w * h];
        var sideCrops = new[] { new float[w * h], new float[w * h] };
        var grey = diffuse.Channels < 3;
        Parallel.For(0, h, row =>
        {
            for (var col = 0; col < w; col++)
            {
                int i = row * w + col, j = (ry0 + row) * n + rx0 + col;
                light[i] = grey
                    ? Lightness(diffuse[0][j], diffuse[0][j], diffuse[0][j])
                    : Lightness(diffuse[0][j], diffuse[1][j], diffuse[2][j]);
                island[i] = maps.Triangle[j] >= 0 ? 1f : 0f;
                searchCrop[i] = search[j];
                var allowed = island[i] > 0 && !(exclude is not null && exclude[j] > 0.5f);
                sideCrops[0][i] = allowed ? Math.Clamp(Clean(searchLeft[j]), 0f, 1f) : 0f;
                sideCrops[1][i] = allowed ? Math.Clamp(Clean(searchRight[j]), 0f, 1f) : 0f;
            }
        });

        // D = clamp((L_base − L) / ΔL_ref, 0, 1) with a skin base that leaves the dark texels out.
        var weight = (float[])island.Clone();
        var raw = new float[w * h];
        for (var pass = 0; pass < options.BaseIterations; pass++)
        {
            var skin = SkinBase(light, weight, w, h, baseSigma);
            for (var i = 0; i < raw.Length; i++)
            {
                raw[i] = island[i] > 0 ? Math.Clamp((skin[i] - light[i]) / options.DeltaLRef, 0f, 1f) : 0f;
                weight[i] = island[i] > 0 && raw[i] <= options.Threshold ? 1f : 0f;
            }
        }
        var smooth = smoothSigma > 0 ? MaskedGaussian.Blur(raw, island, w, h, smoothSigma) : raw;
        var density = new float[w * h];
        for (var i = 0; i < density.Length; i++)
            density[i] = island[i] > 0 ? Math.Clamp(smooth[i], 0f, 1f) * searchCrop[i] : 0f;

        var brows = new BrowResult[2];
        for (var k = 0; k < 2; k++)
        {
            var side = k == 0 ? 1 : -1;
            brows[k] = Brow(side, density, sideCrops[k], island, w, h, rx0, ry0, maps, options, closeRadius, texelMm);
        }

        var densityFull = new float[maps.TexelCount];
        Paste(density, w, h, densityFull, n, rx0, ry0);
        return new BrowDetection(n, densityFull, search, brows[0], brows[1], texelMm, (rx0, ry0, w, h));
    }

    /// <summary>
    /// The eye surroundings to leave out of the brow: texels within <paramref name="marginCm"/> of an
    /// eye opening on the mesh (the lid, lashes and lid make-up sit there, never the brow). Only
    /// texels inside <paramref name="search"/> are measured; the rest stay 0.
    /// </summary>
    public static float[] EyeExclusion(UvTileMaps maps, Masks.MeshLandmark leftEye, Masks.MeshLandmark rightEye, float marginCm, float[] search)
    {
        if (!(float.IsFinite(marginCm) && marginCm >= 0))
            throw new ArgumentException($"The eye margin is {marginCm} cm; it must be 0 or more.", nameof(marginCm));
        var n = maps.Resolution;
        var result = new float[maps.TexelCount];
        if (marginCm == 0)
            return result;
        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                if (search[i] <= 0 || !TexelPosition(maps, x, y, out var p))
                    continue;
                if (Math.Min(leftEye.DistanceTo(p), rightEye.DistanceTo(p)) < marginCm)
                    result[i] = 1f;
            }
        });
        return result;
    }

    private static float Clean(float value) => float.IsFinite(value) ? value : 0f;

    /// <summary>CIELAB L* of an sRGB colour (channel values 0 .. 1).</summary>
    internal static float Lightness(float r, float g, float b)
    {
        var y = 0.2126729 * ColorSpace.SrgbToLinear(Math.Clamp(Clean(r), 0f, 1f))
            + 0.7151522 * ColorSpace.SrgbToLinear(Math.Clamp(Clean(g), 0f, 1f))
            + 0.0721750 * ColorSpace.SrgbToLinear(Math.Clamp(Clean(b), 0f, 1f));
        var f = y > 216.0 / 24389 ? Math.Cbrt(y) : (24389.0 / 27 * y + 16) / 116;
        return (float)(116 * f - 16);
    }

    private static BrowResult Brow(int side, float[] density, float[] searchSide, float[] island, int w, int h, int rx0, int ry0,
        UvTileMaps maps, BrowDetectionOptions options, float closeRadius, float texelMm)
    {
        var n = maps.Resolution;
        var empty = new float[maps.TexelCount];
        var candidate = new float[w * h];
        for (var i = 0; i < candidate.Length; i++)
            candidate[i] = searchSide[i] > 0 && density[i] > options.Threshold ? 1f : 0f;

        var closed = closeRadius >= 0.5f ? Morphology.Close(candidate, w, h, closeRadius) : candidate;
        // The closing may reach past the search area or into the gutter: the brow stays inside both.
        for (var i = 0; i < closed.Length; i++)
            closed[i] = closed[i] > 0.5f && searchSide[i] > 0 && island[i] > 0 ? 1f : 0f;

        var maxDensity = 0f;
        for (var i = 0; i < closed.Length; i++)
        {
            if (closed[i] > 0)
                maxDensity = Math.Max(maxDensity, density[i]);
        }
        if (maxDensity <= options.Threshold)
            return new BrowResult(side, empty, 0, 0, null, $"no texel in the search area is darker than the threshold (D > {options.Threshold})");

        // Dark regions that touch (brow and lid make-up or socket shading) are split along the
        // valley of D between them: seeded watershed from the cores. A soft brow that never
        // reaches the seed level gets a seed level halfway between the threshold and its darkest D.
        var seedLevel = Math.Min(options.SeedThreshold, options.Threshold + 0.5f * (maxDensity - options.Threshold));
        var lateral = new float[w * h];
        for (var i = 0; i < lateral.Length; i++)
            lateral[i] = closed[i] > 0 && TexelPosition(maps, rx0 + i % w, ry0 + i / w, out var q) ? MathF.Abs(q.X) : float.NaN;
        var regions = SplitByValleys(closed, density, w, h, seedLevel, options.MergeRatio, lateral, options.StackOverlap, out var regionCount);
        if (regionCount == 0)
        {
            // No core at all (cannot happen with the seed level above, kept as a safe fallback):
            // the connected dark areas themselves are the regions.
            var components = Morphology.Label(closed, w, h);
            regions = components.Labels;
            regionCount = components.Count;
        }

        // The brow is the uppermost (on the body, +y in 3D) of the sizable regions.
        var mass = new double[regionCount + 1];
        var up = new double[regionCount + 1];
        var upWeight = new double[regionCount + 1];
        for (var i = 0; i < regions.Length; i++)
        {
            var r = regions[i];
            if (r == 0)
                continue;
            mass[r] += density[i];
            if (TexelPosition(maps, rx0 + i % w, ry0 + i / w, out var p))
            {
                up[r] += density[i] * p.Y;
                upWeight[r] += density[i];
            }
        }
        var heaviest = mass.Max();
        var chosen = 0;
        for (var r = 1; r <= regionCount; r++)
        {
            if (mass[r] < options.MinShare * heaviest || upWeight[r] <= 0)
                continue;
            if (chosen == 0 || up[r] / upWeight[r] > up[chosen] / upWeight[chosen])
                chosen = r;
        }
        if (chosen == 0)
            return new BrowResult(side, empty, 0, 0, null, $"{regionCount} dark area(s) found, but none qualified as a brow (none large enough and on the mesh)");

        var picked = new float[w * h];
        for (var i = 0; i < picked.Length; i++)
            picked[i] = regions[i] == chosen ? 1f : 0f;
        var filled = Morphology.FillHoles(picked, w, h);

        var mask = new float[w * h];
        var count = 0;
        double areaMm2 = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (!(filled[i] > 0.5f && searchSide[i] > 0 && island[i] > 0))
                continue;
            mask[i] = 1f;
            count++;
            var t = maps.Triangle[(ry0 + i / w) * n + rx0 + i % w];
            areaMm2 += (double)maps.TexelSizeMm[t] * maps.TexelSizeMm[t];
        }

        var full = new float[maps.TexelCount];
        Paste(mask, w, h, full, n, rx0, ry0);
        if (count < MinTexels || areaMm2 < options.MinAreaMm2)
            return new BrowResult(side, empty, 0, 0, null, $"the brow region is {areaMm2:0.#} mm² ({count} texels), smaller than a brow ({options.MinAreaMm2} mm²)");

        var spine = FitSpine(side, mask, density, w, h, rx0, ry0, maps, options.ControlPoints, texelMm);
        return new BrowResult(side, full, count, (float)areaMm2, spine, null);
    }

    /// <summary>
    /// Splits the foreground of <paramref name="region"/> into regions, one per core (connected
    /// texels with D above <paramref name="seedThreshold"/>), by a priority flood that always grows
    /// into the darkest unclaimed texel next: where two dark areas touch, the border falls on the
    /// valley of D between them. Foreground without a core is dropped (it holds no clear brow).
    /// Two regions whose valley is shallow (its D at least <paramref name="mergeRatio"/> times the
    /// lower of their two peaks: a sparse brow head next to the dense body) are one region again, and
    /// so are touching regions that lie side by side rather than one above the other: their cores
    /// (D at least half their peak) overlap in <paramref name="lateral"/> (|x| on the mesh) by less
    /// than <paramref name="stackOverlap"/> of the shorter one (clumps of a patchy brow). Lid make-up
    /// lies under the brow across the same |x| range, so it stays apart.
    /// Ties go to the lower texel index, so the result is the same every run.
    /// </summary>
    internal static int[] SplitByValleys(float[] region, float[] density, int w, int h, float seedThreshold, float mergeRatio,
        float[]? lateral, float stackOverlap, out int count)
    {
        var seeds = new float[region.Length];
        for (var i = 0; i < seeds.Length; i++)
            seeds[i] = region[i] > 0.5f && density[i] > seedThreshold ? 1f : 0f;
        var components = Morphology.Label(seeds, w, h);
        count = components.Count;
        var labels = (int[])components.Labels.Clone();
        var peak = new float[count + 1];
        for (var i = 0; i < labels.Length; i++)
            peak[labels[i]] = Math.Max(peak[labels[i]], density[i]);
        var saddles = new Dictionary<(int, int), float>();
        var queue = new PriorityQueue<int, (float, int)>();
        for (var i = 0; i < labels.Length; i++)
        {
            if (labels[i] != 0)
                queue.Enqueue(i, (-density[i], i));
        }
        while (queue.TryDequeue(out var i, out _))
        {
            int x = i % w, y = i / w;
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= w || ny >= h)
                        continue;
                    var j = ny * w + nx;
                    if (region[j] <= 0.5f)
                        continue;
                    if (labels[j] != 0)
                    {
                        if (labels[j] != labels[i])
                        {
                            var key = (Math.Min(labels[i], labels[j]), Math.Max(labels[i], labels[j]));
                            var pass = Math.Min(density[i], density[j]);
                            if (!saddles.TryGetValue(key, out var known) || pass > known)
                                saddles[key] = pass;
                        }
                        continue;
                    }
                    labels[j] = labels[i];
                    queue.Enqueue(j, (-density[j], j));
                }
            }
        }

        // Merge across shallow valleys (union-find, highest saddle first), then renumber 1..count.
        var parent = Enumerable.Range(0, count + 1).ToArray();
        int Find(int a)
        {
            while (parent[a] != a)
                a = parent[a] = parent[parent[a]];
            return a;
        }
        var lo = new float[count + 1];
        var hi = new float[count + 1];
        Array.Fill(lo, float.MaxValue);
        Array.Fill(hi, float.MinValue);
        if (lateral is not null)
        {
            for (var i = 0; i < labels.Length; i++)
            {
                var r = labels[i];
                if (r == 0 || float.IsNaN(lateral[i]) || density[i] < 0.5f * peak[r])
                    continue;
                lo[r] = Math.Min(lo[r], lateral[i]);
                hi[r] = Math.Max(hi[r], lateral[i]);
            }
        }
        bool SideBySide(int a, int b)
        {
            if (lateral is null || stackOverlap <= 0 || lo[a] > hi[a] || lo[b] > hi[b])
                return false;
            var overlap = Math.Min(hi[a], hi[b]) - Math.Max(lo[a], lo[b]);
            var shorter = Math.Min(hi[a] - lo[a], hi[b] - lo[b]);
            return overlap < stackOverlap * Math.Max(shorter, 1e-6f);
        }
        foreach (var ((a, b), pass) in saddles.OrderByDescending(e => e.Value).ThenBy(e => e.Key.Item1).ThenBy(e => e.Key.Item2))
        {
            if (pass >= mergeRatio * Math.Min(peak[a], peak[b]) || SideBySide(a, b))
            {
                int ra = Find(a), rb = Find(b);
                if (ra != rb)
                    parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
            }
        }
        var renumber = new int[count + 1];
        var next = 0;
        for (var r = 1; r <= count; r++)
        {
            if (Find(r) == r)
                renumber[r] = ++next;
        }
        for (var i = 0; i < labels.Length; i++)
        {
            if (labels[i] != 0)
                labels[i] = renumber[Find(labels[i])];
        }
        count = next;
        return labels;
    }

    /// <summary>
    /// The spine: D-weighted principal axis of the brow, <paramref name="points"/> slices evenly
    /// spaced along it from end to end, each slice's D-weighted centroid across the axis, a natural
    /// cubic spline through them, then the end nearer the midline in 3D made t = 0.
    /// </summary>
    private static BrowSpine FitSpine(int side, float[] mask, float[] density, int w, int h, int rx0, int ry0, UvTileMaps maps, int points, float texelMm)
    {
        // Weighted principal axis, sums in double in scan order (deterministic).
        double sw = 0, sx = 0, sy = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0)
                continue;
            var d = Weight(density[i]);
            sw += d;
            sx += d * (rx0 + i % w);
            sy += d * (ry0 + i / w);
        }
        double cx = sx / sw, cy = sy / sw, cxx = 0, cxy = 0, cyy = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0)
                continue;
            var d = Weight(density[i]);
            double dx = rx0 + i % w - cx, dy = ry0 + i / w - cy;
            cxx += d * dx * dx;
            cxy += d * dx * dy;
            cyy += d * dy * dy;
        }
        var angle = 0.5 * Math.Atan2(2 * cxy, cxx - cyy);
        double ax = Math.Cos(angle), ay = Math.Sin(angle), nx = -ay, ny = ax;

        // Extent along the axis.
        double lo = double.MaxValue, hi = double.MinValue;
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0)
                continue;
            var s = (rx0 + i % w - cx) * ax + (ry0 + i / w - cy) * ay;
            lo = Math.Min(lo, s);
            hi = Math.Max(hi, s);
        }
        if (hi - lo < 1)
            hi = lo + 1;

        // Slices: control point k sits at s_k (ends exactly at the extent), with the D-weighted
        // centroid across the axis and the D-weighted mean 3D position of its slice.
        var step = (hi - lo) / (points - 1);
        var weightSum = new double[points];
        var across = new double[points];
        var position = new Vector3[points];
        var positionWeight = new double[points];
        var p3 = new double[points, 3];
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0)
                continue;
            int x = rx0 + i % w, y = ry0 + i / w;
            var s = (x - cx) * ax + (y - cy) * ay;
            var k = (int)Math.Round((s - lo) / step);
            k = Math.Clamp(k, 0, points - 1);
            var d = Weight(density[i]);
            weightSum[k] += d;
            across[k] += d * ((x - cx) * nx + (y - cy) * ny);
            if (TexelPosition(maps, x, y, out var q))
            {
                p3[k, 0] += d * q.X;
                p3[k, 1] += d * q.Y;
                p3[k, 2] += d * q.Z;
                positionWeight[k] += d;
            }
        }
        var perp = new double[points];
        var known = new bool[points];
        for (var k = 0; k < points; k++)
        {
            known[k] = weightSum[k] > 0;
            if (known[k])
                perp[k] = across[k] / weightSum[k];
            if (positionWeight[k] > 0)
                position[k] = new Vector3((float)(p3[k, 0] / positionWeight[k]), (float)(p3[k, 1] / positionWeight[k]), (float)(p3[k, 2] / positionWeight[k]));
        }
        FillGaps(perp, known);
        var hasPosition = positionWeight.Select(v => v > 0).ToArray();
        FillGaps(position, hasPosition);

        // The end nearer the midline (|x| on the mesh) is medial.
        var reverse = MathF.Abs(position[points - 1].X) < MathF.Abs(position[0].X);

        // Dense samples of the spline, then t by arc length.
        var moments = BrowSpine.NaturalSplineMoments(perp);
        const int dense = 1024;
        var px = new double[dense + 1];
        var py = new double[dense + 1];
        for (var j = 0; j <= dense; j++)
        {
            var u = (double)j / dense * (points - 1);
            var s = lo + u * step;
            var a = BrowSpine.EvaluateSpline(perp, moments, u);
            px[j] = cx + s * ax + a * nx;
            py[j] = cy + s * ay + a * ny;
        }
        if (reverse)
        {
            Array.Reverse(px);
            Array.Reverse(py);
        }
        var arc = new double[dense + 1];
        for (var j = 1; j <= dense; j++)
            arc[j] = arc[j - 1] + Math.Sqrt((px[j] - px[j - 1]) * (px[j] - px[j - 1]) + (py[j] - py[j - 1]) * (py[j] - py[j - 1]));
        var length = arc[dense];

        var count = BrowSpine.SampleCount;
        float[] sxs = new float[count], sys = new float[count];
        var segment = 0;
        for (var j = 0; j < count; j++)
        {
            var target = length * j / (count - 1);
            while (segment < dense - 1 && arc[segment + 1] < target)
                segment++;
            var span = arc[segment + 1] - arc[segment];
            var f = span > 0 ? Math.Clamp((target - arc[segment]) / span, 0, 1) : 0;
            sxs[j] = (float)(px[segment] + f * (px[segment + 1] - px[segment]));
            sys[j] = (float)(py[segment] + f * (py[segment + 1] - py[segment]));
        }

        // Tangents (toward the tail) and the up side.
        float[] tx = new float[count], ty = new float[count], ux = new float[count], uy = new float[count];
        double upVote = 0, lengthMm = 0;
        for (var j = 0; j < count; j++)
        {
            int j0 = Math.Max(0, j - 1), j1 = Math.Min(count - 1, j + 1);
            double dx = sxs[j1] - sxs[j0], dy = sys[j1] - sys[j0];
            var len = Math.Sqrt(dx * dx + dy * dy);
            (dx, dy) = len > 0 ? (dx / len, dy / len) : (ax, ay);
            tx[j] = (float)dx;
            ty[j] = (float)dy;
            ux[j] = (float)-dy;
            uy[j] = (float)dx;
            if (TexelTriangle(maps, sxs[j], sys[j]) is var t and >= 0)
            {
                // 3D up (+y) in texel directions: +U is +x in the image, +V is −y.
                var upU = maps.FrameU[3 * t + 1];
                var upV = maps.FrameV[3 * t + 1];
                upVote += ux[j] * upU - uy[j] * upV;
                if (j > 0)
                {
                    var seg = Math.Sqrt((sxs[j] - sxs[j - 1]) * (sxs[j] - sxs[j - 1]) + (sys[j] - sys[j - 1]) * (sys[j] - sys[j - 1]));
                    lengthMm += seg * maps.TexelSizeMm[t];
                }
            }
            else if (j > 0)
            {
                var seg = Math.Sqrt((sxs[j] - sxs[j - 1]) * (sxs[j] - sxs[j - 1]) + (sys[j] - sys[j - 1]) * (sys[j] - sys[j - 1]));
                lengthMm += seg * texelMm;
            }
        }
        if (upVote < 0)
        {
            for (var j = 0; j < count; j++)
            {
                ux[j] = -ux[j];
                uy[j] = -uy[j];
            }
        }

        var controls = new BrowSpinePoint[points];
        for (var k = 0; k < points; k++)
        {
            var src = reverse ? points - 1 - k : k;
            var s = lo + src * step;
            controls[k] = new BrowSpinePoint((float)(cx + s * ax + perp[src] * nx), (float)(cy + s * ay + perp[src] * ny),
                0, position[src]);
        }
        // t of each control point: its nearest place on the sampled curve.
        var spine = new BrowSpine(side, controls, sxs, sys, tx, ty, ux, uy, (float)length, (float)lengthMm);
        for (var k = 0; k < points; k++)
            controls[k] = controls[k] with { T = k == 0 ? 0 : k == points - 1 ? 1 : spine.Project(controls[k].X, controls[k].Y).T };
        return spine;
    }

    /// <summary>Slice weight of a brow texel: D, with a floor so a pale part of the brow still counts.</summary>
    private static double Weight(float density) => Math.Max(density, 0.05f);

    private static void FillGaps(double[] values, bool[] known)
    {
        for (var k = 0; k < values.Length; k++)
        {
            if (known[k])
                continue;
            int a = k - 1, b = k + 1;
            while (a >= 0 && !known[a])
                a--;
            while (b < values.Length && !known[b])
                b++;
            values[k] = a < 0 ? (b < values.Length ? values[b] : 0)
                : b >= values.Length ? values[a]
                : values[a] + (values[b] - values[a]) * (k - a) / (b - a);
        }
    }

    private static void FillGaps(Vector3[] values, bool[] known)
    {
        for (var c = 0; c < 3; c++)
        {
            var plane = values.Select(v => (double)(c == 0 ? v.X : c == 1 ? v.Y : v.Z)).ToArray();
            FillGaps(plane, (bool[])known.Clone());
            for (var k = 0; k < values.Length; k++)
            {
                values[k] = c switch
                {
                    0 => values[k] with { X = (float)plane[k] },
                    1 => values[k] with { Y = (float)plane[k] },
                    _ => values[k] with { Z = (float)plane[k] },
                };
            }
        }
    }

    private static int TexelTriangle(UvTileMaps maps, float x, float y)
    {
        int ix = (int)MathF.Round(x), iy = (int)MathF.Round(y);
        if (ix < 0 || iy < 0 || ix >= maps.Resolution || iy >= maps.Resolution)
            return -1;
        return maps.Triangle[iy * maps.Resolution + ix];
    }

    /// <summary>The 3D position (cm) of texel (x, y)'s center, false in the gutter.</summary>
    internal static bool TexelPosition(UvTileMaps maps, int x, int y, out Vector3 position)
    {
        position = default;
        if (!maps.TryGetBarycentric(x, y, out var w0, out var w1, out var w2))
            return false;
        var o = 9 * maps.Triangle[y * maps.Resolution + x];
        var p = maps.TrianglePositions;
        position = new Vector3(
            w0 * p[o] + w1 * p[o + 3] + w2 * p[o + 6],
            w0 * p[o + 1] + w1 * p[o + 4] + w2 * p[o + 7],
            w0 * p[o + 2] + w1 * p[o + 5] + w2 * p[o + 8]);
        return true;
    }

    /// <summary>
    /// The local skin base: masked Gaussian of L with σ in texels, computed on a grid coarsened by a
    /// whole factor (the base is smooth, so this changes nothing visible and keeps a wide σ cheap),
    /// then interpolated back bilinearly.
    /// </summary>
    internal static float[] SkinBase(float[] light, float[] weight, int w, int h, float sigma)
    {
        var f = Math.Max(1, (int)MathF.Floor(sigma / 4));
        if (f == 1)
            return MaskedGaussian.Blur(light, weight, w, h, sigma);

        int cw = (w + f - 1) / f, ch = (h + f - 1) / f;
        var sumLw = new float[cw * ch];
        var sumW = new float[cw * ch];
        Parallel.For(0, ch, by =>
        {
            for (var bx = 0; bx < cw; bx++)
            {
                double lw = 0, ww = 0;
                for (int y = by * f, yEnd = Math.Min(h, y + f); y < yEnd; y++)
                {
                    for (int x = bx * f, xEnd = Math.Min(w, x + f); x < xEnd; x++)
                    {
                        var i = y * w + x;
                        lw += light[i] * weight[i];
                        ww += weight[i];
                    }
                }
                sumLw[by * cw + bx] = (float)lw;
                sumW[by * cw + bx] = (float)ww;
            }
        });
        var blurLw = Gaussian.Blur(sumLw, cw, ch, sigma / f);
        var blurW = Gaussian.Blur(sumW, cw, ch, sigma / f);
        var coarse = new float[cw * ch];
        var valid = new bool[cw * ch];
        for (var i = 0; i < coarse.Length; i++)
        {
            valid[i] = blurW[i] > MaskedGaussian.MinWeight;
            coarse[i] = valid[i] ? blurLw[i] / blurW[i] : 0f;
        }

        var result = new float[w * h];
        Parallel.For(0, h, y =>
        {
            // Coarse cell centres sit at (b + 0.5)·f − 0.5 in texels.
            var gy = Math.Clamp((y + 0.5f) / f - 0.5f, 0f, ch - 1);
            var y0 = Math.Min((int)gy, ch - 1);
            var y1 = Math.Min(y0 + 1, ch - 1);
            var fy = gy - y0;
            for (var x = 0; x < w; x++)
            {
                var gx = Math.Clamp((x + 0.5f) / f - 0.5f, 0f, cw - 1);
                var x0 = Math.Min((int)gx, cw - 1);
                var x1 = Math.Min(x0 + 1, cw - 1);
                var fx = gx - x0;
                float sum = 0, sumWeight = 0;
                Accumulate(y0 * cw + x0, (1 - fx) * (1 - fy));
                Accumulate(y0 * cw + x1, fx * (1 - fy));
                Accumulate(y1 * cw + x0, (1 - fx) * fy);
                Accumulate(y1 * cw + x1, fx * fy);
                result[y * w + x] = sumWeight > 0 ? sum / sumWeight : light[y * w + x];

                void Accumulate(int i, float k)
                {
                    if (valid[i] && k > 0)
                    {
                        sum += k * coarse[i];
                        sumWeight += k;
                    }
                }
            }
        });
        return result;
    }

    private static bool Bounds(float[] plane, int n, out int x0, out int y0, out int x1, out int y1)
    {
        x0 = y0 = int.MaxValue;
        x1 = y1 = -1;
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                if (plane[y * n + x] <= 0)
                    continue;
                x0 = Math.Min(x0, x);
                x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y);
                y1 = Math.Max(y1, y);
            }
        }
        return x1 >= 0;
    }

    private static float MedianTexelMm(UvTileMaps maps, float[] search)
    {
        var values = new List<float>();
        for (var i = 0; i < search.Length; i++)
        {
            if (search[i] > 0.5f && maps.Triangle[i] >= 0)
                values.Add(maps.TexelSizeMm[maps.Triangle[i]]);
        }
        if (values.Count == 0)
        {
            for (var i = 0; i < search.Length; i++)
            {
                if (search[i] > 0 && maps.Triangle[i] >= 0)
                    values.Add(maps.TexelSizeMm[maps.Triangle[i]]);
            }
        }
        values.Sort();
        var median = values[values.Count / 2];
        if (!(median > 0) || !float.IsFinite(median))
            throw new InvalidOperationException("The face tile's texel size is not usable (degenerate UV triangles in the brow area).");
        return median;
    }

    private static void Paste(float[] crop, int w, int h, float[] full, int n, int x0, int y0)
    {
        for (var row = 0; row < h; row++)
            Array.Copy(crop, row * w, full, (y0 + row) * n + x0, w);
    }
}
