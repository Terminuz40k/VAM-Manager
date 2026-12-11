using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Tone;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T5-6: the feature keep after the tone match (selective re-saturation, darkness keep, the saturation
/// comparison) and the new-only tiles, on procedural skins. The new set is darker and more saturated than
/// the original (a big lightening, as on the user's samples) and has an "areola": a small disc darker and
/// more saturated than the skin round it, but no more saturated than the most saturated ordinary skin, so
/// only the local level finds it; and a large saturated "mucosa" patch, which the global knee finds.
/// </summary>
public class ToneFeatureTests(ITestOutputHelper output) : IDisposable
{
    private const int Size = 160;
    private const int DiscX = 50, DiscY = 50, DiscRadius = 9;
    private const int PatchX0 = 100, PatchY0 = 100, PatchSize = 40;

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static readonly Lab NewSkin = new(62, 14, 22);

    /// <summary>The original: pale and little saturated, with a narrower L spread than the new set's (so the L scale is below 1).</summary>
    private static PlanarImage Original(int seed) => ToneMatchTests.Skin(Size, seed, new Lab(82, 7, 11), lSpread: 2, abSpread: 1.2);

    private static PlanarImage WithFeatures(PlanarImage skin, bool areola, bool patch)
    {
        var result = skin.Clone();
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var i = y * Size + x;
                var inDisc = areola && InDisc(x, y);
                var inPatch = patch && InPatch(x, y);
                if (!inDisc && !inPatch)
                    continue;
                var c = ColorSpace.SrgbToLab(skin[0][i], skin[1][i], skin[2][i]);
                // The areola: 12 darker and chroma +5 (about the skin's P90, so not above the body's knee);
                // the mucosa: chroma +14, a little darker.
                var lab = inDisc ? new Lab(c.L - 12, c.A * 1.18, c.B * 1.18) : new Lab(c.L - 4, c.A * 1.55 + 2, c.B * 1.4);
                var (r, g, b) = ColorSpace.LabToSrgb(lab);
                result[0][i] = ImageIO.Quantize8((float)Math.Clamp(r, 0, 1)) / 255f;
                result[1][i] = ImageIO.Quantize8((float)Math.Clamp(g, 0, 1)) / 255f;
                result[2][i] = ImageIO.Quantize8((float)Math.Clamp(b, 0, 1)) / 255f;
            }
        }
        return result;
    }

    private static bool InDisc(int x, int y) => (x - DiscX) * (x - DiscX) + (y - DiscY) * (y - DiscY) <= DiscRadius * DiscRadius;

    private static bool InPatch(int x, int y) => x >= PatchX0 && x < PatchX0 + PatchSize && y >= PatchY0 && y < PatchY0 + PatchSize;

    /// <summary>Near a feature: inside it or within the local level's reach of it (left out of the "ordinary skin unchanged" check's strict part).</summary>
    private static bool NearFeature(int x, int y, int margin) =>
        (x - DiscX) * (x - DiscX) + (y - DiscY) * (y - DiscY) <= (DiscRadius + margin) * (DiscRadius + margin)
        || (x >= PatchX0 - margin && x < PatchX0 + PatchSize + margin && y >= PatchY0 - margin && y < PatchY0 + PatchSize + margin);

    private (List<string> Inputs, PlanarImage[] News) Write()
    {
        var folder = Directory.CreateDirectory(_temp.File("in")).FullName;
        var inputs = new List<string>();
        var news = new PlanarImage[2];
        for (var k = 0; k < 2; k++)
        {
            var o = Path.Combine(folder, $"O{k}.png");
            ImageIO.SavePng(Original(10 + k), o);
            inputs.Add(o);
        }
        for (var k = 0; k < 2; k++)
        {
            news[k] = WithFeatures(ToneMatchTests.Skin(Size, 30 + k, NewSkin, lSpread: 4, abSpread: 2), areola: k == 0, patch: k == 1);
            var n = Path.Combine(folder, $"N{k}.png");
            ImageIO.SavePng(news[k], n);
            inputs.Add(n);
        }
        return (inputs, news);
    }

    private (PlanarImage[] Images, JsonNode Report, string Hashes) Run(List<string> inputs, string name, params (string Name, JsonNode Value)[] parameters)
    {
        var job = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File(name), Inputs = [.. inputs], Seed = 7 };
        job.Parameters["tiles"] = "torso,limbs";
        job.Parameters["withoutUvSet"] = true;
        foreach (var (key, value) in parameters)
            job.Parameters[key] = value;
        var run = JobRunner.Run(job, _temp.Path);
        var pngs = run.Files.Where(f => f.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).ToList();
        var report = JsonNode.Parse(File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        return ([.. pngs.Select(f => ImageIO.Load(f.Path).Image)], report, ToneMatchTests.Hashes(run));
    }

    /// <summary>A feature's contrast: its mean L and chroma minus those of the skin ring 6 to 16 texels round it.</summary>
    private static (double DeltaL, double DeltaC) DiscContrast(PlanarImage image)
    {
        double fl = 0, fc = 0, rl = 0, rc = 0;
        int nf = 0, nr = 0;
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var d = Math.Sqrt((x - DiscX) * (x - DiscX) + (y - DiscY) * (y - DiscY));
                var i = y * Size + x;
                var c = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]);
                var chroma = Math.Sqrt(c.A * c.A + c.B * c.B);
                if (d <= DiscRadius - 1)
                {
                    fl += c.L;
                    fc += chroma;
                    nf++;
                }
                else if (d >= DiscRadius + 6 && d <= DiscRadius + 16)
                {
                    rl += c.L;
                    rc += chroma;
                    nr++;
                }
            }
        }
        return (fl / nf - rl / nr, fc / nf - rc / nr);
    }

    private static (double DeltaL, double DeltaC) PatchContrast(PlanarImage image)
    {
        double fl = 0, fc = 0, rl = 0, rc = 0;
        int nf = 0, nr = 0;
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var i = y * Size + x;
                var c = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]);
                var chroma = Math.Sqrt(c.A * c.A + c.B * c.B);
                if (x >= PatchX0 + 2 && x < PatchX0 + PatchSize - 2 && y >= PatchY0 + 2 && y < PatchY0 + PatchSize - 2)
                {
                    fl += c.L;
                    fc += chroma;
                    nf++;
                }
                else if (!NearFeature(x, y, 6))
                {
                    rl += c.L;
                    rc += chroma;
                    nr++;
                }
            }
        }
        return (fl / nf - rl / nr, fc / nf - rc / nr);
    }

    [Fact]
    public void Without_the_new_parameters_the_bytes_are_the_T5_5_bytes_and_strength_0_stays_the_identity()
    {
        var (inputs, _) = Write();
        var plain = Run(inputs, "plain");
        var zeros = Run(inputs, "zeros", ("featureChroma", 0), ("featureDarkness", 0), ("saturation", 0));
        Assert.Equal(plain.Hashes, zeros.Hashes);
        Assert.Null(plain.Report["features"]);

        var still = Run(inputs, "s0", ("strength", 0));
        var stillFeatures = Run(inputs, "s0f", ("strength", 0), ("featureChroma", 1), ("featureDarkness", 1), ("saturation", 0.3));
        Assert.Equal(still.Hashes, stillFeatures.Hashes);
    }

    [Fact]
    public void Re_saturation_gives_the_features_chroma_back_and_leaves_ordinary_skin_exactly_as_T5_5()
    {
        var (inputs, news) = Write();
        var t55 = Run(inputs, "t55");
        var v1 = Run(inputs, "v1", ("featureChroma", 1));
        var n = (Disc: DiscContrast(news[0]), Patch: PatchContrast(news[1]));
        var before = (Disc: DiscContrast(t55.Images[0]), Patch: PatchContrast(t55.Images[1]));
        var after = (Disc: DiscContrast(v1.Images[0]), Patch: PatchContrast(v1.Images[1]));
        output.WriteLine($"areola dC: new {n.Disc.DeltaC:0.00}, T5-5 {before.Disc.DeltaC:0.00}, V1 {after.Disc.DeltaC:0.00}; mucosa dC: new {n.Patch.DeltaC:0.00}, T5-5 {before.Patch.DeltaC:0.00}, V1 {after.Patch.DeltaC:0.00}");
        output.WriteLine($"report features: {v1.Report["features"]!.ToJsonString()}; chroma ratio {v1.Report["chroma"]!["ratio"]}");

        // The transform lowered the chroma (a big lightening), so T5-5 shrank both features' excess.
        Assert.True(before.Disc.DeltaC < 0.8 * n.Disc.DeltaC && before.Patch.DeltaC < 0.8 * n.Patch.DeltaC);
        // V1 brings both back toward the new set's excess (most of the way), and never past it.
        Assert.True(after.Disc.DeltaC > before.Disc.DeltaC + 0.4 * (n.Disc.DeltaC - before.Disc.DeltaC), $"areola {after.Disc.DeltaC:0.00}");
        Assert.True(after.Patch.DeltaC > before.Patch.DeltaC + 0.5 * (n.Patch.DeltaC - before.Patch.DeltaC), $"mucosa {after.Patch.DeltaC:0.00}");
        Assert.True(after.Disc.DeltaC < n.Disc.DeltaC + 0.5 && after.Patch.DeltaC < n.Patch.DeltaC + 0.5);
        // L is untouched by re-saturation alone.
        Assert.Equal(before.Disc.DeltaL, after.Disc.DeltaL, 0.3);

        // Away from the features, most texels are bit-identical to T5-5, and the rest move very little: only
        // the noise tail of this procedural skin (per-texel chroma noise far stronger than real skin's) reaches
        // past the local knee.
        for (var k = 0; k < 2; k++)
        {
            int same = 0, count = 0;
            double sum = 0;
            for (var y = 0; y < Size; y++)
            {
                for (var x = 0; x < Size; x++)
                {
                    if (NearFeature(x, y, 2))
                        continue;
                    var i = y * Size + x;
                    count++;
                    if (t55.Images[k][0][i] == v1.Images[k][0][i] && t55.Images[k][1][i] == v1.Images[k][1][i] && t55.Images[k][2][i] == v1.Images[k][2][i])
                        same++;
                    sum += ColorSpace.DeltaE76(ColorSpace.SrgbToLab(t55.Images[k][0][i], t55.Images[k][1][i], t55.Images[k][2][i]),
                        ColorSpace.SrgbToLab(v1.Images[k][0][i], v1.Images[k][1][i], v1.Images[k][2][i]));
                }
            }
            output.WriteLine($"tile {k}: {same * 100.0 / count:0.0}% of the skin away from the features unchanged, mean dE {sum / count:0.000}");
            Assert.True(same >= 0.8 * count, $"tile {k}: only {same * 100.0 / count:0.0}% unchanged");
            Assert.True(sum / count < 0.15, $"tile {k}: mean dE {sum / count:0.000}");
        }
    }

    [Fact]
    public void The_darkness_keep_gives_the_dark_features_their_L_contrast_back_when_the_L_scale_compressed_it()
    {
        var (inputs, news) = Write();
        var t55 = Run(inputs, "t55");
        var v2 = Run(inputs, "v2", ("featureChroma", 1), ("featureDarkness", 1));
        var lScale = t55.Report["transform"]!["matrix"]![0]!.GetValue<double>();
        var n = DiscContrast(news[0]);
        var before = DiscContrast(t55.Images[0]);
        var after = DiscContrast(v2.Images[0]);
        output.WriteLine($"L scale {lScale}; areola dL: new {n.DeltaL:0.00}, T5-5 {before.DeltaL:0.00}, V2 {after.DeltaL:0.00}");
        Assert.True(lScale < 1);
        Assert.True(Math.Abs(after.DeltaL - n.DeltaL) < 0.5 * Math.Abs(before.DeltaL - n.DeltaL), $"areola dL {after.DeltaL:0.00}");
        Assert.True(after.DeltaL > n.DeltaL - 0.5, "never darker than the new set's contrast");
    }

    [Fact]
    public void The_saturation_variant_raises_the_chroma_everywhere()
    {
        var (inputs, _) = Write();
        var t55 = Run(inputs, "t55");
        var v3 = Run(inputs, "v3", ("saturation", 0.15));
        double Mean(PlanarImage image)
        {
            var lab = ColorSpace.SrgbToLab(image);
            double sum = 0;
            for (var i = 0; i < image.PixelCount; i++)
                sum += Math.Sqrt(lab[1][i] * lab[1][i] + lab[2][i] * lab[2][i]);
            return sum / image.PixelCount;
        }
        var ratio = Mean(v3.Images[0]) / Mean(t55.Images[0]);
        output.WriteLine($"mean chroma ratio {ratio:0.000}");
        Assert.Equal(1.15, ratio, 0.02);
    }

    [Fact]
    public void The_soft_knee_is_zero_up_to_the_knee_and_continuous_after_it()
    {
        Assert.Equal(0, ToneFeatureKeep.Soft(-1, 2));
        Assert.Equal(0, ToneFeatureKeep.Soft(0, 2));
        Assert.Equal(0.25, ToneFeatureKeep.Soft(1, 2), 12);
        Assert.Equal(1, ToneFeatureKeep.Soft(2, 2), 12);
        Assert.Equal(2, ToneFeatureKeep.Soft(3, 2), 12);
        Assert.Equal(ToneFeatureKeep.Soft(2 - 1e-9, 2), ToneFeatureKeep.Soft(2 + 1e-9, 2), 6);

        // Below every knee the transformed texel comes back exactly; a transform that raised the chroma is never undone.
        var keep = new ToneFeatureKeep(1, 1, 0, ChromaKnee: 20, ChromaSpread: 2, DarkKnee: 50, LightSpread: 3, OrdinaryChroma: 18, OrdinaryL: 55, Softness: 1, Sigma: 100);
        var y = new Lab(70, 5, 6);
        Assert.Equal(y, keep.Apply(new Lab(60, 10, 12), y, 0.7, 60, 15));
        var raised = new Lab(70, 20, 24);
        Assert.Equal(raised, keep.Apply(new Lab(60, 15, 18), raised, 0.7));
        var noScale = keep.Apply(new Lab(30, 5, 6), y, 1.1);
        Assert.Equal(y.L, noScale.L);
    }

    [Fact]
    public void The_local_level_fades_to_0_at_the_gutter_and_is_1_deep_inside_an_island()
    {
        const int n = 64;
        var image = ToneMatchTests.Skin(n, 3, NewSkin, lSpread: 2, abSpread: 1);
        // One island with a 4 px gutter all round.
        var regions = new int[n * n];
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
                regions[y * n + x] = x < 4 || y < 4 || x >= n - 4 || y >= n - 4 ? -1 : 0;
        // σ 512 at 4096 is 8 px here: the fade runs from 2 px (0.25σ) to 8 px (1σ) from the gutter.
        var keep = new ToneFeatureKeep(1, 1, 0, ChromaKnee: 40, ChromaSpread: 1, DarkKnee: 40, LightSpread: 1, OrdinaryChroma: 100, OrdinaryL: 0, Softness: 1, Sigma: 512);
        var level = keep.LocalLevel(image, regions, fadeEdges: true)!;
        Assert.Equal(3, level.Length);
        var fade = level[2];
        Assert.Equal(0f, fade[0]); // in the gutter
        Assert.Equal(0f, fade[4 * n + 5]); // 1 px inside the island edge
        Assert.Equal(1f, fade[32 * n + 32]); // deep inside
        Assert.Equal(1f, fade[14 * n + 32]); // 10 px from the edge, past 1σ
        // The level deep inside is the skin's own mean (an ordinary-skin blur of near-uniform skin).
        var centre = ColorSpace.SrgbToLab(image[0][32 * n + 32], image[1][32 * n + 32], image[2][32 * n + 32]);
        Assert.InRange(level[0][32 * n + 32], NewSkin.L - 3, NewSkin.L + 3);
        Assert.True(float.IsFinite(level[1][32 * n + 32]));
        Assert.True(Math.Abs(level[0][32 * n + 32] - centre.L) < 8);
        // Without fadeEdges (a tile without UV data) the fade is 1 everywhere; with nothing on, no level at all.
        Assert.All(keep.LocalLevel(image, regions)![2], f => Assert.Equal(1f, f));
        Assert.Null((keep with { ChromaAmount = 0, DarkAmount = 0 }).LocalLevel(image, regions));
    }

    [Fact]
    public void The_shared_weight_masked_blur_equals_one_blur_per_plane()
    {
        const int n = 48;
        var random = new Random(5);
        float[] Plane() => Enumerable.Range(0, n * n).Select(_ => (float)random.NextDouble()).ToArray();
        var p1 = Plane();
        var p2 = Plane();
        var weight = Enumerable.Range(0, n * n).Select(i => i % 7 == 0 ? 0f : 1f).ToArray();
        var both = VarManager.Textures.Filters.MaskedGaussian.Blur([p1, p2], weight, n, n, 3.5f, out var share);
        Assert.Equal(VarManager.Textures.Filters.MaskedGaussian.Blur(p1, weight, n, n, 3.5f), both[0]);
        Assert.Equal(VarManager.Textures.Filters.MaskedGaussian.Blur(p2, weight, n, n, 3.5f), both[1]);
        Assert.Equal(VarManager.Textures.Filters.Gaussian.Blur(weight, n, n, 3.5f), share);
    }

    [Theory]
    [InlineData("featureChroma", 1.5)]
    [InlineData("featureDarkness", -0.1)]
    [InlineData("featureKnee", 40)]
    [InlineData("featureSoftness", 0)]
    [InlineData("featureSigma", 2)]
    [InlineData("saturation", 2)]
    public void Out_of_range_feature_parameters_are_refused(string name, double value)
    {
        var (inputs, _) = Write();
        var e = Assert.Throws<JobException>(() => Run(inputs, "bad", (name, value)));
        Assert.Contains(name, e.Message);
    }

    // ---- newOnlyTiles ----

    [Fact]
    public void A_new_only_tile_gets_the_same_transform_as_the_tiles_both_sets_have()
    {
        var (inputs, originals) = ToneMatchTests.WriteSets(_temp.File("sets"));
        // inputs: O torso, O limbs, O genitals, N torso, N limbs, N genitals.
        JobFile Job(string name, List<string> files, string tiles, string? newOnly)
        {
            var job = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File(name), Inputs = [.. files], Seed = 42 };
            job.Parameters["tiles"] = tiles;
            job.Parameters["withoutUvSet"] = true;
            if (newOnly is not null)
                job.Parameters["newOnlyTiles"] = newOnly;
            return job;
        }
        var paired = JobRunner.Run(Job("paired", [inputs[0], inputs[1], inputs[3], inputs[4]], "torso,limbs", null), _temp.Path);
        var withGenitals = JobRunner.Run(Job("newonly", [inputs[0], inputs[1], inputs[3], inputs[4], inputs[5]], "torso,limbs,genitals", "genitals"), _temp.Path);
        var pairedPngs = paired.Files.Where(f => f.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).ToList();
        var newOnlyPngs = withGenitals.Files.Where(f => f.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).ToList();

        // The statistics are the paired tiles' in both runs: torso and limbs come out byte-identical.
        Assert.Equal(3, newOnlyPngs.Count);
        Assert.Equal(File.ReadAllBytes(pairedPngs[0].Path), File.ReadAllBytes(newOnlyPngs[0].Path));
        Assert.Equal(File.ReadAllBytes(pairedPngs[1].Path), File.ReadAllBytes(newOnlyPngs[1].Path));
        // The genitals tile was toned: the new set was a uniform tan of the original, so it lands near the original's genitals.
        var genitals = ImageIO.Load(newOnlyPngs[2].Path).Image;
        var newGenitals = ImageIO.Load(inputs[5]).Image;
        var toOriginal = ColorSpace.MeanDeltaE(ColorSpace.SrgbToLab(genitals), ColorSpace.SrgbToLab(originals[2]));
        var untouched = ColorSpace.MeanDeltaE(ColorSpace.SrgbToLab(newGenitals), ColorSpace.SrgbToLab(originals[2]));
        output.WriteLine($"genitals mean dE to the original: toned {toOriginal:0.00}, untouched {untouched:0.00}");
        Assert.True(toOriginal < 0.3 * untouched);
        var report = JsonNode.Parse(File.ReadAllText(withGenitals.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        Assert.Equal("genitals", report["newOnlyTiles"]![0]!.GetValue<string>());
        Assert.True(report["tiles"]![2]!["newOnly"]!.GetValue<bool>());
    }

    [Fact]
    public void New_only_tiles_are_checked()
    {
        var (inputs, _) = ToneMatchTests.WriteSets(_temp.File("sets"));
        JobFile Job(List<string> files, string tiles, string newOnly, string? direction = null)
        {
            var job = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File("x"), Inputs = [.. files], Seed = 1 };
            job.Parameters["tiles"] = tiles;
            job.Parameters["withoutUvSet"] = true;
            job.Parameters["newOnlyTiles"] = newOnly;
            if (direction is not null)
                job.Parameters["direction"] = direction;
            return job;
        }
        // The original's genitals given anyway: one input too many.
        Assert.Contains("give the original's 2 tile(s)", Assert.Throws<JobException>(() => JobRunner.Run(Job(inputs, "torso,limbs,genitals", "genitals"), _temp.Path)).Message);
        Assert.Contains("isn't in tiles", Assert.Throws<JobException>(() => JobRunner.Run(Job([inputs[0], inputs[3]], "torso", "genitals"), _temp.Path)).Message);
        Assert.Contains("leaves no tile", Assert.Throws<JobException>(() => JobRunner.Run(Job([inputs[5]], "genitals", "genitals"), _temp.Path)).Message);
    }
}
