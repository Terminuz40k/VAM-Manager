using System.Text.Json.Nodes;
using VarManager.Textures.Cli;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-6 (docs/phase2/SPEC.md 15.7) on synthetic data: the tangent-frame transform from a
/// correspondence, normal maps turned through it, bump maps turned into normals in the target
/// layout, specular/gloss/roughness, and the convert job with map types. No DAZ content.
/// </summary>
public class OtherMapTypesTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>A correspondence of one map whose source UV is <paramref name="toSource"/> of the texel's target UV.</summary>
    private static TileCorrespondence Correspondence(int n, Func<double, double, (double U, double V, int Map)> toSource, int maps = 1)
    {
        var map = new sbyte[n * n];
        var u = new float[n * n];
        var v = new float[n * n];
        for (var i = 0; i < map.Length; i++)
        {
            var (su, sv, m) = toSource((i % n + 0.5) / n, 1 - (i / n + 0.5) / n);
            map[i] = (sbyte)m;
            u[i] = m < 0 ? float.NaN : (float)su;
            v[i] = m < 0 ? float.NaN : (float)sv;
        }
        return new TileCorrespondence("test", "face", n, Enumerable.Range(0, maps).Select(k => "m" + k).ToArray(), map, u, v, [],
            Enumerable.Repeat((sbyte)-1, n * n).ToArray(), 0, GraftProjectionStats.None);
    }

    // ---- the frame transform ----

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(-135)]
    public void Frame_transform_finds_how_far_the_source_layout_is_turned(double degrees)
    {
        const int n = 48;
        var a = degrees * Math.PI / 180;
        // The source is the target turned by a about the centre (and shrunk, as source layouts are).
        var c = Correspondence(n, (u, v) => (0.5 + 0.6 * (Math.Cos(a) * (u - 0.5) - Math.Sin(a) * (v - 0.5)),
            0.5 + 0.6 * (Math.Sin(a) * (u - 0.5) + Math.Cos(a) * (v - 0.5)), 0));
        var f = FrameTransform.FromCorrespondence(c);
        for (var i = 0; i < n * n; i++)
        {
            Assert.Equal(Math.Cos(a), f.Cos[i], 4);
            Assert.Equal(Math.Sin(a), f.Sin[i], 4);
            Assert.Equal(1, f.Sign[i]);
        }
        Assert.Equal(n * n, f.Stats.Estimated);
        Assert.Equal(0, f.Stats.Mirrored);
        Assert.Equal(Math.Abs(degrees) > FrameTransform.TurnedDegrees ? n * n : 0, f.Stats.Turned);

        // A source slope along source +u is, in the target frame, along the direction the target
        // sees source +u in: turned by −a.
        var (x, y) = f.Apply(0, 1, 0);
        Assert.Equal(Math.Cos(-a), x, 4);
        Assert.Equal(Math.Sin(-a), y, 4);
    }

    [Fact]
    public void Frame_transform_finds_a_mirrored_source_layout()
    {
        const int n = 32;
        var f = FrameTransform.FromCorrespondence(Correspondence(n, (u, v) => (1 - u, v, 0)));
        Assert.All(Enumerable.Range(0, n * n), i => Assert.Equal(-1, f.Sign[i]));
        Assert.Equal(n * n, f.Stats.Mirrored);
        // Target +u is source −u, target +v is source +v: a slope along source +u is along target −u.
        var (x, y) = f.Apply(5, 0.3f, 0.2f);
        Assert.Equal(-0.3f, x, 5);
        Assert.Equal(0.2f, y, 5);
    }

    [Fact]
    public void Frame_transform_keeps_each_side_of_a_source_seam_and_of_a_map_border()
    {
        const int n = 40;
        // Left half: the source as is. Right half: the source turned a quarter and moved far away
        // in the same map (a seam: the source UV jumps between columns 19 and 20). The bottom rows
        // read another map, unturned.
        var c = Correspondence(n, (u, v) => v < 0.2 ? (u, v, 1) : u < 0.5 ? (0.5 * u, 0.5 * v, 0) : (5 - 0.5 * v, 3 + 0.5 * u, 0), maps: 2);
        var f = FrameTransform.FromCorrespondence(c);
        for (var i = 0; i < n * n; i++)
        {
            var turned = c.Map[i] == 0 && i % n >= 20;
            Assert.True(Math.Abs(f.AngleDegrees(i) - (turned ? 90 : 0)) < 1e-3, $"texel {i % n},{i / n}: {f.AngleDegrees(i):0.000}°");
            Assert.Equal(1, f.Sign[i]);
        }
    }

    /// <summary>The angle in degrees between two tangent-space normals given by their tangent parts (x, y).</summary>
    private static double NormalAngle((float X, float Y) a, (float X, float Y) b)
    {
        static (double, double, double) Unit((float X, float Y) t) => (t.X, t.Y, Math.Sqrt(Math.Max(0, 1 - t.X * t.X - t.Y * t.Y)));
        var (ax, ay, az) = Unit(a);
        var (bx, by, bz) = Unit(b);
        return Math.Acos(Math.Clamp(ax * bx + ay * by + az * bz, -1, 1)) * 180 / Math.PI;
    }

    [Fact]
    public void A_one_texel_strip_between_two_source_seams_never_takes_a_seam_jump_as_its_frame()
    {
        const int n = 40;
        // Column 20 alone reads a quarter-turned piece of the source; the columns on either side
        // read two other places of the same map (source seams on both sides of it, many texels away).
        var c = Correspondence(n, (u, v) => u < 0.5 ? (0.5 * u, 0.5 * v, 0) : u < 0.525 ? (0.6 - 0.5 * v, 0.4 + 0.5 * u, 0) : (0.7 + 0.5 * u, 0.5 * v, 0));
        // A 256-texel source: 8 texels is 0.03125 UV; the true steps are 0.0125.
        (double, double)[] jumps = [(8.0 / 256, 8.0 / 256)];
        var guarded = FrameTransform.FromCorrespondence(c, seamJumps: jumps);
        var unguarded = FrameTransform.FromCorrespondence(c);
        // A strong relief: a normal tilted 30° along source +u. In the strip the target sees it
        // turned by −90° (along target −v).
        var tilt = (X: (float)Math.Sin(Math.PI / 6), Y: 0f);
        var expected = (X: 0f, Y: -tilt.X);
        var worst = 0.0;
        var worstUnguarded = 0.0;
        for (var y = 1; y < n - 1; y++)
        {
            var i = y * n + 20;
            Assert.Equal(90, guarded.AngleDegrees(i), 3);
            worst = Math.Max(worst, NormalAngle(guarded.Apply(i, tilt.X, tilt.Y), expected));
            worstUnguarded = Math.Max(worstUnguarded, NormalAngle(unguarded.Apply(i, tilt.X, tilt.Y), expected));
        }
        Assert.True(worst < 0.1, $"guarded: {worst:0.00}°");
        // Without the seam limit a jump is taken for the derivative: the relief points elsewhere.
        Assert.True(worstUnguarded > 10, $"unguarded: {worstUnguarded:0.00}°");
        // The sides keep their own frames.
        Assert.Equal(0, guarded.AngleDegrees(10 * n + 5), 3);
        Assert.Equal(0, guarded.AngleDegrees(10 * n + 30), 3);
    }

    [Fact]
    public void A_texel_with_one_usable_axis_keeps_a_mirrored_frame_mirrored()
    {
        const int n = 40;
        // A mirrored source. The top half reads map 0 everywhere; in the bottom half only column 20
        // does (the rest reads map 1), so its texels have no neighbour on their map along +u.
        var c = Correspondence(n, (u, v) => (1 - 0.5 * u, 0.5 * v, v < 0.5 && Math.Abs(u - 20.5 / n) > 0.01 ? 1 : 0), maps: 2);
        var f = FrameTransform.FromCorrespondence(c);
        Assert.True(f.Stats.OneAxis > 0);
        var wide = 10 * n + 20;
        Assert.Equal(-1, f.Sign[wide]);
        var tilt = ((float)Math.Sin(Math.PI / 6), 0.1f);
        for (var y = 21; y < n; y++)
        {
            var i = y * n + 20;
            Assert.Equal(0, c.Map[i]);
            Assert.Equal(-1, f.Sign[i]);
            Assert.True(NormalAngle(f.Apply(i, tilt.Item1, tilt.Item2), f.Apply(wide, tilt.Item1, tilt.Item2)) < 0.1, $"row {y}");
        }
    }

    [Fact]
    public void A_texel_with_no_neighbour_on_its_map_takes_its_map_neighbours_frame_or_stays_unturned()
    {
        const int n = 16;
        // One lone texel of map 1 in map 0: no neighbour reads its map, so it keeps the identity.
        var c = Correspondence(n, (u, v) => (1 - v, u, Math.Abs(u - 8.5 / n) < 0.01 && Math.Abs(v - (1 - 8.5 / n)) < 0.01 ? 1 : 0), maps: 2);
        var f = FrameTransform.FromCorrespondence(c);
        var lone = 8 * n + 8;
        Assert.Equal(1, c.Map[lone]);
        Assert.Equal(0, f.AngleDegrees(lone), 6);
        Assert.Equal(1, f.Stats.Unestimated);
        Assert.Equal(90, f.AngleDegrees(lone + 1), 3);
        Assert.Contains("left unturned", f.Stats.ToString());
    }

    // ---- whole conversions on the synthetic library: face as is, torso turned, legs mirrored ----

    private static double Height(double u, double v) => 0.5 + 0.2 * Math.Sin(2 * Math.PI * (2.3 * u + 1.1 * v)) + 0.15 * Math.Cos(2 * Math.PI * (0.7 * u - 2.6 * v));

    private SyntheticSkinLibrary TurnedLibrary() => new(_temp.File("daz"), torsoSourceTurns: 1, mirrorLegsSource: true);

    private static SkinMaps Skin(int size)
    {
        var skin = new SkinMaps();
        foreach (var (map, blue) in new[] { ("face", 0.2f), ("torso", 0.5f), ("limbs", 0.8f) })
            skin.Add(MapType.Diffuse, map, SyntheticSkinLibrary.Ramp(size, blue));
        return skin;
    }

    private static Dictionary<string, ConvertedTile> Convert(ConverterSource source, SkinMaps skin, ConversionOptions options)
    {
        var tiles = new Dictionary<string, ConvertedTile>();
        SkinConverter.Convert(source, skin, options, t => tiles[t.Tile.Name] = t);
        return tiles;
    }

    private static ConverterSource V4(SyntheticSkinLibrary library) => ConverterSource.FromScan(DazLibraryScanner.Scan(library.Root), "v4");

    [Fact]
    public void Turned_normal_maps_match_bump_normals_made_in_the_target_layout_and_the_unturned_control_does_not()
    {
        const int size = 128, n = 64;
        var source = V4(TurnedLibrary());
        SkinMaps WithNormals()
        {
            var skin = Skin(size);
            foreach (var map in new[] { "face", "torso", "limbs" })
                skin.Add(MapType.Normal, map, NormalChecks.FromHeight(size, Height, 0.05));
            return skin;
        }
        SkinMaps WithBumps()
        {
            var skin = Skin(size);
            foreach (var map in new[] { "face", "torso", "limbs" })
                skin.Add(MapType.Bump, map, NormalChecks.Grey(size, Height));
            return skin;
        }

        var turned = Convert(source, WithNormals(), new ConversionOptions { Resolution = n });
        var control = Convert(source, WithNormals(), new ConversionOptions { Resolution = n, RotateNormals = false });
        var bump = Convert(source, WithBumps(), new ConversionOptions { Resolution = n });

        foreach (var (tile, turnedPercent, mirroredPercent) in new[] { ("face", 0, 0), ("torso", 100, 0), ("limbs", 0, 100) })
        {
            var reference = NormalSlopes.Decode(bump[tile].Layers[MapType.Normal]);
            var ours = NormalSlopes.Decode(turned[tile].Layers[MapType.Normal]);
            var plain = NormalSlopes.Decode(control[tile].Layers[MapType.Normal]);
            var map = turned[tile].Map;
            // One-sided differences at an island's edge make the reference itself rougher there:
            // compare the texels two or more texels inside, and the edge ring by its mean.
            var edge = TriangleRaster.Dilate(map.Select(m => m < 0).ToArray(), n, n, 2);
            double worst = 0, controlMean = 0, mean = 0, edgeMean = 0;
            int count = 0, edgeCount = 0;
            for (var i = 0; i < n * n; i++)
            {
                if (map[i] < 0)
                    continue;
                if (edge[i])
                {
                    var ee = NormalChecks.DirectionError(ours, reference, i, 0.02);
                    if (!double.IsNaN(ee))
                    {
                        edgeMean += ee;
                        edgeCount++;
                    }
                    continue;
                }
                var e = NormalChecks.DirectionError(ours, reference, i, 0.02);
                var ec = NormalChecks.DirectionError(plain, reference, i, 0.02);
                if (double.IsNaN(e) || double.IsNaN(ec))
                    continue;
                worst = Math.Max(worst, e);
                mean += e;
                controlMean += ec;
                count++;
            }
            controlMean /= count;
            Assert.True(count > 500, $"{tile}: {count} texels compared");
            Assert.True(worst < 6, $"{tile}: turned normal map off the target-layout bump normals by up to {worst:0.0}° (mean {mean / count:0.00}°)");
            Assert.True(edgeMean / edgeCount < 6, $"{tile}: island edge ring off by {edgeMean / edgeCount:0.0}° on average");
            if (turnedPercent + mirroredPercent == 0)
                Assert.True(controlMean < 3, $"{tile}: control {controlMean:0.0}°");
            else
                Assert.True(controlMean > 45, $"{tile}: the unturned control is only {controlMean:0.0}° off; the test can't see a wrong frame");
            var frames = turned[tile].Frames!;
            Assert.Equal(turnedPercent, frames.Turned * 100 / frames.Texels);
            Assert.Equal(mirroredPercent, frames.Mirrored * 100 / frames.Texels);
        }
    }

    [Fact]
    public void Bump_normals_sit_on_the_diffuse_features_with_no_offset()
    {
        const int size = 128, n = 128;
        var random = new Random(11);
        var dots = Enumerable.Range(0, 40).Select(_ => (U: 0.22 + 0.56 * random.NextDouble(), V: 0.22 + 0.56 * random.NextDouble())).ToArray();
        double Dots(double u, double v) => dots.Sum(d => Math.Exp(-(Math.Pow(u - d.U, 2) + Math.Pow(v - d.V, 2)) / (2 * 0.012 * 0.012)));
        var skin = new SkinMaps();
        foreach (var map in new[] { "face", "torso", "limbs" })
        {
            var grey = NormalChecks.Grey(size, Dots);
            skin.Add(MapType.Diffuse, map, grey);
            skin.Add(MapType.Bump, map, grey.Clone());
        }
        var tiles = Convert(V4(TurnedLibrary()), skin, new ConversionOptions { Resolution = n });
        foreach (var tile in tiles.Values)
        {
            var curvature = NormalSlopes.Curvature(NormalSlopes.Decode(tile.Layers[MapType.Normal]));
            var detail = NormalChecks.Laplacian(tile.Image[0], n);
            // Away from the island edges, where neither the Laplacian nor the slopes see the gutter.
            var inside = TriangleRaster.Dilate(tile.Map.Select(m => m < 0).ToArray(), n, n, 3);
            var (dx, dy, corr, _) = NormalChecks.PeakOffset(curvature, detail, n, i => !inside[i]);
            Assert.True(dx == 0 && dy == 0, $"{tile.Tile.Name}: bump normals offset by ({dx}, {dy}) from the diffuse");
            Assert.True(corr > 0.8, $"{tile.Tile.Name}: correlation {corr:0.000}");
        }
    }

    [Fact]
    public void Bump_strength_is_height_in_mm_over_the_texel_size()
    {
        const int size = 64, n = 64;
        var library = TurnedLibrary();
        // A ramp along source u from 0 to 1 across the island (SourceMin..SourceMax of the map).
        double Ramp(double u, double v) => Math.Clamp((u - SyntheticSkinLibrary.SourceMin) / (SyntheticSkinLibrary.SourceMax - SyntheticSkinLibrary.SourceMin), 0, 1);
        var skin = Skin(size);
        skin.Add(MapType.Bump, "face", NormalChecks.Grey(size, Ramp));
        var tiles = Convert(V4(library), skin, new ConversionOptions { Resolution = n, BumpStrengthMm = 2 });
        var slopes = NormalSlopes.Decode(tiles["face"].Layers[MapType.Normal]);
        // The face quad is 5 cm wide on the mesh: the ramp climbs 2 mm over 50 mm, a slope of 0.04.
        var centre = n / 2 * n + n / 2;
        Assert.Equal(0.04, slopes[0][centre], 2);
        Assert.Equal(0, slopes[1][centre], 2);
        // Maps without a bump image read as flat, and the summary says so.
        var torso = NormalSlopes.Decode(tiles["torso"].Layers[MapType.Normal]);
        Assert.Equal(0, torso[0][centre], 2);
    }

    /// <summary>
    /// T11-6a: two triangles of one flat surface whose layouts differ wildly (one squashed to a
    /// fifth of its height, the other stretched), so the layout's derivative jumps across their
    /// shared edge, a fold. The relief measured on the surface is exact on both sides and on the
    /// texels whose neighbours straddle the edge.
    /// </summary>
    [Fact]
    public void Bump_relief_measured_on_the_surface_is_exact_across_a_fold_of_the_layout()
    {
        const int size = 96;
        float[] uv = [0.1f, 0.1f, 0.9f, 0.1f, 0.1f, 0.26f, 0.9f, 0.1f, 0.9f, 0.9f, 0.1f, 0.26f];
        float[] positions = [0, 0, 0, 10, 0, 0, 0, 10, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0];
        var islands = new SourceIslands("test", ["face"], [uv], positions: [positions]);
        var points = islands.SurfacePoints(0, size, size)!;
        // A linear relief: 0.02 per cm along x, 0.01 along y.
        var image = new PlanarImage(size, size, 1);
        for (var i = 0; i < size * size; i++)
            image[0][i] = points.Triangle[i] < 0 ? 0 : 0.3f + 0.02f * points.X[i] + 0.01f * points.Y[i];
        var labels = islands.Labels(0, size, size);
        var gradient = MapSampler.SurfaceGradient(image, labels, points);

        var checkedTexels = 0;
        var nearEdge = 0;
        for (var y = 1; y < size - 1; y++)
        {
            for (var x = 1; x < size - 1; x++)
            {
                var i = y * size + x;
                if (labels[i] < 0)
                    continue;
                var full = true;
                for (var dy = -1; dy <= 1 && full; dy++)
                {
                    for (var dx = -1; dx <= 1 && full; dx++)
                        full = labels[i + dy * size + dx] >= 0;
                }
                if (!full)
                    continue;
                checkedTexels++;
                // Texels by the shared edge, where the plain UV gradient mixes the two triangles.
                if (Math.Abs(points.X[i] + points.Y[i] - 10) < 1)
                    nearEdge++;
                Assert.Equal(0.02, gradient[0][i], 4);
                Assert.Equal(0.01, gradient[1][i], 4);
                Assert.Equal(0, gradient[2][i], 4);
            }
        }
        Assert.True(checkedTexels > 1500 && nearEdge > 50, $"{checkedTexels} texels checked, {nearEdge} by the fold");
        Assert.Null(new SourceIslands("test", ["face"], [uv]).SurfacePoints(0, size, size));
    }

    /// <summary>A linear relief on the surface points: 0.3 + 0.02 x + 0.01 y (per cm); 0 where no triangle is.</summary>
    private static PlanarImage LinearRelief(SurfacePointMap points)
    {
        var image = new PlanarImage(points.Width, points.Height, 1);
        for (var i = 0; i < image.PixelCount; i++)
            image[0][i] = points.Triangle[i] < 0 ? 0 : 0.3f + 0.02f * points.X[i] + 0.01f * points.Y[i];
        return image;
    }

    /// <summary>
    /// T11-6a: two UV islands that meet along a line in the layout but lie 100 cm apart on the
    /// surface. A texel by the line fits only its own island's neighbours, so its gradient stays
    /// exact; a neighbour across the line would add a 100 cm step to the fit.
    /// </summary>
    [Fact]
    public void Bump_relief_on_the_surface_never_fits_across_two_islands_that_meet_in_the_layout()
    {
        const int size = 80;
        // Island A: u 0.1–0.5; island B: u 0.5–0.9, meeting at u = 0.5 (a texel boundary at 80).
        float[] uv = [0.1f, 0.1f, 0.5f, 0.1f, 0.1f, 0.9f, 0.5f, 0.1f, 0.5f, 0.9f, 0.1f, 0.9f,
            0.5f, 0.1f, 0.9f, 0.1f, 0.5f, 0.9f, 0.9f, 0.1f, 0.9f, 0.9f, 0.5f, 0.9f];
        float[] positions = [0, 0, 0, 5, 0, 0, 0, 10, 0, 5, 0, 0, 5, 10, 0, 0, 10, 0,
            105, 0, 0, 110, 0, 0, 105, 10, 0, 110, 0, 0, 110, 10, 0, 105, 10, 0];
        var islands = new SourceIslands("test", ["face"], [uv], components: [[0, 0, 2, 2]], positions: [positions]);
        var points = islands.SurfacePoints(0, size, size)!;
        var labels = islands.Labels(0, size, size);
        var gradient = MapSampler.SurfaceGradient(LinearRelief(points), labels, points);

        var byTheLine = 0;
        for (var y = 10; y < 70; y++)
        {
            foreach (var x in (ReadOnlySpan<int>)[39, 40])
            {
                var i = y * size + x;
                Assert.Equal(0.02, gradient[0][i], 4);
                Assert.Equal(0.01, gradient[1][i], 4);
                byTheLine++;
            }
        }
        Assert.Equal(120, byTheLine);
        Assert.NotEqual(labels[40 * size + 39], labels[40 * size + 40]);
    }

    /// <summary>
    /// T11-6a: a strip one texel tall has neighbours along it only (one at each end). The fit keeps
    /// the relief along the strip (damped by under 1 %) and, with nothing across it to measure,
    /// damps that part to 0 instead of making one up.
    /// </summary>
    [Fact]
    public void Bump_relief_on_a_one_texel_strip_keeps_the_slope_along_it_and_damps_the_rest()
    {
        const int size = 64;
        double v0 = 1 - 32.5 / size, half = 0.3 / size;
        float lo = (float)(v0 - half), hi = (float)(v0 + half);
        float[] uv = [0.1f, lo, 0.9f, lo, 0.1f, hi, 0.9f, lo, 0.9f, hi, 0.1f, hi];
        // 10 cm along u, 0.1 cm across.
        float[] positions = [0, 0, 0, 10, 0, 0, 0, 0.1f, 0, 10, 0, 0, 10, 0.1f, 0, 0, 0.1f, 0];
        var islands = new SourceIslands("test", ["face"], [uv], positions: [positions]);
        var points = islands.SurfacePoints(0, size, size)!;
        var labels = islands.Labels(0, size, size);
        var gradient = MapSampler.SurfaceGradient(LinearRelief(points), labels, points);

        var row = Enumerable.Range(0, size).Where(x => points.Triangle[32 * size + x] >= 0).ToList();
        Assert.True(row.Count > 40, $"{row.Count} texels in the strip");
        Assert.All(Enumerable.Range(0, size * size).Where(i => i / size != 32), i => Assert.True(points.Triangle[i] < 0));
        foreach (var x in (ReadOnlySpan<int>)[row[0], row[row.Count / 2], row[^1]])
        {
            var i = 32 * size + x;
            Assert.InRange(gradient[0][i], 0.0198, 0.0200);
            Assert.Equal(0, gradient[1][i], 5);
            Assert.Equal(0, gradient[2][i], 5);
        }
    }

    /// <summary>
    /// T11-6a: a layout that overlaps itself, here one half mirrored onto the other as a skin
    /// layout may do. Its texels show two surfaces, so they have no surface point (−2) and take
    /// no part in a fit; the overlap, grown by the bicubic's reach, is where the bump path takes
    /// the UV way instead. A third triangle beside it stays exact.
    /// </summary>
    [Fact]
    public void A_mirrored_overlap_of_the_layout_has_no_surface_points_and_is_left_to_the_uv_way()
    {
        const int size = 64;
        // Triangles 0 and 1: the same UV triangle, mirrored on the surface (x and −x). Triangle 2: beside them.
        float[] uv = [0.1f, 0.1f, 0.5f, 0.1f, 0.1f, 0.9f, 0.1f, 0.1f, 0.5f, 0.1f, 0.1f, 0.9f, 0.55f, 0.1f, 0.9f, 0.1f, 0.55f, 0.9f];
        float[] positions = [0, 0, 0, 5, 0, 0, 0, 10, 0, 0, 0, 0, -5, 0, 0, 0, 10, 0, 20, 0, 0, 25, 0, 0, 20, 10, 0];
        var islands = new SourceIslands("test", ["face"], [uv], components: [[0, 0, 2]], positions: [positions]);
        var points = islands.SurfacePoints(0, size, size)!;
        var labels = islands.Labels(0, size, size);
        var gradient = MapSampler.SurfaceGradient(LinearRelief(points), labels, points);

        var inside = 20 * size + 10;   // u 0.16, v 0.68: inside both mirrored triangles
        var beside = 32 * size + 40;   // u 0.64: inside triangle 2 only
        Assert.Equal(-2, points.Triangle[inside]);
        Assert.Equal(2, points.Triangle[beside]);
        var overlapped = points.Overlapped(2);
        Assert.True(overlapped[inside]);
        Assert.False(overlapped[beside]);
        Assert.Equal(0.02, gradient[0][beside], 4);
        Assert.Equal(0.01, gradient[1][beside], 4);
        Assert.True(points.Triangle.Count(t => t == -2) > 300);
    }

    [Fact]
    public void Specular_gloss_and_roughness_are_sampled_like_the_diffuse_and_must_cover_every_map()
    {
        const int size = 64, n = 64;
        var source = V4(TurnedLibrary());
        var skin = Skin(size);
        foreach (var map in new[] { "face", "torso", "limbs" })
        {
            var red = PlanarImage.FromPlanes(size, size, (float[])SyntheticSkinLibrary.Ramp(size, 0)[0].Clone());
            skin.Add(MapType.Specular, map, red);
            skin.Add(MapType.Gloss, map, SyntheticSkinLibrary.Ramp(size, 0.4f));
        }
        var tiles = Convert(source, skin, new ConversionOptions { Resolution = n });
        foreach (var tile in tiles.Values)
        {
            var spec = tile.Layers[MapType.Specular];
            var gloss = tile.Layers[MapType.Gloss];
            Assert.Equal(1, spec.Channels);
            Assert.Equal(3, gloss.Channels);
            Assert.Equal(tile.Image[0], spec[0]);
            Assert.Equal(tile.Image[0], gloss[0]); // same red ramp, same reads
            Assert.False(tile.Layers.ContainsKey(MapType.Normal));
        }

        var partial = Skin(size);
        partial.Add(MapType.Roughness, "face", SyntheticSkinLibrary.Ramp(size, 0));
        var e = Assert.Throws<ArgumentException>(() => Convert(source, partial, new ConversionOptions { Resolution = n }));
        Assert.Contains("torso", e.Message);

        var normalOnFace = Skin(size);
        normalOnFace.Add(MapType.Normal, "face", NormalChecks.FromHeight(size, Height, 0.05));
        var summary = SkinConverter.Convert(source, normalOnFace, new ConversionOptions { Resolution = n }, _ => { });
        Assert.Contains(summary.Warnings, w => w.Contains("normal", StringComparison.Ordinal) && w.Contains("torso", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => new SkinMaps().Add(MapType.Normal, "face", new PlanarImage(4, 4, 1)).Add(MapType.Normal, "FACE", new PlanarImage(4, 4, 3)));
        var grey = Skin(size).Add(MapType.Normal, "face", new PlanarImage(size, size, 1));
        Assert.Contains("channels", Assert.Throws<ArgumentException>(() => Convert(source, grey, new ConversionOptions { Resolution = n })).Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => Convert(source, Skin(size), new ConversionOptions { Resolution = n, BumpStrengthMm = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Convert(source, Skin(size), new ConversionOptions { Resolution = n, BumpStrengthMm = float.NaN }));
    }

    [Fact]
    public void OpenGL_source_normals_are_read_with_green_flipped()
    {
        const int size = 64, n = 64;
        var source = V4(TurnedLibrary());
        var dx = NormalChecks.FromHeight(size, Height, 0.05);
        Assert.Equal(NormalConvention.DirectX, NormalDefaults.VaM);
        var gl = dx.Clone();
        for (var i = 0; i < gl[1].Length; i++)
            gl[1][i] = 1 - gl[1][i];
        Assert.Equal(NormalConvention.DirectX, new ConversionOptions().SourceNormalConvention);
        Assert.Equal(NormalConvention.DirectX, new ConversionOptions().OutputNormalConvention);
        var a = Convert(source, Skin(size).Add(MapType.Normal, "face", dx), new ConversionOptions { Resolution = n, Tiles = [VamTileTable.Default["face"]] });
        var b = Convert(source, Skin(size).Add(MapType.Normal, "face", gl),
            new ConversionOptions { Resolution = n, Tiles = [VamTileTable.Default["face"]], SourceNormalConvention = NormalConvention.OpenGL });
        var sa = NormalSlopes.Decode(a["face"].Layers[MapType.Normal]);
        var sb = NormalSlopes.Decode(b["face"].Layers[MapType.Normal]);
        for (var i = 0; i < n * n; i++)
        {
            Assert.Equal(sa[0][i], sb[0][i], 2);
            Assert.Equal(sa[1][i], sb[1][i], 2);
        }
    }

    // ---- the convert job ----

    internal static List<string> WriteSkinWithOthers(string folder, NormalConvention convention = NormalDefaults.VaM)
    {
        var files = SyntheticSkinLibrary.WriteSkin(folder).ToList();
        foreach (var (name, k) in new[] { ("FACE", 0), ("TORSO", 1), ("LIMBS", 2) })
        {
            var normal = Path.Combine(folder, $"skin_{name}_N.png");
            ImageIO.SavePng(NormalChecks.FromHeight(64, Height, 0.05 * (k + 1), convention), normal, 16);
            var spec = Path.Combine(folder, $"skin_{name}_S.png");
            ImageIO.SavePng(NormalChecks.Grey(64, (u, v) => 0.3 + 0.1 * k), spec, 8);
            files.Add(normal);
            files.Add(spec);
        }
        var bump = Path.Combine(folder, "skin_FACE_Bump.png");
        ImageIO.SavePng(NormalChecks.Grey(64, Height), bump, 8);
        files.Add(bump);
        return files;
    }

    private JobFile Job(SyntheticSkinLibrary library, IReadOnlyList<string> files, string output, Action<JsonObject>? edit = null)
    {
        var job = new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. files],
            Output = output,
            Parameters = new JsonObject
            {
                ["route"] = "v4",
                ["maps"] = "face,torso,limbs,face,face,torso,torso,limbs,limbs,face",
                ["types"] = "diffuse,diffuse,diffuse,normal,specular,normal,specular,normal,specular,bump",
                ["daz"] = library.Root,
                ["resolution"] = 64,
            },
        };
        edit?.Invoke(job.Parameters);
        return job;
    }

    [Fact]
    public void Convert_job_writes_every_map_type_per_tile_and_the_same_job_gives_the_same_bytes()
    {
        var library = TurnedLibrary();
        var files = WriteSkinWithOthers(_temp.File("skin"));
        var a = JobRunner.Run(Job(library, files, _temp.File("out-a"), p => p["cache"] = "cache"), _temp.Path);
        var b = JobRunner.Run(Job(library, files, _temp.File("out-b")), _temp.Path);

        foreach (var tile in new[] { "face", "torso", "limbs" })
        {
            foreach (var suffix in new[] { "D", "N", "S" })
                Assert.Single(a.Files, f => Path.GetFileName(f.Path).StartsWith($"converted_{tile}_{suffix}_", StringComparison.Ordinal));
        }
        Assert.Single(a.Files, f => Path.GetFileName(f.Path).StartsWith("converted_review_N_", StringComparison.Ordinal));
        Assert.Equal(a.Files.Where(f => !f.Path.EndsWith(".json")).Select(f => Path.GetFileName(f.Path)),
            b.Files.Where(f => !f.Path.EndsWith(".json")).Select(f => Path.GetFileName(f.Path)));

        var report = File.ReadAllText(a.Files.Single(f => f.Path.EndsWith(".txt")).Path);
        Assert.Contains("source maps (normal):", report);
        Assert.Contains("source maps (bump):", report);
        Assert.Contains("skin_TORSO_S.png", report);
        Assert.Contains("combined", report);
        Assert.Contains("torso: normal frames: 100.00 % of texels turned", report);
        Assert.Contains("limbs: normal frames: 0.00 % of texels turned more than 10°, 100.00 % mirrored", report);
        // No normalConvention in the job: read from the maps (written green = -V, VaM's).
        Assert.Contains("normal maps: convention detected as DirectX (green = -V)", report);
        Assert.Contains("convention check:", report);
        var normal = ImageIO.Load(a.Files.Single(f => Path.GetFileName(f.Path).StartsWith("converted_torso_N_", StringComparison.Ordinal)).Path).Image;
        Assert.Equal(3, normal.Channels);
        var spec = ImageIO.Load(a.Files.Single(f => Path.GetFileName(f.Path).StartsWith("converted_torso_S_", StringComparison.Ordinal)).Path).Image;
        Assert.Equal(1, spec.Channels);
        Assert.InRange(spec[0][32 * 64 + 32], 0.39f, 0.41f);
    }

    /// <summary>A relief that is not a sum of a function of u and one of v, so its slopes have a curl when misread.</summary>
    private static double Relief(double u, double v) =>
        0.3 * Math.Sin(2 * Math.PI * (3.1 * u + 1.7 * v)) * Math.Cos(2 * Math.PI * (1.3 * u - 2.9 * v)) + 0.1 * Math.Sin(2 * Math.PI * 7.3 * u * v);

    [Theory]
    [InlineData(NormalConvention.OpenGL, false)]
    [InlineData(NormalConvention.DirectX, false)]
    [InlineData(NormalConvention.OpenGL, true)]
    [InlineData(NormalConvention.DirectX, true)]
    public void The_source_normal_convention_is_read_from_the_maps(NormalConvention convention, bool eightBit)
    {
        var map = NormalChecks.FromHeight(256, Relief, 0.02, convention);
        // Half the image a flat gutter and a seam-like jump, as a real map has: they must not decide.
        for (var y = 0; y < 256; y++)
        {
            for (var x = 200; x < 256; x++)
            {
                var i = y * 256 + x;
                (map[0][i], map[1][i], map[2][i]) = x < 228 ? (0.5f, 0.5f, 1f) : (map[0][(y * 7 % 256) * 256 + x - 100], map[1][(y * 7 % 256) * 256 + x - 100], map[2][(y * 7 % 256) * 256 + x - 100]);
            }
        }
        if (eightBit)
        {
            for (var c = 0; c < 3; c++)
            {
                for (var i = 0; i < map[c].Length; i++)
                    map[c][i] = MathF.Round(map[c][i] * 255) / 255;
            }
        }
        var vote = NormalConventionDetector.Detect([map, null]);
        Assert.Equal(convention, vote.Convention);
        Assert.Equal(convention, vote.VoteConvention);
        Assert.Equal(convention, vote.EnergyConvention);
        Assert.True(vote.Share > 0.9, vote.ToString());
        // The gutter and the jumbled strip bring the ratio down to about 3 (over 10⁴ on a clean map).
        Assert.True(vote.EnergyRatio > 2, vote.ToString());
        Assert.Null(vote.Doubt);

        // Per map and pooled: a flat second map adds nothing and changes nothing.
        var flat = new PlanarImage(64, 64, 3);
        Array.Fill(flat[0], 0.5f);
        Array.Fill(flat[1], 0.5f);
        Array.Fill(flat[2], 1f);
        var each = NormalConventionDetector.DetectEach([("face", map), ("torso", flat), ("limbs", null)]);
        Assert.Equal(["face", "torso"], each.Maps.Select(m => m.Name));
        Assert.Null(each.Maps[1].Vote.Convention);
        Assert.Equal(convention, each.Pooled.Convention);
        Assert.Equal(vote.Votes, each.Pooled.Votes);
    }

    [Fact]
    public void The_vote_and_the_curl_energy_ratio_must_agree()
    {
        // Votes clearly for OpenGL, energy clearly for DirectX: no answer, and the report says why.
        var split = new NormalConventionVote(5000, 100, CurlOpenGL: 10, CurlDirectX: 1, DivergenceOpenGL: 10, DivergenceDirectX: 10);
        Assert.Equal(NormalConvention.OpenGL, split.VoteConvention);
        Assert.Equal(NormalConvention.DirectX, split.EnergyConvention);
        Assert.Null(split.Convention);
        Assert.Equal("the vote and the curl-energy ratio disagree", split.Doubt);
        // A clear vote with an energy ratio near 1 (1.2x) is weak.
        var weak = new NormalConventionVote(5000, 100, CurlOpenGL: 1, CurlDirectX: 1.2, DivergenceOpenGL: 10, DivergenceDirectX: 10);
        Assert.Null(weak.Convention);
        Assert.Equal("the curl-energy ratio is weak", weak.Doubt);
        var agree = new NormalConventionVote(5000, 100, CurlOpenGL: 1, CurlDirectX: 2, DivergenceOpenGL: 10, DivergenceDirectX: 10);
        Assert.Equal(NormalConvention.OpenGL, agree.Convention);
        Assert.Equal("both measures are weak", new NormalConventionVote(10, 10).Doubt);
    }

    [Fact]
    public void A_map_that_cannot_tell_its_convention_gives_no_answer()
    {
        var flat = new PlanarImage(128, 128, 3);
        Array.Fill(flat[0], 0.5f);
        Array.Fill(flat[1], 0.5f);
        Array.Fill(flat[2], 1f);
        Assert.Null(NormalConventionDetector.Detect([flat]).Convention);
        // A sum of a function of u and one of v has no curl either way.
        var separable = NormalChecks.FromHeight(128, (u, v) => Math.Sin(9 * u) + Math.Cos(7 * v), 0.02);
        var vote = NormalConventionDetector.Detect([separable]);
        Assert.Null(vote.Convention);
        Assert.NotNull(vote.Doubt);
    }

    [Fact]
    public void Convert_job_reads_an_opengl_source_by_itself_and_an_explicit_convention_wins()
    {
        var library = TurnedLibrary();
        var files = WriteSkinWithOthers(_temp.File("skin"), NormalConvention.OpenGL);
        var auto = JobRunner.Run(Job(library, files, _temp.File("out-auto")), _temp.Path);
        var report = File.ReadAllText(auto.Files.Single(f => f.Path.EndsWith(".txt")).Path);
        Assert.Contains("normal maps: convention detected as OpenGL (green = +V)", report);
        var forced = JobRunner.Run(Job(library, files, _temp.File("out-forced"), p => p["normalConvention"] = "opengl"), _temp.Path);
        var a = ImageIO.Load(auto.Files.Single(f => Path.GetFileName(f.Path).StartsWith("converted_torso_N_", StringComparison.Ordinal)).Path).Image;
        var b = ImageIO.Load(forced.Files.Single(f => Path.GetFileName(f.Path).StartsWith("converted_torso_N_", StringComparison.Ordinal)).Path).Image;
        Assert.Equal(a[1], b[1]);
        Assert.DoesNotContain("detected", File.ReadAllText(forced.Files.Single(f => f.Path.EndsWith(".txt")).Path));
    }

    [Theory]
    [InlineData("types", "diffuse,diffuse,diffuse", "\"types\" names 3")]
    [InlineData("types", "diffuse,diffuse,diffuse,normal,specular,normal,specular,normal,shiny,bump", "unknown map type")]
    [InlineData("types", "diffuse,diffuse,diffuse,normal,specular,normal,specular,normal,1,bump", "unknown map type")]
    [InlineData("types", "diffuse,diffuse,normal,normal,specular,normal,specular,normal,specular,bump", "twice")]
    [InlineData("types", "diffuse,diffuse,diffuse,normal,specular,normal,gloss,normal,specular,bump", "specular map is given for face, limbs but not for torso")]
    [InlineData("bumpStrength", "0", "bumpStrength")]
    [InlineData("bumpStrength", "1000", "bumpStrength")]
    [InlineData("normalConvention", "vulkan", "opengl or directx")]
    [InlineData("outputNormalConvention", "", "opengl or directx")]
    [InlineData("rotateNormals", "maybe", "true or false")]
    public void Convert_job_validates_map_types_and_normal_parameters(string name, string value, string message)
    {
        var library = TurnedLibrary();
        var files = WriteSkinWithOthers(_temp.File("skin"));
        var e = Assert.Throws<JobException>(() => JobRunner.Run(Job(library, files, _temp.File("out"), p => p[name] = value), _temp.Path));
        Assert.Contains(message, e.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(_temp.File("out")) && Directory.EnumerateFiles(_temp.File("out")).Any());
    }

    [Fact]
    public void Convert_job_leaves_out_a_map_without_a_diffuse_even_with_its_normal_map()
    {
        // T11-10: the limbs have normal, bump and specular maps but no diffuse: the limbs tile isn't
        // converted (before, the whole job was refused); face and torso convert with all their types.
        var library = TurnedLibrary();
        var files = WriteSkinWithOthers(_temp.File("skin"));
        var result = JobRunner.Run(Job(library, files, _temp.File("out"), p =>
            p["types"] = "diffuse,diffuse,normal,normal,specular,normal,specular,bump,specular,bump"), _temp.Path);

        var names = result.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.DoesNotContain(names, n => n.StartsWith("converted_limbs_", StringComparison.Ordinal));
        foreach (var part in new[] { "face_D", "face_N", "face_S", "torso_D", "torso_N", "torso_S" })
            Assert.Contains(names, n => n.StartsWith($"converted_{part}_", StringComparison.Ordinal));
        Assert.Contains("limbs: not converted", File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".txt")).Path));
    }
}

/// <summary>vmtex convert with a skin that has normal, bump, specular and (partial) gloss maps.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class ConvertOtherMapsCliTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static (int Code, string Out, string Error) RunMain(params string[] args)
    {
        var (oldOut, oldError) = (Console.Out, Console.Error);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        try
        {
            return (Program.Main(args), output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
    }

    [Fact]
    public void Convert_takes_every_map_type_from_the_assignment_and_leaves_out_an_incomplete_gloss_set()
    {
        var library = new SyntheticSkinLibrary(_temp.File("daz"), torsoSourceTurns: 1);
        OtherMapTypesTests.WriteSkinWithOthers(_temp.File("skin"));
        ImageIO.SavePng(NormalChecks.Grey(64, (u, v) => 0.5), _temp.File(Path.Combine("skin", "skin_FACE_Gloss.png")), 8);

        var run = RunMain("convert", _temp.File("skin"), "--route", "v4", "--daz", library.Root, "--out", _temp.File("out"), "--res", "64",
            "--bump-strength", "0.5", "--normal-convention", "opengl", "--save", _temp.File("job.json"), "--confirm");
        Assert.True(run.Code == 0, run.Out + run.Error);
        Assert.Contains("no gloss map for torso, limbs", run.Out);
        Assert.DoesNotContain("only the diffuse maps", run.Out);
        Assert.Matches(@"skin_TORSO\w*_N_[0-9a-f]{6}\.png", run.Out);
        Assert.Matches(@"skin_LIMBS\w*_S_[0-9a-f]{6}\.png", run.Out);
        Assert.DoesNotContain("_G_", run.Out);

        var job = JobFile.Load(_temp.File("job.json"));
        var p = new JobParameters(job.Parameters);
        Assert.Equal("face,torso,limbs,face,torso,limbs,face,face,torso,limbs", p.GetString("maps", null));
        Assert.Equal("diffuse,diffuse,diffuse,normal,normal,normal,bump,specular,specular,specular", p.GetString("types", null));
        Assert.Equal(0.5, p.GetDouble("bumpStrength", 0));
        Assert.Equal(10, job.Inputs.Count);
    }
}
