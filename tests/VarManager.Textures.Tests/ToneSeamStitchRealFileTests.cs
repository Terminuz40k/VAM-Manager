using System.Globalization;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Review;
using VarManager.Textures.Tone;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T5-4 on the real skins in samples/ (git-ignored): the two-skin pair of T5-3 (the palest and the
/// darkest G2F-layout skin, torso and limbs at 2048) tone-matched both ways in the spatial mode, each
/// island on its own (<c>spatialSeams island</c>, T5-2) and stitched across the seams (the default).
/// The stitched run must pass the T5-3 seam check as asked (no fallback); the per-island run, the
/// control, steps at the shoulders. Skins are named only "sample skin n". With VM_REVIEW=1 the sheets
/// go to out/review/T5-4/ (or VM_REVIEW_OUT/T5-4).
/// </summary>
[Collection(LargeImages.Name)]
public class ToneSeamStitchRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<ToneSeamStitchRealFileTests>>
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
            return Directory.CreateDirectory(Path.Combine(configured, "T5-4")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T5-4")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T5-4")).FullName;
    }

    private static bool Review => Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 };

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    [TwoSampleSkinsFact]
    public void Stitched_spatial_tone_match_passes_the_seam_check_without_falling_back()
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
        var a = skins.MaxBy(s => MeanL(s.Tiles[0], maps![0]))!;
        var b = skins.MinBy(s => MeanL(s.Tiles[0], maps![0]))!;
        output.WriteLine($"A = {a.Label} (palest), B = {b.Label} (darkest), {size} px");

        var runs = new List<(string Name, Skin From, PlanarImage[] Island, PlanarImage[] Stitched)>();
        foreach (var (from, to) in new[] { (b, a), (a, b) })
        {
            var outputs = new Dictionary<string, PlanarImage[]>();
            foreach (var seams in new[] { "island", "stitch" })
            {
                var name = $"{from.Label} onto {to.Label}, spatial, {seams}";
                var job = new JobFile
                {
                    Type = ToneMatchJob.TypeName,
                    Output = temp.File($"out_{from.Label.Replace(' ', '_')}_{seams}"),
                    Inputs = [.. to.Pngs, .. from.Pngs, figure, uvSet],
                    Seed = 1,
                };
                job.Parameters["tiles"] = string.Join(",", SampleSkins.Tiles);
                job.Parameters["mode"] = "spatial";
                if (seams == "island")
                {
                    job.Parameters["spatialSeams"] = "island";
                    job.Parameters["seamCheck"] = "warn"; // the per-island output as asked: the control
                }
                var run = JobRunner.Run(job, temp.Path);
                var report = JsonNode.Parse(File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
                var log = File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-log_")).Path);
                output.WriteLine($"--- {name}: job log ---");
                output.WriteLine(log.TrimEnd());

                var check = report["seamCheck"]!;
                var seam = check["seams"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "torso|limbs")!;
                var parts = seam["parts"]!.AsArray().Select(p => (Label: p!["label"]!.GetValue<string>(),
                    Added: p["meanAfter"]!.GetValue<double>() - p["meanBefore"]!.GetValue<double>())).ToList();
                output.WriteLine(F($"{name}: mean {seam["added"]!.GetValue<double>():+0.000;-0.000}, P90 {seam["addedP90"]!.GetValue<double>():+0.000;-0.000}, ") +
                    string.Join(", ", parts.Select(p => F($"{p.Label} {p.Added:+0.000;-0.000}"))));
                Assert.Equal(seams, report["spatialSeams"]!.GetValue<string>());
                Assert.Equal(seams == "stitch", report["spatialSeamsBuilt"]!.GetValue<bool>());
                if (seams == "stitch")
                {
                    // T5-4: spatial as asked, every gate of T5-3 passed, no shoulder part above 0.5.
                    Assert.Equal("spatial", report["mode"]!.GetValue<string>());
                    Assert.False(check["fellBack"]!.GetValue<bool>(), name);
                    Assert.True(seam["passed"]!.GetValue<bool>(), $"{name}: {seam.ToJsonString()}");
                    Assert.True(seam["added"]!.GetValue<double>() <= ToneSeamCheck.MaxAdded);
                    Assert.True(seam["addedP90"]!.GetValue<double>() <= ToneSeamCheck.MaxLocalAdded);
                    Assert.All(parts, p => Assert.True(p.Added <= ToneSeamCheck.MaxAdded, $"{name}: {p.Label} {p.Added:0.000}"));
                    Assert.Contains("spatialSeams stitch (T5-4)", log);
                }
                else
                {
                    // Control: each island on its own steps at the shoulders (T5-3's finding).
                    Assert.Contains(parts, p => p.Label.Contains("shoulder") && p.Added > ToneSeamCheck.MaxAdded);
                }
                outputs[seams] = SampleSkins.Tiles.Select(t => ImageIO.Load(run.Files.Single(f =>
                    Path.GetFileName(f.Path).StartsWith($"{from.Label.Replace(' ', '_')}_{t}D_tone_", StringComparison.OrdinalIgnoreCase)).Path).Image).ToArray();
            }

            // Outside the stitched reach nothing changes: the gutter of both outputs is the new set's own
            // (beyond the pad) and the two outputs differ only near seams. The pad is rebuilt from the
            // islands in both, so compare gutter texels farther than 8 px from any island.
            for (var k = 0; k < SampleSkins.Tiles.Length; k++)
            {
                var far = FarGutter(maps![k], 8);
                for (var c = 0; c < 3; c++)
                    for (var i = 0; i < far.Length; i++)
                        if (far[i])
                            Assert.Equal(outputs["island"][k][c][i], outputs["stitch"][k][c][i]);
            }
            runs.Add(($"{from.Label} onto {to.Label}", from, outputs["island"], outputs["stitch"]));
        }

        // Every seam between the two tiles or inside one (fingers, toes, the limb cuts): the stitch must
        // not leave any seam group worse than per island (nail seams aside). Mean per-sample ΔE76 (2 texels deep), grouped by name.
        var table = SeamTableBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default, size);
        foreach (var (name, from, island, stitched) in runs)
        {
            foreach (var group in table.Seams.Where(s => s.TileA >= 0 && SampleSkins.Tiles.Contains(table.TileNames[s.TileA]) && SampleSkins.Tiles.Contains(table.TileNames[s.TileB]))
                .GroupBy(s => s.Name).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                double Mean(PlanarImage[] images)
                {
                    double sum = 0;
                    var count = 0;
                    foreach (var seam in group)
                    {
                        var steps = SeamCheck.DeltaE(table, seam, table.SamplesOf(seam).ToArray(),
                            t => (maps![Array.IndexOf(SampleSkins.Tiles, t)], images[Array.IndexOf(SampleSkins.Tiles, t)]), 2);
                        foreach (var v in steps.Where(float.IsFinite))
                        {
                            sum += v;
                            count++;
                        }
                    }
                    return count == 0 ? double.NaN : sum / count;
                }
                double before = Mean(from.Tiles), perIsland = Mean(island), withStitch = Mean(stitched);
                output.WriteLine(F($"{name}: {group.Key} ({group.Sum(s => s.SampleCount)} samples): new set {before:0.00}, per island {perIsland:0.00}, stitched {withStitch:0.00}"));
                // Nail seams are left out: the nails are kept as they were, so their step only follows the
                // shift's size. These are single-sample steps (detail included, no smoothing along the seam),
                // so a seam the new set already has (Hips|Hips, 3.4 in one skin) may move by a tenth either way.
                if (!group.Key.Contains("nail", StringComparison.OrdinalIgnoreCase))
                    Assert.True(withStitch <= perIsland + 0.25, F($"{name}: {group.Key} stitched {withStitch:0.00} vs per island {perIsland:0.00}"));
            }
        }

        if (Review)
            WriteSheets(table, maps!, runs);
    }

    /// <summary>Gutter texels farther than <paramref name="distance"/> from every island.</summary>
    private static bool[] FarGutter(UvTileMaps maps, int distance)
    {
        var w = maps.Resolution;
        var field = DistanceTransform.Compute(Array.ConvertAll(maps.Island, id => id >= 0), w, w);
        return Array.ConvertAll(field.Distance, d => d > distance);
    }

    private static void WriteSheets(SeamTable table, UvTileMaps[] maps, List<(string Name, Skin From, PlanarImage[] Island, PlanarImage[] Stitched)> runs)
    {
        var folder = ReviewFolder();
        var index = new List<string>();
        var rows = 24;
        var seams = table.Named("torso|limbs").ToList();
        var n = 0;
        foreach (var (name, from, island, stitched) in runs)
        {
            n++;
            // 1. Seam strips per torso|limbs part: the new set, each island on its own, stitched.
            var strips = new ReviewSheet($"T5-4 torso|limbs seam, {name}: per part, new set / spatial per island (T5-2) / spatial stitched (T5-4); torso band above the seam, limbs below", 3, 1024);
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
                    return Taller(pair, 4);
                }
                strips.Add($"{seam.Label}: new set", Pair(from.Tiles[0], from.Tiles[1]));
                strips.Add($"{seam.Label}: per island", Pair(island[0], island[1]));
                strips.Add($"{seam.Label}: stitched", Pair(stitched[0], stitched[1]));
            }
            var file = $"t5-4_seam_strips_{n}.png";
            ImageIO.SavePng(strips.Render(), Path.Combine(folder, file));
            index.Add($"{file}: {name}: torso|limbs strips, new set / per island / stitched");

            // 2. Whole tiles: per island, stitched, and where they differ (ΔE heatmap, 0..3).
            var tiles = new ReviewSheet($"T5-4 {name}: per island (T5-2), stitched (T5-4), ΔE between them (heatmap 0..3)", 3, 768);
            for (var k = 0; k < 2; k++)
            {
                var w = island[k].Width;
                tiles.Add($"{SampleSkins.Tiles[k]}: per island", SheetImages.ToRgb(island[k]));
                tiles.Add($"{SampleSkins.Tiles[k]}: stitched", SheetImages.ToRgb(stitched[k]));
                tiles.Add($"{SampleSkins.Tiles[k]}: ΔE per island → stitched", Heatmap.Colorize(Heatmap.DeltaE(island[k], stitched[k]), w, w, 3f));
            }
            file = $"t5-4_tiles_{n}.png";
            ImageIO.SavePng(tiles.Render(), Path.Combine(folder, file));
            index.Add($"{file}: {name}: whole tiles and the ΔE between per island and stitched");

            // 3. Close-ups round each shoulder seam on both tiles.
            var crops = new ReviewSheet($"T5-4 {name}: shoulder close-ups, new set / per island / stitched", 3, 512);
            foreach (var seam in seams.Where(s => s.Part == "shoulder"))
            {
                var samples = table.SamplesOf(seam).ToArray();
                foreach (var (k, sideA) in new[] { (0, true), (1, false) })
                {
                    var placement = SeamPlacement.Build(maps[k], table, samples, sideA);
                    var w = maps[k].Resolution;
                    int x0 = (int)placement.X.Min(), x1 = (int)placement.X.Max(), y0 = (int)placement.Y.Min(), y1 = (int)placement.Y.Max();
                    var margin = w / 16;
                    x0 = Math.Max(0, x0 - margin);
                    y0 = Math.Max(0, y0 - margin);
                    x1 = Math.Min(w - 1, x1 + margin);
                    y1 = Math.Min(w - 1, y1 + margin);
                    PlanarImage Cut(PlanarImage image) => SheetImages.ToRgb(SheetImages.Crop(image, x0, y0, x1 - x0 + 1, y1 - y0 + 1));
                    crops.Add($"{seam.Label} on {SampleSkins.Tiles[k]}: new set", Cut(from.Tiles[k]));
                    crops.Add("per island", Cut(island[k]));
                    crops.Add("stitched", Cut(stitched[k]));
                }
            }
            file = $"t5-4_shoulders_{n}.png";
            ImageIO.SavePng(crops.Render(), Path.Combine(folder, file));
            index.Add($"{file}: {name}: shoulder close-ups on torso and limbs");

            // 4. Close-ups of a hand and the feet on the limbs tile (fingertip and toe cuts are seams too).
            var ends = new ReviewSheet($"T5-4 {name}: limbs tile, hand and feet, new set / per island / stitched / ΔE per island → stitched (0..3)", 4, 512);
            foreach (var (label, fx, fy, fw, fh) in new[] { ("hand", 0.45, 0.0, 0.25, 0.36), ("feet", 0.33, 0.8, 0.36, 0.2) })
            {
                var w = island[1].Width;
                int x0 = (int)(fx * w), y0 = (int)(fy * w), cw = (int)(fw * w), ch = (int)(fh * w);
                PlanarImage Cut(PlanarImage image) => SheetImages.ToRgb(SheetImages.Crop(image, x0, y0, cw, ch));
                ends.Add($"{label}: new set", Cut(from.Tiles[1]));
                ends.Add("per island", Cut(island[1]));
                ends.Add("stitched", Cut(stitched[1]));
                ends.Add("ΔE", Cut(Heatmap.Colorize(Heatmap.DeltaE(island[1], stitched[1]), w, w, 3f)));
            }
            file = $"t5-4_hands_feet_{n}.png";
            ImageIO.SavePng(ends.Render(), Path.Combine(folder, file));
            index.Add($"{file}: {name}: hand and feet close-ups on the limbs tile");
        }
        File.WriteAllLines(Path.Combine(folder, "index.txt"), index);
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
