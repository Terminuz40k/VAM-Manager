using VarManager.Textures.Filters;
using VarManager.Textures.Uv;

namespace VarManager.Textures.NeckSeam;

/// <summary>A rectangle of texels: columns X .. X + Width − 1, rows Y .. Y + Height − 1.</summary>
public readonly record struct TexelRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>
/// Where a list of seam samples sits on one side's tile: position, island and inward direction per
/// sample. Cheap to build; the seam strip (SPEC 7.4) and the seam check (<see cref="SeamCheck"/>)
/// read it.
/// </summary>
/// <remarks>
/// Coordinates: a sample at (u, v) sits at X = u · width, Y = (1 − v) · height, so texel (x, y)
/// covers [x, x + 1) × [y, y + 1) (SPEC: row 0 is v = 1).
/// </remarks>
public sealed class SeamPlacement
{
    private SeamPlacement(UvTileMaps maps, int[] samples, float[] x, float[] y, int[] island, float[] inwardX, float[] inwardY, float texelSizeMm)
    {
        Maps = maps;
        Samples = samples;
        X = x;
        Y = y;
        Island = island;
        InwardX = inwardX;
        InwardY = inwardY;
        TexelSizeMm = texelSizeMm;
    }

    public UvTileMaps Maps { get; }

    public string Tile => Maps.Tile;

    public int Width => Maps.Resolution;

    public int Height => Maps.Resolution;

    /// <summary>The seam table samples, in list order; per-sample arrays follow it.</summary>
    public int[] Samples { get; }

    public int SampleCount => X.Length;

    /// <summary>Per sample: position on this tile in texels (continuous, see remarks).</summary>
    public float[] X { get; }

    public float[] Y { get; }

    /// <summary>Per sample: the island the sample's polygon on this side belongs to.</summary>
    public int[] Island { get; }

    /// <summary>Per sample: unit direction (texels) from the seam into its island.</summary>
    public float[] InwardX { get; }

    public float[] InwardY { get; }

    /// <summary>Mean edge length of one texel on the mesh along the seam, in mm (NaN when no sample lies on a triangle).</summary>
    public float TexelSizeMm { get; }

    /// <summary>
    /// Places <paramref name="samples"/> (indices into <paramref name="table"/>) on the tile of
    /// <paramref name="maps"/>. <paramref name="sideA"/> picks side A or B of each sample; null takes
    /// whichever side is on the tile (A when both are, as on a seam inside one tile).
    /// </summary>
    public static SeamPlacement Build(UvTileMaps maps, SeamTable table, IReadOnlyList<int> samples, bool? sideA = null)
    {
        var tile = table.TileIndex(maps.Tile);
        if (tile < 0)
            throw new ArgumentException($"The seam table has no tile \"{maps.Tile}\".", nameof(maps));
        int w = maps.Resolution, n = samples.Count;
        var x = new float[n];
        var y = new float[n];
        var island = new int[n];
        double sizeSum = 0;
        var sizeCount = 0;
        for (var k = 0; k < n; k++)
        {
            var s = samples[k];
            var useA = sideA ?? table.TileA[s] == tile;
            if ((useA ? table.TileA[s] : table.TileB[s]) != tile)
                throw new ArgumentException($"Seam sample {s} has no side {(useA ? "A" : "B")} on the {maps.Tile} tile.", nameof(samples));
            var uv = useA ? table.UvA : table.UvB;
            float u = uv[2 * s], v = uv[2 * s + 1];
            island[k] = useA ? table.IslandA[s] : table.IslandB[s];
            x[k] = u * w;
            y[k] = (1f - v) * w;
            if (maps.TryLocate(u, v, out var t, out _, out _, out _, 1e-4f))
            {
                sizeSum += maps.TexelSizeMm[t];
                sizeCount++;
            }
        }
        var (inwardX, inwardY) = Inward(table, samples, x, y, island, maps);
        return new SeamPlacement(maps, samples.ToArray(), x, y, island, inwardX, inwardY,
            sizeCount == 0 ? float.NaN : (float)(sizeSum / sizeCount));
    }

    /// <summary>
    /// The seam's tangent from the neighbouring samples of the same seam (up to 3 on each side, as
    /// long as they follow on within 4 texels), turned 90°, pointing to the side with more of the
    /// sample's own island.
    /// </summary>
    private static (float[] X, float[] Y) Inward(SeamTable table, IReadOnlyList<int> samples, float[] x, float[] y, int[] island, UvTileMaps maps)
    {
        var n = samples.Count;
        var ix = new float[n];
        var iy = new float[n];
        for (var k = 0; k < n; k++)
        {
            var seam = table.SampleSeam[samples[k]];
            int first = k, last = k;
            for (var j = 1; j <= 3; j++)
            {
                var c = k - j;
                if (c < 0 || table.SampleSeam[samples[c]] != seam || Dist(x, y, c, c + 1) > 4f)
                    break;
                first = c;
            }
            for (var j = 1; j <= 3; j++)
            {
                var c = k + j;
                if (c >= n || table.SampleSeam[samples[c]] != seam || Dist(x, y, c, c - 1) > 4f)
                    break;
                last = c;
            }
            float tx = x[last] - x[first], ty = y[last] - y[first];
            var length = MathF.Sqrt(tx * tx + ty * ty);
            float nx, ny;
            if (length < 1e-6f)
                (nx, ny) = (0f, 1f);
            else
                (nx, ny) = (-ty / length, tx / length);
            if (Score(maps, x[k], y[k], -nx, -ny, island[k]) > Score(maps, x[k], y[k], nx, ny, island[k]))
                (nx, ny) = (-nx, -ny);
            ix[k] = nx;
            iy[k] = ny;
        }
        return (ix, iy);
    }

    private static float Dist(float[] x, float[] y, int a, int b)
    {
        float dx = x[a] - x[b], dy = y[a] - y[b];
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static int Score(UvTileMaps maps, float x, float y, float dx, float dy, int island)
    {
        var score = 0;
        var w = maps.Resolution;
        foreach (var d in (ReadOnlySpan<float>)[1f, 2f, 3f, 5f, 8f])
        {
            int px = (int)MathF.Floor(x + dx * d), py = (int)MathF.Floor(y + dy * d);
            if ((uint)px < (uint)w && (uint)py < (uint)w && maps.Island[py * w + px] == island)
                score++;
        }
        return score;
    }
}

/// <summary>
/// One tile's side of the leveled seam samples (docs/phase2/SPEC.md 7.1 steps 1 and 4): per texel,
/// the nearest seam sample and its distance, both measured in 3D on the mesh.
/// </summary>
/// <remarks>
/// Distances are 3D, not in UV: a UV cut inside the tile (ear and scalp, scalp and neck) puts the
/// two sides of one surface line far apart in UV, but on the mesh they are the same points, so in
/// 3D both sides get the same weight and the same Δ and the cut stays seamless. A gutter texel
/// takes the nearest sample and distance of its nearest island texel, so painted-in gutter moves
/// with its island, fading out over the gutter reach. The nearest-sample search is a k-d tree; ties go to the lower sample index.
/// </remarks>
public sealed class SeamSide
{
    private SeamSide(SeamPlacement placement, bool[] inSeamIsland, float[] distanceMm, int[] nearest, float[] fade, TexelRect region, int[] nearestIslandTexel, float[] edgeDistance)
    {
        EdgeDistance = edgeDistance;
        NearestIslandTexel = nearestIslandTexel;
        Fade = fade;
        Placement = placement;
        InSeamIsland = inSeamIsland;
        DistanceMm = distanceMm;
        NearestSample = nearest;
        Region = region;
    }

    public SeamPlacement Placement { get; }

    public UvTileMaps Maps => Placement.Maps;

    public string Tile => Placement.Tile;

    public int Width => Placement.Width;

    public int Height => Placement.Height;

    public int SampleCount => Placement.SampleCount;

    /// <summary>Per texel: inside one of the islands the samples touch on this side (the base layer's weight).</summary>
    public bool[] InSeamIsland { get; }

    /// <summary>
    /// Per texel: 3D distance in mm to the nearest seam sample, for texels within the reach given at
    /// build time; +∞ elsewhere. Gutter texels take their nearest island texel's value.
    /// </summary>
    public float[] DistanceMm { get; }

    /// <summary>
    /// Per texel: how much of the correction it takes besides the falloff. 1 on islands; in the gutter
    /// 1 − smoothstep(distance to the nearest island texel / gutter reach), so painted-in gutter next to
    /// an island follows it and fades out, and gutter farther than the reach is left alone.
    /// </summary>
    public float[] Fade { get; }

    /// <summary>Per texel: the nearest sample (index into the sample list) within reach, or −1.</summary>
    public int[] NearestSample { get; }

    /// <summary>Per island texel: the distance in texels (centre to centre) to the nearest gutter texel; 0 in the gutter.</summary>
    public float[] EdgeDistance { get; }

    /// <summary>Per texel: the nearest island texel (itself on an island; −1 when the tile has none).</summary>
    public int[] NearestIslandTexel { get; }

    /// <summary>The island texels within reach, grown by the margin given at build time.</summary>
    public TexelRect Region { get; }

    /// <summary>
    /// Finds, for every texel of the placement's tile within <paramref name="reachMm"/> (3D) of a
    /// sample, the nearest one.
    /// </summary>
    /// <param name="positionsCm">x, y, z in cm per sample (3 values each), in list order.</param>
    /// <param name="margin">Texels added around the region on each side (for blurs and padding).</param>
    /// <param name="gutterReach">Texels: how far into the gutter the correction follows its island (see <see cref="Fade"/>).</param>
    public static SeamSide Build(SeamPlacement placement, float[] positionsCm, float reachMm, int margin, float gutterReach)
    {
        if (positionsCm.Length != 3 * placement.SampleCount)
            throw new ArgumentException("One position per sample is needed.", nameof(positionsCm));
        var maps = placement.Maps;
        int w = maps.Resolution, h = maps.Resolution;
        var islandUsed = new bool[maps.IslandCount];
        foreach (var id in placement.Island)
        {
            if ((uint)id < (uint)islandUsed.Length)
                islandUsed[id] = true;
        }
        var inSeamIsland = new bool[w * h];
        Parallel.For(0, h, row =>
        {
            for (int i = row * w, end = i + w; i < end; i++)
                inSeamIsland[i] = maps.Island[i] >= 0 && islandUsed[maps.Island[i]];
        });

        var mm = new float[positionsCm.Length];
        for (var i = 0; i < mm.Length; i++)
            mm[i] = positionsCm[i] * 10f;
        var tree = new PointTree(mm);

        // Triangles that come within reach: the centroid within reach + the triangle's radius.
        var p = maps.TrianglePositions;
        var near = new bool[maps.TriangleCount];
        Parallel.For(0, maps.TriangleCount, t =>
        {
            var o = 9 * t;
            float cx = (p[o] + p[o + 3] + p[o + 6]) / 3f, cy = (p[o + 1] + p[o + 4] + p[o + 7]) / 3f, cz = (p[o + 2] + p[o + 5] + p[o + 8]) / 3f;
            float radius = 0;
            for (var c = 0; c < 3; c++)
            {
                float dx = p[o + 3 * c] - cx, dy = p[o + 3 * c + 1] - cy, dz = p[o + 3 * c + 2] - cz;
                radius = MathF.Max(radius, MathF.Sqrt(dx * dx + dy * dy + dz * dz));
            }
            near[t] = tree.Nearest(cx * 10f, cy * 10f, cz * 10f, reachMm + radius * 10f + 1f, out _) >= 0;
        });

        var distance = new float[w * h];
        var nearest = new int[w * h];
        Array.Fill(distance, float.PositiveInfinity);
        Array.Fill(nearest, -1);
        Parallel.For(0, h, row =>
        {
            for (var col = 0; col < w; col++)
            {
                var i = row * w + col;
                var t = maps.Triangle[i];
                if (t < 0 || !near[t] || !maps.TryGetBarycentric(col, row, out var w0, out var w1, out var w2))
                    continue;
                var o = 9 * t;
                var x = (w0 * p[o] + w1 * p[o + 3] + w2 * p[o + 6]) * 10f;
                var y = (w0 * p[o + 1] + w1 * p[o + 4] + w2 * p[o + 7]) * 10f;
                var z = (w0 * p[o + 2] + w1 * p[o + 5] + w2 * p[o + 8]) * 10f;
                var k = tree.Nearest(x, y, z, reachMm, out var d);
                if (k >= 0)
                {
                    nearest[i] = k;
                    distance[i] = d;
                }
            }
        });

        // Gutter texels within the gutter reach follow their nearest island texel, fading out.
        var islands = DistanceTransform.Compute(Array.ConvertAll(maps.Island, id => id >= 0), w, h);
        var fade = new float[w * h];
        Parallel.For(0, h, row =>
        {
            for (int i = row * w, end = i + w; i < end; i++)
            {
                if (maps.Island[i] >= 0)
                {
                    fade[i] = 1f;
                    continue;
                }
                var j = islands.Nearest[i];
                var g = islands.Distance[i] / gutterReach;
                if (j < 0 || !(g < 1f))
                    continue;
                fade[i] = 1f - g * g * (3f - 2f * g);
                nearest[i] = nearest[j];
                distance[i] = distance[j];
            }
        });

        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (var row = 0; row < h; row++)
        {
            for (int col = 0, i = row * w; col < w; col++, i++)
            {
                if (maps.Island[i] < 0 || nearest[i] < 0)
                    continue;
                x0 = Math.Min(x0, col);
                x1 = Math.Max(x1, col);
                y0 = Math.Min(y0, row);
                y1 = Math.Max(y1, row);
            }
        }
        var region = x1 < 0 ? new TexelRect(0, 0, 0, 0) : Grow(x0, y0, x1, y1, margin, w, h);
        var edge = DistanceTransform.Compute(Array.ConvertAll(maps.Island, id => id < 0), w, h).Distance;
        return new SeamSide(placement, inSeamIsland, distance, nearest, fade, region, islands.Nearest, edge);
    }

    private static TexelRect Grow(int x0, int y0, int x1, int y1, int margin, int w, int h)
    {
        x0 = Math.Max(0, x0 - margin);
        y0 = Math.Max(0, y0 - margin);
        x1 = Math.Min(w - 1, x1 + margin);
        y1 = Math.Min(h - 1, y1 + margin);
        return new TexelRect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }
}
