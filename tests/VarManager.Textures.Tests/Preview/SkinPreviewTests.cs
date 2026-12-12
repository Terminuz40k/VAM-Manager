using System.Numerics;
using VarManager.Core.SkinPresets;
using VarManager.Textures.Imaging;
using VarManager.Textures.Preview;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Preview;

/// <summary>
/// T13-5: the desktop preview on a procedural sphere with procedural maps. Every slider moves a measured
/// quantity of the render the way VaM's slider moves the skin (mean brightness, highlight size, rim
/// brightness, fine contrast, colour), and the pieces behave (UV orientation, missing maps, timing log).
/// </summary>
public class SkinPreviewTests(ITestOutputHelper output)
{
    private const int Size = 160;

    /// <summary>A UV sphere (radius 10, u around, v up) drawn as the face region.</summary>
    internal static PreviewMesh Sphere(int segments = 64, int rings = 32, PreviewPart part = PreviewPart.Face)
    {
        var positions = new List<float>();
        for (var r = 0; r <= rings; r++)
        {
            var lat = MathF.PI * r / rings - MathF.PI / 2;
            for (var s = 0; s <= segments; s++)
            {
                var lon = 2 * MathF.PI * s / segments;
                positions.AddRange([10 * MathF.Cos(lat) * MathF.Sin(lon), 10 * MathF.Sin(lat), 10 * MathF.Cos(lat) * MathF.Cos(lon)]);
            }
        }
        var tris = new List<int>();
        var uvs = new List<float>();
        void Corner(int r, int s)
        {
            tris.Add(r * (segments + 1) + s);
            uvs.Add((float)s / segments);
            uvs.Add((float)r / rings);
        }
        for (var r = 0; r < rings; r++)
        {
            for (var s = 0; s < segments; s++)
            {
                Corner(r, s); Corner(r, s + 1); Corner(r + 1, s + 1);
                Corner(r, s); Corner(r + 1, s + 1); Corner(r + 1, s);
            }
        }
        var parts = Enumerable.Repeat(part, tris.Count / 3).ToArray();
        return PreviewMesh.Create([.. positions], [.. tris], [.. uvs], parts);
    }

    private static PlanarImage Flat(float r, float g, float b, int size = 64)
    {
        var image = new PlanarImage(size, size, 3);
        Array.Fill(image.Planes[0], r);
        Array.Fill(image.Planes[1], g);
        Array.Fill(image.Planes[2], b);
        return image;
    }

    /// <summary>A bumpy tangent-space normal map: a grid of round bumps (symmetric, so either green convention reads it alike).</summary>
    private static PlanarImage Bumps(int size = 256, int cells = 24)
    {
        var image = new PlanarImage(size, size, 3);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var dx = MathF.Cos(2 * MathF.PI * cells * x / size) * 0.5f;
                var dy = MathF.Cos(2 * MathF.PI * cells * y / size) * 0.5f;
                var n = Vector3.Normalize(new Vector3(dx, dy, 1));
                image.Set(0, x, y, n.X * 0.5f + 0.5f);
                image.Set(1, x, y, n.Y * 0.5f + 0.5f);
                image.Set(2, x, y, n.Z * 0.5f + 0.5f);
            }
        }
        return image;
    }

    internal static PreviewMaps Maps()
    {
        var maps = new PreviewMaps();
        maps[SkinRegion.Face, SkinMap.Diffuse] = PreviewTexture.FromImage(Flat(0.8f, 0.62f, 0.52f));
        maps[SkinRegion.Face, SkinMap.Specular] = PreviewTexture.FromImage(Flat(0.4f, 0.4f, 0.4f));
        maps[SkinRegion.Face, SkinMap.Gloss] = PreviewTexture.FromImage(Flat(0.3f, 0.3f, 0.3f));
        maps[SkinRegion.Face, SkinMap.Normal] = PreviewTexture.FromImage(Bumps());
        return maps;
    }

    private static readonly Lazy<PreviewSurface> Surface = new(() =>
    {
        var mesh = Sphere();
        var camera = new PreviewCamera(Vector3.Zero, 0, 0, 45);
        return SkinPreviewRenderer.Rasterize(mesh, Maps(), camera, Size, Size);
    });

    private static readonly SkinShading Base = SkinShading.FromProfile(SkinProfiles.VamDefault);

    private static PlanarImage Render(SkinShading shading) => SkinPreviewRenderer.Shade(Surface.Value, shading).ToImage();

    private static float Luma(PlanarImage image, int i) =>
        0.2126f * image.Planes[0][i] + 0.7152f * image.Planes[1][i] + 0.0722f * image.Planes[2][i];

    private static IEnumerable<int> Covered => Surface.Value.Pixel;

    private static double MeanLuma(PlanarImage image) => Covered.Average(i => Luma(image, i));

    /// <summary>Pixels clearly brighter than the same render without specular: the highlight's size.</summary>
    private static int HighlightSize(SkinShading shading)
    {
        var lit = Render(shading);
        var matte = Render(shading with { SpecularIntensity = 0 });
        return Covered.Count(i => Luma(lit, i) - Luma(matte, i) > 0.08f);
    }

    /// <summary>Mean brightness where the surface turns away from the viewer (N·V below 0.35).</summary>
    private static double RimLuma(PlanarImage image) =>
        Covered.Select((p, k) => (p, k)).Where(x => Surface.Value.Nz[x.k] < 0.35f).Average(x => Luma(image, x.p));

    /// <summary>Mean difference between horizontal neighbours on the surface: the bumps' contrast.</summary>
    private static double FineContrast(PlanarImage image)
    {
        var covered = new HashSet<int>(Covered);
        return Covered.Where(i => covered.Contains(i + 1) && i % Size < Size - 1)
            .Average(i => Math.Abs(Luma(image, i) - Luma(image, i + 1)));
    }

    /// <summary>Red against green and blue: higher is redder.</summary>
    private static double Redness(PlanarImage image) =>
        Covered.Average(i => image.Planes[0][i] - 0.5 * (image.Planes[1][i] + image.Planes[2][i]));

    private static double Blueness(PlanarImage image) =>
        Covered.Average(i => image.Planes[2][i] - 0.5 * (image.Planes[0][i] + image.Planes[1][i]));

    private void Log(string what, double before, double after) => output.WriteLine($"{what}: {before:0.0000} -> {after:0.0000}");

    [Fact]
    public void Specular_Intensity_up_brightens()
    {
        double low = MeanLuma(Render(Base.With(SkinPreset.SpecularIntensity, 0))), high = MeanLuma(Render(Base.With(SkinPreset.SpecularIntensity, 5)));
        Log("mean", low, high);
        Assert.True(high > low + 0.01);
    }

    [Fact]
    public void Specular_Texture_Offset_up_brightens()
    {
        double low = MeanLuma(Render(Base.With(SkinPreset.SpecularTextureOffset, -0.5f))), high = MeanLuma(Render(Base.With(SkinPreset.SpecularTextureOffset, 0.5f)));
        Log("mean", low, high);
        Assert.True(high > low + 0.005);
    }

    [Fact]
    public void Gloss_up_makes_the_highlight_smaller()
    {
        var shading = Base with { SpecularIntensity = 4, DiffuseBumpiness = 0, SpecularBumpiness = 0 };
        int low = HighlightSize(shading.With(SkinPreset.Gloss, 3)), high = HighlightSize(shading.With(SkinPreset.Gloss, 8));
        Log("highlight px", low, high);
        Assert.True(high < low * 0.8);
    }

    [Fact]
    public void Gloss_Texture_Offset_up_makes_the_highlight_smaller()
    {
        var shading = Base with { SpecularIntensity = 4, DiffuseBumpiness = 0, SpecularBumpiness = 0 };
        int low = HighlightSize(shading.With(SkinPreset.GlossTextureOffset, 0)), high = HighlightSize(shading.With(SkinPreset.GlossTextureOffset, 1));
        Log("highlight px", low, high);
        Assert.True(high < low * 0.8);
    }

    [Fact]
    public void Specular_Fresnel_up_brightens_the_rim()
    {
        double low = RimLuma(Render(Base.With(SkinPreset.SpecularFresnel, 0))), high = RimLuma(Render(Base.With(SkinPreset.SpecularFresnel, 1)));
        Log("rim", low, high);
        Assert.True(high > low + 0.005);
    }

    [Fact]
    public void Diffuse_Texture_Offset_up_brightens()
    {
        double low = MeanLuma(Render(Base.With(SkinPreset.DiffuseTextureOffset, -0.3f))), high = MeanLuma(Render(Base.With(SkinPreset.DiffuseTextureOffset, 0.3f)));
        Log("mean", low, high);
        Assert.True(high > low + 0.05);
    }

    [Fact]
    public void Diffuse_Bumpiness_up_shows_more_of_the_normal_map()
    {
        var matte = Base with { SpecularIntensity = 0 };
        double low = FineContrast(Render(matte.With(SkinPreset.DiffuseBumpiness, 0))), high = FineContrast(Render(matte.With(SkinPreset.DiffuseBumpiness, 1)));
        Log("fine contrast", low, high);
        Assert.True(high > low * 1.5);
    }

    [Fact]
    public void Specular_Bumpiness_up_breaks_up_the_highlight()
    {
        var shiny = Base with { SpecularIntensity = 4, DiffuseBumpiness = 0 };
        double low = FineContrast(Render(shiny.With(SkinPreset.SpecularBumpiness, 0))), high = FineContrast(Render(shiny.With(SkinPreset.SpecularBumpiness, 1)));
        Log("fine contrast", low, high);
        Assert.True(high > low * 1.5);
    }

    [Fact]
    public void Global_Illumination_Filter_is_not_modelled()
    {
        var a = Render(Base.With(SkinPreset.GlobalIlluminationFilter, 0));
        var b = Render(Base.With(SkinPreset.GlobalIlluminationFilter, 1));
        Assert.Equal(a.Planes[0], b.Planes[0]);
    }

    [Fact]
    public void Skin_Color_value_and_hue_tint_the_diffuse()
    {
        double dark = MeanLuma(Render(Base with { SkinColor = new HsvColor(0, 0, 0.5f) })), light = MeanLuma(Render(Base with { SkinColor = new HsvColor(0, 0, 1) }));
        Log("mean", dark, light);
        Assert.True(light > dark + 0.1);
        double white = Redness(Render(Base with { SkinColor = new HsvColor(0, 0, 1) })), red = Redness(Render(Base with { SkinColor = new HsvColor(0, 0.6f, 1) }));
        Log("redness", white, red);
        Assert.True(red > white + 0.05);
    }

    [Fact]
    public void Specular_Color_tints_the_highlight()
    {
        var shiny = Base with { SpecularIntensity = 4 };
        double white = Blueness(Render(shiny with { SpecularColor = new HsvColor(0, 0, 1) })), blue = Blueness(Render(shiny with { SpecularColor = new HsvColor(0.62f, 0.9f, 1) }));
        Log("blueness", white, blue);
        Assert.True(blue > white + 0.005);
        double black = MeanLuma(Render(shiny with { SpecularColor = new HsvColor(0, 0, 0) })), full = MeanLuma(Render(shiny with { SpecularColor = new HsvColor(0, 0, 1) }));
        Assert.True(full > black + 0.01);
    }

    [Fact]
    public void Subsurface_Color_brightens_and_tints_past_the_terminator()
    {
        double black = MeanLuma(Render(Base with { SubsurfaceColor = new HsvColor(0, 0, 0) })), white = MeanLuma(Render(Base with { SubsurfaceColor = new HsvColor(0, 0, 1) }));
        Log("mean", black, white);
        Assert.True(white > black + 0.01);
        double grey = Redness(Render(Base with { SubsurfaceColor = new HsvColor(0, 0, 1) })), red = Redness(Render(Base with { SubsurfaceColor = new HsvColor(0, 1, 1) }));
        Log("redness", grey, red);
        Assert.True(red > grey + 0.005);
    }

    [Fact]
    public void Every_slider_in_the_shipped_ranges_is_covered()
    {
        var fields = SkinSliderRanges.BuiltIn.Ranges.Select(r => r.Field).ToList();
        Assert.NotEmpty(fields);
        Assert.All(fields, f => Assert.NotNull(Base.Get(f)));
    }

    [Fact]
    public void Detail_and_Decal_composite_over_the_diffuse_by_alpha()
    {
        var mesh = Sphere();
        var camera = new PreviewCamera(Vector3.Zero, 0, 0, 45);
        var maps = Maps();
        var plain = SkinPreviewRenderer.Shade(SkinPreviewRenderer.Rasterize(mesh, maps, camera, 64, 64), Base).ToImage();
        var decal = new PlanarImage(64, 64, 4);
        Array.Fill(decal.Planes[2], 1f);
        Array.Fill(decal.Planes[3], 1f);
        maps[SkinRegion.Face, SkinMap.Decal] = PreviewTexture.FromImage(decal);
        var blue = SkinPreviewRenderer.Shade(SkinPreviewRenderer.Rasterize(mesh, maps, camera, 64, 64), Base with { SkinColor = new HsvColor(0, 1, 1) }).ToImage();
        // A full blue decal hides the diffuse and the red Skin Color.
        var c = 32 * 64 + 32;
        Assert.True(blue.Planes[2][c] > plain.Planes[2][c]);
        Assert.True(blue.Planes[0][c] < 0.2f);
    }

    [Fact]
    public void Normal_map_green_follows_VaMs_convention()
    {
        // VaM's convention is green = -V (SPEC 5.2, O5): green below 0.5 tilts the normal up the
        // surface (+v), towards the lights, which all come from above; green above 0.5 tilts it down.
        var mesh = Sphere();
        var camera = new PreviewCamera(Vector3.Zero, 0, 0, 45);
        double Mean(float green)
        {
            var maps = Maps();
            maps[SkinRegion.Face, SkinMap.Normal] = PreviewTexture.FromImage(Flat(0.5f, green, 1f));
            var surface = SkinPreviewRenderer.Rasterize(mesh, maps, camera, 96, 96);
            var image = SkinPreviewRenderer.Shade(surface, Base with { SpecularIntensity = 0, DiffuseBumpiness = 1 }).ToImage();
            return surface.Pixel.Average(i => Luma(image, i));
        }
        double up = Mean(0.3f), down = Mean(0.7f);
        Log("mean, green 0.7 vs 0.3", down, up);
        Assert.True(up > down + 0.01);
    }

    [Fact]
    public void Row_zero_of_a_map_is_the_top_of_UV_space()
    {
        // Top half red, bottom half green: v near 1 reads red, v near 0 green.
        var image = new PlanarImage(8, 8, 3);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
                image.Set(y < 4 ? 0 : 1, x, y, 1);
        }
        var texture = PreviewTexture.FromImage(image);
        texture.Sample(0.5f, 0.9f, 0, out var r, out var g, out _, out _);
        Assert.True(r > 0.9f && g < 0.1f);
        texture.Sample(0.5f, 0.1f, 0, out r, out g, out _, out _);
        Assert.True(g > 0.9f && r < 0.1f);
    }

    [Fact]
    public void Missing_maps_render_neutral_and_eye_parts_ignore_the_sliders()
    {
        var camera = new PreviewCamera(Vector3.Zero, 0, 0, 45);
        var surface = SkinPreviewRenderer.Rasterize(Sphere(part: PreviewPart.Sclera), new PreviewMaps(), camera, 48, 48);
        var a = SkinPreviewRenderer.Shade(surface, Base).ToImage();
        var b = SkinPreviewRenderer.Shade(surface, Base with { SkinColor = new HsvColor(0, 1, 0.2f), DiffuseTextureOffset = 1 }).ToImage();
        Assert.Equal(a.Planes[0], b.Planes[0]);
        var neutral = SkinPreviewRenderer.Shade(SkinPreviewRenderer.Rasterize(Sphere(), new PreviewMaps(), camera, 48, 48), Base).ToImage();
        Assert.True(neutral.Planes[1][24 * 48 + 24] > 0.3f);
    }

    [Fact]
    public void Inward_wound_meshes_still_face_out()
    {
        var mesh = Sphere();
        var flipped = new int[mesh.TriangleVertex.Length];
        var uvs = new float[2 * flipped.Length];
        for (var t = 0; t < mesh.TriangleCount; t++)
        {
            for (var k = 0; k < 3; k++)
            {
                var from = 3 * t + (k == 0 ? 0 : 3 - k);
                flipped[3 * t + k] = mesh.TriangleVertex[from];
                uvs[2 * (3 * t + k)] = mesh.Uvs[2 * mesh.TriangleUv[from]];
                uvs[2 * (3 * t + k) + 1] = mesh.Uvs[2 * mesh.TriangleUv[from] + 1];
            }
        }
        var inward = PreviewMesh.Create(mesh.Positions, flipped, uvs, mesh.Parts);
        // Every normal points away from the centre, as on the outward-wound sphere (poles aside: degenerate).
        foreach (var m in new[] { mesh, inward })
        {
            var outward = Enumerable.Range(0, m.VertexCount).Where(v => MathF.Abs(m.Positions[3 * v + 1]) < 9.9f)
                .Min(v => Vector3.Dot(m.Position(v) / 10, new Vector3(m.Normals[3 * v], m.Normals[3 * v + 1], m.Normals[3 * v + 2])));
            Assert.True(outward > 0.9f);
        }
    }

    [Fact]
    public void A_slider_change_reshades_without_rasterizing_again()
    {
        var surface = Surface.Value;
        SkinPreviewRenderer.Shade(surface, Base);
        var frame = SkinPreviewRenderer.Shade(surface, Base.With(SkinPreset.Gloss, 3));
        output.WriteLine($"rasterize {surface.Milliseconds:0.0} ms, shade {frame.Milliseconds:0.0} ms at {Size}x{Size}");
        Assert.Equal(Size, frame.Width);
    }
}
