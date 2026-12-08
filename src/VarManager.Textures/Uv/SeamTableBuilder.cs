using VarManager.Textures.Daz;

namespace VarManager.Textures.Uv;

/// <summary>
/// Builds the <see cref="SeamTable"/> of a UV set (docs/phase2/SPEC.md 4.2).
/// </summary>
/// <remarks>
/// Works on polygon edges, not triangles, so the diagonals the triangulation adds never count.
/// An edge is a seam when exactly two tile polygons share it and the texture is cut there: they sit
/// in different tiles or meshes, or use different UV indices at either end. Polygons outside every
/// tile (eyes, mouth, lashes) take no part. With the genitalia geograft, the figure polygons it
/// hides are left out and its welded border vertices count as the figure vertices they're paired
/// with, so the torso|genitals seam comes out like any other.
/// <para>
/// Each seam edge is sampled at the midpoints of n equal steps, n = the edge's length in texels on
/// its longer side (at least 1), so samples sit about one texel apart and never twice on a shared
/// vertex. Both sides of a sample use the same edge parameter t, and the UVs and the 3D position
/// are all linear along an edge, so every pair is the same surface point by construction. Edges
/// with the same name and part that touch form one seam; its arc length comes from a depth-first
/// walk from its lowest end vertex. Everything runs in mesh order, so the table is deterministic.
/// </para>
/// </remarks>
public static class SeamTableBuilder
{
    /// <summary>A seam whose length-weighted center is within this many cm of x = 0 is "center".</summary>
    private const float CenterBandCm = 1f;

    /// <summary>Builds the table for <paramref name="figure"/>, plus the genitalia graft when given.</summary>
    public static SeamTable Build(DsfGeometry figure, DsfUvSet figureUv, VamTileTable tiles, int resolution,
        DsfGeometry? genitalia = null, DsfUvSet? genitaliaUv = null, SeamNaming? naming = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(resolution, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(resolution, 16384);
        if ((genitalia is null) != (genitaliaUv is null))
            throw new ArgumentException("Give both the genitalia geometry and its UV set, or neither.");
        naming ??= SeamNaming.Default;

        var meshes = new List<MeshInput> { new(figure, figureUv, VamTile.FigureMesh, tiles, 0) };
        if (genitalia is not null)
        {
            if (genitalia.Graft is not { } graft)
                throw new InvalidOperationException($"'{genitalia.Id}' is not a geograft; the genitals tile needs the genitalia graft.");
            if (!graft.Fits(figure))
                throw new InvalidOperationException(
                    $"The graft '{genitalia.Id}' is for a figure with {graft.TargetVertexCount} vertices and {graft.TargetPolygonCount} polygons, not '{figure.Id}'.");
            foreach (var hidden in graft.HiddenPolygons)
            {
                if ((uint)hidden < (uint)figure.PolygonCount)
                    meshes[0].Hidden[hidden] = true;
            }
            var graftMesh = new MeshInput(genitalia, genitaliaUv!, VamTile.GenitaliaMesh, tiles, figure.MaterialGroups.Length);
            for (var v = 0; v < genitalia.VertexCount; v++)
                graftMesh.VertexId[v] = figure.VertexCount + v;
            for (var i = 0; i < graft.GraftVertices.Length; i++)
            {
                if ((uint)graft.GraftVertices[i] < (uint)genitalia.VertexCount)
                    graftMesh.VertexId[graft.GraftVertices[i]] = graft.FigureVertices[i];
            }
            meshes.Add(graftMesh);
        }
        foreach (var mesh in meshes)
            mesh.ComputeIslands(tiles.Tiles.Count);

        var tileNames = tiles.Tiles.Select(t => t.Name).ToArray();
        var surfaceNames = meshes.SelectMany(m => m.Geometry.MaterialGroups).ToArray();
        var edges = FindSeamEdges(meshes, tileNames, surfaceNames, naming, resolution);
        return Assemble(edges, meshes, tileNames, surfaceNames, naming, resolution);
    }

    /// <summary>One side of a seam edge: a polygon and its corners at the edge's two vertices P and Q.</summary>
    private readonly record struct Side(int Mesh, int Polygon, int CornerP, int CornerQ, int Tile, int Surface, int Island);

    private sealed record SeamEdge(int P, int Q, Side A, Side B, int Rule, string Name, string? Part, float LengthMm);

    private static List<SeamEdge> FindSeamEdges(List<MeshInput> meshes, string[] tileNames, string[] surfaceNames,
        SeamNaming naming, int resolution)
    {
        // Every polygon edge of every tile polygon, grouped by its (unified) vertex pair in first-seen order.
        var halfMesh = new List<int>();
        var halfCorner = new List<int>();
        var halfNext = new List<int>();
        var halfPolygon = new List<int>();
        var byKey = new Dictionary<long, List<int>>();
        var keys = new List<long>();
        for (var m = 0; m < meshes.Count; m++)
        {
            var mesh = meshes[m];
            var g = mesh.Geometry;
            for (var p = 0; p < g.PolygonCount; p++)
            {
                if (mesh.PolygonTile[p] < 0 || mesh.Hidden[p])
                    continue;
                int start = g.PolygonStart[p], n = g.CornersOf(p);
                for (var k = 0; k < n; k++)
                {
                    int c0 = start + k, c1 = start + (k + 1) % n;
                    int a = mesh.VertexId[g.CornerVertices[c0]], b = mesh.VertexId[g.CornerVertices[c1]];
                    if (a == b)
                        continue;
                    var key = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
                    if (!byKey.TryGetValue(key, out var list))
                    {
                        byKey[key] = list = new List<int>(2);
                        keys.Add(key);
                    }
                    list.Add(halfMesh.Count);
                    halfMesh.Add(m);
                    halfCorner.Add(c0);
                    halfNext.Add(c1);
                    halfPolygon.Add(p);
                }
            }
        }

        Side SideOf(int h, int p, int q)
        {
            var mesh = meshes[halfMesh[h]];
            int c0 = halfCorner[h], c1 = halfNext[h];
            var g = mesh.Geometry;
            var cornerP = mesh.VertexId[g.CornerVertices[c0]] == p ? c0 : c1;
            var cornerQ = cornerP == c0 ? c1 : c0;
            var polygon = halfPolygon[h];
            return new Side(halfMesh[h], polygon, cornerP, cornerQ, mesh.PolygonTile[polygon],
                mesh.SurfaceOffset + g.MaterialGroup[polygon], mesh.PolygonIsland[polygon]);
        }

        var edges = new List<SeamEdge>();
        foreach (var key in keys)
        {
            var list = byKey[key];
            if (list.Count != 2)
                continue; // an open border (1) or a non-manifold edge (3+): nothing to pair
            int p = (int)(key >> 32), q = (int)(key & 0xffffffff);
            var s0 = SideOf(list[0], p, q);
            var s1 = SideOf(list[1], p, q);
            if (!IsCut(meshes, s0, s1))
                continue;
            var (a, b) = Order(s0, s1, surfaceNames) ? (s0, s1) : (s1, s0);
            var (rule, name, part) = naming.Resolve(tileNames[a.Tile], tileNames[b.Tile], surfaceNames[a.Surface], surfaceNames[b.Surface]);
            var mesh = meshes[a.Mesh];
            var length = Distance(mesh.Position(a.CornerP), mesh.Position(a.CornerQ)) * 10f;
            edges.Add(new SeamEdge(p, q, a, b, rule, name, part, length));
        }
        return edges;
    }

    /// <summary>True when the texture is cut along the edge between these two sides.</summary>
    private static bool IsCut(List<MeshInput> meshes, Side s0, Side s1)
    {
        if (s0.Mesh != s1.Mesh || s0.Tile != s1.Tile)
            return true;
        var mesh = meshes[s0.Mesh];
        var uv = mesh.CornerUv;
        if (uv[s0.CornerP] == uv[s1.CornerP] && uv[s0.CornerQ] == uv[s1.CornerQ])
            return false;
        // Different UV indices at the same coordinates (a split that moves nothing) is no cut either.
        return !(SameUv(mesh, s0.CornerP, s1.CornerP) && SameUv(mesh, s0.CornerQ, s1.CornerQ));
    }

    private static bool SameUv(MeshInput mesh, int c0, int c1)
    {
        int u0 = mesh.CornerUv[c0], u1 = mesh.CornerUv[c1];
        return Math.Abs(mesh.UvSet.U(u0) - mesh.UvSet.U(u1)) < 1e-7f && Math.Abs(mesh.UvSet.V(u0) - mesh.UvSet.V(u1)) < 1e-7f;
    }

    /// <summary>True when <paramref name="x"/> is side A: earlier tile, then surface name, island, mesh, polygon.</summary>
    private static bool Order(Side x, Side y, string[] surfaceNames)
    {
        var c = x.Tile.CompareTo(y.Tile);
        if (c == 0)
            c = string.CompareOrdinal(surfaceNames[x.Surface], surfaceNames[y.Surface]);
        if (c == 0)
            c = x.Island.CompareTo(y.Island);
        if (c == 0)
            c = x.Mesh.CompareTo(y.Mesh);
        if (c == 0)
            c = x.Polygon.CompareTo(y.Polygon);
        return c <= 0;
    }

    private static SeamTable Assemble(List<SeamEdge> edges, List<MeshInput> meshes, string[] tileNames, string[] surfaceNames,
        SeamNaming naming, int resolution)
    {
        // Group: same name and part, connected through shared vertices.
        var parent = new int[edges.Count];
        for (var i = 0; i < parent.Length; i++)
            parent[i] = i;
        int Find(int a)
        {
            while (parent[a] != a)
                a = parent[a] = parent[parent[a]];
            return a;
        }
        var lastAtVertex = new Dictionary<(string, string?, int), int>();
        for (var e = 0; e < edges.Count; e++)
        {
            foreach (var v in new[] { edges[e].P, edges[e].Q })
            {
                var k = (edges[e].Name, edges[e].Part, v);
                if (lastAtVertex.TryGetValue(k, out var other))
                {
                    int a = Find(e), b = Find(other);
                    if (a != b)
                        parent[Math.Max(a, b)] = Math.Min(a, b);
                }
                lastAtVertex[k] = e;
            }
        }
        var groups = Enumerable.Range(0, edges.Count).GroupBy(Find)
            .Select(g => g.ToList())
            .OrderBy(g => edges[g[0]].Rule).ThenBy(g => g[0])
            .ToList();

        // Walk each group and lay out samples.
        var plans = new List<(List<(SeamEdge Edge, bool Forward, float Start)> Walk, int Samples, string Side, float Length)>();
        var total = 0;
        foreach (var group in groups)
        {
            var walk = Walk(group.Select(i => edges[i]).ToList());
            var samples = walk.Sum(w => SampleCount(w.Edge, meshes, resolution));
            float length = 0, weightedX = 0;
            foreach (var (edge, _, _) in walk)
            {
                var mesh = meshes[edge.A.Mesh];
                var midX = (mesh.Position(edge.A.CornerP).X + mesh.Position(edge.A.CornerQ).X) / 2;
                length += edge.LengthMm;
                weightedX += edge.LengthMm * midX;
            }
            var centerX = length > 0 ? weightedX / length : 0;
            var side = centerX > CenterBandCm ? Seam.Left : centerX < -CenterBandCm ? Seam.Right : Seam.Center;
            plans.Add((walk, samples, side, length));
            total += samples;
        }

        var seams = new List<Seam>();
        var labelCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var start = 0;
        for (var s = 0; s < groups.Count; s++)
        {
            var first = edges[groups[s][0]];
            var (walk, samples, side, length) = plans[s];
            var label = first.Name + (first.Part is null ? "" : "/" + first.Part) + (side == Seam.Center ? "" : "/" + side);
            labelCount[label] = labelCount.GetValueOrDefault(label) + 1;
            if (labelCount[label] > 1)
                label += "#" + labelCount[label];
            var color = first.Rule < naming.Rules.Count ? naming.Rules[first.Rule].Color : null;
            seams.Add(new Seam(s, label, first.Name, first.Part, side, first.A.Tile, first.B.Tile, start, samples, walk.Count, length, color));
            start += samples;
        }

        var table = new SeamTable(resolution, tileNames, surfaceNames, seams, total);
        var at = 0;
        for (var s = 0; s < groups.Count; s++)
        {
            foreach (var (edge, forward, arcStart) in plans[s].Walk)
            {
                var n = SampleCount(edge, meshes, resolution);
                var ma = meshes[edge.A.Mesh];
                var mb = meshes[edge.B.Mesh];
                // Walk direction: from P to Q when forward, else Q to P.
                var (a0, a1) = forward ? (edge.A.CornerP, edge.A.CornerQ) : (edge.A.CornerQ, edge.A.CornerP);
                var (b0, b1) = forward ? (edge.B.CornerP, edge.B.CornerQ) : (edge.B.CornerQ, edge.B.CornerP);
                var pa0 = ma.Position(a0);
                var pa1 = ma.Position(a1);
                for (var k = 0; k < n; k++)
                {
                    var t = (k + 0.5f) / n;
                    table.SampleSeam[at] = s;
                    table.TileA[at] = edge.A.Tile;
                    table.TileB[at] = edge.B.Tile;
                    table.UvA[2 * at] = Lerp(ma.U(a0), ma.U(a1), t);
                    table.UvA[2 * at + 1] = Lerp(ma.V(a0), ma.V(a1), t);
                    table.UvB[2 * at] = Lerp(mb.U(b0), mb.U(b1), t);
                    table.UvB[2 * at + 1] = Lerp(mb.V(b0), mb.V(b1), t);
                    table.ArcLengthMm[at] = arcStart + t * edge.LengthMm;
                    table.SurfaceA[at] = edge.A.Surface;
                    table.SurfaceB[at] = edge.B.Surface;
                    table.IslandA[at] = edge.A.Island;
                    table.IslandB[at] = edge.B.Island;
                    table.PositionCm[3 * at] = Lerp(pa0.X, pa1.X, t);
                    table.PositionCm[3 * at + 1] = Lerp(pa0.Y, pa1.Y, t);
                    table.PositionCm[3 * at + 2] = Lerp(pa0.Z, pa1.Z, t);
                    at++;
                }
            }
        }
        return table;
    }

    private static int SampleCount(SeamEdge e, List<MeshInput> meshes, int resolution)
    {
        var a = meshes[e.A.Mesh];
        var b = meshes[e.B.Mesh];
        var la = MathF.Sqrt(Sq(a.U(e.A.CornerP) - a.U(e.A.CornerQ)) + Sq(a.V(e.A.CornerP) - a.V(e.A.CornerQ)));
        var lb = MathF.Sqrt(Sq(b.U(e.B.CornerP) - b.U(e.B.CornerQ)) + Sq(b.V(e.B.CornerP) - b.V(e.B.CornerQ)));
        return Math.Max(1, (int)MathF.Ceiling(Math.Max(la, lb) * resolution - 1e-4f));
    }

    /// <summary>
    /// Depth-first walk over a group's edges from its lowest-numbered end vertex (or lowest vertex on
    /// a loop), neighbours in vertex order. Each edge is visited once, oriented away from the vertex
    /// the walk reached it from, starting at that vertex's arc length.
    /// </summary>
    private static List<(SeamEdge Edge, bool Forward, float Start)> Walk(List<SeamEdge> group)
    {
        var adjacency = new SortedDictionary<int, List<(int Other, int Edge)>>();
        for (var e = 0; e < group.Count; e++)
        {
            Add(group[e].P, group[e].Q, e);
            Add(group[e].Q, group[e].P, e);
        }
        void Add(int v, int other, int e)
        {
            if (!adjacency.TryGetValue(v, out var list))
                adjacency[v] = list = [];
            list.Add((other, e));
        }
        foreach (var list in adjacency.Values)
            list.Sort((x, y) => x.Other != y.Other ? x.Other.CompareTo(y.Other) : x.Edge.CompareTo(y.Edge));

        var startVertex = adjacency.FirstOrDefault(kv => kv.Value.Count == 1, adjacency.First()).Key;
        var arc = new Dictionary<int, float> { [startVertex] = 0 };
        var used = new bool[group.Count];
        var next = new Dictionary<int, int>();
        var stack = new Stack<int>();
        stack.Push(startVertex);
        var walk = new List<(SeamEdge, bool, float)>(group.Count);
        while (stack.Count > 0)
        {
            var v = stack.Peek();
            var list = adjacency[v];
            var at = next.GetValueOrDefault(v);
            while (at < list.Count && used[list[at].Edge])
                at++;
            next[v] = at;
            if (at == list.Count)
            {
                stack.Pop();
                continue;
            }
            var (w, e) = list[at];
            used[e] = true;
            var edge = group[e];
            walk.Add((edge, edge.P == v, arc[v]));
            if (!arc.ContainsKey(w))
            {
                arc[w] = arc[v] + edge.LengthMm;
                stack.Push(w);
            }
        }
        return walk;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float Sq(float x) => x * x;

    private static float Distance((float X, float Y, float Z) a, (float X, float Y, float Z) b) =>
        MathF.Sqrt(Sq(a.X - b.X) + Sq(a.Y - b.Y) + Sq(a.Z - b.Z));

    /// <summary>One mesh (figure or graft) with its per-corner UVs, tiles, islands and unified vertex ids.</summary>
    private sealed class MeshInput
    {
        public MeshInput(DsfGeometry geometry, DsfUvSet uvSet, string meshKind, VamTileTable tiles, int surfaceOffset)
        {
            Geometry = geometry;
            UvSet = uvSet;
            SurfaceOffset = surfaceOffset;
            CornerUv = uvSet.CornerUvIndices(geometry);
            VertexId = Enumerable.Range(0, geometry.VertexCount).ToArray();

            // Material group → tile; the first tile of this mesh kind that lists the group wins.
            var groupTile = new int[geometry.MaterialGroups.Length];
            Array.Fill(groupTile, -1);
            for (var t = 0; t < tiles.Tiles.Count; t++)
            {
                var tile = tiles.Tiles[t];
                if (!string.Equals(tile.Mesh, meshKind, StringComparison.OrdinalIgnoreCase))
                    continue;
                for (var g = 0; g < groupTile.Length; g++)
                {
                    if (groupTile[g] < 0 && (tile.MaterialGroups.Count == 0
                        || tile.MaterialGroups.Contains(geometry.MaterialGroups[g], StringComparer.OrdinalIgnoreCase)))
                        groupTile[g] = t;
                }
            }
            PolygonTile = new int[geometry.PolygonCount];
            for (var p = 0; p < PolygonTile.Length; p++)
                PolygonTile[p] = groupTile[geometry.MaterialGroup[p]];
            PolygonIsland = new int[geometry.PolygonCount];
            Hidden = new bool[geometry.PolygonCount];
        }

        public DsfGeometry Geometry { get; }

        public DsfUvSet UvSet { get; }

        public int SurfaceOffset { get; }

        public int[] CornerUv { get; }

        /// <summary>Per vertex: the id edges are matched by (figure vertex ids; graft border vertices welded to them).</summary>
        public int[] VertexId { get; }

        /// <summary>Per polygon: tile index, or −1 when the polygon is in no tile.</summary>
        public int[] PolygonTile { get; }

        /// <summary>
        /// Per polygon: hidden by the genitalia graft. Hidden polygons have no seam edges but still
        /// count for islands, as they do in the tile's <see cref="UvTileMaps"/>.
        /// </summary>
        public bool[] Hidden { get; }

        public int[] PolygonIsland { get; }

        public float U(int corner) => UvSet.U(CornerUv[corner]);

        public float V(int corner) => UvSet.V(CornerUv[corner]);

        public (float X, float Y, float Z) Position(int corner)
        {
            var v = Geometry.CornerVertices[corner];
            return (Geometry.Positions[3 * v], Geometry.Positions[3 * v + 1], Geometry.Positions[3 * v + 2]);
        }

        /// <summary>
        /// Islands per tile: polygons sharing a UV index, numbered in order of their first polygon. That
        /// is the same numbering as <see cref="UvTileMaps.TriangleIsland"/> (triangles keep polygon order).
        /// </summary>
        public void ComputeIslands(int tileCount)
        {
            var n = Geometry.PolygonCount;
            var parent = new int[n];
            for (var i = 0; i < n; i++)
                parent[i] = i;
            int Find(int a)
            {
                while (parent[a] != a)
                    a = parent[a] = parent[parent[a]];
                return a;
            }
            var owner = new Dictionary<(int Tile, int Uv), int>();
            for (var p = 0; p < n; p++)
            {
                var tile = PolygonTile[p];
                if (tile < 0)
                    continue;
                for (int c = Geometry.PolygonStart[p], end = Geometry.PolygonStart[p + 1]; c < end; c++)
                {
                    if (owner.TryGetValue((tile, CornerUv[c]), out var other))
                    {
                        int a = Find(p), b = Find(other);
                        if (a != b)
                            parent[Math.Max(a, b)] = Math.Min(a, b);
                    }
                    else
                    {
                        owner[(tile, CornerUv[c])] = p;
                    }
                }
            }
            var next = new int[tileCount];
            var rootId = new Dictionary<int, int>();
            for (var p = 0; p < n; p++)
            {
                var tile = PolygonTile[p];
                if (tile < 0)
                {
                    PolygonIsland[p] = -1;
                    continue;
                }
                var root = Find(p);
                if (!rootId.TryGetValue(root, out var id))
                    rootId[root] = id = next[tile]++;
                PolygonIsland[p] = id;
            }
        }
    }
}
