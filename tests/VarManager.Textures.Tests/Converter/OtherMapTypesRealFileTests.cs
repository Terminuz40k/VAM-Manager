using System.Globalization;
using System.Text.Json.Nodes;
using VarManager.Textures.Converter;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-6 on the user's own files in samples/ (git-ignored; skipped without them). No real normal,
/// bump or specular skin maps are among the samples, so the normal checks use two kinds of map:
/// <list type="bullet">
/// <item>An <b>analytic relief</b>: a smooth height field defined on the 3D surface (a sum of three
/// waves, about 6 cm long, 1.2 mm high), written as a correct tangent-space normal map into the
/// route's source layout (exact 3D frames per source triangle, grafts included) and, as the
/// reference, straight into VaM's layout. A correct conversion of the first must give the second:
/// no lighting flips anywhere, at graft borders, source seams or tile seams. The same field as a
/// bump map tests the bump path against the same reference.</item>
/// <item>The <b>real diffuse</b>: its luminance as a bump map, and as a normal map made from it in
/// the source layout. The bump normals must sit on the diffuse's own features (cross-correlation
/// peak at offset 0), and the turned normal map must agree in direction with the bump normals.</item>
/// </list>
/// Numbers only; asserts never depend on file names. Review sheets with VM_REVIEW set.
/// </summary>
[Collection(LargeImages.Name)]
public class OtherMapTypesRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<OtherMapTypesRealFileTests>>
{
    private const int Resolution = 2048;

    private static string CacheFolder => Path.Combine(Path.GetTempPath(), "vmtex-test-cache", "T11-6");

    // ---- the analytic relief: h(P) in mm for P in cm ----

    private static readonly (double X, double Y, double Z, double Phase)[] Waves = [(0.9, 0.3, 0.4, 0.3), (-0.2, 0.8, 0.5, 1.1), (0.4, -0.5, 0.9, 2.0)];

    private const double AmplitudeMm = 1.2;

    /// <summary>The bump range: a 0 → 1 step of the height image is this many mm.</summary>
    private const double RangeMm = 2 * AmplitudeMm * 3;

    private static double FieldHeight(double x, double y, double z) =>
        Waves.Sum(w => AmplitudeMm * Math.Sin(w.X * x + w.Y * y + w.Z * z + w.Phase));

    /// <summary>The gradient of the relief in mm per mm.</summary>
    private static (double X, double Y, double Z) FieldGradient(double x, double y, double z)
    {
        double gx = 0, gy = 0, gz = 0;
        foreach (var w in Waves)
        {
            var c = AmplitudeMm * Math.Cos(w.X * x + w.Y * y + w.Z * z + w.Phase) / 10;
            gx += c * w.X;
            gy += c * w.Y;
            gz += c * w.Z;
        }
        return (gx, gy, gz);
    }

    /// <summary>
    /// A renderer's tangent frame of one triangle: T along +U (made perpendicular to the face normal
    /// N), B = ±N × T with the sign of the layout's handedness, so B lies near +V. 9 values: T, B, N.
    /// </summary>
    private static bool Frame(ReadOnlySpan<double> p, ReadOnlySpan<double> uv, Span<double> tbn)
    {
        double e1x = p[3] - p[0], e1y = p[4] - p[1], e1z = p[5] - p[2];
        double e2x = p[6] - p[0], e2y = p[7] - p[1], e2z = p[8] - p[2];
        double du1 = uv[2] - uv[0], dv1 = uv[3] - uv[1], du2 = uv[4] - uv[0], dv2 = uv[5] - uv[1];
        var det = du1 * dv2 - du2 * dv1;
        if (Math.Abs(det) < 1e-14)
            return false;
        double tux = (e1x * dv2 - e2x * dv1) / det, tuy = (e1y * dv2 - e2y * dv1) / det, tuz = (e1z * dv2 - e2z * dv1) / det;
        double tvx = (e2x * du1 - e1x * du2) / det, tvy = (e2y * du1 - e1y * du2) / det, tvz = (e2z * du1 - e1z * du2) / det;
        double nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x;
        var nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (nl < 1e-20)
            return false;
        (nx, ny, nz) = (nx / nl, ny / nl, nz / nl);
        var d = tux * nx + tuy * ny + tuz * nz;
        double tx = tux - d * nx, ty = tuy - d * ny, tz = tuz - d * nz;
        var tl = Math.Sqrt(tx * tx + ty * ty + tz * tz);
        if (tl < 1e-20)
            return false;
        (tx, ty, tz) = (tx / tl, ty / tl, tz / tl);
        double cx = tuy * tvz - tuz * tvy, cy = tuz * tvx - tux * tvz, cz = tux * tvy - tuy * tvx;
        var sign = cx * nx + cy * ny + cz * nz < 0 ? -1.0 : 1.0;
        double bx = sign * (ny * tz - nz * ty), by = sign * (nz * tx - nx * tz), bz = sign * (nx * ty - ny * tx);
        tbn[0] = tx; tbn[1] = ty; tbn[2] = tz;
        tbn[3] = bx; tbn[4] = by; tbn[5] = bz;
        tbn[6] = nx; tbn[7] = ny; tbn[8] = nz;
        return true;
    }

    /// <summary>
    /// The relief written into a hop A route's source layout, one image per source map: the normal
    /// map (exact frames per source triangle, figure and grafts) and the height map (0..1 over
    /// <see cref="RangeMm"/>). Texels no triangle covers stay flat; the converter pads them.
    /// </summary>
    private static (Dictionary<string, PlanarImage> Normals, Dictionary<string, PlanarImage> Heights) SourceRelief(HopASource source, SourceIslands islands, int size)
    {
        var slopes = islands.Maps.Select(_ => new PlanarImage(size, size, 2)).ToArray();
        var heights = islands.Maps.Select(_ => new PlanarImage(size, size, 1)).ToArray();
        var covered = islands.Maps.Select(_ => new bool[size * size]).ToArray();
        var tiles = source.Tiles;
        var figure = source.Figure;
        var hidden = new bool[figure.PolygonCount];
        foreach (var graft in source.Grafts)
        {
            foreach (var poly in graft.Geometry.Graft!.HiddenPolygons)
                hidden[poly] = true;
        }

        void Draw(VarManager.Textures.Daz.DsfGeometry geometry, VarManager.Textures.Daz.DsfUvSet set, Func<int, string?> mapOfGroup, Func<int, bool> skip, bool bleed)
        {
            var corners = set.CornerUvIndices(geometry);
            var triangles = geometry.Triangulate();
            Span<double> p = stackalloc double[9];
            Span<double> uv = stackalloc double[6];
            Span<double> tbn = stackalloc double[9];
            for (var t = 0; t < triangles.Count; t++)
            {
                var poly = triangles.Polygon[t];
                if (skip(poly) || mapOfGroup(geometry.MaterialGroup[poly]) is not { } name)
                    continue;
                var m = islands.IndexOf(name);
                for (var k = 0; k < 3; k++)
                {
                    var c = triangles.Corners[3 * t + k];
                    var vertex = geometry.CornerVertices[c];
                    p[3 * k] = geometry.Positions[3 * vertex];
                    p[3 * k + 1] = geometry.Positions[3 * vertex + 1];
                    p[3 * k + 2] = geometry.Positions[3 * vertex + 2];
                    uv[2 * k] = set.U(corners[c]);
                    uv[2 * k + 1] = set.V(corners[c]);
                }
                if (!Frame(p, uv, tbn))
                    continue;
                var (tu, tv) = islands.TileOffset(m);
                double[] pos = p.ToArray(), frame = tbn.ToArray();
                var image = slopes[m];
                var height = heights[m][0];
                var drawn = covered[m];
                // The bleed pass draws each triangle grown by about 3 texels about its centroid,
                // the relief extended over its plane, as a painted skin's paint runs past a seam.
                var grow = 1.0;
                if (bleed)
                {
                    var area = Math.Abs((uv[2] - uv[0]) * (uv[5] - uv[1]) - (uv[4] - uv[0]) * (uv[3] - uv[1])) / 2;
                    var perimeter = Math.Sqrt(Math.Pow(uv[2] - uv[0], 2) + Math.Pow(uv[3] - uv[1], 2)) + Math.Sqrt(Math.Pow(uv[4] - uv[2], 2) + Math.Pow(uv[5] - uv[3], 2))
                        + Math.Sqrt(Math.Pow(uv[0] - uv[4], 2) + Math.Pow(uv[1] - uv[5], 2));
                    if (!(area > 0))
                        continue;
                    grow = Math.Min(50, 1 + 3.0 / size / (2 * area / perimeter));
                }
                double gu = (uv[0] + uv[2] + uv[4]) / 3 - tu, gv = (uv[1] + uv[3] + uv[5]) / 3 - tv;
                var cornerUv = uv.ToArray();
                double U(int k) => gu + grow * (cornerUv[2 * k] - tu - gu);
                double V(int k) => gv + grow * (cornerUv[2 * k + 1] - tv - gv);
                var share = (1 - grow) / 3;
                TriangleRaster.Rasterize(U(0), V(0), U(1), V(1), U(2), V(2), size, size, (x, y, g0, g1, g2) =>
                {
                    double w0 = share + grow * g0, w1 = share + grow * g1, w2 = share + grow * g2;
                    double px = w0 * pos[0] + w1 * pos[3] + w2 * pos[6];
                    double py = w0 * pos[1] + w1 * pos[4] + w2 * pos[7];
                    double pz = w0 * pos[2] + w1 * pos[5] + w2 * pos[8];
                    var g = FieldGradient(px, py, pz);
                    var i = y * size + x;
                    image[0][i] = (float)(g.X * frame[0] + g.Y * frame[1] + g.Z * frame[2]);
                    image[1][i] = (float)(g.X * frame[3] + g.Y * frame[4] + g.Z * frame[5]);
                    height[i] = (float)(FieldHeight(px, py, pz) / RangeMm + 0.5);
                    drawn[i] = true;
                });
            }
        }

        foreach (var bleed in new[] { true, false })
        {
            Draw(figure, source.SourceUvSet, g => tiles.MapForFigureGroup(figure.MaterialGroups[g]), poly => hidden[poly], bleed);
            foreach (var graft in source.Grafts)
            {
                var geometry = graft.Geometry;
                Draw(geometry, graft.UvSet, g => tiles.MapForGraftGroup(geometry.MaterialGroups[g]), _ => false, bleed);
            }
        }
        var normals = new Dictionary<string, PlanarImage>(StringComparer.OrdinalIgnoreCase);
        var heightMaps = new Dictionary<string, PlanarImage>(StringComparer.OrdinalIgnoreCase);
        for (var m = 0; m < islands.Maps.Count; m++)
        {
            // A painted skin paints a little past its islands' edges, and the converter keeps a
            // one-texel ring there (SPEC 15.8 as built); fill everything undrawn from the islands.
            PushPull.Fill(slopes[m], covered[m]);
            PushPull.Fill(heights[m], covered[m]);
            normals[islands.Maps[m]] = NormalSlopes.Encode(slopes[m]);
            heightMaps[islands.Maps[m]] = heights[m];
        }
        return (normals, heightMaps);
    }

    /// <summary>The target tile's frames per triangle (T, B, N; 9 values each) and the relief's exact slopes in VaM's layout.</summary>
    private static (double[] Frames, PlanarImage Slopes) TargetRelief(UvTileMaps tm)
    {
        var frames = new double[9 * tm.TriangleCount];
        Span<double> p = stackalloc double[9];
        Span<double> uv = stackalloc double[6];
        for (var t = 0; t < tm.TriangleCount; t++)
        {
            for (var k = 0; k < 9; k++)
                p[k] = tm.TrianglePositions[9 * t + k];
            for (var k = 0; k < 6; k++)
                uv[k] = tm.TriangleUv[6 * t + k];
            Frame(p, uv, frames.AsSpan(9 * t, 9));
        }
        var positions = tm.PositionMap();
        var n = tm.Resolution;
        var slopes = new PlanarImage(n, n, 2);
        Parallel.For(0, n, y =>
        {
            for (int i = y * n, end = i + n; i < end; i++)
            {
                var t = tm.Triangle[i];
                if (t < 0)
                    continue;
                var g = FieldGradient(positions[0][i], positions[1][i], positions[2][i]);
                var f = 9 * t;
                slopes[0][i] = (float)(g.X * frames[f] + g.Y * frames[f + 1] + g.Z * frames[f + 2]);
                slopes[1][i] = (float)(g.X * frames[f + 3] + g.Y * frames[f + 4] + g.Z * frames[f + 5]);
            }
        });
        return (frames, slopes);
    }

    /// <summary>The world-space normal a tangent-space normal (as slopes) stands for at texel i.</summary>
    private static (double X, double Y, double Z) World(PlanarImage slopes, double[] frames, UvTileMaps tm, int i)
    {
        var (x, y, z) = NormalSlopes.ToVector(slopes[0][i], slopes[1][i]);
        var f = 9 * tm.Triangle[i];
        return (x * frames[f] + y * frames[f + 3] + z * frames[f + 6],
            x * frames[f + 1] + y * frames[f + 4] + z * frames[f + 7],
            x * frames[f + 2] + y * frames[f + 5] + z * frames[f + 8]);
    }

    private static double Angle((double X, double Y, double Z) a, (double X, double Y, double Z) b)
    {
        double cx = a.Y * b.Z - a.Z * b.Y, cy = a.Z * b.X - a.X * b.Z, cz = a.X * b.Y - a.Y * b.X;
        return Math.Atan2(Math.Sqrt(cx * cx + cy * cy + cz * cz), a.X * b.X + a.Y * b.Y + a.Z * b.Z) * 180 / Math.PI;
    }

    private sealed record Stats(int Count, double Mean, double P99, double Max, int Over10, int Over30)
    {
        public static Stats Of(List<double> values)
        {
            if (values.Count == 0)
                return new Stats(0, 0, 0, 0, 0, 0);
            var sorted = values.Order().ToArray();
            return new Stats(sorted.Length, sorted.Average(), sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(0.99 * sorted.Length) - 1)], sorted[^1],
                sorted.Count(v => v > 10), sorted.Count(v => v > 30));
        }

        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"n {Count}, mean {Mean:0.00}°, p99 {P99:0.00}°, max {Max:0.0}°, over 10°: {Over10}, over 30°: {Over30}");
    }

    /// <summary>One converted tile of a route: its sampling maps and the normal slopes of each variant.</summary>
    private sealed class TileResult(string name, UvTileMaps tm, double[] frames, sbyte[] map, sbyte[] graft, TileCorrespondence c)
    {
        public string Name => name;
        public UvTileMaps Maps => tm;
        public double[] Frames => frames;
        public sbyte[] Map => map;
        public sbyte[] Graft => graft;
        public TileCorrespondence Correspondence => c;
        public Dictionary<string, PlanarImage> Slopes { get; } = [];

        /// <summary>
        /// Target texels that read a source texel where the source layout overlaps itself (two
        /// triangles on one texel, grown by the bicubic's reach): the analytic relief, a function of
        /// 3D position, can't be painted there as one image, so no converted map can match it.
        /// </summary>
        public bool[] Overlap { get; set; } = [];
    }

    private static readonly string[] Variants = ["turned", "control", "bump", "reference"];

    /// <summary>
    /// SPEC 15.7 acceptance on the G3 kit (5 grafts) and V4 routes: the analytic relief converted as
    /// a normal map (turned), the same without turning (control), and as a bump map, against the
    /// relief written straight into VaM's layout. Per texel, across graft borders and source seams
    /// inside a tile (neighbouring texels), and across tile and island seams (the seam table).
    /// </summary>
    [SamplesTheory]
    [InlineData("g3", "Genesis3female")]
    [InlineData("v4", "Victoria4")]
    public void Converted_normal_maps_have_no_lighting_flips_at_grafts_source_seams_or_tile_seams(string route, string sample)
    {
        var results = ConvertRelief(route, sample);
        var source = ConvertRealFileTests.Source(route);
        var seams = new SeamTableCache(CacheFolder).GetOrBuild(source.Target, VamTileTable.Default, Resolution);

        foreach (var tile in results)
        {
            var tm = tile.Maps;
            var n = Resolution;
            // T11-6a: the correspondence's solved derivative agrees with one-texel differences
            // wherever both neighbours lie in the texel's own (figure) triangle.
            var jErrors = SolvedDerivativeErrors(tile.Correspondence, tm);
            var jLine = string.Create(CultureInfo.InvariantCulture, $"{route} {tile.Name}: solved derivative vs one-texel differences inside a triangle, {jErrors.Count} texels, max {jErrors.DefaultIfEmpty().Max():0.0000} source UV per target UV");
            output.WriteLine(jLine);
            Assert.True(jErrors.Count > 100_000 && jErrors.Max() < 0.01, jLine);
            var edge = TriangleRaster.Dilate(tile.Map.Select(m => m < 0).ToArray(), n, n, 2);
            // Per texel against the reference, away from island edges and from texels that read
            // where the source layout overlaps itself (no image can hold the relief there, see
            // TileResult.Overlap; the same texels are left out for every variant).
            output.WriteLine($"{route} {tile.Name}: {tile.Overlap.Count(o => o)} texels read overlapping source UVs and are left out");
            foreach (var variant in Variants.Take(3))
            {
                var all = new List<double>();
                var onGraft = new List<double>();
                var s = tile.Slopes[variant];
                var r = tile.Slopes["reference"];
                for (var i = 0; i < n * n; i++)
                {
                    if (tile.Map[i] < 0 || edge[i] || tile.Overlap[i])
                        continue;
                    var a = NormalSlopes.AngleDegrees(s[0][i], s[1][i], r[0][i], r[1][i]);
                    all.Add(a);
                    if (tile.Graft[i] >= 0)
                        onGraft.Add(a);
                }
                output.WriteLine($"{route} {tile.Name} {variant,-8} vs reference, all texels: {Stats.Of(all)}; graft texels: {Stats.Of(onGraft)}");
                if (variant != "control")
                {
                    var st = Stats.Of(all);
                    Assert.True(st.Mean < 0.5, $"{route} {tile.Name} {variant}: {st}");
                    Assert.True(st.P99 < 3, $"{route} {tile.Name} {variant}: {st}");
                    // Sparkles: texels more than 30° off would show as single bright or dark specks.
                    // At most 5 per tile (T11-6a; measured 0 on every tile for both paths. Before the
                    // bump path measured the relief on the source surface, up to 12 on the G3 face
                    // tile, in small clusters where the correspondence's derivative folds).
                    Assert.True(st.Over30 <= 5, $"{route} {tile.Name} {variant}: {st}");
                }
            }

            // Neighbouring texels of one target island across a graft border or a source seam.
            var pairs = BorderPairs(tile);
            foreach (var (kind, all) in pairs)
            {
                var list = all.Where(pair => !tile.Overlap[pair.A] && !tile.Overlap[pair.B]).ToList();
                var line = $"{route} {tile.Name} {kind} ({list.Count} texel pairs): change across the pair beyond the relief's own change (|angle - reference angle|)";
                var byVariant = new Dictionary<string, Stats>();
                var r = tile.Slopes["reference"];
                var referenceAngles = list.Select(pair => Angle(World(r, tile.Frames, tm, pair.A), World(r, tile.Frames, tm, pair.B))).ToList();
                line += $"\n    reference's own change {Stats.Of(referenceAngles)}";
                var texels = list.SelectMany(pair => new[] { pair.A, pair.B }).Distinct().ToList();
                var atBorder = new Dictionary<string, Stats>();
                foreach (var variant in Variants.Take(3))
                {
                    var s = tile.Slopes[variant];
                    byVariant[variant] = Stats.Of(list.Select((pair, k) =>
                        Math.Abs(Angle(World(s, tile.Frames, tm, pair.A), World(s, tile.Frames, tm, pair.B)) - referenceAngles[k])).ToList());
                    atBorder[variant] = Stats.Of(texels.Select(i => NormalSlopes.AngleDegrees(s[0][i], s[1][i], r[0][i], r[1][i])).ToList());
                    line += $"\n    {variant,-9} {byVariant[variant]}; the border texels' own error: {atBorder[variant]}";
                }
                output.WriteLine(line);
                if (list.Count == 0)
                    continue;
                // No flips: across the border a converted normal map changes as the relief itself
                // does, and the texels on the border are about as right as the rest. Both paths are
                // held to the same limits, and must beat the unturned control's tail. Limbs seams
                // run around fingers and toes, where a texel spans most of a triangle and the
                // relief turns tens of degrees per texel, so the p99 limit follows the control there.
                var plain = byVariant["control"];
                var controlBorder = atBorder["control"];
                foreach (var variant in new[] { "turned", "bump" })
                {
                    Assert.True(byVariant[variant].Mean < 1.5, $"{route} {tile.Name} {kind} {variant}: {byVariant[variant]}");
                    Assert.True(byVariant[variant].P99 < Math.Max(10, 0.75 * plain.P99), $"{route} {tile.Name} {kind} {variant}: {byVariant[variant]} (control {plain})");
                    Assert.True(byVariant[variant].Over30 <= Math.Max(2, list.Count / 500), $"{route} {tile.Name} {kind} {variant}: {byVariant[variant]}");
                    // The bump path's mean on border texels may be a little higher: where the source
                    // layout is sheared on the surface (V4's face seam), its damped solve flattens
                    // the relief across the collapsed direction, a bias of a few degrees, never a
                    // speck (the p99, over-10° and over-30° limits are the same for both paths).
                    var meanLimit = variant == "turned" ? 2 : 3;
                    Assert.True(atBorder[variant].Mean < meanLimit && atBorder[variant].Over10 <= Math.Max(2, Math.Min(texels.Count / 25, controlBorder.Over10 / 4 + texels.Count / 100)),
                        $"{route} {tile.Name} {kind} {variant} border texels: {atBorder[variant]} (control {controlBorder})");
                    Assert.True(atBorder[variant].Over30 <= Math.Max(2, texels.Count / 500), $"{route} {tile.Name} {kind} {variant} border texels: {atBorder[variant]}");
                }
            }
        }

        // Across seams: the seam table's sample pairs, each side in its own tile and island.
        var byName = results.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        var seamAngles = Variants.ToDictionary(v => v, _ => new List<double>());
        var crossTile = Variants.ToDictionary(v => v, _ => new List<double>());
        var referenceSeam = new List<double>();
        for (var k = 0; k < seams.SampleCount; k++)
        {
            if (!byName.TryGetValue(seams.TileNames[seams.TileA[k]], out var ta) || !byName.TryGetValue(seams.TileNames[seams.TileB[k]], out var tb))
                continue;
            var ia = SeamTexel(ta, seams.UvA[2 * k], seams.UvA[2 * k + 1], seams.IslandA[k]);
            var ib = SeamTexel(tb, seams.UvB[2 * k], seams.UvB[2 * k + 1], seams.IslandB[k]);
            if (ia < 0 || ib < 0 || ta.Overlap[ia] || tb.Overlap[ib])
                continue;
            var referenceAngle = Angle(World(ta.Slopes["reference"], ta.Frames, ta.Maps, ia), World(tb.Slopes["reference"], tb.Frames, tb.Maps, ib));
            referenceSeam.Add(referenceAngle);
            foreach (var variant in Variants)
            {
                // The change across the seam beyond the relief's own (the reference's is 0 by definition).
                var angle = Math.Abs(Angle(World(ta.Slopes[variant], ta.Frames, ta.Maps, ia), World(tb.Slopes[variant], tb.Frames, tb.Maps, ib)) - referenceAngle);
                seamAngles[variant].Add(angle);
                if (seams.TileA[k] != seams.TileB[k])
                    crossTile[variant].Add(angle);
            }
        }
        output.WriteLine($"{route} seam table: the relief's own change across the sample pairs {Stats.Of(referenceSeam)}");
        foreach (var variant in Variants.Take(3))
            output.WriteLine($"{route} seam table, change beyond the relief's, all seams {variant,-8} {Stats.Of(seamAngles[variant])}\n    tile borders only: {Stats.Of(crossTile[variant])}");
        // As at the limbs' source seams: fingers and toes carry the tail, held against the control's.
        var seamControl = Stats.Of(seamAngles["control"]);
        foreach (var variant in new[] { "turned", "bump" })
        {
            var ours = Stats.Of(seamAngles[variant]);
            Assert.True(ours.Count > 1000, $"{route}: only {ours.Count} seam samples compared");
            Assert.True(ours.Mean < 1.5, $"{route} seams {variant}: {ours}");
            Assert.True(ours.P99 < Math.Max(10, 0.9 * seamControl.P99), $"{route} seams {variant}: {ours} (control {seamControl})");
            Assert.True(ours.Over10 <= Math.Max(2, Math.Min(ours.Count / 40, seamControl.Over10 / 3)), $"{route} seams {variant}: {ours} (control {seamControl})");
            Assert.True(ours.Over30 <= Math.Max(2, ours.Count / 1000), $"{route} seams {variant}: {ours}");
        }
        var control = Stats.Of(seamAngles["control"]);
        output.WriteLine($"{route}: the control (normal map not turned) is what the check catches: {control}");
        if (route == "g3")
            Assert.True(control.Mean > Stats.Of(seamAngles["turned"]).Mean + 2, "the unturned control should show flips at the seams");

        if (Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 })
            WriteReliefSheets(route, results);
    }

    /// <summary>
    /// Per texel whose +u and up neighbours lie in its own target triangle (figure texels only):
    /// the largest difference between the correspondence's solved derivative and the one-texel
    /// differences, in source UV per target UV. With <paramref name="smoothOnly"/>, only texels where
    /// the forward and backward differences agree on both axes (within 0.002): the correspondence is
    /// affine there, so no edge of a triangle the texel can't see (hop B's) runs between them.
    /// </summary>
    private static List<double> SolvedDerivativeErrors(TileCorrespondence c, UvTileMaps tm, bool smoothOnly = false)
    {
        var n = c.Resolution;
        var errors = new List<double>();
        for (var y = 1; y < n - 1; y++)
        {
            for (var x = 1; x < n - 1; x++)
            {
                var i = y * n + x;
                var t = tm.Triangle[i];
                if (t < 0 || c.Map[i] < 0 || c.Map[i + 1] != c.Map[i] || c.Map[i - n] != c.Map[i] || c.Graft[i] >= 0
                    || tm.Triangle[i + 1] != t || tm.Triangle[i - n] != t || !c.TryGetSteps(i, out var ax, out var ay, out var bx, out var by))
                    continue;
                if (smoothOnly && (c.Map[i - 1] != c.Map[i] || c.Map[i + n] != c.Map[i]
                    || n * Math.Max(Math.Max(Math.Abs(c.U[i + 1] - 2 * c.U[i] + c.U[i - 1]), Math.Abs(c.V[i + 1] - 2 * c.V[i] + c.V[i - 1])),
                        Math.Max(Math.Abs(c.U[i - n] - 2 * c.U[i] + c.U[i + n]), Math.Abs(c.V[i - n] - 2 * c.V[i] + c.V[i + n]))) > 0.002))
                    continue;
                errors.Add(n * Math.Max(Math.Max(Math.Abs(ax - (c.U[i + 1] - c.U[i])), Math.Abs(ay - (c.V[i + 1] - c.V[i]))),
                    Math.Max(Math.Abs(bx - (c.U[i - n] - c.U[i])), Math.Abs(by - (c.V[i - n] - c.V[i])))));
            }
        }
        return errors;
    }

    /// <summary>
    /// T11-6a on the two-hop G9 route: the composed derivative (hop B's triangle's times hop A's)
    /// agrees with one-texel differences of the composed correspondence where it is affine. Hop B's
    /// own triangle edges and seams run inside target triangles, where a one-texel difference
    /// straddles them (measured with them: median 0.0002, p99 0.10 on the face), so those texels
    /// are left out (<see cref="SolvedDerivativeErrors"/>).
    /// </summary>
    [SamplesFact]
    public void The_composed_derivative_of_the_g9_route_matches_one_texel_differences()
    {
        var source = ConvertRealFileTests.Source("g9");
        var cache = new CorrespondenceCache(CacheFolder);
        var uvMaps = new UvMapCache(CacheFolder);
        foreach (var tile in VamTileTable.Default.Tiles.Where(t => string.Equals(t.Mesh, VamTile.FigureMesh, StringComparison.OrdinalIgnoreCase)))
        {
            var c = source.Correspondence(tile, Resolution, cache, uvMaps);
            Assert.NotNull(c.Jacobian);
            var errors = SolvedDerivativeErrors(c, uvMaps.GetOrBuild(source.Target, tile, Resolution), smoothOnly: true);
            errors.Sort();
            double median = errors[errors.Count / 2], p99 = errors[(int)(0.99 * errors.Count)];
            var off = errors.Count(e => e > 0.01);
            var line = string.Create(CultureInfo.InvariantCulture, $"g9 {tile.Name}: {errors.Count} texels, median {median:0.0000}, p99 {p99:0.0000}, max {errors[^1]:0.0000} source UV per target UV, {off} over 0.01");
            output.WriteLine(line);
            // A transposed chain rule is off by about 0.1 nearly everywhere; a handful of texels
            // straddle a hop B kink that the second difference doesn't see (a fold symmetric about them).
            Assert.True(errors.Count > 100_000 && p99 < 0.005 && off < errors.Count / 1000, line);
        }
    }

    /// <summary>Source texels of map <paramref name="m"/> covered by two or more triangles, grown by 2 texels (the bicubic's reach).</summary>
    private static bool[] SourceOverlap(SourceIslands islands, int m, int size)
    {
        var count = new int[size * size];
        var triangles = islands.Triangles(m);
        var (tu, tv) = islands.TileOffset(m);
        for (var o = 0; o + 5 < triangles.Length; o += 6)
        {
            TriangleRaster.Rasterize(triangles[o] - tu, triangles[o + 1] - tv, triangles[o + 2] - tu, triangles[o + 3] - tv,
                triangles[o + 4] - tu, triangles[o + 5] - tv, size, size, (x, y, w0, w1, w2) =>
                {
                    // A texel on a shared edge counts once: only interior hits count.
                    if (w0 > 1e-3 && w1 > 1e-3 && w2 > 1e-3)
                        count[y * size + x]++;
                });
        }
        return TriangleRaster.Dilate(count.Select(c => c >= 2).ToArray(), size, size, 2);
    }

    private static bool[] TargetOverlap(TileCorrespondence c, sbyte[] map, SourceIslands islands, bool[][] overlaps)
    {
        var imageOf = MapSampler.ImageIndices(c, islands);
        var result = new bool[map.Length];
        for (var i = 0; i < map.Length; i++)
        {
            if (map[i] < 0)
                continue;
            var k = imageOf[map[i]];
            var (tu, tv) = islands.TileOffset(k);
            var size = (int)Math.Sqrt(overlaps[k].Length);
            var x = (int)Math.Floor((c.U[i] - tu) * size);
            var y = (int)Math.Floor((1 - (c.V[i] - tv)) * size);
            result[i] = x >= 0 && y >= 0 && x < size && y < size && overlaps[k][y * size + x];
        }
        return result;
    }

    /// <summary>Converts the analytic relief and the real diffuse through <paramref name="route"/> at <see cref="Resolution"/>.</summary>
    private List<TileResult> ConvertRelief(string route, string sample)
    {
        var source = ConvertRealFileTests.Source(route);
        var cache = new CorrespondenceCache(CacheFolder);
        var uvMaps = new UvMapCache(CacheFolder);
        var islands = source.Islands(cache);
        var (normals, heights) = SourceRelief(source.HopA!, islands, Resolution);
        var overlaps = Enumerable.Range(0, islands.Maps.Count).Select(m => SourceOverlap(islands, m, Resolution)).ToArray();
        var (diffuse, _) = ConvertRealFileTests.Skin(sample, route);

        var results = new Dictionary<string, TileResult>();
        void Run(string variant, MapType type, Dictionary<string, PlanarImage> images, bool rotate)
        {
            var skin = new SkinMaps();
            foreach (var (map, image) in diffuse)
                skin.Add(MapType.Diffuse, map, image);
            foreach (var (map, image) in images)
                skin.Add(type, map, image);
            var options = new ConversionOptions { Resolution = Resolution, RotateNormals = rotate, BumpStrengthMm = (float)RangeMm };
            SkinConverter.Convert(source, skin, options, tile =>
            {
                if (!results.TryGetValue(tile.Tile.Name, out var r))
                {
                    var tm = uvMaps.GetOrBuild(source.Target, tile.Tile, Resolution);
                    var (frames, reference) = TargetRelief(tm);
                    var c = source.Correspondence(tile.Tile, Resolution, cache, uvMaps);
                    results[tile.Tile.Name] = r = new TileResult(tile.Tile.Name, tm, frames, tile.Map, tile.Graft, c)
                    {
                        Overlap = TargetOverlap(c, tile.Map, islands, overlaps),
                    };
                    r.Slopes["reference"] = reference;
                }
                r.Slopes[variant] = NormalSlopes.Decode(tile.Layers[MapType.Normal]);
                if (tile.Frames is { } f)
                    output.WriteLine($"{route} {tile.Tile.Name} {variant}: {f}");
            }, cache, uvMaps, output.WriteLine);
        }
        Run("turned", MapType.Normal, normals, true);
        Run("control", MapType.Normal, normals, false);
        Run("bump", MapType.Bump, heights, true);
        return results.Values.ToList();
    }

    /// <summary>
    /// Pairs of 4-neighbour texels in one target island that read across a graft border (the
    /// graft differs) or a source seam (same map and graft, but the source UV jumps by more than
    /// 4 texels of a <see cref="Resolution"/> map, or the source map changes).
    /// </summary>
    private static Dictionary<string, List<(int A, int B)>> BorderPairs(TileResult tile)
    {
        var n = Resolution;
        var c = tile.Correspondence;
        var graftBorder = new List<(int, int)>();
        var sourceSeam = new List<(int, int)>();
        const double Jump = 4.0 / Resolution;
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                if (tile.Map[i] < 0)
                    continue;
                foreach (var j in (ReadOnlySpan<int>)[x + 1 < n ? i + 1 : -1, y + 1 < n ? i + n : -1])
                {
                    if (j < 0 || tile.Map[j] < 0 || tile.Maps.Island[i] != tile.Maps.Island[j])
                        continue;
                    if (tile.Graft[i] != tile.Graft[j])
                        graftBorder.Add((i, j));
                    else if (tile.Map[i] != tile.Map[j] || Math.Abs(c.U[i] - c.U[j]) > Jump || Math.Abs(c.V[i] - c.V[j]) > Jump)
                        sourceSeam.Add((i, j));
                }
            }
        }
        return new Dictionary<string, List<(int A, int B)>> { ["graft border"] = graftBorder, ["source seam"] = sourceSeam };
    }

    /// <summary>The mapped texel of island <paramref name="island"/> nearest a seam sample point, or −1.</summary>
    private static int SeamTexel(TileResult tile, float u, float v, int island)
    {
        var n = Resolution;
        var cx = (int)Math.Floor(u * n);
        var cy = (int)Math.Floor((1 - v) * n);
        var best = -1;
        var bestD = double.MaxValue;
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                int x = cx + dx, y = cy + dy;
                if ((uint)x >= (uint)n || (uint)y >= (uint)n)
                    continue;
                var i = y * n + x;
                if (tile.Map[i] < 0 || tile.Maps.Island[i] != island)
                    continue;
                var d = Math.Pow(x + 0.5 - u * n, 2) + Math.Pow(y + 0.5 - (1 - v) * n, 2);
                if (d < bestD)
                {
                    bestD = d;
                    best = i;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// Bump-converted normals sit on the diffuse's features (SPEC 15.7 acceptance): the real
    /// diffuse's luminance converted as a bump map, its curvature against the Laplacian of the
    /// converted diffuse's luminance, cross-correlated over ±3 texels on the whole tile and on the
    /// graft texels alone. The peak must be at offset (0, 0). Also: the same luminance made into a
    /// normal map in the source layout and turned agrees in direction with the bump normals,
    /// on every route including the two-hop G9 route, and the unturned control doesn't.
    /// </summary>
    [SamplesTheory]
    [InlineData("v4", "Victoria4")]
    [InlineData("g3", "Genesis3female")]
    [InlineData("g3", "Genesis8female")]
    [InlineData("g9", "Genesis9")]
    public void Bump_normals_sit_on_the_diffuse_features_and_turned_normal_maps_agree_with_them(string route, string sample)
    {
        var source = ConvertRealFileTests.Source(route);
        var cache = new CorrespondenceCache(CacheFolder);
        var uvMaps = new UvMapCache(CacheFolder);
        var (diffuse, files) = ConvertRealFileTests.Skin(sample, route);
        var heights = diffuse.ToDictionary(kv => kv.Key, kv => Luminance(kv.Value), StringComparer.OrdinalIgnoreCase);

        var tiles = new Dictionary<string, (ConvertedTile Bump, PlanarImage? Turned, PlanarImage? Control)>();
        void Run(string variant, MapType type, Dictionary<string, PlanarImage> images, bool rotate)
        {
            var skin = new SkinMaps();
            foreach (var (map, image) in diffuse)
                skin.Add(MapType.Diffuse, map, image);
            foreach (var (map, image) in images)
                skin.Add(type, map, image.Clone());
            SkinConverter.Convert(source, skin, new ConversionOptions { Resolution = Resolution, RotateNormals = rotate, BumpStrengthMm = 0.5f }, tile =>
            {
                var slopes = NormalSlopes.Decode(tile.Layers[MapType.Normal]);
                if (variant == "bump")
                    tiles[tile.Tile.Name] = (tile, null, null);
                else if (variant == "turned")
                    tiles[tile.Tile.Name] = tiles[tile.Tile.Name] with { Turned = slopes };
                else
                    tiles[tile.Tile.Name] = tiles[tile.Tile.Name] with { Control = slopes };
            }, cache, uvMaps);
        }
        Run("bump", MapType.Bump, heights, true);
        // A normal map made from the same height in the source layout (its own texel units).
        // VM-250: built after the bump run, and every source-size map is dropped once it has been
        // converted, so the full-size inputs aren't all alive at once (the class peaked at 5.4 GB).
        var normals = heights.ToDictionary(kv => kv.Key, kv => NormalSlopes.Encode(NormalSlopes.FromHeight(kv.Value[0], kv.Value.Width, kv.Value.Height, 4f)),
            StringComparer.OrdinalIgnoreCase);
        heights = null!;
        Run("turned", MapType.Normal, normals, true);
        Run("control", MapType.Normal, normals, false);
        normals = null!;
        diffuse = null!;
        LargeImages.Collect();

        var n = Resolution;
        foreach (var (name, (bump, turned, control)) in tiles)
        {
            var bumpSlopes = NormalSlopes.Decode(bump.Layers[MapType.Normal]);
            var curvature = NormalSlopes.Curvature(bumpSlopes);
            var detail = NormalChecks.Laplacian(Luminance(bump.Image)[0], n);
            var near = TriangleRaster.Dilate(bump.Map.Select(m => m < 0).ToArray(), n, n, 3);
            var whole = NormalChecks.PeakOffset(curvature, detail, n, i => !near[i]);
            output.WriteLine($"{sample} ({route}) {name}: bump curvature vs diffuse detail, peak at ({whole.Dx}, {whole.Dy}), correlation {whole.Correlation:0.000} (at 0: {whole.AtZero:0.000})");
            Assert.True(whole.Dx == 0 && whole.Dy == 0, $"{sample} {name}: offset ({whole.Dx}, {whole.Dy})");
            // The offset is the criterion. The correlation is held loosely: where a 4096 source
            // goes into a 2048 tile, the bump path differentiates at the source's scale while the
            // diffuse is point-sampled at the target's, so their finest detail aliases differently
            // (measured 0.34-0.46 on G3, G8 and G9 limbs and torso, 0.57-0.82 elsewhere).
            Assert.True(whole.Correlation > 0.3, $"{sample} {name}: correlation {whole.Correlation:0.000}");
            if (bump.Graft.Any(g => g >= 0))
            {
                var graft = NormalChecks.PeakOffset(curvature, detail, n, i => !near[i] && bump.Graft[i] >= 0);
                output.WriteLine($"    graft texels only: peak at ({graft.Dx}, {graft.Dy}), correlation {graft.Correlation:0.000}");
                Assert.True(graft.Dx == 0 && graft.Dy == 0, $"{sample} {name} grafts: offset ({graft.Dx}, {graft.Dy})");
            }

            // Direction agreement where the relief is clear (the strongest 20 % of bump slopes).
            var strength = new List<float>();
            for (var i = 0; i < n * n; i++)
            {
                if (bump.Map[i] >= 0 && !near[i])
                    strength.Add(MathF.Sqrt(bumpSlopes[0][i] * bumpSlopes[0][i] + bumpSlopes[1][i] * bumpSlopes[1][i]));
            }
            strength.Sort();
            var limit = strength[(int)(0.8 * strength.Count)];
            List<double> ours = [], plain = [], oursGraft = [], plainGraft = [];
            for (var i = 0; i < n * n; i++)
            {
                if (bump.Map[i] < 0 || near[i])
                    continue;
                if (MathF.Sqrt(bumpSlopes[0][i] * bumpSlopes[0][i] + bumpSlopes[1][i] * bumpSlopes[1][i]) < limit)
                    continue;
                var e = NormalChecks.DirectionError(turned!, bumpSlopes, i, 1e-4);
                var ec = NormalChecks.DirectionError(control!, bumpSlopes, i, 1e-4);
                if (double.IsNaN(e) || double.IsNaN(ec))
                    continue;
                ours.Add(e);
                plain.Add(ec);
                if (bump.Graft[i] >= 0)
                {
                    oursGraft.Add(e);
                    plainGraft.Add(ec);
                }
            }
            double Median(List<double> l) => l.Count == 0 ? 0 : l.Order().ElementAt(l.Count / 2);
            output.WriteLine($"    turned normal map vs bump normals, direction: median {Median(ours):0.0}°, mean {ours.Average():0.0}° (control {Median(plain):0.0}°, {plain.Average():0.0}°); "
                + $"graft texels median {Median(oursGraft):0.0}° (control {Median(plainGraft):0.0}°), n {ours.Count}");
            Assert.True(Median(ours) < 12 && Median(ours) < Median(plain), $"{sample} {name}: turned normals {Median(ours):0.0}° from the bump normals, control {Median(plain):0.0}°");
        }
        output.WriteLine($"source files: {string.Join(", ", files.Values.Select(Path.GetFileName))}");

        if (Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 })
            WriteBumpSheet(route, sample, tiles.Values.Select(t => (t.Bump, t.Turned!, t.Control!)).ToList());
    }

    /// <summary>
    /// The one bump-type file among the samples: the G8 skin's brow displacement, converted as the
    /// head map's bump through the convert job (as vmtex runs it). Its normals must sit where the
    /// same file lands when sampled like a diffuse, and the job writes the relit normal sheet.
    /// </summary>
    [SamplesFact]
    public void The_G8_brow_displacement_converts_as_a_bump_map_through_the_job_onto_the_brows()
    {
        var disp = Samples.Find("Genesis8female", "*BrowDisp*");
        Assert.True(disp is not null, "samples/Genesis8female has no brow displacement map");
        var (diffuse, files) = ConvertRealFileTests.Skin("Genesis8female", "g3");
        var maps = RouteRegistry.TilesFor("g3")!.MapNames;
        var outFolder = Path.Combine(Path.GetTempPath(), "vmtex-test-t11-6-brow-" + Guid.NewGuid().ToString("N"));
        try
        {
            var job = new JobFile
            {
                Type = ConvertJob.TypeName,
                Inputs = [.. maps.Select(m => files[m]), disp!, disp!],
                Output = outFolder,
                Parameters = new JsonObject
                {
                    ["route"] = "g3",
                    ["maps"] = string.Join(",", maps) + ",head,head",
                    // The same file as the head's bump and, for the check, as its "specular" (sampled
                    // like a diffuse). Specular needs every map: the other maps get their diffuse.
                    ["types"] = string.Join(",", maps.Select(_ => "diffuse")) + ",bump,specular",
                    ["daz"] = string.Join(";", ConvertRealFileTests.DazRoots()),
                    ["cache"] = CacheFolder,
                    ["resolution"] = Resolution,
                    ["name"] = "g8-brows",
                    ["tiles"] = "face",
                    // A strong relief, so the brows' slopes stay well above the 8-bit PNG's step.
                    ["bumpStrength"] = 5,
                },
            };
            foreach (var other in maps.Where(m => m != "head"))
            {
                job.Inputs.Add(files[other]);
                job.Parameters["maps"] = job.Parameters["maps"]!.GetValue<string>() + "," + other;
                job.Parameters["types"] = job.Parameters["types"]!.GetValue<string>() + ",specular";
            }
            var result = JobRunner.Run(job, Path.GetTempPath());
            output.WriteLine(File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".txt")).Path));
            var normal = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("g8-brows_face_N_", StringComparison.Ordinal)).Path).Image;
            var spec = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("g8-brows_face_S_", StringComparison.Ordinal)).Path).Image;
            var diffuseOut = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("g8-brows_face_D_", StringComparison.Ordinal)).Path).Image;
            Assert.Single(result.Files, f => Path.GetFileName(f.Path).StartsWith("g8-brows_review_N_", StringComparison.Ordinal));

            var n = Resolution;
            var curvature = NormalSlopes.Curvature(NormalSlopes.Decode(normal));
            var dispDetail = NormalChecks.Laplacian(spec[0], n);
            // Where the displacement has relief: its detail clearly above the flat skin's.
            var level = dispDetail.Select(MathF.Abs).Order().ElementAt((int)(0.98 * dispDetail.Length));
            var brows = TriangleRaster.Dilate(dispDetail.Select(d => MathF.Abs(d) >= level && level > 0).ToArray(), n, n, 12);
            Assert.True(brows.Count(b => b) > 1000, "no relief found in the converted brow displacement");
            var own = NormalChecks.PeakOffset(curvature, dispDetail, n, i => brows[i]);
            var lum = NormalChecks.Laplacian(Luminance(diffuseOut)[0], n);
            var onDiffuse = NormalChecks.PeakOffset(curvature, lum, n, i => brows[i], radius: 4);
            output.WriteLine($"brow bump normals vs the same file sampled like a diffuse: peak ({own.Dx}, {own.Dy}), correlation {own.Correlation:0.000}");
            output.WriteLine($"brow bump normals vs the real diffuse's detail in the brow area: peak ({onDiffuse.Dx}, {onDiffuse.Dy}), correlation {onDiffuse.Correlation:0.000} (at 0: {onDiffuse.AtZero:0.000})");
            // The "specular" copy is an 8-bit map of a displacement that moves only a few grey
            // levels, so its Laplacian is mostly quantization noise: the peak must sit at 0, the
            // correlation only be clear. The diffuse detail (a full-range image) correlates well.
            Assert.True(own.Dx == 0 && own.Dy == 0 && own.Correlation > 0.2, $"offset ({own.Dx}, {own.Dy}), correlation {own.Correlation:0.000}");
            Assert.True(onDiffuse.Dx == 0 && onDiffuse.Dy == 0 && onDiffuse.Correlation > 0.6, $"on the diffuse: offset ({onDiffuse.Dx}, {onDiffuse.Dy}), correlation {onDiffuse.Correlation:0.000}");

            if (Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 })
            {
                var folder = ReviewFolder();
                foreach (var file in result.Files.Where(f => Path.GetFileName(f.Path).StartsWith("g8-brows_review_N_", StringComparison.Ordinal)
                    || f.Path.EndsWith(".txt", StringComparison.Ordinal)))
                    File.Copy(file.Path, Path.Combine(folder, Path.GetFileName(file.Path).StartsWith("g8-brows_review_N_", StringComparison.Ordinal) ? "g8-brow-bump-job-relit.png" : "g8-brow-bump-job-report.txt"), overwrite: true);
                // Brow close-up: the diffuse, the converted normals relit from four sides over it.
                var at = Enumerable.Range(0, n * n).Where(i => brows[i]).ToArray();
                var cx = (int)at.Average(i => i % n);
                var cy = (int)at.Average(i => i / n);
                var size = 512;
                var x0 = Math.Clamp(cx - size / 2, 0, n - size);
                var y0 = Math.Clamp(cy - size / 2, 0, n - size);
                var slopes = SheetImages.Crop(NormalSlopes.Decode(normal), x0, y0, size, size);
                var albedo = SheetImages.Crop(diffuseOut, x0, y0, size, size);
                var sheet = new ReviewSheet("T11-6: G8 brow displacement as the head bump map, face tile at 2048 (brow area 1:1)", 5, 512);
                sheet.Add("converted diffuse", albedo);
                foreach (var azimuth in Relight.SheetAzimuths)
                    sheet.Add($"bump normals over diffuse, {Relight.Describe(azimuth)}", Relight.Render(slopes, azimuth, albedo));
                ImageIO.SavePng(sheet.Render(), Path.Combine(folder, "g8-brow-bump-closeup.png"));
            }
        }
        finally
        {
            if (Directory.Exists(outFolder))
                Directory.Delete(outFolder, recursive: true);
        }
    }

    private static PlanarImage Luminance(PlanarImage image)
    {
        if (image.Channels == 1)
            return image.Clone();
        var l = new float[image.PixelCount];
        for (var i = 0; i < l.Length; i++)
            l[i] = 0.299f * image[0][i] + 0.587f * image[1][i] + 0.114f * image[2][i];
        return PlanarImage.FromPlanes(image.Width, image.Height, l);
    }

    // ---- review sheets ----

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-6")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-6")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T11-6")).FullName;
    }

    /// <summary>Up to <paramref name="count"/> close-up centres along the graft borders (else source seams), spread out.</summary>
    private static List<(int X, int Y, string Label)> CloseUps(TileResult tile, int count)
    {
        var pairs = BorderPairs(tile);
        var n = Resolution;
        var result = new List<(int, int, string)>();
        var grafts = tile.Graft.Where(g => g >= 0).Distinct().Order().ToList();
        foreach (var g in grafts)
        {
            var border = pairs["graft border"].Where(p => tile.Graft[p.A] == g || tile.Graft[p.B] == g).ToList();
            if (border.Count == 0)
                continue;
            var mid = border[border.Count / 2].A;
            result.Add((mid % n, mid / n, $"graft {tile.Correspondence.Grafts[g]} border"));
            if (result.Count == count)
                return result;
        }
        var seams = pairs["source seam"];
        for (var k = 1; result.Count < count && seams.Count > 0 && k <= count; k++)
        {
            var at = seams[seams.Count * (2 * k - 1) / (2 * count)].A;
            result.Add((at % n, at / n, "source seam"));
        }
        return result;
    }

    private void WriteReliefSheets(string route, List<TileResult> results)
    {
        var folder = ReviewFolder();
        foreach (var tile in results)
        {
            var sheet = new ReviewSheet($"T11-6 {route} {tile.Name} at {Resolution}: analytic relief on grey. Rows: reference (written in VaM's layout), "
                + "converted normal map (turned), control (not turned), bump map converted", 4, 384);
            void Rows(string where, Func<PlanarImage, PlanarImage> crop)
            {
                foreach (var variant in new[] { "reference", "turned", "control", "bump" })
                {
                    var slopes = crop(tile.Slopes[variant]);
                    foreach (var azimuth in Relight.SheetAzimuths)
                        sheet.Add($"{where}: {variant}, {Relight.Describe(azimuth)}", Relight.Render(slopes, azimuth));
                }
            }
            Rows("whole tile", s => s);
            foreach (var (x, y, label) in CloseUps(tile, 3))
            {
                const int size = 256;
                var x0 = Math.Clamp(x - size / 2, 0, Resolution - size);
                var y0 = Math.Clamp(y - size / 2, 0, Resolution - size);
                Rows(label, s => SheetImages.Crop(s, x0, y0, size, size));
            }
            ImageIO.SavePng(sheet.Render(), Path.Combine(folder, $"{route}-relief-relit-{tile.Name}.png"));
            output.WriteLine($"sheet: {Path.Combine(folder, $"{route}-relief-relit-{tile.Name}.png")}");
        }
    }

    private void WriteBumpSheet(string route, string sample, List<(ConvertedTile Bump, PlanarImage Turned, PlanarImage Control)> tiles)
    {
        var folder = ReviewFolder();
        var label = sample.ToLowerInvariant();
        var sheet = new ReviewSheet($"T11-6 {sample} ({route}) at {Resolution}: diffuse luminance as bump and as a source-layout normal map, "
            + $"relit over the converted diffuse, {Relight.Describe(Relight.CompareAzimuth)}", 4, 512);
        foreach (var (bump, turned, control) in tiles)
        {
            var name = bump.Tile.Name;
            var bumpSlopes = NormalSlopes.Decode(bump.Layers[MapType.Normal]);
            void Row(string where, int x0, int y0, int size)
            {
                PlanarImage C(PlanarImage s) => size == Resolution ? s : SheetImages.Crop(s, x0, y0, size, size);
                var albedo = C(bump.Image);
                sheet.Add($"{name} {where}: diffuse", albedo);
                sheet.Add($"{name} {where}: bump normals", Relight.Render(C(bumpSlopes), Relight.CompareAzimuth, albedo));
                sheet.Add($"{name} {where}: normal map, turned", Relight.Render(C(turned), Relight.CompareAzimuth, albedo));
                sheet.Add($"{name} {where}: normal map, not turned (control)", Relight.Render(C(control), Relight.CompareAzimuth, albedo));
            }
            Row("whole tile", 0, 0, Resolution);
            var n = Resolution;
            var g = bump.Graft.Select((v, i) => (v, i)).Where(t => t.v >= 0).Select(t => t.i).ToList();
            if (g.Count > 0)
            {
                var border = g.Where(i => i % n > 0 && i % n < n - 1 && bump.Map[i - 1] >= 0 && bump.Graft[i - 1] != bump.Graft[i]).ToList();
                var at = (border.Count > 0 ? border : g)[(border.Count > 0 ? border : g).Count / 2];
                const int size = 384;
                Row($"graft {bump.Grafts[bump.Graft[at]]} border", Math.Clamp(at % n - size / 2, 0, n - size), Math.Clamp(at / n - size / 2, 0, n - size), size);
            }
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(folder, $"{label}-bump-and-normal-relit.png"));
        output.WriteLine($"sheet: {Path.Combine(folder, $"{label}-bump-and-normal-relit.png")}");
    }
}
