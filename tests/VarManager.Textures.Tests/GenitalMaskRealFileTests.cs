using VarManager.Textures.Filters;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T11-8a on the real files: the genitals UV template in samples/Genesis2female/UV Maps and VaM's own
/// FemaleBase torsoD.jpg and genitalsD.png, read in place from the VaM folder named by VM_VAM. Skipped
/// when either is missing. With VM_REVIEW set the mask review sheet goes to out/review/T11-8a/ (or
/// VM_REVIEW_OUT/T11-8a).
/// </summary>
[Collection(LargeImages.Name)]
public class GenitalMaskRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<GenitalMaskRealFileTests>>
{
    private static string? TemplatePath =>
        Samples.Root is { } root && Path.Combine(root, "Genesis2female", "UV Maps", "G2F GENS (defaultmat).png") is var path && File.Exists(path) ? path : null;

    private static string? FemaleBase =>
        Environment.GetEnvironmentVariable("VM_VAM") is { Length: > 0 } vam
        && FemaleBaseMaps.Folder(vam) is var folder
        && File.Exists(Path.Combine(folder, FemaleBaseMaps.TorsoDiffuse)) && File.Exists(Path.Combine(folder, FemaleBaseMaps.GenitalsDiffuse))
            ? folder
            : null;

    private sealed class RealFact : FactAttribute
    {
        public RealFact()
        {
            if (TemplatePath is null)
                Skip = "samples/Genesis2female/UV Maps/G2F GENS (defaultmat).png not found (set VM_SAMPLES).";
            else if (FemaleBase is null)
                Skip = "VaM's FemaleBase maps not found (set VM_VAM to a VaM folder).";
        }
    }

    [RealFact]
    public void Two_inner_islands_and_an_opening_zone_over_the_vulva_anus_and_inner_border()
    {
        var (torsoPath, genitalsPath) = FemaleBaseMaps.Find(FemaleBase!);
        var template = ImageIO.Load(TemplatePath!).Image;
        var torso = ImageIO.Load(torsoPath).Image;
        var genitals = ImageIO.Load(genitalsPath).Image;
        var masks = GenitalMaskBuilder.Build(template, torso, genitals);
        output.WriteLine(masks.Report(GenitalMaskOptions.Default));

        Assert.Equal(4096, masks.Resolution);
        Assert.Equal(2, masks.InnerIslandCount);
        Assert.Equal(1, masks.Holes);

        // The zone sits on one ring island (fan with the anus patch); the other ring islands have none.
        var n = masks.Resolution;
        var ringIslands = Morphology.Label(masks.Ring, n, n);
        var withZone = Enumerable.Range(0, n * n).Where(i => masks.Opening[i] > 0 && ringIslands.Labels[i] != 0)
            .Select(i => ringIslands.Labels[i]).Distinct().ToList();
        Assert.Single(withZone);

        // Every strongly repainted ring texel of that island is fully in the zone.
        var torsoLab = Color.ColorSpace.SrgbToLab(torso);
        var genitalsLab = Color.ColorSpace.SrgbToLab(genitals);
        var missed = 0;
        for (var i = 0; i < n * n; i++)
        {
            if (ringIslands.Labels[i] != withZone[0] || masks.Opening[i] >= 1f)
                continue;
            float dl = torsoLab[0][i] - genitalsLab[0][i], da = torsoLab[1][i] - genitalsLab[1][i], db = torsoLab[2][i] - genitalsLab[2][i];
            if (MathF.Sqrt(dl * dl + da * da + db * db) > 12)
                missed++;
        }
        Assert.Equal(0, missed);

        // The inner border: ring texels within 24 px of the opening are fully in the zone.
        var filled = Morphology.FillHoles(masks.Ring, n, n);
        var hole = new bool[n * n];
        for (var i = 0; i < hole.Length; i++)
            hole[i] = filled[i] > 0.5f && masks.Ring[i] <= 0.5f && masks.Graft[i] <= 0.5f;
        var distance = DistanceTransform.Compute(hole, n, n).Distance;
        for (var i = 0; i < n * n; i++)
        {
            if (masks.Ring[i] > 0.5f && distance[i] <= 24)
                Assert.True(masks.Opening[i] >= 1f, $"inner border texel ({i % n},{i / n}) isn't fully in the opening zone");
        }

        if (Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 })
        {
            var sheet = GenitalMaskSheet.Render(template, genitals, masks);
            var path = Path.Combine(ReviewFolder(), "genital-masks.png");
            ImageIO.SavePng(sheet, path);
            output.WriteLine($"wrote {path}");
        }
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-8a")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-8a")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T11-8a")).FullName;
    }
}
