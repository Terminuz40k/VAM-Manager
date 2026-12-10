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
/// Skipped without samples/. The check runs on the tiles shrunk to 2048 (VM-250: at 4096 the class
/// alone took over 6 GB). With VM_REVIEW set it runs at the full 4096 and also writes the seam strips
/// and neck close-ups to out/review/T6-1/ (or VM_REVIEW_OUT/T6-1).
/// </summary>
[Collection(LargeImages.Name)]
public class NeckSeamRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<NeckSeamRealFileTests>>
{
    private static readonly bool Review = Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 };

    /// <summary>The tile size the check runs at: the full 4096 for the review sheets, otherwise 2048.</summary>
    private static readonly int Resolution = Review ? 4096 : 2048;

    /// <summary>A sample diffuse at <see cref="Resolution"/>, quantized to 8 bit as a PNG of that size would be.</summary>
    private static PlanarImage Load(string path)
    {
        var image = ImageIO.Load(path).Image;
        if (image.Width == Resolution)
            return image;
        var small = SheetImages.Shrink(image, image.Width / Resolution);
        foreach (var plane in small.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        }
        return small;
    }

    /// <summary>The T6-1 acceptance bound: mean ΔE along the neck seam after leveling.</summary>
    private const double MaxMeanDeltaE = 1.5;

    /// <summary>The most the leveling may worsen another seam within its reach (mean ΔE, partner texels).</summary>
    private const double MaxAddedOnOtherSeams = 0.5;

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
    public void SwappedFaceAndTorso_NeckUnder1Point5_OtherSeamsNoWorse()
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
        var review = Review ? ReviewFolder() : null;
        if (review is not null)
            File.Delete(Path.Combine(review, "numbers.txt"));

        var failures = new List<string>();
        for (var p = 0; p < sets.Count; p++)
        {
            var faceSet = p;
            var torsoSet = (p + 1) % sets.Count;
            var label = $"face of set {faceSet + 1}, torso of set {torsoSet + 1}";
            var pair = new SeamMapPair(SeamMapKind.Diffuse, Load(sets[faceSet].Face), Load(sets[torsoSet].Torso));
            watch.Restart();
            var result = NeckSeamLeveler.Level(table, faceMaps, torsoMaps, [pair]);
            var elapsed = watch.ElapsedMilliseconds;
            // The step from the texels on both sides (SeamCheck): 4 texels deep, and the partner texels alone.
            var before = result.MeanStep(SeamMapKind.Diffuse, after: false);
            var after = result.MeanStep(SeamMapKind.Diffuse, after: true);
            var map = result.Maps[0];
            var before1 = SeamCheck.Mean(SeamCheck.DeltaE(result.Face.Placement, pair.Face, result.Torso.Placement, pair.Torso, 1), result.Measured);
            var after1 = SeamCheck.Mean(SeamCheck.DeltaE(result.Face.Placement, map.Face, result.Torso.Placement, map.Torso, 1), result.Measured);
            var others = NeckSeamLeveler.OtherSeams(result, pair);
            var line = string.Create(CultureInfo.InvariantCulture,
                $"{label}: neck mean dE (4 texels) {before:0.00} -> {after:0.00}; (1 texel) {before1:0.00} -> {after1:0.00}; "
                + $"all face|torso {result.MeanStep(SeamMapKind.Diffuse, false, false):0.00} -> {result.MeanStep(SeamMapKind.Diffuse, true, false):0.00} ({elapsed} ms)");
            output.WriteLine(line);
            var otherLines = others.Select(o => string.Create(CultureInfo.InvariantCulture,
                $"    {o.Label}: {o.Samples} samples within reach, 1-texel dE {o.MeanBefore:0.00} -> {o.MeanAfter:0.00} (added {o.MeanAdded:+0.00;-0.00;0.00}, max per sample {o.MaxAdded:0.00})")).ToList();
            foreach (var o in otherLines)
                output.WriteLine(o);
            if (!(after < MaxMeanDeltaE) || !(after1 < MaxMeanDeltaE))
                failures.Add($"{label}: neck {after:0.00} / {after1:0.00}");
            foreach (var o in others.Where(o => !(o.MeanAdded < MaxAddedOnOtherSeams)))
                failures.Add($"{label}: {o.Label} got worse by {o.MeanAdded:0.00}");

            if (review is not null)
            {
                var name = $"pair{p + 1}";
                ImageIO.SavePng(SeamStrip.Render(string.Create(CultureInfo.InvariantCulture, $"T6-1 neck seam strip, {label}: mean dE {before:0.00} -> {after:0.00}"), result, [pair]),
                    Path.Combine(review, $"{name}_strip.png"));
                ImageIO.SavePng(CloseUps($"T6-1 neck close-ups, {label}", result, pair, "neck", 160), Path.Combine(review, $"{name}_closeups.png"));
                ImageIO.SavePng(CloseUps($"T6-1 ear and back of the head (UV cuts inside the torso tile), {label}", result, pair, "ear", 220),
                    Path.Combine(review, $"{name}_ear.png"));
                ImageIO.SavePng(CloseUps($"T6-1 hairline (scalp and neck cuts), {label}", result, pair, "hairline", 220),
                    Path.Combine(review, $"{name}_hairline.png"));
                File.AppendAllLines(Path.Combine(review, "numbers.txt"), [$"{name} " + line, .. otherLines]);
            }
        }
        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    /// <summary>
    /// Before, after and the change (ΔE heatmap, 0 to 10) on each tile around the first seam with the
    /// given part (neck, ear, hairline).
    /// </summary>
    private static PlanarImage CloseUps(string title, NeckSeamResult result, SeamMapPair pair, string part, int margin)
    {
        var table = result.Table;
        var seam = table.Seams.Where(s => s.Name == NeckSeamOptions.SeamName && s.Part == part).OrderBy(s => s.Id).First();
        var index = result.Samples.Select((sample, k) => (sample, k)).ToDictionary(t => t.sample, t => t.k);
        var ks = table.SamplesOf(seam).Select(i => index[i]).ToList();
        var sheet = new ReviewSheet(title + $" ({seam.Label})", columns: 3, cellSize: 768);
        var map = result.Maps[0];
        foreach (var (side, before, after) in new[] { (result.Face.Placement, pair.Face, map.Face), (result.Torso.Placement, pair.Torso, map.Torso) })
        {
            int x0 = (int)ks.Min(k => side.X[k]) - margin, x1 = (int)ks.Max(k => side.X[k]) + margin;
            int y0 = (int)ks.Min(k => side.Y[k]) - margin, y1 = (int)ks.Max(k => side.Y[k]) + margin;
            var b = SheetImages.Crop(before, x0, y0, x1 - x0, y1 - y0);
            var a = SheetImages.Crop(after, x0, y0, x1 - x0, y1 - y0);
            sheet.Add($"{side.Tile} before", b);
            sheet.Add($"{side.Tile} after", a);
            sheet.Add($"{side.Tile} change (dE, 0 to 10)", Heatmap.Colorize(Heatmap.DeltaE(b, a), b.Width, b.Height, 10f));
        }
        return sheet.Render();
    }
}
