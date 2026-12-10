using System.Globalization;
using VarManager.Textures.Fill;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>Settings of the fingernail fix (T11-7, docs/phase2/SPEC.md 15.9).</summary>
public sealed record NailFixOptions
{
    /// <summary>The target's nail surface: VaM's G2F material group (vam-tiles.json names it in the limbs tile).</summary>
    public const string DefaultNailSurface = "Fingernails";

    /// <summary>The target's skin surface around the nails.</summary>
    public const string DefaultSkinSurface = "Hands";

    public const double DefaultRingCm = 0.2;

    public const int DefaultMinRingTexels = 32;

    /// <summary>The default smoothing σ in texels at 4096 (scaled with the resolution).</summary>
    public const float DefaultSmoothingPx = 16f;

    public const float MaxSmoothingPx = 256f;

    /// <summary>The target material group whose islands are filled.</summary>
    public string NailSurface { get; init; } = DefaultNailSurface;

    /// <summary>The target material group of the skin around each nail (its fold).</summary>
    public string SkinSurface { get; init; } = DefaultSkinSurface;

    /// <summary>Skin texels within this many cm of a nail, on the mesh, form the nail's fold ring.</summary>
    public double RingCm { get; init; } = DefaultRingCm;

    /// <summary>A nail with fewer fold texels than this is left as converted (reported).</summary>
    public int MinRingTexels { get; init; } = DefaultMinRingTexels;

    /// <summary>
    /// σ in texels at 4096 (scaled with the resolution) of a masked blur over each filled nail, on
    /// every map: the source's nail area is a few times smaller than the target's nail, and on
    /// skins that don't paint it the area holds the skin's own padding streaks, so the nail keeps
    /// its tone and broad shading but not those streaks. 0 reads the source area as it is.
    /// </summary>
    public float SmoothingPx { get; init; } = DefaultSmoothingPx;

    /// <summary>The smoothing σ for a tile <paramref name="resolution"/> texels wide.</summary>
    public float SmoothingAt(int resolution) => SmoothingPx * resolution / 4096f;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(NailSurface) || string.IsNullOrWhiteSpace(SkinSurface))
            throw new ArgumentException("The nail fix needs a nail surface and a skin surface.");
        if (!double.IsFinite(RingCm) || RingCm is <= 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(RingCm), RingCm, "The nail fold ring is above 0 and at most 2 cm wide.");
        if (MinRingTexels is < 3 or > 1_000_000)
            throw new ArgumentOutOfRangeException(nameof(MinRingTexels), MinRingTexels, "The smallest fold ring is 3 to 1,000,000 texels.");
        if (!float.IsFinite(SmoothingPx) || SmoothingPx is < 0 or > MaxSmoothingPx)
            throw new ArgumentOutOfRangeException(nameof(SmoothingPx), SmoothingPx, $"The nail smoothing is 0 to {MaxSmoothingPx} texels.");
    }
}

/// <summary>What the fix did with one nail island.</summary>
/// <param name="Island">The island id in the tile's UV maps.</param>
/// <param name="Texels">The island's texels.</param>
/// <param name="RingTexels">Skin texels of the fold ring that read the source map the nail now reads.</param>
/// <param name="Map">The source map the nail now reads, or null when it was skipped.</param>
/// <param name="SourceBox">The source UV box the nail reads (u0, v0, u1, v1, UDIM offset included), when filled.</param>
/// <param name="Skipped">Why the nail was left as converted, or null.</param>
public sealed record NailReport(int Island, int Texels, int RingTexels, string? Map, (double U0, double V0, double U1, double V1) SourceBox, string? Skipped)
{
    public override string ToString() => Skipped is not null
        ? string.Create(CultureInfo.InvariantCulture, $"nail island {Island}: {Texels} texels, left as converted ({Skipped})")
        : string.Create(CultureInfo.InvariantCulture,
            $"nail island {Island}: {Texels} texels read from the {Map} map's fingertip nail area, u {SourceBox.U0:0.0000}..{SourceBox.U1:0.0000}, v {SourceBox.V0:0.0000}..{SourceBox.V1:0.0000} ({RingTexels} fold texels)");
}

/// <summary>
/// The fix for one tile: a correspondence that maps only the nail texels, each to its point in the
/// source's fingertip nail area, and the texels it writes.
/// </summary>
public sealed class NailPlan
{
    internal NailPlan(TileCorrespondence correspondence, int[] islands, IReadOnlyList<NailReport> reports)
    {
        Correspondence = correspondence;
        Islands = islands;
        Nails = islands.Select(i => i >= 0).ToArray();
        Reports = reports;
    }

    /// <summary>Per texel: the nail island the fix fills there, or −1.</summary>
    public int[] Islands { get; }

    /// <summary>Maps the nail texels the fix fills (Map −1 everywhere else). No derivative: frames come from neighbouring texels.</summary>
    public TileCorrespondence Correspondence { get; }

    /// <summary>Per texel: true where the fix writes (the filled nail islands).</summary>
    public bool[] Nails { get; }

    public IReadOnlyList<NailReport> Reports { get; }

    public int FilledTexels => Reports.Where(r => r.Skipped is null).Sum(r => r.Texels);
}

/// <summary>
/// The fingernail fix of the G9 route (T11-7, docs/phase2/SPEC.md 15.9). Genesis 9 paints its nails
/// onto the fingertip skin, while G8 and G2F have nail polygons of their own; the G9 kit puts those
/// in an empty area of the arms map, so the converted nails read padding and come out soft and
/// smeared. The fix reads each target nail from the source's fingertip nail area instead.
/// </summary>
/// <remarks>
/// Everything is found from the UV data at run time, never from image content (texture rule 10)
/// and never from values in the code (texture rule 7):
/// <list type="number">
/// <item>The nail islands are the target tile's islands of the nail surface (VaM's Fingernails).</item>
/// <item>Each nail's fold ring is the skin (Hands) texels within <see cref="NailFixOptions.RingCm"/>
/// of the nail's triangles on the target mesh. Through the route's correspondence, the ring traces
/// the edge of the source's fingertip nail area: the part of the source fingertip the target's
/// nail polygons cover, where a G9 skin paints its nails.</item>
/// <item>Each rim texel of the nail island (next to the island's outside) takes the source UV of
/// the fold texels nearest to it on the mesh (inverse-distance mean), and the fill engine's
/// membrane (<see cref="HarmonicFill"/>) fills the source UVs inside the rim. The island maps onto
/// the area its rim encloses in the source, without folds.</item>
/// <item>The converter samples every map of the tile there (texture rule 6), from the source as it
/// was before padding (the nail area lies outside the route's source islands), smooths each nail
/// (<see cref="Smooth"/>) and pads the gutter round it again (<see cref="RepadAround"/>), so the
/// nail takes the source nail area's tone and every other texel stays as converted.</item>
/// </list>
/// The plan is a pure function of the correspondence and the UV maps: same inputs, same bytes.
/// </remarks>
public static class NailFix
{
    /// <summary>Plans the fix for one tile. A tile without the nail surface gets an empty plan.</summary>
    public static NailPlan Plan(TileCorrespondence c, UvTileMaps target, NailFixOptions options, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (target.Resolution != c.Resolution)
            throw new ArgumentException($"The UV maps are {target.Resolution} px; the correspondence is {c.Resolution} px.", nameof(target));
        var n = c.Resolution;
        var count = c.TexelCount;
        var map = new sbyte[count];
        Array.Fill(map, (sbyte)-1);
        var u = new float[count];
        var v = new float[count];
        Array.Fill(u, float.NaN);
        Array.Fill(v, float.NaN);
        var nails = new int[count];
        Array.Fill(nails, -1);
        var reports = new List<NailReport>();
        NailPlan Result()
        {
            var graft = new sbyte[count];
            Array.Fill(graft, (sbyte)-1);
            var corr = new TileCorrespondence(c.RouteId, c.Tile, n, c.Maps, map, u, v, c.Grafts, graft, 0, GraftProjectionStats.None);
            return new NailPlan(corr, nails, reports);
        }

        var nailSurface = Array.FindIndex(target.SurfaceNames, s => string.Equals(s, options.NailSurface, StringComparison.OrdinalIgnoreCase));
        var skinSurface = Array.FindIndex(target.SurfaceNames, s => string.Equals(s, options.SkinSurface, StringComparison.OrdinalIgnoreCase));
        if (nailSurface < 0)
            return Result();

        // The nail islands: their texels in row order, and their triangles.
        var islandTexels = new SortedDictionary<int, List<int>>();
        for (var i = 0; i < count; i++)
        {
            if (target.Surface[i] != nailSurface)
                continue;
            var island = target.Island[i];
            if (!islandTexels.TryGetValue(island, out var list))
                islandTexels[island] = list = [];
            list.Add(i);
        }
        if (islandTexels.Count == 0)
            return Result();
        var islandIds = islandTexels.Keys.ToArray();
        var slot = islandIds.Select((id, k) => (id, k)).ToDictionary(p => p.id, p => p.k);
        var triangles = new List<int>[islandIds.Length];
        for (var k = 0; k < triangles.Length; k++)
            triangles[k] = [];
        for (var t = 0; t < target.TriangleCount; t++)
        {
            if (target.TriangleSurface[t] == nailSurface && slot.TryGetValue(target.TriangleIsland[t], out var k))
                triangles[k].Add(t);
        }
        var boxes = triangles.Select(list => Bounds(target.TrianglePositions, list, options.RingCm)).ToArray();

        // The fold rings: skin texels (with a source) within RingCm of a nail, in row order.
        var ringRows = new List<(int Slot, int Texel)>[n];
        if (skinSurface >= 0)
        {
            var ring2 = options.RingCm * options.RingCm;
            Parallel.For(0, n, new ParallelOptions { CancellationToken = cancellation }, y =>
            {
                List<(int, int)>? row = null;
                for (int x = 0, i = y * n; x < n; x++, i++)
                {
                    if (target.Surface[i] != skinSurface || c.Map[i] < 0 || !float.IsFinite(c.U[i]) || !float.IsFinite(c.V[i]))
                        continue;
                    var (px, py, pz) = Position(target, i);
                    var best = ring2;
                    var bestSlot = -1;
                    for (var k = 0; k < boxes.Length; k++)
                    {
                        var b = boxes[k];
                        if (px < b.X0 || px > b.X1 || py < b.Y0 || py > b.Y1 || pz < b.Z0 || pz > b.Z1)
                            continue;
                        foreach (var t in triangles[k])
                        {
                            var d = DistanceSquared(target.TrianglePositions, t, px, py, pz);
                            if (d < best)
                            {
                                best = d;
                                bestSlot = k;
                            }
                        }
                    }
                    if (bestSlot >= 0)
                        (row ??= []).Add((bestSlot, i));
                }
                ringRows[y] = row!;
            });
        }
        var rings = new List<int>[islandIds.Length];
        for (var k = 0; k < rings.Length; k++)
            rings[k] = [];
        foreach (var row in ringRows)
        {
            if (row is null)
                continue;
            foreach (var (k, i) in row)
                rings[k].Add(i);
        }

        for (var k = 0; k < islandIds.Length; k++)
        {
            cancellation.ThrowIfCancellationRequested();
            var texels = islandTexels[islandIds[k]];
            var report = FillNail(c, target, islandIds[k], texels, rings[k], options, cancellation, map, u, v, nails);
            reports.Add(report with { Island = islandIds[k] });
        }
        return Result();
    }

    private static NailReport FillNail(TileCorrespondence c, UvTileMaps target, int island, List<int> texels, List<int> ring, NailFixOptions options,
        CancellationToken cancellation, sbyte[] map, float[] u, float[] v, int[] nails)
    {
        NailReport Skip(string why, int ringCount = 0) => new(0, texels.Count, ringCount, null, default, why);
        if (ring.Count < options.MinRingTexels)
            return Skip(ring.Count == 0 ? $"no {options.SkinSurface} texels within {options.RingCm} cm" : $"only {ring.Count} fold texels", ring.Count);

        // The source map most of the ring reads (ties: the lower index); the ring keeps those texels.
        var votes = new int[c.Maps.Count];
        foreach (var i in ring)
            votes[c.Map[i]]++;
        var source = 0;
        for (var m = 1; m < votes.Length; m++)
        {
            if (votes[m] > votes[source])
                source = m;
        }
        ring = ring.Where(i => c.Map[i] == source).ToList();
        if (ring.Count < options.MinRingTexels)
            return Skip($"only {ring.Count} fold texels read one source map", ring.Count);
        var ringPoints = ring.Select(i => Position(target, i)).ToArray();

        // The nail island on a grid of its own bounding box in the target layout.
        var n = target.Resolution;
        int x0 = n, y0 = n, x1 = -1, y1 = -1;
        foreach (var i in texels)
        {
            x0 = Math.Min(x0, i % n);
            x1 = Math.Max(x1, i % n);
            y0 = Math.Min(y0, i / n);
            y1 = Math.Max(y1, i / n);
        }
        // One gutter texel round the box, so every rim texel has an outside neighbour on the grid.
        x0--;
        y0--;
        int w = x1 - x0 + 2, h = y1 - y0 + 2;
        var valid = new float[w * h];
        foreach (var i in texels)
            valid[(i / n - y0) * w + i % n - x0] = 1f;
        // Hairline cracks between the island's triangles (texel centres no triangle covers) are
        // inside the nail, not its rim: the gutter is only what the outside of the box reaches.
        var outside = new bool[w * h];
        var stack = new Stack<int>();
        for (var g = 0; g < w * h; g++)
        {
            int gx = g % w, gy = g / w;
            if ((gx == 0 || gy == 0 || gx == w - 1 || gy == h - 1) && valid[g] < 0.5f)
            {
                outside[g] = true;
                stack.Push(g);
            }
        }
        while (stack.Count > 0)
        {
            var g = stack.Pop();
            int gx = g % w, gy = g / w;
            foreach (var (nx, ny) in new[] { (gx - 1, gy), (gx + 1, gy), (gx, gy - 1), (gx, gy + 1) })
            {
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                    continue;
                var j = ny * w + nx;
                if (outside[j] || valid[j] > 0.5f)
                    continue;
                outside[j] = true;
                stack.Push(j);
            }
        }

        // The rim (an island texel next to the outside) takes the source UV of the fold texels
        // nearest to it on the mesh: the edge of the source's nail area. The membrane fills the
        // inside, cracks included, so the nail maps onto the area its rim encloses without folds.
        var gridU = new float[w * h];
        var gridV = new float[w * h];
        var unknown = new float[w * h];
        for (var g = 0; g < w * h; g++)
        {
            if (!outside[g])
            {
                valid[g] = 1f;
                unknown[g] = 1f;
            }
        }
        var rim = new List<(int G, int X, int Y, float U, float V)>();
        foreach (var i in texels)
        {
            int gx = i % n - x0, gy = i / n - y0, g = gy * w + gx;
            if (!outside[g - 1] && !outside[g + 1] && !outside[g - w] && !outside[g + w])
                continue;
            var (fu, fv) = NearestSourceUv(c, ring, ringPoints, Position(target, i));
            rim.Add((g, gx, gy, fu, fv));
            unknown[g] = 0f;
        }
        // The rim's UVs smoothed along the rim (a Gaussian over the rim texels near each one), so
        // the tone doesn't kink where the rim turns a corner of the island.
        var rimSigma = RimSmoothingPx * n / 4096.0;
        var reach2 = 9 * rimSigma * rimSigma;
        foreach (var r in rim)
        {
            double su = 0, sv = 0, sw = 0;
            foreach (var q in rim)
            {
                double dx = q.X - r.X, dy = q.Y - r.Y, d2 = dx * dx + dy * dy;
                if (d2 > reach2)
                    continue;
                var weight = Math.Exp(-d2 / (2 * rimSigma * rimSigma));
                su += weight * q.U;
                sv += weight * q.V;
                sw += weight;
            }
            gridU[r.G] = (float)(su / sw);
            gridV[r.G] = (float)(sv / sw);
        }
        cancellation.ThrowIfCancellationRequested();
        var fill = HarmonicFill.Create(unknown, w, h, valid, new HarmonicFillOptions { Cancellation = cancellation });
        if (fill.StrandedCount > 0)
            return Skip($"{fill.StrandedCount} texels of the island don't reach its rim", ring.Count);
        var statsU = fill.FillPlane(gridU, gridU);
        var statsV = fill.FillPlane(gridV, gridV);
        if (!fill.Converged(statsU) || !fill.Converged(statsV))
            return Skip("the membrane fill of the nail didn't converge", ring.Count);

        double su0 = double.MaxValue, sv0 = double.MaxValue, su1 = double.MinValue, sv1 = double.MinValue;
        foreach (var i in texels)
        {
            var g = (i / n - y0) * w + i % n - x0;
            map[i] = (sbyte)source;
            u[i] = gridU[g];
            v[i] = gridV[g];
            nails[i] = island;
            su0 = Math.Min(su0, u[i]);
            su1 = Math.Max(su1, u[i]);
            sv0 = Math.Min(sv0, v[i]);
            sv1 = Math.Max(sv1, v[i]);
        }
        return new NailReport(0, texels.Count, ring.Count, c.Maps[source], (su0, sv0, su1, sv1), null);
    }

    /// <summary>σ in texels at 4096 of the smoothing of the rim's source UVs along the rim.</summary>
    public const double RimSmoothingPx = 12;

    /// <summary>Fold texels whose source UVs a rim texel takes: the nearest few, weighted by inverse distance.</summary>
    public const int RimNeighbours = 8;

    /// <summary>
    /// The source UV at a rim point: the inverse-distance mean of the <see cref="RimNeighbours"/>
    /// nearest fold texels on the mesh (ties by texel order), so the rim's UVs run smoothly.
    /// </summary>
    private static (float U, float V) NearestSourceUv(TileCorrespondence c, List<int> ring, (float X, float Y, float Z)[] points, (float X, float Y, float Z) p)
    {
        Span<double> bestD = stackalloc double[RimNeighbours];
        Span<int> bestR = stackalloc int[RimNeighbours];
        bestD.Fill(double.MaxValue);
        bestR.Fill(-1);
        for (var r = 0; r < points.Length; r++)
        {
            double dx = points[r].X - p.X, dy = points[r].Y - p.Y, dz = points[r].Z - p.Z;
            var d = dx * dx + dy * dy + dz * dz;
            if (d >= bestD[^1])
                continue;
            var k = RimNeighbours - 1;
            while (k > 0 && bestD[k - 1] > d)
            {
                bestD[k] = bestD[k - 1];
                bestR[k] = bestR[k - 1];
                k--;
            }
            bestD[k] = d;
            bestR[k] = r;
        }
        double su = 0, sv = 0, sw = 0;
        for (var k = 0; k < RimNeighbours && bestR[k] >= 0; k++)
        {
            var weight = 1.0 / (Math.Sqrt(bestD[k]) + 1e-4);
            su += weight * c.U[ring[bestR[k]]];
            sv += weight * c.V[ring[bestR[k]]];
            sw += weight;
        }
        return ((float)(su / sw), (float)(sv / sw));
    }

    /// <summary>The 3D point (cm) of texel <paramref name="i"/>'s centre on its triangle.</summary>
    internal static (float X, float Y, float Z) Position(UvTileMaps target, int i)
    {
        var n = target.Resolution;
        var t = target.Triangle[i];
        target.Barycentric(t, (i % n + 0.5f) / n, 1f - (i / n + 0.5f) / n, out var w0, out var w1, out var w2);
        var o = 9 * t;
        var p = target.TrianglePositions;
        return (w0 * p[o] + w1 * p[o + 3] + w2 * p[o + 6], w0 * p[o + 1] + w1 * p[o + 4] + w2 * p[o + 7], w0 * p[o + 2] + w1 * p[o + 5] + w2 * p[o + 8]);
    }

    private static (float X0, float Y0, float Z0, float X1, float Y1, float Z1) Bounds(float[] positions, List<int> triangles, double grow)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
        foreach (var t in triangles)
        {
            for (var k = 0; k < 3; k++)
            {
                var o = 9 * t + 3 * k;
                x0 = Math.Min(x0, positions[o]);
                x1 = Math.Max(x1, positions[o]);
                y0 = Math.Min(y0, positions[o + 1]);
                y1 = Math.Max(y1, positions[o + 1]);
                z0 = Math.Min(z0, positions[o + 2]);
                z1 = Math.Max(z1, positions[o + 2]);
            }
        }
        var g = (float)grow;
        return (x0 - g, y0 - g, z0 - g, x1 + g, y1 + g, z1 + g);
    }

    /// <summary>Squared distance from a point to triangle <paramref name="t"/> (Ericson, Real-Time Collision Detection 5.1.5).</summary>
    internal static double DistanceSquared(float[] positions, int t, double px, double py, double pz)
    {
        var o = 9 * t;
        double ax = positions[o], ay = positions[o + 1], az = positions[o + 2];
        double bx = positions[o + 3], by = positions[o + 4], bz = positions[o + 5];
        double cx = positions[o + 6], cy = positions[o + 7], cz = positions[o + 8];
        double abx = bx - ax, aby = by - ay, abz = bz - az;
        double acx = cx - ax, acy = cy - ay, acz = cz - az;
        double apx = px - ax, apy = py - ay, apz = pz - az;
        double d1 = abx * apx + aby * apy + abz * apz, d2 = acx * apx + acy * apy + acz * apz;
        (double X, double Y, double Z) q;
        if (d1 <= 0 && d2 <= 0)
            q = (ax, ay, az);
        else
        {
            double bpx = px - bx, bpy = py - by, bpz = pz - bz;
            double d3 = abx * bpx + aby * bpy + abz * bpz, d4 = acx * bpx + acy * bpy + acz * bpz;
            double cpx = px - cx, cpy = py - cy, cpz = pz - cz;
            double d5 = abx * cpx + aby * cpy + abz * cpz, d6 = acx * cpx + acy * cpy + acz * cpz;
            double vc = d1 * d4 - d3 * d2, vb = d5 * d2 - d1 * d6, va = d3 * d6 - d5 * d4;
            if (d3 >= 0 && d4 <= d3)
                q = (bx, by, bz);
            else if (vc <= 0 && d1 >= 0 && d3 <= 0)
            {
                var s = d1 / (d1 - d3);
                q = (ax + s * abx, ay + s * aby, az + s * abz);
            }
            else if (d6 >= 0 && d5 <= d6)
                q = (cx, cy, cz);
            else if (vb <= 0 && d2 >= 0 && d6 <= 0)
            {
                var s = d2 / (d2 - d6);
                q = (ax + s * acx, ay + s * acy, az + s * acz);
            }
            else if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
            {
                var s = (d4 - d3) / (d4 - d3 + (d5 - d6));
                q = (bx + s * (cx - bx), by + s * (cy - by), bz + s * (cz - bz));
            }
            else
            {
                var sum = va + vb + vc;
                if (!(Math.Abs(sum) > 0))
                    q = (ax, ay, az);
                else
                {
                    double sv = vb / sum, sw = vc / sum;
                    q = (ax + abx * sv + acx * sw, ay + aby * sv + acy * sw, az + abz * sv + acz * sw);
                }
            }
        }
        double ex = px - q.X, ey = py - q.Y, ez = pz - q.Z;
        return ex * ex + ey * ey + ez * ez;
    }

    /// <summary>
    /// The masked blur of each filled nail (<see cref="NailFixOptions.SmoothingPx"/>), in place, on
    /// the nail texels only: each island is blurred on its own, so nails never mix with each other
    /// or with the gutter.
    /// </summary>
    public static void Smooth(PlanarImage image, NailPlan plan, float sigma)
    {
        if (sigma <= 0)
            return;
        var n = image.Width;
        var margin = Filters.Gaussian.Radius(sigma) + 1;
        foreach (var report in plan.Reports.Where(r => r.Skipped is null))
        {
            int x0 = n, y0 = image.Height, x1 = -1, y1 = -1;
            for (var i = 0; i < plan.Islands.Length; i++)
            {
                if (plan.Islands[i] != report.Island)
                    continue;
                x0 = Math.Min(x0, i % n);
                x1 = Math.Max(x1, i % n);
                y0 = Math.Min(y0, i / n);
                y1 = Math.Max(y1, i / n);
            }
            if (x1 < 0)
                continue;
            x0 = Math.Max(0, x0 - margin);
            y0 = Math.Max(0, y0 - margin);
            x1 = Math.Min(n - 1, x1 + margin);
            y1 = Math.Min(image.Height - 1, y1 + margin);
            int w = x1 - x0 + 1, h = y1 - y0 + 1;
            var crop = SheetImages.Crop(image, x0, y0, w, h);
            var weight = new float[w * h];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                    weight[y * w + x] = plan.Islands[(y0 + y) * n + x0 + x] == report.Island ? 1f : 0f;
            }
            var blurred = Filters.MaskedGaussian.Blur(crop, weight, sigma);
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    if (weight[y * w + x] == 0)
                        continue;
                    for (var ch = 0; ch < image.Channels; ch++)
                        image[ch][(y0 + y) * n + x0 + x] = blurred[ch][y * w + x];
                }
            }
        }
    }

    /// <summary>
    /// Re-pads the gutter round <paramref name="changed"/> texels (texture rule 4) the way
    /// <see cref="SkinConverter.PadOutput"/> does, in a crop round them: gutter texels the edge
    /// padding reaches within twice the pad radius of a changed texel are padded again from every
    /// known texel, and the gutter beyond the pad, out to twice the pad radius, is blended from the
    /// crop's push-pull fill into its old values, so there's no step where the new padding ends.
    /// No texel further away is touched. Returns the texels it wrote.
    /// </summary>
    public static bool[] RepadAround(PlanarImage image, bool[] known, bool[] changed)
    {
        var n = image.Width;
        var height = image.Height;
        var written = new bool[known.Length];
        var radius = EdgePadding.RadiusFor(n);
        var reach = 2 * radius;
        int x0 = n, y0 = height, x1 = -1, y1 = -1;
        for (var i = 0; i < changed.Length; i++)
        {
            if (!changed[i])
                continue;
            x0 = Math.Min(x0, i % n);
            x1 = Math.Max(x1, i % n);
            y0 = Math.Min(y0, i / n);
            y1 = Math.Max(y1, i / n);
        }
        if (x1 < 0)
            return written;
        // Every value written depends only on texels within the pad radius of it.
        var margin = reach + radius + 2;
        x0 = Math.Max(0, x0 - margin);
        y0 = Math.Max(0, y0 - margin);
        x1 = Math.Min(n - 1, x1 + margin);
        y1 = Math.Min(height - 1, y1 + margin);
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        var labels = new int[w * h];
        var cropKnown = new bool[w * h];
        var cropChanged = new bool[w * h];
        var crop = new PlanarImage(w, h, image.Channels);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y0 + y) * n + x0 + x;
                var g = y * w + x;
                cropKnown[g] = known[i];
                cropChanged[g] = changed[i];
                labels[g] = known[i] ? 0 : -1;
                for (var ch = 0; ch < image.Channels; ch++)
                    crop[ch][g] = image[ch][i];
            }
        }
        // Chebyshev distance to the changed texels, up to the reach.
        var distance = new int[w * h];
        Array.Fill(distance, int.MaxValue);
        var current = cropChanged;
        for (var g = 0; g < distance.Length; g++)
        {
            if (current[g])
                distance[g] = 0;
        }
        for (var k = 1; k <= reach; k++)
        {
            var next = TriangleRaster.Dilate(current, w, h, 1);
            for (var g = 0; g < distance.Length; g++)
            {
                if (next[g] && !current[g])
                    distance[g] = k;
            }
            current = next;
        }

        var padded = crop.Clone();
        EdgePadding.Apply(padded, labels, radius);
        var padReach = TriangleRaster.Dilate(cropKnown, w, h, radius);
        var continued = padded.Clone();
        PushPull.Fill(continued, padReach);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var g = y * w + x;
                if (cropKnown[g] || distance[g] > reach)
                    continue;
                var i = (y0 + y) * n + x0 + x;
                written[i] = true;
                if (padReach[g])
                {
                    for (var ch = 0; ch < image.Channels; ch++)
                        image[ch][i] = padded[ch][g];
                    continue;
                }
                var weight = (float)(reach + 1 - distance[g]) / (radius + 1);
                for (var ch = 0; ch < image.Channels; ch++)
                    image[ch][i] = weight * continued[ch][g] + (1 - weight) * crop[ch][g];
            }
        }
        return written;
    }
}
