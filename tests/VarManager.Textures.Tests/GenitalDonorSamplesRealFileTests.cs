using VarManager.Core.TextureSets;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T11-8b fix on real genitals maps: every sub-folder of samples/Genital skin samples/ (VM_SAMPLES) holds
/// a genitals diffuse map in VaM's layout, several of them black or flat colour outside the graft. Each
/// must be a usable donor (a hair warning is allowed); each set's torso map, and VaM's, put in the genitals
/// slot is refused, also with everything off the graft painted black. The sets are labelled set1, set2, …
/// by sorted folder name. Skipped when the samples, the template or VaM's FemaleBase maps (VM_VAM) are missing.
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
    private static List<(string Label, string Diffuse)> Sets() => Maps("genitalsD");

    /// <summary>The torso diffuse map in each set folder, sorted by folder name: torsoD*.* in any case.</summary>
    private static List<(string Label, string Diffuse)> TorsoMaps() => Maps("torsoD");

    private static List<(string Label, string Diffuse)> Maps(string prefix)
    {
        var sets = new List<(string, string)>();
        var index = 0;
        foreach (var folder in Directory.GetDirectories(SetsFolder!).Order(StringComparer.Ordinal))
        {
            index++;
            var diffuse = Directory.GetFiles(folder)
                .Where(f => Path.GetFileNameWithoutExtension(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")
                .Order(StringComparer.Ordinal)
                .FirstOrDefault();
            if (diffuse is not null)
                sets.Add(($"set{index}", diffuse));
        }
        return sets;
    }

    [RealFact]
    public void Every_sample_torso_map_in_the_genitals_slot_is_refused_also_with_its_surround_painted_black()
    {
        // The band is skin on a torso map, so it is the reference. With everything off the graft painted
        // black the ring is the reference instead; torso maps score up to about 10 against it, under the
        // ring's higher bar (MinRingContrast).
        var torsos = TorsoMaps();
        var (torso, genitals) = FemaleBaseMaps.Find(FemaleBaseMaps.Folder(Vam!));
        torsos.Add(("FemaleBase", torso));
        var catalog = new GenitalDonorCatalog(GenitalMaskSources.FromFiles(TemplatePath!, torso, genitals), _temp.File("cache"));

        var passed = new List<string>();
        foreach (var (label, file) in torsos)
        {
            var image = ImageIO.Load(file).Image;
            var n = Math.Min(image.Width, GenitalDonorCheckOptions.Default.WorkResolution);
            var work = GenitalDonorCheck.Resize(image, n);
            var plain = GenitalDonorCheck.Check(work, catalog.MasksAt);
            output.WriteLine($"{label} torso\n{plain.Report()}");
            if (plain.Valid)
                passed.Add($"{label} torso: contrast {plain.InnerContrast:0.0}");

            var graft = catalog.MasksAt(n).Graft;
            for (var i = 0; i < n * n; i++)
            {
                if (graft[i] <= 0f)
                    work[0][i] = work[1][i] = work[2][i] = 0f;
            }
            var black = GenitalDonorCheck.Check(work, catalog.MasksAt);
            output.WriteLine($"{label} torso, black surround\n{black.Report()}");
            Assert.True(black.ContrastAgainstRing, label);
            if (black.Valid)
                passed.Add($"{label} torso with a black surround: contrast {black.InnerContrast:0.0}");
        }
        Assert.True(passed.Count == 0, string.Join("\n", passed));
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
