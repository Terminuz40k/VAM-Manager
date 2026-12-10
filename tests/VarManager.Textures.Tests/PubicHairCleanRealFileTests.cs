using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T7-6 on a real torso diffuse with pubic hair and the vulva drawn on the torso tile (the user's
/// own skin, never in git): the clean as the Cleanup tab builds it (pubic detection plus the
/// <c>pubic_search</c> region as a hair area) changes the hair strands and a small margin only;
/// the vulva zone is bit-identical. In 0.9.11 the same run replaced about 293,000 texels, the
/// labia with them.
/// <para>
/// The diffuse is the file in VM_PUBIC_CLEAN_SAMPLE, or the first <c>*.png</c> in
/// <c>samples/pubic-clean/</c> (a 4096 G2F torso diffuse); the G2F .dsf files come from samples/.
/// Skipped when either is absent.
/// </para>
/// </summary>
[Collection(LargeImages.Name)]
public class PubicHairCleanRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<PubicHairCleanRealFileTests>>
{
    private static string? Diffuse()
    {
        if (Environment.GetEnvironmentVariable("VM_PUBIC_CLEAN_SAMPLE") is { Length: > 0 } configured)
            return File.Exists(configured) ? configured : null;
        return Samples.Find("pubic-clean", "*.png");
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

    public sealed class SampleFactAttribute : FactAttribute
    {
        public SampleFactAttribute()
        {
            if (Samples.Root is null)
                Skip = "samples/ not found (set VM_SAMPLES to point at it).";
            else if (Diffuse() is null)
                Skip = "no pubic hair sample (set VM_PUBIC_CLEAN_SAMPLE, or put the torso diffuse in samples/pubic-clean/).";
        }
    }

    [SampleFact]
    public void Clean_changes_the_hair_strands_only_and_keeps_the_vulva_bit_identical()
    {
        var figure = FindPath("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/.");
        var uv = FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/.");
        var diffusePath = Diffuse()!;
        using var temp = new TempDir();
        var cache = Directory.CreateDirectory(temp.File("cache")).FullName;

        // The regions as the tab makes them: pubic_search (the hair layer's region) and vulva (to check).
        var masksJob = new JobFile { Type = GenerateMaskJob.TypeName, Output = temp.File("masks"), Inputs = [figure, uv] };
        masksJob.Parameters["tile"] = "torso";
        masksJob.Parameters["masks"] = "pubic_search,vulva";
        masksJob.Parameters["cache"] = cache;
        var masks = JobRunner.Run(masksJob, temp.Path);
        var searchPath = Output(masks, "torso_pubic_search_");
        var vulva = ImageIO.Load(Output(masks, "torso_vulva_")).Image[0];
        var search = ImageIO.Load(searchPath).Image[0];

        var job = new JobFile
        {
            Type = CleanJob.TypeName,
            Output = temp.File("clean"),
            Inputs = [figure, uv, diffusePath, searchPath],
            Seed = 0,
        };
        job.Parameters["roles"] = "diffuse,hairArea";
        job.Parameters["tile"] = "torso";
        job.Parameters["detect"] = "pubic";
        job.Parameters["cache"] = cache;
        job.Parameters["review"] = false;
        var result = JobRunner.Run(job, temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(Output(result, "torso_clean-report_")))!;
        output.WriteLine(report["hair"]!.ToJsonString());

        var before = ImageIO.Load(diffusePath).Image;
        var after = ImageIO.Load(Output(result, Path.GetFileNameWithoutExtension(diffusePath) + "_clean_")).Image;
        var hair = ImageIO.Load(Output(result, "torso_clean_hair_mask_")).Image[0];
        int n = before.Width, count = n * n;
        var s = n / 4096f;
        // The fill's reach round the strands: dilate 3 + feather 4 px × s, plus a texel.
        var reach = Morphology.Dilate(hair, n, n, 8 * s + 1);
        int changed = 0, outside = 0, vulvaChanged = 0, vulvaTexels = 0;
        for (var i = 0; i < count; i++)
        {
            if (vulva[i] > 0.5f)
                vulvaTexels++;
            if (!Differs(before, after, i))
                continue;
            changed++;
            if (reach[i] <= 0.5f)
                outside++;
            if (vulva[i] > 0.5f)
                vulvaChanged++;
        }
        var searchTexels = search.Count(v => v > 0.5f);
        output.WriteLine($"changed {changed} (search area {searchTexels}, strands {hair.Count(v => v > 0.5f)}); outside the strands' reach {outside}; vulva zone {vulvaTexels} texels, {vulvaChanged} changed");
        Assert.True(vulvaTexels > 0);
        Assert.Equal(0, vulvaChanged);
        Assert.Equal(0, outside);
        Assert.True(changed > 0, "nothing was cleaned");
        Assert.True(changed < 0.25 * searchTexels, $"{changed} texels changed: far more than the hair");

        // The hair is gone: the strands' L* comes back to the skin's around them.
        var near = Morphology.Dilate(hair, n, n, 4 * s);
        var ring = Morphology.Dilate(hair, n, n, 16 * s);
        double hairBefore = 0, hairAfter = 0, skin = 0;
        int hairCount = 0, skinCount = 0;
        for (var i = 0; i < count; i++)
        {
            if (hair[i] > 0.5f)
            {
                hairBefore += L(before, i);
                hairAfter += L(after, i);
                hairCount++;
            }
            else if (ring[i] > 0.5f && near[i] <= 0.5f && vulva[i] <= 0.5f)
            {
                skin += L(before, i);
                skinCount++;
            }
        }
        hairBefore /= hairCount;
        hairAfter /= hairCount;
        skin /= skinCount;
        output.WriteLine($"L* on the strands {hairBefore:0.0} → {hairAfter:0.0}; skin round them {skin:0.0}");
        Assert.True(skin - hairBefore > 4, "the strands weren't darker than the skin; the sample has no hair");
        Assert.True(Math.Abs(hairAfter - skin) < 3, $"the strands are {skin - hairAfter:0.0} L* off the skin after the clean");
    }

    private static double L(PlanarImage image, int i) => ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]).L;

    private static bool Differs(PlanarImage a, PlanarImage b, int i)
    {
        for (var c = 0; c < Math.Min(3, a.Channels); c++)
        {
            if (BitConverter.SingleToInt32Bits(a[c][i]) != BitConverter.SingleToInt32Bits(b[c][i]))
                return true;
        }
        return false;
    }

    private static string Output(JobResult result, string prefix) =>
        result.Files.Select(f => f.Path).Single(p => Path.GetFileName(p).StartsWith(prefix, StringComparison.Ordinal));
}
