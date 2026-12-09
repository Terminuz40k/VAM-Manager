using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;

namespace VarManager.Textures.Tests;

/// <summary>
/// Review sheets for T3-1 (CLAUDE.md "Visual review"): a 300 px hole in a smooth synthetic gradient
/// and, when samples/ is present, painted blemishes, a 300 px hole and a hole on an island edge in a
/// real torso diffuse, filled through a fill job. Writes to out/review/T3-1/ only when VM_REVIEW is
/// set (skipped otherwise), so normal test runs never write files.
/// </summary>
[Collection(LargeImages.Name)]
public class HarmonicFillReview : IClassFixture<ReleaseAfterClass<HarmonicFillReview>>
{
    [ReviewFact]
    public void Write_review_sheets()
    {
        var root = RepoRoot();
        var outDir = Path.Combine(root, "out", "review", "T3-1");
        var inputs = Path.Combine(root, "out", "review", "T3-1-inputs");
        Directory.CreateDirectory(outDir);
        Directory.CreateDirectory(inputs);

        // Synthetic: a curved (non-harmonic) colour gradient with a dark blot, filled through a 300 px hole.
        const int size = 1024;
        var clean = new PlanarImage(size, size, 3);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                float u = x / (size - 1f), v = y / (size - 1f);
                clean.Set(0, x, y, 0.35f + 0.45f * u * u);
                clean.Set(1, x, y, 0.25f + 0.3f * MathF.Sin(MathF.PI * v));
                clean.Set(2, x, y, 0.2f + 0.4f * u * v);
            }
        }
        var blotted = Paint(clean, [(560, 470, 100f)], 0.12f, 0.06f, 0.05f);
        var hole = HarmonicFillTests.Disk(size, size, 560, 470, 150);
        var filled = HarmonicFill.Fill(blotted, hole);
        ReviewRegion[] gradientRegions = [new("whole", 0, 0, size, size), new("hole, 1:1", 330, 240, 460, 460)];
        Save(ReviewSheets.Compare("T3-1 gradient: blot → harmonic fill (300 px hole)",
            new ComparePair { BeforeDiffuse = blotted, AfterDiffuse = filled }, gradientRegions, 460), Path.Combine(outDir, "gradient_fill.png"));
        Save(ReviewSheets.Compare("T3-1 gradient: clean original vs fill (ΔE scale 2)",
            new ComparePair { BeforeDiffuse = clean, AfterDiffuse = filled }, gradientRegions, 460, maxDeltaE: 2f), Path.Combine(outDir, "gradient_vs_clean.png"));

        if (Samples.Find(Path.Combine("Genesis2female", "Diffuse"), "TorsoD.jpg") is not { } torsoPath)
            return;
        var torso = ImageIO.Load(torsoPath).Image;
        int w = torso.Width, h = torso.Height;
        var s = w / 4096f;
        (int X, int Y, float R)[] blemishes = [((int)(1440 * s), (int)(2320 * s), 8 * s), ((int)(2400 * s), (int)(2240 * s), 6 * s), ((int)(2400 * s), (int)(2640 * s), 10 * s)];
        var painted = Paint(torso, blemishes, 0.45f, 0.3f, 0.25f);
        (int X, int Y, float R) areola = ((int)(1744 * s), (int)(1856 * s), 150 * s);
        (int X, int Y, float R) edge = ((int)(830 * s), (int)(2400 * s), 80 * s);
        var mask = new float[w * h];
        foreach (var (x, y, r) in blemishes.Select(b => (b.X, b.Y, b.R + 6 * s)).Append(areola).Append(edge))
        {
            var disk = HarmonicFillTests.Disk(w, h, x, y, r);
            for (var i = 0; i < mask.Length; i++)
                mask[i] = Math.Max(mask[i], disk[i]);
        }
        // Islands: everything brighter than the black gutter, eroded past the light outline the tile draws around them.
        var valid = Morphology.Erode(Enumerable.Range(0, w * h)
            .Select(i => 0.2126f * torso[0][i] + 0.7152f * torso[1][i] + 0.0722f * torso[2][i] > 0.08f ? 1f : 0f).ToArray(), w, h, 4 * s);
        string paintedPath = Path.Combine(inputs, "torso_blemished_D.png"), maskPath = Path.Combine(inputs, "torso_mask.png"),
            validPath = Path.Combine(inputs, "torso_valid.png"), jobPath = Path.Combine(inputs, "fill.json");
        ImageIO.SavePng(painted, paintedPath);
        ImageIO.SavePng(PlanarImage.FromPlanes(w, h, mask), maskPath);
        ImageIO.SavePng(PlanarImage.FromPlanes(w, h, valid), validPath);
        var job = new JobFile { Type = FillJob.TypeName, Output = outDir, Inputs = [paintedPath, maskPath, validPath] };
        job.Parameters["method"] = "harmonic";
        job.Save(jobPath);
        var result = JobRunner.RunFile(jobPath);
        var after = ImageIO.Load(result.Files.First(f => f.Path.EndsWith(".png")).Path).Image;
        var before = ImageIO.Load(paintedPath).Image;

        var regions = blemishes.Select((b, i) => new ReviewRegion($"blemish {i + 1}, 1:1", b.X - 48, b.Y - 48, 96, 96)).ToList();
        regions.Add(new ReviewRegion("300 px hole, 1:1", areola.X - 230, areola.Y - 230, 460, 460));
        regions.Add(new ReviewRegion("island edge, 1:1", edge.X - 150, edge.Y - 150, 300, 300));
        regions.Add(new ReviewRegion("whole tile", 0, 0, w, h));
        Save(ReviewSheets.Compare("T3-1 torso: harmonic fill (blemishes, 300 px hole, island edge with valid plane)",
            new ComparePair { BeforeDiffuse = before, AfterDiffuse = after }, regions, 384), Path.Combine(outDir, "torso_fill.png"));
    }

    /// <summary>Soft dark spots (multiplied in), standing in for blemishes.</summary>
    private static PlanarImage Paint(PlanarImage image, IEnumerable<(int X, int Y, float R)> spots, float r, float g, float b)
    {
        var result = image.Clone();
        float[] tint = [r, g, b];
        foreach (var (cx, cy, radius) in spots)
        {
            var reach = (int)MathF.Ceiling(radius * 1.5f);
            for (var y = Math.Max(0, cy - reach); y < Math.Min(image.Height, cy + reach + 1); y++)
            {
                for (var x = Math.Max(0, cx - reach); x < Math.Min(image.Width, cx + reach + 1); x++)
                {
                    var d = MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / radius;
                    var a = Math.Clamp(1.5f - d, 0f, 1f); // full inside the radius, fading out to 1.5 × radius
                    for (var c = 0; c < 3; c++)
                        result[c][y * image.Width + x] *= 1 - a * (1 - tint[c]);
                }
            }
        }
        return result;
    }

    private static void Save(PlanarImage sheet, string path) => ImageIO.SavePng(sheet, path);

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
