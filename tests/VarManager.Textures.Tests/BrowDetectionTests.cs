using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Brows;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests;

/// <summary>
/// Brow detection (T4-1) on the synthetic body (<see cref="SyntheticBody"/>): a brow painted in 3D
/// above each eye, rasterized through the UV layout. The body's right half is laid out mirrored
/// and upside down against its left half, and a second layout mirrors the whole texture (u → 1 − u),
/// so "the end nearer the image centre" or "the left end in the image" can't pass by luck: only the
/// 3D rule finds the medial end on both. No DAZ files needed.
/// </summary>
public class BrowDetectionTests : IClassFixture<ReleaseAfterClass<BrowDetectionTests>>
{
    private const int Resolution = 1024;

    /// <summary>Lateral distance (cm, from the midline) of the painted brow's head and tail.</summary>
    private const float HeadX = SyntheticBody.EyeX - 1.3f, TailX = SyntheticBody.EyeX + 1.3f;

    private const float SkinL = 70f, BrowL = 40f, SmudgeL = 58f, BridgeL = 64f;

    private static MaskRuleSet Rules() =>
        MaskRuleSet.Load(new MemoryStream(Encoding.UTF8.GetBytes(SyntheticBody.Rules)), "synthetic-rules.json", ["body"]);

    private sealed record Scene(UvTileMaps Maps, RegionMaskGenerator Generator, float[] Left, float[] Right, float[] Exclude);

    private static readonly CacheDictionary<bool, Scene> Scenes = [];

    private static Scene Build(bool mirrorLayout)
    {
        lock (Scenes)
        {
            if (Scenes.TryGetValue(mirrorLayout, out var scene))
                return scene;
            var (geometry, uvSet) = SyntheticBody.Load();
            if (mirrorLayout)
            {
                for (var i = 0; i < uvSet.UvCount; i++)
                    uvSet.Uvs[2 * i] = 1f - uvSet.Uvs[2 * i];
            }
            var maps = UvTileMapBuilder.Build(geometry, uvSet, SyntheticBody.Tile, Resolution);
            var generator = new RegionMaskGenerator(geometry, Rules(), SyntheticBody.SkinGroups);
            var left = generator.Generate(maps, "brow_L")[0];
            var right = generator.Generate(maps, "brow_R")[0];
            var exclude = BrowDetector.EyeExclusion(maps, generator.Landmarks.Get("eye", 1), generator.Landmarks.Get("eye", -1),
                BrowDetectionOptions.Default.EyeMarginCm, left.Zip(right, Math.Max).ToArray());
            return Scenes[mirrorLayout] = new Scene(maps, generator, left, right, exclude);
        }
    }

    /// <summary>The painted brow's centre line (cm up) and half thickness at lateral distance a from its head.</summary>
    private static (float Center, float Half) BrowAt(float a) =>
        (SyntheticBody.EyeY + 1.85f + 0.15f * MathF.Sin(MathF.PI * a / (TailX - HeadX)), 0.3f - 0.18f * a / (TailX - HeadX));

    private static bool InBrow(Vector3 p)
    {
        var a = MathF.Abs(p.X) - HeadX;
        if (a < 0 || a > TailX - HeadX)
            return false;
        var (center, half) = BrowAt(a);
        return MathF.Abs(p.Y - center) <= half;
    }

    /// <summary>
    /// A grey skin with both brows painted. With <paramref name="smudge"/>, a dark band of lid
    /// make-up sits under each brow, joined to the brow's head by a paler bridge.
    /// </summary>
    private static PlanarImage Paint(UvTileMaps maps, bool smudge = false, bool brows = true, float browL = BrowL, bool patchy = false)
    {
        var plane = new float[maps.TexelCount];
        for (var y = 0; y < Resolution; y++)
        {
            for (var x = 0; x < Resolution; x++)
            {
                var i = y * Resolution + x;
                var lightness = SkinL;
                if (BrowDetector.TexelPosition(maps, x, y, out var p))
                {
                    var a = MathF.Abs(p.X) - HeadX;
                    if (brows && patchy)
                    {
                        // Two dense clumps, the lateral one 1.2 mm higher, with a pale gap between.
                        var lift = a > 1.35f ? 0.12f : 0f;
                        if (InBrow(p with { Y = p.Y - lift }))
                            lightness = a is > 1.2f and < 1.5f ? BridgeL : browL;
                    }
                    else if (brows && InBrow(p))
                    {
                        lightness = browL;
                    }
                    else if (smudge && a is > 0.3f and < 2.3f && MathF.Abs(p.Y - (SyntheticBody.EyeY + 1.3f)) < 0.12f)
                        lightness = SmudgeL;
                    else if (smudge && a is > 0.1f and < 0.5f && p.Y > SyntheticBody.EyeY + 1.3f && p.Y < BrowAt(a).Center)
                        lightness = BridgeL;
                }
                plane[i] = Grey(lightness);
            }
        }
        return PlanarImage.FromPlanes(Resolution, Resolution, plane, (float[])plane.Clone(), (float[])plane.Clone());
    }

    /// <summary>The sRGB grey with CIELAB lightness L.</summary>
    private static float Grey(float lightness)
    {
        var f = (lightness + 16) / 116.0;
        return (float)Color.ColorSpace.LinearToSrgb(f * f * f);
    }

    private static Vector3 Position(UvTileMaps maps, int i)
    {
        Assert.True(BrowDetector.TexelPosition(maps, i % maps.Resolution, i / maps.Resolution, out var p));
        return p;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PaintedBrows_AreFound_WithTheMedialEndAtTheHead_OnEveryLayout(bool mirrorLayout)
    {
        var scene = Build(mirrorLayout);
        var detection = BrowDetector.Detect(Paint(scene.Maps), scene.Maps, scene.Left, scene.Right, null, scene.Exclude);
        foreach (var brow in detection.Brows)
        {
            Assert.True(brow.Found, brow.NotFound);

            // The mask is the painted brow.
            int both = 0, either = 0;
            for (var i = 0; i < brow.Mask.Length; i++)
            {
                var painted = scene.Maps.Triangle[i] >= 0 && Math.Sign(Position(scene.Maps, i).X) == brow.Side && InBrow(Position(scene.Maps, i));
                var found = brow.Mask[i] > 0;
                both += painted && found ? 1 : 0;
                either += painted || found ? 1 : 0;
            }
            Assert.True(both > 0.85 * either, $"{brow.SideName}: mask overlaps the painted brow {both} of {either} texels.");

            // t = 0 at the head, near the midline; t = 1 at the tail; both measured on the mesh.
            var spine = brow.Spine!;
            var medial = spine.Medial.Position;
            var lateral = spine.Lateral.Position;
            Assert.Equal(brow.Side, Math.Sign(medial.X));
            Assert.InRange(MathF.Abs(medial.X), HeadX - 0.1f, HeadX + 0.35f);
            Assert.InRange(MathF.Abs(lateral.X), TailX - 0.35f, TailX + 0.1f);
            Assert.InRange(medial.Y, BrowAt(0).Center - 0.3f, BrowAt(0).Center + 0.3f);
            Assert.InRange(spine.LengthMm, 22f, 32f);

            // The spine's up normal points up on the body.
            var (mx, my) = spine.Evaluate(0.5f);
            var (_, _, ux, uy) = spine.FrameAt(0.5f);
            Assert.True(BrowDetector.TexelPosition(scene.Maps, (int)MathF.Round(mx), (int)MathF.Round(my), out var a));
            Assert.True(BrowDetector.TexelPosition(scene.Maps, (int)MathF.Round(mx + 6 * ux), (int)MathF.Round(my + 6 * uy), out var b));
            Assert.True(b.Y > a.Y, $"{brow.SideName}: up normal points down on the body.");
        }
    }

    [Fact]
    public void MirroredLayout_PutsTheMedialEndOnTheOtherSideOfTheImage()
    {
        // Proof the test layouts differ where it matters: the same brow's head is at the left of its
        // brow in one image and at the right in the other.
        var plain = Build(false);
        var mirrored = Build(true);
        var a = BrowDetector.Detect(Paint(plain.Maps), plain.Maps, plain.Left, plain.Right, null, plain.Exclude).Left.Spine!;
        var b = BrowDetector.Detect(Paint(mirrored.Maps), mirrored.Maps, mirrored.Left, mirrored.Right, null, mirrored.Exclude).Left.Spine!;
        Assert.True(a.Medial.X < a.Lateral.X);
        Assert.True(b.Medial.X > b.Lateral.X);
        Assert.True(Vector3.Distance(a.Medial.Position, b.Medial.Position) < 0.1f);
    }

    [Fact]
    public void LidMakeup_JoinedToTheBrow_IsSplitOffAlongTheValley()
    {
        var scene = Build(false);
        // No eye exclusion: the split alone has to keep the make-up out.
        var detection = BrowDetector.Detect(Paint(scene.Maps, smudge: true), scene.Maps, scene.Left, scene.Right);
        foreach (var brow in detection.Brows)
        {
            Assert.True(brow.Found, brow.NotFound);
            var low = 0;
            for (var i = 0; i < brow.Mask.Length; i++)
            {
                if (brow.Mask[i] > 0 && Position(scene.Maps, i).Y < SyntheticBody.EyeY + 1.45f)
                    low++;
            }
            Assert.True(low < 0.02 * brow.AreaTexels, $"{brow.SideName}: {low} of {brow.AreaTexels} mask texels are on the lid make-up.");
            Assert.InRange(MathF.Abs(brow.Spine!.Medial.Position.X), HeadX - 0.1f, HeadX + 0.35f);
        }

        // Without the split (every region one region again), the make-up would be in the mask.
        var merged = BrowDetector.Detect(Paint(scene.Maps, smudge: true), scene.Maps, scene.Left, scene.Right,
            new BrowDetectionOptions { MergeRatio = 0 });
        Assert.Contains(Enumerable.Range(0, merged.Left.Mask.Length),
            i => merged.Left.Mask[i] > 0 && Position(scene.Maps, i).Y < SyntheticBody.EyeY + 1.4f);
    }

    [Fact]
    public void SoftBrow_BelowTheSeedLevel_IsStillFound()
    {
        // 8 L* darker than the skin: D about 0.32, above the threshold but never reaching seedThreshold.
        var scene = Build(false);
        var detection = BrowDetector.Detect(Paint(scene.Maps, browL: SkinL - 8), scene.Maps, scene.Left, scene.Right, null, scene.Exclude);
        Assert.True(detection.Density.Max() < BrowDetectionOptions.Default.SeedThreshold);
        foreach (var brow in detection.Brows)
        {
            Assert.True(brow.Found, brow.NotFound);
            var painted = Enumerable.Range(0, brow.Mask.Length).Count(i =>
                scene.Maps.Triangle[i] >= 0 && Math.Sign(Position(scene.Maps, i).X) == brow.Side && InBrow(Position(scene.Maps, i)));
            Assert.InRange(brow.AreaTexels, 0.8 * painted, 1.25 * painted);
            Assert.InRange(MathF.Abs(brow.Spine!.Medial.Position.X), HeadX - 0.1f, HeadX + 0.35f);
        }
    }

    [Fact]
    public void PatchyBrow_TwoClumpsAtDifferentHeights_IsOneBrow()
    {
        var scene = Build(false);
        var detection = BrowDetector.Detect(Paint(scene.Maps, patchy: true), scene.Maps, scene.Left, scene.Right, null, scene.Exclude);
        foreach (var brow in detection.Brows)
        {
            Assert.True(brow.Found, brow.NotFound);
            int medialClump = 0, lateralClump = 0;
            for (var i = 0; i < brow.Mask.Length; i++)
            {
                if (brow.Mask[i] == 0)
                    continue;
                var a = MathF.Abs(Position(scene.Maps, i).X) - HeadX;
                medialClump += a < 1.1f ? 1 : 0;
                lateralClump += a > 1.6f ? 1 : 0;
            }
            Assert.True(medialClump > 0.2 * brow.AreaTexels && lateralClump > 0.2 * brow.AreaTexels,
                $"{brow.SideName}: {medialClump} medial and {lateralClump} lateral texels of {brow.AreaTexels}: a clump was cut off.");
            Assert.InRange(MathF.Abs(brow.Spine!.Medial.Position.X), HeadX - 0.1f, HeadX + 0.35f);
            Assert.InRange(MathF.Abs(brow.Spine.Lateral.Position.X), TailX - 0.35f, TailX + 0.1f);
        }

        // The side-by-side rule is what keeps both clumps: without it (0 turns it off) the higher clump alone is taken.
        var split = BrowDetector.Detect(Paint(scene.Maps, patchy: true), scene.Maps, scene.Left, scene.Right,
            new BrowDetectionOptions { StackOverlap = 0 }, scene.Exclude);
        Assert.True(MathF.Abs(split.Left.Spine!.Medial.Position.X) > HeadX + 0.8f,
            $"medial {split.Left.Spine!.Medial.Position} lateral {split.Left.Spine!.Lateral.Position} area {split.Left.AreaTexels}");
    }

    [Fact]
    public void NotFound_SaysWhy()
    {
        var scene = Build(false);
        var bare = BrowDetector.Detect(Paint(scene.Maps, brows: false), scene.Maps, scene.Left, scene.Right, null, scene.Exclude);
        Assert.Contains("darker than the threshold", bare.Left.NotFound);
        var tiny = BrowDetector.Detect(Paint(scene.Maps), scene.Maps, scene.Left, scene.Right, new BrowDetectionOptions { MinAreaMm2 = 5000 }, scene.Exclude);
        Assert.Contains("smaller than a brow", tiny.Left.NotFound);
    }

    [Fact]
    public void Detection_IsDeterministic()
    {
        var scene = Build(false);
        var image = Paint(scene.Maps, smudge: true);
        var a = BrowDetector.Detect(image, scene.Maps, scene.Left, scene.Right, null, scene.Exclude);
        var b = BrowDetector.Detect(image, scene.Maps, scene.Left, scene.Right, null, scene.Exclude);
        Assert.Equal(a.Density, b.Density);
        Assert.Equal(a.Right.Mask, b.Right.Mask);
        Assert.Equal(a.Left.Spine!.SampleX, b.Left.Spine!.SampleX);
        Assert.Equal(a.Left.Spine!.UpY, b.Left.Spine!.UpY);
    }

    [Fact]
    public void BareSkin_FindsNoBrow_AndSaysWhy()
    {
        var scene = Build(false);
        var detection = BrowDetector.Detect(Paint(scene.Maps, brows: false), scene.Maps, scene.Left, scene.Right, null, scene.Exclude);
        Assert.All(detection.Brows, b =>
        {
            Assert.False(b.Found);
            Assert.NotNull(b.NotFound);
            Assert.All(b.Mask, v => Assert.Equal(0f, v));
        });
    }

    [Fact]
    public void EmptySearchMasks_Throw()
    {
        var scene = Build(false);
        var none = new float[scene.Maps.TexelCount];
        Assert.Throws<InvalidOperationException>(() => BrowDetector.Detect(Paint(scene.Maps), scene.Maps, none, none));
    }

    [Theory]
    [InlineData("deltaLRef", float.NaN)]
    [InlineData("deltaLRef", 0f)]
    [InlineData("threshold", 1f)]
    [InlineData("threshold", float.PositiveInfinity)]
    [InlineData("smoothPx", -1f)]
    [InlineData("baseSigmaMm", float.NaN)]
    [InlineData("eyeMarginCm", -0.1f)]
    [InlineData("seedThreshold", 0.1f)]
    [InlineData("mergeRatio", 1.5f)]
    [InlineData("stackOverlap", float.NaN)]
    public void Options_RejectBadValues(string name, float value)
    {
        var options = name switch
        {
            "deltaLRef" => new BrowDetectionOptions { DeltaLRef = value },
            "threshold" => new BrowDetectionOptions { Threshold = value },
            "smoothPx" => new BrowDetectionOptions { SmoothPx = value },
            "baseSigmaMm" => new BrowDetectionOptions { BaseSigmaMm = value },
            "eyeMarginCm" => new BrowDetectionOptions { EyeMarginCm = value },
            "seedThreshold" => new BrowDetectionOptions { SeedThreshold = value },
            "stackOverlap" => new BrowDetectionOptions { StackOverlap = value },
            _ => new BrowDetectionOptions { MergeRatio = value },
        };
        var e = Assert.Throws<ArgumentException>(options.Validate);
        Assert.Contains(name, e.Message);
    }

    [Fact]
    public void Spine_ProjectsItsOwnPointsBack()
    {
        var scene = Build(false);
        var spine = BrowDetector.Detect(Paint(scene.Maps), scene.Maps, scene.Left, scene.Right, null, scene.Exclude).Right.Spine!;
        foreach (var t in new[] { 0f, 0.25f, 0.5f, 0.9f, 1f })
        {
            var (x, y) = spine.Evaluate(t);
            var (pt, distance) = spine.Project(x, y);
            Assert.Equal(t, pt, 2);
            Assert.True(MathF.Abs(distance) < 0.01f);
            var (_, _, ux, uy) = spine.FrameAt(t);
            Assert.True(spine.Project(x + 3 * ux, y + 3 * uy).Distance > 2.5f);
        }
    }

    [Fact]
    public void NaturalSpline_IsExactOnStraightLines()
    {
        double[] values = [1, 3, 5, 7, 9, 11, 13, 15];
        var moments = BrowSpine.NaturalSplineMoments(values);
        Assert.All(moments, m => Assert.Equal(0, m, 9));
        Assert.Equal(6.0, BrowSpine.EvaluateSpline(values, moments, 2.5), 9);
    }

    // The job ------------------------------------------------------------------------------

    private const string FaceRules = """
        {
          "landmarks": { "eye": { "method": "opening", "sided": true, "groups": [ "Sclera" ] } },
          "masks": [
            { "name": "brow_search", "tiles": [ "face" ], "sided": true, "feather": 0.4,
              "regions": [ [ { "box": "eye", "lateral": [ -1.5, 1.5 ], "up": [ 1.2, 2.5 ] }, { "group": [ "Face" ] } ] ] }
          ]
        }
        """;

    /// <summary>The synthetic body as a face tile mesh (its skin group renamed Face), the rules, and a painted face diffuse.</summary>
    private static (string Figure, string UvSet, string Rules, string Diffuse) FaceFiles(TempDir temp)
    {
        var (figure, uv) = SyntheticBody.Json();
        figure = figure.Replace("\"Torso\", \"Nipples\", \"Sclera\", \"Ears\"", "\"Face\", \"Lips\", \"Sclera\", \"Nostrils\"", StringComparison.Ordinal);
        Directory.CreateDirectory(temp.File("daz"));
        var figurePath = temp.File(Path.Combine("daz", "SyntheticFace.dsf"));
        var uvPath = temp.File(Path.Combine("daz", "SyntheticUv.dsf"));
        File.WriteAllText(figurePath, figure);
        File.WriteAllText(uvPath, uv);
        var rules = temp.File("face-rules.json");
        File.WriteAllText(rules, FaceRules);

        var geometry = DsfReader.LoadGeometry(figurePath);
        var maps = UvTileMapBuilder.Build(geometry, DsfReader.LoadUvSet(uvPath), VamTileTable.Default["face"], 256);
        var diffuse = temp.File(Path.Combine("textures", "face.png"));
        Directory.CreateDirectory(Path.GetDirectoryName(diffuse)!);
        ImageIO.SavePng(PaintAt(maps), diffuse);
        return (figurePath, uvPath, rules, diffuse);
    }

    private static PlanarImage PaintAt(UvTileMaps maps)
    {
        var n = maps.Resolution;
        var plane = new float[maps.TexelCount];
        for (var i = 0; i < plane.Length; i++)
            plane[i] = Grey(BrowDetector.TexelPosition(maps, i % n, i / n, out var p) && InBrow(p) ? BrowL : SkinL);
        return PlanarImage.FromPlanes(n, n, plane, (float[])plane.Clone(), (float[])plane.Clone());
    }

    private static JobFile Job(string output, IEnumerable<string> inputs, params (string Name, JsonNode Value)[] parameters)
    {
        var job = new JobFile { Type = BrowDetectJob.TypeName, Output = output, Inputs = [.. inputs] };
        foreach (var (name, value) in parameters)
            job.Parameters[name] = value;
        return job;
    }

    [Fact]
    public void Job_IsRegistered()
    {
        Assert.Contains(BrowDetectJob.TypeName, JobRegistry.CreateDefault().Types);
    }

    [Fact]
    public void Job_WritesMasksDensityOverlayAndSpine_AndRepeatsByteForByte()
    {
        using var temp = new TempDir();
        var (figure, uv, rules, diffuse) = FaceFiles(temp);
        var job = Job(temp.File("out"), [figure, uv, diffuse], ("rules", rules), ("minAreaMm2", 5));
        var first = JobRunner.Run(job, temp.Path);
        var names = first.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        foreach (var prefix in new[] { "face_brow_density_", "face_brow_L_", "face_brow_R_", "face_brow_overlay_", "face_brow_" })
            Assert.Contains(names, n => n.StartsWith(prefix, StringComparison.Ordinal));

        var record = JsonNode.Parse(File.ReadAllText(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("face_brow_", StringComparison.Ordinal) && f.Path.EndsWith(".json", StringComparison.Ordinal)).Path))!;
        var brows = record["brows"]!.AsArray();
        Assert.Equal(2, brows.Count);
        foreach (var brow in brows)
        {
            Assert.True(brow!["found"]!.GetValue<bool>(), brow["notFound"]?.ToString());
            var medialX = brow["medial"]!["position"]![0]!.GetValue<double>();
            var lateralX = brow["lateral"]!["position"]![0]!.GetValue<double>();
            Assert.True(Math.Abs(medialX) < Math.Abs(lateralX));
            Assert.Equal(0, brow["medial"]!["t"]!.GetValue<double>());
        }

        job.Output = temp.File("out2");
        var second = JobRunner.Run(job, temp.Path);
        // Every output but the runner's own job.json (it records the output folder) is the same file.
        static List<string> Outputs(JobResult result) =>
            result.Files.Select(f => f.Path).Where(p => !Path.GetFileName(p).StartsWith("job_", StringComparison.Ordinal)).ToList();
        var a = Outputs(first);
        var b = Outputs(second);
        Assert.Equal(a.Select(Path.GetFileName), b.Select(Path.GetFileName));
        for (var k = 0; k < a.Count; k++)
            Assert.Equal(File.ReadAllBytes(a[k]), File.ReadAllBytes(b[k]));
    }

    [Theory]
    [InlineData("threshold", "NaN")]
    [InlineData("deltaLRef", "-5")]
    [InlineData("controlPoints", "2")]
    [InlineData("baseIterations", "0")]
    [InlineData("eyeMarginCm", "Infinity")]
    public void Job_RejectsBadParameters(string name, string value)
    {
        using var temp = new TempDir();
        Directory.CreateDirectory(temp.File("in"));
        var inputs = new[] { "a.dsf", "b.dsf", "c.png" }.Select(f => temp.File(Path.Combine("in", f))).ToArray();
        foreach (var file in inputs)
            File.WriteAllText(file, "");
        var job = Job(temp.File("out"), inputs, (name, JsonValue.Create(value)));
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, temp.Path));
        Assert.Contains(name, e.Message);
    }

    [Fact]
    public void Job_NamesTheMissingDazFile()
    {
        using var temp = new TempDir();
        Directory.CreateDirectory(temp.File("in"));
        var diffuse = temp.File(Path.Combine("in", "face.png"));
        ImageIO.SavePng(new PlanarImage(64, 64, 3), diffuse);
        var uv = temp.File(Path.Combine("in", "Base Female.dsf"));
        File.WriteAllText(uv, "{}");
        var job = Job(temp.File("out"), [temp.File(Path.Combine("in", "Genesis2Female.dsf")), uv, diffuse]);
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, temp.Path));
        Assert.Contains("Genesis2Female.dsf", e.Message);
    }
}
