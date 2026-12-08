using VarManager.Textures.Daz;

namespace VarManager.Textures.Uv;

/// <summary>
/// Rasterizes one VaM tile of a mesh through a UV set (docs/phase2/SPEC.md 4.2, 15.4 hop A step 1).
/// Only the polygons of the tile's material groups take part: Genesis 2 Female's tiles all use
/// u, v in [0, 1] and overlap each other in UV space, so the material group is what separates them.
/// </summary>
/// <remarks>
/// A texel belongs to a triangle when its center lies inside it (edges inclusive, a hair of
/// tolerance so shared edges leave no cracks), the same rule as the converter prototype. Triangles
/// are drawn one by one in mesh order and the first one to claim a texel keeps it, so the result
/// never depends on thread timing. Islands are connected components of triangles that share a UV
/// index (not just a vertex: a UV seam splits islands), numbered in order of their first triangle.
/// </remarks>
public static class UvTileMapBuilder
{
    /// <summary>Barycentric slack for "inside": closes cracks along shared edges from float rounding.</summary>
    private const double EdgeTolerance = 1e-6;

    public static UvTileMaps Build(DsfGeometry geometry, DsfUvSet uvSet, VamTile tile, int resolution)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(resolution, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(resolution, 16384);

        var inTile = new bool[geometry.MaterialGroups.Length];
        if (tile.MaterialGroups.Count == 0)
            Array.Fill(inTile, true);
        foreach (var name in tile.MaterialGroups)
        {
            var index = geometry.MaterialGroupIndex(name);
            if (index < 0)
                throw new InvalidOperationException(
                    $"Tile '{tile.Name}' needs material group '{name}', which mesh '{geometry.Id}' doesn't have. Is this the right .dsf for the tile?");
            inTile[index] = true;
        }

        var cornerUv = uvSet.CornerUvIndices(geometry);
        var all = geometry.Triangulate();
        var selected = new List<int>();
        for (var t = 0; t < all.Count; t++)
        {
            if (inTile[geometry.MaterialGroup[all.Polygon[t]]])
                selected.Add(t);
        }

        var n = selected.Count;
        var polygon = new int[n];
        var surface = new int[n];
        var uvIndex = new int[3 * n];
        var uv = new float[6 * n];
        var positions = new float[9 * n];
        for (var i = 0; i < n; i++)
        {
            var t = selected[i];
            polygon[i] = all.Polygon[t];
            surface[i] = geometry.MaterialGroup[polygon[i]];
            for (var k = 0; k < 3; k++)
            {
                var corner = all.Corners[3 * t + k];
                var u = cornerUv[corner];
                uvIndex[3 * i + k] = u;
                uv[6 * i + 2 * k] = uvSet.U(u);
                uv[6 * i + 2 * k + 1] = uvSet.V(u);
                var vertex = geometry.CornerVertices[corner];
                positions[9 * i + 3 * k] = geometry.Positions[3 * vertex];
                positions[9 * i + 3 * k + 1] = geometry.Positions[3 * vertex + 1];
                positions[9 * i + 3 * k + 2] = geometry.Positions[3 * vertex + 2];
            }
        }

        // A VaM tile is one 0..1 square. A triangle in another UDIM tile would fall outside the raster
        // and vanish silently, so refuse it. The tile of a triangle comes from its corners' mean u, so
        // corners exactly on the right edge (u = 1) stay in tile 0.
        for (var i = 0; i < n; i++)
        {
            var udim = DsfUvSet.PolygonTile([uv[6 * i], uv[6 * i + 2], uv[6 * i + 4]]);
            if (udim != 0)
                throw new InvalidOperationException(
                    $"UV set '{uvSet.Id}' ({uvSet.Source}) puts polygon {polygon[i]} of tile '{tile.Name}' in UDIM tile {udim}; VaM tile maps need every surface in tile 0.");
        }

        var island = Islands(uvIndex, n, out var islandCount);
        var triangleMap = Rasterize(uv, n, resolution);
        return new UvTileMaps(tile.Name, resolution, geometry.MaterialGroups, islandCount,
            polygon, island, surface, uv, positions, triangleMap);
    }

    /// <summary>Union-find over triangles sharing a UV index; ids in order of first triangle.</summary>
    private static int[] Islands(int[] uvIndex, int n, out int count)
    {
        var parent = new int[n];
        for (var i = 0; i < n; i++)
            parent[i] = i;
        int Find(int a)
        {
            while (parent[a] != a)
                a = parent[a] = parent[parent[a]];
            return a;
        }

        var owner = new Dictionary<int, int>();
        for (var i = 0; i < 3 * n; i++)
        {
            var t = i / 3;
            if (owner.TryGetValue(uvIndex[i], out var other))
            {
                int a = Find(t), b = Find(other);
                if (a != b)
                    parent[Math.Max(a, b)] = Math.Min(a, b);
            }
            else
            {
                owner[uvIndex[i]] = t;
            }
        }

        var id = new int[n];
        var rootId = new Dictionary<int, int>();
        for (var t = 0; t < n; t++)
        {
            var root = Find(t);
            if (!rootId.TryGetValue(root, out var value))
                rootId[root] = value = rootId.Count;
            id[t] = value;
        }
        count = rootId.Count;
        return id;
    }

    /// <summary>Per texel: the first triangle (of n, 6 UVs each, in 0..1) whose closed area holds its center, or −1.</summary>
    internal static int[] Rasterize(float[] uv, int n, int resolution)
    {
        var map = new int[resolution * resolution];
        Array.Fill(map, -1);
        for (var t = 0; t < n; t++)
        {
            // Texel centers sit on integer coordinates here: x = u·res − 0.5, y = (1 − v)·res − 0.5.
            double ax = uv[6 * t] * (double)resolution - 0.5, ay = (1.0 - uv[6 * t + 1]) * resolution - 0.5;
            double bx = uv[6 * t + 2] * (double)resolution - 0.5, by = (1.0 - uv[6 * t + 3]) * resolution - 0.5;
            double cx = uv[6 * t + 4] * (double)resolution - 0.5, cy = (1.0 - uv[6 * t + 5]) * resolution - 0.5;
            var d = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
            if (Math.Abs(d) < 1e-12)
                continue;
            var x0 = Math.Max(0, (int)Math.Ceiling(Math.Min(ax, Math.Min(bx, cx)) - 1e-9));
            var x1 = Math.Min(resolution - 1, (int)Math.Floor(Math.Max(ax, Math.Max(bx, cx)) + 1e-9));
            var y0 = Math.Max(0, (int)Math.Ceiling(Math.Min(ay, Math.Min(by, cy)) - 1e-9));
            var y1 = Math.Min(resolution - 1, (int)Math.Floor(Math.Max(ay, Math.Max(by, cy)) + 1e-9));
            for (var y = y0; y <= y1; y++)
            {
                var row = y * resolution;
                for (var x = x0; x <= x1; x++)
                {
                    if (map[row + x] >= 0)
                        continue;
                    var l0 = ((by - cy) * (x - cx) + (cx - bx) * (y - cy)) / d;
                    var l1 = ((cy - ay) * (x - cx) + (ax - cx) * (y - cy)) / d;
                    var l2 = 1 - l0 - l1;
                    if (l0 >= -EdgeTolerance && l1 >= -EdgeTolerance && l2 >= -EdgeTolerance)
                        map[row + x] = t;
                }
            }
        }
        return map;
    }
}
