using System.Globalization;
using System.Text;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests;

/// <summary>
/// The seam table on a tiny made-up mesh: a 2 × 2 grid of 10 cm quads in the z = 0 plane (x from
/// −10 to 10, y from 0 to 20), plus a Torso triangle on top, an Eyes triangle (no tile) on the
/// right, and optionally a genitalia graft welded to the top edge.
/// </summary>
/// <remarks>
/// <code>
///   v9        P4 Torso triangle (v6, v7, v9), hidden by the graft
///  v6--v7--v8
///  |P2 |P3 |  P5 Eyes (v8, v5, v10)
///  v3--v4--v5
///  |P0 |P1 |
///  v0--v1--v2
/// </code>
/// P0 is Face; the rest is Torso. Seams: v1–v4 and v3–v4 (face|torso), v4–v7 (a UV cut inside the
/// torso tile). v4–v5 is shared with the same UVs (no seam); v5–v8 touches the Eyes triangle,
/// which is in no tile (no seam).
/// </remarks>
public class SeamTableTests
{
    internal static readonly float[] Positions =
    [
        -10, 0, 0, 0, 0, 0, 10, 0, 0,
        -10, 10, 0, 0, 10, 0, 10, 10, 0,
        -10, 20, 0, 0, 20, 0, 10, 20, 0,
        -5, 30, 0, 20, 15, 0,
    ];

    // UV per vertex (0..10), then the seam UVs the overrides use (11..15).
    internal static readonly float[] Uvs =
    [
        0.1f, 0.1f, 0.3f, 0.1f, 0.5f, 0.1f,
        0.1f, 0.3f, 0.3f, 0.3f, 0.5f, 0.3f,
        0.1f, 0.5f, 0.3f, 0.5f, 0.5f, 0.5f,
        0.2f, 0.7f, 0.7f, 0.7f,
        0.35f, 0.1f, 0.35f, 0.3f, 0.1f, 0.32f, 0.28f, 0.32f, 0.28f, 0.5f,
    ];

    // [polygon group, material group, vertices...]; material groups: 0 Face, 1 Torso, 2 Eyes.
    internal static readonly int[][] Polygons =
    [
        [0, 0, 0, 1, 4, 3],
        [0, 1, 1, 2, 5, 4],
        [0, 1, 3, 4, 7, 6],
        [0, 1, 4, 5, 8, 7],
        [0, 1, 6, 7, 9],
        [0, 2, 8, 5, 10],
    ];

    // [polygon, vertex, uv]
    internal static readonly int[][] Overrides =
    [
        [1, 1, 11], [1, 4, 12], [3, 4, 12],
        [2, 3, 13], [2, 4, 14], [2, 7, 15], [4, 7, 15],
    ];

    // Lips and Nostrils are unused; they let the real tile table's face tile build from this mesh.
    internal static readonly string[] Groups = ["Face", "Torso", "Eyes", "Lips", "Nostrils"];

    internal static readonly VamTileTable Tiles = VamTileTable.Load(new MemoryStream(Encoding.UTF8.GetBytes("""
        { "tiles": [
          { "name": "face", "materialGroups": [ "Face" ] },
          { "name": "torso", "materialGroups": [ "Torso" ] },
          { "name": "limbs", "materialGroups": [ "Legs" ] },
          { "name": "genitals", "mesh": "genitalia", "materialGroups": [] } ] }
        """)), "test tiles");

    internal static DsfGeometry Geometry()
    {
        var (start, corners) = Flatten(Polygons);
        return new DsfGeometry("Tiny", Positions, start, corners, Polygons.Select(p => p[0]).ToArray(),
            Polygons.Select(p => p[1]).ToArray(), ["All"], Groups, null, null);
    }

    internal static DsfUvSet UvSet() => new("Base", "Base.dsf", Positions.Length / 3, Uvs,
        Overrides.Select(o => o[0]).ToArray(), Overrides.Select(o => o[1]).ToArray(), Overrides.Select(o => o[2]).ToArray());

    /// <summary>A graft quad welded to v7 and v6 that hides P4.</summary>
    internal static (DsfGeometry Geometry, DsfUvSet UvSet) Genitalia()
    {
        float[] positions = [0, 20, 0, -10, 20, 0, -10, 30, 5, 0, 30, 5];
        var graft = new DsfGraft(Positions.Length / 3, Polygons.Length, [0, 1], [7, 6], [4]);
        var geometry = new DsfGeometry("Graft", positions, [0, 4], [0, 1, 2, 3], [0], [0], ["All"], ["Genitalia"], null, graft);
        return (geometry, new DsfUvSet("Graft UV", "Graft.dsf", 4, [0.6f, 0.6f, 0.2f, 0.6f, 0.2f, 0.9f, 0.6f, 0.9f], [], [], []));
    }

    private static (int[] Start, int[] Corners) Flatten(int[][] polygons)
    {
        var start = new List<int>();
        var corners = new List<int>();
        foreach (var p in polygons)
        {
            start.Add(corners.Count);
            corners.AddRange(p.Skip(2));
        }
        start.Add(corners.Count);
        return (start.ToArray(), corners.ToArray());
    }

    [Fact]
    public void FindsTheCutEdges_NamesThem_AndSamplesAboutOneTexelApart()
    {
        var table = SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 100);

        Assert.Equal(["face|torso/right", "torso:Torso|Torso"], table.Seams.Select(s => s.Label));
        var neck = table.Seams[0];
        Assert.Equal("face|torso", neck.Name);
        Assert.Null(neck.Part);
        Assert.Equal(Seam.Right, neck.Side); // centered at x = −2.5 cm
        Assert.Equal(("face", "torso"), (table.TileNames[neck.TileA], table.TileNames[neck.TileB]));
        Assert.Equal(2, neck.EdgeCount);
        Assert.Equal(200, neck.LengthMm, 3);
        // Each 0.2-long edge at 100 texels per unit: 20 samples.
        Assert.Equal(40, neck.SampleCount);

        var cut = table.Seams[1];
        Assert.Equal(Seam.Center, cut.Side);
        Assert.False(cut.CrossTile);
        // Side B (P3) runs from (0.35, 0.3) to (0.3, 0.5): 0.206 long, so 21 samples.
        Assert.Equal(21, cut.SampleCount);
        Assert.Equal(61, table.SampleCount);
        Assert.All(table.SamplesOf(cut), i => Assert.NotEqual(table.IslandA[i], table.IslandB[i]));
        Assert.All(table.SamplesOf(neck), i => Assert.Equal(("Face", "Torso"), (table.SurfaceNames[table.SurfaceA[i]], table.SurfaceNames[table.SurfaceB[i]])));

        // Arc length rises along the chain from its lowest end vertex (v1) and stays within the seam.
        var arcs = table.SamplesOf(neck).Select(i => table.ArcLengthMm[i]).ToArray();
        Assert.Equal(2.5f, arcs[0], 3);
        Assert.Equal(197.5f, arcs[^1], 3);
        Assert.True(arcs.Zip(arcs.Skip(1)).All(p => p.Second > p.First));
        Assert.Equal(0.25f, table.PositionCm[1], 3); // the first sample is half a step (of 0.5 cm) from v1 at y = 0
    }

    [Fact]
    public void EverySamplePair_IsTheSame3DPoint_ThroughTheTileMaps()
    {
        var (graft, graftUv) = Genitalia();
        var table = SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 100, graft, graftUv);
        var maps = new Dictionary<string, UvTileMaps>
        {
            ["face"] = UvTileMapBuilder.Build(Geometry(), UvSet(), Tiles["face"], 100),
            ["torso"] = UvTileMapBuilder.Build(Geometry(), UvSet(), Tiles["torso"], 100),
            ["genitals"] = UvTileMapBuilder.Build(graft, graftUv, Tiles["genitals"], 100),
        };

        var (worst, ambiguous) = MaxPairDistanceMm(table, maps);
        Assert.True(worst < 0.1f, $"worst pair {worst} mm apart");
        Assert.Equal(0, ambiguous);
        // The stored position is that point too.
        for (var i = 0; i < table.SampleCount; i++)
        {
            Assert.True(maps[table.TileNames[table.TileA[i]]].TryGetPosition(table.UvA[2 * i], table.UvA[2 * i + 1], out var x, out var y, out var z));
            Assert.True(DistanceMm((x, y, z), (table.PositionCm[3 * i], table.PositionCm[3 * i + 1], table.PositionCm[3 * i + 2])) < 0.1f);
        }
    }

    /// <summary>
    /// The largest 3D distance (mm) between the two sides of any sample, each side found through its
    /// own tile's maps (T2-3), not through the seam table's own arithmetic; and how many samples sit
    /// where a tile's UVs overlap. There a UV point lies on more than one triangle, and the pair
    /// counts as matched when some triangle under side A and some triangle under side B agree.
    /// </summary>
    internal static (float WorstMm, int Ambiguous) MaxPairDistanceMm(SeamTable table, IReadOnlyDictionary<string, UvTileMaps> maps)
    {
        var worst = 0f;
        var ambiguous = 0;
        for (var i = 0; i < table.SampleCount; i++)
        {
            var a = maps[table.TileNames[table.TileA[i]]];
            var b = maps[table.TileNames[table.TileB[i]]];
            float ua = table.UvA[2 * i], va = table.UvA[2 * i + 1], ub = table.UvB[2 * i], vb = table.UvB[2 * i + 1];
            var onA = a.TrianglesAt(ua, va);
            var onB = b.TrianglesAt(ub, vb);
            Assert.True(onA.Count > 0, $"sample {i}: side A not on tile {a.Tile}");
            Assert.True(onB.Count > 0, $"sample {i}: side B not on tile {b.Tile}");
            if (onA.Count > 1 && DistinctPositions(a, onA, ua, va) || onB.Count > 1 && DistinctPositions(b, onB, ub, vb))
                ambiguous++;
            var best = float.MaxValue;
            foreach (var ta in onA)
            {
                foreach (var tb in onB)
                    best = Math.Min(best, DistanceMm(a.PositionOn(ta, ua, va), b.PositionOn(tb, ub, vb)));
            }
            worst = Math.Max(worst, best);
        }
        return (worst, ambiguous);
    }

    private static bool DistinctPositions(UvTileMaps maps, IReadOnlyList<int> triangles, float u, float v) =>
        triangles.Any(t => DistanceMm(maps.PositionOn(t, u, v), maps.PositionOn(triangles[0], u, v)) > 0.1f);

    private static float DistanceMm((float X, float Y, float Z) p, (float X, float Y, float Z) q) =>
        MathF.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y) + (p.Z - q.Z) * (p.Z - q.Z)) * 10f;

    [Fact]
    public void GenitaliaGraft_AddsTorsoGenitalsSeam_AndHidesThePolygonItReplaces()
    {
        var (graft, graftUv) = Genitalia();
        var table = SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 100, graft, graftUv);

        var seam = Assert.Single(table.Named("torso|genitals"));
        Assert.Equal(1, seam.EdgeCount);
        Assert.Equal(100, seam.LengthMm, 3);
        Assert.Equal(40, seam.SampleCount); // the graft side is 0.4 long
        Assert.Equal("Genitalia", table.SurfaceNames[table.SurfaceB[seam.SampleStart]]);
        Assert.Equal(["Face", "Torso", "Eyes", "Lips", "Nostrils", "Genitalia"], table.SurfaceNames);
        // The figure seams are unchanged.
        Assert.Equal(61, table.SampleCount - seam.SampleCount);

        var other = new DsfGraft(5, 2, [], [], []);
        var wrong = new DsfGeometry("Graft", graft.Positions, graft.PolygonStart, graft.CornerVertices, graft.PolygonGroup, graft.MaterialGroup,
            graft.PolygonGroups, graft.MaterialGroups, null, other);
        Assert.Throws<InvalidOperationException>(() => SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 100, wrong, graftUv));
        Assert.Throws<ArgumentException>(() => SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 100, graft, null));
    }

    [Fact]
    public void IslandIds_MatchTheTileMaps()
    {
        var table = SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 100);
        var torso = UvTileMapBuilder.Build(Geometry(), UvSet(), Tiles["torso"], 100);
        var t = table.TileIndex("torso");
        for (var i = 0; i < table.SampleCount; i++)
        {
            if (table.TileB[i] != t)
                continue;
            Assert.True(torso.TryLocate(table.UvB[2 * i], table.UvB[2 * i + 1], out var triangle, out _, out _, out _));
            Assert.Equal(torso.TriangleIsland[triangle], table.IslandB[i]);
        }
    }

    [Fact]
    public void Build_IsDeterministic_AndScalesWithResolution()
    {
        var a = SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 256);
        var b = SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 256);
        Assert.Equal(a.UvA, b.UvA);
        Assert.Equal(a.UvB, b.UvB);
        Assert.Equal(a.ArcLengthMm, b.ArcLengthMm);
        Assert.Equal(a.Seams, b.Seams);
        Assert.Equal(52 + 52 + 53, a.SampleCount); // ceil(0.2 × 256), ceil(0.206 × 256)
    }

    [Fact]
    public void Naming_RulesFromData_FirstMatchWins_AnyOrder()
    {
        var naming = SeamNaming.Load(new MemoryStream(Encoding.UTF8.GetBytes("""
            { "rules": [
              { "tiles": [ "torso", "face" ], "surfaces": [ "Torso", "Face" ], "name": "face|torso", "part": "neck", "color": "#ff0000", },
              { "crossTile": false, "name": "{tileA}:{surfaceA}|{surfaceB}" },
            ] }
            """)), "rules");
        var table = SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 100, naming: naming);
        Assert.Equal(["face|torso/neck/right", "torso:Torso|Torso"], table.Seams.Select(s => s.Label));
        Assert.Equal("#ff0000", table.Seams[0].Color);
        Assert.Equal((naming.Rules.Count, "x|y", null), naming.Resolve("x", "y", "A", "B")); // no rule: generic name
        Assert.NotEqual(naming.Signature, SeamNaming.Default.Signature);

        var spec = SeamNaming.Default;
        Assert.Equal("face|torso", spec.Resolve("face", "torso", "Face", "Neck").Name);
        Assert.Equal("neck", spec.Resolve("face", "torso", "Face", "Neck").Part);
        Assert.Equal("torso|limbs", spec.Resolve("torso", "limbs", "Torso", "Shoulders").Name);
        Assert.Equal("hip", spec.Resolve("torso", "limbs", "Hips", "Legs").Part);
        Assert.Equal("torso|genitals", spec.Resolve("torso", "genitals", "Torso", "Genitalia").Name);
        Assert.Equal("limbs:Legs|Legs", spec.Resolve("limbs", "limbs", "Legs", "Legs").Name);
        Assert.Throws<FormatException>(() => SeamNaming.Load(new MemoryStream("""{ "rules": [ { "tiles": [ "a" ], "name": "x" } ] }"""u8.ToArray()), "bad"));
    }

    [Fact]
    public void TryLocate_FindsBorderPoints_AndRejectsTheGutter()
    {
        var face = UvTileMapBuilder.Build(Geometry(), UvSet(), Tiles["face"], 100);
        Assert.True(face.TryGetPosition(0.3f, 0.2f, out var x, out var y, out var z)); // on P0's right edge
        Assert.Equal(0, x, 4);
        Assert.Equal(5, y, 4);
        Assert.Equal(0, z, 4);
        Assert.False(face.TryGetPosition(0.31f, 0.2f, out _, out _, out _));
        Assert.False(face.TryGetPosition(0.9f, 0.9f, out _, out _, out _));
    }

    // ---- cache ----

    internal static (string Geometry, string UvSet) WriteDsf(string folder)
    {
        Directory.CreateDirectory(folder);
        static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        var vertices = string.Join(", ", Enumerable.Range(0, Positions.Length / 3)
            .Select(v => $"[{F(Positions[3 * v])}, {F(Positions[3 * v + 1])}, {F(Positions[3 * v + 2])}]"));
        var polys = string.Join(", ", Polygons.Select(p => "[" + string.Join(", ", p) + "]"));
        var uvs = string.Join(", ", Enumerable.Range(0, Uvs.Length / 2).Select(i => $"[{F(Uvs[2 * i])}, {F(Uvs[2 * i + 1])}]"));
        var overrides = string.Join(", ", Overrides.Select(o => "[" + string.Join(", ", o) + "]"));
        var groups = string.Join(", ", Groups.Select(g => $"\"{g}\""));
        var geometry = Path.Combine(folder, "Tiny.dsf");
        var uvSet = Path.Combine(folder, "Base.dsf");
        File.WriteAllText(geometry, $$"""
            { "geometry_library": [ { "id": "Tiny",
              "vertices": { "values": [ {{vertices}} ] },
              "polygon_material_groups": { "values": [ {{groups}} ] },
              "polylist": { "values": [ {{polys}} ] } } ] }
            """, Encoding.UTF8);
        File.WriteAllText(uvSet, $$"""
            { "uv_set_library": [ { "id": "Base", "vertex_count": {{Positions.Length / 3}},
              "uvs": { "values": [ {{uvs}} ] }, "polygon_vertex_indices": [ {{overrides}} ] } ] }
            """, Encoding.UTF8);
        return (geometry, uvSet);
    }

    [Fact]
    public void Cache_MissBuilds_HitReadsNoDsf_ChangesMiss()
    {
        using var dir = new TempDir();
        var (geometryPath, uvPath) = WriteDsf(dir.File("daz"));
        var cache = new SeamTableCache(dir.File("cache"));

        var first = new UvMapSource(geometryPath, uvPath);
        Assert.False(cache.Contains(first, Tiles, 100));
        var built = cache.GetOrBuild(first, Tiles, 100);
        Assert.True(first.AnyLoaded);
        Assert.Equal(61, built.SampleCount);

        var second = new UvMapSource(geometryPath, uvPath);
        var hit = cache.GetOrBuild(second, Tiles, 100);
        Assert.False(second.AnyLoaded);
        Assert.Equal(built.Seams, hit.Seams);
        Assert.Equal(built.TileNames, hit.TileNames);
        Assert.Equal(built.SurfaceNames, hit.SurfaceNames);
        Assert.Equal(built.UvA, hit.UvA);
        Assert.Equal(built.UvB, hit.UvB);
        Assert.Equal(built.ArcLengthMm, hit.ArcLengthMm);
        Assert.Equal(built.IslandB, hit.IslandB);
        Assert.Equal(built.PositionCm, hit.PositionCm);
        Assert.Equal(built.SampleSeam, hit.SampleSeam);

        // Another resolution, naming rules or source file is another entry.
        Assert.False(cache.Contains(second, Tiles, 50));
        var naming = SeamNaming.Load(new MemoryStream("""{ "rules": [ { "name": "x" } ] }"""u8.ToArray()), "x");
        Assert.False(cache.Contains(second, Tiles, 100, naming: naming));
        File.SetLastWriteTimeUtc(uvPath, File.GetLastWriteTimeUtc(uvPath).AddMinutes(1));
        Assert.False(cache.Contains(new UvMapSource(geometryPath, uvPath), Tiles, 100));

        Assert.Throws<InvalidOperationException>(() => new SeamTableCache(dir.File("daz")).GetOrBuild(second, Tiles, 100));
    }

    [Fact]
    public void Cache_RefusesFoldersThatOverlapTheDazFolder()
    {
        using var dir = new TempDir();
        var (geometryPath, uvPath) = WriteDsf(dir.File("daz"));
        var source = new UvMapSource(geometryPath, uvPath);
        foreach (var folder in new[] { dir.Path, dir.File("daz") + Path.DirectorySeparatorChar, Path.Combine(dir.File("daz"), "cache") })
            Assert.Throws<InvalidOperationException>(() => new SeamTableCache(folder).GetOrBuild(source, Tiles, 100));
        Assert.False(Directory.Exists(Path.Combine(dir.File("daz"), "cache")));
    }

    [Fact]
    public void Cache_DamagedFile_IsRebuilt_NeverWrongData()
    {
        using var dir = new TempDir();
        var (geometryPath, uvPath) = WriteDsf(dir.File("daz"));
        var cache = new SeamTableCache(dir.File("cache"));
        var built = cache.GetOrBuild(new UvMapSource(geometryPath, uvPath), Tiles, 100);
        var path = Directory.GetFiles(dir.File("cache")).Single();
        var good = File.ReadAllBytes(path);

        // Every single-byte flip and a few truncations: always a miss (rebuilt from the .dsf).
        var damaged = new List<byte[]>();
        for (var i = 0; i < good.Length; i++)
        {
            var copy = (byte[])good.Clone();
            copy[i] ^= 0x5A;
            damaged.Add(copy);
        }
        damaged.Add(good[..(good.Length / 2)]);
        damaged.Add(good[..8]);
        damaged.Add([]);
        foreach (var bytes in damaged)
        {
            File.WriteAllBytes(path, bytes);
            var source = new UvMapSource(geometryPath, uvPath);
            Assert.False(cache.Contains(source, Tiles, 100));
            var rebuilt = cache.GetOrBuild(source, Tiles, 100);
            Assert.True(source.AnyLoaded);
            Assert.Equal(built.UvA, rebuilt.UvA);
        }
    }

    [Fact]
    public void Validate_RefusesOutOfRangeIndices()
    {
        var table = SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 100);
        table.Validate();
        table.TileA[0] = table.TileNames.Length;
        Assert.Throws<InvalidDataException>(table.Validate);
        table.TileA[0] = 0;
        table.SurfaceB[^1] = -1;
        Assert.Throws<InvalidDataException>(table.Validate);
    }

    // ---- uv-wire ----

    [Fact]
    public void UvWire_DrawsOutlinesWiresAndSeams_NotDiagonals()
    {
        var table = SeamTableBuilder.Build(Geometry(), UvSet(), Tiles, 100);
        var face = UvTileMapBuilder.Build(Geometry(), UvSet(), Tiles["face"], 100);
        var style = new UvWireStyle();
        var image = UvWire.Render(face, table, style: style);

        (float, float, float) At(int x, int y) => (image[0][y * 100 + x], image[1][y * 100 + x], image[2][y * 100 + x]);
        // P0 spans u, v 0.1..0.3: pixel x = u·100 − 0.5, row = (1 − v)·100 − 0.5.
        Assert.Equal(style.OutlineColor, At(10, 80)); // left edge (u 0.1): outline, no seam
        Assert.Equal(UvWire.ParseColor("#e01e1e"), At(29, 80)); // right edge (u 0.3): face|torso seam on top
        Assert.Equal((0.93f, 0.93f, 0.93f), At(20, 80)); // island inside: no diagonal drawn
        Assert.Equal((0.93f, 0.93f, 0.93f), At(15, 85)); // diagonal (0.1, 0.1)–(0.3, 0.3) would pass here
        Assert.Equal((1f, 1f, 1f), At(60, 20)); // gutter

        var plain = UvWire.Render(face, null, PlanarImage.FromPlanes(100, 100, Enumerable.Repeat(0.5f, 10000).ToArray()));
        Assert.Equal(0.5f, plain[1][50 * 100 + 50]);
        Assert.Equal(style.OutlineColor!.Value.Item1, plain[0][80 * 100 + 30]); // u 0.3 is pixel 29.5, drawn at 30
        Assert.Throws<ArgumentException>(() => UvWire.Render(face, null, new PlanarImage(10, 10, 3)));
    }

    [Fact]
    public void UvWireJob_WritesTheOverlay_AndIsRepeatable()
    {
        using var dir = new TempDir();
        var (geometryPath, uvPath) = WriteDsf(dir.File("daz"));
        var job = new JobFile
        {
            Type = UvWireJob.TypeName,
            Inputs = [geometryPath, uvPath],
            Output = dir.File("out"),
        };
        job.Parameters["tile"] = "face";
        job.Parameters["resolution"] = 64;
        job.Parameters["cache"] = dir.File("cache");

        var first = JobRunner.Run(job, dir.Path);
        var png = Assert.Single(first.Files, f => f.Path.EndsWith(".png", StringComparison.Ordinal));
        Assert.StartsWith("face_uvwire_", Path.GetFileName(png.Path));
        var image = ImageIO.Load(png.Path).Image;
        Assert.Equal(64, image.Width);
        Assert.NotEmpty(Directory.GetFiles(dir.File("cache")));
        var second = JobRunner.Run(job, dir.Path); // now from the cache: the same bytes
        Assert.All(second.Files, f => Assert.False(f.Written));

        job.Parameters["tile"] = "genitals";
        Assert.Contains("genitalia", Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path)).Message);
        job.Parameters["tile"] = "mouth";
        Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path));
        job.Parameters["tile"] = "face";
        job.Inputs = [geometryPath];
        Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path));
        job.Inputs = [geometryPath, uvPath];
        job.Output = dir.File("daz");
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(job, dir.Path));
    }
}

/// <summary>vmtex uv-wire through Main.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class UvWireCliTests
{
    [Fact]
    public void UvWire_WritesOnePngAndTheJob_WithABackground()
    {
        using var dir = new TempDir();
        var (geometryPath, uvPath) = SeamTableTests.WriteDsf(dir.File("daz"));
        var background = dir.File(Path.Combine("template", "face.png"));
        ImageIO.SavePng(PlanarImage.FromPlanes(32, 32, Enumerable.Repeat(0.25f, 32 * 32).ToArray()), background);

        Assert.Equal(0, Cli.Program.Main(["uv-wire", geometryPath, uvPath, "--tile", "face", "--background", background, "--out", dir.File("out")]));
        var files = Directory.GetFiles(dir.File("out")).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(2, files.Count);
        Assert.StartsWith("face_uvwire_", files[0]);
        Assert.StartsWith("job_", files[1]);
        Assert.Equal(32, ImageIO.Load(dir.File(Path.Combine("out", files[0]!))).Image.Width);

        Assert.Equal(Cli.Program.ExitError, Cli.Program.Main(["uv-wire", geometryPath, uvPath, "--out", dir.File("out2")]));
        Assert.Equal(Cli.Program.ExitRefused, Cli.Program.Main(["uv-wire", geometryPath, uvPath, "--tile", "face", "--background", background, "--out", dir.File("template")]));
        Assert.Single(Directory.GetFiles(dir.File("template")));
    }
}
