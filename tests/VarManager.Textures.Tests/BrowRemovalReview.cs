using System.Diagnostics;
using System.Text.Json.Nodes;
using VarManager.Textures.Brows;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T4-2 on the user's sample faces in samples/ (git-ignored): the G2F reference face and the
/// converter's G2F outputs. The samples hold no face normal maps, so each face gets one made from
/// its diffuse (darkness as pseudo-height, so painted strands stand up as relief, as in the T1-3 and
/// T3-3 sheets) plus a brow ridge: a smooth bump along the detected spine. The brow-remove job runs
/// on the real face layout; the acceptance numbers are re-measured from the written PNGs with
/// <see cref="BrowRemovalMeasures"/>. The [SamplesFact] runs at 1024; the [ReviewFact] writes sheets
/// at 4096 to out/review/T4-2/ (or VM_REVIEW_OUT/T4-2).
/// </summary>
[Collection(LargeImages.Name)]
public class BrowRemovalReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<BrowRemovalReview>>
{
    internal static readonly string Cache = Path.Combine(Path.GetTempPath(), "vmtex-t4-2-cache");

    public static IEnumerable<object[]> Faces()
    {
        yield return ["g2f-reference", "Genesis2female/Diffuse"];
        yield return ["converted-g3", "converted/G3_*"];
        yield return ["converted-g8", "converted/G8_*"];
        yield return ["converted-g9", "converted/G9_*"];
        yield return ["converted-v4", "converted/V4_*"];
    }

    internal sealed class Setup
    {
        public required UvMapSource Source { get; init; }
        public required RegionMaskGenerator Generator { get; init; }
        public required UvTileMaps Maps { get; init; }
        public required float[] SearchLeft { get; init; }
        public required float[] SearchRight { get; init; }
        public required float[] Exclude { get; init; }
    }

    private static readonly CacheDictionary<int, Setup> Setups = [];

    internal static Setup For(int resolution)
    {
        lock (Setups)
        {
            if (Setups.TryGetValue(resolution, out var setup))
                return setup;
            var source = new UvMapSource(
                FindPath("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/."),
                FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/."));
            var generator = new RegionMaskGenerator(source.Geometry);
            var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["face"], resolution);
            var left = generator.Generate(maps, "brow_search_L")[0];
            var right = generator.Generate(maps, "brow_search_R")[0];
            var exclude = BrowDetector.EyeExclusion(maps, generator.Landmarks.Get("eye", 1), generator.Landmarks.Get("eye", -1),
                BrowDetectionOptions.Default.EyeMarginCm, left.Zip(right, Math.Max).ToArray());
            return Setups[resolution] = new Setup { Source = source, Generator = generator, Maps = maps, SearchLeft = left, SearchRight = right, Exclude = exclude };
        }
    }

    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    internal static string FacePath(string where)
    {
        var root = Samples.Root ?? throw new Xunit.Sdk.XunitException("samples/ not found.");
        var parts = where.Split('/');
        var folder = Path.Combine(root, parts[0]);
        IEnumerable<string> dirs = parts[1].Contains('*') ? Directory.EnumerateDirectories(folder, parts[1]) : [Path.Combine(folder, parts[1])];
        return dirs.SelectMany(Directory.EnumerateFiles)
            .Where(f => Path.GetFileName(f).Contains("face", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? throw new Xunit.Sdk.XunitException($"No face diffuse under samples/{where}.");
    }

    internal sealed class Run
    {
        public required int Size { get; init; }
        public required PlanarImage Diffuse { get; init; }
        public required PlanarImage Normal { get; init; }
        public required PlanarImage NormalAfter { get; init; }
        public PlanarImage? DiffuseAfter { get; init; }
        public required float[] Edit { get; init; }
        public required BrowDetection Detection { get; init; }
        public required bool[] Island { get; init; }
        public required bool[] RingArea { get; init; }
        public required JsonNode Report { get; init; }
        public required double Seconds { get; init; }
    }

    /// <summary>
    /// The face at <paramref name="size"/>, a pseudo normal map for it, and the brow-remove job run
    /// on both (with or without the diffuse option).
    /// </summary>
    private static Run Execute(string where, int size, string folder, bool removeDiffuse)
    {
        var setup = For(size);
        var diffuse = ImageIO.Load(FacePath(where)).Image;
        if (diffuse.Width != size)
            diffuse = SheetImages.Shrink(diffuse, diffuse.Width / size);
        var detection = BrowDetector.Detect(diffuse, setup.Maps, setup.SearchLeft, setup.SearchRight, null, setup.Exclude);
        Assert.True(detection.Brows.All(b => b.Found), string.Join("; ", detection.Brows.Select(b => b.NotFound)));
        var normal = PseudoNormal(diffuse, detection, setup.Maps);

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
            Seed = 1,
        };
        job.Parameters["cache"] = Cache;
        job.Parameters["removeDiffuse"] = removeDiffuse;
        var watch = Stopwatch.StartNew();
        var result = JobRunner.Run(job, folder);
        var seconds = watch.Elapsed.TotalSeconds;
        string File(string prefix) => result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix, StringComparison.Ordinal)).Path;

        var island = setup.Maps.Island.Select(v => v >= 0).ToArray();
        var edit = ImageIO.Load(File("face_brow_edit_")).Image[0];
        // The skin round the brow: 3 to 10 mm from the edit, on the island, clear of the eye (1.2 cm)
        // and of dark texels the detector saw (stray brow hair).
        var texelMm = detection.TexelMm;
        var eye = BrowDetector.EyeExclusion(setup.Maps, setup.Generator.Landmarks.Get("eye", 1), setup.Generator.Landmarks.Get("eye", -1), 1.2f,
            BrowRemovalMeasures.Ring(edit, size, size, 0, 12 / texelMm).Select(v => v ? 1f : 0f).ToArray());
        var allowed = island.Select((v, i) => v && eye[i] < 0.5f && detection.Density[i] <= 0.15f).ToArray();
        var ring = BrowRemovalMeasures.Ring(edit, size, size, 3 / texelMm, 10 / texelMm, allowed);
        return new Run
        {
            Size = size,
            Diffuse = diffuse,
            Normal = normal,
            NormalAfter = ImageIO.Load(File("face_N_nobrow_")).Image,
            DiffuseAfter = removeDiffuse ? ImageIO.Load(File("face_D_nobrow_")).Image : null,
            Edit = edit,
            Detection = detection,
            Island = island,
            RingArea = ring,
            Report = JsonNode.Parse(System.IO.File.ReadAllText(File("face_brow_remove_")))!,
            Seconds = seconds,
        };
    }

    /// <summary>
    /// A normal map for a face that has none: pseudo-height = darkness of the diffuse (strands stand
    /// up), slopes 3 height units per texel; plus a brow ridge, a Gaussian across the detected
    /// spine (σ 6 mm, peak slope about 8°), so the base layer has a shape the removal must keep.
    /// </summary>
    internal static PlanarImage PseudoNormal(PlanarImage diffuse, BrowDetection detection, UvTileMaps maps)
    {
        var size = diffuse.Width;
        var n = size * size;
        var spine = new bool[n];
        foreach (var brow in detection.Brows.Where(b => b.Found))
        {
            var sp = brow.Spine!;
            for (var j = 0; j + 1 < BrowSpine.SampleCount; j++)
            {
                for (var t = 0f; t < 1f; t += 0.25f)
                {
                    int x = (int)MathF.Round(sp.SampleX[j] + t * (sp.SampleX[j + 1] - sp.SampleX[j]));
                    int y = (int)MathF.Round(sp.SampleY[j] + t * (sp.SampleY[j + 1] - sp.SampleY[j]));
                    spine[y * size + x] = true;
                }
            }
        }
        var distance = DistanceTransform.Compute(spine, size, size).Distance;
        var sigma = 6f / detection.TexelMm;
        var amplitude = MathF.Tan(8f * MathF.PI / 180f) * sigma / 0.6065f;
        var height = new float[n];
        var strength = 3f * Math.Max(1f, size / 4096f);
        for (var i = 0; i < n; i++)
        {
            var l = 0.2126f * diffuse[0][i] + 0.7152f * diffuse[1][i] + 0.0722f * diffuse[2][i];
            var d = distance[i];
            height[i] = -strength * l + amplitude * MathF.Exp(-d * d / (2 * sigma * sigma));
        }
        return BrowRemovalMeasures.Quantize(NormalSlopes.Encode(NormalSlopes.FromHeight(height, size, size, 1f)));
    }

    /// <summary>Relief ratio over the whole edit (brow plus growth band) against the skin ring, before and after.</summary>
    private static (double Before, double After) Relief(Run run)
    {
        var brow = run.Edit.Select(v => v > 0.5f).ToArray();
        var box = Math.Max(1, (int)MathF.Round(3f * run.Size / 4096f));
        double Ratio(PlanarImage map) => BrowRemovalMeasures.ReliefRms(map, brow, box) / BrowRemovalMeasures.ReliefRms(map, run.RingArea, box);
        return (Ratio(run.Normal), Ratio(run.NormalAfter));
    }

    private static double BaseShift(Run run)
    {
        var area = run.Edit.Select(v => v > 0.5f).ToArray();
        return BrowRemovalMeasures.MaxBaseAngle(run.Normal, run.NormalAfter, area, run.Island, NormalSlopes.ShapeSigma(run.Size));
    }

    [SamplesTheory]
    [MemberData(nameof(Faces))]
    public void Real_face_loses_its_strand_relief_and_keeps_its_ridge(string label, string where)
    {
        using var temp = new TempDir();
        var run = Execute(where, 1024, temp.Path, removeDiffuse: false);
        var (before, after) = Relief(run);
        var shift = BaseShift(run);
        output.WriteLine($"{label}: {run.Seconds:0.0} s; relief ratio before {before:0.000}, after {after:0.000}; base shift {shift:0.000} deg (job's own {run.Report["normalBaseShift"]}); report {run.Report.ToJsonString()}");
        Assert.Equal(0, (int)run.Report["violations"]!);
        Assert.Equal(0, (int)run.Report["donorsExcluded"]!);
        Assert.True(before > BrowRemovalTests.MinReliefRatioBefore, $"control: the unedited brow's relief ratio is only {before:0.000}");
        Assert.True(after < BrowRemovalTests.MaxReliefRatioAfter, $"strand relief left: ratio {after:0.000}");
        Assert.True(shift < 1.0, $"the base moved {shift:0.000} degrees");

        // Outside the footprint (edit, grown and feathered, plus padding) the map is byte-identical.
        var reach = Morphology.Dilate(run.Edit, run.Size, run.Size, (float)(double)run.Report["dilate"]! + (int)run.Report["padding"]! + 1);
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < reach.Length; i++)
            {
                if (reach[i] == 0)
                    Assert.Equal(run.Normal[c][i], run.NormalAfter[c][i]);
            }
        }
    }

    [SamplesFact]
    public void Same_job_twice_gives_identical_bytes()
    {
        using var temp = new TempDir();
        var first = Execute("converted/G8_*", 512, temp.File("a"), removeDiffuse: true);
        var second = Execute("converted/G8_*", 512, temp.File("b"), removeDiffuse: true);
        Assert.Equal(ImageIO.EncodePng(first.NormalAfter), ImageIO.EncodePng(second.NormalAfter));
        Assert.Equal(ImageIO.EncodePng(first.DiffuseAfter!), ImageIO.EncodePng(second.DiffuseAfter!));
        var a = Directory.EnumerateFiles(temp.File("a/out"), "*.png").Select(p => (Path.GetFileName(p), System.IO.File.ReadAllBytes(p))).OrderBy(x => x.Item1).ToList();
        var b = Directory.EnumerateFiles(temp.File("b/out"), "*.png").Select(p => (Path.GetFileName(p), System.IO.File.ReadAllBytes(p))).OrderBy(x => x.Item1).ToList();
        Assert.Equal(a.Select(x => x.Item1), b.Select(x => x.Item1));
        foreach (var (x, y) in a.Zip(b))
            Assert.Equal(x.Item2, y.Item2);
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T4-2")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (System.IO.File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T4-2")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T4-2")).FullName;
    }

    /// <summary>Each brow's box (the edit's texels on that side of the brows' middle), grown by half its height.</summary>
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
            var pad = (y1 - y0) / 2;
            x0 = Math.Max(0, x0 - pad);
            y0 = Math.Max(0, y0 - pad);
            x1 = Math.Min(run.Size - 1, x1 + pad);
            y1 = Math.Min(run.Size - 1, y1 + pad);
            regions.Add(new ReviewRegion($"brow {brow.SideName}", x0, y0, x1 - x0 + 1, y1 - y0 + 1));
        }
        return regions;
    }

    /// <summary>
    /// Per face at 4096: a comparison sheet (diffuse, relit normal and their difference heatmaps,
    /// per brow) of the run with the diffuse option, and relit sheets (four lights, grey and over the
    /// diffuse) of each brow before and after the normal-only run.
    /// </summary>
    [ReviewFact(NeedsSamples = true)]
    public void WriteReviewSheets()
    {
        var folder = ReviewFolder();
        foreach (var face in Faces())
        {
            var (label, where) = ((string)face[0], (string)face[1]);
            using var temp = new TempDir();
            var run = Execute(where, 4096, temp.File("normal"), removeDiffuse: false);
            var (before, after) = Relief(run);
            var shift = BaseShift(run);
            output.WriteLine($"{label}: {run.Seconds:0.0} s; relief ratio before {before:0.000}, after {after:0.000}; base shift {shift:0.000} deg; edit {run.Report["editTexels"]} texels");
            var regions = Regions(run);
            ImageIO.SavePng(ReviewSheets.Relit($"T4-2 {label}: brows before (pseudo normal map), relief ratio {before:0.00}",
                NormalSlopes.Decode(run.Normal), run.Diffuse, 512, null, regions), Path.Combine(folder, $"relit-before-{label}.png"));
            ImageIO.SavePng(ReviewSheets.Relit($"T4-2 {label}: brows removed (normal, keep), relief ratio {after:0.00}, base shift {shift:0.00} deg",
                NormalSlopes.Decode(run.NormalAfter), run.Diffuse, 512, null, regions), Path.Combine(folder, $"relit-after-{label}.png"));

            var withDiffuse = Execute(where, 4096, temp.File("diffuse"), removeDiffuse: true);
            ImageIO.SavePng(ReviewSheets.Compare($"T4-2 {label}: brow removal with the diffuse option",
                new ComparePair
                {
                    BeforeDiffuse = withDiffuse.Diffuse,
                    AfterDiffuse = withDiffuse.DiffuseAfter,
                    BeforeSlopes = NormalSlopes.Decode(withDiffuse.Normal),
                    AfterSlopes = NormalSlopes.Decode(withDiffuse.NormalAfter),
                }, regions, 512), Path.Combine(folder, $"compare-{label}.png"));
            output.WriteLine(Path.Combine(folder, $"compare-{label}.png"));
        }
    }
}
