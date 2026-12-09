using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests;

/// <summary>
/// A made-up neck as .dsf text: a 20 × 20 cm sheet, gently curved, whose upper half is the Face
/// material group (face tile) and lower half the Neck group (torso tile). The two halves meet at
/// y = 10 cm, which the default naming rules call <c>face|torso/neck</c>. The face fills most of its
/// tile (u 0.1–0.9, v 0.1–0.9). The torso half has a UV cut of its own at y = 8 cm: rows 8–10 are one
/// island (v 0.75–0.91), rows 0–8 another (v 0.05–0.69), so an island near the neck that doesn't
/// touch the face|torso seam lies within a long falloff. The other material groups of the real tile
/// table are listed (unused) so the default tile table builds from this mesh.
/// </summary>
internal static class SyntheticNeck
{
    public const int Cells = 20;

    /// <summary>The row (cm) where the torso tile's own UV cut runs: rows below it are another island.</summary>
    public const int CutRow = 8;

    public static float Z(float x) => 3f - 0.01f * (x - 10f) * (x - 10f);

    /// <summary>
    /// UV of the point (x, y) on a polygon of cell row <paramref name="row"/>: the face (rows 10 up),
    /// the torso island next to the neck seam (rows 8 and 9) or the torso island below the cut.
    /// </summary>
    /// <remarks>
    /// With <paramref name="rotateFace"/> the face island is turned 90° in UV (u runs up the mesh, v
    /// against x), so the two tiles' UV frames differ at the seam, as they do on the real figure.
    /// </remarks>
    public static (float U, float V) Uv(int row, int x, int y, bool rotateFace = false) =>
        row >= 10 ? (rotateFace ? (0.1f + 0.08f * (y - 10), 0.9f - 0.04f * x) : (0.1f + 0.04f * x, 0.1f + 0.08f * (y - 10)))
        : row >= CutRow ? (0.1f + 0.04f * x, 0.75f + 0.08f * (y - CutRow))
        : (0.1f + 0.04f * x, 0.05f + 0.08f * y);

    public static (string Figure, string UvSet) Json(bool rotateFace = false)
    {
        var vertices = new List<string>();
        var uvs = new List<(float U, float V)>();
        for (var y = 0; y <= Cells; y++)
        {
            for (var x = 0; x <= Cells; x++)
            {
                vertices.Add(string.Create(CultureInfo.InvariantCulture, $"[{x}, {y}, {Z(x)}]"));
                uvs.Add(Uv(Math.Min(y, Cells - 1), x, y, rotateFace));
            }
        }
        int V(int x, int y) => y * (Cells + 1) + x;
        var polygons = new List<string>();
        var overrides = new List<string>();
        var extra = new Dictionary<(float, float), int>();
        var p = 0;
        for (var y = 0; y < Cells; y++)
        {
            for (var x = 0; x < Cells; x++, p++)
            {
                var material = y >= 10 ? 0 : 1; // 0 Face, 1 Neck
                polygons.Add($"[0, {material}, {V(x, y)}, {V(x + 1, y)}, {V(x + 1, y + 1)}, {V(x, y + 1)}]");
                foreach (var (cx, cy) in new[] { (x, y), (x + 1, y), (x + 1, y + 1), (x, y + 1) })
                {
                    var uv = Uv(y, cx, cy, rotateFace);
                    if (uv == uvs[V(cx, cy)])
                        continue;
                    if (!extra.TryGetValue(uv, out var index))
                    {
                        extra[uv] = index = uvs.Count;
                        uvs.Add(uv);
                    }
                    overrides.Add($"[{p}, {V(cx, cy)}, {index}]");
                }
            }
        }
        var figure = new StringBuilder()
            .Append("""{ "geometry_library": [ { "id": "SyntheticNeck", "vertices": { "count": """).Append(vertices.Count)
            .Append(""", "values": [ """).AppendJoin(", ", vertices).Append(" ] },")
            .Append(""" "polygon_groups": { "count": 1, "values": [ "neck" ] },""")
            .Append(""" "polygon_material_groups": { "count": 16, "values": [ "Face", "Neck", "Lips", "Nostrils", "Ears", "Head", "Hips", "Nipples", "Torso", "Feet", "Fingernails", "Forearms", "Hands", "Legs", "Shoulders", "Toenails" ] },""")
            .Append(""" "polylist": { "count": """).Append(polygons.Count).Append(""", "values": [ """)
            .AppendJoin(", ", polygons).Append(" ] } } ] }")
            .ToString();
        var uvSet = new StringBuilder()
            .Append("""{ "uv_set_library": [ { "id": "SyntheticNeckUv", "vertex_count": """).Append(vertices.Count)
            .Append(""", "uvs": { "count": """).Append(uvs.Count).Append(""", "values": [ """)
            .AppendJoin(", ", uvs.Select(u => string.Create(CultureInfo.InvariantCulture, $"[{u.U}, {u.V}]"))).Append(" ] },")
            .Append(""" "polygon_vertex_indices": [ """).AppendJoin(", ", overrides).Append(" ] } ] }")
            .ToString();
        return (figure, uvSet);
    }

    public static (DsfGeometry Geometry, DsfUvSet UvSet) Load(bool rotateFace = false)
    {
        var (figure, uv) = Json(rotateFace);
        return (DsfReader.LoadGeometry(new MemoryStream(Encoding.UTF8.GetBytes(figure)), "SyntheticNeck.dsf"),
            DsfReader.LoadUvSet(new MemoryStream(Encoding.UTF8.GetBytes(uv)), "SyntheticNeckUv.dsf"));
    }

    public static (string Figure, string UvSet) Write(string folder, bool rotateFace = false)
    {
        Directory.CreateDirectory(folder);
        var (figure, uv) = Json(rotateFace);
        var figurePath = Path.Combine(folder, "SyntheticNeck.dsf");
        var uvPath = Path.Combine(folder, "SyntheticNeckUv.dsf");
        File.WriteAllText(figurePath, figure);
        File.WriteAllText(uvPath, uv);
        return (figurePath, uvPath);
    }

    /// <summary>
    /// A diffuse map: <paramref name="colour"/> plus a slow change across u (so the step varies
    /// along the seam) and seeded texel noise (pores); the gutter is mid grey.
    /// </summary>
    public static PlanarImage Skin(UvTileMaps maps, (float R, float G, float B) colour, float gradient, int seed)
    {
        var n = maps.Resolution;
        var image = new PlanarImage(n, n, 3);
        var random = new Random(seed);
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                var noise = (float)(random.NextDouble() - 0.5) * 0.01f;
                var slope = gradient * (x / (float)n - 0.5f);
                var inside = maps.Island[i] >= 0;
                image[0][i] = inside ? colour.R + slope + noise : 0.5f;
                image[1][i] = inside ? colour.G + slope * 0.5f + noise : 0.5f;
                image[2][i] = inside ? colour.B + noise : 0.5f;
            }
        }
        // Stored as 8-bit, like a real map.
        foreach (var plane in image.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        }
        return image;
    }
}

public class NeckSeamTests : IClassFixture<ReleaseAfterClass<NeckSeamTests>>
{
    private const int Resolution = 1024;

    private static readonly ClassCache<(UvTileMaps Face, UvTileMaps Torso, SeamTable Table)> Built = new(() =>
    {
        var (geometry, uv) = SyntheticNeck.Load();
        var tiles = VamTileTable.Default;
        return (UvTileMapBuilder.Build(geometry, uv, tiles["face"], Resolution),
            UvTileMapBuilder.Build(geometry, uv, tiles["torso"], Resolution),
            SeamTableBuilder.Build(geometry, uv, tiles, Resolution));
    });

    private static SeamMapPair Pair()
    {
        var (face, torso, _) = Built.Value;
        return new SeamMapPair(SeamMapKind.Diffuse,
            SyntheticNeck.Skin(face, (0.80f, 0.62f, 0.52f), 0f, seed: 1),
            SyntheticNeck.Skin(torso, (0.68f, 0.50f, 0.40f), 0.10f, seed: 2));
    }

    [Fact]
    public void TheSyntheticNeck_HasANeckSeamBetweenFaceAndTorso()
    {
        var table = Built.Value.Table;
        var neck = Assert.Single(table.Named(NeckSeamOptions.SeamName));
        Assert.Equal("neck", neck.Part);
        var (samples, measured) = NeckSeamLeveler.SelectSamples(table);
        Assert.Equal(neck.SampleCount, samples.Length);
        Assert.All(measured, Assert.True);
    }

    [Fact]
    public void Leveling_RemovesTheStep_AndTheFaceTakesItsShare()
    {
        var (face, torso, table) = Built.Value;
        var pair = Pair();
        var result = NeckSeamLeveler.Level(table, face, torso, [pair]);

        var before = result.MeanStep(SeamMapKind.Diffuse, after: false);
        var after = result.MeanStep(SeamMapKind.Diffuse, after: true);
        Assert.True(before > 8, $"before {before}");
        Assert.True(after < 1.0, $"after {after}");

        // The face side moved by about α of the step, the torso by the rest (in L, mean over the seam).
        var map = result.Map(SeamMapKind.Diffuse)!;
        double faceMove = 0, torsoMove = 0, step = 0;
        var n = result.Samples.Length;
        for (var k = 0; k < n; k++)
        {
            faceMove += map.FaceAfter[3 * k] - map.FaceBefore[3 * k];
            torsoMove += map.TorsoAfter[3 * k] - map.TorsoBefore[3 * k];
            step += map.TorsoBefore[3 * k] - map.FaceBefore[3 * k];
        }
        Assert.InRange(faceMove / step, 0.65, 0.75);
        Assert.InRange(-torsoMove / step, 0.25, 0.35);
    }

    [Fact]
    public void TexelsBeyondTheFalloff_OrFarIntoTheGutter_AreBitIdentical()
    {
        var (face, torso, table) = Built.Value;
        var pair = Pair();
        var result = NeckSeamLeveler.Level(table, face, torso, [pair]);
        var gutterReach = NeckSeamLeveler.GutterPixels * NeckSeamOptions.Scale(Resolution);
        foreach (var (side, falloff, source, output) in new[]
        {
            (result.Face, result.FaceFalloffMm, pair.Face, result.Maps[0].Face),
            (result.Torso, result.TorsoFalloffMm, pair.Torso, result.Maps[0].Torso),
        })
        {
            // Distance from each texel to the nearest island texel, computed here independently.
            var toIsland = Filters.DistanceTransform.Compute(Array.ConvertAll(side.Maps.Island, id => id >= 0), Resolution, Resolution);
            int changedInside = 0, changedGutter = 0;
            for (var i = 0; i < source.PixelCount; i++)
            {
                var changed = Enumerable.Range(0, 3).Any(c => BitConverter.SingleToInt32Bits(source[c][i]) != BitConverter.SingleToInt32Bits(output[c][i]));
                var island = side.Maps.Island[i] >= 0;
                // Gutter texels carry their nearest island texel's distance: beyond the falloff nothing moves.
                if (!(side.DistanceMm[i] < falloff))
                    Assert.False(changed, $"{side.Tile}: {(island ? "island" : "gutter")} texel {i} beyond the falloff changed");
                // Gutter farther than the gutter reach from every island is never touched (only the pad may be).
                if (!island && toIsland.Distance[i] >= gutterReach)
                    Assert.False(changed, $"{side.Tile}: gutter texel {i}, {toIsland.Distance[i]} texels from any island, changed");
                if (changed && island)
                    changedInside++;
                if (changed && !island)
                    changedGutter++;
            }
            Assert.True(changedInside > 1000, $"{side.Tile}: {changedInside} island texels changed");
            Assert.True(changedGutter > 0, $"{side.Tile}: the gutter next to the edit didn't follow");
        }
        // The face reach is 120 × s face texels: in mm it follows the face tile's own texel size.
        var s = NeckSeamOptions.Scale(Resolution);
        Assert.Equal(NeckSeamOptions.DefaultFalloffPixels * s * result.Face.Placement.TexelSizeMm, result.FaceFalloffMm, 3);
        Assert.Equal(NeckSeamOptions.DefaultFalloffPixels * s * result.Torso.Placement.TexelSizeMm, result.TorsoFalloffMm, 3);
        // The inputs are untouched.
        Assert.Equal(Pair().Face[0], pair.Face[0]);
    }

    [Fact]
    public void GutterFollowsItsIsland_FadingOutOverTheGutterReach()
    {
        var (face, torso, table) = Built.Value;
        var pair = Pair();
        var result = NeckSeamLeveler.Level(table, face, torso, [pair]);
        var side = result.Torso;
        var reach = NeckSeamLeveler.GutterPixels * NeckSeamOptions.Scale(Resolution);
        var toIsland = Filters.DistanceTransform.Compute(Array.ConvertAll(side.Maps.Island, id => id >= 0), Resolution, Resolution);
        for (var i = 0; i < side.Fade.Length; i++)
        {
            if (side.Maps.Island[i] >= 0)
                Assert.Equal(1f, side.Fade[i]);
            else if (toIsland.Distance[i] >= reach)
                Assert.Equal(0f, side.Fade[i]);
            else
                Assert.InRange(side.Fade[i], 0f, 1f);
        }
        // Down a gutter column below the torso island next to the neck (v 0.91 to 1): the change shrinks with the distance.
        var x = Resolution / 2;
        var top = (int)((1 - 0.91f) * Resolution) - 1; // the first gutter row above the island edge
        float Change(int y) => Math.Abs(result.Maps[0].Torso[0][y * Resolution + x] - pair.Torso[0][y * Resolution + x]);
        Assert.True(Change(top - 1) > Change(top - (int)(reach * 0.8f)), $"{Change(top - 1)} vs {Change(top - (int)(reach * 0.8f))}");
        Assert.Equal(0f, Change(top - (int)reach - 2));
    }

    [Fact]
    public void Leveling_IsDeterministic()
    {
        var (face, torso, table) = Built.Value;
        var a = NeckSeamLeveler.Level(table, face, torso, [Pair()]);
        var b = NeckSeamLeveler.Level(table, face, torso, [Pair()]);
        Assert.True(ImageIO.EncodePng(a.Maps[0].Face).AsSpan().SequenceEqual(ImageIO.EncodePng(b.Maps[0].Face)));
        Assert.True(ImageIO.EncodePng(a.Maps[0].Torso).AsSpan().SequenceEqual(ImageIO.EncodePng(b.Maps[0].Torso)));
    }

    [Fact]
    public void FaceShareOne_LeavesTheTorsoAlone_AndZero_LeavesTheFaceAlone()
    {
        var (face, torso, table) = Built.Value;
        var pair = Pair();
        // Colour leveling only: the detail leveling (T6-2) has its own share, tested in NeckSeamDetailTests.
        var faceOnly = NeckSeamLeveler.Level(table, face, torso, [pair], new NeckSeamOptions { FaceShare = 1f, LevelDetail = false });
        Assert.Equal(pair.Torso[0], faceOnly.Maps[0].Torso[0]);
        Assert.NotEqual(pair.Face[0], faceOnly.Maps[0].Face[0]);
        Assert.True(faceOnly.MeanStep(SeamMapKind.Diffuse, after: true) < 1.0);
        var torsoOnly = NeckSeamLeveler.Level(table, face, torso, [pair], new NeckSeamOptions { FaceShare = 0f, LevelDetail = false });
        Assert.Equal(pair.Face[0], torsoOnly.Maps[0].Face[0]);
        Assert.True(torsoOnly.MeanStep(SeamMapKind.Diffuse, after: true) < 1.0);
    }

    [Fact]
    public void GlossIsLeveledWithTheSameSeam_AndAlphaIsKept()
    {
        var (face, torso, table) = Built.Value;
        var n = Resolution * Resolution;
        var faceGloss = PlanarImage.FromPlanes(Resolution, Resolution, Enumerable.Repeat(0.6f, n).ToArray());
        var torsoGloss = PlanarImage.FromPlanes(Resolution, Resolution, Enumerable.Repeat(0.4f, n).ToArray());
        var diffuse = Pair();
        var withAlpha = PlanarImage.FromPlanes(Resolution, Resolution, diffuse.Face[0], diffuse.Face[1], diffuse.Face[2], Enumerable.Repeat(0.25f, n).ToArray());
        var result = NeckSeamLeveler.Level(table, face, torso,
            [diffuse with { Face = withAlpha }, new SeamMapPair(SeamMapKind.Gloss, faceGloss, torsoGloss)]);
        Assert.True(result.MeanStep(SeamMapKind.Gloss, after: false) > 10);
        Assert.True(result.MeanStep(SeamMapKind.Gloss, after: true) < 1);
        Assert.All(result.Maps[0].Face[3], a => Assert.Equal(0.25f, a));
    }

    [Fact]
    public void SeamStrip_ShowsFaceAboveTorso()
    {
        var (face, torso, table) = Built.Value;
        var pair = Pair();
        var result = NeckSeamLeveler.Level(table, face, torso, [pair]);
        var samples = result.MeasuredSamples();
        var strip = SeamStrip.Pair(pair.Face, pair.Torso, result, samples, 8);
        Assert.Equal((samples.Length, 16), (strip.Width, strip.Height));
        // Red: face 0.80, torso 0.68 ± the gradient; the face rows are redder on average.
        var faceRows = strip[0].Take(8 * strip.Width).Average();
        var torsoRows = strip[0].Skip(8 * strip.Width).Average();
        Assert.True(faceRows - torsoRows > 0.08f, $"{faceRows} vs {torsoRows}");
        var sheet = SeamStrip.Render("test", result, [pair]);
        Assert.Equal(3, sheet.Channels);
        Assert.True(sheet.Height > 4 * 24);
    }

    [Fact]
    public void Options_AreValidated()
    {
        Assert.Throws<ArgumentException>(() => new NeckSeamOptions { FaceShare = 1.5f }.Validate());
        Assert.Throws<ArgumentException>(() => new NeckSeamOptions { FaceShare = float.NaN }.Validate());
        Assert.Throws<ArgumentException>(() => new NeckSeamOptions { BandPixels = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new NeckSeamOptions { SmoothPixels = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new NeckSeamOptions { FalloffPixels = 5, BandPixels = 6 }.Validate());
        new NeckSeamOptions().Validate();

        var (face, torso, table) = Built.Value;
        var pair = Pair();
        Assert.Throws<ArgumentException>(() => NeckSeamLeveler.Level(table, torso, face, [pair]));
        Assert.Throws<ArgumentException>(() => NeckSeamLeveler.Level(table, face, torso, [pair with { Face = new PlanarImage(16, 16, 3) }]));
        Assert.Throws<ArgumentException>(() => NeckSeamLeveler.Level(table, face, torso, [pair, pair]));
        Assert.Throws<ArgumentException>(() => NeckSeamLeveler.Level(table, face, torso, [pair with { Kind = "bump" }]));
    }

    [Fact]
    public void AUvCutInsideTheTorso_WithinReach_GetsNoNewStep()
    {
        var (face, torso, table) = Built.Value;
        var pair = Pair();
        var cut = Assert.Single(table.Seams, s => s.TileA == s.TileB && s.TileA == table.TileIndex("torso"));
        // A long falloff (about 3 cm at this size) reaches past the cut 2 cm below the neck.
        var result = NeckSeamLeveler.Level(table, face, torso, [pair], new NeckSeamOptions { FalloffPixels = 1000 });
        Assert.True(result.FalloffMm > 20f, $"falloff {result.FalloffMm} mm");
        var change = Assert.Single(NeckSeamLeveler.OtherSeams(result, pair), c => c.Label == cut.Label);
        Assert.True(change.Samples > 100, $"{change.Samples} samples within reach");
        // Both sides of the cut are corrected alike: the step from the partner texels doesn't grow.
        Assert.True(change.MeanAdded < 0.5, $"{change.Label}: {change.MeanBefore:0.00} -> {change.MeanAfter:0.00}");
        // The island below the cut doesn't touch the neck seam, yet it moved with the one above it.
        var below = result.Torso.Maps.Island[(int)(0.3f * Resolution) * Resolution + Resolution / 2];
        Assert.NotEqual(below, result.Torso.Placement.Island[0]);
        Assert.True(result.MeanStep(SeamMapKind.Diffuse, after: true) < 1.0);
    }

    [Fact]
    public void SeamCheck_MeasuresTheStepFromTheTexels()
    {
        var (face, torso, table) = Built.Value;
        var (samples, _) = NeckSeamLeveler.SelectSamples(table);
        var n = Resolution * Resolution;
        PlanarImage Flat(float r, float g, float b) => PlanarImage.FromPlanes(Resolution, Resolution,
            Enumerable.Repeat(r, n).ToArray(), Enumerable.Repeat(g, n).ToArray(), Enumerable.Repeat(b, n).ToArray());
        var a = Flat(0.8f, 0.6f, 0.5f);
        var b = Flat(0.7f, 0.5f, 0.4f);
        var expected = ColorSpace.DeltaE76(ColorSpace.SrgbToLab(0.8, 0.6, 0.5), ColorSpace.SrgbToLab(0.7, 0.5, 0.4));
        var steps = SeamCheck.DeltaE(SeamPlacement.Build(face, table, samples), a, SeamPlacement.Build(torso, table, samples), b, depth: 3);
        Assert.All(steps, v => Assert.Equal(expected, v, 3));
        var same = SeamCheck.DeltaE(SeamPlacement.Build(face, table, samples), a, SeamPlacement.Build(torso, table, samples), a, depth: 1);
        Assert.All(same, v => Assert.Equal(0, v, 4));
        Assert.Equal(expected, SeamCheck.Mean(steps), 3);
    }

    // ---- the neck-seam job ----

    private static JobFile Job(TempDir dir, out string facePath, out string torsoPath)
    {
        var (geometryPath, uvPath) = SyntheticNeck.Write(dir.File("daz"));
        var pair = Pair();
        Directory.CreateDirectory(dir.File("maps"));
        facePath = dir.File("maps/faceD.png");
        torsoPath = dir.File("maps/torsoD.png");
        ImageIO.SavePng(pair.Face, facePath);
        ImageIO.SavePng(pair.Torso, torsoPath);
        return new JobFile
        {
            Type = NeckSeamJob.TypeName,
            Inputs = [geometryPath, uvPath, facePath, torsoPath],
            Output = dir.File("out"),
        };
    }

    [Fact]
    public void Job_WritesBothTiles_AndAReport_AndIsRepeatable()
    {
        using var dir = new TempDir();
        var job = Job(dir, out var facePath, out _);
        job.Parameters["cache"] = dir.File("cache");
        job.Parameters["strip"] = true;
        var first = JobRunner.Run(job, dir.Path);
        var names = first.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.Contains(names, n => n.StartsWith("faceD_neckseam_", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("torsoD_neckseam_", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("neck-seam_strip_", StringComparison.Ordinal));
        var report = JsonNode.Parse(File.ReadAllText(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("neck-seam_report_", StringComparison.Ordinal)).Path))!;
        var diffuse = report["maps"]!["diffuse"]!;
        Assert.True((double)diffuse["meanStepBefore"]! > 8);
        Assert.True((double)diffuse["meanStepAfter"]! < 1.0);
        Assert.NotNull(diffuse["meanStepAfterOneTexel"]);

        // Same job, same bytes (now with the caches filled).
        var second = JobRunner.Run(job, dir.Path);
        Assert.All(second.Files, f => Assert.False(f.Written));
        // Without a cache: the same texture outputs.
        job.Parameters.Remove("cache");
        job.Parameters["strip"] = false;
        var third = JobRunner.Run(job, dir.Path);
        Assert.All(third.Files.Where(f => f.Path.Contains("_neckseam_", StringComparison.Ordinal)), f => Assert.False(f.Written));
        Assert.True(File.Exists(facePath));
    }

    [Fact]
    public void Job_RefusesBadParameters_AndNamesMissingFiles()
    {
        using var dir = new TempDir();
        var job = Job(dir, out var facePath, out var torsoPath);
        string Error(Action<JobFile> change)
        {
            var copy = job.Clone();
            change(copy);
            return Assert.ThrowsAny<JobException>(() => JobRunner.Run(copy, dir.Path)).Message;
        }

        Assert.Contains("faceShare", Error(j => j.Parameters["faceShare"] = 1.5));
        Assert.Contains("falloff", Error(j => j.Parameters["falloff"] = 4));
        Assert.Contains("bitDepth", Error(j => j.Parameters["bitDepth"] = 12));
        Assert.Contains("maps", Error(j => j.Parameters["maps"] = "diffuse,gloss"));
        Assert.Contains("bump", Error(j => j.Parameters["maps"] = "bump"));
        Assert.Contains("diffuse", Error(j => j.Parameters["maps"] = "normal"));
        Assert.Contains("diffuse", Error(j => j.Parameters["maps"] = "gloss"));
        Assert.Contains("face map and a torso map", Error(j => j.Inputs = [j.Inputs[0], j.Inputs[1], facePath]));
        Assert.Contains(".dsf", Error(j => j.Inputs = [facePath, torsoPath]));
        Assert.Contains("Unknown parameter", Error(j => j.Parameters["alpha"] = 0.5));
        var missing = dir.File("daz/Missing.dsf");
        Assert.Contains("Missing.dsf", Error(j => j.Inputs = [missing, j.Inputs[1], facePath, torsoPath]));
        Assert.IsType<JobRefusedException>(Assert.ThrowsAny<JobException>(() =>
        {
            var copy = job.Clone();
            copy.Output = dir.File("maps");
            JobRunner.Run(copy, dir.Path);
        }));
    }
}
