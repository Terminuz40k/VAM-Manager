using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using Bump = VarManager.Textures.Tests.NormalBlemishRealFileTests.Bump;

namespace VarManager.Textures.Tests;

/// <summary>
/// Normal-map blemish detection and the cross-reference with the diffuse (T7-2, SPEC 8.3) on
/// procedural maps: a pseudo normal map made from a seeded pore-like height field (8-bit, VaM's
/// DirectX convention), with bumps and pits painted at known places. The unpainted map is the
/// control; creases, broad shape, a flat map and the island edge must not fire.
/// </summary>
[Collection(LargeImages.Name)]
public class NormalBlemishDetectionTests(Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<NormalBlemishDetectionTests>>
{
    private const int Size = 1024;

    private void Dump(NormalBlemishDetection d)
    {
        foreach (var c in d.Candidates)
            output.WriteLine($"n{c.Index} ({c.X:F1},{c.Y:F1}) {c.Relief} {c.Response:F1}sd A {c.AreaPx} circ {c.Circularity:F2} s {c.ScalePx:F2} ring {c.RingSpread:F2}");
        output.WriteLine(string.Join(", ", d.Rejected.Select(p => $"{p.Key} {p.Value}")) + "; noise " + string.Join(" ", d.Noise.Select(v => v.ToString("G3"))));
    }

    /// <summary>
    /// A pseudo normal map: pores (white noise blurred at 0.6 px × s, height about ±0.04 texel) over a gentle
    /// dome (shape, not detail), as 8-bit DirectX normals.
    /// </summary>
    internal static PlanarImage PseudoNormal(int size = Size, int seed = 7, float pores = 1f, Func<int, int, float>? extraHeight = null)
    {
        var random = new Random(seed);
        var n = size * size;
        var raw = new float[n];
        for (var i = 0; i < n; i++)
            raw[i] = (float)(random.NextDouble() - 0.5);
        var grain = Gaussian.Blur(raw, size, size, 0.6f * size / 1024f);
        var height = new float[n];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                float u = (x - size / 2f) / size, v = (y - size / 2f) / size;
                height[y * size + x] = pores * 0.3f * grain[y * size + x] - 40f * (u * u + v * v) * size / 1024f + (extraHeight?.Invoke(x, y) ?? 0f);
            }
        }
        return Quantize(NormalSlopes.Encode(NormalSlopes.FromHeight(height, size, size, 1f)));
    }

    internal static PlanarImage Quantize(PlanarImage image)
    {
        for (var c = 0; c < image.Channels; c++)
        {
            var plane = image[c];
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        }
        return image;
    }

    /// <summary>Bumps at a 1024 tile: radius 1.5 to 5 px (moles of 3 to 10 px at 1024), raised and pits.</summary>
    private static List<Bump> Bumps() =>
    [
        new(200, 200, 1.5f, 0.5f, false),
        new(400, 200, 2f, -0.4f, false),
        new(600, 200, 3f, 0.3f, false),
        new(800, 200, 5f, -0.3f, false),
        new(200, 450, 4f, 0.25f, false),
        new(400, 450, 2.5f, -0.5f, false),
        new(600, 450, 3.5f, 0.4f, false),
        new(800, 450, 4.5f, -0.25f, false),
    ];

    private static (NormalBlemishCandidate? Candidate, float Distance) Nearest(NormalBlemishDetection d, float x, float y) =>
        d.Candidates.Select(c => (c, MathF.Sqrt((c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y))))
            .OrderBy(m => m.Item2).Select(m => ((NormalBlemishCandidate?)m.c, m.Item2)).FirstOrDefault((null, float.MaxValue));

    [Fact]
    public void PaintedBumpsAndPits_AreFound_WithPositionAndRelief_AndTheControlHasNone()
    {
        var normal = PseudoNormal();
        var control = NormalBlemishDetector.Detect(normal, NormalConvention.DirectX, null, null);
        Dump(control);
        Assert.Empty(control.Candidates);

        var bumps = Bumps();
        var detection = NormalBlemishDetector.Detect(NormalBlemishRealFileTests.PaintBumps(normal, bumps), NormalConvention.DirectX, null, null);
        Dump(detection);
        Assert.Equal(bumps.Count, detection.Candidates.Count);
        foreach (var bump in bumps)
        {
            var (candidate, distance) = Nearest(detection, bump.X, bump.Y);
            Assert.NotNull(candidate);
            Assert.True(distance < 1.5f, $"{bump}: {distance:F2} px off");
            Assert.Equal(bump.Relief, candidate!.Relief);
            Assert.True(candidate.Score >= 1f);
            Assert.True(candidate.Circularity > 0.5f, $"{bump}: circularity {candidate.Circularity}");
            // The footprint covers the dome out to its foot: roughly its painted area.
            Assert.InRange(candidate.AreaPx, 0.4f * MathF.PI * bump.Radius * bump.Radius, 3f * MathF.PI * bump.Radius * bump.Radius + 9);
            Assert.True(candidate.CoreAreaPx < candidate.AreaPx || candidate.AreaPx <= 2);
        }
        Assert.Equal(Enumerable.Range(1, detection.Candidates.Count), detection.Candidates.Select(c => c.Index));
        Assert.True(detection.Candidates.Zip(detection.Candidates.Skip(1)).All(p => p.First.Score >= p.Second.Score));
    }

    [Fact]
    public void CreasesBroadShapeAndAFlatMap_AreNotCandidates()
    {
        // A crease (a groove 2 px wide, 300 px long), a broad dome (radius 60 px) and a shallow wide pit.
        static float Extra(int x, int y)
        {
            var h = 0f;
            if (x is > 100 and < 400)
                h -= 1.5f * MathF.Exp(-(y - 300) * (y - 300) / 2f);
            var r2 = ((x - 700) * (x - 700) + (y - 300) * (y - 300)) / (60f * 60f);
            if (r2 < 1)
                h += 12f * (1 - r2) * (1 - r2);
            return h;
        }
        var detection = NormalBlemishDetector.Detect(PseudoNormal(extraHeight: Extra), NormalConvention.DirectX, null, null);
        Dump(detection);
        Assert.Empty(detection.Candidates);

        // A flat map (every texel the same normal): the noise floor keeps rounding from counting.
        var flat = new PlanarImage(512, 512, 3);
        Array.Fill(flat[0], 0.5f);
        Array.Fill(flat[1], 0.5f);
        Array.Fill(flat[2], 1f);
        flat[0][100 * 512 + 100] = 0.5f + 1f / 255f; // one 8-bit step
        Assert.Empty(NormalBlemishDetector.Detect(flat, NormalConvention.DirectX, null, null).Candidates);
    }

    [Fact]
    public void IslandEdgesAndExclusions_DoNotFire()
    {
        var normal = PseudoNormal();
        var island = new float[Size * Size];
        var exclude = new float[Size * Size];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var i = y * Size + x;
                var inside = x is > 100 and < 900 && y is > 100 and < 900 && !((x - 300) * (x - 300) + (y - 300) * (y - 300) < 20 * 20);
                island[i] = inside ? 1f : 0f;
                exclude[i] = (x - 600) * (x - 600) + (y - 600) * (y - 600) < 12 * 12 ? 1f : 0f;
                if (!inside)
                {
                    // Gutter: black (decodes to steep slopes) with a speckle.
                    for (var c = 0; c < 3; c++)
                        normal[c][i] = (x + y) % 37 == 0 ? 0.9f : 0f;
                }
            }
        }
        // A strong bump inside the exclusion (a nipple, say) and one just outside it.
        var painted = NormalBlemishRealFileTests.PaintBumps(normal, [new Bump(600, 600, 5f, 0.6f, false), new Bump(625, 600, 3f, 0.4f, false)]);
        var detection = NormalBlemishDetector.Detect(painted, NormalConvention.DirectX, island, exclude);
        Dump(detection);
        var only = Assert.Single(detection.Candidates);
        Assert.True(MathF.Abs(only.X - 625) < 1.5f && MathF.Abs(only.Y - 600) < 1.5f);
        Assert.All(only.Texels, i => Assert.Equal(0f, exclude[i]));
    }

    [Fact]
    public void Convention_IsHonoured()
    {
        // The same raised bump written with OpenGL green: read as OpenGL it is raised.
        var slopes = NormalSlopes.Decode(PseudoNormal(512), NormalConvention.DirectX);
        var gl = Quantize(NormalSlopes.Encode(slopes, NormalConvention.OpenGL));
        var painted = NormalBlemishRealFileTests.PaintBumps(gl, [new Bump(256, 256, 3f, 0.4f, false)], NormalConvention.OpenGL);
        var detection = NormalBlemishDetector.Detect(painted, NormalConvention.OpenGL, null, null);
        Dump(detection);
        var only = Assert.Single(detection.Candidates);
        Assert.Equal(NormalRelief.Raised, only.Relief);
    }

    [Fact]
    public void CrossReference_TagsDiffuseNormalAndBoth()
    {
        const int n = Size;
        var skin = BlemishDetectionTests.Skin(n);
        // On both maps (200, 200); diffuse only (500, 200); normal only (800, 200); both with the normal
        // blob 2.9 px off-centre (500, 600): beyond 4 px × s (1 px at 1024), matched by footprint overlap.
        var diffuse = BlemishDetectionRealFileTests.Paint(skin,
        [
            new(200, 200, 3f, 10f, 2f),
            new(500, 200, 3f, 10f, 2f),
            new(500, 600, 4f, 10f, 2f),
        ]);
        var normal = NormalBlemishRealFileTests.PaintBumps(PseudoNormal(n),
        [
            new Bump(200, 200, 3f, 0.4f, false),
            new Bump(800, 200, 3f, 0.4f, false),
            new Bump(502.5f, 601.5f, 4f, -0.4f, false),
        ]);
        var d = BlemishDetector.Detect(diffuse, null, null);
        var nd = NormalBlemishDetector.Detect(normal, NormalConvention.DirectX, null, null);
        Dump(nd);
        Assert.Equal(3, d.Candidates.Count);
        Assert.Equal(3, nd.Candidates.Count);
        var cross = BlemishCrossReference.Build(d, nd, NormalBlemishOptions.Default.CrossRadiusPx);
        string SourceAt(float x, float y) => cross.SourceOf(d.Candidates.ToList().FindIndex(c => MathF.Abs(c.X - x) < 2 && MathF.Abs(c.Y - y) < 2));
        Assert.Equal(BlemishSource.Both, SourceAt(200, 200));
        Assert.Equal(BlemishSource.Diffuse, SourceAt(500, 200));
        Assert.Equal(BlemishSource.Both, SourceAt(500, 600));
        var normalOnly = Assert.Single(cross.NormalOnly);
        Assert.True(MathF.Abs(normalOnly.X - 800) < 1.5f);
        Assert.Equal(2, cross.BothCount);
    }

    [Fact]
    public void Detection_IsDeterministic_AndScalesWithTheTile()
    {
        var bumps = Bumps().Select(b => b with { X = b.X * 2, Y = b.Y * 2, Radius = b.Radius * 2 }).ToList();
        var image = NormalBlemishRealFileTests.PaintBumps(PseudoNormal(2048, seed: 9), bumps);
        var first = NormalBlemishDetector.Detect(image, NormalConvention.DirectX, null, null);
        var second = NormalBlemishDetector.Detect(image, NormalConvention.DirectX, null, null);
        Dump(first);
        Assert.Equal(first.Mask, second.Mask);
        Assert.Equal(first.Response, second.Response);
        Assert.Equal(first.Candidates.Select(c => (c.X, c.Y, c.Score)), second.Candidates.Select(c => (c.X, c.Y, c.Score)));
        Assert.Equal(bumps.Count, first.Candidates.Count);
        foreach (var bump in bumps)
            Assert.True(Nearest(first, bump.X, bump.Y).Distance < 2f, $"{bump} not found at 2048");
    }

    [Fact]
    public void Options_AreChecked()
    {
        Assert.Throws<ArgumentException>(() => new NormalBlemishOptions { Threshold = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new NormalBlemishOptions { MinScalePx = 4, MaxScalePx = 2 }.Validate());
        Assert.Throws<ArgumentException>(() => new NormalBlemishOptions { CrossRadiusPx = float.NaN }.Validate());
        Assert.Throws<ArgumentException>(() => new NormalBlemishOptions { LocalNoiseSigmaPx = -1 }.Validate());
        Assert.Equal(BlemishOptions.Default.Scales(4096), NormalBlemishOptions.Default.Scales(4096));
    }

    // The job -----------------------------------------------------------------------------------

    private const string FaceRules = """
        {
          "landmarks": { "eye": { "method": "opening", "sided": true, "groups": [ "Sclera" ] } },
          "masks": [
            { "name": "face_features", "tiles": [ "face" ], "feather": 0.2, "regions": [ [ { "group": [ "Lips" ], "grow": 0.3 } ], [ { "near": "eye", "radius": 0.6 } ] ] }
          ]
        }
        """;

    /// <summary>
    /// The job with a normal map: a blemish on both maps (tagged both, its normal match listed), one
    /// on the diffuse only, one on the normal only (its own id, source normal, relief), the mask
    /// covering all, the normal overlay written, byte-identical on a rerun; a normal map at twice the
    /// tile size is box-averaged and gives the same tags.
    /// </summary>
    [Fact]
    public void Job_WithANormalMap_TagsEachCandidate_AndRepeatsByteForByte()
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

        const int n = 1024;
        var (ax, ay) = SyntheticBody.Texel(3f, 12f, n);  // both
        var (bx, by) = SyntheticBody.Texel(-3f, 12f, n); // diffuse only
        var (cx, cy) = SyntheticBody.Texel(3f, 8f, n);   // normal only
        var diffuse = BlemishDetectionRealFileTests.Paint(BlemishDetectionTests.Skin(n), [new(ax, ay, 3f, 10f, 2f), new(bx, by, 3f, 10f, 2f)]);
        var normal = NormalBlemishRealFileTests.PaintBumps(PseudoNormal(n), [new Bump(ax, ay, 3f, 0.4f, false), new Bump(cx, cy, 3f, -0.4f, false)]);
        Directory.CreateDirectory(temp.File("textures"));
        var diffusePath = temp.File(Path.Combine("textures", "face.png"));
        var normalPath = temp.File(Path.Combine("textures", "faceN.png"));
        ImageIO.SavePng(diffuse, diffusePath);
        ImageIO.SavePng(normal, normalPath);

        var job = Job(temp.File("out"), [figurePath, uvPath, diffusePath, normalPath], ("tile", "face"), ("rules", rules));
        var first = JobRunner.Run(job, temp.Path);
        var names = first.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        foreach (var prefix in new[] { "face_blemish_mask_", "face_blemish_overlay_", "face_blemish_normal_overlay_", "face_blemish_candidates_" })
            Assert.Contains(names, name => name.StartsWith(prefix, StringComparison.Ordinal));
        var record = Record(first);
        output.WriteLine(record.ToJsonString());
        AssertTags(record, ax, ay, bx, by, cx, cy);
        Assert.Equal("none", record["normal"]!["resampled"]!.GetValue<string>());
        Assert.Equal("directx", record["normal"]!["convention"]!.GetValue<string>());

        // The mask covers the normal-only candidate too.
        var mask = ImageIO.Load(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("face_blemish_mask_", StringComparison.Ordinal)).Path).Image;
        Assert.True(mask[0][(int)MathF.Round(cy) * n + (int)MathF.Round(cx)] > 0.5f);

        job.Output = temp.File("out2");
        var second = JobRunner.Run(job, temp.Path);
        static List<string> Outputs(JobResult result) =>
            result.Files.Select(f => f.Path).Where(p => !Path.GetFileName(p).StartsWith("job_", StringComparison.Ordinal)).ToList();
        var a = Outputs(first);
        var b = Outputs(second);
        Assert.Equal(a.Select(Path.GetFileName), b.Select(Path.GetFileName));
        for (var k = 0; k < a.Count; k++)
            Assert.Equal(File.ReadAllBytes(a[k]), File.ReadAllBytes(b[k]));

        // The normal map at twice the size: box-averaged to the tile, same tags.
        var big = new PlanarImage(2 * n, 2 * n, 3);
        for (var c = 0; c < 3; c++)
        {
            for (var y = 0; y < 2 * n; y++)
            {
                for (var x = 0; x < 2 * n; x++)
                    big[c][y * 2 * n + x] = normal[c][(y / 2) * n + x / 2];
            }
        }
        var bigPath = temp.File(Path.Combine("textures", "faceN2.png"));
        ImageIO.SavePng(big, bigPath);
        var bigJob = Job(temp.File("out3"), [figurePath, uvPath, diffusePath, bigPath], ("tile", "face"), ("rules", rules));
        var bigRecord = Record(JobRunner.Run(bigJob, temp.Path));
        AssertTags(bigRecord, ax, ay, bx, by, cx, cy);
        Assert.StartsWith("box 2x", bigRecord["normal"]!["resampled"]!.GetValue<string>(), StringComparison.Ordinal);

        // Without the normal map the record is as T7-1 wrote it: every candidate source diffuse.
        var plain = Record(JobRunner.Run(Job(temp.File("out4"), [figurePath, uvPath, diffusePath], ("tile", "face"), ("rules", rules)), temp.Path));
        Assert.Null(plain["normal"]);
        Assert.All(plain["candidates"]!.AsArray(), c => Assert.Equal("diffuse", c!["source"]!.GetValue<string>()));
        Assert.Equal(2, plain["count"]!.GetValue<int>());
    }

    private static JsonNode Record(JobResult result) =>
        JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("face_blemish_candidates_", StringComparison.Ordinal)).Path))!;

    private static void AssertTags(JsonNode record, float ax, float ay, float bx, float by, float cx, float cy)
    {
        Assert.Equal("diffuse", record["source"]!.GetValue<string>());
        Assert.Equal(["diffuse", "normal"], record["sources"]!.AsArray().Select(s => s!.GetValue<string>()));
        var candidates = record["candidates"]!.AsArray().Select(c => c!).ToList();
        Assert.Equal(3, candidates.Count);
        Assert.Equal(3, record["count"]!.GetValue<int>());
        Assert.Equal(1, record["counts"]!["diffuse"]!.GetValue<int>());
        Assert.Equal(1, record["counts"]!["normal"]!.GetValue<int>());
        Assert.Equal(1, record["counts"]!["both"]!.GetValue<int>());
        JsonNode At(float x, float y) => candidates.Single(c => Math.Abs(c["x"]!.GetValue<double>() - x) < 2 && Math.Abs(c["y"]!.GetValue<double>() - y) < 2);
        var both = At(ax, ay);
        Assert.Equal("both", both["source"]!.GetValue<string>());
        Assert.Matches("^face-d[0-9]{4}$", both["id"]!.GetValue<string>());
        var match = Assert.Single(both["normal"]!.AsArray())!;
        Assert.Matches("^face-n[0-9]{4}$", match["id"]!.GetValue<string>());
        Assert.Equal("raised", match["relief"]!.GetValue<string>());
        var diffuseOnly = At(bx, by);
        Assert.Equal("diffuse", diffuseOnly["source"]!.GetValue<string>());
        Assert.Null(diffuseOnly["normal"]);
        var normalOnly = At(cx, cy);
        Assert.Equal("normal", normalOnly["source"]!.GetValue<string>());
        Assert.Matches("^face-n[0-9]{4}$", normalOnly["id"]!.GetValue<string>());
        Assert.Equal("pit", normalOnly["relief"]!.GetValue<string>());
        Assert.Equal("face", normalOnly["tile"]!.GetValue<string>());
        foreach (var key in new[] { "score", "box", "areaPx", "radiusPx", "circularity", "scalePx", "response", "position" })
            Assert.NotNull(normalOnly[key]);
    }

    [Theory]
    [InlineData("normalThreshold", "0")]
    [InlineData("normalMinScalePx", "NaN")]
    [InlineData("normalMaxAreaPx", "1")]
    [InlineData("crossRadiusPx", "-2")]
    [InlineData("normalLocalNoiseSigmaPx", "Infinity")]
    [InlineData("normalConvention", "sideways")]
    public void Job_RejectsBadNormalParameters(string name, string value)
    {
        using var temp = new TempDir();
        Directory.CreateDirectory(temp.File("in"));
        var inputs = new[] { "a.dsf", "b.dsf", "c.png", "d.png" }.Select(f => temp.File(Path.Combine("in", f))).ToArray();
        foreach (var file in inputs)
            File.WriteAllText(file, "");
        var job = Job(temp.File("out"), inputs, ("tile", "face"), (name, value));
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, temp.Path));
        Assert.Contains(name, e.Message);
    }

    private static JobFile Job(string output, IEnumerable<string> inputs, params (string Name, string Value)[] parameters)
    {
        var job = new JobFile { Type = BlemishDetectJob.TypeName, Output = output, Inputs = [.. inputs] };
        foreach (var (name, value) in parameters)
            job.Parameters[name] = JsonValue.Create(value);
        return job;
    }
}
