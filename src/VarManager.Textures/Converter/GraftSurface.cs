namespace VarManager.Textures.Converter;

/// <summary>
/// The triangles of every graft of a route, with an exact closest-point query (docs/phase2/SPEC.md
/// 15.4 hop A step 3). A uniform grid over the triangles' bounding boxes finds candidates; the search
/// grows shell by shell around the query's cell and stops once no unvisited cell can hold anything
/// closer, so the answer is the true closest triangle, not an approximation.
/// </summary>
/// <remarks>
/// Deterministic: each query is independent, and a tie in distance goes to the lower triangle index
/// whatever order the cells are visited in. Queries are thread-safe (the index is read-only).
/// </remarks>
internal sealed class GraftSurface
{
    /// <summary>Upper bound on grid cells, to keep memory small when grafts are far apart.</summary>
    private const int MaxCells = 1 << 21;

    private readonly double[] _p; // 9 per triangle: corners a, b, c
    private readonly int[] _cellStart;
    private readonly int[] _cellTriangles;
    private readonly double _minX, _minY, _minZ, _cell;
    private readonly int _nx, _ny, _nz;

    /// <param name="positions">x, y, z of each triangle's three corners (9 values per triangle), in cm.</param>
    public GraftSurface(double[] positions)
    {
        _p = positions;
        var n = positions.Length / 9;
        if (n == 0)
            throw new ArgumentException("A graft surface needs at least one triangle.", nameof(positions));

        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        double edges = 0;
        for (var t = 0; t < n; t++)
        {
            for (var k = 0; k < 3; k++)
            {
                double x = positions[9 * t + 3 * k], y = positions[9 * t + 3 * k + 1], z = positions[9 * t + 3 * k + 2];
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                minZ = Math.Min(minZ, z);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
                maxZ = Math.Max(maxZ, z);
                var next = (k + 1) % 3;
                double dx = positions[9 * t + 3 * next] - x, dy = positions[9 * t + 3 * next + 1] - y, dz = positions[9 * t + 3 * next + 2] - z;
                edges += Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
        }

        // About two mean edges per cell keeps a few triangles per cell; grow it when grafts are far apart.
        var cell = Math.Max(2 * edges / (3 * n), 1e-3);
        double sx = maxX - minX, sy = maxY - minY, sz = maxZ - minZ;
        while ((Math.Floor(sx / cell) + 1) * (Math.Floor(sy / cell) + 1) * (Math.Floor(sz / cell) + 1) > MaxCells)
            cell *= 1.25;
        _cell = cell;
        _minX = minX;
        _minY = minY;
        _minZ = minZ;
        _nx = (int)Math.Floor(sx / cell) + 1;
        _ny = (int)Math.Floor(sy / cell) + 1;
        _nz = (int)Math.Floor(sz / cell) + 1;

        // Two passes into one flat list (CSR): count per cell, then fill in triangle order.
        var count = new int[_nx * _ny * _nz + 1];
        ForEachCell(n, (c, _) => count[c + 1]++);
        for (var c = 1; c < count.Length; c++)
            count[c] += count[c - 1];
        _cellStart = (int[])count.Clone();
        _cellTriangles = new int[count[^1]];
        var fill = (int[])count.Clone();
        ForEachCell(n, (c, t) => _cellTriangles[fill[c]++] = t);
    }

    public int TriangleCount => _p.Length / 9;

    private void ForEachCell(int n, Action<int, int> action)
    {
        for (var t = 0; t < n; t++)
        {
            int x0 = int.MaxValue, y0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue, z1 = int.MinValue;
            for (var k = 0; k < 3; k++)
            {
                var (cx, cy, cz) = CellOf(_p[9 * t + 3 * k], _p[9 * t + 3 * k + 1], _p[9 * t + 3 * k + 2]);
                x0 = Math.Min(x0, cx);
                y0 = Math.Min(y0, cy);
                z0 = Math.Min(z0, cz);
                x1 = Math.Max(x1, cx);
                y1 = Math.Max(y1, cy);
                z1 = Math.Max(z1, cz);
            }
            for (var z = z0; z <= z1; z++)
            {
                for (var y = y0; y <= y1; y++)
                {
                    for (var x = x0; x <= x1; x++)
                        action((z * _ny + y) * _nx + x, t);
                }
            }
        }
    }

    private (int X, int Y, int Z) CellOf(double x, double y, double z) =>
        (Math.Clamp((int)Math.Floor((x - _minX) / _cell), 0, _nx - 1),
         Math.Clamp((int)Math.Floor((y - _minY) / _cell), 0, _ny - 1),
         Math.Clamp((int)Math.Floor((z - _minZ) / _cell), 0, _nz - 1));

    /// <summary>
    /// The closest point on any triangle to (x, y, z): its triangle, barycentric weights of corners
    /// a, b, c, and the distance in cm.
    /// </summary>
    public (int Triangle, double W0, double W1, double W2, double Distance) Closest(double x, double y, double z)
    {
        var (cx, cy, cz) = CellOf(x, y, z);
        // The shell bound below holds only for a point inside the grid; outside it, search every shell.
        var inside = x >= _minX && y >= _minY && z >= _minZ
            && x < _minX + _nx * _cell && y < _minY + _ny * _cell && z < _minZ + _nz * _cell;
        var maxShell = Math.Max(Math.Max(Math.Max(cx, _nx - 1 - cx), Math.Max(cy, _ny - 1 - cy)), Math.Max(cz, _nz - 1 - cz));

        var best = double.MaxValue;
        int bestT = -1;
        double b0 = 0, b1 = 0, b2 = 0;
        for (var r = 0; r <= maxShell; r++)
        {
            int z0 = Math.Max(0, cz - r), z1 = Math.Min(_nz - 1, cz + r);
            int y0 = Math.Max(0, cy - r), y1 = Math.Min(_ny - 1, cy + r);
            int x0 = Math.Max(0, cx - r), x1 = Math.Min(_nx - 1, cx + r);
            for (var gz = z0; gz <= z1; gz++)
            {
                for (var gy = y0; gy <= y1; gy++)
                {
                    var onShellYZ = Math.Abs(gz - cz) == r || Math.Abs(gy - cy) == r;
                    for (var gx = x0; gx <= x1; gx++)
                    {
                        // Only the shell's surface: inner cells were visited at smaller r.
                        if (!onShellYZ && Math.Abs(gx - cx) != r)
                        {
                            gx = Math.Max(gx, cx + r - 1);
                            continue;
                        }
                        var c = (gz * _ny + gy) * _nx + gx;
                        for (var i = _cellStart[c]; i < _cellStart[c + 1]; i++)
                        {
                            var t = _cellTriangles[i];
                            var d = ClosestOnTriangle(t, x, y, z, out var w0, out var w1, out var w2);
                            if (d < best || (d == best && t < bestT))
                            {
                                best = d;
                                bestT = t;
                                b0 = w0;
                                b1 = w1;
                                b2 = w2;
                            }
                        }
                    }
                }
            }
            // Every unvisited cell is more than r cells away along some axis, so farther than r · cell.
            if (inside && bestT >= 0 && best <= (double)r * _cell * ((double)r * _cell))
                break;
        }
        return (bestT, b0, b1, b2, Math.Sqrt(best));
    }

    /// <summary>
    /// The barycentric change (of corners 1 and 2) per 3D vector <c>(wx, wy, wz)</c> moved on
    /// triangle <paramref name="t"/>'s plane: the vector projected into the plane and expressed in
    /// the triangle's edges. The derivative of a closest-point projection inside the triangle,
    /// continued as the plane's own over its edges and corners (where the true projection stops
    /// moving: a fold). False for a degenerate triangle.
    /// </summary>
    internal bool PlaneWeights(int t, double wx, double wy, double wz, out double c1, out double c2)
    {
        var o = 9 * t;
        double abx = _p[o + 3] - _p[o], aby = _p[o + 4] - _p[o + 1], abz = _p[o + 5] - _p[o + 2];
        double acx = _p[o + 6] - _p[o], acy = _p[o + 7] - _p[o + 1], acz = _p[o + 8] - _p[o + 2];
        double g11 = abx * abx + aby * aby + abz * abz, g12 = abx * acx + aby * acy + abz * acz, g22 = acx * acx + acy * acy + acz * acz;
        var det = g11 * g22 - g12 * g12;
        c1 = c2 = 0;
        if (!(det > 1e-12 * g11 * g22))
            return false;
        double r1 = abx * wx + aby * wy + abz * wz, r2 = acx * wx + acy * wy + acz * wz;
        c1 = (g22 * r1 - g12 * r2) / det;
        c2 = (g11 * r2 - g12 * r1) / det;
        return true;
    }

    /// <summary>
    /// Squared distance from p to triangle t and the closest point's barycentric weights
    /// (Ericson, Real-Time Collision Detection 5.1.5): exact, including edges and corners.
    /// </summary>
    internal double ClosestOnTriangle(int t, double px, double py, double pz, out double w0, out double w1, out double w2)
    {
        var o = 9 * t;
        double ax = _p[o], ay = _p[o + 1], az = _p[o + 2];
        double abx = _p[o + 3] - ax, aby = _p[o + 4] - ay, abz = _p[o + 5] - az;
        double acx = _p[o + 6] - ax, acy = _p[o + 7] - ay, acz = _p[o + 8] - az;
        double apx = px - ax, apy = py - ay, apz = pz - az;
        var d1 = abx * apx + aby * apy + abz * apz;
        var d2 = acx * apx + acy * apy + acz * apz;
        if (d1 <= 0 && d2 <= 0)
            return Done(1, 0, 0, out w0, out w1, out w2);

        double bpx = apx - abx, bpy = apy - aby, bpz = apz - abz;
        var d3 = abx * bpx + aby * bpy + abz * bpz;
        var d4 = acx * bpx + acy * bpy + acz * bpz;
        if (d3 >= 0 && d4 <= d3)
            return Done(0, 1, 0, out w0, out w1, out w2);

        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            var s = d1 / (d1 - d3);
            return Done(1 - s, s, 0, out w0, out w1, out w2);
        }

        double cpx = apx - acx, cpy = apy - acy, cpz = apz - acz;
        var d5 = abx * cpx + aby * cpy + abz * cpz;
        var d6 = acx * cpx + acy * cpy + acz * cpz;
        if (d6 >= 0 && d5 <= d6)
            return Done(0, 0, 1, out w0, out w1, out w2);

        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
        {
            var s = d2 / (d2 - d6);
            return Done(1 - s, 0, s, out w0, out w1, out w2);
        }

        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
        {
            var s = (d4 - d3) / (d4 - d3 + (d5 - d6));
            return Done(0, 1 - s, s, out w0, out w1, out w2);
        }

        var denom = 1 / (va + vb + vc);
        var v = vb * denom;
        var w = vc * denom;
        return Done(1 - v - w, v, w, out w0, out w1, out w2);

        double Done(double a, double b, double c, out double r0, out double r1, out double r2)
        {
            r0 = a;
            r1 = b;
            r2 = c;
            double qx = a * ax + b * (ax + abx) + c * (ax + acx) - px;
            double qy = a * ay + b * (ay + aby) + c * (ay + acy) - py;
            double qz = a * az + b * (az + abz) + c * (az + acz) - pz;
            return qx * qx + qy * qy + qz * qz;
        }
    }
}
