using VarManager.Core.TextureSets;
using VarManager.Textures.Genitals;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T11-8b fix on real genitals maps: every sub-folder of samples/Genital skin samples/ (VM_SAMPLES) holds
/// a genitals diffuse map in VaM's layout, several of them black or flat colour outside the graft. Each
/// must be a usable donor (a hair warning is allowed). The sets are labelled set1, set2, … in sorted
/// order. Skipped when the samples, the template or VaM's FemaleBase maps (VM_VAM) are missing.
/// </summary>
[Collection(LargeImages.Name)]
public class GenitalDonorSamplesRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<GenitalDonorSamplesRealFileTests>>, IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string? TemplatePath =>
        Samples.Root is { } root && Path.Combine(root, "Genesis2female", "UV Maps", "G2F GENS (defaultmat).png") is var path && File.Exists(path) ? path : null;

    private static string? SetsFolder =>
        Samples.Root is { } root && Path.Combine(root, "Genital skin samples") is var path && Directory.Exists(path) ? path : null;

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
            else if (SetsFolder is null)
                Skip = "samples/Genital skin samples/ not found (set VM_SAMPLES).";
            else if (Vam is null)
                Skip = "VaM's FemaleBase maps not found (set VM_VAM to a VaM folder).";
        }
    }

    /// <summary>The genitals diffuse map in each set folder, sorted by folder name: genitalsD.* in any case.</summary>
    private static List<(string Label, string Diffuse)> Sets()
    {
        var sets = new List<(string, string)>();
        foreach (var folder in Directory.GetDirectories(SetsFolder!).Order(StringComparer.Ordinal))
        {
            var diffuse = Directory.GetFiles(folder)
                .Where(f => Path.GetFileNameWithoutExtension(f).Equals("genitalsD", StringComparison.OrdinalIgnoreCase)
                    && Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")
                .Order(StringComparer.Ordinal)
                .FirstOrDefault();
            if (diffuse is not null)
                sets.Add(($"set{sets.Count + 1}", diffuse));
        }
        return sets;
    }

    [RealFact]
    public void Every_sample_genitals_map_is_a_usable_donor()
    {
        var sets = Sets();
        Assert.NotEmpty(sets);
        var (torso, genitals) = FemaleBaseMaps.Find(FemaleBaseMaps.Folder(Vam!));
        var catalog = new GenitalDonorCatalog(GenitalMaskSources.FromFiles(TemplatePath!, torso, genitals), _temp.File("cache"));

        var failed = new List<string>();
        foreach (var (label, diffuse) in sets)
        {
            var donor = catalog.Check(new GenitalDonorSource
            {
                Key = label,
                Name = label,
                Origin = GenitalDonorOrigin.Added,
                Location = Path.GetDirectoryName(diffuse)!,
                Diffuse = diffuse,
            });
            output.WriteLine($"{label}\n{donor.Report}");
            if (!donor.Valid)
                failed.Add($"{label}: {string.Join("; ", donor.Problems)}");
            else
                Assert.All(donor.Warnings, w => Assert.StartsWith("Hair found", w));
        }
        Assert.True(failed.Count == 0, string.Join("\n", failed));
    }
}
