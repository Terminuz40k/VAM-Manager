using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Tone;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>T5-5: the chroma-preserving (polar) a/b transfer, on procedural images.</summary>
public class ToneChromaTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// The PNG names (content hashes) the T5-1..T5-4 code wrote for these jobs, recorded on main before
    /// T5-5: separate and joint must keep writing exactly these bytes. The chroma rows were recorded on
    /// main before T5-6: without the T5-6 parameters, chroma keeps writing them.
    /// </summary>
    public static TheoryData<string, string, string> Previous => new()
    {
        { "separate", "global", "cb48145251e23c0c,658fed5c35d9390b,45c43ca7d71c461a" },
        { "joint", "global", "4737bd1f8d5c15a7,24009a793ca97778,ba1de5350bfc2037" },
        { "separate", "mix", "beda70131ec89967,0a18d54a14d7c6d6,c427263056953ccb" },
        { "separate", "uv", "931a57fae07277b7" },
        { "joint", "uv", "db8e3de18d89e5e0" },
        { "chroma", "global", "be00403d153ecf11,6cfb64a83950dd59,14cd6704b5e680ff" },
        { "chroma", "mix", "a199301fd380013c,2bec5cffaf3a874f,4c01cd7d0f416bb1" },
        { "chroma", "uv", "9317fa359f3a91e8" },
    };

    [RecordedBytesTheory]
    [MemberData(nameof(Previous))]
    public void Separate_and_joint_write_the_previous_bytes(string ab, string kind, string expected)
    {
        var names = RunPrevious(ab, kind);
        output.WriteLine($"{ab} {kind}: {string.Join(",", names)}");
        Assert.Equal(expected, string.Join(",", names));
    }

    private List<string> RunPrevious(string ab, string kind)
    {
        JobFile job;
        if (kind == "uv")
        {
            const int size = 128;
            var (figure, uv) = SyntheticBody.Write(_temp.File("daz"));
            var original = ToneMatchTests.Skin(size, 30, new Lab(70, 9, 14));
            var tanned = ToneMatchTests.Tan(original, c => new Lab(0.9 * c.L - 3, 1.2 * c.A + 3, c.B + 9));
            Directory.CreateDirectory(_temp.File("in"));
            string o = _temp.File(Path.Combine("in", "O.png")), n = _temp.File(Path.Combine("in", "N.png"));
            ImageIO.SavePng(original, o);
            ImageIO.SavePng(tanned, n);
            job = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File("out"), Inputs = [o, n, figure, uv], Seed = 42 };
            job.Parameters["tiles"] = "torso";
        }
        else
        {
            var (inputs, _) = ToneMatchTests.WriteSets(_temp.File("in"));
            job = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File("out"), Inputs = [.. inputs], Seed = 42 };
            job.Parameters["withoutUvSet"] = true;
            if (kind == "mix")
            {
                job.Parameters["mode"] = "spatial";
                job.Parameters["mix"] = 0.5;
            }
        }
        job.Parameters["abTransfer"] = ab;
        var run = JobRunner.Run(job, _temp.Path);
        return [.. run.Files.Where(f => f.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).Select(f => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f.Path)))[..16])];
    }

    private static ToneStats Stats(params PlanarImage[] images)
    {
        var sampler = new ToneSampler();
        foreach (var image in images)
            sampler.Add(image, null);
        return sampler.Compute();
    }

    private static double Chroma(Lab c) => Math.Sqrt(c.A * c.A + c.B * c.B);

    /// <summary>Mean Lab of the texels of an sRGB image where <paramref name="inside"/> holds.</summary>
    private static Lab MeanLab(PlanarImage image, Func<int, int, bool> inside)
    {
        double l = 0, a = 0, b = 0;
        var n = 0;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                if (!inside(x, y))
                    continue;
                var i = y * image.Width + x;
                var c = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]);
                l += c.L;
                a += c.A;
                b += c.B;
                n++;
            }
        }
        return new Lab(l / n, a / n, b / n);
    }

    /// <summary>
    /// A darker, more saturated new set with a less saturated patch (a "palm"): the original is pale and
    /// lightly saturated everywhere. A large shift with per-channel offsets drives the patch toward grey;
    /// the chroma transfer keeps the patch's share of the body's chroma.
    /// </summary>
    private static (PlanarImage Original, PlanarImage New) PalmPair(int size = 96)
    {
        var original = ToneMatchTests.Skin(size, 7, new Lab(81, 10.5, 13.5), lSpread: 2, abSpread: 1);
        var body = ToneMatchTests.Skin(size, 8, new Lab(66, 19, 27), lSpread: 3, abSpread: 1.5);
        var palm = ToneMatchTests.Skin(size, 9, new Lab(72, 10, 14), lSpread: 2, abSpread: 1);
        var n = body.Clone();
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (!IsPalm(x, y, size))
                    continue;
                var i = y * size + x;
                for (var c = 0; c < 3; c++)
                    n[c][i] = palm[c][i];
            }
        }
        return (original, n);
    }

    private static bool IsPalm(int x, int y, int size) => x < size / 2 && y < size / 2;

    [Theory]
    [InlineData("separate", false)]
    [InlineData("chroma", true)]
    public void A_less_saturated_patch_keeps_its_colour_after_a_large_shift(string ab, bool passes)
    {
        var (original, incoming) = PalmPair();
        var options = new ToneTransformOptions { ChromaAb = ab == "chroma" };
        var result = ToneApply.Apply(incoming, ToneTransform.Fit(Stats(original), Stats(incoming), options), null, new ToneApplyOptions { Dither = false });
        var size = incoming.Width;
        double palmBefore = Chroma(MeanLab(incoming, (x, y) => IsPalm(x, y, size))), bodyBefore = Chroma(MeanLab(incoming, (x, y) => !IsPalm(x, y, size)));
        double palm = Chroma(MeanLab(result, (x, y) => IsPalm(x, y, size))), body = Chroma(MeanLab(result, (x, y) => !IsPalm(x, y, size)));
        output.WriteLine($"{ab}: palm/body chroma {palmBefore / bodyBefore:0.000} before, {palm / body:0.000} after (palm {palm:0.00}, body {body:0.00})");
        // The floor: the patch keeps at least 80% of the share of the body's chroma it had in the new set.
        var floor = 0.8 * palmBefore / bodyBefore;
        Assert.Equal(passes, palm / body >= floor);
        if (passes)
        {
            // The patch is a quarter of the image and far from the median chroma, so the robust statistics
            // drop it as outliers: the transform matches the rest of the body.
            var rest = MeanLab(result, (x, y) => !IsPalm(x, y, size));
            var dE = ColorSpace.DeltaE76(rest, MeanLab(original, (_, _) => true));
            output.WriteLine($"mean dE to the original outside the patch {dE:0.00}");
            Assert.True(dE < 2, $"mean dE {dE:0.00}");
        }
    }

    [Fact]
    public void Chroma_transfer_scales_chroma_and_turns_hue_without_an_ab_offset()
    {
        var o = new ToneStats([80, 10, 14], [80, 10, 14], [3, 1, 1], 0.2, 1000, 1000) { MeanChroma = 17.2, MeanHue = 54, ChromaSpread = 1, HueSpread = 3 };
        var n = new ToneStats([66, 19, 27], [66, 19, 27], [4, 2, 2], 0.2, 1000, 1000) { MeanChroma = 33, MeanHue = 56, ChromaSpread = 2, HueSpread = 3 };
        var t = ToneTransform.Fit(o, n, new ToneTransformOptions { ChromaAb = true });
        Assert.NotNull(t.Chroma);
        Assert.Equal(17.2 / 33, t.Chroma!.Ratio, 9);
        Assert.Equal(-2, t.Chroma.HueShift, 9);
        Assert.Equal(0, t.Offset[1]);
        Assert.Equal(0, t.Offset[2]);
        Assert.Equal(1, t.Chroma.HueScale, 9); // equal hue spreads
        var x = new Lab(60, 12, 20);
        var y = t.Apply(x);
        Assert.Equal(Chroma(x) * 17.2 / 33, Chroma(y), 9);
        Assert.Equal(Math.Atan2(20, 12) * 180 / Math.PI - 2, Math.Atan2(y.B, y.A) * 180 / Math.PI, 9);
        // The face direction is the same fit the other way: the inverse ratio and turn.
        var back = ToneTransform.Fit(n, o, new ToneTransformOptions { ChromaAb = true });
        Assert.Equal(33 / 17.2, back.Chroma!.Ratio, 9);
        Assert.Equal(2, back.Chroma.HueShift, 9);
        // Strength 0 is the identity, 0.5 halfway in (a, b) and L.
        Assert.True(ToneTransform.Fit(o, n, new ToneTransformOptions { ChromaAb = true, Strength = 0 }).IsIdentity);
        var half = ToneTransform.Fit(o, n, new ToneTransformOptions { ChromaAb = true, Strength = 0.5 }).Apply(x);
        Assert.Equal(0.5 * (x.A + y.A), half.A, 9);
        Assert.Equal(0.5 * (x.B + y.B), half.B, 9);
        Assert.Equal(0.5 * (x.L + y.L), half.L, 9);
        // The clamps.
        var far = ToneTransform.Fit(o with { }, n with { MeanChroma = 330, MeanHue = 150, HueSpread = 0.3 }, new ToneTransformOptions { ChromaAb = true });
        Assert.True(far.Chroma!.RatioClamped);
        Assert.True(far.Chroma.HueClamped);
        Assert.True(far.Chroma.HueScaleClamped);
        Assert.Equal(ToneTransformOptions.DefaultMaxScale, far.Chroma.HueScale, 9);
        Assert.Equal(ToneTransformOptions.DefaultMinChromaRatio, far.Chroma.Ratio);
        Assert.Equal(-ToneTransformOptions.DefaultMaxHueShift, far.Chroma.HueShift);
        // Statistics not measured from texels can't give a chroma fit; joint and chroma together are refused.
        Assert.Throws<ArgumentException>(() => ToneTransform.Fit(new ToneStats([80, 10, 14], [80, 10, 14], [3, 1, 1], 0.2, 1000, 1000), n, new ToneTransformOptions { ChromaAb = true }));
        Assert.Throws<ArgumentException>(() => new ToneTransformOptions { ChromaAb = true, JointAb = true }.Validate());
    }

    [Fact]
    public void Hue_spread_is_matched_round_the_mean_hue_and_chroma_stays_in_proportion()
    {
        var o = new ToneStats([80, 10, 14], [80, 10, 14], [3, 1, 1], 0.2, 1000, 1000) { MeanChroma = 17, MeanHue = 54, HueSpread = 6 };
        var n = new ToneStats([66, 19, 27], [66, 19, 27], [4, 2, 2], 0.2, 1000, 1000) { MeanChroma = 34, MeanHue = 54, HueSpread = 5 };
        var t = ToneTransform.Fit(o, n, new ToneTransformOptions { ChromaAb = true });
        Assert.Equal(0.5, t.Chroma!.Ratio, 9);
        Assert.Equal(1.2, t.Chroma.HueScale, 9);
        Assert.False(t.Chroma.HueScaleClamped);
        // Half the mean chroma stays half; 10° off the mean hue becomes about 12° (tan(δ'/2) = 1.2·tan(δ/2)).
        var low = t.Apply(new Lab(66, 17 * Math.Cos(64 * Math.PI / 180), 17 * Math.Sin(64 * Math.PI / 180)));
        Assert.Equal(8.5, Chroma(low), 9);
        Assert.Equal(54 + 2 * Math.Atan(1.2 * Math.Tan(5 * Math.PI / 180)) * 180 / Math.PI, Math.Atan2(low.B, low.A) * 180 / Math.PI, 9);
        Assert.Equal(new Lab(t.Apply(new Lab(66, 0, 0)).L, 0, 0), t.Apply(new Lab(66, 0, 0))); // grey stays grey
        // The hue spread ratio is clamped like the spreads.
        var wide = ToneTransform.Fit(o with { HueSpread = 15 }, n, new ToneTransformOptions { ChromaAb = true });
        Assert.True(wide.Chroma!.HueScaleClamped);
        Assert.Equal(ToneTransformOptions.DefaultMaxScale, wide.Chroma.HueScale, 9);
        var narrow = ToneTransform.Fit(o with { HueSpread = 2 }, n, new ToneTransformOptions { ChromaAb = true });
        Assert.Equal(ToneTransformOptions.DefaultMinScale, narrow.Chroma!.HueScale, 9);
    }

    [Theory]
    [InlineData(1.3)]
    [InlineData(0.7)]
    public void The_hue_map_is_one_to_one_on_the_circle(double scale)
    {
        var previous = double.NegativeInfinity;
        for (var d = -179.9; d <= 179.9; d += 0.1)
        {
            var f = ToneChromaFit.ScaleDeviation(d * Math.PI / 180, scale) * 180 / Math.PI;
            Assert.True(f > previous, $"not increasing at {d:0.0}");
            Assert.InRange(f, -180, 180);
            previous = f;
        }
        Assert.Equal(scale, ToneChromaFit.ScaleDeviation(1e-6, scale) / 1e-6, 6); // slope s at the mean hue
        Assert.Equal(Math.PI, ToneChromaFit.ScaleDeviation(Math.PI, scale), 9); // the opposite hue stays put
    }

    [Fact]
    public void Statistics_measure_the_mean_chroma_and_the_circular_mean_hue()
    {
        var skin = ToneMatchTests.Skin(64, 3, new Lab(70, 12, 16), abSpread: 1);
        var stats = Stats(skin);
        Assert.InRange(stats.MeanChroma, 19, 21);
        Assert.InRange(stats.MeanHue, Math.Atan2(16, 12) * 180 / Math.PI - 2, Math.Atan2(16, 12) * 180 / Math.PI + 2);
        Assert.True(stats.ChromaSpread > 0);
        Assert.True(stats.HueSpread > 0);
    }

    [Fact]
    public void A_job_without_abTransfer_uses_chroma_and_reports_it()
    {
        var (inputs, _) = ToneMatchTests.WriteSets(_temp.File("in"));
        string[] Run(string folder, string? ab)
        {
            var job = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File(folder), Inputs = [.. inputs], Seed = 42 };
            job.Parameters["withoutUvSet"] = true;
            if (ab is not null)
                job.Parameters["abTransfer"] = ab;
            return [.. JobRunner.Run(job, _temp.Path).Files.Select(f => f.Path)];
        }
        var byDefault = Run("default", null);
        var chroma = Run("chroma", "chroma");
        var separate = Run("separate", "separate");
        static byte[][] Pngs(string[] files) => [.. files.Where(f => f.EndsWith(".png")).Select(File.ReadAllBytes)];
        Assert.Equal(Pngs(chroma), Pngs(byDefault));
        Assert.NotEqual(Pngs(separate), Pngs(byDefault));
        var report = JsonNode.Parse(File.ReadAllText(byDefault.Single(f => Path.GetFileName(f).StartsWith("tone-report_"))))!;
        Assert.Equal("chroma", report["abTransfer"]!.GetValue<string>());
        var fit = report["chroma"]!;
        Assert.True(fit["ratio"]!.GetValue<double>() is > 0.25 and < 4);
        Assert.False(fit["ratioClamped"]!.GetValue<bool>());
        Assert.NotNull(fit["meanChroma"]!["result"]);
        Assert.True(report["meanDeltaE"]!["resultToOriginal"]!.GetValue<double>() < 2);
        var separateReport = JsonNode.Parse(File.ReadAllText(separate.Single(f => Path.GetFileName(f).StartsWith("tone-report_"))))!;
        Assert.Null(separateReport["chroma"]); // a separate run's report stays as T5-1 wrote it
    }

    [Fact]
    public void Chroma_runs_with_the_spatial_mix_and_the_face_direction()
    {
        var (inputs, _) = ToneMatchTests.WriteSets(_temp.File("in"));
        var mixed = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File("mix"), Inputs = [.. inputs], Seed = 42 };
        mixed.Parameters["withoutUvSet"] = true;
        mixed.Parameters["mode"] = "spatial";
        mixed.Parameters["mix"] = 0.5;
        var run = JobRunner.Run(mixed, _temp.Path);
        Assert.Equal(3, run.Files.Count(f => f.Path.EndsWith(".png")));

        var face = ToneMatchTests.Skin(64, 77, new Lab(70, 11, 15));
        var facePath = _temp.File(Path.Combine("in", "faceD.png"));
        ImageIO.SavePng(face, facePath);
        var toFace = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File("face"), Inputs = [.. inputs, facePath], Seed = 42 };
        toFace.Parameters["withoutUvSet"] = true;
        toFace.Parameters["direction"] = "face";
        // Direction face keeps separate as its default (no checked chroma sheet there yet).
        var faceDefault = JobRunner.Run(toFace, _temp.Path);
        var defaultReport = JsonNode.Parse(File.ReadAllText(faceDefault.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        Assert.Equal("separate", defaultReport["abTransfer"]!.GetValue<string>());
        Assert.Null(defaultReport["chroma"]);

        toFace.Output = _temp.File("face-chroma");
        toFace.Parameters["abTransfer"] = "chroma";
        var faceRun = JobRunner.Run(toFace, _temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(faceRun.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        // The face goes onto the darker new set: its chroma rises (ratio above 1).
        Assert.True(report["chroma"]!["ratio"]!.GetValue<double>() > 1);
    }
}
