using System.Text.Json.Nodes;
using VarManager.Textures.Brows;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T4-5 on the user's sample faces in samples/ (git-ignored), with the pseudo normal maps of the
/// T4-2 and T4-4 reviews (the samples hold no face normal maps). Each face runs brow-remove with
/// mode generate twice, with the same seed: the layers off (T4-4's output) and on. The numbers are
/// measured from the written PNGs with <see cref="BrowStrandLayerMeasures"/>; the flow field's w
/// only picks the texels each number is taken over. The [SamplesTheory] runs at 1024; the
/// [ReviewFact] writes sheets at 4096 to out/review/T4-5/ (or VM_REVIEW_OUT/T4-5).
/// </summary>
[Collection(LargeImages.Name)]
public class BrowStrandLayerReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<BrowStrandLayerReview>>, IClassFixture<ReleaseAfterClass<BrowRemovalReview>>
{
    /// <summary>The layer settings of the review: a strong mix and a clearly visible darkening.</summary>
    internal const double Mix = 1.0, Darken = 20.0;

    internal sealed record Numbers(
        double CoherentOn, double CoherentOff, double IncoherentOn, double IncoherentOff, int CoherentTexels, int IncoherentTexels,
        double DarkenMedian, double DarkenP95, double DarkenMax, int ChangedOutsideEdit, int DarkenedOffHair, int HairTexels, int NormalChangedOutsideEdit)
    {
        public override string ToString() =>
            $"relief vs painted darkness: coherent (w >= 0.5, {CoherentTexels} texels) on {CoherentOn:0.000} / off {CoherentOff:0.000}; " +
            $"incoherent (w <= 0.05 within 2 texels, {IncoherentTexels}) on {IncoherentOn:0.000} / off {IncoherentOff:0.000}; " +
            $"darkening over {HairTexels} hair texels: median {DarkenMedian:0.00}, P95 {DarkenP95:0.00}, max {DarkenMax:0.00} L*; " +
            $"diffuse texels changed outside the edit {ChangedOutsideEdit}, darkened off the hairs {DarkenedOffHair}; normal texels changed outside the edit {NormalChangedOutsideEdit}";
    }

    /// <param name="Input">The diffuse as the job read it (the written 8-bit input).</param>
    internal sealed record Pair(BrowStrandReview.Run Off, BrowStrandReview.Run On, PlanarImage Input, PlanarImage Darkened, BrowFlowField Field);

    internal static Pair RunPair(string where, int size, string folder, int seed = 1, double mix = Mix, double darken = Darken,
        params (string Name, JsonNode Value)[] extra)
    {
        var off = BrowStrandReview.Execute(where, size, Path.Combine(folder, "off"), seed);
        var on = BrowStrandReview.Execute(where, size, Path.Combine(folder, "on"), seed,
            [("diffuseDetail", JsonValue.Create(mix)), ("diffuseDarken", JsonValue.Create(darken)), .. extra]);
        var input = ImageIO.Load(Path.Combine(folder, "on", "in", "face_D.png")).Image;
        var darkened = ImageIO.Load(on.Files.Single(f => Path.GetFileName(f).StartsWith("face_D_brows_", StringComparison.Ordinal))).Image;
        var field = BrowFlow.Compute(input, BrowRemovalReview.For(size).Maps, on.Detection);
        return new Pair(off, on, input, darkened, field);
    }

    internal static Numbers Measure(Pair pair)
    {
        var (off, on) = (pair.Off, pair.On);
        var n = on.Size;
        var scale = n / 4096f;
        // Painted darkness: L* below its 5×5 (at 4096) box mean, the test's own high-pass.
        var darkness = BrowStrandLayerMeasures.Darkness(pair.Input, Math.Max(1, (int)MathF.Round(2 * scale)));
        var coherent = new bool[n * n];
        var incoherent = new bool[n * n];
        foreach (var brow in on.Detection.Brows.Where(b => b.Found))
        {
            for (var i = 0; i < coherent.Length; i++)
            {
                if (!(brow.Mask[i] > 0.5f))
                    continue;
                var k = pair.Field.IndexOf(i % n, i / n);
                if (k < 0 || pair.Field.Owner[k] == 0)
                    continue;
                var w = pair.Field.Weight[k];
                coherent[i] |= w >= 0.5f;
                incoherent[i] |= w <= 0.05f;
            }
        }
        // Incoherent texels only where every texel within 2 is incoherent too: the gradient stencil and
        // a mixed hair's flank reach a texel or two past where w ends.
        var keep = Morphology.Erode(incoherent.Select(v => v ? 1f : 0f).ToArray(), n, n, 2f);
        for (var i = 0; i < incoherent.Length; i++)
            incoherent[i] &= keep[i] > 0.5f;
        double C(BrowStrandReview.Run run, bool[] area) => BrowStrandLayerMeasures.ReliefCorrelation(run.Cleaned, run.Generated, darkness, area);

        // The darkening: L* of the written diffuse against the input; hair texels from the height the
        // relief was made of (debug output of the on run: the strands, with the painted hairs mixed in).
        var before = BrowStrandLayerMeasures.Lightness(pair.Input);
        var after = BrowStrandLayerMeasures.Lightness(pair.Darkened);
        var height = ImageIO.Load(on.Files.Single(f => Path.GetFileName(f).StartsWith("face_brow_strands_", StringComparison.Ordinal))).Image[0];
        var changed = BrowStrandLayerMeasures.Changed(pair.Input, pair.Darkened);
        var normalChanged = BrowStrandLayerMeasures.Changed(on.Cleaned, on.Generated);
        var drops = new List<double>();
        int outside = 0, offHair = 0, normalOutside = 0;
        for (var i = 0; i < changed.Length; i++)
        {
            var inEdit = on.Edit[i] > 0.5f;
            if (!inEdit && changed[i])
                outside++;
            if (!inEdit && normalChanged[i])
                normalOutside++;
            var drop = before[i] - after[i];
            if (height[i] > 0)
                drops.Add(drop);
            else if (drop > 0.5)
                offHair++;
        }
        drops.Sort();
        double P(double p) => drops.Count == 0 ? 0 : drops[Math.Clamp((int)(p * (drops.Count - 1)), 0, drops.Count - 1)];
        return new Numbers(C(on, coherent), C(off, coherent), C(on, incoherent), C(off, incoherent), coherent.Count(v => v), incoherent.Count(v => v),
            P(0.5), P(0.95), drops.Count == 0 ? 0 : drops[^1], outside, offHair, drops.Count, normalOutside);
    }

    [SamplesTheory]
    [MemberData(nameof(BrowRemovalReview.Faces), MemberType = typeof(BrowRemovalReview))]
    public void Real_face_layers_follow_the_painted_hairs_and_stay_inside_the_edit(string label, string where)
    {
        using var temp = new TempDir();
        // At 1024 a painted hair is about one texel: the high-pass needs 1 texel (4 px at 4096), not the default's half texel.
        var pair = RunPair(where, 1024, temp.Path, extra: ("diffuseDetailSigmaPx", JsonValue.Create(4.0)));
        var m = Measure(pair);
        output.WriteLine($"{label}: {m}");
        Assert.Equal(0, m.ChangedOutsideEdit);
        Assert.Equal(0, m.NormalChangedOutsideEdit);
        Assert.Equal(0, m.DarkenedOffHair);
        // The darkest hair texel is about the set amount darker (full coverage), none more.
        Assert.InRange(m.DarkenMax, 0.8 * Darken, Darken + 1);
        if (m.CoherentTexels > 500)
            Assert.True(m.CoherentOn > m.CoherentOff + 0.2, $"coherent: on {m.CoherentOn:0.000}, off {m.CoherentOff:0.000}");
        if (m.IncoherentTexels > 500)
            Assert.True(Math.Abs(m.IncoherentOn - m.IncoherentOff) < 0.1, $"incoherent: on {m.IncoherentOn:0.000}, off {m.IncoherentOff:0.000}");
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T4-5")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T4-5")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T4-5")).FullName;
    }

    /// <summary>A crop round the medial half of one brow, for single hairs.</summary>
    private static ReviewRegion Zoom(BrowStrandReview.Run run, int side)
    {
        var brow = run.Detection.Brows.First(b => b.Found && b.Side == side);
        var (hx, hy) = brow.Spine!.Evaluate(0.35f);
        var half = (int)(96f * run.Size / 4096f);
        int x0 = Math.Clamp((int)hx - half, 0, run.Size - 2 * half), y0 = Math.Clamp((int)hy - half / 2, 0, run.Size - half);
        return new ReviewRegion($"brow {brow.SideName} zoom", x0, y0, 2 * half, half);
    }

    /// <summary>
    /// Per face at 4096: a comparison sheet (diffuse input vs darkened, relit normal T4-4 vs with the
    /// diffuse detail) over zooms of both brows, and relit sheets of the T4-4 and T4-5 normal maps over
    /// the zooms. <c>VM_T45_FACES</c> (labels, comma-separated) picks faces; <c>VM_T45_MIX</c> and
    /// <c>VM_T45_DARKEN</c> override the layer settings.
    /// </summary>
    [ReviewFact(NeedsSamples = true)]
    public void WriteReviewSheets()
    {
        var folder = ReviewFolder();
        var only = Environment.GetEnvironmentVariable("VM_T45_FACES");
        var mix = double.TryParse(Environment.GetEnvironmentVariable("VM_T45_MIX"), System.Globalization.CultureInfo.InvariantCulture, out var mv) ? mv : Mix;
        var darken = double.TryParse(Environment.GetEnvironmentVariable("VM_T45_DARKEN"), System.Globalization.CultureInfo.InvariantCulture, out var dv) ? dv : Darken;
        foreach (var face in BrowRemovalReview.Faces())
        {
            var (label, where) = ((string)face[0], (string)face[1]);
            if (only is { Length: > 0 } && !only.Split(',').Contains(label))
                continue;
            using var temp = new TempDir();
            var extra = (Environment.GetEnvironmentVariable("VM_T45_PARAMS") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => p.Split('='))
                .Select(p => (p[0], (JsonNode)JsonValue.Create(double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture))))
                .ToArray();
            var suffix = Environment.GetEnvironmentVariable("VM_T45_SUFFIX") ?? "";
            var pair = RunPair(where, 4096, temp.Path, 1, mix, darken, extra);
            var m = Measure(pair);
            output.WriteLine($"{label} (mix {mix}, darken {darken}, {string.Join(", ", extra.Select(e => $"{e.Item1} {e.Item2}"))}): {m}");
            var zooms = new[] { Zoom(pair.On, 1), Zoom(pair.On, -1) };
            var offSlopes = NormalSlopes.Decode(pair.Off.Generated);
            var onSlopes = NormalSlopes.Decode(pair.On.Generated);
            ImageIO.SavePng(ReviewSheets.Compare($"T4-5 {label}: T4-4 output (before) vs diffuse detail {mix} + darken {darken} L* (after)",
                new ComparePair { BeforeDiffuse = pair.Input, AfterDiffuse = pair.Darkened, BeforeSlopes = offSlopes, AfterSlopes = onSlopes },
                zooms, 384, maxDeltaE: (float)Math.Max(1, darken), maxAngle: 30), Path.Combine(folder, $"compare-{label}{suffix}.png"));
            ImageIO.SavePng(ReviewSheets.Relit($"T4-5 {label}: T4-4 strands only (layers off)", offSlopes, pair.Input, 384, null, zooms),
                Path.Combine(folder, $"relit-off-{label}{suffix}.png"));
            ImageIO.SavePng(ReviewSheets.Relit($"T4-5 {label}: diffuse detail {mix}, over the darkened diffuse ({darken} L*)", onSlopes, pair.Darkened, 384, null, zooms),
                Path.Combine(folder, $"relit-on-{label}{suffix}.png"));
        }
    }
}
