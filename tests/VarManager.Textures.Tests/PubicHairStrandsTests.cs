using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T7-6: the pubic hair clean fills only the hair strands, never the skin between them or pink
/// mucosa, and keeps the kept regions (the vulva zone). Procedural: synthetic skin, dark strands
/// painted with <see cref="HairPainter"/>, a pink blob inside the hair area. No samples needed.
/// </summary>
public class PubicHairStrandsTests(ITestOutputHelper output)
{
    private const int N = 1024;

    /// <summary>The synthetic body's navel and a kept box (for hairKeep) on the left half below it.</summary>
    private const string Rules = """
        {
          "landmarks": {
            "navel": { "method": "midlinePit", "polygonGroups": [ "abdomen" ], "midline": 1.0, "inner": 1.5, "outer": 4.0 }
          },
          "masks": [
            { "name": "pubic_search", "tiles": [ "torso" ], "feather": 0.5, "regions": [ [ { "box": "navel", "lateral": [ 0, 4 ], "up": [ -9, -2 ] } ] ] },
            { "name": "keep_box", "tiles": [ "torso" ], "regions": [ [ { "box": "navel", "lateral": [ 2, 12 ], "up": [ -60, 60 ] } ] ] }
          ]
        }
        """;

    private sealed class Scene
    {
        public required PlanarImage Skin { get; init; }
        public required float[] Hair { get; init; }
        public required float[] Pink { get; init; }
        public required float[] Area { get; init; }
        public required int CenterX { get; init; }
        public required int CenterY { get; init; }
    }

    /// <summary>Synthetic skin with a patch of dark strands and a pink blob in the middle of it, and the hair area round both.</summary>
    private static Scene Paint(int size, int cx, int cy, int seed = 11)
    {
        var skin = BlemishDetectionTests.Skin(size);
        var s = size / 1024f;
        var hair = HairPainter.Paint(skin, new HairPainter.Patch(cx, cy, 60 * s, 50 * s, 260, 0.8f, HairPainter.Dark, 0.7f, (8, 18)), seed);
        // Pink mucosa: a blob redder (a* +18) and a little darker than the skin, strands kept off it.
        var pink = HarmonicFillTests.Disk(size, size, cx + 70 * s, cy + 70 * s, 16 * s);
        for (var i = 0; i < pink.Length; i++)
        {
            if (pink[i] <= 0.5f)
                continue;
            var lab = ColorSpace.SrgbToLab(skin[0][i], skin[1][i], skin[2][i]);
            var (r, g, b) = ColorSpace.LabToSrgb(new Lab(lab.L - 6, lab.A + 18, lab.B - 2));
            skin[0][i] = (float)r;
            skin[1][i] = (float)g;
            skin[2][i] = (float)b;
            hair[i] = 0f;
        }
        var area = HarmonicFillTests.Disk(size, size, cx + 20 * s, cy + 20 * s, 130 * s);
        return new Scene { Skin = skin, Hair = hair, Pink = pink, Area = area, CenterX = cx, CenterY = cy };
    }

    [Fact]
    public void Strands_cover_the_hair_and_never_the_skin_between_or_the_mucosa()
    {
        const int size = 512;
        var scene = Paint(size, 220, 220);
        var island = Enumerable.Repeat(1f, size * size).ToArray();
        // A kept disc over part of the hair: never strands.
        var keep = HarmonicFillTests.Disk(size, size, 190, 200, 12);
        var result = PubicHairStrands.Find(scene.Skin, island, scene.Area, keep);
        output.WriteLine($"strong {result.StrongTexels}, strands {result.StrandTexels}, mucosa {result.MucosaTexels}, spread {result.Spread:0.###}, levels {result.High}/{result.Low}");

        // The strands' growth (1 px × s) may pass the area's edge, no further.
        var areaRim = Morphology.Dilate(scene.Area, size, size, 1.5f);
        int hairTexels = 0, hairFound = 0, farSkin = 0, farFound = 0;
        var near = Morphology.Dilate(Threshold(scene.Hair, 0.05f), size, size, 3);
        for (var i = 0; i < size * size; i++)
        {
            if (scene.Area[i] <= 0.5f || keep[i] > 0.5f)
                continue;
            if (scene.Hair[i] > 0.5f && scene.Pink[i] <= 0.5f)
            {
                hairTexels++;
                if (result.Strands[i] > 0.5f)
                    hairFound++;
            }
            if (near[i] <= 0.5f && scene.Pink[i] <= 0.5f)
            {
                farSkin++;
                if (result.Strands[i] > 0.5f)
                    farFound++;
            }
        }
        output.WriteLine($"hair covered {hairFound}/{hairTexels}, skin away from hair marked {farFound}/{farSkin}");
        Assert.True(hairFound >= 0.9 * hairTexels, $"only {hairFound} of {hairTexels} strand texels found");
        Assert.True(farFound <= 0.01 * farSkin, $"{farFound} of {farSkin} skin texels away from the strands marked as hair");
        // The strands are a small part of the area: the skin between them is not hair.
        Assert.True(result.StrandTexels < 0.5 * scene.Area.Count(v => v > 0.5f));
        for (var i = 0; i < size * size; i++)
        {
            if (scene.Pink[i] > 0.5f)
            {
                Assert.True(result.Strands[i] <= 0.5f, "a mucosa texel was marked as hair");
                Assert.True(result.Mucosa[i] > 0.5f, "a mucosa texel wasn't found as mucosa");
            }
            if (keep[i] > 0.5f)
                Assert.True(result.Strands[i] <= 0.5f, "a kept texel was marked as hair");
            if (areaRim[i] <= 0.5f)
                Assert.True(result.Strands[i] <= 0.5f, "a texel beyond the hair area's rim was marked as hair");
        }
    }

    [Fact]
    public void Nothing_in_the_bound_gives_no_strands()
    {
        const int size = 128;
        var skin = BlemishDetectionTests.Skin(size);
        var result = PubicHairStrands.Find(skin, Enumerable.Repeat(1f, size * size).ToArray(), new float[size * size], null);
        Assert.Equal(0, result.StrandTexels);
        Assert.All(result.Strands, v => Assert.Equal(0f, v));
    }

    private sealed class Job : IDisposable
    {
        public required TempDir Temp { get; init; }
        public required string Figure { get; init; }
        public required string UvSet { get; init; }
        public required string RulesPath { get; init; }
        public required string Diffuse { get; init; }
        public required string AreaPath { get; init; }
        public required Scene Scene { get; init; }

        public void Dispose() => Temp.Dispose();

        public JobFile Make(string output, string roles, string[] masks, params (string Name, JsonNode? Value)[] parameters)
        {
            var job = new JobFile
            {
                Type = CleanJob.TypeName,
                Output = Temp.File(output),
                Inputs = [Figure, UvSet, Diffuse, .. masks],
                Seed = 5,
            };
            job.Parameters["roles"] = roles;
            job.Parameters["tile"] = "torso";
            job.Parameters["rules"] = RulesPath;
            job.Parameters["detect"] = "none";
            job.Parameters["review"] = false;
            foreach (var (name, value) in parameters)
                job.Parameters[name] = value;
            return job;
        }
    }

    private static Job Build()
    {
        var temp = new TempDir();
        var (figure, uv) = SyntheticBody.Write(temp.File("daz"));
        var rules = temp.File("rules.json");
        File.WriteAllText(rules, Rules);
        var (x, y) = SyntheticBody.Texel(2f, 5f, N);
        var scene = Paint(N, x, y);
        var folder = Directory.CreateDirectory(temp.File("textures")).FullName;
        var diffuse = Path.Combine(folder, "torsoD.png");
        ImageIO.SavePng(scene.Skin, diffuse);
        var area = Path.Combine(folder, "area.png");
        ImageIO.SavePng(PlanarImage.FromPlanes(N, N, scene.Area), area);
        return new Job { Temp = temp, Figure = figure, UvSet = uv, RulesPath = rules, Diffuse = diffuse, AreaPath = area, Scene = scene };
    }

    [Fact]
    public void Clean_with_a_hair_area_changes_only_the_strands_and_keeps_the_mucosa_bit_identical()
    {
        using var f = Build();
        var result = JobRunner.Run(f.Make("strands", "diffuse,hairArea", [f.AreaPath]), f.Temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(Output(result, "torso_clean-report_")))!;
        output.WriteLine(report["hair"]!.ToJsonString());
        output.WriteLine(report["passes"]!.ToJsonString());
        Assert.Equal("strands", report["hair"]!["fill"]!.GetValue<string>());
        var before = ImageIO.Load(f.Diffuse).Image;
        var after = ImageIO.Load(Output(result, "torsoD_clean_")).Image;
        var strands = ImageIO.Load(Output(result, "torso_clean_hair_mask_")).Image[0];

        // Changed texels: the strands plus the fill's own margin (dilate 3 + feather 4 at 1024 → 1 + 1, plus a texel).
        var reach = Morphology.Dilate(strands, N, N, 4);
        int changed = 0, outside = 0;
        for (var i = 0; i < N * N; i++)
        {
            if (!Differs(before, after, i))
                continue;
            changed++;
            if (reach[i] <= 0.5f)
                outside++;
            Assert.True(f.Scene.Pink[i] <= 0.5f, "a mucosa texel changed");
        }
        var area = f.Scene.Area.Count(v => v > 0.5f);
        output.WriteLine($"changed {changed} of an area of {area}; outside the strands' reach {outside}");
        Assert.Equal(0, outside);
        Assert.True(changed < 0.6 * area, $"{changed} texels changed in a hair area of {area}: more than the strands");

        // The hair is gone: the strand texels come back to the skin's lightness.
        double hairBefore = 0, hairAfter = 0, skinLight = 0;
        int hairCount = 0, skinCount = 0;
        var near = Morphology.Dilate(Threshold(f.Scene.Hair, 0.05f), N, N, 6);
        for (var i = 0; i < N * N; i++)
        {
            if (f.Scene.Area[i] <= 0.5f || f.Scene.Pink[i] > 0.5f)
                continue;
            if (f.Scene.Hair[i] > 0.5f)
            {
                hairBefore += L(before, i);
                hairAfter += L(after, i);
                hairCount++;
            }
            else if (near[i] <= 0.5f)
            {
                skinLight += L(before, i);
                skinCount++;
            }
        }
        hairBefore /= hairCount;
        hairAfter /= hairCount;
        skinLight /= skinCount;
        output.WriteLine($"L* on the strands {hairBefore:0.0} → {hairAfter:0.0}, skin {skinLight:0.0}");
        Assert.True(Math.Abs(hairAfter - skinLight) < 2.5, $"the strands are still {skinLight - hairAfter:0.0} L* darker than the skin");

        // Same job, same bytes.
        var again = JobRunner.Run(f.Make("strands2", "diffuse,hairArea", [f.AreaPath]), f.Temp.Path);
        Assert.Equal(File.ReadAllBytes(Output(result, "torsoD_clean_")), File.ReadAllBytes(Output(again, "torsoD_clean_")));
    }

    [Fact]
    public void An_explicit_hair_mask_and_hairFill_region_fill_the_whole_mask_as_given()
    {
        using var f = Build();
        // A hair mask is the user's own painting: filled as painted, mucosa or not.
        var painted = JobRunner.Run(f.Make("painted", "diffuse,hair", [f.AreaPath]), f.Temp.Path);
        var region = JobRunner.Run(f.Make("region", "diffuse,hairArea", [f.AreaPath], ("hairFill", "region")), f.Temp.Path);
        var before = ImageIO.Load(f.Diffuse).Image;
        foreach (var result in new[] { painted, region })
        {
            var after = ImageIO.Load(Output(result, "torsoD_clean_")).Image;
            var pinkChanged = Enumerable.Range(0, N * N).Count(i => f.Scene.Pink[i] > 0.5f && Differs(before, after, i));
            var changed = Enumerable.Range(0, N * N).Count(i => Differs(before, after, i));
            output.WriteLine($"changed {changed}, mucosa changed {pinkChanged}");
            Assert.True(pinkChanged > 0.9 * f.Scene.Pink.Count(v => v > 0.5f));
            Assert.True(changed >= 0.8 * f.Scene.Area.Count(v => v > 0.5f));
        }
    }

    [Fact]
    public void A_kept_region_is_bit_identical_unless_the_user_paints_hair_over_it()
    {
        using var f = Build();
        var kept = JobRunner.Run(f.Make("kept", "diffuse,hairArea", [f.AreaPath], ("hairKeep", "keep_box")), f.Temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(Output(kept, "torso_clean-report_")))!;
        output.WriteLine(report["hair"]!.ToJsonString());
        Assert.True(report["hair"]!["keptTexels"]!.GetValue<int>() > 0);
        var before = ImageIO.Load(f.Diffuse).Image;
        var after = ImageIO.Load(Output(kept, "torsoD_clean_")).Image;
        var strands = ImageIO.Load(Output(kept, "torso_clean_hair_mask_")).Image[0];
        // keep_box (lateral 2 to 12 cm) covers the hair's outer half: nothing changes inside it,
        // while the strands outside it are cleaned.
        int keptChanged = 0, keptHair = 0, otherChanged = 0;
        var zone = KeepZone(f);
        for (var i = 0; i < N * N; i++)
        {
            if (zone[i] > 0.5f)
            {
                Assert.True(strands[i] <= 0.5f, "a strand inside the kept region");
                if (Differs(before, after, i))
                    keptChanged++;
                if (f.Scene.Hair[i] > 0.5f)
                    keptHair++;
            }
            else if (Differs(before, after, i))
            {
                otherChanged++;
            }
        }
        output.WriteLine($"kept region: {keptHair} hair texels, {keptChanged} changed; outside it {otherChanged} changed");
        Assert.True(keptHair > 100, "the kept region holds no hair; the test sets nothing up");
        Assert.Equal(0, keptChanged);
        Assert.True(otherChanged > 0);

        // The user paints hair over the kept region: it is filled there.
        var paintedPath = Path.Combine(Directory.CreateDirectory(f.Temp.File("paint")).FullName, "paint.png");
        ImageIO.SavePng(PlanarImage.FromPlanes(N, N, zone.Select((v, i) => v > 0.5f && f.Scene.Area[i] > 0.5f ? 1f : 0f).ToArray()), paintedPath);
        var overridden = JobRunner.Run(f.Make("painted", "diffuse,hairArea,hair", [f.AreaPath, paintedPath], ("hairKeep", "keep_box")), f.Temp.Path);
        var after2 = ImageIO.Load(Output(overridden, "torsoD_clean_")).Image;
        var changedInZone = Enumerable.Range(0, N * N).Count(i => zone[i] > 0.5f && f.Scene.Area[i] > 0.5f && Differs(before, after2, i));
        output.WriteLine($"painted over the kept region: {changedInZone} changed there");
        Assert.True(changedInZone > keptHair);
    }

    /// <summary>
    /// The kept regions belong to the hair task (review of T7-6): a torso job with no hair to fill
    /// (blemishes only, a fix mask only) never makes them, so its output is the same with the default
    /// <c>hairKeep</c> (a rule named vulva over the spots here) as with none.
    /// </summary>
    [Fact]
    public void Blemish_only_and_fix_only_jobs_are_unchanged_by_the_default_kept_regions()
    {
        using var temp = new TempDir();
        var (figure, uv) = SyntheticBody.Write(temp.File("daz"));
        var rules = temp.File("rules.json");
        File.WriteAllText(rules, """
            {
              "landmarks": {
                "navel": { "method": "midlinePit", "polygonGroups": [ "abdomen" ], "midline": 1.0, "inner": 1.5, "outer": 4.0 }
              },
              "masks": [
                { "name": "pubic_search", "tiles": [ "torso" ], "feather": 0.5, "regions": [ [ { "box": "navel", "lateral": [ 0, 4 ], "up": [ -9, -2 ] } ] ] },
                { "name": "areola", "tiles": [ "torso" ], "feather": 0.5, "regions": [ [ { "group": [ "Nipples" ], "grow": 0.5 } ] ] },
                { "name": "vulva", "tiles": [ "torso" ], "regions": [ [ { "box": "navel", "lateral": [ -1, 30 ], "up": [ -60, 60 ] } ] ] }
              ]
            }
            """);
        var skin = BlemishDetectionTests.Skin(N);
        var (sx, sy) = SyntheticBody.Texel(6f, 14f, N);
        var spot = HarmonicFillTests.Disk(N, N, sx, sy, 5);
        for (var i = 0; i < spot.Length; i++)
        {
            if (spot[i] <= 0.5f)
                continue;
            var lab = ColorSpace.SrgbToLab(skin[0][i], skin[1][i], skin[2][i]);
            var (r, g, b) = ColorSpace.LabToSrgb(new Lab(lab.L - 14, lab.A + 4, lab.B));
            (skin[0][i], skin[1][i], skin[2][i]) = ((float)r, (float)g, (float)b);
        }
        var folder = Directory.CreateDirectory(temp.File("textures")).FullName;
        var diffuse = Path.Combine(folder, "torsoD.png");
        ImageIO.SavePng(skin, diffuse);
        var (fx, fy) = SyntheticBody.Texel(4f, 20f, N);
        var fixPath = Path.Combine(folder, "fix.png");
        ImageIO.SavePng(PlanarImage.FromPlanes(N, N, HarmonicFillTests.Disk(N, N, fx, fy, 12)), fixPath);

        byte[] Run(string name, string detect, bool withFix, bool keepNone)
        {
            var job = new JobFile { Type = CleanJob.TypeName, Output = temp.File(name), Inputs = withFix ? [figure, uv, diffuse, fixPath] : [figure, uv, diffuse], Seed = 2 };
            job.Parameters["roles"] = withFix ? "diffuse,fix" : "diffuse";
            job.Parameters["tile"] = "torso";
            job.Parameters["rules"] = rules;
            job.Parameters["detect"] = detect;
            job.Parameters["review"] = false;
            if (keepNone)
                job.Parameters["hairKeep"] = "none";
            var result = JobRunner.Run(job, temp.Path);
            var report = JsonNode.Parse(File.ReadAllText(Output(result, "torso_clean-report_")))!;
            Assert.Equal(0, report["hair"]!["keptTexels"]!.GetValue<int>());
            return File.ReadAllBytes(Output(result, "torsoD_clean_"));
        }
        var source = File.ReadAllBytes(diffuse);
        var blemish = Run("b1", "blemish", false, false);
        Assert.Equal(blemish, Run("b2", "blemish", false, true));
        var fix = Run("f1", "none", true, false);
        Assert.Equal(fix, Run("f2", "none", true, true));
        // Both changed something inside the vulva rule, so applying it would have shown.
        var before = ImageIO.Load(diffuse).Image;
        Assert.True(Differs(before, ImageIO.Load(new MemoryStream(blemish)).Image, sy * N + sx), "the spot wasn't cleaned");
        Assert.True(Differs(before, ImageIO.Load(new MemoryStream(fix)).Image, fy * N + fx), "the fix mask wasn't cleaned");
        Assert.NotEqual(source, fix);
    }

    /// <summary>The kept region keep_box, as the job's mask generator makes it.</summary>
    private static float[] KeepZone(Job f)
    {
        var job = new JobFile
        {
            Type = Masks.GenerateMaskJob.TypeName,
            Output = f.Temp.File("zone"),
            Inputs = [f.Figure, f.UvSet],
        };
        job.Parameters["tile"] = "torso";
        job.Parameters["masks"] = "keep_box";
        job.Parameters["resolution"] = N;
        job.Parameters["rules"] = f.RulesPath;
        var result = JobRunner.Run(job, f.Temp.Path);
        return ImageIO.Load(Output(result, "torso_keep_box_")).Image[0];
    }

    private static float[] Threshold(float[] plane, float level) => plane.Select(v => v > level ? 1f : 0f).ToArray();

    private static double L(PlanarImage image, int i) => ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]).L;

    private static bool Differs(PlanarImage a, PlanarImage b, int i)
    {
        for (var c = 0; c < 3; c++)
        {
            if (ImageIO.Quantize8(a[c][i]) != ImageIO.Quantize8(b[c][i]))
                return true;
        }
        return false;
    }

    private static string Output(JobResult result, string prefix) =>
        result.Files.Select(f => f.Path).Single(p => Path.GetFileName(p).StartsWith(prefix, StringComparison.Ordinal));
}
