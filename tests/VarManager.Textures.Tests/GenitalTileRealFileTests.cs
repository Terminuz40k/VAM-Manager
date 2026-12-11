using System.Text.Json.Nodes;
using VarManager.Core.TextureSets;
using VarManager.Textures.Color;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T11-8c on the real files: every converted torso in samples/converted and the PaleLook torsos (pale
/// and darker), each with VaM's FemaleBase donor (VM_VAM) and a synthetic donor of another tone
/// (FemaleBase's genitalsD made darker and warmer). The ring outside the zone must stay the torso's and
/// the toned donor's ring skin must be under 3 ΔE from the torso's. Skipped when the samples, the
/// template or VaM's FemaleBase maps are missing. With VM_REVIEW set the outputs and sheets go to
/// out/review/T11-8c/ (or VM_REVIEW_OUT/T11-8c). The genital sample sets (samples/Genital skin samples/&lt;set&gt;/,
/// torsos in VaM's layout, some with placeholder paint where the genitals tile goes) run in their own test.
/// </summary>
[Collection(LargeImages.Name)]
public class GenitalTileRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<GenitalTileRealFileTests>>, IDisposable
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

    /// <summary>The torso diffuse maps to try: converted torsos, and the PaleLook pair's torsos (pale and darker).</summary>
    private static List<(string Label, string Path)> Torsos()
    {
        var root = Samples.Root!;
        var list = new List<(string, string)>();
        var converted = Path.Combine(root, "converted");
        if (Directory.Exists(converted))
        {
            foreach (var file in Directory.GetFiles(converted, "*_torso_D.png", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
                list.Add((Path.GetFileName(Path.GetDirectoryName(file)!), file));
        }
        foreach (var (folder, label) in new[] { ("PaleLook/Original", "pale"), ("PaleLook/new-set", "darker") })
        {
            var dir = Path.Combine(root, folder);
            if (Directory.Exists(dir) && Directory.GetFiles(dir, "torso_d.*").FirstOrDefault() is { } file)
                list.Add((label, file));
        }
        return list;
    }

    /// <summary>FemaleBase's genitalsD made darker and warmer in Lab (L × 0.72, chroma × 1.25, hue +6°): a donor of another tone.</summary>
    private static PlanarImage SyntheticDonor(PlanarImage femaleBase)
    {
        var lab = ColorSpace.SrgbToLab(femaleBase);
        var turn = 6 * Math.PI / 180;
        float cos = (float)Math.Cos(turn), sin = (float)Math.Sin(turn);
        Parallel.For(0, lab.Height, y =>
        {
            for (int i = y * lab.Width, end = i + lab.Width; i < end; i++)
            {
                lab[0][i] *= 0.72f;
                float a = lab[1][i] * 1.25f, b = lab[2][i] * 1.25f;
                lab[1][i] = a * cos - b * sin;
                lab[2][i] = a * sin + b * cos;
            }
        });
        return ColorSpace.LabToSrgb(lab);
    }

    [RealFact]
    public void Real_torsos_with_FemaleBase_and_a_darker_donor()
    {
        var torsos = Torsos();
        Assert.True(torsos.Count >= 2, "need at least two torso samples");
        var femaleBase = FemaleBaseMaps.Folder(Vam!);
        var cache = Path.Combine(Path.GetTempPath(), "vmtex-tests-genital-cache");
        var review = Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 } ? ReviewFolder() : null;

        var synthetic = Path.Combine(Directory.CreateDirectory(_temp.File("synthetic")).FullName, "genitalsD.png");
        ImageIO.SavePng(SyntheticDonor(ImageIO.Load(Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse)).Image), synthetic);
        var donors = new (string Label, string Key, Dictionary<string, string> Maps)[]
        {
            ("FemaleBase", GenitalDonorKeys.FemaleBase, new() { [TextureSlots.Diffuse] = Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse) }),
            ("darker-donor", synthetic, new() { [TextureSlots.Diffuse] = synthetic }),
        };

        var summary = new List<string>();
        foreach (var (torsoLabel, torsoPath) in torsos)
        {
            foreach (var (donorLabel, key, maps) in donors)
            {
                var name = $"{torsoLabel}_{donorLabel}";
                var job = GenitalsTileJob.Create(TemplatePath!, new Dictionary<string, string> { [TextureSlots.Diffuse] = torsoPath }, maps, key, femaleBase, cache, name: name);
                job.Output = review is null ? _temp.File(name) : Path.Combine(review, name);
                var result = JobRunner.Run(job, _temp.Path);
                var report = JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(name + "_report_", StringComparison.Ordinal)).Path))!;
                var tone = report["tone"]!;
                var line = $"{name}: ring skin dE {tone["ringSkinDeltaEBefore"]} -> {tone["ringSkinDeltaE"]}, graft edge dE {tone["edgeDeltaEBefore"]} -> {tone["edgeDeltaE"]}, outer seam dE {tone["seamDeltaEBefore"]} -> {tone["seamDeltaE"]}, "
                    + $"L scale {tone["lScale"]}, chroma ratio {tone["chromaRatio"]}, hue {tone["hueShift"]}, mucosa {tone["mucosaTexels"]} / skin-like {tone["skinLikeTexels"]}";
                foreach (var warning in report["warnings"]!.AsArray())
                    line += $"\n    warning: {warning}";
                foreach (var note in report["notes"]!.AsArray())
                    line += $"\n    note: {note}";
                output.WriteLine(line);
                summary.Add(line);
                Assert.True((double)tone["ringSkinDeltaE"]! < 3, line);
                // Where the zone runs to the graft's outer border (the anus patch), the paste meets the torso there.
                if ((long)tone["seamTexels"]! > 0)
                    Assert.True((double)tone["seamDeltaE"]! < 1.5, line);

                // Ring texels outside the zone are the torso's, bit for bit.
                var masks = new GenitalMaskCache(cache).GetOrBuild(GenitalMaskSources.FromFiles(TemplatePath!, Path.Combine(femaleBase, FemaleBaseMaps.TorsoDiffuse), Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse)),
                    ImageIO.Load(torsoPath).Image.Width);
                var torso = ImageIO.Load(torsoPath).Image;
                var tile = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(name + "_D_", StringComparison.Ordinal)).Path).Image;
                long differ = 0;
                for (var i = 0; i < torso.PixelCount; i++)
                {
                    if (masks.Ring[i] > 0.5f && masks.Opening[i] <= 0f && (torso[0][i] != tile[0][i] || torso[1][i] != tile[1][i] || torso[2][i] != tile[2][i]))
                        differ++;
                }
                Assert.Equal(0, differ);
                LargeImages.Collect();
            }
        }
        if (review is not null)
            File.WriteAllLines(Path.Combine(review, "measurements.txt"), summary);
    }

    /// <summary>The genital sample sets: sub-folders of samples/Genital skin samples, each with a torso diffuse (torso*.png or .jpg) in VaM's layout.</summary>
    private static List<(string Label, string Path)> GenitalSets()
    {
        var list = new List<(string, string)>();
        if (Samples.Root is not { } root || !Directory.Exists(Path.Combine(root, GenitalSetsFolder)))
            return list;
        var k = 0;
        foreach (var dir in Directory.GetDirectories(Path.Combine(root, GenitalSetsFolder)).Order(StringComparer.OrdinalIgnoreCase))
        {
            var torso = Directory.GetFiles(dir)
                .Where(f => Path.GetFileName(f).StartsWith("torso", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")
                .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (torso is not null)
                list.Add(($"set{++k}", torso)); // the folders carry creator names: labels only
        }
        return list;
    }

    private const string GenitalSetsFolder = "Genital skin samples";

    private sealed class GenitalSetsFact : FactAttribute
    {
        public GenitalSetsFact()
        {
            if (TemplatePath is null)
                Skip = "samples/Genesis2female/UV Maps/G2F GENS (defaultmat).png not found (set VM_SAMPLES).";
            else if (Vam is null)
                Skip = "VaM's FemaleBase maps not found (set VM_VAM to a VaM folder).";
            else if (GenitalSets().Count == 0)
                Skip = $"no torso maps in samples/{GenitalSetsFolder}/<set>/.";
        }
    }

    /// <summary>
    /// The genital sample sets' torsos (VaM's own layout; some leave the area the genitals tile replaces as
    /// placeholder paint: a flat block on the mons and the hip patches, smeared skin round it) with VaM's
    /// FemaleBase donor: no placeholder paint is left on the genitals mesh, the tone match and the seam hold,
    /// and ring islands that aren't taken from the donor stay the torso's bit for bit outside the zone.
    /// </summary>
    [GenitalSetsFact]
    public void Genital_sample_set_torsos_with_FemaleBase()
    {
        var femaleBase = FemaleBaseMaps.Folder(Vam!);
        var cache = Path.Combine(Path.GetTempPath(), "vmtex-tests-genital-cache");
        var review = Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 } ? ReviewFolder() : null;
        var donor = new Dictionary<string, string> { [TextureSlots.Diffuse] = Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse) };
        var summary = new List<string>();
        foreach (var (label, torsoPath) in GenitalSets())
        {
            var name = $"genital-{label}_FemaleBase";
            var job = GenitalsTileJob.Create(TemplatePath!, new Dictionary<string, string> { [TextureSlots.Diffuse] = torsoPath }, donor, GenitalDonorKeys.FemaleBase, femaleBase, cache, name: name);
            job.Output = review is null ? _temp.File(name) : Path.Combine(review, name);
            var result = JobRunner.Run(job, _temp.Path);
            var reportText = File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(name + "_report_", StringComparison.Ordinal)).Path);
            Assert.DoesNotContain("NaN", reportText, StringComparison.Ordinal);
            var report = JsonNode.Parse(reportText)!;
            var tone = report["tone"]!;
            var line = $"{name}: ring skin dE {tone["ringSkinDeltaEBefore"]} -> {tone["ringSkinDeltaE"]}, graft edge dE {tone["edgeDeltaE"]?.ToJsonString() ?? "n/a"}, outer seam dE {tone["seamDeltaEBefore"]} -> {tone["seamDeltaE"]}, "
                + $"placeholder texels {tone["placeholderTexels"]}, ring islands from the donor {tone["replacedIslands"]}, gaps outside {tone["torsoGapTexelsOutside"]}";
            Assert.True((double)tone["ringSkinDeltaE"]! < 3, line);
            if ((long)tone["seamTexels"]! > 0)
                Assert.True((double)tone["seamDeltaE"]! < 1.5, line);

            var torso = ImageIO.Load(torsoPath).Image;
            var n = torso.Width;
            var masks = new GenitalMaskCache(cache).GetOrBuild(GenitalMaskSources.FromFiles(TemplatePath!, Path.Combine(femaleBase, FemaleBaseMaps.TorsoDiffuse), Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse)), n);
            var paint = GenitalTileBuilder.FindPlaceholders(torso, masks, GenitalTileOptions.Default);
            var tile = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(name + "_D_", StringComparison.Ordinal)).Path).Image;
            long notSkin = 0, differ = 0;
            for (var i = 0; i < torso.PixelCount; i++)
            {
                if (masks.Ring[i] <= 0.5f || masks.Inner[i] > 0.5f || masks.Opening[i] > 0f)
                    continue;
                if (!GenitalTileBuilder.IsTorsoSkin(ColorSpace.SrgbToLab(tile[0][i], tile[1][i], tile[2][i])))
                    notSkin++;
                if (!paint.Replaced[i] && (torso[0][i] != tile[0][i] || torso[1][i] != tile[1][i] || torso[2][i] != tile[2][i]))
                    differ++;
            }
            line += $", ring texels outside the zone not skin {notSkin}";
            output.WriteLine(line);
            summary.Add(line);
            // A stray texel or two is the torso's own paint; a placeholder block is tens of thousands at 4096.
            Assert.True(notSkin <= 2000.0 * n / GenitalMaskBuilder.ReferenceResolution * n / GenitalMaskBuilder.ReferenceResolution, line);
            Assert.Equal(0, differ);
            torso = null!;
            tile = null!;
            LargeImages.Collect();
        }
        if (review is not null)
            File.WriteAllLines(Path.Combine(review, "measurements-genital-sets.txt"), summary);
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-8c")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-8c")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "out", "review", "T11-8c")).FullName;
    }
}
