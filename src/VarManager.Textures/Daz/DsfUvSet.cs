namespace VarManager.Textures.Daz;

/// <summary>
/// A UV set (<c>uv_set_library[0]</c>, docs/phase2/SPEC.md 15.3). DAZ stores one UV per vertex and
/// lists only the exceptions: a corner on a UV seam gets its own UV through a
/// <c>polygon_vertex_indices</c> entry [polygon, vertex, uv]. <see cref="CornerUvIndices"/> resolves
/// that into one UV index per polygon corner.
/// </summary>
/// <remarks>
/// U is kept raw. Sets with UDIM tiles (Genesis 8: skin tiles 0..4, other surfaces up to 6) put the
/// tile in the integer part of u. Find a polygon's tile with <see cref="PolygonTile"/>, not per
/// corner: a corner on a tile's right edge has u exactly 1 (or 2, ...) and <see cref="UdimTile"/>
/// would put it in the next tile.
/// </remarks>
public sealed class DsfUvSet
{
    internal DsfUvSet(string id, string source, int vertexCount, float[] uvs, int[] overridePolygon,
        int[] overrideVertex, int[] overrideUv)
    {
        Id = id;
        Source = source;
        VertexCount = vertexCount;
        Uvs = uvs;
        OverridePolygon = overridePolygon;
        OverrideVertex = overrideVertex;
        OverrideUv = overrideUv;
    }

    /// <summary>The UV set's id in the file, for example the UV set's display name.</summary>
    public string Id { get; }

    /// <summary>The file (or zip entry) the set was read from; errors name it, since many products ship a "Base Female".</summary>
    public string Source { get; }

    /// <summary>The vertex count of the mesh this set is for (<c>vertex_count</c>).</summary>
    public int VertexCount { get; }

    /// <summary>U, v interleaved.</summary>
    public float[] Uvs { get; }

    public int UvCount => Uvs.Length / 2;

    public float U(int uv) => Uvs[2 * uv];

    public float V(int uv) => Uvs[2 * uv + 1];

    /// <summary>Polygon of each override, parallel to <see cref="OverrideVertex"/> and <see cref="OverrideUv"/>.</summary>
    public int[] OverridePolygon { get; }

    public int[] OverrideVertex { get; }

    public int[] OverrideUv { get; }

    public int OverrideCount => OverridePolygon.Length;

    /// <summary>The UDIM tile of a u value: its integer part (0 for u in [0, 1)).</summary>
    public static int UdimTile(float u) => (int)MathF.Floor(u);

    /// <summary>U within its UDIM tile, in [0, 1). Not for corners on a tile edge: use <see cref="UInTile"/>.</summary>
    public static float TileU(float u) => u - MathF.Floor(u);

    /// <summary>
    /// The UDIM tile of a polygon or triangle from its corners' u values: the tile of their mean, so
    /// corners on the tile's edges (u exactly 1, or a hair below 0) stay in the polygon's tile.
    /// </summary>
    public static int PolygonTile(ReadOnlySpan<float> cornerU)
    {
        if (cornerU.IsEmpty)
            throw new ArgumentException("A polygon has corners.", nameof(cornerU));
        var sum = 0f;
        foreach (var u in cornerU)
            sum += u;
        return UdimTile(sum / cornerU.Length);
    }

    /// <summary>U relative to <paramref name="tile"/>: in [0, 1] for a corner of a polygon in that tile, edges included.</summary>
    public static float UInTile(float u, int tile) => u - tile;

    /// <summary>
    /// The UV index of every polygon corner of <paramref name="geometry"/>, parallel to
    /// <see cref="DsfGeometry.CornerVertices"/>: the override for (polygon, vertex) when there is
    /// one, otherwise the vertex index. Throws when the set doesn't belong to this mesh, since a
    /// mismatched set would silently scramble every texel that uses it.
    /// </summary>
    public int[] CornerUvIndices(DsfGeometry geometry)
    {
        if (VertexCount != geometry.VertexCount)
            throw new DsfFormatException(Source,
                $"UV set is for a mesh with {VertexCount} vertices, not {geometry.Id} with {geometry.VertexCount}");
        if (UvCount < geometry.VertexCount)
            throw new DsfFormatException(Source, $"UV set has {UvCount} UVs, fewer than the {geometry.VertexCount} vertices");

        var corners = (int[])geometry.CornerVertices.Clone();
        for (var i = 0; i < OverrideCount; i++)
        {
            var polygon = OverridePolygon[i];
            var vertex = OverrideVertex[i];
            var uv = OverrideUv[i];
            if ((uint)polygon >= (uint)geometry.PolygonCount)
                throw new DsfFormatException(Source, $"override {i} names polygon {polygon}; the mesh has {geometry.PolygonCount}");
            if ((uint)uv >= (uint)UvCount)
                throw new DsfFormatException(Source, $"override {i} names UV {uv}; the set has {UvCount}");
            var start = geometry.PolygonStart[polygon];
            var end = geometry.PolygonStart[polygon + 1];
            var found = false;
            for (var c = start; c < end; c++)
            {
                if (geometry.CornerVertices[c] == vertex)
                {
                    corners[c] = uv;
                    found = true;
                }
            }
            if (!found)
                throw new DsfFormatException(Source, $"override {i}: vertex {vertex} is not a corner of polygon {polygon}");
        }
        return corners;
    }
}
