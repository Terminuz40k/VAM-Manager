using System.Globalization;
using System.Text;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-3 hop B on synthetic meshes (no DAZ content). Hop A runs on a 10 × 10 cm square of 2 × 2
/// quads (the G2F stand-in): VaM layout (0.1 + 0.4X, 0.1 + 0.4Y), source layout
/// (0.15 + 0.35X, 0.8 − 0.3Y) in UDIM tile 1001. Hop B's mesh (the G8 stand-in) is another 2 × 2
/// quad square whose base layout (0.1 + 0.4i, 0.1 + 0.4j) holds all of hop A's points; its target
/// layouts are affine too, so the composed UV of every texel is known in closed form.
/// </summary>
public class HopBTests : IDisposable
{
    private const int Resolution = 64;

    private static readonly VamTile Face = new("face", VamTile.FigureMesh, ["Face"]);

    private static readonly TileTable HopATable = new("src", [new SourceMap("m1", ["Face"], [])], [new UdimTile(1001, "m1")], [], []);

    private static readonly TileTable GroupTable = new("grp",
        [new SourceMap("head", ["Face"], ["Head"]), new SourceMap("body", ["Torso"], [])], [], [], ["Mouth Cavity"]);

    private static readonly TileTable UdimTable = new("udim", [], [new UdimTile(1001, "face"), new UdimTile(1003, "body")], [1002], []);

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    // Hop A: VaM texel → grid (X, Y) → source (base-layout) point s.
    private static (double U, double V) HopAPoint(int i)
    {
        double u = (i % Resolution + 0.5) / Resolution, v = 1 - (i / Resolution + 0.5) / Resolution;
        double x = (u - 0.1) / 0.4, y = (v - 0.1) / 0.4;
        return (0.15 + 0.35 * x, 0.8 - 0.3 * y);
    }

    // Hop B mesh grid coordinates of a base-layout point.
    private static (double I, double J) MeshGrid((double U, double V) s) => ((s.U - 0.1) / 0.4, (s.V - 0.1) / 0.4);

    private static (double U, double V) GroupTarget(double i, double j) => (0.3 + 0.2 * i, 0.2 + 0.3 * j);

    // UDIM target: column 0 quads in 1001, column 1 quads in 1003 (seam at i = 1 split by overrides).
    private static (double U, double V) UdimTarget(double i, double j) => ((i < 1 ? 0 : 2) + 0.1 + 0.2 * i, 0.2 + 0.3 * j);

    // The graft covers hidden quad (1, 1): graft vertex (a, b) at grid (1 + a/2, 1 + b/2); target (0.02 + 0.1a, 0.02 + 0.1b).
    private static (double U, double V) GraftTarget(double i, double j) => (0.02 + 0.1 * 2 * (i - 1), 0.02 + 0.1 * 2 * (j - 1));

    private static bool Near(double value, params double[] edges) => edges.Any(e => Math.Abs(value - e) < 0.02);

    private string Folder(string name)
    {
        var folder = _temp.File(name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string Grid(Func<int, int, string> vertex)
    {
        var values = new List<string>();
        for (var y = 0; y <= 2; y++)
        {
            for (var x = 0; x <= 2; x++)
                values.Add(vertex(x, y));
        }
        return string.Join(", ", values);
    }

    private static string Quads(Func<int, int, int> group)
    {
        var polys = new List<string>();
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 2; x++)
                polys.Add($"[0, {group(x, y)}, {y * 3 + x}, {y * 3 + x + 1}, {(y + 1) * 3 + x + 1}, {(y + 1) * 3 + x}]");
        }
        return string.Join(", ", polys);
    }

    private static string Uv(double u, double v) => $"[{F(u)}, {F(v)}]";

    private static string WriteUvSet(string path, int vertexCount, string uvs, string overrides = "")
    {
        File.WriteAllText(path, $$"""
            { "uv_set_library": [ { "id": "{{Path.GetFileNameWithoutExtension(path)}}", "vertex_count": {{vertexCount}},
              "uvs": { "values": [ {{uvs}} ] }, "polygon_vertex_indices": [ {{overrides}} ] } ] }
            """, Encoding.UTF8);
        return path;
    }

    private static string WriteMesh(string path, string id, string groups, string vertices, string polys, string graft = "")
    {
        File.WriteAllText(path, $$"""
            { "geometry_library": [ { "id": "{{id}}",
              "vertices": { "values": [ {{vertices}} ] },
              "polygon_material_groups": { "values": [ {{groups}} ] },
              "polylist": { "values": [ {{polys}} ] }{{graft}} } ] }
            """, Encoding.UTF8);
        return path;
    }

    private HopASource WriteHopA()
    {
        var folder = Folder("a");
        var figure = WriteMesh(Path.Combine(folder, "Figure.dsf"), "Figure", "\"Face\"", Grid((x, y) => $"[{5 * x}, {5 * y}, 0]"), Quads((_, _) => 0));
        var baseSet = WriteUvSet(Path.Combine(folder, "Base.dsf"), 9, Grid((x, y) => Uv(0.1 + 0.4 * x, 0.1 + 0.4 * y)));
        var sourceSet = WriteUvSet(Path.Combine(folder, "Source.dsf"), 9, Grid((x, y) => Uv(0.15 + 0.35 * x, 0.8 - 0.3 * y)));
        return new HopASource(HopATable, figure, baseSet, sourceSet);
    }

    private (string Figure, string BaseSet) WriteMeshB(string folder)
    {
        var figure = WriteMesh(Path.Combine(folder, "Mesh.dsf"), "Mesh", "\"Face\", \"Torso\"", Grid((x, y) => $"[{5 * x}, {5 * y}, 0]"), Quads((_, _) => 0));
        var baseSet = WriteUvSet(Path.Combine(folder, "MeshBase.dsf"), 9, Grid((x, y) => Uv(0.1 + 0.4 * x, 0.1 + 0.4 * y)));
        return (figure, baseSet);
    }

    /// <summary>The G9 stand-in: a group route with one graft over quad (1, 1) whose quad (1, 1) is an ignored group.</summary>
    private HopBSource WriteGroupRoute(HopASource hopA, bool withGraft = true)
    {
        var folder = Folder("b-grp");
        var (figure, baseSet) = WriteMeshB(folder);
        var target = WriteUvSet(Path.Combine(folder, "Target.dsf"), 9, Grid((x, y) => Uv(GroupTarget(x, y).U, GroupTarget(x, y).V)));
        if (!withGraft)
            return new HopBSource(hopA, GroupTable, figure, baseSet, target);

        var graftDir = Path.Combine(folder, "Graft");
        Directory.CreateDirectory(Path.Combine(graftDir, "UV Sets"));
        var graft = WriteMesh(Path.Combine(graftDir, "gg_test.dsf"), "Patch", "\"Head\", \"Mouth Cavity\"",
            Grid((a, b) => $"[{F(5 + 2.5 * a)}, {F(5 + 2.5 * b)}, 0]"), Quads((a, b) => a == 1 && b == 1 ? 1 : 0),
            """
            , "graft": { "vertex_count": 9, "poly_count": 4,
                "vertex_pairs": { "values": [ [0, 4], [2, 5], [8, 8], [6, 7] ] },
                "hidden_polys": { "values": [ 3 ] } }
            """);
        var graftBase = WriteUvSet(Path.Combine(graftDir, "UV Sets", "default.dsf"), 9, Grid((a, b) => Uv(0.5 + 0.2 * a, 0.5 + 0.2 * b)));
        var graftTarget = WriteUvSet(Path.Combine(graftDir, "UV Sets", "Target.dsf"), 9, Grid((a, b) => Uv(0.02 + 0.1 * a, 0.02 + 0.1 * b)));
        return new HopBSource(hopA, GroupTable, figure, baseSet, target, [new LayoutGraftFiles(graft, graftBase, graftTarget)]);
    }

    /// <summary>The G8.1 stand-in: same mesh, a UDIM target layout split at column 1 by per-polygon overrides.</summary>
    private HopBSource WriteUdimRoute(HopASource hopA, TileTable? table = null)
    {
        var folder = Folder("b-udim-" + Guid.NewGuid().ToString("N")[..6]);
        var (figure, baseSet) = WriteMeshB(folder);
        var uvs = Grid((x, y) => Uv(0.1 + 0.2 * x, 0.2 + 0.3 * y));
        // Extra UVs 9..14: vertex (i, j) for i = 1, 2 shifted by two tiles; the right column's quads (1, 3) use them.
        var extra = new List<string>();
        for (var j = 0; j <= 2; j++)
        {
            for (var i = 1; i <= 2; i++)
                extra.Add(Uv(2 + 0.1 + 0.2 * i, 0.2 + 0.3 * j));
        }
        var overrides = new List<string>();
        foreach (var p in new[] { 1, 3 })
        {
            var y = p / 2;
            foreach (var (i, j) in new[] { (1, y), (2, y), (2, y + 1), (1, y + 1) })
                overrides.Add($"[{p}, {j * 3 + i}, {9 + j * 2 + i - 1}]");
        }
        var target = WriteUvSet(Path.Combine(folder, "Target.dsf"), 9, uvs + ", " + string.Join(", ", extra), string.Join(", ", overrides));
        return new HopBSource(hopA, table ?? UdimTable, figure, baseSet, target);
    }

    /// <summary>The same files, nothing parsed yet.</summary>
    private static HopBSource Reopen(HopBSource s) =>
        new(new HopASource(s.HopA.Tiles, s.HopA.Target.GeometryPath, s.HopA.Target.UvSetPath, s.HopA.SourceUvSetPath), s.Tiles,
            s.FigurePath, s.BaseUvSetPath, s.TargetUvSetPath,
            s.Grafts.Select(g => new LayoutGraftFiles(g.GeometryPath, g.BaseUvSetPath, g.TargetUvSetPath)).ToList());

    [Fact]
    public void Group_route_composes_both_hops_into_target_uvs()
    {
        var source = WriteGroupRoute(WriteHopA(), withGraft: false);
        var c = HopB.Compose(HopA.Build(source.HopA, Face, Resolution), source.Lookup(), out var stats);

        // One correspondence in the target layout: the source skin is read once, through these maps.
        Assert.Equal("grp", c.RouteId);
        Assert.Equal(["head", "body"], c.Maps);
        Assert.Equal(0, stats.Missed);
        Assert.Equal(0, stats.Unpainted);
        Assert.True(stats.Texels > 1000);
        double worst = 0;
        for (var i = 0; i < c.TexelCount; i++)
        {
            if (c.Map[i] < 0)
                continue;
            Assert.Equal(0, c.Map[i]);
            Assert.Equal(-1, c.Graft[i]);
            var (gi, gj) = MeshGrid(HopAPoint(i));
            var (eu, ev) = GroupTarget(gi, gj);
            worst = Math.Max(worst, Math.Max(Math.Abs(c.U[i] - eu), Math.Abs(c.V[i] - ev)));
        }
        Assert.True(worst < 1e-5, $"worst UV error {worst}");
        Assert.Equal(stats.Texels, c.MappedTexels);
    }

    [Fact]
    public void Graft_replaces_hidden_polygons_and_ignored_graft_groups_are_unpainted()
    {
        var source = WriteGroupRoute(WriteHopA());
        var hopA = HopA.Build(source.HopA, Face, Resolution);
        var c = HopB.Compose(hopA, source.Lookup(), out var stats);

        Assert.Equal(["gg_test"], c.Grafts);
        int onGraft = 0, inCavity = 0;
        for (var i = 0; i < c.TexelCount; i++)
        {
            if (hopA.Map[i] < 0)
                continue;
            var (gi, gj) = MeshGrid(HopAPoint(i));
            if (Near(gi, 1, 1.5) || Near(gj, 1, 1.5))
                continue;
            if (gi > 1.5 && gj > 1.5)
            {
                // Hidden figure quad under an ignored graft group: unpainted, not snapped to a neighbour.
                inCavity++;
                Assert.Equal(-1, c.Map[i]);
                Assert.True(float.IsNaN(c.U[i]));
                continue;
            }
            var graft = gi > 1 && gj > 1;
            Assert.Equal(0, c.Map[i]);
            Assert.Equal(graft ? 0 : -1, c.Graft[i]);
            var (eu, ev) = graft ? GraftTarget(gi, gj) : GroupTarget(gi, gj);
            if (graft)
                onGraft++;
            Assert.True(Math.Abs(c.U[i] - eu) < 1e-5 && Math.Abs(c.V[i] - ev) < 1e-5, $"texel {i}: ({c.U[i]}, {c.V[i]}) vs ({eu}, {ev})");
        }
        Assert.True(onGraft > 50, $"{onGraft} graft texels");
        Assert.True(inCavity > 10, $"{inCavity} cavity texels");
        Assert.True(stats.Unpainted >= inCavity, $"{stats.Unpainted} unpainted, {inCavity} cavity texels");
        Assert.Equal(0, stats.Missed);
        Assert.Equal(stats.Missed + stats.Unpainted, c.UnmappedTexels);
    }

    [Fact]
    public void Udim_route_picks_the_map_from_the_target_tile_and_keeps_the_offset()
    {
        var source = WriteUdimRoute(WriteHopA());
        var c = HopB.Compose(HopA.Build(source.HopA, Face, Resolution), source.Lookup(), out var stats);

        Assert.Equal(["face", "body"], c.Maps);
        Assert.Equal(0, stats.Missed);
        int left = 0, right = 0;
        for (var i = 0; i < c.TexelCount; i++)
        {
            if (c.Map[i] < 0)
                continue;
            var (gi, gj) = MeshGrid(HopAPoint(i));
            if (Near(gi, 1))
                continue;
            var (eu, ev) = UdimTarget(gi, gj);
            Assert.Equal(gi < 1 ? "face" : "body", c.Maps[c.Map[i]]);
            Assert.True(Math.Abs(c.U[i] - eu) < 1e-5 && Math.Abs(c.V[i] - ev) < 1e-5, $"texel {i}: ({c.U[i]}, {c.V[i]}) vs ({eu}, {ev})");
            if (gi < 1)
                left++;
            else
                right++;
        }
        Assert.True(left > 100 && right > 100);
    }

    [Fact]
    public void Ignored_udim_tiles_are_unpainted_not_missed()
    {
        var table = new TileTable("udim", [], [new UdimTile(1001, "face")], [1003], []);
        var source = WriteUdimRoute(WriteHopA(), table);
        var c = HopB.Compose(HopA.Build(source.HopA, Face, Resolution), source.Lookup(), out var stats);

        Assert.Equal(0, stats.Missed);
        Assert.True(stats.Unpainted > 100);
        Assert.Equal(stats.Unpainted, c.UnmappedTexels);
        Assert.Equal(stats.Texels - stats.Unpainted, c.MappedTexels);
    }

    [Fact]
    public void Same_input_gives_identical_output()
    {
        var source = WriteGroupRoute(WriteHopA());
        var a = HopB.Build(source, Face, Resolution);
        var b = HopB.Build(Reopen(source), Face, Resolution);
        Assert.Equal(a.Map, b.Map);
        Assert.Equal(a.Graft, b.Graft);
        Assert.Equal(a.U, b.U);
        Assert.Equal(a.V, b.V);
    }

    [Fact]
    public void Cache_stores_the_composed_correspondence_and_a_hit_reads_no_dsf()
    {
        var log = new List<string>();
        var cache = new CorrespondenceCache(_temp.File("cache"), log.Add);
        var hopA = WriteHopA();
        var source = WriteGroupRoute(hopA);
        var built = cache.GetOrBuild(source, Face, Resolution);
        Assert.Contains(log, l => l.StartsWith("correspondence cache miss: route src"));
        Assert.Contains(log, l => l.StartsWith("correspondence cache miss: route grp"));

        // A second hop B route on the same hop A reuses hop A's cached tile.
        log.Clear();
        cache.GetOrBuild(WriteUdimRoute(hopA), Face, Resolution);
        Assert.Contains(log, l => l.StartsWith("correspondence cache hit: route src"));
        Assert.Contains(log, l => l.StartsWith("correspondence cache miss: route udim"));

        // A fresh source hits the composed file without parsing any .dsf of either hop.
        log.Clear();
        var again = Reopen(source);
        Assert.True(cache.Contains(again, Face, Resolution));
        var hit = cache.GetOrBuild(again, Face, Resolution);
        Assert.Single(log, l => l.StartsWith("correspondence cache hit: route grp"));
        Assert.False(again.AnyLoaded);
        Assert.Equal(built.Map, hit.Map);
        Assert.Equal(built.Graft, hit.Graft);
        Assert.Equal(built.U, hit.U);
        Assert.Equal(built.Grafts, hit.Grafts);
        Assert.Equal(built.UnmappedTexels, hit.UnmappedTexels);

        // Changing a hop B file is a miss.
        File.SetLastWriteTimeUtc(Path.Combine(_temp.Path, "b-grp", "Target.dsf"), DateTime.UtcNow.AddMinutes(5));
        Assert.False(cache.Contains(again, Face, Resolution));
    }

    [Fact]
    public void Cache_refuses_a_folder_inside_a_hop_b_dsf_folder()
    {
        var source = WriteGroupRoute(WriteHopA());
        Assert.Throws<InvalidOperationException>(() =>
            new CorrespondenceCache(Path.Combine(_temp.Path, "b-grp", "Graft", "cache")).GetOrBuild(source, Face, Resolution));
    }

    [Fact]
    public void Hop_a_output_of_another_route_is_refused()
    {
        var source = WriteGroupRoute(WriteHopA(), withGraft: false);
        var other = HopA.Build(source.HopA, Face, Resolution);
        var renamed = new TileCorrespondence("other", other.Tile, other.Resolution, other.Maps, other.Map, other.U, other.V,
            other.Grafts, other.Graft, other.UnmappedTexels, other.Projection);
        Assert.Throws<ArgumentException>(() => HopB.Compose(renamed, source.Lookup()));
    }

    [Fact]
    public void Hop_a_map_or_graft_indices_out_of_range_are_refused()
    {
        var source = WriteGroupRoute(WriteHopA(), withGraft: false);
        var hopA = HopA.Build(source.HopA, Face, Resolution);
        var i = Array.FindIndex(hopA.Map, m => m >= 0);
        var badMap = (sbyte[])hopA.Map.Clone();
        badMap[i] = (sbyte)hopA.Maps.Count;
        var error = Assert.Throws<ArgumentException>(() => HopB.Compose(new TileCorrespondence(hopA.RouteId, hopA.Tile, hopA.Resolution, hopA.Maps,
            badMap, hopA.U, hopA.V, hopA.Grafts, hopA.Graft, hopA.UnmappedTexels, hopA.Projection), source.Lookup()));
        Assert.Contains($"texel {i} names map", error.Message);
        var badGraft = (sbyte[])hopA.Graft.Clone();
        badGraft[i] = 3;
        Assert.Throws<ArgumentException>(() => HopB.Compose(new TileCorrespondence(hopA.RouteId, hopA.Tile, hopA.Resolution, hopA.Maps,
            hopA.Map, hopA.U, hopA.V, hopA.Grafts, badGraft, hopA.UnmappedTexels, hopA.Projection), source.Lookup()));
    }

    [Fact]
    public void A_map_in_two_udim_tiles_is_refused()
    {
        var table = new TileTable("src", HopATable.Maps, [new UdimTile(1001, "m1"), new UdimTile(1002, "M1")], [], []);
        var hopA = WriteHopA();
        var source = WriteGroupRoute(new HopASource(table, hopA.Target.GeometryPath, hopA.Target.UvSetPath, hopA.SourceUvSetPath), withGraft: false);
        var error = Assert.Throws<InvalidDataException>(() => source.Lookup());
        Assert.Contains("more than one UDIM tile", error.Message);
    }

    [Fact]
    public void A_graft_for_another_figure_is_refused()
    {
        var source = WriteGroupRoute(WriteHopA());
        var graft = source.Grafts[0].GeometryPath;
        File.WriteAllText(graft, File.ReadAllText(graft).Replace("\"vertex_count\": 9", "\"vertex_count\": 10"));
        var fresh = new HopBSource(source.HopA, GroupTable, source.FigurePath, source.BaseUvSetPath, source.TargetUvSetPath,
            [new LayoutGraftFiles(graft, source.Grafts[0].BaseUvSetPath, source.Grafts[0].TargetUvSetPath)]);
        var error = Assert.Throws<InvalidDataException>(() => fresh.Lookup());
        Assert.Contains("not Mesh", error.Message);
    }

    /// <summary>
    /// T11-6a: the composed derivative is hop B's triangle's derivative times hop A's (chain rule),
    /// checked against both written out by hand, with no symmetry that would hide a transposition.
    /// </summary>
    [Fact]
    public void Compose_chains_the_solved_derivatives_of_both_hops()
    {
        // Hop B: target = (0.1 + 0.3u + 0.2v, 0.2 + 0.05u + 0.4v) on two triangles covering tile 1001.
        static (float U, float V) Target(double u, double v) => ((float)(0.1 + 0.3 * u + 0.2 * v), (float)(0.2 + 0.05 * u + 0.4 * v));
        double[] corners = [0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 0, 1];
        var target = new float[12];
        for (var k = 0; k < 6; k++)
            (target[2 * k], target[2 * k + 1]) = Target(corners[2 * k], corners[2 * k + 1]);
        var lookup = new HopBLookup("b", "a", ["t"], [], corners, target, [0, 0], [-1, -1], new Dictionary<string, int> { ["m"] = 0 });
        Assert.True(lookup.Derivative(1, out var j00, out var j01, out var j10, out var j11));
        Assert.Equal(0.3, j00, 6);
        Assert.Equal(0.2, j01, 6);
        Assert.Equal(0.05, j10, 6);
        Assert.Equal(0.4, j11, 6);

        // Hop A: every texel at (0.3, 0.6) with the derivative (∂u/∂u', ∂v/∂u', ∂u/∂v', ∂v/∂v') = (0.5, 0.3, 0.1, 0.7).
        const int n = 4;
        var jacobian = new Half[4 * n * n];
        for (var i = 0; i < n * n; i++)
            (jacobian[4 * i], jacobian[4 * i + 1], jacobian[4 * i + 2], jacobian[4 * i + 3]) = ((Half)0.5, (Half)0.3, (Half)0.1, (Half)0.7);
        var hopA = new TileCorrespondence("a", "face", n, ["m"], new sbyte[n * n], Enumerable.Repeat(0.3f, n * n).ToArray(),
            Enumerable.Repeat(0.6f, n * n).ToArray(), [], Enumerable.Repeat((sbyte)-1, n * n).ToArray(), 0, GraftProjectionStats.None, jacobian);
        var c = HopB.Compose(hopA, lookup);

        // B · A: along u' (0.3·0.5 + 0.2·0.3, 0.05·0.5 + 0.4·0.3), along v' (0.3·0.1 + 0.2·0.7, 0.05·0.1 + 0.4·0.7).
        for (var i = 0; i < n * n; i++)
        {
            Assert.True(c.TryGetSteps(i, out var ax, out var ay, out var bx, out var by));
            Assert.Equal(0.21, ax * n, 3);
            Assert.Equal(0.145, ay * n, 3);
            Assert.Equal(0.17, bx * n, 3);
            Assert.Equal(0.285, by * n, 3);
        }
        // Without hop A's derivative there is none to compose.
        Assert.Null(HopB.Compose(new TileCorrespondence("a", "face", n, ["m"], new sbyte[n * n], hopA.U, hopA.V, [], hopA.Graft, 0, GraftProjectionStats.None), lookup).Jacobian);
    }

    [Fact]
    public void Lookup_refuses_bad_input()
    {
        var maps = new[] { "m" };
        var sourceTiles = new Dictionary<string, int> { ["m"] = 0 };
        double[] good = [0.1, 0.1, 0.9, 0.1, 0.1, 0.9];
        float[] target = [0.1f, 0.1f, 0.9f, 0.1f, 0.1f, 0.9f];
        Assert.Throws<InvalidDataException>(() => new HopBLookup("r", "s", maps, [], [0.1, double.NaN, 0.9, 0.1, 0.1, 0.9], target, [0], [-1], sourceTiles));
        Assert.Throws<InvalidDataException>(() => new HopBLookup("r", "s", maps, [], good, [0.1f, float.PositiveInfinity, 0.9f, 0.1f, 0.1f, 0.9f], [0], [-1], sourceTiles));
        Assert.Throws<InvalidDataException>(() => new HopBLookup("r", "s", maps, [], [-0.9, 0.1, -0.1, 0.1, -0.5, 0.9], target, [0], [-1], sourceTiles));
        Assert.Throws<InvalidDataException>(() => new HopBLookup("r", "s", maps, [], [500.1, 0.1, 500.9, 0.1, 500.1, 0.9], target, [0], [-1], sourceTiles));
        Assert.Throws<ArgumentException>(() => new HopBLookup("r", "s", maps, [], good, target, [1], [-1], sourceTiles));
        Assert.Throws<ArgumentException>(() => new HopBLookup("r", "s", maps, [], good, target, [0], [0], sourceTiles));
        Assert.Throws<ArgumentException>(() => new HopBLookup("r", "s", maps, [], good, target, [0, 0], [-1], sourceTiles));
        Assert.Throws<ArgumentException>(() => new HopBLookup("r", "s", maps, [], good, target, [0], [-1], new Dictionary<string, int> { ["m"] = -1 }));

        var lookup = new HopBLookup("r", "s", maps, [], good, target, [0], [-1], sourceTiles);
        Assert.Equal(HopBHitKind.Miss, lookup.Locate(0, double.NaN, 0.5).Kind);
        Assert.Equal(HopBHitKind.Miss, lookup.Locate(5, 0.2, 0.2).Kind);
        Assert.Equal(HopBHitKind.Miss, lookup.Locate(0, 0.95, 0.95).Kind);
        Assert.Equal(HopBHitKind.Inside, lookup.Locate(0, 0.2, 0.2).Kind);
        // An unpainted triangle (map −1) over a painted one: the painted one wins, even holding the point less firmly.
        var overlap = new HopBLookup("r", "s", maps, [], [0.1, 0.1, 0.9, 0.1, 0.1, 0.9, 0.15, 0.15, 0.5, 0.15, 0.15, 0.5],
            [0.1f, 0.1f, 0.9f, 0.1f, 0.1f, 0.9f, 0f, 0f, 0f, 0f, 0f, 0f], [-1, 0], [-1, -1], sourceTiles);
        Assert.Equal(1, overlap.Locate(0, 0.2, 0.2).Triangle);
        Assert.Equal(0, overlap.Locate(0, 0.2, 0.2).Map);
        Assert.Equal(-1, overlap.Locate(0, 0.6, 0.2).Map);
        Assert.Equal(HopBHitKind.Inside, overlap.Locate(0, 0.6, 0.2).Kind);

        var near = lookup.Locate(0, 0.5, 0.0995);
        Assert.Equal(HopBHitKind.Near, near.Kind);
        Assert.Equal(0.1f, near.V, 1e-6f);
    }
}
