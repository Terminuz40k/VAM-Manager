using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

/// <summary>
/// Blemish detection (T7-1, SPEC 8.2) on procedural skin: a skin tone with fine pore-like noise,
/// with blemishes painted at known places. Recall, position error and channel on the painted ones;
/// the same skin unpainted as the control; lines, large patches, faint spots, exclusions and the
/// island edge as things that must not be found.
/// </summary>
[Collection(LargeImages.Name)]
public class BlemishDetectionTests(Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<BlemishDetectionTests>>
{
    private void Dump(BlemishDetection d)
    {
        foreach (var c in d.Candidates)
            output.WriteLine($"#{c.Index} ({c.X:F1},{c.Y:F1}) {c.Channel} dL {c.DeltaL:F2} da {c.DeltaA:F2} A {c.AreaPx} circ {c.Circularity:F2} sL {c.RingSpreadL:F2} sA {c.RingSpreadA:F2}");
        output.WriteLine(string.Join(", ", d.Rejected.Select(p => $"{p.Key} {p.Value}")));
    }

    private const int Size = 1024;

    /// <summary>Skin: a light tone with a gentle gradient and fine noise (σ 0.6 px, about ±1 L*), seeded.</summary>
    internal static PlanarImage Skin(int size = Size, int seed = 3, float noise = 1f)
    {
        var random = new Random(seed);
        var n = size * size;
        var raw = new float[n];
        for (var i = 0; i < n; i++)
            raw[i] = (float)(random.NextDouble() - 0.5);
        var grain = Gaussian.Blur(raw, size, size, 0.6f * size / 1024f);
        var image = new PlanarImage(size, size, 3);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var i = y * size + x;
                var l = 72 + 6.0 * x / size - 3.0 * y / size + noise * 6 * grain[i];
                var (r, g, b) = ColorSpace.LabToSrgb(new Lab(l, 14, 16));
                image[0][i] = (float)r;
                image[1][i] = (float)g;
                image[2][i] = (float)b;
            }
        }
        return image;
    }

    /// <summary>
    /// Spots at a 1024 tile (× <paramref name="scale"/>): radii 1.5 to 5 px, the range SPEC 8.2's
    /// areas allow at 1024 (4 to 1500 px² at 4096 is 0.25 to 94 px² here).
    /// </summary>
    private static List<BlemishDetectionRealFileTests.Painted> Spots(float scale = 1f) =>
    [
        new(200 * scale, 200 * scale, 1.5f * scale, 12f, 1f),
        new(400 * scale, 200 * scale, 2f * scale, 8f, 1f),
        new(600 * scale, 200 * scale, 3f * scale, 7f, 2f),
        new(800 * scale, 200 * scale, 5f * scale, 10f, 1f),
        new(200 * scale, 450 * scale, 1.5f * scale, 1f, 14f),
        new(400 * scale, 450 * scale, 2.5f * scale, 1f, 7f),
        new(600 * scale, 450 * scale, 4f * scale, 0.5f, 8f),
        new(800 * scale, 450 * scale, 2f * scale, 9f, 8f),
        new(300 * scale, 700 * scale, 4.5f * scale, 12f, 9f),
    ];

    private static (BlemishCandidate? Candidate, float Distance) Nearest(BlemishDetection detection, float x, float y) =>
        detection.Candidates.Select(c => (c, MathF.Sqrt((c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y))))
            .OrderBy(m => m.Item2).Select(m => ((BlemishCandidate?)m.c, m.Item2)).FirstOrDefault((null, float.MaxValue));

    [Fact]
    public void PaintedBlemishes_AreFound_WithPositionAndChannel_AndTheControlHasNone()
    {
        var skin = Skin();
        var control = BlemishDetector.Detect(skin, null, null);
        Assert.Empty(control.Candidates);

        var spots = Spots();
        var detection = BlemishDetector.Detect(BlemishDetectionRealFileTests.Paint(skin, spots), null, null);
        Dump(detection);
        Assert.Equal(spots.Count, detection.Candidates.Count);
        foreach (var spot in spots)
        {
            var (candidate, distance) = Nearest(detection, spot.X, spot.Y);
            Assert.NotNull(candidate);
            Assert.True(distance < 1f, $"{spot}: {distance:F2} px off");
            var expected = spot.Kind switch { "dark" => BlemishChannel.Dark, "red" => BlemishChannel.Red, _ => BlemishChannel.Both };
            Assert.Equal(expected, candidate!.Channel);
            Assert.True(candidate.Score >= 1f);
            Assert.True(candidate.Circularity > 0.6f, $"{spot}: circularity {candidate.Circularity}");
            // The footprint is the blob, not its surround: roughly its painted area.
            var area = MathF.PI * spot.Radius * spot.Radius;
            Assert.InRange(candidate.AreaPx, 0.3f * area, 2.5f * area + 9);
        }
        Assert.Equal(Enumerable.Range(1, detection.Candidates.Count), detection.Candidates.Select(c => c.Index));
        Assert.True(detection.Candidates.Zip(detection.Candidates.Skip(1)).All(p => p.First.Score >= p.Second.Score));
    }

    [Fact]
    public void LinesLargePatchesAndFaintSpots_AreNotCandidates()
    {
        var skin = Skin();
        var image = skin.Clone();
        // A crease: a dark line 2 px wide, 300 px long.
        PaintLab(image, (x, y) => MathF.Abs(y - 300) <= 1 && x is > 100 and < 400 ? 12f : 0f, 0f);
        // A large dark patch (radius 40 px: area 5000, over 1500).
        PaintLab(image, (x, y) => (x - 700) * (x - 700) + (y - 300) * (y - 300) < 40 * 40 ? 10f : 0f, 0f);
        // Faint spots: 2 L* darker, 2 a* redder.
        PaintLab(image, (x, y) => (x - 300) * (x - 300) + (y - 700) * (y - 700) < 16 ? 2f : 0f, 0f);
        PaintLab(image, (_, _) => 0f, (x, y) => (x - 500) * (x - 500) + (y - 700) * (y - 700) < 16 ? 2f : 0f);
        var detection = BlemishDetector.Detect(image, null, null);
        Dump(detection);
        Assert.Empty(detection.Candidates);
        Assert.True(detection.Rejected.GetValueOrDefault("elongated") + detection.Rejected.GetValueOrDefault("large") > 0);
    }

    [Fact]
    public void Exclusions_HideFeatures_AndTheirEdgesDoNotFire()
    {
        var skin = Skin();
        var image = skin.Clone();
        // A nipple-like feature: a dark and red disc of blemish size (radius 5 px), so only the exclusion hides it.
        bool InFeature(int x, int y) => (x - 500) * (x - 500) + (y - 500) * (y - 500) < 5 * 5;
        PaintLab(image, (x, y) => InFeature(x, y) ? 15f : 0f, 0f);
        PaintLab(image, (_, _) => 0f, (x, y) => InFeature(x, y) ? 12f : 0f);
        var exclude = new float[Size * Size];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
                exclude[y * Size + x] = (x - 500) * (x - 500) + (y - 500) * (y - 500) < 9 * 9 ? 1f : 0f;
        }
        // A real blemish just outside the exclusion is still found.
        var spot = new BlemishDetectionRealFileTests.Painted(520, 500, 3f, 10f, 1f);
        var painted = BlemishDetectionRealFileTests.Paint(image, [spot]);
        var detection = BlemishDetector.Detect(painted, null, exclude);
        var only = Assert.Single(detection.Candidates);
        Assert.True(MathF.Abs(only.X - spot.X) < 1 && MathF.Abs(only.Y - spot.Y) < 1);
        Assert.All(only.Texels, i => Assert.Equal(0f, exclude[i]));

        var unexcluded = BlemishDetector.Detect(painted, null, null);
        Dump(unexcluded);
        Assert.Contains(unexcluded.Candidates, c => MathF.Abs(c.X - 500) < 3 && MathF.Abs(c.Y - 500) < 3);
    }

    [Fact]
    public void IslandEdges_DoNotFire_AndGutterIsIgnored()
    {
        var skin = Skin();
        var island = new float[Size * Size];
        var image = skin.Clone();
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var i = y * Size + x;
                var inside = x is > 100 and < 900 && y is > 100 and < 900 && !((x - 300) * (x - 300) + (y - 300) * (y - 300) < 20 * 20);
                island[i] = inside ? 1f : 0f;
                if (!inside)
                {
                    // Gutter: black, with a small bright and dark speckle that must not count.
                    for (var c = 0; c < 3; c++)
                        image[c][i] = (x + y) % 37 == 0 ? 0.9f : 0f;
                }
            }
        }
        var detection = BlemishDetector.Detect(image, island, null);
        Assert.Empty(detection.Candidates);
    }

    [Fact]
    public void Detection_IsDeterministic_AndScalesWithTheTile()
    {
        var spots = Spots(2f);
        var large = BlemishDetectionRealFileTests.Paint(Skin(2048, seed: 5), spots);
        var first = BlemishDetector.Detect(large, null, null);
        var second = BlemishDetector.Detect(large, null, null);
        Dump(first);
        Assert.Equal(first.Mask, second.Mask);
        Assert.Equal(first.Candidates.Select(c => (c.X, c.Y, c.Score)), second.Candidates.Select(c => (c.X, c.Y, c.Score)));
        // At twice the size (scales and areas follow the tile) the same spots are found, and nothing else.
        Assert.Equal(spots.Count, first.Candidates.Count);
        foreach (var spot in spots)
            Assert.True(Nearest(first, spot.X, spot.Y).Distance < 1.5f, $"{spot} not found at 2048");
    }

    [Fact]
    public void Options_Scales_StepBySqrtTwoAndFollowTheTile()
    {
        var scales = BlemishOptions.Default.Scales(4096);
        Assert.Equal(2f, scales[0], 4);
        Assert.Equal(6, scales.Length); // 2, 2.83, 4, 5.66, 8, 11.31
        Assert.True(scales[^1] <= 12f);
        Assert.Equal(1f, BlemishOptions.Default.Scales(2048)[0], 4);
    }

    [Theory]
    [InlineData("deltaL", "0")]
    [InlineData("deltaA", "NaN")]
    [InlineData("minScalePx", "0.1")]
    [InlineData("maxScalePx", "1")]
    [InlineData("maxAreaPx", "2")]
    [InlineData("minCircularity", "1.5")]
    [InlineData("maxRingShare", "-1")]
    [InlineData("minRingContrast", "Infinity")]
    public void Job_RejectsBadParameters(string name, string value)
    {
        using var temp = new TempDir();
        Directory.CreateDirectory(temp.File("in"));
        var inputs = new[] { "a.dsf", "b.dsf", "c.png" }.Select(f => temp.File(Path.Combine("in", f))).ToArray();
        foreach (var file in inputs)
            File.WriteAllText(file, "");
        var job = Job(temp.File("out"), inputs, ("tile", "face"), (name, value));
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, temp.Path));
        Assert.Contains(name, e.Message);
    }

    [Fact]
    public void Job_IsRegistered()
    {
        Assert.Contains(BlemishDetectJob.TypeName, JobRegistry.CreateDefault().Types);
    }

    private const string FaceRules = """
        {
          "landmarks": { "eye": { "method": "opening", "sided": true, "groups": [ "Sclera" ] } },
          "masks": [
            { "name": "face_features", "tiles": [ "face" ], "feather": 0.2, "regions": [ [ { "group": [ "Lips" ], "grow": 0.3 } ], [ { "near": "eye", "radius": 0.6 } ] ] }
          ]
        }
        """;

    [Fact]
    public void Job_WritesCandidatesMaskAndOverlay_SkipsTheExcludedFeature_AndRepeatsByteForByte()
    {
        using var temp = new TempDir();
        var (figure, uv) = SyntheticBody.Json();
        figure = figure.Replace("\"Torso\", \"Nipples\", \"Sclera\", \"Ears\"", "\"Face\", \"Lips\", \"Sclera\", \"Nostrils\"", StringComparison.Ordinal);
        Directory.CreateDirectory(temp.File("daz"));
        var figurePath = temp.File(Path.Combine("daz", "SyntheticFace.dsf"));
        var uvPath = temp.File(Path.Combine("daz", "SyntheticUv.dsf"));
        File.WriteAllText(figurePath, figure);
        File.WriteAllText(uvPath, uv);
        var rules = temp.File("rules.json");
        File.WriteAllText(rules, FaceRules);

        // The synthetic "Lips" patch sits where the body's nipples are: paint it dark, plus one blemish on the skin.
        const int n = 1024;
        var skin = Skin(n);
        var (lx, ly) = SyntheticBody.Texel(SyntheticBody.NippleX, SyntheticBody.NippleY, n);
        var (bx, by) = SyntheticBody.Texel(3f, 12f, n);
        var image = BlemishDetectionRealFileTests.Paint(skin,
        [
            new(lx, ly, 20f, 15f, 6f),
            new(bx, by, 3f, 10f, 2f),
        ]);
        var diffuse = temp.File(Path.Combine("textures", "face.png"));
        Directory.CreateDirectory(Path.GetDirectoryName(diffuse)!);
        ImageIO.SavePng(image, diffuse);

        var job = Job(temp.File("out"), [figurePath, uvPath, diffuse], ("tile", "face"), ("rules", rules));
        var first = JobRunner.Run(job, temp.Path);
        var names = first.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        foreach (var prefix in new[] { "face_blemish_mask_", "face_blemish_overlay_", "face_blemish_candidates_" })
            Assert.Contains(names, name => name.StartsWith(prefix, StringComparison.Ordinal));

        var record = JsonNode.Parse(File.ReadAllText(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("face_blemish_candidates_", StringComparison.Ordinal)).Path))!;
        Assert.Equal("diffuse", record["source"]!.GetValue<string>());
        Assert.Equal("face_features", record["exclude"]![0]!.GetValue<string>());
        var candidates = record["candidates"]!.AsArray();
        var candidate = Assert.Single(candidates)!;
        Assert.Equal("face-d0001", candidate["id"]!.GetValue<string>());
        Assert.Equal("face", candidate["tile"]!.GetValue<string>());
        Assert.Equal("diffuse", candidate["source"]!.GetValue<string>());
        Assert.Equal("L", candidate["channel"]!.GetValue<string>());
        Assert.True(Math.Abs(candidate["x"]!.GetValue<double>() - bx) < 1.5 && Math.Abs(candidate["y"]!.GetValue<double>() - by) < 1.5);
        var position = candidate["position"]!.AsArray();
        Assert.True(Math.Abs(position[0]!.GetValue<double>() - 3) < 0.2 && Math.Abs(position[1]!.GetValue<double>() - 12) < 0.2);
        foreach (var key in new[] { "score", "box", "areaPx", "radiusPx", "circularity", "deltaL", "deltaA", "scalePx" })
            Assert.NotNull(candidate[key]);

        job.Output = temp.File("out2");
        var second = JobRunner.Run(job, temp.Path);
        static List<string> Outputs(JobResult result) =>
            result.Files.Select(f => f.Path).Where(p => !Path.GetFileName(p).StartsWith("job_", StringComparison.Ordinal)).ToList();
        var a = Outputs(first);
        var b = Outputs(second);
        Assert.Equal(a.Select(Path.GetFileName), b.Select(Path.GetFileName));
        for (var k = 0; k < a.Count; k++)
            Assert.Equal(File.ReadAllBytes(a[k]), File.ReadAllBytes(b[k]));

        // Without the exclusion, the dark "lips" patch is too big to be a blemish but nothing breaks; an unknown mask name is refused.
        var bad = Job(temp.File("out3"), [figurePath, uvPath, diffuse], ("tile", "face"), ("rules", rules), ("exclude", "no_such_mask"));
        Assert.ThrowsAny<JobException>(() => JobRunner.Run(bad, temp.Path));
        var noTile = Job(temp.File("out4"), [figurePath, uvPath, diffuse]);
        Assert.Contains("tile", Assert.ThrowsAny<JobException>(() => JobRunner.Run(noTile, temp.Path)).Message);
    }

    private static JobFile Job(string output, IEnumerable<string> inputs, params (string Name, string Value)[] parameters)
    {
        var job = new JobFile { Type = BlemishDetectJob.TypeName, Output = output, Inputs = [.. inputs] };
        foreach (var (name, value) in parameters)
            job.Parameters[name] = JsonValue.Create(value);
        return job;
    }

    private static void PaintLab(PlanarImage image, Func<int, int, float> darker, float redder) =>
        PaintLab(image, darker, (_, _) => redder);

    private static void PaintLab(PlanarImage image, Func<int, int, float> darker, Func<int, int, float> redder)
    {
        var w = image.Width;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < w; x++)
            {
                float dl = darker(x, y), da = redder(x, y);
                if (dl == 0 && da == 0)
                    continue;
                var i = y * w + x;
                var lab = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]);
                var (r, g, b) = ColorSpace.LabToSrgb(new Lab(lab.L - dl, lab.A + da, lab.B));
                image[0][i] = (float)Math.Clamp(r, 0, 1);
                image[1][i] = (float)Math.Clamp(g, 0, 1);
                image[2][i] = (float)Math.Clamp(b, 0, 1);
            }
        }
    }
}
