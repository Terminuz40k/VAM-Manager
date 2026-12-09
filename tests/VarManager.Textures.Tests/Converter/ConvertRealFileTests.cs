using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-4 on the user's own files in samples/ (git-ignored): the DAZ starter essentials, the Cayman
/// kits extracted to samples/kits/, Victoria 4's UV set (samples/kits/v4-g2f, or read from the
/// product zip into a temp folder), the sample skins and the prototype's outputs in
/// samples/converted. Skipped without samples/; with samples/ but a file missing, the test fails
/// and says which. Asserts on numbers only, never on file names.
/// </summary>
[Collection(LargeImages.Name)]
public class ConvertRealFileTests(ITestOutputHelper output) : IDisposable, IClassFixture<ReleaseAfterClass<ConvertRealFileTests>>
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Correspondences take a while to build at 4096, so the tests share one cache in the temp
    /// folder. Its keys hold every .dsf's path, size and time, so it can never serve stale data.
    /// </summary>
    private static string CacheFolder => Path.Combine(Path.GetTempPath(), "vmtex-test-cache", "T11-4");

    internal static List<string> DazRoots()
    {
        var root = Samples.Root!;
        var roots = new[] { "Starter essentials", Path.Combine("kits", "g3uv-g2f", "Content"), Path.Combine("kits", "g9uv-g8", "Content") }
            .Select(r => Path.Combine(root, r)).ToList();
        foreach (var folder in roots)
            Assert.True(Directory.Exists(folder), $"samples/ is present but {folder} is missing (extract the kits into samples/kits/, see CLAUDE.md).");
        var v4 = Path.Combine(root, "kits", "v4-g2f", "Content");
        if (!Directory.Exists(v4))
        {
            // Read V4's one UV set from the product zip into a fixed folder next to the test cache,
            // with the zip entry's own time, so the cache key (path, size, time) stays the same from
            // run to run and the cache keeps hitting. Extracted again only when it differs.
            var zip = Samples.Find("Victoria4", "*.zip");
            Assert.True(zip is not null, "samples/Victoria4 has no product zip (and samples/kits/v4-g2f is missing).");
            using var archive = ZipFile.OpenRead(zip!);
            var entry = archive.Entries.First(e => e.FullName.Replace('\\', '/').EndsWith("Genesis 2/Female/UV Sets/DAZ 3D/Victoria 4/Victoria 4.dsf", StringComparison.OrdinalIgnoreCase));
            v4 = Path.Combine(Path.GetTempPath(), "vmtex-test-cache", "v4-uv");
            var target = Path.Combine(v4, "data", "DAZ 3D", "Genesis 2", "Female", "UV Sets", "DAZ 3D", "Victoria 4", "Victoria 4.dsf");
            var info = new FileInfo(target);
            if (!info.Exists || info.Length != entry.Length || info.LastWriteTimeUtc != entry.LastWriteTime.UtcDateTime)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                lock (V4Lock)
                {
                    entry.ExtractToFile(target, overwrite: true);
                    File.SetLastWriteTimeUtc(target, entry.LastWriteTime.UtcDateTime);
                }
            }
        }
        roots.Add(v4);
        return roots;
    }

    private static readonly object V4Lock = new();

    internal static ConverterSource Source(string route)
    {
        var scan = DazLibraryScanner.Scan(DazRoots());
        Assert.True(scan.Route(route)!.Available, ConverterSource.DescribeMissing(scan, route));
        return ConverterSource.FromScan(scan, route);
    }

    /// <summary>The sample skin in samples/<paramref name="folder"/>, assigned by the file name heuristics (T11-5).</summary>
    internal static (Dictionary<string, PlanarImage> Maps, Dictionary<string, string> Files) Skin(string folder, string route)
    {
        var path = Path.Combine(Samples.Root!, folder);
        Assert.True(Directory.Exists(path), $"samples/{folder} is missing");
        var assignment = SourceMapAssigner.AssignFolder(RouteRegistry.TilesFor(route)!, path);
        Assert.True(assignment.Ready, assignment.Describe());
        var files = assignment.Maps.ToDictionary(m => m, m => assignment.FileFor(m, MapType.Diffuse)!, StringComparer.OrdinalIgnoreCase);
        return (files.ToDictionary(kv => kv.Key, kv => ImageIO.Load(kv.Value).Image, StringComparer.OrdinalIgnoreCase), files);
    }

    /// <summary>
    /// Mean CIE76 ΔE between our 8-bit result and another 8-bit image over the texels where
    /// <paramref name="mask"/> is true, plus the share of texels over ΔE 5.
    /// </summary>
    private static (double Mean, double Over5Percent, long Count) DeltaE(PlanarImage ours, PlanarImage other, Func<int, bool> mask)
    {
        var n = ours.Width;
        var sums = new double[n];
        var over = new long[n];
        var counts = new long[n];
        Parallel.For(0, n, y =>
        {
            for (int i = y * n, end = i + n; i < end; i++)
            {
                if (!mask(i))
                    continue;
                var a = ColorSpace.SrgbToLab(Q(ours[0][i]), Q(ours[1][i]), Q(ours[2][i]));
                var b = ColorSpace.SrgbToLab(Q(other[0][i]), Q(other[1][i]), Q(other[2][i]));
                var d = ColorSpace.DeltaE76(a, b);
                sums[y] += d;
                if (d > 5)
                    over[y]++;
                counts[y]++;
            }
        });
        var count = counts.Sum();
        return count == 0 ? (0, 0, 0) : (sums.Sum() / count, 100.0 * over.Sum() / count, count);

        static double Q(float value) => ImageIO.Quantize8(value) / 255.0;
    }

    /// <summary>
    /// SPEC 15.10 prototype parity: the C# conversion of each sample skin against the prototype's
    /// output in samples/converted (4096), mean ΔE under 0.5 per tile over the texels we map.
    /// </summary>
    [SamplesTheory]
    [InlineData("Victoria4", "v4", "V4_")]
    [InlineData("Genesis3female", "g3", "G3_")]
    [InlineData("Genesis8female", "g3", "G8_")]
    [InlineData("Genesis9", "g9", "G9_")]
    public void Prototype_parity_is_under_0_5_mean_delta_e_per_tile(string folder, string route, string prototypePrefix)
    {
        var converted = Path.Combine(Samples.Root!, "converted");
        var prototype = Directory.Exists(converted) ? Directory.GetDirectories(converted, prototypePrefix + "*").SingleOrDefault() : null;
        Assert.True(prototype is not null, $"samples/converted/{prototypePrefix}* (the prototype's output) is missing");
        var source = Source(route);
        var (maps, _) = Skin(folder, route);
        var watch = Stopwatch.StartNew();
        var results = new List<string>();
        SkinConverter.Convert(source, maps, new ConversionOptions { Resolution = 4096 }, tile =>
        {
            var file = Directory.GetFiles(prototype!, $"*_{tile.Tile.Name}_D.png").Single();
            var reference = ImageIO.Load(file).Image;
            Assert.Equal(tile.Image.Width, reference.Width);
            var (mean, over5, count) = DeltaE(tile.Image, reference, i => tile.Map[i] >= 0);
            var line = $"{route} {prototypePrefix.TrimEnd('_')} {tile.Tile.Name}: mean dE {mean:0.000} over {count} texels, {over5:0.000} % over dE 5; {tile.Coverage}";
            output.WriteLine(line);
            results.Add(line);
            Assert.True(mean < 0.5, line);
        }, new CorrespondenceCache(CacheFolder), new UvMapCache(CacheFolder), output.WriteLine);
        output.WriteLine($"{route}: converted and compared in {watch.ElapsedMilliseconds} ms");
        Assert.Equal(3, results.Count);
    }

    /// <summary>
    /// SPEC 15.10 self-test: the G8 sample skin remapped into the G8.1 layout on the same mesh (the
    /// prototype's make_g81, at 2048 like the prototype's numbers), converted through the G8.1
    /// route, against the direct G8 (g3) route: mean ΔE under 0.2 per tile.
    /// </summary>
    [SamplesFact]
    public void G81_self_test_matches_the_direct_G8_route_within_0_2_mean_delta_e()
    {
        const int resolution = 2048;
        // The G8.1 maps keep the G8 maps' own density, so the test measures hop B, not a second
        // resampling of the skin (G8.1 maps at 2048 measured 0.39 to 0.43 for that reason alone).
        const int MapResolution = 4096;
        var cache = new CorrespondenceCache(CacheFolder);
        var g3 = Source("g3");
        var g81 = Source("g81");
        var (g8Maps, _) = Skin("Genesis8female", "g3");
        var g3Islands = g3.Islands(cache);
        foreach (var (name, image) in g8Maps)
            SkinConverter.PadSource(image, g3Islands, g3Islands.IndexOf(name));

        var g81Maps = MakeG81(g81.HopB!, g8Maps, MapResolution);
        var direct = new Dictionary<string, ConvertedTile>();
        // The G8 maps were padded above; padding twice changes nothing inside the islands.
        SkinConverter.Convert(g3, g8Maps, new ConversionOptions { Resolution = resolution, PadSource = false }, t => direct[t.Tile.Name] = t, cache);
        var worst = 0.0;
        SkinConverter.Convert(g81, g81Maps, new ConversionOptions { Resolution = resolution }, t =>
        {
            var d = direct[t.Tile.Name];
            var (mean, over5, count) = DeltaE(t.Image, d.Image, i => t.Map[i] >= 0 && d.Map[i] >= 0);
            output.WriteLine($"G8.1 self-test {t.Tile.Name}: mean dE {mean:0.000} over {count} texels, {over5:0.0000} % over dE 5; G8.1 {t.Coverage}");
            worst = Math.Max(worst, mean);
        }, cache);
        Assert.True(worst < 0.2, $"worst tile mean dE {worst:0.000}");
    }

    /// <summary>
    /// Control for the self-test setup (reviewer's request): the G8.1 maps made at 2048 (the literal
    /// reading of make_g81 with RES 2048), against the G8 skin redrawn into its own G8 layout at
    /// 2048 (no layout change, only the extra resampling) run through the g3 route. Both are compared
    /// with the direct g3 route from the 4096 G8 maps. If the control alone shows the same gap, the
    /// gap is the second resampling of the skin, not hop B.
    /// </summary>
    [SamplesFact]
    public void Self_test_gap_with_2048_maps_is_the_second_resampling_alone()
    {
        const int resolution = 2048;
        var cache = new CorrespondenceCache(CacheFolder);
        var g3 = Source("g3");
        var g81 = Source("g81");
        var (g8Maps, _) = Skin("Genesis8female", "g3");
        var g3Islands = g3.Islands(cache);
        foreach (var (name, image) in g8Maps)
            SkinConverter.PadSource(image, g3Islands, g3Islands.IndexOf(name));

        var direct = new Dictionary<string, ConvertedTile>();
        SkinConverter.Convert(g3, g8Maps, new ConversionOptions { Resolution = resolution, PadSource = false }, t => direct[t.Tile.Name] = t, cache);

        var g81At2048 = new Dictionary<string, double>();
        SkinConverter.Convert(g81, MakeG81(g81.HopB!, g8Maps, resolution), new ConversionOptions { Resolution = resolution }, t =>
        {
            var d = direct[t.Tile.Name];
            g81At2048[t.Tile.Name] = DeltaE(t.Image, d.Image, i => t.Map[i] >= 0 && d.Map[i] >= 0).Mean;
        }, cache);

        var hop = g81.HopB!;
        var control = Relayout(hop.Figure, hop.BaseUvSet, hop.BaseUvSet, RouteRegistry.TilesFor("g3")!.Udim, g8Maps, resolution);
        var controlAt2048 = new Dictionary<string, double>();
        SkinConverter.Convert(g3, control, new ConversionOptions { Resolution = resolution }, t =>
        {
            var d = direct[t.Tile.Name];
            controlAt2048[t.Tile.Name] = DeltaE(t.Image, d.Image, i => t.Map[i] >= 0 && d.Map[i] >= 0).Mean;
        }, cache);

        foreach (var tile in g81At2048.Keys)
        {
            output.WriteLine($"{tile}: G8.1 maps at 2048 mean dE {g81At2048[tile]:0.000}; control (G8 layout redrawn at 2048, g3 route) mean dE {controlAt2048[tile]:0.000}");
            // The control alone accounts for the gap: within 0.1 of it, and well over the 0.2 criterion.
            Assert.True(Math.Abs(g81At2048[tile] - controlAt2048[tile]) < 0.1, $"{tile}: G8.1 {g81At2048[tile]:0.000} vs control {controlAt2048[tile]:0.000}");
        }
    }

    /// <summary>
    /// The prototype's make_g81: for each G8.1 UDIM tile, rasterize the G8.1 layout of the painted
    /// G8 surfaces, interpolate the same corners' G8 base UVs, and read the G8 map that base tile
    /// holds (bicubic); then push-pull the gutter. Tables from tile-tables.json, not from images.
    /// </summary>
    private static Dictionary<string, PlanarImage> MakeG81(HopBSource g81, Dictionary<string, PlanarImage> g8Maps, int resolution) =>
        Relayout(g81.Figure, g81.BaseUvSet, g81.TargetUvSet, RouteRegistry.TilesFor("g81")!.Udim, g8Maps, resolution);

    /// <summary>
    /// The G8 skin redrawn in <paramref name="targetSet"/>'s layout on the G8 mesh, one image per
    /// target UDIM tile in <paramref name="targetTiles"/>, at <paramref name="resolution"/>. With the
    /// G8 base set as the target it is the same layout, only resampled (the control).
    /// </summary>
    private static Dictionary<string, PlanarImage> Relayout(DsfGeometry figure, DsfUvSet baseSet, DsfUvSet targetSet,
        IReadOnlyList<UdimTile> targetTiles, Dictionary<string, PlanarImage> g8Maps, int resolution)
    {
        var baseCorners = baseSet.CornerUvIndices(figure);
        var targetCorners = targetSet.CornerUvIndices(figure);
        var triangles = figure.Triangulate();
        var painted = RouteRegistry.TilesFor("g9")!.Maps.SelectMany(m => m.FigureGroups).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var g3Table = RouteRegistry.TilesFor("g3")!;
        var result = new Dictionary<string, PlanarImage>(StringComparer.OrdinalIgnoreCase);
        foreach (var udim in targetTiles)
        {
            var tile = udim.Tile - 1001;
            var image = new PlanarImage(resolution, resolution, 3);
            var known = new bool[resolution * resolution];
            // In triangle order, and a texel keeps the first triangle that covers it: repeatable.
            for (var t = 0; t < triangles.Count; t++)
            {
                var p = triangles.Polygon[t];
                if (!painted.Contains(figure.MaterialGroups[figure.MaterialGroup[p]]))
                    continue;
                int[] c = [triangles.Corners[3 * t], triangles.Corners[3 * t + 1], triangles.Corners[3 * t + 2]];
                double tu0 = targetSet.U(targetCorners[c[0]]), tu1 = targetSet.U(targetCorners[c[1]]), tu2 = targetSet.U(targetCorners[c[2]]);
                if ((int)Math.Floor((tu0 + tu1 + tu2) / 3) != tile)
                    continue;
                double bu0 = baseSet.U(baseCorners[c[0]]), bu1 = baseSet.U(baseCorners[c[1]]), bu2 = baseSet.U(baseCorners[c[2]]);
                double bv0 = baseSet.V(baseCorners[c[0]]), bv1 = baseSet.V(baseCorners[c[1]]), bv2 = baseSet.V(baseCorners[c[2]]);
                var baseTile = (int)Math.Floor((bu0 + bu1 + bu2) / 3);
                if (g3Table.MapForUdim(1001 + baseTile) is not { } mapName)
                    continue;
                var source = g8Maps[mapName];
                TriangleRaster.Rasterize(tu0 - tile, targetSet.V(targetCorners[c[0]]), tu1 - tile, targetSet.V(targetCorners[c[1]]),
                    tu2 - tile, targetSet.V(targetCorners[c[2]]), resolution, resolution, (x, y, w0, w1, w2) =>
                    {
                        Span<float> rgb = stackalloc float[3];
                        Bicubic.SampleUv(source, w0 * bu0 + w1 * bu1 + w2 * bu2 - baseTile, w0 * bv0 + w1 * bv1 + w2 * bv2, rgb);
                        var i = y * resolution + x;
                        if (known[i])
                            return;
                        known[i] = true;
                        for (var ch = 0; ch < 3; ch++)
                            image[ch][i] = Math.Clamp(rgb[ch], 0f, 1f);
                    });
            }
            PushPull.Fill(image, known);
            result[udim.Map] = image;
        }
        return result;
    }

    /// <summary>
    /// SPEC 15.10 review sheets for the V4, G3, G8 and G9 samples, through the convert job exactly
    /// as vmtex runs it (4096), into VM_REVIEW_OUT/T11-4 (default out/review/T11-4 in the checkout).
    /// The second run of each hits the correspondence cache and is timed (SPEC target: under 15 s).
    /// </summary>
    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        var folder = ReviewFolder();
        foreach (var (label, sampleFolder, route) in new[] { ("v4", "Victoria4", "v4"), ("g3", "Genesis3female", "g3"), ("g8", "Genesis8female", "g3"), ("g9", "Genesis9", "g9") })
        {
            var (_, files) = Skin(sampleFolder, route);
            var maps = RouteRegistry.TilesFor(route)!.MapNames;
            var outFolder = Path.Combine(folder, label);
            if (Directory.Exists(outFolder))
                Directory.Delete(outFolder, recursive: true);
            var job = new JobFile
            {
                Type = ConvertJob.TypeName,
                Inputs = maps.Select(m => files[m]).ToList(),
                Output = outFolder,
                Parameters = new JsonObject
                {
                    ["route"] = route,
                    ["maps"] = string.Join(",", maps),
                    ["daz"] = string.Join(";", DazRoots()),
                    ["cache"] = CacheFolder,
                    ["name"] = label,
                },
            };
            var watch = Stopwatch.StartNew();
            JobRunner.Run(job, folder);
            var first = watch.ElapsedMilliseconds;
            Directory.Delete(outFolder, recursive: true);
            watch.Restart();
            var result = JobRunner.Run(job, folder);
            output.WriteLine($"{label}: first run {first} ms, cached run {watch.ElapsedMilliseconds} ms");
            output.WriteLine(File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".txt")).Path));
        }
        output.WriteLine($"sheets: {folder}");
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-4")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-4")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T11-4")).FullName;
    }
}
