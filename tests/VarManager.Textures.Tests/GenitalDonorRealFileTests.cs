using VarManager.Core.TextureSets;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T11-8b on the real files: VaM's own FemaleBase genitals map (VM_VAM) is a usable donor and its torso
/// map in the genitals slot is refused, with masks from the template in samples/ (VM_SAMPLES). Skipped
/// when either is missing. With VM_REVIEW set the donor list sheet goes to out/review/T11-8b/ (or
/// VM_REVIEW_OUT/T11-8b).
/// </summary>
[Collection(LargeImages.Name)]
public class GenitalDonorRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<GenitalDonorRealFileTests>>, IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string? TemplatePath =>
        Samples.Root is { } root && Path.Combine(root, "Genesis2female", "UV Maps", "G2F GENS (defaultmat).png") is var path && File.Exists(path) ? path : null;

    private static string? Vam =>
        Environment.GetEnvironmentVariable("VM_VAM") is { Length: > 0 } vam
        && File.Exists(Path.Combine(FemaleBaseMaps.Folder(vam), FemaleBaseMaps.GenitalsDiffuse))
        && File.Exists(Path.Combine(FemaleBaseMaps.Folder(vam), FemaleBaseMaps.TorsoDiffuse))
            ? vam
            : null;

    private sealed class RealFact : FactAttribute
    {
        public RealFact()
        {
            if (TemplatePath is null)
                Skip = "samples/Genesis2female/UV Maps/G2F GENS (defaultmat).png not found (set VM_SAMPLES).";
            else if (Vam is null)
                Skip = "VaM's FemaleBase maps not found (set VM_VAM to a VaM folder).";
        }
    }

    [RealFact]
    public void FemaleBase_is_a_usable_donor_and_its_torso_map_is_refused()
    {
        var folder = FemaleBaseMaps.Folder(Vam!);
        var (torso, genitals) = FemaleBaseMaps.Find(folder);
        var catalog = new GenitalDonorCatalog(GenitalMaskSources.FromFiles(TemplatePath!, torso, genitals), _temp.File("cache"));
        var torsoAsDonor = new GenitalDonorSource
        {
            Key = "torso-as-genitals",
            Name = "FemaleBase torso map in the genitals slot",
            Origin = GenitalDonorOrigin.Added,
            Location = folder,
            Diffuse = torso,
        };

        var donors = catalog.List([GenitalDonorFinder.FemaleBase(Vam), torsoAsDonor]);
        foreach (var donor in donors)
            output.WriteLine($"{donor.Name}\n{donor.Report}");

        Assert.True(donors[0].Valid, string.Join("; ", donors[0].Problems));
        Assert.True(donors[0].Source.IsFallback);
        Assert.Equal(4096, donors[0].Resolution);
        Assert.True(File.Exists(donors[0].ThumbnailPath));
        Assert.False(donors[1].Valid);
        Assert.Contains("same skin as around them", donors[1].Problems[0]);

        if (Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 })
        {
            var path = Path.Combine(ReviewFolder(), "genital-donors-real.png");
            ImageIO.SavePng(GenitalDonorSheet.Render(donors), path);
            output.WriteLine($"wrote {path}");
        }
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-8b")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-8b")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "out", "review", "T11-8b")).FullName;
    }
}
