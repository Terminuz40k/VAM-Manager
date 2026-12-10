using System.Globalization;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T9-5 on the user's files in samples/ (git-ignored): the body-swap job in both directions on real
/// G2F-layout skins, at 2048. The palest and the darkest skin (by torso tone) are swapped both ways:
/// the face of one on the body of the other. Each run is checked loosely (the neck step goes down;
/// in the face direction the face's tone moves the way the bodies differ and the body maps stay as
/// they were). With VM_REVIEW set it writes, per run, an overview sheet (look, body set, result), neck
/// close-ups and the job's own seam strip to out/review/T9-5/ (or VM_REVIEW_OUT/T9-5). Skins are named
/// by number only.
/// </summary>
[Collection(LargeImages.Name)]
public class BodySwapReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<BodySwapReview>>
{
    private const int Size = 2048;

    private sealed record SkinSet(string Label, string Face, string Torso, string Limbs);

    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static List<SkinSet> Sets()
    {
        var found = new List<(string, string, string)>();
        if (Samples.Find("Genesis2female/Diffuse", "FaceD.*") is { } face && Samples.Find("Genesis2female/Diffuse", "TorsoD.*") is { } torso
            && Samples.Find("Genesis2female/Diffuse", "LimbsD.*") is { } limbs)
            found.Add((face, torso, limbs));
        var converted = Path.Combine(Samples.Root!, "converted");
        if (Directory.Exists(converted))
        {
            foreach (var dir in Directory.EnumerateDirectories(converted).Order(StringComparer.OrdinalIgnoreCase))
            {
                string? F(string tile) => Directory.EnumerateFiles(dir, $"*_{tile}_D.png").FirstOrDefault();
                if (F("face") is { } f && F("torso") is { } t && F("limbs") is { } l)
                    found.Add((f, t, l));
            }
        }
        return found.Select((s, i) => new SkinSet($"skin {i + 1}", s.Item1, s.Item2, s.Item3)).ToList();
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T9-5")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T9-5")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T9-5")).FullName;
    }

    /// <summary>Mean Lab of the texels that look like skin (L 30 to 95, chroma above 5).</summary>
    private static Lab SkinMean(PlanarImage image)
    {
        double l = 0, a = 0, b = 0;
        long n = 0;
        for (var i = 0; i < image.PixelCount; i += 7)
        {
            var v = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]);
            if (v.L is < 30 or > 95 || Math.Sqrt(v.A * v.A + v.B * v.B) <= 5)
                continue;
            l += v.L;
            a += v.A;
            b += v.B;
            n++;
        }
        return new Lab(l / n, a / n, b / n);
    }

    /// <summary>The tile at 2048 as an 8-bit PNG in <paramref name="folder"/> (inputs are only read).</summary>
    private static string At2048(string path, string folder, string name)
    {
        var target = Path.Combine(folder, name + ".png");
        if (File.Exists(target))
            return target;
        var image = ImageIO.Load(path).Image;
        if (image.Width != Size)
            image = SheetImages.Shrink(image, image.Width / Size);
        ImageIO.SavePng(image, target);
        return target;
    }

    [SamplesFact]
    public void Both_directions_on_the_palest_and_darkest_skins()
    {
        var sets = Sets();
        Assert.True(sets.Count >= 2, $"Need two G2F-layout skins with face, torso and limbs under samples/, found {sets.Count}.");
        var figure = FindPath("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/.");
        var uvSet = FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/.");
        var work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-T9-5")).FullName;
        var inputs = Directory.CreateDirectory(Path.Combine(work, "in")).FullName;
        var cache = Path.Combine(work, "cache");

        // Every set at 2048, and its torso tone, to pick the palest and the darkest.
        var files = sets.Select((s, i) => (Set: s,
            Face: At2048(s.Face, inputs, $"s{i + 1}_face"), Torso: At2048(s.Torso, inputs, $"s{i + 1}_torso"), Limbs: At2048(s.Limbs, inputs, $"s{i + 1}_limbs"))).ToList();
        var tones = files.Select(f => SkinMean(ImageIO.Load(f.Torso).Image)).ToList();
        var pale = Enumerable.Range(0, files.Count).MaxBy(i => tones[i].L);
        var dark = Enumerable.Range(0, files.Count).MinBy(i => tones[i].L);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"palest {files[pale].Set.Label} L {tones[pale].L:0.0}, darkest {files[dark].Set.Label} L {tones[dark].L:0.0}"));
        var review = Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 } ? ReviewFolder() : null;
        if (review is not null)
            File.Delete(Path.Combine(review, "numbers.txt"));

        var source = new UvMapSource(figure, uvSet);
        var table = new SeamTableCache(cache).GetOrBuild(source, VamTileTable.Default, Size);
        var failures = new List<string>();
        foreach (var (look, body) in new[] { (pale, dark), (dark, pale) })
        {
            foreach (var direction in new[] { BodySwapJob.DirectionBody, BodySwapJob.DirectionFace })
            {
                var l = files[look];
                var b = files[body];
                var label = $"face of {l.Set.Label} on the body of {b.Set.Label}, direction {direction}";
                var job = new JobFile
                {
                    Type = BodySwapJob.TypeName,
                    Inputs = [figure, uvSet, l.Torso, l.Limbs, b.Torso, b.Limbs, l.Face],
                    Output = Path.Combine(work, "out", $"{look + 1}-{body + 1}-{direction}"),
                    Seed = 1,
                };
                job.Parameters["tiles"] = "torso,limbs";
                job.Parameters["direction"] = direction;
                job.Parameters["strip"] = true;
                job.Parameters["cache"] = cache;
                var result = JobRunner.Run(job, work);
                JsonNode Report(string prefix) => JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix, StringComparison.Ordinal)).Path))!;
                string File_(string tile) => Path.Combine(job.Output, Report("body-swap_report_")["maps"]![tile]!["diffuse"]!["output"]?.GetValue<string>() ?? "");
                var seam = Report("neck-seam_report_")["maps"]!["diffuse"]!;
                var tone = Report("tone-report_");
                double stepBefore = seam["meanStepBefore"]!.GetValue<double>(), stepAfter = seam["meanStepAfter"]!.GetValue<double>();
                var faceOut = ImageIO.Load(File_("face")).Image;
                var torsoOut = ImageIO.Load(File_("torso")).Image;
                var lookFace = ImageIO.Load(l.Face).Image;
                var bodyTorso = ImageIO.Load(b.Torso).Image;
                var faceMoved = ColorSpace.DeltaE76(SkinMean(lookFace), SkinMean(faceOut));
                var torsoMoved = ColorSpace.DeltaE76(SkinMean(bodyTorso), SkinMean(torsoOut));
                var line = string.Create(CultureInfo.InvariantCulture,
                    $"{label}: bodies dE {tone["meanDeltaE"]!["newToOriginal"]}, neck step (the toned maps, before the seam step) {stepBefore:0.00} -> {stepAfter:0.00}, " +
                    $"face moved {faceMoved:0.00}, torso moved {torsoMoved:0.00}");
                output.WriteLine(line);
                if (!(stepAfter < 1.5))
                    failures.Add($"{label}: neck {stepAfter:0.00}");
                if (direction == BodySwapJob.DirectionFace && !(torsoMoved < 0.05))
                    failures.Add($"{label}: the torso moved {torsoMoved:0.00}");
                if (direction == BodySwapJob.DirectionBody && !(faceMoved < 3))
                    failures.Add($"{label}: the face moved {faceMoved:0.00}");

                if (review is null)
                    continue;
                var name = $"{look + 1}on{body + 1}_{direction}";
                var limbsOut = ImageIO.Load(direction == BodySwapJob.DirectionBody ? File_("limbs") : b.Limbs).Image;
                var lookTorso = ImageIO.Load(l.Torso).Image;
                var sheet = new ReviewSheet($"T9-5 body swap, {label}", columns: 4, cellSize: 512)
                    .Add("look face (kept)", lookFace).Add("look torso (replaced)", lookTorso).Add("body set torso", bodyTorso).Add("body set limbs", ImageIO.Load(b.Limbs).Image)
                    .Add("result face", faceOut).Add("result torso", torsoOut).Add("result limbs", limbsOut)
                    .Add("face change (dE, 0 to 20)", Heatmap.Colorize(Heatmap.DeltaE(lookFace, faceOut), Size, Size, 20f));
                ImageIO.SavePng(sheet.Render(), Path.Combine(review, $"{name}_overview.png"));
                ImageIO.SavePng(NeckCloseUps($"T9-5 neck, {label}", table, lookFace, faceOut, bodyTorso, torsoOut), Path.Combine(review, $"{name}_neck.png"));
                File.Copy(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("neck-seam_strip_", StringComparison.Ordinal)).Path,
                    Path.Combine(review, $"{name}_strip.png"), overwrite: true);
                File.AppendAllLines(Path.Combine(review, "numbers.txt"), [line]);
            }
        }
        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    /// <summary>
    /// The neck on each tile: the look's face and the body set's torso as given, and as the run left
    /// them, cropped round the front neck seam's samples.
    /// </summary>
    private static PlanarImage NeckCloseUps(string title, SeamTable table, PlanarImage faceBefore, PlanarImage faceAfter, PlanarImage torsoBefore, PlanarImage torsoAfter)
    {
        var seam = table.Seams.Where(s => s.Name == "face|torso" && s.Part == "neck").OrderBy(s => s.Id).First();
        var ks = table.SamplesOf(seam).ToList();
        var faceTile = table.TileIndex("face");
        var sheet = new ReviewSheet(title + $" ({seam.Label})", columns: 4, cellSize: 640);
        foreach (var (tileName, before, after) in new[] { ("face", faceBefore, faceAfter), ("torso", torsoBefore, torsoAfter) })
        {
            var onFace = tileName == "face";
            var points = ks.Select(k => table.TileA[k] == faceTile == onFace
                ? (table.UvA[2 * k], table.UvA[2 * k + 1])
                : (table.UvB[2 * k], table.UvB[2 * k + 1])).ToList();
            var margin = 90;
            int x0 = Math.Max(0, (int)(points.Min(p => p.Item1) * Size) - margin), x1 = Math.Min(Size, (int)(points.Max(p => p.Item1) * Size) + margin);
            int y0 = Math.Max(0, (int)((1 - points.Max(p => p.Item2)) * Size) - margin), y1 = Math.Min(Size, (int)((1 - points.Min(p => p.Item2)) * Size) + margin);
            sheet.Add($"{tileName} before", SheetImages.Crop(before, x0, y0, x1 - x0, y1 - y0));
            sheet.Add($"{tileName} after", SheetImages.Crop(after, x0, y0, x1 - x0, y1 - y0));
        }
        return sheet.Render();
    }
}
