using VarManager.Textures.Filters;
using VarManager.Textures.Uv;

namespace VarManager.Textures.NeckSeam;

/// <summary>A rectangle of texels: columns X .. X + Width − 1, rows Y .. Y + Height − 1.</summary>
public readonly record struct TexelRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>
/// One tile's side of a list of seam samples (docs/phase2/SPEC.md 7.1 steps 1 and 4): where each
/// sample sits on the tile, which island texels belong to the seam's islands, and per texel the
/// distance to the nearest seam sample and which sample that is (a distance transform that stores
/// the nearest seam sample). Also the inward direction of each sample, for the seam strip (7.4).
/// </summary>
/// <remarks>
/// Coordinates: a sample at (u, v) sits at X = u · width, Y = (1 − v) · height, so texel (x, y)
/// covers [x, x + 1) × [y, y + 1) (SPEC: row 0 is v = 1). A sample marks the texel it falls in; where
/// several fall in one texel the first in list order owns it, so results never depend on thread order.
/// </remarks>
public sealed class SeamSide
{
    private SeamSide(UvTileMaps maps, float[] x, float[] y, int[] island, bool[] inSeamIsland, bool[] correctable, float[] distance, int[] nearest,
        float[] inwardX, float[] inwardY, float texelSizeMm, TexelRect region)
    {
        Correctable = correctable;
        Maps = maps;
        X = x;
        Y = y;
        Island = island;
        InSeamIsland = inSeamIsland;
        Distance = distance;
        NearestSample = nearest;
        InwardX = inwardX;
        InwardY = inwardY;
        TexelSizeMm = texelSizeMm;
        Region = region;
    }

    public UvTileMaps Maps { get; }

    public string Tile => Maps.Tile;

    public int Width => Maps.Resolution;

    public int Height => Maps.Resolution;

    public int SampleCount => X.Length;

    /// <summary>Per sample: position on this tile in texels (continuous, see remarks).</summary>
    public float[] X { get; }

    public float[] Y { get; }

    /// <summary>Per sample: the island the sample's polygon on this side belongs to.</summary>
    public int[] Island { get; }

    /// <summary>Per texel: inside one of the islands the samples touch on this side.</summary>
    public bool[] InSeamIsland { get; }

    /// <summary>
    /// Per texel: takes the correction when near the seam. The seam's island texels, and gutter texels
    /// whose nearest island texel is one of them: many maps paint skin into the gutter, and a gutter
    /// left at the old tone would show as a step at lower mip levels.
    /// </summary>
    public bool[] Correctable { get; }

    /// <summary>Per texel: distance in texels to the nearest seam sample's texel.</summary>
    public float[] Distance { get; }

    /// <summary>Per texel: the nearest sample (index into the sample list), or −1 when there are no samples.</summary>
    public int[] NearestSample { get; }

    /// <summary>Per sample: unit direction (texels) from the seam into its island.</summary>
    public float[] InwardX { get; }

    public float[] InwardY { get; }

    /// <summary>Mean edge length of one texel on the mesh along the seam, in mm (NaN when no sample lies on a triangle).</summary>
    public float TexelSizeMm { get; }

    /// <summary>The texels within the falloff of a sample, in its islands, grown by the margin given at build time.</summary>
    public TexelRect Region { get; }

    /// <summary>
    /// Places <paramref name="samples"/> (indices into <paramref name="table"/>) on the tile of
    /// <paramref name="maps"/>; each sample must have one side on that tile.
    /// </summary>
    /// <param name="reach">Texels farther than this from every sample are left out of <see cref="Region"/>.</param>
    /// <param name="margin">Texels added around the region on each side (for blurs and padding).</param>
    public static SeamSide Build(UvTileMaps maps, SeamTable table, IReadOnlyList<int> samples, float reach, int margin)
    {
        var tile = table.TileIndex(maps.Tile);
        if (tile < 0)
            throw new ArgumentException($"The seam table has no tile \"{maps.Tile}\".", nameof(maps));
        int w = maps.Resolution, h = maps.Resolution, n = samples.Count;
        var x = new float[n];
        var y = new float[n];
        var island = new int[n];
        var islandUsed = new bool[maps.IslandCount];
        var owner = new int[w * h];
        Array.Fill(owner, -1);
        double sizeSum = 0;
        var sizeCount = 0;
        for (var k = 0; k < n; k++)
        {
            var s = samples[k];
            float u, v;
            if (table.TileA[s] == tile)
            {
                (u, v, island[k]) = (table.UvA[2 * s], table.UvA[2 * s + 1], table.IslandA[s]);
            }
            else if (table.TileB[s] == tile)
            {
                (u, v, island[k]) = (table.UvB[2 * s], table.UvB[2 * s + 1], table.IslandB[s]);
            }
            else
            {
                throw new ArgumentException($"Seam sample {s} has no side on the {maps.Tile} tile.", nameof(samples));
            }
            x[k] = u * w;
            y[k] = (1f - v) * h;
            if ((uint)island[k] < (uint)islandUsed.Length)
                islandUsed[island[k]] = true;
            int tx = Math.Clamp((int)MathF.Floor(x[k]), 0, w - 1), ty = Math.Clamp((int)MathF.Floor(y[k]), 0, h - 1);
            if (owner[ty * w + tx] < 0)
                owner[ty * w + tx] = k;
            if (maps.TryLocate(u, v, out var t, out _, out _, out _, 1e-4f))
            {
                sizeSum += maps.TexelSizeMm[t];
                sizeCount++;
            }
        }

        var inSeamIsland = new bool[w * h];
        var sources = new bool[w * h];
        Parallel.For(0, h, row =>
        {
            for (int i = row * w, end = i + w; i < end; i++)
            {
                var id = maps.Island[i];
                inSeamIsland[i] = id >= 0 && islandUsed[id];
                sources[i] = owner[i] >= 0;
            }
        });
        var field = DistanceTransform.Compute(sources, w, h);
        var islands = DistanceTransform.Compute(Array.ConvertAll(maps.Island, id => id >= 0), w, h);
        var correctable = new bool[w * h];
        Parallel.For(0, h, row =>
        {
            for (int i = row * w, end = i + w; i < end; i++)
                correctable[i] = inSeamIsland[i] || (maps.Island[i] < 0 && islands.Nearest[i] >= 0 && inSeamIsland[islands.Nearest[i]]);
        });
        var nearest = new int[w * h];
        Parallel.For(0, h, row =>
        {
            for (int i = row * w, end = i + w; i < end; i++)
                nearest[i] = field.Nearest[i] < 0 ? -1 : owner[field.Nearest[i]];
        });

        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (var row = 0; row < h; row++)
        {
            for (int col = 0, i = row * w; col < w; col++, i++)
            {
                if (!correctable[i] || !(field.Distance[i] <= reach))
                    continue;
                x0 = Math.Min(x0, col);
                x1 = Math.Max(x1, col);
                y0 = Math.Min(y0, row);
                y1 = Math.Max(y1, row);
            }
        }
        var region = x1 < 0
            ? new TexelRect(0, 0, 0, 0)
            : Grow(x0, y0, x1, y1, margin, w, h);

        var (inwardX, inwardY) = Inward(table, samples, x, y, island, maps);
        return new SeamSide(maps, x, y, island, inSeamIsland, correctable, field.Distance, nearest, inwardX, inwardY,
            sizeCount == 0 ? float.NaN : (float)(sizeSum / sizeCount), region);
    }

    private static TexelRect Grow(int x0, int y0, int x1, int y1, int margin, int w, int h)
    {
        x0 = Math.Max(0, x0 - margin);
        y0 = Math.Max(0, y0 - margin);
        x1 = Math.Min(w - 1, x1 + margin);
        y1 = Math.Min(h - 1, y1 + margin);
        return new TexelRect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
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
