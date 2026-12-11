using System.Diagnostics;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>
/// Hop A of the legacy skin converter (docs/phase2/SPEC.md 15.4): for every texel of a VaM target
/// tile, the source map and source-layout UV that show the same point of the G2F surface. A port of
/// the prototype's <c>convert.py</c> without the image sampling (that is T11-4).
/// </summary>
/// <remarks>
/// <list type="number">
/// <item>The tile's G2F <c>Base Female</c> triangles are rasterized (<see cref="UvTileMaps"/>, reused
/// from T2-3): each texel gets a triangle and barycentric weights.</item>
/// <item>A polygon no graft hides: the same weights interpolate the triangle's source-layout UVs; the
/// map comes from the polygon's material group in the tile table (15.5).</item>
/// <item>A polygon a graft hides: the weights give a 3D point on G2F, the closest point on any graft
/// triangle is found exactly (<see cref="GraftSurface"/>), and the graft's source UVs are interpolated
/// there; the map comes from the graft triangle's material group. The prototype took the best of the
/// 8 nearest centroids with a clamped plane projection; the exact search never misses a triangle.</item>
/// </list>
/// Every texel is computed on its own, so the output is the same whatever the thread timing.
/// </remarks>
public static class HopA
{
    /// <summary>Graft border vertices further than this from their figure vertex mean the kit doesn't fit this figure.</summary>
    public const double WeldLimitCm = 0.05;

    /// <summary>
    /// Builds the correspondence of <paramref name="tile"/> at <paramref name="resolution"/>.
    /// <paramref name="target"/> is the tile's rasterized UV maps (for example from a <see cref="UvMapCache"/>);
    /// when null they are built here. Throws <see cref="InvalidDataException"/> when the grafts
    /// don't fit the figure or the projection p99 is above <see cref="GraftProjectionStats.P99LimitCm"/>.
    /// </summary>
    public static TileCorrespondence Build(HopASource source, VamTile tile, int resolution, UvTileMaps? target = null, Action<string>? log = null)
    {
        if (!string.Equals(tile.Mesh, VamTile.FigureMesh, StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"Tile {tile.Name} is on the {tile.Mesh} mesh; hop A covers the figure tiles only (genitals: SPEC 15.9).");
        var watch = Stopwatch.StartNew();
        var figure = source.Figure;
        target ??= UvTileMapBuilder.Build(figure, source.Target.UvSet, tile, resolution);
        if (target.Resolution != resolution || !string.Equals(target.Tile, tile.Name, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"The UV maps are for {target.Tile} at {target.Resolution}, not {tile.Name} at {resolution}.", nameof(target));

        var tiles = source.Tiles;
        var maps = tiles.Maps.Select(m => m.Map).ToArray();
        var figureMap = figure.MaterialGroups.Select(g => MapIndex(tiles.MapForFigureGroup(g), maps)).ToArray();

        // Per tile triangle: its three corners' UVs in the source layout.
        var sourceUv = SourceTriangleUvs(source, target);

        var hidden = new bool[figure.PolygonCount];
        var grafts = source.Grafts;
        GraftSurface? surface = null;
        float[] graftUv = [];
        sbyte[] graftTriangleMap = [], graftTriangleGraft = [];
        if (grafts.Count > 0)
        {
            surface = GraftTriangles(source, maps, hidden, out graftUv, out graftTriangleMap, out graftTriangleGraft, log);
            log?.Invoke($"hop A {source.RouteId}: {grafts.Count} grafts, {surface?.TriangleCount ?? 0} graft triangles, {hidden.Count(h => h)} hidden G2F polygons");
        }

        var n = resolution * resolution;
        var map = new sbyte[n];
        var graft = new sbyte[n];
        var u = new float[n];
        var v = new float[n];
        var distance = new float[n];
        Array.Fill(map, (sbyte)-1);
        Array.Fill(graft, (sbyte)-1);
        Array.Fill(u, float.NaN);
        Array.Fill(v, float.NaN);
        Array.Fill(distance, float.NaN);
        var positions = target.TrianglePositions;
        // T11-6a: the exact derivative, solved per texel within its own triangles (see
        // TileCorrespondence.Jacobian). An ordinary polygon's is constant per tile triangle.
        var jacobian = new Half[4L * n];
        Array.Fill(jacobian, Half.NaN);
        var figureJ = FigureJacobians(target, sourceUv);
        var axes = FrameTransform.TriangleAxes(target);

        Parallel.For(0, resolution, y =>
        {
            for (var x = 0; x < resolution; x++)
            {
                var i = y * resolution + x;
                var t = target.Triangle[i];
                if (t < 0)
                    continue;
                target.Barycentric(t, (x + 0.5f) / resolution, 1f - (y + 0.5f) / resolution, out var w0, out var w1, out var w2);
                if (!hidden[target.TrianglePolygon[t]])
                {
                    var m = figureMap[target.TriangleSurface[t]];
                    if (m < 0)
                        continue;
                    var o = 6 * t;
                    map[i] = m;
                    u[i] = w0 * sourceUv[o] + w1 * sourceUv[o + 2] + w2 * sourceUv[o + 4];
                    v[i] = w0 * sourceUv[o + 1] + w1 * sourceUv[o + 3] + w2 * sourceUv[o + 5];
                    for (var k = 0; k < 4; k++)
                        jacobian[4L * i + k] = (Half)figureJ[4 * t + k];
                    continue;
                }

                // A table whose maps no graft group paints (the eye surfaces, T11-11): a texel on a hidden
                // polygon reads nothing. The grafts hide no eye surface, so none of the tile's texels do.
                if (surface is null)
                    continue;
                var q = 9 * t;
                double px = (double)w0 * positions[q] + (double)w1 * positions[q + 3] + (double)w2 * positions[q + 6];
                double py = (double)w0 * positions[q + 1] + (double)w1 * positions[q + 4] + (double)w2 * positions[q + 7];
                double pz = (double)w0 * positions[q + 2] + (double)w1 * positions[q + 5] + (double)w2 * positions[q + 8];
                var (g, b0, b1, b2, d) = surface!.Closest(px, py, pz);
                var go = 6 * g;
                map[i] = graftTriangleMap[g];
                graft[i] = graftTriangleGraft[g];
                u[i] = (float)(b0 * graftUv[go] + b1 * graftUv[go + 2] + b2 * graftUv[go + 4]);
                v[i] = (float)(b0 * graftUv[go + 1] + b1 * graftUv[go + 3] + b2 * graftUv[go + 5]);
                distance[i] = (float)d;
                // The projection's derivative: the target's 3D axes moved on the graft triangle's
                // plane, in its UVs (continued over its edges, where the true projection folds).
                var a = 9 * t;
                if (axes[a + 6] == 0 && axes[a + 7] == 0 && axes[a + 8] == 0)
                    continue;
                if (surface.PlaneWeights(g, axes[a], axes[a + 1], axes[a + 2], out var cu1, out var cu2)
                    && surface.PlaneWeights(g, axes[a + 3], axes[a + 4], axes[a + 5], out var cv1, out var cv2))
                {
                    double f1u = graftUv[go + 2] - graftUv[go], f1v = graftUv[go + 3] - graftUv[go + 1];
                    double f2u = graftUv[go + 4] - graftUv[go], f2v = graftUv[go + 5] - graftUv[go + 1];
                    jacobian[4L * i] = (Half)(f1u * cu1 + f2u * cu2);
                    jacobian[4L * i + 1] = (Half)(f1v * cu1 + f2v * cu2);
                    jacobian[4L * i + 2] = (Half)(f1u * cv1 + f2u * cv2);
                    jacobian[4L * i + 3] = (Half)(f1v * cv1 + f2v * cv2);
                }
            }
        });

        var unmapped = 0;
        var graftDistances = new List<float>();
        for (var i = 0; i < n; i++)
        {
            if (target.Triangle[i] >= 0 && map[i] < 0)
                unmapped++;
            if (!float.IsNaN(distance[i]))
                graftDistances.Add(distance[i]);
        }
        var stats = GraftProjectionStats.From(graftDistances.ToArray());
        log?.Invoke($"hop A {source.RouteId} {tile.Name} {resolution}: {stats}; {unmapped} unmapped texels; {watch.ElapsedMilliseconds} ms");
        if (stats.P99Cm > GraftProjectionStats.P99LimitCm)
            throw new InvalidDataException(
                $"Route {source.RouteId}, tile {tile.Name}: graft projection p99 is {stats.P99Cm:0.000} cm, over the {GraftProjectionStats.P99LimitCm} cm limit. The kit files are wrong or modified for this figure.");

        return new TileCorrespondence(source.RouteId, tile.Name, resolution, maps, map, u, v,
            grafts.Select(gr => gr.Name).ToArray(), graft, unmapped, stats, jacobian);
    }

    /// <summary>
    /// Per tile triangle, the derivative of its source UVs by its target UVs (source edges times the
    /// inverse of the target edges), as (∂u/∂u', ∂v/∂u', ∂u/∂v', ∂v/∂v'); NaN for a triangle
    /// degenerate in the target layout.
    /// </summary>
    internal static float[] FigureJacobians(UvTileMaps target, float[] sourceUv)
    {
        var result = new float[4 * target.TriangleCount];
        var uv = target.TriangleUv;
        for (var t = 0; t < target.TriangleCount; t++)
        {
            int o = 6 * t;
            double du1 = uv[o + 2] - uv[o], dv1 = uv[o + 3] - uv[o + 1], du2 = uv[o + 4] - uv[o], dv2 = uv[o + 5] - uv[o + 1];
            double su1 = sourceUv[o + 2] - sourceUv[o], sv1 = sourceUv[o + 3] - sourceUv[o + 1];
            double su2 = sourceUv[o + 4] - sourceUv[o], sv2 = sourceUv[o + 5] - sourceUv[o + 1];
            var det = du1 * dv2 - du2 * dv1;
            if (Math.Abs(det) < 1e-14)
            {
                result.AsSpan(4 * t, 4).Fill(float.NaN);
                continue;
            }
            result[4 * t] = (float)((su1 * dv2 - su2 * dv1) / det);
            result[4 * t + 1] = (float)((sv1 * dv2 - sv2 * dv1) / det);
            result[4 * t + 2] = (float)((su2 * du1 - su1 * du2) / det);
            result[4 * t + 3] = (float)((sv2 * du1 - sv1 * du2) / det);
        }
        return result;
    }

    private static sbyte MapIndex(string? map, string[] maps) =>
        map is null ? (sbyte)-1 : (sbyte)Array.FindIndex(maps, m => string.Equals(m, map, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The source-layout UVs of each tile triangle's corners. A tile triangle is fan triangle k of its
    /// polygon (corners 0, k+1, k+2, as <see cref="Daz.DsfGeometry.Triangulate"/> splits it), and a
    /// polygon's triangles are consecutive in the tile, so k is the offset from its first one. The
    /// base set's UVs are checked against the tile's own, so maps from another figure can't slip in.
    /// </summary>
    private static float[] SourceTriangleUvs(HopASource source, UvTileMaps target)
    {
        var figure = source.Figure;
        var baseCorners = source.Target.UvSet.CornerUvIndices(figure);
        var sourceSet = source.SourceUvSet;
        var sourceCorners = sourceSet.CornerUvIndices(figure);
        var baseSet = source.Target.UvSet;
        var result = new float[6 * target.TriangleCount];
        var first = -1;
        for (var t = 0; t < target.TriangleCount; t++)
        {
            var p = target.TrianglePolygon[t];
            if (t == 0 || target.TrianglePolygon[t - 1] != p)
                first = t;
            var k = t - first;
            var start = figure.PolygonStart[p];
            Span<int> corners = [start, start + k + 1, start + k + 2];
            for (var j = 0; j < 3; j++)
            {
                var c = corners[j];
                if (c >= figure.PolygonStart[p + 1]
                    || baseSet.U(baseCorners[c]) != target.TriangleUv[6 * t + 2 * j]
                    || baseSet.V(baseCorners[c]) != target.TriangleUv[6 * t + 2 * j + 1])
                    throw new InvalidDataException($"The tile's UV maps don't match {Path.GetFileName(source.Target.UvSetPath)} on {figure.Id}; rebuild them.");
                result[6 * t + 2 * j] = sourceSet.U(sourceCorners[c]);
                result[6 * t + 2 * j + 1] = sourceSet.V(sourceCorners[c]);
            }
        }
        return result;
    }

    /// <summary>
    /// All graft triangles with their source UVs, map and graft index; marks the figure polygons
    /// the grafts hide. Triangles of groups the tile table ignores take no part; null when that
    /// leaves none (a table that paints no graft group, such as the eye surfaces').
    /// </summary>
    private static GraftSurface? GraftTriangles(HopASource source, string[] maps, bool[] hidden,
        out float[] uvs, out sbyte[] triangleMap, out sbyte[] triangleGraft, Action<string>? log)
    {
        var figure = source.Figure;
        var tiles = source.Tiles;
        var positions = new List<double>();
        var uvList = new List<float>();
        var mapList = new List<sbyte>();
        var graftList = new List<sbyte>();
        for (var gi = 0; gi < source.Grafts.Count; gi++)
        {
            var files = source.Grafts[gi];
            var geometry = files.Geometry;
            var graft = geometry.Graft ?? throw new InvalidDataException($"{files.Name} is not a geograft (no graft section).");
            if (!graft.Fits(figure))
                throw new InvalidDataException(
                    $"{files.Name} is a graft for a figure with {graft.TargetVertexCount} vertices and {graft.TargetPolygonCount} polygons, not {figure.Id} ({figure.VertexCount}, {figure.PolygonCount}).");

            double weld = 0;
            for (var k = 0; k < graft.GraftVertices.Length; k++)
            {
                int a = graft.GraftVertices[k], b = graft.FigureVertices[k];
                double dx = geometry.Positions[3 * a] - figure.Positions[3 * b];
                double dy = geometry.Positions[3 * a + 1] - figure.Positions[3 * b + 1];
                double dz = geometry.Positions[3 * a + 2] - figure.Positions[3 * b + 2];
                weld = Math.Max(weld, Math.Sqrt(dx * dx + dy * dy + dz * dz));
            }
            if (weld > WeldLimitCm)
                throw new InvalidDataException($"{files.Name}: welded vertices are up to {weld:0.000} cm from the figure's; the kit doesn't fit this figure.");
            foreach (var p in graft.HiddenPolygons)
            {
                if ((uint)p >= (uint)hidden.Length)
                    throw new InvalidDataException($"{files.Name} hides polygon {p}; {figure.Id} has {figure.PolygonCount}.");
                hidden[p] = true;
            }

            var groupMap = new sbyte[geometry.MaterialGroups.Length];
            for (var m = 0; m < groupMap.Length; m++)
            {
                var name = geometry.MaterialGroups[m];
                var mapName = tiles.MapForGraftGroup(name);
                if (mapName is null && !tiles.IgnoredGraftGroups.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Route {tiles.RouteId}: graft {files.Name} has material group {name}, which the tile table neither maps nor ignores.");
                groupMap[m] = MapIndex(mapName, maps);
            }

            var cornerUv = files.UvSet.CornerUvIndices(geometry);
            var triangles = geometry.Triangulate();
            var used = 0;
            for (var t = 0; t < triangles.Count; t++)
            {
                var m = groupMap[geometry.MaterialGroup[triangles.Polygon[t]]];
                if (m < 0)
                    continue;
                for (var k = 0; k < 3; k++)
                {
                    var corner = triangles.Corners[3 * t + k];
                    var vertex = geometry.CornerVertices[corner];
                    positions.Add(geometry.Positions[3 * vertex]);
                    positions.Add(geometry.Positions[3 * vertex + 1]);
                    positions.Add(geometry.Positions[3 * vertex + 2]);
                    uvList.Add(files.UvSet.U(cornerUv[corner]));
                    uvList.Add(files.UvSet.V(cornerUv[corner]));
                }
                mapList.Add(m);
                graftList.Add((sbyte)gi);
                used++;
            }
            log?.Invoke($"  graft {files.Name}: {used} triangles, hides {graft.HiddenPolygons.Length} polygons, weld max {weld:0.0000} cm");
        }

        uvs = uvList.ToArray();
        triangleMap = mapList.ToArray();
        triangleGraft = graftList.ToArray();
        return positions.Count == 0 ? null : new GraftSurface(positions.ToArray());
    }
}
