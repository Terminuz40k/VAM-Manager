using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// The clean job (T7-4, SPEC 8) on the synthetic body's torso at 1024: painted blemishes (diffuse
/// spots with a dome on the normal map), painted hair below the navel (dark strands with relief),
/// specular and gloss maps made from the diffuse. Procedural only; no samples needed.
/// </summary>
public class CleanJobTests(ITestOutputHelper output)
{
    private const int N = 1024;

    /// <summary>The synthetic body's navel, a pubic search area below it, the nipples' areola and a box for fixRegions.</summary>
    private const string Rules = """
        {
          "landmarks": {
            "navel": { "method": "midlinePit", "polygonGroups": [ "abdomen" ], "midline": 1.0, "inner": 1.5, "outer": 4.0 }
          },
          "masks": [
            { "name": "pubic_search", "tiles": [ "torso" ], "feather": 0.5, "regions": [ [ { "box": "navel", "lateral": [ 0, 4 ], "up": [ -9, -2 ] } ] ] },
            { "name": "areola", "tiles": [ "torso" ], "feather": 0.5, "regions": [ [ { "group": [ "Nipples" ], "grow": 0.5 } ] ] },
            { "name": "upper_patch", "tiles": [ "torso" ], "regions": [ [ { "box": "navel", "lateral": [ 1, 5 ], "up": [ 12, 16 ] } ] ] }
          ]
        }
        """;

    /// <summary>Blemishes in cm on the body: (x, y, radius at 1024 in texels). x ≥ 0 is the left half.</summary>
    private static readonly (float X, float Y, float R)[] Spots = [(7f, 14f, 4f), (3f, 24f, 4.5f), (8f, 6f, 3.5f), (-6f, 15f, 4f)];

    private sealed class Fixture : IDisposable
    {
        public TempDir Temp { get; } = new();
        public required string Figure { get; init; }
        public required string UvSet { get; init; }
        public required string RulesPath { get; init; }
        public required Dictionary<string, string> Maps { get; init; }
        public required string ProtectPath { get; init; }
        public required string FixPath { get; init; }
        public required float[] Protect { get; init; }
        public required float[] Hair { get; init; }

        public void Dispose() => Temp.Dispose();

        public JobFile Job(string output, params (string Name, JsonNode? Value)[] parameters)
        {
            var job = new JobFile
            {
                Type = CleanJob.TypeName,
                Output = Temp.File(output),
                Inputs = [Figure, UvSet, Maps["diffuse"], Maps["normal"], Maps["specular"], Maps["gloss"], ProtectPath, FixPath],
                Seed = 7,
            };
            job.Parameters["roles"] = "diffuse,normal,specular,gloss,protect,fix";
            job.Parameters["tile"] = "torso";
            job.Parameters["rules"] = RulesPath;
            foreach (var (name, value) in parameters)
                job.Parameters[name] = value;
            return job;
        }
    }

    private static Fixture Build()
    {
        var temp = new TempDir();
        var (figure, uv) = SyntheticBody.Write(temp.File("daz"));
        var rules = temp.File("rules.json");
        File.WriteAllText(rules, Rules);

        var skin = BlemishDetectionTests.Skin(N);
        var hairSlopes = new PlanarImage(N, N, 2);
        var hair = new float[N * N];
        foreach (var side in new[] { 1, -1 })
        {
            var (x, y) = SyntheticBody.Texel(side * 2f, 5f, N);
            var coverage = HairPainter.Paint(skin, new HairPainter.Patch(x, y, 40, 45, 220, 0.8f, HairPainter.Dark, 0.7f, (6, 14)), seed: 40 + side, hairSlopes, 0.3f);
            for (var i = 0; i < hair.Length; i++)
                hair[i] = Math.Max(hair[i], coverage[i]);
        }
        var painted = BlemishDetectionRealFileTests.Paint(skin, Spots.Select(s =>
        {
            var (x, y) = SyntheticBody.Texel(s.X, s.Y, N);
            return new BlemishDetectionRealFileTests.Painted(x, y, s.R, 14f, 4f);
        }));
        // Moles are raised: a dome on the normal map under each spot.
        var height = new float[N * N];
        foreach (var s in Spots)
        {
            var (bx, by) = SyntheticBody.Texel(s.X, s.Y, N);
            for (var y = by - 2 * (int)s.R; y <= by + 2 * (int)s.R; y++)
            {
                for (var x = bx - 2 * (int)s.R; x <= bx + 2 * (int)s.R; x++)
                {
                    var r2 = ((x - bx) * (x - bx) + (y - by) * (y - by)) / (s.R * s.R);
                    if (r2 < 1)
                        height[y * N + x] += 0.8f * (1 - r2) * (1 - r2);
                }
            }
        }
        var slopes = NormalSlopes.FromHeight(height, N, N, 1f);
        for (var c = 0; c < 2; c++)
        {
            for (var i = 0; i < N * N; i++)
                slopes[c][i] += hairSlopes[c][i];
        }
        var lum = PatchMatchTests.Luminance(painted);
        var blurred = Gaussian.Blur(lum, N, N, 2f);
        var spec = new PlanarImage(N, N, 1);
        var gloss = new PlanarImage(N, N, 1);
        for (var i = 0; i < N * N; i++)
        {
            var detail = lum[i] - blurred[i];
            spec[0][i] = Math.Clamp(0.3f + 1.5f * detail - 0.15f * hair[i], 0f, 1f);
            gloss[0][i] = Math.Clamp(0.45f + detail - 0.25f * hair[i], 0f, 1f);
        }

        // Protect: the second spot, and a disc in the left hair patch. The fix mask covers both
        // (and more), and so does the region mask upper_patch round the second spot: protect wins.
        var protect = new float[N * N];
        var fix = new float[N * N];
        var (px, py) = SyntheticBody.Texel(Spots[1].X, Spots[1].Y, N);
        var (hx, hy) = SyntheticBody.Texel(2f, 5f, N);
        Max(protect, HarmonicFillTests.Disk(N, N, px, py, 12));
        Max(protect, HarmonicFillTests.Disk(N, N, hx, hy, 14));
        Max(fix, HarmonicFillTests.Disk(N, N, px, py, 22));
        Max(fix, HarmonicFillTests.Disk(N, N, hx + 6, hy, 24));

        var folder = temp.File("textures");
        Directory.CreateDirectory(folder);
        string Save(string name, PlanarImage image)
        {
            var path = Path.Combine(folder, name);
            ImageIO.SavePng(image, path);
            return path;
        }
        return new Fixture
        {
            Figure = figure,
            UvSet = uv,
            RulesPath = rules,
            Maps = new Dictionary<string, string>
            {
                ["diffuse"] = Save("torsoD.png", painted),
                ["normal"] = Save("torsoN.png", NormalSlopes.Encode(slopes)),
                ["specular"] = Save("torsoS.png", spec),
                ["gloss"] = Save("torsoG.png", gloss),
            },
            ProtectPath = Save("protect.png", PlanarImage.FromPlanes(N, N, protect)),
            FixPath = Save("fix.png", PlanarImage.FromPlanes(N, N, fix)),
            Protect = protect,
            Hair = hair,
        };
    }

    private static void Max(float[] target, float[] other)
    {
        for (var i = 0; i < target.Length; i++)
            target[i] = Math.Max(target[i], other[i]);
    }

    private static string Output(JobResult result, string prefix) =>
        result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix, StringComparison.Ordinal)).Path;

    private static PlanarImage Load(string path) => ImageIO.Load(path).Image;

    private static bool SameByte(PlanarImage a, PlanarImage b, int c, int i) => ImageIO.Quantize8(a[c][i]) == ImageIO.Quantize8(b[c][i]);

    private static readonly string[] MapNames = ["diffuse", "normal", "specular", "gloss"];

    private static PlanarImage CleanMap(Fixture f, JobResult result, string name) =>
        Load(Output(result, Path.GetFileNameWithoutExtension(f.Maps[name]) + "_clean_"));

    [Fact]
    public void Clean_cleans_every_map_together_and_keeps_protected_texels_bit_identical()
    {
        using var f = Build();
        var job = f.Job("out", ("fixRegions", "upper_patch"), ("review", false));
        var result = JobRunner.Run(job, f.Temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(Output(result, "torso_clean-report_")))!;
        output.WriteLine(report.ToJsonString());
        Assert.Equal(["hair", "blemish"], report["passes"]!.AsArray().Select(p => p!["task"]!.GetValue<string>()));
        Assert.Equal("keep", report["passes"]![0]!["policies"]!["normal"]!.GetValue<string>());
        Assert.Equal("replace", report["passes"]![1]!["policies"]!["normal"]!.GetValue<string>());

        // Protect wins over detection, the fix mask and the region mask: bit-identical on every map.
        var protectedTexels = Enumerable.Range(0, N * N).Where(i => f.Protect[i] > 0.5f).ToList();
        Assert.True(protectedTexels.Count > 1000);
        foreach (var name in MapNames)
        {
            var before = Load(f.Maps[name]);
            var after = CleanMap(f, result, name);
            foreach (var i in protectedTexels)
            {
                for (var c = 0; c < before.Channels; c++)
                    Assert.True(SameByte(before, after, c, i), $"{name}: protected texel {i % N},{i / N} channel {c} changed");
            }
        }

        // Every map was cleaned at the same unprotected spot: the diffuse spot is gone, the mole's
        // dome is gone from the normal map, the specular and gloss changed there too.
        var d0 = Load(f.Maps["diffuse"]);
        var d1 = CleanMap(f, result, "diffuse");
        var n0 = NormalSlopes.Decode(Load(f.Maps["normal"]));
        var n1 = NormalSlopes.Decode(CleanMap(f, result, "normal"));
        foreach (var spot in Spots.Where((_, k) => k != 1))
        {
            var (x, y) = SyntheticBody.Texel(spot.X, spot.Y, N);
            var (r, rr) = (Ring(d0, x, y, spot.R), Ring(d1, x, y, spot.R));
            float Core(PlanarImage d) => PatchMatchTests.Luminance(d)[y * N + x];
            var darkBefore = r - Core(d0);
            var darkAfter = rr - Core(d1);
            output.WriteLine($"spot {spot}: darkness {darkBefore:0.000} -> {darkAfter:0.000}");
            Assert.True(darkAfter < 0.3f * darkBefore, $"the spot at {spot.X},{spot.Y} cm is still dark");
            var slopeBefore = MeanSlope(n0, x, y, (int)spot.R);
            var slopeAfter = MeanSlope(n1, x, y, (int)spot.R);
            output.WriteLine($"spot {spot}: mean |slope| {slopeBefore:0.000} -> {slopeAfter:0.000}");
            Assert.True(slopeAfter < 0.35f * slopeBefore, $"the mole at {spot.X},{spot.Y} cm is still raised on the normal map");
            foreach (var name in new[] { "specular", "gloss" })
            {
                var s0 = Load(f.Maps[name]);
                var s1 = CleanMap(f, result, name);
                Assert.False(SameByte(s0, s1, 0, y * N + x) && SameByte(s0, s1, 0, y * N + x + 1) && SameByte(s0, s1, 0, (y + 1) * N + x), $"{name} untouched at the spot");
            }
        }

        // No bald-but-bumpy skin: where the hair was cleaned off the diffuse, its relief is gone from
        // the normal map too (the right patch, unprotected).
        var hairTexels = Enumerable.Range(0, N * N).Where(i => f.Hair[i] > 0.5f && i % N > N / 2 && f.Protect[i] <= 0.5f).ToList();
        Assert.True(hairTexels.Count > 200);
        var l0 = PatchMatchTests.Luminance(d0);
        var l1 = PatchMatchTests.Luminance(d1);
        double Mean(IEnumerable<double> v) => v.Average();
        var reliefBefore = Mean(hairTexels.Select(i => Math.Sqrt(n0[0][i] * n0[0][i] + n0[1][i] * n0[1][i])));
        var reliefAfter = Mean(hairTexels.Select(i => Math.Sqrt(n1[0][i] * n1[0][i] + n1[1][i] * n1[1][i])));
        var lumBefore = Mean(hairTexels.Select(i => (double)l0[i]));
        var lumAfter = Mean(hairTexels.Select(i => (double)l1[i]));
        output.WriteLine($"hair: relief {reliefBefore:0.000} -> {reliefAfter:0.000}, luminance {lumBefore:0.000} -> {lumAfter:0.000}");
        Assert.True(lumAfter > lumBefore + 0.1, "the hair is still on the diffuse");
        Assert.True(reliefAfter < 0.3 * reliefBefore, "bald but bumpy: the hair's relief is still on the normal map");

        // The edit mask names exactly the texels that changed on some map; nothing outside it changed.
        var edit = Load(Output(result, "torso_clean_edit_"))[0];
        foreach (var name in MapNames)
        {
            var before = Load(f.Maps[name]);
            var after = CleanMap(f, result, name);
            for (var i = 0; i < N * N; i++)
            {
                if (edit[i] > 0.5f)
                    continue;
                for (var c = 0; c < before.Channels; c++)
                    Assert.True(SameByte(before, after, c, i), $"{name}: texel {i % N},{i / N} changed outside the edit mask");
            }
        }

        // Same job and seed, same bytes.
        job.Output = f.Temp.File("out2");
        var again = JobRunner.Run(job, f.Temp.Path);
        static List<string> Outputs(JobResult r) => r.Files.Select(x => x.Path).Where(p => !Path.GetFileName(p).StartsWith("job_", StringComparison.Ordinal)).ToList();
        var a = Outputs(result);
        var b = Outputs(again);
        Assert.Equal(a.Select(Path.GetFileName), b.Select(Path.GetFileName));
        for (var k = 0; k < a.Count; k++)
            Assert.Equal(File.ReadAllBytes(a[k]), File.ReadAllBytes(b[k]));
    }

    [Fact]
    public void Detect_only_writes_the_candidate_list_and_overlay_and_no_maps_and_a_switched_off_candidate_stays_bit_identical()
    {
        using var f = Build();
        var detect = JobRunner.Run(f.Job("detect", ("detectOnly", true)), f.Temp.Path);
        var names = detect.Files.Select(x => Path.GetFileName(x.Path)).Where(x => !x.StartsWith("job_", StringComparison.Ordinal)).Order().ToList();
        output.WriteLine(string.Join(", ", names));
        Assert.Equal(4, names.Count);
        Assert.Contains(names, x => x.StartsWith("torso_clean_candidates_", StringComparison.Ordinal));
        // T7-6: the hair strands found in the detected hair, its own mask.
        Assert.Contains(names, x => x.StartsWith("torso_clean_hair_mask_", StringComparison.Ordinal));
        Assert.Contains(names, x => x.StartsWith("torso_clean_overlay_", StringComparison.Ordinal));
        Assert.Contains(names, x => x.StartsWith("torso_clean_normal_overlay_", StringComparison.Ordinal));
        Assert.DoesNotContain(names, x => x.Contains("_clean_edit", StringComparison.Ordinal) || x.Contains("D_clean", StringComparison.Ordinal));

        var list = JsonNode.Parse(File.ReadAllText(Output(detect, "torso_clean_candidates_")))!;
        Assert.True(list["detectOnly"]!.GetValue<bool>());
        var candidates = list["candidates"]!.AsArray();
        output.WriteLine(candidates.ToJsonString());
        Assert.Contains(candidates, c => c!["task"]!.GetValue<string>() == "hair" && c["id"]!.GetValue<string>().StartsWith("torso-p", StringComparison.Ordinal));
        // The first spot was found on both maps (one candidate, its normal-map match listed under it).
        var (sx, sy) = SyntheticBody.Texel(Spots[0].X, Spots[0].Y, N);
        var spot = candidates.Single(c => c!["task"]!.GetValue<string>() == "blemish"
            && Math.Abs(c["x"]!.GetValue<double>() - sx) < 4 && Math.Abs(c["y"]!.GetValue<double>() - sy) < 4)!;
        Assert.Equal("both", spot["source"]!.GetValue<string>());
        var id = spot["id"]!.GetValue<string>();
        var box = spot["box"]!;
        int bx = box["x"]!.GetValue<int>(), by = box["y"]!.GetValue<int>(), bw = box["width"]!.GetValue<int>(), bh = box["height"]!.GetValue<int>();

        // Switched off by its id: its texels are bit-identical on every map; the other spots are cleaned.
        var result = JobRunner.Run(f.Job("clean", ("disable", id), ("review", false)), f.Temp.Path);
        var cleaned = JsonNode.Parse(File.ReadAllText(Output(result, "torso_clean_candidates_")))!["candidates"]!.AsArray();
        Assert.False(cleaned.Single(c => c!["id"]!.GetValue<string>() == id)!["enabled"]!.GetValue<bool>());
        foreach (var name in MapNames)
        {
            var before = Load(f.Maps[name]);
            var after = CleanMap(f, result, name);
            for (var y = by; y < by + bh; y++)
            {
                for (var x = bx; x < bx + bw; x++)
                {
                    for (var c = 0; c < before.Channels; c++)
                        Assert.True(SameByte(before, after, c, y * N + x), $"{name}: the switched-off candidate's texel {x},{y} changed");
                }
            }
        }
        var d0 = Load(f.Maps["diffuse"]);
        var d1 = CleanMap(f, result, "diffuse");
        var (ox, oy) = SyntheticBody.Texel(Spots[2].X, Spots[2].Y, N);
        Assert.False(SameByte(d0, d1, 0, oy * N + ox), "another spot was left");

        // The overlay over the diffuse marks the switched-off candidate in grey.
        var overlay = Load(Output(result, "torso_clean_overlay_"));
        var grey = Enumerable.Range(0, N * N).Count(i => Math.Abs(overlay[0][i] - CleanOverlay.DisabledColor.R) < 0.01f
            && Math.Abs(overlay[1][i] - CleanOverlay.DisabledColor.G) < 0.01f && Math.Abs(overlay[2][i] - CleanOverlay.DisabledColor.B) < 0.01f);
        Assert.True(grey > 10);
    }

    [Fact]
    public void Refuses_unknown_ids_bad_detection_values_and_nothing_to_clean()
    {
        using var f = Build();
        Assert.Contains("torso-d9999", Assert.ThrowsAny<JobException>(() => JobRunner.Run(f.Job("o1", ("disable", "torso-d9999")), f.Temp.Path)).Message);
        Assert.Contains("noSuchValue", Assert.ThrowsAny<JobException>(() => JobRunner.Run(f.Job("o2", ("blemish", new JsonObject { ["noSuchValue"] = 1 })), f.Temp.Path)).Message);
        Assert.Contains("threshold", Assert.ThrowsAny<JobException>(() => JobRunner.Run(f.Job("o3", ("pubic", new JsonObject { ["threshold"] = 2 })), f.Temp.Path)).Message);
        Assert.Contains("policy", Assert.ThrowsAny<JobException>(() => JobRunner.Run(f.Job("o4", ("hairPolicies", "normal=sideways")), f.Temp.Path)).Message);
        Assert.Contains("detect", Assert.ThrowsAny<JobException>(() => JobRunner.Run(f.Job("o5", ("detect", "freckles")), f.Temp.Path)).Message);

        // Only a fix mask that lies wholly under the protect mask: nothing to clean, nothing written.
        var job = f.Job("o6", ("detect", "none"));
        job.Inputs = [f.Figure, f.UvSet, f.Maps["diffuse"], f.ProtectPath, f.ProtectPath];
        job.Parameters["roles"] = "diffuse,protect,fix";
        Assert.Contains("nothing to clean", Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, f.Temp.Path)).Message);
        Assert.False(Directory.Exists(f.Temp.File("o6")) && Directory.EnumerateFiles(f.Temp.File("o6")).Any());
    }

    [Fact]
    public void Reports_progress_and_stops_on_cancel_leaving_nothing()
    {
        using var f = Build();
        using var cancel = new CancellationTokenSource();
        var steps = new List<string>();
        var progress = new SyncProgress(p =>
        {
            steps.Add(p.Step);
            if (p.Step == "Filling the blemishes")
                cancel.Cancel();
        });
        Assert.ThrowsAny<OperationCanceledException>(() =>
            JobRunner.Run(f.Job("cancelled", ("review", false)), f.Temp.Path, JobRegistry.CreateDefault(), progress, cancel.Token));
        output.WriteLine(string.Join(" | ", steps));
        Assert.Contains("Finding blemishes on the diffuse", steps);
        Assert.Contains("Finding pubic hair", steps);
        Assert.Contains("Filling the hair", steps);
        var folder = f.Temp.File("cancelled");
        Assert.False(Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public void Is_registered() => Assert.Contains(CleanJob.TypeName, JobRegistry.CreateDefault().Types);

    /// <summary>
    /// A protected strip along the synthetic body's midline seam (left side), with fix areas on both
    /// sides of the seam whose fill grows into the strip. The halves are dark (left) and light
    /// (right); the fix areas darker still. Cleaned, the right side comes up to its light level, which
    /// grows the step across the seam, so the seam fix-up pulls the right side back towards the
    /// texels it meets on the left. Those are the protected strip's: restored before the fix-up, the
    /// right side matches the protected (source) values. Had the strip's filled values reached the
    /// fix-up, the right side would match them instead and the step would stay grown.
    /// </summary>
    [Fact]
    public void A_filled_value_in_a_protected_texel_never_crosses_a_seam()
    {
        using var temp = new TempDir();
        var (figure, uv) = SyntheticBody.Write(temp.File("daz"), midlineSeam: true);
        var skin = BlemishDetectionTests.Skin(N);
        var (lx, ly0) = SyntheticBody.Texel(0f, 20f, N);
        var (_, ly1) = SyntheticBody.Texel(0f, 16f, N);
        var (rx, ra) = SyntheticBody.Texel(-1e-4f, 16f, N);
        var (_, rb) = SyntheticBody.Texel(-1e-4f, 20f, N);
        int ry0 = Math.Min(ra, rb), ry1 = Math.Max(ra, rb);
        var protect = new float[N * N];
        var fix = new float[N * N];
        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                var i = y * N + x;
                var k = x < N / 2 ? 0.75f : 1.1f;
                var inFix = (y >= ly0 && y <= ly1 && x >= lx - 4 && x <= lx + 24)
                    || (y >= ry0 && y <= ry1 && x >= rx - 4 && x <= rx + 24);
                if (inFix)
                {
                    k *= 0.8f;
                    fix[i] = 1f;
                }
                for (var c = 0; c < 3; c++)
                    skin[c][i] = Math.Clamp(skin[c][i] * k, 0f, 1f);
                if (y >= ly0 - 2 && y <= ly1 + 2 && x >= lx - 4 && x <= lx + 3)
                    protect[i] = 1f;
            }
        }
        var folder = Directory.CreateDirectory(temp.File("textures")).FullName;
        string Save(string name, PlanarImage image)
        {
            var path = Path.Combine(folder, name);
            ImageIO.SavePng(image, path);
            return path;
        }
        var diffusePath = Save("torsoD.png", skin);
        var job = new JobFile
        {
            Type = CleanJob.TypeName,
            Output = temp.File("out"),
            Inputs = [figure, uv, diffusePath, Save("fix.png", PlanarImage.FromPlanes(N, N, fix)), Save("protect.png", PlanarImage.FromPlanes(N, N, protect))],
            Seed = 3,
        };
        job.Parameters["roles"] = "diffuse,fix,protect";
        job.Parameters["tile"] = "torso";
        job.Parameters["detect"] = "none";
        // The built-in vulva rule needs landmarks this synthetic mesh doesn't have (no eyes).
        job.Parameters["hairKeep"] = "none";
        job.Parameters["review"] = false;
        job.Parameters["dilate"] = 3;
        job.Parameters["seamBand"] = 4;
        var result = JobRunner.Run(job, temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(Output(result, "torso_clean-report_")))!;
        output.WriteLine(report["seamFix"]!.ToJsonString() + $" restored {report["protectRestoredValues"]}, re-padded {report["protectRepaddedTexels"]}");
        Assert.True(report["protectRestoredValues"]!.GetValue<long>() > 0, "the fill didn't reach the protected strip; the test sets nothing up");
        Assert.True(report["seamFix"]!["samples"]!.GetValue<int>() > 0, "no seam samples: the midline isn't a seam");

        var before = Load(diffusePath);
        var after = Load(Output(result, "torsoD_clean_"));
        foreach (var i in Enumerable.Range(0, N * N).Where(i => protect[i] > 0.5f))
        {
            for (var c = 0; c < 3; c++)
                Assert.True(SameByte(before, after, c, i));
        }
        // The step across the seam along the middle of the fix areas, from the two seam columns' means
        // (green): the source's, and the output's. The left column is protected, so only the right
        // side moves; the fix-up brings its step back to the source's.
        double Mean(PlanarImage image, int x, int y0, int y1) =>
            Enumerable.Range(y0, y1 - y0 + 1).Average(y => (double)image[1][y * N + x]);
        int lm0 = ly0 + 2, lm1 = ly1 - 2, rm0 = ry0 + 2, rm1 = ry1 - 2;
        var sourceStep = Mean(before, rx, rm0, rm1) - Mean(before, lx, lm0, lm1);
        var outputStep = Mean(after, rx, rm0, rm1) - Mean(after, lx, lm0, lm1);
        var farRight = Mean(after, rx + 18, rm0, rm1) - Mean(before, rx + 18, rm0, rm1);
        output.WriteLine($"step across the seam: source {sourceStep:0.0000}, output {outputStep:0.0000}; right side lifted {farRight:0.0000} away from the seam");
        Assert.True(farRight > 0.05, "the right fix area wasn't cleaned; the test sets nothing up");
        Assert.True(outputStep < sourceStep + 0.25 * farRight,
            $"the step across the seam grew from {sourceStep:0.0000} to {outputStep:0.0000}: the right side followed the fill's values, not the protected texels");
    }

    /// <summary>A fix mask round a switched-off candidate with a wide fill growth: the fill would grow over it, the candidate stays.</summary>
    [Fact]
    public void A_fill_growing_over_a_switched_off_candidate_leaves_it_unchanged()
    {
        using var f = Build();
        var detect = JobRunner.Run(f.Job("detect", ("detectOnly", true)), f.Temp.Path);
        var candidates = JsonNode.Parse(File.ReadAllText(Output(detect, "torso_clean_candidates_")))!["candidates"]!.AsArray();
        var (sx, sy) = SyntheticBody.Texel(Spots[2].X, Spots[2].Y, N);
        var spot = candidates.Single(c => c!["task"]!.GetValue<string>() == "blemish"
            && Math.Abs(c["x"]!.GetValue<double>() - sx) < 4 && Math.Abs(c["y"]!.GetValue<double>() - sy) < 4)!;
        float cx = (float)spot["x"]!.GetValue<double>(), cy = (float)spot["y"]!.GetValue<double>(), r = (float)spot["radiusPx"]!.GetValue<double>();
        var box = spot["box"]!;
        var half = Math.Max(box["width"]!.GetValue<int>(), box["height"]!.GetValue<int>()) / 2f + 1;

        // A ring from just outside the box to 6 texels further; the fill grows 10 texels.
        var ring = new float[N * N];
        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                var d = MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                if (d >= half + 1 && d <= half + 7)
                    ring[y * N + x] = 1f;
            }
        }
        var ringPath = f.Temp.File(Path.Combine("textures", "ring.png"));
        ImageIO.SavePng(PlanarImage.FromPlanes(N, N, ring), ringPath);
        var job = f.Job("clean", ("disable", spot["id"]!.GetValue<string>()), ("review", false), ("dilate", 10), ("blemishGrowPx", 16));
        job.Inputs.Add(ringPath);
        job.Parameters["roles"] = "diffuse,normal,specular,gloss,protect,fix,fix";
        var result = JobRunner.Run(job, f.Temp.Path);
        var edit = Load(Output(result, "torso_clean_edit_"))[0];
        // The fill did reach the box (the ring and its growth changed texels inside it)...
        var boxChanged = 0;
        for (var y = (int)(cy - half); y <= (int)(cy + half); y++)
        {
            for (var x = (int)(cx - half); x <= (int)(cx + half); x++)
                boxChanged += edit[y * N + x] > 0.5f ? 1 : 0;
        }
        output.WriteLine($"candidate {spot["id"]} r {r:0.0}, box half {half}: {boxChanged} texels in its box changed");
        Assert.True(boxChanged > 0, "the growth didn't reach the candidate's box; the test sets nothing up");
        // ...but the candidate's own texels (its core, well inside the footprint) are unchanged on every map.
        foreach (var name in MapNames)
        {
            var before = Load(f.Maps[name]);
            var after = CleanMap(f, result, name);
            for (var y = (int)(cy - r / 2); y <= (int)(cy + r / 2); y++)
            {
                for (var x = (int)(cx - r / 2); x <= (int)(cx + r / 2); x++)
                {
                    for (var c = 0; c < before.Channels; c++)
                        Assert.True(SameByte(before, after, c, y * N + x), $"{name}: the switched-off candidate's texel {x},{y} changed");
                }
            }
        }
    }

    [Fact]
    public void Vmtex_clean_builds_and_runs_the_job_with_nested_detection_values()
    {
        using var f = Build();
        var jobPath = f.Temp.File("clean.json");
        Assert.Equal(0, Cli.Program.Main(["clean", f.Figure, f.UvSet, f.Maps["diffuse"], f.Maps["normal"], f.ProtectPath,
            "--roles", "diffuse,normal,protect", "--tile", "torso", "--rules", f.RulesPath, "--out", f.Temp.File("cli"),
            "--detect-only", "--param", "blemish.deltaL=5", "--param", "pubic.threshold=0.5", "--save", jobPath]));
        var job = JobFile.Load(jobPath);
        Assert.Equal(CleanJob.TypeName, job.Type);
        Assert.True(job.Parameters["detectOnly"]!.GetValue<bool>());
        Assert.Equal(5, job.Parameters["blemish"]!["deltaL"]!.GetValue<long>());
        Assert.Equal(0.5, job.Parameters["pubic"]!["threshold"]!.GetValue<double>());
        var files = Directory.EnumerateFiles(f.Temp.File("cli")).Select(Path.GetFileName).ToList();
        Assert.Contains(files, x => x!.StartsWith("torso_clean_candidates_", StringComparison.Ordinal));
        Assert.DoesNotContain(files, x => x!.Contains("D_clean", StringComparison.Ordinal));
        Assert.Equal(Cli.Program.ExitError, Cli.Program.Main(["clean", f.Figure, f.UvSet, f.Maps["diffuse"], "--roles", "diffuse", "--tile", "torso",
            "--rules", f.RulesPath, "--out", f.Temp.File("cli2"), "--param", "blemish.no.such=1"]));
    }

    private sealed class SyncProgress(Action<JobProgress> report) : IProgress<JobProgress>
    {
        public void Report(JobProgress value) => report(value);
    }

    /// <summary>Mean luminance in a ring 2r to 3r round (x, y).</summary>
    private static float Ring(PlanarImage diffuse, int x, int y, float r)
    {
        var lum = PatchMatchTests.Luminance(diffuse);
        double sum = 0;
        var count = 0;
        for (var yy = y - (int)(3 * r); yy <= y + (int)(3 * r); yy++)
        {
            for (var xx = x - (int)(3 * r); xx <= x + (int)(3 * r); xx++)
            {
                var d = MathF.Sqrt((xx - x) * (xx - x) + (yy - y) * (yy - y));
                if (d >= 2 * r && d <= 3 * r)
                {
                    sum += lum[yy * N + xx];
                    count++;
                }
            }
        }
        return (float)(sum / count);
    }

    private static float MeanSlope(PlanarImage slopes, int x, int y, int r)
    {
        double sum = 0;
        var count = 0;
        for (var yy = y - r; yy <= y + r; yy++)
        {
            for (var xx = x - r; xx <= x + r; xx++)
            {
                var i = yy * N + xx;
                sum += Math.Sqrt(slopes[0][i] * slopes[0][i] + slopes[1][i] * slopes[1][i]);
                count++;
            }
        }
        return (float)(sum / count);
    }
}
