namespace VarManager.Textures.NeckSeam;

/// <summary>
/// A static k-d tree over 3D points for nearest-point queries. Ties go to the lower point index,
/// so a query gives the same answer however the queries are spread over threads.
/// </summary>
internal sealed class PointTree
{
    private readonly float[] _xyz;
    private readonly int[] _order;

    /// <param name="xyz">x, y, z per point (3 values each).</param>
    public PointTree(float[] xyz)
    {
        _xyz = xyz;
        _order = Enumerable.Range(0, xyz.Length / 3).ToArray();
        Build(0, _order.Length, 0);
    }

    public int Count => _order.Length;

    private void Build(int start, int end, int depth)
    {
        if (end - start <= 1)
            return;
        var axis = depth % 3;
        Array.Sort(_order, start, end - start, Comparer<int>.Create((a, b) =>
        {
            var c = _xyz[3 * a + axis].CompareTo(_xyz[3 * b + axis]);
            return c != 0 ? c : a.CompareTo(b);
        }));
        var mid = (start + end) / 2;
        Build(start, mid, depth + 1);
        Build(mid + 1, end, depth + 1);
    }

    /// <summary>The nearest point within <paramref name="maxDistance"/>, or −1; <paramref name="distance"/> is its distance.</summary>
    public int Nearest(float x, float y, float z, float maxDistance, out float distance)
    {
        var best = -1;
        var bestD2 = (double)maxDistance * maxDistance;
        Search(0, _order.Length, 0, x, y, z, ref best, ref bestD2);
        distance = best < 0 ? float.PositiveInfinity : (float)Math.Sqrt(bestD2);
        return best;
    }

    private void Search(int start, int end, int depth, float x, float y, float z, ref int best, ref double bestD2)
    {
        if (start >= end)
            return;
        var mid = (start + end) / 2;
        var p = _order[mid];
        double dx = _xyz[3 * p] - x, dy = _xyz[3 * p + 1] - y, dz = _xyz[3 * p + 2] - z;
        var d2 = dx * dx + dy * dy + dz * dz;
        if (d2 < bestD2 || (d2 == bestD2 && (best < 0 || p < best)))
        {
            best = p;
            bestD2 = d2;
        }
        var axis = depth % 3;
        var diff = axis == 0 ? x - _xyz[3 * p] : axis == 1 ? y - _xyz[3 * p + 1] : z - _xyz[3 * p + 2];
        int nearStart, nearEnd, farStart, farEnd;
        if (diff < 0)
            (nearStart, nearEnd, farStart, farEnd) = (start, mid, mid + 1, end);
        else
            (nearStart, nearEnd, farStart, farEnd) = (mid + 1, end, start, mid);
        Search(nearStart, nearEnd, depth + 1, x, y, z, ref best, ref bestD2);
        if ((double)diff * diff <= bestD2)
            Search(farStart, farEnd, depth + 1, x, y, z, ref best, ref bestD2);
    }
}
