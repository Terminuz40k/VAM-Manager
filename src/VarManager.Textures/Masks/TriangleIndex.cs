using System.Numerics;

namespace VarManager.Textures.Masks;

/// <summary>
/// A uniform grid over a set of 3D triangles, for "nearest point on the surface" questions: the
/// distance from a texel to a material group (generated masks) and the surface point a mirrored
/// texel lands on (mask mirror). Positions are in cm, 9 floats per triangle as in
/// <see cref="Uv.UvTileMaps.TrianglePositions"/>.
/// </summary>
/// <remarks>
/// Every answer is exact (closest point on the triangle, not on a vertex sample) and ties go to the
/// lowest triangle index, so results never depend on the order cells are visited or on threads.
/// </remarks>
public sealed class TriangleIndex
{
    private const int MaxCellsPerAxis = 256;

    private readonly float[] _positions;
    private readonly int[] _triangles;
    private readonly Vector3 _origin;
    private readonly float _cell;
    private readonly int _nx, _ny, _nz;
    private readonly int[] _cellStart;
    private readonly int[] _cellItems;

    /// <param name="positions">x, y, z of the three corners of every triangle (9 floats each).</param>
    /// <param name="subset">The triangles to index, or null for all of them.</param>
    public TriangleIndex(float[] positions, IReadOnlyList<int>? subset = null)
    {
        _positions = positions;
        _triangles = subset is null ? Enumerable.Range(0, positions.Length / 9).ToArray() : subset.ToArray();

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        double extent = 0;
        foreach (var t in _triangles)
        {
            Bounds(t, out var lo, out var hi);
            min = Vector3.Min(min, lo);
            max = Vector3.Max(max, hi);
            var size = hi - lo;
            extent += Math.Max(size.X, Math.Max(size.Y, size.Z));
        }
        if (_triangles.Length == 0)
            min = max = Vector3.Zero;

        // A cell about twice the typical triangle size keeps a few triangles per cell.
        var span = max - min;
        var cell = _triangles.Length == 0 ? 1f : (float)Math.Max(2 * extent / _triangles.Length, 1e-3);
        var largest = Math.Max(span.X, Math.Max(span.Y, span.Z));
        cell = Math.Max(cell, largest / MaxCellsPerAxis);
        _cell = cell;
        _origin = min;
        _nx = Math.Max(1, (int)Math.Ceiling(span.X / cell) + 1);
        _ny = Math.Max(1, (int)Math.Ceiling(span.Y / cell) + 1);
        _nz = Math.Max(1, (int)Math.Ceiling(span.Z / cell) + 1);

        var counts = new int[_nx * _ny * _nz + 1];
        foreach (var t in _triangles)
            ForEachCell(t, c => counts[c + 1]++);
        for (var i = 1; i < counts.Length; i++)
            counts[i] += counts[i - 1];
        _cellStart = (int[])counts.Clone();
        _cellItems = new int[counts[^1]];
        var fill = (int[])counts.Clone();
        foreach (var t in _triangles)
            ForEachCell(t, c => _cellItems[fill[c]++] = t);
    }

    public int Count => _triangles.Length;

    /// <summary>The triangle's three corners.</summary>
    public void Corners(int triangle, out Vector3 a, out Vector3 b, out Vector3 c)
    {
        var o = 9 * triangle;
        var p = _positions;
        a = new Vector3(p[o], p[o + 1], p[o + 2]);
        b = new Vector3(p[o + 3], p[o + 4], p[o + 5]);
        c = new Vector3(p[o + 6], p[o + 7], p[o + 8]);
    }

    /// <summary>
    /// The nearest indexed triangle to <paramref name="q"/> within <paramref name="maxDistance"/>, with
    /// the closest point's barycentric weights. False when nothing is that close.
    /// </summary>
    public bool Nearest(Vector3 q, float maxDistance, out int triangle, out float distance, out Vector3 weights)
    {
        triangle = -1;
        weights = default;
        var best = float.MaxValue;
        var bestSquared = float.MaxValue;
        if (_triangles.Length == 0)
        {
            distance = float.MaxValue;
            return false;
        }

        // Nothing can be closer than the grid's own box.
        if (BoxDistance(q, _origin, _origin + _cell * new Vector3(_nx, _ny, _nz)) > maxDistance)
        {
            distance = float.MaxValue;
            return false;
        }

        var cx = CellCoord(q.X - _origin.X, _nx);
        var cy = CellCoord(q.Y - _origin.Y, _ny);
        var cz = CellCoord(q.Z - _origin.Z, _nz);
        var maxRing = Math.Max(_nx, Math.Max(_ny, _nz));
        for (var k = 0; k <= maxRing; k++)
        {
            int x0 = cx - k, x1 = cx + k, y0 = cy - k, y1 = cy + k, z0 = cz - k, z1 = cz + k;
            for (var z = Math.Max(0, z0); z <= Math.Min(_nz - 1, z1); z++)
            {
                for (var y = Math.Max(0, y0); y <= Math.Min(_ny - 1, y1); y++)
                {
                    var onShell = z == z0 || z == z1 || y == y0 || y == y1;
                    var step = onShell ? 1 : x1 - x0;
                    for (var x = x0; x <= x1; x += Math.Max(1, step))
                    {
                        if ((uint)x >= (uint)_nx)
                            continue;
                        var cell = (z * _ny + y) * _nx + x;
                        for (var i = _cellStart[cell]; i < _cellStart[cell + 1]; i++)
                        {
                            var t = _cellItems[i];
                            var d2 = DistanceSquared(t, q, out var w);
                            if (d2 < bestSquared || (d2 == bestSquared && t < triangle))
                            {
                                bestSquared = d2;
                                triangle = t;
                                weights = w;
                            }
                        }
                    }
                }
            }
            best = bestSquared == float.MaxValue ? float.MaxValue : MathF.Sqrt(bestSquared);

            // Everything not yet visited lies in the grid beyond one of the cube's faces.
            var reach = float.MaxValue;
            var gridHi = _origin + _cell * new Vector3(_nx, _ny, _nz);
            if (x0 > 0) reach = Math.Min(reach, BoxDistance(q, _origin, new Vector3(_origin.X + x0 * _cell, gridHi.Y, gridHi.Z)));
            if (x1 < _nx - 1) reach = Math.Min(reach, BoxDistance(q, new Vector3(_origin.X + (x1 + 1) * _cell, _origin.Y, _origin.Z), gridHi));
            if (y0 > 0) reach = Math.Min(reach, BoxDistance(q, _origin, new Vector3(gridHi.X, _origin.Y + y0 * _cell, gridHi.Z)));
            if (y1 < _ny - 1) reach = Math.Min(reach, BoxDistance(q, new Vector3(_origin.X, _origin.Y + (y1 + 1) * _cell, _origin.Z), gridHi));
            if (z0 > 0) reach = Math.Min(reach, BoxDistance(q, _origin, new Vector3(gridHi.X, gridHi.Y, _origin.Z + z0 * _cell)));
            if (z1 < _nz - 1) reach = Math.Min(reach, BoxDistance(q, new Vector3(_origin.X, _origin.Y, _origin.Z + (z1 + 1) * _cell), gridHi));
            // Ties at exactly the reach could still be in the next ring; < keeps the lowest index rule.
            if (best < reach || reach > maxDistance || reach == float.MaxValue)
                break;
        }
        distance = best;
        if (best > maxDistance)
        {
            triangle = -1;
            return false;
        }
        return true;
    }

    /// <summary>Distance from <paramref name="q"/> to the surface, capped at <paramref name="cap"/>.</summary>
    public float Distance(Vector3 q, float cap) =>
        Nearest(q, cap, out _, out var d, out _) ? d : cap;

    /// <summary>
    /// Indexed triangles whose bounding box overlaps the box [min, max], sorted and without
    /// duplicates: every triangle that can hold a point within the box.
    /// </summary>
    public void Candidates(Vector3 min, Vector3 max, List<int> into)
    {
        into.Clear();
        int x0 = CellCoord(min.X - _origin.X, _nx), x1 = CellCoord(max.X - _origin.X, _nx);
        int y0 = CellCoord(min.Y - _origin.Y, _ny), y1 = CellCoord(max.Y - _origin.Y, _ny);
        int z0 = CellCoord(min.Z - _origin.Z, _nz), z1 = CellCoord(max.Z - _origin.Z, _nz);
        for (var z = z0; z <= z1; z++)
        {
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    var cell = (z * _ny + y) * _nx + x;
                    for (var i = _cellStart[cell]; i < _cellStart[cell + 1]; i++)
                    {
                        var t = _cellItems[i];
                        Bounds(t, out var lo, out var hi);
                        if (lo.X <= max.X && hi.X >= min.X && lo.Y <= max.Y && hi.Y >= min.Y && lo.Z <= max.Z && hi.Z >= min.Z)
                            into.Add(t);
                    }
                }
            }
        }
        into.Sort();
        var n = 0;
        for (var i = 0; i < into.Count; i++)
        {
            if (n == 0 || into[i] != into[n - 1])
                into[n++] = into[i];
        }
        into.RemoveRange(n, into.Count - n);
    }

    /// <summary>Squared distance from <paramref name="q"/> to a triangle, with the closest point's weights.</summary>
    public float DistanceSquared(int triangle, Vector3 q, out Vector3 weights)
    {
        Corners(triangle, out var a, out var b, out var c);
        var closest = ClosestPoint(q, a, b, c, out weights);
        return Vector3.DistanceSquared(q, closest);
    }

    /// <summary>
    /// Closest point on triangle abc to p (Ericson, Real-Time Collision Detection 5.1.5), with its
    /// barycentric weights for a, b, c.
    /// </summary>
    public static Vector3 ClosestPoint(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 weights)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
        {
            weights = new Vector3(1, 0, 0);
            return a;
        }
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
        {
            weights = new Vector3(0, 1, 0);
            return b;
        }
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            var v = d1 / (d1 - d3);
            weights = new Vector3(1 - v, v, 0);
            return a + v * ab;
        }
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
        {
            weights = new Vector3(0, 0, 1);
            return c;
        }
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
        {
            var w = d2 / (d2 - d6);
            weights = new Vector3(1 - w, 0, w);
            return a + w * ac;
        }
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
        {
            var w = (d4 - d3) / (d4 - d3 + (d5 - d6));
            weights = new Vector3(0, 1 - w, w);
            return b + w * (c - b);
        }
        var denom = va + vb + vc;
        if (!(MathF.Abs(denom) > 0))
        {
            // Degenerate triangle: fall back to its first corner.
            weights = new Vector3(1, 0, 0);
            return a;
        }
        var vv = vb / denom;
        var ww = vc / denom;
        weights = new Vector3(1 - vv - ww, vv, ww);
        return a + ab * vv + ac * ww;
    }

    private static float BoxDistance(Vector3 q, Vector3 lo, Vector3 hi)
    {
        var outside = Vector3.Max(Vector3.Max(lo - q, q - hi), Vector3.Zero);
        return outside.Length();
    }

    private void Bounds(int t, out Vector3 lo, out Vector3 hi)
    {
        Corners(t, out var a, out var b, out var c);
        lo = Vector3.Min(a, Vector3.Min(b, c));
        hi = Vector3.Max(a, Vector3.Max(b, c));
    }

    private int CellCoord(float offset, int count) => Math.Clamp((int)MathF.Floor(offset / _cell), 0, count - 1);

    private void ForEachCell(int t, Action<int> action)
    {
        Bounds(t, out var lo, out var hi);
        int x0 = CellCoord(lo.X - _origin.X, _nx), x1 = CellCoord(hi.X - _origin.X, _nx);
        int y0 = CellCoord(lo.Y - _origin.Y, _ny), y1 = CellCoord(hi.Y - _origin.Y, _ny);
        int z0 = CellCoord(lo.Z - _origin.Z, _nz), z1 = CellCoord(hi.Z - _origin.Z, _nz);
        for (var z = z0; z <= z1; z++)
        {
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                    action((z * _ny + y) * _nx + x);
            }
        }
    }
}
