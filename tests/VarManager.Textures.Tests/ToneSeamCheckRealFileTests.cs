using System.Globalization;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Review;
using VarManager.Textures.Tone;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T5-3 on the real skins in samples/ (git-ignored): the two-skin pair of <see cref="ToneMatchTwoSkins"/>
/// (the palest and the darkest G2F-layout skin, torso and limbs at 2048) tone-matched both ways in the
/// global and the spatial mode; the torso|limbs seam must not get worse by more than ΔE 0.5, and the
/// job log must carry the check. Skins are named only "sample skin n". With VM_REVIEW=1 the seam
/// strips go to out/review/T5-3/ (or VM_REVIEW_OUT/T5-3).
/// </summary>
[Collection(LargeImages.Name)]
public class ToneSeamCheckRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<ToneSeamCheckRealFileTests>>
{
    private const int Shrink = 2;

    private sealed record Skin(string Label, PlanarImage[] Tiles, string[] Pngs);

    private static PlanarImage Load(string path)
    {
        var image = ImageIO.Load(path).Image;
        image = PlanarImage.FromPlanes(image.Width, image.Height, image[0], image[1], image[2]);
        image = SheetImages.Shrink(image, Shrink);
        foreach (var plane in image.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        }
        return image;
    }

    /// <summary>Mean L over the torso tile's island texels: enough to pick the palest and the darkest skin.</summary>
    private static double MeanL(PlanarImage torso, UvTileMaps maps)
    {
        double sum = 0;
        long n = 0;
        for (var i = 0; i < torso.PixelCount; i += 7)
        {
            if (maps.Island[i] < 0)
                continue;
            sum += ColorSpace.SrgbToLab(torso[0][i], torso[1][i], torso[2][i]).L;
            n++;
        }
        return sum / n;
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T5-3")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T5-3")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T5-3")).FullName;
    }

    private static bool Review => Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 };

    [TwoSampleSkinsFact]
    public void Tone_match_of_two_real_skins_keeps_the_torso_limbs_seam()
    {
        using var temp = new TempDir();
        var (figure, uvSet) = ToneMatchReview.Dsf();
        var source = new UvMapSource(figure, uvSet);
        Directory.CreateDirectory(temp.File("inputs"));

        var skins = new List<Skin>();
        UvTileMaps[]? maps = null;
        foreach (var c in SampleSkins.Candidates())
        {
            var tiles = c.Paths.Select(Load).ToArray();
            if (maps is null || maps[0].Resolution != tiles[0].Width)
                maps = SampleSkins.Tiles.Select(t => UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[t], tiles[0].Width)).ToArray();
            var pngs = new string[tiles.Length];
            for (var k = 0; k < tiles.Length; k++)
            {
                pngs[k] = temp.File(Path.Combine("inputs", $"{c.Label.Replace(' ', '_')}_{SampleSkins.Tiles[k]}D.png"));
                ImageIO.SavePng(tiles[k], pngs[k]);
            }
            skins.Add(new Skin(c.Label, tiles, pngs));
        }
        var size = skins[0].Tiles[0].Width;
        Assert.All(skins, s => Assert.All(s.Tiles, t => Assert.Equal(size, t.Width)));
        var a = skins.MaxBy(s => MeanL(s.Tiles[0], maps![0]))!;
        var b = skins.MinBy(s => MeanL(s.Tiles[0], maps![0]))!;
        output.WriteLine($"A = {a.Label} (palest), B = {b.Label} (darkest), {size} px");

        var table = SeamTableBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default, size);
        var depth = SeamCheck.DefaultDepth(size);
        var sheets = new List<(string Name, PlanarImage[] Before, PlanarImage[] After)>();
        foreach (var (from, to) in new[] { (b, a), (a, b) })
        {
            foreach (var mode in new[] { "global", "spatial", "spatial-warn" })
            {
                var name = $"{from.Label} onto {to.Label}, {mode}";
                var job = new JobFile
                {
                    Type = ToneMatchJob.TypeName,
                    Output = temp.File($"out_{from.Label.Replace(' ', '_')}_{mode}"),
                    Inputs = [.. to.Pngs, .. from.Pngs, figure, uvSet],
                    Seed = 1,
                };
                job.Parameters["tiles"] = string.Join(",", SampleSkins.Tiles);
                if (mode != "global")
                    job.Parameters["mode"] = "spatial";
                if (mode == "spatial-warn")
                    job.Parameters["seamCheck"] = "warn"; // the spatial output as asked, for the review sheets
                if (mode == "spatial-warn" && !Review)
                    continue;
                var run = JobRunner.Run(job, temp.Path);
                var report = JsonNode.Parse(File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
                var log = File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-log_")).Path);
                output.WriteLine($"--- {name}: job log ---");
                output.WriteLine(log.TrimEnd());

                var check = report["seamCheck"]!;
                var seam = check["seams"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "torso|limbs")!;
                if (mode != "spatial-warn")
                {
                    Assert.True(seam["passed"]!.GetValue<bool>(), $"{name}: {seam.ToJsonString()}");
                    Assert.True(seam["added"]!.GetValue<double>() <= ToneSeamCheck.MaxAdded, $"{name}: added {seam["added"]}");
                }
                Assert.True(seam["samples"]!.GetValue<int>() > 100, $"{name}: {seam["samples"]} samples");
                var genitals = check["seams"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "torso|genitals")!;
                Assert.Contains("job has no genitals tile", genitals["notMeasured"]!.GetValue<string>());
                Assert.Contains("torso|limbs: new set dE", log);
                Assert.Contains($"tone-match: asked mode {(mode == "global" ? "global" : "spatial")}, written mode ", log);
                Assert.Equal(mode == "global" ? "global" : "spatial", report["requestedMode"]!.GetValue<string>());
                Assert.Contains("torso|genitals: not measured", log);

                // Independent of the job: the check recomputed from the written PNGs.
                var written = SampleSkins.Tiles.Select(t => ImageIO.Load(run.Files.Single(f =>
                    Path.GetFileName(f.Path).StartsWith($"{from.Label.Replace(' ', '_')}_{t}D_tone_", StringComparison.OrdinalIgnoreCase)).Path).Image).ToArray();
                var recheck = new ToneSeamCheck(table, SampleSkins.Tiles, depth);
                for (var k = 0; k < SampleSkins.Tiles.Length; k++)
                    recheck.Add(SampleSkins.Tiles[k], maps![k], from.Tiles[k], written[k]);
                var again = recheck.Results().Single(r => r.Name == "torso|limbs");
                output.WriteLine($"recomputed from the PNGs: {again.Describe()}");
                Assert.Equal(seam["meanAfter"]!.GetValue<double>(), again.MeanAfter, 4);
                sheets.Add((name, from.Tiles, written));
            }
        }

        // Control: the darker skin with its limbs tile 2 L lighter (a seam the set didn't have) fails.
        var lighter = b.Tiles[1].Clone();
        for (var i = 0; i < lighter.PixelCount; i++)
        {
            if (maps![1].Island[i] < 0)
                continue;
            var lab = ColorSpace.SrgbToLab(lighter[0][i], lighter[1][i], lighter[2][i]);
            var (r, g, bl) = ColorSpace.LabToSrgb(new Lab(lab.L + 2, lab.A, lab.B));
            lighter[0][i] = ImageIO.Quantize8((float)r) / 255f;
            lighter[1][i] = ImageIO.Quantize8((float)g) / 255f;
            lighter[2][i] = ImageIO.Quantize8((float)bl) / 255f;
        }
        var control = new ToneSeamCheck(table, SampleSkins.Tiles, depth);
        control.Add("torso", maps![0], b.Tiles[0], b.Tiles[0]);
        control.Add("limbs", maps[1], b.Tiles[1], lighter);
        var caught = control.Results().Single(r => r.Name == "torso|limbs");
        output.WriteLine($"control ({b.Label}, limbs 2 L lighter): {caught.Describe()}");
        foreach (var part in caught.Parts)
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {part.Label}: {part.MeanBefore:0.00} -> {part.MeanAfter:0.00}"));
        Assert.False(caught.Passed);

        if (Review)
            WriteSheets(table, maps, depth, sheets);
    }

    [SamplesFact]
    public void All_three_tiles_of_the_reference_skin_report_the_genitals_seam_as_not_measured()
    {
        // The reference skin has a genitals tile; the converted skins have none. The genitals tile has
        // no UV data (O7), so torso|genitals can't be measured: the log says so, and torso|limbs is checked.
        using var temp = new TempDir();
        var (figure, uvSet) = ToneMatchReview.Dsf();
        Directory.CreateDirectory(temp.File("o"));
        Directory.CreateDirectory(temp.File("n"));
        var originals = new List<string>();
        var news = new List<string>();
        for (var k = 0; k < 3; k++)
        {
            var tile = ToneMatchReview.LoadTile(k, Shrink);
            var o = temp.File(Path.Combine("o", ToneMatchReview.Tiles[k] + "D.png"));
            ImageIO.SavePng(ToneMatchReview.SyntheticTan(tile), o);
            var n = temp.File(Path.Combine("n", ToneMatchReview.Tiles[k] + "D.png"));
            ImageIO.SavePng(tile, n);
            originals.Add(o);
            news.Add(n);
        }
        var job = new JobFile { Type = ToneMatchJob.TypeName, Output = temp.File("out"), Inputs = [.. originals, .. news, figure, uvSet], Seed = 1 };
        var run = JobRunner.Run(job, temp.Path);
        var log = File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-log_")).Path);
        output.WriteLine(log.TrimEnd());
        Assert.Contains("torso|genitals: not measured: the genitals tile has no UV data yet (open check O7)", log);
        Assert.Matches(@"torso\|limbs: new set dE [\d.]+, output dE [\d.]+ \([+-][\d.]+, P90 of the per-sample increase [+-][\d.]+\) over \d+ samples: ok", log);
    }

    /// <summary>Per run: each torso|limbs part's strip, the new set above the output (torso band over limbs band in each).</summary>
    private static void WriteSheets(SeamTable table, UvTileMaps[] maps, int depth, List<(string Name, PlanarImage[] Before, PlanarImage[] After)> runs)
    {
        var folder = ReviewFolder();
        var rows = 24;
        var seams = table.Named("torso|limbs").ToList();
        var index = 0;
        foreach (var (name, before, after) in runs)
        {
            var sheet = new ReviewSheet($"T5-3 torso|limbs seam, {name}: per part, new set (left) and output (right); torso band above the seam, limbs below", 2, 1024);
            foreach (var seam in seams)
            {
                var samples = table.SamplesOf(seam).ToArray();
                var torso = SeamPlacement.Build(maps[0], table, samples, sideA: true);
                var limbs = SeamPlacement.Build(maps[1], table, samples, sideA: false);
                var all = Enumerable.Range(0, samples.Length).ToArray();
                PlanarImage Pair(PlanarImage t, PlanarImage l)
                {
                    var top = SheetImages.ToRgb(SeamStrip.Extract(t, torso, all, rows, seamAtBottom: true));
                    var bottom = SheetImages.ToRgb(SeamStrip.Extract(l, limbs, all, rows, seamAtBottom: false));
                    var pair = new PlanarImage(all.Length, 2 * rows, 3);
                    for (var c = 0; c < 3; c++)
                    {
                        Array.Copy(top[c], 0, pair[c], 0, top.PixelCount);
                        Array.Copy(bottom[c], 0, pair[c], top.PixelCount, bottom.PixelCount);
                    }
                    // Taller, so the step is easy to see: each row 4 times.
                    return Taller(pair, 4);
                }
                sheet.Add($"{seam.Label}: new set", Pair(before[0], before[1]));
                sheet.Add($"{seam.Label}: output", Pair(after[0], after[1]));
            }
            ImageIO.SavePng(sheet.Render(), Path.Combine(folder, $"t5-3_seam_strips_{++index}.png"));
            File.AppendAllText(Path.Combine(folder, "index.txt"), $"t5-3_seam_strips_{index}.png: {name}{Environment.NewLine}");
        }
    }

    private static PlanarImage Taller(PlanarImage image, int n)
    {
        var result = new PlanarImage(image.Width, image.Height * n, image.Channels);
        for (var c = 0; c < image.Channels; c++)
        {
            for (var row = 0; row < result.Height; row++)
                Array.Copy(image[c], row / n * image.Width, result[c], row * image.Width, image.Width);
        }
        return result;
    }
}
