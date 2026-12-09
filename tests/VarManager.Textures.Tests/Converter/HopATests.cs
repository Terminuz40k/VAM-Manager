using System.Globalization;
using System.Text;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-2 hop A on a synthetic figure (no DAZ content): a 10 × 10 cm square of 2 × 2 quads in the
/// z = 0 plane, grid vertex (X, Y) at (5X, 5Y, 0) cm. Every UV set is an affine function of the
/// grid coordinates, so the expected source UV of any texel is known in closed form.
/// </summary>
public class HopATests : IDisposable
{
    private const int Resolution = 64;

    private static readonly VamTile Face = new("face", VamTile.FigureMesh, ["Face"]);

    private static readonly TileTable Table = new("test",
        [new SourceMap("face", ["Face"], []), new SourceMap("body", [], ["Torso"])], [], [], []);

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    // Base (VaM) layout: (X, Y) → (0.1 + 0.4X, 0.1 + 0.4Y). Source layout: (0.2 + 0.25X, 0.6 − 0.2Y).
    private static (double X, double Y) Grid(float u, float v) => ((u - 0.1) / 0.4, (v - 0.1) / 0.4);

    private static (double U, double V) SourceUv(double x, double y) => (0.2 + 0.25 * x, 0.6 - 0.2 * y);

    // The graft covers quad (1, 1) with a 3 × 3 grid: graft vertex (i, j) at grid (1 + i/2, 1 + j/2);
    // its source UVs are (0.7 + 0.1i, 0.3 + 0.1j).
    private static (double U, double V) GraftUv(double x, double y) => (0.7 + 0.1 * 2 * (x - 1), 0.3 + 0.1 * 2 * (y - 1));

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private HopASource WriteSource(double graftCenterZ = 0, bool withGraft = true)
    {
        var folder = _temp.File("daz");
        Directory.CreateDirectory(folder);
        var vertices = new List<string>();
        var baseUv = new List<string>();
        var sourceUv = new List<string>();
        for (var y = 0; y <= 2; y++)
        {
            for (var x = 0; x <= 2; x++)
            {
                vertices.Add($"[{5 * x}, {5 * y}, 0]");
                baseUv.Add($"[{F(0.1 + 0.4 * x)}, {F(0.1 + 0.4 * y)}]");
                var (su, sv) = SourceUv(x, y);
                sourceUv.Add($"[{F(su)}, {F(sv)}]");
            }
        }
        var polys = new List<string>();
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 2; x++)
                polys.Add($"[0, 0, {y * 3 + x}, {y * 3 + x + 1}, {(y + 1) * 3 + x + 1}, {(y + 1) * 3 + x}]");
        }
        var figure = Path.Combine(folder, "Figure.dsf");
        File.WriteAllText(figure, $$"""
            { "geometry_library": [ { "id": "Figure",
              "vertices": { "values": [ {{string.Join(", ", vertices)}} ] },
              "polygon_material_groups": { "values": [ "Face" ] },
              "polylist": { "values": [ {{string.Join(", ", polys)}} ] } } ] }
            """, Encoding.UTF8);
        var baseSet = WriteUvSet(Path.Combine(folder, "Base.dsf"), 9, baseUv);
        var sourceSet = WriteUvSet(Path.Combine(folder, "Source.dsf"), 9, sourceUv);
        if (!withGraft)
            return new HopASource(Table, figure, baseSet, sourceSet);

        var graftVertices = new List<string>();
        var graftUv = new List<string>();
        for (var j = 0; j <= 2; j++)
        {
            for (var i = 0; i <= 2; i++)
            {
                var z = i == 1 && j == 1 ? graftCenterZ : 0;
                graftVertices.Add($"[{F(5 + 2.5 * i)}, {F(5 + 2.5 * j)}, {F(z)}]");
                graftUv.Add($"[{F(0.7 + 0.1 * i)}, {F(0.3 + 0.1 * j)}]");
            }
        }
        var graftPolys = new List<string>();
        for (var j = 0; j < 2; j++)
        {
            for (var i = 0; i < 2; i++)
                graftPolys.Add($"[0, 0, {j * 3 + i}, {j * 3 + i + 1}, {(j + 1) * 3 + i + 1}, {(j + 1) * 3 + i}]");
        }
        var graftDir = Path.Combine(folder, "Graft");
        Directory.CreateDirectory(graftDir);
        var graft = Path.Combine(graftDir, "gg_test.dsf");
        File.WriteAllText(graft, $$"""
            { "geometry_library": [ { "id": "Patch",
              "vertices": { "values": [ {{string.Join(", ", graftVertices)}} ] },
              "polygon_material_groups": { "values": [ "Torso" ] },
              "polylist": { "values": [ {{string.Join(", ", graftPolys)}} ] },
              "graft": { "vertex_count": 9, "poly_count": 4,
                "vertex_pairs": { "values": [ [0, 4], [2, 5], [8, 8], [6, 7] ] },
                "hidden_polys": { "values": [ 3 ] } } } ] }
            """, Encoding.UTF8);
        var graftSet = WriteUvSet(Path.Combine(graftDir, "GraftUv.dsf"), 9, graftUv);
        return new HopASource(Table, figure, baseSet, sourceSet, [new GraftFiles(graft, graftSet)]);
    }

    private static string WriteUvSet(string path, int vertexCount, List<string> uvs)
    {
        File.WriteAllText(path, $$"""
            { "uv_set_library": [ { "id": "{{Path.GetFileNameWithoutExtension(path)}}", "vertex_count": {{vertexCount}},
              "uvs": { "values": [ {{string.Join(", ", uvs)}} ] }, "polygon_vertex_indices": [] } ] }
            """, Encoding.UTF8);
        return path;
    }

    private static (float U, float V) TexelCenter(int i) =>
        ((i % Resolution + 0.5f) / Resolution, 1f - (i / Resolution + 0.5f) / Resolution);

    [Fact]
    public void Ordinary_polygons_interpolate_the_source_uvs()
    {
        var source = WriteSource(withGraft: false);
        var c = HopA.Build(source, Face, Resolution);

        Assert.Equal(["face", "body"], c.Maps);
        Assert.Equal(0, c.UnmappedTexels);
        Assert.Equal(GraftProjectionStats.None, c.Projection);
        var mapped = 0;
        for (var i = 0; i < c.TexelCount; i++)
        {
            if (c.Map[i] < 0)
            {
                Assert.True(float.IsNaN(c.U[i]));
                continue;
            }
            mapped++;
            Assert.Equal(0, c.Map[i]);
            Assert.Equal(-1, c.Graft[i]);
            var (u, v) = TexelCenter(i);
            var (x, y) = Grid(u, v);
            var (eu, ev) = SourceUv(x, y);
            Assert.Equal(eu, c.U[i], 5);
            Assert.Equal(ev, c.V[i], 5);
            // T11-6a: the solved derivative, source UV per base UV: 0.25 / 0.4 along u, −0.2 / 0.4 along v.
            AssertJacobian(c, i, 0.625, 0, 0, -0.5);
        }
        // [0.1, 0.9]² of a 64 tile: about 51 × 51 texels.
        Assert.InRange(mapped, 50 * 50, 52 * 52);
    }

    private static void AssertJacobian(TileCorrespondence c, int i, double uu, double vu, double uv, double vv)
    {
        Assert.True(c.TryGetSteps(i, out var ax, out var ay, out var bx, out var by), $"texel {i} has no solved derivative");
        Assert.Equal(uu, ax * c.Resolution, 3);
        Assert.Equal(vu, ay * c.Resolution, 3);
        Assert.Equal(uv, bx * c.Resolution, 3);
        Assert.Equal(vv, by * c.Resolution, 3);
    }

    [Fact]
    public void A_cached_correspondence_keeps_its_solved_derivative()
    {
        var source = WriteSource();
        var cache = new CorrespondenceCache(_temp.File("cache"));
        var built = cache.GetOrBuild(source, Face, Resolution);
        var loaded = new CorrespondenceCache(cache.Folder).GetOrBuild(source, Face, Resolution);
        Assert.NotNull(built.Jacobian);
        Assert.Equal(built.Jacobian, loaded.Jacobian);
    }

    [Fact]
    public void Hidden_polygons_read_the_graft_uvs_and_map()
    {
        var source = WriteSource();
        var c = HopA.Build(source, Face, Resolution);

        Assert.Equal(["gg_test"], c.Grafts);
        int graftTexels = 0, figureTexels = 0;
        for (var i = 0; i < c.TexelCount; i++)
        {
            if (c.Map[i] < 0)
                continue;
            var (u, v) = TexelCenter(i);
            var (x, y) = Grid(u, v);
            var inside = x > 1.01 && y > 1.01;
            var outside = x < 0.99 || y < 0.99;
            if (inside)
            {
                graftTexels++;
                Assert.Equal(1, c.Map[i]);
                Assert.Equal(0, c.Graft[i]);
                var (eu, ev) = GraftUv(x, y);
                Assert.Equal(eu, c.U[i], 5);
                Assert.Equal(ev, c.V[i], 5);
                // The projection's derivative onto the graft: 0.2 / 0.4 along both axes.
                AssertJacobian(c, i, 0.5, 0, 0, 0.5);
            }
            else if (outside)
            {
                figureTexels++;
                Assert.Equal(0, c.Map[i]);
                Assert.Equal(-1, c.Graft[i]);
            }
        }
        Assert.True(graftTexels > 400);
        Assert.True(figureTexels > 1500);
        Assert.Equal(c.Graft.Count(g => g == 0), c.Projection.Texels);
        Assert.True(c.Projection.MaxCm < 1e-5);
    }

    [Fact]
    public void Projection_distance_is_reported_and_too_far_fails_the_route()
    {
        // The graft's center vertex lifted 0.01 cm: texels near the center are up to 0.01 cm off.
        var c = HopA.Build(WriteSource(graftCenterZ: 0.01), Face, Resolution);
        Assert.InRange(c.Projection.MaxCm, 0.005, 0.0100001);
        Assert.InRange(c.Projection.P99Cm, 0.001, 0.0100001);

        var e = Assert.Throws<InvalidDataException>(() => HopA.Build(WriteSource(graftCenterZ: 1), Face, Resolution));
        Assert.Contains("p99", e.Message);
    }

    [Fact]
    public void Same_input_gives_identical_output()
    {
        var a = HopA.Build(WriteSource(graftCenterZ: 0.02), Face, Resolution);
        var b = HopA.Build(WriteSource(graftCenterZ: 0.02), Face, Resolution);
        Assert.Equal(a.Map, b.Map);
        Assert.Equal(a.Graft, b.Graft);
        Assert.Equal(a.U, b.U);
        Assert.Equal(a.V, b.V);
        Assert.Equal(a.Projection, b.Projection);
    }

    [Fact]
    public void Cache_miss_builds_and_a_hit_reads_no_dsf_and_logs_it()
    {
        var log = new List<string>();
        var cache = new CorrespondenceCache(_temp.File("cache"), log.Add);
        var first = WriteSource(graftCenterZ: 0.01);
        Assert.False(cache.Contains(first, Face, Resolution));
        var built = cache.GetOrBuild(first, Face, Resolution);
        Assert.True(first.AnyLoaded);
        Assert.Contains(log, l => l.Contains("cache miss"));

        var second = new HopASource(Table, first.Target.GeometryPath, first.Target.UvSetPath, first.SourceUvSetPath, first.Grafts.Select(g => new GraftFiles(g.GeometryPath, g.UvSetPath)).ToList());
        log.Clear();
        var hit = cache.GetOrBuild(second, Face, Resolution);
        Assert.False(second.AnyLoaded);
        Assert.Single(log, l => l.StartsWith("correspondence cache hit: route test, tile face, 64"));
        Assert.Equal(built.Map, hit.Map);
        Assert.Equal(built.Graft, hit.Graft);
        Assert.Equal(built.U, hit.U);
        Assert.Equal(built.V, hit.V);
        Assert.Equal(built.Maps, hit.Maps);
        Assert.Equal(built.Grafts, hit.Grafts);
        Assert.Equal(built.Projection, hit.Projection);
        Assert.Equal(built.UnmappedTexels, hit.UnmappedTexels);

        // Another resolution is another entry; nothing is written next to the .dsf files.
        cache.GetOrBuild(second, Face, 32);
        Assert.Equal(2, Directory.GetFiles(_temp.File("cache")).Length);
        Assert.Equal(["Base.dsf", "Figure.dsf", "Source.dsf"], Directory.GetFiles(_temp.File("daz")).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Cache_misses_when_a_file_changes_and_rebuilds_a_damaged_file()
    {
        var cache = new CorrespondenceCache(_temp.File("cache"));
        var source = WriteSource();
        cache.GetOrBuild(source, Face, Resolution);
        var file = Directory.GetFiles(_temp.File("cache")).Single();

        File.WriteAllBytes(file, [1, 2, 3]);
        var fresh = new HopASource(Table, source.Target.GeometryPath, source.Target.UvSetPath, source.SourceUvSetPath, source.Grafts);
        Assert.False(cache.Contains(fresh, Face, Resolution));
        cache.GetOrBuild(fresh, Face, Resolution);
        Assert.True(cache.Contains(fresh, Face, Resolution));

        File.SetLastWriteTimeUtc(source.SourceUvSetPath, DateTime.UtcNow.AddMinutes(1));
        Assert.False(cache.Contains(fresh, Face, Resolution));
    }

    [Fact]
    public void Cache_refuses_folders_overlapping_a_dsf_folder()
    {
        var source = WriteSource();
        var dsfFolder = Path.GetDirectoryName(source.SourceUvSetPath)!;
        foreach (var folder in new[] { dsfFolder, Path.Combine(dsfFolder, "cache"), Path.GetDirectoryName(dsfFolder)! })
            Assert.Throws<InvalidOperationException>(() => new CorrespondenceCache(folder).GetOrBuild(source, Face, Resolution));
    }

    [Fact]
    public void Cache_rebuilds_on_any_flipped_byte_instead_of_loading_wrong_data()
    {
        var cache = new CorrespondenceCache(_temp.File("cache"));
        var source = WriteSource();
        var good = cache.GetOrBuild(source, Face, Resolution);
        var file = Directory.GetFiles(_temp.File("cache")).Single();
        var original = File.ReadAllBytes(file);
        var random = new Random(3);
        for (var trial = 0; trial < 60; trial++)
        {
            var bytes = (byte[])original.Clone();
            bytes[random.Next(bytes.Length)] ^= 0x10;
            File.WriteAllBytes(file, bytes);
            var fresh = new HopASource(Table, source.Target.GeometryPath, source.Target.UvSetPath, source.SourceUvSetPath, source.Grafts);
            Assert.False(cache.Contains(fresh, Face, Resolution));
            var rebuilt = cache.GetOrBuild(fresh, Face, Resolution);
            Assert.Equal(good.Map, rebuilt.Map);
            Assert.Equal(good.U, rebuilt.U);
        }
    }

    [Fact]
    public void A_graft_for_another_figure_is_refused()
    {
        var source = WriteSource();
        var graft = source.Grafts[0].GeometryPath;
        File.WriteAllText(graft, File.ReadAllText(graft).Replace("\"vertex_count\": 9", "\"vertex_count\": 10"));
        var e = Assert.Throws<InvalidDataException>(() => HopA.Build(new HopASource(Table, source.Target.GeometryPath, source.Target.UvSetPath, source.SourceUvSetPath, [new GraftFiles(graft, source.Grafts[0].UvSetPath)]), Face, Resolution));
        Assert.Contains("10 vertices", e.Message);
    }

    [Fact]
    public void Debug_sheets_mark_graft_texels()
    {
        var c = HopA.Build(WriteSource(), Face, Resolution);
        var uv = CorrespondenceSheets.UvSheet(c);
        var highlighted = CorrespondenceSheets.UvSheet(c, highlightGrafts: true);
        var checker = CorrespondenceSheets.CheckerSheet(c);
        Assert.Equal(Resolution, checker.Width);
        var bounds = CorrespondenceSheets.GraftBounds(c);
        Assert.NotNull(bounds[0]);
        for (var i = 0; i < c.TexelCount; i++)
        {
            if (c.Map[i] < 0)
            {
                Assert.Equal(0, uv[0][i]);
                continue;
            }
            Assert.Equal(c.U[i] - MathF.Floor(c.U[i]), uv[0][i], 5);
            if (c.Graft[i] < 0)
                Assert.True(highlighted[0][i] < uv[0][i] || uv[0][i] == 0);
        }
    }

    // ---- closest point on the graft surface ----

    [Fact]
    public void Graft_surface_finds_the_same_triangle_as_brute_force()
    {
        var random = new Random(1234);
        var n = 400;
        var p = new double[9 * n];
        for (var t = 0; t < n; t++)
        {
            double cx = random.NextDouble() * 50, cy = random.NextDouble() * 20, cz = random.NextDouble() * 10;
            for (var k = 0; k < 3; k++)
            {
                p[9 * t + 3 * k] = cx + random.NextDouble() * 2 - 1;
                p[9 * t + 3 * k + 1] = cy + random.NextDouble() * 2 - 1;
                p[9 * t + 3 * k + 2] = cz + random.NextDouble() * 2 - 1;
            }
        }
        var surface = new GraftSurface(p);
        for (var q = 0; q < 2000; q++)
        {
            // Some queries far outside the grid too.
            double x = random.NextDouble() * 80 - 15, y = random.NextDouble() * 40 - 10, z = random.NextDouble() * 30 - 10;
            var (tri, w0, w1, w2, d) = surface.Closest(x, y, z);
            var best = double.MaxValue;
            var bestT = -1;
            for (var t = 0; t < n; t++)
            {
                var dd = surface.ClosestOnTriangle(t, x, y, z, out _, out _, out _);
                if (dd < best)
                {
                    best = dd;
                    bestT = t;
                }
            }
            Assert.Equal(bestT, tri);
            Assert.Equal(Math.Sqrt(best), d, 12);
            Assert.Equal(1.0, w0 + w1 + w2, 9);
            Assert.True(w0 >= 0 && w1 >= 0 && w2 >= 0);
        }
    }

    [Fact]
    public void Closest_point_on_a_triangle_covers_faces_edges_and_corners()
    {
        var s = new GraftSurface([0, 0, 0, 10, 0, 0, 0, 10, 0]);
        Assert.Equal(4, s.ClosestOnTriangle(0, 2, 2, 2, out var a, out var b, out var c), 9); // above the face
        Assert.Equal((0.6, 0.2, 0.2), (Math.Round(a, 9), Math.Round(b, 9), Math.Round(c, 9)));
        Assert.Equal(2, s.ClosestOnTriangle(0, -1, -1, 0, out a, out b, out c), 9);         // past corner a
        Assert.Equal((1.0, 0.0, 0.0), (a, b, c));
        Assert.Equal(1, s.ClosestOnTriangle(0, 5, -1, 0, out a, out b, out c), 9);          // past edge ab
        Assert.Equal((0.5, 0.5, 0.0), (a, b, c));
        Assert.Equal(2, s.ClosestOnTriangle(0, 6, 6, 0, out a, out b, out c), 9);           // past edge bc
        Assert.Equal(0.5, b, 9);
        Assert.Equal(0.5, c, 9);
    }

    // ---- files from the library scan ----

    private void Touch(string relative)
    {
        var path = _temp.File(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}");
    }

    private void TouchG2f()
    {
        Touch("lib/data/DAZ 3D/Genesis 2/Female/Genesis2Female.dsf");
        Touch("lib/data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
    }

    [Fact]
    public void FromScan_pairs_each_graft_with_its_own_uv_set()
    {
        TouchG2f();
        Touch("lib/data/DAZ 3D/Genesis 2/Female/UV Sets/Cayman/Genesis 3 UVs/Genesis 3 Female.dsf");
        foreach (var part in new[] { "Head", "Shldr_L", "Shldr_R", "Leg_L", "Leg_R" })
        {
            Touch($"lib/data/Cayman/Genesis 3 UVs/Geograft_{part}/gg_{part.ToLowerInvariant()}_1.dsf");
            Touch($"lib/data/Cayman/Genesis 3 UVs/Geograft_{part}/UV Sets/Cayman/Base/Genesis 3 Female.dsf");
        }
        var scan = DazLibraryScanner.Scan(_temp.File("lib"));

        var source = HopASource.FromScan(scan, "g3");
        Assert.Equal("g3", source.RouteId);
        Assert.EndsWith(Path.Combine("Genesis 2", "Female", "UV Sets", "Cayman", "Genesis 3 UVs", "Genesis 3 Female.dsf"), source.SourceUvSetPath);
        Assert.EndsWith("Genesis2Female.dsf", source.Target.GeometryPath);
        Assert.EndsWith("Base Female.dsf", source.Target.UvSetPath);
        Assert.Equal(5, source.Grafts.Count);
        foreach (var graft in source.Grafts)
            Assert.StartsWith(Path.GetDirectoryName(graft.GeometryPath)! + Path.DirectorySeparatorChar + "UV Sets", graft.UvSetPath);
        Assert.Equal(["gg_head_1", "gg_shldr_l_1", "gg_shldr_r_1", "gg_leg_l_1", "gg_leg_r_1"], source.Grafts.Select(g => g.Name));
        Assert.False(source.AnyLoaded);
    }

    [Fact]
    public void FromScan_takes_the_route_uv_set_or_the_character_set_and_refuses_hop_B_routes()
    {
        TouchG2f();
        Touch("lib/data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Victoria 4/Victoria 4.dsf");
        var scan = DazLibraryScanner.Scan(_temp.File("lib"));

        var v4 = HopASource.FromScan(scan, "v4");
        Assert.EndsWith("Victoria 4.dsf", v4.SourceUvSetPath);
        Assert.Empty(v4.Grafts);

        var character = scan.G2fUvSets.Single(s => s.Name.EndsWith("Victoria 4", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(character.Path, HopASource.FromScan(scan, "g2f", character.Path).SourceUvSetPath);
        Assert.Throws<ArgumentException>(() => HopASource.FromScan(scan, "g2f"));
        Assert.Throws<ArgumentException>(() => HopASource.FromScan(scan, "v4", character.Path));
        Assert.Throws<NotSupportedException>(() => HopASource.FromScan(scan, "g9"));
        var missing = Assert.Throws<InvalidOperationException>(() => HopASource.FromScan(scan, "g3"));
        Assert.Contains("Cayman", missing.Message);
    }
}
