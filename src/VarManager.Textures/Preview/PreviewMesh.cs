using System.Numerics;
using VarManager.Core.SkinPresets;
using VarManager.Textures.Daz;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Preview;

/// <summary>What a preview triangle is drawn as: a skin region (with that region's slot maps) or an eye part.</summary>
public enum PreviewPart : byte
{
    Face = 0,
    Torso = 1,
    Limbs = 2,
    Genitals = 3,
    Sclera = 4,
    Iris = 5,
    Pupil = 6,
}

/// <summary>
/// The triangle mesh the desktop preview draws (T13-5): positions and smooth normals per vertex, a UV and
/// a smooth tangent frame per UV corner, and per triangle which part it is. Built at run time from the
/// user's own G2F .dsf files (texture rule 7: nothing read from them is stored), or from plain arrays for
/// procedural tests.
/// </summary>
public sealed class PreviewMesh
{
    private PreviewMesh(float[] positions, float[] normals, int[] triangleVertex, int[] triangleUv, float[] uvs,
        float[] tangents, float[] bitangents, PreviewPart[] parts)
    {
        Positions = positions;
        Normals = normals;
        TriangleVertex = triangleVertex;
        TriangleUv = triangleUv;
        Uvs = uvs;
        Tangents = tangents;
        Bitangents = bitangents;
        Parts = parts;
    }

    /// <summary>x, y, z per vertex (cm for a DAZ figure; y up, the figure faces +z).</summary>
    public float[] Positions { get; }

    /// <summary>Smooth unit normal per vertex, pointing out of the body.</summary>
    public float[] Normals { get; }

    /// <summary>Three vertex indices per triangle.</summary>
    public int[] TriangleVertex { get; }

    /// <summary>Three UV-corner indices per triangle (into <see cref="Uvs"/>, <see cref="Tangents"/>, <see cref="Bitangents"/>).</summary>
    public int[] TriangleUv { get; }

    /// <summary>u, v per UV corner (v up).</summary>
    public float[] Uvs { get; }

    /// <summary>Direction of +u on the surface per UV corner (smoothed, not normalized to the normal).</summary>
    public float[] Tangents { get; }

    /// <summary>Direction of +v on the surface per UV corner.</summary>
    public float[] Bitangents { get; }

    public PreviewPart[] Parts { get; }

    public int TriangleCount => Parts.Length;

    public int VertexCount => Positions.Length / 3;

    public Vector3 Position(int vertex) => new(Positions[3 * vertex], Positions[3 * vertex + 1], Positions[3 * vertex + 2]);

    /// <summary>The bounding box of the vertices of <paramref name="part"/>'s triangles; null when it has none.</summary>
    public (Vector3 Min, Vector3 Max)? Bounds(params PreviewPart[] part)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var any = false;
        for (var t = 0; t < TriangleCount; t++)
        {
            if (part.Length > 0 && Array.IndexOf(part, Parts[t]) < 0)
                continue;
            for (var k = 0; k < 3; k++)
            {
                var p = Position(TriangleVertex[3 * t + k]);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
                any = true;
            }
        }
        return any ? (min, max) : null;
    }

    /// <summary>
    /// A mesh from plain arrays: vertex positions, three vertex indices per triangle, a u, v pair per
    /// triangle corner (six floats per triangle) and the part of each triangle. Corners with the same
    /// vertex and the same UV share a tangent frame; normals are smoothed per vertex and turned to point
    /// outwards when the triangles wind the other way.
    /// </summary>
    public static PreviewMesh Create(float[] positions, int[] triangleVertex, float[] cornerUv, PreviewPart[] parts)
    {
        var n = parts.Length;
        if (triangleVertex.Length != 3 * n || cornerUv.Length != 6 * n)
            throw new ArgumentException("Expected three vertices and three UVs per triangle.");
        var keys = new Dictionary<(int, float, float), int>();
        var uvs = new List<float>();
        var triangleUv = new int[3 * n];
        for (var i = 0; i < 3 * n; i++)
        {
            var key = (triangleVertex[i], cornerUv[2 * i], cornerUv[2 * i + 1]);
            if (!keys.TryGetValue(key, out var id))
            {
                id = uvs.Count / 2;
                keys.Add(key, id);
                uvs.Add(cornerUv[2 * i]);
                uvs.Add(cornerUv[2 * i + 1]);
            }
            triangleUv[i] = id;
        }
        return Build(positions, triangleVertex, triangleUv, [.. uvs], parts);
    }

    /// <summary>
    /// The G2F figure with a UV set: the face, torso and limbs tiles (material groups from
    /// <see cref="VamTileTable"/>) and the sclera, irises and pupils. Eyelashes, cornea, teeth, mouth and
    /// the other inner or transparent surfaces aren't drawn. The genitals tile is a separate graft mesh VaM
    /// brings itself (no .dsf has it), so the figure's own polygons there show the torso tile.
    /// </summary>
    public static PreviewMesh FromDsf(DsfGeometry geometry, DsfUvSet uvSet, VamTileTable? tiles = null)
    {
        tiles ??= VamTileTable.Default;
        var partOfGroup = new int[geometry.MaterialGroups.Length];
        Array.Fill(partOfGroup, -1);
        foreach (var (tileName, part) in new[] { ("face", PreviewPart.Face), ("torso", PreviewPart.Torso), ("limbs", PreviewPart.Limbs) })
        {
            var tile = tiles.Tiles.FirstOrDefault(t => t.Name.Equals(tileName, StringComparison.OrdinalIgnoreCase) && t.Mesh == VamTile.FigureMesh);
            if (tile is null)
                continue;
            foreach (var group in tile.MaterialGroups)
            {
                var index = geometry.MaterialGroupIndex(group);
                if (index >= 0)
                    partOfGroup[index] = (int)part;
            }
        }
        foreach (var (group, part) in new[] { ("Sclera", PreviewPart.Sclera), ("Irises", PreviewPart.Iris), ("Pupils", PreviewPart.Pupil) })
        {
            var index = geometry.MaterialGroupIndex(group);
            if (index >= 0)
                partOfGroup[index] = (int)part;
        }

        var cornerUv = uvSet.CornerUvIndices(geometry);
        var all = geometry.Triangulate();
        var vertices = new List<int>();
        var uvIndex = new List<int>();
        var parts = new List<PreviewPart>();
        for (var t = 0; t < all.Count; t++)
        {
            var part = partOfGroup[geometry.MaterialGroup[all.Polygon[t]]];
            if (part < 0)
                continue;
            for (var k = 0; k < 3; k++)
            {
                var corner = all.Corners[3 * t + k];
                vertices.Add(geometry.CornerVertices[corner]);
                uvIndex.Add(cornerUv[corner]);
            }
            parts.Add((PreviewPart)part);
        }

        // UV corners are keyed by (vertex, UV index): a seam vertex gets one frame per side.
        var keys = new Dictionary<(int, int), int>();
        var uvs = new List<float>();
        var triangleUv = new int[uvIndex.Count];
        for (var i = 0; i < uvIndex.Count; i++)
        {
            var key = (vertices[i], uvIndex[i]);
            if (!keys.TryGetValue(key, out var id))
            {
                id = uvs.Count / 2;
                keys.Add(key, id);
                uvs.Add(uvSet.U(uvIndex[i]));
                uvs.Add(uvSet.V(uvIndex[i]));
            }
            triangleUv[i] = id;
        }
        return Build(geometry.Positions, [.. vertices], triangleUv, [.. uvs], [.. parts]);
    }

    private static PreviewMesh Build(float[] positions, int[] triangleVertex, int[] triangleUv, float[] uvs, PreviewPart[] parts)
    {
        var n = parts.Length;
        var vertexCount = positions.Length / 3;
        var normals = new float[positions.Length];
        var tangents = new float[uvs.Length / 2 * 3];
        var bitangents = new float[uvs.Length / 2 * 3];
        double volume = 0;
        for (var t = 0; t < n; t++)
        {
            int a = triangleVertex[3 * t], b = triangleVertex[3 * t + 1], c = triangleVertex[3 * t + 2];
            var pa = P(positions, a);
            var pb = P(positions, b);
            var pc = P(positions, c);
            var e1 = pb - pa;
            var e2 = pc - pa;
            var face = Vector3.Cross(e1, e2); // length = 2 × area: area-weighted sum
            volume += Vector3.Dot(pa, Vector3.Cross(pb, pc));
            Add(normals, a, face);
            Add(normals, b, face);
            Add(normals, c, face);

            int ua = triangleUv[3 * t], ub = triangleUv[3 * t + 1], uc = triangleUv[3 * t + 2];
            float du1 = uvs[2 * ub] - uvs[2 * ua], dv1 = uvs[2 * ub + 1] - uvs[2 * ua + 1];
            float du2 = uvs[2 * uc] - uvs[2 * ua], dv2 = uvs[2 * uc + 1] - uvs[2 * ua + 1];
            var det = du1 * dv2 - du2 * dv1;
            if (MathF.Abs(det) < 1e-12f)
                continue;
            var r = 1f / det;
            var tangent = (e1 * dv2 - e2 * dv1) * r;
            var bitangent = (e2 * du1 - e1 * du2) * r;
            var weight = face.Length();
            tangent = SafeNormalize(tangent) * weight;
            bitangent = SafeNormalize(bitangent) * weight;
            foreach (var uv in new[] { ua, ub, uc })
            {
                Add(tangents, uv, tangent);
                Add(bitangents, uv, bitangent);
            }
        }

        // Inward-wound meshes (negative enclosed volume) get their normals turned around.
        var sign = volume < 0 ? -1f : 1f;
        for (var v = 0; v < vertexCount; v++)
        {
            var normal = SafeNormalize(P(normals, v)) * sign;
            normals[3 * v] = normal.X;
            normals[3 * v + 1] = normal.Y;
            normals[3 * v + 2] = normal.Z;
        }
        for (var i = 0; i < tangents.Length / 3; i++)
        {
            var tangent = SafeNormalize(P(tangents, i));
            var bitangent = SafeNormalize(P(bitangents, i));
            tangents[3 * i] = tangent.X;
            tangents[3 * i + 1] = tangent.Y;
            tangents[3 * i + 2] = tangent.Z;
            bitangents[3 * i] = bitangent.X;
            bitangents[3 * i + 1] = bitangent.Y;
            bitangents[3 * i + 2] = bitangent.Z;
        }
        return new PreviewMesh(positions, normals, triangleVertex, triangleUv, uvs, tangents, bitangents, parts);
    }

    private static Vector3 P(float[] a, int i) => new(a[3 * i], a[3 * i + 1], a[3 * i + 2]);

    private static void Add(float[] a, int i, Vector3 v)
    {
        a[3 * i] += v.X;
        a[3 * i + 1] += v.Y;
        a[3 * i + 2] += v.Z;
    }

    private static Vector3 SafeNormalize(Vector3 v)
    {
        var length = v.Length();
        return length > 1e-20f ? v / length : Vector3.Zero;
    }

    /// <summary>The skin region whose slot maps a part uses, or null for an eye part.</summary>
    public static SkinRegion? RegionOf(PreviewPart part) => part switch
    {
        PreviewPart.Face => SkinRegion.Face,
        PreviewPart.Torso => SkinRegion.Torso,
        PreviewPart.Limbs => SkinRegion.Limbs,
        PreviewPart.Genitals => SkinRegion.Genitals,
        _ => null,
    };
}
