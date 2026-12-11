using System.Security.Cryptography;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T7-7: a clean job without <c>sensitivity</c> (every job file written before T7-7) gives the same
/// bytes as before. A full clean (not detect-only) of procedural grainy skin with moles at 512: the
/// cleaned diffuse and the candidate list are pinned to SHA-256 values recorded on main before T7-7
/// (this file was run there unchanged). <c>sensitivity: 1</c> keeps every spot, so it cleans the same.
/// </summary>
public class CleanWithoutSensitivityTests(ITestOutputHelper output)
{
    private const int N = 512;

    /// <summary>Recorded on main before T7-7 (7a9085a).</summary>
    private const string CleanedSha = "AB2B7376188F6C1B8ECB5F54C225AED76C316379346AB5C9E936310DCCFB076F";

    private const string ListSha = "DD68F4BB97959C35EE972F7B85936915019018AF22D60EABEBCB7967C15F4D75";

    private const string Rules = """
        {
          "landmarks": {
            "navel": { "method": "midlinePit", "polygonGroups": [ "abdomen" ], "midline": 1.0, "inner": 1.5, "outer": 4.0 }
          },
          "masks": [
            { "name": "pubic_search", "tiles": [ "torso" ], "feather": 0.5, "regions": [ [ { "box": "navel", "lateral": [ 0, 1 ], "up": [ -9, -8 ] } ] ] },
            { "name": "areola", "tiles": [ "torso" ], "feather": 0.5, "regions": [ [ { "group": [ "Nipples" ], "grow": 0.5 } ] ] }
          ]
        }
        """;

    private static (TempDir Temp, string Figure, string UvSet, string RulesPath, string Diffuse) Build()
    {
        var temp = new TempDir();
        var (figure, uv) = SyntheticBody.Write(temp.File("daz"));
        var rules = temp.File("rules.json");
        File.WriteAllText(rules, Rules);
        var skin = BlemishDetectionTests.Skin(N, seed: 5, noise: 1.8f);
        var painted = new List<BlemishDetectionRealFileTests.Painted>();
        foreach (var (cx, cy, r, l, a) in new[] { (3f, 7f, 2f, 18f, 4f), (7f, 13f, 1.8f, 16f, 3f), (1.8f, 16f, 1.8f, 4f, 16f) })
        {
            var (x, y) = SyntheticBody.Texel(cx, cy, N);
            painted.Add(new(x, y, r, l, a));
        }
        var folder = Directory.CreateDirectory(temp.File("textures")).FullName;
        var path = Path.Combine(folder, "torsoD.png");
        ImageIO.SavePng(BlemishDetectionRealFileTests.Paint(skin, painted), path);
        return (temp, figure, uv, rules, path);
    }

    private static (string Cleaned, string List) Clean(string figure, string uv, string rules, string diffuse, string output, string root, double? sensitivity)
    {
        var job = new JobFile
        {
            Type = CleanJob.TypeName,
            Output = output,
            Inputs = [figure, uv, diffuse],
            Seed = 1,
        };
        job.Parameters["roles"] = "diffuse";
        job.Parameters["tile"] = "torso";
        job.Parameters["rules"] = rules;
        job.Parameters["detect"] = "blemish";
        job.Parameters["review"] = false;
        if (sensitivity is { } s)
            job.Parameters["sensitivity"] = s;
        var result = JobRunner.Run(job, root);
        var cleaned = result.Files.Single(o => Path.GetFileName(o.Path).StartsWith("torsoD_clean_", StringComparison.Ordinal) && o.Path.EndsWith(".png", StringComparison.Ordinal)).Path;
        var list = result.Files.Single(o => Path.GetFileName(o.Path).StartsWith("torso_clean_candidates_", StringComparison.Ordinal)).Path;
        return (cleaned, list);
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact]
    public void A_full_clean_without_sensitivity_gives_the_bytes_it_gave_before()
    {
        var (temp, figure, uv, rules, diffuse) = Build();
        using var _ = temp;
        var (cleaned, list) = Clean(figure, uv, rules, diffuse, temp.File("old"), temp.Path, null);
        output.WriteLine($"cleaned {Sha(cleaned)}");
        output.WriteLine($"list {Sha(list)}");
        Assert.Equal(CleanedSha, Sha(cleaned));
        Assert.Equal(ListSha, Sha(list));
    }

    [Fact]
    public void Sensitivity_1_cleans_exactly_what_a_job_without_it_cleans()
    {
        var (temp, figure, uv, rules, diffuse) = Build();
        using var _ = temp;
        var (old, _) = Clean(figure, uv, rules, diffuse, temp.File("old"), temp.Path, null);
        var (all, list) = Clean(figure, uv, rules, diffuse, temp.File("all"), temp.Path, 1);
        Assert.Equal(Sha(old), Sha(all));
        Assert.Equal(CleanedSha, Sha(all));
        Assert.Contains("\"sensitivity\"", File.ReadAllText(list));
    }
}
