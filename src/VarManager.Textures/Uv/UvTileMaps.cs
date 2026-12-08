using VarManager.Textures.Imaging;

namespace VarManager.Textures.Uv;

/// <summary>
/// The derived UV data of one VaM tile at one resolution (docs/phase2/SPEC.md 4.2): which mesh
/// triangle covers each texel, and from that the island map, surface map, position map and frame
/// map. Built by <see cref="UvTileMapBuilder"/>, cached by <see cref="UvMapCache"/>.
/// </summary>
/// <remarks>
/// Per texel only the covering triangle is stored (<see cref="Triangle"/>); island and surface ids
/// are per-triangle lookups made into full maps once. Frame data is constant over a triangle, so it
/// is kept per triangle and expanded into an image only when asked. Positions are interpolated per
/// texel on request. That keeps a 4096 tile at a few hundred MB instead of close to a GB.
/// <para>
/// Image conventions: row 0 is the top of the texture (v = 1), texel (x, y) has its center at
/// u = (x + 0.5) / width, v = 1 − (y + 0.5) / height, as VaM and the converter prototype sample it.
/// </para>
/// </remarks>
public sealed class UvTileMaps
{
    internal UvTileMaps(string tile, int resolution, string[] surfaceNames, int islandCount,
        int[] trianglePolygon, int[] triangleIsland, int[] triangleSurface, float[] triangleUv,
        float[] trianglePositions, int[] triangle)
    {
        Tile = tile;
        Resolution = resolution;
        SurfaceNames = surfaceNames;
        IslandCount = islandCount;
        TrianglePolygon = trianglePolygon;
        TriangleIsland = triangleIsland;
        TriangleSurface = triangleSurface;
        TriangleUv = triangleUv;
        TrianglePositions = trianglePositions;
        Triangle = triangle;

        var n = trianglePolygon.Length;
        FrameU = new float[3 * n];
        FrameV = new float[3 * n];
        TexelSizeMm = new float[n];
        for (var t = 0; t < n; t++)
            ComputeFrame(t);

        Island = new int[triangle.Length];
        Surface = new int[triangle.Length];
        Parallel.For(0, resolution, y =>
        {
            for (int i = y * resolution, end = i + resolution; i < end; i++)
            {
                var t = Triangle[i];
                Island[i] = t < 0 ? -1 : TriangleIsland[t];
                Surface[i] = t < 0 ? -1 : TriangleSurface[t];
            }
        });
    }

    /// <summary>The tile name from the tile table (face, torso, limbs, genitals).</summary>
    public string Tile { get; }

    /// <summary>Width and height in texels.</summary>
    public int Resolution { get; }

    public int Width => Resolution;

    public int Height => Resolution;

    public int TexelCount => Resolution * Resolution;

    /// <summary>The material group names of the source mesh; <see cref="Surface"/> indexes into it.</summary>
    public string[] SurfaceNames { get; }

    /// <summary>Number of UV islands; island ids run 0 .. IslandCount − 1.</summary>
    public int IslandCount { get; }

    /// <summary>Per texel: the tile triangle covering its center, or −1 for the gutter.</summary>
    public int[] Triangle { get; }

    /// <summary>Per texel: the UV island id, or −1 for the gutter (the island map).</summary>
    public int[] Island { get; }

    /// <summary>Per texel: the material group index into <see cref="SurfaceNames"/>, or −1 (the surface map).</summary>
    public int[] Surface { get; }

    public int TriangleCount => TrianglePolygon.Length;

    /// <summary>Per tile triangle: the source mesh polygon (the converter's hop A starts here, SPEC 15.4).</summary>
    public int[] TrianglePolygon { get; }

    public int[] TriangleIsland { get; }

    public int[] TriangleSurface { get; }

    /// <summary>Per tile triangle: u, v of its three corners (6 values), in UV units.</summary>
    public float[] TriangleUv { get; }

    /// <summary>Per tile triangle: x, y, z of its three corners in cm (9 values).</summary>
    public float[] TrianglePositions { get; }

    /// <summary>Per tile triangle: unit 3D direction of +U (3 values).</summary>
    public float[] FrameU { get; }

    /// <summary>Per tile triangle: unit 3D direction of +V, texture "up" (3 values).</summary>
    public float[] FrameV { get; }

    /// <summary>Per tile triangle: edge length of one texel on the mesh in mm, sqrt(3D area ÷ texel area).</summary>
    public float[] TexelSizeMm { get; }

    public bool IsIsland(int x, int y) => Triangle[y * Resolution + x] >= 0;

    /// <summary>A 0/1 mask of island texels, for tools that take a mask image.</summary>
    public PlanarImage IslandMask()
    {
        var mask = new float[TexelCount];
        for (var i = 0; i < mask.Length; i++)
            mask[i] = Triangle[i] >= 0 ? 1f : 0f;
        return PlanarImage.FromPlanes(Resolution, Resolution, mask);
    }

    /// <summary>
    /// The barycentric coordinates of texel (x, y)'s center in its triangle, or false in the gutter.
    /// Weights belong to the triangle's corners 0, 1, 2 and sum to 1.
    /// </summary>
    public bool TryGetBarycentric(int x, int y, out float w0, out float w1, out float w2)
    {
        var t = Triangle[y * Resolution + x];
        if (t < 0)
        {
            w0 = w1 = w2 = 0;
            return false;
        }
        Barycentric(t, (x + 0.5f) / Resolution, 1f - (y + 0.5f) / Resolution, out w0, out w1, out w2);
        return true;
    }

    internal void Barycentric(int t, float u, float v, out float w0, out float w1, out float w2)
    {
        var o = 6 * t;
        float u0 = TriangleUv[o], v0 = TriangleUv[o + 1], u1 = TriangleUv[o + 2], v1 = TriangleUv[o + 3], u2 = TriangleUv[o + 4], v2 = TriangleUv[o + 5];
        var d = (v1 - v2) * (u0 - u2) + (u2 - u1) * (v0 - v2);
        w0 = ((v1 - v2) * (u - u2) + (u2 - u1) * (v - v2)) / d;
        w1 = ((v2 - v0) * (u - u2) + (u0 - u2) * (v - v2)) / d;
        w2 = 1f - w0 - w1;
    }

    /// <summary>
    /// The position map (SPEC 4.2): x, y, z in cm on the source mesh per texel, interpolated in its
    /// triangle; 0 in the gutter (check <see cref="Island"/>). Three planes, built on each call.
    /// </summary>
    public PlanarImage PositionMap()
    {
        var image = new PlanarImage(Resolution, Resolution, 3);
        float[] px = image[0], py = image[1], pz = image[2];
        Parallel.For(0, Resolution, y =>
        {
            for (var x = 0; x < Resolution; x++)
            {
                var i = y * Resolution + x;
                var t = Triangle[i];
                if (t < 0)
                    continue;
                Barycentric(t, (x + 0.5f) / Resolution, 1f - (y + 0.5f) / Resolution, out var w0, out var w1, out var w2);
                var o = 9 * t;
                var p = TrianglePositions;
                px[i] = w0 * p[o] + w1 * p[o + 3] + w2 * p[o + 6];
                py[i] = w0 * p[o + 1] + w1 * p[o + 4] + w2 * p[o + 7];
                pz[i] = w0 * p[o + 2] + w1 * p[o + 5] + w2 * p[o + 8];
            }
        });
        return image;
    }

    /// <summary>
    /// The frame map (SPEC 4.2) as seven planes: +U direction (x, y, z), +V direction (x, y, z), and
    /// texel size in mm; all 0 in the gutter. Built on each call; per-triangle values are in
    /// <see cref="FrameU"/>, <see cref="FrameV"/> and <see cref="TexelSizeMm"/>.
    /// </summary>
    public PlanarImage FrameMap()
    {
        var image = new PlanarImage(Resolution, Resolution, 7);
        Parallel.For(0, Resolution, y =>
        {
            for (int i = y * Resolution, end = i + Resolution; i < end; i++)
            {
                var t = Triangle[i];
                if (t < 0)
                    continue;
                for (var c = 0; c < 3; c++)
                {
                    image.Planes[c][i] = FrameU[3 * t + c];
                    image.Planes[3 + c][i] = FrameV[3 * t + c];
                }
                image.Planes[6][i] = TexelSizeMm[t];
            }
        });
        return image;
    }

    /// <summary>
    /// dP/du and dP/dv of a triangle (P = P0 + (u − u0)·Tu + (v − v0)·Tv), normalised; texel size
    /// from the area ratio. A triangle degenerate in UV or 3D gets a zero frame: it never covers a
    /// texel anyway.
    /// </summary>
    private void ComputeFrame(int t)
    {
        var uv = TriangleUv;
        var p = TrianglePositions;
        int o = 6 * t, q = 9 * t;
        float du1 = uv[o + 2] - uv[o], dv1 = uv[o + 3] - uv[o + 1];
        float du2 = uv[o + 4] - uv[o], dv2 = uv[o + 5] - uv[o + 1];
        var det = du1 * dv2 - du2 * dv1;
        if (MathF.Abs(det) < 1e-14f)
            return;
        Span<float> e1 = [p[q + 3] - p[q], p[q + 4] - p[q + 1], p[q + 5] - p[q + 2]];
        Span<float> e2 = [p[q + 6] - p[q], p[q + 7] - p[q + 1], p[q + 8] - p[q + 2]];
        Span<float> tu = stackalloc float[3];
        Span<float> tv = stackalloc float[3];
        for (var c = 0; c < 3; c++)
        {
            tu[c] = (e1[c] * dv2 - e2[c] * dv1) / det;
            tv[c] = (e2[c] * du1 - e1[c] * du2) / det;
        }
        Normalize(tu, FrameU.AsSpan(3 * t, 3));
        Normalize(tv, FrameV.AsSpan(3 * t, 3));

        var cx = e1[1] * e2[2] - e1[2] * e2[1];
        var cy = e1[2] * e2[0] - e1[0] * e2[2];
        var cz = e1[0] * e2[1] - e1[1] * e2[0];
        var area3DMm2 = 0.5f * MathF.Sqrt(cx * cx + cy * cy + cz * cz) * 100f;
        var areaTexels = 0.5f * MathF.Abs(det) * Resolution * (float)Resolution;
        TexelSizeMm[t] = MathF.Sqrt(area3DMm2 / areaTexels);
    }

    private static void Normalize(ReadOnlySpan<float> v, Span<float> into)
    {
        var length = MathF.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        if (length <= 0)
            return;
        for (var c = 0; c < 3; c++)
            into[c] = v[c] / length;
    }
}
