using System.Diagnostics;
using VarManager.Textures.Fill;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

[Collection(LargeImages.Name)]
public class HarmonicFillTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<HarmonicFillTests>>
{
    // --- accuracy -----------------------------------------------------------------------------

    [Fact]
    public void A_hole_in_a_linear_gradient_is_reproduced()
    {
        const int w = 160, h = 120;
        var plane = Plane(w, h, (x, y) => 0.1f + 0.003f * x + 0.002f * y);
        var mask = Disk(w, h, 70, 60, 40);

        var filled = HarmonicFill.Create(mask, w, h).Fill(plane);

        Assert.True(MaxError(filled, plane, mask) < 1e-5f, $"max error {MaxError(filled, plane, mask)}");
    }

    [Fact]
    public void A_hole_in_a_harmonic_quadratic_is_reproduced()
    {
        // x² − y² has a zero discrete Laplacian, so the membrane through its boundary is itself.
        const int w = 200, h = 200;
        var plane = Plane(w, h, (x, y) => 0.5f + 0.2f * ((x - 100f) * (x - 100f) - (y - 90f) * (y - 90f)) / 10000f + 0.001f * x);
        var mask = Disk(w, h, 100, 100, 75);

        var filled = HarmonicFill.Create(mask, w, h).Fill(plane);

        Assert.True(MaxError(filled, plane, mask) < 1e-5f, $"max error {MaxError(filled, plane, mask)}");
    }

    [Fact]
    public void A_hole_in_a_curved_gradient_leaves_no_edge()
    {
        // x² + y² isn't harmonic, so the fill differs inside; but across the hole's rim no step may
        // be larger than the steepest step of the gradient itself.
        const int w = 256, h = 256;
        var plane = Plane(w, h, (x, y) => 0.2f + 0.6f * ((x * x + y * y) / (2f * 255 * 255)));
        var mask = Disk(w, h, 128, 128, 80);

        var filled = HarmonicFill.Create(mask, w, h).Fill(plane);

        var steepest = MaxStep(plane, w, h, (_, _) => true);
        var rim = MaxStep(filled, w, h, (i, j) => (mask[i] > 0.5f) != (mask[j] > 0.5f));
        output.WriteLine($"steepest source step {steepest:G4}, largest step across the rim {rim:G4}");
        Assert.True(rim <= steepest * 1.01f, $"rim step {rim} vs gradient step {steepest}");
        // Max principle: the fill stays within the boundary's range.
        var (lo, hi) = (plane.Min(), plane.Max());
        Assert.All(filled, v => Assert.InRange(v, lo - 1e-6f, hi + 1e-6f));
    }

    [Fact]
    public void The_default_tolerance_matches_a_tight_solve_well_below_16_bit_precision()
    {
        const int w = 420, h = 380;
        var plane = Noise(w, h, 3);
        var mask = Disk(w, h, 200, 190, 150);
        var loose = HarmonicFill.Create(mask, w, h).Fill(plane);
        var tight = HarmonicFill.Create(mask, w, h, options: new HarmonicFillOptions { Tolerance = 1e-12 }).Fill(plane);
        var diff = loose.Zip(tight, (a, b) => Math.Abs(a - b)).Max();
        output.WriteLine($"max difference to a 1e-12 solve: {diff:G3}");
        Assert.True(diff < 2e-6f, $"difference {diff}");
    }

    // --- what is and isn't touched ------------------------------------------------------------

    [Fact]
    public void Texels_outside_the_mask_are_copied_bit_identical()
    {
        const int w = 97, h = 83;
        var image = PlanarImage.FromPlanes(w, h, Noise(w, h, 1), Noise(w, h, 2), Noise(w, h, 3));
        var mask = Noise(w, h, 4).Select(v => v > 0.8f ? 1f : v * 0.6f).ToArray(); // soft values up to 0.48 stay

        var filled = HarmonicFill.Fill(image, mask);

        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < w * h; i++)
            {
                if (mask[i] <= 0.5f)
                    Assert.Equal(BitConverter.SingleToInt32Bits(image[c][i]), BitConverter.SingleToInt32Bits(filled[c][i]));
                else
                    Assert.NotEqual(image[c][i], filled[c][i]);
            }
        }
    }

    [Fact]
    public void Gutter_texels_are_neither_boundary_nor_filled()
    {
        // An island at 0.3 with a bright gutter on its right; the hole runs across the island edge.
        const int w = 120, h = 80;
        var valid = Plane(w, h, (x, _) => x < 70 ? 1f : 0f);
        var plane = Plane(w, h, (x, _) => x < 70 ? 0.3f : 1f);
        var mask = Disk(w, h, 68, 40, 25);

        var fill = HarmonicFill.Create(mask, w, h, valid);
        var filled = fill.Fill(plane);

        for (var i = 0; i < w * h; i++)
        {
            if (mask[i] > 0.5f && valid[i] > 0.5f)
                Assert.InRange(filled[i], 0.3f - 1e-6f, 0.3f + 1e-6f);
            else
                Assert.Equal(plane[i], filled[i]);
        }
        // Without the valid plane, the gutter's brightness leaks in.
        var leaky = HarmonicFill.Create(mask, w, h).Fill(plane);
        Assert.True(leaky[40 * w + 60] > 0.35f);
    }

    [Fact]
    public void A_fully_masked_island_keeps_its_values()
    {
        const int w = 64, h = 64;
        var valid = Plane(w, h, (x, y) => (x is >= 10 and < 30 && y is >= 10 and < 30) || x >= 40 ? 1f : 0f);
        var plane = Noise(w, h, 9);
        var mask = Plane(w, h, (x, y) => x < 35 || (x >= 50 && y is >= 20 and < 40) ? 1f : 0f);

        var fill = HarmonicFill.Create(mask, w, h, valid);
        var filled = fill.Fill(plane);

        Assert.Equal(400, fill.StrandedCount);
        Assert.Equal(14 * 20, fill.UnknownCount);
        for (var y = 10; y < 30; y++)
        {
            for (var x = 10; x < 30; x++)
                Assert.Equal(plane[y * w + x], filled[y * w + x]);
        }
    }

    [Fact]
    public void An_empty_mask_changes_nothing()
    {
        var plane = Noise(30, 20, 5);
        var fill = HarmonicFill.Create(new float[600], 30, 20);
        Assert.Equal(0, fill.UnknownCount);
        Assert.Equal(0, fill.LevelCount);
        Assert.Equal(plane, fill.Fill(plane));
    }

    [Fact]
    public void A_hole_at_the_image_edge_is_filled_within_the_boundary_range()
    {
        const int w = 100, h = 100;
        var plane = Plane(w, h, (x, y) => 0.2f + 0.005f * x + 0.001f * y);
        var mask = Disk(w, h, 0, 0, 40);
        var filled = HarmonicFill.Create(mask, w, h).Fill(plane);
        var boundary = Enumerable.Range(0, w * h).Where(i => mask[i] <= 0.5f).Select(i => plane[i]).ToList();
        for (var i = 0; i < w * h; i++)
        {
            if (mask[i] > 0.5f)
                Assert.InRange(filled[i], boundary.Min() - 1e-6f, boundary.Max() + 1e-6f);
        }
    }

    [Fact]
    public void Same_input_gives_bit_identical_output()
    {
        // Large enough that the solver runs in parallel chunks.
        const int w = 700, h = 600;
        var plane = Noise(w, h, 11);
        var mask = Disk(w, h, 350, 300, 260);
        var first = HarmonicFill.Create(mask, w, h).Fill(plane);
        var second = HarmonicFill.Create(mask, w, h).Fill(plane);
        Assert.True(first.AsSpan().SequenceEqual(second));
    }

    [Fact]
    public void Wrong_sizes_are_refused()
    {
        Assert.Throws<ArgumentException>(() => HarmonicFill.Create(new float[10], 4, 4));
        Assert.Throws<ArgumentException>(() => HarmonicFill.Create(new float[16], 4, 4, new float[15]));
        Assert.Throws<ArgumentException>(() => HarmonicFill.Create(new float[16], 4, 4).Fill(new float[20]));
    }

    // --- speed ----------------------------------------------------------------------------------

    [Fact]
    public void A_300_px_hole_at_4096_fills_in_under_3_seconds_with_VM_PERF()
    {
        const int size = 4096;
        var image = new PlanarImage(size, size, 3);
        Parallel.For(0, size, y =>
        {
            for (var x = 0; x < size; x++)
            {
                for (var c = 0; c < 3; c++)
                    image[c][y * size + x] = (0.3f + 0.1f * c) + 0.2f * MathF.Sin(x * 0.01f + c) * MathF.Cos(y * 0.013f) + ((x * 7 + y * 13 + c) % 17) / 400f;
            }
        });
        var mask = new float[size * size];
        for (var y = 1800; y < 2100; y++)
            Array.Fill(mask, 1f, y * size + 1900, 300); // a 300 × 300 square: the full 300 px, corners included
        HarmonicFill.Fill(new PlanarImage(64, 64, 3), Disk(64, 64, 32, 32, 20)); // warm up the JIT

        var best = TimeSpan.MaxValue;
        for (var run = 0; run < 3; run++)
        {
            var watch = Stopwatch.StartNew();
            var fill = HarmonicFill.Create(mask, size, size);
            var result = image.Clone();
            var stats = Enumerable.Range(0, 3).Select(c => fill.FillPlane(image[c], result[c])).ToList();
            watch.Stop();
            output.WriteLine($"4096 px, 300 px hole, 3 channels: {watch.Elapsed.TotalMilliseconds:F0} ms; {fill.LevelCount} levels, "
                + $"fine iterations {string.Join("/", stats.Select(s => s.Iterations))}, residual {stats.Max(s => s.RelativeResidual):G2}");
            if (watch.Elapsed < best)
                best = watch.Elapsed;
        }
        output.WriteLine($"Best of 3: {best.TotalMilliseconds:F0} ms on {Environment.ProcessorCount} logical cores");
        // The time is always measured and logged, but only asserted in a deliberate timing run
        // (VM_PERF=1 on an otherwise idle machine): a full test run, other agents or CI share the
        // cores and push it over the limit without anything being wrong.
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(best < TimeSpan.FromSeconds(3), $"took {best.TotalMilliseconds:F0} ms");
    }

    // --- the job ---------------------------------------------------------------------------------

    [Fact]
    public void The_fill_job_fills_the_masked_texels_and_keeps_the_rest_byte_identical()
    {
        using var temp = new TempDir();
        const int w = 64, h = 48;
        var image = PlanarImage.FromPlanes(w, h, Noise(w, h, 1), Noise(w, h, 2), Noise(w, h, 3));
        var mask = Disk(w, h, 30, 24, 10);
        var valid = Plane(w, h, (x, _) => x < 60 ? 1f : 0f);
        string imagePath = temp.File("in/skinD.png"), maskPath = temp.File("in/mask.png"), validPath = temp.File("in/valid.png");
        ImageIO.SavePng(image, imagePath);
        ImageIO.SavePng(PlanarImage.FromPlanes(w, h, mask), maskPath);
        ImageIO.SavePng(PlanarImage.FromPlanes(w, h, valid), validPath);
        var job = new JobFile { Type = "fill", Output = temp.File("out"), Inputs = [imagePath, maskPath, validPath] };
        job.Parameters["method"] = "harmonic";

        var result = JobRunner.Run(job, temp.Path);

        var png = Assert.Single(result.Files, f => f.Path.EndsWith(".png"));
        Assert.StartsWith("skinD_fill_", Path.GetFileName(png.Path));
        var source = ImageIO.Load(imagePath).Image;
        var filled = ImageIO.Load(png.Path).Image;
        var expected = HarmonicFill.Fill(source, mask, valid);
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < w * h; i++)
            {
                if (mask[i] > 0.5f)
                    Assert.Equal(ImageIO.Quantize8(expected[c][i]), ImageIO.Quantize8(filled[c][i]));
                else
                    Assert.Equal(source[c][i], filled[c][i]);
            }
        }
        // Same job again: same bytes, so nothing new is written.
        job.Output = temp.File("out");
        Assert.All(JobRunner.Run(job, temp.Path).Files, f => Assert.False(f.Written));
    }

    [Fact]
    public void The_fill_job_refuses_bad_parameters_and_inputs()
    {
        using var temp = new TempDir();
        string imagePath = temp.File("in/a.png"), maskPath = temp.File("in/m.png"), smallMask = temp.File("in/s.png");
        ImageIO.SavePng(new PlanarImage(16, 16, 3), imagePath);
        ImageIO.SavePng(new PlanarImage(16, 16, 1), maskPath);
        ImageIO.SavePng(new PlanarImage(8, 8, 1), smallMask);

        JobException Run(string[] inputs, string? method = null)
        {
            var job = new JobFile { Type = FillJob.TypeName, Output = temp.File("out"), Inputs = [.. inputs] };
            if (method is not null)
                job.Parameters["method"] = method;
            return Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, temp.Path));
        }

        Assert.Contains("method", Run([imagePath, maskPath], "magic").Message);
        Assert.Contains("mask", Run([imagePath]).Message);
        Assert.Contains("8×8", Run([imagePath, smallMask]).Message);

        var misspelt = new JobFile { Type = FillJob.TypeName, Output = temp.File("out"), Inputs = [imagePath, maskPath] };
        misspelt.Parameters["tolerence"] = 1e-3;
        Assert.Contains("tolerence", Assert.ThrowsAny<JobException>(() => JobRunner.Run(misspelt, temp.Path)).Message);
    }

    [Fact]
    public void A_non_finite_edge_value_is_refused_not_filled_with_zero()
    {
        const int size = 40;
        var mask = Disk(size, size, 20, 20, 10);
        var fill = HarmonicFill.Create(mask, size, size);
        foreach (var bad in new[] { float.NaN, float.PositiveInfinity })
        {
            var plane = Plane(size, size, (x, y) => 0.5f);
            plane[20 * size + 9] = bad; // just outside the disk, on its edge
            Assert.Throws<ArgumentException>(() => fill.Fill(plane));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => HarmonicFill.Create(mask, size, size, options: new HarmonicFillOptions { Tolerance = double.PositiveInfinity }));
    }

    [Fact]
    public void A_solve_that_does_not_converge_is_reported()
    {
        const int size = 64;
        var mask = Disk(size, size, 32, 32, 20);
        var fill = HarmonicFill.Create(mask, size, size, options: new HarmonicFillOptions { Tolerance = 1e-15, MaxIterations = 1 });
        var image = new PlanarImage(size, size, 1);
        image[0].AsSpan().Fill(0.5f);
        for (var i = 0; i < image.PixelCount; i++)
            image[0][i] += (i % 7) * 0.01f;
        fill.Fill(image, out var worst);
        Assert.False(fill.Converged(worst));
    }

    [Fact]
    public void Fill_is_a_known_job_type()
    {
        Assert.Contains(FillJob.TypeName, JobRegistry.CreateDefault().Types);
    }

    // --- helpers ---------------------------------------------------------------------------------

    internal static float[] Plane(int w, int h, Func<int, int, float> f)
    {
        var plane = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
                plane[y * w + x] = f(x, y);
        }
        return plane;
    }

    internal static float[] Disk(int w, int h, float cx, float cy, float radius) =>
        Plane(w, h, (x, y) => (x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius ? 1f : 0f);

    private static float[] Noise(int w, int h, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, w * h).Select(_ => (float)random.NextDouble()).ToArray();
    }

    private static float MaxError(float[] filled, float[] truth, float[] mask) =>
        Enumerable.Range(0, truth.Length).Where(i => mask[i] > 0.5f).Max(i => Math.Abs(filled[i] - truth[i]));

    /// <summary>The largest step between 4-neighbours i, j that <paramref name="include"/> accepts.</summary>
    private static float MaxStep(float[] plane, int w, int h, Func<int, int, bool> include)
    {
        var max = 0f;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (x + 1 < w && include(i, i + 1))
                    max = Math.Max(max, Math.Abs(plane[i] - plane[i + 1]));
                if (y + 1 < h && include(i, i + w))
                    max = Math.Max(max, Math.Abs(plane[i] - plane[i + w]));
            }
        }
        return max;
    }
}
