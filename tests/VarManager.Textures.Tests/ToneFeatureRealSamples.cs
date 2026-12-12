using System.Globalization;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;
using VarManager.Textures.Tone;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>A fact that needs a T5-6 sample pair under samples/: skipped, not failed, when it is absent.</summary>
internal sealed class FeatureSampleFactAttribute : FactAttribute
{
    public FeatureSampleFactAttribute(string name)
    {
        if (Samples.Root is null)
            Skip = "samples/ not found (set VM_SAMPLES to point at it).";
        else if (ToneFeatureRealSamples.Find(name) is null)
            Skip = $"samples/ has no complete {name} pair (a pale look and a darker skin set with a genitals map).";
    }
}

/// <summary>
/// T5-6 on the user's sample pairs (git-ignored): a pale look and a darker body set, the big lightening
/// after which the areolas and the genitals' mucosa came out too light and grey. Each pair goes through
/// body-swap at 2048 with the T5-5 default and the three T5-6 variants:
/// <list type="bullet">
/// <item>V1 selective re-saturation (<c>featureChroma</c>);</item>
/// <item>V2 the same plus the darkness keep (<c>featureDarkness</c>);</item>
/// <item>V3 a whole-body saturation boost (<c>saturation</c>), for comparison.</item>
/// </list>
/// The feature masks come from the test itself, by colour statistics of the body set (never from region
/// masks, and with its own σ and thresholds, not the job's): see <see cref="MasksFor"/>. Contrast is the mean
/// over the features of L and chroma minus the local ordinary skin level of the same image; the areolas are
/// the torso's features inside the chest window. Checked: V1 and V2 bring the areolas' and the genitals
/// tile's chroma excess closer to the body set's than T5-5 does (V2 the L contrast as well); for V1 and V2
/// the skin outside the feature masks is within mean ΔE <see cref="MaxSkinDeltaE"/> of T5-5 and the neck
/// seam step isn't worse; the inter-tile seam check passes without a fallback. The first pair's look has no
/// genitals map, so its genitals tile goes in as <c>newOnlyTiles</c> and must be toned like the torso.
/// With VM_REVIEW set it writes sheets to out/review/T5-6/&lt;pair&gt;.
/// </summary>
[Collection(LargeImages.Name)]
public class ToneFeatureRealSamples(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<ToneFeatureRealSamples>>
{
    private const int Size = 2048;

    public const double FeatureSigmas = 2.5, MaxSkinDeltaE = 0.5, MaxNeckStepAdded = 0.1;

    /// <summary>The T5-6 variants, by label and job parameters (the first is the T5-5 default).</summary>
    internal static readonly (string Label, string Folder, (string Name, double Value)[] Parameters)[] Variants =
    [
        ("T5-5", "T5-5", []),
        ("V1 re-saturate", "V1-resaturate", [("featureChroma", 1)]),
        ("V2 re-saturate + dark", "V2-resaturate-dark", [("featureChroma", 1), ("featureDarkness", 1)]),
        ("V3 saturation +15%", "V3-saturation", [("saturation", 0.15)]),
    ];

    private sealed record Pair(string Name, string Original, string New);

    private static readonly Pair[] Pairs = [new("PaleLook", "Original", "new-set"), new("PaleLook2", "Pale", "new-set")];

    private static readonly string[] Tiles = ["torso", "limbs", "genitals", "face"];

    /// <summary>
    /// A pair's files in <see cref="Tiles"/> order: the look's (genitals may be null) and the body set's
    /// (face may be null), or null when the look's torso, limbs or face or the set's torso, limbs or genitals is missing.
    /// </summary>
    internal static (string?[] Original, string?[] New)? Find(string name)
    {
        if (Samples.Root is not { } root || Pairs.FirstOrDefault(p => p.Name == name) is not { } pair)
            return null;
        string? File(string folder, string tile)
        {
            var dir = Path.Combine(root, pair.Name, folder);
            string[] names = tile == "genitals" ? ["genitals_d", "genitalia_d"] : [tile + "_d"];
            return Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir).Where(f => names.Contains(Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase))
                    .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault()
                : null;
        }
        var o = Tiles.Select(t => File(pair.Original, t)).ToArray();
        var n = Tiles.Select(t => File(pair.New, t)).ToArray();
        if (o[0] is null || o[1] is null || o[3] is null || n[0] is null || n[1] is null || n[2] is null)
            return null;
        return (o, n);
    }

    [FeatureSampleFact("PaleLook")]
    public void Features_keep_their_contrast_on_the_first_pair() => Check("PaleLook");

    [FeatureSampleFact("PaleLook2")]
    public void Features_keep_their_contrast_on_the_second_pair() => Check("PaleLook2");

    /// <summary>
    /// T5-6, featureColour: what the three target sets the user picked span (median Lab of the same places at 2048),
    /// widened by <see cref="TargetTolerance"/>: nipple L, chroma over the skin round it, hue; inner mucosa and
    /// opening L, chroma, hue.
    /// </summary>
    private static readonly (string What, double From, double To)[] TargetRange =
    [
        ("nipple L", 63.8, 74.0), ("nipple dC", 8.8, 16.9), ("nipple hue", 32.2, 39.7),
        ("inner L", 58.4, 66.4), ("inner C", 27.0, 40.6), ("inner hue", 13.1, 26.7),
        ("opening L", 45.4, 67.3), ("opening C", 25.1, 53.5), ("opening hue", 23.9, 35.1),
    ];

    private const double TargetTolerance = 1.5;

    [FeatureSampleFact("PaleLook")]
    public void The_natural_feature_colour_lies_in_the_targets_range_on_the_first_pair() => CheckColour("PaleLook");

    [FeatureSampleFact("PaleLook2")]
    public void The_natural_feature_colour_lies_in_the_targets_range_on_the_second_pair() => CheckColour("PaleLook2");

    private void CheckColour(string name)
    {
        var (originalFiles, newFiles) = Find(name)!.Value;
        using var temp = new TempDir();
        var (figure, uvSet) = ToneMatchReview.Dsf();
        Directory.CreateDirectory(temp.File("in"));
        string Save(string path, string prefix, int k)
        {
            var png = temp.File(Path.Combine("in", $"{prefix}{k}.png"));
            ImageIO.SavePng(Load(path), png);
            return png;
        }
        List<string> inputs = [.. originalFiles.Take(3).Select((f, k) => f is null ? null : Save(f, "O", k)).OfType<string>(), .. newFiles.Take(3).Select((f, k) => Save(f!, "N", k)), figure, uvSet];
        (PlanarImage Torso, PlanarImage Limbs, PlanarImage Genitals, JsonNode Report) Run(string colour)
        {
            var job = new JobFile { Type = ToneMatchJob.TypeName, Output = temp.File(colour), Inputs = inputs, Seed = 1 };
            job.Parameters["featureColour"] = colour;
            job.Parameters["cache"] = temp.File("cache");
            if (originalFiles[2] is null)
                job.Parameters["newOnlyTiles"] = "genitals";
            var run = JobRunner.Run(job, temp.Path);
            var pngs = run.Files.Where(f => f.Path.EndsWith(".png", StringComparison.Ordinal)).Select(f => ImageIO.Load(f.Path).Image).ToList();
            return (pngs[0], pngs[1], pngs[2], JsonNode.Parse(File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!);
        }
        var plain = Run("skin");
        var natural = Run("natural");
        output.WriteLine($"{name}: {natural.Report["featureColour"]!.ToJsonString()}");

        // Where the targets were measured: the half of the texels round each nipple farthest from the skin there,
        // the middle of the inner piece, and the redder third of the opening.
        var values = new Dictionary<string, List<double>>();
        void Add(string part, Lab x, double chromaFrom = 0, string chroma = "C")
        {
            foreach (var (what, v) in new[] { ("L", x.L), (chroma, Chroma(x) - chromaFrom), ("hue", Math.Atan2(x.B, x.A) * 180 / Math.PI) })
                (values.TryGetValue($"{part} {what}", out var list) ? list : values[$"{part} {what}"] = []).Add(v);
        }
        foreach (var cx in new[] { 0.4295, 0.5695 })
        {
            double R(int i) => Math.Sqrt(Math.Pow(i % Size / (double)Size - cx, 2) + Math.Pow(i / Size / (double)Size - 0.449, 2));
            var skin = MedianOf(Texels(natural.Torso, i => R(i) is > 0.024 and < 0.0368));
            var inside = Texels(natural.Torso, i => R(i) < 0.016).OrderByDescending(x => ColorSpace.DeltaE76(x, skin)).ToList();
            Add("nipple", MedianOf(inside.Take(inside.Count / 2)), Chroma(skin), "dC");
        }
        Add("inner", MedianOf(Texels(natural.Genitals, i => Math.Pow((i % Size / (double)Size - 0.5) / 0.05, 2) + Math.Pow((i / Size / (double)Size - 0.675) / 0.065, 2) < 0.49)));
        var opening = Texels(natural.Genitals, i => Math.Abs(i % Size / (double)Size - 0.5) < 0.012 && Math.Abs(i / Size / (double)Size - 0.855) < 0.02).OrderByDescending(x => x.A).ToList();
        Add("opening", MedianOf(opening.Take(3 * opening.Count / 10)));
        foreach (var (what, from, to) in TargetRange)
            output.WriteLine($"{name} {what}: {string.Join(", ", values[what].Select(v => v.ToString("0.0", CultureInfo.InvariantCulture)))} (targets {from} to {to})");
        foreach (var (what, from, to) in TargetRange)
            Assert.All(values[what], v => Assert.InRange(v, from - TargetTolerance, to + TargetTolerance));

        // Everything else is the T5-5 output exactly: the limbs, and the torso away from the areolas, so no seam changes either.
        for (var c = 0; c < 3; c++)
            Assert.True(plain.Limbs[c].AsSpan().SequenceEqual(natural.Limbs[c]), "the limbs changed");
        long changed = 0;
        for (var i = 0; i < Size * Size; i++)
        {
            double x = i % Size / (double)Size, y = i / Size / (double)Size;
            if (Math.Min(Math.Abs(x - 0.4295), Math.Abs(x - 0.5695)) < 0.05 && Math.Abs(y - 0.449) < 0.05)
                continue;
            if (plain.Torso[0][i] != natural.Torso[0][i] || plain.Torso[1][i] != natural.Torso[1][i] || plain.Torso[2][i] != natural.Torso[2][i])
                changed++;
        }
        Assert.Equal(0, changed);
        Assert.True(natural.Report["seamCheck"]!["passed"]!.GetValue<bool>() && !natural.Report["seamCheck"]!["fellBack"]!.GetValue<bool>());
    }

    private static double Chroma(Lab x) => Math.Sqrt(x.A * x.A + x.B * x.B);

    private static List<Lab> Texels(PlanarImage image, Func<int, bool> where) => [.. Enumerable.Range(0, image.PixelCount).Where(where)
        .Select(i => ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]))];

    private static Lab MedianOf(IEnumerable<Lab> texels)
    {
        var list = texels.ToList();
        double Of(Func<Lab, double> channel) => list.Select(channel).Order().ElementAt(list.Count / 2);
        return new Lab(Of(x => x.L), Of(x => x.A), Of(x => x.B));
    }

    /// <summary>A feature mask's contrast to the tile's ordinary skin: ΔL and Δchroma.</summary>
    internal sealed record Contrast(double DeltaL, double DeltaC, int Texels)
    {
        public override string ToString() => Invariant($"dL {DeltaL:+0.0;-0.0}, dC {DeltaC:+0.0;-0.0} ({Texels} texels)");
    }

    private sealed record Masks(bool[] Plain, bool[] Feature, bool[] Ordinary);

    /// <summary>What the contrast is reported for: the areolas (torso features in the chest window), the whole torso, the genitals tile, the limbs.</summary>
    private static readonly string[] Parts = ["areola", "torso", "genitals", "limbs"];

    private static string TileOf(string part) => part == "areola" ? "torso" : part;

    private void Check(string name)
    {
        var (originalFiles, newFiles) = Find(name)!.Value;
        var lookHasGenitals = originalFiles[2] is not null;
        using var temp = new TempDir();
        var (figure, uvSet) = ToneMatchReview.Dsf();
        var source = new UvMapSource(figure, uvSet);
        var uvMaps = new Dictionary<string, UvTileMaps>
        {
            ["torso"] = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["torso"], Size),
            ["limbs"] = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["limbs"], Size),
        };

        // Inputs at 2048, 8-bit PNG.
        string[] bodyTiles = ["torso", "limbs", "genitals"];
        var original = new Dictionary<string, PlanarImage>();
        var incoming = new Dictionary<string, PlanarImage>();
        Directory.CreateDirectory(temp.File("in"));
        string Save(string prefix, string tile, PlanarImage image)
        {
            var path = temp.File(Path.Combine("in", $"{prefix}_{tile}D.png"));
            ImageIO.SavePng(image, path);
            return path;
        }
        var originalPngs = new List<string>();
        var newPngs = new List<string>();
        for (var k = 0; k < Tiles.Length; k++)
        {
            if (originalFiles[k] is { } o)
            {
                original[Tiles[k]] = Load(o);
                originalPngs.Add(Save("O", Tiles[k], original[Tiles[k]]));
            }
            if (k < 3)
            {
                incoming[Tiles[k]] = Load(newFiles[k]!);
                newPngs.Add(Save("N", Tiles[k], incoming[Tiles[k]]));
            }
        }
        var faceInput = originalPngs[^1];
        var lookBody = originalPngs.Take(originalPngs.Count - 1).ToList();

        // The test's own feature masks, from the body set (N) only.
        var chromaN = SetChroma(incoming, uvMaps);
        var chromaO = SetChroma(original, uvMaps);
        output.WriteLine($"{name} statistics: body set {chromaN}; look {chromaO}");
        var masks = bodyTiles.ToDictionary(t => t, t => MasksFor(incoming[t], uvMaps.GetValueOrDefault(t), chromaN));
        var contrastN = Parts.ToDictionary(t => t, t => ContrastOf(incoming[TileOf(t)], masks[TileOf(t)], t));
        output.WriteLine($"{name} body set: " + string.Join("; ", Parts.Select(t => $"{t} {contrastN[t]}")));
        if (lookHasGenitals)
            output.WriteLine($"{name} look genitals: {ContrastOf(original["genitals"], MasksFor(original["genitals"], null, chromaO), "genitals")}");
        output.WriteLine($"{name} look areolas: {ContrastOf(original["torso"], MasksFor(original["torso"], uvMaps["torso"], chromaO), "areola")}");

        var results = new List<(string Label, Dictionary<string, PlanarImage> Maps, double NeckAfter, Dictionary<string, Contrast> C)>();
        foreach (var (label, _, parameters) in Variants)
        {
            var job = new JobFile
            {
                Type = BodySwapJob.TypeName,
                Output = temp.File("out" + results.Count),
                Inputs = [figure, uvSet, .. lookBody, .. newPngs, faceInput],
                Seed = 1,
            };
            job.Parameters["tiles"] = string.Join(",", bodyTiles);
            if (!lookHasGenitals)
                job.Parameters["newOnlyTiles"] = "genitals";
            foreach (var (key, value) in parameters)
                job.Parameters[key] = value;
            var run = JobRunner.Run(job, temp.Path);
            JsonNode Report(string prefix) => JsonNode.Parse(File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix)).Path))!;
            var report = Report("body-swap_report_");
            var written = new Dictionary<string, PlanarImage>();
            foreach (var tile in Tiles)
                written[tile] = ImageIO.Load(Path.Combine(job.Output, report["maps"]![tile]!["diffuse"]!["output"]!.GetValue<string>())).Image;
            var neckAfter = Report("neck-seam_report_")["maps"]!["diffuse"]!["meanStepAfter"]!.GetValue<double>();
            var tone = Report("tone-report_");
            Assert.True(tone["seamCheck"]!["passed"]!.GetValue<bool>(), $"{label}: the seam check failed");
            Assert.False(tone["seamCheck"]!["fellBack"]!.GetValue<bool>(), $"{label}: the seam check fell back");
            var contrast = Parts.ToDictionary(t => t, t => ContrastOf(written[TileOf(t)], masks[TileOf(t)], t));
            results.Add((label, written, neckAfter, contrast));
            output.WriteLine($"{name} {label}: neck step after {neckAfter:0.000}; " + string.Join("; ", Parts.Select(t => $"{t} {contrast[t]}")) +
                (tone["features"] is { } f ? $"; features {f.ToJsonString()}" : "") + $"; L scale {tone["transform"]!["matrix"]![0]}, raw {tone["transform"]!["rawScales"]!.ToJsonString()}, chroma ratio {tone["chroma"]?["ratio"]}");
        }

        // Sheets first, so a failing check still leaves them to look at.
        if (Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 })
            WriteSheets(name, original, incoming, masks, results);

        // The genitals tile is toned like the torso: its ordinary skin moves with the torso's.
        var baseline = results[0];
        var shiftTorso = MeanLab(baseline.Maps["torso"], masks["torso"].Ordinary).Minus(MeanLab(incoming["torso"], masks["torso"].Ordinary));
        var shiftGenitals = MeanLab(baseline.Maps["genitals"], masks["genitals"].Ordinary).Minus(MeanLab(incoming["genitals"], masks["genitals"].Ordinary));
        output.WriteLine(Invariant($"{name} T5-5 ordinary skin moved: torso dL {shiftTorso[0]:0.0}, genitals dL {shiftGenitals[0]:0.0}"));
        Assert.True(shiftGenitals[0] > 0.5 * shiftTorso[0], $"{name}: the genitals tile wasn't toned with the torso (dL {shiftGenitals[0]:0.0} against {shiftTorso[0]:0.0})");

        for (var v = 1; v < results.Count; v++)
        {
            var (label, maps, neck, contrast) = results[v];
            var skinDeltaE = bodyTiles.ToDictionary(t => t, t => MeanDeltaE(maps[t], baseline.Maps[t], masks[t], outside: true));
            output.WriteLine(Invariant($"{name} {label}: skin mean dE to T5-5 outside the features: {string.Join(", ", skinDeltaE.Select(e => $"{e.Key} {e.Value:0.000}"))}; neck step {neck:0.000} (T5-5 {baseline.NeckAfter:0.000})"));
            if (v == 3)
                continue; // V3 is the comparison: it changes the skin on purpose
            foreach (var t in bodyTiles)
                Assert.True(skinDeltaE[t] < MaxSkinDeltaE, $"{name} {label}: ordinary {t} skin moved by mean dE {skinDeltaE[t]:0.000} from T5-5");
            Assert.True(neck <= baseline.NeckAfter + MaxNeckStepAdded, $"{name} {label}: the neck seam step is {neck:0.000}, T5-5 {baseline.NeckAfter:0.000}");
            foreach (var t in new[] { "areola", "genitals" })
            {
                var n = contrastN[t];
                Assert.True(Math.Abs(contrast[t].DeltaC - n.DeltaC) < Math.Abs(baseline.C[t].DeltaC - n.DeltaC),
                    $"{name} {label}: the {t} features' chroma excess {contrast[t].DeltaC:0.0} isn't closer to the body set's {n.DeltaC:0.0} than T5-5's {baseline.C[t].DeltaC:0.0}");
                if (v == 2)
                    Assert.True(Math.Abs(contrast[t].DeltaL - n.DeltaL) < Math.Abs(baseline.C[t].DeltaL - n.DeltaL),
                        $"{name} {label}: the {t} features' dL {contrast[t].DeltaL:0.0} isn't closer to the body set's {n.DeltaL:0.0} than T5-5's {baseline.C[t].DeltaL:0.0}");
            }
        }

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

    /// <summary>
    /// The test's own masks, from colour statistics of one image: plain skin (islands away from the gutter
    /// and nails; the genitals tile: everything but its flat background); ordinary skin (plain, chroma at
    /// most the set's P75 and L at least its P25); and features: plain texels whose chroma lies more than
    /// <see cref="FeatureSigmas"/> spreads above the set's P90, or more than that above the local ordinary
    /// skin (a masked Gaussian of σ <see cref="TestSigma"/> over the ordinary skin, not the job's σ), or that
    /// are more than <see cref="FeatureSigmas"/> L spreads darker than the local skin and not less saturated.
    /// </summary>
    private static Masks MasksFor(PlanarImage image, UvTileMaps? maps, SetStats set)
    {
        var plain = Plain(image, maps);
        var lab = ColorSpace.SrgbToLab(image);
        var n = plain.Length;
        var chroma = new float[n];
        var ordinary = new bool[n];
        var weight = new float[n];
        for (var i = 0; i < n; i++)
        {
            chroma[i] = MathF.Sqrt(lab[1][i] * lab[1][i] + lab[2][i] * lab[2][i]);
            ordinary[i] = plain[i] && chroma[i] <= set.P75 && lab[0][i] >= set.P25L;
            weight[i] = ordinary[i] ? 1 : 0;
        }
        var localC = MaskedGaussian.Blur(chroma, weight, image.Width, image.Height, TestSigma);
        var localL = MaskedGaussian.Blur(lab[0], weight, image.Width, image.Height, TestSigma);
        var feature = new bool[n];
        for (var i = 0; i < n; i++)
        {
            if (!plain[i])
                continue;
            feature[i] = chroma[i] > set.P90 + FeatureSigmas * set.Sigma
                || chroma[i] - localC[i] > FeatureSigmas * set.Sigma
                || (localL[i] - lab[0][i] > FeatureSigmas * set.SigmaL && chroma[i] >= localC[i]);
        }
        return new Masks(plain, feature, ordinary);
    }

    /// <summary>The test's local level σ at 2048 (the job's default is 100 at 4096, 50 here).</summary>
    public const float TestSigma = 35;

    internal sealed record SetStats(double P75, double P90, double Sigma, double P25L, double SigmaL);

    private static SetStats SetChroma(Dictionary<string, PlanarImage> set, Dictionary<string, UvTileMaps> uvMaps)
    {
        var values = new List<float>();
        var lights = new List<float>();
        foreach (var tile in new[] { "torso", "limbs", "genitals" })
        {
            if (!set.TryGetValue(tile, out var image))
                continue;
            var plain = Plain(image, uvMaps.GetValueOrDefault(tile));
            var lab = ColorSpace.SrgbToLab(image);
            for (var i = 0; i < plain.Length; i++)
            {
                if (!plain[i])
                    continue;
                values.Add(MathF.Sqrt(lab[1][i] * lab[1][i] + lab[2][i] * lab[2][i]));
                lights.Add(lab[0][i]);
            }
        }
        var (p75, p90, sigma) = Spread(values, 0.75, 0.90);
        var (p25, _, sigmaL) = Spread(lights, 0.25, 0.5);
        return new SetStats(p75, p90, sigma, p25, sigmaL);
    }

    private static (double A, double B, double Sigma) Spread(List<float> values, double a, double b)
    {
        var sorted = values.ToArray();
        Array.Sort(sorted);
        double At(double p) => sorted[(int)Math.Round(p * (sorted.Length - 1))];
        var median = At(0.5);
        var deviations = sorted.Select(v => (float)Math.Abs(v - median)).ToArray();
        Array.Sort(deviations);
        return (At(a), At(b), ToneSampler.MadToSigma * deviations[deviations.Length / 2]);
    }

    private static bool[] Plain(PlanarImage image, UvTileMaps? maps)
    {
        var n = image.PixelCount;
        var plain = new bool[n];
        if (maps is null)
        {
            var background = ToneMasks.FlatBackground(image);
            for (var i = 0; i < n; i++)
                plain[i] = background is null || background[i] < 0.5f;
            return plain;
        }
        int r = maps.Resolution;
        var gutter = new bool[n];
        var nails = new bool[n];
        var nailIds = Enumerable.Range(0, maps.SurfaceNames.Length).Where(s => maps.SurfaceNames[s].Contains("nail", StringComparison.OrdinalIgnoreCase)).ToHashSet();
        for (var i = 0; i < n; i++)
        {
            gutter[i] = maps.Island[i] < 0;
            nails[i] = nailIds.Contains(maps.Surface[i]);
        }
        var nearGutter = ToneMatchTwoSkins.Near(gutter, r, (int)Math.Ceiling(3.0 * r / 4096));
        var nearNails = ToneMatchTwoSkins.Near(nails, r, (int)Math.Ceiling(8.0 * r / 4096));
        for (var i = 0; i < n; i++)
            plain[i] = !nearGutter[i] && !nearNails[i];
        return plain;
    }

    /// <summary>
    /// The features' contrast in an image: the mean over the feature texels (inside the window, if given)
    /// of L and chroma minus the local ordinary skin level of the same image (masked Gaussian of σ
    /// <see cref="TestSigma"/> over the ordinary texels).
    /// </summary>
    internal static Contrast ContrastOf(PlanarImage image, bool[] feature, bool[] ordinary, (int X0, int Y0, int X1, int Y1)? window = null)
    {
        var lab = ColorSpace.SrgbToLab(image);
        var n = feature.Length;
        var chroma = new float[n];
        var weight = new float[n];
        for (var i = 0; i < n; i++)
        {
            chroma[i] = MathF.Sqrt(lab[1][i] * lab[1][i] + lab[2][i] * lab[2][i]);
            weight[i] = ordinary[i] ? 1 : 0;
        }
        var localC = MaskedGaussian.Blur(chroma, weight, image.Width, image.Height, TestSigma);
        var localL = MaskedGaussian.Blur(lab[0], weight, image.Width, image.Height, TestSigma);
        double dl = 0, dc = 0;
        var count = 0;
        for (var i = 0; i < n; i++)
        {
            if (!feature[i])
                continue;
            if (window is { } w && (i % image.Width < w.X0 || i % image.Width >= w.X1 || i / image.Width < w.Y0 || i / image.Width >= w.Y1))
                continue;
            dl += lab[0][i] - localL[i];
            dc += chroma[i] - localC[i];
            count++;
        }
        return count == 0 ? new Contrast(0, 0, 0) : new Contrast(dl / count, dc / count, count);
    }

    /// <summary>The chest window of the torso tile (VaM's G2F layout), where the areolas are: for reporting the areolas apart from the ears.</summary>
    public static readonly (int X0, int Y0, int X1, int Y1) Chest = ((int)(0.35 * Size), (int)(0.36 * Size), (int)(0.65 * Size), (int)(0.52 * Size));

    private static Contrast ContrastOf(PlanarImage image, Masks masks, string part) =>
        ContrastOf(image, masks.Feature, masks.Ordinary, part == "areola" ? Chest : null);



    private static double[] MeanLab(PlanarImage image, bool[] mask)
    {
        var lab = ColorSpace.SrgbToLab(image);
        var sum = new double[3];
        var count = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (!mask[i])
                continue;
            for (var c = 0; c < 3; c++)
                sum[c] += lab[c][i];
            count++;
        }
        return sum.Select(v => v / count).ToArray();
    }

    /// <summary>Mean per-texel ΔE76 between two images over the plain skin outside (or inside) the feature mask.</summary>
    private static double MeanDeltaE(PlanarImage x, PlanarImage y, Masks masks, bool outside)
    {
        var a = ColorSpace.SrgbToLab(x);
        var b = ColorSpace.SrgbToLab(y);
        double sum = 0;
        var count = 0;
        for (var i = 0; i < masks.Plain.Length; i++)
        {
            if (!masks.Plain[i] || masks.Feature[i] == outside)
                continue;
            sum += ColorSpace.DeltaE76(new Lab(a[0][i], a[1][i], a[2][i]), new Lab(b[0][i], b[1][i], b[2][i]));
            count++;
        }
        return count == 0 ? 0 : sum / count;
    }

    // ---- Review sheets ----

    private void WriteSheets(string name, Dictionary<string, PlanarImage> original, Dictionary<string, PlanarImage> incoming, Dictionary<string, Masks> masks,
        List<(string Label, Dictionary<string, PlanarImage> Maps, double NeckAfter, Dictionary<string, Contrast> C)> results)
    {
        var folder = ReviewFolder(name.ToLowerInvariant());
        const int crop = 256;
        var crops = new List<(string Tile, int X, int Y, string Label)>();
        // The areolas: the centre of the torso's feature texels on each side of the upper torso.
        foreach (var (x0, x1, side) in new[] { (Chest.X0, Size / 2, "areola (one side)"), (Size / 2, Chest.X1, "areola (other side)") })
        {
            if (Centroid(masks["torso"].Feature, x0, x1, Chest.Y0, Chest.Y1) is { } c)
                crops.Add(("torso", c.X, c.Y, side));
        }
        foreach (var (y0, y1, part) in new[] { ((int)(0.3 * Size), (int)(0.62 * Size), "genitals (inner)"), ((int)(0.62 * Size), Size, "genitals (outer)") })
        {
            if (Centroid(masks["genitals"].Feature, (int)(0.3 * Size), (int)(0.7 * Size), y0, y1) is { } g)
                crops.Add(("genitals", g.X, g.Y, part));
        }
        crops.Add(("torso", Size / 2, (int)(0.22 * Size), "neck seam (torso)"));
        crops.Add(("face", Size / 2, (int)(0.93 * Size), "neck seam (face)"));

        var columns = 2 + results.Count + (results.Count - 1);
        var sheet = new ReviewSheet($"T5-6 {name} (1:1 at {Size}): before (look) | body set | " + string.Join(" | ", results.Select(r => r.Label)) +
            " | difference to T5-5 (dE x 20) of " + string.Join(", ", results.Skip(1).Select(r => r.Label)), columns, crop);
        foreach (var (tile, cx, cy, label) in crops)
        {
            int x0 = Math.Clamp(cx - crop / 2, 0, Size - crop), y0 = Math.Clamp(cy - crop / 2, 0, Size - crop);
            if (original.TryGetValue(tile, out var o))
                sheet.Add($"{label}: look", SheetImages.Crop(o, x0, y0, crop, crop));
            else
                sheet.AddEmpty($"{label}: the look has none");
            if (incoming.TryGetValue(tile, out var n))
                sheet.Add("body set", SheetImages.Crop(n, x0, y0, crop, crop));
            else
                sheet.AddEmpty("(face: the look's)");
            foreach (var r in results)
                sheet.Add(r.Label, SheetImages.Crop(r.Maps[tile], x0, y0, crop, crop));
            foreach (var r in results.Skip(1))
                sheet.Add($"diff {r.Label}", Difference(SheetImages.Crop(r.Maps[tile], x0, y0, crop, crop), SheetImages.Crop(results[0].Maps[tile], x0, y0, crop, crop)));
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(folder, "closeups.png"));

        var whole = new ReviewSheet($"T5-6 {name} whole tiles: body set | " + string.Join(" | ", results.Select(r => r.Label)) + " | feature mask", 2 + results.Count, 512);
        foreach (var tile in new[] { "torso", "genitals" })
        {
            whole.Add($"{tile} body set", incoming[tile]);
            foreach (var r in results)
                whole.Add($"{tile} {r.Label}", r.Maps[tile]);
            whole.Add($"{tile} feature mask (test)", MaskImage(masks[tile].Feature, incoming[tile]));
        }
        ImageIO.SavePng(whole.Render(), Path.Combine(folder, "tiles.png"));

        var notes = new List<string> { $"T5-6 {name} at {Size}. Contrast = feature mask mean minus the tile's ordinary skin mean." };
        foreach (var r in results)
            notes.Add(Invariant($"{r.Label}: neck step {r.NeckAfter:0.000}; ") + string.Join("; ", r.C.Select(c => $"{c.Key} {c.Value}")));
        File.WriteAllLines(Path.Combine(folder, "notes.txt"), notes);
        output.WriteLine($"Sheets in {folder}");
    }

    private static (int X, int Y)? Centroid(bool[] mask, int x0, int x1, int y0, int y1)
    {
        long sx = 0, sy = 0, n = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                if (!mask[y * Size + x])
                    continue;
                sx += x;
                sy += y;
                n++;
            }
        return n < 50 ? null : ((int)(sx / n), (int)(sy / n));
    }

    private static PlanarImage Difference(PlanarImage x, PlanarImage y)
    {
        var a = ColorSpace.SrgbToLab(x);
        var b = ColorSpace.SrgbToLab(y);
        var plane = new float[x.PixelCount];
        for (var i = 0; i < plane.Length; i++)
            plane[i] = (float)Math.Min(1, ColorSpace.DeltaE76(new Lab(a[0][i], a[1][i], a[2][i]), new Lab(b[0][i], b[1][i], b[2][i])) * 20 / 255);
        return PlanarImage.FromPlanes(x.Width, x.Height, plane, (float[])plane.Clone(), (float[])plane.Clone());
    }

    private static PlanarImage MaskImage(bool[] mask, PlanarImage under)
    {
        var copy = under.Clone();
        for (var i = 0; i < mask.Length; i++)
        {
            if (!mask[i])
                continue;
            copy[0][i] = 0;
            copy[1][i] = 1;
            copy[2][i] = 0;
        }
        return copy;
    }

    private static string ReviewFolder(string name)
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T5-6", name)).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T5-6", name)).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T5-6", name)).FullName;
    }
}

internal static class LabArrayExtensions
{
    public static double[] Minus(this double[] x, double[] y) => x.Select((v, i) => v - y[i]).ToArray();
}
