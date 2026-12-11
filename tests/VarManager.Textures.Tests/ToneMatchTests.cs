using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Tone;

namespace VarManager.Textures.Tests;

/// <summary>T5-1: robust skin statistics, the global transfer, the nail keep weight and the tone-match job, on procedural images.</summary>
public class ToneMatchTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static float Gaussian(Random random) =>
        (float)(Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()));

    /// <summary>A procedural "skin": smooth blotches plus fine noise around a base Lab colour, as sRGB.</summary>
    internal static PlanarImage Skin(int size, int seed, Lab baseColour, double lSpread = 4, double abSpread = 2, double correlation = 0.3)
    {
        var random = new Random(seed);
        var image = new PlanarImage(size, size, 3);
        double fx = 0.05 + 0.02 * random.NextDouble(), fy = 0.07 + 0.02 * random.NextDouble();
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var blotch = Math.Sin(x * fx) * Math.Cos(y * fy);
                var n1 = Gaussian(random);
                var n2 = Gaussian(random);
                var l = baseColour.L + lSpread * (0.6 * blotch + 0.8 * Gaussian(random));
                var a = baseColour.A + abSpread * n1;
                var b = baseColour.B + abSpread * (correlation * n1 + Math.Sqrt(1 - correlation * correlation) * n2);
                var (r, g, bb) = ColorSpace.LabToSrgb(new Lab(l, a, b));
                var i = y * size + x;
                image[0][i] = Quantize((float)r);
                image[1][i] = Quantize((float)g);
                image[2][i] = Quantize((float)bb);
            }
        }
        return image;
    }

    private static float Quantize(float v) => ImageIO.Quantize8(v) / 255f;

    /// <summary>Applies a Lab affine "tan" to an sRGB image (8-bit quantized), standing in for a darker set.</summary>
    internal static PlanarImage Tan(PlanarImage source, Func<Lab, Lab> tan)
    {
        var result = source.Clone();
        for (var i = 0; i < source.PixelCount; i++)
        {
            var (r, g, b) = ColorSpace.LabToSrgb(tan(ColorSpace.SrgbToLab(source[0][i], source[1][i], source[2][i])));
            result[0][i] = Quantize((float)r);
            result[1][i] = Quantize((float)g);
            result[2][i] = Quantize((float)b);
        }
        return result;
    }

    private static double MeanDeltaE(PlanarImage a, PlanarImage b) =>
        ColorSpace.MeanDeltaE(ColorSpace.SrgbToLab(a), ColorSpace.SrgbToLab(b));

    private static ToneStats Stats(params PlanarImage[] images)
    {
        var sampler = new ToneSampler();
        foreach (var image in images)
            sampler.Add(image, null);
        return sampler.Compute();
    }

    [Fact]
    public void Statistics_are_robust_to_outliers()
    {
        var random = new Random(7);
        var n = 20000;
        var l = new float[n];
        var a = new float[n];
        var b = new float[n];
        for (var i = 0; i < n; i++)
        {
            var outlier = i % 20 == 0; // 5%: a dark tattoo, strongly coloured
            l[i] = outlier ? 15 : 60 + 5 * Gaussian(random);
            a[i] = outlier ? 40 : 12 + 2 * Gaussian(random);
            b[i] = outlier ? -30 : 18 + 3 * Gaussian(random);
        }
        var stats = ToneSampler.Compute(l, a, b);
        Assert.Equal(n, stats.Samples);
        Assert.InRange(stats.Inliers, (int)(0.9 * n), n - n / 20); // outliers cut, with the far tails of the skin
        Assert.Equal(60, stats.Mean[0], 0.2);
        Assert.Equal(12, stats.Mean[1], 0.1);
        Assert.Equal(18, stats.Mean[2], 0.1);
        Assert.Equal(5, stats.Spread[0], 0.25);
        Assert.Equal(2, stats.Spread[1], 0.1);
        Assert.Equal(3, stats.Spread[2], 0.15);
    }

    [Fact]
    public void Trimmed_mean_cuts_each_end()
    {
        var sorted = Enumerable.Range(1, 20).Select(v => (float)v).ToArray();
        sorted[19] = 1000; // cut with 5% trim (one value per end)
        Assert.Equal(Enumerable.Range(2, 18).Average(), ToneSampler.TrimmedMean(sorted, 0.05), 6);
    }

    [Fact]
    public void Too_few_samples_are_refused()
    {
        Assert.Throws<InvalidOperationException>(() => ToneSampler.Compute(new float[10], new float[10], new float[10]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Matching_a_tanned_copy_brings_it_back(bool joint)
    {
        var original = Skin(128, 1, new Lab(68, 11, 16));
        var tanned = Tan(original, c => new Lab(0.9 * c.L - 6, c.A + 4, 1.1 * c.B + 7));
        var transform = ToneTransform.Fit(Stats(original), Stats(tanned), new ToneTransformOptions { JointAb = joint });
        var output = ToneApply.Apply(tanned, transform, null, new ToneApplyOptions { Seed = 3 });

        var before = MeanDeltaE(tanned, original);
        var after = MeanDeltaE(output, original);
        Assert.True(before > 8, $"the tan moved the colour by {before:0.00}");
        Assert.True(after < 1.0, $"mean dE after the match is {after:0.00}");
        Assert.True(ColorSpace.DeltaE76(Stats(output).MeanLab, Stats(original).MeanLab) < 0.3);
    }

    [Fact]
    public void Spread_ratio_is_clamped()
    {
        var original = Skin(96, 2, new Lab(65, 10, 15), lSpread: 2);
        var noisy = Skin(96, 3, new Lab(60, 12, 18), lSpread: 6);
        var transform = ToneTransform.Fit(Stats(original), Stats(noisy));
        Assert.True(transform.RawScales[0] < 0.6, $"raw L scale {transform.RawScales[0]}");
        Assert.Equal(ToneTransformOptions.DefaultMinScale, transform.Matrix[0], 9);
        Assert.True(transform.Clamped[0]);

        var loose = ToneTransform.Fit(Stats(original), Stats(noisy), new ToneTransformOptions { MinScale = 0.2 });
        Assert.Equal(loose.RawScales[0], loose.Matrix[0], 9);
        Assert.False(loose.Clamped[0]);
    }

    [Fact]
    public void Strength_zero_is_bit_identical_and_half_is_halfway()
    {
        var original = Skin(64, 4, new Lab(70, 9, 14));
        var tanned = Tan(original, c => new Lab(c.L - 10, c.A + 3, c.B + 8));
        var full = ToneTransform.Fit(Stats(original), Stats(tanned));
        var none = ToneTransform.Fit(Stats(original), Stats(tanned), new ToneTransformOptions { Strength = 0 });
        Assert.True(none.IsIdentity);
        var same = ToneApply.Apply(tanned, none, null, new ToneApplyOptions { Seed = 1 });
        Assert.Equal(ImageIO.EncodePng(tanned), ImageIO.EncodePng(same));

        var half = full.WithStrength(0.5);
        var mean = Stats(tanned).Mean;
        var target = full.Apply(mean);
        var halfway = half.Apply(mean);
        for (var c = 0; c < 3; c++)
            Assert.Equal(0.5 * (mean[c] + target[c]), halfway[c], 9);
    }

    [Fact]
    public void Joint_transfer_matches_the_ab_correlation()
    {
        var original = Skin(128, 5, new Lab(66, 10, 16), abSpread: 3, correlation: 0.7);
        var other = Skin(128, 6, new Lab(58, 13, 22), abSpread: 3, correlation: -0.3);
        var statsO = Stats(original);
        var separate = ToneApply.Apply(other, ToneTransform.Fit(statsO, Stats(other)), null, new ToneApplyOptions { Dither = false });
        // Turning r = -0.3 into 0.7 needs scales past the default clamp; with a loose clamp the joint
        // map matches the correlation, with the default one it still moves toward it.
        var loose = new ToneTransformOptions { JointAb = true, MinScale = 0.2, MaxScale = 4 };
        var joint = ToneApply.Apply(other, ToneTransform.Fit(statsO, Stats(other), loose), null, new ToneApplyOptions { Dither = false });
        var clamped = ToneApply.Apply(other, ToneTransform.Fit(statsO, Stats(other), new ToneTransformOptions { JointAb = true }), null, new ToneApplyOptions { Dither = false });
        var rSeparate = Stats(separate).CorrelationAb;
        var rJoint = Stats(joint).CorrelationAb;
        var rClamped = Stats(clamped).CorrelationAb;
        Assert.True(Math.Abs(rJoint - statsO.CorrelationAb) < 0.1, $"joint r {rJoint:0.00}, original {statsO.CorrelationAb:0.00}");
        Assert.True(Math.Abs(rSeparate - statsO.CorrelationAb) > 0.5, $"separate r {rSeparate:0.00}");
        Assert.True(rClamped > rSeparate + 0.2, $"clamped joint r {rClamped:0.00}, separate {rSeparate:0.00}");
    }

    [Fact]
    public void Kept_texels_are_bit_identical_and_the_feather_blends()
    {
        const int size = 64;
        var original = Skin(size, 8, new Lab(70, 9, 14));
        var tanned = Tan(original, c => new Lab(c.L - 12, c.A + 3, c.B + 9));
        var nails = new float[size * size];
        for (var y = 20; y < 30; y++)
            for (var x = 20; x < 34; x++)
                nails[y * size + x] = 1;
        var keep = ToneMasks.KeepWeight(nails, size, size, feather: 4)!;
        var output = ToneApply.Apply(tanned, ToneTransform.Fit(Stats(original), Stats(tanned)), keep, new ToneApplyOptions { Seed = 9 });
        var bytesIn = ImageIO.Load(new MemoryStream(ImageIO.EncodePng(tanned))).Image;
        var bytesOut = ImageIO.Load(new MemoryStream(ImageIO.EncodePng(output))).Image;
        for (var i = 0; i < nails.Length; i++)
        {
            var same = bytesIn[0][i] == bytesOut[0][i] && bytesIn[1][i] == bytesOut[1][i] && bytesIn[2][i] == bytesOut[2][i];
            if (nails[i] > 0)
                Assert.True(same, $"nail texel {i % size},{i / size} changed");
            Assert.InRange(keep[i], 0f, 1f);
        }
        Assert.Equal(1f, keep[25 * size + 20]);
        Assert.InRange(keep[25 * size + 18], 0.01f, 0.99f); // 2 texels out: in the feather
        Assert.Equal(0f, keep[25 * size + 15]); // 5 texels out: past it
        // Past the feather the skin moved back toward the original.
        Assert.True(Math.Abs(bytesOut[0][5 * size + 5] - original[0][5 * size + 5]) < Math.Abs(bytesIn[0][5 * size + 5] - original[0][5 * size + 5]));
    }

    [Fact]
    public void Stats_mask_skips_gutter_kept_and_excluded_texels()
    {
        const int size = 32;
        var island = new int[size * size];
        Array.Fill(island, -1);
        for (var y = 4; y < 28; y++)
            for (var x = 4; x < 28; x++)
                island[y * size + x] = 0;
        var keep = new float[size * size];
        keep[16 * size + 16] = 0.3f;
        var areola = new float[size * size];
        areola[10 * size + 10] = 0.1f;
        var mask = ToneMasks.StatsMask(size, size, island, keep, [areola], erosion: 1);
        Assert.Equal(0f, mask[0]);
        Assert.Equal(0f, mask[4 * size + 10]); // island edge, eroded
        Assert.Equal(1f, mask[6 * size + 6]);
        Assert.Equal(0f, mask[16 * size + 16]);
        Assert.Equal(0f, mask[10 * size + 10]);
    }

    [Fact]
    public void Flat_background_is_found_and_left_alone()
    {
        const int size = 64;
        var image = new PlanarImage(size, size, 3);
        var island = Skin(size, 11, new Lab(68, 10, 15));
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < size * size; i++)
            {
                int x = i % size, y = i / size;
                var inside = (x - 32) * (x - 32) + (y - 32) * (y - 32) < 20 * 20;
                image[c][i] = inside ? island[c][i] : (i * 7 % 5) / 255f; // near-black gutter, a little JPEG-like noise
            }
        }
        var background = ToneMasks.FlatBackground(image)!;
        Assert.Equal(1f, background[0]);
        Assert.Equal(1f, background[2 * size + 60]);
        Assert.Equal(0f, background[32 * size + 32]);
        var original = Skin(size, 12, new Lab(72, 8, 13));
        var output = ToneApply.Apply(image, ToneTransform.Fit(Stats(original), Stats(island)), background, new ToneApplyOptions { Seed = 2 });
        for (var i = 0; i < background.Length; i++)
        {
            if (background[i] > 0)
                Assert.Equal(image[0][i], output[0][i]);
        }
        Assert.NotEqual(image[0][32 * size + 32], output[0][32 * size + 32]);

        Assert.Null(ToneMasks.FlatBackground(island)); // no colour covers a quarter of a skin border
    }

    [Fact]
    public void A_flat_skin_coloured_gutter_is_not_a_background()
    {
        const int size = 64;
        var skin = Skin(size, 13, new Lab(68, 10, 15), lSpread: 1.5, abSpread: 1);
        var image = skin.Clone();
        var flat = ColorSpace.LabToSrgb(new Lab(68, 10, 15));
        for (var i = 0; i < size * size; i++)
        {
            int x = i % size, y = i / size;
            if ((x - 32) * (x - 32) + (y - 32) * (y - 32) >= 30 * 30) // about 30% gutter
            {
                image[0][i] = Quantize((float)flat.R);
                image[1][i] = Quantize((float)flat.G);
                image[2][i] = Quantize((float)flat.B);
            }
        }
        Assert.Null(ToneMasks.FlatBackground(image));

        // The job then edits every texel and says so.
        var folder = _temp.File("in");
        Directory.CreateDirectory(folder);
        string o = Path.Combine(folder, "O.png"), n = Path.Combine(folder, "N.png");
        ImageIO.SavePng(Skin(size, 14, new Lab(72, 9, 13)), o);
        ImageIO.SavePng(image, n);
        var result = JobRunner.Run(Job(_temp.File("out"), [o, n], ("withoutUvSet", true), ("tiles", "torso")), _temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        Assert.Contains(report["notes"]!.AsArray(), x => x!.GetValue<string>().Contains("no flat background"));
    }

    [Fact]
    public void Job_refuses_statistics_that_are_not_skin_and_writes_nothing()
    {
        // 60% of each tile is a black/white checkerboard: no flat background, and it gets counted.
        var (inputs, _) = WriteSets(_temp.File("in"), 32);
        for (var k = 0; k < 6; k++)
        {
            var image = ImageIO.Load(inputs[k]).Image;
            for (var i = 0; i < image.PixelCount; i++)
            {
                int x = i % 32, y = i / 32;
                if (y < 19)
                {
                    var v = (x + y) % 2 == 0 ? 0f : 1f;
                    image[0][i] = image[1][i] = image[2][i] = v;
                }
            }
            ImageIO.SavePng(image, inputs[k]);
        }
        var output = _temp.File("out");
        var e = Assert.Throws<JobException>(() => JobRunner.Run(Job(output, inputs, ("withoutUvSet", true)), _temp.Path));
        Assert.Contains("don't look like skin", e.Message);
        Assert.False(Directory.Exists(output) && Directory.EnumerateFiles(output).Any());
    }

    [Fact]
    public void A_failing_tile_writes_nothing()
    {
        var (inputs, _) = WriteSets(_temp.File("in"), 32);
        var grey = ImageIO.Load(inputs[5]).Image;
        ImageIO.SavePng(PlanarImage.FromPlanes(32, 32, grey[0]), inputs[5]); // the new set's genitals tile, greyscale
        var output = _temp.File("out");
        Assert.Throws<JobException>(() => JobRunner.Run(Job(output, inputs, ("withoutUvSet", true)), _temp.Path));
        Assert.False(Directory.Exists(output) && Directory.EnumerateFiles(output).Any());
    }

    [Fact]
    public void Joint_transfer_falls_back_to_separate_scales_on_a_degenerate_covariance()
    {
        var o = new ToneStats([65, 10, 15], [65, 10, 15], [4, 2, 3], 0.3, 1000, 1000);
        var flatA = new ToneStats([60, 12, 18], [60, 12, 18], [4, 0, 3], 0.0, 1000, 1000);
        var transform = ToneTransform.Fit(o, flatA, new ToneTransformOptions { JointAb = true });
        Assert.True(transform.JointFellBack);
        Assert.False(ToneTransform.Fit(o, o, new ToneTransformOptions { JointAb = true }).JointFellBack);
        Assert.False(ToneTransform.Fit(o, flatA).JointFellBack); // not asked for
    }

    [Fact]
    public void Implausible_statistics_are_named()
    {
        Assert.Empty(new ToneStats([65, 10, 15], [65, 10, 15], [4, 2, 3], 0.3, 1000, 1000).Implausibilities());
        Assert.Equal(3, new ToneStats([5, 10, 15], [5, 10, 15], [30, 2, 3], 0.3, 1000, 400).Implausibilities().Count);
        Assert.Single(new ToneStats([53, 0, 0], [100, 0, 0], [0.0, 0, 0], -1, 1000, 900).Implausibilities()); // flat colours only
    }

    [Fact]
    public void Dither_stream_comes_from_the_tile_name()
    {
        Assert.Equal(ToneMatchJob.DitherStream("torso"), ToneMatchJob.DitherStream("Torso"));
        Assert.Equal(3, ToneMatchJob.BodyTiles.Select(ToneMatchJob.DitherStream).Distinct().Count());
    }

    [Fact]
    public void Dither_is_triangular_and_seeded()
    {
        var values = Enumerable.Range(0, 100000).Select(i => ToneApply.Triangular(5, 0, (uint)i, 0)).ToArray();
        Assert.All(values, v => Assert.InRange(v, -1f, 1f));
        Assert.Equal(0, values.Average(), 0.01);
        Assert.Equal(1 / 6.0, values.Average(v => v * v), 0.01); // variance of the triangular -1..1
        Assert.NotEqual(ToneApply.Triangular(5, 0, 1, 0), ToneApply.Triangular(6, 0, 1, 0));
        Assert.NotEqual(ToneApply.Triangular(5, 0, 1, 0), ToneApply.Triangular(5, 1, 1, 0));
    }

    // ---- the job ----

    internal static (List<string> Inputs, PlanarImage[] Originals) WriteSets(string folder, int size = 64)
    {
        Directory.CreateDirectory(folder);
        var bases = new[] { new Lab(70, 9, 14), new Lab(67, 10, 15), new Lab(62, 12, 13) };
        var originals = new PlanarImage[3];
        var inputs = new List<string>();
        var news = new List<string>();
        var names = new[] { "torso", "limbs", "genitals" };
        for (var k = 0; k < 3; k++)
        {
            originals[k] = Skin(size, 20 + k, bases[k]);
            var o = Path.Combine(folder, "O", names[k] + "D.png");
            var n = Path.Combine(folder, "N", names[k] + "D.png");
            Directory.CreateDirectory(Path.GetDirectoryName(o)!);
            Directory.CreateDirectory(Path.GetDirectoryName(n)!);
            ImageIO.SavePng(originals[k], o);
            ImageIO.SavePng(Tan(originals[k], c => new Lab(0.92 * c.L - 7, c.A + 3, 1.15 * c.B + 6)), n);
            inputs.Add(o);
            news.Add(n);
        }
        inputs.AddRange(news);
        return (inputs, originals);
    }

    private static JobFile Job(string output, IEnumerable<string> inputs, params (string Name, JsonNode Value)[] parameters)
    {
        var job = new JobFile { Type = ToneMatchJob.TypeName, Output = output, Inputs = [.. inputs], Seed = 42 };
        foreach (var (name, value) in parameters)
            job.Parameters[name] = value;
        return job;
    }

    [Fact]
    public void Job_matches_all_three_tiles_with_one_transform_and_is_reproducible()
    {
        var (inputs, originals) = WriteSets(_temp.File("in"));
        var first = JobRunner.Run(Job(_temp.File("out1"), inputs, ("withoutUvSet", true)), _temp.Path);
        var second = JobRunner.Run(Job(_temp.File("out2"), inputs, ("withoutUvSet", true)), _temp.Path);
        var pngs = first.Files.Where(f => f.Path.EndsWith(".png")).ToList();
        Assert.Equal(3, pngs.Count);
        Assert.Equal(pngs.Select(f => File.ReadAllBytes(f.Path)), second.Files.Where(f => f.Path.EndsWith(".png")).Select(f => File.ReadAllBytes(f.Path)));
        Assert.StartsWith("torsoD_tone_", Path.GetFileName(pngs[0].Path));

        for (var k = 0; k < 3; k++)
        {
            var output = ImageIO.Load(pngs[k].Path).Image;
            var dE = MeanDeltaE(output, originals[k]);
            Assert.True(dE < 1.5, $"tile {k}: mean dE {dE:0.00}");
        }
        var report = JsonNode.Parse(File.ReadAllText(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        Assert.True(report["meanDeltaE"]!["newToOriginal"]!.GetValue<double>() > 8);
        Assert.True(report["meanDeltaE"]!["resultToOriginal"]!.GetValue<double>() < 0.5);
        Assert.Contains("No UV set", report["notes"]![0]!.GetValue<string>());

        var otherSeed = Job(_temp.File("out3"), inputs, ("withoutUvSet", true));
        otherSeed.Seed = 43;
        var third = JobRunner.Run(otherSeed, _temp.Path);
        Assert.NotEqual(File.ReadAllBytes(pngs[0].Path), File.ReadAllBytes(third.Files[0].Path));
    }

    [Fact]
    public void Job_strength_zero_writes_the_new_set_unchanged()
    {
        var (inputs, _) = WriteSets(_temp.File("in"), 32);
        var result = JobRunner.Run(Job(_temp.File("out"), inputs, ("withoutUvSet", true), ("strength", 0)), _temp.Path);
        for (var k = 0; k < 3; k++)
            Assert.Equal(File.ReadAllBytes(inputs[3 + k]), File.ReadAllBytes(result.Files[k].Path));
    }

    [Fact]
    public void Job_on_one_tile_with_the_synthetic_uv_set_pads_and_reports()
    {
        const int size = 128;
        var (figure, uv) = SyntheticBody.Write(_temp.File("daz"));
        var original = Skin(size, 30, new Lab(70, 9, 14));
        var tanned = Tan(original, c => new Lab(c.L - 9, c.A + 3, c.B + 7));
        Directory.CreateDirectory(_temp.File("in"));
        string o = _temp.File(Path.Combine("in", "O.png")), n = _temp.File(Path.Combine("in", "N.png"));
        ImageIO.SavePng(original, o);
        ImageIO.SavePng(tanned, n);
        var result = JobRunner.Run(Job(_temp.File("out"), [o, n, figure, uv], ("tiles", "torso")), _temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(result.Files[1].Path))!;
        var tile = report["tiles"]![0]!;
        Assert.True(tile["uvData"]!.GetValue<bool>());
        Assert.True(tile["statsTexels"]!.GetValue<int>() > 100);
        Assert.True(report["meanDeltaE"]!["resultToOriginal"]!.GetValue<double>() < 0.5);
        Assert.Contains(report["notes"]!.AsArray(), n => n!.GetValue<string>().Contains("areola")); // the synthetic mesh has no eyes for the landmarks

        // Padding: the gutter round the islands was rebuilt from island colour, so padding the output
        // again changes it by no more than rounding; the input's gutter (plain noise) changes a lot.
        var source = new Uv.UvMapSource(figure, uv);
        var maps = Uv.UvTileMapBuilder.Build(source.Geometry, source.UvSet, Uv.VamTileTable.Default["torso"], size);
        static float Repad(PlanarImage image, int[] island)
        {
            var copy = image.Clone();
            Uv.EdgePadding.Apply(copy, island);
            return copy.Planes.Zip(image.Planes).Max(p => p.First.Zip(p.Second).Max(v => Math.Abs(v.First - v.Second)));
        }
        Assert.True(Repad(ImageIO.Load(result.Files[0].Path).Image, maps.Island) <= 1.5f / 255f);
        Assert.True(Repad(tanned, maps.Island) > 10f / 255f);
    }

    [Theory]
    [InlineData("tiles", "face")]
    [InlineData("tiles", "torso,torso")]
    [InlineData("strength", "1.5")]
    [InlineData("abTransfer", "rotate")]
    [InlineData("minScale", "1.2")]
    [InlineData("maxScale", "0.9")]
    [InlineData("trim", "0.5")]
    [InlineData("outlierSigma", "0")]
    [InlineData("feather", "-1")]
    [InlineData("bitDepth", "12")]
    public void Job_refuses_bad_parameters(string name, string value)
    {
        var (inputs, _) = WriteSets(_temp.File("in"), 16);
        var job = Job(_temp.File("out"), inputs, ("withoutUvSet", true), (name, value));
        Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
    }

    [Fact]
    public void Job_needs_the_uv_set_unless_told_otherwise()
    {
        var (inputs, _) = WriteSets(_temp.File("in"), 16);
        var e = Assert.Throws<JobException>(() => JobRunner.Run(Job(_temp.File("out"), inputs), _temp.Path));
        Assert.Contains("withoutUvSet", e.Message);
        Assert.Throws<JobException>(() => JobRunner.Run(Job(_temp.File("out"), inputs.Take(5), ("withoutUvSet", true)), _temp.Path));
        Assert.Throws<JobException>(() => JobRunner.Run(Job(_temp.File("out"), inputs, ("tiles", "torso,limbs"), ("withoutUvSet", true)), _temp.Path));
    }

    /// <summary>The PNG content hashes (first 16 hex digits) a job wrote, in order.</summary>
    internal static string Hashes(JobResult result) => string.Join(",", result.Files.Where(f => f.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        .Select(f => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f.Path)))[..16]));

    /// <summary>
    /// T5-5: direction face with abTransfer separate and joint writes the bytes it wrote before T5-5
    /// (hashes recorded on main before the change).
    /// </summary>
    [RecordedBytesTheory]
    [InlineData("separate", "eb3f8a2d5237fd2b")]
    [InlineData("joint", "c979047d71c4e179")]
    public void Face_direction_with_separate_or_joint_writes_the_previous_bytes(string ab, string expected)
    {
        var (inputs, _) = WriteSets(_temp.File("in"));
        var face = Skin(64, 77, new Lab(70, 11, 15));
        var facePath = _temp.File(Path.Combine("in", "faceD.png"));
        ImageIO.SavePng(face, facePath);
        var job = Job(_temp.File("out"), [.. inputs, facePath], ("withoutUvSet", true), ("direction", "face"), ("abTransfer", ab));
        Assert.Equal(expected, Hashes(JobRunner.Run(job, _temp.Path)));
    }
}
