using VarManager.Textures.Brows;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// The brow flow field (T4-3) on the user's sample faces in samples/ (git-ignored), all on VaM's
/// Base Female UV set. Skipped when samples/ is absent. The check that the flow follows painted
/// strands doesn't use the structure tensor: it compares plain finite differences of the diffuse
/// lightness along and across the flow. Along real strands lightness changes little, across them a
/// lot, so a flow that follows the strands has a smaller along/across ratio than the template alone.
/// With VM_REVIEW set, <see cref="WriteReviewSheets"/> writes sheets to out/review/T4-3/ (or
/// VM_REVIEW_OUT/T4-3).
/// </summary>
[Collection(LargeImages.Name)]
public class BrowFlowRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<BrowFlowRealFileTests>>
{
    private const int Resolution = 4096;

    private sealed class Setup
    {
        public required UvMapSource Source { get; init; }
        public required RegionMaskGenerator Generator { get; init; }
        public required UvTileMaps Maps { get; init; }
        public required float[] SearchLeft { get; init; }
        public required float[] SearchRight { get; init; }
        public required float[] Exclude { get; init; }
    }

    private static readonly ClassCache<Setup> Shared = new(() =>
    {
        var source = new UvMapSource(
            FindPath("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/."),
            FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/."));
        var generator = new RegionMaskGenerator(source.Geometry);
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["face"], Resolution);
        var left = generator.Generate(maps, "brow_search_L")[0];
        var right = generator.Generate(maps, "brow_search_R")[0];
        var exclude = BrowDetector.EyeExclusion(maps, generator.Landmarks.Get("eye", 1), generator.Landmarks.Get("eye", -1),
            BrowDetectionOptions.Default.EyeMarginCm, left.Zip(right, Math.Max).ToArray());
        return new Setup { Source = source, Generator = generator, Maps = maps, SearchLeft = left, SearchRight = right, Exclude = exclude };
    });

    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>
    /// The sample faces: (label, path). Labels are neutral, not file names. The reference face and
    /// the converted G9 face have finely painted strands; the converted V4 face has a soft, smooth
    /// brow with hardly any strand detail.
    /// </summary>
    public static IEnumerable<object[]> Faces()
    {
        yield return ["g2f-reference", "Genesis2female/Diffuse"];
        yield return ["converted-g3", "converted/G3_*"];
        yield return ["converted-g8", "converted/G8_*"];
        yield return ["converted-g9", "converted/G9_*"];
        yield return ["converted-v4", "converted/V4_*"];
    }

    private const string Detailed = "Genesis2female/Diffuse";

    private const string Soft = "converted/V4_*";

    private static string FacePath(string where)
    {
        var root = Samples.Root ?? throw new Xunit.Sdk.XunitException("samples/ not found.");
        var parts = where.Split('/');
        var folder = Path.Combine(root, parts[0]);
        IEnumerable<string> dirs = parts[1].Contains('*')
            ? Directory.EnumerateDirectories(folder, parts[1])
            : [Path.Combine(folder, parts[1])];
        var file = dirs.SelectMany(d => Directory.EnumerateFiles(d))
            .Where(f => Path.GetFileName(f).Contains("face", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return file ?? throw new Xunit.Sdk.XunitException($"No face diffuse under samples/{where}.");
    }

    private sealed record Run(PlanarImage Diffuse, BrowDetection Detection, BrowFlowField Field);

    private static readonly CacheDictionary<string, Run> Runs = [];

    private static Run Flow(string where)
    {
        lock (Runs)
        {
            if (!Runs.TryGetValue(where, out var run))
            {
                var setup = Shared.Value;
                var diffuse = ImageIO.Load(FacePath(where)).Image;
                Assert.Equal(Resolution, diffuse.Width);
                var detection = BrowDetector.Detect(diffuse, setup.Maps, setup.SearchLeft, setup.SearchRight, null, setup.Exclude);
                Runs[where] = run = new Run(diffuse, detection, BrowFlow.Compute(diffuse, setup.Maps, detection));
            }
            return run;
        }
    }

    /// <summary>
    /// Σ(∂L along)² / Σ(∂L across)² over the brow masks (2 px inset), with central differences of
    /// CIELAB L one texel either side, for the flow or for the template, optionally turned by
    /// <paramref name="turnDegrees"/> (a control).
    /// </summary>
    private static double AlongAcross(Run run, bool template, float turnDegrees = 0)
    {
        var n = Resolution;
        var light = new float[n * n];
        var field = run.Field;
        Parallel.For(field.Y, field.Y + field.Height, y =>
        {
            for (var x = field.X; x < field.X + field.Width; x++)
            {
                var j = y * n + x;
                light[j] = BrowDetector.Lightness(run.Diffuse[0][j], run.Diffuse[1][j], run.Diffuse[2][j]);
            }
        });
        double along = 0, across = 0;
        foreach (var brow in run.Detection.Brows.Where(b => b.Found))
        {
            var inner = Morphology.Erode(brow.Mask, n, n, 2f);
            for (var y = field.Y + 2; y < field.Y + field.Height - 2; y++)
            {
                for (var x = field.X + 2; x < field.X + field.Width - 2; x++)
                {
                    var i = field.IndexOf(x, y);
                    if (inner[y * n + x] <= 0.5f || field.Owner[i] != brow.Side)
                        continue;
                    float dx = template ? field.TemplateX[i] : field.DirectionX[i], dy = template ? field.TemplateY[i] : field.DirectionY[i];
                    if (turnDegrees != 0)
                    {
                        float cos = MathF.Cos(turnDegrees * MathF.PI / 180), sin = MathF.Sin(turnDegrees * MathF.PI / 180);
                        (dx, dy) = (cos * dx - sin * dy, sin * dx + cos * dy);
                    }
                    var a = Sample(light, n, x + dx, y + dy) - Sample(light, n, x - dx, y - dy);
                    var c = Sample(light, n, x - dy, y + dx) - Sample(light, n, x + dy, y - dx);
                    along += a * a;
                    across += c * c;
                }
            }
        }
        return along / across;
    }

    private static float Sample(float[] plane, int n, float x, float y)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float ax = x - x0, ay = y - y0;
        float p00 = plane[y0 * n + x0], p10 = plane[y0 * n + x0 + 1], p01 = plane[(y0 + 1) * n + x0], p11 = plane[(y0 + 1) * n + x0 + 1];
        return (1 - ay) * ((1 - ax) * p00 + ax * p10) + ay * ((1 - ax) * p01 + ax * p11);
    }

    [SamplesTheory]
    [MemberData(nameof(Faces))]
    public void Flow_IsDefinedOnEveryBrowTexel_AndRunsAlongTheStrands(string label, string where)
    {
        var run = Flow(where);
        foreach (var brow in run.Detection.Brows)
        {
            Assert.True(brow.Found, $"{label} {brow.SideName}: {brow.NotFound}");
            var stats = BrowFlowJob.Stats(brow, run.Field);
            output.WriteLine($"{label} {brow.SideName}: {stats.MaskTexels} mask texels, mean coherence {stats.MeanCoherence:0.000}, " +
                $"measured share {stats.MeasuredShare:P1}, mean turn from the template {stats.MeanTurnDegrees:0.0}°");
            Assert.Equal(brow.AreaTexels, stats.MaskTexels);
            var contrast = new List<float>();
            var coherence = new List<float>();
            for (var row = 0; row < run.Field.Height; row++)
            {
                for (var col = 0; col < run.Field.Width; col++)
                {
                    var i = row * run.Field.Width + col;
                    if (run.Field.Owner[i] == brow.Side && brow.Mask[(run.Field.Y + row) * Resolution + run.Field.X + col] > 0.5f)
                    {
                        contrast.Add(run.Field.Contrast[i]);
                        coherence.Add(run.Field.Coherence[i]);
                    }
                }
            }
            contrast.Sort();
            coherence.Sort();
            output.WriteLine($"  skin contrast {run.Field.SkinContrast(brow.Side):0.00}; relative contrast p10 {contrast[contrast.Count / 10]:0.00} p50 {contrast[contrast.Count / 2]:0.00} p90 {contrast[contrast.Count * 9 / 10]:0.00}; " +
                $"coherence p10 {coherence[coherence.Count / 10]:0.00} p50 {coherence[coherence.Count / 2]:0.00} p90 {coherence[coherence.Count * 9 / 10]:0.00}");
        }
        var flow = AlongAcross(run, template: false);
        var template = AlongAcross(run, template: true);
        var turned = AlongAcross(run, template: false, turnDegrees: 90);
        var share = run.Detection.Brows.Average(b => BrowFlowJob.Stats(b, run.Field).MeasuredShare);
        output.WriteLine($"{label}: along/across lightness change, flow {flow:0.000}, template only {template:0.000}, flow turned 90° {turned:0.000}; measured share {share:P1}");
        // Control: the same flow turned across the strands scores far worse.
        Assert.True(flow < 0.5 * turned, $"{label}: flow {flow:0.000}, turned 90° {turned:0.000}.");
        Assert.True(flow <= template + 1e-6, $"{label}: the flow ({flow:0.000}) runs across the strands more than the template ({template:0.000}).");
        // Where the measured flow dominates, it must beat the template clearly.
        if (share >= 0.5)
            Assert.True(flow < 0.85 * template, $"{label}: measured share {share:P1}, flow {flow:0.000}, template {template:0.000}.");
    }

    [SamplesFact]
    public void DetailedBrow_FollowsItsStrands_SoftBrowKeepsMoreTemplate()
    {
        var detailed = Flow(Detailed);
        var soft = Flow(Soft);
        double Share(Run run) => run.Detection.Brows.Average(b => BrowFlowJob.Stats(b, run.Field).MeasuredShare);
        double flowRatio = AlongAcross(detailed, false), templateRatio = AlongAcross(detailed, true);
        output.WriteLine($"detailed: measured share {Share(detailed):P1}, along/across {flowRatio:0.000} (template {templateRatio:0.000}); " +
            $"soft: measured share {Share(soft):P1}");
        Assert.True(flowRatio < 0.85 * templateRatio, "On the detailed brow the flow should run along the strands clearly better than the template.");
        Assert.True(Share(detailed) > Share(soft), "The soft brow should lean on the template more than the detailed one.");
    }

    [SamplesFact]
    public void Flow_IsDeterministic()
    {
        var setup = Shared.Value;
        var run = Flow("converted/G8_*");
        var again = BrowFlow.Compute(run.Diffuse, setup.Maps, run.Detection);
        Assert.Equal(run.Field.DirectionX, again.DirectionX);
        Assert.Equal(run.Field.DirectionY, again.DirectionY);
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T4-3")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T4-3")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T4-3")).FullName;
    }

    /// <summary>
    /// One sheet per face: the flow overlay, the template-only overlay, the measured weight w and
    /// coherence, a close-up of each brow, and a 2x detail of the left brow's head and body with
    /// and without the overlay.
    /// </summary>
    [ReviewFact(NeedsSamples = true)]
    public void WriteReviewSheets()
    {
        var folder = ReviewFolder();
        foreach (var face in Faces())
        {
            var (label, where) = ((string)face[0], (string)face[1]);
            var run = Flow(where);
            var path = Path.Combine(folder, $"flow-{label}.png");
            ImageIO.SavePng(Sheet($"T4-3 brow flow: {label}", run), path);
            output.WriteLine(path);
        }
    }

    private static PlanarImage Sheet(string title, Run run)
    {
        var (diffuse, detection, field) = (run.Diffuse, run.Detection, run.Field);
        var overlay = BrowFlowOverlay.Render(diffuse, detection, field);
        var template = BrowFlowOverlay.Render(diffuse, detection, field, templateOnly: true);
        var (fx, fy, w, h) = BrowOverlay.Frame(detection);
        var weight = new float[Resolution * Resolution];
        var coherence = new float[Resolution * Resolution];
        for (var row = 0; row < field.Height; row++)
        {
            for (var col = 0; col < field.Width; col++)
            {
                var i = row * field.Width + col;
                var j = (field.Y + row) * Resolution + field.X + col;
                weight[j] = field.Weight[i];
                coherence[j] = field.Owner[i] != 0 ? field.Coherence[i] : 0;
            }
        }
        var weightImage = PlanarImage.FromPlanes(Resolution, Resolution, weight);
        var coherenceImage = PlanarImage.FromPlanes(Resolution, Resolution, coherence);
        var sheet = new ReviewSheet(title, 2, 1280);
        foreach (var brow in detection.Brows)
        {
            if (brow.Spine is null)
            {
                sheet.AddEmpty($"{brow.SideName}: not found ({brow.NotFound})");
                sheet.AddEmpty();
                continue;
            }
            var (bx0, by0, bx1, by1) = Box(brow.Mask);
            const int margin = 90;
            var stats = BrowFlowJob.Stats(brow, field);
            int cx = bx0 - margin, cy = by0 - margin, cw = bx1 - bx0 + 2 * margin, ch = by1 - by0 + 2 * margin;
            sheet.Add($"{brow.SideName} flow (cyan template, yellow measured; dot = root): measured share {stats.MeasuredShare:P0}, mean turn {stats.MeanTurnDegrees:0} deg",
                SheetImages.Crop(overlay, cx - fx, cy - fy, cw, ch));
            sheet.Add($"{brow.SideName} template only (fidelity 0)", SheetImages.Crop(template, cx - fx, cy - fy, cw, ch));
            sheet.Add($"{brow.SideName} measured weight w (white = follows the painted strands)", SheetImages.Crop(weightImage, cx, cy, cw, ch));
            sheet.Add($"{brow.SideName} coherence c", SheetImages.Crop(coherenceImage, cx, cy, cw, ch));
        }
        if (detection.Left.Spine is { } spine)
        {
            // A 2x detail around the left brow at t = 0.3 (between head and body).
            var (cx, cy) = spine.Evaluate(0.3f);
            const int half = 160;
            int x0 = (int)cx - half - fx, y0 = (int)cy - half / 2 - fy;
            sheet.Add("L detail at t = 0.3, 2x, flow", SheetImages.Enlarge(SheetImages.Crop(overlay, x0, y0, 2 * half, half), 2));
            var plain = SheetImages.Crop(diffuse, (int)cx - half, (int)cy - half / 2, 2 * half, half);
            sheet.Add("L detail at t = 0.3, 2x, diffuse", SheetImages.Enlarge(SheetImages.ToRgb(plain), 2));
        }
        return sheet.Render();
    }

    private static (int X0, int Y0, int X1, int Y1) Box(float[] mask)
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0)
                continue;
            int x = i % Resolution, y = i / Resolution;
            (x0, x1, y0, y1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(y0, y), Math.Max(y1, y));
        }
        return (x0, y0, x1, y1);
    }
}
