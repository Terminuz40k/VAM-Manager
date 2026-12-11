namespace VarManager.Textures.Converter;

/// <summary>How hop B found a G8-layout point (see <see cref="HopBLookup.Locate"/>).</summary>
public enum HopBHitKind
{
    /// <summary>No triangle within <see cref="HopBLookup.GapUv"/>: the texel gets no source.</summary>
    Miss,

    /// <summary>Inside a triangle (edges inclusive).</summary>
    Inside,

    /// <summary>In a gap between islands, within <see cref="HopBLookup.GapUv"/> of a triangle: its closest point is used.</summary>
    Near,

    /// <summary>
    /// Beyond the gap tolerance but within the caller's reach of a painted triangle: its closest point
    /// is used, as for <see cref="Near"/> (<see cref="HopBLookup.Reach"/>; eye surfaces only, T11-11).
    /// </summary>
    Reached,
}

/// <summary>Where hop B sends one G8-layout point.</summary>
/// <param name="Map">Index into <see cref="HopBLookup.Maps"/>, or −1 (a miss, or a surface the route doesn't paint).</param>
/// <param name="U">Target-layout u, as the target UV set stores it (a UDIM layout keeps its offset); NaN on a miss.</param>
/// <param name="V">Target-layout v; NaN on a miss.</param>
/// <param name="Graft">Index into <see cref="HopBLookup.Grafts"/>, or −1 for a figure triangle.</param>
/// <param name="Gap">For <see cref="HopBHitKind.Near"/>: the distance to the triangle in UV units.</param>
public readonly record struct HopBHit(HopBHitKind Kind, int Triangle, sbyte Map, float U, float V, sbyte Graft, double Gap);

/// <summary>
/// Hop B's inverse lookup (docs/phase2/SPEC.md 15.4): the triangles of the G8 mesh (and of the
/// route's graft) laid out in the G8 base layout, each carrying the same corners' target-layout UVs.
/// For a point in the base layout it finds the triangle that covers it and interpolates the target
/// UVs with exact barycentrics.
/// </summary>
/// <remarks>
/// The prototype rasterized triangle ids into a 4096 image per UDIM tile, dilated 3 px, and then
/// computed exact barycentrics in the triangle the image named. Here a grid of triangle lists per
/// UDIM tile names candidate triangles and the point is tested against each exactly, so a point
/// near an edge always lands in the triangle that really holds it (at a target-layout seam the
/// image could pick the neighbour across the seam). A point in a gap between islands takes the
/// closest point of the nearest triangle within <see cref="GapUv"/>, 3 texels at 4096 as the
/// prototype's dilation, with clamped weights, so it never reads outside the target island.
/// Where triangles overlap in the base layout, a painted triangle beats an unpainted one (the G9
/// graft's ignored mouth cavity lies over painted skin in the base layout); among equals the one
/// that holds the point most firmly (largest smallest barycentric) wins, whether figure or graft;
/// the prototype let the graft win.
/// Every query is independent and ties go to the lower triangle index: the result doesn't
/// depend on thread timing.
/// </remarks>
public sealed class HopBLookup
{
    /// <summary>Gap tolerance: the prototype's 3 px dilation of a 4096 lookup image, in UV units.</summary>
    public const double GapUv = 3.0 / 4096;

    /// <summary>Barycentric slack for "inside": closes cracks along shared edges from rounding.</summary>
    private const double EdgeTolerance = 1e-9;

    /// <summary>Base-layout UDIM tiles the lookup accepts (1001 to 1010); G8's skin uses four.</summary>
    public const int MaxTiles = 10;

    /// <summary>Grid cells per UV unit per UDIM tile (16 texels of a 4096 tile per cell).</summary>
    private const int Cells = 256;

    private readonly double[] _base;   // 6 per triangle: base-layout u, v of the corners, tile offset removed
    private readonly float[] _target;  // 6 per triangle: target-layout u, v as stored
    private readonly sbyte[] _map;
    private readonly sbyte[] _graft;
    private readonly int[] _tile;
    private readonly int _tiles;
    private readonly int[] _cellStart;
    private readonly int[] _cellTriangles;
    private readonly Dictionary<string, int> _sourceMapTile;

    /// <param name="routeId">The hop B route (g81, g9).</param>
    /// <param name="sourceRouteId">The hop A route whose output this lookup reads (g3).</param>
    /// <param name="maps">Target map names; <paramref name="map"/> indexes into it.</param>
    /// <param name="grafts">Graft names; <paramref name="graft"/> indexes into it.</param>
    /// <param name="baseUv">6 per triangle: corner u, v in the base layout, UDIM offset included.</param>
    /// <param name="targetUv">6 per triangle: corner u, v in the target layout, as stored.</param>
    /// <param name="map">Per triangle: target map, or −1 for a surface the route doesn't paint.</param>
    /// <param name="graft">Per triangle: graft index, or −1 for a figure triangle.</param>
    /// <param name="sourceMapTile">Hop A map name → base-layout UDIM tile index (0 = 1001).</param>
    public HopBLookup(string routeId, string sourceRouteId, IReadOnlyList<string> maps, IReadOnlyList<string> grafts,
        double[] baseUv, float[] targetUv, sbyte[] map, sbyte[] graft, IReadOnlyDictionary<string, int> sourceMapTile)
    {
        var n = map.Length;
        if (baseUv.Length != 6 * n || targetUv.Length != 6 * n || graft.Length != n)
            throw new ArgumentException("Every per-triangle array must match the triangle count.");
        if (maps.Count > sbyte.MaxValue || grafts.Count > sbyte.MaxValue)
            throw new ArgumentException("At most 127 target maps and 127 grafts.");
        foreach (var value in baseUv)
        {
            if (!double.IsFinite(value))
                throw new InvalidDataException($"Route {routeId}: a base-layout UV is not a finite number.");
        }
        foreach (var value in targetUv)
        {
            if (!float.IsFinite(value))
                throw new InvalidDataException($"Route {routeId}: a target-layout UV is not a finite number.");
        }
        for (var t = 0; t < n; t++)
        {
            if (map[t] < -1 || map[t] >= maps.Count || graft[t] < -1 || graft[t] >= grafts.Count)
                throw new ArgumentException($"Triangle {t} names a map or graft that doesn't exist.");
        }
        foreach (var (name, tile) in sourceMapTile)
        {
            if (tile is < 0 or >= MaxTiles)
                throw new ArgumentException($"Source map {name} is in UDIM tile {1001 + tile}; hop B reads tiles 1001 to {1000 + MaxTiles}.", nameof(sourceMapTile));
        }
        RouteId = routeId;
        SourceRouteId = sourceRouteId;
        Maps = maps;
        Grafts = grafts;
        _map = map;
        _graft = graft;
        _target = targetUv;
        _sourceMapTile = new Dictionary<string, int>(sourceMapTile, StringComparer.OrdinalIgnoreCase);

        // Each triangle belongs to the UDIM tile of its centroid; its corners are stored relative to it.
        _tile = new int[n];
        _base = new double[6 * n];
        for (var t = 0; t < n; t++)
        {
            var tile = (int)Math.Floor((baseUv[6 * t] + baseUv[6 * t + 2] + baseUv[6 * t + 4]) / 3);
            if (tile is < 0 or >= MaxTiles)
                throw new InvalidDataException($"Route {routeId}: triangle {t} lies outside UDIM tiles 1001 to {1000 + MaxTiles} in the base layout.");
            _tile[t] = tile;
            for (var k = 0; k < 3; k++)
            {
                _base[6 * t + 2 * k] = baseUv[6 * t + 2 * k] - tile;
                _base[6 * t + 2 * k + 1] = baseUv[6 * t + 2 * k + 1];
            }
        }
        _tiles = n == 0 ? 0 : _tile.Max() + 1;

        // Triangle lists per cell (CSR), each triangle's bounding box grown by the gap tolerance so
        // that every triangle within reach of a point is listed in the point's own cell.
        var count = new int[_tiles * Cells * Cells + 1];
        ForEachCell((c, _) => count[c + 1]++);
        for (var c = 1; c < count.Length; c++)
            count[c] += count[c - 1];
        _cellStart = (int[])count.Clone();
        _cellTriangles = new int[count[^1]];
        var fill = (int[])count.Clone();
        ForEachCell((c, t) => _cellTriangles[fill[c]++] = t);
    }

    public string RouteId { get; }

    public string SourceRouteId { get; }

    /// <summary>Target map names (the route's maps: face, head, body, … for G8.1; head, body, arms, legs for G9).</summary>
    public IReadOnlyList<string> Maps { get; }

    public IReadOnlyList<string> Grafts { get; }

    public int TriangleCount => _map.Length;

    /// <summary>6 per triangle: the corners' target-layout u, v as stored (the source islands of T11-4 padding).</summary>
    internal ReadOnlySpan<float> TargetUvs => _target;

    /// <summary>Per triangle: the target map, or −1 for a surface the route doesn't paint.</summary>
    internal ReadOnlySpan<sbyte> TriangleMaps => _map;

    /// <summary>Number of base-layout UDIM tiles that hold triangles (tile index 0 = 1001).</summary>
    public int TileCount => _tiles;

    /// <summary>Triangles per base-layout UDIM tile index.</summary>
    public int TrianglesInTile(int tile) => _tile.Count(t => t == tile);

    /// <summary>The base-layout UDIM tile index (0 = 1001) that hop A's map <paramref name="sourceMap"/> lies in, or −1.</summary>
    public int SourceMapTile(string sourceMap) => _sourceMapTile.TryGetValue(sourceMap, out var tile) ? tile : -1;

    /// <summary>
    /// Triangle <paramref name="t"/>'s derivative of target UVs by base UVs (target edges times the
    /// inverse of the base edges), row-major; false for a triangle degenerate in the base layout.
    /// </summary>
    public bool Derivative(int t, out double j00, out double j01, out double j10, out double j11)
    {
        j00 = j01 = j10 = j11 = 0;
        if ((uint)t >= (uint)_map.Length)
            return false;
        var o = 6 * t;
        double du1 = _base[o + 2] - _base[o], dv1 = _base[o + 3] - _base[o + 1], du2 = _base[o + 4] - _base[o], dv2 = _base[o + 5] - _base[o + 1];
        double su1 = (double)_target[o + 2] - _target[o], sv1 = (double)_target[o + 3] - _target[o + 1];
        double su2 = (double)_target[o + 4] - _target[o], sv2 = (double)_target[o + 5] - _target[o + 1];
        var det = du1 * dv2 - du2 * dv1;
        if (Math.Abs(det) < 1e-14)
            return false;
        j00 = (su1 * dv2 - su2 * dv1) / det;
        j10 = (sv1 * dv2 - sv2 * dv1) / det;
        j01 = (su2 * du1 - su1 * du2) / det;
        j11 = (sv2 * du1 - sv1 * du2) / det;
        return true;
    }

    /// <summary>
    /// The target location of base-layout point (<paramref name="u"/>, <paramref name="v"/>) in UDIM
    /// tile index <paramref name="tile"/>, where u is relative to the tile (0..1). The tile is given
    /// explicitly, so u = 1 on a tile's right edge stays in that tile.
    /// </summary>
    public HopBHit Locate(int tile, double u, double v)
    {
        if ((uint)tile >= (uint)_tiles || double.IsNaN(u) || double.IsNaN(v)
            || u < -GapUv || u > 1 + GapUv || v < -GapUv || v > 1 + GapUv)
            return new HopBHit(HopBHitKind.Miss, -1, -1, float.NaN, float.NaN, -1, 0);
        var cx = Math.Clamp((int)Math.Floor(u * Cells), 0, Cells - 1);
        var cy = Math.Clamp((int)Math.Floor(v * Cells), 0, Cells - 1);
        var c = (tile * Cells + cy) * Cells + cx;

        int inside = -1, near = -1;
        var insidePainted = false;
        double insideScore = double.MinValue, nearDistance = double.MaxValue;
        double i0 = 0, i1 = 0, i2 = 0, n0 = 0, n1 = 0, n2 = 0;
        for (var k = _cellStart[c]; k < _cellStart[c + 1]; k++)
        {
            var t = _cellTriangles[k];
            if (!Barycentric(t, u, v, out var w0, out var w1, out var w2))
                continue;
            var score = Math.Min(w0, Math.Min(w1, w2));
            if (score >= -EdgeTolerance)
            {
                // A painted triangle beats an unpainted one that overlaps it in the base layout; then
                // the triangle that holds the point most firmly; on a shared edge the lower index.
                var painted = _map[t] >= 0;
                if (inside < 0 || (painted && !insidePainted)
                    || (painted == insidePainted && (score > insideScore || (score == insideScore && t < inside))))
                {
                    insideScore = score;
                    inside = t;
                    insidePainted = painted;
                    (i0, i1, i2) = (w0, w1, w2);
                }
                continue;
            }
            if (inside >= 0)
                continue;
            var d = ClosestPoint(t, u, v, out var c0, out var c1, out var c2);
            if (d < nearDistance || (d == nearDistance && t < near))
            {
                nearDistance = d;
                near = t;
                (n0, n1, n2) = (c0, c1, c2);
            }
        }

        if (inside >= 0)
            return Hit(HopBHitKind.Inside, inside, i0, i1, i2, 0);
        if (near >= 0 && nearDistance <= GapUv)
            return Hit(HopBHitKind.Near, near, n0, n1, n2, nearDistance);
        return new HopBHit(HopBHitKind.Miss, -1, -1, float.NaN, float.NaN, -1, 0);
    }

    /// <summary>
    /// For a point <see cref="Locate"/> misses: the closest point of the nearest painted triangle in
    /// the same UDIM tile within <paramref name="reachUv"/> (weights clamped, as for a gap), so a
    /// surface that reaches further in the source's base layout than the route's mesh does reads the
    /// edge of the surface it borders, never past it (T11-11: G2F's iris and pupil discs are larger in
    /// the G3 kit's layout than G8's own, which leaves rings between them that no G8 triangle covers;
    /// continuing a triangle past its edge instead ran the pupil out into the iris). A miss when no
    /// painted triangle is within reach. Ties go to the lower triangle index.
    /// </summary>
    public HopBHit Reach(int tile, double u, double v, double reachUv)
    {
        var miss = new HopBHit(HopBHitKind.Miss, -1, -1, float.NaN, float.NaN, -1, 0);
        if ((uint)tile >= (uint)_tiles || !double.IsFinite(u) || !double.IsFinite(v) || !(reachUv > 0))
            return miss;
        var cx = (int)Math.Floor(u * Cells);
        var cy = (int)Math.Floor(v * Cells);
        var rings = (int)Math.Ceiling(reachUv * Cells) + 1;
        int best = -1;
        var bestDistance = double.MaxValue;
        double w0 = 0, w1 = 0, w2 = 0;
        for (var r = 0; r <= rings; r++)
        {
            // Every triangle within (r − 1) cells of the point's cell has been seen: stop once that
            // is further than the best so far.
            if (best >= 0 && (r - 1.0) / Cells > bestDistance)
                break;
            for (var y = cy - r; y <= cy + r; y++)
            {
                if (y is < 0 or >= Cells)
                    continue;
                var edgeRow = y == cy - r || y == cy + r;
                for (var x = cx - r; x <= cx + r; x += edgeRow ? 1 : 2 * r)
                {
                    if (x is >= 0 and < Cells)
                    {
                        var c = (tile * Cells + y) * Cells + x;
                        for (var k = _cellStart[c]; k < _cellStart[c + 1]; k++)
                        {
                            var t = _cellTriangles[k];
                            if (_map[t] < 0)
                                continue;
                            var d = ClosestPoint(t, u, v, out var c0, out var c1, out var c2);
                            if (d < bestDistance || (d == bestDistance && t < best))
                            {
                                bestDistance = d;
                                best = t;
                                (w0, w1, w2) = (c0, c1, c2);
                            }
                        }
                    }
                    if (r == 0)
                        break;
                }
            }
        }
        if (best < 0 || bestDistance > reachUv)
            return miss;
        return Hit(HopBHitKind.Reached, best, w0, w1, w2, bestDistance);
    }

    private HopBHit Hit(HopBHitKind kind, int t, double w0, double w1, double w2, double gap)
    {
        var m = _map[t];
        if (m < 0)
            return new HopBHit(kind, t, -1, float.NaN, float.NaN, _graft[t], gap);
        var o = 6 * t;
        var tu = (float)(w0 * _target[o] + w1 * _target[o + 2] + w2 * _target[o + 4]);
        var tv = (float)(w0 * _target[o + 1] + w1 * _target[o + 3] + w2 * _target[o + 5]);
        return new HopBHit(kind, t, m, tu, tv, _graft[t], gap);
    }

    private bool Barycentric(int t, double u, double v, out double w0, out double w1, out double w2)
    {
        var o = 6 * t;
        double u0 = _base[o], v0 = _base[o + 1], u1 = _base[o + 2], v1 = _base[o + 3], u2 = _base[o + 4], v2 = _base[o + 5];
        var d = (v1 - v2) * (u0 - u2) + (u2 - u1) * (v0 - v2);
        if (Math.Abs(d) < 1e-18)
        {
            w0 = w1 = w2 = 0;
            return false;
        }
        w0 = ((v1 - v2) * (u - u2) + (u2 - u1) * (v - v2)) / d;
        w1 = ((v2 - v0) * (u - u2) + (u0 - u2) * (v - v2)) / d;
        w2 = 1 - w0 - w1;
        return true;
    }

    /// <summary>Distance from (u, v) to triangle t in the base layout and the closest point's weights (Ericson 5.1.5 in 2D).</summary>
    private double ClosestPoint(int t, double pu, double pv, out double w0, out double w1, out double w2)
    {
        var o = 6 * t;
        double au = _base[o], av = _base[o + 1];
        double abu = _base[o + 2] - au, abv = _base[o + 3] - av;
        double acu = _base[o + 4] - au, acv = _base[o + 5] - av;
        double apu = pu - au, apv = pv - av;
        var d1 = abu * apu + abv * apv;
        var d2 = acu * apu + acv * apv;
        if (d1 <= 0 && d2 <= 0)
            return Done(1, 0, 0, out w0, out w1, out w2);
        double bpu = apu - abu, bpv = apv - abv;
        var d3 = abu * bpu + abv * bpv;
        var d4 = acu * bpu + acv * bpv;
        if (d3 >= 0 && d4 <= d3)
            return Done(0, 1, 0, out w0, out w1, out w2);
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            var s = d1 / (d1 - d3);
            return Done(1 - s, s, 0, out w0, out w1, out w2);
        }
        double cpu = apu - acu, cpv = apv - acv;
        var d5 = abu * cpu + abv * cpv;
        var d6 = acu * cpu + acv * cpv;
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
        var bv = vb * denom;
        var bw = vc * denom;
        return Done(1 - bv - bw, bv, bw, out w0, out w1, out w2);

        double Done(double a, double b, double c, out double r0, out double r1, out double r2)
        {
            r0 = a;
            r1 = b;
            r2 = c;
            var qu = a * au + b * (au + abu) + c * (au + acu) - pu;
            var qv = a * av + b * (av + abv) + c * (av + acv) - pv;
            return Math.Sqrt(qu * qu + qv * qv);
        }
    }

    private void ForEachCell(Action<int, int> action)
    {
        for (var t = 0; t < _map.Length; t++)
        {
            double minU = double.MaxValue, minV = double.MaxValue, maxU = double.MinValue, maxV = double.MinValue;
            for (var k = 0; k < 3; k++)
            {
                minU = Math.Min(minU, _base[6 * t + 2 * k]);
                maxU = Math.Max(maxU, _base[6 * t + 2 * k]);
                minV = Math.Min(minV, _base[6 * t + 2 * k + 1]);
                maxV = Math.Max(maxV, _base[6 * t + 2 * k + 1]);
            }
            var x0 = Math.Clamp((int)Math.Floor((minU - GapUv) * Cells), 0, Cells - 1);
            var x1 = Math.Clamp((int)Math.Floor((maxU + GapUv) * Cells), 0, Cells - 1);
            var y0 = Math.Clamp((int)Math.Floor((minV - GapUv) * Cells), 0, Cells - 1);
            var y1 = Math.Clamp((int)Math.Floor((maxV + GapUv) * Cells), 0, Cells - 1);
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                    action((_tile[t] * Cells + y) * Cells + x, t);
            }
        }
    }
}
