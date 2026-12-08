namespace VarManager.Textures.Daz;

/// <summary>
/// The mesh from a .dsf figure or geograft (<c>geometry_library[0]</c>, docs/phase2/SPEC.md 15.3).
/// Polygons are stored flat: polygon p's corners are <c>CornerVertices[PolygonStart[p] ..
/// PolygonStart[p + 1]]</c>. A corner index (a position in that flat array) is the key every UV
/// lookup and triangle uses, because one vertex can carry several UVs across a seam while a corner
/// carries exactly one.
/// </summary>
public sealed class DsfGeometry
{
    internal DsfGeometry(string id, float[] positions, int[] polygonStart, int[] cornerVertices,
        int[] polygonGroup, int[] materialGroup, string[] polygonGroups, string[] materialGroups,
        string? defaultUvSet, DsfGraft? graft)
    {
        Id = id;
        Positions = positions;
        PolygonStart = polygonStart;
        CornerVertices = cornerVertices;
        PolygonGroup = polygonGroup;
        MaterialGroup = materialGroup;
        PolygonGroups = polygonGroups;
        MaterialGroups = materialGroups;
        DefaultUvSet = defaultUvSet;
        Graft = graft;
    }

    /// <summary>The geometry's id in the file (for messages; not unique across products).</summary>
    public string Id { get; }

    /// <summary>Vertex positions in cm, x, y, z interleaved.</summary>
    public float[] Positions { get; }

    public int VertexCount => Positions.Length / 3;

    /// <summary>Start of each polygon in <see cref="CornerVertices"/>; one extra entry at the end.</summary>
    public int[] PolygonStart { get; }

    public int PolygonCount => PolygonStart.Length - 1;

    /// <summary>The vertex at each polygon corner, all polygons back to back.</summary>
    public int[] CornerVertices { get; }

    public int CornerCount => CornerVertices.Length;

    /// <summary>Index into <see cref="PolygonGroups"/> per polygon.</summary>
    public int[] PolygonGroup { get; }

    /// <summary>Index into <see cref="MaterialGroups"/> per polygon (the surface: Face, Torso, ...).</summary>
    public int[] MaterialGroup { get; }

    public string[] PolygonGroups { get; }

    public string[] MaterialGroups { get; }

    /// <summary>The <c>default_uv_set</c> URL as stored (percent-encoded), or null.</summary>
    public string? DefaultUvSet { get; }

    /// <summary>Geograft data, or null for a plain figure.</summary>
    public DsfGraft? Graft { get; }

    public int CornersOf(int polygon) => PolygonStart[polygon + 1] - PolygonStart[polygon];

    /// <summary>The corner indices of one polygon.</summary>
    public ReadOnlySpan<int> PolygonCorners(int polygon) =>
        CornerVertices.AsSpan(PolygonStart[polygon], CornersOf(polygon));

    /// <summary>The material group index named <paramref name="name"/> (case-insensitive), or -1.</summary>
    public int MaterialGroupIndex(string name) =>
        Array.FindIndex(MaterialGroups, g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Splits every polygon into triangles the way the converter prototype did: a quad becomes
    /// corners (0,1,2) and (0,2,3); a larger polygon fans out from corner 0 the same way. Results
    /// are corner indices, so both the vertex and the UV of each triangle corner can be looked up.
    /// </summary>
    public DsfTriangles Triangulate()
    {
        var count = 0;
        for (var p = 0; p < PolygonCount; p++)
            count += CornersOf(p) - 2;
        var corners = new int[count * 3];
        var polygons = new int[count];
        var t = 0;
        for (var p = 0; p < PolygonCount; p++)
        {
            var start = PolygonStart[p];
            var n = CornersOf(p);
            for (var k = 1; k < n - 1; k++)
            {
                corners[3 * t] = start;
                corners[3 * t + 1] = start + k;
                corners[3 * t + 2] = start + k + 1;
                polygons[t] = p;
                t++;
            }
        }
        return new DsfTriangles(corners, polygons);
    }
}

/// <summary>Triangles from <see cref="DsfGeometry.Triangulate"/>.</summary>
/// <param name="Corners">Three corner indices (into <see cref="DsfGeometry.CornerVertices"/>) per triangle.</param>
/// <param name="Polygon">The source polygon of each triangle.</param>
public sealed record DsfTriangles(int[] Corners, int[] Polygon)
{
    public int Count => Polygon.Length;
}

/// <summary>
/// Geograft data (<c>graft</c> in the geometry). A graft replaces some of the target figure's
/// polygons with its own mesh and welds its border to the figure's vertices.
/// </summary>
public sealed class DsfGraft
{
    internal DsfGraft(int targetVertexCount, int targetPolygonCount, int[] graftVertices,
        int[] figureVertices, int[] hiddenPolygons)
    {
        TargetVertexCount = targetVertexCount;
        TargetPolygonCount = targetPolygonCount;
        GraftVertices = graftVertices;
        FigureVertices = figureVertices;
        HiddenPolygons = hiddenPolygons;
    }

    /// <summary>The target figure's vertex count; it must match the figure, or the graft is for another one.</summary>
    public int TargetVertexCount { get; }

    /// <summary>The target figure's polygon count, checked the same way.</summary>
    public int TargetPolygonCount { get; }

    /// <summary>Graft side of each welded pair (<c>vertex_pairs</c>), parallel to <see cref="FigureVertices"/>.</summary>
    public int[] GraftVertices { get; }

    /// <summary>Figure side of each welded pair.</summary>
    public int[] FigureVertices { get; }

    /// <summary>Figure polygons the graft hides (replaces).</summary>
    public int[] HiddenPolygons { get; }

    /// <summary>True when this graft fits <paramref name="figure"/> by its vertex and polygon counts.</summary>
    public bool Fits(DsfGeometry figure) =>
        figure.VertexCount == TargetVertexCount && figure.PolygonCount == TargetPolygonCount;
}
