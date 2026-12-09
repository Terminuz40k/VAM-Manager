using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Brows;

/// <summary>One rendered hair: its path in tile texel coordinates (texel (x, y) at (x, y), y down), root first.</summary>
public sealed class BrowStrand
{
    internal BrowStrand(int side, float[] x, float[] y, float lengthPx, float targetLengthPx, float widthPx, float height)
    {
        Side = side;
        PathX = x;
        PathY = y;
        LengthPx = lengthPx;
        TargetLengthPx = targetLengthPx;
        WidthPx = widthPx;
        Height = height;
    }

    /// <summary>+1 for the left brow, −1 for the right (as <see cref="BrowResult.Side"/>).</summary>
    public int Side { get; }

    public float[] PathX { get; }

    public float[] PathY { get; }

    /// <summary>The drawn length in texels (shorter than <see cref="TargetLengthPx"/> when the strand met the edge of the allowed area or of the flow).</summary>
    public float LengthPx { get; }

    /// <summary>The length drawn from U(min, max) mm, in texels.</summary>
    public float TargetLengthPx { get; }

    public bool Clipped => LengthPx < TargetLengthPx - 1e-3f;

    /// <summary>The width at the root, texels.</summary>
    public float WidthPx { get; }

    /// <summary>h0, in units of the root half-width.</summary>
    public float Height { get; }
}

/// <summary>Where one brow's roots may grow: the brow mask, the density D that weights them, and the brow's area on the mesh.</summary>
public sealed class BrowStrandSource
{
    public required int Side { get; init; }

    /// <summary>The brow mask over the tile (above 0.5 = brow).</summary>
    public required float[] Mask { get; init; }

    /// <summary>The brow density D over the tile (0 .. 1); null means 1 everywhere in the mask.</summary>
    public float[]? Density { get; init; }

    /// <summary>The brow's area on the mesh, mm² (sets the root count with <see cref="BrowStrandOptions.Density"/>).</summary>
    public required float AreaMm2 { get; init; }
}

/// <summary>What <see cref="BrowStrands.Render(int, float, IReadOnlyList{BrowStrandSource}, BrowStrands.FlowSampler, float[], int, BrowStrandOptions?)"/> drew.</summary>
public sealed class BrowStrandResult
{
    internal BrowStrandResult(int resolution, float texelMm, float[] height, float[] coverage, IReadOnlyList<BrowStrand> strands,
        (int X, int Y, int Width, int Height) region, IReadOnlyDictionary<int, int> requested)
    {
        Resolution = resolution;
        TexelMm = texelMm;
        Height = height;
        Coverage = coverage;
        Strands = strands;
        Region = region;
        Requested = requested;
    }

    public int Resolution { get; }

    public float TexelMm { get; }

    /// <summary>
    /// The strand height over <see cref="Region"/> (row-major, Region.Width per row), in texels (a
    /// hair of root half-width r stands h0 · r high at its root), downsampled from the supersampled
    /// max-blended buffer. 0 where no hair is, and in the region's outer two texels, so the gradient
    /// fits inside the region. Only the region is kept: a whole 4096 tile would cost 64 MB a plane.
    /// </summary>
    public float[] Height { get; }

    /// <summary>
    /// Share of each texel of <see cref="Region"/> the hairs cover (0 .. 1, filtered like the height).
    /// The diffuse strand layer (SPEC 9.4 step 7, <see cref="BrowStrandLayers.Darken"/>) darkens by it;
    /// <see cref="BrowStrandLayers.MixDiffuseDetail(BrowStrandResult, PlanarImage, float[], (int X, int Y, int Width, int Height), float[], BrowStrandOptions, Func{int, int, bool}?)"/> mixes it like the height.
    /// </summary>
    public float[] Coverage { get; }

    public IReadOnlyList<BrowStrand> Strands { get; }

    /// <summary>The rectangle (texels) that holds every hair with room for the filter and the gradient; empty without strands.</summary>
    public (int X, int Y, int Width, int Height) Region { get; }

    /// <summary>The height at tile texel (x, y); 0 outside <see cref="Region"/>.</summary>
    public float HeightAt(int x, int y)
    {
        x -= Region.X;
        y -= Region.Y;
        return x < 0 || y < 0 || x >= Region.Width || y >= Region.Height ? 0f : Height[y * Region.Width + x];
    }

    /// <summary>Roots asked for per side (density × area, plus the ring); <see cref="Strands"/> may hold fewer when the sampler or the flow ran out.</summary>
    public IReadOnlyDictionary<int, int> Requested { get; }
}

/// <summary>
/// The brow strand renderer (docs/phase2/SPEC.md 9.4 steps 1–5 and 8):
/// <list type="number">
/// <item><b>Roots:</b> Poisson-disk sampling inside each brow mask with density ∝ D^γ, the count
/// set by the density (per mm²) times the brow's area on the mesh, plus a sparse ring in a 4 px × s
/// feather outside the mask.</item>
/// <item><b>Paths:</b> RK2 (midpoint) along the flow field, step 0.5 px, for L ~ U(6, 10) mm
/// converted through the texel size, each strand turned by a constant jitter and a slight even bend.
/// A path stops early where the flow is undefined or where its hair would reach past the allowed
/// area (the edit mask), and is tapered over the length it got.</item>
/// <item><b>Profile:</b> width w0 = max(0.08 mm, 1 px) at the root, tapering to 0.3 · w0 at the tip;
/// cross-section h = h0 · taper · r0 · sqrt(1 − (d/r)²), h0 ~ U(0.8, 1.0). Flat ends: the hair
/// starts at its root and stops at its tip.</item>
/// <item><b>Render</b> into a height buffer at 4× (SPEC: 2×) with max blending (overlapping hairs
/// don't stack), then a tent downsample, so hairs one texel wide don't stair-step.</item>
/// <item><b>To normals</b> (<see cref="Apply"/>): slopes = strength × gradient of the height, added
/// to the cleaned normal's slopes, encoded only inside the allowed area.</item>
/// </list>
/// Deterministic: every random draw comes from one <see cref="Random"/> seeded with the job's seed,
/// in a fixed order (left brow, then right; roots, then per strand length, jitter, bend, height).
/// </summary>
public static class BrowStrands
{
    /// <summary>The hair direction at tile coordinates (x, y): a unit vector root → tip, or false where undefined.</summary>
    public delegate bool FlowSampler(float x, float y, out float dx, out float dy);

    /// <summary>Hairs keep this many texels (beyond their half-width) clear of the allowed area's edge: the tent filter (1) and the gradient stencil (1), plus half a texel.</summary>
    public const float EdgeClearancePx = 2.5f;

    /// <summary>The detected brows and the flow field of T4-1 and T4-3; hairs only within <paramref name="allowed"/> (the edit mask).</summary>
    public static BrowStrandResult Render(BrowDetection detection, BrowFlowField field, float[] allowed, int seed, BrowStrandOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(detection);
        ArgumentNullException.ThrowIfNull(field);
        if (field.Resolution != detection.Resolution)
            throw new ArgumentException($"The flow field is at {field.Resolution} px; the detection at {detection.Resolution} px.", nameof(field));
        var sources = detection.Brows.Where(b => b.Found)
            .Select(b => new BrowStrandSource { Side = b.Side, Mask = b.Mask, Density = detection.Density, AreaMm2 = b.AreaMm2 })
            .ToList();
        return Render(detection.Resolution, detection.TexelMm, sources, field.TryGetDirection, allowed, seed, options);
    }

    /// <param name="resolution">The tile's width and height in texels.</param>
    /// <param name="texelMm">The size of a texel on the mesh, mm.</param>
    /// <param name="sources">The brows, in the order their roots are drawn.</param>
    /// <param name="flow">The hair direction.</param>
    /// <param name="allowed">Where hairs may put relief (above 0.5), for example the edit mask on the brows' islands.</param>
    /// <param name="seed">The job's seed.</param>
    public static BrowStrandResult Render(int resolution, float texelMm, IReadOnlyList<BrowStrandSource> sources, FlowSampler flow, float[] allowed,
        int seed, BrowStrandOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentNullException.ThrowIfNull(allowed);
        options ??= BrowStrandOptions.Default;
        options.Validate();
        var n = resolution;
        if (n <= 0)
            throw new ArgumentOutOfRangeException(nameof(resolution));
        if (!float.IsFinite(texelMm) || texelMm <= 0)
            throw new ArgumentException($"The texel size is {texelMm} mm; it must be above 0.", nameof(texelMm));
        Gaussian.CheckPlane(allowed, n, n, nameof(allowed));
        foreach (var source in sources)
        {
            Gaussian.CheckPlane(source.Mask, n, n, nameof(sources));
            if (source.Density is not null)
                Gaussian.CheckPlane(source.Density, n, n, nameof(sources));
        }

        var scale = n / (float)BrowDetectionOptions.ReferenceResolution;
        var widthPx = Math.Max(options.WidthMm / texelMm, options.MinWidthPx);
        var r0 = widthPx / 2;
        var clearance = r0 + EdgeClearancePx;
        var clear = ClearanceField.Compute(allowed, n);

        var random = new Random(seed);
        var strands = new List<BrowStrand>();
        var requested = new Dictionary<int, int>();
        foreach (var source in sources)
        {
            var roots = Roots(n, source, flow, allowed, clear, clearance, scale, options, random, out var count);
            requested[source.Side] = requested.GetValueOrDefault(source.Side) + count;
            foreach (var (rx, ry) in roots)
            {
                var length = Lerp(options.LengthMinMm, options.LengthMaxMm, (float)random.NextDouble()) / texelMm;
                var jitter = (2 * (float)random.NextDouble() - 1) * options.AngleJitter;
                var bend = (2 * (float)random.NextDouble() - 1) * options.Bend;
                var h0 = Lerp(options.HeightMin, options.HeightMax, (float)random.NextDouble());
                if (Path(rx, ry, length, jitter, bend, flow, clear, n, clearance, options.StepPx) is { } path)
                    strands.Add(new BrowStrand(source.Side, path.X, path.Y, path.Length, length, widthPx, h0));
            }
        }

        var (region, height, coverage) = Rasterize(strands, n, r0, options);
        // Safety: nothing outside the allowed area (paths keep their clearance, so normally a no-op).
        for (var row = 0; row < region.Height; row++)
        {
            for (var col = 0; col < region.Width; col++)
            {
                if (!(allowed[(region.Y + row) * n + region.X + col] > 0.5f))
                {
                    height[row * region.Width + col] = 0;
                    coverage[row * region.Width + col] = 0;
                }
            }
        }
        return new BrowStrandResult(n, texelMm, height, coverage, strands, region, requested);
    }

    /// <summary>
    /// The strand slopes over <see cref="BrowStrandResult.Region"/>: <paramref name="strength"/> × the
    /// height's gradient (central differences, +v up as in <see cref="NormalSlopes.FromHeight"/>).
    /// The region's outer texels hold no height, so the gradient never needs a texel outside it.
    /// </summary>
    public static PlanarImage Slopes(BrowStrandResult strands, float strength)
    {
        ArgumentNullException.ThrowIfNull(strands);
        var (_, _, w, h) = strands.Region;
        return w <= 0 || h <= 0 ? new PlanarImage(1, 1, 2) : NormalSlopes.FromHeight(strands.Height, w, h, strength);
    }

    /// <summary>
    /// Adds the strand slopes to <paramref name="cleaned"/> (the brow-removed normal map) and encodes
    /// it. Only texels inside <paramref name="allowed"/> whose slopes changed are re-encoded; every
    /// other texel is copied bit-identical from <paramref name="cleaned"/>.
    /// </summary>
    public static PlanarImage Apply(PlanarImage cleaned, NormalConvention convention, BrowStrandResult strands, float strength, float[] allowed)
    {
        ArgumentNullException.ThrowIfNull(cleaned);
        ArgumentNullException.ThrowIfNull(strands);
        if (cleaned.Width != strands.Resolution || cleaned.Height != strands.Resolution)
            throw new ArgumentException($"The normal map is {cleaned.Width}x{cleaned.Height}; the strands are at {strands.Resolution} px.", nameof(cleaned));
        Gaussian.CheckPlane(allowed, cleaned.Width, cleaned.Height, nameof(allowed));
        if (!float.IsFinite(strength) || strength < 0)
            throw new ArgumentException($"The strength is {strength}; it must be 0 or more.", nameof(strength));
        var map = NormalMap.Decode(cleaned, convention);
        var slopes = map.Slopes();
        var mask = new float[allowed.Length];
        var (x0, y0, w, h) = strands.Region;
        if (w > 0 && h > 0)
        {
            var add = Slopes(strands, strength);
            var n = cleaned.Width;
            for (var row = 0; row < h; row++)
            {
                for (var col = 0; col < w; col++)
                {
                    int k = row * w + col, i = (y0 + row) * n + x0 + col;
                    if (!(allowed[i] > 0.5f) || (add[0][k] == 0f && add[1][k] == 0f))
                        continue;
                    slopes[0][i] += add[0][k];
                    slopes[1][i] += add[1][k];
                    mask[i] = 1f;
                }
            }
        }
        return map.EncodeEdited(slopes, mask);
    }

    /// <summary>
    /// The roots of one brow: Poisson-disk samples (variable radius) drawn with weight D^γ inside the
    /// mask and a sparse falling ring in the feather outside it, only where hairs may grow and the
    /// flow is defined.
    /// </summary>
    private static List<(float X, float Y)> Roots(int n, BrowStrandSource source, FlowSampler flow, float[] allowed, ClearanceField clear, float clearance,
        float scale, BrowStrandOptions options, Random random, out int count)
    {
        var roots = new List<(float X, float Y)>();
        count = 0;
        if (!Bounds(source.Mask, n, out var bx0, out var by0, out var bx1, out var by1))
            return roots;
        var featherPx = options.RootFeatherPx * scale;
        var pad = (int)MathF.Ceiling(featherPx) + 1;
        int x0 = Math.Max(0, bx0 - pad), y0 = Math.Max(0, by0 - pad), x1 = Math.Min(n - 1, bx1 + pad), y1 = Math.Min(n - 1, by1 + pad);
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        var inside = new bool[w * h];
        for (var row = 0; row < h; row++)
        {
            for (var col = 0; col < w; col++)
                inside[row * w + col] = source.Mask[(y0 + row) * n + x0 + col] > 0.5f;
        }
        var distance = DistanceTransform.Compute(inside, w, h).Distance;

        var weight = new double[w * h];
        double insideSum = 0;
        var insideCount = 0;
        for (var i = 0; i < weight.Length; i++)
        {
            if (!inside[i])
                continue;
            var d = source.Density is null ? 1f : Math.Clamp(source.Density[(y0 + i / w) * n + x0 + i % w], 0f, 1f);
            weight[i] = Math.Pow(d, options.DensityGamma);
            insideSum += weight[i];
            insideCount++;
        }
        if (insideCount == 0 || insideSum <= 0)
            return roots;
        var ringWeight = options.RootFeatherDensity * insideSum / insideCount;
        double total = 0, eligibleInside = 0;
        var cumulative = new double[w * h];
        for (var i = 0; i < weight.Length; i++)
        {
            if (!inside[i] && featherPx > 0 && distance[i] <= featherPx)
                weight[i] = ringWeight * (1 - distance[i] / (featherPx + 1));
            int tx = x0 + i % w, ty = y0 + i / w, j = ty * n + tx;
            if (weight[i] > 0 && (!(allowed[j] > 0.5f) || clear.At(tx, ty) < clearance || !flow(tx, ty, out _, out _)))
                weight[i] = 0;
            if (inside[i])
                eligibleInside += weight[i];
            total += weight[i];
            cumulative[i] = total;
        }
        if (total <= 0)
            return roots;

        // The count: density × area for the mask, plus the ring's share by weight. Texels the mask
        // can't use (no flow, outside the allowed area) take their share with them.
        var maskRoots = options.Density * source.AreaMm2 * (eligibleInside / insideSum);
        count = (int)Math.Round(maskRoots * total / Math.Max(eligibleInside, 1e-12));
        if (count <= 0)
            return roots;

        // Local density per texel² = count · weight / total; spacing = factor / sqrt(density). The
        // grid cell is the spacing at the mean density over the texels that can take a root.
        var meanSpacing = Math.Sqrt(Math.Max(1, weight.Count(v => v > 0)) / (double)count);
        var cell = (float)Math.Max(0.5, options.PoissonSpacing * meanSpacing);
        int gw = (int)MathF.Ceiling(w / cell) + 1, gh = (int)MathF.Ceiling(h / cell) + 1;
        var grid = new List<int>?[gw * gh];
        var maxSpacing = 4 * options.PoissonSpacing * meanSpacing;
        var attempts = 0;
        var maxAttempts = 30 * count;
        while (roots.Count < count && attempts++ < maxAttempts)
        {
            var target = random.NextDouble() * total;
            var k = Array.BinarySearch(cumulative, target);
            k = k < 0 ? ~k : k;
            while (k < cumulative.Length - 1 && weight[k] <= 0)
                k++;
            var jx = (float)random.NextDouble() - 0.5f;
            var jy = (float)random.NextDouble() - 0.5f;
            if (weight[k] <= 0)
                continue;
            float lx = k % w + jx, ly = k / w + jy;
            var spacing = (float)Math.Min(maxSpacing, options.PoissonSpacing / Math.Sqrt(count * weight[k] / total));
            if (spacing > 0 && TooClose(roots, grid, gw, gh, cell, lx, ly, spacing, x0, y0))
                continue;
            var gx = Math.Clamp((int)((lx + 0.5f) / cell), 0, gw - 1);
            var gy = Math.Clamp((int)((ly + 0.5f) / cell), 0, gh - 1);
            (grid[gy * gw + gx] ??= []).Add(roots.Count);
            roots.Add((x0 + lx, y0 + ly));
        }
        return roots;
    }

    private static bool TooClose(List<(float X, float Y)> roots, List<int>?[] grid, int gw, int gh, float cell, float lx, float ly, float spacing, int x0, int y0)
    {
        var reach = (int)MathF.Ceiling(spacing / cell);
        var gx = (int)((lx + 0.5f) / cell);
        var gy = (int)((ly + 0.5f) / cell);
        var s2 = spacing * spacing;
        for (var y = Math.Max(0, gy - reach); y <= Math.Min(gh - 1, gy + reach); y++)
        {
            for (var x = Math.Max(0, gx - reach); x <= Math.Min(gw - 1, gx + reach); x++)
            {
                if (grid[y * gw + x] is not { } list)
                    continue;
                foreach (var r in list)
                {
                    float dx = roots[r].X - x0 - lx, dy = roots[r].Y - y0 - ly;
                    if (dx * dx + dy * dy < s2)
                        return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// One strand's path: RK2 (midpoint) along the flow from the root, the flow turned by the jitter
    /// plus the bend so far. Stops at the target length, where the flow is undefined, or where the
    /// hair would come within its clearance of the allowed area's edge. Null if it can't take a step.
    /// </summary>
    private static (float[] X, float[] Y, float Length)? Path(float rx, float ry, float length, float jitter, float bend, FlowSampler flow,
        ClearanceField clear, int n, float clearance, float step)
    {
        if (!Clear(rx, ry, clear, n, clearance))
            return null;
        var xs = new List<float> { rx };
        var ys = new List<float> { ry };
        float x = rx, y = ry, s = 0;
        while (s < length - 1e-4f)
        {
            var h = Math.Min(step, length - s);
            if (!flow(x, y, out var d1x, out var d1y))
                break;
            (d1x, d1y) = Turn(d1x, d1y, (jitter + bend * s / length) * (MathF.PI / 180f));
            float mx = x + 0.5f * h * d1x, my = y + 0.5f * h * d1y;
            if (!flow(mx, my, out var d2x, out var d2y))
                break;
            (d2x, d2y) = Turn(d2x, d2y, (jitter + bend * (s + 0.5f * h) / length) * (MathF.PI / 180f));
            float nx = x + h * d2x, ny = y + h * d2y;
            if (!Clear(nx, ny, clear, n, clearance))
                break;
            (x, y) = (nx, ny);
            s += h;
            xs.Add(x);
            ys.Add(y);
        }
        return xs.Count < 2 ? null : (xs.ToArray(), ys.ToArray(), s);
    }

    private static bool Clear(float x, float y, ClearanceField clear, int n, float clearance)
    {
        int ix = (int)MathF.Round(x), iy = (int)MathF.Round(y);
        if (ix < 0 || iy < 0 || ix >= n || iy >= n)
            return false;
        // The distance is to the nearest texel centre outside; the point may sit up to half a texel off its own centre.
        return clear.At(ix, iy) - 0.71f >= clearance;
    }

    /// <summary>
    /// Distance (texels) from each texel to the nearest texel outside the allowed area, over the
    /// allowed area's bounding box grown by 2 (everything outside that box is outside the area), so a
    /// 4096 tile doesn't need whole-tile planes.
    /// </summary>
    internal sealed class ClearanceField
    {
        private readonly int _x0, _y0, _w, _h;
        private readonly float[] _distance;

        private ClearanceField(int x0, int y0, int w, int h, float[] distance)
        {
            (_x0, _y0, _w, _h, _distance) = (x0, y0, w, h, distance);
        }

        public static ClearanceField Compute(float[] allowed, int n)
        {
            if (!Bounds(allowed, n, out var x0, out var y0, out var x1, out var y1))
                return new ClearanceField(0, 0, 0, 0, []);
            x0 = Math.Max(0, x0 - 2);
            y0 = Math.Max(0, y0 - 2);
            x1 = Math.Min(n - 1, x1 + 2);
            y1 = Math.Min(n - 1, y1 + 2);
            int w = x1 - x0 + 1, h = y1 - y0 + 1;
            var outside = new bool[w * h];
            var any = false;
            for (var row = 0; row < h; row++)
            {
                for (var col = 0; col < w; col++)
                {
                    var o = !(allowed[(y0 + row) * n + x0 + col] > 0.5f);
                    outside[row * w + col] = o;
                    any |= o;
                }
            }
            if (!any)
            {
                // The whole tile is allowed: the distance is to the tile's edge (one texel beyond it).
                var d = new float[w * h];
                for (var row = 0; row < h; row++)
                {
                    for (var col = 0; col < w; col++)
                        d[row * w + col] = Math.Min(Math.Min(col, row), Math.Min(w - 1 - col, h - 1 - row)) + 1;
                }
                return new ClearanceField(x0, y0, w, h, d);
            }
            return new ClearanceField(x0, y0, w, h, DistanceTransform.Compute(outside, w, h).Distance);
        }

        /// <summary>The distance at tile texel (x, y); 0 outside the box.</summary>
        public float At(int x, int y)
        {
            x -= _x0;
            y -= _y0;
            return x < 0 || y < 0 || x >= _w || y >= _h ? 0f : _distance[y * _w + x];
        }
    }

    private static (float X, float Y) Turn(float x, float y, float angle)
    {
        var (sin, cos) = MathF.SinCos(angle);
        return (cos * x - sin * y, sin * x + cos * y);
    }

    /// <summary>
    /// Draws every strand into a supersampled height buffer over the strands' bounding box (max blend),
    /// then box-downsamples height and coverage into the tile planes. Returns the box (texels).
    /// </summary>
    private static ((int X, int Y, int Width, int Height) Region, float[] Height, float[] Coverage) Rasterize(List<BrowStrand> strands, int n,
        float r0, BrowStrandOptions options)
    {
        if (strands.Count == 0)
            return ((0, 0, 0, 0), [], []);
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var strand in strands)
        {
            minX = Math.Min(minX, strand.PathX.Min());
            maxX = Math.Max(maxX, strand.PathX.Max());
            minY = Math.Min(minY, strand.PathY.Min());
            maxY = Math.Max(maxY, strand.PathY.Max());
        }
        // Room for the hair's half-width, the filter's reach (1 texel) and the gradient (2 texels).
        var margin = r0 + 4;
        int x0 = Math.Max(0, (int)MathF.Floor(minX - margin)), y0 = Math.Max(0, (int)MathF.Floor(minY - margin));
        int x1 = Math.Min(n - 1, (int)MathF.Ceiling(maxX + margin)), y1 = Math.Min(n - 1, (int)MathF.Ceiling(maxY + margin));
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        var ss = options.Supersample;
        int sw = w * ss, sh = h * ss;
        var buffer = new float[sw * sh];
        var covered = new bool[sw * sh];
        var tip = options.TipTaper;

        // Supersample pixel (X, Y) has its centre at tile coordinates x0 + (X + 0.5)/ss − 0.5.
        float ToTile(int k, int origin) => origin + (k + 0.5f) / ss - 0.5f;
        int ToSuper(float t, int origin) => (int)MathF.Floor((t - origin + 0.5f) * ss - 0.5f);

        foreach (var strand in strands)
        {
            var px = strand.PathX;
            var py = strand.PathY;
            var last = px.Length - 2;
            var total = strand.LengthPx;
            var top = strand.Height * r0;
            // Flat ends: nothing behind the root's cross-section or past the tip's, whichever
            // segment's round cap would reach there.
            float rootX = px[0], rootY = py[0], rootDx = px[1] - px[0], rootDy = py[1] - py[0];
            float tipX = px[^1], tipY = py[^1], tipDx = px[^1] - px[^2], tipDy = py[^1] - py[^2];
            float arc = 0;
            for (var k = 0; k <= last; k++)
            {
                float ax = px[k], ay = py[k], bx = px[k + 1], by = py[k + 1];
                float dx = bx - ax, dy = by - ay;
                var len2 = dx * dx + dy * dy;
                var len = MathF.Sqrt(len2);
                var reach = r0 + 1f / ss;
                int sx0 = Math.Max(0, ToSuper(Math.Min(ax, bx) - reach, x0)), sx1 = Math.Min(sw - 1, ToSuper(Math.Max(ax, bx) + reach, x0) + 1);
                int sy0 = Math.Max(0, ToSuper(Math.Min(ay, by) - reach, y0)), sy1 = Math.Min(sh - 1, ToSuper(Math.Max(ay, by) + reach, y0) + 1);
                for (var sy = sy0; sy <= sy1; sy++)
                {
                    var qy = ToTile(sy, y0);
                    for (var sx = sx0; sx <= sx1; sx++)
                    {
                        var qx = ToTile(sx, x0);
                        if ((qx - rootX) * rootDx + (qy - rootY) * rootDy < 0 || (qx - tipX) * tipDx + (qy - tipY) * tipDy > 0)
                            continue;
                        var t = len2 > 0 ? ((qx - ax) * dx + (qy - ay) * dy) / len2 : 0f;
                        t = Math.Clamp(t, 0f, 1f);
                        float cx = ax + t * dx - qx, cy = ay + t * dy - qy;
                        var d2 = cx * cx + cy * cy;
                        var along = total > 0 ? Math.Clamp((arc + t * len) / total, 0f, 1f) : 0f;
                        var taper = 1 - (1 - tip) * along;
                        var r = r0 * taper;
                        if (r <= 0 || d2 >= r * r)
                            continue;
                        var value = top * taper * MathF.Sqrt(1 - d2 / (r * r));
                        var i = sy * sw + sx;
                        covered[i] = true;
                        if (value > buffer[i])
                            buffer[i] = value;
                    }
                }
                arc += len;
            }
        }

        var weights = FilterWeights(ss, options.Downsample);
        var height = Downsample(buffer, sw, sh, w, h, ss, weights);
        var cover = new float[covered.Length];
        for (var i = 0; i < cover.Length; i++)
            cover[i] = covered[i] ? 1f : 0f;
        var coverage = Downsample(cover, sw, sh, w, h, ss, weights);
        return ((x0, y0, w, h), height, coverage);
    }

    /// <summary>
    /// The 1D downsample weights for supersample offsets −ss .. 2ss − 1 round a texel's first
    /// supersample: the box takes its own ss samples equally; the tent weighs each sample by
    /// max(0, 1 − |d|) with d its distance in texels from the texel centre, normalized.
    /// </summary>
    internal static float[] FilterWeights(int ss, string filter)
    {
        var weights = new float[3 * ss];
        float sum = 0;
        for (var k = 0; k < weights.Length; k++)
        {
            var offset = k - ss; // supersample index relative to the texel's first one
            var d = MathF.Abs((offset + 0.5f) / ss - 0.5f);
            weights[k] = filter == BrowStrandOptions.Box ? (offset >= 0 && offset < ss ? 1f : 0f) : Math.Max(0f, 1f - d);
            sum += weights[k];
        }
        for (var k = 0; k < weights.Length; k++)
            weights[k] /= sum;
        return weights;
    }

    /// <summary>Separable downsample of a supersampled plane (sw × sh) to w × h texels with <see cref="FilterWeights"/>.</summary>
    private static float[] Downsample(float[] source, int sw, int sh, int w, int h, int ss, float[] weights)
    {
        var rows = new float[w * sh];
        Parallel.For(0, sh, y =>
        {
            for (var col = 0; col < w; col++)
            {
                float sum = 0;
                for (var k = 0; k < weights.Length; k++)
                {
                    var x = col * ss + k - ss;
                    if (x >= 0 && x < sw && weights[k] != 0)
                        sum += weights[k] * source[y * sw + x];
                }
                rows[y * w + col] = sum;
            }
        });
        var result = new float[w * h];
        Parallel.For(0, h, row =>
        {
            for (var col = 0; col < w; col++)
            {
                float sum = 0;
                for (var k = 0; k < weights.Length; k++)
                {
                    var y = row * ss + k - ss;
                    if (y >= 0 && y < sh && weights[k] != 0)
                        sum += weights[k] * rows[y * w + col];
                }
                result[row * w + col] = sum;
            }
        });
        return result;
    }

    private static bool Bounds(float[] plane, int n, out int x0, out int y0, out int x1, out int y1)
    {
        x0 = y0 = n;
        x1 = y1 = -1;
        for (var i = 0; i < plane.Length; i++)
        {
            if (!(plane[i] > 0.5f))
                continue;
            int x = i % n, y = i / n;
            x0 = Math.Min(x0, x);
            x1 = Math.Max(x1, x);
            y0 = Math.Min(y0, y);
            y1 = Math.Max(y1, y);
        }
        return x1 >= 0;
    }

    private static float Lerp(float a, float b, float f) => a + (b - a) * f;
}
