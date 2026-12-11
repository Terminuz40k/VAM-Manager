using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;
using Xunit.Abstractions;
using static System.FormattableString;

namespace VarManager.Textures.Tests;

/// <summary>
/// T7-7 on real skins: the clean job's spot detection at the Cleanup tab's calm default against every
/// spot detection finds. The user's 4096 torso diffuse (VM_PUBIC_CLEAN_SAMPLE, a file; or
/// VM_PUBIC_CLEAN_FOLDER, a folder whose first PNG without <c>_clean_</c> in its name is the original;
/// or the first PNG in <c>samples/pubic-clean/</c>; never in git) gave 460 spots in 0.9.11, nearly all skin grain; the
/// default must give a short list. With VM_REVIEW set, sheets of the spots at the default and of those
/// a higher sensitivity adds go to out/review/T7-7/ (or VM_REVIEW_OUT/T7-7), for the user's sample and
/// the sample skins in samples/. Labels are neutral; no file names.
/// </summary>
[Collection(LargeImages.Name)]
public class SpotSensitivityRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<SpotSensitivityRealFileTests>>
{
    /// <summary>The higher sensitivity the review sheets compare with.</summary>
    private const double Higher = 0.6;

    private static string? UserSample()
    {
        if (Environment.GetEnvironmentVariable("VM_PUBIC_CLEAN_SAMPLE") is { Length: > 0 } configured)
            return File.Exists(configured) ? configured : null;
        if (Environment.GetEnvironmentVariable("VM_PUBIC_CLEAN_FOLDER") is { Length: > 0 } folder)
        {
            return Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.png").Where(p => !Path.GetFileName(p).Contains("_clean_", StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault()
                : null;
        }
        return Samples.Find("pubic-clean", "*.png");
    }

    private const string FigureFile = "Genesis 2/Female/Genesis2Female.dsf";

    private const string UvSetFile = "Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf";

    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    public sealed class UserSampleFactAttribute : FactAttribute
    {
        public UserSampleFactAttribute()
        {
            if (Samples.Root is null)
                Skip = "samples/ not found (set VM_SAMPLES to point at it).";
            else if (FindPath(FigureFile) is null || FindPath(UvSetFile) is null)
                Skip = "the G2F figure or Base Female UV set .dsf is not under samples/.";
            else if (UserSample() is null)
                Skip = "no torso sample (set VM_PUBIC_CLEAN_SAMPLE or VM_PUBIC_CLEAN_FOLDER, or put the torso diffuse in samples/pubic-clean/).";
        }
    }

    private sealed record Run(JsonObject Record, List<JsonNode> Spots, string Overlay);

    private static Run Detect(TempDir temp, string name, string diffuse, string tile, double? sensitivity, string cache)
    {
        var figure = FindPath(FigureFile) ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/.");
        var uv = FindPath(UvSetFile) ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/.");
        var job = new JobFile { Type = CleanJob.TypeName, Output = temp.File(name), Inputs = [figure, uv, diffuse], Seed = 0 };
        job.Parameters["roles"] = "diffuse";
        job.Parameters["tile"] = tile;
        job.Parameters["detect"] = "blemish";
        job.Parameters["detectOnly"] = true;
        job.Parameters["cache"] = cache;
        if (sensitivity is { } s)
            job.Parameters["sensitivity"] = s;
        var result = JobRunner.Run(job, temp.Path);
        string Output(string prefix) => result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix, StringComparison.Ordinal)).Path;
        var record = JsonNode.Parse(File.ReadAllText(Output($"{tile}_clean_candidates_")))!.AsObject();
        return new Run(record, record["candidates"]!.AsArray().Select(c => c!).Where(c => c["task"]!.GetValue<string>() == "blemish").ToList(), Output($"{tile}_clean_overlay_"));
    }

    [UserSampleFact]
    public void The_default_finds_a_short_list_on_the_users_torso()
    {
        using var temp = new TempDir();
        var cache = Directory.CreateDirectory(temp.File("cache")).FullName;
        var diffuse = UserSample()!;
        var all = Detect(temp, "all", diffuse, "torso", null, cache);
        var calm = Detect(temp, "calm", diffuse, "torso", SpotStrength.DefaultSensitivity, cache);
        var higher = Detect(temp, "higher", diffuse, "torso", Higher, cache);
        output.WriteLine(Invariant($"every spot found {all.Spots.Count}; at {Higher} {higher.Spots.Count}; at the default {calm.Spots.Count}"));
        output.WriteLine(calm.Record["sensitivity"]!.ToJsonString());
        Assert.True(calm.Spots.Count <= 40, $"{calm.Spots.Count} spots at the default: tens at most");
        Assert.True(calm.Spots.Count * 10 <= all.Spots.Count, $"the default keeps {calm.Spots.Count} of {all.Spots.Count}");
        Assert.True(higher.Spots.Count > calm.Spots.Count);
        Assert.True(higher.Spots.Count < all.Spots.Count);
    }

    [ReviewFact(NeedsSamples = true)]
    public void Write_sensitivity_sheets()
    {
        if (FindPath(FigureFile) is null || FindPath(UvSetFile) is null)
        {
            output.WriteLine("The G2F figure or Base Female UV set .dsf is not under samples/: no sheets written.");
            return;
        }
        var outDir = ReviewFolder();
        using var temp = new TempDir();
        var cache = Directory.CreateDirectory(temp.File("cache")).FullName;
        var notes = new List<string>
        {
            Invariant($"T7-7 spot detection: the calm default (sensitivity {SpotStrength.DefaultSensitivity}) against {Higher} and every spot found (no sensitivity, as before T7-7)."),
            "Per skin and tile: <label>_<tile>_default.png (each spot kept at the default, 64 texels round it, 4x), <label>_<tile>_added.png (the spots",
            Invariant($"{Higher} adds), <label>_<tile>_overview.png (the default's overlay, shrunk)."),
            "",
        };
        var skins = new List<(string Label, string Tile, string Path)>();
        if (UserSample() is { } user)
            skins.Add(("user-sample", "torso", user));
        if (Samples.Find(Path.Combine("Genesis2female", "Diffuse"), "TorsoD.jpg") is not null)
        {
            foreach (var tile in new[] { "face", "torso", "limbs" })
                skins.Add(("g2f-reference", tile, Samples.Find(Path.Combine("Genesis2female", "Diffuse"), char.ToUpperInvariant(tile[0]) + tile[1..] + "D.jpg")!));
        }
        foreach (var (label, pattern) in new[] { ("converted-g3", "G3_*"), ("converted-v4", "V4_*") })
        {
            var folder = Samples.Root is { } root && Directory.Exists(Path.Combine(root, "converted"))
                ? Directory.EnumerateDirectories(Path.Combine(root, "converted"), pattern).FirstOrDefault()
                : null;
            if (folder is null)
                continue;
            foreach (var tile in new[] { "torso", "limbs" })
            {
                if (Directory.EnumerateFiles(folder).Where(f => Path.GetFileName(f).Contains($"_{tile}_", StringComparison.OrdinalIgnoreCase)).Order().FirstOrDefault() is { } file)
                    skins.Add((label, tile, file));
            }
        }

        foreach (var (label, tile, path) in skins)
        {
            var all = Detect(temp, $"{label}-{tile}-all", path, tile, null, cache);
            var calm = Detect(temp, $"{label}-{tile}-calm", path, tile, SpotStrength.DefaultSensitivity, cache);
            var higher = Detect(temp, $"{label}-{tile}-higher", path, tile, Higher, cache);
            var image = ImageIO.Load(path).Image;
            var calmIds = calm.Spots.Select(Id).ToHashSet();
            var added = higher.Spots.Where(c => !calmIds.Contains(Id(c))).ToList();
            Sheet($"{label} {tile}: the {calm.Spots.Count} spots kept at the default (of {all.Spots.Count} found)", image, calm.Spots)
                .Save(Path.Combine(outDir, $"{label}_{tile}_default.png"));
            Sheet(Invariant($"{label} {tile}: the {added.Count} spots sensitivity {Higher} adds"), image, added.Take(64).ToList())
                .Save(Path.Combine(outDir, $"{label}_{tile}_added.png"));
            ImageIO.SavePng(SheetImages.Fit(ImageIO.Load(calm.Overlay).Image, 2048, 2048), Path.Combine(outDir, $"{label}_{tile}_overview.png"));
            var s = calm.Record["sensitivity"]!;
            var line = Invariant($"{label} {tile}: found {all.Spots.Count}; at {Higher} {higher.Spots.Count}; at the default {calm.Spots.Count} ")
                + $"(left out: {s["faint"]} faint, {s["onFeatures"]} on feature folds)";
            notes.Add(line);
            output.WriteLine(line);
        }
        File.WriteAllLines(Path.Combine(outDir, "notes.txt"), notes);
    }

    private static string Id(JsonNode c) => c["id"]!.GetValue<string>();

    private sealed class SavedSheet(PlanarImage image)
    {
        public void Save(string path) => ImageIO.SavePng(image, path);
    }

    /// <summary>A crop round each spot (64 texels at 4096, scaled with the tile), enlarged, with its outline and strength.</summary>
    private static SavedSheet Sheet(string title, PlanarImage image, List<JsonNode> spots)
    {
        var sheet = new ReviewSheet(title, 8, 192);
        var w = image.Width;
        var half = Math.Max(16, 32 * w / 4096);
        foreach (var c in spots.OrderByDescending(c => c["strength"]?.GetValue<double>() ?? 0))
        {
            int cx = (int)c["x"]!.GetValue<double>(), cy = (int)c["y"]!.GetValue<double>();
            int x0 = Math.Clamp(cx - half, 0, w - 2 * half), y0 = Math.Clamp(cy - half, 0, image.Height - 2 * half);
            var crop = SheetImages.ToRgb(SheetImages.Crop(image, x0, y0, 2 * half, 2 * half));
            var r = Math.Max(3, c["radiusPx"]!.GetValue<double>() * 1.4 + 2);
            for (var a = 0; a < 360; a++)
            {
                var px = (int)Math.Round(cx - x0 + 0.5 + r * Math.Cos(a * Math.PI / 180));
                var py = (int)Math.Round(cy - y0 + 0.5 + r * Math.Sin(a * Math.PI / 180));
                if (px < 0 || py < 0 || px >= 2 * half || py >= 2 * half)
                    continue;
                var i = py * 2 * half + px;
                crop[0][i] = 1f;
                crop[1][i] = 0.85f;
                crop[2][i] = 0f;
            }
            sheet.Add(Invariant($"{Id(c)[^5..]} {c["strength"]?.GetValue<double>():0.0}"), SheetImages.Enlarge(crop, 192 / (2 * half)));
        }
        if (sheet.Count == 0)
            sheet.AddEmpty("none");
        return new SavedSheet(sheet.Render());
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T7-7")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T7-7")).FullName;
        }
        throw new InvalidOperationException("repo root not found");
    }
}
