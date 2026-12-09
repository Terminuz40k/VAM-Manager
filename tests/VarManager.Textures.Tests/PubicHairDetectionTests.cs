using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

/// <summary>
/// Pubic hair detection (T7-3, SPEC 8.4) on procedural skin: strands painted at known places on a
/// synthetic tile (<see cref="HairPainter"/>), the unpainted skin as the control; pores, a smooth
/// dark patch and faint skin lines as things that must not be found; two tiles joined by seam
/// links for the seam crossing; and the job on a synthetic figure.
/// </summary>
[Collection(LargeImages.Name)]
public class PubicHairDetectionTests(Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<PubicHairDetectionTests>>
{
    private const int Size = 1024;

    /// <summary>A search area: an ellipse in the middle of the tile, every texel an island texel.</summary>
    private static (float[] Island, float[] Search) Masks(int size = Size, float cx = 512, float cy = 512, float rx = 320, float ry = 280)
    {
        var island = Enumerable.Repeat(1f, size * size).ToArray();
        var search = new float[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - cx) / rx, dy = (y + 0.5f - cy) / ry;
                if (dx * dx + dy * dy <= 1)
                    search[y * size + x] = 1f;
            }
        }
        return (island, search);
    }

    /// <summary>Dense dark strands around the tile's middle, at 1024 (lengths and widths as at 4096 × 0.25, a little thicker).</summary>
    private static HairPainter.Patch Hair(float x = 512, float y = 520, float opacity = 0.8f, int count = 500) =>
        new(x, y, 150, 110, count, opacity, HairPainter.Dark, 0.7f, (6, 16));

    private static PubicHairTile Tile(PlanarImage diffuse, float[] island, float[] search, string name = "torso", PlanarImage? slopes = null) =>
        new() { Name = name, Diffuse = diffuse, Island = island, Search = search, NormalSlopes = slopes };

    private static int Count(float[] mask) => mask.Count(v => v > 0.5f);

    [Fact]
    public void PaintedStrands_AreCovered_AndCleanSkinIsNot()
    {
        var (island, search) = Masks();
        var clean = BlemishDetectionTests.Skin(Size);
        var control = PubicHairDetector.Detect([Tile(clean, island, search)]);
        Assert.Equal(0, control.Tiles[0].MaskTexels);
        Assert.Empty(control.Regions);

        var painted = clean.Clone();
        var patch = Hair();
        var coverage = HairPainter.Paint(painted, patch, seed: 5);
        var detection = PubicHairDetector.Detect([Tile(painted, island, search)]);
        var mask = detection.Tiles[0].Mask;
        int strands = 0, covered = 0, spill = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (coverage[i] > 0.5f)
            {
                strands++;
                if (mask[i] > 0.5f)
                    covered++;
            }
            float dx = (i % Size + 0.5f - patch.X) / (patch.RadiusX + 30), dy = (i / Size + 0.5f - patch.Y) / (patch.RadiusY + 30);
            if (mask[i] > 0.5f && dx * dx + dy * dy > 1)
                spill++;
        }
        output.WriteLine($"strands {strands}, covered {covered}, spill {spill}, mask {Count(mask)}, regions {detection.Regions.Count}");
        Assert.True(covered >= 0.95 * strands, $"covered {covered} of {strands}");
        Assert.True(spill < 0.02 * Count(mask), $"spill {spill}");
        var region = Assert.Single(detection.Regions);
        Assert.False(region.CrossesSeam);
        Assert.Equal(1, region.TileCount);
        // The mask is one solid area: the gaps between strands are filled.
        Assert.True(Count(mask) > 0.8 * MathF.PI * patch.RadiusX * patch.RadiusY, $"mask {Count(mask)}");
        // Never outside the search area.
        for (var i = 0; i < mask.Length; i++)
            Assert.False(mask[i] > 0 && search[i] <= 0);
    }

    [Fact]
    public void Threshold_IsASlider()
    {
        var (island, search) = Masks();
        var painted = BlemishDetectionTests.Skin(Size);
        // Strong hair on the left, faint hair on the right.
        HairPainter.Paint(painted, Hair(380, 520, 0.8f, 250) with { RadiusX = 90 }, seed: 6);
        HairPainter.Paint(painted, Hair(660, 520, 0.18f, 250) with { RadiusX = 90 }, seed: 7);
        var counts = new List<int>();
        foreach (var threshold in new[] { 0.15f, 0.25f, 0.4f, 0.6f, 0.8f })
        {
            var d = PubicHairDetector.Detect([Tile(painted, island, search)], options: new PubicHairOptions { Threshold = threshold });
            counts.Add(d.Tiles[0].MaskTexels);
            output.WriteLine($"threshold {threshold}: {d.Tiles[0].MaskTexels} texels, {d.Regions.Count} regions");
        }
        for (var k = 1; k < counts.Count; k++)
            Assert.True(counts[k] <= counts[k - 1], string.Join(", ", counts));
        Assert.True(counts[0] > 1.5 * counts[2], "a low threshold should take the faint hair too");
        Assert.True(counts[2] > 0);
    }

    [Fact]
    public void Pores_SmoothDarkPatch_AndSkinLines_AreNotHair()
    {
        var (island, search) = Masks();
        var image = BlemishDetectionTests.Skin(Size);
        var random = new Random(9);
        // Pores: many small round dark dots, 6 L* darker, radius under a texel.
        var dots = Enumerable.Range(0, 1500).Select(_ => (X: 250 + random.NextDouble() * 260, Y: 300 + random.NextDouble() * 400)).ToList();
        PaintLab(image, (x, y) =>
        {
            var d = 0f;
            foreach (var (px, py) in dots)
            {
                var r2 = (float)((x + 0.5 - px) * (x + 0.5 - px) + (y + 0.5 - py) * (y + 0.5 - py));
                if (r2 < 4)
                    d = MathF.Max(d, 6f * MathF.Exp(-r2 / 0.5f));
            }
            return d;
        });
        // A smooth dark patch (painted genitals, a shadow): 25 L* darker, σ 30 px.
        PaintLab(image, (x, y) => 25f * MathF.Exp(-((x - 660f) * (x - 660f) + (y - 450f) * (y - 450f)) / (2 * 30f * 30f)));
        // Faint skin lines: parallel, 2 L*.
        PaintLab(image, (x, y) => x > 560 && x < 760 && y > 560 && y < 760 && y % 6 == 0 ? 2f : 0f);
        var detection = PubicHairDetector.Detect([Tile(image, island, search)]);
        output.WriteLine($"mask {detection.Tiles[0].MaskTexels}, regions {detection.Regions.Count}");
        Assert.Equal(0, detection.Tiles[0].MaskTexels);

        // The strand share gate holds the smooth patch down: without it, the patch scores higher.
        var ungated = PubicHairDetector.Detect([Tile(image, island, search)], options: new PubicHairOptions { StrandShareLow = 0, StrandShareHigh = 0 });
        output.WriteLine($"without the strand share gate: mask {ungated.Tiles[0].MaskTexels}");
        Assert.True(ungated.Tiles[0].Score[450 * Size + 660] > detection.Tiles[0].Score[450 * Size + 660]);
    }

    [Fact]
    public void ExcludedAndGutterTexels_AreNeverMasked()
    {
        var (island, search) = Masks();
        var exclude = new float[Size * Size];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (x > 512)
                    exclude[y * Size + x] = 1f;
                if (y < 420)
                    island[y * Size + x] = 0f;
            }
        }
        var painted = BlemishDetectionTests.Skin(Size);
        HairPainter.Paint(painted, Hair(), seed: 5);
        var detection = PubicHairDetector.Detect([new PubicHairTile { Name = "torso", Diffuse = painted, Island = island, Search = search, Exclude = exclude }]);
        var mask = detection.Tiles[0].Mask;
        Assert.True(Count(mask) > 1000);
        for (var i = 0; i < mask.Length; i++)
            Assert.False(mask[i] > 0 && (exclude[i] > 0.5f || island[i] < 0.5f), $"texel {i % Size},{i / Size}");
    }

    /// <summary>
    /// Two tiles joined along an edge: tile A's right island edge is tile B's left island edge,
    /// upside down. Strong hair on A at the edge, the same hair faint on B at the matching place.
    /// </summary>
    private static (PubicHairTile A, PubicHairTile B, List<PubicHairSeamLink> Links) TwoTiles(float opacityA, float opacityB, int count = 500, float rx = 120, float ry = 180)
    {
        const int n = 1024;
        var islandA = new float[n * n];
        var islandB = new float[n * n];
        var searchA = new float[n * n];
        var searchB = new float[n * n];
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                islandA[i] = x < 800 ? 1f : 0f;
                islandB[i] = x >= 224 ? 1f : 0f;
                searchA[i] = x >= 400 && x < 800 && y >= 160 && y < 864 ? 1f : 0f;
                searchB[i] = x >= 224 && x < 624 && y >= 160 && y < 864 ? 1f : 0f;
            }
        }
        // The seam: A's island edge at x = 800 meets B's island edge at x = 224, y flipped.
        var links = new List<PubicHairSeamLink>();
        for (var y = 0.5f; y < n; y += 1f)
            links.Add(new PubicHairSeamLink(0, 800f, y, 1, 224f, n - y));
        var a = BlemishDetectionTests.Skin(n, seed: 3);
        var b = BlemishDetectionTests.Skin(n, seed: 4);
        // Hair straddling the seam in 3D: on A to the left of its edge, on B to the right of its edge, same rows flipped.
        if (opacityA > 0)
            HairPainter.Paint(a, new HairPainter.Patch(800 - rx / 2, 512, rx, ry, count, opacityA, HairPainter.Dark, 0.7f, (6, 16)), seed: 12);
        if (opacityB > 0)
            HairPainter.Paint(b, new HairPainter.Patch(224 + rx / 2, 512, rx, ry, count, opacityB, HairPainter.Dark, 0.7f, (6, 16)), seed: 13);
        // Gutter: keep it black, as in a real tile.
        Blacken(a, islandA);
        Blacken(b, islandB);
        return (Tile(a, islandA, searchA, "torso"), Tile(b, islandB, searchB, "genitals"), links);
    }

    private static void Blacken(PlanarImage image, float[] island)
    {
        for (var c = 0; c < image.Channels; c++)
        {
            for (var i = 0; i < island.Length; i++)
            {
                if (island[i] < 0.5f)
                    image[c][i] = 0f;
            }
        }
    }

    [Fact]
    public void Seam_MaskSpansBothTiles()
    {
        var (a, b, links) = TwoTiles(0.8f, 0.17f);
        var alone = PubicHairDetector.Detect([a, b]);
        var joined = PubicHairDetector.Detect([a, b], links);
        output.WriteLine($"without links: A {alone.Tiles[0].MaskTexels}, B {alone.Tiles[1].MaskTexels}; with: A {joined.Tiles[0].MaskTexels}, B {joined.Tiles[1].MaskTexels}, " +
            $"seam texels B {joined.Tiles[1].SeamTexels}, links used {joined.LinksUsed} of {joined.Links}, regions {joined.Regions.Count}");
        Assert.True(alone.Tiles[0].MaskTexels > 2000);
        Assert.True(alone.Tiles[1].MaskTexels < 200, "the faint side passes on its own; the test needs it under the threshold");
        // The weak side is taken where it connects to the seam: here the faint strands are patchy, so
        // the crossing reaches a band along B's edge (on real skin it reached over 2000 texels at 4096).
        Assert.True(joined.Tiles[1].MaskTexels > 300, "the mask didn't continue across the seam");
        Assert.True(joined.Tiles[1].SeamTexels > 300);
        var region = joined.Regions[0];
        Assert.Equal(2, region.TileCount);
        Assert.True(region.CrossesSeam);
        Assert.True(region.Texels[0] > 0 && region.Texels[1] > 0);
        Assert.NotNull(region.Boxes[0]);
        Assert.NotNull(region.Boxes[1]);
        Assert.All(joined.Regions.Skip(1), r => Assert.Equal(1, r.TileCount));
        // The B part sits against B's seam edge, on the rows that match A's hair (flipped).
        var box = region.Boxes[1]!.Value;
        Assert.True(box.X <= 230, $"B box {box}");

        // Link order doesn't matter: either side as A gives the same masks.
        var swapped = links.Select(l => new PubicHairSeamLink(l.TileB, l.XB, l.YB, l.TileA, l.XA, l.YA)).Reverse().ToList();
        var again = PubicHairDetector.Detect([a, b], swapped);
        Assert.Equal(joined.Tiles[1].Mask, again.Tiles[1].Mask);
    }

    [Fact]
    public void Seam_DoesNotLeakIntoCleanSkin()
    {
        var (a, b, links) = TwoTiles(0.8f, 0f);
        var joined = PubicHairDetector.Detect([a, b], links);
        output.WriteLine($"A {joined.Tiles[0].MaskTexels}, B {joined.Tiles[1].MaskTexels}");
        Assert.True(joined.Tiles[0].MaskTexels > 2000);
        Assert.Equal(0, joined.Tiles[1].MaskTexels);
        Assert.All(joined.Regions, r => Assert.Equal(1, r.TileCount));
    }

    [Fact]
    public void Seam_FaintHairAlone_GetsNothingFromTheSeam()
    {
        // Faint hair on B at the seam and no hair on A: the seam adds nothing on B (it needs hair on the far side within reach).
        var (a, b, links) = TwoTiles(0f, 0.17f);
        var alone = PubicHairDetector.Detect([a, b]);
        var joined = PubicHairDetector.Detect([a, b], links);
        output.WriteLine($"B without links {alone.Tiles[1].MaskTexels}, with {joined.Tiles[1].MaskTexels}, seam texels {joined.Tiles[1].SeamTexels}");
        Assert.Equal(0, joined.Tiles[0].MaskTexels);
        Assert.Equal(0, joined.Tiles[1].SeamTexels);
        Assert.Equal(alone.Tiles[1].Mask, joined.Tiles[1].Mask);
    }

    [Fact]
    public void Seam_PartsTooSmallAlone_PassTheAreaCutTogether()
    {
        // Small strong patches on both sides of the seam, each under the area cut, together over it.
        var (a, b, links) = TwoTiles(0.8f, 0.8f, count: 60, rx: 40, ry: 40);
        var probe = PubicHairDetector.Detect([a, b], links, new PubicHairOptions { MinAreaPx = 0 });
        output.WriteLine($"regions without the cut: {string.Join(", ", probe.Regions.Select(r => $"{r.AreaPx:F0} px² on {r.TileCount} tile(s)"))}");
        var joinedRegion = probe.Regions.First(r => r.TileCount == 2);
        const float s2 = 0.25f * 0.25f; // 1024 / 4096, squared
        float partA = joinedRegion.Texels[0] / s2, partB = joinedRegion.Texels[1] / s2;
        var cut = MathF.Max(partA, partB) + 0.5f * MathF.Min(partA, partB);
        var options = new PubicHairOptions { MinAreaPx = cut };
        var joined = PubicHairDetector.Detect([a, b], links, options);
        var alone = PubicHairDetector.Detect([a, b], null, options);
        output.WriteLine($"cut {cut:F0} px²: with links {joined.Regions.Count} regions, without {alone.Regions.Count} ({alone.DroppedRegions} dropped)");
        Assert.Contains(joined.Regions, r => r.TileCount == 2);
        Assert.Empty(alone.Regions);
        Assert.True(alone.Tiles.Sum(t => t.MaskTexels) < joined.Tiles.Sum(t => t.MaskTexels));
    }

    [Fact]
    public void NormalMap_NeverLowersTheScore_OfStrongDiffuseHair()
    {
        // Dense dark hair in the diffuse, a flat normal map (no relief): the normal score is about 0, so
        // a blend alone would pull the score down; the score must stay the diffuse's, texel for texel.
        var (island, search) = Masks();
        var painted = BlemishDetectionTests.Skin(Size);
        HairPainter.Paint(painted, Hair(), seed: 5);
        var flat = new PlanarImage(Size, Size, 2);
        var diffuseOnly = PubicHairDetector.Detect([Tile(painted, island, search)]).Tiles[0];
        var withNormal = PubicHairDetector.Detect([Tile(painted, island, search, slopes: flat)]).Tiles[0];
        var high = 0;
        for (var i = 0; i < diffuseOnly.Score.Length; i++)
        {
            if (diffuseOnly.Score[i] < 0.6f)
                continue;
            high++;
            Assert.Equal(diffuseOnly.Score[i], withNormal.Score[i]);
        }
        output.WriteLine($"{high} texels with a diffuse score of 0.6 or more");
        Assert.True(high > 5000);
        Assert.Equal(diffuseOnly.Mask, withNormal.Mask);
    }

    [Fact]
    public void NormalMap_RaisesFaintHair_ButAddsNoHairOnItsOwn()
    {
        var (island, search) = Masks();
        var clean = BlemishDetectionTests.Skin(Size);
        var flat = new PlanarImage(Size, Size, 2);
        // Relief only (strands in the normal map, none in the diffuse): nothing.
        var reliefOnly = flat.Clone();
        HairPainter.Paint(BlemishDetectionTests.Skin(Size), Hair(), seed: 5, reliefOnly, 0.4f);
        var noHair = PubicHairDetector.Detect([Tile(clean, island, search, slopes: reliefOnly)]);
        Assert.Equal(0, noHair.Tiles[0].MaskTexels);

        // Faint hair in the diffuse with its relief: the score rises.
        var faint = clean.Clone();
        var relief = flat.Clone();
        var coverage = HairPainter.Paint(faint, Hair(opacity: 0.12f), seed: 8, relief, 0.4f);
        var diffuseOnly = PubicHairDetector.Detect([Tile(faint, island, search)]);
        var withNormal = PubicHairDetector.Detect([Tile(faint, island, search, slopes: relief)]);
        double s0 = 0, s1 = 0;
        for (var i = 0; i < coverage.Length; i++)
        {
            if (coverage[i] > 0.5f)
            {
                s0 += diffuseOnly.Tiles[0].Score[i];
                s1 += withNormal.Tiles[0].Score[i];
            }
        }
        output.WriteLine($"score on strands: {s0:F0} diffuse only, {s1:F0} with the normal map; mask {diffuseOnly.Tiles[0].MaskTexels} -> {withNormal.Tiles[0].MaskTexels}");
        Assert.True(s1 > 1.1 * s0);
        Assert.True(withNormal.Tiles[0].MaskTexels >= diffuseOnly.Tiles[0].MaskTexels);
        // Never lower: every texel's score with the normal map is at least the diffuse's.
        for (var i = 0; i < coverage.Length; i++)
            Assert.True(withNormal.Tiles[0].Score[i] >= diffuseOnly.Tiles[0].Score[i] - 1e-6f);
    }

    [Fact]
    public void Detection_IsDeterministic()
    {
        var (a, b, links) = TwoTiles(0.8f, 0.17f);
        var first = PubicHairDetector.Detect([a, b], links);
        var second = PubicHairDetector.Detect([a, b], links);
        for (var t = 0; t < 2; t++)
        {
            Assert.Equal(first.Tiles[t].Score, second.Tiles[t].Score);
            Assert.Equal(first.Tiles[t].Mask, second.Tiles[t].Mask);
        }
        Assert.Equal(first.Regions.Select(r => (r.Id, r.AreaPx, r.SeamLinks)), second.Regions.Select(r => (r.Id, r.AreaPx, r.SeamLinks)));
    }

    [Theory]
    [InlineData("threshold", 0.0)]
    [InlineData("threshold", 1.5)]
    [InlineData("baseIterations", 0)]
    [InlineData("windowSigmaPx", double.NaN)]
    [InlineData("coherenceHigh", 0.1)]
    [InlineData("minAreaPx", -1)]
    [InlineData("seamFactor", 0)]
    [InlineData("strandShareHigh", 0.1)]
    public void Options_AreChecked(string name, double value)
    {
        var parameters = new JobParameters(new JsonObject { [name] = JsonValue.Create(value) });
        var e = Assert.Throws<JobException>(() => PubicHairDetectJob.Options(parameters));
        Assert.Contains(name, e.Message);
    }

    [Fact]
    public void BadInputs_AreRefused()
    {
        var (island, search) = Masks(64, 32, 32, 20, 20);
        var image = new PlanarImage(64, 64, 3);
        Assert.Throws<ArgumentException>(() => PubicHairDetector.Detect([]));
        Assert.Throws<ArgumentException>(() => PubicHairDetector.Detect([Tile(new PlanarImage(64, 32, 3), island, search)]));
        Assert.Throws<ArgumentException>(() => PubicHairDetector.Detect([Tile(image, island, search)], [new PubicHairSeamLink(0, 1, 1, 3, 1, 1)]));
        Assert.Throws<InvalidOperationException>(() => PubicHairDetector.Detect([Tile(image, island, new float[64 * 64])]));
    }

    // Job ---------------------------------------------------------------------------------------

    /// <summary>The synthetic body's navel landmark plus a pubic search area below it, on the torso tile.</summary>
    private const string Rules = """
        {
          "landmarks": {
            "navel": { "method": "midlinePit", "polygonGroups": [ "abdomen" ], "midline": 1.0, "inner": 1.5, "outer": 4.0 }
          },
          "masks": [
            { "name": "pubic_search", "tiles": [ "torso" ], "feather": 0.5, "regions": [ [ { "box": "navel", "lateral": [ 0, 4 ], "up": [ -9, -2 ] } ] ] },
            { "name": "far_away", "tiles": [ "torso" ], "regions": [ [ { "box": "navel", "lateral": [ 0, 1 ], "up": [ 400, 410 ] } ] ] }
          ]
        }
        """;

    [Fact]
    public void Job_WritesMaskScoreOverlayAndRecord_AndRepeatsByteForByte()
    {
        using var temp = new TempDir();
        var (figure, uv) = SyntheticBody.Write(temp.File("daz"));
        var rules = temp.File("rules.json");
        File.WriteAllText(rules, Rules);

        const int n = 1024;
        var skin = BlemishDetectionTests.Skin(n);
        var slopes = new PlanarImage(n, n, 2);
        // Hair below the navel on both halves of the synthetic body (two places in the UV layout).
        foreach (var side in new[] { 1, -1 })
        {
            var (x, y) = SyntheticBody.Texel(side * 2f, 5f, n);
            HairPainter.Paint(skin, new HairPainter.Patch(x, y, 40, 45, 220, 0.8f, HairPainter.Dark, 0.7f, (6, 14)), seed: 40 + side, slopes, 0.3f);
        }
        Directory.CreateDirectory(temp.File("textures"));
        var diffuse = temp.File(Path.Combine("textures", "torso.png"));
        ImageIO.SavePng(skin, diffuse);
        var normal = temp.File(Path.Combine("textures", "torsoN.png"));
        ImageIO.SavePng(Normals.NormalSlopes.Encode(slopes), normal);

        var job = Job(temp.File("out"), [figure, uv, diffuse, normal], ("rules", rules));
        var first = JobRunner.Run(job, temp.Path);
        var names = first.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        foreach (var prefix in new[] { "torso_pubic_mask_", "torso_pubic_score_", "torso_pubic_overlay_", "torso_pubic_normal_overlay_", "pubic_hair_" })
            Assert.Contains(names, name => name.StartsWith(prefix, StringComparison.Ordinal));

        var record = JsonNode.Parse(File.ReadAllText(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("pubic_hair_", StringComparison.Ordinal)).Path))!;
        Assert.Equal(1, record["schemaVersion"]!.GetValue<int>());
        Assert.Equal("pubic_search", record["rules"]!["search"]!.GetValue<string>());
        Assert.Equal(0.4, record["parameters"]!["threshold"]!.GetValue<double>(), 3);
        var tile = record["tiles"]![0]!;
        Assert.Equal("torso", tile["tile"]!.GetValue<string>());
        Assert.True(tile["normalMap"]!.GetValue<bool>());
        Assert.True(tile["maskTexels"]!.GetValue<int>() > 1000);
        Assert.True(tile["areaCm2"]!.GetValue<double>() > 1);
        var regions = record["regions"]!.AsArray();
        Assert.Equal(2, regions.Count); // one per half: the halves aren't joined in this mesh
        foreach (var region in regions)
            Assert.False(region!["crossesSeam"]!.GetValue<bool>());
        Assert.Contains("O7", record["notes"]![0]!.GetValue<string>());

        // The mask lies under the painted hair.
        var mask = ImageIO.Load(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("torso_pubic_mask_", StringComparison.Ordinal)).Path).Image;
        var (hx, hy) = SyntheticBody.Texel(2f, 5f, n);
        Assert.True(mask[0][hy * n + hx] > 0.5f);

        job.Output = temp.File("out2");
        var second = JobRunner.Run(job, temp.Path);
        static List<string> Outputs(JobResult result) =>
            result.Files.Select(f => f.Path).Where(p => !Path.GetFileName(p).StartsWith("job_", StringComparison.Ordinal)).ToList();
        var x1 = Outputs(first);
        var x2 = Outputs(second);
        Assert.Equal(x1.Select(Path.GetFileName), x2.Select(Path.GetFileName));
        for (var k = 0; k < x1.Count; k++)
            Assert.Equal(File.ReadAllBytes(x1[k]), File.ReadAllBytes(x2[k]));

        // The threshold slider is a job parameter: higher, a smaller mask.
        var strict = Job(temp.File("out3"), [figure, uv, diffuse], ("rules", rules), ("threshold", "0.9"));
        var strictRecord = JsonNode.Parse(File.ReadAllText(JobRunner.Run(strict, temp.Path).Files.Single(f => Path.GetFileName(f.Path).StartsWith("pubic_hair_", StringComparison.Ordinal)).Path))!;
        Assert.True(strictRecord["tiles"]![0]!["maskTexels"]!.GetValue<int>() < tile["maskTexels"]!.GetValue<int>());
    }

    [Fact]
    public void Job_RefusesTheGenitalsTile_BadInputsAndBadMasks()
    {
        using var temp = new TempDir();
        var (figure, uv) = SyntheticBody.Write(temp.File("daz"));
        var rules = temp.File("rules.json");
        File.WriteAllText(rules, Rules);
        Directory.CreateDirectory(temp.File("textures"));
        var diffuse = temp.File(Path.Combine("textures", "torso.png"));
        ImageIO.SavePng(BlemishDetectionTests.Skin(256), diffuse);

        var genitals = Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(temp.File("o1"), [figure, uv, diffuse, diffuse], ("rules", rules), ("tiles", "torso,genitals")), temp.Path));
        Assert.Contains("O7", genitals.Message);
        var count = Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(temp.File("o2"), [figure, uv, diffuse, diffuse, diffuse], ("rules", rules)), temp.Path));
        Assert.Contains("inputs", count.Message);
        Assert.Contains("no_such_mask", Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(temp.File("o3"), [figure, uv, diffuse], ("rules", rules), ("search", "no_such_mask")), temp.Path)).Message);
        Assert.Contains("threshold", Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(temp.File("o4"), [figure, uv, diffuse], ("rules", rules), ("threshold", "2")), temp.Path)).Message);
        Assert.Contains("sideways", Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(temp.File("o5"), [figure, uv, diffuse], ("rules", rules), ("normalConvention", "sideways")), temp.Path)).Message);
        Assert.Contains("twice", Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(temp.File("o6"), [figure, uv, diffuse], ("rules", rules), ("tiles", "torso,torso")), temp.Path)).Message);
        // A search area that misses the island: refused with the reason.
        var empty = Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(temp.File("o7"), [figure, uv, diffuse], ("rules", rules), ("search", "far_away")), temp.Path));
        Assert.Contains("empty", empty.Message);
    }

    [Fact]
    public void Job_IsRegistered()
    {
        Assert.Contains(PubicHairDetectJob.TypeName, JobRegistry.CreateDefault().Types);
    }

    private static JobFile Job(string output, IEnumerable<string> inputs, params (string Name, string Value)[] parameters)
    {
        var job = new JobFile { Type = PubicHairDetectJob.TypeName, Output = output, Inputs = [.. inputs] };
        foreach (var (name, value) in parameters)
            job.Parameters[name] = JsonValue.Create(value);
        return job;
    }

    private static void PaintLab(PlanarImage image, Func<int, int, float> darker)
    {
        var w = image.Width;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var dl = darker(x, y);
                if (dl == 0)
                    continue;
                var i = y * w + x;
                var lab = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]);
                var (r, g, b) = ColorSpace.LabToSrgb(new Lab(lab.L - dl, lab.A, lab.B));
                image[0][i] = (float)Math.Clamp(r, 0, 1);
                image[1][i] = (float)Math.Clamp(g, 0, 1);
                image[2][i] = (float)Math.Clamp(b, 0, 1);
            }
        }
    }
}
