using System.Diagnostics;
using System.Text.Json.Nodes;
using VarManager.Textures.Brows;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T4-4 on the user's sample faces in samples/ (git-ignored). The samples hold no face normal maps,
/// so each face gets the pseudo normal map of the T4-2 review (<see cref="BrowRemovalReview.PseudoNormal"/>:
/// diffuse darkness as height plus a brow ridge along the spine), and the brow-remove job runs with
/// mode generate on the real face layout. The [SamplesFact]s run at 1024 and 512; the [ReviewFact]
/// writes relit sheets at 4096 to out/review/T4-4/ (or VM_REVIEW_OUT/T4-4).
/// </summary>
[Collection(LargeImages.Name)]
public class BrowStrandReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<BrowStrandReview>>, IClassFixture<ReleaseAfterClass<BrowRemovalReview>>
{
    internal sealed class Run
    {
        public required int Size { get; init; }
        public required PlanarImage Diffuse { get; init; }
        public required PlanarImage Normal { get; init; }
        public required PlanarImage Cleaned { get; init; }
        public required PlanarImage Generated { get; init; }
        public required float[] Edit { get; init; }
        public required BrowDetection Detection { get; init; }
        public required JsonNode Report { get; init; }
        public required double Seconds { get; init; }
        public required IReadOnlyList<string> Files { get; init; }
    }

    internal static Run Execute(string where, int size, string folder, int seed = 1, params (string Name, JsonNode Value)[] parameters)
    {
        var setup = BrowRemovalReview.For(size);
        var diffuse = ImageIO.Load(BrowRemovalReview.FacePath(where)).Image;
        if (diffuse.Width != size)
            diffuse = SheetImages.Shrink(diffuse, diffuse.Width / size);
        var detection = BrowDetector.Detect(diffuse, setup.Maps, setup.SearchLeft, setup.SearchRight, null, setup.Exclude);
        Assert.True(detection.Brows.All(b => b.Found), string.Join("; ", detection.Brows.Select(b => b.NotFound)));
        var normal = BrowRemovalReview.PseudoNormal(diffuse, detection, setup.Maps);

        Directory.CreateDirectory(Path.Combine(folder, "in"));
        var dPath = Path.Combine(folder, "in", "face_D.png");
        var nPath = Path.Combine(folder, "in", "face_N.png");
        ImageIO.SavePng(diffuse, dPath);
        ImageIO.SavePng(normal, nPath);
        var job = new JobFile
        {
            Type = BrowRemoveJob.TypeName,
            Output = Path.Combine(folder, "out"),
            Inputs = [setup.Source.GeometryPath, setup.Source.UvSetPath, dPath, nPath],
            Seed = seed,
        };
        job.Parameters["cache"] = BrowRemovalReview.Cache;
        job.Parameters["mode"] = "generate";
        job.Parameters["debug"] = true;
        foreach (var (name, value) in parameters)
            job.Parameters[name] = value;
        var watch = Stopwatch.StartNew();
        var result = JobRunner.Run(job, folder);
        var seconds = watch.Elapsed.TotalSeconds;
        string File(string prefix) => result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix, StringComparison.Ordinal)).Path;
        return new Run
        {
            Size = size,
            Diffuse = diffuse,
            Normal = normal,
            Cleaned = ImageIO.Load(File("face_N_nobrow_")).Image,
            Generated = ImageIO.Load(File("face_N_brows_")).Image,
            Edit = ImageIO.Load(File("face_brow_edit_")).Image[0],
            Detection = detection,
            Report = JsonNode.Parse(System.IO.File.ReadAllText(File("face_brow_remove_")))!,
            Seconds = seconds,
            Files = result.Files.Select(f => f.Path).Where(p => !Path.GetFileName(p).StartsWith("job_", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>
    /// The largest normal change inside the written edit mask (the fill's footprint) against the
    /// cleaned map, and outside it against the cleaned map and against the job's input.
    /// </summary>
    private static (double Inside, double Outside, double OutsideVsInput) Change(Run run)
    {
        var angles = BrowStrandTests.Angles(run.Cleaned, run.Generated);
        var fromInput = BrowStrandTests.Angles(run.Normal, run.Generated);
        double inside = 0, outside = 0, outsideInput = 0;
        for (var i = 0; i < angles.Length; i++)
        {
            if (run.Edit[i] > 0.5f)
            {
                inside = Math.Max(inside, angles[i]);
                continue;
            }
            outside = Math.Max(outside, angles[i]);
            outsideInput = Math.Max(outsideInput, fromInput[i]);
        }
        return (inside, outside, outsideInput);
    }

    private string Describe(string label, Run run)
    {
        var areas = string.Join(", ", run.Detection.Brows.Select(b => $"{b.SideName} {b.AreaMm2:0} mm2"));
        return $"{label}: {run.Seconds:0.0} s; texel {run.Detection.TexelMm:0.0000} mm; brows {areas}; strands {run.Report["strands"]!["brows"]!.ToJsonString()}";
    }

    [SamplesTheory]
    [MemberData(nameof(BrowRemovalReview.Faces), MemberType = typeof(BrowRemovalReview))]
    public void Real_face_gets_strands_only_inside_the_edit(string label, string where)
    {
        using var temp = new TempDir();
        var run = Execute(where, 1024, temp.Path);
        var (inside, outside, outsideInput) = Change(run);
        output.WriteLine(Describe(label, run));
        output.WriteLine($"change vs the cleaned map: inside the edit up to {inside:0.00} deg, outside {outside:0.000} deg; outside vs the input {outsideInput:0.000} deg");
        Assert.True(inside > 2, "no strand relief");
        Assert.True(outside < 0.5, $"normals outside the edit moved {outside:0.000} deg from the cleaned map");
        Assert.True(outsideInput < 0.5, $"normals outside the edit moved {outsideInput:0.000} deg from the input");
        foreach (var brow in run.Report["strands"]!["brows"]!.AsArray())
            Assert.True((int)brow!["drawn"]! > 50, brow.ToJsonString());
    }

    [SamplesFact]
    public void Same_job_and_seed_twice_gives_identical_bytes()
    {
        using var temp = new TempDir();
        var a = Execute("converted/G8_*", 512, temp.File("a"), seed: 3);
        var b = Execute("converted/G8_*", 512, temp.File("b"), seed: 3);
        Assert.Equal(a.Files.Select(Path.GetFileName), b.Files.Select(Path.GetFileName));
        foreach (var (x, y) in a.Files.Zip(b.Files))
            Assert.Equal(System.IO.File.ReadAllBytes(x), System.IO.File.ReadAllBytes(y));
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T4-4")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (System.IO.File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T4-4")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T4-4")).FullName;
    }

    /// <summary>Each brow's box (the edit round it), grown by half its height.</summary>
    private static IReadOnlyList<ReviewRegion> Regions(Run run)
    {
        var regions = new List<ReviewRegion>();
        foreach (var brow in run.Detection.Brows.Where(b => b.Found))
        {
            var grown = Morphology.Dilate(brow.Mask, run.Size, run.Size, 14f * run.Size / 4096f);
            int x0 = run.Size, y0 = run.Size, x1 = 0, y1 = 0;
            for (var i = 0; i < grown.Length; i++)
            {
                if (grown[i] <= 0.5f)
                    continue;
                int x = i % run.Size, y = i / run.Size;
                (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
            }
            var pad = (y1 - y0) / 4;
            x0 = Math.Max(0, x0 - pad);
            y0 = Math.Max(0, y0 - pad);
            x1 = Math.Min(run.Size - 1, x1 + pad);
            y1 = Math.Min(run.Size - 1, y1 + pad);
            regions.Add(new ReviewRegion($"brow {brow.SideName}", x0, y0, x1 - x0 + 1, y1 - y0 + 1));
        }
        return regions;
    }

    /// <summary>A zoomed crop of the medial half of one brow, for a close look at single hairs.</summary>
    private static ReviewRegion Zoom(Run run)
    {
        var brow = run.Detection.Brows.First(b => b.Found);
        var (hx, hy) = brow.Spine!.Evaluate(0.35f);
        var half = (int)(64f * run.Size / 4096f);
        int x0 = Math.Clamp((int)hx - half, 0, run.Size - 2 * half), y0 = Math.Clamp((int)hy - half / 2, 0, run.Size - half);
        return new ReviewRegion($"brow {brow.SideName} zoom", x0, y0, 2 * half, half);
    }

    /// <summary>
    /// Per face at 4096: relit sheets (four lights, grey and over the diffuse) of the brows on the
    /// pseudo normal map, after removal and with generated strands, plus a zoom of the generated hairs.
    /// <c>VM_T44_PARAMS</c> ("name=value;…") overrides strand parameters for tuning runs,
    /// <c>VM_T44_FACES</c> (labels, comma-separated) picks faces and <c>VM_T44_SUFFIX</c> names the files.
    /// </summary>
    [ReviewFact(NeedsSamples = true)]
    public void WriteReviewSheets()
    {
        var folder = ReviewFolder();
        var extra = (Environment.GetEnvironmentVariable("VM_T44_PARAMS") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('='))
            .Select(p => (p[0], (JsonNode)JsonValue.Create(p[1])!))
            .ToArray();
        var suffix = Environment.GetEnvironmentVariable("VM_T44_SUFFIX") ?? "";
        var only = Environment.GetEnvironmentVariable("VM_T44_FACES");
        foreach (var face in BrowRemovalReview.Faces())
        {
            var (label, where) = ((string)face[0], (string)face[1]);
            if (only is { Length: > 0 } && !only.Split(',').Contains(label))
                continue;
            using var temp = new TempDir();
            var run = Execute(where, 4096, temp.Path, 1, extra);
            var (inside, outside, outsideInput) = Change(run);
            output.WriteLine(Describe(label, run));
            output.WriteLine($"  change inside the edit up to {inside:0.00} deg, outside {outside:0.000} deg (vs the input {outsideInput:0.000} deg)");
            var regions = Regions(run);
            var zoom = new[] { Zoom(run) };
            ImageIO.SavePng(ReviewSheets.Relit($"T4-4 {label}: pseudo normal map (input)", NormalSlopes.Decode(run.Normal), run.Diffuse, 512, null, regions),
                Path.Combine(folder, $"relit-input-{label}{suffix}.png"));
            ImageIO.SavePng(ReviewSheets.Relit($"T4-4 {label}: brows removed (T4-2)", NormalSlopes.Decode(run.Cleaned), run.Diffuse, 512, null, regions),
                Path.Combine(folder, $"relit-removed-{label}{suffix}.png"));
            ImageIO.SavePng(ReviewSheets.Relit($"T4-4 {label}: generated strands, outside the edit {outside:0.000} deg",
                NormalSlopes.Decode(run.Generated), run.Diffuse, 512, null, regions), Path.Combine(folder, $"relit-generated-{label}{suffix}.png"));
            ImageIO.SavePng(ReviewSheets.Relit($"T4-4 {label}: generated strands, zoom", NormalSlopes.Decode(run.Generated), run.Diffuse, 512, null, zoom),
                Path.Combine(folder, $"zoom-generated-{label}{suffix}.png"));
            output.WriteLine(Path.Combine(folder, $"relit-generated-{label}{suffix}.png"));
        }
    }
}
