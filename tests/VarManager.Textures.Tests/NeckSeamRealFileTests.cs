using System.Diagnostics;
using System.Globalization;
using VarManager.Textures.Imaging;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T6-1 on the user's own files in samples/ (git-ignored): the Genesis 2 Female figure and UV set,
/// and every G2F-layout diffuse set there (VaM's reference skin and the converter's outputs). No
/// swapped look exists in samples/, so each test pair takes the face tile of one set and the torso
/// tile of the next: a face kept from one look on a body from another, the case body swap makes.
/// Skipped without samples/. With VM_REVIEW set it also writes the seam strips and neck close-ups
/// to out/review/T6-1/ (or VM_REVIEW_OUT/T6-1).
/// </summary>
public class NeckSeamRealFileTests(ITestOutputHelper output)
{
    private const int Resolution = 4096;

    /// <summary>The T6-1 acceptance bound: mean ΔE along the neck seam after leveling.</summary>
    private const double MaxMeanDeltaE = 1.5;

    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static UvMapSource Source() =>
        new(FindPath("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/."),
            FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/."));

    /// <summary>
    /// Every diffuse set in G2F layout under samples/: the reference skin (FaceD / TorsoD) and each
    /// converted folder (*_face_D / *_torso_D), in name order. Sets are named by number only.
    /// </summary>
    private static List<(string Face, string Torso)> DiffuseSets()
    {
        var sets = new List<(string, string)>();
        if (Samples.Find("Genesis2female/Diffuse", "FaceD.*") is { } face && Samples.Find("Genesis2female/Diffuse", "TorsoD.*") is { } torso)
            sets.Add((face, torso));
        var converted = Path.Combine(Samples.Root!, "converted");
        if (Directory.Exists(converted))
        {
            foreach (var dir in Directory.EnumerateDirectories(converted).Order(StringComparer.OrdinalIgnoreCase))
            {
                var f = Directory.EnumerateFiles(dir, "*_face_D.png").FirstOrDefault();
                var t = Directory.EnumerateFiles(dir, "*_torso_D.png").FirstOrDefault();
                if (f is not null && t is not null)
                    sets.Add((f, t));
            }
        }
        return sets;
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T6-1")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T6-1")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T6-1")).FullName;
    }

    [SamplesFact]
    public void SwappedFaceAndTorso_MeanDeltaEAlongTheNeck_IsUnder1Point5()
    {
        var sets = DiffuseSets();
        Assert.True(sets.Count >= 2, $"Need at least two G2F diffuse sets under samples/, found {sets.Count}.");
        var source = Source();
        var cache = Path.Combine(Path.GetTempPath(), "vmtex-cache-T6-1");
        var watch = Stopwatch.StartNew();
        var tiles = VamTileTable.Default;
        var faceMaps = new UvMapCache(cache).GetOrBuild(source, tiles["face"], Resolution);
        var torsoMaps = new UvMapCache(cache).GetOrBuild(source, tiles["torso"], Resolution);
        var table = new SeamTableCache(cache).GetOrBuild(source, tiles, Resolution);
        output.WriteLine($"UV maps and seam table: {watch.ElapsedMilliseconds} ms");
        var review = Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 } ? ReviewFolder() : null;
        if (review is not null)
            File.Delete(Path.Combine(review, "numbers.txt"));

        var failures = new List<string>();
        for (var p = 0; p < sets.Count; p++)
        {
            var faceSet = p;
            var torsoSet = (p + 1) % sets.Count;
            var label = $"face of set {faceSet + 1}, torso of set {torsoSet + 1}";
            var pair = new SeamMapPair(SeamMapKind.Diffuse, ImageIO.Load(sets[faceSet].Face).Image, ImageIO.Load(sets[torsoSet].Torso).Image);
            watch.Restart();
            var result = NeckSeamLeveler.Level(table, faceMaps, torsoMaps, [pair]);
            var before = result.MeanStep(SeamMapKind.Diffuse, after: false);
            var after = result.MeanStep(SeamMapKind.Diffuse, after: true);
            var beforeAll = result.MeanStep(SeamMapKind.Diffuse, after: false, measuredOnly: false);
            var afterAll = result.MeanStep(SeamMapKind.Diffuse, after: true, measuredOnly: false);
            output.WriteLine($"{label}: neck mean dE {before:0.00} -> {after:0.00}; all face|torso {beforeAll:0.00} -> {afterAll:0.00} "
                + $"({result.MeasuredSamples().Length} of {result.Samples.Length} samples on the neck, sigma {result.SmoothSigmaMm:0.00} mm, {watch.ElapsedMilliseconds} ms)");
            if (!(after < MaxMeanDeltaE))
                failures.Add($"{label}: {after:0.00}");

            if (review is not null)
            {
                var name = $"pair{p + 1}";
                ImageIO.SavePng(SeamStrip.Render(string.Create(CultureInfo.InvariantCulture, $"T6-1 neck seam strip, {label}: mean dE {before:0.00} -> {after:0.00}"), result, [pair]),
                    Path.Combine(review, $"{name}_strip.png"));
                ImageIO.SavePng(CloseUps($"T6-1 neck close-ups, {label}", result, pair), Path.Combine(review, $"{name}_closeups.png"));
                File.AppendAllText(Path.Combine(review, "numbers.txt"),
                    string.Create(CultureInfo.InvariantCulture, $"{name} ({label}): neck mean dE {before:0.00} -> {after:0.00}; all face|torso {beforeAll:0.00} -> {afterAll:0.00}{Environment.NewLine}"));
            }
        }
        Assert.True(failures.Count == 0, "Mean dE along the neck at or above 1.5 after leveling: " + string.Join("; ", failures));
    }

    /// <summary>Before, after and the change (ΔE heatmap, 0 to 10) around the neck seam on each tile.</summary>
    private static PlanarImage CloseUps(string title, NeckSeamResult result, SeamMapPair pair)
    {
        var sheet = new ReviewSheet(title, columns: 3, cellSize: 768);
        var map = result.Maps[0];
        foreach (var (side, before, after) in new[] { (result.Face, pair.Face, map.Face), (result.Torso, pair.Torso, map.Torso) })
        {
            var measured = result.MeasuredSamples();
            var margin = 160;
            int x0 = (int)measured.Min(k => side.X[k]) - margin, x1 = (int)measured.Max(k => side.X[k]) + margin;
            int y0 = (int)measured.Min(k => side.Y[k]) - margin, y1 = (int)measured.Max(k => side.Y[k]) + margin;
            var b = SheetImages.Crop(before, x0, y0, x1 - x0, y1 - y0);
            var a = SheetImages.Crop(after, x0, y0, x1 - x0, y1 - y0);
            sheet.Add($"{side.Tile} before", b);
            sheet.Add($"{side.Tile} after", a);
            sheet.Add($"{side.Tile} change (dE, 0 to 10)", Heatmap.Colorize(Heatmap.DeltaE(b, a), b.Width, b.Height, 10f));
        }
        return sheet.Render();
    }
}
