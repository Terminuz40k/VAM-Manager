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
    /// Bump whenever hop B's results change for the same files (edge tolerance, tie rule, centroid
    /// rule, how unpainted surfaces are handled): it is part of the composed cache key.
    /// 2: unpainted surfaces stay in the lookup with no map; a painted triangle wins an overlap.
    /// </summary>
    public const int AlgorithmVersion = 2;

    /// <summary>
    /// How far (UV units of the base layout) the eye surfaces' hop B looks for the nearest painted
    /// triangle for a point it misses (<see cref="HopBLookup.Reach"/>, T11-11). G2F's iris and pupil
    /// discs, in the G3 kit's layout, reach up to about 0.04 past G8's own (an iris radius of 0.233
    /// against 0.197 on the user's files); the skin keeps the 3-texel gap tolerance.
    /// </summary>
    public const double EyeReachUv = 0.06;

    /// <summary>
    /// The correspondence of <paramref name="tile"/> for a hop B route: hop A on the <c>g3</c> route,
    /// then <see cref="Compose"/>. <see cref="CorrespondenceCache"/> does the same with both hops cached.
    /// </summary>
    public static TileCorrespondence Build(HopBSource source, VamTile tile, int resolution, UvTileMaps? target = null, Action<string>? log = null) =>
        Compose(HopA.Build(source.HopA, tile, resolution, target, log), source.Lookup(log), out _, log, source.ReachUv, source.EyeDiscs(log));

    /// <summary>
    /// Hop B applied to every texel of <paramref name="hopA"/>: the hop A map names the G8 UDIM tile
    /// (SPEC 15.4 step 4: head 1001, body 1002, legs 1003, arms 1004, from the hop A route's tile
    /// table), its u, v are the point in that tile, and <see cref="HopBLookup.Locate"/> gives the
    /// target map and UVs. Graft indices: hop A's grafts first, then hop B's; a texel on a hop B
    /// graft is marked with it (hop B's graft borders are the new seams to review), otherwise it
    /// keeps hop A's. Texels hop B can't place join <see cref="TileCorrespondence.UnmappedTexels"/>.
    /// </summary>
    public static TileCorrespondence Compose(TileCorrespondence hopA, HopBLookup lookup, Action<string>? log = null) =>
        Compose(hopA, lookup, out _, log);

    /// <inheritdoc cref="Compose(TileCorrespondence, HopBLookup, Action{string}?)"/>
    /// <param name="stats">How hop B placed hop A's texels (the T11-3 acceptance numbers).</param>
    /// <param name="reachUv">Above 0 (the eye surfaces, T11-11): a texel hop B misses takes the closest
    /// point of the nearest painted triangle within this reach (<see cref="HopBLookup.Reach"/>).</param>
    /// <param name="eyeDiscs">T11-11: moves the points of hop A's eye map onto the base layout's eye discs before the lookup; null for the skin.</param>
    public static TileCorrespondence Compose(TileCorrespondence hopA, HopBLookup lookup, out HopBStats stats, Action<string>? log = null, double reachUv = 0,
        EyeDiscRegistration? eyeDiscs = null)
    {
        if (!string.Equals(hopA.RouteId, lookup.SourceRouteId, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Hop B of route {lookup.RouteId} reads the {lookup.SourceRouteId} route's correspondence, not {hopA.RouteId}.", nameof(hopA));
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < hopA.TexelCount; i++)
        {
            if (hopA.Map[i] < -1 || hopA.Map[i] >= hopA.Maps.Count)
                throw new ArgumentException($"Hop A texel {i} names map {hopA.Map[i]}; the correspondence has {hopA.Maps.Count} maps.", nameof(hopA));
            if (hopA.Graft[i] < -1 || hopA.Graft[i] >= hopA.Grafts.Count)
                throw new ArgumentException($"Hop A texel {i} names graft {hopA.Graft[i]}; the correspondence has {hopA.Grafts.Count} grafts.", nameof(hopA));
        }
        var tileOf = hopA.Maps.Select(m => lookup.SourceMapTile(m)).ToArray();
        var registered = hopA.Maps.Select(m => eyeDiscs is not null && string.Equals(m, eyeDiscs.Map, StringComparison.OrdinalIgnoreCase)).ToArray();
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
        // T11-6a: the composed derivative, hop B's triangle's times hop A's (chain rule).
        // The eye registration bends the map, so an eye correspondence carries no derivative (eye maps
        // convert diffuse only; nothing reads it).
        var jacobianA = eyeDiscs is null ? hopA.Jacobian : null;
        Half[]? jacobian = null;
        if (jacobianA is not null)
        {
            jacobian = new Half[4L * n];
            Array.Fill(jacobian, Half.NaN);
        }
        var graftOffset = hopA.Grafts.Count;
        if (graftOffset + lookup.Grafts.Count > sbyte.MaxValue)
            throw new InvalidDataException("Too many grafts for one correspondence.");

        var rowInside = new int[res];
        var rowNear = new int[res];
        var rowMiss = new int[res];
        var rowUnpainted = new int[res];
        var rowGap = new double[res];
        var rowReached = new int[res];
        Parallel.For(0, res, y =>
        {
            for (int i = y * res, end = i + res; i < end; i++)
            {
                graft[i] = hopA.Graft[i];
                var m = hopA.Map[i];
                if (m < 0)
                    continue;
                double pu = hopA.U[i], pv = hopA.V[i];
                if (registered[m])
                    (pu, pv) = eyeDiscs!.Apply(pu, pv);
                var hit = lookup.Locate(tileOf[m], pu, pv);
                // The eye surfaces reach for a painted triangle on a miss, and also where the point
                // lands on a surface the route doesn't paint (G8's eye moisture overlaps the cornea's
                // rim in the base layout; G2F's rounder cornea reaches past G8's).
                if (reachUv > 0 && (hit.Kind == HopBHitKind.Miss || hit.Map < 0) && lookup.Reach(tileOf[m], pu, pv, reachUv) is { Kind: not HopBHitKind.Miss } reached)
                    hit = reached;
                switch (hit.Kind)
                {
                    case HopBHitKind.Reached:
                        rowReached[y]++;
                        break;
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
                if (jacobian is not null && lookup.Derivative(hit.Triangle, out var b00, out var b01, out var b10, out var b11))
                {
                    var o = 4L * i;
                    double a0 = (double)jacobianA![o], a1 = (double)jacobianA[o + 1], c0 = (double)jacobianA[o + 2], c1 = (double)jacobianA[o + 3];
                    jacobian[o] = (Half)(b00 * a0 + b01 * a1);
                    jacobian[o + 1] = (Half)(b10 * a0 + b11 * a1);
                    jacobian[o + 2] = (Half)(b00 * c0 + b01 * c1);
                    jacobian[o + 3] = (Half)(b10 * c0 + b11 * c1);
                }
            }
        });

        int missed = rowMiss.Sum(), unpainted = rowUnpainted.Sum();
        stats = new HopBStats(rowInside.Sum() + rowNear.Sum() + rowReached.Sum() + missed, rowInside.Sum(), rowNear.Sum(), rowGap.Max(), missed, unpainted)
        {
            Reached = rowReached.Sum(),
        };
        log?.Invoke($"hop B {lookup.RouteId} {hopA.Tile} {res}: {stats}; {watch.ElapsedMilliseconds} ms");
        return new TileCorrespondence(lookup.RouteId, hopA.Tile, res, lookup.Maps, map, u, v,
            hopA.Grafts.Concat(lookup.Grafts).ToArray(), graft, hopA.UnmappedTexels + missed + unpainted, hopA.Projection, jacobian);
    }

    /// <summary>
    /// Hop B's inverse lookup for <paramref name="source"/> (SPEC 15.4 hop B steps 1–3). Taken: the
    /// figure triangles in the base-layout UDIM tiles hop A can reach, except polygons a graft hides,
    /// then the graft triangles through the graft's base set (already in G8 layout, so no
    /// projection). The target map is the group's map, or for a UDIM route (G8.1) the map of the
    /// target tile the triangle's centroid lies in. Surfaces the route doesn't paint (figure groups
    /// a group route doesn't list, graft groups the table ignores, ignored UDIM tiles) stay in the
    /// lookup with map −1, so on every route a texel there counts as unpainted, never as missed and
    /// never moved onto a painted neighbour; where one overlaps painted skin, the skin wins.
    /// </summary>
    public static HopBLookup BuildLookup(HopBSource source, Action<string>? log = null)
    {
        var watch = Stopwatch.StartNew();
        var tiles = source.Tiles;
        var byGroup = tiles.Maps.Count > 0;
        var maps = byGroup ? tiles.Maps.Select(m => m.Map).ToArray() : tiles.Udim.Select(t => t.Map).ToArray();
        var duplicate = source.HopA.Tiles.Udim.GroupBy(t => t.Map, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidDataException($"Route {source.HopA.RouteId}: map {duplicate.Key} is in more than one UDIM tile ({string.Join(", ", duplicate.Select(t => t.Tile))}); hop B needs one tile per map.");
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
                // An ignored or unlisted surface (−2) stays in the lookup with no map, so a point on it
                // is counted as unpainted instead of snapping to a painted neighbour.
                var m = groupMap(geometry.MaterialGroup[p]);
                if (m == -2)
                    m = -1;
                else if (!byGroup)
                    m = TargetMap(targetSet.U(targetCorners[c0]), targetSet.U(targetCorners[c1]), targetSet.U(targetCorners[c2]));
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

        // Figure: on a group route, groups the table doesn't list (eyes, mouth, teeth) paint nothing (−2).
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
            AddTriangles(geometry, files.BaseUvSet, files.TargetUvSet, g => groupMap[g], _ => true, (sbyte)gi);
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
    /// 4096. Both use the vertex's own UV (seam overrides aside), so welded vertices on a UV seam
    /// can be a whole tile apart; a base set in another layout is off everywhere, median included.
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
        if (distances.Length == 0)
            return "no welded vertices";
        var close = distances.Count(d => d <= 1);
        return $"median {distances[distances.Length / 2]:0.000} texels at 4096, {100.0 * close / distances.Length:0.0} % within 1 texel (the rest sit on UV seams)";
    }
}

/// <summary>How hop B placed one tile's hop A texels (<see cref="HopB.Compose(TileCorrespondence, HopBLookup, out HopBStats, Action{string}?)"/>).</summary>
/// <param name="Texels">Texels hop A gave a point in the base layout.</param>
/// <param name="Inside">Of those, texels inside a lookup triangle.</param>
/// <param name="Near">Texels in a gap between islands, placed on the nearest triangle within <see cref="HopBLookup.GapUv"/>.</param>
/// <param name="MaxGapUv">The largest such gap, in UV units.</param>
/// <param name="Missed">Texels with no source triangle within reach: they read nothing.</param>
/// <param name="Unpainted">Texels on a surface the route doesn't paint: a figure group a group route doesn't list, an ignored graft group, an ignored UDIM tile.</param>
public sealed record HopBStats(int Texels, int Inside, int Near, double MaxGapUv, int Missed, int Unpainted)
{
    /// <summary>Texels beyond the gap tolerance placed on the nearest painted triangle within reach (the eye surfaces only, T11-11).</summary>
    public int Reached { get; init; }

    /// <summary>T11-3 acceptance: on G9, under 0.01 % of texels may lack a source triangle.</summary>
    public const double MissedLimitPercent = 0.01;

    /// <summary>Texels without a source triangle, in percent of <see cref="Texels"/>.</summary>
    public double MissedPercent => Texels == 0 ? 0 : 100.0 * Missed / Texels;

    public override string ToString() =>
        $"{Texels} texels from hop A, {Inside} inside a triangle, {Near} in a gap (max {MaxGapUv * 4096:0.00} texels at 4096), "
        + $"{Missed} without a source triangle ({MissedPercent:0.0000} %), {Unpainted} on unpainted surfaces"
        + (Reached > 0 ? $", {Reached} placed on the nearest triangle within reach" : "");
}
