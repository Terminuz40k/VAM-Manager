using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests;

/// <summary>
/// T9-5: tone match and neck seam in one run (<see cref="BodySwapJob"/>), either direction, and
/// tone-match's <c>direction: face</c>, on the synthetic neck (face tile above, torso tile below).
/// The look ("original") has a face and a torso of one tone; the body set's torso is darker and
/// warmer. Diffuse, gloss and normal maps are given, so every map of both tiles goes through.
/// </summary>
public class BodySwapJobTests : IDisposable, IClassFixture<ReleaseAfterClass<BodySwapJobTests>>
{
    private const int Resolution = 1024; // the neck seam's band and falloff need a tile this size (6 and 120 texels × s)

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static readonly ClassCache<(UvTileMaps Face, UvTileMaps Torso)> Built = new(() =>
    {
        var (geometry, uv) = SyntheticNeck.Load();
        var tiles = VamTileTable.Default;
        return (UvTileMapBuilder.Build(geometry, uv, tiles["face"], Resolution), UvTileMapBuilder.Build(geometry, uv, tiles["torso"], Resolution));
    });

    private sealed record Files(string Figure, string UvSet, string LookTorso, string BodyTorso,
        string FaceD, string FaceG, string FaceN, string TorsoG, string TorsoN);

    private Files Write()
    {
        var (face, torso) = Built.Value;
        var (figure, uv) = SyntheticNeck.Write(_temp.File("daz"));
        string Save(string name, PlanarImage image)
        {
            var folder = Directory.CreateDirectory(_temp.File(name.StartsWith("look", StringComparison.Ordinal) ? "look" : "body")).FullName;
            var path = Path.Combine(folder, name + ".png");
            ImageIO.SavePng(image, path);
            return path;
        }
        return new Files(figure, uv,
            Save("lookTorsoD", DetailFixture.Diffuse(torso, (0.80f, 0.62f, 0.52f), 0.02f, 1)),
            Save("bodyTorsoD", DetailFixture.Diffuse(torso, (0.62f, 0.45f, 0.32f), 0.025f, 2)),
            Save("lookFaceD", DetailFixture.Diffuse(face, (0.88f, 0.62f, 0.52f), 0.015f, 3)),
            Save("lookFaceG", DetailFixture.Gloss(face, 0.55f, 0.02f, 4)),
            Save("lookFaceN", DetailFixture.Normal(face, DetailFixture.FaceTilt, DetailFixture.FaceSlopeNoise, 5)),
            Save("bodyTorsoG", DetailFixture.Gloss(torso, 0.35f, 0.07f, 6)),
            Save("bodyTorsoN", DetailFixture.Normal(torso, DetailFixture.TorsoTilt, DetailFixture.TorsoSlopeNoise, 7)));
    }

    private JobFile Job(Files f, string output, string? direction = null, bool allMaps = true)
    {
        var job = new JobFile
        {
            Type = BodySwapJob.TypeName,
            Inputs = allMaps
                ? [f.Figure, f.UvSet, f.LookTorso, f.BodyTorso, f.FaceD, f.FaceG, f.FaceN, f.TorsoG, f.TorsoN]
                : [f.Figure, f.UvSet, f.LookTorso, f.BodyTorso, f.FaceD],
            Output = _temp.File(output),
            Seed = 7,
        };
        job.Parameters["tiles"] = "torso";
        job.Parameters["cache"] = _temp.File("cache");
        if (allMaps)
            job.Parameters["maps"] = "diffuse,gloss,normal";
        if (direction is not null)
            job.Parameters["direction"] = direction;
        return job;
    }

    private static JsonNode Report(JobResult result, string prefix) =>
        JsonNode.Parse(File.ReadAllText(result.Files.Single(x => Path.GetFileName(x.Path).StartsWith(prefix, StringComparison.Ordinal)).Path))!;

    private static string Output(JobResult result, string prefix) =>
        result.Files.Single(x => Path.GetFileName(x.Path).StartsWith(prefix, StringComparison.Ordinal) && x.Path.EndsWith(".png", StringComparison.Ordinal)
            && (prefix.Contains("_neckseam_", StringComparison.Ordinal) || !x.Path.Contains("_neckseam_", StringComparison.Ordinal))).Path;

    private static double MeanLab(string path, int[] island, int channel)
    {
        var image = ImageIO.Load(path).Image;
        double sum = 0;
        var count = 0;
        for (var i = 0; i < island.Length; i++)
        {
            if (island[i] < 0)
                continue;
            var lab = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]);
            sum += channel == 0 ? lab.L : channel == 1 ? lab.A : lab.B;
            count++;
        }
        return sum / count;
    }

    [Fact]
    public void Body_direction_is_tone_match_then_neck_seam_on_the_toned_torso_byte_for_byte()
    {
        var f = Write();
        var combined = JobRunner.Run(Job(f, "combined"), _temp.Path);

        // The same two steps as separate jobs: tone-match as the tab built it, then neck-seam on its torso.
        var tone = new JobFile
        {
            Type = ToneMatchJob.TypeName, Seed = 7, Output = _temp.File("tone"),
            Inputs = [f.LookTorso, f.BodyTorso, f.Figure, f.UvSet],
        };
        tone.Parameters["tiles"] = "torso";
        tone.Parameters["cache"] = _temp.File("cache");
        var toned = Output(JobRunner.Run(tone, _temp.Path), "bodyTorsoD_tone_");
        var seam = new JobFile
        {
            Type = NeckSeamJob.TypeName, Seed = 7, Output = _temp.File("seam"),
            Inputs = [f.Figure, f.UvSet, f.FaceD, toned, f.FaceG, f.TorsoG, f.FaceN, f.TorsoN],
        };
        seam.Parameters["maps"] = "diffuse,gloss,normal";
        seam.Parameters["cache"] = _temp.File("cache");
        var separate = JobRunner.Run(seam, _temp.Path);

        foreach (var name in new[] { "bodyTorsoD_tone_", "lookFaceD_neckseam_", "bodyTorsoD_tone_" + Path.GetFileNameWithoutExtension(toned)[^6..] + "_neckseam_",
                     "lookFaceG_neckseam_", "bodyTorsoG_neckseam_", "lookFaceN_neckseam_", "bodyTorsoN_neckseam_" })
        {
            var expected = name.StartsWith("bodyTorsoD_tone_", StringComparison.Ordinal) && !name.Contains("neckseam", StringComparison.Ordinal)
                ? toned
                : Output(separate, name);
            Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(Output(combined, name)));
        }

        var report = Report(combined, "body-swap_report_");
        Assert.Equal("body", report["direction"]!.GetValue<string>());
        Assert.StartsWith("lookFaceD_neckseam_", report["maps"]!["face"]!["diffuse"]!["output"]!.GetValue<string>());
        Assert.StartsWith("bodyTorsoD_tone_", report["maps"]!["torso"]!["diffuse"]!["output"]!.GetValue<string>());
        Assert.StartsWith("bodyTorsoN_neckseam_", report["maps"]!["torso"]!["normal"]!["output"]!.GetValue<string>());
        // The toned torso moved toward the look's torso tone.
        var torsoIsland = Built.Value.Torso.Island;
        Assert.True(Math.Abs(MeanLab(Output(combined, "bodyTorsoD_tone_" + Path.GetFileNameWithoutExtension(toned)[^6..] + "_neckseam_"), torsoIsland, 0) - MeanLab(f.LookTorso, torsoIsland, 0)) < 2);

        // Same job and seed: the same bytes.
        var again = JobRunner.Run(Job(f, "combined"), _temp.Path);
        Assert.All(again.Files, x => Assert.False(x.Written));
    }

    [Fact]
    public void Face_direction_moves_the_face_onto_the_body_tone_and_leaves_the_body_maps_as_they_were()
    {
        var f = Write();
        var (faceMaps, torsoMaps) = Built.Value;
        var result = JobRunner.Run(Job(f, "face", "face"), _temp.Path);
        var names = result.Files.Select(x => Path.GetFileName(x.Path)).ToList();
        Assert.DoesNotContain(names, n => n.StartsWith("bodyTorsoD_tone_", StringComparison.Ordinal)); // the body isn't tone-matched
        var tonedFace = Output(result, "lookFaceD_tone_");
        var finalFace = result.Files.Single(x => Path.GetFileName(x.Path).StartsWith("lookFaceD_tone_", StringComparison.Ordinal)
            && x.Path.Contains("_neckseam_", StringComparison.Ordinal)).Path;

        // The face is now about as far from the look's face as the body set's torso is from the look's torso.
        var faceShift = MeanLab(tonedFace, faceMaps.Island, 0) - MeanLab(f.FaceD, faceMaps.Island, 0);
        var bodyShift = MeanLab(f.BodyTorso, torsoMaps.Island, 0) - MeanLab(f.LookTorso, torsoMaps.Island, 0);
        Assert.True(bodyShift < -10, $"body shift {bodyShift:0.0}");
        Assert.True(Math.Abs(faceShift - bodyShift) < 2, $"face moved {faceShift:0.0} L, the bodies differ by {bodyShift:0.0}");

        // faceShare 1 and detailShare 1 by default: every torso map's pixels are as the body set's.
        foreach (var (input, prefix) in new[] { (f.BodyTorso, "bodyTorsoD_neckseam_"), (f.TorsoG, "bodyTorsoG_neckseam_"), (f.TorsoN, "bodyTorsoN_neckseam_") })
            Assert.Equal(ImageIO.Load(input).Image.Planes, ImageIO.Load(Output(result, prefix)).Image.Planes);

        // The face's gloss and normal maps were leveled with it (texture rule 6), and the face's gutter
        // far from its island is bit-identical to the look's face (texture rule 3).
        Assert.NotEqual(ImageIO.Load(f.FaceG).Image.Planes, ImageIO.Load(Output(result, "lookFaceG_neckseam_")).Image.Planes);
        Assert.NotEqual(ImageIO.Load(f.FaceN).Image.Planes, ImageIO.Load(Output(result, "lookFaceN_neckseam_")).Image.Planes);
        var before = ImageIO.Load(f.FaceD).Image;
        var after = ImageIO.Load(finalFace).Image;
        var far = FarGutter(faceMaps, 24);
        Assert.True(far.Count > 1000);
        foreach (var i in far)
        {
            for (var c = 0; c < 3; c++)
                Assert.Equal(before[c][i], after[c][i]);
        }

        var report = Report(result, "body-swap_report_");
        Assert.Equal("face", report["direction"]!.GetValue<string>());
        Assert.StartsWith("bodyTorsoD_neckseam_", report["maps"]!["torso"]!["diffuse"]!["output"]!.GetValue<string>());
        var seamReport = Report(result, "neck-seam_report_");
        Assert.Equal(1.0, seamReport["faceShare"]!.GetValue<double>());
        var stepBefore = seamReport["maps"]!["diffuse"]!["meanStepBefore"]!.GetValue<double>();
        var stepAfter = seamReport["maps"]!["diffuse"]!["meanStepAfter"]!.GetValue<double>();
        Assert.True(stepBefore > 3 && stepAfter < 1.5, $"neck step {stepBefore:0.00} -> {stepAfter:0.00}");
        var toneReport = Report(result, "tone-report_");
        Assert.Equal("face", toneReport["direction"]!.GetValue<string>());

        var again = JobRunner.Run(Job(f, "face", "face"), _temp.Path);
        Assert.All(again.Files, x => Assert.False(x.Written));
    }

    /// <summary>Gutter texels farther than <paramref name="distance"/> texels from every island texel.</summary>
    private static List<int> FarGutter(UvTileMaps maps, int distance)
    {
        var n = maps.Resolution;
        var far = new List<int>();
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                var near = false;
                for (var dy = -distance; dy <= distance && !near; dy += 2)
                {
                    for (var dx = -distance; dx <= distance && !near; dx += 2)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx >= 0 && yy >= 0 && xx < n && yy < n && maps.Island[yy * n + xx] >= 0)
                            near = true;
                    }
                }
                if (!near)
                    far.Add(y * n + x);
            }
        }
        return far;
    }

    [Fact]
    public void Each_step_can_be_switched_off()
    {
        var f = Write();
        var toneOnly = Job(f, "tone-only", allMaps: false);
        toneOnly.Parameters["seam"] = false;
        var names = JobRunner.Run(toneOnly, _temp.Path).Files.Select(x => Path.GetFileName(x.Path)).ToList();
        Assert.Contains(names, n => n.StartsWith("bodyTorsoD_tone_", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => n.Contains("neckseam", StringComparison.Ordinal));

        var seamOnly = Job(f, "seam-only", allMaps: false);
        seamOnly.Parameters["tone"] = false;
        names = JobRunner.Run(seamOnly, _temp.Path).Files.Select(x => Path.GetFileName(x.Path)).ToList();
        Assert.Contains(names, n => n.StartsWith("bodyTorsoD_neckseam_", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => n.Contains("_tone_", StringComparison.Ordinal) && n.EndsWith(".png", StringComparison.Ordinal));
    }

    [Fact]
    public void Cancelling_during_the_neck_seam_keeps_nothing_of_either_step()
    {
        var f = Write();
        using var cancel = new CancellationTokenSource();
        var steps = new List<string>();
        var progress = new Recorder(step =>
        {
            steps.Add(step);
            if (step.StartsWith("Neck seam:", StringComparison.Ordinal))
                cancel.Cancel();
        });
        var job = Job(f, "cancelled");
        Assert.ThrowsAny<OperationCanceledException>(() => JobRunner.Run(job, _temp.Path, null, progress, cancel.Token));
        Assert.Contains(steps, s => s.StartsWith("Tone match:", StringComparison.Ordinal));
        Assert.False(Directory.Exists(job.Output) && Directory.EnumerateFileSystemEntries(job.Output).Any());
    }

    [Fact]
    public void A_cancel_inside_the_tone_step_is_seen_by_the_step_itself_before_it_writes()
    {
        // Cancelled at the tone step's first report: the step's own next Report must stop it there. If
        // the step had another token, it would go on measuring and transferring until the writer stopped it.
        var f = Write();
        using var cancel = new CancellationTokenSource();
        var steps = new List<string>();
        var progress = new Recorder(step =>
        {
            steps.Add(step);
            if (step.StartsWith("Tone match: Measuring", StringComparison.Ordinal))
                cancel.Cancel();
        });
        var job = Job(f, "cancel-early");
        Assert.ThrowsAny<OperationCanceledException>(() => JobRunner.Run(job, _temp.Path, null, progress, cancel.Token));
        Assert.StartsWith("Tone match: Measuring", steps[^1]);
        Assert.False(Directory.Exists(job.Output));
    }

    [Fact]
    public void Face_direction_caps_the_detail_gain_at_the_boost_cap_unless_the_job_sets_one()
    {
        // A face with far weaker detail than the torso: with detailShare 1 the leveler's boost cap is
        // skipped, so only maxDetailGain (2 by default in the face direction) keeps the face's detail
        // from being raised many times over.
        var f = Write();
        var (faceMaps, _) = Built.Value;
        ImageIO.SavePng(DetailFixture.Diffuse(faceMaps, (0.88f, 0.62f, 0.52f), 0.004f, 3), f.FaceD);
        double Ratio(JobResult r, string key) => Report(r, "neck-seam_report_")["maps"]!["diffuse"]![key]!.GetValue<double>();

        var capped = JobRunner.Run(Job(f, "capped", "face", allMaps: false), _temp.Path);
        var seam = Report(capped, "neck-seam_report_");
        Assert.Equal(1.0, seam["detailShare"]!.GetValue<double>());
        var before = Ratio(capped, "detailRatioBefore");
        Assert.True(before < 0.3, $"face/torso detail ratio before {before:0.00}");
        Assert.True(Ratio(capped, "detailRatioAfter") < 2.3 * before, $"capped: {before:0.00} -> {Ratio(capped, "detailRatioAfter"):0.00}");

        var free = Job(f, "free", "face", allMaps: false);
        free.Parameters["maxDetailGain"] = 16;
        var uncapped = JobRunner.Run(free, _temp.Path);
        Assert.True(Ratio(uncapped, "detailRatioAfter") > 0.8, $"uncapped: {before:0.00} -> {Ratio(uncapped, "detailRatioAfter"):0.00}");
    }

    [Fact]
    public void Face_direction_detail_share_follows_a_lower_face_share_so_the_torso_takes_part()
    {
        var f = Write();
        var job = Job(f, "shared", "face", allMaps: false);
        job.Parameters["faceShare"] = 0.6;
        var result = JobRunner.Run(job, _temp.Path);
        var seam = Report(result, "neck-seam_report_");
        Assert.Equal(0.6, seam["faceShare"]!.GetValue<double>());
        Assert.Equal(0.6, seam["detailShare"]!.GetValue<double>());
        Assert.NotEqual(ImageIO.Load(f.BodyTorso).Image.Planes, ImageIO.Load(Output(result, "bodyTorsoD_neckseam_")).Image.Planes);

        var copy = job.Clone();
        copy.Output = _temp.File("shared-given");
        copy.Parameters["detailShare"] = 1; // given: kept
        var given = JobRunner.Run(copy, _temp.Path);
        Assert.Equal(1.0, Report(given, "neck-seam_report_")["detailShare"]!.GetValue<double>());
    }

    private sealed class Recorder(Action<string> onStep) : IProgress<JobProgress>
    {
        public void Report(JobProgress value) => onStep(value.Step);
    }

    [Theory]
    [InlineData("direction", "sideways", "direction")]
    [InlineData("mode", "spatial", "global only")]
    [InlineData("maps", "gloss", "diffuse")]
    [InlineData("tiles", "limbs", "torso")]
    [InlineData("alpha", "1", "Unknown parameter")]
    public void Bad_jobs_are_refused(string name, string value, string expected)
    {
        var f = Write();
        var job = Job(f, "bad", direction: name == "mode" ? "face" : null, allMaps: false);
        job.Parameters[name] = value;
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void A_step_parameter_is_refused_when_its_step_is_off_and_both_off_is_nothing_to_do()
    {
        var f = Write();
        var job = Job(f, "bad", allMaps: false);
        job.Parameters["tone"] = false;
        job.Parameters["strength"] = 0.5;
        Assert.Contains("strength", Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, _temp.Path)).Message);
        job.Parameters.Remove("strength");
        job.Parameters["seam"] = false;
        Assert.Contains("nothing to do", Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, _temp.Path)).Message);
        var missing = Job(f, "bad2", allMaps: true);
        missing.Inputs.RemoveAt(missing.Inputs.Count - 1);
        Assert.Contains("inputs", Assert.ThrowsAny<JobException>(() => JobRunner.Run(missing, _temp.Path)).Message);
    }

    [Fact]
    public void Tone_match_without_a_direction_is_the_body_direction_and_its_report_is_unchanged()
    {
        var f = Write();
        JobFile Tone(string output, string? direction)
        {
            var job = new JobFile { Type = ToneMatchJob.TypeName, Seed = 3, Output = _temp.File(output), Inputs = [f.LookTorso, f.BodyTorso, f.Figure, f.UvSet] };
            job.Parameters["tiles"] = "torso";
            if (direction is not null)
                job.Parameters["direction"] = direction;
            return job;
        }
        var old = JobRunner.Run(Tone("old", null), _temp.Path);
        var body = JobRunner.Run(Tone("explicit", "body"), _temp.Path);
        Assert.Equal(old.Files.Where(x => !x.Path.Contains("job_", StringComparison.Ordinal)).Select(x => File.ReadAllBytes(x.Path)),
            body.Files.Where(x => !x.Path.Contains("job_", StringComparison.Ordinal)).Select(x => File.ReadAllBytes(x.Path)));
        Assert.Null(Report(old, "tone-report_")["direction"]);
    }

    [Fact]
    public void Tone_match_face_direction_alone_writes_only_the_face()
    {
        var f = Write();
        var job = new JobFile { Type = ToneMatchJob.TypeName, Seed = 3, Output = _temp.File("face"), Inputs = [f.LookTorso, f.BodyTorso, f.FaceD, f.Figure, f.UvSet] };
        job.Parameters["tiles"] = "torso";
        job.Parameters["direction"] = "face";
        var result = JobRunner.Run(job, _temp.Path);
        var pngs = result.Files.Where(x => x.Path.EndsWith(".png", StringComparison.Ordinal)).ToList();
        Assert.StartsWith("lookFaceD_tone_", Path.GetFileName(Assert.Single(pngs).Path));
        var report = Report(result, "tone-report_");
        Assert.Equal("face", report["tiles"]![0]!["tile"]!.GetValue<string>());
        Assert.True(report["meanDeltaE"]!["faceMoved"]!.GetValue<double>() > 8);

        // Without the face map, or with seamCheck, it is refused.
        job.Inputs.RemoveAt(2);
        Assert.Contains("face diffuse", Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, _temp.Path)).Message);
        job.Inputs.Insert(2, f.FaceD);
        job.Parameters["seamCheck"] = "warn";
        Assert.Contains("seamCheck", Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, _temp.Path)).Message);
    }
}
