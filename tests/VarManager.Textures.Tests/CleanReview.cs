using System.Diagnostics;
using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T7-4 on real files (review sheets, VM_REVIEW=1): the G2F reference torso and face diffuse from
/// samples/ with a real VaM normal map set (<see cref="RealNormals"/>, the same UV layout; the sets
/// come without their own diffuse) and specular and gloss maps made from the diffuse. The torso gets
/// dense painted pubic hair (strands on the diffuse, relief on the normal map) at the mons and a
/// protect disc over its strongest detected blemish and over part of the hair. Both tiles are
/// cleaned with one clean job each at <see cref="Size"/>; sheets go to out/review/T7-4/ (or VM_REVIEW_OUT/T7-4).
/// </summary>
[Collection(LargeImages.Name)]
public class CleanReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<CleanReview>>
{
    /// <summary>
    /// The tile size the review runs at: 2048 by default (the samples are 4096 and are shrunk). The
    /// test host's working set then peaks at about 4.1 GB, mostly garbage not yet collected; run with
    /// DOTNET_GCHeapHardLimit=0xE0000000 (3.5 GB) to keep it under 4 GB (about 3.9 GB). VM_T74_SIZE=4096
    /// runs at full size (peaks at about 12 GB).
    /// </summary>
    private static readonly int Size = int.TryParse(Environment.GetEnvironmentVariable("VM_T74_SIZE"), out var size) ? size : 2048;

    /// <summary>Texels at 4096 to texels at <see cref="Size"/>.</summary>
    private static float S(float px4096) => px4096 * Size / 4096f;

    /// <summary>The middle of the painted hair patch on the torso tile (the mons), as in the T7-3 checks.</summary>
    private static float PatchX => S(2050);

    private static float PatchY => S(3150);

    [ReviewFact(NeedsSamples = true)]
    public void Write_clean_sheets()
    {
        var set = RealNormals.Sets().FirstOrDefault();
        if (set.Folder is null)
            return;
        var outDir = ReviewFolder();
        var inputs = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(outDir)!, "T7-4-inputs")).FullName;
        var figure = FindPath("Genesis 2/Female/Genesis2Female.dsf");
        var uvSet = FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        var notes = new List<string> { $"T7-4 clean on the G2F reference diffuse with real normal map {set.Label}, specular and gloss made from the diffuse, {Size} px (samples shrunk from 4096)" };

        foreach (var tile in new[] { "torso", "face" })
        {
            var diffusePath = Samples.Find(Path.Combine("Genesis2female", "Diffuse"), char.ToUpperInvariant(tile[0]) + tile[1..] + "D.jpg")!;
            var diffuse = ImageIO.Load(diffusePath).Image;
            var slopes = NormalSlopes.Decode(ImageIO.Load(RealNormals.Find(set.Folder!, tile)!).Image);
            if (diffuse.Width != Size)
                diffuse = SheetImages.Shrink(diffuse, diffuse.Width / Size);
            if (slopes.Width != Size)
                slopes = SheetImages.Shrink(slopes, slopes.Width / Size);
            var hair = new float[Size * Size];
            if (tile == "torso")
            {
                var patch = new HairPainter.Patch(PatchX, PatchY, S(220), S(150), (int)(900 * S(1) * S(1)), 0.8f, HairPainter.Dark, Math.Max(0.6f, S(1.2f)), (S(15), S(45)));
                hair = HairPainter.Paint(diffuse, patch, seed: 11, slopes, 0.25f);
            }
            var (spec, gloss) = PseudoMaps(diffuse, hair);
            string Save(string name, PlanarImage image)
            {
                var path = Path.Combine(inputs, $"{tile}_{name}.png");
                ImageIO.SavePng(image, path);
                return path;
            }
            var maps = new Dictionary<string, string>
            {
                ["diffuse"] = Save("D", diffuse),
                ["normal"] = Save("N", NormalSlopes.Encode(slopes)),
                ["specular"] = Save("S", spec),
                ["gloss"] = Save("G", gloss),
            };
            diffuse = null!;
            slopes = null!;

            JobFile Job(string folder, params (string Name, JsonNode? Value)[] parameters)
            {
                var job = new JobFile
                {
                    Type = CleanJob.TypeName,
                    Output = Path.Combine(outDir, folder),
                    Inputs = [figure, uvSet, maps["diffuse"], maps["normal"], maps["specular"], maps["gloss"]],
                    Seed = 1,
                };
                job.Parameters["roles"] = "diffuse,normal,specular,gloss";
                job.Parameters["tile"] = tile;
                foreach (var (name, value) in parameters)
                    job.Parameters[name] = value;
                return job;
            }

            // Detect only first: the candidate list and the overlay, no maps.
            var watch = Stopwatch.StartNew();
            var detect = JobRunner.Run(Job($"{tile}-detect", ("detectOnly", true)), outDir);
            var list = JsonNode.Parse(File.ReadAllText(Output(detect, $"{tile}_clean_candidates_")))!;
            var candidates = list["candidates"]!.AsArray();
            notes.Add($"{tile} detect only ({watch.Elapsed.TotalSeconds:F0} s): {list["counts"]!.ToJsonString()}; files {string.Join(", ", detect.Files.Select(f => Path.GetFileName(f.Path)))}");

            // Protect: a disc over the strongest blemish away from the hair, and (torso) one over the
            // hair patch's left part. Clean with them.
            var strongest = candidates.Where(c => c!["task"]!.GetValue<string>() == "blemish")
                .Where(c => hair[(int)c!["y"]!.GetValue<double>() * Size + (int)c["x"]!.GetValue<double>()] < 0.01f
                    && Math.Abs(c["x"]!.GetValue<double>() - PatchX) + Math.Abs(c["y"]!.GetValue<double>() - PatchY) > S(500))
                .OrderByDescending(c => c!["score"]!.GetValue<double>()).First()!;
            float bx = (float)strongest["x"]!.GetValue<double>(), by = (float)strongest["y"]!.GetValue<double>();
            var protect = HarmonicFillTests.Disk(Size, Size, bx, by, S(40));
            var protectHair = tile == "torso";
            if (protectHair)
            {
                var disc = HarmonicFillTests.Disk(Size, Size, PatchX - S(120), PatchY, S(70));
                for (var i = 0; i < protect.Length; i++)
                    protect[i] = Math.Max(protect[i], disc[i]);
            }
            var protectPath = Save("protect", PlanarImage.FromPlanes(Size, Size, protect));
            var cleanJob = Job($"{tile}-clean");
            cleanJob.Inputs.Add(protectPath);
            cleanJob.Parameters["roles"] = "diffuse,normal,specular,gloss,protect";
            if (tile == "torso")
            {
                // The painted patch runs past pubic_search at its sides, where detection can't see it:
                // the user paints those strands as a hair mask (the whole patch, grown a little).
                var userHair = Morphology.Dilate(hair.Select(v => v > 0.05f ? 1f : 0f).ToArray(), Size, Size, Math.Max(1f, S(4)));
                cleanJob.Inputs.Add(Save("hairmask", PlanarImage.FromPlanes(Size, Size, userHair)));
                cleanJob.Parameters["roles"] = "diffuse,normal,specular,gloss,protect,hair";
            }
            watch.Restart();
            var result = JobRunner.Run(cleanJob, outDir);
            var seconds = watch.Elapsed.TotalSeconds;
            var report = JsonNode.Parse(File.ReadAllText(Output(result, $"{tile}_clean-report_")))!;
            notes.Add($"{tile} clean ({seconds:F0} s): protect disc on {strongest["id"]} (score {strongest["score"]}){(protectHair ? " and on the hair's left part" : "")}");
            notes.Add($"  report: {report.ToJsonString()}");

            PlanarImage Before(string kind) => ImageIO.Load(maps[kind]).Image;
            PlanarImage After(string kind) => ImageIO.Load(Output(result, $"{tile}_{(kind == "diffuse" ? "D" : kind == "normal" ? "N" : kind == "specular" ? "S" : "G")}_clean_")).Image;

            // Protect check on the written PNGs, every map.
            var protectedTexels = Enumerable.Range(0, protect.Length).Where(i => protect[i] > 0.5f).ToArray();
            var differing = 0;
            foreach (var kind in new[] { "diffuse", "normal", "specular", "gloss" })
            {
                var a = Before(kind);
                var b = After(kind);
                foreach (var i in protectedTexels)
                {
                    for (var c = 0; c < a.Channels; c++)
                    {
                        if (ImageIO.Quantize8(a[c][i]) != ImageIO.Quantize8(b[c][i]))
                            differing++;
                    }
                }
            }
            notes.Add($"  protect: {protectedTexels.Length} texels, {differing} channel values differ on the written maps (must be 0)");
            Assert.Equal(0, differing);

            var d0 = Before("diffuse");
            var d1 = After("diffuse");
            var s0 = NormalSlopes.Decode(Before("normal"));
            var s1 = NormalSlopes.Decode(After("normal"));
            if (tile == "torso")
            {
                // Bald but bumpy, measured: the slope detail (σ 3 px high-pass) over the painted strands
                // outside the protect disc, before and after, against the same measure on skin round the patch.
                var strands = Enumerable.Range(0, hair.Length).Where(i => hair[i] > 0.5f && protect[i] <= 0.5f).ToArray();
                var ring = Enumerable.Range(0, hair.Length).Where(i =>
                {
                    float x = i % Size - PatchX, y = i / Size - PatchY;
                    var r = (x * x) / (S(300) * S(300)) + (y * y) / (S(230) * S(230));
                    return r is > 1f and < 1.6f && hair[i] < 0.01f;
                }).ToArray();
                double Detail(PlanarImage s, int[] texels)
                {
                    var p = Gaussian.Blur(s[0], Size, Size, Math.Max(1f, S(3)));
                    var q = Gaussian.Blur(s[1], Size, Size, Math.Max(1f, S(3)));
                    return texels.Average(i => Math.Sqrt((s[0][i] - p[i]) * (s[0][i] - p[i]) + (s[1][i] - q[i]) * (s[1][i] - q[i])));
                }
                notes.Add($"  hair: slope detail on the strands {Detail(s0, strands):0.0000} -> {Detail(s1, strands):0.0000}; skin round the patch {Detail(s0, ring):0.0000} -> {Detail(s1, ring):0.0000} " +
                    $"(L* on the strands {MeanL(d0, strands):0.0} -> {MeanL(d1, strands):0.0}, skin round {MeanL(d0, ring):0.0})");
                WriteCloseUp(Path.Combine(outDir, "torso_hair_1to1.png"), "T7-4 torso: painted pubic hair cleaned (normal policy keep), diffuse and normal relit from four sides, before / after; protect disc on the left",
                    d0, d1, s0, s1, (int)(PatchX - S(300)), (int)(PatchY - S(300)), (int)S(600), protect);
            }
            WriteCloseUp(Path.Combine(outDir, $"{tile}_protect.png"), $"T7-4 {tile}: protect disc (green outline) over {strongest["id"]}, the strongest blemish: unchanged; diffuse and relit, before / after",
                d0, d1, s0, s1, (int)(bx - S(100)), (int)(by - S(100)), (int)S(200), protect);
            WriteOverview(Path.Combine(outDir, $"{tile}_overview.png"), $"T7-4 {tile}: whole tile before / after (diffuse, normal relit from the top left), and the edit mask",
                d0, d1, s0, s1, ImageIO.Load(Output(result, $"{tile}_clean_edit_")).Image);
        }
        File.WriteAllText(Path.Combine(outDir, "notes.txt"), string.Join(Environment.NewLine, notes));
        output.WriteLine(string.Join(Environment.NewLine, notes));
    }

    private static double MeanL(PlanarImage diffuse, int[] texels) =>
        texels.Average(i => Color.ColorSpace.SrgbToLab(diffuse[0][i], diffuse[1][i], diffuse[2][i]).L);

    /// <summary>A crop at 1:1: diffuse and relit from four sides, before and after, with the protect mask outlined on the diffuse.</summary>
    private static void WriteCloseUp(string path, string title, PlanarImage d0, PlanarImage d1, PlanarImage s0, PlanarImage s1, int x, int y, int size, float[] protect)
    {
        x = Math.Clamp(x, 0, Size - size);
        y = Math.Clamp(y, 0, Size - size);
        var cell = Math.Max(size, 300);
        var sheet = new ReviewSheet(title, 1 + Relight.SheetAzimuths.Count, cell);
        var outline = SheetImages.Crop(protect, Size, Size, x, y, size, size);
        foreach (var (label, d, s) in new[] { ("before", d0, s0), ("after", d1, s1) })
        {
            var crop = SheetImages.Crop(d, x, y, size, size);
            for (var i = 0; i < outline.Length; i++)
            {
                int cx = i % size, cy = i / size;
                if (outline[i] > 0.5f && (cx == 0 || cy == 0 || cx == size - 1 || cy == size - 1
                    || outline[i - 1] <= 0.5f || outline[i + 1] <= 0.5f || outline[i - size] <= 0.5f || outline[i + size] <= 0.5f))
                {
                    crop[0][i] = 0.1f;
                    crop[1][i] = 0.85f;
                    crop[2][i] = 0.2f;
                }
            }
            sheet.Add($"diffuse {label}", crop);
            var slopes = SheetImages.Crop(s, x, y, size, size);
            foreach (var azimuth in Relight.SheetAzimuths)
                sheet.Add($"{label}: {Relight.Describe(azimuth)}", Relight.Render(slopes, azimuth));
        }
        ImageIO.SavePng(sheet.Render(), path);
    }

    private static void WriteOverview(string path, string title, PlanarImage d0, PlanarImage d1, PlanarImage s0, PlanarImage s1, PlanarImage edit)
    {
        var sheet = new ReviewSheet(title, 5, 820);
        sheet.Add("diffuse before", d0);
        sheet.Add("diffuse after", d1);
        sheet.Add("relit before", Relight.Render(s0, Relight.CompareAzimuth));
        sheet.Add("relit after", Relight.Render(s1, Relight.CompareAzimuth));
        sheet.Add("edit mask (changed texels)", Morphology.Dilate(edit[0], Size, Size, Math.Max(1f, S(4))) is var grown ? PlanarImage.FromPlanes(Size, Size, grown) : edit);
        ImageIO.SavePng(sheet.Render(), path);
    }

    /// <summary>Specular and gloss made from the diffuse's luminance detail (the samples hold no real ones), with the hair darker in both.</summary>
    private static (PlanarImage Spec, PlanarImage Gloss) PseudoMaps(PlanarImage diffuse, float[] hair)
    {
        var lum = PatchMatchTests.Luminance(diffuse);
        var blurred = Gaussian.Blur(lum, Size, Size, Math.Max(1f, S(4)));
        var spec = new PlanarImage(Size, Size, 1);
        var gloss = new PlanarImage(Size, Size, 1);
        for (var i = 0; i < lum.Length; i++)
        {
            var detail = lum[i] - blurred[i];
            spec[0][i] = Math.Clamp(0.3f + 1.5f * detail - 0.15f * hair[i], 0f, 1f);
            gloss[0][i] = Math.Clamp(0.45f + detail - 0.25f * hair[i], 0f, 1f);
        }
        return (spec, gloss);
    }

    private static string Output(JobResult result, string prefix) =>
        result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix, StringComparison.Ordinal)).Path;

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T7-4")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T7-4")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T7-4")).FullName;
    }

    private static string FindPath(string suffix) =>
        Directory.EnumerateFiles(Samples.Root!, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? throw new Xunit.Sdk.XunitException($"{suffix} not found under samples/.");
}
