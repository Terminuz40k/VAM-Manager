using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

public class PatchMatchTests(ITestOutputHelper output)
{
    // --- painted dots on procedural skin ------------------------------------------------------

    [Fact]
    public void Painted_dots_are_removed_and_the_skin_texture_is_kept()
    {
        const int size = 256;
        var clean = ProceduralSkin(size, size, seed: 7);
        var dots = Dots(size, 14, seed: 3);
        var painted = PaintDots(clean, dots);
        var mask = DotMask(size, size, dots, extra: 3);

        // The default base σ (24 px × s) is 1.5 px on a 256 tile, finer than these procedural pores; 8 px keeps them in the detail layer, as 24 px does for real pores at 4096.
        var result = PatchFill.Fill(painted, mask, options: new PatchFillOptions { BaseSigma = 8, PatchMatch = new PatchMatchOptions { Seed = 11 } });

        Assert.True(result.BaseConverged);
        Assert.Equal(0, result.Match.Check.Violations);
        Assert.Equal(0, result.Match.Unfilled);
        var lumClean = Luminance(clean);
        var lumPainted = Luminance(painted);
        var lumFilled = Luminance(result.Image);
        var hole = Enumerable.Range(0, size * size).Where(i => mask[i] > 0.5f).ToArray();

        // Tone: the dots are gone (the hole's mean is back at the clean skin's, not the painted one's).
        double meanClean = hole.Average(i => lumClean[i]), meanPainted = hole.Average(i => lumPainted[i]), meanFilled = hole.Average(i => lumFilled[i]);
        output.WriteLine($"hole mean L: clean {meanClean:F4}, painted {meanPainted:F4}, filled {meanFilled:F4}");
        Assert.InRange(Math.Abs(meanFilled - meanClean), 0, 0.15 * Math.Abs(meanPainted - meanClean));
        // No dark texel left: the darkest filled texel is no darker than the clean skin's darkest nearby.
        Assert.True(hole.Min(i => lumFilled[i]) > hole.Min(i => lumClean[i]) - 0.05f);

        // Texture: the hole keeps pore-scale detail rather than going smooth (the harmonic fill alone would).
        var detailClean = Detail(lumClean, size, size);
        var detailFilled = Detail(lumFilled, size, size);
        double sdClean = Sd(hole.Select(i => detailClean[i])), sdFilled = Sd(hole.Select(i => detailFilled[i]));
        output.WriteLine($"hole detail SD: clean {sdClean:F5}, filled {sdFilled:F5}");
        Assert.InRange(sdFilled / sdClean, 0.75, 1.3);

        // No visible repetition: no donor texel feeds more than a few targets, and the donors are spread out.
        var counts = new Dictionary<int, int>();
        foreach (var i in hole)
        {
            var d = result.Match.Correspondence.Donor[i];
            counts[d] = counts.GetValueOrDefault(d) + 1;
        }
        output.WriteLine($"targets {hole.Length}, distinct donors {counts.Count}, most reuse {counts.Values.Max()}");
        Assert.True(counts.Values.Max() <= 4, $"one donor texel feeds {counts.Values.Max()} targets");
        Assert.True(counts.Count >= 0.85 * hole.Length, $"only {counts.Count} distinct donors for {hole.Length} targets");

        // Everything outside the mask is bit-identical.
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < size * size; i++)
            {
                if (mask[i] <= 0.5f)
                    Assert.Equal(painted[c][i], result.Image[c][i]);
            }
        }
    }

    // --- donor constraints and the debug map ----------------------------------------------------

    [Fact]
    public void No_donor_breaks_a_constraint_and_the_debug_map_shows_it()
    {
        const int w = 200, h = 160;
        // Two islands split by a gutter column; a gutter ring round the image's right half.
        var islands = new int[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
                islands[y * w + x] = x is >= 98 and <= 101 ? -1 : x < 98 ? 0 : 1;
        }
        // Exclusion: a band the donors must avoid, right next to the hole.
        var exclusion = HarmonicFillTests.Plane(w, h, (x, y) => y is >= 40 and < 52 && x < 98 ? 1f : 0f);
        // Frame: +U turns with x (0.9 degree per texel), +V is fixed, so the 20 degree rule caps |dx| at about 22.
        var frame = new PlanarImage(w, h, 7);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var a = x * 0.9f * MathF.PI / 180f;
                var i = y * w + x;
                frame[0][i] = MathF.Cos(a);
                frame[1][i] = MathF.Sin(a);
                frame[5][i] = 1f;
            }
        }
        // Holes: one in each island and one straddling the gutter.
        var hole = new float[w * h];
        foreach (var (cx, cy, r) in new[] { (50f, 70f, 12f), (150f, 90f, 10f), (99f, 130f, 9f) })
        {
            var disk = HarmonicFillTests.Disk(w, h, cx, cy, r);
            for (var i = 0; i < hole.Length; i++)
                hole[i] = Math.Max(hole[i], disk[i]);
        }
        var guide = ProceduralSkin(w, h, seed: 5);
        var constraints = new DonorConstraints { Islands = islands, Exclusion = exclusion, Frame = frame, DonorRadius = 30 };

        var result = PatchMatch.Fill(w, h, [new GuidePlane(Luminance(guide), 1f)], hole, constraints, new PatchMatchOptions { Seed = 2, PatchSize = 7 });

        var check = result.Check; // the engine's own re-check
        Assert.Equal(0, check.Violations);
        Assert.Equal(0, check.UnfilledCount);
        Assert.Equal(check.Targets, check.ValidCount);

        // Re-check every pair independently of DonorRules, rule by rule.
        var donor = result.Correspondence.Donor;
        var filled = 0;
        for (var t = 0; t < donor.Length; t++)
        {
            var d = donor[t];
            var isTarget = hole[t] > 0.5f && islands[t] >= 0;
            if (!isTarget)
            {
                Assert.Equal(-1, d);
                continue;
            }
            filled++;
            Assert.True(d >= 0);
            Assert.Equal(islands[t], islands[d]);
            Assert.True(hole[d] <= 0.5f, "donor in the hole");
            Assert.True(exclusion[d] <= 0.5f, "donor in the exclusion mask");
            int dx = d % w - t % w, dy = d / w - t / w;
            Assert.True(dx * dx + dy * dy <= 30 * 30, $"donor {Math.Sqrt(dx * dx + dy * dy):F1} texels away");
            var angle = Math.Acos(Math.Clamp(frame[0][t] * frame[0][d] + frame[1][t] * frame[1][d], -1.0, 1.0)) * 180 / Math.PI;
            Assert.True(angle <= 20.0 + 1e-3, $"frame angle {angle:F2} degrees");
        }
        Assert.Equal(check.Targets, filled);

        // The debug map: green exactly on the targets, no red, no yellow.
        var map = DonorDebug.Render(check, w, h, guide);
        for (var i = 0; i < w * h; i++)
        {
            var isTarget = hole[i] > 0.5f && islands[i] >= 0;
            Assert.Equal(isTarget, map[1][i] == 0.8f && map[0][i] == 0.1f);
            Assert.False(map[0][i] == 1f && map[1][i] == 0f, "a red (violation) texel");
        }
    }

    [Fact]
    public void A_donor_region_replaces_the_radius()
    {
        const int w = 160, h = 120;
        var hole = HarmonicFillTests.Disk(w, h, 40, 60, 10);
        var region = HarmonicFillTests.Plane(w, h, (x, y) => x >= 120 && y >= 80 ? 1f : 0f); // far away, outside any 10% radius
        var guide = Luminance(ProceduralSkin(w, h, seed: 9));
        var result = PatchMatch.Fill(w, h, [new GuidePlane(guide, 1f)], hole, new DonorConstraints { DonorRegion = region }, new PatchMatchOptions { Seed = 4 });
        Assert.Equal(0, result.Check.Violations);
        Assert.Equal(0, result.Check.UnfilledCount);
        foreach (var d in result.Correspondence.Donor.Where(d => d >= 0))
            Assert.True(region[d] > 0.5f);
    }

    [Fact]
    public void The_check_catches_a_planted_bad_donor()
    {
        const int w = 40, h = 30;
        var hole = HarmonicFillTests.Disk(w, h, 20, 15, 4);
        var islands = HarmonicFillTests.Plane(w, h, (x, _) => x < 30 ? 0f : 1f).Select(v => (int)v).ToArray();
        var rules = new DonorRules(w, h, hole, new DonorConstraints { Islands = islands, DonorRadius = 12 });
        var donor = Enumerable.Repeat(-1, w * h).ToArray();
        var target = 15 * w + 20;
        donor[target] = 15 * w + 32;        // other island
        donor[target + 1] = 15 * w + 21;    // in the hole
        donor[target - 1] = 2 * w + 2;      // beyond the radius
        donor[0] = 1;                       // not a target at all
        var check = rules.Check(new Correspondence(w, h, donor));
        Assert.Equal(4, check.Violations);
        Assert.Equal(DonorCheck.Violation, check.States[target]);
        Assert.Equal(DonorCheck.Violation, check.States[0]);
        Assert.True(check.UnfilledCount > 0);
        var map = DonorDebug.Render(check, w, h);
        Assert.Equal(1f, map[0][target]);
        Assert.Equal(0f, map[1][target]);
    }

    [Fact]
    public void A_target_with_no_allowed_donor_is_reported_unfilled_and_gets_the_base()
    {
        const int w = 64, h = 64;
        var image = ProceduralSkin(w, h, seed: 1);
        var mask = HarmonicFillTests.Disk(w, h, 32, 32, 6);
        var exclusion = HarmonicFillTests.Plane(w, h, (_, _) => 1f); // nothing may donate
        var result = PatchFill.Fill(image, mask, constraints: new DonorConstraints { Exclusion = exclusion });
        Assert.Equal(result.Match.Targets, result.Match.Unfilled);
        Assert.Equal(0, result.Match.Check.Violations);
        Assert.Equal(result.Match.Targets, result.Match.Check.UnfilledCount);
    }

    // --- determinism -----------------------------------------------------------------------------

    [Fact]
    public void Same_seed_gives_identical_output_on_any_thread_count()
    {
        const int size = 128;
        var painted = PaintDots(ProceduralSkin(size, size, seed: 2), Dots(size, 6, seed: 8));
        var mask = DotMask(size, size, Dots(size, 6, seed: 8), extra: 3);
        PatchFillResult Run(int seed, int threads) => PatchFill.Fill(painted, mask, options: new PatchFillOptions
        {
            PatchMatch = new PatchMatchOptions { Seed = seed, MaxDegreeOfParallelism = threads },
        });

        var a = Run(42, -1);
        var b = Run(42, -1);
        var c = Run(42, 1);
        var other = Run(43, -1);
        Assert.Equal(a.Match.Correspondence.Donor, b.Match.Correspondence.Donor);
        Assert.Equal(a.Match.Correspondence.Donor, c.Match.Correspondence.Donor);
        Assert.Equal(ImageIO.EncodePng(a.Image), ImageIO.EncodePng(b.Image));
        Assert.Equal(ImageIO.EncodePng(a.Image), ImageIO.EncodePng(c.Image));
        Assert.NotEqual(a.Match.Correspondence.Donor, other.Match.Correspondence.Donor);
    }

    [Fact]
    public void Nothing_to_fill_changes_nothing()
    {
        var image = ProceduralSkin(32, 32, seed: 3);
        var result = PatchFill.Fill(image, new float[32 * 32]);
        Assert.Equal(0, result.Match.Targets);
        for (var c = 0; c < 3; c++)
            Assert.Equal(image[c], result.Image[c]);
    }

    // --- validation ------------------------------------------------------------------------------

    [Fact]
    public void Non_finite_inputs_and_bad_settings_are_refused()
    {
        const int w = 32, h = 32;
        var hole = HarmonicFillTests.Disk(w, h, 16, 16, 4);
        var plane = Luminance(ProceduralSkin(w, h, seed: 4));
        GuidePlane[] guide = [new(plane, 1f)];

        var nan = (float[])plane.Clone();
        nan[3] = float.NaN;
        Assert.Contains("finite", Assert.Throws<ArgumentException>(() => PatchMatch.Fill(w, h, [new GuidePlane(nan, 1f)], hole, new DonorConstraints())).Message);
        Assert.Throws<ArgumentException>(() => PatchMatch.Fill(w, h, [new GuidePlane(plane, float.NaN)], hole, new DonorConstraints()));
        var badHole = (float[])hole.Clone();
        badHole[0] = float.PositiveInfinity;
        Assert.Throws<ArgumentException>(() => PatchMatch.Fill(w, h, guide, badHole, new DonorConstraints()));
        Assert.Throws<ArgumentException>(() => PatchMatch.Fill(w, h, guide, hole, new DonorConstraints { DonorRadius = float.NaN }));
        Assert.Throws<ArgumentException>(() => PatchMatch.Fill(w, h, guide, hole, new DonorConstraints { DonorRadius = -1 }));
        Assert.Throws<ArgumentException>(() => PatchMatch.Fill(w, h, guide, hole, new DonorConstraints { MaxAngleDegrees = float.NaN }));
        Assert.Throws<ArgumentException>(() => PatchMatch.Fill(w, h, guide, hole, new DonorConstraints { MaxAngleDegrees = 200 }));
        Assert.Throws<ArgumentException>(() => PatchMatch.Fill(w, h, guide, hole, new DonorConstraints { Frame = new PlanarImage(w, h, 3) }));
        var nanFrame = new PlanarImage(w, h, 6);
        nanFrame[4][7] = float.NaN;
        Assert.Throws<ArgumentException>(() => PatchMatch.Fill(w, h, guide, hole, new DonorConstraints { Frame = nanFrame }));
        foreach (var bad in new[]
        {
            new PatchMatchOptions { PatchSize = 2 },
            new PatchMatchOptions { PatchSize = 99 },
            new PatchMatchOptions { EmIterations = 0 },
            new PatchMatchOptions { SearchIterations = 1000 },
            new PatchMatchOptions { CoarsestSize = 2 },
            new PatchMatchOptions { MaxDegreeOfParallelism = 0 },
        })
        {
            Assert.Throws<ArgumentException>(() => PatchMatch.Fill(w, h, guide, hole, new DonorConstraints(), bad));
        }

        var image = ProceduralSkin(w, h, seed: 4);
        image[1][5] = float.NaN;
        Assert.Contains("finite", Assert.Throws<ArgumentException>(() => PatchFill.Fill(image, hole)).Message);
        Assert.Throws<ArgumentException>(() => PatchFill.Fill(ProceduralSkin(w, h, 4), hole, options: new PatchFillOptions { BaseSigma = float.NaN }));
        Assert.Throws<ArgumentException>(() => PatchFill.Fill(ProceduralSkin(w, h, 4), hole, options: new PatchFillOptions { LuminanceWeight = 0 }));
    }

    // --- the job -----------------------------------------------------------------------------------

    [Fact]
    public void The_patchmatch_fill_job_is_deterministic_and_keeps_unmasked_texels_byte_identical()
    {
        using var temp = new TempDir();
        const int size = 128;
        var dots = Dots(size, 6, seed: 5);
        var painted = PaintDots(ProceduralSkin(size, size, seed: 6), dots);
        var mask = DotMask(size, size, dots, extra: 3);
        var valid = HarmonicFillTests.Plane(size, size, (x, _) => x is >= 62 and <= 65 ? 0f : 1f); // two islands
        string imagePath = temp.File("in/skinD.png"), maskPath = temp.File("in/mask.png"), validPath = temp.File("in/valid.png");
        ImageIO.SavePng(painted, imagePath);
        ImageIO.SavePng(PlanarImage.FromPlanes(size, size, mask), maskPath);
        ImageIO.SavePng(PlanarImage.FromPlanes(size, size, valid), validPath);
        JobFile Job(int seed, string outFolder)
        {
            var job = new JobFile { Type = FillJob.TypeName, Output = temp.File(outFolder), Inputs = [imagePath, maskPath, validPath], Seed = seed };
            job.Parameters["method"] = "patchmatch";
            job.Parameters["debug"] = true;
            return job;
        }

        var first = JobRunner.Run(Job(5, "out"), temp.Path);
        Assert.Equal(3, first.Files.Count(f => f.Path.EndsWith(".png")));
        var report = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Assert.Single(first.Files, f => Path.GetFileName(f.Path).StartsWith("skinD_fill-report_")).Path))!;
        Assert.Equal(0, (int)report["unfilled"]!);
        Assert.Equal(0, (int)report["violations"]!);
        Assert.Equal((int)report["targets"]!, (int)report["filled"]!);
        Assert.True((int)report["targets"]! > 0);
        var png = Assert.Single(first.Files, f => Path.GetFileName(f.Path).StartsWith("skinD_fill_"));
        Assert.Single(first.Files, f => Path.GetFileName(f.Path).StartsWith("skinD_donors_"));
        Assert.Single(first.Files, f => Path.GetFileName(f.Path).StartsWith("skinD_offsets_"));
        var source = ImageIO.Load(imagePath).Image;
        var filled = ImageIO.Load(png.Path).Image;
        var changed = 0;
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < size * size; i++)
            {
                if (mask[i] > 0.5f && valid[i] > 0.5f)
                    changed += source[c][i] != filled[c][i] ? 1 : 0;
                else
                    Assert.Equal(source[c][i], filled[c][i]);
            }
        }
        Assert.True(changed > 0);

        // Same job and seed again: same bytes (nothing new written); a second folder gets identical files.
        Assert.All(JobRunner.Run(Job(5, "out"), temp.Path).Files, f => Assert.False(f.Written));
        var again = JobRunner.Run(Job(5, "out2"), temp.Path);
        Assert.Equal(File.ReadAllBytes(png.Path), File.ReadAllBytes(again.Files.First(f => Path.GetFileName(f.Path).StartsWith("skinD_fill_")).Path));
        // Another seed: another fill.
        var reseeded = JobRunner.Run(Job(6, "out3"), temp.Path);
        Assert.NotEqual(Path.GetFileName(png.Path), Path.GetFileName(reseeded.Files.First(f => Path.GetFileName(f.Path).StartsWith("skinD_fill_")).Path));
    }

    [Fact]
    public void The_patchmatch_fill_job_reports_unfilled_targets_and_refuses_when_none_can_be_filled()
    {
        using var temp = new TempDir();
        const int w = 96, h = 64;
        var image = ProceduralSkin(w, h, seed: 8);
        // Two islands: the right one (x ≥ 52) is masked entirely, so it has no donor; the left one has a dot.
        var valid = HarmonicFillTests.Plane(w, h, (x, _) => x is >= 48 and < 52 ? 0f : 1f);
        var mask = HarmonicFillTests.Plane(w, h, (x, _) => x >= 52 ? 1f : 0f);
        var dot = HarmonicFillTests.Disk(w, h, 24, 32, 5);
        for (var i = 0; i < mask.Length; i++)
            mask[i] = Math.Max(mask[i], dot[i]);
        string imagePath = temp.File("in/skinD.png"), maskPath = temp.File("in/mask.png"), validPath = temp.File("in/valid.png"),
            rightOnly = temp.File("in/right.png");
        ImageIO.SavePng(image, imagePath);
        ImageIO.SavePng(PlanarImage.FromPlanes(w, h, mask), maskPath);
        ImageIO.SavePng(PlanarImage.FromPlanes(w, h, valid), validPath);
        ImageIO.SavePng(PlanarImage.FromPlanes(w, h, HarmonicFillTests.Plane(w, h, (x, _) => x >= 52 ? 1f : 0f)), rightOnly);
        JobFile Job(string mask, string outFolder)
        {
            var job = new JobFile { Type = FillJob.TypeName, Output = temp.File(outFolder), Inputs = [imagePath, mask, validPath] };
            job.Parameters["method"] = "patchmatch";
            return job;
        }

        var result = JobRunner.Run(Job(maskPath, "out"), temp.Path);
        var report = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(result.Files.First(f => Path.GetFileName(f.Path).StartsWith("skinD_fill-report_")).Path))!;
        Assert.Equal(44 * h, (int)report["unfilled"]!);
        Assert.Equal((int)report["targets"]! - 44 * h, (int)report["filled"]!);
        Assert.Equal(0, (int)report["violations"]!);

        // Only the island with no donor masked: nothing can be filled, so nothing is written.
        var refused = Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(rightOnly, "out2"), temp.Path));
        Assert.Contains("nothing written", refused.Message);
        Assert.False(Directory.Exists(temp.File("out2")) && Directory.EnumerateFiles(temp.File("out2"), "*.png").Any());
    }

    [Fact]
    public void A_16_bit_image_round_trips_through_the_patchmatch_fill_job()
    {
        using var temp = new TempDir();
        const int size = 96;
        var dots = Dots(size, 3, seed: 2);
        var painted = PaintDots(ProceduralSkin(size, size, seed: 3), dots);
        // Values that need 16 bits: not on the 8-bit grid.
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < painted.PixelCount; i++)
                painted[c][i] = ImageIO.Quantize16(painted[c][i] + 0.3f / 65535f * (i % 97)) / 65535f;
        }
        var mask = DotMask(size, size, dots, extra: 2);
        string imagePath = temp.File("in/skin16D.png"), maskPath = temp.File("in/mask.png");
        ImageIO.SavePng(painted, imagePath, 16);
        ImageIO.SavePng(PlanarImage.FromPlanes(size, size, mask), maskPath);
        var job = new JobFile { Type = FillJob.TypeName, Output = temp.File("out"), Inputs = [imagePath, maskPath], Seed = 3 };
        job.Parameters["method"] = "patchmatch";

        var result = JobRunner.Run(job, temp.Path);

        var loaded = ImageIO.Load(result.Files.First(f => Path.GetFileName(f.Path).StartsWith("skin16D_fill_")).Path);
        Assert.Equal(16, loaded.BitDepth);
        var source = ImageIO.Load(imagePath).Image;
        Assert.Equal(16, ImageIO.Load(imagePath).BitDepth);
        var changed = 0;
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < size * size; i++)
            {
                if (mask[i] > 0.5f)
                    changed += source[c][i] != loaded.Image[c][i] ? 1 : 0;
                else
                    Assert.Equal(source[c][i], loaded.Image[c][i]);
            }
        }
        Assert.True(changed > 0);
    }

    [Fact]
    public void The_patchmatch_fill_job_refuses_bad_parameters()
    {
        using var temp = new TempDir();
        string imagePath = temp.File("in/a.png"), maskPath = temp.File("in/m.png");
        ImageIO.SavePng(ProceduralSkin(32, 32, 1), imagePath);
        ImageIO.SavePng(PlanarImage.FromPlanes(32, 32, HarmonicFillTests.Disk(32, 32, 16, 16, 4)), maskPath);

        string Refused(string method, string name, object value)
        {
            var job = new JobFile { Type = FillJob.TypeName, Output = temp.File("out"), Inputs = [imagePath, maskPath] };
            job.Parameters["method"] = method;
            job.Parameters[name] = System.Text.Json.Nodes.JsonValue.Create(value);
            return Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, temp.Path)).Message;
        }

        Assert.Contains("patchSize", Refused("patchmatch", "patchSize", 2));
        Assert.Contains("patchSize", Refused("patchmatch", "patchSize", 101));
        Assert.Contains("donorRadius", Refused("patchmatch", "donorRadius", "NaN"));
        Assert.Contains("donorRadius", Refused("patchmatch", "donorRadius", -5));
        Assert.Contains("emIterations", Refused("patchmatch", "emIterations", 0));
        Assert.Contains("coarsestSize", Refused("patchmatch", "coarsestSize", 1));
        Assert.Contains("baseSigma", Refused("patchmatch", "baseSigma", "Infinity"));
        Assert.Contains("patchmatch", Refused("harmonic", "patchSize", 9));
    }

    // --- procedural fixtures -------------------------------------------------------------------------

    /// <summary>
    /// A skin-like sRGB texture: a warm tone that drifts slowly, plus pore-scale value noise in
    /// luminance and a little in colour. Deterministic from the seed.
    /// </summary>
    internal static PlanarImage ProceduralSkin(int w, int h, int seed)
    {
        var image = new PlanarImage(w, h, 3);
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                float u = x / (float)w, v = y / (float)h;
                var pores = 0.6f * ValueNoise(x / 2.5f, y / 2.5f, seed) + 0.4f * ValueNoise(x / 6f, y / 6f, seed + 1) - 0.5f;
                var mottle = ValueNoise(x / 24f, y / 24f, seed + 2) - 0.5f;
                var l = 0.62f + 0.08f * u - 0.05f * v + 0.10f * pores + 0.05f * mottle;
                var warm = 0.03f * (ValueNoise(x / 12f, y / 12f, seed + 3) - 0.5f);
                var i = y * w + x;
                image[0][i] = Math.Clamp(l + 0.12f + warm, 0f, 1f);
                image[1][i] = Math.Clamp(l - 0.04f, 0f, 1f);
                image[2][i] = Math.Clamp(l - 0.12f - warm, 0f, 1f);
            }
        });
        return image;
    }

    internal static List<(float X, float Y, float R)> Dots(int size, int count, int seed)
    {
        var random = new Random(seed);
        var dots = new List<(float X, float Y, float R)>();
        while (dots.Count < count)
        {
            float x = 16 + (float)random.NextDouble() * (size - 32), y = 16 + (float)random.NextDouble() * (size - 32);
            var r = 2f + (float)random.NextDouble() * 3f;
            if (dots.All(d => (d.X - x) * (d.X - x) + (d.Y - y) * (d.Y - y) > 400))
                dots.Add((x, y, r));
        }
        return dots;
    }

    /// <summary>Dark brown dots, soft-edged, multiplied in.</summary>
    internal static PlanarImage PaintDots(PlanarImage image, IEnumerable<(float X, float Y, float R)> dots)
    {
        var result = image.Clone();
        float[] tint = [0.35f, 0.22f, 0.18f];
        foreach (var (cx, cy, r) in dots)
        {
            for (var y = (int)(cy - 2 * r); y <= (int)(cy + 2 * r); y++)
            {
                for (var x = (int)(cx - 2 * r); x <= (int)(cx + 2 * r); x++)
                {
                    if (x < 0 || y < 0 || x >= image.Width || y >= image.Height)
                        continue;
                    var d = MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / r;
                    var a = Math.Clamp(1.5f - d, 0f, 1f);
                    for (var c = 0; c < 3; c++)
                        result[c][y * image.Width + x] *= 1 - a * (1 - tint[c]);
                }
            }
        }
        return result;
    }

    internal static float[] DotMask(int w, int h, IEnumerable<(float X, float Y, float R)> dots, float extra)
    {
        var mask = new float[w * h];
        foreach (var (x, y, r) in dots)
        {
            var disk = HarmonicFillTests.Disk(w, h, x, y, 1.5f * r + extra);
            for (var i = 0; i < mask.Length; i++)
                mask[i] = Math.Max(mask[i], disk[i]);
        }
        return mask;
    }

    internal static float[] Luminance(PlanarImage image) =>
        Enumerable.Range(0, image.PixelCount).Select(i => 0.2126f * image[0][i] + 0.7152f * image[1][i] + 0.0722f * image[2][i]).ToArray();

    private static float[] Detail(float[] plane, int w, int h)
    {
        var blurred = Gaussian.Blur(plane, w, h, 4f);
        return plane.Select((v, i) => v - blurred[i]).ToArray();
    }

    private static double Sd(IEnumerable<float> values)
    {
        var list = values.Select(v => (double)v).ToList();
        var mean = list.Average();
        return Math.Sqrt(list.Average(v => (v - mean) * (v - mean)));
    }

    private static float ValueNoise(float x, float y, int seed)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float a = Hash(x0, y0, seed), b = Hash(x0 + 1, y0, seed), c = Hash(x0, y0 + 1, seed), d = Hash(x0 + 1, y0 + 1, seed);
        return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;
    }

    private static float Hash(int x, int y, int seed)
    {
        unchecked
        {
            var h = (uint)(x * 374761393 + y * 668265263 + seed * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }
}
