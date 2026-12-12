using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Filters;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T7-8: the genitals tile below 4096: the same strands, painted at 4096 and scaled down, are found and
/// cleaned at 2048 and 1024 in step with the map's size, and bare skin stays bare.
/// </summary>
[Collection(LargeImages.Name)]
public class GenitalCleanSizeTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<GenitalCleanSizeTests>>
{
    private const int Full = 4096;

    /// <summary>The skin at 4096 with hair on it, and without, at 4096 and scaled down.</summary>
    private static readonly ClassCache<Dictionary<(int Size, bool Hair), PlanarImage>> Maps = new(() =>
    {
        var bare = BlemishDetectionTests.Skin(Full, noise: 2f);
        var hairy = bare.Clone();
        // Two faint tufts, one of them thin, and a small lower one: the review's 2048 map lost the last two.
        HairPainter.Paint(hairy, new HairPainter.Patch(1960, 2140, 110, 90, 260, 0.18f, HairPainter.Dark, 0.9f, (24, 60)), seed: 3);
        HairPainter.Paint(hairy, new HairPainter.Patch(2170, 2150, 90, 80, 150, 0.135f, HairPainter.Dark, 0.9f, (24, 60)), seed: 4);
        HairPainter.Paint(hairy, new HairPainter.Patch(1800, 2300, 45, 40, 70, 0.16f, HairPainter.Dark, 0.9f, (20, 40)), seed: 5);
        var maps = new Dictionary<(int, bool), PlanarImage>();
        foreach (var size in new[] { 4096, 2048, 1024 })
        {
            foreach (var (hair, image) in new[] { (true, hairy), (false, bare) })
                maps[(size, hair)] = size == Full ? image : PlanarImage.FromPlanes(size, size, image.Planes.Select(p => MaskResampler.Resample(p, Full, size)).ToArray());
        }
        return maps;
    });

    private (int Changed, int Region, JsonNode Report) Clean(TempDir temp, int size, bool hair, bool detectOnly = false)
    {
        string Save(string name, PlanarImage image)
        {
            var path = temp.File(Path.Combine(Directory.CreateDirectory(temp.File("in")).Name, name));
            ImageIO.SavePng(image, path);
            return path;
        }
        var femaleBase = Directory.CreateDirectory(temp.File("FemaleBase")).FullName;
        ImageIO.SavePng(GenitalLayout.Torso(), Path.Combine(femaleBase, FemaleBaseMaps.TorsoDiffuse));
        ImageIO.SavePng(GenitalLayout.Genitals(), Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse));
        var job = new JobFile
        {
            Type = CleanJob.TypeName,
            Output = temp.File($"out{size}{hair}"),
            Inputs = [Save("template.png", GenitalLayout.Template()), Save($"g{size}{hair}.png", Maps.Value[(size, hair)])],
        };
        job.Parameters["tile"] = "genitals";
        job.Parameters["femaleBase"] = femaleBase;
        job.Parameters["roles"] = "diffuse";
        job.Parameters["sensitivity"] = 0.3;
        job.Parameters["detectOnly"] = detectOnly;
        var result = JobRunner.Run(job, temp.Path);
        JsonNode Json(string prefix) => JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix, StringComparison.Ordinal)).Path))!;
        var list = Json("genitals_clean_candidates_");
        var region = list["candidates"]!.AsArray().Where(c => c!["task"]!.GetValue<string>() == "hair").Sum(c => (int)c!["areaPx"]!.GetValue<double>());
        if (detectOnly)
        {
            Assert.Empty(list["candidates"]!.AsArray());
            return (0, region, list);
        }
        var report = Json("genitals_clean-report_");
        return (report["changedTexels"]!.GetValue<int>(), region, report);
    }

    [Fact]
    public void The_same_hair_is_cleaned_at_2048_and_1024_in_step_with_the_size()
    {
        using var temp = new TempDir();
        var full = Clean(temp, 4096, hair: true);
        Assert.True(full.Changed > 10000, $"{full.Changed} texels at 4096");
        foreach (var (size, least) in new[] { (2048, 0.75), (1024, 0.6) })
        {
            var small = Clean(temp, size, hair: true);
            var share = Full / (double)size * (Full / (double)size);
            output.WriteLine($"{size}: changed {small.Changed * share / full.Changed:0.00}, region {small.Region * share / full.Region:0.00} of 4096's {full.Changed} and {full.Region}");
            Assert.True(small.Changed * share >= least * full.Changed, $"{size}: {small.Changed} texels changed against {full.Changed} at 4096");
            Assert.True(small.Changed * share <= 2.5 * full.Changed, $"{size}: {small.Changed} texels changed against {full.Changed} at 4096");
            Assert.True(small.Region * share >= least * full.Region, $"{size}: regions {small.Region} against {full.Region} at 4096");
        }
    }

    [Theory]
    [InlineData(4096)]
    [InlineData(2048)]
    [InlineData(1024)]
    public void Bare_skin_reports_nothing_at_any_size(int size)
    {
        using var temp = new TempDir();
        Clean(temp, size, hair: false, detectOnly: true);
    }
}
