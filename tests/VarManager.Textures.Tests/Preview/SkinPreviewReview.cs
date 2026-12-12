using System.Diagnostics;
using VarManager.Core.SkinPresets;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Preview;
using VarManager.Textures.Review;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Preview;

/// <summary>
/// T13-5 review renders, written to out/review/T13-5/ (or VM_REVIEW_OUT/T13-5) only with VM_REVIEW set:
/// the G2F figure from the samples' .dsf files with VaM's own Lexi skin preset (read in place from the VaM
/// folder in VM_VAM or VM_VAM_ROOT), the samples' converted V4 maps, and a before/after strip per slider.
/// Nothing derived from the DAZ files is kept; the renders are git-ignored review output.
/// </summary>
[Collection(LargeImages.Name)]
public class SkinPreviewReview(ITestOutputHelper output)
{
    private sealed class ReviewFactAttribute : FactAttribute
    {
        public ReviewFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
                Skip = "Review output: set VM_REVIEW=1 to write it.";
            else if (Samples.Root is null || G2FSamplesFactAttribute.Find(G2FSamplesFactAttribute.FigureSuffix) is null)
                Skip = "samples/ with the G2F .dsf files not found (set VM_SAMPLES).";
        }
    }

    internal static string? VamRoot =>
        new[] { Environment.GetEnvironmentVariable("VM_VAM"), Environment.GetEnvironmentVariable("VM_VAM_ROOT") }
            .FirstOrDefault(p => p is { Length: > 0 } && Directory.Exists(p));

    internal static PreviewMesh LoadFigure()
    {
        var figure = DsfReader.LoadGeometry(G2FSamplesFactAttribute.Find(G2FSamplesFactAttribute.FigureSuffix)!);
        var uvSet = DsfReader.LoadUvSet(G2FSamplesFactAttribute.Find(G2FSamplesFactAttribute.UvSetSuffix)!);
        return PreviewMesh.FromDsf(figure, uvSet);
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T13-5")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T13-5")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T13-5")).FullName;
    }

    [ReviewFact]
    public void Write_review_renders()
    {
        var folder = ReviewFolder();
        var watch = Stopwatch.StartNew();
        var mesh = LoadFigure();
        output.WriteLine($"mesh: {mesh.VertexCount} vertices, {mesh.TriangleCount} triangles, {watch.ElapsedMilliseconds} ms");

        var sets = new List<(string Name, PreviewMaps Maps, SkinShading Shading)>();
        if (VamRoot is { } vam && Path.Combine(vam, "Custom", "Atom", "Person", "Skin", "Preset_REN_Lexi.vap") is var lexiPath && File.Exists(lexiPath))
        {
            var preset = SkinPreset.Load(lexiPath);
            watch.Restart();
            var (maps, errors) = PreviewMaps.Load(PreviewMaps.SlotsOf(preset), url => PreviewMaps.OpenUrl(url, vam, null));
            output.WriteLine($"Lexi maps: {maps.Count} loaded in {watch.ElapsedMilliseconds} ms; errors: {string.Join("; ", errors.Values)}");
            sets.Add(("VaM Lexi (REN) preset", maps, SkinShading.FromPreset(preset)));
        }
        var converted = Path.Combine(Samples.Root!, "converted");
        if ((Directory.Exists(converted) ? Directory.EnumerateDirectories(converted, "V4*").Order().FirstOrDefault() : null) is { } v4)
        {
            var slots = new Dictionary<(SkinRegion, SkinMap), string>();
            foreach (var region in new[] { SkinRegion.Face, SkinRegion.Torso, SkinRegion.Limbs })
            {
                if (Directory.EnumerateFiles(v4, $"*_{region.ToString().ToLowerInvariant()}_D.png").FirstOrDefault() is { } file)
                    slots[(region, SkinMap.Diffuse)] = file;
            }
            var (maps, _) = PreviewMaps.Load(slots, File.OpenRead);
            sets.Add(("converted V4 diffuse, Lexi sliders", maps, SkinShading.FromProfile(SkinProfiles.VamDefault)));
        }
        Assert.NotEmpty(sets);

        foreach (var (name, maps, shading) in sets)
        {
            var sheet = new ReviewSheet($"T13-5 preview (approximate): {name}", 4, 640);
            foreach (var (label, camera) in Views(mesh))
            {
                watch.Restart();
                var surface = SkinPreviewRenderer.Rasterize(mesh, maps, camera, 480, 640, 2);
                var raster = watch.ElapsedMilliseconds;
                var frame = SkinPreviewRenderer.Shade(surface, shading);
                output.WriteLine($"{name} / {label}: rasterize {raster} ms (2x2 supersampled), shade {frame.Milliseconds:0.0} ms");
                sheet.Add(label, frame.ToImage());
            }
            ImageIO.SavePng(sheet.Render(), Path.Combine(folder, $"views_{Slug(name)}.png"));
        }

        // Per slider: minimum, default and maximum of its range, on the face and on the body.
        var (lexiName, lexiMaps, lexiShading) = sets[0];
        var ranges = SkinSliderRanges.BuiltIn;
        foreach (var (viewName, camera) in new[] { ("face", PreviewCamera.Face(mesh).Orbit(-25, 0)), ("torso", PreviewCamera.Torso(mesh)) })
        {
            var surface = SkinPreviewRenderer.Rasterize(mesh, lexiMaps, camera, 360, 360, 2);
            var sheet = new ReviewSheet($"T13-5 sliders on the {viewName} ({lexiName}): min | preset value | max", 3, 360);
            foreach (var field in SkinPreset.NumberFields)
            {
                if (ranges.Ranges.FirstOrDefault(r => r.Field == field) is not { } range)
                    continue;
                foreach (var (label, value) in new[] { ("min", range.Min), ("preset", lexiShading.Get(field)!.Value), ("max", range.Max) })
                    sheet.Add($"{field} {label} {value:0.##}", SkinPreviewRenderer.Shade(surface, lexiShading.With(field, value)).ToImage());
            }
            foreach (var (field, colors) in ColorSteps(lexiShading))
            {
                foreach (var (label, color) in colors)
                    sheet.Add($"{field} {label}", SkinPreviewRenderer.Shade(surface, lexiShading.WithColor(field, color)).ToImage());
            }
            ImageIO.SavePng(sheet.Render(), Path.Combine(folder, $"sliders_{viewName}.png"));
        }
    }

    private sealed class LexiFactAttribute : FactAttribute
    {
        public LexiFactAttribute()
        {
            if (Samples.Root is null || G2FSamplesFactAttribute.Find(G2FSamplesFactAttribute.FigureSuffix) is null)
                Skip = "samples/ with the G2F .dsf files not found (set VM_SAMPLES).";
            else if (LexiPreset is null)
                Skip = "VaM's Preset_REN_Lexi.vap not found (set VM_VAM or VM_VAM_ROOT to a VaM folder).";
        }
    }

    private static string? LexiPreset => VamRoot is { } vam
        && Path.Combine(vam, "Custom", "Atom", "Person", "Skin", "Preset_REN_Lexi.vap") is var path && File.Exists(path) ? path : null;

    /// <summary>
    /// The slider directions on the real figure with VaM's Lexi maps (the procedural ones are in
    /// <see cref="SkinPreviewTests"/>), and the timing of a slider change at an interactive size: logged,
    /// asserted under 100 ms only with VM_PERF=1 on an idle machine.
    /// </summary>
    [LexiFact]
    public void Sliders_move_the_real_figure_the_way_VaM_does_and_reshading_is_fast()
    {
        var mesh = LoadFigure();
        var preset = SkinPreset.Load(LexiPreset!);
        var (maps, errors) = PreviewMaps.Load(PreviewMaps.SlotsOf(preset), url => PreviewMaps.OpenUrl(url, VamRoot, null));
        Assert.Empty(errors);
        var shading = SkinShading.FromPreset(preset);
        var face = SkinPreviewRenderer.Rasterize(mesh, maps, PreviewCamera.Face(mesh).Orbit(-25, 0), 240, 320);
        double Mean(SkinShading s)
        {
            var image = SkinPreviewRenderer.Shade(face, s).ToImage();
            return face.Pixel.Average(i => 0.2126 * image.Planes[0][i] + 0.7152 * image.Planes[1][i] + 0.0722 * image.Planes[2][i]);
        }
        int Highlight(SkinShading s)
        {
            var lit = SkinPreviewRenderer.Shade(face, s).ToImage();
            var matte = SkinPreviewRenderer.Shade(face, s with { SpecularIntensity = 0 }).ToImage();
            // The pixels that hold half of the highlight's added light: fewer is a tighter highlight.
            var added = face.Pixel.Select(i => Math.Max(0f, lit.Planes[1][i] - matte.Planes[1][i])).OrderDescending().ToList();
            var half = added.Sum() / 2;
            var sum = 0f;
            return added.TakeWhile(a => (sum += a) < half).Count() + 1;
        }
        void Up(string what, double low, double high)
        {
            output.WriteLine($"{what}: {low:0.0000} -> {high:0.0000}");
            Assert.True(high > low, what);
        }
        Up("Specular Intensity: mean", Mean(shading.With(SkinPreset.SpecularIntensity, 0)), Mean(shading.With(SkinPreset.SpecularIntensity, 5)));
        Up("Specular Texture Offset: mean", Mean(shading.With(SkinPreset.SpecularTextureOffset, -0.5f)), Mean(shading.With(SkinPreset.SpecularTextureOffset, 0.5f)));
        Up("Diffuse Texture Offset: mean", Mean(shading.With(SkinPreset.DiffuseTextureOffset, -0.3f)), Mean(shading.With(SkinPreset.DiffuseTextureOffset, 0.3f)));
        Up("Skin Color value: mean", Mean(shading with { SkinColor = shading.SkinColor with { V = 0.5f } }), Mean(shading));
        Up("Subsurface Color value: mean", Mean(shading with { SubsurfaceColor = shading.SubsurfaceColor with { V = 0 } }), Mean(shading));
        var shiny = shading with { SpecularIntensity = 4, DiffuseBumpiness = 0, SpecularBumpiness = 0 };
        Up("Gloss down: highlight px", Highlight(shiny.With(SkinPreset.Gloss, 8)), Highlight(shiny.With(SkinPreset.Gloss, 3)));
        Up("Gloss Texture Offset down: highlight px", Highlight(shiny.With(SkinPreset.GlossTextureOffset, 1)), Highlight(shiny.With(SkinPreset.GlossTextureOffset, 0)));

        // A slider change at an interactive size (720 × 960, no supersampling), after a warm-up.
        var body = SkinPreviewRenderer.Rasterize(mesh, maps, PreviewCamera.FullBody(mesh), 720, 960);
        var faceView = SkinPreviewRenderer.Rasterize(mesh, maps, PreviewCamera.Face(mesh), 720, 960);
        foreach (var (name, surface) in new[] { ("body", body), ("face", faceView) })
        {
            SkinPreviewRenderer.Shade(surface, shading);
            var times = Enumerable.Range(0, 5).Select(k => SkinPreviewRenderer.Shade(surface, shading.With(SkinPreset.Gloss, 3 + k)).Milliseconds).ToList();
            output.WriteLine($"{name} 720x960: rasterize {surface.Milliseconds:0} ms ({surface.Count} px), shade median {times.Order().ElementAt(2):0.0} ms");
            if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
                Assert.True(times.Order().ElementAt(2) < 100, $"{name}: a slider change took {times.Order().ElementAt(2):0} ms");
        }
    }

    internal static IEnumerable<(string Label, PreviewCamera Camera)> Views(PreviewMesh mesh) =>
    [
        ("full body, front", PreviewCamera.FullBody(mesh)),
        ("full body, back", PreviewCamera.FullBody(mesh).Orbit(180, 0)),
        ("face, front", PreviewCamera.Face(mesh)),
        ("face, three quarter", PreviewCamera.Face(mesh).Orbit(-35, 0)),
    ];

    private static IEnumerable<(string Field, (string, HsvColor)[] Colors)> ColorSteps(SkinShading shading) =>
    [
        (SkinPreset.SkinColor, [("dark", shading.SkinColor with { V = 0.5f }), ("preset", shading.SkinColor), ("red", new HsvColor(0, 0.5f, 1))]),
        (SkinPreset.SpecularColor, [("black", new HsvColor(0, 0, 0)), ("preset", shading.SpecularColor), ("blue", new HsvColor(0.6f, 0.8f, 1))]),
        (SkinPreset.SubsurfaceColor, [("black", new HsvColor(0, 0, 0)), ("preset", shading.SubsurfaceColor), ("red", new HsvColor(0, 1, 1))]),
    ];

    private static string Slug(string name) =>
        new string(name.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_').ToArray()).Trim('_');
}
