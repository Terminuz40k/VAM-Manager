using System.Diagnostics;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

public class GaussianTests
{
    [Fact]
    public void Half_kernel_sums_to_one_and_reaches_three_sigma()
    {
        var k = Gaussian.HalfKernel(2.5f);
        Assert.Equal(8, k.Length - 1);
        Assert.Equal(1.0, k[0] + 2 * k.Skip(1).Sum(), 1e-6);
        for (var j = 1; j < k.Length; j++)
            Assert.True(k[j] < k[j - 1]);
    }

    [Fact]
    public void Constant_image_stays_constant()
    {
        var plane = Enumerable.Repeat(0.37f, 50 * 40).ToArray();
        var blurred = Gaussian.Blur(plane, 50, 40, 6f);
        Assert.All(blurred, v => Assert.Equal(0.37f, v, 1e-6f));
    }

    [Fact]
    public void Impulse_spreads_with_the_requested_variance()
    {
        const int size = 81;
        var plane = new float[size * size];
        plane[40 * size + 40] = 1f;
        var blurred = Gaussian.Blur(plane, size, size, 4f);
        double sum = 0, varX = 0;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                sum += blurred[y * size + x];
                varX += blurred[y * size + x] * (x - 40.0) * (x - 40.0);
            }
        }
        Assert.Equal(1.0, sum, 1e-5);
        Assert.Equal(16.0, varX, 0.5); // the 3 sigma cut trims the variance a little
        Assert.Equal(blurred[40 * size + 35], blurred[35 * size + 40], 1e-7f); // isotropic
    }

    [Fact]
    public void Matches_a_direct_2D_convolution_with_clamped_edges()
    {
        const int w = 37, h = 23;
        const float sigma = 2.2f;
        var plane = RandomPlane(w, h, 1);
        var blurred = Gaussian.Blur(plane, w, h, sigma);
        var k = Gaussian.HalfKernel(sigma);
        var r = k.Length - 1;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                double expected = 0;
                for (var dy = -r; dy <= r; dy++)
                {
                    for (var dx = -r; dx <= r; dx++)
                    {
                        var sx = Math.Clamp(x + dx, 0, w - 1);
                        var sy = Math.Clamp(y + dy, 0, h - 1);
                        expected += k[Math.Abs(dx)] * k[Math.Abs(dy)] * plane[sy * w + sx];
                    }
                }
                Assert.Equal(expected, blurred[y * w + x], 1e-5);
            }
        }
    }

    [Fact]
    public void Kernel_wider_than_the_image_still_works()
    {
        var plane = RandomPlane(5, 3, 2);
        var blurred = Gaussian.Blur(plane, 5, 3, 10f);
        Assert.All(blurred, v => Assert.InRange(v, plane.Min(), plane.Max()));
    }

    [Fact]
    public void Zero_sigma_copies_and_blur_in_place_matches()
    {
        var plane = RandomPlane(30, 20, 3);
        Assert.Equal(plane, Gaussian.Blur(plane, 30, 20, 0f));
        var expected = Gaussian.Blur(plane, 30, 20, 3f);
        var inPlace = (float[])plane.Clone();
        Gaussian.Blur(inPlace, inPlace, 30, 20, 3f);
        Assert.Equal(expected, inPlace);
    }

    [Fact]
    public void Same_input_gives_bit_identical_output()
    {
        var plane = RandomPlane(613, 401, 4);
        var a = Gaussian.Blur(plane, 613, 401, 7.5f);
        for (var run = 0; run < 3; run++)
            Assert.Equal(a, Gaussian.Blur(plane, 613, 401, 7.5f));
    }

    internal static float[] RandomPlane(int w, int h, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, w * h).Select(_ => (float)random.NextDouble()).ToArray();
    }
}

[Collection(LargeImages.Name)]
public class MaskedGaussianTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<MaskedGaussianTests>>
{
    [Fact]
    public void Never_mixes_values_across_a_mask_boundary()
    {
        // Left half region A (value 0, weight 1), right half region B (value 1, weight 0), touching.
        const int w = 64, h = 32;
        var plane = new float[w * h];
        var weight = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var inA = x < w / 2;
                plane[y * w + x] = inA ? 0f : 1f;
                weight[y * w + x] = inA ? 1f : 0f;
            }
        }
        var blurred = MaskedGaussian.Blur(plane, weight, w, h, 8f);
        // Every texel B's value could have reached (all of A, and the gutter beside it) is exactly 0.
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if (x < w / 2 + Gaussian.Radius(8f))
                    Assert.Equal(0f, blurred[y * w + x]);
            }
        }
    }

    [Fact]
    public void Each_region_blurred_with_its_own_weights_keeps_its_constant()
    {
        // Two regions with distinct constants separated by a gap of excluded texels, each blurred with its own mask.
        const int w = 80, h = 40;
        var plane = new float[w * h];
        var weightA = new float[w * h];
        var weightB = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (x < 36)
                {
                    plane[i] = 0.25f;
                    weightA[i] = 1f;
                }
                else if (x >= 40)
                {
                    plane[i] = 0.8f;
                    weightB[i] = 1f;
                }
                else
                {
                    // Gutter garbage that must never show up, including NaN and Inf (NaN·0 = NaN).
                    plane[i] = (x % 3) switch { 0 => 99f, 1 => float.NaN, _ => float.PositiveInfinity };
                }
            }
        }
        var a = MaskedGaussian.Blur(plane, weightA, w, h, 6f);
        var b = MaskedGaussian.Blur(plane, weightB, w, h, 6f);
        for (var i = 0; i < plane.Length; i++)
        {
            if (weightA[i] > 0)
                Assert.Equal(0.25f, a[i], 1e-6f);
            if (weightB[i] > 0)
                Assert.Equal(0.8f, b[i], 1e-6f);
        }
    }

    [Fact]
    public void Matches_direct_normalized_convolution_with_fractional_weights()
    {
        const int w = 31, h = 27;
        const float sigma = 2f;
        var plane = GaussianTests.RandomPlane(w, h, 5);
        var weight = GaussianTests.RandomPlane(w, h, 6).Select(v => v < 0.3f ? 0f : v).ToArray();
        var blurred = MaskedGaussian.Blur(plane, weight, w, h, sigma);
        var k = Gaussian.HalfKernel(sigma);
        var r = k.Length - 1;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                double num = 0, den = 0;
                for (var dy = -r; dy <= r; dy++)
                {
                    for (var dx = -r; dx <= r; dx++)
                    {
                        var j = Math.Clamp(y + dy, 0, h - 1) * w + Math.Clamp(x + dx, 0, w - 1);
                        var kk = k[Math.Abs(dx)] * k[Math.Abs(dy)];
                        num += kk * plane[j] * weight[j];
                        den += kk * weight[j];
                    }
                }
                Assert.Equal(num / den, blurred[y * w + x], 1e-4);
            }
        }
    }

    [Fact]
    public void Texels_with_no_valid_neighbour_keep_their_input()
    {
        const int w = 60, h = 10;
        var plane = GaussianTests.RandomPlane(w, h, 7);
        var weight = new float[w * h];
        for (var y = 0; y < h; y++)
            weight[y * w] = 1f; // only column 0 is valid
        var blurred = MaskedGaussian.Blur(plane, weight, w, h, 2f);
        for (var y = 0; y < h; y++)
        {
            for (var x = Gaussian.Radius(2f) + 1; x < w; x++)
                Assert.Equal(plane[y * w + x], blurred[y * w + x]);
        }
    }

    [Fact]
    public void Multi_channel_blur_matches_per_plane_blur()
    {
        const int w = 40, h = 30;
        var image = PlanarImage.FromPlanes(w, h, GaussianTests.RandomPlane(w, h, 8), GaussianTests.RandomPlane(w, h, 9), GaussianTests.RandomPlane(w, h, 10));
        var weight = GaussianTests.RandomPlane(w, h, 11).Select(v => v > 0.5f ? 1f : 0f).ToArray();
        var blurred = MaskedGaussian.Blur(image, weight, 3f);
        for (var c = 0; c < 3; c++)
            Assert.Equal(MaskedGaussian.Blur(image[c], weight, w, h, 3f), blurred[c]);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(1e9f)]
    public void A_bad_sigma_or_radius_is_refused(float bad)
    {
        var plane = new float[16];
        Assert.Throws<ArgumentOutOfRangeException>(() => Gaussian.Blur(plane, 4, 4, bad));
        Assert.Throws<ArgumentOutOfRangeException>(() => MaskedGaussian.Blur(plane, plane, 4, 4, bad));
        Assert.Throws<ArgumentOutOfRangeException>(() => Morphology.Dilate(plane, 4, 4, bad));
    }

    [Fact]
    public void A_4096_masked_blur_at_sigma_24_runs_in_under_2_seconds()
    {
        const int size = 4096;
        const float sigma = 24f; // sigma_base at 4096 (docs/phase2/SPEC.md 5.3)
        var plane = new float[size * size];
        var weight = new float[size * size];
        Parallel.For(0, size, y =>
        {
            for (var x = 0; x < size; x++)
            {
                plane[y * size + x] = ((x * 7 + y * 13) % 255) / 255f;
                weight[y * size + x] = ((x / 300 + y / 300) % 3) == 0 ? 0f : 1f; // islands and gutters
            }
        });
        MaskedGaussian.Blur(new float[256 * 256], new float[256 * 256], 256, 256, sigma); // warm up the JIT

        var best = TimeSpan.MaxValue;
        for (var run = 0; run < 3; run++)
        {
            var watch = Stopwatch.StartNew();
            MaskedGaussian.Blur(plane, weight, size, size, sigma);
            watch.Stop();
            output.WriteLine($"4096 px masked blur, sigma 24: {watch.Elapsed.TotalMilliseconds:F0} ms");
            if (watch.Elapsed < best)
                best = watch.Elapsed;
        }
        output.WriteLine($"Best of 3: {best.TotalMilliseconds:F0} ms on {Environment.ProcessorCount} logical cores");
        // Timing is asserted only on request (VM_PERF=1, Release build): other test classes run in
        // parallel and machines vary, so a default run just reports the time.
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(best < TimeSpan.FromSeconds(2), $"took {best.TotalMilliseconds:F0} ms");
    }
}

public class FrequencySeparationTests
{
    [Fact]
    public void Base_plus_detail_gives_back_the_image()
    {
        const int w = 50, h = 40;
        var image = PlanarImage.FromPlanes(w, h, GaussianTests.RandomPlane(w, h, 12), GaussianTests.RandomPlane(w, h, 13));
        var weight = GaussianTests.RandomPlane(w, h, 14).Select(v => v > 0.2f ? 1f : 0f).ToArray();
        foreach (var mask in new[] { null, weight })
        {
            var layers = FrequencySeparation.Split(image, mask, 4f);
            var back = FrequencySeparation.Recombine(layers);
            for (var c = 0; c < 2; c++)
            {
                for (var i = 0; i < w * h; i++)
                    Assert.Equal(image[c][i], back[c][i], 1e-6f);
            }
        }
    }

    [Fact]
    public void Detail_holds_the_fine_texture_and_base_the_tone()
    {
        // A tone ramp plus a fine checkerboard: the base keeps the ramp, the detail the checkerboard.
        const int w = 64, h = 64;
        var plane = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
                plane[y * w + x] = 0.3f + 0.004f * x + ((x + y) % 2 == 0 ? 0.05f : -0.05f);
        }
        var (baseLayer, detail) = FrequencySeparation.Split(plane, null, w, h, 3f);
        for (var x = 16; x < 48; x++)
        {
            Assert.Equal(0.3f + 0.004f * x, baseLayer[32 * w + x], 2e-3f);
            Assert.Equal((x + 32) % 2 == 0 ? 0.05f : -0.05f, detail[32 * w + x], 2e-3f);
        }
    }

    [Fact]
    public void Difference_of_gaussians_finds_a_dark_blob()
    {
        const int w = 64, h = 64;
        var plane = Enumerable.Repeat(0.7f, w * h).ToArray();
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if ((x - 32) * (x - 32) + (y - 32) * (y - 32) <= 9)
                    plane[y * w + x] = 0.3f;
            }
        }
        var dog = DifferenceOfGaussians.Compute(plane, w, h, 2f, 6f);
        Assert.True(dog[32 * w + 32] < -0.05f);
        Assert.Equal(dog.Min(), dog[32 * w + 32]);
        Assert.Equal(0f, dog[5 * w + 5], 1e-6f); // flat skin far away
    }
}

public class DistanceTransformTests
{
    [Fact]
    public void Matches_brute_force_distance_and_nearest_source()
    {
        const int w = 47, h = 33;
        var random = new Random(15);
        var sources = Enumerable.Range(0, w * h).Select(_ => random.NextDouble() < 0.02).ToArray();
        var field = DistanceTransform.Compute(sources, w, h);
        var sourceIndices = Enumerable.Range(0, w * h).Where(i => sources[i]).ToArray();
        for (var i = 0; i < w * h; i++)
        {
            int x = i % w, y = i / w;
            var best = sourceIndices.Min(s => Dist2(x, y, s % w, s / w));
            Assert.Equal(Math.Sqrt(best), field.Distance[i], 1e-4);
            var n = field.Nearest[i];
            Assert.True(sources[n]);
            Assert.Equal(best, Dist2(x, y, n % w, n / w)); // ties may pick either source, but it is a nearest one
        }
    }

    [Fact]
    public void No_sources_gives_infinity_and_minus_one()
    {
        var field = DistanceTransform.Compute(new bool[20], 5, 4);
        Assert.All(field.Distance, d => Assert.True(float.IsPositiveInfinity(d)));
        Assert.All(field.Nearest, n => Assert.Equal(-1, n));
    }

    [Fact]
    public void A_single_source_gives_exact_euclidean_distances()
    {
        var sources = new bool[100 * 60];
        sources[20 * 100 + 70] = true;
        var field = DistanceTransform.Compute(sources, 100, 60);
        Assert.Equal(5f, field.Distance[(20 + 4) * 100 + 70 + 3]);
        Assert.Equal(MathF.Sqrt(70 * 70 + 20 * 20), field.Distance[0], 1e-4f);
        Assert.All(field.Nearest, n => Assert.Equal(20 * 100 + 70, n));
    }

    private static int Dist2(int x0, int y0, int x1, int y1) => (x0 - x1) * (x0 - x1) + (y0 - y1) * (y0 - y1);
}

public class MorphologyTests
{
    [Theory]
    [InlineData(3f)]
    [InlineData(2.5f)]
    [InlineData(5.9f)]
    public void Dilating_a_point_with_a_disk_gives_the_disk(float radius)
    {
        const int size = 21;
        var mask = new float[size * size];
        mask[10 * size + 10] = 1f;
        var dilated = Morphology.Dilate(mask, size, size, radius);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var inside = (x - 10) * (x - 10) + (y - 10) * (y - 10) <= radius * radius;
                Assert.Equal(inside ? 1f : 0f, dilated[y * size + x]);
            }
        }
    }

    [Fact]
    public void Dilating_a_point_with_a_square_gives_the_square()
    {
        const int size = 15;
        var mask = new float[size * size];
        mask[7 * size + 7] = 1f;
        var dilated = Morphology.Dilate(mask, size, size, 3f, StructuringElement.Square);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
                Assert.Equal(Math.Abs(x - 7) <= 3 && Math.Abs(y - 7) <= 3 ? 1f : 0f, dilated[y * size + x]);
        }
    }

    [Theory]
    [InlineData(StructuringElement.Disk)]
    [InlineData(StructuringElement.Square)]
    public void Grey_dilate_and_erode_match_brute_force_max_and_min(StructuringElement shape)
    {
        const int w = 29, h = 19;
        const float r = 3.2f;
        var mask = GaussianTests.RandomPlane(w, h, 16);
        var dilated = Morphology.Dilate(mask, w, h, r, shape);
        var eroded = Morphology.Erode(mask, w, h, r, shape);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                float max = float.MinValue, min = float.MaxValue;
                for (var yy = 0; yy < h; yy++)
                {
                    for (var xx = 0; xx < w; xx++)
                    {
                        int dx = xx - x, dy = yy - y;
                        var inside = shape == StructuringElement.Disk ? dx * dx + dy * dy <= r * r : Math.Abs(dx) <= 3 && Math.Abs(dy) <= 3;
                        if (!inside)
                            continue;
                        max = Math.Max(max, mask[yy * w + xx]);
                        min = Math.Min(min, mask[yy * w + xx]);
                    }
                }
                Assert.Equal(max, dilated[y * w + x]);
                Assert.Equal(min, eroded[y * w + x]);
            }
        }
    }

    [Fact]
    public void Erode_does_not_eat_in_from_the_image_border()
    {
        var mask = Enumerable.Repeat(1f, 10 * 10).ToArray();
        Assert.All(Morphology.Erode(mask, 10, 10, 3f), v => Assert.Equal(1f, v));
    }

    [Fact]
    public void Close_bridges_a_narrow_gap_and_open_removes_a_speck()
    {
        const int w = 40, h = 20;
        var mask = new float[w * h];
        for (var y = 5; y < 15; y++)
        {
            for (var x = 5; x < 35; x++)
            {
                if (x != 20)
                    mask[y * w + x] = 1f; // a bar with a 1 px slit
            }
        }
        var closed = Morphology.Close(mask, w, h, 2f);
        Assert.Equal(1f, closed[10 * w + 20]);
        Assert.Equal(0f, closed[2 * w + 20]);

        var speck = (float[])mask.Clone();
        speck[1 * w + 1] = 1f;
        var opened = Morphology.Open(speck, w, h, 1f);
        Assert.Equal(0f, opened[1 * w + 1]);
        Assert.Equal(1f, opened[10 * w + 10]);
    }

    [Fact]
    public void Fill_holes_fills_enclosed_background_only()
    {
        const int w = 20, h = 20;
        var mask = new float[w * h];
        for (var y = 3; y <= 12; y++)
        {
            for (var x = 3; x <= 12; x++)
            {
                if (x == 3 || x == 12 || y == 3 || y == 12)
                    mask[y * w + x] = 1f; // a closed ring
            }
        }
        mask[0] = 0.2f; // background touching the border keeps its value
        var filled = Morphology.FillHoles(mask, w, h);
        Assert.Equal(1f, filled[8 * w + 8]);
        Assert.Equal(0f, filled[15 * w + 15]);
        Assert.Equal(0.2f, filled[0]);
    }

    [Fact]
    public void Labels_components_in_scan_order_with_both_connectivities()
    {
        const int w = 10, h = 6;
        var mask = new float[w * h];
        mask[1 * w + 1] = 1f;
        mask[2 * w + 2] = 1f; // diagonal neighbour of (1,1)
        for (var x = 5; x < 9; x++)
            mask[4 * w + x] = 1f;

        var eight = Morphology.Label(mask, w, h);
        Assert.Equal(2, eight.Count);
        Assert.Equal(1, eight.Labels[1 * w + 1]);
        Assert.Equal(1, eight.Labels[2 * w + 2]);
        Assert.Equal(2, eight.Largest());
        Assert.Equal(4, eight.Sizes[2]);
        Assert.Equal(4f, eight.Mask(2).Sum());

        var four = Morphology.Label(mask, w, h, eightConnected: false);
        Assert.Equal(3, four.Count);
        Assert.Equal(2, four.Labels[2 * w + 2]);
    }
}

public class StructureTensorTests
{
    [Theory]
    [InlineData(0.0)]
    [InlineData(30.0)]
    [InlineData(60.0)]
    [InlineData(90.0)]
    [InlineData(-45.0)]
    [InlineData(120.0)]
    public void Finds_the_direction_of_stripes(double lineDegrees)
    {
        // Stripes whose lines run at lineDegrees: intensity varies along the perpendicular.
        const int size = 96;
        var line = lineDegrees * Math.PI / 180;
        double nx = -Math.Sin(line), ny = Math.Cos(line);
        var plane = new float[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
                plane[y * size + x] = (float)(0.5 + 0.4 * Math.Sin(2 * Math.PI * (x * nx + y * ny) / 7.0));
        }
        var field = StructureTensor.Compute(plane, size, size, 1f, 4f);
        var i = 48 * size + 48;
        var diff = Math.Abs(field.Orientation[i] - line) % Math.PI;
        diff = Math.Min(diff, Math.PI - diff);
        Assert.True(diff < 2 * Math.PI / 180, $"orientation {field.Orientation[i] * 180 / Math.PI:F2} deg, expected {lineDegrees}");
        Assert.True(field.Coherence[i] > 0.9f);
        Assert.InRange(field.Orientation[i], (float)(-Math.PI / 2), (float)(Math.PI / 2));
    }

    [Fact]
    public void Isotropic_noise_has_low_coherence_and_flat_has_none()
    {
        const int size = 128;
        var noise = GaussianTests.RandomPlane(size, size, 17);
        var field = StructureTensor.Compute(noise, size, size, 0.7f, 6f);
        var mean = 0.0;
        for (var y = 32; y < 96; y++)
        {
            for (var x = 32; x < 96; x++)
                mean += field.Coherence[y * size + x];
        }
        Assert.True(mean / (64 * 64) < 0.3, $"mean coherence {mean / (64 * 64):F3}");

        var flat = StructureTensor.Compute(Enumerable.Repeat(0.5f, 400).ToArray(), 20, 20, 1f, 2f);
        Assert.All(flat.Coherence, c => Assert.Equal(0f, c));
    }
}
