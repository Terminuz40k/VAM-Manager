using System.Globalization;
using System.Text;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests;

public class UvTileMapTests
{
    // A tiny mesh: two Face quads on separate UV islands and one Torso triangle that overlaps the
    // first quad in UV space, the way G2F tiles overlap and only the material group separates them.
    //   quad A: 10 × 10 cm in the z = 0 plane, +x along +u, +y along +v, UV [0.1, 0.4]²
    //   quad B: 20 × 20 cm in the x = 0 plane, +y along +u, +z along +v, UV [0.6, 0.9]²
    //   tri C (Torso): UV over quad A
    private static readonly float[] Positions =
    [
        0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0,
        0, 0, 5, 0, 20, 5, 0, 20, 25, 0, 0, 25,
        0, 0, 50, 1, 0, 50, 0, 1, 50,
    ];

    private static readonly float[] Uvs =
    [
        0.1f, 0.1f, 0.4f, 0.1f, 0.4f, 0.4f, 0.1f, 0.4f,
        0.6f, 0.6f, 0.9f, 0.6f, 0.9f, 0.9f, 0.6f, 0.9f,
        0.05f, 0.05f, 0.45f, 0.05f, 0.05f, 0.45f,
    ];

    private static readonly int[][] Polygons = [[0, 0, 0, 1, 2, 3], [0, 0, 4, 5, 6, 7], [0, 1, 8, 9, 10]];

    private static readonly string[] Groups = ["Face", "Torso"];

    private static readonly VamTile Face = new("face", VamTile.FigureMesh, ["Face"]);

    internal static DsfGeometry Geometry()
    {
        var start = new List<int>();
        var corners = new List<int>();
        foreach (var p in Polygons)
        {
            start.Add(corners.Count);
            corners.AddRange(p.Skip(2));
        }
        start.Add(corners.Count);
        return new DsfGeometry("Tiny", Positions, start.ToArray(), corners.ToArray(), Polygons.Select(_ => 0).ToArray(),
            Polygons.Select(p => p[1]).ToArray(), ["All"], Groups, null, null);
    }

    internal static DsfUvSet UvSet() => new("Base", "Base.dsf", Positions.Length / 3, Uvs, [], [], []);

    [Fact]
    public void DefaultTileTable_MatchesSpec()
    {
        var table = VamTileTable.Default;
        Assert.Equal(["face", "torso", "limbs", "genitals"], table.Tiles.Select(t => t.Name));
        Assert.Equal(["Face", "Lips", "Nostrils"], table["face"].MaterialGroups);
        Assert.Equal(["Ears", "Head", "Hips", "Neck", "Nipples", "Torso"], table["Torso"].MaterialGroups);
        Assert.Equal(7, table["limbs"].MaterialGroups.Count);
        Assert.Equal(VamTile.GenitaliaMesh, table["genitals"].Mesh);
        Assert.Empty(table["genitals"].MaterialGroups);
        Assert.Throws<KeyNotFoundException>(() => table["mouth"]);
    }

    [Fact]
    public void TileTable_LoadsFromFile_AndRejectsGarbage()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("t.json"), """{ "tiles": [ { "name": "x", "materialGroups": [ "A", ], }, ], }""");
        Assert.Equal(["A"], VamTileTable.Load(dir.File("t.json"))["x"].MaterialGroups);
        File.WriteAllText(dir.File("bad.json"), """{ "tiles": 3 }""");
        Assert.Contains("bad.json", Assert.Throws<FormatException>(() => VamTileTable.Load(dir.File("bad.json"))).Message);
    }

    [Fact]
    public void Build_IslandsSurfacesAndOnlyTheTilesGroups()
    {
        var maps = UvTileMapBuilder.Build(Geometry(), UvSet(), Face, 100);

        Assert.Equal(2, maps.IslandCount);
        Assert.Equal(4, maps.TriangleCount); // two quads, the Torso triangle left out
        // Texel centers at (x + 0.5) / 100 inside [0.1, 0.4] → x = 10..39: 30 × 30 texels per quad.
        Assert.Equal(1800, maps.Island.Count(i => i >= 0));
        Assert.Equal(900, maps.Island.Count(i => i == 0));
        Assert.Equal(900, maps.Island.Count(i => i == 1));
        Assert.All(maps.Surface.Where(s => s >= 0), s => Assert.Equal("Face", maps.SurfaceNames[s]));

        // Row 0 is v = 1: quad A (v 0.1..0.4) sits in rows 60..89, quad B (v 0.6..0.9) in rows 10..39.
        Assert.Equal(0, maps.Island[75 * 100 + 25]);
        Assert.Equal(1, maps.Island[25 * 100 + 75]);
        Assert.Equal(-1, maps.Island[50 * 100 + 50]);
        Assert.Equal(-1, maps.Surface[50 * 100 + 50]);
        Assert.Equal(-1, maps.Island[60 * 100 + 9]);
        Assert.Equal(0, maps.Island[60 * 100 + 10]);
        Assert.Equal(0, maps.Island[89 * 100 + 39]);
        Assert.Equal(-1, maps.Island[90 * 100 + 39]);
    }

    [Fact]
    public void Build_EmptyGroupListTakesTheWholeMesh_AndUnknownGroupThrows()
    {
        var all = UvTileMapBuilder.Build(Geometry(), UvSet(), new VamTile("genitals", VamTile.GenitaliaMesh, []), 64);
        Assert.Equal(3, all.IslandCount);
        var e = Assert.Throws<InvalidOperationException>(() =>
            UvTileMapBuilder.Build(Geometry(), UvSet(), new VamTile("limbs", VamTile.FigureMesh, ["Legs"]), 64));
        Assert.Contains("Legs", e.Message);
    }

    [Fact]
    public void PositionAndFrameMaps()
    {
        var maps = UvTileMapBuilder.Build(Geometry(), UvSet(), Face, 100);
        var position = maps.PositionMap();
        var frame = maps.FrameMap();

        // Texel (25, 75): u = 0.255, v = 0.245 → on quad A x = (0.255 − 0.1) / 0.3 × 10 cm.
        var i = 75 * 100 + 25;
        Assert.Equal(0.155f / 0.3f * 10, position[0][i], 3);
        Assert.Equal(0.145f / 0.3f * 10, position[1][i], 3);
        Assert.Equal(0, position[2][i], 4);
        Assert.Equal([1f, 0, 0, 0, 1, 0], Enumerable.Range(0, 6).Select(c => MathF.Round(frame[c][i], 5)));
        // 10 cm over 30 texels.
        Assert.Equal(100f / 30, frame[6][i], 3);

        // Quad B: +U is +y, +V is +z, 20 cm over 30 texels.
        var j = 25 * 100 + 75;
        Assert.Equal([0f, 1, 0, 0, 0, 1], Enumerable.Range(0, 6).Select(c => MathF.Round(frame[c][j], 5)));
        Assert.Equal(200f / 30, frame[6][j], 3);
        Assert.Equal(5 + (0.745f - 0.6f) / 0.3f * 20, position[2][j], 3); // v = 1 − 25.5 / 100
        Assert.Equal((0.755f - 0.6f) / 0.3f * 20, position[1][j], 3);

        Assert.True(maps.TryGetBarycentric(25, 75, out var w0, out var w1, out var w2));
        Assert.Equal(1f, w0 + w1 + w2, 5);
        Assert.All(new[] { w0, w1, w2 }, w => Assert.InRange(w, 0f, 1f));
        Assert.False(maps.TryGetBarycentric(50, 50, out _, out _, out _));
        Assert.Equal(0, frame[6][50 * 100 + 50]);
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        var a = UvTileMapBuilder.Build(Geometry(), UvSet(), Face, 128);
        var b = UvTileMapBuilder.Build(Geometry(), UvSet(), Face, 128);
        Assert.Equal(a.Triangle, b.Triangle);
        Assert.Equal(a.PositionMap()[1], b.PositionMap()[1]);
    }

    [Theory]
    [InlineData(4096, 8)]
    [InlineData(8192, 16)]
    [InlineData(2048, 4)]
    [InlineData(1024, 2)]
    [InlineData(512, 1)]
    [InlineData(256, 1)]
    public void PaddingRadius_Is8TimesScale(int width, int radius) =>
        Assert.Equal(radius, EdgePadding.RadiusFor(width));

    [Theory]
    [InlineData(256, 8)]
    [InlineData(1024, null)]
    [InlineData(512, 3)]
    public void Padding_FillsGutterToRadius_WithoutTouchingIslands(int size, int? explicitRadius)
    {
        var radius = explicitRadius ?? EdgePadding.RadiusFor(size);
        var island = RandomIslands(size, seed: size);
        const float Sentinel = -7f;
        var image = new PlanarImage(size, size, 2);
        for (var i = 0; i < island.Length; i++)
        {
            image[0][i] = island[i] >= 0 ? 0.25f + 0.5f * ((i * 2654435761u) % 1000) / 1000f : Sentinel;
            image[1][i] = island[i] >= 0 ? 0.5f : Sentinel;
        }
        var before = image.Clone();

        EdgePadding.Apply(image, island, radius);

        var distance = ChebyshevDistance(island, size);
        for (var i = 0; i < island.Length; i++)
        {
            if (island[i] >= 0)
            {
                Assert.Equal(BitConverter.SingleToInt32Bits(before[0][i]), BitConverter.SingleToInt32Bits(image[0][i]));
                Assert.Equal(BitConverter.SingleToInt32Bits(before[1][i]), BitConverter.SingleToInt32Bits(image[1][i]));
            }
            else if (distance[i] <= radius)
            {
                Assert.InRange(image[0][i], 0.25f, 0.75f);
                Assert.Equal(0.5f, image[1][i]); // a flat island pads with exactly its value
            }
            else
            {
                Assert.Equal(Sentinel, image[0][i]);
                Assert.Equal(Sentinel, image[1][i]);
            }
        }

        // Same input, same output, whatever the thread timing.
        var again = before.Clone();
        EdgePadding.Apply(again, island, radius);
        Assert.Equal(image[0], again[0]);
    }

    [Fact]
    public void Padding_OnTileMaps_UsesTheirIslandMap()
    {
        var maps = UvTileMapBuilder.Build(Geometry(), UvSet(), Face, 512);
        var image = maps.IslandMask();
        EdgePadding.Apply(image, maps);
        // RadiusFor(512) = 1: each n × n quad grows by one ring to (n + 2) × (n + 2).
        var n = (int)Math.Sqrt(maps.Island.Count(i => i == 0));
        Assert.Equal(n * n, maps.Island.Count(i => i == 0));
        Assert.Equal(2 * (n + 2) * (n + 2), image[0].Count(v => v == 1f));
    }

    private static int[] RandomIslands(int size, int seed)
    {
        var random = new Random(seed);
        var island = new int[size * size];
        Array.Fill(island, -1);
        for (var k = 0; k < 12; k++)
        {
            int cx = random.Next(size), cy = random.Next(size), r = random.Next(size / 20, size / 6);
            for (var y = Math.Max(0, cy - r); y < Math.Min(size, cy + r); y++)
            {
                for (var x = Math.Max(0, cx - r); x < Math.Min(size, cx + r); x++)
                {
                    if ((x - cx) * (x - cx) + (y - cy) * (y - cy) < r * r)
                        island[y * size + x] = k;
                }
            }
        }
        return island;
    }

    /// <summary>Brute-force two-pass Chebyshev distance to the nearest island texel.</summary>
    private static int[] ChebyshevDistance(int[] island, int size)
    {
        const int Far = int.MaxValue / 2;
        var row = new int[island.Length];
        for (var y = 0; y < size; y++)
        {
            var last = -Far;
            for (var x = 0; x < size; x++)
            {
                if (island[y * size + x] >= 0)
                    last = x;
                row[y * size + x] = x - last;
            }
            last = Far + size;
            for (var x = size - 1; x >= 0; x--)
            {
                if (island[y * size + x] >= 0)
                    last = x;
                row[y * size + x] = Math.Min(row[y * size + x], last - x);
            }
        }
        // Chebyshev: min over rows y' of max(|y − y'|, horizontal distance in row y').
        var result = new int[island.Length];
        Parallel.For(0, size, y =>
        {
            for (var x = 0; x < size; x++)
            {
                var best = Far;
                for (var dy = 0; dy < best && dy < size; dy++)
                {
                    if (y - dy >= 0)
                        best = Math.Min(best, Math.Max(dy, row[(y - dy) * size + x]));
                    if (y + dy < size)
                        best = Math.Min(best, Math.Max(dy, row[(y + dy) * size + x]));
                }
                result[y * size + x] = best;
            }
        });
        return result;
    }

    // ---- cache ----

    private static (string Geometry, string UvSet) WriteDsf(string folder)
    {
        Directory.CreateDirectory(folder);
        static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        var vertices = string.Join(", ", Enumerable.Range(0, Positions.Length / 3)
            .Select(v => $"[{F(Positions[3 * v])}, {F(Positions[3 * v + 1])}, {F(Positions[3 * v + 2])}]"));
        var polys = string.Join(", ", Polygons.Select(p => "[" + string.Join(", ", p) + "]"));
        var uvs = string.Join(", ", Enumerable.Range(0, Uvs.Length / 2).Select(i => $"[{F(Uvs[2 * i])}, {F(Uvs[2 * i + 1])}]"));
        var geometry = Path.Combine(folder, "Tiny.dsf");
        var uvSet = Path.Combine(folder, "Base.dsf");
        File.WriteAllText(geometry, $$"""
            { "geometry_library": [ { "id": "Tiny",
              "vertices": { "values": [ {{vertices}} ] },
              "polygon_material_groups": { "values": [ "Face", "Torso" ] },
              "polylist": { "values": [ {{polys}} ] } } ] }
            """, Encoding.UTF8);
        File.WriteAllText(uvSet, $$"""
            { "uv_set_library": [ { "id": "Base", "vertex_count": {{Positions.Length / 3}},
              "uvs": { "values": [ {{uvs}} ] }, "polygon_vertex_indices": [] } ] }
            """, Encoding.UTF8);
        return (geometry, uvSet);
    }

    [Fact]
    public void Cache_MissBuildsAndSaves_HitReadsNoDsf()
    {
        using var dir = new TempDir();
        var (geometryPath, uvPath) = WriteDsf(dir.File("daz"));
        var cache = new UvMapCache(dir.File("cache"));

        var first = new UvMapSource(geometryPath, uvPath);
        Assert.False(cache.Contains(first, Face, 64));
        var built = cache.GetOrBuild(first, Face, 64);
        Assert.True(first.AnyLoaded);
        Assert.Single(Directory.GetFiles(dir.File("cache")));
        Assert.Equal(["Base.dsf", "Tiny.dsf"], Directory.GetFiles(dir.File("daz")).Select(Path.GetFileName).Order());

        var second = new UvMapSource(geometryPath, uvPath);
        Assert.True(cache.Contains(second, Face, 64));
        var hit = cache.GetOrBuild(second, Face, 64);
        Assert.False(second.AnyLoaded);
        Assert.Equal(built.Triangle, hit.Triangle);
        Assert.Equal(built.Island, hit.Island);
        Assert.Equal(built.Surface, hit.Surface);
        Assert.Equal(built.SurfaceNames, hit.SurfaceNames);
        Assert.Equal(built.IslandCount, hit.IslandCount);
        Assert.Equal(built.TexelSizeMm, hit.TexelSizeMm);
        Assert.Equal(built.FrameV, hit.FrameV);
        Assert.Equal(built.PositionMap()[0], hit.PositionMap()[0]);

        // Another resolution or tile is another entry.
        cache.GetOrBuild(second, Face, 32);
        cache.GetOrBuild(second, new VamTile("torso", VamTile.FigureMesh, ["Torso"]), 64);
        Assert.Equal(3, Directory.GetFiles(dir.File("cache")).Length);
    }

    [Fact]
    public void Cache_ChangedSourceMisses_DamagedFileRebuilds()
    {
        using var dir = new TempDir();
        var (geometryPath, uvPath) = WriteDsf(dir.File("daz"));
        var cache = new UvMapCache(dir.File("cache"));
        cache.GetOrBuild(new UvMapSource(geometryPath, uvPath), Face, 64);

        File.SetLastWriteTimeUtc(uvPath, File.GetLastWriteTimeUtc(uvPath).AddMinutes(1));
        var changed = new UvMapSource(geometryPath, uvPath);
        Assert.False(cache.Contains(changed, Face, 64));
        cache.GetOrBuild(changed, Face, 64);

        var file = cache.PathFor(changed, Face, 64, out _);
        var bytes = File.ReadAllBytes(file);
        File.WriteAllBytes(file, bytes[..(bytes.Length / 2)]);
        var damaged = new UvMapSource(geometryPath, uvPath);
        Assert.False(cache.Contains(damaged, Face, 64));
        var rebuilt = cache.GetOrBuild(damaged, Face, 64);
        Assert.True(damaged.AnyLoaded);
        Assert.Equal(2, rebuilt.IslandCount);
        Assert.True(cache.Contains(new UvMapSource(geometryPath, uvPath), Face, 64));
    }

    [Theory]
    [InlineData("daz")]           // the .dsf folder
    [InlineData("daz/cache")]     // inside it
    [InlineData(".")]             // a folder that contains it (the library root)
    public void Cache_RefusesFoldersOverlappingTheDsfFolder(string folder)
    {
        using var dir = new TempDir();
        var (geometryPath, uvPath) = WriteDsf(dir.File("daz"));
        var cache = new UvMapCache(Path.Combine(dir.Path, folder));
        Assert.Throws<InvalidOperationException>(() => cache.GetOrBuild(new UvMapSource(geometryPath, uvPath), Face, 16));
    }

    [Fact]
    public void Cache_AnyFlippedBitRebuildsInsteadOfThrowingOrLying()
    {
        using var dir = new TempDir();
        var (geometryPath, uvPath) = WriteDsf(dir.File("daz"));
        var cache = new UvMapCache(dir.File("cache"));
        var good = cache.GetOrBuild(new UvMapSource(geometryPath, uvPath), Face, 32);
        var file = cache.PathFor(new UvMapSource(geometryPath, uvPath), Face, 32, out _);
        var original = File.ReadAllBytes(file);
        var random = new Random(5);
        for (var trial = 0; trial < 100; trial++)
        {
            var bytes = (byte[])original.Clone();
            var bit = random.Next(bytes.Length * 8);
            bytes[bit / 8] ^= (byte)(1 << (bit % 8));
            File.WriteAllBytes(file, bytes);
            var source = new UvMapSource(geometryPath, uvPath);
            var maps = cache.GetOrBuild(source, Face, 32);
            Assert.True(source.AnyLoaded, $"bit {bit}: a damaged file was used");
            Assert.Equal(good.Triangle, maps.Triangle);
        }
    }

    [Fact]
    public void Build_RefusesTrianglesOutsideUdimTile0_ButKeepsCornersOnTheEdge()
    {
        var geometry = Geometry();
        var onEdge = (float[])Uvs.Clone();
        onEdge[2] = 1f; // quad A's second corner exactly on the right edge: still tile 0
        UvTileMapBuilder.Build(geometry, new DsfUvSet("Base", "Base.dsf", Positions.Length / 3, onEdge, [], [], []), Face, 16);

        var shifted = (float[])Uvs.Clone();
        for (var i = 0; i < 8; i += 2)
            shifted[i] += 2f; // quad A in UDIM tile 2
        var ex = Assert.Throws<InvalidOperationException>(() =>
            UvTileMapBuilder.Build(geometry, new DsfUvSet("Base", "Base.dsf", Positions.Length / 3, shifted, [], [], []), Face, 16));
        Assert.Contains("UDIM tile 2", ex.Message);
    }
}
