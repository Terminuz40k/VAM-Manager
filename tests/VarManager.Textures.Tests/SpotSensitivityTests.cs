using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T7-7: the clean job's <c>sensitivity</c> on procedural skin (the synthetic body's torso at 1024):
/// skin grain strong enough that detection finds many faint spots, a freckle field (many small faint
/// dots close together), a few clear moles on smooth skin, and one clear mole on a feature fold
/// (<c>normal_features</c>). The calm default keeps the moles only; raising the sensitivity reveals
/// more; a job without the parameter gives exactly what it gave before T7-7.
/// </summary>
public class SpotSensitivityTests(ITestOutputHelper output)
{
    private const int N = 1024;

    /// <summary>The synthetic body's navel, the default exclusions, and a feature fold box below the navel to the side.</summary>
    private const string Rules = """
        {
          "landmarks": {
            "navel": { "method": "midlinePit", "polygonGroups": [ "abdomen" ], "midline": 1.0, "inner": 1.5, "outer": 4.0 }
          },
          "masks": [
            { "name": "pubic_search", "tiles": [ "torso" ], "feather": 0.5, "regions": [ [ { "box": "navel", "lateral": [ 0, 1 ], "up": [ -9, -8 ] } ] ] },
            { "name": "areola", "tiles": [ "torso" ], "feather": 0.5, "regions": [ [ { "group": [ "Nipples" ], "grow": 0.5 } ] ] },
            { "name": "normal_features", "tiles": [ "torso" ], "regions": [ [ { "box": "navel", "lateral": [ 7, 9 ], "up": [ -7, -5 ] } ] ] }
          ]
        }
        """;

    /// <summary>Clear moles on smooth skin, in cm on the body's left half: (x, y, radius in texels at 1024, darker by L*, redder by a*).</summary>
    private static readonly (float X, float Y, float R, float L, float A)[] Moles =
        [(3f, 7f, 3.5f, 18f, 4f), (7f, 13f, 3f, 16f, 3f), (1.8f, 16f, 3f, 4f, 16f)];

    /// <summary>A clear mole on the feature fold box (8 cm across, 4 cm up from the bottom).</summary>
    private static readonly (float X, float Y) FeatureMole = (8f, 4f);

    private sealed class Fixture : IDisposable
    {
        public TempDir Temp { get; } = new();
        public required string Figure { get; init; }
        public required string UvSet { get; init; }
        public required string RulesPath { get; init; }
        public required string Diffuse { get; init; }
        public required List<(int X, int Y)> Freckles { get; init; }

        public void Dispose() => Temp.Dispose();

        public JobFile Job(string name, double? sensitivity, string? disable = null)
        {
            var job = new JobFile
            {
                Type = CleanJob.TypeName,
                Output = Temp.File(name),
                Inputs = [Figure, UvSet, Diffuse],
                Seed = 1,
            };
            job.Parameters["roles"] = "diffuse";
            job.Parameters["tile"] = "torso";
            job.Parameters["rules"] = RulesPath;
            job.Parameters["detect"] = "blemish";
            job.Parameters["detectOnly"] = true;
            if (sensitivity is { } s)
                job.Parameters["sensitivity"] = s;
            if (disable is not null)
                job.Parameters["disable"] = disable;
            return job;
        }
    }

    private static Fixture Build()
    {
        var temp = new TempDir();
        var (figure, uv) = SyntheticBody.Write(temp.File("daz"));
        var rules = temp.File("rules.json");
        File.WriteAllText(rules, Rules);

        // Grain: detection finds many faint spots in it, as on a real skin.
        var skin = BlemishDetectionTests.Skin(N, seed: 5, noise: 1.8f);
        var painted = new List<BlemishDetectionRealFileTests.Painted>();
        foreach (var m in Moles)
        {
            var (x, y) = SyntheticBody.Texel(m.X, m.Y, N);
            painted.Add(new(x, y, m.R, m.L, m.A));
        }
        var (fx, fy) = SyntheticBody.Texel(FeatureMole.X, FeatureMole.Y, N);
        painted.Add(new(fx, fy, 3.5f, 18f, 4f));

        // A freckle field: 60 small faint dots within a 3 × 5 cm patch.
        var random = new Random(17);
        var freckles = new List<(int X, int Y)>();
        for (var k = 0; k < 60; k++)
        {
            var (x, y) = SyntheticBody.Texel(5.5f + 3f * (float)random.NextDouble(), 20f + 5f * (float)random.NextDouble(), N);
            freckles.Add((x, y));
            painted.Add(new(x, y, 1.6f, 7f + 2f * (float)random.NextDouble(), 2f));
        }
        var diffuse = BlemishDetectionRealFileTests.Paint(skin, painted);
        var folder = Directory.CreateDirectory(temp.File("textures")).FullName;
        var path = Path.Combine(folder, "torsoD.png");
        ImageIO.SavePng(diffuse, path);
        return new Fixture { Figure = figure, UvSet = uv, RulesPath = rules, Diffuse = path, Freckles = freckles };
    }

    private static JsonObject Candidates(Fixture f, JobResult result) =>
        JsonNode.Parse(File.ReadAllText(result.Files.Single(o => Path.GetFileName(o.Path).StartsWith("torso_clean_candidates_", StringComparison.Ordinal)).Path))!.AsObject();

    private static List<JsonNode> List(JsonObject record) => record["candidates"]!.AsArray().Select(c => c!).ToList();

    private static bool Near(JsonNode c, int x, int y, float within) =>
        MathF.Abs(c["x"]!.GetValue<float>() - x) <= within && MathF.Abs(c["y"]!.GetValue<float>() - y) <= within;

    [Fact]
    public void The_calm_default_keeps_the_clear_moles_and_drops_grain_freckles_and_feature_folds()
    {
        using var f = Build();
        var all = Candidates(f, JobRunner.Run(f.Job("all", 1), f.Temp.Path));
        var calm = Candidates(f, JobRunner.Run(f.Job("calm", SpotStrength.DefaultSensitivity), f.Temp.Path));
        var more = Candidates(f, JobRunner.Run(f.Job("more", 0.7), f.Temp.Path));
        var allList = List(all);
        var calmList = List(calm);
        var moreList = List(more);
        output.WriteLine($"found {allList.Count}; at 0.7 {moreList.Count}; at {SpotStrength.DefaultSensitivity} {calmList.Count}");
        output.WriteLine(calm["sensitivity"]!.ToJsonString());
        foreach (var c in calmList)
            output.WriteLine(c.ToJsonString());

        // Detection alone finds many spots: grain and freckles.
        Assert.True(allList.Count >= 15, $"only {allList.Count} found; the procedural grain should give many faint spots");
        var frecklesFound = allList.Count(c => f.Freckles.Any(p => Near(c, p.X, p.Y, 3)));
        output.WriteLine($"freckles found at 1: {frecklesFound}");
        Assert.True(frecklesFound >= 10, $"only {frecklesFound} freckles found at sensitivity 1");

        // The calm default: the clear moles, nothing else.
        foreach (var m in Moles)
        {
            var (x, y) = SyntheticBody.Texel(m.X, m.Y, N);
            Assert.Contains(calmList, c => Near(c, x, y, 3));
        }
        Assert.DoesNotContain(calmList, c => f.Freckles.Any(p => Near(c, p.X, p.Y, 3)));
        Assert.True(calmList.Count <= Moles.Length + 1, $"{calmList.Count} spots at the default: more than the clear moles");
        // The mole on the feature fold: found at 1, left out below it.
        var (fx, fy) = SyntheticBody.Texel(FeatureMole.X, FeatureMole.Y, N);
        Assert.Contains(allList, c => Near(c, fx, fy, 3));
        Assert.DoesNotContain(calmList, c => Near(c, fx, fy, 3));
        Assert.DoesNotContain(moreList, c => Near(c, fx, fy, 3));
        Assert.True(calm["sensitivity"]!["onFeatures"]!.GetValue<int>() >= 1);

        // Raising the sensitivity reveals more, never fewer, and keeps the ids of detection.
        var ids = (List<JsonNode> list) => list.Select(c => c["id"]!.GetValue<string>()).ToHashSet();
        Assert.Subset(ids(moreList), ids(calmList));
        Assert.Subset(ids(allList), ids(moreList));
        Assert.True(moreList.Count > calmList.Count);
        // Ranked by strength: every spot kept is at least as strong as the cutoff.
        var cutoff = calm["sensitivity"]!["cutoff"]!.GetValue<float>();
        Assert.All(calmList, c => Assert.True(c["strength"]!.GetValue<float>() >= cutoff - 1e-3f));
    }

    [Fact]
    public void A_job_without_sensitivity_finds_every_spot_in_the_old_format()
    {
        using var f = Build();
        var old = Candidates(f, JobRunner.Run(f.Job("old", null), f.Temp.Path));
        var all = Candidates(f, JobRunner.Run(f.Job("all", 1), f.Temp.Path));
        // No new fields: the list is what a job file from before T7-7 always got.
        Assert.Null(old["sensitivity"]);
        Assert.All(List(old), c => Assert.Null(c["strength"]));
        Assert.Equal(List(all).Select(c => c["id"]!.GetValue<string>()), List(old).Select(c => c["id"]!.GetValue<string>()));
        Assert.Equal(0f, all["sensitivity"]!["cutoff"]!.GetValue<float>());
    }

    [Fact]
    public void Same_job_same_bytes_and_a_spot_left_out_is_an_id_the_run_did_not_find()
    {
        using var f = Build();
        var first = JobRunner.Run(f.Job("a", 0.4), f.Temp.Path);
        var second = JobRunner.Run(f.Job("b", 0.4), f.Temp.Path);
        string Bytes(JobResult r) => File.ReadAllText(r.Files.Single(o => Path.GetFileName(o.Path).StartsWith("torso_clean_candidates_", StringComparison.Ordinal)).Path);
        Assert.Equal(Bytes(first), Bytes(second));

        var all = List(Candidates(f, JobRunner.Run(f.Job("all", 1), f.Temp.Path))).Select(c => c["id"]!.GetValue<string>()).ToList();
        var kept = List(Candidates(f, first)).Select(c => c["id"]!.GetValue<string>()).ToHashSet();
        var hidden = all.First(id => !kept.Contains(id));
        var e = Assert.Throws<JobException>(() => JobRunner.Run(f.Job("c", 0.4, hidden), f.Temp.Path));
        Assert.Contains(hidden, e.Message);
        // A kept one can be switched off.
        JobRunner.Run(f.Job("d", 0.4, kept.First()), f.Temp.Path);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.5)]
    public void A_sensitivity_outside_0_to_1_is_refused(double value)
    {
        using var f = Build();
        var e = Assert.Throws<JobException>(() => JobRunner.Run(f.Job("x", value), f.Temp.Path));
        Assert.Contains("sensitivity", e.Message);
    }

    [Fact]
    public void Strength_ranks_contrast_distinctness_size_and_crowding()
    {
        Assert.Equal(4f, SpotStrength.Cutoff(0), 3);
        Assert.Equal(2f, SpotStrength.Cutoff(0.5f), 3);
        Assert.Equal(0f, SpotStrength.Cutoff(1));
        var options = BlemishOptions.Default;
        var faint = new BlemishCandidate { DeltaL = 4.2f, RingSpreadL = 1.3f, RingSpreadA = 1, AreaPx = 40 };
        var clear = new BlemishCandidate { DeltaL = 16f, RingSpreadL = 1.3f, RingSpreadA = 1, AreaPx = 40 };
        var grainy = new BlemishCandidate { DeltaL = 16f, RingSpreadL = 5f, RingSpreadA = 1, AreaPx = 40 };
        Assert.True(SpotStrength.Diffuse(clear, options) > 3 * SpotStrength.Diffuse(faint, options));
        Assert.True(SpotStrength.Diffuse(clear, options) > SpotStrength.Diffuse(grainy, options));

        // Same base strength: pore-sized and crowded spots rank lower (4096 tile).
        var ranked = SpotStrength.Rank([3f, 3f, 3f, 3f, 3f, 3f, 3f], [40, 4, 40, 40, 40, 40, 40],
            [(100f, 100f), (1000f, 1000f), (3000f, 3000f), (3010f, 3000f), (3000f, 3010f), (3010f, 3010f), (3020f, 3020f)], 4096);
        Assert.Equal(3f, ranked[0], 3);
        Assert.True(ranked[1] < 2f);
        Assert.True(ranked[2] < 2.2f);
    }
}
