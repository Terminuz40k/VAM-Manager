using System.Diagnostics;
using System.Numerics;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// Region masks on the user's own Genesis 2 Female files in samples/ (git-ignored). Returns early
/// when they're absent. Writes review sheets to out/review/T2-6/ (git-ignored): every generated mask
/// over VaM's UV template, a front view of the mesh coloured by mask, and the mirror checks.
/// </summary>
public class RegionMaskRealFileTests(ITestOutputHelper output)
{
    private const int Resolution = 4096;

    private static readonly (float R, float G, float B)[] Palette =
    [
        (0.95f, 0.15f, 0.15f), (0.15f, 0.55f, 0.95f), (0.1f, 0.75f, 0.2f), (0.95f, 0.6f, 0.05f),
        (0.7f, 0.2f, 0.85f), (0.05f, 0.75f, 0.75f), (0.9f, 0.3f, 0.6f),
    ];

    private static readonly Lazy<(UvMapSource Source, RegionMaskGenerator Generator)?> Shared = new(() =>
    {
        if (Source() is not { } source)
            return null;
        return (source, new RegionMaskGenerator(source.Geometry));
    });

    private static readonly Dictionary<string, UvTileMaps> MapsByTile = [];

    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static UvMapSource? Source() =>
        FindPath("Genesis 2/Female/Genesis2Female.dsf") is { } g
        && FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") is { } uv
            ? new UvMapSource(g, uv)
            : null;

    private static UvTileMaps Maps(UvMapSource source, string tile)
    {
        lock (MapsByTile)
        {
            if (!MapsByTile.TryGetValue(tile, out var maps))
                MapsByTile[tile] = maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[tile], Resolution);
            return maps;
        }
    }

    private static string ReviewFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T2-6")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T2-6")).FullName;
    }

    private static bool[]? TemplateLines(string tile)
    {
        var word = tile.ToUpperInvariant();
        if (Samples.Find("Genesis2female/UV Maps", $"G2F {word} *.png") is not { } path)
            return null;
        var template = ImageIO.Load(path).Image;
        if (template.Width != Resolution)
            return null;
        var line = new bool[template.PixelCount];
        for (var i = 0; i < line.Length; i++)
            line[i] = template[0][i] < 0.5f;
        return line;
    }

    [Fact]
    public void Landmarks_AreWhereTheBodyHasThem()
    {
        if (Shared.Value is not { } shared)
            return;
        var landmarks = shared.Generator.Landmarks;
        foreach (var l in landmarks.All)
            output.WriteLine($"{l.DisplayName}: ({l.Center.X:0.00}, {l.Center.Y:0.00}, {l.Center.Z:0.00}) cm, {l.SegmentStarts.Length} edges");

        // Plausibility only (no coordinates from the DAZ file are written into the test): sides
        // mirror each other, the eyes sit above the mouth, the nipples above the navel.
        var eyeL = landmarks.Get("eye", 1).Center;
        var eyeR = landmarks.Get("eye", -1).Center;
        var nippleL = landmarks.Get("nipple", 1).Center;
        var nippleR = landmarks.Get("nipple", -1).Center;
        var mouth = landmarks.Get("mouth", 0).Center;
        var navel = landmarks.Get("navel", 0).Center;
        Assert.True(eyeL.X > 0 && eyeR.X < 0 && nippleL.X > 0 && nippleR.X < 0);
        Assert.True(Vector3.Distance(eyeL, new Vector3(-eyeR.X, eyeR.Y, eyeR.Z)) < 0.01f);
        Assert.True(Vector3.Distance(nippleL, new Vector3(-nippleR.X, nippleR.Y, nippleR.Z)) < 0.01f);
        Assert.True(eyeL.Y > mouth.Y && mouth.Y > nippleL.Y && nippleL.Y > navel.Y);
        Assert.True(MathF.Abs(mouth.X) < 0.01f && MathF.Abs(navel.X) <= 1f);
    }

    [Theory]
    [InlineData("face")]
    [InlineData("torso")]
    [InlineData("limbs")]
    public void GeneratedMasks_ReviewSheets(string tile)
    {
        if (Shared.Value is not { } shared)
            return;
        var maps = Maps(shared.Source, tile);
        var names = shared.Generator.Rules.NamesFor(tile).Where(n => shared.Generator.Rules.Find(n, out _).Skip is null).ToList();
        var masks = new List<(string Name, float[] Mask)>();
        foreach (var name in names)
        {
            var watch = Stopwatch.StartNew();
            var mask = shared.Generator.Generate(maps, name)[0];
            var covered = mask.Count(v => v > 0.5f);
            var feather = mask.Count(v => v > 0 && v < 1);
            output.WriteLine($"{tile} {name}: {watch.ElapsedMilliseconds} ms, {covered} texels > 0.5, {feather} in the feather");
            Assert.True(covered > 0, $"{name} is empty on {tile}");
            masks.Add((name, mask));
        }
        foreach (var note in MaskSourceFiles.Notes(tile))
            output.WriteLine("note: " + note);

        var lines = TemplateLines(tile);
        var folder = ReviewFolder();
        var sheet = Overlay(maps, lines, masks);
        ImageIO.SavePng(Downscale(sheet, 4), Path.Combine(folder, $"{tile}_masks_1024.png"));
        foreach (var (name, x, y) in Crops(tile))
            ImageIO.SavePng(Crop(sheet, x - 512, y - 512, 1024), Path.Combine(folder, $"{tile}_masks_crop_{name}.png"));
        ImageIO.SavePng(FrontView(maps, masks, tile), Path.Combine(folder, $"{tile}_masks_front.png"));
        output.WriteLine($"sheets in {folder}; colours in order: {string.Join(", ", masks.Select((m, i) => $"{m.Name}={ColorName(i)}"))}");
    }

    [Fact]
    public void PaintedNipple_MirroredCoversTheOtherNipple()
    {
        if (Shared.Value is not { } shared)
            return;
        var maps = Maps(shared.Source, "torso");
        var landmarks = shared.Generator.Landmarks;
        var left = landmarks.Get("nipple", 1).Center;
        var right = landmarks.Get("nipple", -1).Center;

        // "Paint" a disc in the image around the texel nearest the left nipple, 2.5 cm across on the skin.
        var (cx, cy, size) = NearestTexel(maps, left);
        var radius = 25f / size;
        var painted = new float[maps.TexelCount];
        for (var y = 0; y < Resolution; y++)
        {
            for (var x = 0; x < Resolution; x++)
            {
                var d = MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                if (maps.Triangle[y * Resolution + x] >= 0)
                    painted[y * Resolution + x] = Math.Clamp(radius - d + 0.5f, 0, 1);
            }
        }

        var watch = Stopwatch.StartNew();
        var mirrored = MaskMirror.Mirror(maps, painted);
        output.WriteLine($"mirror (add) torso {Resolution}: {watch.ElapsedMilliseconds} ms; painted disc radius {radius:0} px at ({cx}, {cy})");

        // Every texel within 1.5 cm of the right nipple is covered; the left disc is still there.
        int near = 0, covered = 0, leftKept = 0, leftPainted = 0;
        for (var i = 0; i < maps.TexelCount; i++)
        {
            if (maps.Triangle[i] < 0)
                continue;
            var p = MaskMirror.TexelPosition(maps, i);
            if (Vector3.Distance(p, right) < 1.5f)
            {
                near++;
                if (mirrored[i] > 0.5f)
                    covered++;
            }
            if (painted[i] >= 1f)
            {
                leftPainted++;
                if (mirrored[i] >= 1f)
                    leftKept++;
            }
        }
        output.WriteLine($"right nipple texels within 1.5 cm: {near}, covered {covered}; left painted kept {leftKept} of {leftPainted}");
        Assert.True(near > 100);
        Assert.Equal(near, covered);
        Assert.Equal(leftPainted, leftKept);

        var sheet = Overlay(maps, TemplateLines("torso"), [("painted", painted), ("mirrored", mirrored.Select((v, i) => Math.Max(0, v - painted[i])).ToArray())]);
        var folder = ReviewFolder();
        ImageIO.SavePng(Downscale(sheet, 4), Path.Combine(folder, "mirror_nipple_1024.png"));
        var (rx, ry, _) = NearestTexel(maps, right);
        ImageIO.SavePng(Crop(sheet, (cx + rx) / 2 - 768, (cy + ry) / 2 - 512, 1536, 1024), Path.Combine(folder, "mirror_nipple_crop.png"));
        ImageIO.SavePng(FrontView(maps, [("painted", painted), ("mirrored", mirrored)], "torso"), Path.Combine(folder, "mirror_nipple_front.png"));
    }

    [Fact]
    public void MirrorTwice_GivesTheOriginalBack()
    {
        if (Shared.Value is not { } shared)
            return;
        var maps = Maps(shared.Source, "face");
        var browL = shared.Generator.Generate(maps, "brow_search_L")[0];
        var browR = shared.Generator.Generate(maps, "brow_search_R")[0];

        var watch = Stopwatch.StartNew();
        var once = MaskMirror.Mirror(maps, browL, MirrorMode.Only);
        var onceMs = watch.ElapsedMilliseconds;
        var twice = MaskMirror.Mirror(maps, once, MirrorMode.Only);

        var (meanOnce, iouOnce, maxOnce) = Compare(once, browR);
        var (meanTwice, iouTwice, maxTwice) = Compare(twice, browL);
        output.WriteLine($"mirror (only) face {Resolution}: {onceMs} ms");
        output.WriteLine($"brow_L mirrored vs brow_R: mean |diff| over the masks {meanOnce:0.0000}, IoU@0.5 {iouOnce:0.0000}, max {maxOnce:0.000}");
        output.WriteLine($"brow_L mirrored twice vs brow_L: mean |diff| {meanTwice:0.0000}, IoU@0.5 {iouTwice:0.0000}, max {maxTwice:0.000}");

        // "Within the feather": a texel that differs by more than 0.1 lies in the original's feather
        // band or within 2 texels of its edge; the core and the outside come back exactly enough.
        var outside = 0;
        for (var y = 2; y < Resolution - 2; y++)
        {
            for (var x = 2; x < Resolution - 2; x++)
            {
                var i = y * Resolution + x;
                if (MathF.Abs(twice[i] - browL[i]) <= 0.1f || maps.Triangle[i] < 0)
                    continue;
                float min = 1, max = 0;
                for (var dy = -2; dy <= 2; dy++)
                {
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        var j = i + dy * Resolution + dx;
                        if (maps.Triangle[j] < 0)
                            continue;
                        min = Math.Min(min, browL[j]);
                        max = Math.Max(max, browL[j]);
                    }
                }
                if (min >= 1f || max <= 0f)
                    outside++;
            }
        }
        output.WriteLine($"texels off by > 0.1 outside the feather band: {outside}");
        Assert.True(iouOnce > 0.97);
        Assert.True(iouTwice > 0.98);
        Assert.True(meanTwice < 0.01);
        Assert.Equal(0, outside);

        var folder = ReviewFolder();
        var sheet = Overlay(maps, TemplateLines("face"), [("brow_L", browL), ("mirrored", once), ("twice", twice)]);
        ImageIO.SavePng(Downscale(sheet, 4), Path.Combine(folder, "mirror_twice_face_1024.png"));
    }

    /// <summary>Mean |a − b| over texels where either is set, IoU of the 0.5 thresholds, max |a − b|.</summary>
    private static (double Mean, double Iou, float Max) Compare(float[] a, float[] b)
    {
        double sum = 0;
        int count = 0, both = 0, either = 0;
        float max = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] <= 0 && b[i] <= 0)
                continue;
            var d = MathF.Abs(a[i] - b[i]);
            sum += d;
            count++;
            max = Math.Max(max, d);
            bool sa = a[i] > 0.5f, sb = b[i] > 0.5f;
            if (sa && sb)
                both++;
            if (sa || sb)
                either++;
        }
        return (count == 0 ? 0 : sum / count, either == 0 ? 1 : both / (double)either, max);
    }

    private static (int X, int Y, float TexelMm) NearestTexel(UvTileMaps maps, Vector3 target)
    {
        var best = float.MaxValue;
        int bx = 0, by = 0;
        for (var i = 0; i < maps.TexelCount; i++)
        {
            if (maps.Triangle[i] < 0)
                continue;
            var d = Vector3.DistanceSquared(MaskMirror.TexelPosition(maps, i), target);
            if (d < best)
            {
                best = d;
                bx = i % maps.Resolution;
                by = i / maps.Resolution;
            }
        }
        return (bx, by, maps.TexelSizeMm[maps.Triangle[by * maps.Resolution + bx]]);
    }

    private static string ColorName(int i) => (i % Palette.Length) switch
    {
        0 => "red", 1 => "blue", 2 => "green", 3 => "orange", 4 => "purple", 5 => "teal", _ => "pink",
    };

    private static IEnumerable<(string, int, int)> Crops(string tile) => tile switch
    {
        "face" => [("eyes", 2048, 1900), ("mouth", 2048, 2950)],
        "torso" => [("nipples", 2048, 2048), ("pubic", 2048, 3300)],
        _ => [],
    };

    /// <summary>Template lines black over white, islands light grey, each mask blended in its colour.</summary>
    private static PlanarImage Overlay(UvTileMaps maps, bool[]? lines, IReadOnlyList<(string Name, float[] Mask)> masks)
    {
        var n = maps.Resolution;
        var sheet = new PlanarImage(n, n, 3);
        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                float r = 1, g = 1, b = 1;
                if (maps.Triangle[i] >= 0)
                    r = g = b = 0.88f;
                for (var k = 0; k < masks.Count; k++)
                {
                    var a = 0.75f * masks[k].Mask[i];
                    var c = Palette[k % Palette.Length];
                    r = r * (1 - a) + c.R * a;
                    g = g * (1 - a) + c.G * a;
                    b = b * (1 - a) + c.B * a;
                }
                if (lines is not null && lines[i])
                    r = g = b = 0;
                sheet[0][i] = r;
                sheet[1][i] = g;
                sheet[2][i] = b;
            }
        });
        return sheet;
    }

    /// <summary>
    /// The tile's texels splatted onto the front plane (x right-to-left as seen facing the figure,
    /// y up), nearest to the viewer wins, shaded by depth and coloured by mask.
    /// </summary>
    private static PlanarImage FrontView(UvTileMaps maps, IReadOnlyList<(string Name, float[] Mask)> masks, string tile)
    {
        float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
        for (var i = 0; i < maps.TexelCount; i += 7)
        {
            if (maps.Triangle[i] < 0)
                continue;
            var p = MaskMirror.TexelPosition(maps, i);
            x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X);
            y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y);
            z0 = Math.Min(z0, p.Z); z1 = Math.Max(z1, p.Z);
        }
        if (tile == "limbs")
        {
            // Arms stretch far sideways in the T pose; show the legs and feet.
            x0 = -25; x1 = 25; y1 = Math.Min(y1, 100);
        }
        var height = 1400;
        var scale = height / (y1 - y0);
        var width = (int)Math.Ceiling((x1 - x0) * scale) + 1;
        var image = new PlanarImage(width, height, 3);
        var depth = new float[width * height];
        Array.Fill(depth, float.MinValue);
        for (var c = 0; c < 3; c++)
            Array.Fill(image[c], 1f);
        for (var i = 0; i < maps.TexelCount; i++)
        {
            if (maps.Triangle[i] < 0)
                continue;
            var p = MaskMirror.TexelPosition(maps, i);
            // Seen from the front: the figure's left (+x) is on the image's right.
            var px = (int)((p.X - x0) * scale);
            var py = (int)((y1 - p.Y) * scale);
            if ((uint)px >= (uint)width || (uint)py >= (uint)height)
                continue;
            var j = py * width + px;
            if (p.Z <= depth[j])
                continue;
            depth[j] = p.Z;
            var shade = 0.45f + 0.5f * (p.Z - z0) / Math.Max(1e-3f, z1 - z0);
            float r = shade, g = shade, b = shade;
            for (var k = 0; k < masks.Count; k++)
            {
                var a = 0.8f * masks[k].Mask[i];
                var col = Palette[k % Palette.Length];
                r = r * (1 - a) + col.R * shade * a;
                g = g * (1 - a) + col.G * shade * a;
                b = b * (1 - a) + col.B * shade * a;
            }
            image[0][j] = r;
            image[1][j] = g;
            image[2][j] = b;
        }
        return image;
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
                    float sum = 0, min = 1;
                    for (var dy = 0; dy < factor; dy++)
                    {
                        for (var dx = 0; dx < factor; dx++)
                        {
                            var v = src[(y * factor + dy) * image.Width + x * factor + dx];
                            sum += v;
                            min = Math.Min(min, v);
                        }
                    }
                    // Keep thin black template lines visible; otherwise average.
                    dst[y * w + x] = min <= 0f ? 0f : sum / (factor * factor);
                }
            });
        }
        return result;
    }

    private static PlanarImage Crop(PlanarImage image, int x0, int y0, int width, int? height = null)
    {
        var h = height ?? width;
        x0 = Math.Clamp(x0, 0, image.Width - width);
        y0 = Math.Clamp(y0, 0, image.Height - h);
        var result = new PlanarImage(width, h, image.Channels);
        for (var c = 0; c < image.Channels; c++)
        {
            for (var y = 0; y < h; y++)
                Array.Copy(image[c], (y0 + y) * image.Width + x0, result[c], y * width, width);
        }
        return result;
    }
}
