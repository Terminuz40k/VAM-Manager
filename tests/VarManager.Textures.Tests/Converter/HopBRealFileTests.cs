using System.Diagnostics;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-3 hop B on the user's own DAZ files in samples/ (git-ignored): the starter essentials (G2F,
/// G8, G8.1), the extracted Cayman kits (samples/kits/g3uv-g2f, samples/kits/g9uv-g8) and, for the
/// review sheets, the G9 sample skin. Skipped without samples/; with samples/ but a file missing,
/// the test fails and names the missing product.
/// </summary>
[Collection(LargeImages.Name)]
public class HopBRealFileTests(ITestOutputHelper output) : IDisposable, IClassFixture<ReleaseAfterClass<HopBRealFileTests>>
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static readonly string[] Tiles = ["face", "torso", "limbs"];

    private static DazLibraryScan Scan(string routeId)
    {
        var root = Samples.Root!;
        var roots = new[] { "Starter essentials", Path.Combine("kits", "g3uv-g2f", "Content"), Path.Combine("kits", "g9uv-g8", "Content") }
            .Select(r => Path.Combine(root, r)).ToList();
        foreach (var folder in roots)
            Assert.True(Directory.Exists(folder), $"samples/ is present but {folder} is missing (extract the kits into samples/kits/, see CLAUDE.md).");
        var scan = DazLibraryScanner.Scan(roots);
        var status = scan.Route(routeId)!;
        Assert.True(status.Available, status.Describe());
        return scan;
    }

    [SamplesFact]
    public void G9_route_leaves_under_0_01_percent_without_a_source_triangle_and_is_one_correspondence()
    {
        const int resolution = 4096;
        var scan = Scan("g9");
        var source = HopBSource.FromScan(scan, "g9");
        var cache = new CorrespondenceCache(_temp.File("corr"), output.WriteLine);
        var lookup = source.Lookup(output.WriteLine);
        int texels = 0, missed = 0;
        foreach (var name in Tiles)
        {
            var hopA = cache.GetOrBuild(source.HopA, VamTileTable.Default[name], resolution);
            var watch = Stopwatch.StartNew();
            var c = HopB.Compose(hopA, lookup, out var stats);
            output.WriteLine($"g9 {name} {resolution}: {stats}; compose {watch.ElapsedMilliseconds} ms");
            texels += stats.Texels;
            missed += stats.Missed;
            Assert.Equal(0, stats.Unpainted);

            // One correspondence straight into the G9 layout: the G9 skin is the only image sampled.
            Assert.Equal("g9", c.RouteId);
            Assert.Equal(RouteRegistry.TilesFor("g9")!.MapNames, c.Maps);
            Assert.Equal(hopA.Grafts.Concat(lookup.Grafts), c.Grafts);
            for (var i = 0; i < c.TexelCount; i++)
            {
                if (c.Map[i] >= 0)
                    Assert.True(c.U[i] is >= -0.01f and <= 1.01f && c.V[i] is >= -0.01f and <= 1.01f, $"texel {i}: ({c.U[i]}, {c.V[i]})");
            }
            ReportRange(c);
        }
        var percent = 100.0 * missed / texels;
        output.WriteLine($"g9 all tiles: {missed} of {texels} texels without a source triangle ({percent:0.00000} %)");
        Assert.True(percent < HopBStats.MissedLimitPercent, $"{percent:0.00000} % of texels without a source triangle");
    }

    [SamplesFact]
    public void G81_route_misses_under_0_01_percent_and_the_udim_offset_names_the_map()
    {
        const int resolution = 2048;
        var source = HopBSource.FromScan(Scan("g81"), "g81");
        Assert.Empty(source.Grafts);
        var lookup = source.Lookup(output.WriteLine);
        int texels = 0, missed = 0;
        foreach (var name in Tiles)
        {
            var c = HopB.Compose(HopA.Build(source.HopA, VamTileTable.Default[name], resolution), lookup, out var stats);
            output.WriteLine($"g81 {name} {resolution}: {stats}");
            texels += stats.Texels;
            missed += stats.Missed;
            Assert.Equal(RouteRegistry.TilesFor("g81")!.MapNames, c.Maps);
            // UDIM layout: a texel's u keeps its tile offset, and the offset names its map.
            for (var i = 0; i < c.TexelCount; i++)
            {
                if (c.Map[i] < 0)
                    continue;
                var tile = (int)Math.Floor(c.U[i]);
                var fraction = c.U[i] - tile;
                if (fraction is > 1e-3f and < 1 - 1e-3f)
                    Assert.Equal(c.Maps[c.Map[i]], RouteRegistry.TilesFor("g81")!.MapForUdim(1001 + tile));
            }
            ReportRange(c);
        }
        var percent = 100.0 * missed / texels;
        output.WriteLine($"g81 all tiles: {missed} of {texels} texels without a source triangle ({percent:0.00000} %)");
        Assert.True(percent < HopBStats.MissedLimitPercent, $"{percent:0.00000} %");
    }

    [SamplesFact]
    public void Composed_correspondence_is_cached_and_a_hit_reads_no_dsf()
    {
        const int resolution = 1024;
        var scan = Scan("g9");
        var log = new List<string>();
        var cache = new CorrespondenceCache(_temp.File("corr"), line =>
        {
            lock (log)
                log.Add(line);
            output.WriteLine(line);
        });
        var built = cache.GetOrBuild(HopBSource.FromScan(scan, "g9"), VamTileTable.Default["torso"], resolution);
        log.Clear();
        var again = HopBSource.FromScan(scan, "g9");
        var hit = cache.GetOrBuild(again, VamTileTable.Default["torso"], resolution);
        Assert.Single(log, l => l.StartsWith($"correspondence cache hit: route g9, tile torso, {resolution}"));
        Assert.False(again.AnyLoaded);
        Assert.Equal(built.Map, hit.Map);
        Assert.Equal(built.U, hit.U);
        Assert.Equal(built.V, hit.V);
    }

    /// <summary>
    /// Review sheets in out/review/T11-3/: per VaM tile, UV colours and a checker in the target
    /// layout with grafts highlighted for G9 and G8.1, and a preview of the G9 sample skin read
    /// through the composed correspondence (bilinear, no padding: that is T11-4), with
    /// full-resolution close-ups on hop B's graft border.
    /// </summary>
    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        const int resolution = 4096;
        var folder = Directory.CreateDirectory(Path.Combine(RepoRoot(), "out", "review", "T11-3")).FullName;
        var cache = new CorrespondenceCache(_temp.File("corr"));
        foreach (var route in new[] { "g9", "g81" })
        {
            var source = HopBSource.FromScan(Scan(route), route);
            foreach (var name in Tiles)
            {
                var c = cache.GetOrBuild(source, VamTileTable.Default[name], resolution);
                var prefix = Path.Combine(folder, $"{route}_{name}");
                ImageIO.SavePng(Downscale(CorrespondenceSheets.UvSheet(c, highlightGrafts: true), 4), prefix + "_uv.png");
                ImageIO.SavePng(Downscale(CorrespondenceSheets.CheckerSheet(c, cellsPerUnit: 48), 4), prefix + "_checker.png");
                if (route != "g9")
                    continue;
                var skin = SampleSkin(c);
                if (skin is null)
                {
                    output.WriteLine("no G9 sample skin in samples/Genesis9: skin preview skipped");
                    continue;
                }
                ImageIO.SavePng(Downscale(skin, 4), prefix + "_skin.png");
                // Hop B's graft is the last one (hop A's grafts come first).
                for (var g = c.Grafts.Count - 1; g < c.Grafts.Count; g++)
                {
                    var border = new List<int>();
                    for (var i = 0; i < c.TexelCount; i++)
                    {
                        if (c.Graft[i] == g && CorrespondenceSheets.GraftBorder(c, i % resolution, i / resolution))
                            border.Add(i);
                    }
                    for (var k = 0; k < 4 && border.Count > 0; k++)
                    {
                        var at = border[(2 * k + 1) * border.Count / 8];
                        ImageIO.SavePng(Crop(skin, at % resolution - 256, at / resolution - 256, 512), $"{prefix}_border_{k}.png");
                    }
                }
            }
            output.WriteLine($"sheets: {folder}");
        }
    }

    /// <summary>The G9 sample skin read through <paramref name="c"/>: one bilinear read per texel, map by map.</summary>
    private PlanarImage? SampleSkin(TileCorrespondence c)
    {
        var result = new PlanarImage(c.Resolution, c.Resolution, 3);
        for (var m = 0; m < c.Maps.Count; m++)
        {
            var name = char.ToUpperInvariant(c.Maps[m][0]) + c.Maps[m][1..];
            if (Samples.Find("Genesis9", $"*_{name}_D.*") is not { } file)
                return null;
            var image = ImageIO.Load(file).Image;
            var map = (sbyte)m;
            Parallel.For(0, c.Resolution, y =>
            {
                for (int i = y * c.Resolution, end = i + c.Resolution; i < end; i++)
                {
                    if (c.Map[i] != map)
                        continue;
                    var x = c.U[i] * image.Width - 0.5;
                    var yy = (1 - c.V[i]) * image.Height - 0.5;
                    int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(yy);
                    double fx = x - x0, fy = yy - y0;
                    for (var ch = 0; ch < 3; ch++)
                    {
                        var p = image[Math.Min(ch, image.Channels - 1)];
                        float At(int px, int py) => p[Math.Clamp(py, 0, image.Height - 1) * image.Width + Math.Clamp(px, 0, image.Width - 1)];
                        result[ch][i] = (float)((1 - fy) * ((1 - fx) * At(x0, y0) + fx * At(x0 + 1, y0)) + fy * ((1 - fx) * At(x0, y0 + 1) + fx * At(x0 + 1, y0 + 1)));
                    }
                }
            });
        }
        return result;
    }

    private void ReportRange(TileCorrespondence c)
    {
        for (var m = 0; m < c.Maps.Count; m++)
        {
            float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
            var count = 0;
            for (var i = 0; i < c.TexelCount; i++)
            {
                if (c.Map[i] != m)
                    continue;
                count++;
                minU = Math.Min(minU, c.U[i]);
                maxU = Math.Max(maxU, c.U[i]);
                minV = Math.Min(minV, c.V[i]);
                maxV = Math.Max(maxV, c.V[i]);
            }
            if (count > 0)
                output.WriteLine($"  {c.RouteId} {c.Tile} -> {c.Maps[m]}: {count} texels, u {minU:0.000}..{maxU:0.000}, v {minV:0.000}..{maxV:0.000}");
        }
        output.WriteLine($"  graft texels: " + string.Join(", ", c.Grafts.Select((g, i) => $"{g} {c.Graft.Count(x => x == i)}")));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return dir.FullName;
        }
        return Path.GetTempPath();
    }

    private static PlanarImage Downscale(PlanarImage image, int factor)
    {
        int w = image.Width / factor, h = image.Height / factor;
        var result = new PlanarImage(w, h, image.Channels);
        for (var ch = 0; ch < image.Channels; ch++)
        {
            var src = image[ch];
            var dst = result[ch];
            Parallel.For(0, h, y =>
            {
                for (var x = 0; x < w; x++)
                {
                    float sum = 0;
                    for (var dy = 0; dy < factor; dy++)
                    {
                        for (var dx = 0; dx < factor; dx++)
                            sum += src[(y * factor + dy) * image.Width + x * factor + dx];
                    }
                    dst[y * w + x] = sum / (factor * factor);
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
        for (var ch = 0; ch < image.Channels; ch++)
        {
            for (var y = 0; y < size; y++)
                Array.Copy(image[ch], (y0 + y) * image.Width + x0, result[ch], y * size, size);
        }
        return result;
    }
}
