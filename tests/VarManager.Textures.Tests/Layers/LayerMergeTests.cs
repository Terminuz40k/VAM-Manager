using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Textures.Cli;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Layers;

namespace VarManager.Textures.Tests.Layers;

/// <summary>
/// T11-16 merge layers on procedural layers: the "over" formula at partial alpha, an opaque top winning
/// and a transparent top passing through bit for bit, order mattering, the merge over any background
/// matching the layers stacked over it, no black under alpha 0, resampling, and the merge-layers job
/// (pixels of the PNG against a reference, the tray report, the same bytes every run, refusals).
/// </summary>
public class LayerMergeTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static PlanarImage Layer(int w, int h, float r, float g, float b, float a)
    {
        var image = new PlanarImage(w, h, 4);
        Array.Fill(image[0], r);
        Array.Fill(image[1], g);
        Array.Fill(image[2], b);
        Array.Fill(image[3], a);
        return image;
    }

    /// <summary>
    /// A layer of 8-bit values (k / 255, so a PNG round trip keeps them), alpha drawn from 0, 1 and
    /// anything between, so every case of the formula turns up.
    /// </summary>
    private static PlanarImage RandomLayer(int w, int h, int seed)
    {
        var random = new Random(seed);
        var image = new PlanarImage(w, h, 4);
        for (var i = 0; i < image.PixelCount; i++)
        {
            for (var c = 0; c < 3; c++)
                image[c][i] = random.Next(256) / 255f;
            image[3][i] = random.Next(5) switch { 0 => 0f, 1 => 1f, _ => random.Next(256) / 255f };
        }
        return image;
    }

    /// <summary>The reference: straight-alpha "over", bottom first, in double, written out plainly.</summary>
    private static (double[] Rgb, double A) Reference(IReadOnlyList<PlanarImage> layers, int i)
    {
        double ar = 0, ag = 0, ab = 0, aa = 0;
        foreach (var l in layers)
        {
            double a = l[3][i];
            var outA = a + aa * (1 - a);
            if (outA > 0)
            {
                ar = (a * l[0][i] + aa * (1 - a) * ar) / outA;
                ag = (a * l[1][i] + aa * (1 - a) * ag) / outA;
                ab = (a * l[2][i] + aa * (1 - a) * ab) / outA;
            }
            aa = outA;
        }
        return ([ar, ag, ab], aa);
    }

    private static void Near(double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) <= 1e-5, $"expected {expected}, got {actual}");

    [Fact]
    public void Partial_alpha_follows_the_over_formula()
    {
        // Red at 0.5 under blue at 0.5: A = 0.5 + 0.5 · 0.5 = 0.75; C = (0.5 · blue + 0.25 · red) / 0.75.
        var merged = LayerMerge.Composite([Layer(4, 4, 1, 0, 0, 0.5f), Layer(4, 4, 0, 0, 1, 0.5f)]);
        Assert.Equal(0.75f, merged[3][5], 6);
        Assert.Equal(1f / 3f, merged[0][5], 6);
        Assert.Equal(0f, merged[1][5], 6);
        Assert.Equal(2f / 3f, merged[2][5], 6);
    }

    [Fact]
    public void An_opaque_top_wins_bit_for_bit()
    {
        var bottom = RandomLayer(32, 32, 1);
        var top = Layer(32, 32, 0.2f, 0.4f, 0.6f, 1f);
        var merged = LayerMerge.Composite([bottom, top]);
        for (var c = 0; c < 4; c++)
            Assert.Equal(top[c], merged[c]);
    }

    [Fact]
    public void A_transparent_top_passes_the_layer_below_through_bit_for_bit()
    {
        var bottom = RandomLayer(32, 32, 2);
        var top = Layer(32, 32, 0.9f, 0.1f, 0.1f, 0f);
        var merged = LayerMerge.Composite([bottom, top]);
        for (var i = 0; i < bottom.PixelCount; i++)
        {
            Assert.Equal(bottom[3][i], merged[3][i]);
            if (bottom[3][i] > 0f)
            {
                for (var c = 0; c < 3; c++)
                    Assert.Equal(bottom[c][i], merged[c][i]);
            }
        }
    }

    [Fact]
    public void Three_layers_match_the_reference_and_the_order_matters()
    {
        var layers = new[] { RandomLayer(48, 40, 3), RandomLayer(48, 40, 4), RandomLayer(48, 40, 5) };
        var reversed = layers.Reverse().ToArray();
        var merged = LayerMerge.Composite(layers);
        var other = LayerMerge.Composite(reversed);
        var differ = 0;
        for (var i = 0; i < merged.PixelCount; i++)
        {
            var (rgb, a) = Reference(layers, i);
            Near(a, merged[3][i]);
            if (a > 0)
            {
                for (var c = 0; c < 3; c++)
                    Near(rgb[c], merged[c][i]);
            }
            var (rgb2, a2) = Reference(reversed, i);
            Near(a2, other[3][i]);
            if (a2 > 0)
            {
                for (var c = 0; c < 3; c++)
                    Near(rgb2[c], other[c][i]);
            }
            if (Enumerable.Range(0, 3).Any(c => Math.Abs(merged[c][i] - other[c][i]) > 0.01f))
                differ++;
        }
        Assert.True(differ > merged.PixelCount / 4, $"only {differ} texels differ between the two orders");
    }

    [Fact]
    public void The_merge_over_a_background_equals_the_layers_stacked_over_it()
    {
        var layers = new[] { RandomLayer(40, 40, 6), RandomLayer(40, 40, 7), RandomLayer(40, 40, 8), RandomLayer(40, 40, 9) };
        var background = LayerMerge.ToRgba(JobTests.Gradient(40, 40, 3));
        var background3 = PlanarImage.FromPlanes(40, 40, background[0], background[1], background[2]);
        var stacked = background3;
        foreach (var layer in layers)
            stacked = LayerMerge.Over(layer, stacked);
        var over = LayerMerge.Over(LayerMerge.Composite(layers), background3);
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < over.PixelCount; i++)
                Near(stacked[c][i], over[c][i]);
        }
    }

    [Fact]
    public void Colour_under_merged_alpha_0_is_filled_from_around_it_not_black()
    {
        // Two transparent layers with black colour, each with an opaque disc of one colour: under
        // alpha 0 the merged colour continues the discs' colours, so filtering brings no dark fringe.
        PlanarImage Disc(float r, float g, float b, int cx)
        {
            var l = Layer(64, 64, 0, 0, 0, 0);
            for (var y = 0; y < 64; y++)
            {
                for (var x = 0; x < 64; x++)
                {
                    if ((x - cx) * (x - cx) + (y - 32) * (y - 32) > 64)
                        continue;
                    var i = y * 64 + x;
                    (l[0][i], l[1][i], l[2][i], l[3][i]) = (r, g, b, 1f);
                }
            }
            return l;
        }
        var merged = LayerMerge.Composite([Disc(0.8f, 0.2f, 0.2f, 16), Disc(0.8f, 0.3f, 0.2f, 48)]);
        for (var i = 0; i < merged.PixelCount; i++)
        {
            if (merged[3][i] > 0f)
                continue;
            Assert.InRange(merged[0][i], 0.79f, 0.81f);
            Assert.InRange(merged[2][i], 0.19f, 0.21f);
        }
    }

    [Fact]
    public void Resampling_works_on_premultiplied_colour()
    {
        // Left half opaque grey, right half transparent bright red colour: enlarged, the visible texels
        // at the edge stay grey (no red bleeds in), and the colour under alpha 0 stays the red padding.
        var layer = Layer(8, 8, 0.5f, 0.5f, 0.5f, 1f);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 4; x < 8; x++)
            {
                var i = y * 8 + x;
                (layer[0][i], layer[1][i], layer[2][i], layer[3][i]) = (1f, 0f, 0f, 0f);
            }
        }
        var big = LayerMerge.Resample(layer, 32, 32);
        Assert.Equal(32, big.Width);
        for (var i = 0; i < big.PixelCount; i++)
        {
            if (big[3][i] > 1e-6f)
                Assert.Equal(0.5f, big[0][i], 5);
            else
                Assert.Equal(1f, big[0][i], 5);
        }
        // Shrunk by 2: each texel averages two columns, all opaque grey or all transparent red.
        var small = LayerMerge.Resample(layer, 4, 4);
        Assert.Equal(1f, small[3][1], 6);
        Assert.Equal(0.5f, small[0][1], 6);
        Assert.Equal(0f, small[3][2], 6);
        Assert.Equal(1f, small[0][2], 6);
    }

    [Fact]
    public void Shrinking_averages_premultiplied_colour_across_alpha_edges()
    {
        // Columns alternate opaque grey and transparent red: shrunk by 2, every texel averages one of
        // each. Premultiplied, the colour stays grey at alpha 0.5; averaged straight it would turn
        // pinkish (0.75, 0.25, 0.25). A partial-alpha pair weighs by alpha: 0.2 white + 0.6 black at
        // alpha 0.4 is 0.25 grey, not the straight 0.5.
        var layer = Layer(8, 8, 0.5f, 0.5f, 0.5f, 1f);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 1; x < 8; x += 2)
            {
                var i = y * 8 + x;
                (layer[0][i], layer[1][i], layer[2][i], layer[3][i]) = (1f, 0f, 0f, 0f);
            }
        }
        var small = LayerMerge.Resample(layer, 4, 4);
        for (var i = 0; i < small.PixelCount; i++)
        {
            Assert.Equal(0.5f, small[3][i], 5);
            for (var c = 0; c < 3; c++)
                Assert.Equal(0.5f, small[c][i], 5);
        }

        var partial = Layer(2, 1, 1f, 1f, 1f, 0.2f);
        (partial[0][1], partial[1][1], partial[2][1], partial[3][1]) = (0f, 0f, 0f, 0.6f);
        var one = LayerMerge.Resample(partial, 1, 1);
        Assert.Equal(0.4f, one[3][0], 5);
        Assert.Equal(0.25f, one[0][0], 5);
    }

    private string SaveLayer(PlanarImage layer, string name)
    {
        var path = _temp.File(Path.Combine("in", name + ".png"));
        ImageIO.SavePng(layer, path);
        return path;
    }

    private JobFile Job(params string[] inputs) => new()
    {
        Type = MergeLayersJob.TypeName,
        Inputs = [.. inputs],
        Output = _temp.File("out"),
        Parameters = new JsonObject { ["name"] = "face" },
    };

    [Fact]
    public void The_job_writes_the_merged_png_equal_to_compositing_the_inputs_in_order()
    {
        var layers = new[] { RandomLayer(64, 64, 10), RandomLayer(64, 64, 11), RandomLayer(64, 64, 12) };
        var paths = layers.Select((l, k) => SaveLayer(l, $"layer{k}")).ToArray();
        var result = JobRunner.Run(Job(paths), _temp.Path);

        var png = result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("face_face_detail_", StringComparison.Ordinal)).Path;
        var loaded = ImageIO.Load(png);
        Assert.True(loaded.HasAlpha);
        Assert.Equal(8, loaded.BitDepth);
        var merged = loaded.Image;
        var mismatched = 0;
        for (var i = 0; i < merged.PixelCount; i++)
        {
            var (rgb, a) = Reference(layers, i);
            Assert.InRange(Math.Abs(merged[3][i] * 255 - Math.Round(a * 255)), 0, 1.01);
            if (Math.Round(a * 255) != Math.Round(merged[3][i] * 255))
                mismatched++;
            if (a <= 0)
                continue;
            for (var c = 0; c < 3; c++)
            {
                var expected = Math.Round(Math.Clamp(rgb[c], 0, 1) * 255);
                var actual = Math.Round(merged[c][i] * 255);
                Assert.InRange(Math.Abs(actual - expected), 0, 1);
                if (actual != expected)
                    mismatched++;
            }
        }
        // Off by one 8-bit level only where float32 and double round a value at .5 differently.
        Assert.True(mismatched <= merged.PixelCount / 1000 + 1, $"{mismatched} values off by one level");
    }

    [Fact]
    public void The_job_report_carries_what_the_tray_needs_and_runs_give_the_same_bytes()
    {
        var bottom = SaveLayer(RandomLayer(32, 32, 13), "lips");
        var top = SaveLayer(RandomLayer(32, 32, 14), "makeup");
        var first = JobRunner.Run(Job(bottom, top), _temp.Path);
        var bytes = first.Files.Select(f => File.ReadAllBytes(f.Path)).ToList();
        var second = JobRunner.Run(Job(bottom, top), _temp.Path);
        Assert.All(second.Files, f => Assert.False(f.Written));
        Assert.Equal(bytes, second.Files.Select(f => File.ReadAllBytes(f.Path)).ToList());

        var names = first.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.Contains(names, n => n.StartsWith("face_merge_review_", StringComparison.Ordinal));
        var report = JsonNode.Parse(File.ReadAllText(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("face_merge_", StringComparison.Ordinal) && f.Path.EndsWith(".json", StringComparison.Ordinal)).Path))!;
        Assert.Equal("faceDetail", (string?)report["kind"]);
        Assert.Equal(names.Single(n => n.StartsWith("face_face_detail_", StringComparison.Ordinal)), (string?)report["output"]);
        Assert.Equal("bottom first", (string?)report["order"]);
        var layers = report["layers"]!.AsArray();
        Assert.Equal(new[] { "lips", "makeup" }, layers.Select(l => (string?)l!["name"]));
        Assert.Equal(new[] { 1, 2 }, layers.Select(l => (int)l!["position"]!));
        Assert.Equal(Path.GetFullPath(bottom), (string?)layers[0]!["input"]);
        Assert.Equal(64, ((string?)layers[0]!["sha256"])!.Length);
        Assert.Empty(report["notes"]!.AsArray());

        var job = JobFile.Load(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("job_", StringComparison.Ordinal)).Path);
        Assert.Equal(new[] { Path.GetFullPath(bottom), Path.GetFullPath(top) }, job.Inputs);
        Assert.Equal(MergeLayersJob.TypeName, job.Type);
    }

    [Fact]
    public void Layers_of_other_sizes_are_resampled_to_the_largest_with_a_note()
    {
        var small = SaveLayer(Layer(32, 32, 0.8f, 0.2f, 0.2f, 0.5f), "small");
        var big = SaveLayer(LayerMerge.ToRgba(JobTests.Gradient(64, 64, 3)), "big"); // RGB: opaque
        var result = JobRunner.Run(Job(big, small), _temp.Path);
        var merged = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("face_face_detail_", StringComparison.Ordinal)).Path).Image;
        Assert.Equal(64, merged.Width);
        Assert.All(merged[3], a => Assert.Equal(1f, a));
        var report = JsonNode.Parse(File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".json", StringComparison.Ordinal) && Path.GetFileName(f.Path).StartsWith("face_merge_", StringComparison.Ordinal)).Path))!;
        Assert.Equal("bilinear from 32x32", (string?)report["layers"]![1]!["resampled"]);
        Assert.Null((string?)report["layers"]![0]!["resampled"]);
        Assert.Single(report["notes"]!.AsArray());

        var job = Job(big, small);
        job.Parameters["resolution"] = 32;
        var down = JobRunner.Run(job, _temp.Path);
        var downMerged = ImageIO.Load(down.Files.Single(f => Path.GetFileName(f.Path).StartsWith("face_face_detail_", StringComparison.Ordinal)).Path).Image;
        Assert.Equal(32, downMerged.Width);
    }

    [Fact]
    public void The_job_refuses_one_layer_other_shapes_and_bad_parameters()
    {
        var a = SaveLayer(Layer(32, 32, 1, 0, 0, 1), "a");
        var wide = SaveLayer(Layer(64, 32, 1, 0, 0, 1), "wide");
        Assert.Contains("at least two", Assert.Throws<JobException>(() => JobRunner.Run(Job(a), _temp.Path)).Message);
        Assert.Contains("aspect", Assert.Throws<JobException>(() => JobRunner.Run(Job(a, wide), _temp.Path)).Message);
        var bad = Job(a, a);
        bad.Parameters["bitDepth"] = 12;
        Assert.Throws<JobException>(() => JobRunner.Run(bad, _temp.Path));
        var unknown = Job(a, a);
        unknown.Parameters["opacity"] = 0.5;
        Assert.Throws<JobException>(() => JobRunner.Check(unknown, _temp.Path));
        Assert.False(Directory.Exists(_temp.File("out")));
    }

    [Fact]
    public void A_16_bit_job_writes_16_bit()
    {
        var layers = new[] { RandomLayer(16, 16, 15), RandomLayer(16, 16, 16) };
        var job = Job(SaveLayer(layers[0], "a"), SaveLayer(layers[1], "b"));
        job.Parameters["bitDepth"] = 16;
        job.Parameters["sheet"] = false;
        var result = JobRunner.Run(job, _temp.Path);
        Assert.Equal(3, result.Files.Count); // map, report, job
        var loaded = ImageIO.Load(result.Files[0].Path);
        Assert.Equal(16, loaded.BitDepth);
        // The 16-bit map keeps the float result to one 16-bit level, not just to 8 bits.
        var merged = loaded.Image;
        for (var i = 0; i < merged.PixelCount; i++)
        {
            var (rgb, a) = Reference(layers, i);
            Assert.True(Math.Abs(merged[3][i] - a) <= 1.0 / 65535 + 1e-6, $"alpha {merged[3][i]} vs {a}");
            if (a <= 0)
                continue;
            for (var c = 0; c < 3; c++)
                Assert.True(Math.Abs(merged[c][i] - rgb[c]) <= 1.0 / 65535 + 1e-5, $"colour {merged[c][i]} vs {rgb[c]}");
        }
    }
}

/// <summary>vmtex merge-layers through Main.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class MergeLayersCliTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Vmtex_merge_layers_saves_the_job_and_writes_the_map()
    {
        var a = _temp.File(Path.Combine("in", "lips.png"));
        var b = _temp.File(Path.Combine("in", "makeup.png"));
        ImageIO.SavePng(JobTests.Gradient(16, 16, 3), a);
        ImageIO.SavePng(LayerMerge.Resample(LayerMerge.ToRgba(JobTests.Gradient(8, 8, 3)), 8, 8), b);
        var jobPath = _temp.File("merge.json");

        Assert.Equal(0, Program.Main(["merge-layers", a, b, "--out", _temp.File("out"), "--name", "look", "--no-sheet", "--save", jobPath]));
        var job = JobFile.Load(jobPath);
        Assert.Equal(MergeLayersJob.TypeName, job.Type);
        Assert.Equal(new[] { a, b }, job.Inputs);
        var files = Directory.GetFiles(_temp.File("out")).Select(Path.GetFileName).ToList();
        Assert.Contains(files, f => f!.StartsWith("look_face_detail_", StringComparison.Ordinal) && f.EndsWith(".png", StringComparison.Ordinal));
        Assert.Contains(files, f => f!.StartsWith("look_merge_", StringComparison.Ordinal) && f.EndsWith(".json", StringComparison.Ordinal));
        Assert.Equal(1, Program.Main(["merge-layers", a, "--out", _temp.File("out2")]));
        using var report = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(_temp.File("out"), "look_merge_*.json").Single()));
        Assert.Equal("bilinear from 8x8", report.RootElement.GetProperty("layers")[1].GetProperty("resampled").GetString());
    }
}
