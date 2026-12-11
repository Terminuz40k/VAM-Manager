using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-12 on the user's own files in samples/ (git-ignored): the G8, G3 and G9 sample eye maps
/// treated as unknown (no route): the circles fitted on them, checked against the eye discs of
/// their own UV layouts (measured from the UV data at run time), then mapped radially into VaM's eye
/// layout and compared with T11-11's route conversion. Also the acceptance case: a loose (procedural)
/// iris image converts through the job with no route, the fitted circles kept in the job copy, and
/// the copy gives the same bytes. Review sheets go to out/review/T11-12/ with VM_REVIEW=1. Skipped
/// without samples/.
/// </summary>
[Collection(LargeImages.Name)]
public class EyeRadialRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<EyeRadialRealFileTests>>
{
    private const int Resolution = 2048;

    public static TheoryData<string, string, string> Cases => new()
    {
        { "G8", "Genesis8female", "g3" },
        { "G3", "Genesis3female", "g3" },
        { "G9", "Genesis9", "g9" },
    };

    private static readonly CacheDictionary<string, Run> Runs = new();

    private static string CacheFolder => Path.Combine(Path.GetTempPath(), "vmtex-test-cache", "T11-11");

    private static DazLibraryScan Scan()
    {
        var root = Samples.Root!;
        var roots = new[] { "Starter essentials", Path.Combine("kits", "g3uv-g2f", "Content"), Path.Combine("kits", "g9uv-g8", "Content") }
            .Select(r => Path.Combine(root, r)).ToList();
        foreach (var folder in roots)
            Assert.True(Directory.Exists(folder), $"samples/ is present but {folder} is missing (extract the kits into samples/kits/, see CLAUDE.md).");
        return DazLibraryScanner.Scan(roots);
    }

    /// <summary>One sample: the source, its fitted circles, the source layout's own rings (texels of the source), the radial and the route results.</summary>
    private sealed record Run(string Label, PlanarImage Source, EyeFitResult Fit, List<EyeRings> SourceRings, RadialEyes Radial, ConvertedEyes Route,
        ConverterSource Converter, UvMapCache UvMaps);

    private static Run Get(string label, string folder, string route)
    {
        lock (Runs)
        {
            if (Runs.TryGetValue(label, out var cached))
                return cached;
        }
        var file = Samples.Find(folder, "*Eyes*");
        Assert.True(file is not null, $"samples/{folder} has no eye map");
        var source = ImageIO.Load(file!).Image;
        var converter = ConverterSource.FromScan(Scan(), route);
        var uvMaps = new UvMapCache(CacheFolder);
        var fit = EyeCircleFit.Fit(source);
        // The source layout's own discs: hop A's source UV set on the G2F mesh, or hop B's target set on the G8 mesh.
        var rings = (converter.HopA is { } hopA
            ? EyeRadialConverter.MeasureRings(hopA.Figure, hopA.SourceUvSet)
            : EyeRadialConverter.MeasureRings(converter.HopB!.Figure, converter.HopB.TargetUvSet))!;
        var sourceRings = rings.Select(r => new EyeRings(r.U * source.Width, (1 - r.V) * source.Height, r.Pupil * source.Width, r.Limbus * source.Width, r.Iris * source.Width)).ToList();
        var radial = EyeRadialConverter.Convert(converter.Target, source, fit.Eyes, new RadialEyeOptions { Resolution = Resolution }, uvMaps);
        var routed = EyeConverter.Convert(converter, source, null, new EyeOptions { Resolution = Resolution, ConvertSclera = false }, new CorrespondenceCache(CacheFolder), uvMaps);
        var run = new Run(label, source, fit, sourceRings, radial, routed, converter, uvMaps);
        lock (Runs)
            Runs[label] = run;
        return run;
    }

    private static double Sq(double x) => x * x;

    [SamplesTheory]
    [MemberData(nameof(Cases))]
    public void The_fit_finds_both_irises_of_a_sample_where_its_own_uv_layout_puts_them(string label, string folder, string route)
    {
        var run = Get(label, folder, route);

        Assert.Equal(2, run.Fit.Eyes.Count);
        foreach (var eye in run.Fit.Eyes)
        {
            var disc = run.SourceRings.MinBy(d => Sq(d.U - eye.Iris.X) + Sq(d.V - eye.Iris.Y))!;
            var centre = 100 * Math.Sqrt(Sq(eye.Iris.X - disc.U) + Sq(eye.Iris.Y - disc.V)) / disc.Limbus;
            var pupilCentre = 100 * Math.Sqrt(Sq(eye.Pupil.X - disc.U) + Sq(eye.Pupil.Y - disc.V)) / disc.Limbus;
            var radius = 100 * (eye.Iris.R / disc.Limbus - 1);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{label}: {eye}; the layout's disc ({disc.U:0.0}, {disc.V:0.0}), visible pupil {disc.Pupil:0.0}, limbus {disc.Limbus:0.0}: iris centre {centre:0.00} % of the limbus radius off, pupil centre {pupilCentre:0.00} %, iris radius {radius:+0.0;-0.0} %, pupil {100 * (eye.Pupil.R / disc.Pupil - 1):+0.0;-0.0} %"));
            // The centres where the layout puts the discs; the painted sizes are the painter's (each
            // paints its iris past the limbus or short of it: 0.89 to 1.18 of the layout's limbus; the
            // G3 sample's fibres sit inside a plain grey ring, whose outer edge the fit takes).
            Assert.True(centre <= 3, $"{label}: iris centre {centre:0.00} % off");
            Assert.True(pupilCentre <= 6, $"{label}: pupil centre {pupilCentre:0.00} % off");
            Assert.True(Math.Abs(radius) <= 20, $"{label}: iris radius {radius:0.0} % off");
        }
    }

    [SamplesTheory]
    [MemberData(nameof(Cases))]
    public void Converted_with_no_route_the_pupils_sit_in_vams_discs_and_the_irises_match_the_route_result(string label, string folder, string route)
    {
        var run = Get(label, folder, route);
        var radial = run.Radial;
        Assert.Equal(2, radial.Rings.Count);
        Assert.Equal([0, 1], radial.EyeOfDisc);

        var labRadial = ColorSpace.SrgbToLab(radial.Image);
        var labRoute = ColorSpace.SrgbToLab(SheetImages.ToRgb(run.Route.Image));
        // The pupils in the result, found the same way as in the source.
        var found = EyeCircleFit.Fit(radial.Image).Eyes;
        Assert.Equal(2, found.Count);
        foreach (var disc in radial.Rings)
        {
            // The dark pupil in the middle of VaM's disc: the radial map puts the source pupil's centre there.
            var pupil = found.MinBy(e => Sq(e.Pupil.X - disc.U) + Sq(e.Pupil.Y - disc.V))!.Pupil;
            var pupilOff = 100 * Math.Sqrt(Sq(pupil.X - disc.U) + Sq(pupil.Y - disc.V)) / disc.Limbus;
            var (rx, ry) = EyeConverterRealFileTests.Pupil(run.Route.Image, disc.U, disc.V, disc.Limbus);
            var routeOff = 100 * Math.Sqrt(Sq(rx - disc.U) + Sq(ry - disc.V)) / disc.Limbus;
            // Colour against the route's result over the visible iris (pupil edge to limbus).
            var mask = new float[radial.Image.PixelCount];
            for (var y = 0; y < Resolution; y++)
            {
                for (var x = 0; x < Resolution; x++)
                {
                    var r = Math.Sqrt(Sq(x + 0.5 - disc.U) + Sq(y + 0.5 - disc.V));
                    if (r >= disc.Pupil && r <= disc.Limbus)
                        mask[y * Resolution + x] = 1;
                }
            }
            var deltaE = ColorSpace.MeanDeltaE(labRadial, labRoute, mask);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{label} disc ({disc.U:0.0}, {disc.V:0.0}): radial pupil {pupilOff:0.00} % of the limbus radius off centre (route {routeOff:0.00} %); mean dE76 to the route result over the visible iris {deltaE:0.00}"));
            Assert.True(pupilOff <= 1, $"{label}: the radial pupil is {pupilOff:0.00} % off");
            // The route maps the painted iris as its own layout has it; the radial map puts the fitted
            // ring at VaM's limbus, so colours differ where the two rings differ (measured 6.5 to 7.0 on
            // G8 and G9, 10.2 to 10.7 on G3, whose grey ring the route shows only in part).
            Assert.True(deltaE <= 12, $"{label}: mean dE {deltaE:0.00} to the route result");
        }
    }

    [SamplesFact]
    public void A_loose_iris_image_converts_with_no_route_selected_and_the_job_copy_gives_the_same_bytes()
    {
        using var temp = new TempDir();
        var iris = SyntheticIris.Paint(600, 600, (0.02f, 0.02f, 0.02f), [new SyntheticIris.Iris(SyntheticIris.Eye(296, 306, 80, 300, 300, 240), (0.25f, 0.4f, 0.3f))]);
        var input = temp.File(Path.Combine("in", "loose_iris.png"));
        ImageIO.SavePng(iris, input);
        var job = new JobFile
        {
            Type = EyeRadialJob.TypeName,
            Inputs = [input],
            Output = temp.File("out"),
            Parameters = new JsonObject { ["daz"] = Path.Combine(Samples.Root!, "Starter essentials"), ["cache"] = CacheFolder },
        };

        var first = JobRunner.Run(job, temp.Path);

        var names = first.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.Contains(names, n => n.StartsWith("loose_iris_eyes_D_", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("loose_iris_eyes_circles_", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("loose_iris_eyes_review_", StringComparison.Ordinal));
        var copy = JobFile.Load(first.Files.Last().Path);
        var circles = EyeCircleSet.Parse(new JobParameters(copy.Parameters).GetString("circles", null) is { } c ? JsonNode.Parse(c) : null);
        var eye = Assert.Single(circles.Eyes);
        Assert.InRange(eye.Iris.R, 236, 244);
        var eyeMap = ImageIO.Load(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("loose_iris_eyes_D_", StringComparison.Ordinal)).Path).Image;
        Assert.Equal(EyeOptions.DefaultResolution, eyeMap.Width);

        // The copy holds the circles: run in a new folder, it writes the same bytes.
        copy.Output = temp.File("again");
        var second = JobRunner.Run(copy, temp.Path);
        Assert.Equal(first.Files.SkipLast(1).Select(f => (Path.GetFileName(f.Path), File.ReadAllBytes(f.Path))),
            second.Files.SkipLast(1).Select(f => (Path.GetFileName(f.Path), File.ReadAllBytes(f.Path))));
    }

    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        var root = ReviewFolder();
        const int cell = 1024;
        foreach (var row in Cases)
        {
            var (label, folder, route) = ((string)row[0], (string)row[1], (string)row[2]);
            var run = Get(label, folder, route);
            var sheet = new ReviewSheet($"T11-12 the {label} sample's eye map treated as unknown: fitted circles, the radial result, the route ({route}) result for comparison", 2, cell);
            sheet.Add("source: fitted pupil red, iris green", EyeCircleFit.Overlay(run.Source, run.Fit.Eyes, cell));
            sheet.Add("source: its own UV layout's visible pupil (red) and limbus (green)",
                EyeCircleFit.Overlay(run.Source, run.SourceRings.Select(r => new SourceEye(new EyeCircle(r.U, r.V, r.Pupil), new EyeCircle(r.U, r.V, r.Limbus))).ToList(), cell));
            sheet.Add("radial (no route), VaM's wireframe, visible pupil red, limbus green", EyeRadialConverter.Overlay(run.Converter.Target, run.Radial.Image, run.Radial.Rings, cell, run.UvMaps));
            sheet.Add($"route {route} (T11-11, sclera not converted), same rings", EyeRadialConverter.Overlay(run.Converter.Target, run.Route.Image, run.Radial.Rings, cell, run.UvMaps));
            ImageIO.SavePng(sheet.Render(), Path.Combine(root, $"{label}-sheet.png"));
            ImageIO.SavePng(run.Radial.Image, Path.Combine(root, $"{label}-radial.png"));
            var text = new StringBuilder();
            text.AppendLine(CultureInfo.InvariantCulture, $"T11-12 the {label} sample treated as unknown, {Resolution} px");
            foreach (var eye in run.Fit.Eyes)
                text.AppendLine("fitted: " + eye);
            foreach (var r in run.SourceRings)
                text.AppendLine(CultureInfo.InvariantCulture, $"layout ring (texels): ({r.U:0.0}, {r.V:0.0}) pupil {r.Pupil:0.0} limbus {r.Limbus:0.0} iris {r.Iris:0.0}");
            foreach (var r in run.Radial.Rings)
                text.AppendLine(CultureInfo.InvariantCulture, $"VaM disc (texels): ({r.U:0.0}, {r.V:0.0}) pupil {r.Pupil:0.0} limbus {r.Limbus:0.0} iris {r.Iris:0.0}");
            foreach (var note in run.Radial.Notes.Concat(run.Fit.Notes))
                text.AppendLine("note: " + note);
            File.WriteAllText(Path.Combine(root, $"{label}-measures.txt"), text.ToString());
            output.WriteLine(text.ToString());
        }

        // A loose iris image (procedural): the confirmation picture and the result.
        var loose = SyntheticIris.Paint(800, 640, (0.9f, 0.9f, 0.88f), [new SyntheticIris.Iris(SyntheticIris.Eye(392, 330, 95, 400, 320, 260), (0.45f, 0.32f, 0.16f))]);
        var any = Get("G3", "Genesis3female", "g3");
        var fit = EyeCircleFit.Fit(loose);
        var result = EyeRadialConverter.Convert(any.Converter.Target, loose, fit.Eyes, new RadialEyeOptions { Resolution = Resolution }, any.UvMaps);
        var looseSheet = new ReviewSheet("T11-12 a loose iris image (procedural), no route: fitted circles and the result", 2, cell);
        looseSheet.Add("source: fitted pupil red, iris green", EyeCircleFit.Overlay(loose, fit.Eyes, cell));
        looseSheet.Add("radial, VaM's wireframe", EyeRadialConverter.Overlay(any.Converter.Target, result.Image, result.Rings, cell, any.UvMaps));
        ImageIO.SavePng(looseSheet.Render(), Path.Combine(root, "loose-iris-sheet.png"));
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-12")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-12")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T11-12")).FullName;
    }
}
