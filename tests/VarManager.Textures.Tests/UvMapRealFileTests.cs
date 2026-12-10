using System.Diagnostics;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// The UV maps on the user's own Genesis 2 Female files in samples/ (git-ignored), checked against
/// VaM's UV templates (samples/Genesis2female/UV Maps). Returns early when the files are absent.
/// With VM_REVIEW set, writes review sheets to out/review/T2-3/ in the repo (git-ignored).
/// </summary>
[Collection(LargeImages.Name)]
public class UvMapRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<UvMapRealFileTests>>
{
    private const int Resolution = 4096;

    /// <summary>How far (texels, Chebyshev) a template line may be from our outline and still count.</summary>
    private const int Tolerance = 2;

    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>The G2F figure and its Base Female UV set from samples/; fails the test when either is missing.</summary>
    private static UvMapSource Source() =>
        new(FindPath("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/."),
            FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/."));

    private static string ReviewFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T2-3")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T2-3")).FullName;
    }

    [SamplesTheory]
    [InlineData("face", "FACE")]
    [InlineData("torso", "TORSO")]
    [InlineData("limbs", "LIMBS")]
    public void IslandsMatchVamTemplate(string tileName, string templateWord)
    {
        var source = Source();
        var templatePath = Samples.Find("Genesis2female/UV Maps", $"G2F {templateWord} *.png");
        Assert.NotNull(templatePath);
        var tile = VamTileTable.Default[tileName];
        var watch = Stopwatch.StartNew();
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, tile, Resolution);
        output.WriteLine($"{tileName}: build {watch.ElapsedMilliseconds} ms (with .dsf parse), {maps.IslandCount} islands, {maps.TriangleCount} triangles, {maps.Island.Count(i => i >= 0)} island texels");

        var visible = maps.Island.Where(i => i >= 0).Distinct().Count();
        output.WriteLine($"  islands with texels: {visible} of {maps.IslandCount}; per surface: " + string.Join(", ",
            maps.TriangleSurface.Select((s, t) => (s, island: maps.TriangleIsland[t])).GroupBy(p => maps.SurfaceNames[p.s])
                .Select(g => $"{g.Key} {g.Select(p => p.island).Distinct().Count()}")));

        var template = ImageIO.Load(templatePath).Image;
        Assert.Equal(Resolution, template.Width);
        var line = new bool[template.PixelCount];
        for (var i = 0; i < line.Length; i++)
            line[i] = template[0][i] < 0.5f;
        var boundary = Boundary(maps);
        var nearLine = Dilate(line, Resolution, Tolerance);
        var nearIsland = Dilate(maps.Island.Select(i => i >= 0).ToArray(), Resolution, Tolerance);

        int boundaryCount = 0, boundaryHit = 0, lineCount = 0, lineHit = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (boundary[i])
            {
                boundaryCount++;
                if (nearLine[i])
                    boundaryHit++;
            }
            if (line[i])
            {
                lineCount++;
                if (nearIsland[i])
                    lineHit++;
            }
        }
        var outline = boundaryHit / (double)boundaryCount;
        var coverage = lineHit / (double)lineCount;
        output.WriteLine($"  island outline texels within {Tolerance} px of a template line: {outline:P2} of {boundaryCount}");
        output.WriteLine($"  template line pixels within {Tolerance} px of an island: {coverage:P2} of {lineCount}");

        foreach (var tight in new[] { 0, 1 })
        {
            var near = Dilate(line, Resolution, tight);
            var hits = boundary.Where((b, i) => b && near[i]).Count();
            output.WriteLine($"  outline texels within {tight} px of a template line: {hits / (double)boundaryCount:P2}");
        }

        WriteOverlay(maps, line, boundary, tileName);
        Assert.True(outline > 0.97, $"only {outline:P2} of the island outline lies on template lines");
        Assert.True(coverage > 0.99, $"only {coverage:P2} of the template lines lie on islands");
    }

    [SamplesFact]
    public void FaceTexelSize_IsPlausible()
    {
        var source = Source();
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["face"], Resolution);
        var sizes = new List<float>();
        for (var i = 0; i < maps.Triangle.Length; i++)
        {
            if (maps.Triangle[i] >= 0)
                sizes.Add(maps.TexelSizeMm[maps.Triangle[i]]);
        }
        sizes.Sort();
        float P(double q) => sizes[(int)(q * (sizes.Count - 1))];
        output.WriteLine($"face texel size (mm) at {Resolution}: min {P(0):0.0000}, p1 {P(0.01):0.0000}, p5 {P(0.05):0.0000}, median {P(0.5):0.0000}, p95 {P(0.95):0.0000}, p99 {P(0.99):0.0000}, max {P(1):0.0000}");
        foreach (var surface in maps.SurfaceNames.Select((name, index) => (name, index)).Where(s => maps.Surface.Contains(s.index)))
        {
            var values = maps.Triangle.Where((t, i) => t >= 0 && maps.Surface[i] == surface.index).Select(t => maps.TexelSizeMm[t]).Order().ToArray();
            output.WriteLine($"  {surface.name}: median {values[values.Length / 2]:0.0000} mm, {values.Length} texels");
        }

        // A head ~25 cm around the face front over ~3500 texels: about 0.05 to 0.1 mm per texel.
        Assert.InRange(P(0.5), 0.03f, 0.2f);
        Assert.InRange(P(0.01), 0.005f, P(0.5));
        Assert.InRange(P(0.99), P(0.5), 1f);

        // +V points up the face (+y in DAZ, cm) on most of the face tile.
        var up = 0;
        var total = 0;
        for (var t = 0; t < maps.TriangleCount; t++)
        {
            if (maps.SurfaceNames[maps.TriangleSurface[t]] != "Face")
                continue;
            total++;
            if (maps.FrameV[3 * t + 1] > 0.5f)
                up++;
        }
        output.WriteLine($"  Face triangles with +V pointing up: {up} of {total}");
        Assert.True(up > total * 0.8);

        // The position map lands on the head: above 140 cm.
        var position = maps.PositionMap();
        var heights = maps.Island.Select((island, i) => island >= 0 ? position[1][i] : float.NaN).Where(float.IsFinite).ToArray();
        output.WriteLine($"  face heights {heights.Min():0.0} .. {heights.Max():0.0} cm");
        Assert.InRange(heights.Min(), 130, 180);
    }

    [SamplesFact]
    public void Timings_BuildAndCacheHit()
    {
        var source = Source();
        using var dir = new TempDir();
        var cache = new UvMapCache(dir.File("cache"));
        var tile = VamTileTable.Default["torso"];

        var watch = Stopwatch.StartNew();
        _ = source.Geometry;
        _ = source.UvSet;
        var parse = watch.ElapsedMilliseconds;
        watch.Restart();
        var built = cache.GetOrBuild(source, tile, Resolution);
        var build = watch.ElapsedMilliseconds;

        var fresh = new UvMapSource(source.GeometryPath, source.UvSetPath);
        watch.Restart();
        var hit = cache.GetOrBuild(fresh, tile, Resolution);
        var load = watch.ElapsedMilliseconds;
        Assert.False(fresh.AnyLoaded);
        Assert.Equal(built.Triangle, hit.Triangle);

        watch.Restart();
        var image = built.IslandMask();
        var plan = EdgePadding.Plan(built.Island, Resolution, Resolution, EdgePadding.RadiusFor(Resolution));
        var planMs = watch.ElapsedMilliseconds;
        watch.Restart();
        plan.Fill(image[0]);
        var fillMs = watch.ElapsedMilliseconds;

        var size = new FileInfo(Directory.GetFiles(dir.File("cache")).Single()).Length;
        output.WriteLine($"torso {Resolution}: .dsf parse {parse} ms, build + save {build} ms, cache hit {load} ms, cache file {size / 1024} KB; padding plan {planMs} ms, fill one plane {fillMs} ms ({plan.PaddedTexels} texels)");
    }

    /// <summary>Island texels with a 4-neighbour in another island or the gutter.</summary>
    private static bool[] Boundary(UvTileMaps maps)
    {
        var n = maps.Resolution;
        var result = new bool[maps.TexelCount];
        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                var id = maps.Island[i];
                if (id < 0)
                    continue;
                result[i] = x == 0 || x == n - 1 || y == 0 || y == n - 1
                    || maps.Island[i - 1] != id || maps.Island[i + 1] != id || maps.Island[i - n] != id || maps.Island[i + n] != id;
            }
        });
        return result;
    }

    /// <summary>Square (Chebyshev) dilation by <paramref name="r"/>, separable.</summary>
    private static bool[] Dilate(bool[] mask, int n, int r)
    {
        var horizontal = new bool[mask.Length];
        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    var nx = x + dx;
                    if ((uint)nx < (uint)n && mask[y * n + nx])
                    {
                        horizontal[y * n + x] = true;
                        break;
                    }
                }
            }
        });
        var result = new bool[mask.Length];
        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                for (var dy = -r; dy <= r; dy++)
                {
                    var ny = y + dy;
                    if ((uint)ny < (uint)n && horizontal[ny * n + x])
                    {
                        result[y * n + x] = true;
                        break;
                    }
                }
            }
        });
        return result;
    }

    /// <summary>
    /// Review sheet: islands tinted (one hue per island), gutter white, template lines black, our
    /// island outline red. Full resolution plus a few 1024 crops at fine detail.
    /// </summary>
    private void WriteOverlay(UvTileMaps maps, bool[] line, bool[] boundary, string tileName)
    {
        // VM-250: review output, written only with VM_REVIEW set.
        if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
            return;
        var n = maps.Resolution;
        var sheet = new PlanarImage(n, n, 3);
        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                float r = 1, g = 1, b = 1;
                if (maps.Island[i] >= 0)
                {
                    var hue = (maps.Island[i] * 0.618034f) % 1f;
                    (r, g, b) = Hue(hue);
                    r = 0.6f + 0.4f * r;
                    g = 0.6f + 0.4f * g;
                    b = 0.6f + 0.4f * b;
                }
                if (line[i])
                    r = g = b = 0;
                if (boundary[i])
                    (r, g, b) = (1, 0, 0);
                sheet[0][i] = r;
                sheet[1][i] = g;
                sheet[2][i] = b;
            }
        });
        var folder = ReviewFolder();
        ImageIO.SavePng(Downscale(sheet, 4), Path.Combine(folder, $"{tileName}_overlay_1024.png"));
        ImageIO.SavePng(sheet, Path.Combine(folder, $"{tileName}_overlay_4096.png"));
        var crops = tileName switch
        {
            "face" => new[] { ("eye", 1300, 2100), ("nose", 1700, 2550), ("lips", 1600, 2950), ("jaw", 300, 3100) },
            "torso" => new[] { ("a", 1024, 1024), ("b", 2048, 2048), ("c", 3072, 3072) },
            _ => new[] { ("a", 1024, 1024), ("b", 2048, 2048), ("c", 3072, 3072) },
        };
        foreach (var (name, cx, cy) in crops)
            ImageIO.SavePng(Crop(sheet, cx - 256, cy - 256, 512), Path.Combine(folder, $"{tileName}_crop_{name}.png"));
        output.WriteLine($"  sheets in {folder}");
    }

    private static (float, float, float) Hue(float h)
    {
        var k = h * 6;
        float r = Math.Clamp(Math.Abs(k - 3) - 1, 0, 1), g = Math.Clamp(2 - Math.Abs(k - 2), 0, 1), b = Math.Clamp(2 - Math.Abs(k - 4), 0, 1);
        return (r, g, b);
    }

    private static PlanarImage Downscale(PlanarImage image, int factor)
    {
        int w = image.Width / factor, h = image.Height / factor;
        var result = new PlanarImage(w, h, image.Channels);
        for (var c = 0; c < image.Channels; c++)
        {
            var src = image[c];
            var dst = result[c];
            Parallel.For(0, h, y =>
            {
                for (var x = 0; x < w; x++)
                {
                    // Minimum keeps thin dark lines visible; red outlines survive in the red channel's max below.
                    float min = 1;
                    for (var dy = 0; dy < factor; dy++)
                    {
                        for (var dx = 0; dx < factor; dx++)
                            min = Math.Min(min, src[(y * factor + dy) * image.Width + x * factor + dx]);
                    }
                    dst[y * w + x] = min;
                }
            });
        }
        return result;
    }

    private static PlanarImage Crop(PlanarImage image, int x0, int y0, int size)
    {
        x0 = Math.Clamp(x0, 0, image.Width - size);
        y0 = Math.Clamp(y0, 0, image.Height - size);
        var result = new PlanarImage(size, size, image.Channels);
        for (var c = 0; c < image.Channels; c++)
        {
            for (var y = 0; y < size; y++)
                Array.Copy(image[c], (y0 + y) * image.Width + x0, result[c], y * size, size);
        }
        return result;
    }
}
