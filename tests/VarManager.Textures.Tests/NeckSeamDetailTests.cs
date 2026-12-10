using System.Globalization;
using System.Text.Json.Nodes;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// Procedural maps for T6-2 on the synthetic neck: skin whose detail (seeded noise) is much
/// stronger on the torso than on the face, and normal maps built from a 3D tilt per side (a
/// different base slope on each side, as two separately baked maps have) plus slope noise of
/// different strength. The tilt goes into each tile's slopes through that tile's own frame, so the
/// maps agree with the mesh whether or not the face island is turned in UV.
/// </summary>
internal static class DetailFixture
{
    public const float FaceNoise = 0.012f;
    public const float TorsoNoise = 0.04f;
    public const float FaceGlossNoise = 0.02f;
    public const float TorsoGlossNoise = 0.07f;
    public const float FaceSlopeNoise = 0.05f;
    public const float TorsoSlopeNoise = 0.16f;

    /// <summary>Base tilt (3D, cm-free) of the face's and the torso's normal map: about 3.4° and 3.7° in different directions.</summary>
    public static readonly (float X, float Y, float Z) FaceTilt = (0f, 0.06f, 0f);

    public static readonly (float X, float Y, float Z) TorsoTilt = (0.04f, -0.05f, 0f);

    private static float Noise(Random random) => (float)(random.NextDouble() * 2 - 1);

    private static void Quantize(PlanarImage image)
    {
        foreach (var plane in image.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        }
    }

    public static PlanarImage Diffuse(UvTileMaps maps, (float R, float G, float B) colour, float noise, int seed)
    {
        var n = maps.Resolution;
        var image = new PlanarImage(n, n, 3);
        var random = new Random(seed);
        for (var i = 0; i < n * n; i++)
        {
            var e = Noise(random) * noise;
            var inside = maps.Island[i] >= 0;
            image[0][i] = inside ? colour.R + e : 0.5f;
            image[1][i] = inside ? colour.G + e * 0.8f : 0.5f;
            image[2][i] = inside ? colour.B + e * 0.7f : 0.5f;
        }
        Quantize(image);
        return image;
    }

    public static PlanarImage Gloss(UvTileMaps maps, float level, float noise, int seed)
    {
        var n = maps.Resolution;
        var image = new PlanarImage(n, n, 1);
        var random = new Random(seed);
        for (var i = 0; i < n * n; i++)
        {
            var e = Noise(random) * noise;
            image[0][i] = maps.Island[i] >= 0 ? level + e : 0.5f;
        }
        Quantize(image);
        return image;
    }

    /// <summary>
    /// A VaM (DirectX) normal map: per island texel, the slopes whose tilt p·U + q·V is the 3D
    /// <paramref name="tilt"/> (least squares in the texel's frame, solved here), plus seeded noise
    /// on p and q. The gutter is flat.
    /// </summary>
    public static PlanarImage Normal(UvTileMaps maps, (float X, float Y, float Z) tilt, float noise, int seed)
    {
        var n = maps.Resolution;
        var image = new PlanarImage(n, n, 3);
        var random = new Random(seed);
        for (var i = 0; i < n * n; i++)
        {
            float p = 0, q = 0;
            var t = maps.Triangle[i];
            var e1 = Noise(random) * noise;
            var e2 = Noise(random) * noise;
            if (t >= 0)
            {
                (p, q) = SlopesFor(maps, t, tilt);
                p += e1;
                q += e2;
            }
            var l = MathF.Sqrt(p * p + q * q + 1);
            image[0][i] = 0.5f * (-p / l + 1);
            image[1][i] = 0.5f * (q / l + 1); // DirectX: green = −ny = q / l
            image[2][i] = 0.5f * (1 / l + 1);
        }
        Quantize(image);
        return image;
    }

    /// <summary>Slopes (p, q) on triangle t whose tilt p·U + q·V is nearest to <paramref name="tilt"/>.</summary>
    public static (float P, float Q) SlopesFor(UvTileMaps maps, int t, (float X, float Y, float Z) tilt)
    {
        double ux = maps.FrameU[3 * t], uy = maps.FrameU[3 * t + 1], uz = maps.FrameU[3 * t + 2];
        double vx = maps.FrameV[3 * t], vy = maps.FrameV[3 * t + 1], vz = maps.FrameV[3 * t + 2];
        double a = ux * ux + uy * uy + uz * uz, b = ux * vx + uy * vy + uz * vz, d = vx * vx + vy * vy + vz * vz;
        double bu = ux * tilt.X + uy * tilt.Y + uz * tilt.Z, bv = vx * tilt.X + vy * tilt.Y + vz * tilt.Z;
        var det = a * d - b * b;
        return ((float)((d * bu - b * bv) / det), (float)((a * bv - b * bu) / det));
    }
}

public class NeckSeamDetailTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<NeckSeamDetailTests>>
{
    private const int Resolution = 1024;

    /// <summary>The T6-2 acceptance bound on the detail strength ratio at the seam.</summary>
    private const double MaxRatioOff = 0.15;

    /// <summary>A relit line under this (L*, smoothed along the seam, worst of four lights) counts as no line.</summary>
    internal const double MaxLine = 1.0;

    private sealed record Neck(UvTileMaps Face, UvTileMaps Torso, SeamTable Table);

    private static readonly ClassCache<Neck> Straight = new(() => Build(false));
    private static readonly ClassCache<Neck> Turned = new(() => Build(true));

    private static Neck Build(bool rotateFace)
    {
        var (geometry, uv) = SyntheticNeck.Load(rotateFace);
        var tiles = VamTileTable.Default;
        return new Neck(UvTileMapBuilder.Build(geometry, uv, tiles["face"], Resolution),
            UvTileMapBuilder.Build(geometry, uv, tiles["torso"], Resolution),
            SeamTableBuilder.Build(geometry, uv, tiles, Resolution));
    }

    private static Neck Get(bool rotateFace) => rotateFace ? Turned.Value : Straight.Value;

    private static List<SeamMapPair> Maps(Neck neck) =>
    [
        new(SeamMapKind.Diffuse, DetailFixture.Diffuse(neck.Face, (0.80f, 0.62f, 0.52f), DetailFixture.FaceNoise, 1),
            DetailFixture.Diffuse(neck.Torso, (0.68f, 0.50f, 0.40f), DetailFixture.TorsoNoise, 2)),
        new(SeamMapKind.Gloss, DetailFixture.Gloss(neck.Face, 0.55f, DetailFixture.FaceGlossNoise, 3),
            DetailFixture.Gloss(neck.Torso, 0.45f, DetailFixture.TorsoGlossNoise, 4)),
        new(SeamMapKind.Normal, DetailFixture.Normal(neck.Face, DetailFixture.FaceTilt, DetailFixture.FaceSlopeNoise, 5),
            DetailFixture.Normal(neck.Torso, DetailFixture.TorsoTilt, DetailFixture.TorsoSlopeNoise, 6)),
    ];

    private double Ratio(NeckSeamResult result, string kind, PlanarImage face, PlanarImage torso) =>
        NeckSeamMeasures.DetailRatio(kind, face, torso, result.Face.Placement, result.Torso.Placement, result.MeasuredSamples());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DetailRatio_IsWithin15Percent_AfterLeveling_AndNotBefore(bool rotateFace)
    {
        var neck = Get(rotateFace);
        var maps = Maps(neck);
        var result = NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, maps);
        foreach (var pair in maps)
        {
            var leveled = result.Map(pair.Kind)!;
            var before = Ratio(result, pair.Kind, pair.Face, pair.Torso);
            var after = Ratio(result, pair.Kind, leveled.Face, leveled.Torso);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{pair.Kind}: face/torso detail {before:0.000} -> {after:0.000} (leveler's own {leveled.DetailRatioFaceOverTorso(false):0.000} -> {leveled.DetailRatioFaceOverTorso(true):0.000})"));
            // Control: the input fails the check.
            Assert.False(Math.Abs(after - 1) <= MaxRatioOff && Math.Abs(before - 1) <= MaxRatioOff, $"{pair.Kind}: the input passes already ({before:0.000})");
            Assert.True(Math.Abs(before - 1) > MaxRatioOff, $"{pair.Kind}: input ratio {before:0.000}");
            Assert.InRange(after, 1 - MaxRatioOff, 1 + MaxRatioOff);
        }
        // Control: with detail leveling off the check fails on the output too.
        var off = NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, maps, new NeckSeamOptions { LevelDetail = false });
        foreach (var pair in maps)
        {
            var r = Ratio(off, pair.Kind, off.Map(pair.Kind)!.Face, off.Map(pair.Kind)!.Torso);
            Assert.True(Math.Abs(r - 1) > MaxRatioOff, $"{pair.Kind} with detail off: {r:0.000}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RelitSeam_ShowsNoLine_AfterLeveling_AndTheInputDoes(bool rotateFace)
    {
        var neck = Get(rotateFace);
        var maps = Maps(neck);
        var normal = maps[2];
        var result = NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, [maps[0], normal]);
        var leveled = result.Map(SeamMapKind.Normal)!;
        var samples = result.MeasuredSamples();
        var before = NeckSeamMeasures.RelitLine(normal.Face, normal.Torso, result.Face.Placement, result.Torso.Placement, samples);
        var after = NeckSeamMeasures.RelitLine(leveled.Face, leveled.Torso, result.Face.Placement, result.Torso.Placement, samples);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"relit line {before.Line:0.00} -> {after.Line:0.00} L* (baseline inside the face {before.Baseline:0.00} -> {after.Baseline:0.00}); leveler's own step {result.MeanStep(SeamMapKind.Normal, false):0.00}° -> {result.MeanStep(SeamMapKind.Normal, true):0.00}°"));
        Assert.True(before.Line > 3 * MaxLine, $"the input's line {before.Line:0.00}");
        Assert.True(after.Line < MaxLine, $"line after {after.Line:0.00}");
        Assert.True(result.MeanStep(SeamMapKind.Normal, after: true) < 1.0); // the leveler's own (noisy, 1 texel deep at this size)

        // Control: decoded with the wrong convention (green flipped), the 3D tilts are wrong and the line
        // stays, but only where the two tiles' UV frames differ: with both frames alike, a flip on decode
        // and the same flip on encode cancel out.
        if (!rotateFace)
            return;
        var wrong = NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, [maps[0], normal], new NeckSeamOptions { NormalConvention = NormalConvention.OpenGL });
        var wrongLine = NeckSeamMeasures.RelitLine(wrong.Map(SeamMapKind.Normal)!.Face, wrong.Map(SeamMapKind.Normal)!.Torso, result.Face.Placement, result.Torso.Placement, samples);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"control, OpenGL decode: line {wrongLine.Line:0.00}"));
        Assert.True(wrongLine.Line > MaxLine, $"wrong convention still passed: {wrongLine.Line:0.00}");
    }

    [Fact]
    public void RelitLine_FindsALineOnlyWhereTheSeamHasOne()
    {
        // The same normal map tilt on both sides: no line; the check's baseline is small too.
        var neck = Get(true);
        var face = DetailFixture.Normal(neck.Face, DetailFixture.FaceTilt, DetailFixture.FaceSlopeNoise, 5);
        var torso = DetailFixture.Normal(neck.Torso, DetailFixture.FaceTilt, DetailFixture.FaceSlopeNoise, 6);
        var (samples, _) = NeckSeamLeveler.SelectSamples(neck.Table);
        var fp = SeamPlacement.Build(neck.Face, neck.Table, samples);
        var tp = SeamPlacement.Build(neck.Torso, neck.Table, samples);
        var all = Enumerable.Range(0, samples.Length).ToArray();
        var same = NeckSeamMeasures.RelitLine(face, torso, fp, tp, all);
        Assert.True(same.Line < 0.5 && same.Baseline < 0.5, $"{same.Line:0.00} / {same.Baseline:0.00}");
        var other = DetailFixture.Normal(neck.Torso, DetailFixture.TorsoTilt, DetailFixture.FaceSlopeNoise, 6);
        Assert.True(NeckSeamMeasures.RelitLine(face, other, fp, tp, all).Line > 3 * MaxLine);
    }

    [Fact]
    public void DetailShare_ZeroLeavesTheFaceDetail_OneTheTorsoDetail()
    {
        var neck = Get(false);
        var gloss = Maps(neck)[1];
        var diffuse = Maps(neck)[0];
        foreach (var (share, keepFace) in new[] { (0f, true), (1f, false) })
        {
            // FaceShare follows so the tone step goes to the same side; detail alone is compared here.
            var result = NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, [diffuse, gloss],
                new NeckSeamOptions { DetailShare = share, FaceShare = share });
            var leveled = result.Map(SeamMapKind.Gloss)!;
            var samples = result.MeasuredSamples();
            // Each side against its own input: 1 means its detail is as strong as it was.
            var faceChange = NeckSeamMeasures.DetailRms(SeamMapKind.Gloss, leveled.Face, result.Face.Placement, samples)
                / NeckSeamMeasures.DetailRms(SeamMapKind.Gloss, gloss.Face, result.Face.Placement, samples);
            var torsoChange = NeckSeamMeasures.DetailRms(SeamMapKind.Gloss, leveled.Torso, result.Torso.Placement, samples)
                / NeckSeamMeasures.DetailRms(SeamMapKind.Gloss, gloss.Torso, result.Torso.Placement, samples);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"detailShare {share}: face detail x{faceChange:0.000}, torso detail x{torsoChange:0.000}"));
            if (keepFace)
            {
                Assert.Equal(gloss.Face[0], leveled.Face[0]);
                Assert.True(torsoChange < 0.6);
            }
            else
            {
                Assert.Equal(gloss.Torso[0], leveled.Torso[0]);
                Assert.True(faceChange > 1.8);
            }
        }
    }

    [Fact]
    public void NormalMaps_BeyondTheFalloffAreBitIdentical_AndEditedTexelsAreUnitNormals()
    {
        var neck = Get(true);
        var normal = Maps(neck)[2];
        var result = NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, [Maps(neck)[0], normal]);
        var leveled = result.Map(SeamMapKind.Normal)!;
        foreach (var (side, falloff, source, output) in new[]
        {
            (result.Face, result.FaceFalloffMm, normal.Face, leveled.Face),
            (result.Torso, result.TorsoFalloffMm, normal.Torso, leveled.Torso),
        })
        {
            var changed = 0;
            for (var i = 0; i < source.PixelCount; i++)
            {
                var differs = Enumerable.Range(0, 3).Any(c => BitConverter.SingleToInt32Bits(source[c][i]) != BitConverter.SingleToInt32Bits(output[c][i]));
                if (!(side.DistanceMm[i] < falloff))
                    Assert.False(differs, $"{side.Tile}: texel {i} beyond the falloff changed");
                if (!differs || side.Maps.Island[i] < 0)
                    continue;
                changed++;
                double x = 2.0 * output[0][i] - 1, y = 2.0 * output[1][i] - 1, z = 2.0 * output[2][i] - 1;
                Assert.InRange(Math.Sqrt(x * x + y * y + z * z), 0.999, 1.001);
            }
            Assert.True(changed > 1000, $"{side.Tile}: {changed} texels changed");
        }
    }

    [Fact]
    public void AUvCutInsideTheTorso_GetsNoNewNormalStep()
    {
        var neck = Get(false);
        var normal = Maps(neck)[2];
        var result = NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, [Maps(neck)[0], normal], new NeckSeamOptions { FalloffPixels = 1000 });
        var cut = Assert.Single(neck.Table.Seams, s => s.TileA == s.TileB && s.TileA == neck.Table.TileIndex("torso"));
        var change = Assert.Single(NeckSeamLeveler.OtherSeams(result, normal), c => c.Label == cut.Label);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{change.Label}: {change.MeanBefore:0.000}° -> {change.MeanAfter:0.000}°"));
        Assert.True(change.Samples > 100);
        Assert.True(change.MeanAdded < 0.3, $"{change.MeanBefore:0.00} -> {change.MeanAfter:0.00}");
    }

    [Fact]
    public void Leveling_WithNormals_IsDeterministic()
    {
        var neck = Get(true);
        var a = NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, Maps(neck));
        var b = NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, Maps(neck));
        for (var m = 0; m < a.Maps.Count; m++)
        {
            Assert.True(ImageIO.EncodePng(a.Maps[m].Face).AsSpan().SequenceEqual(ImageIO.EncodePng(b.Maps[m].Face)));
            Assert.True(ImageIO.EncodePng(a.Maps[m].Torso).AsSpan().SequenceEqual(ImageIO.EncodePng(b.Maps[m].Torso)));
        }
    }

    [Fact]
    public void SplitGain_RaisesNoSideBeyondTheBoostCap()
    {
        var options = new NeckSeamOptions { DetailShare = 0.5f, MaxDetailBoost = 2f };
        var boost = MathF.Log(2f);
        // A face 8× weaker: half of ln 8 would raise it 2.83×, so it rises 2× and the torso takes the rest.
        var (face, torso) = NeckSeamLeveler.SplitGain(MathF.Log(8f), options);
        Assert.Equal(boost, face, 5);
        Assert.Equal(MathF.Log(8f), face - torso, 5);
        // The other way round.
        (face, torso) = NeckSeamLeveler.SplitGain(-MathF.Log(8f), options);
        Assert.Equal(boost, torso, 5);
        Assert.Equal(-MathF.Log(8f), face - torso, 5);
        // Within the cap, β splits it.
        (face, torso) = NeckSeamLeveler.SplitGain(MathF.Log(2f), options);
        Assert.Equal(0.5f * MathF.Log(2f), face, 5);
        Assert.Equal(-0.5f * MathF.Log(2f), torso, 5);
        // β 1: the face does it all, beyond the boost cap.
        (face, torso) = NeckSeamLeveler.SplitGain(MathF.Log(8f), new NeckSeamOptions { DetailShare = 1f, MaxDetailBoost = 2f });
        Assert.Equal(MathF.Log(8f), face, 5);
        Assert.Equal(0f, torso, 5);
    }

    [Fact]
    public void DetailOptions_AreValidated()
    {
        Assert.Throws<ArgumentException>(() => new NeckSeamOptions { DetailShare = -0.1f }.Validate());
        Assert.Throws<ArgumentException>(() => new NeckSeamOptions { DetailShare = float.NaN }.Validate());
        Assert.Throws<ArgumentException>(() => new NeckSeamOptions { DetailSigmaPixels = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new NeckSeamOptions { MaxDetailGain = 0.5f }.Validate());
        Assert.Throws<ArgumentException>(() => new NeckSeamOptions { MaxDetailBoost = 0.9f }.Validate());
        var neck = Get(false);
        var grey = new SeamMapPair(SeamMapKind.Normal, Maps(neck)[1].Face, Maps(neck)[1].Torso);
        Assert.Throws<ArgumentException>(() => NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, [Maps(neck)[0], grey]));
    }

    [Fact]
    public void SeamStrip_RendersRelitNormalStrips()
    {
        var neck = Get(true);
        var maps = Maps(neck);
        var result = NeckSeamLeveler.Level(neck.Table, neck.Face, neck.Torso, maps);
        var samples = result.MeasuredSamples();
        var relit = SeamStrip.RelitPair(maps[2].Face, maps[2].Torso, result, samples, 8, 90);
        Assert.Equal((samples.Length, 16, 3), (relit.Width, relit.Height, relit.Channels));
        var sheet = SeamStrip.Render("test", result, maps);
        Assert.True(sheet.Height > 8 * 24);
    }

    // ---- the neck-seam job with normal maps ----

    [Fact]
    public void Job_LevelsNormalMaps_AndReportsDetailAndSteps()
    {
        using var dir = new TempDir();
        var (geometryPath, uvPath) = SyntheticNeck.Write(dir.File("daz"), rotateFace: true);
        var neck = Get(true);
        var maps = Maps(neck);
        Directory.CreateDirectory(dir.File("maps"));
        var inputs = new List<string> { geometryPath, uvPath };
        foreach (var pair in new[] { maps[0], maps[2] })
        {
            foreach (var (side, image) in new[] { ("face", pair.Face), ("torso", pair.Torso) })
            {
                var path = dir.File($"maps/{side}_{pair.Kind}.png");
                ImageIO.SavePng(image, path);
                inputs.Add(path);
            }
        }
        var job = new JobFile { Type = NeckSeamJob.TypeName, Inputs = inputs, Output = dir.File("out") };
        job.Parameters["maps"] = "diffuse,normal";
        job.Parameters["strip"] = true;
        var run = JobRunner.Run(job, dir.Path);
        var names = run.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.Contains(names, n => n.StartsWith("face_normal_neckseam_", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("torso_normal_neckseam_", StringComparison.Ordinal));
        var report = JsonNode.Parse(File.ReadAllText(run.Files.Single(f => Path.GetFileName(f.Path).StartsWith("neck-seam_report_", StringComparison.Ordinal)).Path))!;
        var normal = report["maps"]!["normal"]!;
        Assert.Contains("degrees", (string)normal["unit"]!);
        Assert.True((double)normal["meanStepBefore"]! > 3);
        Assert.True((double)normal["meanStepAfter"]! < 1.0);
        Assert.True((double)normal["detailRatioBefore"]! < 0.5);
        Assert.InRange((double)normal["detailRatioAfter"]!, 0.85, 1.15);
        Assert.Equal("directx", (string)report["normalConvention"]!);

        // The written normal map passes the independent checks.
        var written = run.Files.Where(f => Path.GetFileName(f.Path).Contains("_normal_neckseam_", StringComparison.Ordinal)).OrderBy(f => f.Path).ToList();
        var faceOut = ImageIO.Load(written.Single(f => Path.GetFileName(f.Path).StartsWith("face", StringComparison.Ordinal)).Path).Image;
        var torsoOut = ImageIO.Load(written.Single(f => Path.GetFileName(f.Path).StartsWith("torso", StringComparison.Ordinal)).Path).Image;
        var (samples, _) = NeckSeamLeveler.SelectSamples(neck.Table);
        var fp = SeamPlacement.Build(neck.Face, neck.Table, samples);
        var tp = SeamPlacement.Build(neck.Torso, neck.Table, samples);
        var all = Enumerable.Range(0, samples.Length).ToArray();
        Assert.True(NeckSeamMeasures.RelitLine(faceOut, torsoOut, fp, tp, all).Line < MaxLine);
        Assert.InRange(NeckSeamMeasures.DetailRatio(SeamMapKind.Normal, faceOut, torsoOut, fp, tp, all), 1 - MaxRatioOff, 1 + MaxRatioOff);

        string Error(Action<JobFile> change)
        {
            var copy = job.Clone();
            change(copy);
            return Assert.ThrowsAny<JobException>(() => JobRunner.Run(copy, dir.Path)).Message;
        }
        Assert.Contains("detailShare", Error(j => j.Parameters["detailShare"] = 2));
        Assert.Contains("normalConvention", Error(j => j.Parameters["normalConvention"] = "sideways"));
        Assert.Contains("maxDetailGain", Error(j => j.Parameters["maxDetailGain"] = 0.2));
    }
}
