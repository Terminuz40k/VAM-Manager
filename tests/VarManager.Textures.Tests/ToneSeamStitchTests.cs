using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Tone;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T5-4: the seam-aware spatial tone base (<see cref="ToneSeamStitch"/>) on procedural two-island
/// fixtures. Across the seam the original has a tone gradient the new set lacks, so base(O) − base(N)
/// changes across it: each island blurred on its own (T5-2) steps at the seam, the stitched base doesn't.
/// </summary>
public class ToneSeamStitchTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private const float Sigma = 8;

    /// <summary>L of the original rises by this much per texel of surface across the seam.</summary>
    private const double Gradient = 0.2;

    /// <summary>
    /// Two islands joined by one seam. Island A is x 8..39, y 8..55 on a 64 px tile, its seam its right
    /// edge (x = 40). <see cref="Layout"/> places island B: on its own tile mirrored, on its own tile at
    /// twice the texel density, or on the same tile.
    /// </summary>
    public enum Layout { Mirrored, TwiceDensity, SameTile }

    private sealed record Fixture(
        ToneStitchTile[] Tiles, ToneStitchSample[] Samples, PlanarImage[] Original, PlanarImage[] New,
        int TileB, int RegionB, Func<int, int, double> SurfaceB, int[] SeamColumnsA, int[] SeamColumnsB, double ScaleB);

    private static float Q(double v) => ImageIO.Quantize8((float)Math.Clamp(v, 0, 1)) / 255f;

    private static void Paint(PlanarImage image, int i, Lab lab)
    {
        var (r, g, b) = ColorSpace.LabToSrgb(lab);
        image[0][i] = Q(r);
        image[1][i] = Q(g);
        image[2][i] = Q(b);
    }

    private static Fixture Make(Layout layout, int seed = 1, (float R, float G, float B)? gutter = null, float sigma = Sigma)
    {
        var sizeB = layout == Layout.TwiceDensity ? 128 : 64;
        var sameTile = layout == Layout.SameTile;
        var regionsA = Enumerable.Repeat(-1, 64 * 64).ToArray();
        var regionsB = sameTile ? regionsA : Enumerable.Repeat(-1, sizeB * sizeB).ToArray();
        const int regionA = 0, regionB = 5;

        // Island B and its surface coordinate (texels of island A's scale, 40 at the seam, rising away from A).
        (int X0, int X1, int Y0, int Y1) islandB;
        Func<int, int, double> surfaceB;
        Func<float, (float X, float Y)> seamB; // y on A → the same seam point on B
        switch (layout)
        {
            case Layout.Mirrored:
                islandB = (8, 40, 8, 56); // seam on its right edge, x = 40
                surfaceB = (x, _) => 40 + (40 - (x + 0.5));
                seamB = y => (40f, y);
                break;
            case Layout.TwiceDensity:
                islandB = (48, 112, 16, 112); // seam on its left edge, x = 48, all at twice the size
                surfaceB = (x, _) => 40 + (x + 0.5 - 48) / 2;
                seamB = y => (48f, 2 * y);
                break;
            default:
                islandB = (44, 64, 8, 56); // on tile A, seam on its left edge, x = 44 (4 px of gutter between)
                surfaceB = (x, _) => 40 + (x + 0.5 - 44);
                seamB = y => (44f, y);
                break;
        }
        for (var y = 8; y < 56; y++)
            for (var x = 8; x < 40; x++)
                regionsA[y * 64 + x] = regionA;
        for (var y = islandB.Y0; y < islandB.Y1; y++)
            for (var x = islandB.X0; x < islandB.X1; x++)
                regionsB[y * sizeB + x] = regionB;

        var tiles = sameTile
            ? new[] { new ToneStitchTile("a", 64, 64, regionsA, sigma) }
            : [new ToneStitchTile("a", 64, 64, regionsA, sigma), new ToneStitchTile("b", sizeB, sizeB, regionsB, sigma * sizeB / 64)];
        var tileB = sameTile ? 0 : 1;
        var samples = new List<ToneStitchSample>();
        for (var k = 0; k <= 48; k++)
        {
            var y = 8f + k;
            var (xb, yb) = seamB(y);
            samples.Add(new ToneStitchSample(0, 0, 40f, y, regionA, tileB, xb, yb, regionB));
        }

        // O: a gradient across the seam (on the surface), N: flat; both with seeded detail. The gutter is one loud colour.
        var random = new Random(seed);
        var gutterColour = gutter ?? (0f, 0.8f, 0.1f);
        PlanarImage[] original = tiles.Select(t => new PlanarImage(t.Width, t.Height, 3)).ToArray();
        PlanarImage[] incoming = tiles.Select(t => new PlanarImage(t.Width, t.Height, 3)).ToArray();
        for (var t = 0; t < tiles.Length; t++)
        {
            var tile = tiles[t];
            for (var y = 0; y < tile.Height; y++)
            {
                for (var x = 0; x < tile.Width; x++)
                {
                    var i = y * tile.Width + x;
                    double n1 = random.NextDouble() - 0.5, n2 = random.NextDouble() - 0.5;
                    double? s = tile.Regions[i] == regionA && t == 0 ? x + 0.5 : tile.Regions[i] == regionB && t == tileB ? surfaceB(x, y) : null;
                    if (s is not { } surface)
                    {
                        foreach (var image in new[] { original[t], incoming[t] })
                            (image[0][i], image[1][i], image[2][i]) = gutterColour;
                        continue;
                    }
                    Paint(original[t], i, new Lab(58 + Gradient * surface + 3 * n1, 12 + 0.05 * surface + 1.5 * n2, 16 + n1));
                    Paint(incoming[t], i, new Lab(55 + 3 * n2, 14 + 1.5 * n1, 20 + n2));
                }
            }
        }
        var columnsB = layout switch { Layout.Mirrored => new[] { 39, 38 }, Layout.TwiceDensity => [48, 49, 50, 51], _ => [44, 45] };
        return new Fixture(tiles, [.. samples], original, incoming, tileB, regionB, surfaceB, [39, 38], columnsB, sizeB / 64.0);
    }

    private static ToneSeamStitch Stitch(Fixture f)
    {
        var stitch = ToneSeamStitch.Build(f.Tiles, f.Samples);
        for (var t = 0; t < f.Tiles.Length; t++)
            stitch.Gather(t, f.Original[t], f.New[t]);
        return stitch;
    }

    /// <summary>The spatial shift of each tile: per island (stitch null) or stitched.</summary>
    private static float[][][] Shifts(Fixture f, ToneSeamStitch? stitch) => f.Tiles.Select((t, k) => ToneSpatial.BaseShift(
        f.Original[k], t.Regions, f.New[k], t.Regions, t.Sigma,
        stitch?.Apron(k, original: true), stitch?.Apron(k, original: false))).ToArray();

    /// <summary>
    /// The step of L across the seam: the mean over the island texels next to the seam on each side
    /// (rows 20..43 of A, the same stretch on B), side B minus side A, less what the original's
    /// gradient puts between those texels (<paramref name="gradient"/> × their mean surface distance),
    /// so a base that runs on smoothly across the seam measures 0.
    /// </summary>
    private static double Step(Fixture f, float[][][] planes, double gradient = Gradient)
    {
        double a = 0, b = 0, sa = 0, sb = 0;
        int na = 0, nb = 0;
        for (var y = 20; y < 44; y++)
        {
            foreach (var x in f.SeamColumnsA)
            {
                a += planes[0][0][y * 64 + x];
                sa += x + 0.5;
                na++;
            }
        }
        var tileB = f.Tiles[f.TileB];
        var scale = f.ScaleB;
        for (var y = (int)(20 * scale); y < (int)(44 * scale); y++)
        {
            foreach (var x in f.SeamColumnsB)
            {
                b += planes[f.TileB][0][y * tileB.Width + x];
                sb += f.SurfaceB(x, y);
                nb++;
            }
        }
        return b / nb - a / na - gradient * (sb / nb - sa / na);
    }

    [Theory]
    [InlineData(Layout.Mirrored)]
    [InlineData(Layout.TwiceDensity)]
    [InlineData(Layout.SameTile)]
    public void The_stitched_base_has_no_step_where_the_per_island_base_does(Layout layout)
    {
        var f = Make(layout);
        var island = Step(f, Shifts(f, null));
        var stitched = Step(f, Shifts(f, Stitch(f)));
        output.WriteLine($"{layout}: L step of the shift beyond the gradient: per island {island:0.000}, stitched {stitched:0.000}");
        // Control: each island on its own sees only its own half disc, about 0.8 σ inward on each side,
        // so the shift steps by about 2 × 0.8 σ × the gradient (2.6 L here).
        Assert.True(island > 1.5, $"{layout}: the per-island step is {island:0.000}");
        Assert.True(Math.Abs(stitched) < 0.25, $"{layout}: the stitched step is {stitched:0.000} (per island {island:0.000})");
    }

    [Theory]
    [InlineData(Layout.Mirrored)]
    [InlineData(Layout.SameTile)]
    public void The_stitched_output_has_no_step_in_the_applied_tile(Layout layout)
    {
        // Through ToneApply (mix 1): the output is N + shift, so the seam's colour step follows the shift's.
        var f = Make(layout);
        var transform = ToneTransform.Fit(Stats(f.Original, f.Tiles), Stats(f.New, f.Tiles), new ToneTransformOptions());
        double StepOf(ToneSeamStitch? stitch)
        {
            var shifts = Shifts(f, stitch);
            var outputs = f.Tiles.Select((t, k) => ToneApply.Apply(f.New[k], transform, null,
                new ToneApplyOptions { SpatialShift = shifts[k], Mix = 1, Dither = false })).ToArray();
            var labs = outputs.Select(ColorSpace.SrgbToLab).ToArray();
            return Step(f, labs.Select(l => new[] { l[0], l[1], l[2] }).ToArray());
        }
        var before = Step(f, f.New.Select(ColorSpace.SrgbToLab).Select(l => new[] { l[0], l[1], l[2] }).ToArray(), gradient: 0);
        var island = StepOf(null) - before;
        var stitched = StepOf(Stitch(f)) - before;
        output.WriteLine($"{layout}: output L step added beyond the gradient: per island {island:0.000}, stitched {stitched:0.000}");
        Assert.True(island > 1.5, $"{layout}: per island {island:0.000}");
        Assert.True(Math.Abs(stitched) < 0.3, $"{layout}: stitched {stitched:0.000}");
    }

    private static ToneStats Stats(PlanarImage[] images, ToneStitchTile[] tiles)
    {
        var sampler = new ToneSampler(new ToneStatisticsOptions());
        for (var k = 0; k < images.Length; k++)
            sampler.Add(images[k], tiles[k].Regions.Select(r => r >= 0 ? 1f : 0f).ToArray());
        return sampler.Compute();
    }

    [Theory]
    [InlineData(Layout.Mirrored)]
    [InlineData(Layout.TwiceDensity)]
    [InlineData(Layout.SameTile)]
    public void Nothing_reaches_the_gutter_and_the_gutter_colour_changes_nothing(Layout layout)
    {
        var green = Make(layout);
        var magenta = Make(layout, gutter: (1f, 0f, 1f));
        var a = Shifts(green, Stitch(green));
        var b = Shifts(magenta, Stitch(magenta));
        for (var t = 0; t < green.Tiles.Length; t++)
        {
            var regions = green.Tiles[t].Regions;
            for (var c = 0; c < 3; c++)
            {
                for (var i = 0; i < regions.Length; i++)
                {
                    if (regions[i] < 0)
                        Assert.Equal(0f, a[t][c][i]);
                    Assert.Equal(a[t][c][i], b[t][c][i]); // the apron reads only island texels across the seam
                }
            }
        }

        // The blurred base itself: gutter texels keep their input value, bit for bit.
        var stitch = Stitch(green);
        var lab = ColorSpace.SrgbToLab(green.Original[0]);
        var blurred = ToneSpatial.RegionBlur(lab, green.Tiles[0].Regions, Sigma, stitch.Apron(0, original: true));
        for (var c = 0; c < 3; c++)
            for (var i = 0; i < lab.PixelCount; i++)
                if (green.Tiles[0].Regions[i] < 0)
                    Assert.Equal(lab[c][i], blurred[c][i]);
    }

    /// <summary>
    /// The L shift next to the seam on each side, against what the surface gradient puts there: a
    /// whole disc over a linear ramp averages to the ramp's value at its centre, so the stitched shift
    /// at a texel is 3 + gradient × its surface coordinate (O − N = 58 − 55 + gradient × s). Mean over
    /// the seam columns and rows 20..43 (the same stretch on B), A side and B side.
    /// </summary>
    private static (double A, double B) ErrorAtSeam(Fixture f, float[][][] shifts)
    {
        double a = 0, b = 0;
        int na = 0, nb = 0;
        for (var y = 20; y < 44; y++)
        {
            foreach (var x in f.SeamColumnsA)
            {
                a += shifts[0][0][y * 64 + x] - (3 + Gradient * (x + 0.5));
                na++;
            }
        }
        var tileB = f.Tiles[f.TileB];
        for (var y = (int)(20 * f.ScaleB); y < (int)(44 * f.ScaleB); y++)
        {
            foreach (var x in f.SeamColumnsB)
            {
                b += shifts[f.TileB][0][y * tileB.Width + x] - (3 + Gradient * f.SurfaceB(x, y));
                nb++;
            }
        }
        return (a / na, b / nb);
    }

    [Theory]
    [InlineData(Layout.Mirrored)]
    [InlineData(Layout.TwiceDensity)]
    [InlineData(Layout.SameTile)]
    public void The_stitched_base_follows_the_surface_gradient_on_both_sides(Layout layout)
    {
        // At twice the density the other side's texels are half as far apart on the surface: carrying
        // the apron across without the texel-size ratio would read the ramp at the wrong distance.
        var f = Make(layout);
        var (a, b) = ErrorAtSeam(f, Shifts(f, Stitch(f)));
        var (ia, ib) = ErrorAtSeam(f, Shifts(f, null));
        output.WriteLine($"{layout}: L shift at the seam minus the ramp: stitched A {a:0.000} B {b:0.000}; per island A {ia:0.000} B {ib:0.000}");
        Assert.True(ia < -0.8 && ib > 0.8, $"{layout}: per island A {ia:0.000} B {ib:0.000}"); // control: each side bends inward
        Assert.True(Math.Abs(a) < 0.1 && Math.Abs(b) < 0.1, $"{layout}: stitched A {a:0.000} B {b:0.000}");
    }

    [Fact]
    public void A_wide_blur_with_a_strided_apron_equals_the_blur_of_the_uncut_surface()
    {
        // σ 30 lays the apron on every 2nd texel, each standing for 4. Two islands side by side on one
        // tile, cut along x = 80 with no gutter: the apron maps each texel onto itself, so the stitched
        // base must equal the masked blur over both islands together, as if there were no cut.
        const int w = 160, h = 100;
        const float sigma = 30;
        var regions = new int[w * h];
        var image = new PlanarImage(w, h, 3);
        var random = new Random(5);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var inside = y >= 10 && y < 90 && x >= 10 && x < 150;
                regions[i] = !inside ? -1 : x < 80 ? 0 : 1;
                image[0][i] = inside ? (float)(40 + 0.2 * x + 2 * (random.NextDouble() - 0.5)) : 0f;
                image[1][i] = inside ? (float)(10 + 0.05 * y) : 0f;
                image[2][i] = inside ? 15f : 0f;
            }
        }
        var tile = new ToneStitchTile("t", w, h, regions, sigma);
        var samples = Enumerable.Range(0, 81).Select(k => new ToneStitchSample(0, 0, 80f, 10f + k, 0, 0, 80f, 10f + k, 1)).ToArray();
        var stitch = ToneSeamStitch.Build([tile], samples);
        var srgb = new PlanarImage(w, h, 3);
        for (var i = 0; i < w * h; i++)
        {
            var (r, g, b) = ColorSpace.LabToSrgb(new Lab(image[0][i], image[1][i], image[2][i]));
            (srgb[0][i], srgb[1][i], srgb[2][i]) = ((float)r, (float)g, (float)b);
        }
        stitch.Gather(0, srgb, srgb);
        var apron = stitch.Apron(0, original: true);
        Assert.Equal(4f, apron.Weight);
        var lab = ColorSpace.SrgbToLab(srgb);
        var stitched = ToneSpatial.RegionBlur(lab, regions, sigma, apron);
        var island = ToneSpatial.RegionBlur(lab, regions, sigma);
        var uncut = MaskedGaussian.Blur(lab, regions.Select(r => r >= 0 ? 1f : 0f).ToArray(), sigma);
        double worst = 0, worstIsland = 0;
        for (var y = 30; y < 70; y++)
        {
            for (var x = 60; x < 100; x++)
            {
                var i = y * w + x;
                worst = Math.Max(worst, Math.Abs(stitched[0][i] - uncut[0][i]));
                worstIsland = Math.Max(worstIsland, Math.Abs(island[0][i] - uncut[0][i]));
            }
        }
        output.WriteLine($"largest L difference to the uncut blur within 20 px of the cut: stitched {worst:0.000}, per island {worstIsland:0.000}");
        Assert.True(worstIsland > 3, $"per island {worstIsland:0.000}"); // control
        Assert.True(worst < 0.3, $"stitched {worst:0.000}");
    }

    [Fact]
    public void The_stitch_is_deterministic()
    {
        var f = Make(Layout.TwiceDensity);
        var first = Shifts(f, Stitch(f));
        for (var run = 0; run < 3; run++)
        {
            var again = Shifts(f, Stitch(f));
            for (var t = 0; t < first.Length; t++)
                for (var c = 0; c < 3; c++)
                    Assert.Equal(first[t][c], again[t][c]);
        }
    }

    [Fact]
    public void Without_seams_the_stitch_changes_nothing()
    {
        var f = Make(Layout.Mirrored);
        var none = ToneSeamStitch.Build(f.Tiles, []);
        for (var t = 0; t < f.Tiles.Length; t++)
            none.Gather(t, f.Original[t], f.New[t]);
        var plain = Shifts(f, null);
        var stitched = Shifts(f, none);
        for (var t = 0; t < plain.Length; t++)
            for (var c = 0; c < 3; c++)
                Assert.Equal(plain[t][c], stitched[t][c]);
    }

    [Fact]
    public void Apron_links_lie_outside_their_region_and_need_the_source_tile_gathered()
    {
        var f = Make(Layout.Mirrored);
        var stitch = ToneSeamStitch.Build(f.Tiles, f.Samples);
        Assert.True(stitch.LinkCount(0) > 0 && stitch.LinkCount(1) > 0);
        Assert.Throws<InvalidOperationException>(() => stitch.Apron(0, original: true));
        stitch.Gather(1, f.Original[1], f.New[1]);
        var apron = stitch.Apron(0, original: true); // tile 0's apron comes from tile 1 only
        Assert.All(apron.Pixel, p => Assert.NotEqual(0, f.Tiles[0].Regions[p]));
        Assert.All(apron.Region, r => Assert.Equal(0, r));
        Assert.Throws<InvalidOperationException>(() => stitch.Apron(1, original: true));
        Assert.Throws<ArgumentException>(() => stitch.Gather(0, new PlanarImage(32, 32, 3), new PlanarImage(32, 32, 3)));
    }

    // ---- the job (without the UV set: no seam table, so islands are blurred on their own) ----

    private (string O, string N) WritePair()
    {
        var f = Make(Layout.SameTile);
        Directory.CreateDirectory(_temp.File("in"));
        string o = _temp.File(Path.Combine("in", "o.png")), n = _temp.File(Path.Combine("in", "n.png"));
        ImageIO.SavePng(f.Original[0], o);
        ImageIO.SavePng(f.New[0], n);
        return (o, n);
    }

    private JobFile Job(string output, string o, string n, params (string Name, JsonNode Value)[] parameters)
    {
        var job = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File(output), Inputs = [o, n], Seed = 3 };
        job.Parameters["tiles"] = "torso";
        job.Parameters["withoutUvSet"] = true;
        foreach (var (name, value) in parameters)
            job.Parameters[name] = value.DeepClone();
        return job;
    }

    [Theory]
    [InlineData("spatialSeams", "both")]
    [InlineData("spatialSeams", "island")] // means nothing in the global mode
    public void Job_refuses_bad_spatial_seams(string name, string value)
    {
        var (o, n) = WritePair();
        Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job("out", o, n, (name, value)), _temp.Path));
    }

    [Fact]
    public void Without_a_seam_table_stitch_and_island_write_the_same_and_the_report_says_the_stitch_was_not_built()
    {
        var (o, n) = WritePair();
        var stitch = JobRunner.Run(Job("stitch", o, n, ("mode", "spatial")), _temp.Path);
        var island = JobRunner.Run(Job("island", o, n, ("mode", "spatial"), ("spatialSeams", "island")), _temp.Path);
        Assert.Equal(File.ReadAllBytes(stitch.Files[0].Path), File.ReadAllBytes(island.Files[0].Path));
        var report = JsonNode.Parse(File.ReadAllText(stitch.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        Assert.Equal("stitch", report["spatialSeams"]!.GetValue<string>()); // as asked (the default)
        Assert.False(report["spatialSeamsBuilt"]!.GetValue<bool>());
        Assert.Contains(report["notes"]!.AsArray(), note => note!.GetValue<string>().StartsWith("spatialSeams stitch: no UV set"));
        var islandReport = JsonNode.Parse(File.ReadAllText(island.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        Assert.Equal("island", islandReport["spatialSeams"]!.GetValue<string>());
        Assert.False(islandReport["spatialSeamsBuilt"]!.GetValue<bool>());

        // Strength 0 edits nothing, so the stitch isn't built either, and the report says so.
        var zero = JobRunner.Run(Job("zero", o, n, ("mode", "spatial"), ("strength", 0)), _temp.Path);
        var zeroReport = JsonNode.Parse(File.ReadAllText(zero.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        Assert.Equal("stitch", zeroReport["spatialSeams"]!.GetValue<string>());
        Assert.False(zeroReport["spatialSeamsBuilt"]!.GetValue<bool>());
        Assert.Contains(zeroReport["notes"]!.AsArray(), note => note!.GetValue<string>() == "spatialSeams stitch: not built at strength 0 (nothing is edited).");
    }

    [Fact]
    public void Global_report_has_no_spatial_seams()
    {
        var (o, n) = WritePair();
        var run = JobRunner.Run(Job("global", o, n), _temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        Assert.Null(report["spatialSeams"]);
    }
}
