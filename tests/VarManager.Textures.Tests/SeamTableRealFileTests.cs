using System.Diagnostics;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// The seam table on the user's own Genesis 2 Female files in samples/ (git-ignored), checked
/// through the T2-3 tile maps and drawn over VaM's UV templates (samples/Genesis2female/UV Maps).
/// Skipped without samples/; fails when samples/ is there but the files are missing. With VM_REVIEW set, writes review sheets to out/review/T2-4/ in the repo
/// (git-ignored).
/// </summary>
[Collection(LargeImages.Name)]
public class SeamTableRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<SeamTableRealFileTests>>
{
    private const int Resolution = 4096;

    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>The file under samples/ ending with <paramref name="suffix"/>; fails the test when it's missing.</summary>
    private static string Require(string suffix) =>
        FindPath(suffix) ?? throw new Xunit.Sdk.XunitException($"\"{suffix}\" not found under samples/.");

    private static UvMapSource Source() =>
        new(Require("Genesis 2/Female/Genesis2Female.dsf"), Require("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf"));

    private static string ReviewFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T2-4")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T2-4")).FullName;
    }

    [SamplesFact]
    public void EverySamplePair_IsTheSame3DPoint_WithinATenthOfAMillimetre()
    {
        var source = Source();
        var watch = Stopwatch.StartNew();
        var table = SeamTableBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default, Resolution);
        output.WriteLine($"build {watch.ElapsedMilliseconds} ms (with .dsf parse): {table.Seams.Count} seams, {table.SampleCount} samples");
        foreach (var group in Enumerable.Range(0, table.SampleCount)
            .GroupBy(i => $"{table.TileNames[table.TileA[i]]}/{table.SurfaceNames[table.SurfaceA[i]]} | {table.TileNames[table.TileB[i]]}/{table.SurfaceNames[table.SurfaceB[i]]}")
            .OrderBy(g => g.Key, StringComparer.Ordinal))
            output.WriteLine($"  {group.Key}: {group.Count()} samples in {group.Select(i => table.SampleSeam[i]).Distinct().Count()} seam(s)");
        foreach (var seam in table.Seams.Where(s => s.CrossTile))
            output.WriteLine($"  {seam.Label}: {seam.EdgeCount} edges, {seam.LengthMm:0} mm, {seam.SampleCount} samples");

        // The spec's important seams are there, on both sides of the body where they come in pairs.
        Assert.NotNull(table.Find("face|torso/neck"));
        foreach (var label in new[] { "torso|limbs/shoulder/left", "torso|limbs/shoulder/right", "torso|limbs/hip/left", "torso|limbs/hip/right" })
            Assert.NotNull(table.Find(label));

        var maps = VamTileTable.Default.Tiles.Where(t => t.Mesh == VamTile.FigureMesh)
            .ToDictionary(t => t.Name, t => UvTileMapBuilder.Build(source.Geometry, source.UvSet, t, 256));
        watch.Restart();
        var (worst, ambiguous) = SeamTableTests.MaxPairDistanceMm(table, maps);
        output.WriteLine($"worst pair distance {worst * 1000:0.000} µm over {table.SampleCount} samples ({watch.ElapsedMilliseconds} ms); "
            + $"{ambiguous} samples where the tile's UVs overlap (more than one surface point under the UV)");
        Assert.True(worst < 0.1f, $"worst pair {worst} mm apart");
        // Base Female folds a few nail and toe rims over in UV; that must stay rare.
        Assert.True(ambiguous < table.SampleCount / 100, $"{ambiguous} samples in UV overlaps");
    }

    [SamplesFact]
    public void Timings_BuildAndCacheHit()
    {
        var source = Source();
        using var dir = new TempDir();
        var cache = new SeamTableCache(dir.File("cache"));
        var watch = Stopwatch.StartNew();
        _ = source.Geometry;
        _ = source.UvSet;
        var parse = watch.ElapsedMilliseconds;
        watch.Restart();
        var built = cache.GetOrBuild(source, VamTileTable.Default, Resolution);
        var build = watch.ElapsedMilliseconds;
        var fresh = new UvMapSource(source.GeometryPath, source.UvSetPath);
        watch.Restart();
        var hit = cache.GetOrBuild(fresh, VamTileTable.Default, Resolution);
        var load = watch.ElapsedMilliseconds;
        Assert.False(fresh.AnyLoaded);
        Assert.Equal(built.UvB, hit.UvB);
        var size = new FileInfo(Directory.GetFiles(dir.File("cache")).Single()).Length;
        output.WriteLine($"seam table {Resolution}: .dsf parse {parse} ms, build + save {build} ms, cache hit {load} ms, cache file {size / 1024} KB, {built.SampleCount} samples");
    }

    /// <summary>
    /// Review sheets: each figure tile's wireframe and seams over VaM's template, full size and
    /// 1024, plus crops along the face|torso neck seam on both tiles.
    /// </summary>
    [ReviewTheory(NeedsSamples = true)] // VM-250: review output only, so only with VM_REVIEW set
    [InlineData("face", "FACE")]
    [InlineData("torso", "TORSO")]
    [InlineData("limbs", "LIMBS")]
    public void ReviewSheets_OverTheVamTemplates(string tileName, string templateWord)
    {
        var source = Source();
        var templatePath = Samples.Find("Genesis2female/UV Maps", $"G2F {templateWord} *.png")
            ?? throw new Xunit.Sdk.XunitException($"G2F {templateWord} template not found under samples/Genesis2female/UV Maps.");
        var tile = VamTileTable.Default[tileName];
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, tile, Resolution);
        var table = SeamTableBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default, Resolution);
        var template = ImageIO.Load(templatePath).Image;
        var watch = Stopwatch.StartNew();
        var sheet = UvWire.Render(maps, table, template);
        output.WriteLine($"{tileName}: render {watch.ElapsedMilliseconds} ms");

        var folder = ReviewFolder();
        ImageIO.SavePng(sheet, Path.Combine(folder, $"{tileName}_seams_4096.png"));
        ImageIO.SavePng(Downscale(sheet, 4), Path.Combine(folder, $"{tileName}_seams_1024.png"));

        // Crops centred on the neck seam on this tile, and at both ends of it.
        var t = table.TileIndex(tileName);
        var neck = table.Find("face|torso/neck")!;
        var points = table.SamplesOf(neck).Select(i => table.TileA[i] == t ? (table.UvA[2 * i], table.UvA[2 * i + 1]) : table.TileB[i] == t ? (table.UvB[2 * i], table.UvB[2 * i + 1]) : ((float, float)?)null)
            .Where(p => p is not null).Select(p => p!.Value).ToList();
        if (points.Count > 0)
        {
            int Px(float u) => (int)(u * Resolution);
            int Py(float v) => (int)((1 - v) * Resolution);
            var (minX, maxX) = (points.Min(p => Px(p.Item1)), points.Max(p => Px(p.Item1)));
            var (minY, maxY) = (points.Min(p => Py(p.Item2)), points.Max(p => Py(p.Item2)));
            output.WriteLine($"  neck seam on {tileName}: x {minX}..{maxX}, y {minY}..{maxY} (px at {Resolution})");
            var size = Math.Min(Resolution, Math.Max(512, Math.Max(maxX - minX, maxY - minY) + 256));
            var whole = Crop(sheet, (minX + maxX - size) / 2, (minY + maxY - size) / 2, size);
            ImageIO.SavePng(size > 1024 ? Downscale(whole, (size + 1023) / 1024) : whole, Path.Combine(folder, $"{tileName}_neck.png"));
            var first = points[0];
            var last = points[^1];
            var mid = points[points.Count / 2];
            ImageIO.SavePng(Crop(sheet, Px(first.Item1) - 192, Py(first.Item2) - 192, 384), Path.Combine(folder, $"{tileName}_neck_start.png"));
            ImageIO.SavePng(Crop(sheet, Px(mid.Item1) - 192, Py(mid.Item2) - 192, 384), Path.Combine(folder, $"{tileName}_neck_middle.png"));
            ImageIO.SavePng(Crop(sheet, Px(last.Item1) - 192, Py(last.Item2) - 192, 384), Path.Combine(folder, $"{tileName}_neck_end.png"));
        }
        output.WriteLine($"  sheets in {folder}");
    }

    private static PlanarImage Downscale(PlanarImage image, int factor)
    {
        int w = image.Width / factor, h = image.Height / factor;
        var result = new PlanarImage(w, h, image.Channels);
        // Per pixel, keep the most saturated or darkest source pixel, so one-texel lines survive.
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var best = -1f;
                var pick = 0;
                for (var dy = 0; dy < factor; dy++)
                {
                    for (var dx = 0; dx < factor; dx++)
                    {
                        var i = (y * factor + dy) * image.Width + x * factor + dx;
                        float r = image[0][i], g = image[1][i], b = image[2][i];
                        var score = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) + (1 - (r + g + b) / 3) * 0.5f;
                        if (score > best)
                        {
                            best = score;
                            pick = i;
                        }
                    }
                }
                for (var c = 0; c < 3; c++)
                    result[c][y * w + x] = image[c][pick];
            }
        });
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
