using System.Numerics;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Masks;

/// <summary>How a mirrored mask is merged with the original (docs/phase2/SPEC.md 4.3).</summary>
public enum MirrorMode
{
    /// <summary>The original plus its mirror image: mask one nipple, get both. The default.</summary>
    Add,

    /// <summary>One side kept, the other side replaced by the kept side's mirror image.</summary>
    Replace,

    /// <summary>Only the mirror image: the mask moved to the other side.</summary>
    Only,
}

/// <summary>A mask on one tile: one value per texel of <see cref="Maps"/>.</summary>
public sealed record TileMask(UvTileMaps Maps, float[] Mask);

/// <summary>
/// Mirrors masks across the body's center plane on the surface, not in the image (SPEC 4.3): each
/// texel's 3D position is reflected (x → −x), the nearest surface point to the reflection is found
/// on the given tiles, and the mask is read there through the UV set. That works when the two
/// sides sit on different islands or tiles, or when the layout isn't symmetric at all.
/// </summary>
/// <remarks>
/// A texel near the center line reflects onto (almost) itself. The reading is bilinear over the
/// texels of the island the surface point lies on, so gutter texels never bleed in. A reflection
/// that lands farther than <c>maxDistance</c> from every given triangle (an asymmetric mesh, or the
/// other side is on a tile that wasn't passed in) reads 0. Each texel is computed on its own, so
/// thread timing never changes the result.
/// </remarks>
public static class MaskMirror
{
    /// <summary>
    /// How far (cm) a reflected point may be from the surface. G2F is symmetric to float precision,
    /// so a few mm is plenty and keeps the search small.
    /// </summary>
    public const float DefaultMaxDistance = 0.5f;

    public static MirrorMode ParseMode(string text) => text.ToLowerInvariant() switch
    {
        "add" => MirrorMode.Add,
        "replace" => MirrorMode.Replace,
        "only" or "reflect" => MirrorMode.Only,
        _ => throw new ArgumentException($"Mirror mode is add, replace or only, not '{text}'."),
    };

    /// <summary>Mirrors one tile's mask onto the same tile.</summary>
    /// <param name="fromSide">Replace mode: the side to keep (+1 left, −1 right), or 0 for the side with more mask.</param>
    public static float[] Mirror(UvTileMaps maps, float[] mask, MirrorMode mode = MirrorMode.Add, int fromSide = 0,
        float maxDistance = DefaultMaxDistance) =>
        Mirror([new TileMask(maps, mask)], mode, fromSide, maxDistance)[0];

    /// <summary>
    /// Mirrors masks over several tiles at once: a texel on one tile may read its mirror value from
    /// another. Returns one new mask per tile, in order.
    /// </summary>
    public static float[][] Mirror(IReadOnlyList<TileMask> tiles, MirrorMode mode = MirrorMode.Add, int fromSide = 0,
        float maxDistance = DefaultMaxDistance)
    {
        var reflected = Reflect(tiles, maxDistance);
        if (mode == MirrorMode.Only)
            return reflected;

        if (mode == MirrorMode.Replace && fromSide == 0)
        {
            double left = 0, right = 0;
            foreach (var tile in tiles)
            {
                var (l, r) = SideSums(tile);
                left += l;
                right += r;
            }
            fromSide = left >= right ? 1 : -1;
        }

        var result = new float[tiles.Count][];
        for (var k = 0; k < tiles.Count; k++)
        {
            var maps = tiles[k].Maps;
            var mask = tiles[k].Mask;
            var mirrored = reflected[k];
            var n = maps.Resolution;
            var keepSide = Math.Sign(fromSide);
            Parallel.For(0, n, y =>
            {
                for (int i = y * n, end = i + n; i < end; i++)
                {
                    if (mode == MirrorMode.Add)
                        mirrored[i] = Math.Max(mask[i], mirrored[i]);
                    else if (maps.Triangle[i] >= 0 && TexelPosition(maps, i).X * keepSide >= 0)
                        mirrored[i] = mask[i];
                }
            });
            result[k] = mirrored;
        }
        return result;
    }

    /// <summary>The pure mirror image of each tile's mask (<see cref="MirrorMode.Only"/>).</summary>
    public static float[][] Reflect(IReadOnlyList<TileMask> tiles, float maxDistance = DefaultMaxDistance)
    {
        foreach (var tile in tiles)
        {
            if (tile.Mask.Length != tile.Maps.TexelCount)
                throw new ArgumentException($"The {tile.Maps.Tile} mask has {tile.Mask.Length} values; the tile has {tile.Maps.TexelCount} texels ({tile.Maps.Resolution}²).");
        }

        // All tiles' triangles in one index; a global triangle number maps back to (tile, local).
        var offsets = new int[tiles.Count + 1];
        for (var k = 0; k < tiles.Count; k++)
            offsets[k + 1] = offsets[k] + tiles[k].Maps.TriangleCount;
        var positions = new float[9 * offsets[^1]];
        for (var k = 0; k < tiles.Count; k++)
            Array.Copy(tiles[k].Maps.TrianglePositions, 0, positions, 9 * offsets[k], 9 * tiles[k].Maps.TriangleCount);
        var index = new TriangleIndex(positions);

        var result = new float[tiles.Count][];
        for (var k = 0; k < tiles.Count; k++)
        {
            var maps = tiles[k].Maps;
            var output = new float[maps.TexelCount];
            var (start, texels) = TexelsByTriangle(maps);
            Parallel.For(0, maps.TriangleCount, () => new List<int>(), (t, _, candidates) =>
            {
                if (start[t] == start[t + 1])
                    return candidates;
                index.Corners(offsets[k] + t, out var a, out var b, out var c);
                a = Reflected(a);
                b = Reflected(b);
                c = Reflected(c);
                var reach = new Vector3(maxDistance);
                index.Candidates(Vector3.Min(a, Vector3.Min(b, c)) - reach, Vector3.Max(a, Vector3.Max(b, c)) + reach, candidates);
                var limit = maxDistance * maxDistance;
                for (var j = start[t]; j < start[t + 1]; j++)
                {
                    var i = texels[j];
                    var q = Reflected(TexelPosition(maps, i));
                    var best = -1;
                    var bestSquared = float.MaxValue;
                    var bestWeights = default(Vector3);
                    foreach (var candidate in candidates)
                    {
                        var d2 = index.DistanceSquared(candidate, q, out var w);
                        if (d2 < bestSquared)
                        {
                            bestSquared = d2;
                            best = candidate;
                            bestWeights = w;
                        }
                    }
                    if (best < 0 || bestSquared > limit)
                        continue;
                    var target = Array.FindLastIndex(offsets, o => o <= best);
                    output[i] = Sample(tiles[target], best - offsets[target], bestWeights);
                }
                return candidates;
            }, _ => { });
            result[k] = output;
        }
        return result;
    }

    private static Vector3 Reflected(Vector3 p) => new(-p.X, p.Y, p.Z);

    /// <summary>A texel's 3D position (cm), interpolated in its triangle; zero in the gutter.</summary>
    internal static Vector3 TexelPosition(UvTileMaps maps, int i)
    {
        var t = maps.Triangle[i];
        if (t < 0)
            return Vector3.Zero;
        var n = maps.Resolution;
        int x = i % n, y = i / n;
        maps.Barycentric(t, (x + 0.5f) / n, 1f - (y + 0.5f) / n, out var w0, out var w1, out var w2);
        var o = 9 * t;
        var p = maps.TrianglePositions;
        return new Vector3(
            w0 * p[o] + w1 * p[o + 3] + w2 * p[o + 6],
            w0 * p[o + 1] + w1 * p[o + 4] + w2 * p[o + 7],
            w0 * p[o + 2] + w1 * p[o + 5] + w2 * p[o + 8]);
    }

    /// <summary>Island texels grouped by triangle (counting sort): texels of t are texels[start[t] .. start[t + 1]].</summary>
    private static (int[] Start, int[] Texels) TexelsByTriangle(UvTileMaps maps)
    {
        var start = new int[maps.TriangleCount + 1];
        foreach (var t in maps.Triangle)
        {
            if (t >= 0)
                start[t + 1]++;
        }
        for (var t = 0; t < maps.TriangleCount; t++)
            start[t + 1] += start[t];
        var texels = new int[start[^1]];
        var fill = (int[])start.Clone();
        for (var i = 0; i < maps.Triangle.Length; i++)
        {
            var t = maps.Triangle[i];
            if (t >= 0)
                texels[fill[t]++] = i;
        }
        return (start, texels);
    }

    /// <summary>
    /// The mask at a surface point (triangle + barycentric weights): bilinear over the four nearest
    /// texels that belong to the triangle's island, or the nearest such texel within 2 when none of
    /// the four does (a point on an island edge whose texel centers fall in the gutter).
    /// </summary>
    private static float Sample(TileMask tile, int triangle, Vector3 weights)
    {
        var maps = tile.Maps;
        var uv = maps.TriangleUv;
        var o = 6 * triangle;
        var u = weights.X * uv[o] + weights.Y * uv[o + 2] + weights.Z * uv[o + 4];
        var v = weights.X * uv[o + 1] + weights.Y * uv[o + 3] + weights.Z * uv[o + 5];
        var n = maps.Resolution;
        var fx = u * n - 0.5f;
        var fy = (1f - v) * n - 0.5f;
        var island = maps.TriangleIsland[triangle];
        int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
        float tx = fx - x0, ty = fy - y0;

        float sum = 0, weight = 0;
        for (var dy = 0; dy <= 1; dy++)
        {
            for (var dx = 0; dx <= 1; dx++)
            {
                int x = x0 + dx, y = y0 + dy;
                if ((uint)x >= (uint)n || (uint)y >= (uint)n)
                    continue;
                var i = y * n + x;
                if (maps.Island[i] != island)
                    continue;
                var w = (dx == 0 ? 1 - tx : tx) * (dy == 0 ? 1 - ty : ty);
                sum += w * tile.Mask[i];
                weight += w;
            }
        }
        if (weight > 1e-6f)
            return sum / weight;

        var best = float.MaxValue;
        var value = 0f;
        for (var y = y0 - 2; y <= y0 + 3; y++)
        {
            for (var x = x0 - 2; x <= x0 + 3; x++)
            {
                if ((uint)x >= (uint)n || (uint)y >= (uint)n || maps.Island[y * n + x] != island)
                    continue;
                var d = (x - fx) * (x - fx) + (y - fy) * (y - fy);
                if (d < best)
                {
                    best = d;
                    value = tile.Mask[y * n + x];
                }
            }
        }
        return value;
    }

    private static (double Left, double Right) SideSums(TileMask tile)
    {
        var maps = tile.Maps;
        var n = maps.Resolution;
        var left = new double[n];
        var right = new double[n];
        Parallel.For(0, n, y =>
        {
            for (int i = y * n, end = i + n; i < end; i++)
            {
                if (maps.Triangle[i] < 0 || tile.Mask[i] <= 0)
                    continue;
                var x = TexelPosition(maps, i).X;
                if (x > 0)
                    left[y] += tile.Mask[i];
                else if (x < 0)
                    right[y] += tile.Mask[i];
            }
        });
        // Summed row by row in order: the same total every run.
        double l = 0, r = 0;
        for (var y = 0; y < n; y++)
        {
            l += left[y];
            r += right[y];
        }
        return (l, r);
    }
}
