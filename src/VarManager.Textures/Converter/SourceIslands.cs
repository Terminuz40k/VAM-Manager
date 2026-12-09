namespace VarManager.Textures.Converter;

/// <summary>
/// The islands of each source map of a route (docs/phase2/SPEC.md 15.8 step 1): every triangle of
/// the source layout that paints the map, from the figure (polygons no graft hides) and from the
/// grafts. Rasterized at the source image's size they give the mask the map is padded inside
/// before it is sampled, so gutter colour never bleeds in at source seams.
/// </summary>
/// <remarks>
/// UVs are kept as the source UV set stores them; a map in a UDIM tile (G8.1) is shifted back into
/// 0..1 by its <see cref="TileOffset"/>, the tile most of its triangles lie in. The same offset is
/// what <see cref="SkinConverter"/> subtracts from a correspondence's UVs before sampling.
/// </remarks>
public sealed class SourceIslands
{
    /// <summary>
    /// Bump when the triangles chosen for a route change for the same files: part of the cache key.
    /// 3 (T11-6a): hop A islands keep their triangles' 3D corners.
    /// </summary>
    public const int AlgorithmVersion = 3;

    private readonly float[][] _triangles;
    private readonly int[][]? _components;
    private readonly float[][]? _positions;

    /// <param name="components">
    /// Optional, per map: one island id per triangle, triangles joined through shared UV indices
    /// (corners that are the same UV of the same mesh). Without it, islands are joined through
    /// shared UV coordinates, which also joins two islands that only touch in the layout.
    /// </param>
    /// <param name="positions">
    /// Optional, per map: the 3D corners of each triangle (9 values per triangle, cm), so a bump
    /// map's relief can be measured on the surface where it was painted (<see cref="SurfacePoints"/>).
    /// </param>
    public SourceIslands(string routeId, IReadOnlyList<string> maps, float[][] triangles, int[][]? components = null, float[][]? positions = null)
    {
        if (positions is not null && (positions.Length != triangles.Length
            || positions.Where((p, m) => p.Length != triangles[m].Length / 6 * 9 || p.Any(v => !float.IsFinite(v))).Any()))
            throw new ArgumentException("9 finite position values per triangle.", nameof(positions));
        _positions = positions;
        if (components is not null && (components.Length != triangles.Length
            || components.Where((c, m) => c.Length != triangles[m].Length / 6).Any()))
            throw new ArgumentException("One island id per triangle.", nameof(components));
        _components = components;
        if (maps.Count != triangles.Length)
            throw new ArgumentException("One triangle list per map.", nameof(triangles));
        foreach (var list in triangles)
        {
            if (list.Length % 6 != 0)
                throw new ArgumentException("Each triangle list holds 6 values per triangle.", nameof(triangles));
            foreach (var value in list)
            {
                if (!float.IsFinite(value))
                    throw new InvalidDataException($"Route {routeId}: a source island UV is not a finite number.");
            }
        }
        RouteId = routeId;
        Maps = maps;
        _triangles = triangles;
        Offsets = triangles.Select(MostCommonTile).ToArray();
    }

    public string RouteId { get; }

    /// <summary>The route's source map names, in the order of its correspondences' maps.</summary>
    public IReadOnlyList<string> Maps { get; }

    private (int U, int V)[] Offsets { get; }

    /// <summary>6 values per triangle (u, v per corner) of map <paramref name="map"/>, as stored.</summary>
    public float[] Triangles(int map) => _triangles[map];

    /// <summary>9 values per triangle of map <paramref name="map"/> (its 3D corners, cm), or null when the islands weren't built with them.</summary>
    public float[]? Positions(int map) => _positions?[map];

    /// <summary>
    /// Per texel of a <paramref name="width"/> × <paramref name="height"/> image of map
    /// <paramref name="map"/>: the 3D point the texel centre shows and the triangle it lies in
    /// (<see cref="SurfacePointMap"/>). Null when the islands have no <see cref="Positions"/>.
    /// </summary>
    public SurfacePointMap? SurfacePoints(int map, int width, int height)
    {
        if (_positions?[map] is not { } positions)
            return null;
        var (tu, tv) = Offsets[map];
        var triangles = _triangles[map];
        var n = checked(width * height);
        float[] x = new float[n], y = new float[n], z = new float[n];
        // During the raster: −1 nothing, t a texel inside triangle t, −3 − t a texel on its edge
        // (where a neighbour shares it; the last one wins), −2 inside two triangles (an overlap).
        var triangle = new int[n];
        Array.Fill(triangle, -1);
        for (var t = 0; t < triangles.Length / 6; t++)
        {
            int o = 6 * t, q = 9 * t;
            var tri = t;
            TriangleRaster.Rasterize(triangles[o] - tu, triangles[o + 1] - tv, triangles[o + 2] - tu, triangles[o + 3] - tv,
                triangles[o + 4] - tu, triangles[o + 5] - tv, width, height, (xx, yy, w0, w1, w2) =>
                {
                    var i = yy * width + xx;
                    ref var at = ref triangle[i];
                    var inside = w0 > SurfacePointMap.EdgeWeight && w1 > SurfacePointMap.EdgeWeight && w2 > SurfacePointMap.EdgeWeight;
                    if (at == -2 || (!inside && at >= 0))
                        return;
                    if (inside && at >= 0 && at != tri)
                    {
                        at = -2;
                        return;
                    }
                    at = inside ? tri : -3 - tri;
                    x[i] = (float)(w0 * positions[q] + w1 * positions[q + 3] + w2 * positions[q + 6]);
                    y[i] = (float)(w0 * positions[q + 1] + w1 * positions[q + 4] + w2 * positions[q + 7]);
                    z[i] = (float)(w0 * positions[q + 2] + w1 * positions[q + 5] + w2 * positions[q + 8]);
                });
        }
        for (var i = 0; i < n; i++)
        {
            if (triangle[i] <= -3)
                triangle[i] = -3 - triangle[i];
        }
        return new SurfacePointMap(width, height, x, y, z, triangle, positions);
    }

    /// <summary>Per triangle of map <paramref name="map"/>: its island id, or null when the islands weren't built with them.</summary>
    public int[]? Components(int map) => _components?[map];

    /// <summary>The index of <paramref name="name"/> in <see cref="Maps"/>, or −1.</summary>
    public int IndexOf(string name)
    {
        for (var i = 0; i < Maps.Count; i++)
        {
            if (string.Equals(Maps[i], name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    /// <summary>The UDIM tile (integer u and v offset) a map's image covers: (0, 0) for a plain 0..1 layout.</summary>
    public (int U, int V) TileOffset(int map) => Offsets[map];

    /// <summary>
    /// The texels of a <paramref name="width"/> × <paramref name="height"/> image of map
    /// <paramref name="map"/> that its triangles cover, grown by <paramref name="dilate"/> texels
    /// (the prototype grew it by one, so the island edge keeps its own neighbours for the cubic).
    /// </summary>
    public bool[] Mask(int map, int width, int height, int dilate = 1)
    {
        var (tu, tv) = Offsets[map];
        var covered = TriangleRaster.Coverage(_triangles[map], width, height, tu, tv);
        return TriangleRaster.Dilate(covered, width, height, dilate);
    }

    /// <summary>
    /// Per texel of a <paramref name="width"/> × <paramref name="height"/> image of map
    /// <paramref name="map"/>: which UV island covers it (<see cref="Components"/>, or triangles
    /// joined through shared UV coordinates when there are none), −1 where none does and −2 where
    /// two islands meet on one texel. Two islands that touch in UV are separate surfaces, so a
    /// difference must never join them.
    /// </summary>
    public int[] Labels(int map, int width, int height)
    {
        var (tu, tv) = Offsets[map];
        var triangles = _triangles[map];
        var count = triangles.Length / 6;
        var components = _components?[map];
        var parent = new int[count];
        for (var t = 0; t < count; t++)
            parent[t] = t;
        int Find(int t)
        {
            while (parent[t] != t)
                t = parent[t] = parent[parent[t]];
            return t;
        }
        var corners = new Dictionary<(float, float), int>();
        for (var t = 0; t < count && components is null; t++)
        {
            for (var k = 0; k < 3; k++)
            {
                var key = (triangles[6 * t + 2 * k], triangles[6 * t + 2 * k + 1]);
                if (corners.TryGetValue(key, out var other))
                {
                    int a = Find(t), b = Find(other);
                    if (a != b)
                        parent[Math.Max(a, b)] = Math.Min(a, b);
                }
                else
                {
                    corners[key] = t;
                }
            }
        }
        var labels = new int[checked(width * height)];
        Array.Fill(labels, -1);
        for (var t = 0; t < count; t++)
        {
            var o = 6 * t;
            var label = components?[t] ?? Find(t);
            TriangleRaster.Rasterize(triangles[o] - tu, triangles[o + 1] - tv, triangles[o + 2] - tu, triangles[o + 3] - tv,
                triangles[o + 4] - tu, triangles[o + 5] - tv, width, height, (x, y, _, _, _) =>
                {
                    ref var at = ref labels[y * width + x];
                    at = at == -1 || at == label ? label : -2;
                });
        }
        return labels;
    }

    private static (int U, int V) MostCommonTile(float[] triangles)
    {
        var counts = new Dictionary<(int, int), int>();
        for (var o = 0; o + 5 < triangles.Length; o += 6)
        {
            var u = (int)Math.Floor(((double)triangles[o] + triangles[o + 2] + triangles[o + 4]) / 3);
            var v = (int)Math.Floor(((double)triangles[o + 1] + triangles[o + 3] + triangles[o + 5]) / 3);
            counts[(u, v)] = counts.GetValueOrDefault((u, v)) + 1;
        }
        // Ties go to the lowest tile, so the choice never depends on dictionary order.
        return counts.Count == 0 ? (0, 0) : counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key.Item2).ThenBy(kv => kv.Key.Item1).First().Key;
    }

    /// <summary>
    /// The islands of a hop A route: figure triangles in the source UV set by their group's map,
    /// except polygons a graft hides, plus every graft triangle by its group's map.
    /// </summary>
    public static SourceIslands Build(HopASource source)
    {
        var tiles = source.Tiles;
        var maps = tiles.Maps.Select(m => m.Map).ToArray();
        var lists = maps.Select(_ => new List<float>()).ToArray();
        var figure = source.Figure;
        var hidden = new bool[figure.PolygonCount];
        foreach (var graft in source.Grafts)
        {
            foreach (var p in graft.Geometry.Graft?.HiddenPolygons ?? [])
            {
                if ((uint)p < (uint)hidden.Length)
                    hidden[p] = true;
            }
        }

        var groupMap = figure.MaterialGroups.Select(g => Index(maps, tiles.MapForFigureGroup(g))).ToArray();
        var keys = maps.Select(_ => new List<long>()).ToArray();
        var positions = maps.Select(_ => new List<float>()).ToArray();
        Add(figure, source.SourceUvSet, p => hidden[p] ? -1 : groupMap[figure.MaterialGroup[p]], lists, keys, positions, 0);
        var mesh = 0;
        foreach (var graft in source.Grafts)
        {
            var geometry = graft.Geometry;
            var graftMap = geometry.MaterialGroups.Select(g => Index(maps, tiles.MapForGraftGroup(g))).ToArray();
            Add(geometry, graft.UvSet, p => graftMap[geometry.MaterialGroup[p]], lists, keys, positions, ++mesh);
        }
        return new SourceIslands(source.RouteId, maps, lists.Select(l => l.ToArray()).ToArray(), keys.Select(Components).ToArray(),
            positions.Select(l => l.ToArray()).ToArray());
    }

    /// <summary>The islands of a hop B route: hop B's lookup triangles in the target layout, by map.</summary>
    public static SourceIslands Build(HopBSource source, Action<string>? log = null)
    {
        var lookup = source.Lookup(log);
        var lists = lookup.Maps.Select(_ => new List<float>()).ToArray();
        var uvs = lookup.TargetUvs;
        var map = lookup.TriangleMaps;
        for (var t = 0; t < map.Length; t++)
        {
            if (map[t] < 0)
                continue;
            for (var k = 0; k < 6; k++)
                lists[map[t]].Add(uvs[6 * t + k]);
        }
        return new SourceIslands(source.RouteId, lookup.Maps, lists.Select(l => l.ToArray()).ToArray());
    }

    private static int Index(string[] maps, string? name) =>
        name is null ? -1 : Array.FindIndex(maps, m => string.Equals(m, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Island ids for triangles given by 3 corner keys each (mesh and UV index): triangles that share
    /// a corner key are one island. Ids are the lowest triangle index of the island.
    /// </summary>
    private static int[] Components(List<long> keys)
    {
        var count = keys.Count / 3;
        var parent = new int[count];
        for (var t = 0; t < count; t++)
            parent[t] = t;
        int Find(int t)
        {
            while (parent[t] != t)
                t = parent[t] = parent[parent[t]];
            return t;
        }
        var first = new Dictionary<long, int>();
        for (var t = 0; t < count; t++)
        {
            for (var k = 0; k < 3; k++)
            {
                if (first.TryGetValue(keys[3 * t + k], out var other))
                {
                    int a = Find(t), b = Find(other);
                    if (a != b)
                        parent[Math.Max(a, b)] = Math.Min(a, b);
                }
                else
                {
                    first[keys[3 * t + k]] = t;
                }
            }
        }
        var ids = new int[count];
        for (var t = 0; t < count; t++)
            ids[t] = Find(t);
        return ids;
    }

    private static void Add(Daz.DsfGeometry geometry, Daz.DsfUvSet set, Func<int, int> mapOf, List<float>[] lists, List<long>[] keys, List<float>[] positions, int mesh)
    {
        var corners = set.CornerUvIndices(geometry);
        var triangles = geometry.Triangulate();
        for (var t = 0; t < triangles.Count; t++)
        {
            var m = mapOf(triangles.Polygon[t]);
            if (m < 0)
                continue;
            for (var k = 0; k < 3; k++)
            {
                var uv = corners[triangles.Corners[3 * t + k]];
                lists[m].Add(set.U(uv));
                lists[m].Add(set.V(uv));
                keys[m].Add(((long)mesh << 32) | (uint)uv);
                var vertex = geometry.CornerVertices[triangles.Corners[3 * t + k]];
                positions[m].Add((float)geometry.Positions[3 * vertex]);
                positions[m].Add((float)geometry.Positions[3 * vertex + 1]);
                positions[m].Add((float)geometry.Positions[3 * vertex + 2]);
            }
        }
    }
}

/// <summary>
/// The surface points of one source map's layout (<see cref="SourceIslands.SurfacePoints"/>): per
/// texel the 3D point (cm) its centre shows and the triangle it lies in, or −1 where no triangle
/// covers it and −2 where two triangles do (the layout overlaps itself there, as a mirrored half
/// can, so the texel shows two surfaces and its point is unknown). Three float planes and one int
/// plane at the image's size.
/// </summary>
public sealed class SurfacePointMap
{
    /// <summary>A texel counts as inside a triangle when every barycentric weight is above this (an edge texel is shared, never an overlap).</summary>
    public const double EdgeWeight = 1e-3;

    private readonly float[] _corners;

    internal SurfacePointMap(int width, int height, float[] x, float[] y, float[] z, int[] triangle, float[] corners)
    {
        Width = width;
        Height = height;
        X = x;
        Y = y;
        Z = z;
        Triangle = triangle;
        _corners = corners;
    }

    public int Width { get; }

    public int Height { get; }

    public float[] X { get; }

    public float[] Y { get; }

    public float[] Z { get; }

    /// <summary>Per texel: the triangle, −1 none, −2 overlapped.</summary>
    public int[] Triangle { get; }

    /// <summary>The unit normal of triangle <paramref name="t"/>; false when it is degenerate.</summary>
    public bool Normal(int t, out double nx, out double ny, out double nz)
    {
        var q = 9 * t;
        var p = _corners;
        double e1x = p[q + 3] - p[q], e1y = p[q + 4] - p[q + 1], e1z = p[q + 5] - p[q + 2];
        double e2x = p[q + 6] - p[q], e2y = p[q + 7] - p[q + 1], e2z = p[q + 8] - p[q + 2];
        nx = e1y * e2z - e1z * e2y;
        ny = e1z * e2x - e1x * e2z;
        nz = e1x * e2y - e1y * e2x;
        var l = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (!(l > 1e-12))
            return false;
        (nx, ny, nz) = (nx / l, ny / l, nz / l);
        return true;
    }

    /// <summary>The overlapped texels (<see cref="Triangle"/> −2), grown by <paramref name="grow"/> texels.</summary>
    public bool[] Overlapped(int grow) =>
        TriangleRaster.Dilate(Triangle.Select(t => t == -2).ToArray(), Width, Height, grow);
}
