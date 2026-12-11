using System.Diagnostics;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>The previews' crop fast path and map cache (T9-3), on procedural maps.</summary>
public class PreviewCropTests
{
    /// <summary>A rippled height field with bumps, as slopes: relief in every direction.</summary>
    internal static PlanarImage Relief(int size, int seed = 3)
    {
        var random = new Random(seed);
        var height = new float[size * size];
        for (var i = 0; i < 12; i++)
        {
            float cx = random.Next(size), cy = random.Next(size), s = 2 + random.Next(size / 8 + 1);
            var reach = (int)(4 * s);
            for (var y = Math.Max(0, (int)cy - reach); y < Math.Min(size, (int)cy + reach); y++)
            {
                for (var x = Math.Max(0, (int)cx - reach); x < Math.Min(size, (int)cx + reach); x++)
                    height[y * size + x] += MathF.Exp(-((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (2 * s * s));
            }
        }
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
                height[y * size + x] += 0.1f * MathF.Sin(x * 0.7f) * MathF.Cos(y * 0.45f);
        }
        return NormalSlopes.FromHeight(height, size, size, 6f);
    }

    internal static PlanarImage Albedo(int size)
    {
        var image = new PlanarImage(size, size, 3);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                image.Set(0, x, y, 0.55f + 0.3f * x / size);
                image.Set(1, x, y, 0.40f + 0.2f * y / size);
                image.Set(2, x, y, 0.35f);
            }
        }
        return image;
    }

    [Fact]
    public void A_1_to_1_relit_crop_is_the_crop_of_the_relit_tile()
    {
        var slopes = Relief(96);
        var albedo = Albedo(96);
        var rect = new PreviewRect(24 / 96.0, 40 / 96.0, 48 / 96.0, 32 / 96.0);
        foreach (var (azimuth, elevation) in new[] { (135.0, 35.0), (0.0, 20.0), (250.0, 70.0) })
        {
            var options = new RelightOptions { ElevationDegrees = elevation };
            foreach (var a in new[] { null, albedo })
            {
                var whole = Relight.Render(slopes, azimuth, a, options);
                var expected = SheetImages.Crop(whole, 24, 40, 48, 32);
                var crop = PreviewCrop.Relit(slopes, rect, 48, 32, azimuth, elevation, a);
                Assert.Equal(48, crop.Width);
                Assert.Equal(32, crop.Height);
                for (var c = 0; c < 3; c++)
                    Assert.Equal(expected[c], crop[c]);
            }
        }
    }

    [Fact]
    public void A_shrunk_relit_crop_lights_the_box_averaged_slopes()
    {
        var slopes = Relief(128);
        var rect = new PreviewRect(0.25, 0.25, 0.5, 0.5);
        var shrunk = SheetImages.Shrink(SheetImages.Crop(slopes, 32, 32, 64, 64), 4);
        var expected = Relight.Render(shrunk, 135, null, new RelightOptions { ElevationDegrees = 35 });
        var crop = PreviewCrop.Relit(slopes, rect, 16, 16, 135, 35);
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < expected[c].Length; i++)
                Assert.Equal(expected[c][i], crop[c][i], 5);
        }
    }

    [Fact]
    public void Sample_is_a_crop_at_1_to_1_and_a_box_shrink_at_a_whole_factor()
    {
        var image = Albedo(64);
        image.Set(1, 10, 11, 0.9f);
        var crop = PreviewCrop.Sample(image, new PreviewRect(8 / 64.0, 8 / 64.0, 16 / 64.0, 16 / 64.0), 16, 16);
        var expected = SheetImages.Crop(image, 8, 8, 16, 16);
        for (var c = 0; c < 3; c++)
            Assert.Equal(expected[c], crop[c]);

        var whole = PreviewCrop.Sample(image, PreviewRect.Whole, 16, 16);
        var shrunk = SheetImages.Shrink(image, 4);
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < shrunk[c].Length; i++)
                Assert.Equal(shrunk[c][i], whole[c][i], 6);
        }

        // Enlarged: each texel repeats as a block (zoomed in past 1:1).
        var enlarged = PreviewCrop.Sample(image, new PreviewRect(10 / 64.0, 11 / 64.0, 2 / 64.0, 2 / 64.0), 8, 8);
        Assert.Equal(0.9f, enlarged.Get(1, 0, 0));
        Assert.Equal(0.9f, enlarged.Get(1, 3, 3));
        Assert.NotEqual(0.9f, enlarged.Get(1, 4, 0));
    }

    [Fact]
    public void Maps_of_different_sizes_give_the_same_place()
    {
        // A 2048-style normal map and a 1024-style diffuse of the same tile: the same rect samples the same spot.
        var big = new PlanarImage(64, 64, 1);
        var small = new PlanarImage(32, 32, 1);
        big.Set(0, 40, 20, 1f);
        big.Set(0, 41, 20, 1f);
        big.Set(0, 40, 21, 1f);
        big.Set(0, 41, 21, 1f);
        small.Set(0, 20, 10, 1f);
        var rect = new PreviewRect(0.5, 0.25, 0.25, 0.25);
        var a = PreviewCrop.Sample(big, rect, 8, 8);
        var b = PreviewCrop.Sample(small, rect, 8, 8);
        Assert.Equal(a[0], b[0]);
    }

    [Theory]
    [InlineData(4096, 4096, 1024, 1024, 1024, 1024)]
    [InlineData(4096, 4096, 900, 900, 820, 820)]
    [InlineData(512, 512, 1024, 1024, 512, 512)]
    [InlineData(4096, 4096, 3000, 3000, 1024, 1024)]
    [InlineData(64, 64, 700, 700, 64, 64)]
    public void OutputSize_is_1_to_1_or_a_whole_factor_and_never_over_1024(int tw, int th, int vw, int vh, int ew, int eh)
    {
        Assert.Equal((ew, eh), PreviewCrop.OutputSize(tw, th, vw, vh));
    }

    [Fact]
    public void Cache_decodes_each_map_once_and_drops_the_least_recently_used_past_its_budget()
    {
        // Each 32 × 32 × 3 image is 12 KiB; the budget holds two.
        var cache = new PreviewImageCache(2 * 32 * 32 * 3 * sizeof(float));
        PlanarImage Make() => Albedo(32);
        var a = cache.Image("a", Make);
        Assert.Same(a, cache.Image("a", Make));
        Assert.Equal(1, cache.Loads);
        cache.Image("b", Make);
        cache.Image("a", Make); // a is now the most recent
        cache.Image("c", Make); // over budget: b goes
        Assert.Equal(3, cache.Loads);
        Assert.True(cache.ContainsImage("a"));
        Assert.False(cache.ContainsImage("b"));
        Assert.True(cache.ContainsImage("c"));
        Assert.Equal(2, cache.Count);
        Assert.Equal(2L * 32 * 32 * 3 * sizeof(float), cache.Bytes);
    }

    [Theory]
    [InlineData(4096, 2048, 1024, 1024, 1024, 512)]
    [InlineData(100, 3000, 500, 500, 17, 500)]
    [InlineData(300, 200, 1024, 100, 150, 100)]
    public void OutputSize_keeps_the_aspect_of_a_non_square_crop(int tw, int th, int vw, int vh, int ew, int eh)
    {
        Assert.Equal((ew, eh), PreviewCrop.OutputSize(tw, th, vw, vh));
    }

    [Fact]
    public void A_rect_past_the_edge_is_moved_inside_the_image_keeping_its_size()
    {
        Assert.Equal((75, 0, 25, 25), new PreviewRect(0.9, -0.2, 0.25, 0.25).Texels(100, 100));
        Assert.Equal((0, 50, 100, 50), new PreviewRect(-0.5, 0.7, 1.5, 0.5).Texels(100, 100));
        var image = Albedo(100);
        var sampled = PreviewCrop.Sample(image, new PreviewRect(0.9, -0.2, 0.25, 0.25), 25, 25);
        var expected = SheetImages.Crop(image, 75, 0, 25, 25);
        for (var c = 0; c < 3; c++)
            Assert.Equal(expected[c], sampled[c]);
    }

    [Fact]
    public void A_render_needing_more_than_the_budget_keeps_its_maps_for_the_next_render()
    {
        // The budget holds one 32 × 32 image; a render needs two (before and after).
        var cache = new PreviewImageCache(32 * 32 * 3 * sizeof(float));
        PlanarImage Make() => Albedo(32);
        for (var drag = 0; drag < 5; drag++)
        {
            using var lease = cache.Use();
            lease.Image("before", Make);
            lease.Image("after", Make);
        }
        Assert.Equal(2, cache.Loads); // each decoded once over five light changes
        Assert.Equal(2, cache.Count);

        // A render that no longer needs them lets the cache meet its budget again.
        using (var lease = cache.Use())
            lease.Image("other", Make);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.ContainsImage("other"));
        Assert.Equal(32L * 32 * 3 * sizeof(float), cache.Bytes);
    }

    [Fact]
    public void A_render_still_running_when_the_cache_is_cleared_puts_nothing_back()
    {
        var cache = new PreviewImageCache();
        using (var late = cache.Use())
        {
            late.Image("before", () => Albedo(32));
            cache.Clear();
            Assert.Equal(32, late.Image("after", () => Albedo(32)).Width);
            Assert.Equal((0, 0L), (cache.Count, cache.Bytes));
        }
        Assert.Equal((0, 0L), (cache.Count, cache.Bytes));

        cache.Image("next", () => Albedo(32));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Cache_drops_alpha()
    {
        var cache = new PreviewImageCache();
        var rgba = new PlanarImage(8, 8, 4);
        var kept = cache.Image("rgba", () => rgba);
        Assert.Equal(3, kept.Channels);
        Assert.Same(rgba[0], kept[0]);
        Assert.Equal(8L * 8 * 3 * sizeof(float), cache.Bytes);
    }

    [Fact]
    public void Cache_keeps_slopes_not_colours_and_never_keeps_a_failed_load()
    {
        var cache = new PreviewImageCache();
        var rgb = NormalSlopes.Encode(Relief(32));
        var slopes = cache.Slopes("n", NormalConvention.DirectX, () => rgb);
        Assert.Equal(2, slopes.Channels);
        Assert.Same(slopes, cache.Slopes("n", NormalConvention.DirectX, () => throw new InvalidOperationException()));
        Assert.NotSame(slopes, cache.Slopes("n", NormalConvention.OpenGL, () => rgb));

        Assert.Throws<IOException>(() => cache.Image("gone", () => throw new IOException("gone")));
        Assert.False(cache.ContainsImage("gone"));
        Assert.NotNull(cache.Image("gone", () => Albedo(4)));
    }

    [Fact]
    public async Task Cache_loads_a_map_once_when_two_renders_ask_at_the_same_time()
    {
        var cache = new PreviewImageCache();
        var started = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var calls = 0;
        PlanarImage Slow()
        {
            Interlocked.Increment(ref calls);
            started.Set();
            release.Wait(5000);
            return Albedo(8);
        }
        var first = Task.Run(() => cache.Image("x", Slow));
        started.Wait(5000);
        var second = Task.Run(() => cache.Image("x", Slow));
        await Task.Delay(50);
        release.Set();
        Assert.Same(await first, await second);
        Assert.Equal(1, calls);
    }
}

/// <summary>
/// The T9-3 criterion: a preview of a crop of about 1024 px updates within 1 s after a change. Measured
/// on a 4096 tile (the largest VaM skins use) with the maps already decoded, as after the first view:
/// a light change, a region change and the whole tile shrunk to 1024. Logged on every run; asserted only
/// with VM_PERF=1 on an otherwise idle machine.
/// </summary>
[Collection(LargeImages.Name)]
public class PreviewCropTimingTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<PreviewCropTimingTests>>
{
    [Fact]
    public void A_1024_crop_of_a_4096_tile_renders_within_a_second()
    {
        const int size = 4096;
        var cache = new PreviewImageCache();
        var rgb = NormalSlopes.Encode(PreviewCropTests.Relief(size));
        var slopes = cache.Slopes("normal", NormalConvention.DirectX, () => rgb);
        var albedo = cache.Image("diffuse", () => PreviewCropTests.Albedo(size));
        rgb = null!;
        LargeImages.Collect();

        // Warm up the code paths (JIT) on a small crop.
        PreviewCrop.Relit(slopes, new PreviewRect(0, 0, 0.05, 0.05), 64, 64, 135, 35, albedo);

        var cases = new (string Name, PreviewRect Rect, double Azimuth)[]
        {
            ("1:1 crop, light moved", new PreviewRect(0.25, 0.25, 0.25, 0.25), 60),
            ("1:1 crop, region moved", new PreviewRect(0.5, 0.4, 0.25, 0.25), 60),
            ("whole tile shrunk to 1024", PreviewRect.Whole, 200),
        };
        var worst = TimeSpan.Zero;
        foreach (var (name, rect, azimuth) in cases)
        {
            var clock = Stopwatch.StartNew();
            var (tx, ty, tw, th) = rect.Texels(size, size);
            var (w, h) = PreviewCrop.OutputSize(tw, th, 1024, 1024);
            var image = PreviewCrop.Relit(cache.Slopes("normal", NormalConvention.DirectX, () => throw new InvalidOperationException("decoded again")),
                rect, w, h, azimuth, 35, cache.Image("diffuse", () => throw new InvalidOperationException("decoded again")));
            var bitmap = ImageIO.ToBitmap(image);
            clock.Stop();
            Assert.Equal(1024, bitmap.PixelWidth);
            output.WriteLine($"{name}: {w} x {h} from {tw} x {th} texels at ({tx}, {ty}) in {clock.Elapsed.TotalMilliseconds:0} ms");
            if (clock.Elapsed > worst)
                worst = clock.Elapsed;
        }
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(worst < TimeSpan.FromSeconds(1), $"The slowest preview render took {worst.TotalMilliseconds:0} ms; the limit is 1 s.");
    }
}
