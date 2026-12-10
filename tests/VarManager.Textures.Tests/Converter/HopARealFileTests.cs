using System.Diagnostics;
using System.IO.Compression;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-2 hop A on the user's own DAZ files in samples/ (git-ignored): the G2F starter essentials,
/// the extracted Cayman G3 kit (samples/kits/g3uv-g2f) and the Victoria 4 product zip. Returns early
/// when they're absent. With VM_REVIEW set, writes debug sheets to out/review/T11-2/ (git-ignored).
/// </summary>
[Collection(LargeImages.Name)]
public class HopARealFileTests(ITestOutputHelper output) : IDisposable, IClassFixture<ReleaseAfterClass<HopARealFileTests>>
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static readonly string[] Tiles = ["face", "torso", "limbs"];

    /// <summary>The scan roots: the starter essentials, the G3 kit, and V4's UV set extracted to a temp folder.</summary>
    private DazLibraryScan? Scan()
    {
        if (Samples.Root is not { } root || !Directory.Exists(Path.Combine(root, "Starter essentials")))
            return null;
        var roots = new List<string> { Path.Combine(root, "Starter essentials"), Path.Combine(root, "kits", "g3uv-g2f", "Content") };
        if (Samples.Find("Victoria4", "*.zip") is { } zip)
        {
            // The product zip is read in place; only its one UV set is copied, to a temp folder deleted after the test.
            using var archive = ZipFile.OpenRead(zip);
            var entry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("Genesis 2/Female/UV Sets/DAZ 3D/Victoria 4/Victoria 4.dsf", StringComparison.OrdinalIgnoreCase));
            if (entry is not null)
            {
                var target = _temp.File("v4/data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Victoria 4/Victoria 4.dsf");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target);
                roots.Add(_temp.File("v4"));
            }
        }
        return DazLibraryScanner.Scan(roots);
    }

    private static string ReviewFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-2")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T11-2")).FullName;
    }

    [SamplesFact]
    public void G3_kit_projection_p99_is_under_the_limit_and_the_cache_is_reused()
    {
        var scan = Scan()!;
        Assert.True(scan.Route("g3")!.Available, scan.Route("g3")!.Describe());
        const int resolution = 4096;
        var log = new List<string>();
        void Log(string line)
        {
            lock (log)
                log.Add(line);
            output.WriteLine(line);
        }
        var cache = new CorrespondenceCache(_temp.File("corr"), Log);
        var uvMaps = new UvMapCache(_temp.File("uvmaps"));

        var source = HopASource.FromScan(scan, "g3");
        var built = new Dictionary<string, TileCorrespondence>();
        var allDistances = 0;
        foreach (var name in Tiles)
        {
            var watch = Stopwatch.StartNew();
            var c = cache.GetOrBuild(source, VamTileTable.Default[name], resolution, uvMaps);
            output.WriteLine($"g3 {name} {resolution}: build {watch.ElapsedMilliseconds} ms (incl. .dsf parse on the first tile, UV map raster and cache save); {c.Projection}; graft texels per graft: "
                + string.Join(", ", c.Grafts.Select((g, i) => $"{g} {c.Graft.Count(x => x == i)}")) + $"; unmapped {c.UnmappedTexels}");
            built[name] = c;
            allDistances += c.Projection.Texels;
            if (c.Projection.Texels > 0)
                Assert.True(c.Projection.P99Cm < GraftProjectionStats.P99LimitCm, $"{name}: p99 {c.Projection.P99Cm} cm");
            Assert.Equal(0, c.UnmappedTexels);
            WriteSheets(c);
        }
        Assert.True(allDistances > 10000, "the grafts should cover many texels");
        Assert.True(built.Values.Sum(c => c.Graft.Count(g => g >= 0)) == allDistances);

        // Second run: a fresh source (nothing parsed) hits the cache for every tile.
        var again = HopASource.FromScan(scan, "g3");
        foreach (var name in Tiles)
        {
            log.Clear();
            var watch = Stopwatch.StartNew();
            var hit = cache.GetOrBuild(again, VamTileTable.Default[name], resolution, uvMaps);
            output.WriteLine($"g3 {name} {resolution}: cache hit {watch.ElapsedMilliseconds} ms");
            Assert.Single(log, l => l.StartsWith($"correspondence cache hit: route g3, tile {name}, {resolution}"));
            Assert.Equal(built[name].U, hit.U);
            Assert.Equal(built[name].Map, hit.Map);
        }
        Assert.False(again.AnyLoaded);
        foreach (var file in Directory.GetFiles(_temp.File("corr")))
            output.WriteLine($"  {Path.GetFileName(file)}: {new FileInfo(file).Length / 1024} KB");
    }

    [SamplesFact]
    public void V4_route_maps_every_texel_without_grafts()
    {
        var scan = Scan()!;
        Assert.True(scan.Route("v4")!.Available, scan.Route("v4")!.Describe());
        var source = HopASource.FromScan(scan, "v4");
        foreach (var name in Tiles)
        {
            var c = HopA.Build(source, VamTileTable.Default[name], 2048, log: output.WriteLine);
            Assert.Equal(0, c.UnmappedTexels);
            Assert.Equal(0, c.Projection.Texels);
            WriteSheets(c);
        }
    }

    [SamplesFact]
    public void G2f_route_with_the_base_set_as_source_is_the_identity()
    {
        var scan = Scan()!;
        Assert.True(scan.Route("g2f")!.Available, scan.Route("g2f")!.Describe());
        var baseSet = scan.Route("g2f")!.Files.Single(f => f.File.Path.EndsWith("Base Female.dsf", StringComparison.OrdinalIgnoreCase)).FoundAt!;
        var source = HopASource.FromScan(scan, "g2f", baseSet);
        const int resolution = 1024;
        foreach (var name in Tiles)
        {
            var c = HopA.Build(source, VamTileTable.Default[name], resolution);
            Assert.Equal(0, c.UnmappedTexels);
            double worst = 0;
            for (var i = 0; i < c.TexelCount; i++)
            {
                if (c.Map[i] < 0)
                    continue;
                var u = (i % resolution + 0.5) / resolution;
                var v = 1 - (i / resolution + 0.5) / resolution;
                worst = Math.Max(worst, Math.Max(Math.Abs(c.U[i] - u), Math.Abs(c.V[i] - v)));
                Assert.Equal(name, c.Maps[c.Map[i]]);
            }
            output.WriteLine($"g2f identity {name}: worst UV error {worst * resolution:0.00000} texels");
            Assert.True(worst * resolution < 1e-3);
        }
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
    }

    /// <summary>
    /// Debug sheets: UV colours, the same with graft areas highlighted, and a source-space checker,
    /// each at 1024; crops of the checker and the highlight around each graft, and full-resolution
    /// close-ups of the checker on four points of each graft's border.
    /// </summary>
    private void WriteSheets(TileCorrespondence c)
    {
        ReportRange(c);
        // VM-250: the sheets are review output, written only with VM_REVIEW set.
        if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
            return;
        var folder = ReviewFolder();
        var prefix = Path.Combine(folder, $"{c.RouteId}_{c.Tile}");
        var factor = Math.Max(1, c.Resolution / 1024);
        var uv = CorrespondenceSheets.UvSheet(c);
        var highlight = CorrespondenceSheets.UvSheet(c, highlightGrafts: true);
        var checker = CorrespondenceSheets.CheckerSheet(c, cellsPerUnit: 48);
        ImageIO.SavePng(Downscale(uv, factor), prefix + "_uv.png");
        ImageIO.SavePng(Downscale(checker, factor), prefix + "_checker.png");
        if (c.Grafts.Count == 0)
            return;
        ImageIO.SavePng(Downscale(highlight, factor), prefix + "_grafts.png");
        var fine = CorrespondenceSheets.CheckerSheet(c, cellsPerUnit: 256);
        var bounds = CorrespondenceSheets.GraftBounds(c);
        for (var g = 0; g < bounds.Length; g++)
        {
            if (bounds[g] is not { } b)
                continue;
            var size = Math.Min(c.Resolution, Math.Max(512, Math.Max(b.X1 - b.X0, b.Y1 - b.Y0) + 128));
            int x0 = (b.X0 + b.X1 - size) / 2, y0 = (b.Y0 + b.Y1 - size) / 2;
            var shrink = Math.Max(1, size / 1024);
            ImageIO.SavePng(Downscale(Crop(fine, x0, y0, size), shrink), $"{prefix}_crop_{c.Grafts[g]}_checker.png");
            ImageIO.SavePng(Downscale(Crop(highlight, x0, y0, size), shrink), $"{prefix}_crop_{c.Grafts[g]}_uv.png");

            // Full-resolution close-ups on the graft border, where continuity matters: four border
            // texels spread through the border in scan order.
            var border = new List<int>();
            for (var i = 0; i < c.TexelCount; i++)
            {
                if (c.Graft[i] == g && CorrespondenceSheets.GraftBorder(c, i % c.Resolution, i / c.Resolution))
                    border.Add(i);
            }
            for (var k = 0; k < 4 && border.Count > 0; k++)
            {
                var at = border[(2 * k + 1) * border.Count / 8];
                const int close = 384;
                ImageIO.SavePng(Crop(fine, at % c.Resolution - close / 2, at / c.Resolution - close / 2, close), $"{prefix}_border_{c.Grafts[g]}_{k}.png");
            }
        }
        output.WriteLine($"  sheets: {prefix}_*.png");
    }

    private static PlanarImage Downscale(PlanarImage image, int factor)
    {
        if (factor == 1)
            return image;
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
