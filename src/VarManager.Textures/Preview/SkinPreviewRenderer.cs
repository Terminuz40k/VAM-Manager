using System.Diagnostics;
using System.Numerics;
using VarManager.Core.SkinPresets;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Preview;

/// <summary>
/// What a camera sees of the mesh, with every map already sampled (T13-5): one entry per covered pixel
/// of the render buffer, in camera space (x right, y up, z towards the viewer). Built once per camera or
/// size change by <see cref="SkinPreviewRenderer.Rasterize"/>; every slider change only re-shades it,
/// which is plain arithmetic per pixel and no texture reads.
/// </summary>
public sealed class PreviewSurface
{
    internal PreviewSurface(int outputWidth, int outputHeight, int supersample, int count)
    {
        OutputWidth = outputWidth;
        OutputHeight = outputHeight;
        Supersample = supersample;
        Count = count;
        Pixel = new int[count];
        Fixed = new bool[count];
        DiffR = new float[count];
        DiffG = new float[count];
        DiffB = new float[count];
        Keep = new float[count];
        OverR = new float[count];
        OverG = new float[count];
        OverB = new float[count];
        SpecR = new float[count];
        SpecG = new float[count];
        SpecB = new float[count];
        GlossTex = new float[count];
        Nx = new float[count];
        Ny = new float[count];
        Nz = new float[count];
        Dx = new float[count];
        Dy = new float[count];
        Dz = new float[count];
        Tz = new float[count];
        Vx = new float[count];
        Vy = new float[count];
        Vz = new float[count];
    }

    public int OutputWidth { get; }

    public int OutputHeight { get; }

    /// <summary>Render samples per output pixel along each axis.</summary>
    public int Supersample { get; }

    public int Width => OutputWidth * Supersample;

    public int Height => OutputHeight * Supersample;

    /// <summary>Covered render pixels.</summary>
    public int Count { get; }

    /// <summary>How long the rasterize and sampling took.</summary>
    public double Milliseconds { get; internal set; }

    internal int[] Pixel { get; }

    /// <summary>An eye part: fixed material, no slot maps or sliders.</summary>
    internal bool[] Fixed { get; }

    // Diffuse map as stored (sRGB, before the Diffuse Texture Offset).
    internal float[] DiffR { get; }
    internal float[] DiffG { get; }
    internal float[] DiffB { get; }

    // What remains of the tinted diffuse under Detail and Decal, and their composited colour (linear).
    internal float[] Keep { get; }
    internal float[] OverR { get; }
    internal float[] OverG { get; }
    internal float[] OverB { get; }

    // Specular map as stored (sRGB, before the Specular Texture Offset) and the gloss map.
    internal float[] SpecR { get; }
    internal float[] SpecG { get; }
    internal float[] SpecB { get; }
    internal float[] GlossTex { get; }

    // Smooth surface normal, the normal map's tangent-plane part and its z, and the unit vector to the eye.
    internal float[] Nx { get; }
    internal float[] Ny { get; }
    internal float[] Nz { get; }
    internal float[] Dx { get; }
    internal float[] Dy { get; }
    internal float[] Dz { get; }
    internal float[] Tz { get; }
    internal float[] Vx { get; }
    internal float[] Vy { get; }
    internal float[] Vz { get; }
}

/// <summary>A shaded preview picture: 8-bit BGRA rows, top row first, sRGB.</summary>
public sealed class SkinPreviewFrame
{
    internal SkinPreviewFrame(int width, int height, byte[] bgra, double milliseconds)
    {
        Width = width;
        Height = height;
        Bgra = bgra;
        Milliseconds = milliseconds;
    }

    public int Width { get; }

    public int Height { get; }

    public byte[] Bgra { get; }

    /// <summary>How long the shading took (the part a slider change costs).</summary>
    public double Milliseconds { get; }

    /// <summary>The picture as a 3-plane sRGB image (for review sheets and tests).</summary>
    public PlanarImage ToImage()
    {
        var image = new PlanarImage(Width, Height, 3);
        for (var i = 0; i < Width * Height; i++)
        {
            image.Planes[0][i] = Bgra[4 * i + 2] / 255f;
            image.Planes[1][i] = Bgra[4 * i + 1] / 255f;
            image.Planes[2][i] = Bgra[4 * i] / 255f;
        }
        return image;
    }
}

/// <summary>A light fixed to the camera: direction towards the light in camera space (x right, y up, z to the viewer), and linear colour.</summary>
public readonly record struct PreviewLight(Vector3 Direction, Vector3 Color);

/// <summary>
/// The preview's studio: three lights that turn with the camera (key, fill, rim), a soft sky and ground
/// ambient, and a neutral background. Constants are a starting point tuned on the review renders.
/// </summary>
public sealed record PreviewLighting
{
    public IReadOnlyList<PreviewLight> Lights { get; init; } =
    [
        new(Vector3.Normalize(new Vector3(-0.45f, 0.5f, 0.75f)), new Vector3(1.00f, 0.97f, 0.93f) * 1.25f),
        new(Vector3.Normalize(new Vector3(0.75f, 0.05f, 0.55f)), new Vector3(0.85f, 0.90f, 1.00f) * 0.35f),
        new(Vector3.Normalize(new Vector3(0.35f, 0.45f, -0.80f)), new Vector3(1.00f, 1.00f, 1.00f) * 0.70f),
    ];

    public Vector3 SkyAmbient { get; init; } = new(0.20f, 0.20f, 0.22f);

    public Vector3 GroundAmbient { get; init; } = new(0.10f, 0.09f, 0.08f);

    /// <summary>Reflection of the surroundings, scaled by the specular colour and the Fresnel term.</summary>
    public float EnvironmentSpecular { get; init; } = 0.08f;

    /// <summary>The background, sRGB.</summary>
    public Vector3 Background { get; init; } = new(0.30f, 0.30f, 0.31f);

    public static PreviewLighting Default { get; } = new();
}

/// <summary>
/// The Skin Builder's desktop preview renderer (T13-5, docs/phase2/SPEC.md 16.5): a CPU rasterizer and
/// shader that approximates VaM's skin material. Approximate by design; the final check stays in VaM.
/// <para>Two stages, so a slider change is cheap: <see cref="Rasterize"/> (on a camera, size or map
/// change) finds the surface under every pixel and samples the maps there; <see cref="Shade"/> (on every
/// slider change) lights those samples with the slider values. Both run on all cores; nothing touches
/// the GPU or the source files.</para>
/// </summary>
public static class SkinPreviewRenderer
{
    private const float NeutralDiffuse = 0.75f;
    private const float NeutralSpecular = 0.15f;
    private const float NeutralGloss = 0.3f;

    /// <summary>Scales the specular map × Specular Color × Intensity to the preview's light levels.</summary>
    public const float SpecularScale = 0.35f;

    /// <summary>The wrap of the Subsurface Color's lighting past the light's terminator.</summary>
    public const float SubsurfaceWrap = 0.5f;

    /// <summary>How much Specular Fresnel lifts the specular at grazing angles.</summary>
    public const float FresnelBoost = 4f;

    /// <summary>
    /// Normal map strength at a Bumpiness of 1. VaM's sliders run 0..1 with 0.1..0.2 for its own skins, so
    /// 1 is a strong exaggeration of the map.
    /// </summary>
    public const float BumpScale = 2.5f;

    /// <summary>
    /// Finds the surface under every pixel of a <paramref name="width"/> × <paramref name="height"/> view
    /// (rendered at <paramref name="supersample"/>² samples per pixel) and samples the slot maps there.
    /// </summary>
    public static PreviewSurface Rasterize(PreviewMesh mesh, PreviewMaps maps, PreviewCamera camera, int width, int height,
        int supersample = 1, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(supersample, 1);
        var watch = Stopwatch.StartNew();
        int w = width * supersample, h = height * supersample;

        var eye = camera.Eye;
        var forward = Vector3.Normalize(camera.Target - eye);
        var right = Vector3.Cross(forward, Vector3.UnitY);
        right = right.LengthSquared() < 1e-8f ? Vector3.UnitX : Vector3.Normalize(right);
        var up = Vector3.Cross(right, forward);
        var focal = h / 2f / MathF.Tan(camera.FieldOfView / 2 * MathF.PI / 180);
        const float near = 1f;

        // Vertices to screen.
        var vertexCount = mesh.VertexCount;
        var sx = new float[vertexCount];
        var sy = new float[vertexCount];
        var sz = new float[vertexCount];
        Parallel.For(0, vertexCount, v =>
        {
            var c = mesh.Position(v) - eye;
            var z = Vector3.Dot(c, forward);
            sz[v] = z;
            if (z < near)
                return;
            sx[v] = w / 2f + focal * Vector3.Dot(c, right) / z;
            sy[v] = h / 2f - focal * Vector3.Dot(c, up) / z;
        });

        // Triangles into horizontal bands, so bands rasterize in parallel without sharing a pixel.
        const int bandRows = 16;
        var bandCount = (h + bandRows - 1) / bandRows;
        var bands = new List<int>[bandCount];
        for (var b = 0; b < bandCount; b++)
            bands[b] = [];
        var lodBase = new float[mesh.TriangleCount];
        for (var t = 0; t < mesh.TriangleCount; t++)
        {
            int a = mesh.TriangleVertex[3 * t], b = mesh.TriangleVertex[3 * t + 1], c = mesh.TriangleVertex[3 * t + 2];
            if (sz[a] < near || sz[b] < near || sz[c] < near)
                continue;
            var area = (sx[b] - sx[a]) * (sy[c] - sy[a]) - (sx[c] - sx[a]) * (sy[b] - sy[a]);
            if (MathF.Abs(area) < 1e-6f)
                continue;
            var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(sy[a], MathF.Min(sy[b], sy[c]))));
            var maxY = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(sy[a], MathF.Max(sy[b], sy[c]))));
            var minX = MathF.Min(sx[a], MathF.Min(sx[b], sx[c]));
            var maxX = MathF.Max(sx[a], MathF.Max(sx[b], sx[c]));
            if (minY > maxY || maxX < 0 || minX > w)
                continue;
            int ua = mesh.TriangleUv[3 * t], ub = mesh.TriangleUv[3 * t + 1], uc = mesh.TriangleUv[3 * t + 2];
            var uvArea = MathF.Abs((mesh.Uvs[2 * ub] - mesh.Uvs[2 * ua]) * (mesh.Uvs[2 * uc + 1] - mesh.Uvs[2 * ua + 1])
                - (mesh.Uvs[2 * uc] - mesh.Uvs[2 * ua]) * (mesh.Uvs[2 * ub + 1] - mesh.Uvs[2 * ua + 1]));
            // Texels per render pixel as a mip level, before log2 of the map's size is added at sampling.
            lodBase[t] = 0.5f * MathF.Log2(MathF.Max(uvArea, 1e-12f) / MathF.Abs(area));
            for (var band = minY / bandRows; band <= maxY / bandRows; band++)
                bands[band].Add(t);
        }

        var triangle = new int[w * h];
        Array.Fill(triangle, -1);
        var bary1 = new float[w * h];
        var bary2 = new float[w * h];
        Parallel.For(0, bandCount, new ParallelOptions { CancellationToken = cancellationToken }, band =>
        {
            var y0 = band * bandRows;
            var y1 = Math.Min(h, y0 + bandRows);
            var depth = new float[(y1 - y0) * w];
            foreach (var t in bands[band])
            {
                int a = mesh.TriangleVertex[3 * t], b = mesh.TriangleVertex[3 * t + 1], c = mesh.TriangleVertex[3 * t + 2];
                float ax = sx[a], ay = sy[a], bx = sx[b], by = sy[b], cx = sx[c], cy = sy[c];
                var area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
                var inv = 1f / area;
                float iza = 1f / sz[a], izb = 1f / sz[b], izc = 1f / sz[c];
                var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(ax, MathF.Min(bx, cx))));
                var maxX = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(ax, MathF.Max(bx, cx))));
                var minY = Math.Max(y0, (int)MathF.Floor(MathF.Min(ay, MathF.Min(by, cy))));
                var maxY = Math.Min(y1 - 1, (int)MathF.Ceiling(MathF.Max(ay, MathF.Max(by, cy))));
                for (var y = minY; y <= maxY; y++)
                {
                    var py = y + 0.5f;
                    for (var x = minX; x <= maxX; x++)
                    {
                        var px = x + 0.5f;
                        var w0 = ((bx - px) * (cy - py) - (cx - px) * (by - py)) * inv;
                        var w1 = ((cx - px) * (ay - py) - (ax - px) * (cy - py)) * inv;
                        var w2 = 1 - w0 - w1;
                        if (w0 < 0 || w1 < 0 || w2 < 0)
                            continue;
                        var iz = w0 * iza + w1 * izb + w2 * izc;
                        var d = (y - y0) * w + x;
                        if (iz <= depth[d])
                            continue;
                        depth[d] = iz;
                        var p = y * w + x;
                        triangle[p] = t;
                        bary1[p] = w1 * izb / iz;
                        bary2[p] = w2 * izc / iz;
                    }
                }
            }
        });

        var count = 0;
        for (var p = 0; p < triangle.Length; p++)
        {
            if (triangle[p] >= 0)
                count++;
        }
        var surface = new PreviewSurface(width, height, supersample, count);
        var k = 0;
        for (var p = 0; p < triangle.Length; p++)
        {
            if (triangle[p] >= 0)
                surface.Pixel[k++] = p;
        }

        var cameraZ = -forward;
        Parallel.For(0, count, new ParallelOptions { CancellationToken = cancellationToken }, i =>
            Sample(mesh, maps, surface, i, triangle, bary1, bary2, lodBase, eye, right, up, cameraZ));
        surface.Milliseconds = watch.Elapsed.TotalMilliseconds;
        return surface;
    }

    private static void Sample(PreviewMesh mesh, PreviewMaps maps, PreviewSurface s, int i, int[] triangle, float[] bary1,
        float[] bary2, float[] lodBase, Vector3 eye, Vector3 right, Vector3 up, Vector3 cameraZ)
    {
        var p = s.Pixel[i];
        var t = triangle[p];
        float b1 = bary1[p], b2 = bary2[p], b0 = 1 - b1 - b2;
        int va = mesh.TriangleVertex[3 * t], vb = mesh.TriangleVertex[3 * t + 1], vc = mesh.TriangleVertex[3 * t + 2];
        int ua = mesh.TriangleUv[3 * t], ub = mesh.TriangleUv[3 * t + 1], uc = mesh.TriangleUv[3 * t + 2];

        var position = mesh.Position(va) * b0 + mesh.Position(vb) * b1 + mesh.Position(vc) * b2;
        var normal = Vector3.Normalize(V3(mesh.Normals, va) * b0 + V3(mesh.Normals, vb) * b1 + V3(mesh.Normals, vc) * b2);
        var toEye = Vector3.Normalize(eye - position);
        // A surface seen from behind (through a gap in the mesh) is lit from the side that faces the viewer.
        if (Vector3.Dot(normal, toEye) < 0)
            normal = -normal;
        var u = mesh.Uvs[2 * ua] * b0 + mesh.Uvs[2 * ub] * b1 + mesh.Uvs[2 * uc] * b2;
        var v = mesh.Uvs[2 * ua + 1] * b0 + mesh.Uvs[2 * ub + 1] * b1 + mesh.Uvs[2 * uc + 1] * b2;

        var part = mesh.Parts[t];
        float dr, dg, db, sr, sg, sb, gloss, nx = 0, ny = 0, nz = 1, keep = 1, or = 0, og = 0, ob = 0;
        if (PreviewMesh.RegionOf(part) is { } region)
        {
            var lod = lodBase[t];
            if (maps[region, SkinMap.Diffuse] is { } diffuse)
                diffuse.Sample(u, v, lod + diffuse.Log2Size, out dr, out dg, out db, out _);
            else
                dr = dg = db = NeutralDiffuse;
            if (maps[region, SkinMap.Specular] is { } specular)
                specular.Sample(u, v, lod + specular.Log2Size, out sr, out sg, out sb, out _);
            else
                sr = sg = sb = NeutralSpecular;
            if (maps[region, SkinMap.Gloss] is { } glossMap)
                glossMap.Sample(u, v, lod + glossMap.Log2Size, out gloss, out _, out _, out _);
            else
                gloss = NeutralGloss;
            if (maps[region, SkinMap.Normal] is { } normalMap)
            {
                normalMap.Sample(u, v, lod + normalMap.Log2Size, out var r, out var g, out var b, out _);
                nx = 2 * r - 1;
                // VaM's convention (SPEC 5.2, O5): green = -V, unless the repo default ever changes.
                ny = NormalDefaults.VaM == NormalConvention.DirectX ? 1 - 2 * g : 2 * g - 1;
                nz = Math.Max(2 * b - 1, 0.05f);
            }
            // Detail, then Decal, composited over the tinted diffuse by their alpha.
            foreach (var kind in Overlays)
            {
                if (maps[region, kind] is not { } layer)
                    continue;
                layer.Sample(u, v, lod + layer.Log2Size, out var r, out var g, out var b, out var a);
                if (!layer.HasAlpha || a <= 0)
                    continue;
                keep *= 1 - a;
                or = or * (1 - a) + ToLinear(r) * a;
                og = og * (1 - a) + ToLinear(g) * a;
                ob = ob * (1 - a) + ToLinear(b) * a;
            }
        }
        else
        {
            s.Fixed[i] = true;
            (dr, dg, db) = part switch
            {
                PreviewPart.Sclera => (0.86f, 0.84f, 0.82f),
                PreviewPart.Iris => (0.36f, 0.30f, 0.24f),
                _ => (0.03f, 0.03f, 0.03f),
            };
            sr = sg = sb = 0.6f;
            gloss = 1;
        }

        // Tangent frame at the pixel, made orthonormal to the normal; +v keeps its own side (mirrored UVs).
        var tangent = V3(mesh.Tangents, ua) * b0 + V3(mesh.Tangents, ub) * b1 + V3(mesh.Tangents, uc) * b2;
        var bitangent = V3(mesh.Bitangents, ua) * b0 + V3(mesh.Bitangents, ub) * b1 + V3(mesh.Bitangents, uc) * b2;
        tangent -= normal * Vector3.Dot(normal, tangent);
        tangent = tangent.LengthSquared() > 1e-12f ? Vector3.Normalize(tangent) : Vector3.Zero;
        bitangent -= normal * Vector3.Dot(normal, bitangent) + tangent * Vector3.Dot(tangent, bitangent);
        bitangent = bitangent.LengthSquared() > 1e-12f ? Vector3.Normalize(bitangent) : Vector3.Zero;
        var detail = tangent * nx + bitangent * ny;

        s.DiffR[i] = dr;
        s.DiffG[i] = dg;
        s.DiffB[i] = db;
        s.Keep[i] = keep;
        s.OverR[i] = or;
        s.OverG[i] = og;
        s.OverB[i] = ob;
        s.SpecR[i] = sr;
        s.SpecG[i] = sg;
        s.SpecB[i] = sb;
        s.GlossTex[i] = gloss;
        s.Nx[i] = Vector3.Dot(normal, right);
        s.Ny[i] = Vector3.Dot(normal, up);
        s.Nz[i] = Vector3.Dot(normal, cameraZ);
        s.Dx[i] = Vector3.Dot(detail, right);
        s.Dy[i] = Vector3.Dot(detail, up);
        s.Dz[i] = Vector3.Dot(detail, cameraZ);
        s.Tz[i] = nz;
        s.Vx[i] = Vector3.Dot(toEye, right);
        s.Vy[i] = Vector3.Dot(toEye, up);
        s.Vz[i] = Vector3.Dot(toEye, cameraZ);
    }

    private static readonly SkinMap[] Overlays = [SkinMap.Detail, SkinMap.Decal];

    private static Vector3 V3(float[] a, int i) => new(a[3 * i], a[3 * i + 1], a[3 * i + 2]);

    /// <summary>
    /// Lights a surface with the slider values (the per-slider-change stage):
    /// <list type="bullet">
    /// <item>albedo = (diffuse map + Diffuse Texture Offset) × Skin Color, with Detail and Decal composited over it;</item>
    /// <item>diffuse light: Lambert on the normal map at Diffuse Bumpiness, plus the Subsurface Color as wrap lighting past the terminator;</item>
    /// <item>specular: (specular map + Specular Texture Offset) × Specular Color × Specular Intensity, a normalized
    /// Blinn-Phong lobe whose sharpness is 2^(1 + Gloss × (gloss map + Gloss Texture Offset)), on the normal map at
    /// Specular Bumpiness, lifted at grazing angles by Specular Fresnel.</item>
    /// </list>
    /// </summary>
    public static SkinPreviewFrame Shade(PreviewSurface surface, SkinShading shading, PreviewLighting? lighting = null)
    {
        var watch = Stopwatch.StartNew();
        lighting ??= PreviewLighting.Default;
        int w = surface.Width, h = surface.Height;
        var linear = new float[3 * w * h];
        var background = new Vector3(ToLinear(lighting.Background.X), ToLinear(lighting.Background.Y), ToLinear(lighting.Background.Z));
        for (var p = 0; p < w * h; p++)
        {
            linear[3 * p] = background.X;
            linear[3 * p + 1] = background.Y;
            linear[3 * p + 2] = background.Z;
        }

        var skin = ToLinear(SkinShading.HsvToRgb(shading.SkinColor));
        var specularColor = ToLinear(SkinShading.HsvToRgb(shading.SpecularColor)) * (shading.SpecularIntensity * SpecularScale);
        var subsurface = ToLinear(SkinShading.HsvToRgb(shading.SubsurfaceColor));
        var lights = lighting.Lights.ToArray();
        var gloss = MathF.Max(shading.Gloss, 0);
        var diffuseBump = shading.DiffuseBumpiness * BumpScale;
        var specularBump = shading.SpecularBumpiness * BumpScale;
        const float wrap = SubsurfaceWrap;
        var s = surface;

        Parallel.For(0, (s.Count + 4095) / 4096, chunk =>
        {
            var end = Math.Min(s.Count, (chunk + 1) * 4096);
            for (var i = chunk * 4096; i < end; i++)
            {
                var n = new Vector3(s.Nx[i], s.Ny[i], s.Nz[i]);
                var d = new Vector3(s.Dx[i], s.Dy[i], s.Dz[i]);
                var view = new Vector3(s.Vx[i], s.Vy[i], s.Vz[i]);
                Vector3 albedo, specular;
                Vector3 nd, ns;
                float power, sss;
                if (s.Fixed[i])
                {
                    albedo = new Vector3(ToLinear(s.DiffR[i]), ToLinear(s.DiffG[i]), ToLinear(s.DiffB[i]));
                    specular = new Vector3(0.12f);
                    power = 512;
                    nd = ns = n;
                    sss = 0;
                }
                else
                {
                    var offset = shading.DiffuseTextureOffset;
                    var tinted = new Vector3(
                        ToLinear(Math.Clamp(s.DiffR[i] + offset, 0f, 1f)),
                        ToLinear(Math.Clamp(s.DiffG[i] + offset, 0f, 1f)),
                        ToLinear(Math.Clamp(s.DiffB[i] + offset, 0f, 1f))) * skin;
                    albedo = tinted * s.Keep[i] + new Vector3(s.OverR[i], s.OverG[i], s.OverB[i]);
                    var so = shading.SpecularTextureOffset;
                    specular = new Vector3(
                        ToLinear(Math.Clamp(s.SpecR[i] + so, 0f, 1f)),
                        ToLinear(Math.Clamp(s.SpecG[i] + so, 0f, 1f)),
                        ToLinear(Math.Clamp(s.SpecB[i] + so, 0f, 1f))) * specularColor;
                    var g = Math.Clamp(s.GlossTex[i] + shading.GlossTextureOffset, 0f, 1f);
                    power = MathF.Pow(2, 1 + gloss * g);
                    nd = Bumped(n, d, s.Tz[i], diffuseBump);
                    ns = Bumped(n, d, s.Tz[i], specularBump);
                    sss = 1;
                }

                var nv = Math.Clamp(Vector3.Dot(ns, view), 0f, 1f);
                var fresnel = 1 + (s.Fixed[i] ? 1 : shading.SpecularFresnel) * FresnelBoost * Pow5(1 - nv);
                var normalization = (power + 2) / 8;
                var diffuseLight = Vector3.Lerp(lighting.GroundAmbient, lighting.SkyAmbient, 0.5f + 0.5f * nd.Y);
                var specularLight = new Vector3(lighting.EnvironmentSpecular * fresnel);
                foreach (var light in lights)
                {
                    var l = light.Direction;
                    var ndl = Vector3.Dot(nd, l);
                    var lambert = MathF.Max(ndl, 0);
                    var wrapped = MathF.Max((ndl + wrap) / (1 + wrap), 0);
                    diffuseLight += light.Color * (new Vector3(lambert) + subsurface * ((wrapped - lambert) * sss));

                    var nsl = Vector3.Dot(ns, l);
                    if (nsl <= 0)
                        continue;
                    var half = Vector3.Normalize(l + view);
                    var nh = MathF.Max(Vector3.Dot(ns, half), 0);
                    // Fades the lobe in over the first few degrees above the horizon, so bumps don't sparkle on the dark side.
                    var horizon = MathF.Min(1, nsl * 4);
                    specularLight += light.Color * (normalization * MathF.Pow(nh, power) * fresnel * horizon);
                }
                var color = albedo * diffuseLight + specular * specularLight;
                var p = s.Pixel[i];
                linear[3 * p] = color.X;
                linear[3 * p + 1] = color.Y;
                linear[3 * p + 2] = color.Z;
            }
        });

        var frame = Resolve(linear, surface);
        return new SkinPreviewFrame(surface.OutputWidth, surface.OutputHeight, frame, watch.Elapsed.TotalMilliseconds);
    }

    private static Vector3 Bumped(Vector3 n, Vector3 d, float z, float strength)
    {
        var bumped = n * z + d * strength;
        var length = bumped.Length();
        return length > 1e-12f ? bumped / length : n;
    }

    private static float Pow5(float x)
    {
        var x2 = x * x;
        return x2 * x2 * x;
    }

    private static byte[] Resolve(float[] linear, PreviewSurface surface)
    {
        int ow = surface.OutputWidth, oh = surface.OutputHeight, ss = surface.Supersample, w = surface.Width;
        var bgra = new byte[ow * oh * 4];
        var scale = 1f / (ss * ss);
        Parallel.For(0, oh, y =>
        {
            for (var x = 0; x < ow; x++)
            {
                float r = 0, g = 0, b = 0;
                for (var j = 0; j < ss; j++)
                {
                    var row = (y * ss + j) * w;
                    for (var k = 0; k < ss; k++)
                    {
                        var p = 3 * (row + x * ss + k);
                        r += Tone(linear[p]);
                        g += Tone(linear[p + 1]);
                        b += Tone(linear[p + 2]);
                    }
                }
                var o = 4 * (y * ow + x);
                bgra[o] = Encode(b * scale);
                bgra[o + 1] = Encode(g * scale);
                bgra[o + 2] = Encode(r * scale);
                bgra[o + 3] = 255;
            }
        });
        return bgra;
    }

    /// <summary>A soft shoulder above 0.8, so bright highlights roll off instead of clipping flat.</summary>
    private static float Tone(float x)
    {
        if (!(x > 0))
            return 0;
        return x < 0.8f ? x : 0.8f + 0.2f * (1 - MathF.Exp(-(x - 0.8f) / 0.2f));
    }

    private static readonly byte[] EncodeTable = BuildEncodeTable();

    private static byte[] BuildEncodeTable()
    {
        var table = new byte[4097];
        for (var i = 0; i < table.Length; i++)
            table[i] = ImageIO.Quantize8(MathF.Pow(i / 4096f, 1 / 2.2f));
        return table;
    }

    private static byte Encode(float linear) => EncodeTable[(int)(Math.Clamp(linear, 0f, 1f) * 4096 + 0.5f)];

    /// <summary>sRGB (gamma 2.2) to linear.</summary>
    public static float ToLinear(float value) => value <= 0 ? 0 : MathF.Pow(value, 2.2f);

    private static Vector3 ToLinear(Vector3 value) => new(ToLinear(value.X), ToLinear(value.Y), ToLinear(value.Z));
}
