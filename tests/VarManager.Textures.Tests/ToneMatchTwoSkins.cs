using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// The real skins in samples/ (git-ignored) that are in VaM's G2F UV layout: the samples' G2F reference
/// skin and the converter's prototype outputs. They are found by path and named only "sample skin n"
/// (in path order), never by their files, so no real skin, character or creator is named here.
/// </summary>
internal static class SampleSkins
{
    public static readonly string[] Tiles = ["torso", "limbs"];

    public sealed record Skin(string Label, string[] Paths);

    /// <summary>Every G2F-layout skin with a torso and a limbs diffuse tile, in path order.</summary>
    public static IReadOnlyList<Skin> Candidates()
    {
        if (Samples.Root is not { } root)
            return [];
        var sets = new List<string[]>();
        var reference = Path.Combine(root, "Genesis2female", "Diffuse");
        if (File.Exists(Path.Combine(reference, "TorsoD.jpg")) && File.Exists(Path.Combine(reference, "LimbsD.jpg")))
            sets.Add([Path.Combine(reference, "TorsoD.jpg"), Path.Combine(reference, "LimbsD.jpg")]);
        var converted = Path.Combine(root, "converted");
        if (Directory.Exists(converted))
        {
            foreach (var folder in Directory.EnumerateDirectories(converted).Order(StringComparer.OrdinalIgnoreCase))
            {
                var paths = Tiles.Select(t => Directory.EnumerateFiles(folder, $"*_{t}_D.png").Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault()).ToArray();
                if (paths.All(p => p is not null))
                    sets.Add(paths!);
            }
        }
        return sets.Select((p, i) => new Skin($"sample skin {i + 1}", p)).ToList();
    }

    /// <summary>The smallest tone gap (mean ΔE between the palest and the darkest skin) the two-skin test needs.</summary>
    public const double MinimumGap = 6;

    private static readonly Lazy<double> QuickGapValue = new(ComputeQuickGap);

    /// <summary>
    /// A quick estimate of the mean ΔE between the palest and the darkest candidate, from 256 px
    /// decodes, over texels that look like skin (L 30 to 95, chroma above 5: not the black gutter or
    /// white lines). Only to decide whether the test can run; the test measures properly. 0 with fewer
    /// than two candidates.
    /// </summary>
    public static double QuickGap => QuickGapValue.Value;

    private static double ComputeQuickGap()
    {
        var means = new List<Lab>();
        foreach (var skin in Candidates())
        {
            double l = 0, a = 0, b = 0;
            long n = 0;
            foreach (var path in skin.Paths)
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(path);
                image.DecodePixelWidth = 256;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                var bgr = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
                var stride = bgr.PixelWidth * 3;
                var pixels = new byte[stride * bgr.PixelHeight];
                bgr.CopyPixels(pixels, stride, 0);
                for (var i = 0; i < pixels.Length; i += 3)
                {
                    var v = ColorSpace.SrgbToLab(pixels[i + 2] / 255.0, pixels[i + 1] / 255.0, pixels[i] / 255.0);
                    if (v.L is < 30 or > 95 || Math.Sqrt(v.A * v.A + v.B * v.B) <= 5)
                        continue;
                    l += v.L;
                    a += v.A;
                    b += v.B;
                    n++;
                }
            }
            if (n > 0)
                means.Add(new Lab(l / n, a / n, b / n));
        }
        if (means.Count < 2)
            return 0;
        return ColorSpace.DeltaE76(means.MaxBy(m => m.L), means.MinBy(m => m.L));
    }
}

/// <summary>
/// A fact that needs two G2F-layout skins in samples/ with clearly different tone: skipped, not
/// failed, when samples/ is absent, holds fewer than two such skins, or their quick tone gap is
/// below <see cref="SampleSkins.MinimumGap"/>.
/// </summary>
internal sealed class TwoSampleSkinsFactAttribute : FactAttribute
{
    public TwoSampleSkinsFactAttribute()
    {
        if (Samples.Root is null)
            Skip = "samples/ not found (set VM_SAMPLES to point at it).";
        else if (SampleSkins.Candidates().Count < 2)
            Skip = "samples/ holds fewer than two G2F-layout skins with torso and limbs tiles.";
        else if (SampleSkins.QuickGap < SampleSkins.MinimumGap)
            Skip = $"the G2F-layout skins in samples/ are too close in tone (about mean dE {SampleSkins.QuickGap:0.0}, needs {SampleSkins.MinimumGap}).";
    }
}

/// <summary>
/// T5-1 acceptance on two different real skins (the user's decision: the tone match moves one skin onto
/// a different skin's tone; there is no pale/tanned pair of one skin). Skin B is tone-matched onto
/// skin A with the job's defaults; the result is then measured from the written PNGs over each image's
/// own skin mask, with a mask and statistics built here, independent of the job's: the UV islands
/// eroded by 3 px × s, minus the nail surfaces grown by 8 px × s, minus texels more than 2.5 robust
/// sigmas from the median in L or chroma (areolas and odd spots); plain means and percentiles, not
/// the job's trimmed means. Per-texel ΔE means nothing here: A and B are different textures.
/// </summary>
[Collection(LargeImages.Name)]
public class ToneMatchTwoSkins(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<ToneMatchTwoSkins>>
{
    private const int Shrink = 2; // 2048, to keep the run short
    private static readonly double[] Percentiles = [0.05, 0.25, 0.50, 0.75, 0.95];

    private sealed record Measure(double[] Mean, double[] Spread, double[][] Pct, long Texels, int[][] Histogram);

    private sealed class Skin
    {
        public required string Label { get; init; }
        public required PlanarImage[] Tiles { get; init; }
        public required string[] Pngs { get; init; }
    }

    [TwoSampleSkinsFact]
    public void Tone_match_moves_one_real_skin_onto_a_different_one()
    {
        var candidates = SampleSkins.Candidates();
        using var temp = new TempDir();
        var (figure, uvSet) = ToneMatchReview.Dsf();
        var source = new UvMapSource(figure, uvSet);
        int size = 0;
        UvTileMaps[]? maps = null;

        // Load every candidate (2048, quantized to 8 bit, as PNG) and measure its tone.
        var skins = new List<(Skin Skin, Measure M)>();
        Directory.CreateDirectory(temp.File("inputs"));
        foreach (var c in candidates)
        {
            var tiles = c.Paths.Select(p => Load(p)).ToArray();
            size = tiles[0].Width;
            maps ??= SampleSkins.Tiles.Select(t => UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[t], size)).ToArray();
            var pngs = new string[tiles.Length];
            for (var k = 0; k < tiles.Length; k++)
            {
                pngs[k] = temp.File(Path.Combine("inputs", $"{c.Label.Replace(' ', '_')}_{SampleSkins.Tiles[k]}D.png"));
                ImageIO.SavePng(tiles[k], pngs[k]);
            }
            var skin = new Skin { Label = c.Label, Tiles = tiles, Pngs = pngs };
            var m = MeasureSkin(tiles, maps);
            output.WriteLine($"{c.Label}: {Describe(m)}");
            skins.Add((skin, m));
        }

        // A is the palest skin (highest mean L), B the darkest: the clearest pair of different tones.
        var a = skins.MaxBy(s => s.M.Mean[0]);
        var b = skins.MinBy(s => s.M.Mean[0]);
        var apart = DeltaE(a.M.Mean, b.M.Mean);
        output.WriteLine($"A = {a.Skin.Label}, B = {b.Skin.Label}: mean dE {apart:0.00} apart");
        // The attribute skipped the test when the quick estimate was below the minimum; this is the full measurement.
        Assert.True(apart >= SampleSkins.MinimumGap, $"the two skins should differ clearly in tone (mean dE {apart:0.00})");

        // B onto A, and A onto B: the tone match goes either way.
        var results = new List<(string Name, Skin From, Skin To, Measure Target, Measure Control, Measure Result, PlanarImage[] Out)>();
        foreach (var (from, to) in new[] { (b, a), (a, b) })
        {
            var job = new JobFile
            {
                Type = ToneMatchJob.TypeName,
                Output = temp.File($"out_{from.Skin.Label.Replace(' ', '_')}"),
                Inputs = [.. to.Skin.Pngs, .. from.Skin.Pngs, figure, uvSet],
                Seed = 1,
            };
            job.Parameters["tiles"] = string.Join(",", SampleSkins.Tiles);
            var run = JobRunner.Run(job, temp.Path);
            // Each output is named after its new-set input (<name>_tone_<hash>.png): match by tile, not by order.
            var pngs = run.Files.Where(f => f.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).ToList();
            Assert.Equal(SampleSkins.Tiles.Length, pngs.Count);
            var written = SampleSkins.Tiles.Select(t => ImageIO.Load(pngs.Single(p =>
                Path.GetFileName(p).StartsWith($"{from.Skin.Label.Replace(' ', '_')}_{t}D_tone_", StringComparison.OrdinalIgnoreCase))).Image).ToArray();
            var result = MeasureSkin(written, maps!);
            var name = $"{from.Skin.Label} onto {to.Skin.Label}";
            results.Add((name, from.Skin, to.Skin, to.M, from.M, result, written));
            Check(name, to.M, from.M, result);
        }

        // Review sheets only on request, like the other review output (VM_REVIEW=1).
        if (Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 })
            WriteSheets(results, skins.ToDictionary(s => s.Skin.Label, s => s.M));
    }

    /// <summary>The acceptance: mean within ΔE 2 of the target, spreads and percentiles closer to it than the control's.</summary>
    private void Check(string name, Measure target, Measure control, Measure result)
    {
        var before = DeltaE(control.Mean, target.Mean);
        var after = DeltaE(result.Mean, target.Mean);
        output.WriteLine($"{name}: control (untouched) mean dE {before:0.00}, result {after:0.00}");
        output.WriteLine($"  target {Describe(target)}");
        output.WriteLine($"  control {Describe(control)}");
        output.WriteLine($"  result {Describe(result)}");
        Assert.True(before > 2, $"{name}: the control should fail the check (mean dE {before:0.00})");
        Assert.True(after < 2, $"{name}: mean dE after the tone match is {after:0.00}");
        string[] channels = ["L", "a", "b"];
        for (var c = 0; c < 3; c++)
        {
            double sBefore = Math.Abs(control.Spread[c] - target.Spread[c]), sAfter = Math.Abs(result.Spread[c] - target.Spread[c]);
            double pBefore = Percentiles.Select((_, j) => Math.Abs(control.Pct[c][j] - target.Pct[c][j])).Average();
            double pAfter = Percentiles.Select((_, j) => Math.Abs(result.Pct[c][j] - target.Pct[c][j])).Average();
            output.WriteLine($"  {channels[c]}: spread gap {sBefore:0.00} -> {sAfter:0.00}; mean percentile gap (P5..P95) {pBefore:0.00} -> {pAfter:0.00}");
            // The spread may already match on a channel; allow noise of 0.15 there, never a clear step away.
            Assert.True(sAfter <= sBefore + 0.15, $"{name}: the {channels[c]} spread moved away from the target ({sBefore:0.00} -> {sAfter:0.00})");
            Assert.True(pAfter < pBefore, $"{name}: the {channels[c]} percentiles did not move toward the target ({pBefore:0.00} -> {pAfter:0.00})");
        }
    }

    private static PlanarImage Load(string path)
    {
        var image = ImageIO.Load(path).Image;
        image = PlanarImage.FromPlanes(image.Width, image.Height, image[0], image[1], image[2]);
        if (Shrink > 1)
            image = SheetImages.Shrink(image, Shrink);
        foreach (var plane in image.Planes)
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        return image;
    }

    private static double DeltaE(double[] p, double[] q) =>
        ColorSpace.DeltaE76(new Lab(p[0], p[1], p[2]), new Lab(q[0], q[1], q[2]));

    private static string Describe(Measure m) =>
        $"mean Lab ({m.Mean[0]:0.00}, {m.Mean[1]:0.00}, {m.Mean[2]:0.00}), sd ({m.Spread[0]:0.00}, {m.Spread[1]:0.00}, {m.Spread[2]:0.00}), " +
        $"P5/P50/P95 L {m.Pct[0][0]:0.0}/{m.Pct[0][2]:0.0}/{m.Pct[0][4]:0.0} a {m.Pct[1][0]:0.0}/{m.Pct[1][2]:0.0}/{m.Pct[1][4]:0.0} " +
        $"b {m.Pct[2][0]:0.0}/{m.Pct[2][2]:0.0}/{m.Pct[2][4]:0.0}, {m.Texels} texels";

    // ---- The independent skin mask and statistics ----

    /// <summary>
    /// This test's own skin mask of one tile image: island texels at least 3 px × s from the gutter,
    /// at least 8 px × s from a fingernail or toenail texel, and within 2.5 robust sigmas of the
    /// image's median L and chroma over those.
    /// </summary>
    internal static bool[] SkinMask(UvTileMaps maps, float[][] lab)
    {
        int n = maps.Resolution;
        var gutter = new bool[n * n];
        var nails = new bool[n * n];
        var nailIds = Enumerable.Range(0, maps.SurfaceNames.Length)
            .Where(s => maps.SurfaceNames[s].Contains("nail", StringComparison.OrdinalIgnoreCase)).ToHashSet();
        for (var i = 0; i < gutter.Length; i++)
        {
            gutter[i] = maps.Island[i] < 0;
            nails[i] = nailIds.Contains(maps.Surface[i]);
        }
        var nearGutter = Near(gutter, n, (int)Math.Ceiling(3.0 * n / 4096));
        var nearNails = Near(nails, n, (int)Math.Ceiling(8.0 * n / 4096));
        var mask = new bool[n * n];
        for (var i = 0; i < mask.Length; i++)
            mask[i] = !nearGutter[i] && !nearNails[i];

        var chroma = new float[mask.Length];
        for (var i = 0; i < mask.Length; i++)
            chroma[i] = MathF.Sqrt(lab[1][i] * lab[1][i] + lab[2][i] * lab[2][i]);
        var (ml, sl) = MedianSigma(lab[0], mask);
        var (mc, sc) = MedianSigma(chroma, mask);
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] && (Math.Abs(lab[0][i] - ml) > 2.5 * sl || Math.Abs(chroma[i] - mc) > 2.5 * sc))
                mask[i] = false;
        }
        return mask;
    }

    /// <summary>True where a set texel lies within the (2r+1)² box: a summed-area table.</summary>
    internal static bool[] Near(bool[] set, int n, int r)
    {
        var sat = new int[(n + 1) * (n + 1)];
        for (var y = 0; y < n; y++)
        {
            var row = 0;
            for (var x = 0; x < n; x++)
            {
                row += set[y * n + x] ? 1 : 0;
                sat[(y + 1) * (n + 1) + x + 1] = sat[y * (n + 1) + x + 1] + row;
            }
        }
        var result = new bool[n * n];
        for (var y = 0; y < n; y++)
        {
            int y0 = Math.Max(0, y - r), y1 = Math.Min(n, y + r + 1);
            for (var x = 0; x < n; x++)
            {
                int x0 = Math.Max(0, x - r), x1 = Math.Min(n, x + r + 1);
                result[y * n + x] = sat[y1 * (n + 1) + x1] - sat[y0 * (n + 1) + x1] - sat[y1 * (n + 1) + x0] + sat[y0 * (n + 1) + x0] > 0;
            }
        }
        return result;
    }

    private static (double Median, double Sigma) MedianSigma(float[] values, bool[] mask)
    {
        var inside = values.Where((_, i) => mask[i]).ToArray();
        Array.Sort(inside);
        var median = inside[inside.Length / 2];
        var deviations = inside.Select(v => Math.Abs(v - median)).ToArray();
        Array.Sort(deviations);
        return (median, 1.4826 * deviations[deviations.Length / 2]);
    }

    /// <summary>Plain mean, standard deviation, percentiles and histograms per Lab channel over both tiles' masks.</summary>
    private static Measure MeasureSkin(PlanarImage[] tiles, UvTileMaps[] maps)
    {
        var values = new List<float>[] { [], [], [] };
        for (var k = 0; k < tiles.Length; k++)
        {
            var labImage = ColorSpace.SrgbToLab(tiles[k]);
            var lab = new[] { labImage[0], labImage[1], labImage[2] };
            var mask = SkinMask(maps[k], lab);
            for (var i = 0; i < mask.Length; i++)
            {
                if (!mask[i])
                    continue;
                for (var c = 0; c < 3; c++)
                    values[c].Add(lab[c][i]);
            }
        }
        var mean = new double[3];
        var spread = new double[3];
        var pct = new double[3][];
        var histogram = new int[3][];
        for (var c = 0; c < 3; c++)
        {
            var v = values[c].ToArray();
            mean[c] = v.Average(x => (double)x);
            spread[c] = Math.Sqrt(v.Average(x => (x - mean[c]) * (x - mean[c])));
            Array.Sort(v);
            pct[c] = Percentiles.Select(p => (double)v[(int)Math.Round(p * (v.Length - 1))]).ToArray();
            histogram[c] = new int[HistogramBins];
            foreach (var x in v)
                histogram[c][Math.Clamp((int)Math.Floor((x - HistogramLow[c]) / HistogramBin), 0, HistogramBins - 1)]++;
        }
        return new Measure(mean, spread, pct, values[0].Count, histogram);
    }

    // ---- Review sheets ----

    private const int HistogramBins = 100;
    private const double HistogramBin = 0.4;
    private static readonly double[] HistogramLow = [45, 0, 5]; // L 45..85, a 0..40, b 5..45 (tails clamped into the end bins)

    private void WriteSheets(List<(string Name, Skin From, Skin To, Measure Target, Measure Control, Measure Result, PlanarImage[] Out)> results,
        Dictionary<string, Measure> all)
    {
        var folder = ReviewFolder();
        var notes = new List<string> { "T5-1 tone match between two different real G2F-layout sample skins (2048), measured over each image's own skin mask.", "" };
        foreach (var (label, m) in all)
            notes.Add($"{label}: {Describe(m)}");
        notes.Add("");
        var index = 0;
        foreach (var (name, from, to, target, control, result, outputs) in results)
        {
            index++;
            var sheet = new ReviewSheet($"T5-1 {name}: target | new set (control) | result; then L, a, b histograms over the skin mask (target blue, control grey, result orange)", 3, 420);
            for (var k = 0; k < outputs.Length; k++)
            {
                sheet.Add($"{SampleSkins.Tiles[k]} target ({to.Label})", to.Tiles[k])
                    .Add($"{SampleSkins.Tiles[k]} new set ({from.Label})", from.Tiles[k])
                    .Add($"{SampleSkins.Tiles[k]} result", outputs[k]);
            }
            // Close-ups: 384 px at 2048 from the torso centre and the limbs' thigh area.
            foreach (var (k, fx, fy) in new[] { (0, 0.5f, 0.55f), (1, 0.25f, 0.3f) })
            {
                var size = outputs[k].Width;
                var crop = 384 * size / 2048;
                int x0 = Math.Clamp((int)(fx * size) - crop / 2, 0, size - crop), y0 = Math.Clamp((int)(fy * size) - crop / 2, 0, size - crop);
                sheet.Add($"{SampleSkins.Tiles[k]} close-up target", SheetImages.Crop(to.Tiles[k], x0, y0, crop, crop))
                    .Add("new set", SheetImages.Crop(from.Tiles[k], x0, y0, crop, crop))
                    .Add("result", SheetImages.Crop(outputs[k], x0, y0, crop, crop));
            }
            string[] channels = ["L", "a", "b"];
            for (var c = 0; c < 3; c++)
                sheet.Add($"{channels[c]} histogram, {HistogramLow[c]:0} to {HistogramLow[c] + HistogramBins * HistogramBin:0}", Histogram(target.Histogram[c], control.Histogram[c], result.Histogram[c]));
            var file = $"two-skins-{index}.png";
            ImageIO.SavePng(sheet.Render(), Path.Combine(folder, file));
            notes.Add($"{file}: {name}");
            notes.Add($"  mean dE to target: control {DeltaE(control.Mean, target.Mean):0.00}, result {DeltaE(result.Mean, target.Mean):0.00}");
            notes.Add($"  target  {Describe(target)}");
            notes.Add($"  control {Describe(control)}");
            notes.Add($"  result  {Describe(result)}");
        }
        File.WriteAllText(Path.Combine(folder, "two-skins-notes.txt"), string.Join(Environment.NewLine, notes));
    }

    /// <summary>Three normalized histograms as lines on one plot.</summary>
    private static PlanarImage Histogram(int[] target, int[] control, int[] result)
    {
        const int w = 400, h = 400, bin = w / HistogramBins;
        var image = new PlanarImage(w, h, 3);
        foreach (var plane in image.Planes)
            Array.Fill(plane, 0.08f);
        var max = new[] { target, control, result }.Max(hist => hist.Max() / (double)hist.Sum());
        var colours = new (float R, float G, float B)[] { (0.3f, 0.6f, 1f), (0.6f, 0.6f, 0.6f), (1f, 0.6f, 0.2f) };
        var series = new[] { control, target, result };
        var order = new[] { 1, 0, 2 };
        for (var s = 0; s < 3; s++)
        {
            var hist = series[s];
            var colour = colours[order[s]];
            var total = (double)hist.Sum();
            var previous = -1;
            for (var x = 0; x < w; x++)
            {
                var y = h - 1 - (int)Math.Round(hist[Math.Min(x / bin, HistogramBins - 1)] / total / max * (h - 10));
                var from = previous < 0 ? y : previous;
                for (var yy = Math.Min(from, y); yy <= Math.Max(from, y); yy++)
                {
                    for (var t = 0; t < 2; t++)
                    {
                        var i = Math.Clamp(yy + t, 0, h - 1) * w + x;
                        image[0][i] = colour.R;
                        image[1][i] = colour.G;
                        image[2][i] = colour.B;
                    }
                }
                previous = y;
            }
        }
        return image;
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T5-1")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T5-1")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T5-1")).FullName;
    }
}
