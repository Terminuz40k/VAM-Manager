using System.Diagnostics;
using System.Numerics;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// Region masks on the user's own Genesis 2 Female files in samples/ (git-ignored). Skipped when
/// samples/ is absent; fails, naming the file, when samples/ is there but a file is missing.
/// Checks every generated mask's place in 3D against the landmarks (no DAZ-derived numbers in
/// the test: only relations such as "above the eye" or "within 4 cm of a nipple"). With VM_REVIEW
/// set, <see cref="WriteReviewSheets"/> writes the overlay sheets to out/review/T2-6/ (or
/// VM_REVIEW_OUT/T2-6): every mask over VaM's UV template, a front view of the mesh coloured by
/// mask, and the mirror checks.
/// </summary>
[Collection(LargeImages.Name)]
public class RegionMaskRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<RegionMaskRealFileTests>>
{
    private const int Resolution = 4096;

    private static readonly (float R, float G, float B)[] Palette =
    [
        (0.95f, 0.15f, 0.15f), (0.15f, 0.55f, 0.95f), (0.1f, 0.75f, 0.2f), (0.95f, 0.6f, 0.05f),
        (0.7f, 0.2f, 0.85f), (0.05f, 0.75f, 0.75f), (0.9f, 0.3f, 0.6f),
    ];

    private static readonly ClassCache<(UvMapSource Source, RegionMaskGenerator Generator)> Shared = new(() =>
    {
        var source = Source();
        return (source, new RegionMaskGenerator(source.Geometry));
    });

    private static readonly CacheDictionary<string, UvTileMaps> MapsByTile = [];

    private static readonly CacheDictionary<string, float[]> MaskCache = [];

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

    private static UvTileMaps Maps(string tile)
    {
        lock (MapsByTile)
        {
            if (!MapsByTile.TryGetValue(tile, out var maps))
            {
                var source = Shared.Value.Source;
                MapsByTile[tile] = maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[tile], Resolution);
            }
            return maps;
        }
    }

    private static float[] Mask(string tile, string name)
    {
        var maps = Maps(tile);
        lock (MaskCache)
        {
            var key = tile + "/" + name;
            if (!MaskCache.TryGetValue(key, out var mask))
                MaskCache[key] = mask = Shared.Value.Generator.Generate(maps, name)[0];
            return mask;
        }
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T2-6")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T2-6")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T2-6")).FullName;
    }

    private static bool[] TemplateLines(string tile)
    {
        var word = tile.ToUpperInvariant();
        var path = Samples.Find("Genesis2female/UV Maps", $"G2F {word} *.png")
            ?? throw new Xunit.Sdk.XunitException($"The VaM UV template for {tile} (G2F {word} *.png) not found under samples/Genesis2female/UV Maps.");
        var template = ImageIO.Load(path).Image;
        Assert.Equal(Resolution, template.Width);
        var line = new bool[template.PixelCount];
        for (var i = 0; i < line.Length; i++)
            line[i] = template[0][i] < 0.5f;
        return line;
    }

    private static MeshLandmark Landmark(string name, int side) => Shared.Value.Generator.Landmarks.Get(name, side);

    [SamplesFact]
    public void Landmarks_AreWhereTheBodyHasThem()
    {
        var landmarks = Shared.Value.Generator.Landmarks;
        foreach (var l in landmarks.All)
            output.WriteLine($"{l.DisplayName}: {l.SegmentStarts.Length} edges");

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

    /// <summary>
    /// Each generated mask sits where it should on the body: checked per texel through its 3D
    /// position, relative to the landmarks.
    /// </summary>
    [SamplesTheory]
    [InlineData("torso", "areola")]
    [InlineData("torso", "pubic_search")]
    [InlineData("face", "brow_search_L")]
    [InlineData("face", "brow_search_R")]
    [InlineData("face", "face_features")]
    [InlineData("face", "lips")]
    [InlineData("limbs", "fingernails")]
    [InlineData("limbs", "toenails")]
    public void GeneratedMask_IsInTheRightPlace(string tile, string name)
    {
        var maps = Maps(tile);
        var watch = Stopwatch.StartNew();
        var mask = Mask(tile, name);
        var inside = new List<Vector3>();
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] > 0.5f)
                inside.Add(MaskMirror.TexelPosition(maps, i));
        }
        output.WriteLine($"{tile} {name}: {watch.ElapsedMilliseconds} ms, {inside.Count} texels > 0.5");
        Assert.NotEmpty(inside);

        var navel = Landmark("navel", 0).Center;
        var mouth = Landmark("mouth", 0);
        switch (name)
        {
            case "areola":
                foreach (var side in new[] { 1, -1 })
                {
                    var nipple = Landmark("nipple", side).Center;
                    Assert.True(CoveredNear(maps, mask, nipple, 1.0f), $"areola doesn't cover the nipple on side {side}");
                }
                Assert.All(inside, p => Assert.True(MathF.Min(Vector3.Distance(p, Landmark("nipple", 1).Center), Vector3.Distance(p, Landmark("nipple", -1).Center)) < 4f));
                break;
            case "pubic_search":
                Assert.All(inside, p => Assert.True(p.Y < navel.Y - 3f && MathF.Abs(p.X) < 12f && p.Z > navel.Z - 10.5f)); // front only, never round to the back
                Assert.Contains(inside, p => p.Y < navel.Y - 15f && MathF.Abs(p.X) < 2f); // reaches down to the crotch
                break;
            case "brow_search_L":
            case "brow_search_R":
            {
                var side = name.EndsWith("_L", StringComparison.Ordinal) ? 1 : -1;
                var eye = Landmark("eye", side).Center;
                Assert.All(inside, p => Assert.True(p.X * side > 0 && p.Y > eye.Y && Vector3.Distance(p, eye) < 6f));
                Assert.Contains(inside, p => MathF.Abs(p.X - eye.X) < 0.5f && p.Y > eye.Y + 1.5f); // right above the eye
                break;
            }
            case "face_features":
                Assert.True(CoveredNear(maps, mask, mouth.DistanceTo, 0.5f), "face_features misses the lips");
                foreach (var side in new[] { 1, -1 })
                {
                    Assert.True(CoveredNear(maps, mask, Landmark("eye", side).DistanceTo, 0.4f), "face_features misses an eye rim");
                    var brow = Mask("face", side > 0 ? "brow_search_L" : "brow_search_R");
                    // The brow's core is in face_features (the feathers differ: each mask has its own).
                    var missed = Enumerable.Range(0, brow.Length).Count(i => brow[i] >= 1f && mask[i] < 1f);
                    Assert.True(missed == 0, $"face_features misses {missed} texels of a brow search area");
                }
                Assert.All(inside, p => Assert.True(p.Y > mouth.Center.Y - 3f));
                break;
            case "lips":
                Assert.All(inside, p => Assert.True(mouth.DistanceTo(p) < 2.5f));
                break;
            case "fingernails":
            case "toenails":
                Assert.All(inside, p => Assert.True(name == "toenails" ? p.Y < navel.Y - 60f : MathF.Abs(p.X) > 30f));
                break;
        }
    }

    /// <summary>True when every surface texel within <paramref name="radius"/> cm of <paramref name="target"/> is in the mask (and there is one).</summary>
    private static bool CoveredNear(UvTileMaps maps, float[] mask, Vector3 target, float radius) =>
        CoveredNear(maps, mask, p => Vector3.Distance(p, target), radius);

    /// <summary>True when every surface texel closer than <paramref name="radius"/> cm (by <paramref name="distance"/>) is in the mask (and there is one).</summary>
    private static bool CoveredNear(UvTileMaps maps, float[] mask, Func<Vector3, float> distance, float radius)
    {
        int near = 0, covered = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (maps.Triangle[i] < 0)
                continue;
            if (distance(MaskMirror.TexelPosition(maps, i)) < radius)
            {
                near++;
                if (mask[i] > 0.5f)
                    covered++;
            }
        }
        return near > 0 && covered == near;
    }

    /// <summary>A disc painted in the image around the left nipple, 2.5 cm in radius on the skin.</summary>
    private static (float[] Painted, int X, int Y) PaintLeftNipple(UvTileMaps maps)
    {
        var (cx, cy, size) = NearestTexel(maps, Landmark("nipple", 1).Center);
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
        return (painted, cx, cy);
    }

    /// <summary>
    /// T7-6 review: the vulva zone is the front of the crotch only. The torso tile puts the back
    /// midline (and the inner surfaces under the crotch) at its left and right edges; nothing of the
    /// zone may be there, and all of it lies round the bottom of pubic_search. (The vulva itself is
    /// drawn 81 to 87% down the tile, so only the sides are checked for the outer 15%.)
    /// </summary>
    [SamplesFact]
    public void Vulva_zone_is_the_front_of_the_crotch_with_at_most_a_short_stub()
    {
        var vulva = Mask("torso", "vulva");
        var search = Mask("torso", "pubic_search");
        int n = Resolution, count = 0, edge = 0, far = 0;
        int sx0 = n, sx1 = -1, sy0 = n, sy1 = -1;
        for (var i = 0; i < n * n; i++)
        {
            if (search[i] <= 0.5f)
                continue;
            int x = i % n, y = i / n;
            (sx0, sx1, sy0, sy1) = (Math.Min(sx0, x), Math.Max(sx1, x), Math.Min(sy0, y), Math.Max(sy1, y));
        }
        var margin = n / 20;
        for (var i = 0; i < n * n; i++)
        {
            if (vulva[i] <= 0.5f)
                continue;
            count++;
            int x = i % n, y = i / n;
            if (x < 0.15 * n || x > 0.85 * n)
                edge++;
            if (x < sx0 - margin || x > sx1 + margin || y < sy0 - margin || y > sy1 + margin)
                far++;
        }
        output.WriteLine($"vulva {count} texels; at the tile's side edges {edge}; outside pubic_search's box grown by {margin} px {far}; box {sx0}-{sx1}, {sy0}-{sy1}");
        // Where the inner walls under the crotch meet the outer lips their 3D positions overlap, so a
        // short stub (a few hundred texels on the review mesh) may stay at the tile edges; the bulk is front.
        Assert.True(count > 0);
        Assert.True(edge <= count / 20, $"{edge} of {count} vulva texels at the tile's side edges");
        Assert.True(far <= count / 20, $"{far} of {count} vulva texels away from pubic_search");
    }

    [SamplesFact]
    public void PaintedNipple_MirroredCoversTheOtherNipple()
    {
        var maps = Maps("torso");
        var right = Landmark("nipple", -1).Center;
        var (painted, _, _) = PaintLeftNipple(maps);

        var watch = Stopwatch.StartNew();
        var mirrored = MaskMirror.Mirror(maps, painted);
        output.WriteLine($"mirror (add) torso {Resolution}: {watch.ElapsedMilliseconds} ms");

        // Every texel within 1.5 cm of the right nipple is covered; the left disc is still there.
        int near = 0, covered = 0, leftKept = 0, leftPainted = 0;
        for (var i = 0; i < maps.TexelCount; i++)
        {
            if (maps.Triangle[i] < 0)
                continue;
            if (Vector3.Distance(MaskMirror.TexelPosition(maps, i), right) < 1.5f)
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
    }

    [SamplesFact]
    public void MirrorTwice_GivesTheOriginalBack()
    {
        var maps = Maps("face");
        var browL = Mask("face", "brow_search_L");
        var browR = Mask("face", "brow_search_R");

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
    }

    /// <summary>The mask-generate job on the real files: outputs named per mask, and a cache hit gives the same bytes.</summary>
    [SamplesFact]
    public void GenerateJob_WithCache_IsByteIdentical()
    {
        using var temp = new TempDir();
        var source = Shared.Value.Source;
        JobFile Job(string output) => new()
        {
            Type = GenerateMaskJob.TypeName,
            Inputs = [source.GeometryPath, source.UvSetPath],
            Output = output,
            Parameters = { ["tile"] = "face", ["resolution"] = 1024, ["cache"] = temp.File("cache") },
        };
        var first = JobRunner.Run(Job(temp.File("out1")), temp.Path);
        var second = JobRunner.Run(Job(temp.File("out2")), temp.Path);
        var names = first.Files.Select(f => Path.GetFileName(f.Path)).Where(n => n.EndsWith(".png", StringComparison.Ordinal)).Order().ToList();
        output.WriteLine(string.Join(", ", names));
        Assert.Equal(5, names.Count); // brow_search L and R, face_features, lips, normal_features (T7-2)
        Assert.Contains(names, n => n.StartsWith("face_brow_search_L_", StringComparison.Ordinal));
        foreach (var (a, b) in first.Files.Zip(second.Files).Where(p => p.First.Path.EndsWith(".png", StringComparison.Ordinal)))
            Assert.Equal(File.ReadAllBytes(a.Path), File.ReadAllBytes(b.Path));
    }

    /// <summary>The overlay sheets of SPEC 4.3 / T2-6 for visual review (VM_REVIEW=1).</summary>
    [ReviewFact(NeedsSamples = true)]
    public void WriteReviewSheets()
    {
        var folder = ReviewFolder();
        foreach (var tile in new[] { "face", "torso", "limbs" })
        {
            var maps = Maps(tile);
            var rules = Shared.Value.Generator.Rules;
            var masks = rules.NamesFor(tile).Where(n => rules.Find(n, out _).Skip is null).Select(n => (n, Mask(tile, n))).ToList();
            var sheet = Overlay(maps, TemplateLines(tile), masks);
            ImageIO.SavePng(Downscale(sheet, 4), Path.Combine(folder, $"{tile}_masks_1024.png"));
            foreach (var (name, x, y) in Crops(tile))
                ImageIO.SavePng(Crop(sheet, x - 512, y - 512, 1024), Path.Combine(folder, $"{tile}_masks_crop_{name}.png"));
            ImageIO.SavePng(FrontView(maps, masks, tile), Path.Combine(folder, $"{tile}_masks_front.png"));
            output.WriteLine($"{tile}: colours in order: {string.Join(", ", masks.Select((m, i) => $"{m.n}={ColorName(i)}"))}");
            foreach (var note in MaskSourceFiles.Notes(tile))
                output.WriteLine("note: " + note);
        }

        // Mirror: a disc painted on the left nipple, mirrored (add).
        var torso = Maps("torso");
        var (painted, cx, cy) = PaintLeftNipple(torso);
        var mirrored = MaskMirror.Mirror(torso, painted);
        var mirrorSheet = Overlay(torso, TemplateLines("torso"), [("painted", painted), ("mirrored", mirrored.Select((v, i) => Math.Max(0, v - painted[i])).ToArray())]);
        ImageIO.SavePng(Downscale(mirrorSheet, 4), Path.Combine(folder, "mirror_nipple_1024.png"));
        var (rx, ry, _) = NearestTexel(torso, Landmark("nipple", -1).Center);
        ImageIO.SavePng(Crop(mirrorSheet, (cx + rx) / 2 - 768, (cy + ry) / 2 - 512, 1536, 1024), Path.Combine(folder, "mirror_nipple_crop.png"));
        ImageIO.SavePng(FrontView(torso, [("painted", painted), ("mirrored", mirrored)], "torso"), Path.Combine(folder, "mirror_nipple_front.png"));

        // Mirror twice: brow_L, its mirror image, and the mirror of that.
        var face = Maps("face");
        var browL = Mask("face", "brow_search_L");
        var once = MaskMirror.Mirror(face, browL, MirrorMode.Only);
        var twice = MaskMirror.Mirror(face, once, MirrorMode.Only);
        var twiceSheet = Overlay(face, TemplateLines("face"), [("brow_L", browL), ("mirrored", once), ("twice", twice)]);
        ImageIO.SavePng(Downscale(twiceSheet, 4), Path.Combine(folder, "mirror_twice_face_1024.png"));
        output.WriteLine($"sheets in {folder}");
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

