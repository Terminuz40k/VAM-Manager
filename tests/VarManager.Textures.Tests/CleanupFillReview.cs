using System.Diagnostics;
using System.Text.Json.Nodes;
using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T3-3 on real files: the G2F torso diffuse from samples/, with normal, specular and gloss maps
/// made from it (the samples hold no real ones: luminance as pseudo-height, as in the T1-3 sheets),
/// painted hair strands, blemishes and a hole on an island edge, filled with one cleanup-fill job
/// on the real G2F torso UV layout (islands, frame map, re-padding). The [SamplesFact] runs at
/// 1024 and checks the acceptance numbers; the [ReviewFact] writes sheets at 4096 to
/// out/review/T3-3/ (or VM_REVIEW_OUT/T3-3).
/// </summary>
[Collection(LargeImages.Name)]
public class CleanupFillReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<CleanupFillReview>>
{
    private const int Cell = 320;

    [SamplesFact]
    public void Real_torso_cleanup_keeps_every_rule()
    {
        using var temp = new TempDir();
        var set = RealSet.Create(1024, temp.File("in"));
        var (result, seconds) = set.Run(temp.File("out"));
        var report = Report(result);
        output.WriteLine($"{seconds:0.0} s: {report.ToJsonString()}");
        Assert.Equal(0, (int)report["violations"]!);
        Assert.Equal(0, (int)report["donorsInMasks"]!);
        Assert.True((bool)report["frameRule"]!);
        Assert.InRange((double)report["maxFrameAngle"]!, 0, 20);
        Assert.True((int)report["paddedTexels"]! > 0);
        Assert.True((int)report["filled"]! > 0.95 * (int)report["targets"]!);

        // SPEC 5.2's base layer of the written normal map (8-bit PNG), re-split at σ_shape over the
        // islands, against the source's: under 0.1 degrees inside the mask (policy keep).
        var shift = ResplitShift(set, set.MapFiles.Single(m => m.Name == "normal").Path,
            result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("torso_N_clean_")).Path, (float)(double)report["shapeSigma"]!);
        output.WriteLine($"normal base shift (re-split of the written PNG): max {shift.Max:0.0000} deg, mean {shift.Mean:0.00000} deg; job's own check {report["normalBaseShift"]}");
        Assert.True(shift.Max < 0.1, $"the normal base moved by {shift.Max:0.0000} degrees");
        Assert.True((double)report["normalBaseShift"]! < 0.1);
        Assert.Equal(0, (double)report["maxNormalRotation"]!);

        // Island texels outside the dilated mask are byte-identical in every map; gutter texels
        // change only within the re-pad width of it.
        var dilate = (double)report["dilate"]!;
        var padding = (int)report["padding"]!;
        var hole = set.Mask.Select((v, i) => v > 0.5f && set.Islands[i] >= 0 ? 1f : 0f).ToArray();
        var grown = Morphology.Dilate(hole, set.Size, set.Size, (float)dilate);
        var reach = Morphology.Dilate(grown, set.Size, set.Size, padding, StructuringElement.Square);
        // T3-4: the island-edge edit sits on a seam, so the seam fix-up (on by default) may also
        // change texels next to the seam; its footprint stays close to the mask.
        var seamFix = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("torso_mask_seamfix_")).Path).Image[0];
        var fix = report["seamFix"]!;
        var fromMask = DistanceTransform.Compute(grown, set.Size, set.Size).Distance;
        var limit = (double)fix["falloff"]! + 4 * (double)fix["band"]! + 3 * (double)fix["smoothing"]! + padding + 2;
        for (var i = 0; i < seamFix.Length; i++)
        {
            if (seamFix[i] > 0.5f)
            {
                Assert.True(fromMask[i] <= limit, $"seam fix-up texel {i % set.Size},{i / set.Size} is {fromMask[i]:0.0} texels from the mask");
                reach[i] = 1f;
                grown[i] = 1f;
            }
        }
        output.WriteLine($"seam fix-up: {fix.ToJsonString()}");
        foreach (var (name, path) in set.MapFiles)
        {
            var before = ImageIO.Load(path).Image;
            var after = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(Path.GetFileNameWithoutExtension(path) + "_clean_")).Path).Image;
            var changedGutter = 0;
            for (var i = 0; i < before.PixelCount; i++)
            {
                var inside = set.Islands[i] >= 0 ? grown[i] > 0.5f : reach[i] > 0.5f;
                for (var c = 0; c < before.Channels; c++)
                {
                    var same = ImageIO.Quantize8(before[c][i]) == ImageIO.Quantize8(after[c][i]);
                    if (!inside)
                        Assert.True(same, $"{name}: texel {i % set.Size},{i / set.Size} channel {c} changed outside the dilated mask");
                    else if (!same && set.Islands[i] < 0)
                        changedGutter++;
                }
            }
            output.WriteLine($"{name}: {changedGutter} gutter channel values re-padded");
        }
    }

    [ReviewFact(NeedsSamples = true)]
    public void Write_torso_sheets()
    {
        var outDir = ReviewFolder();
        var inputs = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(outDir)!, "T3-3-inputs")).FullName;
        var set = RealSet.Create(4096, inputs);
        var (result, seconds) = set.Run(Path.Combine(outDir, "job"));
        var report = Report(result);
        PlanarImage Output(string prefix) => ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix)).Path).Image;
        var after = set.MapFiles.ToDictionary(m => m.Name, m => Output(Path.GetFileNameWithoutExtension(m.Path) + "_clean_"));
        var before = set.MapFiles.ToDictionary(m => m.Name, m => ImageIO.Load(m.Path).Image);
        var donors = Output("torso_mask_donors_");
        var slopesBefore = NormalSlopes.Decode(before["normal"]);
        var slopesAfter = NormalSlopes.Decode(after["normal"]);

        // Base change of the normal map inside the mask (policy keep): re-split of the written PNG at σ_shape.
        var shape = (float)(double)report["shapeSigma"]!;
        var (maxBase, meanBase) = ResplitShift(set, set.MapFiles.Single(m => m.Name == "normal").Path,
            result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("torso_N_clean_")).Path, shape);

        var sheet = new ReviewSheet($"T3-3 torso cleanup-fill, 4 maps, seed 1, {seconds:F0} s: targets {report["targets"]}, unfilled {report["unfilled"]}, violations {report["violations"]}, " +
            $"max frame angle {report["maxFrameAngle"]}, normal base shift {report["normalBaseShift"]} deg", 8, Cell);
        foreach (var (name, x, y, size) in set.Regions)
        {
            int x0 = Math.Clamp(x - size / 2, 0, set.Size - size), y0 = Math.Clamp(y - size / 2, 0, set.Size - size);
            PlanarImage Crop(PlanarImage image) => SheetImages.Crop(image, x0, y0, size, size);
            sheet.Add($"{name}: diffuse before", Crop(before["diffuse"]));
            sheet.Add("diffuse after", Crop(after["diffuse"]));
            sheet.Add("normal relit before", Relight.Render(Crop(slopesBefore), Relight.CompareAzimuth));
            sheet.Add("normal relit after", Relight.Render(Crop(slopesAfter), Relight.CompareAzimuth));
            sheet.Add("specular before", Crop(before["specular"]));
            sheet.Add("specular after", Crop(after["specular"]));
            sheet.Add("gloss after", Crop(after["gloss"]));
            sheet.Add("donor check", Crop(donors));
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(outDir, "torso_cleanup.png"));

        // The hair patch at 1:1, lit from four sides, to look for seams at patch borders and normal
        // detail pointing the wrong way.
        var (hairName, hx, hy, _) = set.Regions[0];
        const int close = 400;
        int cx0 = hx - close / 2, cy0 = hy - close / 2;
        var closeUp = new ReviewSheet($"T3-3 {hairName} at 1:1: diffuse and normal relit from four sides, before / after", 5, close);
        foreach (var (label, slopes, diffuse) in new[] { ("before", slopesBefore, before["diffuse"]), ("after", slopesAfter, after["diffuse"]) })
        {
            closeUp.Add($"diffuse {label}", SheetImages.Crop(diffuse, cx0, cy0, close, close));
            foreach (var azimuth in Relight.SheetAzimuths)
                closeUp.Add($"{label}: {Relight.Describe(azimuth)}", Relight.Render(SheetImages.Crop(slopes, cx0, cy0, close, close), azimuth));
        }
        ImageIO.SavePng(closeUp.Render(), Path.Combine(outDir, "hair_patch_1to1.png"));

        var notes = $"""
            T3-3 cleanup-fill on the G2F torso at 4096 ({seconds:F1} s for the job, UV maps included)
            report: {report.ToJsonString()}
            normal base (policy keep) re-split of the written PNG at sigma_shape {shape}, per island: max {maxBase:0.0000} deg, mean {meanBase:0.00000} deg inside the mask
            torso_cleanup.png rows: hair patch (keep normals), blemishes, island edge; columns: diffuse before/after, normal relit before/after (light from top left),
              specular before/after, gloss after, donor check (green valid, red violation, yellow unfilled)
            hair_patch_1to1.png: the hair patch at 1:1, diffuse and relit from four sides, before (top) and after (bottom)
            """;
        File.WriteAllText(Path.Combine(outDir, "notes.txt"), notes);
        output.WriteLine(notes);
        Assert.Equal(0, (int)report["violations"]!);
    }

    /// <summary>
    /// The base shift inside the mask: both normal maps' slopes masked-blurred at σ over each island
    /// the mask touches (SPEC 5.2), compared texel by texel. Islands are blurred one at a time.
    /// </summary>
    private static (double Max, double Mean) ResplitShift(RealSet set, string beforePath, string afterPath, float sigma)
    {
        var before = NormalSlopes.Decode(ImageIO.Load(beforePath).Image);
        var after = NormalSlopes.Decode(ImageIO.Load(afterPath).Image);
        var inMask = Enumerable.Range(0, set.Islands.Length).Where(i => set.Mask[i] > 0.5f && set.Islands[i] >= 0).ToList();
        var angles = new Dictionary<int, double>();
        foreach (var id in inMask.Select(i => set.Islands[i]).Distinct())
        {
            var weight = set.Islands.Select(v => v == id ? 1f : 0f).ToArray();
            var a = NormalSlopes.AngleDegrees(NormalSlopes.Split(before, weight, sigma).Base, NormalSlopes.Split(after, weight, sigma).Base);
            foreach (var i in inMask.Where(i => set.Islands[i] == id))
                angles[i] = a[i];
        }
        return (angles.Values.Max(), angles.Values.Average());
    }

    private static JsonNode Report(JobResult result) =>
        JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).Contains("_clean-report_")).Path))!;

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T3-3")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T3-3")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T3-3")).FullName;
    }

    /// <summary>The torso maps, masks and the job that fills them, written to a folder.</summary>
    private sealed class RealSet
    {
        public required int Size { get; init; }
        public required int[] Islands { get; init; }
        public required float[] Mask { get; init; }
        public required (string Name, string Path)[] MapFiles { get; init; }
        public required string[] Inputs { get; init; }
        public required string Roles { get; init; }
        public required (string Name, int X, int Y, int Size)[] Regions { get; init; }

        public (JobResult Result, double Seconds) Run(string outFolder)
        {
            var job = new JobFile { Type = CleanupFillJob.TypeName, Output = outFolder, Inputs = [.. Inputs], Seed = 1 };
            job.Parameters["roles"] = Roles;
            job.Parameters["tile"] = "torso";
            job.Parameters["debug"] = true;
            var watch = Stopwatch.StartNew();
            var result = JobRunner.Run(job, outFolder);
            return (result, watch.Elapsed.TotalSeconds);
        }

        public static RealSet Create(int size, string folder)
        {
            var torsoPath = Samples.Find(Path.Combine("Genesis2female", "Diffuse"), "TorsoD.jpg")
                ?? throw new Xunit.Sdk.XunitException("samples/Genesis2female/Diffuse/TorsoD.jpg not found.");
            var figure = FindPath("Genesis 2/Female/Genesis2Female.dsf");
            var uvSet = FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
            var clean = ImageIO.Load(torsoPath).Image;
            if (clean.Width != size)
                clean = SheetImages.Shrink(clean, clean.Width / size);
            var source = new UvMapSource(figure, uvSet);
            var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["torso"], size);
            var s = size / 4096f;
            int n = size * size;
            int P(float v) => (int)(v * s);

            // Hair: dark, raised, mostly parallel strands in a disk (a pubic-hair-like patch).
            (int X, int Y, float R) hair = (P(2400), P(2560), 110 * s);
            var strands = new float[n];
            var random = new Random(5);
            for (var k = 0; k < (int)(900 * s * s) + 40; k++)
            {
                var a = (float)(random.NextDouble() * 2 * Math.PI);
                var rr = hair.R * MathF.Sqrt((float)random.NextDouble());
                float sx = hair.X + rr * MathF.Cos(a), sy = hair.Y + rr * MathF.Sin(a);
                var dir = (-60f + 40f * ((float)random.NextDouble() - 0.5f)) * MathF.PI / 180f;
                var length = (20f + 30f * (float)random.NextDouble()) * s;
                var (dy, dx) = MathF.SinCos(dir);
                for (var t = 0f; t <= length; t += 0.5f)
                {
                    float px = sx + dx * t, py = sy + dy * t;
                    for (var oy = -1; oy <= 1; oy++)
                    {
                        for (var ox = -1; ox <= 1; ox++)
                        {
                            int x = (int)(px + ox), y = (int)(py + oy);
                            if (x < 0 || y < 0 || x >= size || y >= size)
                                continue;
                            var d = MathF.Sqrt((x + 0.5f - px) * (x + 0.5f - px) + (y + 0.5f - py) * (y + 0.5f - py));
                            var v = Math.Clamp(1.2f - d / Math.Max(0.75f, 0.9f * s), 0f, 1f);
                            strands[y * size + x] = Math.Max(strands[y * size + x], v);
                        }
                    }
                }
            }
            (int X, int Y, float R)[] blemishes = [(P(1440), P(2320), 8 * s), (P(2900), P(2240), 6 * s), (P(2000), P(2700), 10 * s)];
            (int X, int Y, float R) edge = (P(830), P(2400), 80 * s);
            var painted = PatchMatchTests.PaintDots(clean, blemishes.Select(b => ((float)b.X, (float)b.Y, b.R)));
            float[] tint = [0.40f, 0.30f, 0.26f];
            for (var c = 0; c < 3; c++)
            {
                for (var i = 0; i < n; i++)
                    painted[c][i] *= 1 - 0.85f * strands[i] * (1 - tint[c]);
            }
            var cleanLum = PatchMatchTests.Luminance(clean);
            var blurred = Gaussian.Blur(cleanLum, size, size, Math.Max(1f, 4f * s));
            var heightPlane = new float[n];
            var spec = new PlanarImage(size, size, 1);
            var gloss = new PlanarImage(size, size, 1);
            for (var i = 0; i < n; i++)
            {
                var detail = cleanLum[i] - blurred[i];
                heightPlane[i] = cleanLum[i] + 0.25f * strands[i];
                spec[0][i] = Math.Clamp(0.3f + 1.5f * detail - 0.15f * strands[i], 0f, 1f);
                gloss[0][i] = Math.Clamp(0.45f + 1.0f * detail - 0.25f * strands[i], 0f, 1f);
            }
            // The normal map also carries the blemishes as small domes (raised moles).
            foreach (var (bx, by, br) in blemishes)
            {
                for (var y = Math.Max(0, by - (int)(2 * br)); y <= Math.Min(size - 1, by + (int)(2 * br)); y++)
                {
                    for (var x = Math.Max(0, bx - (int)(2 * br)); x <= Math.Min(size - 1, bx + (int)(2 * br)); x++)
                    {
                        var r2 = ((x - bx) * (x - bx) + (y - by) * (y - by)) / (br * br);
                        if (r2 < 1)
                            heightPlane[y * size + x] += 0.15f * (1 - r2) * (1 - r2);
                    }
                }
            }
            var normal = NormalSlopes.Encode(NormalSlopes.FromHeight(heightPlane, size, size, 3f * Math.Max(1f, s)));

            var mask = new float[n];
            void AddDisk(float[] plane, int x, int y, float r)
            {
                var disk = HarmonicFillTests.Disk(size, size, x, y, r);
                for (var i = 0; i < n; i++)
                    plane[i] = Math.Max(plane[i], disk[i]);
            }
            // The hair mask: the patch's disk plus every strand that leaves it, grown a little (as a
            // detector would mark it, SPEC 8.4: close and dilate).
            AddDisk(mask, hair.X, hair.Y, hair.R);
            var strandMask = Morphology.Dilate(strands.Select(v => v > 0.05f ? 1f : 0f).ToArray(), size, size, Math.Max(1f, 4f * s));
            for (var i = 0; i < n; i++)
                mask[i] = Math.Max(mask[i], strandMask[i]);
            foreach (var (x, y, r) in blemishes)
                AddDisk(mask, x, y, 1.5f * r + 6 * s);
            AddDisk(mask, edge.X, edge.Y, edge.R);
            // Another edit mask of the tile (a second hair patch to the right) and an exclusion
            // mask (the areola): neither may donate.
            var otherEdit = new float[n];
            AddDisk(otherEdit, hair.X + P(260), hair.Y, 60 * s);
            var exclusion = new float[n];
            AddDisk(exclusion, P(1744), P(1856), 170 * s);

            Directory.CreateDirectory(folder);
            string Save(string name, PlanarImage image)
            {
                var path = Path.Combine(folder, name);
                ImageIO.SavePng(image, path);
                return path;
            }
            var files = new (string Name, string Path)[]
            {
                ("diffuse", Save("torso_D.png", painted)),
                ("normal", Save("torso_N.png", normal)),
                ("specular", Save("torso_S.png", spec)),
                ("gloss", Save("torso_G.png", gloss)),
            };
            var maskPath = Save("torso_mask.png", PlanarImage.FromPlanes(size, size, mask));
            var editPath = Save("torso_other_edit.png", PlanarImage.FromPlanes(size, size, otherEdit));
            var exclusionPath = Save("torso_exclusion.png", PlanarImage.FromPlanes(size, size, exclusion));
            var regionSize = Math.Max(64, P(320));
            return new RealSet
            {
                Size = size,
                Islands = maps.Island,
                Mask = mask,
                MapFiles = files,
                Inputs = [figure, uvSet, .. files.Select(f => f.Path), maskPath, editPath, exclusionPath],
                Roles = "diffuse,normal,specular,gloss,mask,edit,exclude",
                Regions =
                [
                    ("hair patch", hair.X, hair.Y, regionSize),
                    ("blemish 1", blemishes[0].X, blemishes[0].Y, Math.Max(32, P(96))),
                    ("blemish 3", blemishes[2].X, blemishes[2].Y, Math.Max(32, P(96))),
                    ("island edge", edge.X, edge.Y, Math.Max(48, P(240))),
                ],
            };
        }

        private static string FindPath(string suffix) =>
            Directory.EnumerateFiles(Samples.Root!, Path.GetFileName(suffix), SearchOption.AllDirectories)
                .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault() ?? throw new Xunit.Sdk.XunitException($"{suffix} not found under samples/.");
    }
}
