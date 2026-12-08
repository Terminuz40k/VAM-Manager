using System.Diagnostics;
using VarManager.Textures.Daz;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>
/// Hop B of the legacy skin converter (docs/phase2/SPEC.md 15.4): G8.1 and G9 skins go through the
/// G8 mesh. Hop A (the <c>g3</c> route) gives every VaM texel a point in the G8 base layout; hop B
/// carries that point to the same surface point in the G8.1 layout (same mesh, other UV set) or the
/// G9 kit's layout (plus one graft). A port of the prototype's <c>chain_g8.py</c> without the
/// image sampling (that is T11-4).
/// </summary>
/// <remarks>
/// <see cref="Compose"/> rewrites hop A's per-texel map and UVs into the target layout, so the
/// result is one <see cref="TileCorrespondence"/> per VaM tile and the source skin is sampled once.
/// </remarks>
public static class HopB
{
    /// <summary>
    /// The correspondence of <paramref name="tile"/> for a hop B route: hop A on the <c>g3</c> route,
    /// then <see cref="Compose"/>. <see cref="CorrespondenceCache"/> does the same with both hops cached.
    /// </summary>
    public static TileCorrespondence Build(HopBSource source, VamTile tile, int resolution, UvTileMaps? target = null, Action<string>? log = null) =>
        Compose(HopA.Build(source.HopA, tile, resolution, target, log), source.Lookup(log), log);

    /// <summary>
    /// Hop B applied to every texel of <paramref name="hopA"/>: the hop A map names the G8 UDIM tile
    /// (SPEC 15.4 step 4: head 1001, body 1002, legs 1003, arms 1004, from the hop A route's tile
    /// table), its u, v are the point in that tile, and <see cref="HopBLookup.Locate"/> gives the
    /// target map and UVs. Graft indices: hop A's grafts first, then hop B's; a texel on a hop B
    /// graft is marked with it (hop B's graft borders are the new seams to review), otherwise it
    /// keeps hop A's. Texels hop B can't place join <see cref="TileCorrespondence.UnmappedTexels"/>.
    /// </summary>
    public static TileCorrespondence Compose(TileCorrespondence hopA, HopBLookup lookup, Action<string>? log = null)
    {
        if (!string.Equals(hopA.RouteId, lookup.SourceRouteId, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Hop B of route {lookup.RouteId} reads the {lookup.SourceRouteId} route's correspondence, not {hopA.RouteId}.", nameof(hopA));
        var watch = Stopwatch.StartNew();
        var tileOf = hopA.Maps.Select(m => lookup.SourceMapTile(m)).ToArray();
        for (var m = 0; m < tileOf.Length; m++)
        {
            if (tileOf[m] < 0)
                throw new InvalidDataException($"Hop A map {hopA.Maps[m]} has no UDIM tile in the {hopA.RouteId} tile table; hop B can't place it.");
        }

        var n = hopA.TexelCount;
        var res = hopA.Resolution;
        var map = new sbyte[n];
        var graft = new sbyte[n];
        var u = new float[n];
        var v = new float[n];
        Array.Fill(map, (sbyte)-1);
        Array.Fill(u, float.NaN);
        Array.Fill(v, float.NaN);
        var graftOffset = hopA.Grafts.Count;
        if (graftOffset + lookup.Grafts.Count > sbyte.MaxValue)
            throw new InvalidDataException("Too many grafts for one correspondence.");

        var rowInside = new int[res];
        var rowNear = new int[res];
        var rowMiss = new int[res];
        var rowUnpainted = new int[res];
        var rowGap = new double[res];
        Parallel.For(0, res, y =>
        {
            for (int i = y * res, end = i + res; i < end; i++)
            {
                graft[i] = hopA.Graft[i];
                var m = hopA.Map[i];
                if (m < 0)
                    continue;
                var hit = lookup.Locate(tileOf[m], hopA.U[i], hopA.V[i]);
                switch (hit.Kind)
                {
                    case HopBHitKind.Miss:
                        rowMiss[y]++;
                        continue;
                    case HopBHitKind.Near:
                        rowNear[y]++;
                        rowGap[y] = Math.Max(rowGap[y], hit.Gap);
                        break;
                    default:
                        rowInside[y]++;
                        break;
                }
                if (hit.Graft >= 0)
                    graft[i] = (sbyte)(graftOffset + hit.Graft);
                if (hit.Map < 0)
                {
                    rowUnpainted[y]++;
                    continue;
                }
                map[i] = hit.Map;
                u[i] = hit.U;
                v[i] = hit.V;
            }
        });

        int missed = rowMiss.Sum(), unpainted = rowUnpainted.Sum();
        var mapped = rowInside.Sum() + rowNear.Sum() + missed;
        log?.Invoke($"hop B {lookup.RouteId} {hopA.Tile} {res}: {mapped} texels from hop A, {rowInside.Sum()} inside a triangle, "
            + $"{rowNear.Sum()} in a gap (max {rowGap.Max() * 4096:0.00} texels at 4096), {missed} without a source triangle "
            + $"({(mapped == 0 ? 0 : 100.0 * missed / mapped):0.0000} %), {unpainted} on unpainted surfaces; {watch.ElapsedMilliseconds} ms");
        return new TileCorrespondence(lookup.RouteId, hopA.Tile, res, lookup.Maps, map, u, v,
            hopA.Grafts.Concat(lookup.Grafts).ToArray(), graft, hopA.UnmappedTexels + missed + unpainted, hopA.Projection);
    }

    /// <summary>
    /// Hop B's inverse lookup for <paramref name="source"/> (SPEC 15.4 hop B steps 1–3). Taken: the
    /// figure triangles in the base-layout UDIM tiles hop A can reach, except polygons a graft hides;
    /// for a route with material groups (G9) only the groups its tile table lists. Then the graft
    /// triangles through the graft's base set (already in G8 layout, so no projection), except groups
    /// the table ignores. The target map is the group's map, or for a UDIM route (G8.1) the map of the
    /// target tile the triangle's centroid lies in.
    /// </summary>
    public static HopBLookup BuildLookup(HopBSource source, Action<string>? log = null)
    {
        var watch = Stopwatch.StartNew();
        var tiles = source.Tiles;
        var byGroup = tiles.Maps.Count > 0;
        var maps = byGroup ? tiles.Maps.Select(m => m.Map).ToArray() : tiles.Udim.Select(t => t.Map).ToArray();
        var sourceMapTile = source.HopA.Tiles.Udim.ToDictionary(t => t.Map, t => t.Tile - 1001, StringComparer.OrdinalIgnoreCase);
        var reachable = sourceMapTile.Values.ToHashSet();

        var figure = source.Figure;
        var hidden = new bool[figure.PolygonCount];
        var graftNames = new List<string>();
        foreach (var files in source.Grafts)
        {
            var graft = files.Geometry.Graft ?? throw new InvalidDataException($"{files.Name} is not a geograft (no graft section).");
            if (!graft.Fits(figure))
                throw new InvalidDataException(
                    $"{files.Name} is a graft for a figure with {graft.TargetVertexCount} vertices and {graft.TargetPolygonCount} polygons, not {figure.Id} ({figure.VertexCount}, {figure.PolygonCount}).");
            foreach (var p in graft.HiddenPolygons)
            {
                if ((uint)p >= (uint)hidden.Length)
                    throw new InvalidDataException($"{files.Name} hides polygon {p}; {figure.Id} has {figure.PolygonCount}.");
                hidden[p] = true;
            }
            graftNames.Add(files.Name);
        }

        var baseUv = new List<double>();
        var targetUv = new List<float>();
        var triMap = new List<sbyte>();
        var triGraft = new List<sbyte>();
        var skippedTiles = new SortedSet<int>();

        sbyte MapFor(string? name) => name is null ? (sbyte)-1 : (sbyte)Array.FindIndex(maps, m => string.Equals(m, name, StringComparison.OrdinalIgnoreCase));

        // A UDIM route: the map of the target tile the triangle's centroid lies in.
        sbyte TargetMap(float tu0, float tu1, float tu2)
        {
            var udim = 1001 + (int)Math.Floor(((double)tu0 + tu1 + tu2) / 3);
            if (tiles.IgnoredUdim.Contains(udim))
                return -1;
            var name = tiles.MapForUdim(udim);
            if (name is null)
            {
                skippedTiles.Add(udim);
                return -1;
            }
            return MapFor(name);
        }

        void AddTriangles(DsfGeometry geometry, DsfUvSet baseSet, DsfUvSet targetSet, Func<int, sbyte> groupMap, Func<int, bool> take, sbyte graftIndex)
        {
            var baseCorners = baseSet.CornerUvIndices(geometry);
            var targetCorners = targetSet.CornerUvIndices(geometry);
            var triangles = geometry.Triangulate();
            for (var t = 0; t < triangles.Count; t++)
            {
                var p = triangles.Polygon[t];
                if (!take(p))
                    continue;
                int c0 = triangles.Corners[3 * t], c1 = triangles.Corners[3 * t + 1], c2 = triangles.Corners[3 * t + 2];
                var baseTile = (int)Math.Floor(((double)baseSet.U(baseCorners[c0]) + baseSet.U(baseCorners[c1]) + baseSet.U(baseCorners[c2])) / 3);
                if (!reachable.Contains(baseTile))
                    continue;
                sbyte m;
                if (byGroup)
                {
                    m = groupMap(geometry.MaterialGroup[p]);
                    if (m == -2)
                        continue;
                }
                else
                {
                    m = TargetMap(targetSet.U(targetCorners[c0]), targetSet.U(targetCorners[c1]), targetSet.U(targetCorners[c2]));
                }
                foreach (var c in (ReadOnlySpan<int>)[c0, c1, c2])
                {
                    baseUv.Add(baseSet.U(baseCorners[c]));
                    baseUv.Add(baseSet.V(baseCorners[c]));
                    targetUv.Add(targetSet.U(targetCorners[c]));
                    targetUv.Add(targetSet.V(targetCorners[c]));
                }
                triMap.Add(m);
                triGraft.Add(graftIndex);
            }
        }

        // Figure: groups the table doesn't list (eyes, mouth, teeth) are left out (−2) on a group route.
        var figureMap = figure.MaterialGroups.Select(g => byGroup ? (tiles.MapForFigureGroup(g) is { } name ? MapFor(name) : (sbyte)-2) : (sbyte)-1).ToArray();
        AddTriangles(figure, source.BaseUvSet, source.TargetUvSet, g => figureMap[g], p => !hidden[p], -1);
        var figureTriangles = triMap.Count;

        for (var gi = 0; gi < source.Grafts.Count; gi++)
        {
            var files = source.Grafts[gi];
            var geometry = files.Geometry;
            var groupMap = new sbyte[geometry.MaterialGroups.Length];
            for (var m = 0; m < groupMap.Length; m++)
            {
                var name = geometry.MaterialGroups[m];
                if (tiles.IgnoredGraftGroups.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    groupMap[m] = -2;
                    continue;
                }
                var mapName = tiles.MapForGraftGroup(name);
                if (byGroup && mapName is null)
                    throw new InvalidDataException($"Route {tiles.RouteId}: graft {files.Name} has material group {name}, which the tile table neither maps nor ignores.");
                groupMap[m] = byGroup ? MapFor(mapName) : (sbyte)-1;
            }
            var before = triMap.Count;
            AddTriangles(geometry, files.BaseUvSet, files.TargetUvSet, g => groupMap[g], p => groupMap[geometry.MaterialGroup[p]] != -2, (sbyte)gi);
            log?.Invoke($"  hop B graft {files.Name}: {triMap.Count - before} triangles, hides {geometry.Graft!.HiddenPolygons.Length} G8 polygons; base-set fit {BaseSetFit(figure, source.BaseUvSet, files)}");
        }

        var lookup = new HopBLookup(tiles.RouteId, source.HopA.RouteId, maps, graftNames,
            baseUv.ToArray(), targetUv.ToArray(), triMap.ToArray(), triGraft.ToArray(), sourceMapTile);
        log?.Invoke($"hop B {tiles.RouteId} lookup: {figureTriangles} figure + {triMap.Count - figureTriangles} graft triangles, "
            + $"{hidden.Count(h => h)} hidden G8 polygons, per base tile "
            + string.Join(", ", Enumerable.Range(0, lookup.TileCount).Select(t => $"{1001 + t}: {lookup.TrianglesInTile(t)}"))
            + (skippedTiles.Count > 0 ? $"; target tiles not in the table: {string.Join(", ", skippedTiles)}" : "")
            + $"; {watch.ElapsedMilliseconds} ms");
        return lookup;
    }

    /// <summary>
    /// How well a graft's base set agrees with the figure's base set where the graft is welded on:
    /// the largest UV distance between a welded graft vertex and its figure vertex, in texels at
    /// 4096. Both use the vertex's own UV (seam overrides aside), so a few large values at UV seams
    /// are normal; a base set in another layout is off everywhere.
    /// </summary>
    private static string BaseSetFit(DsfGeometry figure, DsfUvSet figureBase, LayoutGraftFiles files)
    {
        var graft = files.Geometry.Graft!;
        var set = files.BaseUvSet;
        var distances = new double[graft.GraftVertices.Length];
        for (var k = 0; k < distances.Length; k++)
        {
            int a = graft.GraftVertices[k], b = graft.FigureVertices[k];
            if (a >= set.UvCount || b >= figureBase.UvCount)
                continue;
            double du = set.U(a) - figureBase.U(b), dv = set.V(a) - figureBase.V(b);
            distances[k] = Math.Sqrt(du * du + dv * dv) * 4096;
        }
        Array.Sort(distances);
        return distances.Length == 0 ? "no welded vertices" : $"median {distances[distances.Length / 2]:0.000} texels, max {distances[^1]:0.0} texels at 4096";
    }
}
