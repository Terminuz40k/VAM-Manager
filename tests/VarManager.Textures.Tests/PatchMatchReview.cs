using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;

namespace VarManager.Textures.Tests;

/// <summary>
/// Review sheets for T3-2 (CLAUDE.md "Visual review"): painted dots and a large hole in a procedural
/// skin texture and, when samples/ is present, painted blemishes, a 300 px hole and a hole on an
/// island edge in a real torso diffuse, filled through a patchmatch fill job with its debug maps.
/// Each row: before, after, donor check (green valid, red violation, yellow unfilled), donor offsets.
/// Writes to out/review/T3-2/ only when VM_REVIEW is set (skipped otherwise).
/// </summary>
[Collection(LargeImages.Name)]
public class PatchMatchReview : IClassFixture<ReleaseAfterClass<PatchMatchReview>>
{
    private const int Cell = 384;

    [ReviewFact]
    public void Write_procedural_sheet()
    {
        var outDir = OutDir();
        const int size = 1024;
        var clean = PatchMatchTests.ProceduralSkin(size, size, seed: 21);
        var dots = PatchMatchTests.Dots(size, 40, seed: 4);
        var painted = PatchMatchTests.PaintDots(clean, dots);
        var mask = PatchMatchTests.DotMask(size, size, dots, extra: 3);
        var big = HarmonicFillTests.Disk(size, size, 700, 300, 90);
        for (var i = 0; i < mask.Length; i++)
            mask[i] = Math.Max(mask[i], big[i]);

        var result = PatchFill.Fill(painted, mask, options: new PatchFillOptions { PatchMatch = new PatchMatchOptions { Seed = 1 } });
        var harmonic = HarmonicFill.Fill(painted, mask);
        var donors = DonorDebug.Render(result.Match.Check, size, size, painted);
        var offsets = DonorDebug.Offsets(result.Match.Correspondence, result.Match.DonorRadius, painted);

        var sheet = new ReviewSheet($"T3-2 procedural skin: 40 dots + 180 px hole; violations {result.Match.Check.Violations}, unfilled {result.Match.Unfilled}, levels {result.Match.Levels}, patch {result.Match.PatchSize}", 5, Cell);
        var d = dots[0];
        foreach (var (name, x, y, w, h) in new[]
        {
            ("whole", 0, 0, size, size),
            ("180 px hole, 1:1", 700 - 160, 300 - 160, 320, 320),
            ("dot 1, 1:1 x4", (int)d.X - 24, (int)d.Y - 24, 48, 48),
        })
        {
            sheet.Add($"{name}: clean", SheetImages.Crop(clean, x, y, w, h));
            sheet.Add("painted", SheetImages.Crop(painted, x, y, w, h));
            sheet.Add("harmonic only (T3-1)", SheetImages.Crop(harmonic, x, y, w, h));
            sheet.Add("patchmatch", SheetImages.Crop(result.Image, x, y, w, h));
            sheet.Add("donor check", SheetImages.Crop(donors, x, y, w, h));
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(outDir, "procedural_fill.png"));
        ImageIO.SavePng(offsets, Path.Combine(outDir, "procedural_offsets.png"));
        Assert.Equal(0, result.Match.Check.Violations);
    }

    [ReviewFact(NeedsSamples = true)]
    public void Write_torso_sheet()
    {
        var torsoPath = Samples.Find(Path.Combine("Genesis2female", "Diffuse"), "TorsoD.jpg");
        Assert.True(torsoPath is not null, $"samples/ is at {Samples.Root} but has no Genesis2female/Diffuse/TorsoD.jpg, which this sheet needs.");
        var outDir = OutDir();
        var inputs = Path.Combine(Path.GetDirectoryName(outDir)!, "T3-2-inputs");
        Directory.CreateDirectory(inputs);

        var torso = ImageIO.Load(torsoPath!).Image;
        int w = torso.Width, h = torso.Height;
        var s = w / 4096f;
        // The same blemishes, 300 px hole and island-edge hole as the T3-1 sheets, for comparison.
        (int X, int Y, float R)[] blemishes = [((int)(1440 * s), (int)(2320 * s), 8 * s), ((int)(2400 * s), (int)(2240 * s), 6 * s), ((int)(2400 * s), (int)(2640 * s), 10 * s)];
        var painted = PatchMatchTests.PaintDots(torso, blemishes.Select(b => ((float)b.X, (float)b.Y, b.R)));
        (int X, int Y, float R) areola = ((int)(1744 * s), (int)(1856 * s), 150 * s);
        (int X, int Y, float R) edge = ((int)(830 * s), (int)(2400 * s), 80 * s);
        var mask = new float[w * h];
        foreach (var (x, y, r) in blemishes.Select(b => (b.X, b.Y, 1.5f * b.R + 6 * s)).Append(areola).Append(edge))
        {
            var disk = HarmonicFillTests.Disk(w, h, x, y, r);
            for (var i = 0; i < mask.Length; i++)
                mask[i] = Math.Max(mask[i], disk[i]);
        }
        // Islands: brighter than the black gutter and darker than the white outline the tile draws round
        // them (the outline isn't skin; on a real island map it is gutter), eroded past both.
        var valid = Morphology.Erode(Enumerable.Range(0, w * h)
            .Select(i => 0.2126f * torso[0][i] + 0.7152f * torso[1][i] + 0.0722f * torso[2][i])
            .Select(l => l is > 0.08f and < 0.95f ? 1f : 0f).ToArray(), w, h, 4 * s);
        string paintedPath = Path.Combine(inputs, "torso_blemished_D.png"), maskPath = Path.Combine(inputs, "torso_mask.png"),
            validPath = Path.Combine(inputs, "torso_valid.png"), jobPath = Path.Combine(inputs, "fill.json");
        ImageIO.SavePng(painted, paintedPath);
        ImageIO.SavePng(PlanarImage.FromPlanes(w, h, mask), maskPath);
        ImageIO.SavePng(PlanarImage.FromPlanes(w, h, valid), validPath);
        var job = new JobFile { Type = FillJob.TypeName, Output = outDir, Inputs = [paintedPath, maskPath, validPath], Seed = 1 };
        job.Parameters["method"] = "patchmatch";
        job.Parameters["debug"] = true;
        job.Save(jobPath);
        var started = DateTime.UtcNow;
        var result = JobRunner.RunFile(jobPath);
        var seconds = (DateTime.UtcNow - started).TotalSeconds;
        PlanarImage Output(string prefix) => ImageIO.Load(result.Files.First(f => Path.GetFileName(f.Path).StartsWith(prefix)).Path).Image;
        var after = Output("torso_blemished_D_fill_");
        var donors = Output("torso_blemished_D_donors_");
        var offsets = Output("torso_blemished_D_offsets_");
        var before = ImageIO.Load(paintedPath).Image;
        var harmonic = HarmonicFill.Fill(before, mask, valid);

        var sheet = new ReviewSheet($"T3-2 torso: patchmatch fill job (seed 1, {seconds:F1} s): blemishes, 300 px hole, island edge", 5, Cell);
        var regions = blemishes.Select((b, i) => ($"blemish {i + 1}, 1:1", b.X - 48, b.Y - 48, 96, 96)).ToList();
        regions.Add(("300 px hole, 1:1", areola.X - 230, areola.Y - 230, 460, 460));
        regions.Add(("island edge, 1:1", edge.X - 150, edge.Y - 150, 300, 300));
        foreach (var (name, x, y, rw, rh) in regions)
        {
            sheet.Add($"{name}: before", SheetImages.Crop(before, x, y, rw, rh));
            sheet.Add("harmonic only (T3-1)", SheetImages.Crop(harmonic, x, y, rw, rh));
            sheet.Add("patchmatch", SheetImages.Crop(after, x, y, rw, rh));
            sheet.Add("donor check", SheetImages.Crop(donors, x, y, rw, rh));
            sheet.Add("donor offsets", SheetImages.Crop(offsets, x, y, rw, rh));
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(outDir, "torso_fill.png"));

        // The large holes at true size, to look for repetition and seams.
        var close = new ReviewSheet("T3-2 torso at 1:1: 300 px hole and island edge (before, patchmatch)", 2, 460);
        foreach (var (name, x, y, rw, rh) in regions.Skip(3))
        {
            close.Add($"{name}: before", SheetImages.Crop(before, x, y, rw, rh));
            close.Add("patchmatch", SheetImages.Crop(after, x, y, rw, rh));
        }
        ImageIO.SavePng(close.Render(), Path.Combine(outDir, "torso_holes_1to1.png"));
    }

    private static string OutDir()
    {
        var dir = Path.Combine(RepoRoot(), "out", "review", "T3-2");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("Repo root not found.");
    }
}
