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
/// A fact that needs one sample pair folder under samples/ (a pale look and a darker skin set):
/// skipped, not failed, when the folder or its tiles are absent.
/// </summary>
internal sealed class ChromaSampleFactAttribute : FactAttribute
{
    public ChromaSampleFactAttribute(string name)
    {
        if (Samples.Root is null)
            Skip = "samples/ not found (set VM_SAMPLES to point at it).";
        else if (ToneChromaRealSamples.Find(name) is null)
            Skip = $"samples/ has no complete {name} pair (a pale look and a darker skin set).";
    }
}

/// <summary>
/// T5-5 on the user's sample pairs in samples/ (git-ignored): a pale look and a darker skin set, the
/// case where the per-channel offsets of the T5-1 transfer turned the less saturated parts (hands,
/// knees) grey. Each pair is run through body-swap at 2048 with the old default (abTransfer separate)
/// and the new one (no abTransfer: chroma), and the chroma default is checked on the torso and limbs
/// (the genitals tile has no UV data yet, so it is only looked at):
/// <list type="bullet">
/// <item>the result's mean Lab is within ΔE 2 of the original's (each over its own skin mask, with
/// the outlier cut of <see cref="ToneMatchTwoSkins"/>);</item>
/// <item>the hands (UV surface Hands) keep at least 90% of the original's hand chroma, over a skin mask
/// without the outlier cut (so grey patches can't be cut away). Measured against the original's hands,
/// not its body: a look's hands are often less saturated than its body (about 88% on the first pair),
/// so "90% of the body" would ask for hands more saturated than the look's own;</item>
/// <item>no skin texel drops below the original's chroma P1: at most <see cref="MaxShareBelowP1"/> of the
/// result's skin texels lie below the original's 1st chroma percentile (the original itself has 1% there
/// by definition; the tolerance allows the new set's own fine noise), over the same mask.</item>
/// </list>
/// With VM_REVIEW set it writes sheets to out/review/T5-5/&lt;pair&gt; (or VM_REVIEW_OUT/T5-5/&lt;pair&gt;):
/// whole tiles and close-ups of the hands, a knee, the belly, the collarbone, the neck on both tiles and
/// the torso|genitals area. Pairs are named by their folder only; no skin is named.
/// </summary>
[Collection(LargeImages.Name)]
public class ToneChromaRealSamples(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<ToneChromaRealSamples>>
{
    private const int Size = 2048;

    /// <summary>The share of skin texels allowed below the original's chroma P1 (it has 1% there itself).</summary>
    public const double MaxShareBelowP1 = 0.02;

    public const double MinHandShare = 0.9, MaxMeanDeltaE = 2;

    private sealed record Pair(string Name, string Original, string New, bool Genitals);

    private static readonly Pair[] Pairs =
    [
        new("PaleLook", "Original", "new-set", false),
        new("PaleLook2", "Pale", "new-set", true),
    ];

    /// <summary>The tile files of a pair (original and new set, face last), or null when any is missing.</summary>
    internal static (string[] Original, string[] New, string[] Tiles)? Find(string name)
    {
        if (Samples.Root is not { } root || Pairs.FirstOrDefault(p => p.Name == name) is not { } pair)
            return null;
        string[] tiles = pair.Genitals ? ["torso", "limbs", "genitals", "face"] : ["torso", "limbs", "face"];
        string? File(string folder, string tile)
        {
            var dir = Path.Combine(root, pair.Name, folder);
            return Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir).Where(f => Path.GetFileNameWithoutExtension(f).Equals(tile + "_d", StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault()
                : null;
        }
        var o = tiles.Select(t => File(pair.Original, t)).ToArray();
        var n = tiles.Select(t => File(pair.New, t)).ToArray();
        if (o.Any(f => f is null) || n.Take(tiles.Length - 1).Any(f => f is null))
            return null;
        return (o.Select(f => f!).ToArray(), n.Select(f => f ?? "").ToArray(), tiles);
    }

    [ChromaSampleFact("PaleLook")]
    public void Chroma_default_keeps_the_hands_coloured_on_the_first_pair() => Check("PaleLook");

    [ChromaSampleFact("PaleLook2")]
    public void Chroma_default_keeps_the_hands_coloured_on_the_second_pair() => Check("PaleLook2");

    private sealed record Variant(string Label, (string Name, JsonNode Value)[] Parameters);

    private sealed record Measure(double[] Mean, double MeanChroma, double HandChroma, double P1, double ShareBelow, double[] HandLab);

    private void Check(string name)
    {
        var pair = Pairs.Single(p => p.Name == name);
        var (originalFiles, newFiles, tiles) = Find(name)!.Value;
        using var temp = new TempDir();
        var (figure, uvSet) = ToneMatchReview.Dsf();
        var source = new UvMapSource(figure, uvSet);
        var maps = new[] { "torso", "limbs" }.Select(t => UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[t], Size)).ToArray();

        // Inputs at 2048, 8-bit PNG: the original's body tiles and face, the new set's body tiles.
        var bodyTiles = tiles.Take(tiles.Length - 1).ToArray();
        var original = new Dictionary<string, PlanarImage>();
        var incoming = new Dictionary<string, PlanarImage>();
        var originalPngs = new List<string>();
        var newPngs = new List<string>();
        Directory.CreateDirectory(temp.File("in"));
        for (var k = 0; k < tiles.Length; k++)
        {
            original[tiles[k]] = Load(originalFiles[k]);
            var o = temp.File(Path.Combine("in", $"O_{tiles[k]}D.png"));
            ImageIO.SavePng(original[tiles[k]], o);
            originalPngs.Add(o);
            if (k < bodyTiles.Length)
            {
                incoming[tiles[k]] = Load(newFiles[k]);
                var n = temp.File(Path.Combine("in", $"N_{tiles[k]}D.png"));
                ImageIO.SavePng(incoming[tiles[k]], n);
                newPngs.Add(n);
            }
        }

        var variants = new List<Variant>
        {
            new("separate (old default)", [("abTransfer", "separate")]),
            new("chroma (new default)", []),
        };
        if (pair.Genitals)
            variants.Add(new("spatial, chroma", [("mode", "spatial")]));
        var results = new List<(Variant Variant, Dictionary<string, PlanarImage> Maps, Measure M, double NeckAfter)>();
        var measureO = MeasureSet([original["torso"], original["limbs"]], maps, null);
        output.WriteLine($"{name} original: {Describe(measureO)}");
        output.WriteLine($"{name} new set: {Describe(MeasureSet([incoming["torso"], incoming["limbs"]], maps, measureO.P1))}");
        for (var v = 0; v < variants.Count; v++)
        {
            var job = new JobFile
            {
                Type = BodySwapJob.TypeName,
                Output = temp.File($"out{v}"),
                Inputs = [figure, uvSet, .. originalPngs.Take(bodyTiles.Length), .. newPngs, originalPngs[^1]],
                Seed = 1,
            };
            job.Parameters["tiles"] = string.Join(",", bodyTiles);
            foreach (var (key, value) in variants[v].Parameters)
                job.Parameters[key] = value;
            var run = JobRunner.Run(job, temp.Path);
            var report = JsonNode.Parse(File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("body-swap_report_")).Path))!;
            var written = new Dictionary<string, PlanarImage>();
            foreach (var tile in tiles)
            {
                var file = report["maps"]![tile]!["diffuse"]!["output"]!.GetValue<string>();
                written[tile] = ImageIO.Load(Path.Combine(job.Output, file)).Image;
            }
            var neck = JsonNode.Parse(File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("neck-seam_report_")).Path))!;
            var neckAfter = neck["maps"]!["diffuse"]!["meanStepAfter"]!.GetValue<double>();
            var tone = JsonNode.Parse(File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
            var seams = string.Join("; ", tone["seamCheck"]!["seams"]!.AsArray().Where(s => s!["meanAfter"] is not null)
                .Select(s => Invariant($"{s!["name"]} {s["meanBefore"]!.GetValue<double>():0.00} -> {s["meanAfter"]!.GetValue<double>():0.00} passed {s["passed"]}")));
            var m = MeasureSet([written["torso"], written["limbs"]], maps, measureO.P1);
            var dE = ColorSpace.DeltaE76(new Lab(m.Mean[0], m.Mean[1], m.Mean[2]), new Lab(measureO.Mean[0], measureO.Mean[1], measureO.Mean[2]));
            output.WriteLine($"{name} {variants[v].Label}: {Describe(m)}; mean dE to the original {dE:0.00}; hands/body chroma {m.HandChroma / m.MeanChroma:P1}, hands/original hands {m.HandChroma / measureO.HandChroma:P1}; " +
                $"neck seam step after {neckAfter:0.00}; seam check {seams}; chroma {tone["chroma"]?.ToJsonString() ?? "-"}");
            Assert.True(tone["seamCheck"]!["passed"]!.GetValue<bool>(), $"{variants[v].Label}: the torso|limbs seam check failed");
            results.Add((variants[v], written, m, neckAfter));
            if (variants[v].Parameters.Length == 0)
            {
                Assert.True(dE < MaxMeanDeltaE, $"{name}: mean dE to the original is {dE:0.00}");
                Assert.True(m.HandChroma >= MinHandShare * measureO.HandChroma, $"{name}: the hands keep {m.HandChroma / measureO.HandChroma:P1} of the original's hand chroma");
                Assert.True(m.ShareBelow <= MaxShareBelowP1, $"{name}: {m.ShareBelow:P2} of the skin is below the original's chroma P1 {measureO.P1:0.00}");
            }
        }

        if (Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 })
            WriteSheets(name, tiles, original, incoming, results, measureO);
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static PlanarImage Load(string path)
    {
        var image = ImageIO.Load(path).Image;
        image = PlanarImage.FromPlanes(image.Width, image.Height, image[0], image[1], image[2]);
        if (image.Width > Size)
            image = SheetImages.Shrink(image, image.Width / Size);
        foreach (var plane in image.Planes)
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        return image;
    }

    private static string Describe(Measure m) =>
        Invariant($"mean Lab ({m.Mean[0]:0.00}, {m.Mean[1]:0.00}, {m.Mean[2]:0.00}), mean chroma {m.MeanChroma:0.00}, hands chroma {m.HandChroma:0.00} ") +
        Invariant($"(hands Lab {m.HandLab[0]:0.0}, {m.HandLab[1]:0.0}, {m.HandLab[2]:0.0}), chroma P1 {m.P1:0.00}, below the original's P1 {m.ShareBelow:P2}");

    /// <summary>
    /// The torso and limbs measured: the mean Lab over the outlier-cut skin mask; mean chroma, hand chroma
    /// and the chroma P1 over the plain skin mask (eroded islands minus the nails, no outlier cut).
    /// </summary>
    private static Measure MeasureSet(PlanarImage[] tiles, UvTileMaps[] maps, double? p1Of)
    {
        double l = 0, a = 0, b = 0;
        long counted = 0;
        var chroma = new List<float>();
        double hands = 0;
        var handLab = new double[3];
        long handCount = 0;
        for (var k = 0; k < tiles.Length; k++)
        {
            var labImage = ColorSpace.SrgbToLab(tiles[k]);
            var lab = new[] { labImage[0], labImage[1], labImage[2] };
            var mask = ToneMatchTwoSkins.SkinMask(maps[k], lab);
            var plain = PlainMask(maps[k]);
            var hand = Array.FindIndex(maps[k].SurfaceNames, s => s.Equals("Hands", StringComparison.OrdinalIgnoreCase));
            for (var i = 0; i < mask.Length; i++)
            {
                if (mask[i])
                {
                    l += lab[0][i];
                    a += lab[1][i];
                    b += lab[2][i];
                    counted++;
                }
                if (!plain[i])
                    continue;
                var c = MathF.Sqrt(lab[1][i] * lab[1][i] + lab[2][i] * lab[2][i]);
                chroma.Add(c);
                if (hand >= 0 && maps[k].Surface[i] == hand)
                {
                    hands += c;
                    for (var ch = 0; ch < 3; ch++)
                        handLab[ch] += lab[ch][i];
                    handCount++;
                }
            }
        }
        var values = chroma.ToArray();
        Array.Sort(values);
        var p1 = values[(int)Math.Round(0.01 * (values.Length - 1))];
        var threshold = p1Of ?? p1;
        var below = values.Count(v => v < threshold) / (double)values.Length;
        return new Measure([l / counted, a / counted, b / counted], values.Average(v => (double)v), hands / handCount, p1, below,
            handLab.Select(v => v / handCount).ToArray());
    }

    /// <summary>Island texels at least 3 px × s from the gutter and 8 px × s from a nail (no outlier cut).</summary>
    private static bool[] PlainMask(UvTileMaps maps)
    {
        int n = maps.Resolution;
        var gutter = new bool[n * n];
        var nails = new bool[n * n];
        var nailIds = Enumerable.Range(0, maps.SurfaceNames.Length)
            .Where(s => maps.SurfaceNames[s].Contains("nail", StringComparison.OrdinalIgnoreCase)).ToHashSet();
        for (var i = 0; i < gutter.Length; i++)
        {
            gutter[i] = maps.Island[i] < 0;
            nails[i] = nailIds.Contains(maps.Surface[i]);
        }
        var nearGutter = ToneMatchTwoSkins.Near(gutter, n, (int)Math.Ceiling(3.0 * n / 4096));
        var nearNails = ToneMatchTwoSkins.Near(nails, n, (int)Math.Ceiling(8.0 * n / 4096));
        var mask = new bool[n * n];
        for (var i = 0; i < mask.Length; i++)
            mask[i] = !nearGutter[i] && !nearNails[i];
        return mask;
    }

    // ---- Review sheets ----

    /// <summary>Close-ups: tile, centre (fractions of the tile) and label; positions in VaM's G2F layout.</summary>
    private static readonly (string Tile, float X, float Y, string Label)[] CloseUps =
    [
        ("limbs", 0.57f, 0.16f, "hand (back)"),
        ("limbs", 0.52f, 0.89f, "hand (palm side)"),
        ("limbs", 0.18f, 0.55f, "knee"),
        ("torso", 0.50f, 0.60f, "belly"),
        ("torso", 0.50f, 0.32f, "collarbone"),
        ("torso", 0.50f, 0.22f, "neck (torso)"),
        ("face", 0.50f, 0.93f, "neck seam (face)"),
        ("torso", 0.50f, 0.84f, "torso, toward the genitals"),
        ("genitals", 0.50f, 0.50f, "genitals tile"),
    ];

    private static void WriteSheets(string name, string[] tiles, Dictionary<string, PlanarImage> original, Dictionary<string, PlanarImage> incoming,
        List<(Variant Variant, Dictionary<string, PlanarImage> Maps, Measure M, double NeckAfter)> results, Measure measureO)
    {
        var folder = ReviewFolder(name.ToLowerInvariant());
        var columns = 2 + results.Count;
        var whole = new ReviewSheet($"T5-5 {name}: original | new set | " + string.Join(" | ", results.Select(r => r.Variant.Label)), columns, 512);
        foreach (var tile in tiles)
        {
            whole.Add($"{tile} original", original[tile]);
            if (incoming.TryGetValue(tile, out var n))
                whole.Add($"{tile} new set", n);
            else
                whole.AddEmpty($"{tile}: the face of the original");
            foreach (var r in results)
                whole.Add($"{tile} {r.Variant.Label}", r.Maps[tile]);
        }
        ImageIO.SavePng(whole.Render(), Path.Combine(folder, "tiles.png"));

        var close = new ReviewSheet($"T5-5 {name} close-ups (256 px at 2048): original | new set | " + string.Join(" | ", results.Select(r => r.Variant.Label)), columns, 384);
        const int crop = 256;
        foreach (var (tile, fx, fy, label) in CloseUps)
        {
            if (!original.ContainsKey(tile))
                continue;
            int x0 = Math.Clamp((int)(fx * Size) - crop / 2, 0, Size - crop), y0 = Math.Clamp((int)(fy * Size) - crop / 2, 0, Size - crop);
            close.Add($"{label} original", SheetImages.Crop(original[tile], x0, y0, crop, crop));
            if (incoming.TryGetValue(tile, out var n))
                close.Add("new set", SheetImages.Crop(n, x0, y0, crop, crop));
            else
                close.AddEmpty("(face: the original's)");
            foreach (var r in results)
                close.Add(r.Variant.Label, SheetImages.Crop(r.Maps[tile], x0, y0, crop, crop));
        }
        ImageIO.SavePng(close.Render(), Path.Combine(folder, "closeups.png"));

        var notes = new List<string> { $"T5-5 {name} at {Size}: torso and limbs measured (the genitals tile has no UV data yet).", $"original: {Describe(measureO)}" };
        foreach (var r in results)
            notes.Add(Invariant($"{r.Variant.Label}: {Describe(r.M)}; hands/body chroma {r.M.HandChroma / r.M.MeanChroma:P1}, hands/original hands {r.M.HandChroma / measureO.HandChroma:P1}; neck seam step after {r.NeckAfter:0.00}"));
        File.WriteAllLines(Path.Combine(folder, "notes.txt"), notes);
    }

    private static string ReviewFolder(string name)
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T5-5", name)).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T5-5", name)).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T5-5", name)).FullName;
    }
}
