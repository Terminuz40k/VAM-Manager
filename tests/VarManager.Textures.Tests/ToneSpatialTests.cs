using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Tone;

namespace VarManager.Textures.Tests;

/// <summary>T5-2: the spatial tone match (base from O, detail from N, per island) and the mix, on procedural images.</summary>
public class ToneSpatialTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static float Quantize(float v) => ImageIO.Quantize8(v) / 255f;

    /// <summary>
    /// A procedural skin as sRGB: a base Lab colour, a smooth large-scale tone map <paramref name="tone"/>
    /// (the low frequencies the spatial mode carries across) and fine seeded detail.
    /// </summary>
    private static PlanarImage Skin(int size, int seed, Lab baseColour, Func<double, double, Lab> tone, double detail = 3)
    {
        var random = new Random(seed);
        var image = new PlanarImage(size, size, 3);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var t = tone((double)x / size, (double)y / size);
                var n = random.NextDouble() - 0.5;
                var m = random.NextDouble() - 0.5;
                var lab = new Lab(baseColour.L + t.L + 2 * detail * n, baseColour.A + t.A + detail * m, baseColour.B + t.B + 0.7 * detail * (n + m));
                var (r, g, b) = ColorSpace.LabToSrgb(lab);
                var i = y * size + x;
                image[0][i] = Quantize((float)r);
                image[1][i] = Quantize((float)g);
                image[2][i] = Quantize((float)b);
            }
        }
        return image;
    }

    private static Lab Flat(double u, double v) => new(0, 0, 0);

    /// <summary>A blush: a soft warm bump on one side.</summary>
    private static Lab Blush(double u, double v)
    {
        var d = Math.Exp(-((u - 0.3) * (u - 0.3) + (v - 0.35) * (v - 0.35)) / 0.05);
        return new Lab(-4 * d, 9 * d, 3 * d);
    }

    /// <summary>A tan line: the lower part darker and warmer, with a soft edge.</summary>
    private static Lab TanLine(double u, double v)
    {
        var t = 1 / (1 + Math.Exp(-(v - 0.6) / 0.07));
        return new Lab(-8 * t, 2 * t, 6 * t);
    }

    private static JobFile Job(string output, IEnumerable<string> inputs, params (string Name, JsonNode Value)[] parameters)
    {
        var job = new JobFile { Type = ToneMatchJob.TypeName, Output = output, Inputs = [.. inputs], Seed = 7 };
        foreach (var (name, value) in parameters)
            job.Parameters[name] = value.DeepClone();
        return job;
    }

    private (string O, string N, PlanarImage Original, PlanarImage New) WritePair(string name, int size = 128)
    {
        var folder = _temp.File(name);
        Directory.CreateDirectory(folder);
        var original = Skin(size, 11, new Lab(72, 9, 13), Blush);
        var incoming = Skin(size, 12, new Lab(60, 12, 21), TanLine, detail: 4);
        string o = Path.Combine(folder, "torsoO.png"), n = Path.Combine(folder, "torsoN.png");
        ImageIO.SavePng(original, o);
        ImageIO.SavePng(incoming, n);
        return (o, n, original, incoming);
    }

    private PlanarImage RunTorso(string o, string n, string output, params (string Name, JsonNode Value)[] parameters)
    {
        var all = new List<(string, JsonNode)> { ("tiles", "torso"), ("withoutUvSet", true) };
        all.AddRange(parameters);
        var result = JobRunner.Run(Job(_temp.File(output), [o, n], [.. all]), _temp.Path);
        return ImageIO.Load(result.Files.First(f => f.Path.EndsWith(".png")).Path).Image;
    }

    private static PlanarImage LowPass(PlanarImage srgb, float sigma)
    {
        var lab = ColorSpace.SrgbToLab(srgb);
        var result = lab.CreateLike();
        for (var c = 0; c < 3; c++)
            Gaussian.Blur(lab[c], result[c], lab.Width, lab.Height, sigma);
        return result;
    }

    private static PlanarImage HighPass(PlanarImage srgb, float sigma)
    {
        var lab = ColorSpace.SrgbToLab(srgb);
        var low = LowPass(srgb, sigma);
        var result = lab.CreateLike();
        for (var c = 0; c < 3; c++)
            for (var i = 0; i < lab.PixelCount; i++)
                result[c][i] = lab[c][i] - low[c][i];
        return result;
    }

    // ---- the region blur ----

    [Fact]
    public void Region_blur_equals_the_masked_blur_of_each_region_alone()
    {
        const int w = 90, h = 70;
        var random = new Random(3);
        var image = new PlanarImage(w, h, 3);
        foreach (var plane in image.Planes)
            for (var i = 0; i < plane.Length; i++)
                plane[i] = (float)random.NextDouble();
        var regions = new int[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                regions[y * w + x] = x < 3 || y < 2 ? -1 : x < 40 ? 0 : x < 44 ? -1 : y < 35 ? 5 : 2;
        var result = ToneSpatial.RegionBlur(image, regions, 6);
        foreach (var id in new[] { 0, 2, 5 })
        {
            var weight = regions.Select(r => r == id ? 1f : 0f).ToArray();
            var reference = MaskedGaussian.Blur(image, weight, 6);
            for (var c = 0; c < 3; c++)
                for (var i = 0; i < regions.Length; i++)
                    if (regions[i] == id)
                        Assert.Equal(reference[c][i], result[c][i], 1e-5f);
        }
        for (var c = 0; c < 3; c++)
            for (var i = 0; i < regions.Length; i++)
                if (regions[i] < 0)
                    Assert.Equal(image[c][i], result[c][i]);
    }

    [Fact]
    public void Region_blur_takes_nothing_from_the_gutter_or_a_neighbouring_island()
    {
        const int w = 80, h = 40;
        var regions = new int[w * h];
        var plain = new PlanarImage(w, h, 1);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                regions[i] = x < 38 ? 0 : x < 40 ? -1 : 1; // island 0 | 2 px gutter | island 1
                plain[0][i] = 0.5f + 0.01f * (x % 3);
            }
        var loud = plain.Clone();
        for (var i = 0; i < regions.Length; i++)
            if (regions[i] != 0)
                loud[0][i] = regions[i] < 0 ? 1e3f : -1e3f; // a strongly coloured gutter and neighbour
        var a = ToneSpatial.RegionBlur(plain, regions, 8);
        var b = ToneSpatial.RegionBlur(loud, regions, 8);
        for (var i = 0; i < regions.Length; i++)
            if (regions[i] == 0)
                Assert.Equal(a[0][i], b[0][i]);

        // A blur masked only by "island or not" would mix the neighbour in: the check above is sensitive.
        var islandWeight = regions.Select(r => r >= 0 ? 1f : 0f).ToArray();
        var mixed = MaskedGaussian.Blur(loud, islandWeight, 8);
        Assert.True(Math.Abs(mixed[0][20 * w + 37] - a[0][20 * w + 37]) > 1);
    }

    [Fact]
    public void Base_shift_is_zero_where_either_set_has_no_region()
    {
        var o = Skin(32, 1, new Lab(70, 10, 14), Flat);
        var n = Skin(32, 2, new Lab(60, 12, 20), Flat);
        var regionsO = Enumerable.Repeat(0, 32 * 32).ToArray();
        var regionsN = (int[])regionsO.Clone();
        regionsO[5] = -1;
        regionsN[9] = -1;
        regionsN[10] = 3;
        var shift = ToneSpatial.BaseShift(o, regionsO, n, regionsN, 4);
        foreach (var i in new[] { 5, 9, 10 })
            Assert.All(shift, p => Assert.Equal(0f, p[i]));
        Assert.True(shift[0][100] > 5); // O is lighter: the shift raises L
        Assert.Throws<ArgumentException>(() => ToneSpatial.BaseShift(o, regionsO, Skin(16, 2, new Lab(60, 12, 20), Flat), regionsN, 4));
    }

    // ---- the job ----

    [Fact]
    public void Mix_zero_is_byte_identical_to_the_global_mode()
    {
        var (o, n, _, _) = WritePair("in");
        var reference = JobRunner.Run(Job(_temp.File("ref"), [o, n], ("tiles", "torso"), ("withoutUvSet", true)), _temp.Path);
        var refPng = File.ReadAllBytes(reference.Files[0].Path);
        foreach (var (name, parameters) in new (string, (string, JsonNode)[])[]
        {
            ("mix0", [("mix", 0)]),
            ("global", [("mode", "global")]),
            ("globalmix0", [("mode", "global"), ("mix", 0.0)]),
        })
        {
            var all = new List<(string, JsonNode)> { ("tiles", "torso"), ("withoutUvSet", true) };
            all.AddRange(parameters);
            var result = JobRunner.Run(Job(_temp.File(name), [o, n], [.. all]), _temp.Path);
            Assert.Equal(refPng, File.ReadAllBytes(result.Files[0].Path));
            Assert.Equal(Path.GetFileName(reference.Files[0].Path), Path.GetFileName(result.Files[0].Path));
        }
        var report = JsonNode.Parse(File.ReadAllText(reference.Files[1].Path))!;
        Assert.Equal("global", report["mode"]!.GetValue<string>());
        Assert.Null(report["mix"]);
    }

    [Fact]
    public void Mix_one_carries_the_original_tone_map_and_keeps_the_new_detail()
    {
        // σ_tone 128 at 4096 is 8 texels at 256; the blush and the tan line are broader than that.
        const int size = 256;
        var (o, n, original, incoming) = WritePair("in", size);
        var global = RunTorso(o, n, "global");
        var spatial = RunTorso(o, n, "spatial", ("mode", "spatial"), ("spatialSigma", 128));
        var sigma = ToneMasks.Scaled(128, size);

        // Low-pass of the output against the low-pass of the original (the tone map), measured with a
        // plain Gaussian here: the whole tile is one region without UV data.
        double LowDelta(PlanarImage image) => ColorSpace.MeanDeltaE(LowPass(image, sigma), LowPass(original, sigma));
        double HighDelta(PlanarImage image, PlanarImage reference) => ColorSpace.MeanDeltaE(HighPass(image, sigma), HighPass(reference, sigma));
        var lowSpatial = LowDelta(spatial);
        var lowGlobal = LowDelta(global);
        var lowNew = LowDelta(incoming);
        var highSpatial = HighDelta(spatial, incoming);
        var highToOriginal = HighDelta(spatial, original);
        Console.WriteLine($"low-pass dE to original: new {lowNew:0.000}, global {lowGlobal:0.000}, spatial {lowSpatial:0.000}; high-pass dE spatial to new {highSpatial:0.000}, to original {highToOriginal:0.000}");
        Assert.True(lowNew > 8, $"low-pass dE new set to original {lowNew:0.00}");
        Assert.True(lowGlobal > 2, $"the global mode can't carry the blush and the tan line: low-pass dE {lowGlobal:0.00}");
        Assert.True(lowSpatial < 0.5, $"low-pass dE spatial to original {lowSpatial:0.00}");
        Assert.True(highSpatial < 0.6, $"high-pass dE spatial to new set {highSpatial:0.00}");
        Assert.True(highToOriginal > 3, $"the detail is the new set's, not the original's ({highToOriginal:0.00})");
    }

    [Fact]
    public void Mix_half_is_halfway_and_the_run_is_reproducible()
    {
        var (o, n, _, _) = WritePair("in");
        var global = ColorSpace.SrgbToLab(RunTorso(o, n, "g"));
        var spatial = ColorSpace.SrgbToLab(RunTorso(o, n, "s", ("mode", "spatial")));
        var half = RunTorso(o, n, "h", ("mode", "spatial"), ("mix", 0.5));
        var again = RunTorso(o, n, "h2", ("mode", "spatial"), ("mix", 0.5));
        for (var c = 0; c < 3; c++)
            Assert.Equal(half[c], again[c]);
        var halfLab = ColorSpace.SrgbToLab(half);
        var expected = global.CreateLike();
        for (var c = 0; c < 3; c++)
            for (var i = 0; i < global.PixelCount; i++)
                expected[c][i] = 0.5f * (global[c][i] + spatial[c][i]);
        var dE = ColorSpace.MeanDeltaE(halfLab, expected);
        Assert.True(dE < 0.6, $"mix 0.5 is {dE:0.00} from halfway");
        Assert.True(ColorSpace.MeanDeltaE(global, spatial) > 3);
    }

    [Fact]
    public void Spatial_strength_zero_writes_the_new_set_unchanged()
    {
        var (o, n, _, _) = WritePair("in", 32);
        var result = JobRunner.Run(Job(_temp.File("out"), [o, n], ("tiles", "torso"), ("withoutUvSet", true), ("mode", "spatial"), ("strength", 0)), _temp.Path);
        Assert.Equal(File.ReadAllBytes(n), File.ReadAllBytes(result.Files[0].Path));
    }

    [Fact]
    public void Spatial_report_names_the_mode_and_mix()
    {
        var (o, n, _, _) = WritePair("in", 32);
        var result = JobRunner.Run(Job(_temp.File("out"), [o, n], ("tiles", "torso"), ("withoutUvSet", true), ("mode", "spatial"), ("mix", 0.25)), _temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(result.Files[1].Path))!;
        Assert.Equal("mix", report["mode"]!.GetValue<string>());
        Assert.Equal(0.25, report["mix"]!.GetValue<double>());
        Assert.Equal(60, report["spatialSigma"]!.GetValue<double>());
    }

    [Theory]
    [InlineData("mode", "local")]
    [InlineData("mix", "1.5")]
    [InlineData("mix", "-0.1")]
    [InlineData("mix", "0.5")]          // mode global (the default) with a mix
    [InlineData("spatialSigma", "2")]
    [InlineData("spatialSigma", "60")]  // means nothing in the global mode
    public void Job_refuses_bad_spatial_parameters(string name, string value)
    {
        var (o, n, _, _) = WritePair("in", 16);
        var job = Job(_temp.File("out"), [o, n], ("tiles", "torso"), ("withoutUvSet", true), (name, value));
        Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
    }

    [Fact]
    public void Spatial_mode_refuses_mix_zero_and_tiles_of_different_sizes()
    {
        var (o, n, _, _) = WritePair("in", 32);
        Assert.Throws<JobException>(() => JobRunner.Run(Job(_temp.File("a"), [o, n], ("tiles", "torso"), ("withoutUvSet", true), ("mode", "spatial"), ("mix", 0)), _temp.Path));
        Directory.CreateDirectory(_temp.File("smaller"));
        var small = _temp.File(Path.Combine("smaller", "small.png"));
        ImageIO.SavePng(Skin(16, 3, new Lab(60, 12, 20), Flat), small);
        var e = Assert.Throws<JobException>(() => JobRunner.Run(Job(_temp.File("b"), [o, small], ("tiles", "torso"), ("withoutUvSet", true), ("mode", "spatial")), _temp.Path));
        Assert.Contains("one size", e.Message);
        Assert.False(Directory.Exists(_temp.File("b")) && Directory.EnumerateFiles(_temp.File("b")).Any());
    }

    /// <summary>
    /// Padding check with the synthetic UV set: a loud gutter in both sets, and a red strip on the
    /// neighbouring island of the original next to the left island, change nothing on the left
    /// island; the gutter is still rebuilt from the islands.
    /// </summary>
    [Fact]
    public void No_gutter_or_neighbour_bleed_into_island_texels()
    {
        const int size = 128;
        var (figure, uv) = SyntheticBody.Write(_temp.File("daz"));
        var source = new Uv.UvMapSource(figure, uv);
        var maps = Uv.UvTileMapBuilder.Build(source.Geometry, source.UvSet, Uv.VamTileTable.Default["torso"], size);
        var island = maps.Island;
        // The island of the left half (bottom left of the texture) and the one to its right.
        var left = island[(int)(0.5 * size) * size + (int)(0.25 * size)];
        var right = island[(int)(0.5 * size) * size + (int)(0.75 * size)];
        Assert.True(left >= 0 && right >= 0 && left != right);

        var original = Skin(size, 21, new Lab(72, 9, 13), Blush);
        var incoming = Skin(size, 22, new Lab(60, 12, 21), TanLine, detail: 4);
        var loudO = original.Clone();
        var loudN = incoming.Clone();
        var leftMaxX = Enumerable.Range(0, island.Length).Where(i => island[i] == left).Max(i => i % size);
        for (var i = 0; i < island.Length; i++)
        {
            if (island[i] < 0)
            {
                (loudO[0][i], loudO[1][i], loudO[2][i]) = (0f, 1f, 0f);
                (loudN[0][i], loudN[1][i], loudN[2][i]) = (1f, 0f, 1f);
            }
            else if (island[i] == right && i % size < leftMaxX + 16)
            {
                (loudO[0][i], loudO[1][i], loudO[2][i]) = (1f, 0f, 0f);
            }
        }
        Directory.CreateDirectory(_temp.File("in"));
        string Save(PlanarImage image, string name)
        {
            var path = _temp.File(Path.Combine("in", name));
            ImageIO.SavePng(image, path);
            return path;
        }
        // σ_tone 400 at 4096 is 12.5 texels at 128: the kernel (3σ) reaches well across the gap.
        var parameters = new (string, JsonNode)[] { ("tiles", "torso"), ("mode", "spatial"), ("spatialSigma", 400) };
        var quiet = JobRunner.Run(Job(_temp.File("quiet"), [Save(original, "O.png"), Save(incoming, "N.png"), figure, uv], parameters), _temp.Path);
        var loud = JobRunner.Run(Job(_temp.File("loud"), [Save(loudO, "lO.png"), Save(loudN, "lN.png"), figure, uv], parameters), _temp.Path);
        var a = ImageIO.Load(quiet.Files[0].Path).Image;
        var b = ImageIO.Load(loud.Files[0].Path).Image;
        var leftTexels = 0;
        var nearBorder = 0;
        for (var i = 0; i < island.Length; i++)
        {
            if (island[i] != left)
                continue;
            leftTexels++;
            if (i % size > leftMaxX - 6)
                nearBorder++;
            for (var c = 0; c < 3; c++)
                Assert.Equal(a[c][i], b[c][i]);
        }
        Assert.True(leftTexels > 1000 && nearBorder > 50);

        // The spatial edit changed the island, and the pad was rebuilt from it (the loud gutter is gone next to it).
        Assert.True(ColorSpace.MeanDeltaE(ColorSpace.SrgbToLab(a), ColorSpace.SrgbToLab(incoming), island.Select(v => v == left ? 1f : 0f).ToArray()) > 5);
        var copy = b.Clone();
        Uv.EdgePadding.Apply(copy, island);
        Assert.True(copy.Planes.Zip(b.Planes).Max(p => p.First.Zip(p.Second).Max(v => Math.Abs(v.First - v.Second))) <= 1.5f / 255f);
    }
}
